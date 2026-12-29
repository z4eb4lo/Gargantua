using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using Gargantua.Core;

namespace Gargantua;

/// Автозапуск задачей планировщика: обычный автозапуск каждый раз спрашивал бы права администратора.
public static class Autostart
{
    const string Name = "Gargantua";

    public static bool IsOn => Run("/Query", "/TN", Name) == 0;

    /// Запускает задачу прямо сейчас. Свою задачу человек вправе запустить и без прав администратора.
    public static bool Wake() => Run("/Run", "/TN", Name) == 0;

    public static void Set(bool on)
    {
        if (!on) { Run("/Delete", "/TN", Name, "/F"); return; }
        var user = WindowsIdentity.GetCurrent().Name;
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
              <Actions Context="Author"><Exec><Command>{Escape(Environment.ProcessPath!)}</Command><Arguments>--tray</Arguments></Exec></Actions>
            </Task>
            """;
        var file = Home.At("autostart.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try { if (Run("/Create", "/TN", Name, "/XML", file, "/F") != 0) throw new InvalidOperationException("Планировщик Windows не принял задачу"); }
        finally { File.Delete(file); }
    }

    static string Escape(string s) => System.Security.SecurityElement.Escape(s);

    static int Run(params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.StandardOutput.ReadToEndAsync();
        p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return p.ExitCode;
    }
}
