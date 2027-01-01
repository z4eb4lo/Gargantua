#if WINDOWS
using System.Security.Principal;
using System.Xml.Linq;
#endif
using Gargantua.Core;

namespace Gargantua;

#if WINDOWS
/// Автозапуск задачей планировщика: обычный автозапуск каждый раз спрашивал бы права администратора.
public static class Autostart
{
    static LogonTask Open()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        scheduler.Connect();
        return new((object)scheduler.GetFolder(@"\"), Environment.ProcessPath!);
    }

    public static bool IsOn => Try(task => task.Enabled);
    public static bool Wake() => Try(task => task.Wake());
    public static void Set(bool on) => Open().Set(on);

    static bool Try(Func<LogonTask, bool> read)
    {
        try { return read(Open()); }
        catch (Exception e) { Log.Write($"Планировщик: {e.Message}"); return false; }
    }
}

internal sealed class LogonTask(dynamic folder, string exe)
{
    const string Name = "Gargantua";
    enum State { Foreign, Off, On }

    dynamic? Find()
    {
        try { return folder.GetTask(Name); }
        catch (FileNotFoundException) { return null; }
    }

    // Существование задачи ещё не означает, что это наш автозапуск или что он включён.
    State Inspect(string xml)
    {
        var root = XElement.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var actions = root.Element(ns + "Actions")?.Elements().ToArray();
        var triggers = root.Element(ns + "Triggers")?.Elements().ToArray();
        var principal = root.Element(ns + "Principals")?.Element(ns + "Principal");
        using var identity = WindowsIdentity.GetCurrent();
        bool Mine(XElement? node) => node?.Element(ns + "UserId")?.Value is { } id
            && (id == identity.User?.Value || id.Equals(identity.Name, StringComparison.OrdinalIgnoreCase));
        if (actions is not [var action] || action.Name != ns + "Exec"
            || !string.Equals((string?)action.Element(ns + "Command"), exe, StringComparison.OrdinalIgnoreCase)
            || (string?)action.Element(ns + "Arguments") != "--tray"
            || triggers is not [var trigger] || trigger.Name != ns + "LogonTrigger"
            || !Mine(trigger) || !Mine(principal)) return State.Foreign;

        return (bool?)root.Element(ns + "Settings")?.Element(ns + "Enabled") == false
            || (bool?)trigger.Element(ns + "Enabled") == false ? State.Off : State.On;
    }

    public bool Enabled => Find() is { } task && Inspect((string)task.Xml) == State.On;

    /// Запускает задачу прямо сейчас. Свою задачу человек вправе запустить и без прав администратора.
    public bool Wake()
    {
        var task = Find();
        if (task is null || Inspect((string)task.Xml) != State.On) return false;
        task.Run(null);
        return true;
    }

    public void Set(bool on)
    {
        var task = Find();
        if (task is not null && Inspect((string)task.Xml) == State.Foreign)
            throw new InvalidOperationException("В планировщике уже есть другая задача Gargantua. Оставил её без изменений.");
        if (!on)
        {
            if (task is not null) folder.DeleteTask(Name, 0);
            return;
        }
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!.Value;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Гаргантюа ждёт запуска игры, чтобы зажечь квазар.</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{Escape(user)}</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{Escape(exe)}</Command><Arguments>--tray</Arguments></Exec></Actions>
            </Task>
            """;
        const int create = 2, update = 4, interactive = 3;
        folder.RegisterTask(Name, xml, task is null ? create : update, user, null, interactive, null);
    }

    static string Escape(string s) => System.Security.SecurityElement.Escape(s);
}
#else
/// Автозапуск .desktop-файлом: рабочий стол сам запускает программу при входе.
public static class Autostart
{
    static string DesktopFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "autostart", "gargantua.desktop");

    public static bool IsOn
    {
        get
        {
            try { return File.Exists(DesktopFile) && !File.ReadAllText(DesktopFile).Contains("Hidden=true"); }
            catch (Exception e) { Log.Write($"Автозапуск: {e.Message}"); return false; }
        }
    }

    /// На Linux нет планировщика: запуск из трея равен запуску при входе, отдельно «разбудить» нечего.
    public static bool Wake() => true;

    public static void Set(bool on)
    {
        try
        {
            if (!on) { File.Delete(DesktopFile); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(DesktopFile)!);
            File.WriteAllText(DesktopFile, $"""
                [Desktop Entry]
                Type=Application
                Name=Гаргантюа
                Comment=Гаргантюа ждёт запуска игры, чтобы зажечь квазар.
                Exec={Environment.ProcessPath} --tray
                Icon=drive-harddisk
                Categories=Utility;System;
                X-GNOME-Autostart-enabled=true
                """);
        }
        catch (Exception e) { Log.Write($"Автозапуск: {e.Message}"); throw; }
    }
}
#endif
