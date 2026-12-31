using System.Security.Cryptography;
using System.Text.Json;

namespace Gargantua.Core.Quasar;

public enum StageStatus { Applied, Skipped, Failed, Reverted }

public sealed record StageReport(string Id, string Title, StageStatus Status, string Detail);

/// Что решила ступень перед розжигом: снимок исходного состояния либо причина, почему она сейчас не нужна.
public readonly record struct Plan(string? Snapshot, string? Reason, string? Pending = null)
{
    public static Plan With(string snapshot, string? pending = null) => new(snapshot, null, pending);
    public static Plan Skip(string reason) => new(null, reason);

    // Устройство ещё не трогали: при отказе чтения нельзя откатывать чужое изменение.
    internal static T Recheck<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception e) { throw new StageChangedException(e.Message); }
    }
}

/// Между подготовкой и применением настройка изменилась сама. Ступень ничего не записывала.
internal sealed class StageChangedException(string message) : InvalidOperationException(message);

/// При откате драйвер оставил промежуточное значение. В следующий раз сверяемся именно с ним.
internal sealed class StageRetryException(string message, string snapshot) : InvalidOperationException(message)
{
    public string Snapshot { get; } = snapshot;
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
    string Apply(Ignition x, string snapshot, Action begin)
    {
        begin();
        return Apply(x, snapshot);
    }
    void Revert(string snapshot);
}

/// Записи о том, что изменено и как вернуть. Переживает сбой питания: файл сбрасывается на диск до каждой перемены.
public sealed class Journal
{
    public sealed record Entry(string Stage, string Snapshot, DateTime At, bool Prepared = false);
    sealed record Revision(string Parent, List<Entry> Entries, string Checksum);

