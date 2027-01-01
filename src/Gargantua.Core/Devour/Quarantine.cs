using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gargantua.Core.Junk;
using Gargantua.Core.Platform;
using Gargantua.Core.Volume;

namespace Gargantua.Core.Devour;

public sealed record Held(string From, string At, bool IsDir, long Bytes, int Files)
{
    [JsonInclude] internal Dictionary<string, FileStamp>? Snapshot { get; init; }
    [JsonInclude] internal string? Twin { get; init; }
    [JsonInclude] internal string[]? Unpacked { get; init; }
}

/// Expires в старых описях — прежняя дата удаления. Теперь срок служит только напоминанием.
public sealed record Batch(string Id, string Kind, string Title, DateTime At, DateTime Expires, long Bytes, int Files, IReadOnlyList<Held> Items)
{
    public bool Pending { get; init; }
    public bool Partial { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal Guid PurgeAttempt { get; init; }
    [JsonIgnore] public string Revision { get; internal init; } = "";
}

public sealed record Comeback(int Returned, int Renamed, IReadOnlyList<Skip> Failed, string? FirstRename = null);

/// Файлы остаются на своём томе до явного выбора человека. Две описи записываются до любого переноса.
public sealed class Quarantine(string stateFolder, DateTime scannedAt = default, string? vault = null)
{
    const string VaultName = "$Gargantua", Busy = "карантин уже занят другой операцией";
    const string Changed = "опись изменилась или занята. Проверьте обновлённый список";
    static readonly ConcurrentDictionary<string, byte> Active = new(StringComparer.OrdinalIgnoreCase);
    static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    static readonly string[] Suffixes = [".json", ".json.bak", ".json.new", ".json.bak.new"];
    internal int SourceScans;
    string Records => Path.Combine(stateFolder, "quarantine");
#if WINDOWS
    string VaultFor(string path) => vault ?? Path.Combine(path[..3], VaultName);
#else
    // Хранилище — на том, где лежит файл: самая длинная точка монтирования этого пути.
    string VaultFor(string path) => vault ?? Path.Combine(Mounts.MountPointOf(path).TrimEnd('/'), VaultName);
#endif
    string Record(string id) => Path.Combine(Records, id + ".json");

    static void LogStart(string action, Batch batch) =>
        Log.Write($"Карантин: начало, {action}, порция {batch.Id}, процесс {Environment.ProcessId}");

    public Batch Swallow(Finding f, out Tally tally, Action<string, long>? onGone = null, CancellationToken stop = default)
    {
        if (!Active.TryAdd(Records, 0)) throw new InvalidOperationException(Busy);
        try { return Store(f, out tally, onGone, stop); }
        finally { Active.TryRemove(Records, out _); }
    }

