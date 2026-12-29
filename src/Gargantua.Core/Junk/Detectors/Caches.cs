using System.Text.RegularExpressions;

namespace Gargantua.Core.Junk.Detectors;

/// Кэши программ на движке Chromium и Electron. Узнаются по внутреннему устройству, а не по списку программ.
public sealed class AppCaches : IDetector
{
    const long MinBytes = 50 << 20, OwnCard = 150 << 20;
    static readonly HashSet<string> Companions = new(StringComparer.OrdinalIgnoreCase)
        { "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "GraphiteDawnCache", "ShaderCache", "component_crx_cache", "extensions_crx_cache" };

    public string Label => "Кэши программ";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        var parts = new List<(string App, Node Dir)>();
        foreach (var home in new[] { x.Facts.LocalAppData, x.Facts.RoamingAppData })
        {
            if (x.Find(home) is not { } root) continue;
            foreach (var id in root.Ix.Walk(root.Id))
            {
                if (!root.Ix.IsDir(id)) continue;
                var dir = new Node(root.Ix, id);
                var name = dir.Name;
                var body =
                    name.Equals("Cache", StringComparison.OrdinalIgnoreCase) ? dir.Child("Cache_Data") :
                    name.Equals("Service Worker", StringComparison.OrdinalIgnoreCase) ? dir.Child("CacheStorage") :
                    Companions.Contains(name) && IsProfile(dir.Parent) ? dir : (Node?)null;
                if (body is { IsDir: true, Files: > 0 } b) parts.Add((AppName(home, b.Path), b));
            }
        }
        var small = new List<Node>();
        var names = new List<string>();
        foreach (var app in parts.GroupBy(p => p.App, StringComparer.OrdinalIgnoreCase))
        {
            var nodes = app.Select(a => a.Dir).ToArray();
            if (ScanContext.Reclaim(nodes) is < OwnCard and > 1 << 20) { small.AddRange(nodes); names.Add(app.Key); }
            if (ScanContext.Reclaim(nodes) < OwnCard) continue;
            var running = x.Facts.Running.Any(p => p.Contains(app.Key.Split(' ')[^1], StringComparison.OrdinalIgnoreCase));
            yield return x.Make("app-cache", Family.Caches, $"Кэш {app.Key}",
                "Копии картинок, скриптов и страниц. Программа хранит их, чтобы не качать второй раз, и сама не ограничивает разумным объёмом.",
                "Нужное докачается само. Входы в аккаунты, история и закладки лежат отдельно и остаются.",
                [$"Кэшей внутри: {nodes.Length}, {Say.Files(nodes.Sum(n => n.Files))}",
                 running ? "Программа сейчас запущена: занятые файлы пропущу" : "Программа закрыта, очистится целиком"],
                Tier.Falling, 0.9, nodes, selected: true, anchor: app.Key);
        }
        if (ScanContext.Reclaim(small) >= MinBytes)
            yield return x.Make("app-caches", Family.Caches, $"Кэши помельче, {Say.Count(names.Count, "программа", "программы", "программ")}",
                "Копии картинок и скриптов у программ, где их накопилось понемногу.", "Нужное докачается само. Входы в аккаунты и настройки остаются.",
                [string.Join(", ", names.Take(8)) + (names.Count > 8 ? $" и ещё {names.Count - 8}" : ""), Say.Files(small.Sum(n => n.Files))],
                Tier.Falling, 0.9, small, selected: true);
    }

    /// Рядом с настоящим кэшем Chromium всегда лежат его соседи по профилю.
    static bool IsProfile(Node dir) =>
        dir.Has("Local State") || dir.Has("Preferences") || dir.Has("Local Storage") || dir.Child("Cache")?.Has("Cache_Data") == true || dir.Has("Network");

    static string AppName(string home, string path)
    {
        var parts = path[(home.Length + 1)..].Split('\\');
        return parts[0].ToLowerInvariant() switch
        {
            "google" or "microsoft" or "bravesoftware" or "opera software" or "yandex" when parts.Length > 1 => $"{Pretty(parts[0])} {Pretty(parts[1])}",
            "packages" when parts.Length > 1 => Pretty(parts[1].Split('_')[0].Split('.')[^1]),
            "programs" when parts.Length > 1 => Pretty(parts[1]),
            _ => Pretty(parts[0]),
        };
    }

    static string Pretty(string s) => s.Length > 0 && char.IsLower(s[0]) && !s.Contains('.') ? char.ToUpperInvariant(s[0]) + s[1..] : s;
}

/// Кэши менеджеров пакетов: только то, что месяц никто не открывал.
public sealed class PackageCaches : IDetector
{
    const long MinBytes = 50 << 20;
    const int QuietDays = 30;

