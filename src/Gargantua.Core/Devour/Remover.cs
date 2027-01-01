using System.Runtime.InteropServices;
using Gargantua.Core.Junk;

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
    internal bool RemovedDirectory { get; private set; }

    public Tally Delete(Target target, Tally? tally = null)
    {
        tally ??= new();
        if (!PathGuard.Allows(target.Path)) { tally.Skip(target.Path, "защищённое место"); return tally; }
        try
        {
            using var parents = FileTree.PinParents(target.Path);
            FileTree.Verify(target, scannedAt, stop);
            EraseRecorded(target, tally, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { tally.Skip(target.Path, Reason(e, target.Path)); }
        return tally;
    }

    /// Проходим только по именам из описи. Проверка и удаление относятся к одному открытому объекту.
    internal void EraseRecorded(Target target, Tally tally, PathGuard.Storage? storage)
    {
        var root = target.Path;
        // Внешние команды уже проверили опись или версию записи. Сам снимок права удаления не даёт.
        if (!PathGuard.AllowsRecorded(target, storage)) { tally.Skip(root, "защищённое место или неверный адрес записи"); return; }
        var entries = target.Snapshot!;
        var checkedFiles = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        if (TwinCheck.Compare(target, checkedFiles, stop) is { } reason) { tally.Skip(root, reason); return; }
        var children = entries.Keys.Where(k => k.Length > 0).ToLookup(k => Path.GetDirectoryName(k) ?? "", StringComparer.Ordinal);
        bool Remove(string relative)
        {
            stop.ThrowIfCancellationRequested();
            var path = relative.Length == 0 ? root : Path.Combine(root, relative);
            var expected = entries[relative];
            var dir = expected.Size < 0;
            try
            {
                using (var guard = !dir && target.Twin is not null ? TwinCheck.Pin(target, relative, checkedFiles, stop) : null)
                using (var h = FileTree.Open(path, remove: true, pin: dir && !expected.Link))
                {
                    if (FileTree.Read(h, out var links, scannedAt) != expected) throw FileTree.Changed();
                    if (!dir && links > 1) throw new IOException("у файла есть другие жёсткие ссылки");
                    if (dir && !expected.Link)
                    {
                        var empty = true;
                        foreach (var child in children[relative]) empty &= Remove(child);
                        if (!empty) return false;
                    }
                    FileTree.Unlink(h);
                }
                if (dir) RemovedDirectory = true;
                else
                {
                    tally.Gone(expected.Size);
                    onGone?.Invoke(path, expected.Size);
                }
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                tally.Skip(path, Reason(e, path));
                return false;
            }
        }
        Remove("");
    }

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
#if WINDOWS
    [StructLayout(LayoutKind.Sequential)]
    struct RmProcess
    {
        public int Id;
        public uint StartedLow, StartedHigh; // FILETIME выровнен по 4 байтам, шаг RM_PROCESS_INFO — 668.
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
#endif

    public static IReadOnlyList<string> Of(string path)
    {
        try { return Query(path); }
        catch (Exception) { return []; } // Сбой диагностики не должен прерывать очистку.
    }

#if WINDOWS
    static IReadOnlyList<string> Query(string path)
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
            if (RmGetList(session, out _, ref count, list, out _) != 0 || count == 0) return [];
            var owners = new (int Id, long StartTicks)[count];
            for (var i = 0; i < count; i++)
                owners[i] = (list[i].Id, ((long)list[i].StartedHigh << 32) | list[i].StartedLow);
            return Names(owners, Platform.ProcessList.Snapshot());
        }
        finally { RmEndSession(session); }
    }
#else
    /// Кто держит файл: обход /proc/*/fd, ссылки на путь. Сопоставление имён — по снимку процессов.
    static IReadOnlyList<string> Query(string path)
    {
        if (!File.Exists(path)) return [];
        var snapshot = Platform.ProcessList.Snapshot();
        var byId = new Dictionary<int, long>(snapshot.Count);
        foreach (var p in snapshot) byId[p.Id] = p.StartTicks;
        var owners = new List<(int Id, long StartTicks)>();
        foreach (var proc in Directory.EnumerateDirectories("/proc"))
        {
            var name = Path.GetFileName(proc);
            if (name.Length == 0 || !char.IsDigit(name[0]) || !int.TryParse(name, out var pid) || !byId.ContainsKey(pid)) continue;
            try
            {
                foreach (var fd in Directory.EnumerateFiles(proc + "/fd"))
                {
                    var target = new FileInfo(fd).LinkTarget;
                    if (target == path || target == path + " (deleted)")
                    {
                        owners.Add((pid, byId[pid]));
                        break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // процесс успел завершиться
        }
        return Names(owners, snapshot);
    }
#endif

    internal static IReadOnlyList<string> Names(IEnumerable<(int Id, long StartTicks)> owners, IEnumerable<Platform.ProcessInfo> snapshot)
        => [.. owners.Join(snapshot, o => o, p => (p.Id, p.StartTicks), (_, p) => p.ShortName)
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase)];
}
