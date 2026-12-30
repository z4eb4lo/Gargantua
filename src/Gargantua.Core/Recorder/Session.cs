using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Recorder;

/// Fps: кадры, делённые на время. Low1 и Low01: средняя частота самых медленных 1 % и 0,1 % кадров.
public readonly record struct FrameSummary(int Frames, double Fps, double Low1, double Low01, double Worst, int Stutters);

public static class FrameStats
{
    const int Window = 60;

    public static FrameSummary Of(ReadOnlySpan<float> ms)
    {
        if (ms.Length == 0) return default;
        double total = 0;
        foreach (var f in ms) total += f;
        var sorted = ms.ToArray();
        Array.Sort(sorted);
        return new(ms.Length, ms.Length * 1000 / total, Slowest(sorted, 0.01), Slowest(sorted, 0.001), sorted[^1], Stutters(ms));
    }

    static double Slowest(float[] sorted, double share)
    {
        var count = Math.Max(1, (int)(sorted.Length * share));
        double sum = 0;
        for (var i = sorted.Length - count; i < sorted.Length; i++) sum += sorted[i];
        return count * 1000 / sum;
    }

    /// Рывок: кадр в 2,5 раза дольше соседей и заметный глазу. Просто тяжёлая сцена рывком не считается.
    static int Stutters(ReadOnlySpan<float> ms)
    {
        var count = 0;
        double sum = 0;
        for (var i = 0; i < ms.Length; i++)
        {
            var near = Math.Min(i, Window);
            var mean = near == 0 ? ms[i] : sum / near;
            if (near == Window && ms[i] > mean * 2.5 && ms[i] > mean + 4) count++;
            // Сам рывок в среднее не попадает, иначе он спрячет соседний.
            var add = ms[i] > mean * 2.5 && near == Window ? mean : ms[i];
            sum += add - (near == Window ? sum / Window : 0);
        }
        return count;
    }
}

/// Одна секунда игры.
public sealed record Sample
{
    public int T { get; init; }
    public double Fps { get; init; }
    public double Worst { get; init; }
    public int GpuLoad { get; init; }
    public double GpuWatts { get; init; }
    public int GpuTemp { get; init; }
    public int GpuMhz { get; init; }
    public int Vram { get; init; }
    public GpuBrake Brakes { get; init; }
    public int CpuLoad { get; init; }
    public int CpuPeak { get; init; }
    public int CpuMhz { get; init; }
    public int FreeRam { get; init; }
    public bool Front { get; init; }
}

public sealed record Session
{
    public required string Id { get; init; }
    public required string GameId { get; init; }
    public required string GameName { get; init; }
    public DateTime Started { get; init; }
    public int Seconds { get; init; }
    public bool Quasar { get; init; }
    public int GpuLimit { get; init; }
    public int VramTotal { get; init; }
    public int RefreshHz { get; init; }
    public int FpsCap { get; init; }
    public FrameSummary Summary { get; init; }
    public IReadOnlyList<Sample> Samples { get; init; } = [];
}

public enum Bottleneck { Unknown, Gpu, Cpu, Cap, Mixed }

public sealed record Note(string Kind, string Text);

