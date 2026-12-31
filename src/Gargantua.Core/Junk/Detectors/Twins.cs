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
                        : "Один и тот же файл лежит в двух местах. Какое из них правильное, знаете только вы.",
                "Вторая копия остаётся. Перед поглощением сверю файлы целиком, байт за байтом.",
                [$"Лишний: {r.Extra.Path}", $"Остаётся: {r.Keep.Path}", $"Размер {Say.Size(r.Extra.Size)}, начало, середина и конец совпадают"],
                Tier.Orbit, r.Clear ? 0.93 : 0.6, [r.Extra], selected: r.Clear) with { Targets = [Target(x, r)] };

        // Рой мелких повторов в одном месте это одно решение, а не сто.
        foreach (var swarm in repeats.Where(r => r.Extra.Alloc < OwnCard).GroupBy(r => (Place: Top(r.Extra), r.Clear)))
        {
            var (place, clear) = swarm.Key;
            yield return x.Make("duplicates", Family.Twins, $"Повторы в «{Say.Place(place)}»",
                clear ? "Копии остались там, куда их скачали, а сами файлы уже разложены по местам."
                      : "Одни и те же файлы лежат здесь по нескольку раз. Может, так задумано, поэтому решать вам.",
                "По одному экземпляру каждого файла остаётся. Перед поглощением сверю содержимое целиком.",
                [place, $"Повторов: {swarm.Count()}", .. swarm.OrderByDescending(r => r.Extra.Alloc).Take(3).Select(r => $"{r.Extra.Name}, {Say.Size(r.Extra.Alloc)}, остаётся в {r.Keep.Parent.Path}")],
                Tier.Orbit, clear ? 0.93 : 0.6, [.. swarm.Select(r => r.Extra)], selected: clear, anchor: place) with
                {
                    IdSuffix = clear ? null : "|REVIEW", // Прежний ключ исключения после ToUpperInvariant.
                    Targets = [.. swarm.Select(r => Target(x, r))],
                };
        }
    }

    static IEnumerable<Repeat> Find(ScanContext x)
    {
        var bySize = new Dictionary<long, List<Node>>();
        foreach (var ix in x.Volumes.Values)
            foreach (var id in ix.AllFiles())
            {
                x.Stop.ThrowIfCancellationRequested();
                if (ix.Alloc(id) < MinBytes) continue;
                if (!bySize.TryGetValue(ix.Size(id), out var list)) bySize[ix.Size(id)] = list = [];
                list.Add(new(ix, id));
            }

        var budget = MaxFiles;
        foreach (var (_, group) in x.Watching(bySize).Where(g => g.Value.Count > 1).OrderByDescending(g => g.Key))
        {
            var files = x.Watching(group).Where(n => Fits(x, n)).ToArray();
            if (files.Length < 2 || (budget -= files.Length) < 0) continue;
            foreach (var same in x.Watching(files).Select(n => (Node: n, Print: x.Facts.Fingerprint(n.Path)))
                         .Where(p => p.Print is not null).GroupBy(p => p.Print).Where(g => g.Count() > 1))
            {
                // Меньше баллов = место поприличнее, такую копию и оставляем.
                var ranked = same.Select(p => p.Node).OrderBy(n => Untidiness(x, n)).ThenByDescending(n => n.Accessed).ThenBy(n => n.Path.Length).ToArray();
                foreach (var extra in ranked[1..])
                    yield return new(extra, ranked[0], extra.Parent.Path.Equals(Path.Combine(x.Facts.UserProfile, "Downloads"), StringComparison.OrdinalIgnoreCase) &&
                        Untidiness(x, extra) > Untidiness(x, ranked[0]) && !MirrorTrees.LooksLikeCopy(ranked[0].Path));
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
        if (n.Ix.Links(n.Id) > 1 || (n.Ix.Flags(n.Id) & (Volume.NodeFlags.Cloud | Volume.NodeFlags.Reparse)) != 0) return false;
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
        foreach (var ix in x.Volumes.Values)
            foreach (var id in ix.AllFiles())
            {
                x.Stop.ThrowIfCancellationRequested();
                if (ix.Alloc(id) < MinBytes || ix.Links(id) > 1 || (ix.Flags(id) & (Volume.NodeFlags.Cloud | Volume.NodeFlags.Reparse)) != 0) continue;
                var file = new Node(ix, id);
                var ext = Extensions.FirstOrDefault(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
                if (ext is null || x.Days(file.Touched) < 3 || x.IsForeign(file.Path) || x.IsInstalled(file.Path)) continue;
                var stem = file.Name[..^ext.Length].TrimEnd();
                var folder = file.Parent.Child(stem) is { IsDir: true } d ? d : (Node?)null;

                x.Stop.ThrowIfCancellationRequested();
                if (ext == ".zip" && x.Facts.ListZip(file.Path) is { Count: > 0 } entries)
                {
                    if (x.Watching(entries).Count(e => !e.Name.EndsWith('/')) > Devour.TwinCheck.MaxUnpacked)
                    {
                        if (folder is { } many && many.Created >= file.Created.AddMinutes(-10))
                            yield return Report(x, file, many, "Слишком много файлов для одновременной проверки всех копий.", 0.5, false);
                        continue;
                    }
                    if (Unpacked(entries, file, folder) is not { } home) continue;
                    var keep = entries.Where(e => !e.Name.EndsWith('/')).Select(e => Path.Combine(home.Path, e.Name.Replace('/', '\\'))).ToArray();
                    if (keep.Length == 0 || keep.Any(p => !Devour.PathGuard.Local(p) || p.Equals(file.Path, StringComparison.OrdinalIgnoreCase))) continue;
                    yield return Report(x, file, home, $"Все {Say.Files(keep.Length)} из архива лежат рядом, размеры совпадают", 0.94, true) with
                        { Targets = [x.Target(file) with { Twin = home.Path, Unpacked = keep }] };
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

    static Finding Report(ScanContext x, Node file, Node home, string proof, double confidence, bool matched) =>
        x.Make("unpacked", Family.Twins, $"Распакованный архив «{file.Name}»",
            matched ? "Рядом есть файлы с теми же именами и размерами." : "Рядом есть одноимённая папка. Совпадение содержимого не проверено.",
            matched ? "Перед переносом в карантин сверю содержимое каждого файла с архивом." : "Сравните архив с папкой вручную.",
            [file.Path, proof, $"Папка: {home.Path}"], matched ? Tier.Orbit : Tier.Distant, confidence, [file],
            selected: matched && file.Parent.Path.Equals(Path.Combine(x.Facts.UserProfile, "Downloads"), StringComparison.OrdinalIgnoreCase));
}
