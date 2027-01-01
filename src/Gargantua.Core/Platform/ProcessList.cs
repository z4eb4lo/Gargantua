using System.Runtime.InteropServices;
using System.Text;

namespace Gargantua.Core.Platform;

public sealed record ProcessInfo(int Id, int ParentId, string Name, long PrivateBytes, long WorkingSet, long CpuTicks, long StartTicks, int Threads, int Session, string? Path, long IoBytes = 0)
{
    /// Имя без .exe, как его привыкли видеть.
    public string ShortName => Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Name[..^4] : Name;
}

/// Снимок процессов прямо из ядра. Ни одного открытого хендла: античиту не на что смотреть.
public static unsafe partial class ProcessList
{
#if WINDOWS
    const int SystemProcessInformation = 5, SystemProcessIdInformation = 88;
    const int LengthMismatch = unchecked((int)0xC0000004);

    [LibraryImport("ntdll")]
    private static partial int NtQuerySystemInformation(int kind, void* buffer, int size, out int needed);

    [LibraryImport("kernel32", EntryPoint = "QueryDosDeviceW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int QueryDosDevice(string name, char* target, int size);

    [StructLayout(LayoutKind.Sequential)]
    struct UnicodeString { public ushort Length, Max; public char* Text; }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessIdInformation { public nint Id; public UnicodeString Image; }

    [StructLayout(LayoutKind.Sequential)]
    struct RawProcess
    {
        public uint NextOffset, Threads;
        public long WorkingSetPrivate;
        public uint HardFaults, ThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime, UserTime, KernelTime;
        public UnicodeString Image;
        public int BasePriority;
        public nint Id, ParentId;
        public uint Handles, Session;
        public nuint UniqueKey, PeakVirtual, Virtual;
        public uint PageFaults;
        public nuint PeakWorkingSet, WorkingSet, QuotaPeakPaged, QuotaPaged, QuotaPeakNonPaged, QuotaNonPaged, Pagefile, PeakPagefile, PrivatePages;
        public long ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
    }

    static int _size = 1 << 20;
    static readonly Lazy<(string Device, string Drive)[]> Devices = new(MapDevices);

    /// paths: заодно узнать полные пути (дороже, нужно не всем).
    public static List<ProcessInfo> Snapshot(bool paths = false)
    {
        while (true)
        {
            var size = _size;
            var buffer = (byte*)NativeMemory.Alloc((nuint)size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out var needed);
                if (status == LengthMismatch) { _size = needed + (256 << 10); continue; }
                if (status < 0) throw new InvalidOperationException($"Список процессов недоступен: 0x{status:X8}");

                var result = new List<ProcessInfo>(400);
                for (var at = buffer; ;)
                {
                    var p = (RawProcess*)at;
                    var id = (int)p->Id;
                    if (id > 4)
                        result.Add(new(id, (int)p->ParentId, new string(p->Image.Text, 0, p->Image.Length / 2), (long)p->PrivatePages, (long)p->WorkingSet,
                            p->UserTime + p->KernelTime, p->CreateTime, (int)p->Threads, (int)p->Session, paths ? PathOf(id) : null, p->ReadBytes + p->WriteBytes));
                    if (p->NextOffset == 0) return result;
                    at += p->NextOffset;
                }
            }
            finally { NativeMemory.Free(buffer); }
        }
    }

    public static string? PathOf(int id)
    {
        const int max = 2048;
        var text = stackalloc char[max];
        var query = new ProcessIdInformation { Id = id, Image = new() { Max = max * 2, Text = text } };
        if (NtQuerySystemInformation(SystemProcessIdInformation, &query, sizeof(ProcessIdInformation), out _) < 0 || query.Image.Length == 0) return null;
        return ToDosPath(new string(text, 0, query.Image.Length / 2));
    }

    static string ToDosPath(string native)
    {
        foreach (var (device, drive) in Devices.Value)
            if (native.StartsWith(device, StringComparison.OrdinalIgnoreCase) && native.Length > device.Length && native[device.Length] == '\\')
                return drive + native[device.Length..];
        return native;
    }

    static (string, string)[] MapDevices()
    {
        var map = new List<(string, string)>();
        var target = stackalloc char[512];
        for (var c = 'A'; c <= 'Z'; c++)
            if (QueryDosDevice($"{c}:", target, 512) > 0) map.Add((new string(target), $"{c}:"));
        return [.. map];
    }
#else
    /// /proc: снимок без открытых хендлов чужих процессов.
    public static List<ProcessInfo> Snapshot(bool paths = false)
    {
        var result = new List<ProcessInfo>(400);
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            var name = Path.GetFileName(dir);
            if (name.Length == 0 || !char.IsDigit(name[0])) continue;
            var id = int.Parse(name);
            string stat;
            try { stat = File.ReadAllText(dir + "/stat"); } catch (IOException) { continue; } // процесс успел завершиться
            // comm может содержать пробелы и скобки: поля stat считаем после последней ')'.
            var open = stat.IndexOf('(');
            var close = stat.LastIndexOf(')');
            if (open < 0 || close <= open) continue;
            var f = stat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // f[0] — состояние процесса (индекс 3 в полном stat).
            if (f.Length < 20) continue;
            long Parse(int index) => long.TryParse(f[index], out var v) ? v : 0;
            var ppid = (int)Parse(1);
            var threads = (int)Parse(17);
            var cpuTicks = (Parse(11) + Parse(12)) * 100; // USER_HZ = 100
            var startTicks = Parse(19) * 100;
            var procName = stat[(open + 1)..close];
            long workingSet = 0, privateBytes = 0;
            try
            {
                foreach (var line in File.ReadLines(dir + "/status"))
                {
                    if (line.StartsWith("VmRSS:", StringComparison.Ordinal)) workingSet = ParseKb(line);
                    else if (line.StartsWith("RssAnon:", StringComparison.Ordinal)) { privateBytes = ParseKb(line); break; }
                }
            }
            catch (IOException) { }
            result.Add(new(id, ppid, procName, privateBytes, workingSet, cpuTicks, startTicks, threads, 0, paths ? PathOf(id) : null));
        }
        return result;
    }

    static long ParseKb(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out var kb) ? kb * 1024 : 0;
    }

    public static string? PathOf(int id)
    {
        try { return ReadLink($"/proc/{id}/exe"); } catch (IOException) { return null; }
    }

    static string ReadLink(string path) => new FileInfo(path).LinkTarget ?? File.ReadLinks(path).FirstOrDefault() ?? throw new IOException(path);
#endif
}