using System.Text.RegularExpressions;

namespace Gargantua.Core.Junk.Detectors;

/// Кэши программ на движке Chromium и Electron. Узнаются по внутреннему устройству, а не по списку программ.
public sealed class AppCaches : IDetector
{
    const long MinBytes = 50 << 20;
    static readonly HashSet<string> Companions = new(StringComparer.OrdinalIgnoreCase) { "Code Cache" };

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
                    Companions.Contains(name) && IsProfile(dir.Parent) ? dir : (Node?)null;
                if (body is not { IsDir: true, Files: > 0 } b || Devour.PathGuard.PrivateArea(b.Path, x.Facts.UserProfile)) continue;
                if (!CacheOnly(b)) continue;
                parts.Add((AppName(home, b.Path), b));
            }
        }
        foreach (var app in parts.GroupBy(p => p.App, StringComparer.OrdinalIgnoreCase))
        {
            var nodes = app.Select(a => a.Dir).ToArray();
            if (ScanContext.Reclaim(nodes) < MinBytes) continue;
            var running = x.Facts.Running.Any(p => p.Contains(app.Key.Split(' ')[^1], StringComparison.OrdinalIgnoreCase));
            yield return x.Make("app-cache", Family.Caches, $"Кэш {app.Key}",
                "Копии картинок, скриптов и страниц в каталогах кэша Chromium. Хранилище офлайн-приложений остаётся на месте.",
                "При следующем открытии страницы могут загружаться дольше. История и закладки лежат отдельно.",
                [$"Кэшей внутри: {nodes.Length}, {Say.Files(nodes.Sum(n => n.Files))}",
                 running ? "Программа может быть открыта. Сначала закройте её." : "Занятые или изменившиеся файлы пропущу."],
                Tier.Falling, 0.9, nodes, selected: !running, anchor: app.Key);
        }
    }

    /// Совпадения имени папки мало: неизвестный файл, вложенный профиль или ссылка исключают весь каталог.
    static bool CacheOnly(Node dir)
    {
        var index = false;
        foreach (var id in dir.Ix.Walk(dir.Id))
        {
            var n = new Node(dir.Ix, id);
            if (n.Ix.IsLink(id) || n.Ix.Links(id) > 1 || (n.Ix.Flags(id) & Volume.NodeFlags.Cloud) != 0) return false;
            if (n.IsDir)
            {
                if (!n.Is("index-dir") && !(dir.Is("Code Cache") && (n.Is("js") || n.Is("wasm")))) return false;
            }
            else if (n.Is("index") || n.Is("the-real-index") || Regex.IsMatch(n.Name, @"^data_\d+$")) index = true;
            else if (!Regex.IsMatch(n.Name, @"^(?:f_[a-f0-9]{6,8}|[a-f0-9]{16}_[0-9s])$", RegexOptions.IgnoreCase)) return false;
        }
        return index;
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
            if (x.Find(path) is not { IsDir: true, IsRoot: false } root || Devour.PathGuard.PrivateArea(root.Path, x.Facts.UserProfile)) continue;
            var units = Units(name, root).ToArray();
            var cold = units.Where(u => u.Files > 0 && x.Days(u.Accessed) >= QuietDays && x.Days(u.Touched) >= QuietDays &&
                !x.IsRunning(u.Path) && !x.IsReferenced(u.Path) && !u.Ix.IsLink(u.Id) && u.Ix.Links(u.Id) == 1).ToArray();
            var bytes = ScanContext.Reclaim(cold);
            if (bytes < MinBytes) continue;
            yield return x.Make("package-cache", Family.Caches, $"Остывший кэш {name}",
                $"По меткам файловой системы эти пакеты не менялись и не открывались не менее {QuietDays} дней. Windows может обновлять дату чтения с задержкой.",
                "Проверьте, что пакеты ещё доступны для скачивания. Вернуть их можно из карантина.",
                [root.Path, cold.Length == units.Length ? "Остыл целиком" : $"Остыло {cold.Length} из {Say.Count(units.Length, "записи", "записей", "записей")}",
                 $"Последнее обращение {Say.Date(cold.Max(u => u.Accessed))}"],
                Tier.Orbit, 0.8, cold, selected: false, anchor: root.Path);
        }
    }

    /// Целые версии и каталоги загрузок. Распакованные исходники Cargo и исполняемые окружения npx оставляем.
    static IEnumerable<Node> Units(string name, Node root) => name switch
    {
        "NuGet" => root.Children.Where(n => n.IsDir).SelectMany(n => n.Children).Where(n => n.IsDir && Version.TryParse(n.Name.Split('-')[0], out _)),
        "Cargo" => root.Child("cache")?.Children.Where(n => n.IsDir).SelectMany(n => n.Children).Where(n => !n.IsDir && n.Name.EndsWith(".crate", StringComparison.OrdinalIgnoreCase)) ?? [],
        "npm" => root.Children.Where(n => n.IsDir && n.Is("_cacache")),
        "pip" => root.Children.Where(n => n.IsDir && (n.Is("http-v2") || n.Is("http") || n.Is("wheels"))),
        "uv" when root.Has("CACHEDIR.TAG") => [root],
        "Gradle" => root.Children.Where(n => n.IsDir && n.Name.StartsWith("build-cache-", StringComparison.OrdinalIgnoreCase)),
        _ => [],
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
                    "Обновлятор хранит несколько версий программы рядом. На эти папки не нашлось прямых ссылок.",
                    "Старые версии могут понадобиться для отката или ручного запуска. Проверьте их перед переносом в карантин.",
                    [folder.Path, .. old.Take(4).Select(n => $"{n.Name}: {Say.Size(n.Alloc)}, от {Say.Date(n.Modified)}"), "Ни ярлыки, ни автозапуск, ни службы на них не ссылаются"],
                    Tier.Orbit, 0.75, old, selected: false, anchor: folder.Path);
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
            var live = hashed.Where(n => !Free(n)).SelectMany(n => n.Children).Where(c => !c.IsDir && c.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (live.Count > 0) return [.. hashed.Where(n => Free(n) && x.Days(n.Touched) > 3 && n.Children.Any(c => !c.IsDir && live.Contains(c.Name)))];
        }
        if (!folder.Children.Any(n => !n.IsDir && n.Name.Equals("Update.exe", StringComparison.OrdinalIgnoreCase))) return [];
        var versions = children.Select(n => (Node: n, Match: Numbered().Match(n.Name))).Where(v => v.Match.Success)
            .Select(v => (v.Node, Version: Version.TryParse(v.Match.Groups[1].Value, out var version) ? version : null)).Where(v => v.Version is not null).OrderByDescending(v => v.Version).ToArray();
        return [.. versions.Skip(1).Select(v => v.Node).Where(Free)];
    }
}
