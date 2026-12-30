using System.Text.RegularExpressions;

namespace Gargantua.Core.Junk.Detectors;

/// Недокачанные файлы, про которые все забыли.
public sealed class TornDownloads : IDetector
{
    const long MinBytes = 5 << 20;
    static readonly HashSet<string> Extensions = [".incomplete", ".crdownload", ".part", ".partial", ".download", ".opdownload"];

    public string Label => "Оборванные загрузки";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        foreach (var ix in x.Volumes.Values)
            foreach (var id in ix.AllFiles())
            {
                if (ix.Alloc(id) < MinBytes) continue;
                var file = new Node(ix, id);
                if (!Extensions.Contains(Path.GetExtension(file.Name).ToLowerInvariant()) || x.Days(file.Touched) < 3) continue;
                var path = file.Path;
                if (x.IsForeign(path) || ix.IsLink(id) || ix.Links(id) > 1 || x.IsRunning(path)) continue;

                var whole = Finished(file, path);
                yield return x.Make("torn-download", Family.Drafts, "Незавершённая загрузка",
                    "По расширению это похоже на часть загрузки. Она может быть на паузе или ожидать следующую часть.",
                    "Файл можно вернуть из карантина. Если загрузка ещё нужна, оставьте его на месте.",
                    [Shorten(path), $"Последняя запись {Say.Date(file.Modified)}, {Say.Days(x.Days(file.Modified))} назад",
                     .. whole is { } w ? new[] { $"Рядом лежит {w.Name}, {Say.Size(w.Size)}. Совпадение не подтверждено." } : []],
                    Tier.Orbit, 0.6, [file], selected: false);
            }
    }

    /// Возможная связанная загрузка. Наличие большого файла рядом не доказывает, что можно удалить часть.
    static Node? Finished(Node torn, string path)
    {
        var cache = path.IndexOf(@"\.cache\huggingface\", StringComparison.OrdinalIgnoreCase);
        if (cache > 0)
        {
            var id = torn.Ix.Find(path[..cache]);
            return id < 0 ? null : new Node(torn.Ix, id).Children
                .Where(n => !n.IsDir && n.Size >= torn.Size && n.Created > torn.Created.AddDays(-1))
                .OrderByDescending(n => n.Size).Select(n => (Node?)n).FirstOrDefault();
        }
        return torn.Parent.Child(Path.GetFileNameWithoutExtension(torn.Name)) is { } same && same.Size >= torn.Size ? same : null;
    }

    static string Shorten(string path) => path.Length <= 90 ? path : $"{path[..40]}…{path[^48..]}";
}

/// Временные папки. Берём только то, что целиком лежит без движения и никем не запущено.
public sealed class StaleTemp : IDetector
{
    const int QuietDays = 3;
    public string Label => "Заброшенные временные файлы";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        var stale = new HashSet<Node>();
        long alive = 0;
        foreach (var temp in x.Facts.TempDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (x.Find(temp) is not { IsDir: true, IsRoot: false } root || Devour.PathGuard.PrivateArea(root.Path, x.Facts.UserProfile)) continue;
            foreach (var item in root.Children)
                if (Settled(x, item) && !x.IsRunning(item.Path) && !x.IsReferenced(item.Path) &&
                    !Devour.PathGuard.PrivateArea(item.Path, x.Facts.UserProfile)) stale.Add(item);
                else alive += item.Alloc;
        }
        if (stale.Count == 0) yield break;
        yield return x.Make("stale-temp", Family.Drafts, "Заброшенные временные файлы",
            $"Временные файлы и папки без изменений не менее {QuietDays} дней. Среди них могут быть файлы, сохранённые вручную.",
            "Проверьте список. Выбранные файлы останутся в карантине, пока вы не вернёте или не удалите их.",
            [$"Папок и файлов: {stale.Count}", $"Самое старое от {Say.Date(stale.Min(n => n.Created))}",
             alive > 0 ? $"Не трогаю живое: {Say.Size(alive)}" : "Живых временных файлов нет"],
            Tier.Orbit, 0.8, [.. stale.OrderByDescending(n => n.Alloc)], selected: false, anchor: "");
    }

    static bool Settled(ScanContext x, Node item)
    {
        if (x.Days(item.Touched) < QuietDays || x.Days(item.Accessed) < QuietDays ||
            item.Ix.IsLink(item.Id) || item.Name.StartsWith("_MEI", StringComparison.OrdinalIgnoreCase) || item.Is("opencode")) return false;
        // Распакованные файлы несут старую дату записи, их выдаёт свежая дата появления.
        return !item.IsDir || item.Ix.Walk(item.Id).All(id => x.Days(item.Ix.Created(id)) >= QuietDays);
    }
}

