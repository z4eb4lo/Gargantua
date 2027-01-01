using System.Runtime.InteropServices;
using System.Text;

namespace Gargantua.Core.Platform;

[Flags]
public enum GpuBrake : ulong
{
    None = 0, Idle = 0x1, AppClocks = 0x2, PowerCap = 0x4, HwSlowdown = 0x8, SyncBoost = 0x10, SwThermal = 0x20,
    HwThermal = 0x40, HwPowerBrake = 0x80, DisplayClocks = 0x100,
}

public readonly record struct GpuPowerRange(int MinWatts, int MaxWatts, int DefaultWatts, int CurrentWatts)
{
    internal bool Contains(int watts) => MinWatts > 0 && watts >= MinWatts && watts <= MaxWatts;
    internal bool Valid => Contains(CurrentWatts) && Contains(DefaultWatts);
}
public readonly record struct GpuOffset(int Mhz, int Min, int Max);

public interface IGpuControls
{
    GpuPowerRange Power();
    void SetPower(int watts);
    GpuOffset Offset(bool memory);
    void SetOffset(bool memory, int mhz);
}

public sealed record GpuReading(int Temperature, double Watts, int CoreMhz, int MemoryMhz, int? Load, int? MemoryLoad, long VramUsed, long VramTotal, int? PState, int? Fan, GpuBrake Brakes);

public sealed record GpuCard(string Name, string Driver, string Bios, int PcieGen, int PcieWidth, int PcieMaxGen, int PcieMaxWidth, long Bar1, long Vram, int MaxCoreMhz, int MaxMemoryMhz);

public sealed class NvmlException(string call, int code, string text) : Exception($"{call}: {text} (код {code})")
{
    public int Code => code;
}

/// Видеокарта через штатную библиотеку NVIDIA. Одна карта, один объект на всё приложение.
public sealed unsafe partial class Nvml : IGpuControls, IDisposable
{
#if WINDOWS
    const string Dll = "nvml";
#else
    // Та же библиотека NVIDIA, только soname Linux.
    const string Dll = "libnvidia-ml.so.1";
#endif
    readonly nint _gpu;

    [StructLayout(LayoutKind.Sequential)] struct Rates { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] struct ClockOffset { public uint Version; public int Type, PState, Mhz, Min, Max; }

    [LibraryImport(Dll)] private static partial int nvmlInit_v2();
    [LibraryImport(Dll)] private static partial int nvmlShutdown();
    [LibraryImport(Dll)] private static partial nint nvmlErrorString(int code);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetHandleByIndex_v2(uint index, out nint gpu);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetName(nint gpu, byte* text, uint size);
    [LibraryImport(Dll)] private static partial int nvmlSystemGetDriverVersion(byte* text, uint size);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetVbiosVersion(nint gpu, byte* text, uint size);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetTemperature(nint gpu, int sensor, out uint value);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetPowerUsage(nint gpu, out uint milliwatts);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetPowerManagementLimit(nint gpu, out uint milliwatts);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetPowerManagementDefaultLimit(nint gpu, out uint milliwatts);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetPowerManagementLimitConstraints(nint gpu, out uint min, out uint max);
    [LibraryImport(Dll)] private static partial int nvmlDeviceSetPowerManagementLimit(nint gpu, uint milliwatts);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetClockInfo(nint gpu, int type, out uint mhz);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetMaxClockInfo(nint gpu, int type, out uint mhz);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetUtilizationRates(nint gpu, out Rates rates);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetMemoryInfo(nint gpu, out Memory memory);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetBAR1MemoryInfo(nint gpu, out Memory memory);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetPerformanceState(nint gpu, out int state);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetFanSpeed(nint gpu, out uint percent);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetCurrentClocksThrottleReasons(nint gpu, out ulong reasons);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetCurrPcieLinkGeneration(nint gpu, out uint value);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetCurrPcieLinkWidth(nint gpu, out uint value);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetMaxPcieLinkGeneration(nint gpu, out uint value);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetMaxPcieLinkWidth(nint gpu, out uint value);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetClockOffsets(nint gpu, ref ClockOffset offset);
    [LibraryImport(Dll)] private static partial int nvmlDeviceSetClockOffsets(nint gpu, ref ClockOffset offset);

    Nvml(nint gpu) => _gpu = gpu;

