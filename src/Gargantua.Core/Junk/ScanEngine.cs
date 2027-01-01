using System.Collections.Concurrent;
using System.Diagnostics;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk.Detectors;
using Gargantua.Core.Platform;
using Gargantua.Core.Volume;

namespace Gargantua.Core.Junk;

public sealed record DriveState(char Letter, long Total, long Free, long Files);

public sealed record ScanProgress(double Fraction, string Stage, long Files, IReadOnlyDictionary<char, double> Drives, Finding? Found = null);

public sealed record ScanResult(DateTime At, double Seconds, long Files, long Folders, IReadOnlyList<DriveState> Drives, IReadOnlyList<Finding> Findings)
{
    /// Сколько уйдёт насовсем или сожмётся, если принять всё отмеченное.
    public long Selected => Findings.Where(f => f.Selected).Sum(Gain);
    public long Everything => Findings.Where(f => f.Method != Method.Advice).Sum(Gain);
    public static long Gain(Finding f) => f.BytesAfter is { } after ? f.Bytes - after : f.Bytes;
}

public sealed class ScanEngine(string scratch, Func<Finding, bool>? isIgnored = null)
{
    public static IReadOnlyList<IDetector> Detectors { get; } =
    [
        new DeadBins(), new ForgottenBin(), new OrphanInstallers(), new DriverWrappers(), new StuckImage(), new UpdateLeftovers(),
        new TornDownloads(), new StaleTemp(), new Traces(), new AppCaches(), new PackageCaches(), new OldVersions(), new GameTails(),
        new BuildLeftovers(), new SpentInstallers(), new UnpackedArchives(), new DuplicateFiles(), new Leftovers(),
    ];

    /// Идёт первым: всё внутри лишней копии уйдёт вместе с ней, другим находкам там искать нечего.
    static readonly IDetector Vanguard = new MirrorTrees();

    /// Идут последними: им нужно знать, что уже забрали остальные.
    static readonly IReadOnlyList<IDetector> Afterthoughts = [new ColdGiants(), new Squeeze()];

    public ScanResult Run(Action<ScanProgress>? report = null, CancellationToken stop = default)
    {
        var clock = Stopwatch.StartNew();
        var started = DateTime.UtcNow;
#if WINDOWS
        var letters = DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true, DriveFormat: "NTFS" }).Select(d => d.Name[0]).ToArray();
#else
        // На Linux тома — реальные ФС из /proc/mounts под псевдобуквами «C», «D», …
        var letters = Mounts.All().Select(m => m.Letter).ToArray();
