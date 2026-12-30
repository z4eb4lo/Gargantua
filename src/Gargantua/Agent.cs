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
    readonly ManualResetEventSlim _idle = new(true);
    bool _closing;
    (DateTime At, IReadOnlyList<Game> Games) _library;
    CancellationTokenSource? _busy;
    string? _busyWith;
    GpuReading? _quiet;
    readonly Game? _standIn;

    public Nvml? Gpu { get; }
    public SensorHub Sensors { get; }
    public GameWatcher Watcher { get; }
    public SessionRecorder Recorder { get; }
    public QuasarController Quasar { get; }
    public Quarantine Quarantine { get; internal init; } = new(Home.Folder);
    public SessionStore Sessions { get; }
    public BenchStore Measurements { get; } = new(Home.At("bench.json"));
    public Repairs Repairs { get; }
    AppSettings _settings;
    public AppSettings Settings { get { lock (_gate) return _settings = _settings.Check(_settingsPath); } }
    public ScanResult? Scan { get; private set; }
    public DevourReport? LastMeal { get; private set; }

    /// standIn: программа, которую на проверке выдают за Genshin.
    public Agent(string? standIn = null)
    {
        _standIn = standIn is null ? null : new("genshin", "Тестовая игра", Path.GetDirectoryName(standIn)!, [Path.GetFileName(standIn)], "проверка");
        Sessions = new(Home.At(_standIn is null ? "sessions" : "test-sessions", ""));
        _settings = AppSettings.Load(_settingsPath);
        Gpu = Nvml.Open();
        Sensors = new(Gpu);
        Watcher = new(Library);
        Watcher.Started += _ => StopCurrent();
        Recorder = new(Sensors, Sessions, Gpu);
        var engine = new QuasarEngine(
            [new PowerStage(), new GpuPowerStage(Gpu), new GpuClocksStage(Gpu), new ScreenStage()],
            new Journal(Home.At("quasar.json")));
        Quasar = new(engine, Watcher, Recorder, () => Settings.Quasar);
        Repairs = new(
        [
            new GpuIdleRepair(Library),
            new RegistryRepair("hags", MachineReader.GraphicsKey, "HwSchMode", 2),
            new RegistryRepair("trim", MachineReader.FileSystemKey, "DisableDeleteNotification", 0),
            new ScreenRepair(),
        ], Home.At("repairs.json"));
    }

    public void Start() => Quasar.Start();

    /// Игры меняются редко, а спрашивают о них каждые полторы секунды.
    public IReadOnlyList<Game> Library()
    {
        lock (_gate)
        {
            if (DateTime.UtcNow - _library.At > LibraryFresh) _library = (DateTime.UtcNow, _standIn is null ? GameLibrary.Find() : [_standIn]);
            return _library.Games;
        }
    }

    public void Change(Func<AppSettings, AppSettings> edit)
    {
        lock (_gate)
        {
            var next = edit(Settings);
            next.Save(_settingsPath);
            _settings = next;
        }
    }

    /// Тяжёлые дела идут по одному: скан, поглощение, замеры и калибровка мешали бы друг другу.
    public T Alone<T>(string what, Func<CancellationToken, T> work)
    {
        CancellationTokenSource mine;
        lock (_gate)
        {
            if (_closing) throw new InvalidOperationException("Программа закрывается");
            if (_busy is not null) throw new InvalidOperationException($"Сначала закончится другое дело: {_busyWith}");
            _idle.Reset();
            (_busy, _busyWith) = (mine = new(), what);
        }
        try { return work(mine.Token); }
        finally
        {
            lock (_gate)
            {
                (_busy, _busyWith) = (null, null);
                _idle.Set();
            }
            mine.Dispose();
        }
    }

    public void StopCurrent() { lock (_gate) _busy?.Cancel(); }
    public bool IsBusy { get { lock (_gate) return _busy is not null; } }

    void RequireSettings()
    {
        if (Settings.Error is { } error) throw new InvalidOperationException(error);
    }

    public void Ignite() => Alone("включение квазара", stop =>
    {
        RequireSettings();
        stop.ThrowIfCancellationRequested();
        Quasar.IgniteByHand();
        return true;
    });

    public void Repair(string id, bool undo) => Alone("настройка железа", _ =>
    {
        RequireSettings();
        if (Quasar.Engine.JournalError is { } error) throw new InvalidOperationException(error);
        if (Watcher.Now is not null) throw new InvalidOperationException("Перед настройкой железа закройте игру");
        if (Quasar.Mood != QuasarMood.Off || Quasar.Engine.HasLeftovers)
            throw new InvalidOperationException("Сначала погасите квазар и дождитесь возврата настроек");
        if (undo) Repairs.Undo(id); else Repairs.Fix(id);
        return true;
    });

    internal T DiskWork<T>(string what, Func<CancellationToken, T> work) => Alone(what, stop =>
    {
        if (Watcher.Now is not null) throw new InvalidOperationException("Перед поиском или очисткой закройте игру");
        stop.ThrowIfCancellationRequested();
        return work(stop);
    });

    public ScanResult RunScan(Action<ScanProgress> report) => DiskWork("скан дисков", stop =>
    {
        var ignored = Settings.Ignored;
        Scan = null;
        LastMeal = null;
        // Чтение оглавлений порождает гигабайты короткоживущих буферов: возвращаем память системе сразу, а не когда-нибудь.
        try { return Scan = new ScanEngine(Home.At("scratch", ""), f => ignored.Contains(f.Id)).Run(report, stop); }
        finally { Compact(); }
    });

    public static void Compact()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
    }

    public DevourReport Devour(CleanupRequest request, Action<DevourProgress> report) => DiskWork("поглощение", stop =>
    {
        RequireSettings();
        var scan = Scan ?? throw new InvalidOperationException("Сначала нужен скан");
        var chosen = request.Resolve(scan);
        Log.Write($"Подтверждён выбор для скана {scan.At:O}: {string.Join(", ", chosen.Select(f => $"{f.Method}:{f.Id}"))}");
        var meal = new DevourEngine(new Quarantine(Home.Folder, scan.At), scan.At).Run(chosen, report, stop);
        // Съеденное из списка уходит, частично съеденное тоже: точный остаток покажет новый скан.
        var gone = meal.Outcomes.Where(o => o.Files > 0 || o.SkippedCount == 0).Select(o => o.FindingId).ToHashSet();
        Scan = scan with
        {
            Findings = [.. scan.Findings.Where(f => !gone.Contains(f.Id))],
            Drives = [.. scan.Drives.Where(d => meal.Drives.ContainsKey(d.Letter)).Select(d => d with { Free = meal.Drives[d.Letter].After })],
        };
        Log.Write($"Поглощение: освобождено {Say.Size(meal.Freed)}, в карантине {Say.Size(meal.Held)}, находок {meal.Outcomes.Count}, пропущено {meal.Outcomes.Sum(o => o.SkippedCount)} файлов");
        return LastMeal = meal;
    });

    public void Ignore(string id) => Alone("сохранение исключения", _ =>
    {
        if (Scan is not { } scan || !scan.Findings.Any(f => f.Id == id))
            throw new InvalidOperationException("Этой находки уже нет в списке");
        Change(s => s with { Ignored = [.. s.Ignored, id] });
        Scan = scan with { Findings = [.. scan.Findings.Where(f => f.Id != id)] };
        return true;
    });

    /// Замер потребления, пока окно не заняло карту: на фоне собственной сцены покоя уже не увидеть.
    public void NoteRest()
    {
        _quiet = null;
        try { if (Gpu?.Read() is { Load: < MachineReader.Resting } calm) _quiet = calm; }
        catch (NvmlException e) { Log.Write($"Замер покоя: {e.Message}"); }
    }

    // Предварительный замер относится только к первому осмотру. Дальше режим питания и экран могут измениться.
    public MachineFacts Facts() => MachineReader.Read(Gpu, Library(), Interlocked.Exchange(ref _quiet, null));

    public Measurement Measure(Action<string, double> report) => Alone("замеры", stop =>
    {
        if (Watcher.Now is not null) throw new InvalidOperationException("Перед замером закройте игру");
        var m = Bench.Run(Quasar.Mood == QuasarMood.On, report, stop);
        stop.ThrowIfCancellationRequested();
        Measurements.Add(m);
        return m;
    });

    public LatencyReport Xray(int seconds, Action<LatencyReport> report) => Alone("рентген задержек", stop => LatencyXray.Run(seconds, report, stop));

    /// Калибровка помнит о себе на диске: если компьютер на ней повиснет, следующая попытка обойдёт опасную точку.
    public TuneResult Tune(Action<TuneStep> report) => Alone("калибровка видеокарты", stop =>
    {
        RequireSettings();
        if (Quasar.Engine.JournalError is { } error) throw new InvalidOperationException(error);
        if (Gpu is null) throw new InvalidOperationException("Видеокарта NVIDIA не найдена");
        if (Quasar.Mood != QuasarMood.Off) throw new InvalidOperationException("Сначала погасите квазар: он держит частоты под собой");
        if (Watcher.Now is not null) throw new InvalidOperationException("Перед калибровкой закройте игру");
        var memory = new TuneMemory(Home.At("tuning.txt"));
        using var rig = new GpuRig(Gpu);
        var result = Quasar.Engine.Temporary("gpu-clocks", () => GpuClocksStage.Capture(Gpu), () =>
        {
            try
            {
                return new Tuner(rig, memory.Limits).Run(s =>
                {
                    if (s.Ok is null) memory.Trying(s.Core, s.Memory);
                    report(s);
                }, stop);
            }
            finally { memory.Survived(); }
        });
        Change(s =>
        {
            stop.ThrowIfCancellationRequested();
            return s with { Quasar = s.Quasar with { CoreOffset = result.Core, MemoryOffset = result.Memory } };
        });
        Log.Write($"Калибровка: ядро +{result.Core}, память +{result.Memory}, вычисления {result.ComputeGain:P1}, полоса {result.BandwidthGain:P1}, перезапусков {result.Resets}");
        return result;
    });

    public void Dispose()
    {
        lock (_gate) { _closing = true; _busy?.Cancel(); }
        _idle.Wait();
        Quasar.Dispose();
        _idle.Dispose();
        Sensors.Dispose();
        Gpu?.Dispose();
    }
}
