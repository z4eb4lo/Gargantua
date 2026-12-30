using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Gargantua.Core;
using Gargantua.Core.Platform;

namespace Gargantua;

/// Ключи запуска. --tray: без окна, --quit: попросить работающую программу закрыться. Остальные нужны только для разработки: без них интерфейс берётся из самого файла, отладка закрыта, а Genshin настоящий.
public sealed record Options(bool Tray, string? Ui, int DebugPort, string? StandIn)
{
    public static Options Parse(string[] args)
    {
        string? After(string key) => Array.IndexOf(args, key) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        return new(args.Contains("--tray"), After("--ui"), int.TryParse(After("--debug-port"), out var port) ? port : 0, After("--play"));
    }
}

static partial class Program
{
    const string ShowSignal = @"Local\Gargantua-Show", QuitSignal = @"Local\Gargantua-Quit";

    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterApplicationRestart(string arguments, uint flags);

    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string id);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int process);

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--quit")) { Knock(QuitSignal); return; }
        if (Knock(ShowSignal)) return; // уже работаем: просто показать окно
        if (!Environment.IsPrivilegedProcess) { Elevate(args); return; }

        using var once = new Mutex(true, @"Local\Gargantua", out var first);
        if (!first) return;
        using EventWaitHandle show = Doorbell(ShowSignal), quit = Doorbell(QuitSignal);

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Необработанная ошибка: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write($"Ошибка в фоне: {e.Exception}"); e.SetObserved(); };
        Application.ThreadException += (_, e) => Log.Write($"Ошибка окна: {e.Exception}");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        ApplicationConfiguration.Initialize();
        SetCurrentProcessExplicitAppUserModelID("Gargantua");
        // Если упадём с зажжённым квазаром, Windows поднимет нас заново, и журнал вернёт всё на место.
        RegisterApplicationRestart("--tray", 0);
        Seal(Home.Folder);

        var options = Options.Parse(args);
        using var agent = new Agent(options.StandIn);
        using var app = new Shell(agent, options);
        RegisteredWaitHandle On(EventWaitHandle bell, Action act) => ThreadPool.RegisterWaitForSingleObject(bell, (_, _) => app.Post(act), null, Timeout.Infinite, false);
        var (shown, asked) = (On(show, app.ShowWindow), On(quit, app.Quit));
        agent.Start();
        if (!options.Tray) app.ShowWindow();
        Application.Run(app);
        shown.Unregister(null);
        asked.Unregister(null);
    }

    /// Работающий экземпляр слышит звонок даже из программы без прав администратора.
    static EventWaitHandle Doorbell(string name)
    {
        var access = new EventWaitHandleSecurity();
        access.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out _, access);
    }

    static bool Knock(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var bell)) return false;
        const int anyone = -1;
        AllowSetForegroundWindow(anyone);
        using (bell) bell.Set();
        return true;
    }

    /// Прав нет. Если включён автозапуск, агента поднимет планировщик, и Windows ни о чём не спросит.
    static void Elevate(string[] args)
    {
        if (args.Length == 0 && Autostart.Wake())
            for (var i = 0; i < 60; i++)
            {
                Thread.Sleep(150);
                if (Knock(ShowSignal)) return;
            }
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
        catch (Win32Exception) { } // человек отказал в правах
    }

    /// Не вышло закрыть папку: работаем дальше, но честно пишем об этом в журнал.
    static void Seal(string folder)
    {
        try { FolderRights.Seal(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException) { Log.Write($"Права на свою папку: {e.Message}"); }
    }
}