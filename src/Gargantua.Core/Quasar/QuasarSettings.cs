using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gargantua.Core.Quasar;

/// Настройки игрового режима. Значения по умолчанию подобраны под эту машину.
public sealed record QuasarSettings
{
    /// Выключенные ступени. Разгон требует осознанного согласия, поэтому выключен изначально.
    [JsonRequired]
    public HashSet<string> Off { get; init; } = ["gpu-clocks"];

    /// Игры, при запуске которых квазар зажигается сам.
    [JsonRequired]
    public HashSet<string> Auto { get; init; } = ["genshin"];

    /// 0 означает «максимум, разрешённый картой».
    [JsonRequired]
    public int GpuWatts { get; init; }

    public int CoreOffset { get; init; }
    public int MemoryOffset { get; init; }

    /// Записывать ли игровые сессии в чёрный ящик.
    [JsonRequired]
    public bool Record { get; init; } = true;

}

public sealed record AppSettings
{
    byte[]? _saved;
    [JsonRequired]
    public QuasarSettings Quasar { get; init; } = new();
    [JsonRequired]
    public HashSet<string> Ignored { get; init; } = [];
    public bool Sound { get; init; } = true;
    public bool ReducedMotion { get; init; }
    [JsonIgnore]
    public string? Error { get; private init; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static AppSettings Load(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var value = JsonSerializer.Deserialize<AppSettings>(bytes, Json);
            if (value is null || !value.Valid()) throw new JsonException("Неверные значения настроек");
            value._saved = bytes;
            return value;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // Сбой при первой записи мог оставить единственную копию под временным именем.
            if (!File.Exists(path + ".new")) return new();
            return ReadOnly("Прервана запись settings.json.new.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Не удалось прочитать настройки: {e.Message}");
            return ReadOnly("Не удалось прочитать settings.json.");
        }
    }

    static AppSettings ReadOnly(string reason) => new()
    {
        Error = $"{reason} Включён режим просмотра. Проверьте файл в %LOCALAPPDATA%\\Gargantua и перезапустите программу.",
        Quasar = new() { Auto = [], Record = false, Off = ["power", "gpu-power", "gpu-clocks", "screen"] },
        Sound = false,
    };

    bool Valid() => Quasar is { Off: not null, Auto: not null, GpuWatts: >= 0, CoreOffset: >= 0 and <= 600, MemoryOffset: >= 0 and <= 4000 }
        && !Quasar.Off.Any(string.IsNullOrWhiteSpace) && !Quasar.Auto.Any(string.IsNullOrWhiteSpace)
        && Ignored is not null && !Ignored.Any(string.IsNullOrWhiteSpace);

    public AppSettings Check(string path)
    {
        if (Error is not null) return this;
        try { if (StateFile.Matches(path, _saved)) return this; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"Проверка настроек: {e.Message}"); }
        return ReadOnly("Файл settings.json изменился или недоступен.") with { ReducedMotion = ReducedMotion };
    }

    public void Save(string path)
    {
        if (Check(path).Error is { } error) throw new InvalidOperationException(error);
        if (!Valid()) throw new InvalidOperationException("Неверные значения настроек. Файл не изменён.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        StateFile.Write(path, bytes);
        _saved = bytes;
    }
}
