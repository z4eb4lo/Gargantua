using System.Text.Json;
using System.Text.RegularExpressions;
using Gargantua.Core.Devour;
using Microsoft.Win32;

namespace Gargantua.Core.Quasar;

/// Id: устойчивое имя игры в настройках. Processes: имена процессов, по которым узнаём запуск.
public sealed record Game(string Id, string Name, string Folder, string[] Processes, string Source)
{
    internal string? LaunchExecutable { get; init; }
}

/// Находит установленные игры по следам лаунчеров.
public static partial class GameLibrary
{
    [GeneratedRegex("\"(?<k>appid|name|installdir|path)\"\\s+\"(?<v>[^\"]*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex Vdf();

    /// Игры HoYoverse: ключ реестра HoYoPlay, имя, процессы.
    static readonly (string Key, string Id, string Name, string[] Exe)[] Hoyo =
    [
        ("hk4e_global", "genshin", "Genshin Impact", ["GenshinImpact.exe", "YuanShen.exe"]),
        ("hkrpg_global", "starrail", "Honkai: Star Rail", ["StarRail.exe"]),
        ("nap_global", "zzz", "Zenless Zone Zero", ["ZenlessZoneZero.exe"]),
        ("bh3_global", "honkai3", "Honkai Impact 3rd", ["BH3.exe"]),
    ];

    /// Не игры, хотя и лежат в Steam.
    static readonly HashSet<string> Tools = new(StringComparer.OrdinalIgnoreCase) { "228980", "365670", "431960", "1070560", "1391110", "1628350", "993090" };
    static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    static bool Component(string value) => !string.IsNullOrWhiteSpace(value) && !value.EndsWith('.') && !value.EndsWith(' ')
        && value.IndexOfAny(Invalid) < 0;

    static string? LocalFolder(string path)
    {
#if WINDOWS
        var folder = path.Replace('/', '\\').TrimEnd('\\');
        return PathGuard.Local(folder) ? folder : null;
#else
        // POSIX: абсолютный путь без «..» и пустых звеньев; Path.GetFullPath сам свернёт多余的 «//» и «./».
        var folder = path.TrimEnd('/');
        return folder.Length > 1 && folder[0] == '/' && !folder.Contains("//") &&
            folder.Split('/').Skip(1).All(p => p.Length > 0 && !p.EndsWith('.') && !p.EndsWith(' ')) &&
            Path.GetFullPath(folder).Equals(folder, StringComparison.Ordinal) ? folder : null;
#endif
    }

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    static string? Read(string file)
    {
        try { return new FileInfo(file) is { Exists: true, Length: < 4 << 20 } ? File.ReadAllText(file) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static string[] Files(string folder, string mask)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, mask) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static List<Game> Find()
    {
        var games = new List<Game>();
        foreach (var source in new Func<IEnumerable<Game>>[] { FromHoyo, FromSteam, FromRiot, FromEpic, FromRoblox })
            try { games.AddRange(source()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException) { }
        return [.. games.DistinctBy(g => g.Folder.ToUpperInvariant())];
    }

    static IEnumerable<Game> FromHoyo()
    {
#if WINDOWS
        foreach (var (key, id, name, exe) in Hoyo)
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"Software\Cognosphere\HYP\1_1\{key}");
            if (k?.GetValue("GameInstallPath") is string folder && exe.Any(e => File.Exists(Path.Combine(folder, e))))
                yield return new(id, name, Path.GetFullPath(folder), exe, "HoYoPlay");
        }
#else
        // Linux: HoYoPlay раскладывает игры в ~/.local/share/HoYoPlay/games или /opt/HoYoPlay, каждая — со своим game.json.
        foreach (var games in new[] { Path.Combine(Home, ".local", "share", "HoYoPlay", "games"), "/opt/HoYoPlay/games" })
        {
            if (!Directory.Exists(games)) continue;
            foreach (var game in Directory.EnumerateDirectories(games))
            {
                if (Read(Path.Combine(game, "game.json")) is not { } text) continue;
                using var json = JsonDocument.Parse(text);
                var r = json.RootElement;
                if (r.ValueKind != JsonValueKind.Object) continue;
                string Text(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                if (Text("install_path") is not { } path || LocalFolder(path) is not { } folder || Text("dispense_name") is not { } launch) continue;
                var exe = launch + ".exe";
                if (!File.Exists(Path.Combine(folder, exe))) continue;
                yield return new($"hoyo-{Path.GetFileName(game)}", Text("game_name") is { Length: > 0 } name ? name : Path.GetFileName(game), folder, [exe], "HoYoPlay");
            }
        }
#endif
    }

    static IEnumerable<Game> FromSteam()
    {
#if WINDOWS
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return k?.GetValue("SteamPath") is string steam ? SteamGames(steam) : [];
#else
        // Linux: Steam по умолчанию живёт в ~/.local/share/Steam, дополнительные библиотеки — в его libraryfolders.vdf.
        return SteamGames(Path.Combine(Home, ".local", "share", "Steam"));
#endif
    }

    internal static IEnumerable<Game> SteamGames(string steam)
    {
        if (LocalFolder(steam) is not { } root) yield break;
        var index = Read(Path.Combine(root, "steamapps", "libraryfolders.vdf"));
        var libraries = Vdf().Matches(index ?? "").Where(m => m.Groups["k"].Value.Equals("path", StringComparison.OrdinalIgnoreCase))
            .Select(m => LocalFolder(m.Groups["v"].Value.Replace(@"\\", @"\"))).OfType<string>()
            .Append(root).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraries)
        {
            var apps = Path.Combine(library, "steamapps");
            foreach (var manifest in Files(apps, "appmanifest_*.acf"))
            {
                if (SteamManifest(manifest, Read(manifest)) is not { Id: { } id } game || Tools.Contains(id)) continue;
                var folder = Path.Combine(apps, "common", game.Dir);
                if (Directory.Exists(folder)) yield return new($"steam-{id}", game.Name, folder, [], "Steam");
            }
        }
    }

    // Без номера можно защитить папку от очистки, но нельзя включать профиль по имени файла.
    internal static (string? Id, string Dir, string Name)? SteamManifest(string path, string? text)
    {
        string? id = null, dir = null, name = null;
        foreach (Match m in Vdf().Matches(text ?? ""))
        {
            var value = m.Groups["v"].Value;
            switch (m.Groups["k"].Value.ToLowerInvariant())
            {
                case "appid":
                    if (id is not null || !uint.TryParse(value, out var n) || n == 0 || value != n.ToString()
                        || !Path.GetFileName(path).Equals($"appmanifest_{value}.acf", StringComparison.OrdinalIgnoreCase)) return null;
                    id = value;
                    break;
                case "installdir":
                    if (dir is not null || !Component(value)) return null;
                    dir = value;
                    break;
                case "name": name ??= value; break;
            }
        }
        return dir is null ? null : (id, dir, string.IsNullOrWhiteSpace(name) ? dir : name);
    }

    static IEnumerable<Game> FromRiot()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var root = Path.Combine(drive.Name, "Riot Games");
            if (!Directory.Exists(root)) continue;
            foreach (var (dir, id, name, exe) in new[]
                     {
                         ("VALORANT", "valorant", "VALORANT", "VALORANT-Win64-Shipping.exe"),
                         ("League of Legends", "lol", "League of Legends", "League of Legends.exe"),
                     })
                if (Directory.Exists(Path.Combine(root, dir))) yield return new(id, name, Path.Combine(root, dir), [exe], "Riot");
        }
    }

    static IEnumerable<Game> FromEpic()
    {
#if WINDOWS
        return EpicGames(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests"));
#else
        // Linux: Epic ставится в /opt/Epic; манифесты — рядом с launcher'ом или в конфиге legendary/heroic.
        return EpicGames(Path.Combine("/opt/Epic", "Manifests"));
#endif
    }

    internal static IEnumerable<Game> EpicGames(string dir)
    {
        foreach (var file in Files(dir, "*.item"))
            if (Read(file) is { } text && EpicGame(text) is { } game) yield return game;
    }

    static Game? EpicGame(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text, new() { AllowDuplicateProperties = false });
            var r = json.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string Text(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var id = Text("AppName");
            var name = Text("DisplayName");
            var exe = Text("LaunchExecutable");
            if (!Component(id) || string.IsNullOrWhiteSpace(name) || LocalFolder(Text("InstallLocation")) is not { } folder
                || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !exe.Split(['\\', '/']).All(Component)
                || !File.Exists(Path.Combine([folder, .. exe.Split(['\\', '/'])]))) return null;
            return new($"epic-{id}", name, folder, [Path.GetFileName(exe)], "Epic") { LaunchExecutable = exe.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar) };
        }
        catch (JsonException) { return null; }
    }

    static IEnumerable<Game> FromRoblox()
    {
#if WINDOWS
        using var k = Registry.ClassesRoot.OpenSubKey(@"roblox-player\shell\open\command");
        if (k?.GetValue("") is string command && Regex.Match(command, "\"([^\"]+)\"") is { Success: true } m && File.Exists(m.Groups[1].Value))
            yield return new("roblox", "Roblox", Path.GetDirectoryName(m.Groups[1].Value)!, ["RobloxPlayerBeta.exe"], "Roblox");
#else
        // Linux: лаунчер Epic ставит Roblox в /opt/roblox; flatpak-версия — по установленным приложениям.
        var exe = Path.Combine("/opt/roblox", "RobloxPlayerLauncher");
        if (File.Exists(exe))
        {
            yield return new("roblox", "Roblox", "/opt/roblox", ["RobloxPlayerLauncher", "RobloxApp"], "Roblox");
            yield break;
        }
        if (FlatpakRoblox() is { } folder) yield return new("roblox", "Roblox", folder, ["RobloxPlayerLauncher", "RobloxApp"], "Roblox");

        string? FlatpakRoblox()
        {
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("flatpak")
                {
                    ArgumentList = { "list", "--app", "--show-current", "--columns=application,installpath" },
                    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                });
                if (process is null) return null;
                var text = process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(5000)) return null;
                foreach (var line in text.Split('\n'))
                {
                    var parts = line.Split('\t', 2);
                    if (parts.Length == 2 && parts[0].Contains("Roblox", StringComparison.OrdinalIgnoreCase) && Directory.Exists(parts[1]))
                        return parts[1];
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
        }
#endif
    }
}
