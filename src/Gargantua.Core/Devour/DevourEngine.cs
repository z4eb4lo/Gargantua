using System.Diagnostics;
using Gargantua.Core.Junk;

namespace Gargantua.Core.Devour;

public sealed record DevourProgress(string FindingId, string Stage, string? Path, long Bytes, int Files, bool Done);

public sealed record DevourOutcome(string FindingId, string Title, Method Method, long Bytes, int Files, int SkippedCount, IReadOnlyList<Skip> Skipped, string? QuarantineId);

/// Freed: сколько места прибавилось на дисках на самом деле, по данным системы, а не по сумме размеров.
public sealed record DevourReport(DateTime At, double Seconds, long Freed, long Held, IReadOnlyList<DevourOutcome> Outcomes, IReadOnlyDictionary<char, (long Before, long After)> Drives);

/// Исполняет выбранное: удаляет, уносит в карантин или сжимает, по одной находке за раз.
public sealed class DevourEngine(Quarantine quarantine, DateTime scannedAt)
{
    public DevourReport Run(IReadOnlyList<Finding> findings, Action<DevourProgress>? report = null, CancellationToken stop = default)
    {
        var clock = Stopwatch.StartNew();
        var before = FreeSpace();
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
                if (f.Prelude is { } command) Execute(command);
                if (f.Recipe is { } recipe) WriteRecipe(recipe);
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
                        foreach (var t in f.Targets) SqueezeFolder(t.Path, tally, Gone, stop);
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
        var after = FreeSpace();
        var drives = before.Where(b => after.ContainsKey(b.Key)).ToDictionary(b => b.Key, b => (b.Value, after[b.Key]));
        return new(DateTime.UtcNow, clock.Elapsed.TotalSeconds, drives.Values.Sum(d => d.Item2 - d.Value),
            outcomes.Where(o => o.QuarantineId is not null).Sum(o => o.Bytes), outcomes, drives);
    }

    /// Сжимает папку на месте по тому же правилу, по которому строился прогноз.
    public static void SqueezeFolder(string folder, Tally tally, Action<string, long>? onGone = null, CancellationToken stop = default)
    {
        if (!PathGuard.Allows(folder)) { tally.Skip(folder, "защищённое место"); return; }
        var quiet = DateTime.UtcNow.AddDays(-7);
        const FileAttributes no = FileAttributes.Compressed | FileAttributes.Encrypted | FileAttributes.SparseFile | FileAttributes.ReparsePoint | FileAttributes.Offline;
        var files = new DirectoryInfo(folder)
            .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(f => (f.Attributes & no) == 0 && f.LastWriteTimeUtc < quiet && Junk.Detectors.Squeeze.Suits(f.Name, f.Length) && !f.FullName.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase));
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 3), CancellationToken = stop }, file =>
        {
            try
            {
                var before = Squeezer.SizeOnDisk(file.FullName);
                if (before < file.Length / 10 * 9) return; // уже сжат раньше
                if (Squeezer.Squeeze(file.FullName) != SqueezeOutcome.Squeezed) return;
                var won = Math.Max(0, before - Squeezer.SizeOnDisk(file.FullName));
                tally.Gone(won);
                onGone?.Invoke(file.FullName, won);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { tally.Skip(file.FullName, e.Message); }
        });
    }

    static void WriteRecipe(Recipe recipe)
    {
        var path = recipe.Path;
        for (var i = 2; File.Exists(path); i++)
        {
            if (File.ReadAllText(path) == recipe.Text) return;
            path = Path.Combine(Path.GetDirectoryName(recipe.Path)!, $"{Path.GetFileNameWithoutExtension(recipe.Path)}.{i}{Path.GetExtension(recipe.Path)}");
        }
        File.WriteAllText(path, recipe.Text);
    }

    static void Execute(string command)
    {
        var parts = command.Split(' ', 2);
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, parts[0]), parts.Length > 1 ? parts[1] : "") { CreateNoWindow = true, UseShellExecute = false })
                      ?? throw new InvalidOperationException($"Не запустилось: {command}");
        if (!p.WaitForExit(TimeSpan.FromMinutes(5))) { p.Kill(); throw new InvalidOperationException($"Не дождался: {command}"); }
        if (p.ExitCode != 0) Log.Write($"{command}: код {p.ExitCode}");
    }

    static Dictionary<char, long> FreeSpace() =>
        DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true }).ToDictionary(d => d.Name[0], d => d.TotalFreeSpace);
}
