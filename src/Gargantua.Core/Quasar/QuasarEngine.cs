using System.Text.Json;

namespace Gargantua.Core.Quasar;

public enum StageStatus { Applied, Skipped, Failed, Reverted }

public sealed record StageReport(string Id, string Title, StageStatus Status, string Detail);

/// Что решила ступень перед розжигом: снимок исходного состояния либо причина, почему она сейчас не нужна.
public readonly record struct Plan(string? Snapshot, string? Reason)
{
    public static Plan With(string snapshot) => new(snapshot, null);
    public static Plan Skip(string reason) => new(null, reason);
}

/// Условия розжига: какая игра, её процесс (0, если ещё не запущена) и настройки.
public sealed record Ignition(Game? Game, int GamePid, QuasarSettings Settings);

/// Одна обратимая перемена в системе. Снимок состояния попадает на диск раньше, чем ступень что-либо изменит.
public interface IStage
{
    string Id { get; }
    string Title { get; }
    string About { get; }
    Plan Prepare(Ignition x);
    /// Применяет и коротко говорит, что изменилось: «130 → 140 Вт».
    string Apply(Ignition x, string snapshot);
    void Revert(string snapshot);
}

/// Ступень, которой надо жить вместе с игрой: замечать новые процессы, отпускать замороженное при Alt+Tab.
public interface ILiveStage : IStage
{
    /// Вызывается раз в несколько секунд. Возвращает новый снимок, если перемен стало больше.
    string? Tick(Ignition x, string snapshot);
    void Focus(bool gameInFront);
}

/// Записи о том, что изменено и как вернуть. Переживает сбой питания: файл сбрасывается на диск до каждой перемены.
public sealed class Journal(string path)
{
    public sealed record Entry(string Stage, string Snapshot, DateTime At);

    readonly List<Entry> _entries = Load(path);

    public IReadOnlyList<Entry> Entries => _entries;

    public void Put(string stage, string snapshot)
    {
        var at = _entries.FindIndex(e => e.Stage == stage);
        if (at >= 0) _entries[at] = _entries[at] with { Snapshot = snapshot };
        else _entries.Add(new(stage, snapshot, DateTime.UtcNow));
        Save();
    }

    public void Remove(string stage)
    {
        _entries.RemoveAll(e => e.Stage == stage);
        Save();
    }

    void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (_entries.Count == 0) { File.Delete(path); return; }
        var fresh = path + ".new";
        using (var file = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, _entries);
            file.Flush(flushToDisk: true);
        }
        File.Move(fresh, path, true);
    }

    static List<Entry> Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(path)) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Write($"Журнал квазара повреждён, начинаю с чистого: {e.Message}");
            return [];
        }
    }
}

/// Разжигает и гасит квазар. Все вызовы безопасны из любых потоков и выполняются по очереди.
public sealed class QuasarEngine(IReadOnlyList<IStage> stages, Journal journal)
{
    readonly Lock _gate = new();
    Ignition? _now;

    public IReadOnlyList<IStage> Stages => stages;
    public IReadOnlyList<StageReport> Last { get; private set; } = [];
    public bool IsOn { get { lock (_gate) return _now is not null; } }
    public Ignition? Now { get { lock (_gate) return _now; } }

    /// Остались перемены от прошлого запуска, оборванного сбоем.
    public bool HasLeftovers => _now is null && journal.Entries.Count > 0;

    public event Action<StageReport>? Stage;

    public IReadOnlyList<StageReport> Ignite(Ignition x)
    {
        lock (_gate)
        {
            if (_now is not null) return Last;
            if (journal.Entries.Count > 0) RevertAll();
            _now = x;
            var done = new List<StageReport>();
            foreach (var s in stages)
            {
                var r = Start(s, x);
                done.Add(r);
                Stage?.Invoke(r);
            }
            Last = done;
            Log.Write($"Квазар зажжён{(x.Game is { } g ? $" для «{g.Name}»" : "")}: {string.Join("; ", done.Select(d => $"{d.Id} {d.Status} {d.Detail}"))}");
            return done;
        }
    }

    StageReport Start(IStage s, Ignition x)
    {
        if (x.Settings.Off.Contains(s.Id)) return new(s.Id, s.Title, StageStatus.Skipped, "выключена в настройках");
        string? snapshot = null;
        try
        {
            var plan = s.Prepare(x);
            if (plan.Snapshot is null) return new(s.Id, s.Title, StageStatus.Skipped, plan.Reason ?? "");
            snapshot = plan.Snapshot;
            journal.Put(s.Id, snapshot);
            return new(s.Id, s.Title, StageStatus.Applied, s.Apply(x, snapshot));
        }
        catch (Exception e)
        {
            Log.Write($"Ступень {s.Id}: {e}");
            if (snapshot is not null) Undo(s, snapshot);
            return new(s.Id, s.Title, StageStatus.Failed, e.Message);
        }
    }

    public IReadOnlyList<StageReport> Extinguish()
    {
        lock (_gate)
        {
            _now = null;
            var done = RevertAll();
            Last = [];
            if (done.Count > 0) Log.Write($"Квазар погашен: {string.Join("; ", done.Select(d => $"{d.Id} {d.Status} {d.Detail}"))}");
            return done;
        }
    }

    public IReadOnlyList<StageReport> Recover()
    {
        lock (_gate) return _now is null ? RevertAll() : [];
    }

    List<StageReport> RevertAll()
    {
        var done = new List<StageReport>();
        foreach (var entry in journal.Entries.Reverse().ToArray())
        {
            var s = stages.FirstOrDefault(s => s.Id == entry.Stage);
            if (s is null) { journal.Remove(entry.Stage); continue; } // ступень из другой версии программы
            var r = Undo(s, entry.Snapshot);
            done.Add(r);
            Stage?.Invoke(r);
        }
        return done;
    }

    StageReport Undo(IStage s, string snapshot)
    {
        try
        {
            s.Revert(snapshot);
            journal.Remove(s.Id);
            return new(s.Id, s.Title, StageStatus.Reverted, "");
        }
        catch (Exception e)
        {
            // Запись остаётся в журнале: попробуем ещё раз при следующем запуске.
            Log.Write($"Ступень {s.Id} не откатилась: {e}");
            return new(s.Id, s.Title, StageStatus.Failed, e.Message);
        }
    }

    public void Tick()
    {
        lock (_gate)
        {
            if (_now is null) return;
            foreach (var entry in journal.Entries.ToArray())
                if (stages.FirstOrDefault(s => s.Id == entry.Stage) is ILiveStage live)
                    try { if (live.Tick(_now, entry.Snapshot) is { } more) journal.Put(live.Id, more); }
                    catch (Exception e) { Log.Write($"Ступень {live.Id}, обход: {e.Message}"); }
        }
    }

    public void Focus(bool gameInFront)
    {
        lock (_gate)
            if (_now is not null)
                foreach (var live in stages.OfType<ILiveStage>())
                    try { live.Focus(gameInFront); }
                    catch (Exception e) { Log.Write($"Ступень {live.Id}, фокус: {e.Message}"); }
    }
}
