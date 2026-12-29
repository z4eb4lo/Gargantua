using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Gargantua.Core;

namespace Gargantua;

/// Ключи запуска. Ui и DebugPort нужны только для разработки: без них интерфейс берётся из самого файла, а отладка закрыта.
public sealed record Options(bool Tray, string? Ui, int DebugPort)
{
    public static Options Parse(string[] args)
    {
        string? After(string key) => Array.IndexOf(args, key) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        return new(args.Contains("--tray"), After("--ui"), int.TryParse(After("--debug-port"), out var port) ? port : 0);
    }
}

static partial class Program
{
    const string ShowSignal = @"Local\Gargantua-Show";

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
        if (Knock()) return; // уже работаем: просто показать окно
        if (!Environment.IsPrivilegedProcess) { Elevate(args); return; }

        using var once = new Mutex(true, @"Local\Gargantua", out var first);
        if (!first) return;
        using var show = Doorbell();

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
        using var agent = new Agent();
        using var app = new Shell(agent, options);
        var wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Post(app.ShowWindow), null, Timeout.Infinite, false);
        agent.Start();
        if (!options.Tray) app.ShowWindow();
        Application.Run(app);
        wait.Unregister(null);
    }

    /// Работающий экземпляр слышит звонок даже из программы без прав администратора.
    static EventWaitHandle Doorbell()
    {
        var access = new EventWaitHandleSecurity();
        access.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, ShowSignal, out _, access);
    }

    static bool Knock()
    {
        if (!EventWaitHandle.TryOpenExisting(ShowSignal, out var bell)) return false;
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
                if (Knock()) return;
            }
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
        catch (Win32Exception) { } // человек отказал в правах
    }

    /// Программа работает с правами администратора и верит своим журналам, поэтому писать в её папку может только администратор.
    static void Seal(string folder)
    {
        try
        {
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var rights = new DirectorySecurity();
            rights.SetOwner(admins);
            rights.SetAccessRuleProtection(true, false);
            const InheritanceFlags down = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var sid in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                rights.AddAccessRule(new(sid, FileSystemRights.FullControl, down, PropagationFlags.None, AccessControlType.Allow));
            rights.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadAndExecute, down, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(folder);
            new DirectoryInfo(folder).SetAccessControl(rights);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException) { Log.Write($"Права на свою папку: {e.Message}"); }
    }
}
