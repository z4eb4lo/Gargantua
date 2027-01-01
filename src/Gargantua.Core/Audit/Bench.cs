using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text.Json;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Audit;

/// Задержки в наносекундах, полоса в ГБ/с.
public sealed record MemoryScore(double L1, double L2, double L3, double Ram, double Bandwidth);

/// Single и Multi: миллионов шагов в секунду. Mhz: средняя частота под полной нагрузкой, Dip: самая низкая за время пробы.
public sealed record CpuScore(double Single, double Multi, int Mhz, int Dip);

/// Sequential в МБ/с, Random: задержка случайного чтения 4 КБ в микросекундах.
public sealed record DiskScore(char Letter, double Sequential, double Random);

public sealed record Measurement(DateTime At, MemoryScore Memory, CpuScore Cpu, IReadOnlyList<DiskScore> Disks, bool Quasar);

public static unsafe class Bench
{
    public static Measurement Run(bool quasar, Action<string, double>? progress = null, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
#if WINDOWS
        var letters = DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true, DriveFormat: "NTFS" }).Select(d => d.Name[0]).ToArray();
#else
        var letters = Mounts.All().Select(m => m.Letter).ToArray();
#endif
        progress?.Invoke("Память", 0);
        var memory = Memory(stop);
        progress?.Invoke("Процессор", 0.3);
        var cpu = Cpu(stop);
        var disks = new List<DiskScore>();
        foreach (var letter in letters)
        {
            progress?.Invoke($"Диск {letter}:", 0.6 + 0.4 * disks.Count / letters.Length);
            disks.Add(Disk(letter, stop));
        }
        stop.ThrowIfCancellationRequested();
        progress?.Invoke("Готово", 1);
        return new(DateTime.UtcNow, memory, cpu, disks, quasar);
    }

    // Память

    static MemoryScore Memory(CancellationToken stop)
    {
        var priority = Thread.CurrentThread.Priority;
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        try { return new(Chase(16 << 10, stop), Chase(256 << 10, stop), Chase(6 << 20, stop), Chase(192 << 20, stop), Bandwidth(stop)); }
        finally { Thread.CurrentThread.Priority = priority; }
    }

    /// Прыжки по случайной цепочке: каждый следующий адрес известен только после прочтения предыдущего.
    /// Страницы идут вразнобой, но внутри страницы проходятся целиком, иначе вместо памяти мерился бы промах таблицы страниц.
    static double Chase(int bytes, CancellationToken stop)
    {
        const int page = 4096, stride = 128; // через строку: соседнюю процессор подтягивает сам
        var buffer = (byte*)NativeMemory.AlignedAlloc((nuint)bytes, page);
        try
        {
            var random = new Random(20261230);
            var pages = Enumerable.Range(0, bytes / page).ToArray();
            random.Shuffle(pages);
            var slots = Enumerable.Range(0, page / stride).ToArray();
            nint* last = null, first = null;
            foreach (var p in pages)
            {
                stop.ThrowIfCancellationRequested();
                random.Shuffle(slots);
                foreach (var s in slots)
                {
                    var here = (nint*)(buffer + (long)p * page + s * stride);
                    if (last == null) first = here; else *last = (nint)here;
                    last = here;
                }
            }
            *last = (nint)first;

            var best = double.MaxValue;
            var at = Jump((nint)first, bytes / stride);
            for (var i = 0; i < 5; i++)
            {
                stop.ThrowIfCancellationRequested();
                const int steps = 2_000_000;
                var from = Stopwatch.GetTimestamp();
                at = Jump(at, steps);
                best = Math.Min(best, Stopwatch.GetElapsedTime(from).TotalNanoseconds / steps);
            }
            return at == 0 ? 0 : best;
        }
        finally { NativeMemory.AlignedFree(buffer); }
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    static nint Jump(nint at, int steps)
    {
        for (; steps >= 8; steps -= 8)
            at = *(nint*)*(nint*)*(nint*)*(nint*)*(nint*)*(nint*)*(nint*)*(nint*)at;
        return at;
    }

    /// Чтение всеми ядрами сразу.
    static double Bandwidth(CancellationToken stop)
    {
        var threads = Math.Max(1, Environment.ProcessorCount / 2);
        const int each = 64 << 20, rounds = 6;
        var best = 0.0;
        using var gate = new Barrier(threads + 1);
        long sink = 0;
        var workers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
        {
            var buffer = (byte*)NativeMemory.AlignedAlloc(each, 64);
            NativeMemory.Fill(buffer, each, 1);
            for (var r = 0; r < rounds; r++)
            {
                gate.SignalAndWait();
                Interlocked.Add(ref sink, Sweep(buffer, each));
                Interlocked.Add(ref sink, Sweep(buffer, each));
                gate.SignalAndWait();
            }
            NativeMemory.AlignedFree(buffer);
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }).ToArray();
        foreach (var w in workers) w.Start();
        for (var r = 0; r < rounds; r++)
        {
            gate.SignalAndWait();
            var from = Stopwatch.GetTimestamp();
            gate.SignalAndWait();
            best = Math.Max(best, 2.0 * each * threads / Stopwatch.GetElapsedTime(from).TotalSeconds / 1e9);
        }
        foreach (var w in workers) w.Join();
        stop.ThrowIfCancellationRequested();
        return best;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    static long Sweep(byte* p, int bytes)
    {
        Vector256<long> a = default, b = default, c = default, d = default;
        for (var i = 0; i < bytes; i += 128)
        {
            a ^= Vector256.Load((long*)(p + i));
            b ^= Vector256.Load((long*)(p + i + 32));
            c ^= Vector256.Load((long*)(p + i + 64));
            d ^= Vector256.Load((long*)(p + i + 96));
        }
        return Vector256.Sum(a ^ b ^ c ^ d);
    }

    // Процессор

    static CpuScore Cpu(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var single = 0.0;
        var solo = new Thread(() => single = Work(TimeSpan.FromSeconds(2), stop)) { Priority = ThreadPriority.Highest };
        solo.Start();
        solo.Join();
        stop.ThrowIfCancellationRequested();

        using var meter = new CpuMeter();
        var total = 0.0;
        var gate = new Lock();
        var span = TimeSpan.FromSeconds(10);
        var crew = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() => { var w = Work(span, stop); lock (gate) total += w; }) { IsBackground = true }).ToArray();
        var clocks = new List<int>();
        var started = 0;
        try
        {
            foreach (var t in crew) { t.Start(); started++; }
            if (!stop.WaitHandle.WaitOne(1000)) // разгон до рабочей частоты
            {
                meter.Read();
                while (crew[0].IsAlive && clocks.Count < 8 && !stop.WaitHandle.WaitOne(1000))
                    clocks.Add(meter.Read().Mhz);
            }
        }
        finally { for (var i = 0; i < started; i++) crew[i].Join(); }
        stop.ThrowIfCancellationRequested();
        if (clocks.Count == 0) throw new InvalidOperationException("Не удалось измерить частоту процессора");
        return new(single, total, (int)clocks.Average(), clocks.Min());
    }

    /// Смесь целых и дробных вычислений с непредсказуемыми ветвлениями, как в игровой логике. Умещается в кэш, память не участвует.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    static double Work(TimeSpan time, CancellationToken stop)
    {
        var table = stackalloc double[512];
        for (var i = 0; i < 512; i++) table[i] = Math.Sin(i);
        ulong x = 0x9E3779B97F4A7C15;
        double y = 1;
        long steps = 0;
        var from = Stopwatch.GetTimestamp();
        // Исключение отмены бросит вызывающий поток, когда все исполнители уже остановлены.
        while (!stop.IsCancellationRequested && Stopwatch.GetElapsedTime(from) < time)
        {
            for (var i = 0; i < 100_000; i++)
            {
                x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                y = (x & 3) == 0 ? Math.Sqrt(y * y + 2 + table[x >> 55]) : y * 0.999 + table[(x >> 20) & 511];
            }
            steps += 100_000;
        }
        return double.IsNaN(y) ? 0 : steps / Stopwatch.GetElapsedTime(from).TotalSeconds / 1e6;
    }

    // Диски

    /// Читает том напрямую мимо кэша Windows. Ничего не записывает.
    static DiskScore Disk(char letter, CancellationToken stop)
    {
        const int small = 4096;
#if WINDOWS
        var path = $@"\\.\{letter}:";
        var size = new DriveInfo($"{letter}:").TotalSize;
#else
        var mount = Mounts.All().First(m => m.Letter == letter);
        var path = mount.Device;
        var size = Stat.Of(path) is { } stat ? (long)stat.Size : new DriveInfo(mount.Root).TotalSize;
#endif
        using var volume = Kernel32.Open(path, Kernel32.GenericRead, Kernel32.NoBuffering);
        var buffer = (byte*)NativeMemory.AlignedAlloc(small, small);
        try
        {
            // Три места диска, потому что край жёсткого диска вдвое быстрее середины. Лучшее из трёх: чужая работа с диском только занижает.
            var fastest = 0.0;
            foreach (var place in (double[])[0.05, 0.4, 0.7])
            {
                fastest = Math.Max(fastest, Stream(path, (long)(size * place), stop));
                stop.ThrowIfCancellationRequested();
            }

            var random = new Random(7);
            var times = new List<double>();
            var until = Stopwatch.GetTimestamp() + (long)(1.5 * Stopwatch.Frequency);
            while (Stopwatch.GetTimestamp() < until)
            {
                stop.ThrowIfCancellationRequested();
                var from = Stopwatch.GetTimestamp();
                if (Kernel32.ReadAt(volume, buffer, small, random.NextInt64(size / small) * small) != small)
                    throw new IOException($"Диск {letter}: получен неполный блок");
                times.Add(Stopwatch.GetElapsedTime(from).TotalMicroseconds);
            }
            times.Sort();
            return new(letter, fastest, times[times.Count / 2]);
        }
        finally { NativeMemory.AlignedFree(buffer); }
    }

    /// Чтение подряд в четыре руки: одной очередью быстрый NVMe не нагрузить.
    static double Stream(string path, long start, CancellationToken stop)
    {
        const int block = 1 << 20, hands = 4;
        start = start / block * block;
        long next = 0, bytes = 0;
        var from = Stopwatch.GetTimestamp();
        // Ошибка одного чтения должна дойти до окна, иначе исключение в потоке завершит весь агент.
        Parallel.For(0, hands, new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = hands }, _ =>
        {
            using var volume = Kernel32.Open(path, Kernel32.GenericRead, Kernel32.NoBuffering);
            var buffer = (byte*)NativeMemory.AlignedAlloc(block, 4096);
            try
            {
                while (!stop.IsCancellationRequested && Stopwatch.GetElapsedTime(from).TotalSeconds < 0.8)
                {
                    var read = Kernel32.ReadAt(volume, buffer, block, start + (Interlocked.Increment(ref next) - 1) * block);
                    if (read == 0) break;
                    Interlocked.Add(ref bytes, read);
                }
            }
            finally { NativeMemory.AlignedFree(buffer); }
        });
        stop.ThrowIfCancellationRequested();
        if (bytes == 0) throw new IOException($"Диск {path}: нет данных для замера");
        return bytes / Stopwatch.GetElapsedTime(from).TotalSeconds / 1e6;
    }
}

