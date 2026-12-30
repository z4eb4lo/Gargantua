using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;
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
        foreach (var f in ms)
        {
            if (f <= 0 || !float.IsFinite(f)) return Of([.. ms.ToArray().Where(x => x > 0 && float.IsFinite(x))]);
            total += f;
        }
        var sorted = ms.ToArray();
        Array.Sort(sorted);
        return new(ms.Length, ms.Length * 1000.0 / total, Slowest(sorted, 0.01), Slowest(sorted, 0.001), sorted[^1], Stutters(ms));
    }

    static double Slowest(float[] sorted, double share)
    {
        var count = Math.Max(1, (int)(sorted.Length * share));
        double sum = 0;
        for (var i = sorted.Length - count; i < sorted.Length; i++) sum += sorted[i];
        return count * 1000.0 / sum;
    }

    /// Рывок: кадр в 2,5 раза дольше соседей и заметный глазу. Просто тяжёлая сцена рывком не считается.
    static int Stutters(ReadOnlySpan<float> ms)
    {
        var count = 0;
        double sum = 0;
        for (var i = 0; i < ms.Length; i++)
        {
            if (i >= Window)
            {
                var mean = sum / Window;
                var limit = Math.Max(mean * 2.5, mean + 4);
                // После отдельного рывка частота быстро возвращается. При смене сцены меняется и само среднее.
                if (ms[i] > limit)
                {
                    var end = Math.Min(ms.Length, i + 6);
                    var next = i + 1;
                    while (next < end && ms[next] > limit) next++;
                    if (next < end || i == ms.Length - 1) count++;
                }
                sum -= ms[i - Window];
            }
            sum += ms[i];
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
    public int? GpuLoad { get; init; }
    public double GpuWatts { get; init; }
    public int GpuTemp { get; init; }
    public int GpuMhz { get; init; }
    public int? Vram { get; init; }
    public GpuBrake Brakes { get; init; }
    public int? CpuLoad { get; init; }
    public int? CpuPeak { get; init; }
    public int CpuMhz { get; init; }
    public int? FreeRam { get; init; }
    public bool Front { get; init; }
    /// В старых записях известен только режим всей сессии.
    public bool? Quasar { get; init; }
}

public sealed record Session
{
    public required string Id { get; init; }
    public required string GameId { get; init; }
    public required string GameName { get; init; }
    public DateTime Started { get; init; }
    public int Seconds { get; init; }
    public int ActiveSeconds { get; init; }
    public bool Quasar { get; init; }
    public bool Mixed { get; init; }
    public int GpuLimit { get; init; }
    public int VramTotal { get; init; }
    public int RefreshHz { get; init; }
    public int FpsCap { get; init; }
    public FrameSummary Summary { get; init; }
    public IReadOnlyList<Sample> Samples { get; init; } = [];

    internal Session WithActivity(bool preserveMixed = false)
    {
        var (on, off) = (0, 0);
        var incomplete = false;
        foreach (var s in Samples)
            if (s.Front && s.Fps > 1)
            {
                if (s.Quasar is null) incomplete = true;
                if (s.Quasar ?? Quasar) on++; else off++;
            }
        return this with { ActiveSeconds = on + off, Quasar = on > 0, Mixed = (on > 0 && off > 0) || (preserveMixed && incomplete) };
    }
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

        var cap = s.FpsCap > 0 ? s.FpsCap : s.Mixed ? 0 : s.RefreshHz;
        var capped = cap > 1 ? Share(x => Math.Abs(x.Fps - cap) <= cap * 0.03) : 0;
        // Раньше в отсутствие карты сохранялись одни нули. Частота и температура сами по себе загрузку не показывают.
        var measured = play.Where(x => x.GpuLoad is >= 0 and <= 100 &&
            (x.GpuLoad > 0 || x.GpuMhz > 0 || x.GpuTemp > 0 || x.GpuWatts > 0)).ToArray();

        var notes = new List<Note>();
        var hottest = play.Max(x => x.GpuTemp);
        if (Share(x => (x.Brakes & (GpuBrake.SwThermal | GpuBrake.HwThermal)) != 0) is > 0.02 and var hot)
            notes.Add(new("heat", $"Видеокарта снижала частоту из-за нагрева {Percent(hot)} времени{(hottest > 0 ? $", максимум {hottest} °C" : "")}."));
        else if (Share(x => (x.Brakes & (GpuBrake.HwSlowdown | GpuBrake.HwPowerBrake)) != 0) is > 0.02 and var slowed)
            notes.Add(new("slowdown", $"Аппаратное ограничение частоты видеокарты действовало {Percent(slowed)} времени. Причину по этой записи определить нельзя."));
        if (Share(x => (x.Brakes & GpuBrake.PowerCap) != 0) is > 0.1 and var power)
            notes.Add(new("power", $"Видеокарта упиралась в лимит мощности{(!s.Mixed && s.GpuLimit > 0 ? $" {s.GpuLimit} Вт" : "")} в течение {Percent(power)} времени."));
        if (s.VramTotal > 0 && Share(x => x.Vram > s.VramTotal * 0.94) is > 0.05 and var full)
            notes.Add(new("vram", $"Видеопамять была заполнена почти целиком {Percent(full)} времени. Помогут текстуры на ступень ниже."));
        if (Share(x => x.FreeRam is >= 0 and < 2048) is > 0.05 and var tight)
            notes.Add(new("ram", $"Свободной ОЗУ оставалось меньше 2 ГБ {Percent(tight)} времени."));

        if (Hitches(s, play) is { } hitches) notes.Add(hitches);
        if (notes.All(n => n.Kind != "heat") && hottest > 0)
            notes.Add(new("calm", $"Максимальная температура видеокарты за время записи: {hottest} °C."));

        if (measured.Length <= play.Length / 2) return new(Bottleneck.Unknown, "Мало данных о видеокарте", "Кадры записаны, но не хватает показаний загрузки видеокарты, чтобы понять, что ограничивало скорость.", notes);
        var gpu = measured.Count(x => x.GpuLoad >= 95) / (double)play.Length;
        var load = (int)Math.Round(measured.Average(x => x.GpuLoad!.Value));
        if (gpu > 0.5) return new(Bottleneck.Gpu, "Упёрлись в видеокарту", $"Загрузка карты была не ниже 95 % в течение {Percent(gpu)} времени. Попробуйте снизить качество теней или масштаб рендеринга.", notes);
        if (capped > 0.6) return new(Bottleneck.Cap, $"Около {cap} FPS", $"{Percent(capped)} времени частота кадров близка к {(s.FpsCap > 0 ? "лимиту игры" : "частоте монитора")}. Возможно, работает ограничитель. Средняя загрузка видеокарты — {load} %.", notes);
        var paired = measured.Where(x => x.CpuPeak is >= 0 and <= 100).ToArray();
        if (paired.Length <= play.Length / 2) return new(Bottleneck.Unknown, "Мало данных о процессоре", "Для сравнения нужны одновременные показания загрузки процессора и видеокарты.", notes);
        var peak = (int)Math.Round(paired.Average(x => x.CpuPeak!.Value));
        var cpu = paired.Count(x => x.GpuLoad < 93 && x.CpuPeak >= 85) / (double)play.Length;
        if (cpu > 0.5) return new(Bottleneck.Cpu, "Упёрлись в процессор", $"Самый занятый поток загружен в среднем на {peak} %, видеокарта — на {load} %. Сравните с записью при меньшей дальности прорисовки.", notes);
        return new(Bottleneck.Mixed, "Нагрузка распределена ровно", $"Видеокарта в среднем {load} %, самый занятый поток процессора — {peak} %.", notes);
    }

    /// Что было занято ровно в те секунды, когда игра спотыкалась. Среднее за сессию об этом молчит.
    static Note? Hitches(Session s, Sample[] play)
    {
        const double visible = 40;
        var bad = play.Where(x => x.Worst > visible).ToArray();
        if (bad.Length == 0) return null;
        bool Mostly(Func<Sample, bool> test) => bad.Count(test) > bad.Length * 0.6;
        var cause = Mostly(x => x.CpuPeak is >= 95 and <= 100) ? "Почти всегда в этот миг был забит процессор."
            : s.VramTotal > 0 && Mostly(x => x.Vram > s.VramTotal * 0.94) ? "Почти всегда в этот миг была заполнена видеопамять."
            : s.VramTotal <= 0 || !Mostly(x => x.Vram.HasValue) ? "Мало данных о видеопамяти, чтобы судить о причине."
            : !Mostly(x => x.CpuPeak is >= 0 and <= 100) ? "Мало данных о процессоре, чтобы судить о причине."
            : !Mostly(x => x.FreeRam.HasValue) ? "Мало данных о свободной ОЗУ, чтобы судить о причине."
            : Mostly(x => x.FreeRam >= 2048 && x.CpuPeak is >= 0 and < 95 && x.Vram >= 0 && x.Vram <= s.VramTotal * 0.94)
                ? "Возможна подгрузка мира или сборка шейдеров."
            : "По одномоментным показаниям причину рывков однозначно определить нельзя.";
        return new("hitch", $"Секунд с рывком дольше {visible} мс: {bad.Length} из {play.Length}. {cause}");
    }
}

