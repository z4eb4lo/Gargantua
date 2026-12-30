using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gargantua.Core.Junk;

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
}

public sealed record Comeback(int Returned, int Renamed, IReadOnlyList<Skip> Failed, string? FirstRename = null);

/// Файлы остаются на своём томе до явного выбора человека. Две описи записываются до любого переноса.
public sealed class Quarantine(string stateFolder, DateTime scannedAt = default, string? vault = null)
{
    const string VaultName = "$Gargantua", Busy = "карантин уже занят другой операцией";
    static readonly ConcurrentDictionary<string, byte> Active = new(StringComparer.OrdinalIgnoreCase);
    static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    string Records => Path.Combine(stateFolder, "quarantine");
    string VaultFor(string path) => vault ?? Path.Combine(path[..3], VaultName);
    string Record(string id) => Path.Combine(Records, id + ".json");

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
        Save(batch);

        var moved = new List<Held>();
        foreach (var (target, item) in plan)
        {
            if (stop.IsCancellationRequested) { tally.Skip(item.From, "остановлено"); break; }
            try
            {
                using var source = FileTree.PinParents(item.From);
                using var destination = FileTree.PinParents(item.At, create: true);
                if (vault is null) File.SetAttributes(VaultFor(item.From), File.GetAttributes(VaultFor(item.From)) | FileAttributes.Hidden);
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
        Finish(batch, result);
        return result;
    }

    public IReadOnlyList<Batch> List(Action? incomplete = null) => ReadAll(strict: false, incomplete);

    IReadOnlyList<Batch> ReadAll(bool strict, Action? incomplete = null)
    {
        string[] names;
        try
        {
            if ((File.GetAttributes(Records) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("каталог описей карантина недоступен");
            names = Directory.EnumerateFiles(Records)
                .Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".json.bak", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (Exception e) when (!strict && e is IOException or UnauthorizedAccessException) { Log.Write(e.Message); incomplete?.Invoke(); return []; }
        var result = new List<Batch>();
        foreach (var file in names)
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if ((TryRead(file, id) ?? TryRead(file + ".bak", id)) is { } batch) result.Add(batch);
            else if (strict) throw new InvalidOperationException("Не удалось прочитать опись карантина. Сохраните обе копии журнала.");
            else incomplete?.Invoke();
        }
        return [.. result.OrderByDescending(b => b.At)];
    }

    Batch? TryRead(string file, string id)
    {
        try
        {
            var batch = JsonSerializer.Deserialize<Batch>(File.ReadAllBytes(file), Json);
            if (batch is null || batch.Id != id || id.Length < 26 || !id.All(c => char.IsAsciiHexDigit(c) || c == '-') ||
                batch.Items is not { Count: > 0 } || batch.Items.Any(i => !Valid(i, id))) throw new JsonException("неверный адрес или номер порции");
            return batch;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Log.Write($"Опись карантина {file} не читается: {e.Message}");
            return null;
        }
    }

    bool Valid(Held item, string id)
    {
        if (item is null || !PathGuard.Local(item.From) || !PathGuard.Local(item.At) || item.From[0] != item.At[0]) return false;
        var root = Path.Combine(VaultFor(item.From), id);
        if (!item.At.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase)) return false;
        var parts = item.At[(root.Length + 1)..].Split('\\');
        return parts.Length == 2 && parts[0].Length >= 3 && parts[0].All(char.IsAsciiDigit) &&
            parts[1].Length >= 3 && parts[1][..3].All(char.IsAsciiDigit) &&
            (parts[1].Length == 3 || parts[1][3] == '-') && (item.Snapshot is null || item.Snapshot.ContainsKey(""));
    }

    internal PathSet Reserved()
    {
        var paths = new PathSet();
        foreach (var item in ReadAll(strict: true).SelectMany(b => b.Items))
            foreach (var path in item.Unpacked ?? (item.Twin is null ? [] : new[] { item.Twin })) paths.Add(path, 0);
        return paths;
    }

    public Comeback Restore(string id)
    {
        if (!Active.TryAdd(Records, 0)) return new(0, 0, [new(id, Busy)]);
        try
        {
            if (List().FirstOrDefault(b => b.Id == id) is not { } batch) return new(0, 0, [new(id, "опись недоступна")]);
            var back = 0;
            var renamed = 0;
            string? firstRename = null;
            var failed = new List<Skip>();
            var left = new List<Held>();
            if (batch.Partial) failed.Add(new(batch.Title, "удаление было прервано: можно вернуть только уцелевшие файлы"));
            foreach (var item in batch.Items)
            {
                try
                {
                    if (!PathGuard.Allows(item.From)) throw new IOException("место восстановления защищено");
                    // Сбой мог произойти и после возврата, до обновления обеих описей.
                    if (!Exists(item.At) && StillAtSource(item)) continue;
                    using var saved = FileTree.PinParents(item.At);
                    using var destination = FileTree.PinParents(item.From, create: true);
                    var place = Exists(item.From) ? FreeName(item.From) : item.From;
                    using var h = FileTree.Open(item.At);
                    var now = FileTree.Read(h, out _);
                    if ((now.Size < 0) != item.IsDir || item.Snapshot is { } snapshot && !SameObject(snapshot[""], now)) throw FileTree.Changed();
                    FileTree.Move(item.At, place, now);
                    back++;
                    if (place != item.From) { renamed++; firstRename ??= place; }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failed.Add(new(item.From, Remover.Reason(e, item.At)));
                    left.Add(item);
                }
            }
            Finish(batch, Remaining(batch, left));
            return new(back, renamed, failed, firstRename);
        }
        finally { Active.TryRemove(Records, out _); }
    }

    static bool StillAtSource(Held item)
    {
        using var parents = FileTree.PinParents(item.From);
        using var h = FileTree.Open(item.From);
        return item.Snapshot is { } s && SameObject(s[""], FileTree.Read(h, out _));
    }

    static bool SameObject(FileStamp was, FileStamp now) => was.Volume == now.Volume && was.Id == now.Id && was.Link == now.Link;

    public Tally Purge(string id, Action<string, long>? onGone = null, CancellationToken stop = default)
    {
        var total = new Tally();
        if (!Active.TryAdd(Records, 0)) { total.Skip(id, Busy); return total; }
        try
        {
            if (List().FirstOrDefault(b => b.Id == id) is not { } batch) { total.Skip(id, "опись недоступна"); return total; }
            if (batch.Pending) { total.Skip(id, "перенос был прерван: сначала восстановите порцию"); return total; }
            stop.ThrowIfCancellationRequested();
            var gone = new HashSet<string>();
            var remover = new Remover(default, onGone, stop);
            // Если питание пропало между двумя файлами, восстановление не обещает вернуть всё.
            Save(batch with { Partial = true });
            try
            {
                foreach (var item in batch.Items)
                {
                    stop.ThrowIfCancellationRequested();
                    try
                    {
                        using var saved = FileTree.PinParents(item.At);
                        var current = FileTree.Inspect(item.At, stop, verifyStreams: true);
                        CheckStored(item, current, batch.Partial);
                        var t = new Target(item.At, item.IsDir, item.Bytes, item.Files, 0, 0)
                            { Twin = item.Twin, Unpacked = item.Unpacked, Snapshot = current };
                        var skipped = total.SkippedCount;
                        remover.EraseRecorded(t, total);
                        if (total.SkippedCount == skipped) gone.Add(item.At);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { total.Skip(item.From, Remover.Reason(e, item.At)); }
                }
            }
            finally
            {
                var left = batch.Items.Where(i => !gone.Contains(i.At)).ToArray();
                Finish(batch, Remaining(batch, left) with { Partial = batch.Partial || total.Files > 0 });
            }
            return total;
        }
        finally { Active.TryRemove(Records, out _); }
    }

    static void CheckStored(Held item, Dictionary<string, FileStamp> current, bool partial)
    {
        if (item.Snapshot is not { } snapshot) throw new IOException("старая опись без номеров файлов: сначала восстановите порцию");
        if (!partial && snapshot.Count != current.Count) throw FileTree.Changed();
        foreach (var (path, now) in current)
        {
            if (!snapshot.TryGetValue(path, out var was)) throw FileTree.Changed();
            // При частичном удалении метаданные каталогов меняются вместе с их содержимым.
            if (partial && now.Size < 0) was = was with { Changed = now.Changed };
            if (was != now) throw FileTree.Changed();
        }
    }

    static Batch Remaining(Batch batch, IReadOnlyList<Held> items) => batch with
        { Items = items, Bytes = Math.Min(batch.Bytes, items.Sum(i => i.Bytes)), Files = items.Sum(i => i.Files) };

    void Save(Batch batch)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(batch, Json);
        var path = Record(batch.Id);
        StateFile.Write(path, data);
        StateFile.Write(path + ".bak", data);
    }

    void Finish(Batch before, Batch after)
    {
        var file = Record(before.Id);
        if (after.Items.Count > 0) Save(after);
        else
        {
            File.Delete(file + ".bak");
            File.Delete(file);
        }
        // Только пустые каталоги, созданные под эту опись. Посторонние файлы остаются на месте.
        foreach (var folder in before.Items.Select(i => Path.GetDirectoryName(i.At)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (after.Items.Any(i => Path.GetDirectoryName(i.At) == folder)) continue;
            TryRemoveEmpty(folder);
            TryRemoveEmpty(Path.GetDirectoryName(folder)!);
        }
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

    static string FreeName(string path)
    {
        var (dir, name, ext) = (Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        for (var i = 1; ; i++)
        {
            var next = Path.Combine(dir, $"{name} (из карантина{(i > 1 ? $" {i}" : "")}){ext}");
            if (!Exists(next)) return next;
        }
    }
}
