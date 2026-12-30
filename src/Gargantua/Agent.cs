using System.Diagnostics;
using Gargantua.Core;
using Gargantua.Core.Audit;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Core.Quasar.Stages;
using Gargantua.Core.Recorder;

namespace Gargantua;

/// Всё, что живёт независимо от окна: датчики, квазар, последний скан, карантин. Окно можно выгрузить в любой момент.
public sealed class Agent : IDisposable
{
    static readonly TimeSpan LibraryFresh = TimeSpan.FromMinutes(2);

    readonly Lock _gate = new();
    readonly string _settingsPath = Home.At("settings.json");
    readonly System.Threading.Timer _evaporation;
    (DateTime At, IReadOnlyList<Game> Games) _library;
    CancellationTokenSource? _busy;
    string? _busyWith;
    GpuReading? _quiet;
    readonly Game? _standIn;

    public Nvml? Gpu { get; }
    public SensorHub Sensors { get; }
    public GameWatcher Watcher { get; }
    public BackgroundScout Scout { get; }
    public SessionRecorder Recorder { get; }
    public QuasarController Quasar { get; }
    public Quarantine Quarantine { get; } = new(Home.Folder);
    public SessionStore Sessions { get; } = new(Home.At("sessions", ""));
    public BenchStore Measurements { get; } = new(Home.At("bench.json"));
    public Repairs Repairs { get; }
    public AppSettings Settings { get; private set; }
    public ScanResult? Scan { get; private set; }
    public DevourReport? LastMeal { get; private set; }

