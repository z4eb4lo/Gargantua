using System.Diagnostics;
using Gargantua.Core.Junk;

namespace Gargantua.Core.Devour;

public sealed record DevourProgress(string FindingId, string Stage, string? Path, long Bytes, int Files, bool Done);

public sealed record DevourOutcome(string FindingId, string Title, Method Method, long Bytes, int Files, int SkippedCount, IReadOnlyList<Skip> Skipped, string? QuarantineId);

/// Freed: изменение свободного места со знаком на сопоставимых томах, включая влияние других процессов.
public sealed record DevourReport(DateTime At, double Seconds, long Freed, long Held, IReadOnlyList<DevourOutcome> Outcomes, IReadOnlyDictionary<char, (long Before, long After, long Total)> Drives)
{
    public override string ToString()
    {
        var change = Drives.Count == 0 ? "нет данных" : Freed switch
        {
            > 0 => "+" + Say.Size(Freed),
            < 0 => "−" + Say.Size(-Freed),
            _ => Say.Size(0),
        };
        return $"Поглощение: обработано находок {Outcomes.Count}, пропущено файлов {Outcomes.Sum(o => o.SkippedCount)}, " +
            $"перенесено в карантин {Say.Size(Held)}. Изменение свободного места по данным Windows на томах, доступных до и после: {change}";
    }
}

/// Исполняет выбранное: удаляет, уносит в карантин или сжимает, по одной находке за раз.
public sealed class DevourEngine(Quarantine quarantine, DateTime scannedAt)
{
    public DevourReport Run(IReadOnlyList<Finding> findings, Action<DevourProgress>? report = null, CancellationToken stop = default)
    {
        var clock = Stopwatch.StartNew();
        var before = ReadSpace();
        var keep = quarantine.Reserved();
        foreach (var path in findings.SelectMany(f => f.Targets).SelectMany(t => t.Keep)) keep.Add(path, 0);
        var outcomes = new List<DevourOutcome>();
        foreach (var f in findings.Where(f => f.Method != Method.Advice).OrderBy(ScanEngine.Rank))
        {
            if (stop.IsCancellationRequested) break;
            var last = 0L;
            long bytes = 0;
            var files = 0;
            void Gone(string path, long size)
            {
                Interlocked.Add(ref bytes, size);
                Interlocked.Increment(ref files);
                var now = Environment.TickCount64;
                if (now - Interlocked.Read(ref last) < 50) return;
                Interlocked.Exchange(ref last, now);
                report?.Invoke(new(f.Id, "Поглощаю", path, Interlocked.Read(ref bytes), files, false));
            }

            report?.Invoke(new(f.Id, f.Targets.Any(t => t.Twin is not null) ? "Сверяю с живой копией" : "Поглощаю", f.Anchor, 0, 0, false));
            var tally = new Tally();
            string? held = null;
            try
            {
                if (f.Targets.Any(t => keep.Touches(t.Path))) throw new InvalidOperationException("эта копия нужна для восстановления другой находки");
                if (f.Recipe is { } recipe) WriteRecipe(recipe, f.Targets);
                switch (f.Method)
                {
                    case Method.Delete:
                        var remover = new Remover(scannedAt, Gone, stop);
                        foreach (var t in f.Targets) remover.Delete(t, tally);
                        break;
                    case Method.Quarantine:
                        var batch = quarantine.Swallow(f, out tally, Gone, stop);
                        if (batch.Items.Count > 0) held = batch.Id;
                        break;
                    case Method.Squeeze:
                        foreach (var t in f.Targets) SqueezeFolder(t, tally, Gone, stop);
                        break;
                }
            }
            catch (OperationCanceledException) { tally.Skip(f.Anchor, "остановлено"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                tally.Skip(f.Anchor, e.Message);
                Log.Write($"Поглощение «{f.Title}»: {e}");
            }
            outcomes.Add(new(f.Id, f.Title, f.Method, tally.Bytes, tally.Files, tally.SkippedCount, tally.Skipped, held));
            report?.Invoke(new(f.Id, "Готово", null, tally.Bytes, tally.Files, true));
        }
        var after = ReadSpace();
        var drives = before.Where(b => after.TryGetValue(b.Key, out var a) && a.Total == b.Value.Total)
            .ToDictionary(b => b.Key, b => (Before: b.Value.Free, After: after[b.Key].Free, b.Value.Total));
        return new(DateTime.UtcNow, clock.Elapsed.TotalSeconds, drives.Values.Sum(d => d.After - d.Before),
            outcomes.Where(o => o.QuarantineId is not null).Sum(o => o.Bytes), outcomes, drives);
    }

    /// Сжимаем только объекты прогноза по их прежним путям. Новые файлы сюда не попадают.
    void SqueezeFolder(Target target, Tally tally, Action<string, long> onGone, CancellationToken stop)
    {
        if (!PathGuard.Allows(target.Path) || target.Snapshot is not { } entries || target.Compressible is not { } selected)
            throw new IOException("защищённое место или нет описи");
        var files = entries.Where(e => e.Key.Length > 0 && e.Value.Size >= 0 && selected.Contains(e.Value.Id));
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 3), CancellationToken = stop }, entry =>
        {
            var path = Path.Combine(target.Path, entry.Key);
            try
            {
                if (!PathGuard.Allows(path) || !ScanContext.IsUnder(path, target.Path) || entry.Value.Link ||
                    !Junk.Detectors.Squeeze.Suits(path, entry.Value.Size)) throw new IOException("файл нельзя сжать");
                using var parents = FileTree.PinParents(path);
                using var file = FileTree.Open(path, readOnly: true);
                if (FileTree.Read(file, out var links, scannedAt) != entry.Value || links != 1) throw FileTree.Changed();
                var before = Squeezer.SizeOnDisk(path);
                if (before < entry.Value.Size / 10 * 9) return;
                var result = Squeezer.Squeeze(file);
                if (result == SqueezeOutcome.Skipped) throw new IOException("Windows не приняла сжатие");
                if (result != SqueezeOutcome.Squeezed) return;
                var won = Math.Max(0, before - Squeezer.SizeOnDisk(path));
                tally.Gone(won);
                onGone(path, won);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { tally.Skip(path, e.Message); }
        });
    }

    static void WriteRecipe(Recipe recipe, IReadOnlyList<Target> targets)
    {
        var folder = Path.GetDirectoryName(recipe.Path)!;
        if (!PathGuard.Allows(recipe.Path) || Path.GetFileName(recipe.Path) != "requirements.gargantua.txt" ||
            !targets.All(t => ScanContext.IsUnder(t.Path, folder))) throw new IOException("нельзя сохранить опись вне проекта");
        using var parents = FileTree.PinParents(recipe.Path);
        var path = recipe.Path;
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(folder, $"requirements.gargantua.{i}.txt");
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(System.Text.Encoding.UTF8.GetBytes(recipe.Text));
        output.Flush(flushToDisk: true);
    }

    /// Том может исчезнуть между проверкой готовности и чтением. Его отсутствие не отменяет сделанное на других.
    public static Dictionary<char, (long Total, long Free)> ReadSpace()
    {
        var result = new Dictionary<char, (long, long)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d is { DriveType: DriveType.Fixed, IsReady: true }) result[d.Name[0]] = (d.TotalSize, d.TotalFreeSpace);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Свободное место на {d.Name}: {e.Message}");
            }
        }
        return result;
    }
}
