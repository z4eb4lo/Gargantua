using System.Text.Json;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Microsoft.Win32;

namespace Gargantua.Core.Audit;

/// Постоянная починка, которую можно отменить. В отличие от ступеней квазара живёт до решения человека.
public interface IRepair
{
    string Id { get; }
    bool Valid(string snapshot) => !string.IsNullOrWhiteSpace(snapshot);
    string Capture();
    // После всех проверок, непосредственно перед первой записью, вызвать begin.
    void Apply(string snapshot, Action begin);
    void Undo(string was, CancellationToken stop = default);
    bool Restored(string was) => Capture() == was;
}

public sealed class Repairs(IReadOnlyList<IRepair> repairs, string path)
{
    static readonly JsonSerializerOptions Json = new() { AllowDuplicateProperties = false };
    readonly Lock _gate = new();
    sealed record Backup(Dictionary<string, string> Values, byte[]? Bytes);
    Backup? _was = File.Exists(path + ".new") ? null : Load(path, repairs);

    bool _staging;
    const string BackupError = "Проверьте repairs.json и repairs.json.new в %LOCALAPPDATA%\\Gargantua. Сохраните копию исходных файлов и перезапустите программу после восстановления.";

    // Под _gate временное имя штатно существует при обратном вызове из Apply.
    Backup? Status()
    {
        if (!_staging && File.Exists(path + ".new")) _was = null;
        return _was;
    }

    public string? Error { get { lock (_gate) return Status() is null ? BackupError : null; } }
    public bool CanUndo(string id) { lock (_gate) return Status()?.Values.ContainsKey(id) == true && repairs.Any(r => r.Id == id); }

    // Учитываем изменения за время работы, в том числе из другого сеанса Windows.
    Dictionary<string, string> Original(bool staged = false)
    {
        if (_was is not null && (staged || !File.Exists(path + ".new")) && Load(path, repairs) is { } disk &&
            disk.Bytes.AsSpan().SequenceEqual(_was.Bytes)) return _was.Values;
        _was = null;
        throw new InvalidOperationException(BackupError);
    }

    public void Fix(string id, CancellationToken stop = default)
    {
        lock (_gate)
        {
            var was = Original();
            var r = repairs.Single(r => r.Id == id);
            stop.ThrowIfCancellationRequested();
            // Повторная починка не должна затереть память о том, что было в самом начале.
            if (was.TryGetValue(id, out var saved)) r.Apply(saved, stop.ThrowIfCancellationRequested);
            else
            {
                var before = r.Capture();
                stop.ThrowIfCancellationRequested();
                if (!r.Valid(before)) throw new InvalidOperationException("Не удалось сохранить допустимые исходные настройки");
                Save(new(was) { [id] = before }, stop, r);
            }
            Log.Write($"Починка {id} применена");
        }
    }

    public void Undo(string id, CancellationToken stop = default)
    {
        lock (_gate)
        {
            var was = Original();
            var r = repairs.Single(r => r.Id == id);
            stop.ThrowIfCancellationRequested();
            if (!was.TryGetValue(id, out var before)) throw new InvalidOperationException("Нет сохранённой настройки для возврата");
            r.Undo(before, stop);
            if (!r.Restored(before)) throw new InvalidOperationException("Устройство не подтвердило возврат настроек. Сохранил копию для повтора.");
            var next = new Dictionary<string, string>(was);
            next.Remove(id);
            Save(next, CancellationToken.None);
            Log.Write($"Починка {id} отменена");
        }
    }

    // До начала записи копия остаётся под временным именем: даже при отказе удаления
    // она не даёт права менять устройство. После начала сохраняем её при любом исходе.
    void Save(Dictionary<string, string> next, CancellationToken stop, IRepair? repair = null)
    {
        stop.ThrowIfCancellationRequested();
        Original();
        var fresh = path + ".new";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(next);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new FileStream(fresh, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
        }
        catch
        {
            // Даже совпадение байтов не подтверждает успешный Flush. Оставляем обе копии.
            _was = null;
            throw;
        }
        var committed = false;
        _staging = true;
        try
        {
            stop.ThrowIfCancellationRequested();
            if (repair is null) Begin();
            else repair.Apply(next[repair.Id], Begin);
        }
        finally
        {
            _staging = false;
            if (!committed)
            {
                try
                {
                    if (StateFile.Matches(fresh, bytes)) File.Delete(fresh);
                    else _was = null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _was = null;
                    Log.Write($"Не удалось убрать временную копию починки: {e.Message}");
                }
            }
        }

        void Begin()
        {
            stop.ThrowIfCancellationRequested();
            Original(staged: true);
            if (!StateFile.Matches(fresh, bytes)) throw new InvalidOperationException("Изменилась временная копия починки");
            stop.ThrowIfCancellationRequested();
            File.Move(fresh, path, _was!.Bytes is not null);
            committed = true;
            _was = new(next, bytes);
        }
    }

