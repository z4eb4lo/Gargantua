#if WINDOWS
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Gargantua.Core.Platform;

/// Схемы электропитания Windows.
public static unsafe partial class PowerPlans
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e"), HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    [LibraryImport("powrprof")] private static partial uint PowerGetActiveScheme(nint root, out Guid* scheme);
    [LibraryImport("powrprof")] private static partial uint PowerSetActiveScheme(nint root, Guid* scheme);
    [LibraryImport("powrprof")] private static partial uint PowerDuplicateScheme(nint root, Guid* source, Guid** target);
    [LibraryImport("powrprof")] private static partial uint PowerDeleteScheme(nint root, Guid* scheme);
    [LibraryImport("powrprof")] private static partial uint PowerWriteFriendlyName(nint root, Guid* scheme, Guid* group, Guid* setting, byte* name, uint size);
    [LibraryImport("powrprof")] private static partial uint PowerReadFriendlyName(nint root, Guid* scheme, Guid* group, Guid* setting, byte* name, ref uint size);
    [LibraryImport("powrprof")] private static partial uint PowerWriteACValueIndex(nint root, Guid* scheme, Guid* group, Guid* setting, uint value);
    [LibraryImport("powrprof")] private static partial uint PowerReadACValueIndex(nint root, Guid* scheme, Guid* group, Guid* setting, out uint value);
    [LibraryImport("kernel32")] private static partial nint LocalFree(nint memory);

    public static Guid Active()
    {
        Check(PowerGetActiveScheme(0, out var at));
        var id = *at;
        LocalFree((nint)at);
        return id;
    }

    public static void Activate(Guid scheme) => Check(PowerSetActiveScheme(0, &scheme));

    public static void Duplicate(Guid source, Guid target, string name)
    {
        var at = &target;
        Check(PowerDuplicateScheme(0, &source, &at));
        var text = Encoding.Unicode.GetBytes(name + '\0');
        fixed (byte* p = text) Check(PowerWriteFriendlyName(0, &target, null, null, p, (uint)text.Length));
    }

    public static bool Delete(Guid scheme) => PowerDeleteScheme(0, &scheme) == 0;

    public static string Name(Guid scheme)
    {
        var buffer = stackalloc byte[512];
        uint size = 512;
        return PowerReadFriendlyName(0, &scheme, null, null, buffer, ref size) == 0 ? Encoding.Unicode.GetString(buffer, (int)size).TrimEnd('\0') : scheme.ToString();
    }

    public static bool Exists(Guid scheme)
    {
        uint size = 0;
        const uint missing = 2, moreData = 234;
        var result = PowerReadFriendlyName(0, &scheme, null, null, null, ref size);
        if (result == missing) return false;
        if (result != moreData) Check(result);
        if (size == 0) throw new InvalidDataException("Windows не сообщила имя плана питания");
        return true;
    }

    public static void Write(Guid scheme, Guid group, Guid setting, uint value) => Check(PowerWriteACValueIndex(0, &scheme, &group, &setting, value));

    public static uint? Read(Guid scheme, Guid group, Guid setting) => PowerReadACValueIndex(0, &scheme, &group, &setting, out var v) == 0 ? v : null;

    static void Check(uint code) { if (code != 0) throw new Win32Exception((int)code); }
}
#else
using System.Diagnostics;
using System.Text.Json;

namespace Gargantua.Core.Platform;