/// История замеров: последние двадцать.
public sealed class BenchStore(string path)
{
    const int Keep = 20;
    static readonly JsonSerializerOptions Json = new() { AllowDuplicateProperties = false };

    public IReadOnlyList<Measurement> List() => Read() ?? [];

    static bool Positive(double x) => x > 0 && double.IsFinite(x);

    // Эти числа идут в JSON для окна, делители и логарифмические шкалы. Буква — ключ строки графика.
    static bool Valid(Measurement? m) =>
        m is { Cpu: { Mhz: > 0, Dip: > 0 } cpu, Memory: { } ram, Disks: { } disks } && m.At != default
        && Positive(cpu.Single) && Positive(cpu.Multi)
        && Positive(ram.L1) && Positive(ram.L2) && Positive(ram.L3) && Positive(ram.Ram) && Positive(ram.Bandwidth)
        && disks.All(d => d is { Letter: >= 'A' and <= 'Z' } && Positive(d.Sequential) && Positive(d.Random))
        && disks.DistinctBy(d => d.Letter).Count() == disks.Count;

    List<Measurement>? Read()
    {
        try
        {
            var history = JsonSerializer.Deserialize<List<Measurement>>(File.ReadAllBytes(path), Json);
            if (history is null || history.Any(m => !Valid(m)))
                throw new JsonException("В истории есть неполный замер");
            return history;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return File.Exists(path + ".new") ? null : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { Log.Write($"История замеров не читается: {e.Message}"); return null; }
    }

    public static void Validate(Measurement m)
    {
        if (!Valid(m)) throw new InvalidOperationException("Не удалось получить достоверные результаты. История замеров не изменена.");
    }

    public void Add(Measurement m)
    {
        Validate(m);
        var history = Read() ?? throw new InvalidOperationException("Не удалось прочитать историю замеров. Проверьте bench.json и bench.json.new. Файлы оставлены без изменений.");
        StateFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(history.Prepend(m).Take(Keep)));
    }
}