/// Установщики, которые уже отработали, и образы для чужих систем.
public sealed class SpentInstallers : IDetector
{
    const long MinBytes = 3 << 20;
    static readonly HashSet<string> Foreign = [".dmg", ".pkg", ".deb", ".rpm", ".appimage"];

    public string Label => "Отработавшие установщики";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        var spent = new List<(Node File, InstalledApp App)>();
        var alien = new List<Node>();
        foreach (var file in Candidates(x))
        {
            var ext = Path.GetExtension(file.Name).ToLowerInvariant();
            if (x.Days(file.Touched) < 3 || file.Size < MinBytes) continue;
            if (Foreign.Contains(ext)) alien.Add(file);
            else if ((ext == ".msi" || ext == ".exe" && Regex.IsMatch(file.Name, "setup|installer|установщик", RegexOptions.IgnoreCase)) &&
                !x.IsRunning(file.Path) && Installed(x, file) is { } app) spent.Add((file, app));
        }

        if (spent.Count > 0)
            yield return x.Make("spent-installers", Family.Wrappers, "Отработавшие установщики",
                "Программы из этих файлов уже стоят, причём той же версии или новее.",
                "Сами программы останутся. Установщики полежат в карантине.",
                spent.OrderByDescending(s => s.File.Alloc).Take(6).Select(s => $"{s.File.Name}: установлена {s.App.Name} {s.App.Version}"),
                Tier.Orbit, 0.85, [.. spent.Select(s => s.File)], selected: false, anchor: "");

        foreach (var file in alien)
            yield return x.Make("alien-installer", Family.Wrappers, "Установщик не для Windows",
                $"{file.Name} на этом ПК не запустить: формат {Path.GetExtension(file.Name)} понимает другая система.",
                "Уйдёт в карантин. Оставьте, если он нужен для другого компьютера.",
                [Say.Size(file.Alloc), $"Скачан {Say.Date(file.Created)}", x.Days(file.Accessed) > 7 ? $"Не открывался {Say.Days(x.Days(file.Accessed))}" : "Недавно открывался"],
                Tier.Orbit, 0.5, [file], selected: false);
    }

    static IEnumerable<Node> Candidates(ScanContext x)
    {
        string[] places = [Path.Combine(x.Facts.UserProfile, "Downloads"), Path.Combine(x.Facts.UserProfile, "Desktop")];
        foreach (var place in places)
        {
            if (x.Find(place) is not { } root) continue;
            foreach (var item in root.Children)
                if (!item.IsDir) yield return item;
                else foreach (var inner in item.Children) if (!inner.IsDir) yield return inner;
        }
    }

    static InstalledApp? Installed(ScanContext x, Node file)
    {
        if (x.Facts.Identify(file.Path) is not { Product: { Length: >= 3 } product } id || ParseVersion(id.Version) is not { } version) return null;
        var name = Key(product);
        return name.Length < 3 ? null : x.Facts.Apps.FirstOrDefault(a =>
            Key(a.Name) is { Length: >= 3 } app && app == name &&
            ParseVersion(a.Version) is { } have && have >= version);
    }

    static string Key(string s) => Regex.Replace(s.ToLowerInvariant(), @"\b(setup|installer|install|version|x64|x86|64-bit|32-bit)\b|[^\p{L}\p{N}]|\d+(\.\d+)+", "");

    static Version? ParseVersion(string? s)
    {
        var m = Regex.Match(s ?? "", @"\d+(\.\d+){1,3}");
        return m.Success && Version.TryParse(m.Value, out var v) ? v : null;
    }
}
