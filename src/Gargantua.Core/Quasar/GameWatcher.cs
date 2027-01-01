using System.Runtime.InteropServices;
using Gargantua.Core.Junk;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Quasar;

public sealed record Running(Game Game, int Pid, long Start);

/// Замечает запуск, выход и сворачивание игры. Процесс игры не открывает: хватает общего списка процессов Windows.
public sealed unsafe partial class GameWatcher : IDisposable
{
    const long Grown = 150L << 20;
    static readonly string[] Helpers = ["crash", "launcher", "redist", "setup", "unins", "helper", "report", "anticheat", "protected", "beservice", "cef", "webengine", "overlay", "updater", "dxweb", "steamservice", "unitycrash"];

    readonly Func<IReadOnlyList<Game>> _library;
    readonly Dictionary<(int, long), string?> _paths = [];
    readonly CancellationTokenSource _stop = new();
    readonly Thread _poll, _hook;
#if WINDOWS
    uint _hookThread;
#endif
    volatile Running? _now;
    bool _front;

    public Running? Now => _now;

    /// Все события приходят по очереди из одного потока, кроме Focus: он срабатывает мгновенно.
    public event Action<Running>? Started;
    public event Action<Running>? Stopped;
    public event Action<bool>? Focus;
    public event Action? Beat;

    public GameWatcher(Func<IReadOnlyList<Game>> library)
    {
        _library = library;
        _poll = new(Poll) { IsBackground = true, Name = "Наблюдатель" };
        _hook = new(Hook) { IsBackground = true, Name = "Фокус", Priority = ThreadPriority.AboveNormal };
    }

    public void Start() { _poll.Start(); _hook.Start(); }

    /// Чистый поиск игры в списке процессов. Сеанс 0 совпадает только с процессами без сеанса.
    public static Running? Match(IReadOnlyList<ProcessInfo> all, IReadOnlyList<Game> games, Func<ProcessInfo, string?> pathOf, int session)
    {
        if (session < 0) return null;
        static bool InSession(ProcessInfo p, int session) => p.Session == session;
        foreach (var g in games.Where(g => g.Processes.Length > 0))
            foreach (var p in all.Where(p => InSession(p, session) && g.Processes.Contains(p.Name, StringComparer.OrdinalIgnoreCase)))
                if (pathOf(p) is { } path && (g.Source == "Riot" ? ScanContext.IsUnder(path, g.Folder) :
                    path.Equals(Path.Combine([g.Folder, .. (g.LaunchExecutable ?? p.Name).Split(['\\', '/'])]), StringComparison.OrdinalIgnoreCase)))
                    return new(g, p.Id, p.StartTicks);

        foreach (var p in all.Where(p => p.PrivateBytes >= Grown && InSession(p, session)).OrderByDescending(p => p.PrivateBytes))
            if (!Helpers.Any(h => p.Name.Contains(h, StringComparison.OrdinalIgnoreCase)) && pathOf(p) is { } path &&
                games.FirstOrDefault(g => g.Processes.Length == 0 && ScanContext.IsUnder(path, g.Folder)) is { } game) return new(game, p.Id, p.StartTicks);
        return null;
    }

    string? PathOf(ProcessInfo p)
    {
        lock (_paths)
        {
            if (_paths.TryGetValue((p.Id, p.StartTicks), out var known)) return known;
            if (ProcessList.PathOf(p.Id) is not { } path) return null;
            return _paths[(p.Id, p.StartTicks)] = path;
        }
    }

    void Poll()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { Observe(ProcessList.Snapshot()); }
            catch (Exception e) { Log.Write($"Наблюдатель за играми: {e}"); }
            _stop.Token.WaitHandle.WaitOne(1500);
        }
    }

    internal void Observe(IReadOnlyList<ProcessInfo> all)
    {
        if (_now is { } running)
        {
            if (all.Any(p => p.Id == running.Pid && p.StartTicks == running.Start)) { Beat?.Invoke(); return; }
            _now = null;
            _front = false;
            Stopped?.Invoke(running);
        }
        if (Match(all, _library(), p => p.Path ?? PathOf(p), WindowsSession.Id) is { } found)
        {
            _now = found;
            Started?.Invoke(found);
            Notice(Stages.BackgroundScout.FrontPid());
        }
        else Beat?.Invoke();

        if (_paths.Count > 2000)
            lock (_paths)
            {
                var alive = all.Select(p => (p.Id, p.StartTicks)).ToHashSet();
                foreach (var key in _paths.Keys.Where(k => !alive.Contains(k)).ToArray()) _paths.Remove(key);
            }
    }

    void Notice(int pid)
    {
        if (_now is not { } g) return;
        var front = pid == g.Pid;
        if (front == _front) return;
        _front = front;
        Focus?.Invoke(front);
    }

    // ---- мгновенная реакция на смену активного окна

#if WINDOWS
    [StructLayout(LayoutKind.Sequential)] struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; }

    [LibraryImport("user32")] private static partial nint SetWinEventHook(uint min, uint max, nint module, delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> handler, uint process, uint thread, uint flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWinEvent(nint hook);
    [LibraryImport("user32", EntryPoint = "GetMessageW")] private static partial int GetMessage(Message* message, nint window, uint min, uint max);
    [LibraryImport("user32", EntryPoint = "PostThreadMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostThreadMessage(uint thread, uint message, nint w, nint l);
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out int process);
    [LibraryImport("kernel32")] private static partial uint GetCurrentThreadId();

    static GameWatcher? _me;

    void Hook()
    {
        _me = this;
        _hookThread = GetCurrentThreadId();
        const uint foreground = 3;
        var hook = SetWinEventHook(foreground, foreground, 0, &OnForeground, 0, 0, 0);
        Message m;
        while (GetMessage(&m, 0, 0, 0) > 0) { }
        UnhookWinEvent(hook);
    }

    [UnmanagedCallersOnly]
    static void OnForeground(nint hook, uint e, nint window, int item, int child, uint thread, uint time)
    {
        GetWindowThreadProcessId(window, out var pid);
        try { _me?.Notice(pid); }
        catch (Exception x) { Log.Write($"Смена окна: {x}"); }
    }
#else
    // На Linux хука смены окна нет: активное окно спрашиваем у xdotool, пока он есть. Без него фокус всегда «не в игре».
    void Hook()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { Notice(Stages.BackgroundScout.FrontPid()); }
            catch (Exception x) { Log.Write($"Смена окна: {x}"); }
            _stop.Token.WaitHandle.WaitOne(300);
        }
    }
#endif

    public void Dispose()
    {
        _stop.Cancel();
#if WINDOWS
        const uint quit = 0x12;
        if (_hookThread != 0) PostThreadMessage(_hookThread, quit, 0, 0);
#endif
        if (_poll.IsAlive) _poll.Join(2000);
    }
}
