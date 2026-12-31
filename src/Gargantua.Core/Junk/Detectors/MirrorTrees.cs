using System.IO.Hashing;
using Gargantua.Core.Volume;

namespace Gargantua.Core.Junk.Detectors;

/// Целые папки, существующие дважды. Отпечаток папки складывается из имён, размеров и времени записи всего содержимого,
/// поэтому миллионы файлов сравниваются без чтения с диска. Перед переносом сверяется содержимое каждого файла.
public sealed class MirrorTrees : IDetector
{
    const long Evidence = 4 << 20, MinBytes = 100 << 20;

    static readonly HashSet<string> Rebuildable = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "site-packages", ".git", "__pycache__", "target", ".venv", "venv", "obj" };

    public string Label => "Папки-двойники";

    readonly record struct Pair(Node A, Node B);

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        foreach (var family in x.Watching(Copies(x)).GroupBy(f => f.Live))
        {
            var copies = family.Select(f => f.Finding).OrderByDescending(f => f.Bytes).ToArray();
            if (copies.Length < 3) { foreach (var f in copies) yield return f; continue; }
            var sure = copies.All(f => f.Selected);
            yield return copies[0] with
            {
                Anchor = family.Key,
                Title = $"{Say.Count(copies.Length, "копия", "копии", "копий")} «{Say.Place(family.Key)}»",
                Why = "Одна и та же папка размножилась: так остаются прошлые сборки, публикации и пробы. Общие файлы хранятся в каждой копии заново.",
                Facts = [$"Живая: {family.Key}", .. copies.Take(4).Select(f => $"{f.Anchor}: {Say.Size(f.Bytes)}"), .. copies.Length > 4 ? new[] { $"и ещё {copies.Length - 4}" } : []],
                Targets = [.. copies.SelectMany(f => f.Targets)], Bytes = copies.Sum(f => f.Bytes), Files = copies.Sum(f => f.Files),
                Selected = sure, Confidence = copies.Min(f => f.Confidence), Touched = copies.Max(f => f.Touched),
            };
        }
    }

    static IEnumerable<(string Live, Finding Finding)> Copies(ScanContext x)
    {
        var prints = x.Volumes.Values.ToDictionary(ix => ix, ix => Fingerprints(ix, x.Stop));
        var weight = new Dictionary<Pair, long>();

        foreach (var twins in Twins(x, prints))
        {
            // Связываем все копии с самой свежей: число пар остаётся линейным.
            var hub = x.Watching(twins).MaxBy(n => n.Parent.Modified);
            foreach (var n in x.Watching(twins))
            {
                if (n == hub) continue;
                var pair = Climb(hub, n);
                weight[pair] = weight.GetValueOrDefault(pair) + n.Alloc;
            }
        }

        var gone = new List<Node>();
        var kept = new List<Node>();
        foreach (var ((a, b), _) in x.Watching(weight).Where(w => w.Value >= MinBytes / 2).OrderByDescending(w => w.Value))
        {
            x.Stop.ThrowIfCancellationRequested();
            var (stale, live) = IsStaler(a, b) ? (a, b) : (b, a);
            // Ни одна копия не может быть одновременно и лишней, и единственной оставшейся.
            if (gone.Any(g => Overlap(g, live) || Overlap(g, stale)) || kept.Any(k => Overlap(k, stale))) continue;

            // Повторы внутри одной программы так и задуманы её авторами.
            var (home, other) = (x.ProgramOf(stale), x.ProgramOf(live));
            if (home is not null && home == other) continue;

            var matched = new List<(Node Stale, Node Live)>();
            Match(x, stale, live, prints, matched);
            var nodes = matched.Select(m => m.Stale).ToArray();
            var bytes = ScanContext.Reclaim(nodes);
            if (bytes < MinBytes) continue;
            gone.Add(stale);
            kept.Add(live);

            var (from, to) = Narrow(x, stale, live, matched);
            var files = nodes.Sum(n => n.Files);
            var sameDisk = stale.Ix == live.Ix;
            var unique = from.Files - files;
            var backup = new[] { from.Path, to.Path }.Any(path => path.Split('\\').Any(p =>
                p.Contains("backup", StringComparison.OrdinalIgnoreCase) || p.Contains("резерв", StringComparison.OrdinalIgnoreCase)));
            var (staleName, liveName) = Say.Pair(from.Path, to.Path);
            yield return (to.Path, x.Make("mirror", Family.Twins, $"«{staleName}» повторяет «{liveName}»",
                backup ? "Одна из папок похожа на резервную копию. Сохраните её, если она нужна для восстановления."
                : !sameDisk ? "Одно и то же лежит на двух дисках. Похоже на резервную копию, поэтому решать вам."
                : home is not null ? "Две копии одной программы на одном диске. Может, так и задумано, поэтому решать вам."
                : "У двух папок совпадает часть файлов. В разных проектах могут понадобиться обе копии. Проверьте, где они лежат.",
                "Живая копия остаётся на месте. Перед поглощением сверю содержимое, несовпавшее не трону.",
                [$"Лишняя: {from.Path}, последняя запись {Say.Date(from.Modified)}",
                 $"Живая: {to.Path}, последняя запись {Say.Date(to.Modified)}",
                 $"Совпало по имени, размеру и времени записи: {Say.Files(files)}",
                 unique > 0 ? $"Есть только в лишней: {Say.Files(unique)}, их не трогаю" : "Ничего уникального в лишней нет"],
                Tier.Orbit, sameDisk && home is null && !backup ? 0.8 : 0.6, nodes, selected: false, anchor: from.Path) with
            {
                Targets = [.. matched.Select(m => x.Target(m.Stale) with { Twin = m.Live.Path })],
            });
        }
    }

    /// Группы одинаковых папок и крупных файлов: улики, от которых поднимаемся к корням копий.
    static IEnumerable<Node[]> Twins(ScanContext x, Dictionary<VolumeIndex, ulong[]> prints)
    {
        var groups = new Dictionary<ulong, List<Node>>();
        foreach (var (ix, print) in prints)
        {
            foreach (var id in x.Watching(ix.Dirs()))
                if (id != ix.Root && ix.Alloc(id) >= Evidence && print[id] != print[ix.Parent(id)]) Put(print[id], new(ix, id));
            foreach (var id in x.Watching(ix.AllFiles()))
                if (ix.Alloc(id) >= Evidence) Put(~FilePrint(ix, id), new(ix, id));
        }
        foreach (var g in x.Watching(groups.Values))
        {
            if (g.Count < 2) continue;
            var fit = x.Watching(g).Where(n => Fits(x, n)).ToArray();
            if (fit.Length < 2) continue;
            // Если совпали и родители, улика учтётся на их уровне.
            if (fit.Select(n => prints[n.Ix][n.Parent.Id]).Distinct().Count() == 1 && fit.All(n => !n.Parent.IsRoot)) continue;
            yield return fit;
        }

        void Put(ulong key, Node n)
        {
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add(n);
        }
    }

    static bool Fits(ScanContext x, Node n)
    {
        for (var at = n; !at.IsRoot; at = at.Parent)
            if (at.IsDir && Rebuildable.Contains(at.Name)) return false;
        var path = n.Path;
        return !x.IsForeign(path) && !x.IsInstalled(path) && !x.Facts.TempDirs.Any(t => ScanContext.IsUnder(path, t));
    }

    /// Поднимаемся, пока имена совпадают: a\x\y и b\x\y приводят к паре (a, b).
    static Pair Climb(Node a, Node b)
    {
        while (a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) && !a.Parent.IsRoot && !b.Parent.IsRoot && a.Parent != b.Parent)
            (a, b) = (a.Parent, b.Parent);
        // У файлов сравниваем содержащие их папки.
        if (!a.IsDir) (a, b) = (a.Parent, b.Parent);
        return string.CompareOrdinal(a.Path, b.Path) <= 0 ? new(a, b) : new(b, a);
    }

    static void Match(ScanContext x, Node stale, Node live, Dictionary<VolumeIndex, ulong[]> prints, List<(Node, Node)> matched)
    {
        if (stale == live) return;
        if (prints[stale.Ix][stale.Id] == prints[live.Ix][live.Id] && stale.Files > 0) { matched.Add((stale, live)); return; }
        var twins = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in x.Watching(live.Children)) twins.TryAdd(n.Name, n);
        foreach (var n in x.Watching(stale.Children))
        {
            if (!twins.TryGetValue(n.Name, out var twin) || twin.IsDir != n.IsDir || n.Ix.IsLink(n.Id) || twin.Ix.IsLink(twin.Id)) continue;
            if (n.IsDir) Match(x, n, twin, prints, matched);
            else if (n.Size > 0 && n.Size == twin.Size && n.Modified == twin.Modified && !SameRecord(n, twin)) matched.Add((n, twin));
        }
    }

    /// Самая глубокая пара папок, в которой лежит почти всё совпавшее: её имя говорит больше, чем корень.
    static (Node, Node) Narrow(ScanContext x, Node stale, Node live, List<(Node Stale, Node Live)> matched)
    {
        var total = matched.Sum(m => m.Stale.Alloc);
        while (true)
        {
            var next = x.Watching(stale.Children).FirstOrDefault(c => c.IsDir &&
                x.Watching(matched).Where(m => m.Stale.Ix.IsInside(m.Stale.Id, c.Id)).Sum(m => m.Stale.Alloc) >= total * 0.95);
            if (next.Ix is null || live.Child(next.Name) is not { IsDir: true } twin) return (stale, live);
            (stale, live) = (next, twin);
        }
    }

    static bool IsStaler(Node a, Node b)
    {
        if (a.Modified != b.Modified) return a.Modified < b.Modified;
        if (a.Files != b.Files) return a.Files < b.Files;
        if (LooksLikeCopy(a.Path) != LooksLikeCopy(b.Path)) return LooksLikeCopy(a.Path);
        if (a.Path.Length != b.Path.Length) return a.Path.Length > b.Path.Length;
        return string.CompareOrdinal(a.Path, b.Path) > 0;
    }

    internal static bool LooksLikeCopy(string path) =>
        new[] { "copy", "копия", "backup", "бэкап", "old", "archive", "архив", "downloads", "загрузки", "temp" }
            .Any(w => path.Contains(w, StringComparison.OrdinalIgnoreCase));

    static bool SameRecord(Node a, Node b) => a.Ix == b.Ix && a.Ix.Target(a.Id) == b.Ix.Target(b.Id);

    static bool Overlap(Node a, Node b) => a.Ix == b.Ix && (a.Ix.IsInside(a.Id, b.Id) || a.Ix.IsInside(b.Id, a.Id));

    static ulong[] Fingerprints(VolumeIndex ix, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var print = new ulong[ix.Limit];
        var order = new List<int> { ix.Root };
        for (var i = 0; i < order.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            foreach (var c in ix.Children(order[i]))
            {
                stop.ThrowIfCancellationRequested();
                if (ix.IsDir(c)) order.Add(c);
            }
        }
        for (var i = order.Count - 1; i >= 0; i--)
        {
            stop.ThrowIfCancellationRequested();
            // Сумма перемешанных отпечатков не зависит от порядка детей.
            var sum = 0x9E3779B97F4A7C15UL;
            foreach (var c in ix.Children(order[i]))
            {
                stop.ThrowIfCancellationRequested();
                sum += Mix(ix.IsDir(c) ? print[c] ^ Mix(XxHash3.HashToUInt64(ix.NameUtf8(c))) : FilePrint(ix, c));
            }
            print[order[i]] = Mix(sum);
        }
        return print;
    }

    static ulong FilePrint(VolumeIndex ix, int id) =>
        Mix(XxHash3.HashToUInt64(ix.NameUtf8(id)) ^ Mix((ulong)ix.Size(id)) ^ Mix(ix.ModifiedUnix(id) * 0x100000001B3UL + 1));

    static ulong Mix(ulong v)
    {
        v = (v ^ (v >> 30)) * 0xBF58476D1CE4E5B9UL;
        v = (v ^ (v >> 27)) * 0x94D049BB133111EBUL;
        return v ^ (v >> 31);
    }
}
