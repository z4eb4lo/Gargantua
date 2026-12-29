using Gargantua.Core.Junk;

namespace Gargantua.Core.Devour;

/// Проверяет перед самым поглощением, что остающаяся копия на месте и действительно такая же.
public static class TwinCheck
{
    const int Block = 4 << 20;
    /// В больших папках содержимое сверяем выборочно: крупнейшие файлы и равномерная выборка остальных.
    const int Largest = 4, Spread = 28;

    /// null, если копия подтверждена, иначе причина отказа.
    public static string? Refuse(Target t, CancellationToken stop = default)
    {
        if (t.Twin is not { } twin) return null;
        try
        {
            return t.IsDir ? RefuseFolder(t.Path, twin, stop) : RefuseFile(new(t.Path), new(twin), full: true, stop);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"не удалось сверить с копией: {e.Message}"; }
    }

    static string? RefuseFolder(string path, string twin, CancellationToken stop)
    {
        if (!Directory.Exists(twin)) return "живой копии больше нет";
        var files = new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).ToArray();
        foreach (var f in files)
        {
            stop.ThrowIfCancellationRequested();
            var other = new FileInfo(Path.Combine(twin, Path.GetRelativePath(path, f.FullName)));
            if (RefuseFile(f, other, full: false, stop) is { } reason) return $"{f.Name}: {reason}";
        }
        var step = Math.Max(1, files.Length / Spread);
        var sample = files.OrderByDescending(f => f.Length).Take(Largest).Concat(files.Where((_, i) => i % step == 0)).DistinctBy(f => f.FullName);
        foreach (var f in sample)
            if (!SameContent(f.FullName, Path.Combine(twin, Path.GetRelativePath(path, f.FullName)), stop)) return $"{f.Name}: содержимое отличается";
        return null;
    }

    static string? RefuseFile(FileInfo file, FileInfo twin, bool full, CancellationToken stop)
    {
        if (!twin.Exists) return "живой копии больше нет";
        if (twin.Length != file.Length) return "копии разного размера";
        return full && !SameContent(file.FullName, twin.FullName, stop) ? "содержимое отличается" : null;
    }

    static bool SameContent(string a, string b, CancellationToken stop)
    {
        using var x = File.OpenHandle(a, options: FileOptions.SequentialScan, share: FileShare.ReadWrite | FileShare.Delete);
        using var y = File.OpenHandle(b, options: FileOptions.SequentialScan, share: FileShare.ReadWrite | FileShare.Delete);
        var (p, q) = (GC.AllocateUninitializedArray<byte>(Block), GC.AllocateUninitializedArray<byte>(Block));
        for (long at = 0; ; at += Block)
        {
            stop.ThrowIfCancellationRequested();
            var n = RandomAccess.Read(x, p, at);
            var m = RandomAccess.Read(y, q, at);
            if (n != m || !p.AsSpan(0, n).SequenceEqual(q.AsSpan(0, m))) return false;
            if (n < Block) return true;
        }
    }
}
