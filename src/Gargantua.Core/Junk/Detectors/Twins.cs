namespace Gargantua.Core.Junk.Detectors;

/// Один и тот же большой файл в нескольких местах.
public sealed class DuplicateFiles : IDetector
{
    const long MinBytes = 50 << 20, OwnCard = 1L << 30;
    const int MaxFiles = 600;

    static readonly HashSet<string> ProgramParts = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".pyd", ".so", ".lib", ".sys", ".node", ".nupkg", ".whl", ".pak", ".bin", ".dat", ".asar", ".pdb", ".pyc", ".a" };

    public string Label => "Файлы-двойники";

    sealed record Repeat(Node Extra, Node Keep, bool Clear);

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        var repeats = Find(x).ToArray();
        foreach (var r in repeats.Where(r => r.Extra.Alloc >= OwnCard))
            yield return x.Make("duplicate", Family.Twins, $"Двойник «{(r.Keep.Name.StartsWith("sha256-") ? r.Extra.Name : r.Keep.Name)}»",
                r.Clear ? "Файл уже лежит на своём месте, а эта копия осталась там, куда его скачали."
                        : "Один и тот же файл лежит в двух местах. Какое из них правильное, знаешь только ты.",
                "Вторая копия остаётся. Перед поглощением сверю файлы целиком, байт за байтом.",
                [$"Лишний: {r.Extra.Path}", $"Остаётся: {r.Keep.Path}", $"Размер {Say.Size(r.Extra.Size)}, начало, середина и конец совпадают"],
                Tier.Orbit, r.Clear ? 0.93 : 0.6, [r.Extra], selected: r.Clear) with { Targets = [Target(x, r)] };

        // Рой мелких повторов в одном месте это одно решение, а не сто.
        foreach (var swarm in repeats.Where(r => r.Extra.Alloc < OwnCard).GroupBy(r => (Place: Top(r.Extra), r.Clear)))
        {
            var (place, clear) = swarm.Key;
            yield return x.Make("duplicates", Family.Twins, $"Повторы в «{Say.Place(place)}»",
                clear ? "Копии остались там, куда их скачали, а сами файлы уже разложены по местам."
                      : "Одни и те же файлы лежат здесь по нескольку раз. Может, так задумано, поэтому решать тебе.",
                "По одному экземпляру каждого файла остаётся. Перед поглощением сверю содержимое целиком.",
                [place, $"Повторов: {swarm.Count()}", .. swarm.OrderByDescending(r => r.Extra.Alloc).Take(3).Select(r => $"{r.Extra.Name}, {Say.Size(r.Extra.Alloc)}, остаётся в {r.Keep.Parent.Path}")],
                Tier.Orbit, clear ? 0.93 : 0.6, [.. swarm.Select(r => r.Extra)], selected: clear, anchor: place) with { Targets = [.. swarm.Select(r => Target(x, r))] };
        }
    }

    static IEnumerable<Repeat> Find(ScanContext x)
    {
        var bySize = new Dictionary<long, List<Node>>();
        foreach (var ix in x.Volumes.Values)
            foreach (var id in ix.AllFiles())
            {
                if (ix.Alloc(id) < MinBytes) continue;
                if (!bySize.TryGetValue(ix.Size(id), out var list)) bySize[ix.Size(id)] = list = [];
                list.Add(new(ix, id));
            }

        var budget = MaxFiles;
        foreach (var (_, group) in bySize.Where(g => g.Value.Count > 1).OrderByDescending(g => g.Key))
        {
            var files = group.Where(n => Fits(x, n)).ToArray();
            if (files.Length < 2 || (budget -= files.Length) < 0) continue;
            foreach (var same in files.Select(n => (Node: n, Print: x.Facts.Fingerprint(n.Path)))
                         .Where(p => p.Print is not null).GroupBy(p => p.Print).Where(g => g.Count() > 1))
            {
                // Меньше баллов = место поприличнее, такую копию и оставляем.
                var ranked = same.Select(p => p.Node).OrderBy(n => Untidiness(x, n)).ThenByDescending(n => n.Accessed).ThenBy(n => n.Path.Length).ToArray();
                foreach (var extra in ranked[1..]) yield return new(extra, ranked[0], Untidiness(x, extra) > Untidiness(x, ranked[0]));
            }
        }
    }

    static Target Target(ScanContext x, Repeat r) => x.Target(r.Extra) with { Twin = r.Keep.Path };

    /// Папка первого или второго уровня: «D:\FretLab», «D:\Data\Codex».
    static string Top(Node n)
    {
        var parts = n.Path.Split('\\');
        return string.Join('\\', parts[..Math.Min(parts.Length - 1, parts[1].Equals("Users", StringComparison.OrdinalIgnoreCase) ? 4 : 3)]);
    }

    static bool Fits(ScanContext x, Node n)
    {
        var path = n.Path;
        return !x.IsForeign(path) && !x.IsInstalled(path) && !ProgramParts.Contains(Path.GetExtension(n.Name)) && Path.HasExtension(n.Name) &&
               !path.Contains(@"\node_modules\") && !path.Contains(@"\site-packages\") && !path.Contains(@"\.git\") && !path.Contains(@"\target\") && !path.Contains(@"\.cache\")
               || path.Contains(@"\blobs\sha256-", StringComparison.OrdinalIgnoreCase) && !x.IsForeign(path);
    }

    static int Untidiness(ScanContext x, Node n)
    {
        var path = n.Path;
        var score = 0;
        if (path.Contains(@"\Downloads\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\Загрузки\", StringComparison.OrdinalIgnoreCase)) score += 4;
        if (path.Contains(@"\Desktop\", StringComparison.OrdinalIgnoreCase)) score += 2;
        if (x.Facts.TempDirs.Any(t => ScanContext.IsUnder(path, t))) score += 5;
        if (System.Text.RegularExpressions.Regex.IsMatch(n.Name, @"\(\d+\)\.|копия|copy", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) score += 3;
        return score;
    }
}
/// Архив, содержимое которого уже лежит рядом распакованным.
public sealed class UnpackedArchives : IDetector
{
    const long MinBytes = 20 << 20, OwnCard = 300 << 20;
    static readonly string[] Extensions = [".zip", ".7z", ".rar", ".tgz", ".tar.gz", ".tar"];

    public string Label => "Распакованные архивы";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        var small = new List<Finding>();
        foreach (var f in Find(x))
            if (f.Selected && f.Bytes < OwnCard) small.Add(f);
            else yield return f;
        if (small.Count == 1) yield return small[0];
        else if (small.Count > 1)
            yield return small[0] with
            {
                Anchor = "", Title = $"Распакованные архивы, {Say.Count(small.Count, "штука", "штуки", "штук")}",
                Why = "Эти архивы уже распаковали, дальше живут папки. Сами архивы больше не нужны.",
                Facts = [.. small.OrderByDescending(f => f.Bytes).Take(5).Select(f => $"{f.Facts[0]}: {Say.Size(f.Bytes)}"), "Все файлы из архивов лежат рядом, размеры совпадают"],
                Targets = [.. small.SelectMany(f => f.Targets)], Bytes = small.Sum(f => f.Bytes), Files = small.Count,
            };
    }

    static IEnumerable<Finding> Find(ScanContext x)
    {
        foreach (var ix in x.Volumes.Values)
            foreach (var id in ix.AllFiles())
            {
                if (ix.Alloc(id) < MinBytes) continue;
                var file = new Node(ix, id);
                var ext = Extensions.FirstOrDefault(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
                if (ext is null || x.Days(file.Touched) < 3 || x.IsForeign(file.Path) || x.IsInstalled(file.Path)) continue;
                var stem = file.Name[..^ext.Length].TrimEnd();
                var folder = file.Parent.Child(stem) is { IsDir: true } d ? d : (Node?)null;

                if (ext == ".zip" && x.Facts.ListZip(file.Path) is { Count: > 0 } entries)
                {
                    if (Unpacked(entries, file, folder) is not { } home) continue;
                    yield return Report(x, file, home, $"Все {Say.Files(entries.Count(e => !e.Name.EndsWith('/')))} из архива лежат рядом, размеры совпадают", 0.94, true);
                }
                else if (folder is { } f && f.Size >= file.Size * 0.9 && f.Created >= file.Created.AddMinutes(-10))
                    yield return Report(x, file, f, $"Рядом папка с тем же именем, {Say.Size(f.Size)}, появилась после архива", 0.6, false);
            }
    }

    /// Файлы должны появиться позже архива. Если раньше, значит архив собрали из них, и это чей-то релиз или копия.
    static Node? Unpacked(IReadOnlyList<ArchiveEntry> entries, Node archive, Node? folder)
    {
        foreach (var home in new[] { folder, archive.Parent })
            if (home is { } h && entries.All(e => e.Name.EndsWith('/') || At(h, e.Name) is { IsDir: false } n && n.Size == e.Size && n.Created >= archive.Created.AddMinutes(-10))) return h;
        return null;
    }

    static Node? At(Node root, string name)
    {
        var at = (Node?)root;
        foreach (var part in name.Split('/', '\\')) at = at?.Child(part);
        return at;
    }

    static Finding Report(ScanContext x, Node file, Node home, string proof, double confidence, bool selected) =>
        x.Make("unpacked", Family.Twins, $"Распакованный архив «{file.Name}»",
            "Архив уже распаковали, дальше живёт папка. Сам архив больше не нужен.",
            "Распакованная папка остаётся на месте.",
            [file.Path, proof, $"Папка: {home.Path}"], Tier.Orbit, confidence, [file], selected);
}
