using System.ComponentModel;
using System.Runtime.InteropServices;
using Gargantua.Core.Junk;
using Gargantua.Core.Platform;
using Gargantua.Core.Volume;
using Microsoft.Win32.SafeHandles;

namespace Gargantua.Core.Devour;

/// Номер записи NTFS вместе с поколением. Changed меняется и при переименовании, в отличие от даты записи.
internal readonly record struct FileStamp(uint Volume, ulong Id, long Changed, long Size, uint Modified, bool Link)
{
    public static FileStamp From(VolumeIndex ix, int id) => new(ix.Serial, ix.Reference(id), ix.Changed(id),
        ix.IsDir(id) ? -1 : ix.Size(id), ix.IsDir(id) ? 0 : ix.ModifiedUnix(id), ix.IsLink(id));
}

/// При скане берём опись из индекса. Перед действием сверяем все имена и записи, без перехода по ссылкам.
internal static unsafe partial class FileTree
{
    internal static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

#if WINDOWS
    const uint Delete = 0x10000;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Info
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint Volume, High, Low, Links, IdHigh, IdLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Basic { public long Created, Accessed, Written, Changed; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct StreamInfo
    {
        public uint Next, NameBytes;
        public long Size, Allocation;
        public fixed char Name[32];
    }

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int GetFileInformationByHandle(SafeFileHandle h, out Info info);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int GetFileInformationByHandleEx(SafeFileHandle h, int kind, out Basic info, int bytes);
    [LibraryImport("kernel32", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static partial int GetStreams(SafeFileHandle h, int kind, out StreamInfo info, int bytes);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int SetFileInformationByHandle(SafeFileHandle h, int kind, in uint flags, int bytes);
    [LibraryImport("kernel32", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static unsafe partial int Rename(SafeFileHandle h, int kind, byte* info, int bytes);

    static IOException Error(int code) => new(new Win32Exception(code).Message, unchecked((int)0x80070000) | code);

    internal static SafeFileHandle Open(string path, bool remove = false, bool pin = false, bool readOnly = false)
    {
        var access = readOnly ? Kernel32.GenericRead : Kernel32.FileReadAttributes | (remove ? Delete : 0) | (pin ? Kernel32.FileReadData : 0);
        var share = pin ? 3u : remove || readOnly ? 1u : Kernel32.ShareAll;
        var h = Kernel32.CreateFile(@"\\?\" + path, access, share, 0, Kernel32.OpenExisting,
            Kernel32.BackupSemantics | Kernel32.OpenReparsePoint, 0);
        if (!h.IsInvalid) return h;
        var error = Marshal.GetLastPInvokeError();
        h.Dispose();
        throw Error(error);
    }

    internal static FileStamp Read(SafeFileHandle h, out uint links, DateTime scanned = default)
    {
        if (GetFileInformationByHandle(h, out var i) == 0 || GetFileInformationByHandleEx(h, 0, out var b, Marshal.SizeOf<Basic>()) == 0)
            throw Error(Marshal.GetLastPInvokeError());
        var attributes = (FileAttributes)i.Attributes;
        var dir = (attributes & FileAttributes.Directory) != 0;
        if (!dir && scanned != default && (b.Written > scanned.ToFileTimeUtc() || b.Created > scanned.ToFileTimeUtc()))
            throw Changed();
        const FileAttributes recallOnData = (FileAttributes)0x00400000;
        if ((attributes & (FileAttributes.Offline | recallOnData)) != 0) throw new IOException("содержимое находится в облаке");
        links = i.Links;
        return new(i.Volume, ((ulong)i.IdHigh << 32) | i.IdLow, b.Changed, dir ? -1 : ((long)i.High << 32) | i.Low,
            dir ? 0 : UnixTime.FromFileTime(b.Written), (attributes & FileAttributes.ReparsePoint) != 0);
    }

    /// После обрыва удаления одного отсутствия по пути недостаточно: файл могли переименовать.
    internal static bool ConfirmGone(string path, FileStamp expected)
    {
        using var parents = PinParents(path);
        try { using var existing = Open(path); return false; }
        catch (IOException e) when (e.HResult == unchecked((int)0x80070002)) // ERROR_FILE_NOT_FOUND
        {
            return MftReader.ConfirmedAbsent(path[0], expected.Volume, expected.Id);
        }
    }

    /// Сравнение двойников охватывает только основной поток. Именованные данные считаем отдельной ценностью.
    internal static unsafe void VerifyStreams(SafeFileHandle h, bool directory)
    {
        const int fileStreamInfo = 7, noStreams = 38;
        if (GetStreams(h, fileStreamInfo, out var info, sizeof(StreamInfo)) == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (directory && error == noStreams) return;
            if (error is not (122 or 234)) throw Error(error);
        }
        else if (info.Next == 0 && (directory && info.NameBytes == 0 ||
            info.NameBytes == 14 && new ReadOnlySpan<char>(info.Name, 7).SequenceEqual("::$DATA"))) return;
        throw new IOException("есть дополнительные потоки данных NTFS");
    }

    /// Удаление именно проверенной записи. Атрибут read-only у оставшихся жёстких ссылок не меняется.
    internal static void Unlink(SafeFileHandle h)
    {
        const int fileDispositionInfoEx = 21;
        const uint deleteIgnoringReadOnly = 1 | 16;
        if (SetFileInformationByHandle(h, fileDispositionInfoEx, deleteIgnoringReadOnly, sizeof(uint)) == 0)
            throw Error(Marshal.GetLastPInvokeError());
    }

    /// FILE_RENAME_INFO с нулевым ReplaceIfExists: не перезаписываем даже при конфликте в последний момент.
    internal static unsafe FileStamp Move(string from, string to, FileStamp expected)
    {
        using var h = Open(from, remove: true);
        if (Read(h, out _) != expected || expected.Link) throw Changed();
        const int fileRenameInfo = 3;
        var full = @"\\?\" + to;
        var offset = 2 * IntPtr.Size;
        var bytes = full.Length * sizeof(char);
        var info = new byte[offset + sizeof(int) + bytes + sizeof(char)];
        fixed (byte* b = info)
        {
            *(int*)(b + offset) = bytes;
            full.AsSpan().CopyTo(new Span<char>(b + offset + sizeof(int), full.Length));
            if (Rename(h, fileRenameInfo, b, info.Length) == 0) throw Error(Marshal.GetLastPInvokeError());
        }
        // Перенос уже состоялся: даже при сбое повторного чтения запись должна остаться в описи.
        try { return Read(h, out _); }
        catch (IOException) { return expected; }
    }

#endif

    sealed class Chain : IDisposable
    {
        public readonly Stack<SafeFileHandle> Parents = [];
        public void Dispose() { while (Parents.TryPop(out var h)) h.Dispose(); }
    }

    /// Пока идёт операция, ни один родительский каталог нельзя переставить на место другого.
    internal static IDisposable PinParents(string path, bool create = false) =>
        PinParents(path, out _, create, allowMissing: false);

    // При прерванном переносе группы ещё может не быть. Держим весь существующий префикс.
    internal static IDisposable PinExistingParents(string path, out bool missing) =>
        PinParents(path, out missing, create: false, allowMissing: true);

#if WINDOWS
    static IDisposable PinParents(string path, out bool missing, bool create, bool allowMissing)
    {
        missing = false;
        if (!PathGuard.Local(path)) throw new IOException("некорректный путь");
        var chain = new Chain();
        try
        {
            for (var end = path.IndexOf('\\', 3); end >= 0; end = path.IndexOf('\\', end + 1))
            {
                var name = path[..end];
                if (create && !Directory.Exists(name)) Directory.CreateDirectory(name);
                SafeFileHandle h;
                try { h = Open(name, pin: true); }
                catch (IOException e) when (allowMissing && e.HResult == unchecked((int)0x80070002))
                {
                    missing = true;
                    break;
                }
                chain.Parents.Push(h);
                if (Read(h, out _) is not { Size: -1, Link: false }) throw new IOException("путь проходит через ссылку");
            }
            return chain;
        }
        catch { chain.Dispose(); throw; }
    }
#else
    const int O_CLOEXEC = 0x800000, NoSuchFile = 2;

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenPath(string path, int flags, int mode);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int FStat(int fd, Stat.Info* buf);

    static IOException Error(int code) => new(new Win32Exception(code).Message, code);

    /// Каталоги открываются тем же open: readdir по дескриптору работает, запись не разрешена нигде.
    internal static SafeFileHandle Open(string path, bool remove = false, bool pin = false, bool readOnly = false)
    {
        var fd = OpenPath(path, O_CLOEXEC, 0);
        if (fd >= 0) return new SafeFileHandle((nint)fd, true);
        var error = Marshal.GetLastPInvokeError();
        throw Error(error);
    }

    internal static FileStamp Read(SafeFileHandle h, out uint links, DateTime scanned = default)
    {
        Stat.Info info;
        if (FStat((int)h.DangerousGetHandle(), &info) != 0) throw Error(Marshal.GetLastPInvokeError());
        var dir = info.IsDir;
        if (!dir && scanned != default && info.MTim > new DateTimeOffset(scanned).ToUnixTimeSeconds()) throw Changed();
        links = (ushort)info.Nlink;
        return new((uint)info.Dev, info.Ino, info.CTim, dir ? -1 : (long)info.Size, dir ? 0 : (uint)info.MTim, info.IsLink);
    }

    /// После обрыва удаления одного отсутствия по пути недостаточно: файл могли переименовать.
    internal static bool ConfirmGone(string path, FileStamp expected)
    {
        using var parents = PinParents(path);
        try { using var existing = Open(path); return false; }
        catch (IOException e) when (e.HResult == NoSuchFile)
        {
            return MftReader.ConfirmedAbsent(path[0], expected.Volume, expected.Id);
        }
    }

    /// Именованных потоков данных на Linux нет.
    internal static void VerifyStreams(SafeFileHandle h, bool directory) { }

    internal static void Unlink(SafeFileHandle h)
    {
        var path = new FileInfo($"/proc/self/fd/{h.DangerousGetHandle()}").LinkTarget ?? throw new IOException("дескриптор уже закрыт");
        if (Directory.Exists(path)) Directory.Delete(path);
        else File.Delete(path);
    }

    internal static FileStamp Move(string from, string to, FileStamp expected)
    {
        using var h = Open(from, remove: true);
        if (Read(h, out _) != expected || expected.Link) throw Changed();
        File.Move(from, to);
        // Перенос уже состоялся: даже при сбое повторного чтения запись должна остаться в описи.
        try { using var g = Open(to); return Read(g, out _); }
        catch (IOException) { return expected; }
    }

    // Родительские каталоги держим открытыми дескрипторами: переставить их на время операции нельзя.
    static IDisposable PinParents(string path, out bool missing, bool create, bool allowMissing)
    {
        missing = false;
        if (!PathGuard.Local(path)) throw new IOException("некорректный путь");
        var chain = new Chain();
        try
        {
            for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir) && dir != "/"; dir = Path.GetDirectoryName(dir))
            {
                if (create && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                SafeFileHandle h;
                try { h = Open(dir, pin: true); }
                catch (IOException e) when (allowMissing && e.HResult == NoSuchFile)
                {
                    missing = true;
                    break;
                }
                chain.Parents.Push(h);
                if (Read(h, out _) is not { Size: -1, Link: false }) throw new IOException("путь проходит через ссылку");
            }
            return chain;
        }
        catch { chain.Dispose(); throw; }
    }
#endif

    internal static Dictionary<string, FileStamp> FromIndex(Node root, IReadOnlySet<ulong>? only = null, CancellationToken stop = default)
    {
        var result = new Dictionary<string, FileStamp>(StringComparer.Ordinal)
        {
            [""] = FileStamp.From(root.Ix, root.Id),
        };
        if (!root.IsDir) return result;
        var prefix = root.Path.Length + 1;
        foreach (var id in root.Ix.Walk(root.Id))
        {
            stop.ThrowIfCancellationRequested();
            if (only is not null && !only.Contains(root.Ix.Reference(id))) continue;
            result.Add(root.Ix.PathOf(id)[prefix..], FileStamp.From(root.Ix, id));
        }
        return result;
    }

    internal static IOException Changed() => new("появился, перемещён или изменился после скана");

    internal static Dictionary<string, FileStamp> Inspect(string path, CancellationToken stop, DateTime scanned = default, bool exclusive = false, bool verifyStreams = false)
    {
        var result = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        void Visit(string item, int depth)
        {
            stop.ThrowIfCancellationRequested();
            if (depth > 256) throw new IOException("слишком глубокое дерево");
            using var h = Open(item);
            var stamp = Read(h, out var links, scanned);
            if (exclusive && stamp.Size >= 0 && links != 1) throw new IOException("у файла есть другие жёсткие ссылки");
            if (verifyStreams && !stamp.Link) VerifyStreams(h, stamp.Size < 0);
            result.Add(depth == 0 ? "" : item[(path.Length + 1)..], stamp);
            if (stamp is not { Size: -1, Link: false }) return;
            using var pin = Open(item, pin: true);
            if (Read(pin, out _) != stamp) throw Changed();
            foreach (var child in Directory.EnumerateFileSystemEntries(item, "*", Everything)) Visit(child, depth + 1);
        }
        Visit(path, 0);
        return result;
    }

    internal static void Verify(Target target, DateTime scanned, CancellationToken stop, bool exclusive = false)
    {
        if (target.Snapshot is not { } expected || !expected.TryGetValue("", out var root) ||
            (root.Size == -1) != target.IsDir || !target.IsDir && (root.Size != target.Size || root.Modified != target.Modified)) throw Changed();
        foreach (var relative in expected.Keys)
            if (relative.Length > 0 && !PathGuard.Allows(Path.Combine(target.Path, relative))) throw new IOException("внутри есть защищённые данные");
        var current = Inspect(target.Path, stop, scanned, exclusive, verifyStreams: true);
        if (current.Count != expected.Count || current.Any(pair => !expected.TryGetValue(pair.Key, out var s) || s != pair.Value)) throw Changed();
    }
}
