using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using Gargantua.Core.Junk;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Quasar.Stages;

/// Осматривает фон: кто есть, кто звучит, кто качает. Общий для ступеней, чтобы не делать работу дважды.
public sealed partial class BackgroundScout(int ownPid, Func<ProcessInfo, bool>? isGame = null)
{
    const long BusyPerSecond = 1 << 20;
    const double DrawingLoad = 12;

    readonly Lock _gate = new();
    readonly ConcurrentDictionary<string, string> _titles = new(StringComparer.OrdinalIgnoreCase);
    (long At, List<ProcessInfo> All)? _before;
    (long At, IReadOnlyList<ProcessInfo> All, IReadOnlyDictionary<int, Sentence> Verdicts)? _seen;

    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out int process);

    public int OwnPid => ownPid;

    public static int FrontPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        return id;
    }

    public (IReadOnlyList<ProcessInfo> All, IReadOnlyDictionary<int, Sentence> Verdicts) Look(Ignition x)
    {
        lock (_gate)
        {
            var now = Environment.TickCount64;
            if (_seen is { } s && now - s.At < 1500) return (s.All, s.Verdicts);

            if (_before is null || now - _before.Value.At > 60_000)
            {
                _before = (now, ProcessList.Snapshot());
                Thread.Sleep(400);
                now = Environment.TickCount64;
            }
            var all = ProcessList.Snapshot();
            var old = _before.Value.All.ToDictionary(p => p.Id);
            var seconds = Math.Max(0.1, (now - _before.Value.At) / 1000.0);
            var busy = all.Where(p => old.TryGetValue(p.Id, out var o) && o.StartTicks == p.StartTicks && (p.IoBytes - o.IoBytes) / seconds > BusyPerSecond).Select(p => p.Id).ToHashSet();
            _before = (now, all);

            var verdicts = BackgroundPolicy.Judge(all, new(x.GamePid, ownPid, FrontPid(), AudioSessions.Active(), busy, x.Settings.Fates)
            {
                Games = isGame is null ? new HashSet<int>() : all.Where(isGame).Select(p => p.Id).ToHashSet(),
                Drawing = x.GamePid == 0 ? WhoDraws() : new HashSet<int>(),
            });
            _seen = (Environment.TickCount64, all, verdicts);
            return (all, verdicts);
        }
    }

    Counter? _engines;

    /// Кто заметно нагружает 3D-блок видеокарты. Имена счётчиков начинаются с «pid_1234_».
    HashSet<int> WhoDraws()
    {
        if (_engines is null) { _engines = new(@"\GPU Engine(*engtype_3D)\Utilization Percentage"); Thread.Sleep(500); }
        return [.. _engines.NextAll().Where(e => e.Value > DrawingLoad).Select(e => e.Key.Split('_')).Where(k => k.Length > 1 && int.TryParse(k[1], out _)).Select(k => int.Parse(k[1]))];
    }

    /// «Google Chrome» вместо «chrome».
    public string TitleOf(ProcessInfo p) => _titles.GetOrAdd(p.ShortName, name =>
    {
        try
        {
            if (ProcessList.PathOf(p.Id) is { } path && File.Exists(path) && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 1 and < 40 } text) return text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return name;
    });
}

/// Весь фон ютится на одном ядре, остальные достаются игре.
public sealed class ConfineStage(BackgroundScout scout) : ILiveStage
{
    readonly Dictionary<int, long> _held = [];

    public string Id => "confine";
    public string Title => "Изоляция фона";
    public string About => "Собирает фоновые программы на одном физическом ядре и понижает им приоритет процессора и диска. Остальные ядра целиком у игры.";

    static readonly Lazy<(uint[] Sets, int Cores, int Threads)> Corner = new(() =>
    {
        var all = ProcessControl.CpuSets();
        var cores = all.GroupBy(s => s.Core).OrderBy(g => g.Key).ToArray();
        // На 4 ядрах и меньше отнимать у системы нечего.
        return cores.Length < 5 ? ([], cores.Length, all.Length) : ([.. cores[^1].Select(s => s.Id)], cores.Length, all.Length);
    });