    static Backup? Load(string path, IReadOnlyList<IRepair> choices)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(bytes, Json);
            if (data is null || data.Any(p => string.IsNullOrWhiteSpace(p.Key) || string.IsNullOrWhiteSpace(p.Value) ||
                choices.FirstOrDefault(r => r.Id == p.Key)?.Valid(p.Value) == false))
                throw new JsonException("Неверное название устройства или исходное значение");
            return new(data, bytes);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new([], null); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { Log.Write($"Память о починках не читается: {e.Message}"); return null; }
    }
}

/// Одно число в реестре.
public sealed class RegistryRepair(string id, string key, string name, int value) : IRepair
{
    const string Absent = "нет";
    public string Id => id;
    public bool Valid(string snapshot) => snapshot == Absent || id switch
    {
        "hags" => snapshot is "0" or "1" or "2",
        "trim" => snapshot is "0" or "1",
        _ => int.TryParse(snapshot, out _),
    };
    public string Capture()
    {
#if WINDOWS
        return Registry.GetValue(key, name, null) switch
        {
            null => Absent,
            int n => n.ToString(),
            _ => throw new InvalidOperationException($"Неожиданный тип параметра {name}. Изменения отменены."),
        };
#else
        // На Linux реестра нет: параметр считается отсутствующим, запись — ничего.
        _ = (key, name, value);
        return Absent;
#endif
    }

    public void Apply(string snapshot, Action begin)
    {
        begin();
#if WINDOWS
        var current = Capture();
        if (current == value.ToString()) return;
        if (current != snapshot) throw new InvalidOperationException($"Параметр {name} уже изменился");
        Registry.SetValue(key, name, value, RegistryValueKind.DWord);
        if (Capture() != value.ToString()) throw new InvalidOperationException($"Windows не подтвердила запись {name}");
#endif
    }

    public void Undo(string was, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
#if WINDOWS
        if (was != Absent) { Registry.SetValue(key, name, int.Parse(was), RegistryValueKind.DWord); return; }
        var slash = key.IndexOf('\\');
        using var root = key[..slash] == "HKEY_CURRENT_USER" ? Registry.CurrentUser.OpenSubKey(key[(slash + 1)..], true) : Registry.LocalMachine.OpenSubKey(key[(slash + 1)..], true);
        stop.ThrowIfCancellationRequested();
        root?.DeleteValue(name, false);
#endif
    }
}

/// Переносит максимум в существующий профиль установленного Genshin. Старые копии могут содержать и другие игры.
public sealed class GpuIdleRepair(Func<IReadOnlyList<Game>> library, Func<INvProfiles?>? profiles = null) : IRepair
{
    sealed record Was(uint? Base, Dictionary<string, uint?> Games);
    static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public string Id => "gpu-idle";

    public bool Valid(string snapshot)
    {
        try
        {
            return JsonSerializer.Deserialize<Was>(snapshot, Json) is { Base: null or <= NvProfiles.PowerOptimal, Games: { } saved } &&
                saved.Values.All(value => value is null or <= NvProfiles.PowerOptimal) &&
                saved.Keys.All(exe => exe.Length is > 4 and <= 255 && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && exe.IndexOfAny(Path.GetInvalidFileNameChars()) < 0) &&
                saved.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() == saved.Count;
        }
        catch (JsonException) { return false; }
    }

    static uint? Own(INvProfiles p, nint profile) => profile != 0 && p.Get(profile, NvProfiles.PowerMode) is { Own: true, Factory: false } s ? s.Value : null;

    INvProfiles Open() => (profiles is null ? NvProfiles.Open() : profiles()) ?? throw new InvalidOperationException("Профили драйвера NVIDIA недоступны");

    static nint Profile(INvProfiles p, string exe)
    {
        var id = p.ForApp(exe);
        return id != 0 && id != p.Base() ? id : throw new InvalidOperationException($"В драйвере нет отдельного профиля {exe}");
    }

    string[] Installed() => [.. library().Where(g => g.Id == "genshin" && g.Source == "HoYoPlay")
        .SelectMany(g => g.Processes.Where(exe => File.Exists(Path.Combine(g.Folder, exe))))
        .Select(exe => exe.ToLowerInvariant()).Distinct()];

    public string Capture()
    {
        var games = Installed();
        if (games.Length == 0) throw new InvalidOperationException("Не найдена установленная игра Genshin Impact");
        using var p = Open();
        var initial = Own(p, p.Base());
        if (initial != NvProfiles.PowerMax) throw new InvalidOperationException("Общий режим питания NVIDIA уже изменился");
        return JsonSerializer.Serialize(new Was(initial, games.ToDictionary(exe => exe, exe => Own(p, Profile(p, exe)))));
    }