    Batch Store(Finding f, out Tally tally, Action<string, long>? onGone, CancellationToken stop)
    {
        tally = new();
        var now = DateTime.UtcNow;
        var id = $"{now:yyyyMMdd-HHmmss}-{f.Id[..6]}-{Guid.NewGuid():N}";
        var plan = new List<(Target Target, Held Item)>();
        var keep = Reserved();
        foreach (var path in f.Targets.SelectMany(t => t.Keep)) keep.Add(path, 0);
        foreach (var t in f.Targets)
        {
            stop.ThrowIfCancellationRequested();
            if (!PathGuard.Allows(t.Path) || keep.Touches(t.Path) || t.Snapshot is null)
            {
                tally.Skip(t.Path, "защищённое место, последняя копия или нет описи");
                continue;
            }
            var at = Path.Combine(VaultFor(t.Path), id, $"{plan.Count / 1000:000}", $"{plan.Count % 1000:000}");
            plan.Add((t, new Held(t.Path, at, t.IsDir, t.Bytes, t.Files) { Twin = t.Twin, Unpacked = t.Unpacked, Snapshot = t.Snapshot }));
        }
        var batch = new Batch(id, f.Kind, f.Title, now, now.AddDays(7), f.Bytes, plan.Sum(p => p.Item.Files), [.. plan.Select(p => p.Item)]) { Pending = true };
        if (plan.Count == 0) return batch with { Bytes = 0, Pending = false };
        batch = Save(batch);
        if (!stop.IsCancellationRequested && PathGuard.HeldAddress(plan[0].Item.At, VaultFor(plan[0].Item.From), batch.Id))
            LogStart("перенос", batch);

        var moved = new List<Held>();
        foreach (var (target, item) in plan)
        {
            if (stop.IsCancellationRequested) { tally.Skip(item.From, "остановлено"); break; }
            try
            {
                using var source = FileTree.PinParents(item.From);
                using var destination = FileTree.PinParents(item.At, create: true);
#if WINDOWS
                if (vault is null) File.SetAttributes(VaultFor(item.From), File.GetAttributes(VaultFor(item.From)) | FileAttributes.Hidden);
#endif
                FileTree.Verify(target, scannedAt, stop, exclusive: true);
                if (TwinCheck.Refuse(target, stop) is { } reason) { tally.Skip(item.From, reason); continue; }
                stop.ThrowIfCancellationRequested();
                var stored = FileTree.Move(item.From, item.At, item.Snapshot![""]);
                moved.Add(item with { Snapshot = new(item.Snapshot, StringComparer.Ordinal) { [""] = stored } });
                var bytes = Math.Min(item.Bytes, batch.Bytes - tally.Bytes);
                tally.Gone(bytes, item.Files);
                onGone?.Invoke(item.From, bytes);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { tally.Skip(item.From, "остановлено"); break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { tally.Skip(item.From, Remover.Reason(e, item.From)); }
        }
        var result = Remaining(batch with { Pending = false }, moved);
        if (Finish(batch, result) is { } saved) return saved;
        tally.Skip(id, Changed);
        return result with { Revision = "", Pending = true };
    }

    public IReadOnlyList<Batch> List(Action? incomplete = null) => ReadAll(strict: false, incomplete);

    IReadOnlyList<Batch> ReadAll(bool strict, Action? incomplete = null)
    {
        string[] names;
        try
        {
            using var parents = FileTree.PinExistingParents(Record("list"), out var missing);
            names = missing ? [] : Directory.GetFileSystemEntries(Records, "*", FileTree.Everything);
        }
        catch (Exception e) when (!strict && e is IOException or UnauthorizedAccessException) { Log.Write(e.Message); incomplete?.Invoke(); return []; }
        var result = new List<Batch>();
        var records = names.Select(p => (Path: p, Suffix: Suffixes.FirstOrDefault(s => p.EndsWith(s, StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.Suffix is not null).GroupBy(x => Path.GetFileName(x.Path)[..^x.Suffix!.Length], StringComparer.OrdinalIgnoreCase);
        foreach (var group in records)
        {
            // Сбой между двумя записями: при расхождении разрешён только возврат по однозначным адресам.
            Batch? batch = null;
            var hashes = new string?[Suffixes.Length];
            var readable = true;
            var complete = group.Count() == 2 && group.Any(x => x.Suffix == ".json") && group.Any(x => x.Suffix == ".json.bak");
            foreach (var copy in group.OrderBy(x => x.Suffix!.Length))
            {
                var index = Array.IndexOf(Suffixes, copy.Suffix);
                try
                {
                    var data = ReadCopy(copy.Path);
                    var hash = hashes[index] = Hash(data);
                    if (batch is not null && hash == hashes[0]) continue;
                    var other = Parse(data, group.Key);
                    if (batch is null) { batch = other; continue; }
                    complete = false;
                    batch = ForReturn(batch, other);
                    if (batch is null) break;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                {
                    complete = false;
                    if (hashes[index] is null) readable = false;
                    Log.Write($"Опись карантина {copy.Path} не читается: {e.Message}");
                }
            }
            if (!complete || batch is null || batch.Items[0].Snapshot is null) MarkIncomplete();
            if (batch is not null) result.Add(batch with { Revision = readable ? string.Join(':', hashes) : "" });
        }
        if (!AllTargetsRecorded(result)) MarkIncomplete();
        return [.. result.OrderByDescending(b => b.At)];

        void MarkIncomplete()
        {
            if (strict) throw new InvalidOperationException("Описи карантина неполны или расходятся. Сохраните их и верните доступные файлы.");
            incomplete?.Invoke();
            incomplete = null;
        }
    }

    bool AllTargetsRecorded(List<Batch> batches)
    {
        var known = batches.SelectMany(b => b.Items).Select(i => i.At).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            IEnumerable<string> roots = vault is not null ? [vault.TrimEnd('\\', '/')] :
#if WINDOWS
                DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true, DriveFormat: "NTFS" })
                    .Select(d => Path.Combine(d.Name, VaultName));
#else
                Mounts.All().Select(m => Path.Combine(m.Root.TrimEnd('/'), VaultName));
#endif
            foreach (var root in roots)
            {
                using var parents = FileTree.PinParents(root);
                try { _ = File.GetAttributes(root); }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { continue; }
                if (!Check(root, 2)) return false;
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }

        // Закрепляем только служебные папки: корень, порцию и группу. У целей сверяем лишь адрес.
        bool Check(string folder, int levels)
        {
            using var pin = FileTree.PinParents(Path.Combine(folder, "list"));
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", FileTree.Everything))
                if (levels == 0 ? !known.Contains(entry) : !Check(entry, levels - 1)) return false;
            return true;
        }
    }

    static Batch? ForReturn(Batch a, Batch b)
    {
        if (b.Items.Count > a.Items.Count) (a, b) = (b, a);
        var all = a.Items.ToDictionary(i => i.At, StringComparer.OrdinalIgnoreCase);
        foreach (var item in b.Items)
        {
            if (!all.TryGetValue(item.At, out var match) || match.From != item.From || match.IsDir != item.IsDir ||
                item.Snapshot is { } s && match.Snapshot is { } t && !SameObject(s[""], t[""])) return null;
        }
        return a with { Pending = a.Pending || b.Pending, Partial = a.Partial || b.Partial };
    }

    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    static byte[] ReadCopy(string file, bool forUpdate = false)
    {
        using var parents = FileTree.PinParents(file);
        var attributes = File.GetAttributes(file);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new IOException("ожидался файл описи");
        if (forUpdate)
        {
            // Чтение может быть разрешено и при запрете замены второй описи.
            if ((attributes & FileAttributes.ReadOnly) != 0) throw new IOException("опись доступна только для чтения");
            using var check = FileTree.Open(file, remove: true);
        }
        return File.ReadAllBytes(file);
    }

    Batch Parse(byte[] data, string id)
    {
        var batch = JsonSerializer.Deserialize<Batch>(data, Json);
        if (batch is null || batch.Id != id ||
            string.IsNullOrWhiteSpace(batch.Kind) || string.IsNullOrWhiteSpace(batch.Title) || batch.At == default ||
            batch.Bytes < 0 || batch.Files < 0 || batch.Pending && batch.Partial || batch.Items is not { Count: > 0 } ||
            batch.Items.Any(i => !Valid(i, id, batch.Kind)) || batch.Files != batch.Items.Sum(i => (long)i.Files) ||
            batch.Items.DistinctBy(i => i.At, StringComparer.OrdinalIgnoreCase).Count() != batch.Items.Count ||
            batch.Items.DistinctBy(i => i.From, StringComparer.OrdinalIgnoreCase).Count() != batch.Items.Count)
            throw new JsonException("неверный состав описи");
        return batch;
    }

    bool Valid(Held item, string id, string kind)
    {
        if (item is null || item.Bytes < 0 || item.Files < 0 || !PathGuard.Local(item.From) ||
            !PathGuard.HeldAddress(item.At, VaultFor(item.From), id) || item.From[0] != item.At[0]) return false;
        if (id.Length == 27) return item.Snapshot is null;
        if (item.Snapshot is not { } snapshot || !snapshot.TryGetValue("", out var stamp) ||
            stamp.Id == 0 || stamp.Size < -1 || (stamp.Size == -1) != item.IsDir) return false;
        if (item.Twin is { } twin && !PathGuard.Local(twin)) return false;
        if (kind is "duplicate" or "duplicates" or "mirror" or "unpacked" && item.Twin is null) return false;
        if (item.Unpacked is not { } paths) return kind != "unpacked";
        return item.Twin is not null && !item.IsDir && paths.Length is > 0 and <= TwinCheck.MaxUnpacked &&
            paths.All(p => PathGuard.Local(p) && ScanContext.IsUnder(p, item.Twin)) &&
            paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == paths.Length;
    }

    internal PathSet Reserved()
    {
        var paths = new PathSet();
        foreach (var item in ReadAll(strict: true).SelectMany(b => b.Items))
            foreach (var path in item.Unpacked ?? (item.Twin is null ? [] : new[] { item.Twin })) paths.Add(path, 0);
        return paths;
    }

    public Comeback Restore(string id, string? revision = null)
    {
        if (!Active.TryAdd(Records, 0)) return new(0, 0, [new(id, Busy)]);
        try
        {
            if (List().FirstOrDefault(b => b.Id == id) is not { } batch) return new(0, 0, [new(id, "опись недоступна")]);
            if (batch.Revision.Length == 0 || revision is not null && revision != batch.Revision || !Current(batch)) return new(0, 0, [new(id, Changed)]);
            LogStart("возврат", batch);
            var back = 0;
            var renamed = 0;
            string? firstRename = null;
            var failed = new List<Skip>();
            var left = new List<Held>();
            var scans = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            if (batch.Partial) failed.Add(new(batch.Title, "удаление было прервано: можно вернуть только уцелевшие файлы"));
            foreach (var item in batch.Items)
            {
                IDisposable? saved = null;
                var missing = true;
                try
                {
                    if (!PathGuard.Allows(item.From)) throw new IOException("место восстановления защищено");
                    saved = FileTree.PinExistingParents(item.At, out missing);
                    if (missing)
                    {
                        if (!batch.Partial && StillAtSource(item, scans)) continue;
                        throw new IOException("папка карантина недоступна");
                    }
                    if (AlreadyPurged(batch, item)) continue;
                    // Сбой мог произойти и после возврата, до обновления обеих описей.
                    if (MissingTarget(item.At) && StillAtSource(item, scans)) continue;
                    using var destination = FileTree.PinParents(item.From, create: true);
                    var place = Exists(item.From) ? FreeName(item.From) : item.From;
                    using var h = FileTree.Open(item.At);
                    var now = FileTree.Read(h, out _);
                    if ((now.Size < 0) != item.IsDir || item.Snapshot is { } snapshot && !SameObject(snapshot[""], now)) throw FileTree.Changed();
                    FileTree.Move(item.At, place, now);
                    back++;
                    if (place != item.From) { renamed++; firstRename ??= place; scans.Remove(Path.GetDirectoryName(item.From)!); }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failed.Add(new(item.From, saved is null || missing ? e.Message : Remover.Reason(e, item.At)));
                    left.Add(item);
                }
                finally { saved?.Dispose(); }
            }
            if (left.Count != batch.Items.Count && Finish(batch, Remaining(batch, left)) is null) failed.Add(new(id, Changed));
            return new(back, renamed, failed, firstRename);
        }
        finally { Active.TryRemove(Records, out _); }
    }

    bool StillAtSource(Held item, Dictionary<string, string[]> scans)
    {
        if (item.Snapshot is not { } s) return false;
        using var parents = FileTree.PinParents(item.From);
        bool Returned(string path)
        {
            using var h = FileTree.Open(path);
            return SameObject(s[""], FileTree.Read(h, out _));
        }
        if (Exists(item.From) && Returned(item.From)) return true;
        // При занятом исходном имени возврат мог завершиться под соседним именем до записи новой описи.
        // Перечень каталога общий на весь возврат; возврат под новым именем обновляет его.
        var dir = Path.GetDirectoryName(item.From)!;
        var entries = scans.TryGetValue(dir, out var cached) ? cached : ScanSource(dir, scans);
        foreach (var path in entries)
        {
            var name = Path.GetFileName(path);
            for (var start = 0; (start = name.IndexOf(Marker, start, StringComparison.OrdinalIgnoreCase)) >= 0;)
            {
                start += Marker.Length;
                var end = name.IndexOf(')', start);
                if (end < 0) break;
                var number = 1;
                if (end != start && !int.TryParse(name[start..end], out number)) continue;
                if (number > 0 && name.Equals(Alternate(item.From, number), StringComparison.OrdinalIgnoreCase) && Returned(path))
                    return true;
            }
        }
        return false;
    }

    string[] ScanSource(string dir, Dictionary<string, string[]> scans)
    {
        SourceScans++;
        return scans[dir] = Directory.EnumerateFileSystemEntries(dir, "*", FileTree.Everything).ToArray();
    }

    static bool SameObject(FileStamp was, FileStamp now) => was.Volume == now.Volume && was.Id == now.Id && was.Link == now.Link;

    static bool MissingTarget(string path)
    {
        try { using var h = FileTree.Open(path); return false; }
        catch (IOException e) when (e.HResult == unchecked((int)0x80070002)) { return true; }
    }

    static bool AlreadyPurged(Batch batch, Held item, CancellationToken stop = default)
    {
        if (!batch.Partial || item.Snapshot is not { } snapshot || !FileTree.ConfirmGone(item.At, snapshot[""])) return false;
        CheckMissing(item.At, snapshot, null, stop);
        return true;
    }

    static void CheckMissing(string root, Dictionary<string, FileStamp> snapshot,
        Dictionary<string, FileStamp>? current, CancellationToken stop)
    {
        // Корень проверен отдельно. Ключи описи служат только для сравнения, не для открытия путей.
        foreach (var (key, was) in snapshot)
        {
            stop.ThrowIfCancellationRequested();
            if (key.Length == 0 || current?.ContainsKey(key) == true) continue;
            if (!MftReader.ConfirmedAbsent(root[0], was.Volume, was.Id))
                throw new IOException("не удалось подтвердить удаление вложенного объекта, опись сохранена");
        }
        stop.ThrowIfCancellationRequested();
    }

    public Tally Purge(string id, Action<string, long>? onGone = null, CancellationToken stop = default, string? revision = null)
    {
        var total = new Tally();
        if (!Active.TryAdd(Records, 0)) { total.Skip(id, Busy); return total; }
        try
        {
            var incomplete = false;
            var batch = List(() => incomplete = true).FirstOrDefault(b => b.Id == id);
            if (batch is null || incomplete) { total.Skip(id, "описи недоступны или расходятся, удаление приостановлено"); return total; }
            if (revision is not null && revision != batch.Revision || !Current(batch)) { total.Skip(id, Changed); return total; }
            if (batch.Pending) { total.Skip(id, "перенос был прерван: сначала восстановите порцию"); return total; }
            stop.ThrowIfCancellationRequested();
            LogStart("удаление", batch);
            var gone = new HashSet<string>();
            var remover = new Remover(default, onGone, stop);
            // Если питание пропало между двумя файлами, восстановление не обещает вернуть всё.
            var marked = Save(batch with { Partial = true, PurgeAttempt = Guid.NewGuid() });
            try
            {
                foreach (var item in batch.Items)
                {
                    stop.ThrowIfCancellationRequested();
                    IDisposable? saved = null;
                    try
                    {
                        saved = FileTree.PinParents(item.At);
                        if (AlreadyPurged(batch, item, stop)) { gone.Add(item.At); continue; }
                        var current = FileTree.Inspect(item.At, stop, verifyStreams: true);
                        CheckStored(item, current, batch.Partial, stop);
                        var t = new Target(item.At, item.IsDir, item.Bytes, item.Files, 0, 0)
                            { Twin = item.Twin, Unpacked = item.Unpacked, Snapshot = current };
                        var skipped = total.SkippedCount;
                        remover.EraseRecorded(t, total, new PathGuard.Portion(VaultFor(item.From), id));
                        if (total.SkippedCount == skipped) gone.Add(item.At);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        total.Skip(item.From, saved is null ? e.Message : Remover.Reason(e, item.At));
                    }
                    finally { saved?.Dispose(); }
                }
            }
            finally
            {
                var left = batch.Items.Where(i => !gone.Contains(i.At)).ToArray();
                var partial = batch.Partial || total.Files > 0 || remover.RemovedDirectory;
                if (Finish(marked, Remaining(marked, left) with { Partial = partial }) is null) total.Skip(id, Changed);
            }
            return total;
        }
        finally { Active.TryRemove(Records, out _); }
    }

    static void CheckStored(Held item, Dictionary<string, FileStamp> current, bool partial, CancellationToken stop)
    {
        if (item.Snapshot is not { } snapshot) throw new IOException("старая опись без номеров файлов: сначала восстановите порцию");
        if (!partial && snapshot.Count != current.Count) throw FileTree.Changed();
        foreach (var (path, now) in current)
        {
            stop.ThrowIfCancellationRequested();
            if (!snapshot.TryGetValue(path, out var was)) throw FileTree.Changed();
            // При частичном удалении метаданные каталогов меняются вместе с их содержимым.
            if (partial && now.Size < 0) was = was with { Changed = now.Changed };
            if (was != now) throw FileTree.Changed();
        }
        if (partial && snapshot.Count != current.Count) CheckMissing(item.At, snapshot, current, stop);
    }

    static Batch Remaining(Batch batch, IReadOnlyList<Held> items) => batch with
        { Items = items, Bytes = Math.Min(batch.Bytes, items.Sum(i => i.Bytes)), Files = items.Sum(i => i.Files) };

    Batch Save(Batch batch)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(batch, Json);
        var path = Record(batch.Id);
        using var parents = FileTree.PinParents(path, create: true);
        StateFile.Write(path, data);
        StateFile.Write(path + ".bak", data);
        var hash = Hash(data);
        return batch with { Revision = $"{hash}:{hash}::" };
    }

    bool Current(Batch batch)
    {
        var hashes = new string?[Suffixes.Length];
        for (var i = 0; i < hashes.Length; i++)
        {
            try { hashes[i] = Hash(ReadCopy(Path.Combine(Records, batch.Id + Suffixes[i]), forUpdate: true)); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        return batch.Revision == string.Join(':', hashes);
    }

    Batch? Finish(Batch before, Batch after)
    {
        try { return Commit(before, after); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Не удалось обновить описи карантина {before.Id}: {e.Message}");
            return null;
        }
    }

    Batch? Commit(Batch before, Batch after)
    {
        var file = Record(before.Id);
        using var parents = FileTree.PinParents(file);
        if (!Current(before)) return null;
        if (after.Items.Count > 0)
        {
            // Во время восстановления .new может оказаться единственной полной описью.
            // При повторной попытке StillAtSource узнает уже возвращённые файлы.
            if (File.Exists(file + ".new") || File.Exists(file + ".bak.new")) return before;
            after = Save(after);
        }
        else
        {
            File.Delete(file + ".bak.new");
            File.Delete(file + ".new");
            File.Delete(file + ".bak");
            File.Delete(file);
            after = after with { Revision = "" };
        }
        // Только пустые каталоги, созданные под эту опись. Посторонние файлы остаются на месте.
        foreach (var folder in before.Items.Select(i => Path.GetDirectoryName(i.At)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (after.Items.Any(i => Path.GetDirectoryName(i.At) == folder)) continue;
            TryRemoveEmpty(folder);
            TryRemoveEmpty(Path.GetDirectoryName(folder)!);
        }
        return after;
    }

    static void TryRemoveEmpty(string folder)
    {
        try
        {
            using var parents = FileTree.PinParents(folder);
            using var h = FileTree.Open(folder, remove: true, pin: true);
            if (FileTree.Read(h, out _) is { Size: -1, Link: false }) FileTree.Unlink(h);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    const string Marker = " (из карантина";

    static string Alternate(string path, int number)
    {
        static string Fit(string text, int limit) => text.Length <= limit ? text :
            text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];

        var suffix = number == 1 ? Marker + ")" : $"{Marker} {number})";
        var available = 255 - suffix.Length;
        var ext = Fit(Path.GetExtension(path), available - 2);
        return Fit(Path.GetFileNameWithoutExtension(path), available - ext.Length) + suffix + ext;
    }

    static string FreeName(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        for (var i = 1; ; i++)
        {
            var next = Path.Combine(dir, Alternate(path, i));
            if (!Exists(next)) return next;
        }
    }
}
