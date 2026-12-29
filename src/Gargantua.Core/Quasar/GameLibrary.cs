using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Gargantua.Core.Quasar;

/// Id: устойчивое имя игры в настройках. Processes: имена процессов, по которым узнаём запуск.
public sealed record Game(string Id, string Name, string Folder, string[] Processes, string Source);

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
        foreach (var (key, id, name, exe) in Hoyo)
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"Software\Cognosphere\HYP\1_1\{key}");
            if (k?.GetValue("GameInstallPath") is string folder && exe.Any(e => File.Exists(Path.Combine(folder, e))))
                yield return new(id, name, Path.GetFullPath(folder), exe, "HoYoPlay");
        }
    }

    static IEnumerable<Game> FromSteam()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (k?.GetValue("SteamPath") is not string steam) yield break;
        var index = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
        if (!File.Exists(index)) yield break;
        var libraries = Vdf().Matches(File.ReadAllText(index)).Where(m => m.Groups["k"].Value == "path")
            .Select(m => m.Groups["v"].Value.Replace(@"\\", @"\")).Append(steam).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraries)
        {
            var apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var fields = Vdf().Matches(File.ReadAllText(manifest)).GroupBy(m => m.Groups["k"].Value.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Groups["v"].Value);
                if (!fields.TryGetValue("installdir", out var dir) || !fields.TryGetValue("appid", out var id) || Tools.Contains(id)) continue;
                var folder = Path.Combine(apps, "common", dir);
                if (Directory.Exists(folder)) yield return new($"steam-{id}", fields.GetValueOrDefault("name", dir), folder, [], "Steam");
            }
        }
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
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            var r = json.RootElement;
            string Text(string name) => r.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
            if (Directory.Exists(Text("InstallLocation")))
                yield return new($"epic-{Text("AppName")}", Text("DisplayName"), Path.GetFullPath(Text("InstallLocation")), [Path.GetFileName(Text("LaunchExecutable"))], "Epic");
        }
    }

    static IEnumerable<Game> FromRoblox()
    {
        using var k = Registry.ClassesRoot.OpenSubKey(@"roblox-player\shell\open\command");
        if (k?.GetValue("") is string command && Regex.Match(command, "\"([^\"]+)\"") is { Success: true } m && File.Exists(m.Groups[1].Value))
            yield return new("roblox", "Roblox", Path.GetDirectoryName(m.Groups[1].Value)!, ["RobloxPlayerBeta.exe"], "Roblox");
    }
}