    /// standIn: программа, которую на проверке выдают за Genshin.
    public Agent(string? standIn = null)
    {
        _standIn = standIn is null ? null : new("genshin", "Genshin Impact", Path.GetDirectoryName(standIn)!, [Path.GetFileName(standIn)], "проверка");
        ProcessControl.RaisePrivileges();
        Settings = AppSettings.Load(_settingsPath);
        Gpu = Nvml.Open();
        Sensors = new(Gpu);
        Watcher = new(Library);
        Scout = new(Environment.ProcessId, Watcher.BelongsToGame);
        Recorder = new(Sensors, Sessions, Gpu);
        var engine = new QuasarEngine(
            [new PowerStage(), new GpuPowerStage(Gpu), new GpuClocksStage(Gpu), new ConfineStage(Scout), new FreezeStage(Scout), new ServicesStage(), new ScreenStage()],
            new Journal(Home.At("quasar.json")));
        Quasar = new(engine, Watcher, Recorder, () => Settings.Quasar);
        Repairs = new(
        [
            new GpuIdleRepair(() => [.. Library().SelectMany(g => g.Processes.Select(p => (p.ToLowerInvariant(), g.Name)))]),
            new RegistryRepair("hvci", MachineReader.IntegrityKey, "Enabled", 0),
            new RegistryRepair("hags", MachineReader.GraphicsKey, "HwSchMode", 2),
            new RegistryRepair("trim", MachineReader.FileSystemKey, "DisableDeleteNotification", 0),
            new RegistryRepair("game-mode", MachineReader.GameBarKey, "AutoGameModeEnabled", 1),
            new RegistryRepair("capture", MachineReader.CaptureKey, "HistoricalCaptureEnabled", 0),
            new ScreenRepair(),
        ], Home.At("repairs.json"));
        _evaporation = new(_ => Quietly("Испарение карантина", () => Quarantine.Evaporate(DateTime.UtcNow)), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6));
    }

    public void Start() => Quasar.Start();

    static void Quietly(string what, Action act)
    {
        try { act(); }
        catch (Exception e) { Log.Write($"{what}: {e}"); }
    }

    /// Игры меняются редко, а спрашивают о них каждые полторы секунды.
    public IReadOnlyList<Game> Library()
    {
        lock (_gate)
        {
            if (DateTime.UtcNow - _library.At > LibraryFresh) _library = (DateTime.UtcNow, _standIn is null ? GameLibrary.Find() : [_standIn, .. GameLibrary.Find().Where(g => g.Id != _standIn.Id)]);
            return _library.Games;
        }
    }

    public void Change(Func<AppSettings, AppSettings> edit)
    {
        lock (_gate)
        {
            Settings = edit(Settings);
            Settings.Save(_settingsPath);
        }
    }

    /// Тяжёлые дела идут по одному: скан, поглощение, замеры и калибровка мешали бы друг другу.
    public T Alone<T>(string what, Func<CancellationToken, T> work)
    {
        CancellationTokenSource mine;
        lock (_gate)
        {
            if (_busy is not null) throw new InvalidOperationException($"Сначала закончится другое дело: {_busyWith}");
            (_busy, _busyWith) = (mine = new(), what);
        }
        try { return work(mine.Token); }
        finally
        {
            lock (_gate) (_busy, _busyWith) = (null, null);
            mine.Dispose();
        }
    }

    public void StopCurrent() { lock (_gate) _busy?.Cancel(); }
    public bool IsBusy { get { lock (_gate) return _busy is not null; } }

    public ScanResult RunScan(Action<ScanProgress> report) => Alone("скан дисков", stop =>
    {
        var ignored = Settings.Ignored;
        // Чтение оглавлений порождает гигабайты короткоживущих буферов: возвращаем память системе сразу, а не когда-нибудь.
        try { return Scan = new ScanEngine(Home.At("scratch", ""), f => ignored.Contains(f.Id)).Run(report, stop); }
        finally { Compact(); }
    });

    public static void Compact()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
    }

    public DevourReport Devour(IReadOnlySet<string> ids, Action<DevourProgress> report) => Alone("поглощение", stop =>
    {
        var scan = Scan ?? throw new InvalidOperationException("Сначала нужен скан");
        var chosen = scan.Findings.Where(f => ids.Contains(f.Id)).ToArray();
        var meal = new DevourEngine(new Quarantine(Home.Folder, scan.At), scan.At).Run(chosen, report, stop);
        // Съеденное из списка уходит, частично съеденное тоже: точный остаток покажет новый скан.
        var gone = meal.Outcomes.Where(o => o.Files > 0 || o.SkippedCount == 0).Select(o => o.FindingId).ToHashSet();
        Scan = scan with { Findings = [.. scan.Findings.Where(f => !gone.Contains(f.Id))], Drives = [.. scan.Drives.Select(d => d with { Free = new DriveInfo($"{d.Letter}:").TotalFreeSpace })] };
        Log.Write($"Поглощение: освобождено {Say.Size(meal.Freed)}, в карантине {Say.Size(meal.Held)}, находок {meal.Outcomes.Count}, пропущено {meal.Outcomes.Sum(o => o.SkippedCount)} файлов");
        return LastMeal = meal;
    });

    public void Ignore(string id)
    {
        Change(s => s with { Ignored = [.. s.Ignored, id] });
        if (Scan is { } scan) Scan = scan with { Findings = [.. scan.Findings.Where(f => f.Id != id)] };
    }

    /// Замер потребления, пока окно не заняло карту: на фоне собственной сцены покоя уже не увидеть.
    public void NoteRest()
    {
        try { if (Gpu?.Read() is { Load: < MachineReader.Resting } calm) _quiet = calm; }
        catch (NvmlException e) { Log.Write($"Замер покоя: {e.Message}"); }
    }

    public MachineFacts Facts() => MachineReader.Read(Gpu, Library(), _quiet);

    public Measurement Measure(Action<string, double> report) => Alone("замеры", stop =>
    {
        var m = Bench.Run(Quasar.Mood == QuasarMood.On, report, stop);
        Measurements.Add(m);
        return m;
    });

    public LatencyReport Xray(int seconds, Action<LatencyReport> report) => Alone("рентген задержек", stop => LatencyXray.Run(seconds, report, stop));

    /// Калибровка помнит о себе на диске: если компьютер на ней повиснет, следующая попытка обойдёт опасную точку.
    public TuneResult Tune(Action<TuneStep> report) => Alone("калибровка видеокарты", stop =>
    {
        if (Gpu is null) throw new InvalidOperationException("Видеокарта NVIDIA не найдена");
        if (Quasar.Mood != QuasarMood.Off) throw new InvalidOperationException("Сначала погасите квазар: он держит частоты под собой");
        var blackSpot = Home.At("tuning.txt");
        var limits = new TuneLimits();
        if (File.Exists(blackSpot) && File.ReadAllText(blackSpot).Split(' ') is [var c, var m])
            limits = limits with { FrozeAtCore = int.Parse(c), FrozeAtMemory = int.Parse(m) };
        using var rig = new GpuRig(Gpu);
        var result = new Tuner(rig, limits).Run(s =>
        {
            if (s.Ok is null) File.WriteAllText(blackSpot, $"{s.Core} {s.Memory}");
            report(s);
        }, stop);
        File.Delete(blackSpot);
        Change(s => s with { Quasar = s.Quasar with { CoreOffset = result.Core, MemoryOffset = result.Memory } });
        Log.Write($"Калибровка: ядро +{result.Core}, память +{result.Memory}, вычисления {result.ComputeGain:P1}, полоса {result.BandwidthGain:P1}, перезапусков {result.Resets}");
        return result;
    });

    public void Dispose()
    {
        StopCurrent();
        _evaporation.Dispose();
        Quasar.Dispose();
        Sensors.Dispose();
        Gpu?.Dispose();
    }
}
