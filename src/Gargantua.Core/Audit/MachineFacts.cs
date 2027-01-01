using System.Runtime.InteropServices;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Microsoft.Win32;

namespace Gargantua.Core.Audit;

public readonly record struct VolumeSpace(char Letter, long Total, long Free);

/// Всё, что известно о железе и о настройках, которые на него влияют.
public sealed record MachineFacts
{
    public string CpuName { get; init; } = "";
    public int Cores { get; init; }
    public int Threads { get; init; }
    public FirmwareInfo Firmware { get; init; } = new("", default, "", "", []);

    public GpuCard? Gpu { get; init; }
    public GpuPowerRange? GpuPower { get; init; }
    public double GpuWatts { get; init; }
    public int GpuLoad { get; init; }
    /// Общий режим питания драйвера с признаком заводского значения. null, если прочитать не удалось.
    public NvSetting? GlobalPowerMode { get; init; }
    public bool? HardwareScheduling { get; init; }
    public bool HardwareSchedulingWanted { get; init; }
    public bool? GpuMessageInterrupts { get; init; }

    /// Действует сейчас и записано в настройках: между ними перезагрузка.
    public bool MemoryIntegrity { get; init; }
    public bool MemoryIntegrityWanted { get; init; }
    public bool HasVanguard { get; init; }

    public ScreenMode Screen { get; init; }
    public int BestHz { get; init; }
    public IReadOnlyList<DiskInfo> Disks { get; init; } = [];
    public IReadOnlyList<PciLink> NvmeLinks { get; init; } = [];
    public IReadOnlyList<VolumeSpace> Volumes { get; init; } = [];
    public char? GameDrive { get; init; }
    public bool Trim { get; init; }
    public bool GameMode { get; init; }
    public bool BackgroundCapture { get; init; }
    public long SandboxBytes { get; init; }
}

public static unsafe partial class MachineReader
{
#if WINDOWS
    [StructLayout(LayoutKind.Sequential)] struct AdapterQuery { public uint Adapter, Kind; public void* Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential)] struct AdapterByName { public fixed char Name[32]; public uint Adapter; public long Luid; public uint Source; }

    [LibraryImport("gdi32")] private static partial int D3DKMTOpenAdapterFromGdiDisplayName(AdapterByName* x);
    [LibraryImport("gdi32")] private static partial int D3DKMTQueryAdapterInfo(AdapterQuery* x);
    [LibraryImport("gdi32")] private static partial int D3DKMTCloseAdapter(uint* adapter);
    [LibraryImport("ntdll")] private static partial int NtQuerySystemInformation(int kind, void* buffer, int size, out int needed);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetLogicalProcessorInformationEx(int relation, byte* buffer, ref uint size);
