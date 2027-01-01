using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Audit;

/// Micros: сколько всего времени драйвер занимал процессор вне очереди. Worst: самый долгий захват.
public sealed record DriverLoad(string Name, int Calls, double Micros, double Worst);

public sealed record LatencyReport(double Seconds, int Calls, double Worst, IReadOnlyList<DriverLoad> Drivers);

/// Какому драйверу принадлежит адрес в ядре.
public sealed unsafe partial class DriverMap(IEnumerable<(string Name, ulong Base, ulong Size)> drivers)
{
    [LibraryImport("ntdll")]
    private static partial int NtQuerySystemInformation(int kind, void* buffer, uint size, out uint needed);

    readonly (string Name, ulong Base, ulong Size)[] _drivers = [.. drivers.OrderBy(d => d.Base)];

    public string Owner(ulong address)
    {
        int low = 0, high = _drivers.Length - 1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            var d = _drivers[mid];
            if (address < d.Base) high = mid - 1;
            else if (address >= d.Base + d.Size) low = mid + 1;
            else return d.Name;
        }
        return "?";
    }

    public static DriverMap Current()
    {
        const int modules = 11, itemSize = 296;
        NtQuerySystemInformation(modules, null, 0, out var size);
        var buffer = (byte*)NativeMemory.Alloc(size += 64 * itemSize);
        try
        {
            if (NtQuerySystemInformation(modules, buffer, size, out _) < 0) return new([]);
            var list = new List<(string, ulong, ulong)>();
            for (var i = 0; i < *(int*)buffer; i++)
            {
                var m = buffer + 8 + i * itemSize;
                var path = Encoding.ASCII.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(m + 40));
                list.Add((path[(path.LastIndexOf('\\') + 1)..], *(ulong*)(m + 16), *(uint*)(m + 24)));
            }
            return new(list);
        }
        finally { NativeMemory.Free(buffer); }
    }
}

/// Счёт по драйверам. Отдельно от сбора событий, чтобы проверять арифметику без ядра.
public sealed class LatencyTally(DriverMap map)
{
    sealed class Entry { public int Calls; public double Micros, Worst; }

    readonly Dictionary<ulong, Entry> _routines = [];
    readonly Lock _gate = new();

    public void Add(ulong routine, double micros, bool isr)
    {
        lock (_gate)
        {
            if (!_routines.TryGetValue(routine, out var e)) _routines[routine] = e = new();
            e.Calls++;
            e.Micros += micros;
            e.Worst = Math.Max(e.Worst, micros);
        }
    }

    public LatencyReport Summary(double seconds)
    {
        lock (_gate)
        {
            var drivers = _routines.GroupBy(r => map.Owner(r.Key), r => r.Value)
                .Select(g => new DriverLoad(g.Key, g.Sum(e => e.Calls), g.Sum(e => e.Micros), g.Max(e => e.Worst)))
                .OrderByDescending(d => d.Worst).ToArray();
            return new(seconds, drivers.Sum(d => d.Calls), drivers.Length == 0 ? 0 : drivers[0].Worst, drivers);
        }
    }
}

/// Рентген задержек: какие драйверы отбирают процессор у игры через прерывания (ISR) и отложенные вызовы (DPC).
/// Именно они дают рывки, которых не видно в диспетчере задач.
public static unsafe class LatencyXray
{
    static readonly Guid PerfInfo = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");

    public static LatencyReport Run(int seconds, Action<LatencyReport>? progress = null, CancellationToken stop = default)
    {
#if WINDOWS
        const uint dpc = 0x20, interrupt = 0x40;
        const byte threadedDpc = 66, isr = 67, ordinaryDpc = 68, timerDpc = 69;
        var tally = new LatencyTally(DriverMap.Current());
        var clock = Stopwatch.StartNew();
        using (new EtwSession("Gargantua-Latency", e =>
               {
                   if (e->Opcode is not (threadedDpc or isr or ordinaryDpc or timerDpc) || e->DataLength < 16 || e->Provider != PerfInfo) return;
                   var micros = (e->TimeStamp - *(long*)e->Data) * 1e6 / Stopwatch.Frequency;
                   if (micros is >= 0 and < 1e6) tally.Add(*(ulong*)(e->Data + 8), micros, e->Opcode == isr);
               }, dpc | interrupt))
            for (var i = 0; i < seconds; i++)
            {
                if (stop.WaitHandle.WaitOne(1000)) stop.ThrowIfCancellationRequested();
                progress?.Invoke(tally.Summary(clock.Elapsed.TotalSeconds));
            }
        return tally.Summary(clock.Elapsed.TotalSeconds);
#else
        // ETW есть только под Windows. На Linux — дельты /proc/interrupts и /proc/softirqs:
        // сколько каждое прерывание получило за время замера. Профиля задержки DPC/ISR у драйверов здесь нет.
        var before = InterruptCounts();
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < seconds; i++)
        {
            if (stop.WaitHandle.WaitOne(1000)) stop.ThrowIfCancellationRequested();
            progress?.Invoke(Summary(before, clock.Elapsed.TotalSeconds));
        }
        return Summary(before, clock.Elapsed.TotalSeconds);

        static LatencyReport Summary(Dictionary<string, long> before, double seconds)
        {
            var after = InterruptCounts();
            var drivers = after.Where(kv => kv.Value > before.GetValueOrDefault(kv.Key))
                .Select(kv => new DriverLoad(kv.Key, (int)(kv.Value - before.GetValueOrDefault(kv.Key)), 0, 0))
                .OrderByDescending(d => d.Calls).ToArray();
            return new(seconds, drivers.Sum(d => d.Calls), 0, drivers);
        }
#endif
    }

#if !WINDOWS
    // Счётчики строк /proc/interrupts и /proc/softirqs: номер линии — имя, числа по ЦП — сумма.
    static Dictionary<string, long> InterruptCounts()
    {
        var counts = new Dictionary<string, long>();
        foreach (var (file, prefix) in new[] { ("/proc/interrupts", ""), ("/proc/softirqs", "softirq ") })
            try
            {
                foreach (var line in File.ReadLines(file))
                {
                    var parts = line.Split(':', 2);
                    if (parts.Length != 2) continue;
                    var label = parts[0].Trim();
                    if (label.Length == 0 || label.Equals("CPU0", StringComparison.OrdinalIgnoreCase)) continue;
                    var numbers = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var name = numbers.LastOrDefault(n => !char.IsDigit(n[0])) ?? label;
                    var key = prefix + name;
                    counts[key] = counts.GetValueOrDefault(key) + numbers.Where(n => ulong.TryParse(n, out _)).Sum(long.Parse);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return counts;
    }
#endif
}
