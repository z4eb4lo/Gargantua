using Gargantua.Core.Volume;

namespace Gargantua.Core.Junk;

public interface IDetector
{
    /// Короткое имя для строки состояния: «Ищу корзины-призраки».
    string Label { get; }
    IEnumerable<Finding> Detect(ScanContext x);
}

/// Узел на конкретном томе: детекторам удобнее, чем пара «индекс и номер».
public readonly record struct Node(VolumeIndex Ix, int Id)
{
    public string Path => Ix.PathOf(Id);
    public string Name => Ix.Name(Id);
    public bool IsDir => Ix.IsDir(Id);
    public long Alloc => Ix.Alloc(Id);
    public long Size => Ix.Size(Id);
    public int Files => Ix.Files(Id);
    public DateTime Modified => Ix.Modified(Id);
    public DateTime Accessed => Ix.Accessed(Id);
    public DateTime Created => Ix.Created(Id);
    public Node Parent => new(Ix, Ix.Parent(Id));
    public bool IsRoot => Id == Ix.Root;

    /// Последний признак жизни: запись или появление на диске.
    public DateTime Touched => Modified > Created ? Modified : Created;

    public IEnumerable<Node> Children
    {
        get
        {
            foreach (var c in Ix.Children(Id).ToArray()) yield return new(Ix, c);
        }
    }

    public Node? Child(string name)
    {
        var c = Ix.Child(Id, name);
        return c < 0 ? null : new(Ix, c);
    }

    public bool Has(string child) => Ix.Child(Id, child) >= 0;
    public bool Is(string name) => Ix.NameIs(Id, name);
}

public sealed class ScanContext
{
    public CancellationToken Stop { get; }

    internal IEnumerable<T> Watching<T>(IEnumerable<T> source)
    {
        Stop.ThrowIfCancellationRequested();
        foreach (var item in source)
        {
            Stop.ThrowIfCancellationRequested();
            yield return item;
        }
        Stop.ThrowIfCancellationRequested();
    }

    public ScanContext(IReadOnlyDictionary<char, VolumeIndex> volumes, SystemFacts facts, CancellationToken stop = default)
    {
        Stop = stop;
        Volumes = volumes;
        Facts = facts;
        _installed = new(Installed);
        _gameDirs = new(() => [.. facts.Games.Select(g => Find(g.Folder)).OfType<Node>()]);
    }

    public IReadOnlyDictionary<char, VolumeIndex> Volumes { get; }
    public SystemFacts Facts { get; }
    public DateTime Now => Facts.Now;

    public Node? Find(string? path)
    {
        if (path is not { Length: >= 3 } || !Volumes.TryGetValue(char.ToUpperInvariant(path[0]), out var ix)) return null;
        var id = ix.Find(path);
        return id < 0 ? null : new(ix, id);
    }

    public double Days(DateTime since) => (Now - since).TotalDays;

    public Target Target(Node n) => new(n.Path, n.IsDir, n.Alloc, n.Files, n.Size, UnixTime.FromDate(n.Modified));

    /// Честный объём с учётом жёстких ссылок, сразу по нескольким томам.
    public static long Reclaim(IEnumerable<Node> nodes) =>
        nodes.GroupBy(n => n.Ix).Sum(g => Volume.Reclaim.Of(g.Key, g.Select(n => n.Id)));

    /// Внутри этой папки кто-то работает прямо сейчас.
    public bool IsRunning(string folder) => Facts.Running.Any(p => IsUnder(p, folder));

    /// Часть установленной программы: лежит в её папке или рядом с тем, на что ссылаются ярлыки и службы.
    public bool IsInstalled(string path) => _installed.Value.Covers(path);

    readonly Lazy<PathSet> _installed;

    PathSet Installed()
    {
        var set = new PathSet();
        foreach (var place in Facts.Apps.Select(a => a.Location).Concat(Facts.References.Select(Path.GetDirectoryName)))
            if (place?.TrimEnd('\\') is { Length: > 3 } p && !IsUnder(p, Facts.UserProfile + '\\' + "source")) set.Add(p, 0);
        return set;
    }

    public bool IsReferenced(string folder) => Facts.References.Any(p => IsUnder(p, folder));

    public static bool IsUnder(string path, string folder)
    {
        folder = folder.TrimEnd('\\', '/');
        return path.Length >= folder.Length && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
               (path.Length == folder.Length || path[folder.Length] is '\\' or '/');
    }

