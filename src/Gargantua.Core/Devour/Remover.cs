using System.Runtime.InteropServices;
using Gargantua.Core.Junk;
using Gargantua.Core.Volume;

namespace Gargantua.Core.Devour;

public sealed record Skip(string Path, string Reason);

/// Что получилось на деле. Причин храним немного, счёт ведём полный.
public sealed class Tally
{
    const int KeepReasons = 40;
    readonly Lock _gate = new();
    long _bytes;
    int _files, _skipped;

    public long Bytes => Interlocked.Read(ref _bytes);
    public int Files => _files;
    public int SkippedCount => _skipped;
    public List<Skip> Skipped { get; } = [];

    public void Gone(long bytes, int files = 1) { Interlocked.Add(ref _bytes, bytes); Interlocked.Add(ref _files, files); }

    public void Skip(string path, string reason)
    {
        Interlocked.Increment(ref _skipped);
        lock (_gate) if (Skipped.Count < KeepReasons) Skipped.Add(new(path, reason));
    }
}

/// Удаляет насовсем. Живое не трогает: занятое, изменившееся после скана и всё, что лежит за ссылками.
public sealed class Remover(DateTime scannedAt, Action<string, long>? onGone = null, CancellationToken stop = default)
{
    static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };

    public Tally Delete(Target target, Tally? tally = null)
    {
        tally ??= new();
        if (!PathGuard.Allows(target.Path)) { tally.Skip(target.Path, "защищённое место"); return tally; }
        try
        {
            if (!target.IsDir) DeleteKnownFile(target, tally);
            else if (new DirectoryInfo(target.Path) is { Exists: true } dir) DeleteFolder(dir, tally, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { tally.Skip(target.Path, Reason(e, target.Path)); }
        return tally;
    }

    /// Без оглядки на даты: для содержимого карантина, которое точно наше.
    public static Tally Erase(string folder, Action<string, long>? onGone = null, CancellationToken stop = default)
    {
        var tally = new Tally();
        if (new DirectoryInfo(folder) is { Exists: true } dir) new Remover(DateTime.MaxValue, onGone, stop).DeleteFolder(dir, tally, 0);
        return tally;
    }

    void DeleteKnownFile(Target target, Tally tally)
    {
        var file = new FileInfo(target.Path);
        if (!file.Exists) return;
        if (file.Length != target.Size || UnixTime.FromDate(file.LastWriteTimeUtc) != target.Modified) tally.Skip(target.Path, "изменился после скана");
        else DeleteFile(file, tally);
    }

    void DeleteFolder(DirectoryInfo dir, Tally tally, int depth)
    {
        stop.ThrowIfCancellationRequested();
        if (IsLink(dir)) { dir.Delete(false); return; } // снимаем ссылку, цель остаётся

        var folders = new List<DirectoryInfo>();
        foreach (var entry in dir.EnumerateFileSystemInfos("*", Everything))
            if (entry is DirectoryInfo d) folders.Add(d);
            else DeleteFile((FileInfo)entry, tally);

        void Inner(DirectoryInfo d)
        {
            try { DeleteFolder(d, tally, depth + 1); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { tally.Skip(d.FullName, Reason(e, d.FullName)); }
        }
        if (depth < 2 && folders.Count > 1) Parallel.ForEach(folders, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = stop }, Inner);
        else foreach (var d in folders) Inner(d);

        if (dir.EnumerateFileSystemInfos("*", Everything).Any()) return; // внутри осталось живое
        if ((dir.Attributes & FileAttributes.ReadOnly) != 0) dir.Attributes &= ~FileAttributes.ReadOnly;
        dir.Delete(false);
    }

    void DeleteFile(FileInfo file, Tally tally)
    {
        stop.ThrowIfCancellationRequested();
        if (file.LastWriteTimeUtc > scannedAt || file.CreationTimeUtc > scannedAt) { tally.Skip(file.FullName, "появился или изменился после скана"); return; }
        try
        {
            var size = (file.Length + 4095) / 4096 * 4096;
            if ((file.Attributes & FileAttributes.ReadOnly) != 0) file.Attributes = FileAttributes.Normal;
            File.Delete(file.FullName);
            tally.Gone(size);
            onGone?.Invoke(file.FullName, size);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { tally.Skip(file.FullName, Reason(e, file.FullName)); }
    }

    static bool IsLink(DirectoryInfo dir) => (dir.Attributes & FileAttributes.ReparsePoint) != 0 && dir.LinkTarget is not null;

    internal static string Reason(Exception e, string path)
    {
        const int sharing = unchecked((int)0x80070020), locked = unchecked((int)0x80070021);
        var owners = e.HResult is sharing or locked || e is UnauthorizedAccessException ? FileOwners.Of(path) : [];
        return owners.Count > 0 ? $"занят: {string.Join(", ", owners)}" : e is UnauthorizedAccessException ? "нет доступа" : e.HResult is sharing or locked ? "занят" : e.Message;
    }
}

/// Кто держит файл открытым, по данным диспетчера перезапуска Windows.
public static unsafe partial class FileOwners
{
    [StructLayout(LayoutKind.Sequential)]
    struct RmProcess
    {
        public int Id;
        public long Started;
        public fixed char Name[256];
        public fixed char Service[64];
        public int Type, Status, Session, Restartable;
    }

    [LibraryImport("rstrtmgr", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RmStartSession(out uint session, int flags, char* key);

    [LibraryImport("rstrtmgr")]
    private static partial int RmEndSession(uint session);

    [LibraryImport("rstrtmgr", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RmRegisterResources(uint session, uint files, string[]? names, uint apps, nint ids, uint services, string[]? serviceNames);

    [LibraryImport("rstrtmgr")]
    private static partial int RmGetList(uint session, out uint needed, ref uint count, RmProcess* list, out uint reason);

    public static IReadOnlyList<string> Of(string path)
    {
        if (!File.Exists(path)) return [];
        var key = stackalloc char[33];
        if (RmStartSession(out var session, 0, key) != 0) return [];
        try
        {
            if (RmRegisterResources(session, 1, [path], 0, 0, 0, null) != 0) return [];
            const int max = 8;
            var list = stackalloc RmProcess[max];
            uint count = max;
            if (RmGetList(session, out _, ref count, list, out _) != 0) return [];
            var names = new List<string>();
            for (var i = 0; i < count; i++)
            {
                try { using var p = System.Diagnostics.Process.GetProcessById(list[i].Id); names.Add(p.ProcessName); }
                catch (ArgumentException) { }
            }
            return [.. names.Distinct()];
        }
        finally { RmEndSession(session); }
    }
}
