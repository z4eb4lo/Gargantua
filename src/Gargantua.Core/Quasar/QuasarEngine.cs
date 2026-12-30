using System.Text.Json;

namespace Gargantua.Core.Quasar;

public enum StageStatus { Applied, Skipped, Failed, Reverted }

public sealed record StageReport(string Id, string Title, StageStatus Status, string Detail);

/// Что решила ступень перед розжигом: снимок исходного состояния либо причина, почему она сейчас не нужна.
public readonly record struct Plan(string? Snapshot, string? Reason, string? Pending = null)
{
    public static Plan With(string snapshot, string? pending = null) => new(snapshot, null, pending);
    public static Plan Skip(string reason) => new(null, reason);
}

/// Между подготовкой и применением настройка изменилась сама. Ступень ничего не записывала.
internal sealed class StageChangedException(string message) : InvalidOperationException(message);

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

/// Записи о том, что изменено и как вернуть. Переживает сбой питания: файл сбрасывается на диск до каждой перемены.
public sealed class Journal
{
    public sealed record Entry(string Stage, string Snapshot, DateTime At);

    readonly string _path;
    public IReadOnlyList<Entry> Entries { get; private set; } = [];
    public string? Error { get; }
    public Journal(string path)
    {
        _path = path;
        try
        {
            var data = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(path));
            if (data is null || data.Any(e => e is null || string.IsNullOrEmpty(e.Stage) || e.Snapshot is null)
                || data.DistinctBy(e => e.Stage).Count() != data.Count) throw new JsonException();
            Entries = data;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Error = "Не удалось прочитать журнал квазара. Сохранил его без изменений.";
            Log.Write($"{Error} {e.Message}");
        }
    }

    public void Put(string stage, string snapshot)
    {
        if (Entries.Any(e => e.Stage == stage)) throw new InvalidOperationException("Сначала нужно вернуть прежнее значение");
        Save([.. Entries, new(stage, snapshot, DateTime.UtcNow)]);
    }

    public void Remove(string stage) => Save([.. Entries.Where(e => e.Stage != stage)]);

    internal void Confirm(string stage, string snapshot) =>
        Save([.. Entries.Select(e => e.Stage == stage ? e with { Snapshot = snapshot } : e)]);

    // Старая сборка управляла фоном. Сохраняем записи без вмешательства в процессы и службы.
    internal void ArchiveLegacy()
    {
        var old = Entries.Where(e => e.Stage is "confine" or "freeze" or "services").ToList();
        if (old.Count == 0) return;
        var archive = _path + ".legacy";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(old);
        if (File.Exists(archive) && !File.ReadAllBytes(archive).SequenceEqual(bytes)) archive += "." + Guid.NewGuid().ToString("N");
        StateFile.Write(archive, bytes);
        Save([.. Entries.Except(old)]);
        Log.Write($"Прежние настройки фона оставлены без изменений. Архив: {archive}");
    }

    void Save(List<Entry> entries)
    {
        if (Error is not null) throw new InvalidOperationException(Error);
        if (entries.Count == 0) File.Delete(_path);
        else StateFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(entries));
        Entries = entries;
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
    public bool HasLeftovers { get { lock (_gate) return _now is null && journal.Entries.Count > 0; } }

    public event Action<StageReport>? Stage;

    public IReadOnlyList<StageReport> Ignite(Ignition x)
    {
        lock (_gate)
        {
            if (_now is not null) return Last;
            if (journal.Error is { } error)
                return Last = [.. stages.Select(s => new StageReport(s.Id, s.Title, StageStatus.Failed, error))];
            if (journal.Entries.Count > 0)
            {
                var failed = Failures(RevertAll());
                if (failed.Count > 0) return Last = failed;
            }
            _now = x;
            var done = new List<StageReport>();
            foreach (var s in stages)
            {
                var r = Start(s, x);
                done.Add(r);
                Stage?.Invoke(r);
            }
            Last = done;
            // Сессия с одними пропусками не должна попасть в сравнение как игра с квазаром.
            if (!done.Any(r => r.Status == StageStatus.Applied))
            {
                _now = null;
                Log.Write("Квазар не зажёгся: ни одна ступень не применилась");
                return done;
            }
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
            // Драйвер может округлить значение или записать лишь часть. До подтверждения возвращаем исходное безусловно.
            journal.Put(s.Id, plan.Pending ?? plan.Snapshot);
            snapshot = plan.Pending ?? plan.Snapshot;
            string detail;
            try { detail = s.Apply(x, plan.Snapshot); }
            catch (StageChangedException) { snapshot = null; journal.Remove(s.Id); throw; }
            if (plan.Pending is not null) journal.Confirm(s.Id, plan.Snapshot);
            return new(s.Id, s.Title, StageStatus.Applied, detail);
        }
        catch (Exception e)
        {
            Log.Write($"Ступень {s.Id}: {e}");
            if (snapshot is not null && Undo(s, snapshot) is { Status: StageStatus.Failed } undo)
                return new(s.Id, s.Title, StageStatus.Failed, $"{e.Message}. Не удалось вернуть настройки: {undo.Detail}");
            return new(s.Id, s.Title, StageStatus.Failed, e.Message);
        }
    }

    public IReadOnlyList<StageReport> Extinguish()
    {
        lock (_gate)
        {
            _now = null;
            var done = RevertAll();
            Last = Failures(done);
            if (done.Count > 0) Log.Write($"Квазар погашен: {string.Join("; ", done.Select(d => $"{d.Id} {d.Status} {d.Detail}"))}");
            return done;
        }
    }

    public IReadOnlyList<StageReport> Recover()
    {
        lock (_gate)
        {
            if (_now is not null) return [];
            var done = RevertAll();
            Last = Failures(done);
            return done;
        }
    }

    static IReadOnlyList<StageReport> Failures(IEnumerable<StageReport> reports) =>
        [.. reports.Where(r => r.Status == StageStatus.Failed)];

    List<StageReport> RevertAll()
    {
        var done = new List<StageReport>();
        try { journal.ArchiveLegacy(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"Архив прежнего квазара: {e.Message}"); }
        foreach (var entry in journal.Entries.Reverse().ToArray())
        {
            var s = stages.FirstOrDefault(s => s.Id == entry.Stage);
            var r = s is null ? new StageReport(entry.Stage, entry.Stage, StageStatus.Failed, "Неизвестная ступень из прежней версии") : Undo(s, entry.Snapshot);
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

    /// Исключает одновременную настройку одного устройства калибровкой и квазаром.
    public T Temporary<T>(string stage, Func<string> capture, Func<T> work)
    {
        lock (_gate)
        {
            if (_now is not null || journal.Entries.Count != 0)
                throw new InvalidOperationException("Сначала нужно завершить игровой режим и вернуть настройки");
            var s = stages.Single(item => item.Id == stage);
            var snapshot = capture();
            journal.Put(stage, snapshot);
            try { return work(); }
            finally
            {
                var result = Undo(s, snapshot);
                if (result.Status == StageStatus.Failed)
                {
                    Last = [result];
                    throw new InvalidOperationException($"Не удалось вернуть настройки: {result.Detail}");
                }
            }
        }
    }

    /// Наблюдатель должен замечать игру даже во время долгой калибровки.
    public bool Tick()
    {
        if (!_gate.TryEnter()) return false;
        try
        {
            if (!HasLeftovers) return false;
            Recover();
            return true;
        }
        finally { _gate.Exit(); }
    }
}