    /// Папка установленной или переносной программы: самый верхний предок, рядом с которым лежит .exe, или место из списка установленных.
    public Node? ProgramOf(Node n)
    {
        Node? top = null;
        for (var at = n; !at.IsRoot; at = at.Parent)
            if (at.IsDir && _hasExe.GetOrAdd(at, static d => d.Children.Any(c => !c.IsDir && c.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))) top = at;
        return top;
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<Node, bool> _hasExe = new();

    readonly HashSet<Node> _claimed = [];
    readonly PathSet _claimedPaths = new();

    /// Эти места уже забирает другая находка: следующие детекторы считают, что их нет.
    public void Claim(IEnumerable<string> paths)
    {
        foreach (var p in Watching(paths))
            if (Find(p) is { } n) { _claimed.Add(n); _claimedPaths.Add(p, 0); }
    }

    /// Файлы папки без игр, ссылок и того, что уже забирают другие находки.
    public IEnumerable<Node> FreeFiles(Node dir)
    {
        var stack = new Stack<Node>([dir]);
        while (stack.Count > 0)
            foreach (var n in stack.Pop().Children)
            {
                Stop.ThrowIfCancellationRequested();
                if (_claimed.Contains(n)) continue;
                if (!n.IsDir) yield return n;
                else if (!n.Ix.IsLink(n.Id) && !n.Is("steamapps") && !_gameDirs.Value.Contains(n)) stack.Push(n);
            }
    }

    readonly Lazy<HashSet<Node>> _gameDirs;

    /// Чужая территория: система, программы, игры, служебные папки инструментов. Искать там личный хлам и дубликаты бессмысленно и опасно.
    public bool IsForeign(string path) => Devour.PathGuard.PrivateArea(path, Facts.UserProfile) || _claimedPaths.Covers(path) ||
        IsUnder(path, Facts.Windows) || Facts.ProgramFiles.Any(p => IsUnder(path, p)) || IsUnder(path, Facts.ProgramData) ||
        IsUnder(path, Path.Combine(Facts.UserProfile, "AppData")) || Facts.Games.Any(g => IsUnder(path, g.Folder)) ||
        path.StartsWith(Facts.UserProfile + @"\.", StringComparison.OrdinalIgnoreCase) || Facts.CacheRoots.Values.Any(c => IsUnder(path, c)) ||
        path.Contains(@"\resources\app", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase) ||
        path.Contains(@"\$", StringComparison.Ordinal) || path.Contains(@"\System Volume Information", StringComparison.OrdinalIgnoreCase);

    public Finding Make(string kind, Family family, string title, string why, string after, IEnumerable<string> facts,
        Tier tier, double confidence, IReadOnlyList<Node> nodes, bool selected, Method? method = null, string? anchor = null) => new()
    {
        Anchor = anchor ?? (nodes.Count == 1 ? nodes[0].Path : ""),
        Kind = kind, Family = family, Title = title, Why = why, After = after, Facts = [.. facts], Tier = tier, Confidence = confidence,
        Targets = [.. nodes.Select(Target)],
        Bytes = Reclaim(nodes),
        Files = nodes.Sum(n => n.Files),
        Touched = nodes.Count == 0 ? null : nodes.Max(n => n.Modified),
        Selected = selected,
        Method = method ?? tier switch { Tier.Falling => Method.Delete, Tier.Orbit => Method.Quarantine, _ => Method.Advice },
    };
}

/// Русские числа и размеры для текстов находок.
public static class Say
{
    static readonly System.Globalization.CultureInfo Ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => string.Create(Ru, $"{bytes / (double)(1L << 40):0.0} ТБ"),
        >= 1L << 30 => string.Create(Ru, $"{bytes / (double)(1L << 30):0.0} ГБ"),
        >= 1L << 20 => string.Create(Ru, $"{bytes / (double)(1L << 20):0} МБ"),
        >= 1L << 10 => string.Create(Ru, $"{bytes / (double)(1L << 10):0} КБ"),
        _ => $"{bytes} Б",
    };

    public static string Count(long n, string one, string few, string many)
    {
        var (d, h) = (n % 10, n % 100);
        var word = d == 1 && h != 11 ? one : d is >= 2 and <= 4 && h is not (>= 12 and <= 14) ? few : many;
        return string.Create(Ru, $"{n:N0} {word}");
    }

    static readonly HashSet<string> Vague = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "lib", "libs", "win64", "win-x64", "x64", "data", "render", "work", "out", "output", "outputs", "blobs", "venv", ".venv", "target", "build", "dist", "src",
        "app", "apps", "site-packages", "cache", "new-chat", "runs", "models", "files", "release", "debug", "assets", "backends", "ide", "toolbox", "film", "nuget", "packages", "current", "latest",
    };

    /// Понятное имя места: «matlab\bin\win64» вместо «win64».
    public static string Place(string path)
    {
        var parts = path.TrimEnd('\\').Split('\\');
        var from = parts.Length - 1;
        while (from > 1 && parts.Length - from < 3 && (Vague.Contains(parts[from]) || parts[from].All(c => char.IsDigit(c) || c is '-' or '.'))) from--;
        return string.Join('\\', parts[from..]);
    }

    /// Имена двух похожих мест так, чтобы их можно было различить: «старый\app» и «новый\app».
    public static (string A, string B) Pair(string a, string b)
    {
        var (x, y) = (Place(a), Place(b));
        if (!x.Equals(y, StringComparison.OrdinalIgnoreCase)) return (x, y);
        var (p, q) = (a.TrimEnd('\\').Split('\\'), b.TrimEnd('\\').Split('\\'));
        var tail = x.Split('\\').Length;
        for (var i = tail + 1; i <= Math.Min(p.Length, q.Length); i++)
        {
            if (p[^i].Equals(q[^i], StringComparison.OrdinalIgnoreCase)) continue;
            var gap = i > tail + 1 ? @"\…\" : @"\";
            return (p[^i] + gap + x, q[^i] + gap + y);
        }
        return (a, b);
    }

    public static string Files(long n) => Count(n, "файл", "файла", "файлов");
    public static string Days(double days) => Count((long)Math.Round(days), "день", "дня", "дней");
    public static string Date(DateTime utc) => utc.ToLocalTime().ToString("d MMMM yyyy", Ru);
}