#endif
        var share = new ConcurrentDictionary<char, double>(letters.Select(l => KeyValuePair.Create(l, 0.0)));
        var volumes = new ConcurrentDictionary<char, VolumeIndex>();
        SystemFacts? facts = null;
        var seen = new ConcurrentDictionary<char, long>(letters.Select(l => KeyValuePair.Create(l, 0L)));

        const double reading = 0.7; // доля шкалы, отведённая чтению $MFT
        var gate = new Lock();
        void Tick(string stage, double extra = 0, Finding? found = null)
        {
            lock (gate) report?.Invoke(new(share.Values.Average() * reading + extra * (1 - reading), stage, seen.Values.Sum(), new Dictionary<char, double>(share), found));
        }

        var last = 0L;
        Parallel.Invoke(new ParallelOptions { CancellationToken = stop },
        [
            () => facts = FactsCollector.Collect(scratch, stop),
            .. letters.Select(letter => (Action)(() =>
            {
                var ix = volumes[letter] = MftReader.Read(letter, (part, files) =>
                {
                    (share[letter], seen[letter]) = (part, files);
                    if (Environment.TickCount64 - Interlocked.Read(ref last) < 40) return;
                    Interlocked.Exchange(ref last, Environment.TickCount64);
                    Tick($"Читаю оглавление диска {letter}");
                }, stop);
                (share[letter], seen[letter]) = (1, ix.Files(ix.Root));
                Tick($"Диск {letter} прочитан");
            })),
        ]);

        var context = new ScanContext(volumes, facts!, stop);
        var found = new ConcurrentBag<Finding>();
        var done = 0;
        var total = 1 + Detectors.Count + Afterthoughts.Count;
        void Hunt(IDetector detector)
        {
            Tick(detector.Label, (double)Volatile.Read(ref done) / total);
            var spent = Stopwatch.StartNew();
            foreach (var f in Guarded(detector, context))
            {
                stop.ThrowIfCancellationRequested();
                if (f.Method != Method.Advice && f.Targets.Any(t => !PathGuard.Allows(t.Path))) continue;
                found.Add(f);
                if (isIgnored?.Invoke(f) == true) continue;
                Tick(detector.Label, (double)Volatile.Read(ref done) / total, f);
            }
            Interlocked.Increment(ref done);
            Log.Write($"{detector.GetType().Name}: {spent.Elapsed.TotalSeconds:0.0} с");
        }

        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = stop };
        Hunt(Vanguard);
        context.Claim(found.Where(f => f.Selected || isIgnored?.Invoke(f) == true).SelectMany(f => f.Targets).Select(t => t.Path));
        Parallel.ForEach(Detectors, parallel, Hunt);
        context.Claim(Untangle(found, isIgnored, stop).Where(f => f.Selected).SelectMany(f => f.Targets).Select(t => t.Path));
        Parallel.ForEach(Afterthoughts, parallel, Hunt);

        Target Remember(Target t)
        {
            stop.ThrowIfCancellationRequested();
            return context.Find(t.Path) is { } n ? t with { Snapshot = FileTree.FromIndex(n, t.Compressible, stop) } : t;
        }
        var clean = Untangle(found, isIgnored, stop).Select(f => f.Method == Method.Advice ? f :
            f with { Targets = [.. f.Targets.Select(Remember)] }).ToArray();
        stop.ThrowIfCancellationRequested();
        Tick("Готово", 1);
        return new(started, clock.Elapsed.TotalSeconds, seen.Values.Sum(), volumes.Values.Sum(v => (long)v.DirCount),
            [.. volumes.Values.OrderBy(v => v.Drive).Select(v => new DriveState(v.Drive, v.TotalBytes, v.FreeBytes, v.Files(v.Root)))],
            clean);
    }

    /// Сломанный детектор не должен отменять находки остальных.
    static IEnumerable<Finding> Guarded(IDetector detector, ScanContext context)
    {
        using var e = detector.Detect(context).GetEnumerator();
        while (true)
        {
            Finding f;
            context.Stop.ThrowIfCancellationRequested();
            try { if (!e.MoveNext()) yield break; f = e.Current; }
            catch (Exception x) when (x is not OperationCanceledException) { Log.Write($"Детектор {detector.GetType().Name}: {x}"); yield break; }
            yield return f;
        }
    }

    /// Убирает пересечения: ничто не считается дважды, и ни одна оставляемая копия не попадает под удаление в соседней находке.
    public static IReadOnlyList<Finding> Untangle(IEnumerable<Finding> all, Func<Finding, bool>? isIgnored = null) =>
        Untangle(all, isIgnored, default);

    static IReadOnlyList<Finding> Untangle(IEnumerable<Finding> all, Func<Finding, bool>? isIgnored, CancellationToken stop)
    {
        var taken = new PathSet();
        var guarded = new PathSet();
        var result = new List<Finding>();
        var ids = new HashSet<string>();
        var ordered = all.OrderBy(Rank).ThenByDescending(f => f.Confidence).ThenByDescending(f => f.Bytes).ThenBy(f => f.Id, StringComparer.Ordinal).ToArray();
        // Исключение действует и внутри других находок, даже если у них выше приоритет.
        if (isIgnored is not null)
            foreach (var t in ordered.Where(isIgnored).SelectMany(f => f.Targets))
            {
                stop.ThrowIfCancellationRequested();
                guarded.Add(t.Path, 0);
            }
        foreach (var f in ordered)
        {
            stop.ThrowIfCancellationRequested();
            if (isIgnored?.Invoke(f) == true) continue;
            var keep = new PathSet();
            foreach (var path in f.Targets.SelectMany(t => t.Keep)) keep.Add(path, 0);
            var left = f.Targets.Where(t => !taken.Touches(t.Path) && !guarded.Touches(t.Path) &&
                !keep.Touches(t.Path) && !t.Keep.Any(taken.Touches)).ToArray();
            if (left.Length == 0 || !ids.Add(f.Id)) continue;
            var bytes = Math.Min(f.Bytes, left.Sum(t => t.Bytes));
            result.Add(left.Length == f.Targets.Count ? f : f with
            {
                Targets = left, Bytes = bytes, Files = left.Sum(t => t.Files),
                BytesAfter = f.BytesAfter is { } after && f.Bytes > 0 ? (long)(after * (bytes / (double)f.Bytes)) : null,
            });
            if (f.Method == Method.Advice) continue;
            foreach (var t in left)
            {
                stop.ThrowIfCancellationRequested();
                taken.Add(t.Path, t.Bytes);
                foreach (var twin in t.Keep) guarded.Add(twin, 0);
            }
        }
        return [.. result.OrderBy(f => f.Tier).ThenByDescending(ScanResult.Gain)];
    }

    /// Порядок разбора и порядок поглощения. Копии первыми: их содержимое сверяется с живым двойником, пока тот цел.
    public static int Rank(Finding f) => f switch
    {
        { Method: Method.Advice } => 9,
        { Method: Method.Squeeze } => 8,
        { Kind: "mirror", Selected: true } => 0,
        { Tier: Tier.Falling } => 1,
        { Selected: true } => 2,
        _ => 3,
    };
}

/// Множество путей с вопросами «накрыт ли этот путь» и «сколько уже взято внутри него».
public sealed class PathSet
{
    readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> _under = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string path, long bytes)
    {
        path = path.TrimEnd('\\', '/');
        if (!_paths.Add(path)) return;
        for (var up = Path.GetDirectoryName(path); up is not null; up = Path.GetDirectoryName(up))
        {
            var key = up.TrimEnd('\\', '/');
            _under[key] = _under.GetValueOrDefault(key) + bytes;
        }
    }

    /// Сам путь или его предок уже в наборе.
    public bool Covers(string path)
    {
        for (var at = path.TrimEnd('\\', '/'); !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at)?.TrimEnd('\\', '/'))
            if (_paths.Contains(at)) return true;
        return false;
    }

    public long Under(string path) => _under.GetValueOrDefault(path.TrimEnd('\\', '/'));
    public bool Touches(string path) => Covers(path) || _under.ContainsKey(path.TrimEnd('\\', '/'));
}