#endif

    const string Lm = @"HKEY_LOCAL_MACHINE\", Cu = @"HKEY_CURRENT_USER\";
    public const string IntegrityKey = Lm + @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity",
        GraphicsKey = Lm + @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", FileSystemKey = Lm + @"SYSTEM\CurrentControlSet\Control\FileSystem",
        GameBarKey = Cu + @"Software\Microsoft\GameBar", CaptureKey = Cu + @"Software\Microsoft\Windows\CurrentVersion\GameDVR";

    static int Number(string key, string name, int otherwise)
    {
#if WINDOWS
        return Registry.GetValue(key, name, null) as int? ?? otherwise;
#else
        return otherwise;
#endif
    }

    /// При всплеске нагрузки берём отдельный замер перед открытием окна, если он есть.
    public static (double Watts, int Load) Quiet(IReadOnlyList<GpuReading> now, GpuReading? before)
    {
        var readings = now.Where(r => r.Watts > 0 && double.IsFinite(r.Watts) && r.Load is >= 0 and <= 100).ToArray();
        if (readings.Length == 0) return default;
        // На RTX 5050 мощность усреднена за секунду. Всплеск влияет и на соседние отсчёты.
        if (now.Any(r => r.Load is not (>= 0 and < Resting)))
        {
            if (before is { Load: >= 0 and < Resting, Watts: > 0 } && double.IsFinite(before.Watts))
                return (before.Watts, before.Load.Value);
            readings = readings.Where(r => r.Load >= Resting).ToArray();
            if (readings.Length == 0) return default;
        }
        return (readings.Average(r => r.Watts), (int)Math.Round(readings.Average(r => r.Load!.Value)));
    }

    /// Загрузка, ниже которой карта считается отдыхающей, в процентах.
    public const int Resting = 5;

    public static MachineFacts Read(Nvml? gpu, IReadOnlyList<Game> games, GpuReading? quiet = null)
    {
        var genshin = games.FirstOrDefault(g => g.Id == "genshin");
        var screen = Display.Current();
        // Короткое среднее: одиночный замер может попасть на всплеск.
        var (watts, load) = Quiet(gpu is null ? [] : [.. Enumerable.Range(0, 5).Select(_ => { Thread.Sleep(120); return gpu.Read(); })], quiet);
#if WINDOWS
        return new()
        {
            CpuName = (Registry.GetValue(Lm + @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string ?? "").Trim(),
            Cores = CoreCount(), Threads = CpuMeter.LogicalProcessors, Firmware = Firmware.Read(),
            Gpu = gpu?.Card(), GpuPower = PowerLimits(gpu),
            GpuWatts = watts, GpuLoad = load,
            GlobalPowerMode = gpu is null ? null : GlobalPowerMode(NvProfiles.Open), HardwareScheduling = HardwareScheduling(), HardwareSchedulingWanted = Number(GraphicsKey, "HwSchMode", 0) == 2, GpuMessageInterrupts = MessageInterrupts(),
            MemoryIntegrity = IntegrityRuns(), MemoryIntegrityWanted = Number(IntegrityKey, "Enabled", 0) == 1,
            HasVanguard = Registry.GetValue(Lm + @"SYSTEM\CurrentControlSet\Services\vgc", "ImagePath", null) is not null,
            Screen = screen, BestHz = Display.BestHz(screen), Disks = Disks.All(), NvmeLinks = Pci.Links("stornvme"),
            Volumes = [.. DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true }).Select(d => new VolumeSpace(d.Name[0], d.TotalSize, d.TotalFreeSpace))],
            GameDrive = genshin?.Folder[0], Trim = Number(FileSystemKey, "DisableDeleteNotification", 0) == 0, GameMode = Number(GameBarKey, "AutoGameModeEnabled", 1) != 0,
            BackgroundCapture = Number(CaptureKey, "HistoricalCaptureEnabled", 0) == 1,
            SandboxBytes = ProcessList.Snapshot().Where(p => p.Name.StartsWith("vmmemCmZygote", StringComparison.OrdinalIgnoreCase)).Sum(p => p.PrivateBytes),
        };
#else
        // На Linux нет ни HAGS, ни HVCI, ни Game Bar, ни Vanguard: эти настройки просто отсутствуют.
        return new()
        {
            CpuName = LinuxCpuName(),
            Cores = LinuxCoreCount(), Threads = CpuMeter.LogicalProcessors, Firmware = Firmware.Read(),
            Gpu = gpu?.Card(), GpuPower = PowerLimits(gpu),
            GpuWatts = watts, GpuLoad = load,
            GlobalPowerMode = gpu is null ? null : GlobalPowerMode(NvProfiles.Open),
            Screen = screen, BestHz = Display.BestHz(screen), Disks = Disks.All(), NvmeLinks = Pci.Links(""),
            Volumes = [.. DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true, Name.Length: > 0 }).Select(d => new VolumeSpace(d.Name[0], d.TotalSize, d.TotalFreeSpace))],
            GameDrive = genshin?.Folder.TrimStart('/')[0],
        };
#endif
    }