/// Во что упёрлась игра и что ей мешало.
public sealed record Verdict(Bottleneck Bottleneck, string Headline, string Detail, IReadOnlyList<Note> Notes)
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static Verdict Of(Session s)
    {
        var play = s.Samples.Where(x => x.Front && x.Fps > 1).ToArray();
        if (play.Length < 30) return new(Bottleneck.Unknown, "Слишком короткая запись", "Для вывода нужно хотя бы полминуты игры.", []);

        double Share(Func<Sample, bool> test) => play.Count(test) / (double)play.Length;
        string Percent(double share) => string.Create(Ru, $"{Math.Round(share * 100)} %");
        int Mean(Func<Sample, double> of) => (int)Math.Round(play.Average(of));

        var cap = s.FpsCap > 0 ? s.FpsCap : s.RefreshHz;
        var capped = cap > 1 ? Share(x => Math.Abs(x.Fps - cap) <= cap * 0.03) : 0;
        var hasGpu = Share(x => x.GpuMhz > 0 || x.GpuLoad > 0 || x.GpuTemp > 0 || x.GpuWatts > 0) > 0.5;
        var gpu = Share(x => x.GpuLoad >= 95);
        var cpu = Share(x => x.GpuLoad < 93 && x.CpuPeak >= 85);

        var notes = new List<Note>();
        if (Share(x => (x.Brakes & (GpuBrake.SwThermal | GpuBrake.HwThermal | GpuBrake.HwSlowdown)) != 0) is > 0.02 and var hot)
            notes.Add(new("heat", $"Видеокарта сбрасывала частоту из-за нагрева {Percent(hot)} времени, максимум {play.Max(x => x.GpuTemp)} °C."));
        if (Share(x => (x.Brakes & GpuBrake.PowerCap) != 0) is > 0.1 and var power)
            notes.Add(new("power", $"Видеокарта упиралась в лимит {s.GpuLimit} Вт {Percent(power)} времени."));
        if (s.VramTotal > 0 && Share(x => x.Vram > s.VramTotal * 0.94) is > 0.05 and var full)
            notes.Add(new("vram", $"Видеопамять была заполнена почти целиком {Percent(full)} времени. Помогут текстуры на ступень ниже."));
        if (Share(x => x.FreeRam < 2048) is > 0.05 and var tight)
            notes.Add(new("ram", $"Свободной ОЗУ оставалось меньше 2 ГБ {Percent(tight)} времени."));

        if (Hitches(s, play) is { } hitches) notes.Add(hitches);
        if (notes.All(n => n.Kind != "heat") && play.Max(x => x.GpuTemp) is > 0 and var max)
            notes.Add(new("calm", $"Максимальная температура видеокарты за время записи: {max} °C."));

        if (!hasGpu) return new(Bottleneck.Unknown, "Мало данных о видеокарте", "Кадры записаны, но без показаний видеокарты трудно понять, что ограничивало скорость.", notes);
        if (gpu > 0.5) return new(Bottleneck.Gpu, "Упёрлись в видеокарту", $"Загрузка карты была не ниже 95 % в течение {Percent(gpu)} времени. Попробуйте снизить качество теней или масштаб рендеринга.", notes);
        if (capped > 0.6) return new(Bottleneck.Cap, $"Около {cap} FPS", $"{Percent(capped)} времени частота кадров близка к {(s.FpsCap > 0 ? "лимиту игры" : "частоте монитора")}. Возможно, работает ограничитель. Средняя загрузка видеокарты — {Mean(x => x.GpuLoad)} %.", notes);
        if (cpu > 0.5) return new(Bottleneck.Cpu, "Упёрлись в процессор", $"Самый занятый поток загружен в среднем на {Mean(x => x.CpuPeak)} %, видеокарта — на {Mean(x => x.GpuLoad)} %. Сравните с записью при меньшей дальности прорисовки.", notes);
        return new(Bottleneck.Mixed, "Нагрузка распределена ровно", $"Видеокарта в среднем {Mean(x => x.GpuLoad)} %, самое занятое ядро {Mean(x => x.CpuPeak)} %.", notes);
    }

    /// Что было занято ровно в те секунды, когда игра спотыкалась. Среднее за сессию об этом молчит.
    static Note? Hitches(Session s, Sample[] play)
    {
        const double visible = 40;
        var bad = play.Where(x => x.Worst > visible).ToArray();
        if (bad.Length == 0) return null;
        bool Mostly(Func<Sample, bool> test) => bad.Count(test) > bad.Length * 0.6;
        var cause = Mostly(x => x.CpuPeak >= 95) ? "Почти всегда в этот миг был забит процессор."
            : s.VramTotal > 0 && Mostly(x => x.Vram > s.VramTotal * 0.94) ? "Почти всегда в этот миг была заполнена видеопамять."
            : "Ни процессор, ни память в этот миг не упирались: похоже на подгрузку мира или сборку шейдеров.";
        return new("hitch", $"Секунд с рывком дольше {visible} мс: {bad.Length} из {play.Length}. {cause}");
    }
}

/// Сессии на диске: по одному сжатому файлу. Заголовок лежит отдельной строкой, чтобы список не читал замеры.
public sealed class SessionStore(string folder)
{
    const string Suffix = ".json.gz";
    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public void Save(Session s)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, s.Id + Suffix);
        using (var file = File.Create(path + ".new"))
        using (var zip = new GZipStream(file, CompressionLevel.Optimal))
        using (var writer = new StreamWriter(zip))
        {
            writer.WriteLine(JsonSerializer.Serialize(s with { Samples = [] }, Json));
            writer.WriteLine(JsonSerializer.Serialize(s.Samples, Json));
        }
        File.Move(path + ".new", path, true);
    }

    public IReadOnlyList<Session> List() => !Directory.Exists(folder) ? [] :
        [.. Directory.EnumerateFiles(folder, "*" + Suffix).Select(f => Read(f, false)).OfType<Session>().OrderByDescending(s => s.Started)];

    public Session? Load(string id) => Path.GetFileName(id) == id ? Read(Path.Combine(folder, id + Suffix), true) : null;

    public void Delete(string id) { if (Path.GetFileName(id) == id) File.Delete(Path.Combine(folder, id + Suffix)); }

    static Session? Read(string path, bool samples)
    {
        try
        {
            using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
            var head = JsonSerializer.Deserialize<Session>(reader.ReadLine() ?? "", Json);
            return samples && head is not null ? head with { Samples = JsonSerializer.Deserialize<Sample[]>(reader.ReadLine() ?? "[]", Json) ?? [] } : head;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException) { return null; }
    }
}
