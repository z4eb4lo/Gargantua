using System.Text.Json;

namespace Gargantua.Core.Quasar;

/// Настройки игрового режима. Значения по умолчанию подобраны под эту машину.
public sealed record QuasarSettings
{
    /// Выключенные ступени. Разгон требует осознанного согласия, поэтому выключен изначально.
    public HashSet<string> Off { get; init; } = ["gpu-clocks"];

    /// Игры, при запуске которых квазар зажигается сам.
    public HashSet<string> Auto { get; init; } = ["genshin"];

    /// 0 означает «максимум, разрешённый картой».
    public int GpuWatts { get; init; }

    public int CoreOffset { get; init; }
    public int MemoryOffset { get; init; }

    /// Записывать ли игровые сессии в чёрный ящик.
    public bool Record { get; init; } = true;

    /// Решения человека по программам: имя без .exe → не трогать, прижать или заморозить.
    public Dictionary<string, Fate> Fates { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record AppSettings
{
    public QuasarSettings Quasar { get; init; } = new();
    public HashSet<string> Ignored { get; init; } = [];
    public bool Sound { get; init; } = true;
    public bool ReducedMotion { get; init; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static AppSettings Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(path), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Настройки не читаются, беру стандартные: {e.Message}");
            return new();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".new", JsonSerializer.SerializeToUtf8Bytes(this, Json));
        File.Move(path + ".new", path, true);
    }
}