#if !WINDOWS
    static string LinuxCpuName()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/cpuinfo"))
                if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase) && line.Split(':', 2) is [_, var model])
                    return model.Trim();
        }
        catch (IOException) { }
        return "";
    }

    // Физические ядра: уникальные пары (physical id, core id); на одной ячейке — просто число CPU.
    static int LinuxCoreCount()
    {
        try
        {
            var cores = new HashSet<(string, string)>();
            foreach (var cpu in Directory.EnumerateDirectories("/sys/devices/system/cpu", "cpu[0-9]*"))
            {
                var physical = ReadTrimmed(Path.Combine(cpu, "topology", "physical_id"));
                var core = ReadTrimmed(Path.Combine(cpu, "topology", "core_id"));
                if (physical.Length > 0 && core.Length > 0) cores.Add((physical, core));
            }
            return cores.Count > 0 ? cores.Count : Environment.ProcessorCount;
        }
        catch (IOException) { return Environment.ProcessorCount; }
    }

    static string ReadTrimmed(string file)
    {
        try { return File.ReadAllText(file).Trim(); }
        catch (IOException) { return ""; }
    }
#endif

    static int CoreCount()
    {
#if WINDOWS
        const int processorCore = 0;
        uint size = 0;
        GetLogicalProcessorInformationEx(processorCore, null, ref size);
        var buffer = stackalloc byte[(int)size];
        if (!GetLogicalProcessorInformationEx(processorCore, buffer, ref size)) return Environment.ProcessorCount;
        var cores = 0;
        for (var at = 0u; at < size; at += *(uint*)(buffer + at + 4)) cores++;
        return cores;
#else
        return LinuxCoreCount();
#endif
    }

    internal static GpuPowerRange? PowerLimits(IGpuControls? gpu)
    {
        try
        {
            return gpu?.Power() is { Valid: true } range ? range : null;
        }
        catch (Exception e) when (e is NvmlException or EntryPointNotFoundException)
        {
            Log.Write($"Лимиты мощности недоступны: {e.Message}");
            return null;
        }
    }

    internal static NvSetting? GlobalPowerMode(Func<INvProfiles?> open)
    {
        try
        {
            using var p = open();
            return p?.Get(p.Base(), NvProfiles.PowerMode) is { Value: <= NvProfiles.PowerOptimal } s ? s : null;
        }
        catch (NvApiException e)
        {
            Log.Write($"Профиль питания NVIDIA недоступен: {e.Message}");
            return null;
        }
    }

#if WINDOWS
    static bool? HardwareScheduling()
    {
        var x = new AdapterByName();
        @"\\.\DISPLAY1".AsSpan().CopyTo(new Span<char>(x.Name, 32));
        if (D3DKMTOpenAdapterFromGdiDisplayName(&x) != 0) return null;
        const uint wddm27 = 70, supported = 1, enabled = 2;
        uint caps = 0;
        var query = new AdapterQuery { Adapter = x.Adapter, Kind = wddm27, Data = &caps, Size = 4 };
        var ok = D3DKMTQueryAdapterInfo(&query) == 0 && (caps & supported) != 0;
        D3DKMTCloseAdapter(&x.Adapter);
        return ok ? (caps & enabled) != 0 : null;
    }

    static bool? MessageInterrupts()
    {
        using var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
        foreach (var device in pci?.GetSubKeyNames().Where(n => n.StartsWith("VEN_10DE", StringComparison.OrdinalIgnoreCase)) ?? [])
        {
            using var d = pci!.OpenSubKey(device);
            foreach (var instance in d!.GetSubKeyNames())
            {
                using var i = d.OpenSubKey(instance);
                if (i?.GetValue("Class") as string is not "Display" && i?.GetValue("Service") as string is not "nvlddmkm") continue;
                using var p = i.OpenSubKey(@"Device Parameters\Interrupt Management\MessageSignaledInterruptProperties");
                if (p?.GetValue("MSISupported") is int v) return v == 1;
            }
        }
        return null;
    }

    static bool IntegrityRuns()
    {
        const int codeIntegrity = 103;
        const uint hvci = 0x400;
        var info = stackalloc uint[2];
        info[0] = 8;
        return NtQuerySystemInformation(codeIntegrity, info, 8, out _) >= 0 && (info[1] & hvci) != 0;
    }
#else
    static bool? HardwareScheduling() => null;
    static bool? MessageInterrupts() => null;
    static bool IntegrityRuns() => false;
#endif
}