    public Plan Prepare(Ignition x)
    {
        if (Corner.Value.Sets.Length == 0) return Plan.Skip("мало ядер, делить нечего");
        _held.Clear();
        var fresh = Collect(x);
        return fresh.Count == 0 ? Plan.Skip("фона нет") : Plan.With(JsonSerializer.Serialize(fresh));
    }

    List<ProcessControl.Manners> Collect(Ignition x)
    {
        var (all, verdicts) = scout.Look(x);
        var list = new List<ProcessControl.Manners>();
        foreach (var p in all)
        {
            if (_held.TryGetValue(p.Id, out var start) && start == p.StartTicks) continue;
            // Замораживаемые тоже прижаты: при Alt+Tab они оживают, но не толкаются с игрой.
            if (p.Id != scout.OwnPid && verdicts[p.Id].Fate == Fate.Leave) continue;
            if (ProcessControl.Inspect(p) is { } was) list.Add(was);
        }
        return list;
    }

    int Press(IEnumerable<ProcessControl.Manners> list)
    {
        var done = 0;
        foreach (var m in list)
        {
            if (ProcessControl.Confine(m.Id, Corner.Value.Sets)) done++;
            _held[m.Id] = m.Start;
        }
        return done;
    }

    public string Apply(Ignition x, string snapshot)
    {
        var done = Press(Parse(snapshot));
        var (sets, cores, threads) = Corner.Value;
        return $"{Say.Count(done, "процесс", "процесса", "процессов")} на {sets.Length} из {threads} потоков, игре {Say.Count(cores - 1, "ядро", "ядра", "ядер")}";
    }

    public string? Tick(Ignition x, string snapshot)
    {
        var fresh = Collect(x);
        if (fresh.Count == 0) return null;
        Press(fresh);
        return JsonSerializer.Serialize(Parse(snapshot).Concat(fresh));
    }

    public void Focus(bool gameInFront) { }

    public void Revert(string snapshot)
    {
        var alive = ProcessList.Snapshot().ToDictionary(p => p.Id, p => p.StartTicks);
        foreach (var m in Parse(snapshot))
            if (alive.TryGetValue(m.Id, out var start) && start == m.Start) ProcessControl.Restore(m);
        _held.Clear();
    }

    static List<ProcessControl.Manners> Parse(string snapshot) => JsonSerializer.Deserialize<List<ProcessControl.Manners>>(snapshot) ?? [];
}

/// Останавливает тяжёлые молчащие программы, пока игра на переднем плане. При Alt+Tab они оживают раньше, чем появится окно.
public sealed class FreezeStage(BackgroundScout scout) : ILiveStage
{
    readonly Lock _gate = new();
    readonly Dictionary<int, (ProcessControl.Ice Ice, long Start)> _ice = [];
    bool _front;

    public string Id => "freeze";
    public string Title => "Заморозка";
    public string About => "Останавливает тяжёлые молчащие программы, пока игра перед глазами. Свернёте игру, и они оживут мгновенно. Музыку, загрузки, VPN и ИИ-агентов не трогает.";

    public Plan Prepare(Ignition x)
    {
        var (all, verdicts) = scout.Look(x);
        var names = all.Where(p => verdicts[p.Id].Fate == Fate.Freeze).Select(p => p.Name).Distinct().ToArray();
        return names.Length == 0 ? Plan.Skip("тяжёлых молчащих программ нет") : Plan.With(JsonSerializer.Serialize(names));
    }

    public string Apply(Ignition x, string snapshot)
    {
        var (all, verdicts) = scout.Look(x);
        lock (_gate)
        {
            _front = x.GamePid != 0 && BackgroundScout.FrontPid() == x.GamePid;
            var taken = Take(all, verdicts);
            if (_front) FreezeAll();
            if (_ice.Count == 0) throw new InvalidOperationException("Windows не дала доступ к программам");
            var titles = taken.GroupBy(scout.TitleOf).OrderByDescending(g => g.Sum(p => p.PrivateBytes)).Select(g => g.Key).Take(3);
            return $"{string.Join(", ", titles)}: {Say.Size(taken.Sum(p => p.PrivateBytes))}" + (_front ? "" : ", замёрзнут вместе с выходом игры на экран");
        }
    }