/// Сессии на диске: по одному сжатому файлу. Для списка достаточно заголовка, если в нём есть активное время.
public sealed class SessionStore(string folder)
{
    internal const string Suffix = ".json.gz";
    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, AllowDuplicateProperties = false };
    static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    internal static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.IndexOfAny(Invalid) < 0;

    public Session Save(Session s)
    {
        if (!ValidId(s.Id)) throw new ArgumentException("Недопустимое имя записи.", nameof(s));
        s = s.WithActivity();
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, s.Id + Suffix);
        var temp = Path.Combine(folder, $"{Guid.NewGuid():N}.new");
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            using (var zip = new GZipStream(file, CompressionLevel.Optimal))
            using (var writer = new StreamWriter(zip))
            {
                writer.WriteLine(JsonSerializer.Serialize(s with { Samples = [] }, Json));
                writer.WriteLine(JsonSerializer.Serialize(s.Samples, Json));
            }
            File.Move(temp, path);
            return s;
        }
        catch { File.Delete(temp); throw; }
    }

    public IReadOnlyList<Session> List() => !Directory.Exists(folder) ? [] :
        [.. Directory.EnumerateFiles(folder, "*" + Suffix).Select(f => Read(f, false, out _)).OfType<Session>().OrderByDescending(s => s.Started)];

    public Session? Load(string id) => Load(id, out _);

    public Session? Load(string id, out string revision)
    {
        revision = "";
        if (!ValidId(id)) return null;
        var session = Read(Path.Combine(folder, id + Suffix), true, out var stamp);
        if (session is not null) revision = Revision(stamp);
        return session;
    }

    static string Revision(FileStamp s) => $"{s.Volume:x}:{s.Id:x}:{s.Changed:x}:{s.Modified:x}:{s.Size:x}";

    public void Delete(string id, string revision)
    {
        if (!ValidId(id) || string.IsNullOrEmpty(revision)) throw new InvalidOperationException("Сначала откройте запись.");
        var path = Path.GetFullPath(Path.Combine(folder, id + Suffix));
        using var parents = FileTree.PinParents(path);
        if (Read(path, true, out var stamp) is null || Revision(stamp) != revision)
            throw new InvalidOperationException("Запись изменилась или недоступна. Откройте её заново.");
        var target = new Target(path, false, stamp.Size, 1, stamp.Size, stamp.Modified) { Snapshot = new() { [""] = stamp } };
        FileTree.Verify(target, default, default, exclusive: true);
        var result = new Tally();
        new Remover(default).EraseRecorded(target, result, new PathGuard.Archive(Path.GetFullPath(folder).TrimEnd('\\'), id));
        if (result.Files != 1) throw new IOException("Запись не удалена: " + result.Skipped.FirstOrDefault()?.Reason);
    }

    static Session? Read(string path, bool samples, out FileStamp stamp)
    {
        stamp = default;
        Session? fallback = null;
        try
        {
            using var h = FileTree.Open(Path.GetFullPath(path), readOnly: true);
            stamp = FileTree.Read(h, out _);
            if (stamp.Link || stamp.Size <= 0) return null;
            using var file = new FileStream(h, FileAccess.Read);
            using var reader = new StreamReader(new GZipStream(file, CompressionMode.Decompress));
            var head = JsonSerializer.Deserialize<Session>(reader.ReadLine() ?? "", Json);
            if (head is null || !ValidId(head.Id) || !string.Equals(Path.GetFileName(path), head.Id + Suffix, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(head.GameId) || string.IsNullOrWhiteSpace(head.GameName) || head.Samples is not { Count: 0 }
                // Первый импульс уже работающих датчиков может прийти до первой полной секунды.
                || head.Seconds <= 0 || head.ActiveSeconds < 0 || head.ActiveSeconds > (long)head.Seconds + 1
                || head.GpuLimit < 0 || head.VramTotal < 0 || head.RefreshHz < 0 || head.FpsCap < 0
                || head.Summary is not { Frames: > 0, Fps: > 0, Low1: >= 0, Low01: >= 0, Worst: >= 0, Stutters: >= 0 } m || m.Stutters > m.Frames
                || !double.IsFinite(m.Fps) || !double.IsFinite(m.Low1) || !double.IsFinite(m.Low01) || !double.IsFinite(m.Worst)) return null;
            if (!samples)
            {
                if (head.ActiveSeconds > 0) return head;
                // Даже при повреждённых замерах оставляем в списке проверенный заголовок без времени.
                fallback = head;
            }
            var data = JsonSerializer.Deserialize<Sample[]>(reader.ReadLine() ?? "", Json);
            if (data is not { Length: > 0 } || data.Any(x => x is null || x.T < 0 || x.Fps < 0 || !double.IsFinite(x.Fps)
                || x.Worst < 0 || !double.IsFinite(x.Worst) || x.GpuWatts < 0 || !double.IsFinite(x.GpuWatts)
                || x.CpuLoad is < 0 or > 100 || x.CpuPeak is < 0 or > 100 || x.GpuLoad is < 0 or > 100
                || x.GpuMhz < 0 || x.CpuMhz < 0 || x.FreeRam < 0 || x.Vram < 0)) return fallback;
            var session = (head with { Samples = data }).WithActivity(preserveMixed: head.Mixed);
            if (session.ActiveSeconds > (long)head.Seconds + 1) return fallback;
            return samples ? session : session with { Samples = [] };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { return fallback; }
    }
}