    static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };
    readonly string _path;
    byte[]? _saved, _pending;
    public IReadOnlyList<Entry> Entries { get; private set; } = [];
    public string? Error { get; private set; }
    public Journal(string path)
    {
        _path = path;
        try
        {
            _saved = File.ReadAllBytes(path);
            var data = Read(_saved);
            if (File.Exists(path + ".new.new")) throw new JsonException();
            if (File.Exists(path + ".new"))
            {
                _pending = File.ReadAllBytes(path + ".new");
                var updated = Read(_pending, _saved);
                if (!data.Select(e => (e.Stage, e.At)).SequenceEqual(updated.Select(e => (e.Stage, e.At))))
                    throw new JsonException();
                data = updated;
            }
            Entries = data;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (_saved is not null || File.Exists(path + ".new") || File.Exists(path + ".new.new")) Error = "Прервана запись quasar.json.new. Сохраните копию и проверьте журнал квазара перед повторным запуском.";
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Error = "Не удалось проверить quasar.json и его временные файлы. Сохраните копии и проверьте журнал квазара перед повторным запуском.";
            Log.Write($"{Error} {e.Message}");
        }
    }

    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    static string Checksum(string parent, List<Entry> entries) =>
        Hash(JsonSerializer.SerializeToUtf8Bytes(new { Parent = parent, Entries = entries }));

    // Уточнение после возврата относится к точной версии журнала, включая время каждой записи.
    // Обычный массив прежних версий принимаем только под основным именем.
    static List<Entry> Read(byte[] bytes, byte[]? parent = null)
    {
        List<Entry>? data;
        if (parent is null && JsonSerializer.Deserialize<JsonElement>(bytes).ValueKind == JsonValueKind.Array)
            data = JsonSerializer.Deserialize<List<Entry>>(bytes, Json);
        else
        {
            var revision = JsonSerializer.Deserialize<Revision>(bytes, Json) ?? throw new JsonException();
            if (string.IsNullOrEmpty(revision.Parent) || parent is not null && revision.Parent != Hash(parent) ||
                revision.Checksum != Checksum(revision.Parent, revision.Entries))
                throw new JsonException();
            data = revision.Entries;
        }
        if (data is null || data.Any(e => e is null || string.IsNullOrWhiteSpace(e.Stage) || string.IsNullOrWhiteSpace(e.Snapshot) || e.At == default)
            || data.DistinctBy(e => e.Stage).Count() != data.Count) throw new JsonException();
        return data;
    }

    // Вложенный снимок проверяем отдельно: остальные ступени всё ещё можно вернуть.
    internal static T ReadSnapshot<T>(string snapshot) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(snapshot, Json) ?? throw new JsonException(); }
        catch (JsonException e) { throw new InvalidDataException("В quasar.json повреждены данные для возврата настройки.", e); }
    }

    public void Put(string stage, string snapshot, bool prepared = false)
    {
        if (Entries.Any(e => e.Stage == stage)) throw new InvalidOperationException("Сначала нужно вернуть прежнее значение");
        Save([.. Entries, new(stage, snapshot, DateTime.UtcNow, prepared)]);
    }

    public void Remove(string stage)
    {
        var rest = Entries.Where(e => e.Stage != stage).ToList();
        try { Save(rest); }
        catch (InvalidOperationException) when (Error is not null)
        {
            // Свою настройку уже вернули. Не трогаем чужой файл и не повторяем успешный откат по таймеру.
            Entries = rest;
            throw;
        }
    }

    internal void Confirm(string stage, string snapshot) =>
        Save([.. Entries.Select(e => e.Stage == stage ? e with { Snapshot = snapshot, Prepared = false } : e)]);

    // Устройство уже ответило. Даже при отказе замены файла нельзя повторять действие по старому снимку.
    internal void Remember(string stage, string snapshot, bool prepared = false)
    {
        var next = Entries.Select(e => e.Stage == stage ? e with { Snapshot = snapshot, Prepared = prepared } : e).ToList();
        Entries = next;
        // Если чтение основного файла временно запрещено, оставляем уточнение к последней
        // известной версии. Заменить основной файл можно только после полной сверки в Promote.
        if (Check() is { } error && (Error is not null || !PendingMatches()))
            throw new InvalidOperationException(error);
        var parent = Hash(_saved!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Revision(parent, next, Checksum(parent, next)));
        // Пока основной файл занят, вторая ступень дополняет первую, сохраняя связь с тем же файлом.
        if (_pending is null) WriteNew(_path + ".new", bytes);
        else
        {
            WriteNew(_path + ".new.new", bytes);
            if (!StateFile.Matches(_path + ".new", _pending) || !StateFile.Matches(_path + ".new.new", bytes))
                throw new IOException("Изменился файл quasar.json.new");
            File.Move(_path + ".new.new", _path + ".new", true);
        }
        _pending = bytes;
        Promote();
    }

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

    bool PendingMatches() => StateFile.Matches(_path + ".new", _pending) && !File.Exists(_path + ".new.new");

    public string? Check()
    {
        if (Error is not null) return Error;
        try
        {
            if (StateFile.Matches(_path, _saved) && PendingMatches()) return null;
            return Error = "Файл quasar.json изменился во время работы. Сохраните копию, проверьте журнал и перезапустите программу.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Временная блокировка после возврата значения не должна отменить следующую попытку убрать запись.
            return $"Не удалось проверить quasar.json. Повторите попытку, когда файл будет доступен. {e.Message}";
        }
    }

    static void WriteNew(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    void Promote()
    {
        if (_pending is null) return;
        if (Check() is { } error) throw new InvalidOperationException(error);
        File.Move(_path + ".new", _path, true);
        _saved = _pending;
        _pending = null;
    }

    void Save(List<Entry> entries)
    {
        if (Check() is { } error) throw new InvalidOperationException(error);
        Promote();
        var bytes = entries.Count == 0 ? null : JsonSerializer.SerializeToUtf8Bytes(entries);
        if (bytes is null) File.Delete(_path);
        else
        {
            var fresh = _path + ".new";
            WriteNew(fresh, bytes);
            try
            {
                if (_saved is not null && !StateFile.Matches(_path, _saved) || !StateFile.Matches(fresh, bytes))
                    throw new IOException("Изменился журнал quasar.json");
                File.Move(fresh, _path, _saved is not null);
            }
            catch
            {
                if (StateFile.Matches(fresh, bytes)) File.Delete(fresh);
                throw;
            }
        }
        _saved = bytes;
        Entries = entries;
    }
}

/// Разжигает и гасит квазар. Все вызовы безопасны из любых потоков и выполняются по очереди.
public sealed class QuasarEngine(IReadOnlyList<IStage> stages, Journal journal)
{
    readonly Lock _gate = new();
    Ignition? _now;

    public IReadOnlyList<IStage> Stages => stages;
    public string? JournalError { get { lock (_gate) return journal.Check(); } }
    public IReadOnlyList<StageReport> Last { get; private set; } = JournalFailures(stages, journal.Error);
    public bool IsOn { get { lock (_gate) return _now is not null; } }
    public Ignition? Now { get { lock (_gate) return _now; } }

