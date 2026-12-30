using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Gargantua.Core.Platform;

public readonly record struct CpuReading(int? Load, int? Peak, int Mhz, int[] Threads);

/// Счётчики производительности Windows (PDH) по английским именам: русская система их понимает.
public sealed unsafe partial class Counter : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct Value { public uint Status; public double Number; }
    [StructLayout(LayoutKind.Sequential)] struct Item { public char* Name; public Value Value; }

    [LibraryImport("pdh", EntryPoint = "PdhOpenQueryW")] private static partial uint PdhOpenQuery(nint source, nint user, out nint query);
    [LibraryImport("pdh", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint PdhAddEnglishCounter(nint query, string path, nint user, out nint counter);
    [LibraryImport("pdh")] private static partial uint PdhCollectQueryData(nint query);
    [LibraryImport("pdh")] private static partial uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out Value value);
    [LibraryImport("pdh", EntryPoint = "PdhGetFormattedCounterArrayW")] private static partial uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, byte* items);
    [LibraryImport("pdh")] private static partial uint PdhCloseQuery(nint query);

    const uint AsDouble = 0x200, NoCap = 0x8000;
    readonly nint _query, _counter;

    public Counter(string path)
    {
        if (PdhOpenQuery(0, 0, out _query) != 0) return;
        PdhAddEnglishCounter(_query, path, 0, out _counter);
        PdhCollectQueryData(_query);
    }

    /// Среднее с прошлого вызова.
    public double Next()
    {
        if (_counter == 0 || PdhCollectQueryData(_query) != 0) return 0;
        return PdhGetFormattedCounterValue(_counter, AsDouble | NoCap, 0, out var v) == 0 &&
            v.Status <= 1 && double.IsFinite(v.Number) ? v.Number : 0;
    }

    /// То же по каждому экземпляру («\GPU Engine(*)\…»).
    public Dictionary<string, double> NextAll()
    {
        var result = new Dictionary<string, double>();
        if (_counter == 0 || PdhCollectQueryData(_query) != 0) return result;
        uint size = 0;
        PdhGetFormattedCounterArray(_counter, AsDouble, ref size, out _, null);
        if (size == 0) return result;
        var buffer = (byte*)NativeMemory.Alloc(size);
        try
        {
            if (PdhGetFormattedCounterArray(_counter, AsDouble, ref size, out var count, buffer) != 0) return result;
            for (var i = 0; i < count; i++)
            {
                var item = ((Item*)buffer)[i];
                if (item.Value.Status <= 1) result[new string(item.Name)] = item.Value.Number;
            }
            return result;
        }
        finally { NativeMemory.Free(buffer); }
    }

    public void Dispose() { if (_query != 0) PdhCloseQuery(_query); }
}

/// Загрузка каждого потока и настоящая частота с учётом Turbo Boost.
public sealed unsafe partial class CpuMeter : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct Times { public long Idle, Kernel, User, Dpc, Interrupt; public uint Interrupts; }

    [LibraryImport("ntdll")]
    private static partial int NtQuerySystemInformation(int kind, void* buffer, int size, out int needed);

    [LibraryImport("kernel32")]
    private static partial uint GetActiveProcessorCount(ushort group);

    // У процесса может быть меньше доступных потоков, чем у машины, чьи счётчики читаем.
    internal static int LogicalProcessors { get; } = GetActiveProcessorCount(ushort.MaxValue) is > 0 and var n ? (int)n : Environment.ProcessorCount;

    readonly Counter _performance = new(@"\Processor Information(_Total)\% Processor Performance");
    (long Idle, long Total)[] _before = Look();

    public static int BaseMhz { get; } = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", 0) as int? ?? 0;

    static (long Idle, long Total)[] Look()
    {
        var times = stackalloc Times[LogicalProcessors];
        const int perProcessor = 8;
        var size = sizeof(Times) * LogicalProcessors;
        if (NtQuerySystemInformation(perProcessor, times, size, out var read) < 0 || read != size) return [];
        var r = new (long, long)[LogicalProcessors];
        for (var i = 0; i < r.Length; i++) r[i] = (times[i].Idle, times[i].Kernel + times[i].User); // Kernel уже включает простой
        return r;
    }

    /// Среднее с прошлого вызова.
    public CpuReading Read()
    {
        var before = _before;
        var now = _before = Look();
        var mhz = (int)Math.Round(_performance.Next() / 100 * BaseMhz);
        if (now.Length == 0 || now.Length != before.Length) return new(null, null, mhz, []);
        var load = new int[now.Length];
        for (var i = 0; i < load.Length; i++)
        {
            var total = now[i].Total - before[i].Total;
            var idle = now[i].Idle - before[i].Idle;
            if (total <= 0 || idle < 0) return new(null, null, mhz, []);
            load[i] = Math.Clamp((int)Math.Round(100.0 * (total - idle) / total), 0, 100);
        }
        return new((int)Math.Round(load.Average()), load.Max(), mhz, load);
    }

    public void Dispose() => _performance.Dispose();
}