/// Схемы питания Linux: свои схемы в /var/lib/gargantua, применение через cpufreq/sysfs и powerprofilesctl.
/// Параметры Windows-настроек маппятся: минимум/максимум частоты, EPP, Turbo. PCIe/USB/диск хранятся, но sysfs-эквивалентов не имеют.
public static class PowerPlans
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e"), HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    static readonly Guid Performance = new("b1ac4010-1e00-4b1d-9a4e-0051a5a20002"), PowerSaver = new("b1ac4010-1e00-4b1d-9a4e-0051a5a20003");

    const string CpuMin = "893dee8e-2bef-41e0-89c6-b55d0929964c", CpuMax = "bc5038f7-23e0-4960-96da-33abaf5935ec",
        Epp = "36687f9e-e3a5-4dbf-b1dc-15eb381c6863", Turbo = "be337238-0d82-4146-a960-4f3749d470c7",
        Park = "0cc5b647-c1df-4637-891a-dec35c318583", DeepSleep = "5d76a2ca-e8c0-402f-a133-2158492d58ad";

    static string Root => "/var/lib/gargantua";
    static string Plans => Path.Combine(Root, "plans");
    static string Dir(Guid scheme) => Path.Combine(Plans, scheme.ToString());
    static string FileOf(Guid scheme) => Path.Combine(Dir(scheme), "plan.json");

    sealed class Scheme
    {
        public string Name { get; set; } = "";
        public uint Min { get; set; } = 100;
        public uint Max { get; set; } = 100;
        public uint Epp { get; set; }
        public uint Turbo { get; set; } = 2;
        public Dictionary<string, string> Before { get; } = new();
    }

    static Scheme Load(Guid scheme) => File.Exists(FileOf(scheme))
        ? JsonSerializer.Deserialize<Scheme>(File.ReadAllText(FileOf(scheme))) ?? new() { Name = scheme.ToString() }
        : new() { Name = scheme.ToString() };

    static void Save(Guid scheme, Scheme plan) => File.WriteAllText(FileOf(scheme), JsonSerializer.Serialize(plan));

    static IEnumerable<string> CpuPaths() => Directory.Exists("/sys/devices/system/cpu")
        ? Directory.GetDirectories("/sys/devices/system/cpu").Where(d => Directory.Exists(Path.Combine(d, "cpufreq")))
        : [];

    static string? ReadSysfs(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : null;

    static void WriteSysfs(string path, string value)
    {
        try { File.WriteAllText(path, value); } catch (IOException) { }
    }

    static string? Run(string file, string args)
    {
        try
        {
            var start = new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(start);
            if (p is null) return null;
            var text = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(3000);
            return p.ExitCode == 0 ? text : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }

    public static Guid Active()
    {
        var marker = Path.Combine(Root, "active");
        if (File.Exists(marker) && Guid.TryParse(File.ReadAllText(marker).Trim(), out var ours)) return ours;
        return Run("powerprofilesctl", "get") switch
        {
            "performance" => Performance,
            "power-saver" => PowerSaver,
            _ => Balanced,
        };
    }

    public static void Activate(Guid scheme)
    {
        Directory.CreateDirectory(Root);
        if (scheme == Balanced || scheme == PowerSaver || scheme == Performance)
        {
            var profile = scheme == Performance ? "performance" : scheme == PowerSaver ? "power-saver" : "balanced";
            Run("powerprofilesctl", "set " + profile);
            File.WriteAllText(Path.Combine(Root, "active"), scheme.ToString());
            return;
        }
        var plan = Load(scheme);
        foreach (var cpu in CpuPaths())
        {
            var freq = Path.Combine(cpu, "cpufreq");
            if (plan.Min > 0 && long.TryParse(ReadSysfs(Path.Combine(freq, "cpuinfo_max_freq")), out var max))
            {
                WriteSysfs(Path.Combine(freq, "scaling_governor"), "performance");
                WriteSysfs(Path.Combine(freq, "scaling_min_freq"), max.ToString());
                WriteSysfs(Path.Combine(freq, "scaling_max_freq"), max.ToString());
            }
            var epp = Path.Combine(freq, "energy_performance_preference");
            if (File.Exists(epp)) WriteSysfs(epp, plan.Epp == 0 ? "performance" : ReadSysfs(epp) ?? "balance_performance");
        }
        WriteSysfs("/sys/devices/system/cpu/intel_pstate/no_turbo", plan.Turbo == 2 ? "0" : "1");
        WriteSysfs("/sys/devices/system/cpu/amd_pstate/no_turbo", plan.Turbo == 2 ? "0" : "1");
        File.WriteAllText(Path.Combine(Root, "active"), scheme.ToString());
    }

    public static void Duplicate(Guid source, Guid target, string name)
    {
        Directory.CreateDirectory(Dir(target));
        var plan = new Scheme { Name = name };
        foreach (var cpu in CpuPaths())
        {
            var freq = Path.Combine(cpu, "cpufreq");
            plan.Before[Path.Combine(freq, "scaling_governor")] = ReadSysfs(Path.Combine(freq, "scaling_governor")) ?? "";
            plan.Before[Path.Combine(freq, "scaling_min_freq")] = ReadSysfs(Path.Combine(freq, "scaling_min_freq")) ?? "";
            plan.Before[Path.Combine(freq, "scaling_max_freq")] = ReadSysfs(Path.Combine(freq, "scaling_max_freq")) ?? "";
        }
        var epp = ReadSysfs("/sys/devices/system/cpu/cpu0/cpufreq/energy_performance_preference");
        if (epp is not null) plan.Before["epp"] = epp;
        Save(target, plan);
    }

    public static bool Delete(Guid scheme)
    {
        if (!Directory.Exists(Dir(scheme))) return false;
        Directory.Delete(Dir(scheme), true);
        if (Active() == scheme) Activate(Balanced);
        return true;
    }

    public static string Name(Guid scheme) => Load(scheme).Name;

    public static bool Exists(Guid scheme) => Directory.Exists(Dir(scheme)) || scheme == Balanced || scheme == PowerSaver || scheme == Performance;

    public static void Write(Guid scheme, Guid group, Guid setting, uint value)
    {
        var plan = Load(scheme);
        var id = setting.ToString();
        switch (id)
        {
            case CpuMin: plan.Min = value; break;
            case CpuMax: plan.Max = value; break;
            case Epp: plan.Epp = value; break;
            case Turbo: plan.Turbo = value; break;
            default: break; // парковка, сон, PCIe, USB, диск: хранятся в схеме, sysfs-эквивалентов нет
        }
        Save(scheme, plan);
    }

    public static uint? Read(Guid scheme, Guid group, Guid setting)
    {
        var plan = Load(scheme);
        return setting.ToString() switch
        {
            CpuMin => plan.Min,
            CpuMax => plan.Max,
            Epp => plan.Epp,
            Turbo => plan.Turbo,
            _ => 0u,
        };
    }
}
#endif