    /// Остались перемены от прошлого запуска, оборванного сбоем.
    public bool HasLeftovers { get { lock (_gate) return _now is null && journal.Entries.Count > 0; } }

    /// Меню у часов не должно ждать конца калибровки или отката. При включении журнал проверяется ещё раз.
    public bool CanIgnite
    {
        get
        {
            if (!_gate.TryEnter()) return false;
            try { return _now is null && journal.Entries.Count == 0 && journal.Check() is null; }
            finally { _gate.Exit(); }
        }
    }

    public event Action<StageReport>? Stage;

    public IReadOnlyList<StageReport> Ignite(Ignition x)
    {
        lock (_gate)
        {
            if (_now is not null) return Last;
            if (journal.Check() is { } error) return Last = JournalFailures(stages, error);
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
            // До повторной проверки устройства в журнале только намерение: откатывать пока нечего.
            journal.Put(s.Id, plan.Snapshot, prepared: true);
            string detail;
            try
            {
                detail = s.Apply(x, plan.Snapshot, () =>
                {
                    var pending = plan.Pending ?? plan.Snapshot;
                    journal.Confirm(s.Id, pending);
                    snapshot = pending;
                });
            }
            catch (Exception e) when (snapshot is null || e is StageChangedException)
            {
                var started = snapshot is not null;
                snapshot = null;
                // Драйвер мог отказать уже после отметки о начале (например, схема занята).
                if (started) journal.Remember(s.Id, plan.Snapshot, prepared: true);
                journal.Remove(s.Id);
                throw;
            }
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
            if (journal.Check() is { } error) return Last = JournalFailures(stages, error);
            var done = RevertAll();
            Last = Failures(done);
            return done;
        }
    }

    static IReadOnlyList<StageReport> Failures(IEnumerable<StageReport> reports) =>
        [.. reports.Where(r => r.Status == StageStatus.Failed)];

    static List<StageReport> JournalFailures(IReadOnlyList<IStage> steps, string? error) =>
        error is null ? [] : [.. steps.Select(s => new StageReport(s.Id, s.Title, StageStatus.Failed, error))];

    List<StageReport> RevertAll()
    {
        if (journal.Error is not null && journal.Entries.Count == 0) return JournalFailures(stages, journal.Error);
        var done = new List<StageReport>();
        try { if (journal.Error is null) journal.ArchiveLegacy(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Log.Write($"Архив прежнего квазара: {e.Message}"); }
        foreach (var entry in journal.Entries.Reverse().ToArray())
        {
            var s = stages.FirstOrDefault(s => s.Id == entry.Stage);
            var r = s is null ? new StageReport(entry.Stage, entry.Stage, StageStatus.Failed, "Неизвестная ступень из прежней версии") : Undo(s, entry.Snapshot, entry.Prepared);
            done.Add(r);
            Stage?.Invoke(r);
        }
        return done;
    }

    StageReport Undo(IStage s, string snapshot, bool prepared = false)
    {
        try
        {
            if (!prepared) s.Revert(snapshot);
            journal.Remove(s.Id);
            return new(s.Id, s.Title, StageStatus.Reverted, "");
        }
        catch (Exception e)
        {
            // Запись остаётся в журнале: попробуем ещё раз при следующем запуске.
            Log.Write($"Ступень {s.Id} не откатилась: {e}");
            if (e is StageRetryException retry)
            {
                try { journal.Remember(s.Id, retry.Snapshot); }
                catch (Exception error)
                {
                    Log.Write($"Не удалось уточнить журнал отката {s.Id}: {error}");
                    return new(s.Id, s.Title, StageStatus.Failed, $"{e.Message}. Не удалось обновить quasar.json: {error.Message}");
                }
            }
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
            if (journal.Check() is { } error) throw new InvalidOperationException(error);
            var s = stages.Single(item => item.Id == stage);
            var snapshot = capture();
            journal.Put(stage, snapshot);
            Exception? failure = null;
            try { return work(); }
            catch (Exception e) { failure = e; throw; }
            finally
            {
                var result = Undo(s, snapshot);
                if (result.Status == StageStatus.Failed)
                {
                    Last = [result];
                    var undo = new InvalidOperationException($"Не удалось вернуть настройки: {result.Detail}");
                    if (failure is null) throw undo;
                    var combined = new AggregateException("Сбой калибровки и возврата настроек", failure, undo);
                    Log.Write(combined.ToString());
                    throw combined;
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
