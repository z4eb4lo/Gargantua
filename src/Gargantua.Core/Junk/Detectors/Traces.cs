using System.Text.RegularExpressions;

namespace Gargantua.Core.Junk.Detectors;

/// Дампы падений и разросшиеся журналы в служебных папках. Личные логи и эксперименты не считаются.
public sealed class Traces : IDetector
{
    const long LogBytes = 20 << 20;
    public string Label => "Дампы и журналы";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
#if WINDOWS
        string[] homes = [x.Facts.LocalAppData, x.Facts.RoamingAppData, x.Facts.ProgramData, x.Facts.Windows];
#else
        string[] homes = ["/var/crash", "/var/log", x.Facts.LocalAppData, x.Facts.RoamingAppData, x.Facts.ProgramData];
#endif
        var dumps = new List<Node>();
        var logs = new List<Node>();
        foreach (var home in homes)
        {
            if (x.Find(home) is not { } root) continue;
            foreach (var id in root.Ix.Walk(root.Id))
            {
                if (root.Ix.IsDir(id) || root.Ix.Alloc(id) < 1 << 20) continue;
                var file = new Node(root.Ix, id);
                if (file.Ix.Links(id) > 1 || file.Ix.IsLink(id)) continue;
                if (home == x.Facts.Windows && !Devour.PathGuard.Allows(file.Path)) continue;
                switch (Path.GetExtension(file.Name).ToLowerInvariant())
                {
                    case ".dmp" or ".mdmp" or ".hdmp" or ".crash" when x.Days(file.Touched) > 3 &&
                        (home == x.Facts.Windows || file.Parent.Is("CrashDumps") || file.Parent.Is("Dumps") || file.Parent.Is("crash")):
                        dumps.Add(file);
                        break;
                    case ".log" or ".etl" or ".trace" when file.Alloc >= LogBytes && x.Days(file.Touched) > 7 &&
                        (file.Parent.Is("logs") || file.Parent.Is("log")) && !file.Parent.Has("CURRENT") &&
                        !Path.GetFileNameWithoutExtension(file.Name).All(char.IsDigit):
                        logs.Add(file);
                        break;
                }
            }
        }
        var all = dumps.Concat(logs).OrderByDescending(n => n.Alloc).ToArray();
        if (all.Length == 0) yield break;
        yield return x.Make("traces", Family.Traces, "Дампы падений и разросшиеся журналы",
            "Снимки памяти после сбоев и крупные файлы в папках журналов. Они могут понадобиться для диагностики.",
            "Проверьте список. Выбранные файлы переместятся в карантин.",
            [$"Дампов: {dumps.Count}, журналов: {logs.Count}", .. all.Take(4).Select(n => $"{n.Name}: {Say.Size(n.Alloc)}, {Say.Date(n.Modified)}")],
            Tier.Orbit, 0.85, all, selected: false, anchor: "");
    }
}

/// Остатки обновлений Windows.
public sealed class UpdateLeftovers : IDetector
{
    public string Label => "Остатки обновлений Windows";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
#if WINDOWS
        var disk = x.Facts.Windows[..2];
        var nodes = new List<Node>();
        foreach (var name in new[] { "Windows.old", "$Windows.~BT", "$Windows.~WS", "$GetCurrent", "$SysReset" })
            if (x.Find($@"{disk}\{name}") is { } dir && dir.Files > 0 && x.Days(dir.Created) > 10) nodes.Add(dir);
        if (x.Find(Path.Combine(x.Facts.Windows, @"SoftwareDistribution\Download")) is { } downloads)
            nodes.AddRange(downloads.Children.Where(n => x.Days(n.Touched) > 10));
#else
        // Linux: ротированные журналы /var/log и кэш pip.
        var disk = "/var";
        var nodes = new List<Node>();
        if (x.Find("/var/log") is { } logs)
            nodes.AddRange(logs.Children.Where(n => !n.IsDir &&
                (n.Name.EndsWith(".old", StringComparison.Ordinal) || n.Name.EndsWith(".gz", StringComparison.Ordinal) || n.Name.EndsWith(".1", StringComparison.Ordinal)) &&
                x.Days(n.Touched) > 10));
        if (x.Find(Path.Combine(x.Facts.UserProfile, ".cache/pip")) is { } pip)
            nodes.AddRange(pip.Children);
#endif
        if (nodes.Count == 0) yield break;
        yield return x.Make("windows-update", Family.Traces, "Остатки обновлений Windows",
            "Здесь хранятся файлы обновлений и отката Windows. Оцените, нужны ли они вам, в разделе «Память» параметров Windows.",
            nodes.Any(n => n.Is("Windows.old")) ? @"Перед очисткой средствами Windows проверьте Windows.old\Users: там могут быть личные файлы. Вернуться к прежней системе после удаления будет нельзя." : "Гаргантюа не меняет файлы обновлений.",
            nodes.OrderByDescending(n => n.Alloc).Take(5).Select(n => $"{n.Path}: {Say.Size(n.Alloc)}"),
            Tier.Distant, 0.7, nodes, selected: false, anchor: disk);
    }
}