    List<ProcessInfo> Take(IReadOnlyList<ProcessInfo> all, IReadOnlyDictionary<int, Sentence> verdicts)
    {
        var taken = new List<ProcessInfo>();
        foreach (var p in all.Where(p => verdicts[p.Id].Fate == Fate.Freeze))
        {
            if (_ice.TryGetValue(p.Id, out var known))
            {
                if (known.Start == p.StartTicks) continue;
                known.Ice.Dispose();
                _ice.Remove(p.Id);
            }
            if (ProcessControl.Ice.Take(p.Id) is not { } ice) continue;
            _ice[p.Id] = (ice, p.StartTicks);
            taken.Add(p);
        }
        return taken;
    }

    public string? Tick(Ignition x, string snapshot)
    {
        if (_front) return null; // пока всё стоит, новым программам взяться неоткуда
        var (all, verdicts) = scout.Look(x);
        lock (_gate)
        {
            var alive = all.ToDictionary(p => p.Id, p => p.StartTicks);
            foreach (var (id, (ice, start)) in _ice.ToArray())
                if (!alive.TryGetValue(id, out var now) || now != start || verdicts[id].Fate != Fate.Freeze) { ice.Dispose(); _ice.Remove(id); }
            Take(all, verdicts);
        }
        return null;
    }

    public void Focus(bool gameInFront)
    {
        lock (_gate)
        {
            _front = gameInFront;
            if (gameInFront) FreezeAll();
            else foreach (var (ice, _) in _ice.Values) ice.Thaw();
        }
    }

    void FreezeAll()
    {
        const long lowMemory = 8L << 30;
        var tight = Memory.Read().Available < lowMemory;
        foreach (var (id, (ice, _)) in _ice)
            if (ice.Freeze() && tight) ProcessControl.Trim(id);
    }

    public void Revert(string snapshot)
    {
        lock (_gate)
        {
            _front = false;
            foreach (var (ice, _) in _ice.Values) ice.Dispose();
            _ice.Clear();
        }
    }
}

/// На время игры ставит на паузу поиск и обновления Windows.
public sealed class ServicesStage : IStage
{
    static readonly (string Name, string Title)[] Pausable = [("WSearch", "поиск"), ("UsoSvc", "планировщик обновлений"), ("wuauserv", "Центр обновления")];
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(12);

    public string Id => "services";
    public string Title => "Пауза служб";
    public string About => "Индексатор и обновления Windows ждут конца игры: им нечего делать на диске и процессоре посреди боя.";

    public Plan Prepare(Ignition x)
    {
        var running = Pausable.Where(s => Status(s.Name) == ServiceControllerStatus.Running).Select(s => s.Name).ToArray();
        return running.Length == 0 ? Plan.Skip("и так не работают") : Plan.With(JsonSerializer.Serialize(running));
    }

    public string Apply(Ignition x, string snapshot)
    {
        var stopped = new List<string>();
        foreach (var name in Parse(snapshot))
            try
            {
                using var s = new ServiceController(name);
                if (!s.CanStop) continue;
                s.Stop();
                s.WaitForStatus(ServiceControllerStatus.Stopped, Patience);
                stopped.Add(Pausable.First(p => p.Name == name).Title);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException) { Log.Write($"Служба {name} не остановилась: {e.Message}"); }
        return stopped.Count > 0 ? $"спят: {string.Join(", ", stopped)}" : throw new InvalidOperationException("службы не поддались");
    }

    public void Revert(string snapshot)
    {
        foreach (var name in Parse(snapshot))
            try
            {
                using var s = new ServiceController(name);
                if (s.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending) continue;
                if (s.Status == ServiceControllerStatus.StopPending) s.WaitForStatus(ServiceControllerStatus.Stopped, Patience);
                s.Start();
            }
            catch (InvalidOperationException e) { Log.Write($"Служба {name} не запустилась обратно: {e.Message}"); }
    }

    static ServiceControllerStatus? Status(string name)
    {
        try { using var s = new ServiceController(name); return s.Status; }
        catch (InvalidOperationException) { return null; }
    }

    static string[] Parse(string snapshot) => JsonSerializer.Deserialize<string[]>(snapshot) ?? [];
}