    /// null, если карты NVIDIA или её драйвера нет.
    public static Nvml? Open()
    {
        try
        {
            if (nvmlInit_v2() != 0) return null;
            try
            {
                if (nvmlDeviceGetHandleByIndex_v2(0, out var gpu) == 0) return new(gpu);
            }
            catch (EntryPointNotFoundException) { }
            nvmlShutdown();
            return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    public void Dispose() => nvmlShutdown();

    public GpuCard Card()
    {
        if (nvmlDeviceGetCurrPcieLinkGeneration(_gpu, out var gen) != 0) gen = 0;
        if (nvmlDeviceGetCurrPcieLinkWidth(_gpu, out var width) != 0) width = 0;
        if (nvmlDeviceGetMaxPcieLinkGeneration(_gpu, out var maxGen) != 0) maxGen = 0;
        if (nvmlDeviceGetMaxPcieLinkWidth(_gpu, out var maxWidth) != 0) maxWidth = 0;
        if (nvmlDeviceGetBAR1MemoryInfo(_gpu, out var bar) != 0) bar = default;
        if (nvmlDeviceGetMemoryInfo(_gpu, out var memory) != 0) memory = default;
        if (nvmlDeviceGetMaxClockInfo(_gpu, 0, out var core) != 0) core = 0;
        if (nvmlDeviceGetMaxClockInfo(_gpu, 2, out var mem) != 0) mem = 0;
        return new(Text((b, n) => nvmlDeviceGetName(_gpu, b, n)), Text(static (b, n) => nvmlSystemGetDriverVersion(b, n)), Text((b, n) => nvmlDeviceGetVbiosVersion(_gpu, b, n)),
            (int)gen, (int)width, (int)maxGen, (int)maxWidth, (long)bar.Total, (long)memory.Total, (int)core, (int)mem);
    }

    /// При ошибке драйвер может оставить в буфере прежнее число. Там, где ноль допустим, пропуск обозначаем null.
    public GpuReading Read()
    {
        if (nvmlDeviceGetTemperature(_gpu, 0, out var temperature) != 0) temperature = 0;
        if (nvmlDeviceGetPowerUsage(_gpu, out var power) != 0) power = 0;
        if (nvmlDeviceGetClockInfo(_gpu, 0, out var core) != 0) core = 0;
        if (nvmlDeviceGetClockInfo(_gpu, 2, out var memory) != 0) memory = 0;
        var measured = nvmlDeviceGetUtilizationRates(_gpu, out var rates) == 0;
        if (nvmlDeviceGetMemoryInfo(_gpu, out var vram) != 0 || vram.Used > vram.Total) vram = default;
        int? state = nvmlDeviceGetPerformanceState(_gpu, out var p) == 0 && p is >= 0 and <= 15 ? p : null;
        int? fan = nvmlDeviceGetFanSpeed(_gpu, out var speed) == 0 && speed <= int.MaxValue ? (int)speed : null;
        if (nvmlDeviceGetCurrentClocksThrottleReasons(_gpu, out var brakes) != 0) brakes = 0;
        return new((int)temperature, power / 1000.0, (int)core, (int)memory,
            measured && rates.Gpu <= 100 ? (int)rates.Gpu : null, measured && rates.Memory <= 100 ? (int)rates.Memory : null,
            (long)vram.Used, (long)vram.Total, state, fan, (GpuBrake)brakes);
    }

    public GpuPowerRange Power()
    {
        Check(nvmlDeviceGetPowerManagementLimitConstraints(_gpu, out var min, out var max));
        Check(nvmlDeviceGetPowerManagementDefaultLimit(_gpu, out var normal));
        Check(nvmlDeviceGetPowerManagementLimit(_gpu, out var now));
        return new((int)min / 1000, (int)max / 1000, (int)normal / 1000, (int)now / 1000);
    }

    public void SetPower(int watts) => Check(nvmlDeviceSetPowerManagementLimit(_gpu, (uint)watts * 1000));

    /// Смещение частоты в максимальном состоянии P0: ядро либо память.
    public GpuOffset Offset(bool memory)
    {
        var o = Blank(memory);
        Check(nvmlDeviceGetClockOffsets(_gpu, ref o));
        return new(o.Mhz, o.Min, o.Max);
    }

    public void SetOffset(bool memory, int mhz)
    {
        var o = Blank(memory);
        o.Mhz = mhz;
        Check(nvmlDeviceSetClockOffsets(_gpu, ref o));
    }

    static ClockOffset Blank(bool memory) => new() { Version = (uint)sizeof(ClockOffset) | 1u << 24, Type = memory ? 2 : 0, PState = 0 };

    delegate int Reader(byte* buffer, uint size);

    static string Text(Reader read)
    {
        var buffer = stackalloc byte[96];
        return read(buffer, 96) == 0 ? Encoding.ASCII.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(buffer)) : "";
    }

    static void Check(int code, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(code))] string call = "")
    {
        if (code != 0) throw new NvmlException(call.Split('(')[0], code, Marshal.PtrToStringAnsi(nvmlErrorString(code)) ?? "");
    }
}
