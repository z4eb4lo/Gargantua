using Gargantua.Core.Junk;
using Gargantua.Core.Recorder;

namespace Gargantua.Core.Devour;

/// Последний рубеж перед удалением. Что бы ни решил детектор, сюда утилита не дотянется.
public static class PathGuard
{
#if WINDOWS
    static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string Disk = Windows[..2];
    static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#else
    static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#endif

    /// Нельзя трогать ни саму папку, ни любую, внутри которой она лежит. Содержимое проверяется отдельно.
#if WINDOWS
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
        Home.DefaultFolder, AppContext.BaseDirectory.TrimEnd('\\'), Path.Combine(Disk + @"\Program Files", "Gargantua"),
        .. new[] { ".ssh", ".gnupg", ".aws", ".azure", ".kube", @"AppData\Roaming\Microsoft\Protect", @"AppData\Roaming\Microsoft\Credentials", @"AppData\Local\Microsoft\Credentials" }.Select(p => Path.Combine(Profile, p)),
        .. new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable).OfType<string>().Where(p => p.Length > 3),
    ];

    /// Внутри Windows разрешены только эти закоулки.
    static readonly string[] WindowsJunk =
        [@"Temp\", @"SoftwareDistribution\Download\", @"Logs\", @"Minidump\", @"LiveKernelReports\"];
#else
    /// Системные закоулки: путь проходит дальше, если не накрывает ни один из них целиком.
    static readonly string[] Vital =
    [
        "/usr", "/bin", "/sbin", "/lib", "/lib32", "/lib64", "/etc", "/var/lib", "/opt", "/boot", "/root", "/srv", "/media", "/mnt", "/snap",
        Profile, .. new[] { ".config", ".mozilla" }.Select(p => Path.Combine(Profile, p)),
    ];

    /// Закрыто целиком, вместе со всем содержимым.
    static readonly string[] Sealed =
    [
        Home.DefaultFolder.TrimEnd('\\', '/'), AppContext.BaseDirectory.TrimEnd('\\', '/'), "/opt/Gargantua",
        .. new[] { ".ssh", ".gnupg", ".aws", ".azure", ".kube" }.Select(p => Path.Combine(Profile, p)),
    ];

    /// Внутри /var и /tmp мусор разрешён: логи, краш-дампы, временные папки, кэш пакетов.
    static readonly string[] LinuxJunk = [@"log/", @"crash/", @"tmp/", @"cache/", @"apt/"];
#endif

    static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "OneDrive", "Dropbox", "Google Drive", "iCloudDrive", "Яндекс.Диск",
        "opencode", ".opencode", "Codex", "CodexData", ".codex", "Claude", ".claude", "ClaudeCode",
        ".cursor", ".gemini", ".agents", "AI-Stack", ".lmstudio", ".ollama",
        "WireGuard", "v2rayN", "sing-box", "Clash", "Clash Verge", "Tailscale", "Hiddify",
    };

#if WINDOWS
    internal static bool Local(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        if (path.AsSpan(3).ContainsAny(':', '/', '\0') || path[3..].Split('\\').Any(p => p.Length == 0 || p.EndsWith(' ') || p.EndsWith('.'))) return false;
        return Path.GetFullPath(path).Equals(path, StringComparison.OrdinalIgnoreCase);
    }
#else
    internal static bool Local(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 2 || path[0] != '/') return false;
        if (path.AsSpan(1).ContainsAny('\\', '\0') || path[1..].Split('/').Any(p => p.Length == 0 || p.EndsWith(' ') || p.EndsWith('.'))) return false;
        return Path.GetFullPath(path).Equals(path, StringComparison.Ordinal);
    }
#endif

#if WINDOWS
    internal static bool PrivateArea(string path, string profile)
    {
        if (path.Length < 4) return true;
        var parts = path[3..].Split('\\');
        var top = parts[0];
        if (top.Equals("Users", StringComparison.OrdinalIgnoreCase) && !Inside(path, profile) && !Inside(profile, path)) return true;
        if (top.StartsWith('$') || top.Equals("Windows.old", StringComparison.OrdinalIgnoreCase) ||
            top.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) return true;
        return parts.Any(p => ProtectedNames.Contains(p) || p.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase)
            || p.Contains("vpn", StringComparison.OrdinalIgnoreCase) || p.Contains("proxy", StringComparison.OrdinalIgnoreCase));
    }