/// Хвосты удалённых игр Steam: папки без манифеста, чужие шейдеры, мастерская несуществующих игр.
public sealed class GameTails : IDetector
{
    const long WholeGame = 1L << 30;

    public string Label => "Хвосты удалённых игр";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        foreach (var ix in x.Volumes.Values)
            foreach (var id in ix.DirsNamed("steamapps").ToArray())
            {
                var library = new Node(ix, id);
                if (Devour.PathGuard.PrivateArea(library.Path, x.Facts.UserProfile) || x.IsForeign(library.Parent.Path) && !library.Has("common")) continue;
                var manifests = library.Children.Where(n => !n.IsDir && Regex.IsMatch(n.Name, @"^appmanifest_\d+\.acf$", RegexOptions.IgnoreCase)).ToArray();
                if (manifests.Length == 0) continue;
                var appIds = manifests.Select(n => Regex.Match(n.Name, @"\d+").Value).ToHashSet();
                var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var readable = true;
                foreach (var m in manifests)
                    if (Quasar.GameLibrary.SteamManifest(m.Path, x.Facts.ReadText(m.Path)) is { } game) dirs.Add(game.Dir);
                    else readable = false;
                if (!readable) continue; // хоть один манифест не прочитан: рисковать живой игрой нельзя

                var tails = new List<Node>();
                if (library.Child("common") is { } common)
                    foreach (var dir in common.Children.Where(n => n.IsDir && n.Files > 0 && !dirs.Contains(n.Name) && !n.Is("Steamworks Shared") && !n.Is("Steam Controller Configs")))
                    {
                        if (x.IsRunning(dir.Path) || x.Days(dir.Touched) < 3) continue;
                        if (dir.Alloc < WholeGame) { tails.Add(dir); continue; }
                        yield return x.Make("unlisted-game", Family.Ghosts, $"Игра «{dir.Name}» не числится в Steam",
                            "Папка целой игры лежит в библиотеке, но Steam о ней не знает. Либо её удалили не до конца, либо поставили вручную.",
                            "Уйдёт в карантин, вернуть можно одной кнопкой.",
                            [dir.Path, $"Последнее обращение {Say.Date(dir.Accessed)}"], Tier.Orbit, 0.5, [dir], selected: false);
                    }
                foreach (var side in new[] { library.Child("shadercache"), library.Child("compatdata"), library.Child("workshop")?.Child("content") })
                    if (side is { } s) tails.AddRange(s.Children.Where(n => n.IsDir && n.Files > 0 && n.Name.All(char.IsDigit) && n.Name != "0" && !appIds.Contains(n.Name)));
                if (tails.Count == 0) continue;
                yield return x.Make("game-tails", Family.Ghosts, "Хвосты удалённых игр",
                    "В этой библиотеке Steam нет манифестов для найденных папок. Такие файлы остаются после удаления или переноса игры.",
                    "Внутри могут быть сохранения, моды и свои настройки. Проверьте папки перед переносом в карантин.",
                    [library.Path, .. tails.OrderByDescending(n => n.Alloc).Take(5).Select(n => $"{n.Parent.Name}\\{n.Name}: {Say.Size(n.Alloc)}")],
                    Tier.Orbit, 0.65, tails, selected: false, anchor: library.Path);
            }
    }
}