    public void Apply(string snapshot, Action begin)
    {
        var was = JsonSerializer.Deserialize<Was>(snapshot, Json)!;
        if (was.Games.Count == 0 || was.Games.Keys.Except(Installed(), StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidOperationException("Состав игр изменился. Сначала верните прежние настройки NVIDIA.");
        var goal = new Was(null, was.Games.Keys.ToDictionary(exe => exe, _ => (uint?)NvProfiles.PowerMax));
        using (var p = Open())
        {
            if (Matches(p, goal)) return;
            if (!Matches(p, was)) throw new InvalidOperationException("Настройки питания NVIDIA изменились. Проверьте их перед повторной попыткой.");
            begin();
            Write(p, goal);
        }
        using var check = Open();
        if (!Matches(check, goal)) throw new InvalidOperationException("Драйвер не подтвердил новые параметры питания. Проверьте их или верните прежние.");
    }

    public void Undo(string snapshot, CancellationToken stop = default)
    {
        using var p = Open();
        var was = JsonSerializer.Deserialize<Was>(snapshot, Json)!;
        stop.ThrowIfCancellationRequested();
        Write(p, was);
    }

    public bool Restored(string was)
    {
        using var p = Open();
        return Matches(p, JsonSerializer.Deserialize<Was>(was, Json)!);
    }

    static bool Matches(INvProfiles p, Was state) => Own(p, p.Base()) == state.Base &&
        state.Games.All(g => Own(p, Profile(p, g.Key)) == g.Value);

    static void Write(INvProfiles p, Was state)
    {
        foreach (var (exe, value) in state.Games) Put(Profile(p, exe), value);
        Put(p.Base(), state.Base);
        p.Save();

        void Put(nint profile, uint? value)
        {
            if (value is { } v) p.Set(profile, NvProfiles.PowerMode, v); else p.Reset(profile, NvProfiles.PowerMode);
        }
    }
}

public sealed class ScreenRepair : IRepair
{
    static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public string Id => "screen";
    public bool Valid(string snapshot)
    {
        if (int.TryParse(snapshot, out var hz)) return hz is > 1 and <= ushort.MaxValue;
        try { return JsonSerializer.Deserialize<ScreenMode>(snapshot, Json).Valid; }
        catch (JsonException) { return false; }
    }

    public string Capture()
    {
        var mode = Monitor();
        if (mode != Display.Saved() || !Display.Supports(mode))
            throw new InvalidOperationException("Не удалось подтвердить сохранённый режим экрана. Проверьте частоту и разрешение в Windows.");
        return JsonSerializer.Serialize(mode);
    }

    public void Apply(string snapshot, Action begin)
    {
        var now = Monitor();
        var before = Original(snapshot, now);
        var best = Display.BestHz(now);
        if (best <= 1 || now != Display.Saved() || now != before && now.Hz != best)
            throw new InvalidOperationException("Режим экрана уже изменился. Проверьте настройки в Windows.");
        if (best == now.Hz) return;
        begin();
        Switch(now, best);
    }

    public void Undo(string was, CancellationToken stop = default)
    {
        var now = Monitor();
        var before = Original(was, now);
        var saved = Display.Saved();
        if (!saved.Valid || saved.Width != now.Width || saved.Height != now.Height)
            throw new InvalidOperationException("Проверьте сохранённое разрешение экрана в Windows.");
        stop.ThrowIfCancellationRequested();
        if (now != before || saved != before) Switch(now, before.Hz);
    }

    public bool Restored(string was)
    {
        var now = Monitor();
        return now == Original(was, now) && now == Display.Saved();
    }

    // В прежней описи сохранялась только частота. Для неё разрешение можно узнать лишь при возврате.
    static ScreenMode Original(string snapshot, ScreenMode now)
    {
        var before = int.TryParse(snapshot, out var hz) ? now with { Hz = hz } : JsonSerializer.Deserialize<ScreenMode>(snapshot, Json);
        if (!before.Valid || before.Width != now.Width || before.Height != now.Height)
            throw new InvalidOperationException("Для возврата частоты верните прежнее разрешение экрана.");
        return before;
    }

    static ScreenMode Monitor()
    {
        var mode = Display.Current();
        if (!mode.Valid) throw new InvalidOperationException("Для переключения частоты нужен доступ к монитору за этим компьютером");
        return mode;
    }

    static void Switch(ScreenMode now, int hz)
    {
        var goal = now with { Hz = hz };
        if (!Display.SetHz(hz, forever: true, expected: now) || Monitor() != goal || Display.Saved() != goal)
            throw new InvalidOperationException($"Windows не подтвердила сохранение частоты {hz} Гц");
    }
}
