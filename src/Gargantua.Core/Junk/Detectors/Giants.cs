namespace Gargantua.Core.Junk.Detectors;

/// Огромное и давно не открывавшееся. Только совет: что из этого дорого, знает хозяин.
public sealed class ColdGiants : IDetector
{
    const long MinBytes = 5L << 30;
    const int QuietDays = 60;

    public string Label => "Остывшие гиганты";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        foreach (var ix in x.Volumes.Values)
        {
            var stack = new Stack<Node>([new Node(ix, ix.Root)]);
            while (stack.Count > 0)
                foreach (var n in stack.Pop().Children)
                {
                    x.Stop.ThrowIfCancellationRequested();
                    if (n.Alloc < MinBytes || x.IsForeign(n.Path)) continue;
                    var idle = Math.Min(x.Days(n.Touched), x.Days(n.Accessed));
                    if (idle < QuietDays) { if (n.IsDir) stack.Push(n); continue; }
                    if (ScanContext.Reclaim([n]) < MinBytes) continue; // ещё одно имя уже показанного файла
                    yield return x.Make("cold-giant", Family.Giants, $"«{Say.Place(n.Path)}» остыл",
                        $"{Say.Size(n.Alloc)} без единого обращения {Say.Days(idle)}. Если жалко удалять, место этому на внешнем диске.",
                        "Сам не трогаю, могу открыть в проводнике.",
                        [n.Path, $"Последнее чтение {Say.Date(n.Accessed)}", $"Последняя запись {Say.Date(n.Modified)}", n.IsDir ? Say.Files(n.Files) : "Один файл"],
                        Tier.Distant, 0.3, [n], selected: false);
                }
        }

        foreach (var game in x.Facts.Games)
        {
            if (x.Find(game.Folder) is not { } dir || dir.Alloc < MinBytes || x.Days(dir.Accessed) < QuietDays) continue;
            yield return x.Make("cold-game", Family.Giants, $"В «{game.Name}» давно не играли",
                $"Последнее известное чтение файлов — {Say.Date(dir.Accessed)}. Проверьте локальные сохранения и синхронизацию перед удалением через лаунчер.",
                "Сам не трогаю, могу открыть в проводнике.",
                [dir.Path, $"{Say.Size(dir.Alloc)}, {Say.Days(x.Days(dir.Accessed))} без запуска"], Tier.Distant, 0.3, [dir], selected: false);
        }
    }
}

/// Рыхлые данные, которые система умеет хранить сжатыми прозрачно для программ (LZX).
public sealed class Squeeze : IDetector
{
    const long MinData = 1L << 30, MinGain = 500L << 20, MinFile = 64 << 10;
    const int QuietDays = 7, MaxDepth = 6;

