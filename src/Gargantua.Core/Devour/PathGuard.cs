namespace Gargantua.Core.Devour;

/// Последний рубеж перед удалением. Что бы ни решил детектор, сюда утилита не дотянется.
public static class PathGuard
{
    static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string Disk = Windows[..2];
    static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// Нельзя трогать ни саму папку, ни любую, внутри которой она лежит. Содержимое проверяется отдельно.
    static readonly string[] Vital =
    [
        Windows, $@"{Disk}\Program Files", $@"{Disk}\Program Files (x86)", $@"{Disk}\ProgramData", $@"{Disk}\ProgramData\Microsoft", $@"{Disk}\Users", $@"{Disk}\Recovery", $@"{Disk}\Boot", $@"{Disk}\EFI",
        Profile, .. new[]
        {
            "AppData", @"AppData\Local", @"AppData\LocalLow", @"AppData\Roaming", @"AppData\Local\Microsoft", @"AppData\Roaming\Microsoft", @"AppData\Local\Packages", @"AppData\Local\Programs",
            "Documents", "Desktop", "Downloads", "Pictures", "Videos", "Music", "OneDrive", "Saved Games", "source",
        }.Select(p => Path.Combine(Profile, p)),
    ];

    /// Закрыто целиком, вместе со всем содержимым.
    static readonly string[] Sealed =
    [
        .. new[] { ".ssh", ".gnupg", ".aws", ".azure", ".kube", @"AppData\Roaming\Microsoft\Protect", @"AppData\Roaming\Microsoft\Credentials", @"AppData\Local\Microsoft\Credentials" }.Select(p => Path.Combine(Profile, p)),
    ];

    /// Внутри Windows разрешены только эти закоулки.
    static readonly string[] WindowsJunk =
        [@"Temp\", @"SoftwareDistribution\Download\", @"Logs\", @"Minidump\", @"LiveKernelReports\", @"MEMORY.DMP"];

    public static bool Allows(string path)
    {
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        path = path.TrimEnd('\\');
        if (path.Length < 4 || !Path.GetFullPath(path).Equals(path, StringComparison.OrdinalIgnoreCase)) return false;

        if (Vital.Any(v => Inside(v, path)) || Sealed.Any(s => Inside(path, s) || Inside(s, path))) return false;
        if (Inside(path, Windows))
        {
            var inner = path[(Windows.Length + 1)..];
            if (inner.StartsWith(@"Installer\", StringComparison.OrdinalIgnoreCase))
                return inner.Count(c => c == '\\') == 1 && Path.GetExtension(inner).ToLowerInvariant() is ".msi" or ".msp";
            return WindowsJunk.Any(w => inner.StartsWith(w, StringComparison.OrdinalIgnoreCase));
        }

        // Служебные папки NTFS. Корзину можно чистить только внутри конкретного владельца или целиком его папку.
        var top = path[3..].Split('\\')[0];
        if (top.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) || top.Equals("$Extend", StringComparison.OrdinalIgnoreCase)) return false;
        if (path.Length == 3 + top.Length && top.StartsWith("$RECYCLE", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    static bool Inside(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\');
}