#else
    internal static bool PrivateArea(string path, string profile)
    {
        if (path.Length < 2) return true;
        var parts = path[1..].Split('/');
        var top = parts[0];
        // Чужой профиль в /home: не наш, трогать нельзя.
        if (top.Equals("home", StringComparison.Ordinal) && !Inside(path, profile) && !Inside(profile, path)) return true;
        if (top.StartsWith('$') || top is "proc" or "sys" or "dev" or "run" or "lost+found") return true;
        return parts.Any(p => ProtectedNames.Contains(p) || p.Contains("vpn", StringComparison.OrdinalIgnoreCase)
            || p.Contains("proxy", StringComparison.OrdinalIgnoreCase));
    }
#endif

#if WINDOWS
    public static bool Allows(string path)
    {
        if (!Local(path) || PrivateArea(path, Profile)) return false;

        // У отдельного окна диагностики своя папка. Защищаем и её, и штатное хранилище.
        var home = Home.Folder.TrimEnd('\\');
        if (Inside(path, home) || Inside(home, path)) return false;
        if (Vital.Any(v => Inside(v, path)) || Sealed.Any(s => Inside(path, s) || Inside(s, path))) return false;
        if (Inside(path, Windows))
        {
            var inner = path[(Windows.Length + 1)..];
            return inner.Equals("MEMORY.DMP", StringComparison.OrdinalIgnoreCase) || WindowsJunk.Any(w => inner.StartsWith(w, StringComparison.OrdinalIgnoreCase));
        }

        return true;
    }
#else
    public static bool Allows(string path)
    {
        if (!Local(path) || PrivateArea(path, Profile)) return false;

        // У отдельного окна диагностики своя папка. Защищаем и её, и штатное хранилище.
        var home = Home.Folder.TrimEnd('\\', '/');
        if (Inside(path, home) || Inside(home, path)) return false;
        if (Vital.Any(v => Inside(v, path)) || Sealed.Any(s => Inside(path, s) || Inside(s, path))) return false;
        if (Inside(path, "/var"))
        {
            // Из /var разрешены только мусорные углы: логи, краши, временное, кэш пакетов.
            var inner = path[5..];
            return LinuxJunk.Any(w => inner.StartsWith(w, StringComparison.Ordinal));
        }
        return true;
    }
#endif

    internal abstract record Storage;
    internal sealed record Archive(string Folder, string Id) : Storage;
    internal sealed record Portion(string Vault, string Id) : Storage;

    internal static bool AllowsRecorded(Target target, Storage? storage)
    {
        var path = target.Path;
        if (target.Snapshot is not { } entries || !entries.TryGetValue("", out var root)) return false;
        return storage switch
        {
            null => Allows(path) && entries.Keys.All(k => k.Length == 0 || Allows(Path.Combine(path, k))),
            Archive a => !target.IsDir && root is { Size: >= 0, Link: false } && entries.Count == 1 &&
                Local(path) && Local(a.Folder) && SessionStore.ValidId(a.Id) &&
                path.Equals(Path.Combine(a.Folder, a.Id + SessionStore.Suffix), StringComparison.OrdinalIgnoreCase),
            // Старая опись без номеров файлов допускает только восстановление.
            Portion p => p.Id.Length == 55 && HeldAddress(path, p.Vault, p.Id),
            _ => false,
        };
    }

    internal static bool HeldAddress(string path, string vault, string id)
    {
        if (!Local(path) || !Local(vault.TrimEnd('\\', '/')) || id.Length is not (27 or 55) || !id.All(c => char.IsAsciiHexDigit(c) || c == '-')) return false;
#if WINDOWS
        var prefix = Path.Combine(vault, id) + '\\';
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var parts = path[prefix.Length..].Split('\\');
#else
        var prefix = Path.Combine(vault, id) + '/';
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var parts = path[prefix.Length..].Split('/');
#endif
        if (parts.Length != 2 || parts[0].Length < 3 || !parts[0].All(char.IsAsciiDigit) ||
            parts[1].Length < 3 || !parts[1][..3].All(char.IsAsciiDigit)) return false;
        return id.Length == 27 ? parts[1].Length > 4 && parts[1][3] == '-' : parts[1].Length == 3;
    }

    static bool Inside(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\');
}