    static readonly HashSet<string> Loose = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bgra", ".rgba", ".raw", ".yuv", ".bmp", ".tga", ".tif", ".tiff", ".psd", ".wav", ".aif", ".aiff", ".csv", ".tsv", ".json", ".jsonl", ".txt", ".log",
        ".xml", ".html", ".sql", ".pdb", ".ilk", ".obj", ".lib", ".exp", ".dll", ".exe", ".pyd", ".so", ".jar", ".mat", ".fig", ".npy", ".step", ".stp", ".stl", ".igs",
        ".cdw", ".m3d", ".a3d", ".frw", ".chm", ".hlp", ".ttf", ".otf", ".svg", ".js", ".map", ".py", ".pyc", ".h", ".hpp", ".cpp", ".c", ".m", ".p", ".onnx",
    };

    public string Label => "Рыхлые данные под сжатие";

    /// Подходит ли файл. Этим же правилом пользуется само сжатие, чтобы прогноз и дело не расходились.
    public static bool Suits(string name, long size) => size >= MinFile && Loose.Contains(Path.GetExtension(name));

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        foreach (var ix in x.Volumes.Values)
        {
            var loose = LooseBytes(x, ix);
            var stack = new Stack<(Node Dir, int Depth)>([(new Node(ix, ix.Root), 0)]);
            while (stack.Count > 0)
            {
                var (dir, depth) = stack.Pop();
                x.Stop.ThrowIfCancellationRequested();
                if (!dir.IsRoot && !IsContainer(x, dir) && !HoldsTemp(x, dir) && Offer(x, dir) is { } f) { yield return f; continue; }
                // Сюда попадаем из простой папки-полки или когда целиком сжимать невыгодно: ищем выгодное глубже.
                if (depth < MaxDepth)
                    foreach (var c in x.Watching(dir.Children))
                        if (c.IsDir && loose.GetValueOrDefault(c.Id) >= MinData && !x.IsForeign(c.Path) && !IsTemp(x, c)) stack.Push((c, depth + 1));
            }
        }
    }

    /// Полка с папками, а не самостоятельная вещь: файлов прямо в ней почти нет.
    static bool IsContainer(ScanContext x, Node dir)
    {
        var (files, folders) = (0, 0);
        foreach (var c in x.Watching(dir.Children)) { if (c.IsDir) folders++; else files++; }
        return folders > 0 && files <= 3;
    }

    /// Временная папка живёт своей жизнью: там рабочие файлы программ, а старое найдёт детектор мусора.
    static bool IsTemp(ScanContext x, Node dir) => x.Facts.TempDirs.Any(t => ScanContext.IsUnder(dir.Path, t));
    static bool HoldsTemp(ScanContext x, Node dir) => x.Facts.TempDirs.Any(t => ScanContext.IsUnder(t, dir.Path));

    static Finding? Offer(ScanContext x, Node dir)
    {
        if (x.IsRunning(dir.Path)) return null;
        var files = x.FreeFiles(dir).Where(n => Fits(x, n.Ix, n.Id)).ToArray();
        var bytes = ScanContext.Reclaim(files);
        if (bytes < MinData) return null;
        var samples = Sample(files, x.Stop);
        x.Stop.ThrowIfCancellationRequested();
        if (x.Facts.PredictRatio(samples) is not { } ratio) return null;
        var after = (long)(bytes * ratio);
        if (bytes - after < MinGain || ratio > 0.85) return null;
        return x.Make("squeeze", Family.Squeeze, $"Сжать «{Say.Place(dir.Path)}» без удаления",
            "Данные рыхлые: Windows умеет хранить их плотно, а программам отдавать как обычные файлы. Настройки программ менять не нужно.",
            $"Файлы останутся на месте и будут открываться как раньше. {Say.Size(bytes)} превратятся примерно в {Say.Size(after)}.",
            [dir.Path, $"Прогноз снят сжатием живых образцов: {Say.Size(bytes)} → {Say.Size(after)}", Say.Files(files.Length), $"Последняя запись {Say.Date(files.Max(f => f.Modified))}"],
            Tier.Orbit, 0.9, [dir], selected: false, Method.Squeeze) with
        {
            Bytes = bytes, BytesAfter = after, Files = files.Length,
            Targets = [x.Target(dir) with { Compressible = files.Select(f => f.Ix.Reference(f.Id)).ToHashSet() }],
        };
    }

    static bool Fits(ScanContext x, Volume.VolumeIndex ix, int id) =>
        !ix.IsDir(id) && (ix.Flags(id) & (Volume.NodeFlags.NamedData | Volume.NodeFlags.Wof | Volume.NodeFlags.NtfsCompressed | Volume.NodeFlags.Sparse | Volume.NodeFlags.Encrypted | Volume.NodeFlags.Cloud | Volume.NodeFlags.Reparse)) == 0 &&
        ix.Links(id) == 1 && ix.Size(id) >= MinFile && x.Days(ix.Modified(id)) >= QuietDays &&
        x.Days(ix.Created(id)) >= QuietDays && Suits(ix.Name(id), ix.Size(id)) && !x.IsForeign(ix.PathOf(id));

    /// Образцы берём равномерно по объёму: большой файл попадёт в выборку чаще мелкого.
    static string[] Sample(Node[] files, CancellationToken stop)
    {
        const int count = 12;
        var sorted = files.OrderByDescending(f => f.Size).ToArray();
        var total = sorted.Sum(f => f.Size);
        var picked = new List<string>();
        long seen = 0;
        foreach (var f in sorted)
        {
            stop.ThrowIfCancellationRequested();
            var before = seen * count / total;
            seen += f.Size;
            for (var i = before; i < seen * count / total; i++) picked.Add(f.Path);
        }
        return [.. picked];
    }

    static Dictionary<int, long> LooseBytes(ScanContext x, Volume.VolumeIndex ix)
    {
        var sum = new Dictionary<int, long>();
        foreach (var n in x.FreeFiles(new(ix, ix.Root)))
        {
            if (!Fits(x, ix, n.Id)) continue;
            for (var at = ix.Parent(n.Id); ; at = ix.Parent(at))
            {
                sum[at] = sum.GetValueOrDefault(at) + n.Alloc;
                if (at == ix.Root) break;
            }
        }
        return sum;
    }
}