    public string Label => "Кэши пакетов разработчика";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        foreach (var (name, path) in x.Facts.CacheRoots)
        {
            if (x.Find(path) is not { } root) continue;
            var units = Units(name, root).ToArray();
            var cold = units.Where(u => u.Files > 0 && x.Days(u.Accessed) >= QuietDays && x.Days(u.Touched) >= QuietDays).ToArray();
            var bytes = ScanContext.Reclaim(cold);
            if (bytes < MinBytes) continue;
            yield return x.Make("package-cache", Family.Caches, $"Остывший кэш {name}",
                $"Скачанные пакеты, которые не открывали больше {QuietDays} дней. Дата чтения у файлов на этом диске ведётся, так что это не догадка.",
                "Понадобится пакет: скачается заново. Свежие остаются.",
                [root.Path, cold.Length == units.Length ? "Остыл целиком" : $"Остыло {cold.Length} из {Say.Count(units.Length, "записи", "записей", "записей")}",
                 $"Последнее обращение {Say.Date(cold.Max(u => u.Accessed))}"],
                Tier.Falling, 0.92, cold, selected: true, anchor: root.Path);
        }
    }

    /// Единица удаления: у NuGet это версия пакета, у остальных отдельный файл. Кэш uv связан внутренними ссылками, его берём только целиком.
    static IEnumerable<Node> Units(string name, Node root) => name switch
    {
        "NuGet" => root.Children.Where(n => n.IsDir).SelectMany(n => n.Children).Where(n => n.IsDir),
        "uv" => [root],
        _ => root.Ix.Walk(root.Id).Where(id => !root.Ix.IsDir(id)).Select(id => new Node(root.Ix, id)),
    };
}

/// Прошлые версии программы, оставленные её же обновлятором.
public sealed partial class OldVersions : IDetector
{
    const long MinBytes = 20 << 20;

    [GeneratedRegex(@"^(?:app-|v|version-)?(\d+(?:\.\d+){1,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^version-[0-9a-f]{3,}$", RegexOptions.IgnoreCase)]
    private static partial Regex Hashed();

    public string Label => "Прошлые версии программ";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        string[] homes = [x.Facts.LocalAppData, x.Facts.RoamingAppData, x.Facts.ProgramData, .. x.Facts.ProgramFiles];
        foreach (var home in homes)
        {
            if (x.Find(home) is not { } root) continue;
            foreach (var id in root.Ix.Walk(root.Id))
            {
                if (!root.Ix.IsDir(id)) continue;
                var folder = new Node(root.Ix, id);
                var old = Superseded(x, folder);
                if (old.Length == 0 || ScanContext.Reclaim(old) < MinBytes) continue;
                var app = folder.Is("Versions") || folder.Is("Application") ? folder.Parent.Name : folder.Name;
                yield return x.Make("old-versions", Family.Wrappers, $"Прошлые версии {app}",
                    "Обновлятор ставит новую версию рядом, а старую оставляет. Запускается только последняя.",
                    "Работающая версия остаётся.",
                    [folder.Path, .. old.Take(4).Select(n => $"{n.Name}: {Say.Size(n.Alloc)}, от {Say.Date(n.Modified)}"), "Ни ярлыки, ни автозапуск, ни службы на них не ссылаются"],
                    Tier.Orbit, 0.93, old, selected: true, anchor: folder.Path);
            }
        }
    }

    static Node[] Superseded(ScanContext x, Node folder)
    {
        var children = folder.Children.Where(n => n.IsDir).ToArray();
        if (children.Length < 2) return [];
        bool Free(Node n) => !x.IsRunning(n.Path) && !x.IsReferenced(n.Path);

        if (folder.Is("Versions"))
        {
            // Номера у Roblox случайные, порядка в них нет: живая та, на которую ссылается система.
            var hashed = children.Where(n => Hashed().IsMatch(n.Name)).ToArray();
            if (hashed.Length > 0 && x.Facts.References.Count > 0) return [.. hashed.Where(n => Free(n) && x.Days(n.Touched) > 3)];
        }
        if (!folder.Children.Any(n => !n.IsDir && n.Name.Equals("Update.exe", StringComparison.OrdinalIgnoreCase))) return [];
        var versions = children.Select(n => (Node: n, Match: Numbered().Match(n.Name))).Where(v => v.Match.Success)
            .Select(v => (v.Node, Version: Version.Parse(v.Match.Groups[1].Value))).OrderByDescending(v => v.Version).ToArray();
        return [.. versions.Skip(1).Select(v => v.Node).Where(Free)];
    }
}
