using System.IO.Compression;
using System.Text;
using Gargantua.Core.Junk;

namespace Gargantua.Core.Devour;

/// Проверяет полное содержимое перед переносом в карантин и повторно при окончательном удалении.
public static class TwinCheck
{
    const int Block = 64 << 10;
    internal const int MaxUnpacked = 8192;

    public static string? Refuse(Target t, CancellationToken stop = default) => Compare(t, null, stop);

    /// При окончательном удалении сохраняем номера и метки именно тех копий, с которыми сверяли байты.
    internal static string? Compare(Target t, Dictionary<string, FileStamp>? checkedFiles, CancellationToken stop)
    {
        if (t.Twin is not { } twin) return null;
        try
        {
            if (!PathGuard.Allows(t.Path) && t.Snapshot is null) return "нет описи копии";
            using var parents = FileTree.PinParents(t.Path);
            var p = new byte[Block];
            var q = new byte[Block];
            if (t.Unpacked is { } paths)
            {
                if (paths.Length > MaxUnpacked) return "слишком много распакованных файлов для одновременной проверки";
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                using var zip = ZipFile.Open(t.Path, ZipArchiveMode.Read, Encoding.GetEncoding(866));
                var left = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                if (left.Count == 0 || left.Count != paths.Length) return "неоднозначный состав архива";
                foreach (var entry in zip.Entries)
                {
                    stop.ThrowIfCancellationRequested();
                    if (entry.FullName.EndsWith('/')) continue;
                    var other = Path.Combine(twin, entry.FullName.Replace('/', '\\'));
                    if (!left.Remove(other) || !PathGuard.Allows(other) || !ScanContext.IsUnder(other, twin)) return "изменился состав архива";
                    using var data = entry.Open();
                    if (!Same(data, entry.Length, other, p, q, checkedFiles, stop)) return $"распакованный файл отличается: {entry.Name}";
                }
                return left.Count == 0 ? null : "изменился состав архива";
            }

            if (ScanContext.IsUnder(t.Path, twin) || ScanContext.IsUnder(twin, t.Path)) return "это один и тот же путь";
            var tree = t.Snapshot ?? FileTree.Inspect(t.Path, stop);
            foreach (var (relative, entry) in tree)
            {
                stop.ThrowIfCancellationRequested();
                if (entry.Link) return "в копии есть ссылки";
                var from = relative.Length == 0 ? t.Path : Path.Combine(t.Path, relative);
                var other = relative.Length == 0 ? twin : Path.Combine(twin, relative);
                if (!PathGuard.Allows(other)) return "копия в защищённом месте";
                if (entry.Size < 0)
                {
                    using var chain = FileTree.PinParents(other);
                    using var folder = FileTree.Open(other);
                    if (FileTree.Read(folder, out _) is not { Size: -1, Link: false }) return "папка заменена или стала ссылкой";
                    continue;
                }
                using var source = FileTree.PinParents(from);
                using var data = File.Open(from, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!Same(data, entry.Size, other, p, q, checkedFiles, stop)) return $"{Path.GetFileName(from)}: содержимое отличается";
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            return $"не удалось сверить с копией: {e.Message}";
        }
    }

    static bool Same(Stream data, long length, string other, byte[] p, byte[] q, Dictionary<string, FileStamp>? checkedFiles, CancellationToken stop)
    {
        using var chain = FileTree.PinParents(other);
        using var h = FileTree.Open(other, readOnly: true);
        var stamp = FileTree.Read(h, out var links);
        if (stamp.Link || links != 1 || stamp.Size != length) return false;
        using var live = new FileStream(h, FileAccess.Read);
        while (length > 0)
        {
            stop.ThrowIfCancellationRequested();
            var n = (int)Math.Min(Block, length);
            data.ReadExactly(p.AsSpan(0, n));
            live.ReadExactly(q.AsSpan(0, n));
            if (!p.AsSpan(0, n).SequenceEqual(q.AsSpan(0, n))) return false;
            length -= n;
        }
        if (data.ReadByte() != -1 || live.ReadByte() != -1) return false;
        if (checkedFiles is not null) checkedFiles[other] = stamp;
        return true;
    }

    sealed class Hold : IDisposable
    {
        public readonly List<IDisposable> Files = [];
        public void Dispose() { foreach (var file in Files) file.Dispose(); }
    }

    /// Дерево удаляется по файлу: держим только соответствующую пару. Для ZIP нужны все распакованные файлы.
    internal static IDisposable Pin(Target t, string relative, Dictionary<string, FileStamp> checkedFiles, CancellationToken stop)
    {
        var held = new Hold();
        try
        {
            foreach (var path in t.Unpacked ?? [relative.Length == 0 ? t.Twin! : Path.Combine(t.Twin!, relative)])
            {
                stop.ThrowIfCancellationRequested();
                if (!checkedFiles.TryGetValue(path, out var was)) throw new IOException("нет подтверждённой копии");
                using var parents = FileTree.PinParents(path);
                var file = FileTree.Open(path, readOnly: true);
                held.Files.Add(file);
                if (FileTree.Read(file, out var links) != was || links != 1) throw new IOException("оставляемая копия изменилась");
            }
            return held;
        }
        catch { held.Dispose(); throw; }
    }
}
