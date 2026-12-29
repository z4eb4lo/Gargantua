using System.Text.Json;
using Gargantua.Core.Junk;

namespace Gargantua.Core.Devour;

public sealed record Held(string From, string At, bool IsDir, long Bytes, int Files);

/// Одна порция карантина: всё, что забрала одна находка.
public sealed record Batch(string Id, string Kind, string Title, DateTime At, DateTime Expires, long Bytes, int Files, IReadOnlyList<Held> Items);

public sealed record Comeback(int Returned, int Renamed, IReadOnlyList<Skip> Failed);

/// Излучение Хокинга: поглощённое ещё неделю можно вернуть. Хранится на том же диске, перенос мгновенный.
/// Опись пишется до первого переноса, поэтому даже после сбоя питания известно, что куда возвращать.
public sealed class Quarantine(string stateFolder, DateTime scannedAt = default, string? vault = null)
{
    public const int KeepDays = 7;
    const string VaultName = "$Gargantua";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    string Records => Path.Combine(stateFolder, "quarantine");

    string VaultFor(string path) => vault ?? Path.Combine(path[..3], VaultName);

    public Batch Swallow(Finding f, out Tally tally, Action<string, long>? onGone = null, CancellationToken stop = default)
    {
        tally = new Tally();
        var id = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{f.Id[..6]}-{Guid.NewGuid().ToString("N")[..4]}";
        var plan = new List<Held>();
        foreach (var t in f.Targets)
        {
            stop.ThrowIfCancellationRequested();
            if (!PathGuard.Allows(t.Path)) { tally.Skip(t.Path, "защищённое место"); continue; }
            if (Changed(t) is { } reason || (reason = TwinCheck.Refuse(t, stop)) is not null) { tally.Skip(t.Path, reason); continue; }
            // Короткие номера вместо исходных путей: длинный путь внутри карантина не станет ещё длиннее.
            plan.Add(new(t.Path, Path.Combine(VaultFor(t.Path), id, $"{plan.Count / 1000:000}", $"{plan.Count % 1000:000}-{Tail(t.Path)}"), t.IsDir, t.Bytes, t.Files));
        }
        var batch = new Batch(id, f.Kind, f.Title, DateTime.UtcNow, DateTime.UtcNow.AddDays(KeepDays), f.Bytes, plan.Sum(p => p.Files), plan);
        if (plan.Count == 0) return batch;
        Save(batch);

        var moved = new List<Held>();
        foreach (var item in plan)
        {
            if (stop.IsCancellationRequested) break;
            try
            {
                Prepare(item);
                Move(item.From, item.At, item.IsDir);
                moved.Add(item);
                tally.Gone(item.Bytes, item.Files);
                onGone?.Invoke(item.From, item.Bytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { tally.Skip(item.From, Remover.Reason(e, item.From)); }
        }
        batch = batch with { Items = moved, Bytes = Math.Min(f.Bytes, moved.Sum(m => m.Bytes)), Files = moved.Sum(m => m.Files) };
        if (moved.Count > 0) Save(batch); else Forget(id);
        return batch;
    }

    string? Changed(Target t)
    {
        if (t.IsDir) return Directory.Exists(t.Path) ? null : "уже исчезла";
        var file = new FileInfo(t.Path);
        if (!file.Exists) return "уже исчез";
        return file.Length != t.Size || scannedAt != default && file.LastWriteTimeUtc > scannedAt ? "изменился после скана" : null;
    }

    public IReadOnlyList<Batch> List()
    {
        if (!Directory.Exists(Records)) return [];
        var all = new List<Batch>();
        foreach (var file in Directory.EnumerateFiles(Records, "*.json"))
            try { if (JsonSerializer.Deserialize<Batch>(File.ReadAllText(file), Json) is { } b) all.Add(b); }
            catch (Exception e) when (e is JsonException or IOException) { Log.Write($"Опись карантина {file} не читается: {e.Message}"); }
        return [.. all.OrderByDescending(b => b.At)];
    }

    public Comeback Restore(string id)
    {
        var batch = List().Single(b => b.Id == id);
        var (back, renamed) = (0, 0);
        var failed = new List<Skip>();
        var left = new List<Held>();
        foreach (var item in batch.Items)
            try
            {
                if (!Exists(item.At)) continue; // сбой застал опись до переноса: вещь осталась на своём месте
                var place = Exists(item.From) ? FreeName(item.From) : item.From;
                Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                Move(item.At, place, item.IsDir);
                back++;
                if (place != item.From) renamed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add(new(item.From, Remover.Reason(e, item.At))); left.Add(item); }
        if (left.Count == 0) Forget(id); else Save(batch with { Items = left });
        return new(back, renamed, failed);
    }

    /// Насовсем. Место на диске освобождается именно здесь.
    public Tally Purge(string id, Action<string, long>? onGone = null, CancellationToken stop = default)
    {
        var total = new Tally();
        foreach (var folder in List().Single(b => b.Id == id).Items.Select(i => Path.Combine(VaultFor(i.From), id)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var t = Remover.Erase(folder, onGone, stop);
            total.Gone(t.Bytes, t.Files);
            foreach (var s in t.Skipped) total.Skip(s.Path, s.Reason);
        }
        if (total.SkippedCount == 0) Forget(id);
        return total;
    }

    public void Evaporate(DateTime now)
    {
        foreach (var b in List().Where(b => b.Expires <= now)) Purge(b.Id);
    }

    void Prepare(Held item)
    {
        var home = VaultFor(item.From);
        if (!Directory.Exists(home) && vault is null) Directory.CreateDirectory(home).Attributes |= FileAttributes.Hidden | FileAttributes.System;
        Directory.CreateDirectory(Path.GetDirectoryName(item.At)!);
    }

    void Save(Batch batch)
    {
        Directory.CreateDirectory(Records);
        var path = Path.Combine(Records, batch.Id + ".json");
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(batch, Json));
        File.Move(path + ".new", path, true);
    }

    void Forget(string id)
    {
        File.Delete(Path.Combine(Records, id + ".json"));
        foreach (var home in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => vault ?? Path.Combine(d.Name, VaultName)).Distinct())
            if (Directory.Exists(Path.Combine(home, id)) && !Directory.EnumerateFiles(Path.Combine(home, id), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Any())
                Directory.Delete(Path.Combine(home, id), true);
    }

    static void Move(string from, string to, bool isDir) { if (isDir) Directory.Move(from, to); else File.Move(from, to); }
    static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// Конец имени, чтобы в карантине было видно, что это, но путь оставался коротким.
    static string Tail(string path) => Path.GetFileName(path) is { Length: > 60 } long_ ? long_[^60..] : Path.GetFileName(path);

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
