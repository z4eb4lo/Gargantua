using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Gargantua.Core.Platform;

public enum DiskKind { Hdd, Sata, Nvme }

/// LifeLeft: остаток ресурса в процентах, null если диск об этом не сообщает. Bad: переназначенные и нечитаемые секторы.
public sealed record DiskHealth(int? Temperature, long PowerOnHours, int? LifeLeft, long? WrittenBytes, long Bad);

public sealed record DiskInfo(int Number, string Model, DiskKind Kind, long Size, string Letters, DiskHealth? Health);

/// Физические диски и их самочувствие напрямую: SMART у SATA, журнал здоровья у NVMe.
public static unsafe partial class Disks
{
#if WINDOWS
    const uint QueryProperty = 0x2D1400, AtaPassThrough = 0x4D02C, GetLength = 0x7405C, GetDeviceNumber = 0x2D1080;

    public static List<DiskInfo> All()
    {
        var letters = new Dictionary<int, string>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
            if (NumberOf(d.Name[0]) is { } n) letters[n] = letters.GetValueOrDefault(n, "") + d.Name[0];

        var disks = new List<DiskInfo>();
        for (var i = 0; i < 16; i++)
        {
            using var h = Open(i);
            if (h is null) continue;
            var (model, bus) = Describe(h);
            long size = 0;
            Kernel32.DeviceIoControl(h, GetLength, null, 0, &size, 8, out _, 0);
            const int nvme = 17;
            var kind = bus == nvme ? DiskKind.Nvme : Spins(h) ? DiskKind.Hdd : DiskKind.Sata;
            disks.Add(new(i, model, kind, size, letters.GetValueOrDefault(i, ""), kind == DiskKind.Nvme ? NvmeHealth(h) : AtaHealth(h)));
        }
        return disks;
    }

    static SafeFileHandle? Open(int number)
    {
        var h = Kernel32.CreateFile($@"\\.\PhysicalDrive{number}", Kernel32.GenericRead | Kernel32.GenericWrite, 3, 0, Kernel32.OpenExisting, 0, 0);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return null;
    }

    static int? NumberOf(char letter)
    {
        using var h = Kernel32.CreateFile($@"\\.\{letter}:", 0, 3, 0, Kernel32.OpenExisting, 0, 0);
        var number = stackalloc int[3]; // DeviceType, DeviceNumber, PartitionNumber
        return !h.IsInvalid && Kernel32.DeviceIoControl(h, GetDeviceNumber, null, 0, number, 12, out _, 0) ? number[1] : null;
    }

    static (string Model, int Bus) Describe(SafeFileHandle h)
    {
        var query = stackalloc int[3];
        var d = stackalloc byte[1024];
        if (!Kernel32.DeviceIoControl(h, QueryProperty, query, 12, d, 1024, out _, 0)) return ("Диск", 0);
        string Text(int at) => *(int*)(d + at) is > 0 and < 1000 and var o ? Encoding.ASCII.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(d + o)).Trim() : "";
        return ($"{Text(12)} {Text(16)}".Trim(), *(int*)(d + 28));
    }

    static bool Spins(SafeFileHandle h)
    {
        const int seekPenalty = 7;
        var query = stackalloc int[3];
        query[0] = seekPenalty;
        var d = stackalloc byte[12];
        return Kernel32.DeviceIoControl(h, QueryProperty, query, 12, d, 12, out _, 0) && d[8] != 0;
    }

    static DiskHealth? NvmeHealth(SafeFileHandle h)
    {
        // STORAGE_PROPERTY_QUERY с протокольными данными: журнал 02h, 512 байт.
        const int deviceProtocol = 50, header = 8, protocol = 40, log = 512;
        var b = stackalloc byte[header + protocol + log];
        new Span<byte>(b, header + protocol + log).Clear();
        var q = (int*)b;
        q[0] = deviceProtocol;
        q[2] = 3;        // NVMe
        q[3] = 2;        // страница журнала
        q[4] = 2;        // здоровье
        q[6] = protocol; // где лежат данные
        q[7] = log;
        if (!Kernel32.DeviceIoControl(h, QueryProperty, b, header + protocol + log, b, header + protocol + log, out _, 0)) return null;
        var s = new ReadOnlySpan<byte>(b + header + protocol, log);
        var kelvin = BinaryPrimitives.ReadUInt16LittleEndian(s[1..]);
        if (kelvin == 0) return null;
        return new(kelvin - 273, (long)BinaryPrimitives.ReadUInt64LittleEndian(s[128..]), Math.Max(0, 100 - s[5]),
            (long)BinaryPrimitives.ReadUInt64LittleEndian(s[48..]) * 512_000, (long)BinaryPrimitives.ReadUInt64LittleEndian(s[160..]));
    }

    static DiskHealth? AtaHealth(SafeFileHandle h)
    {
        // ATA_PASS_THROUGH_EX (48 байт) + 512 байт ответа. Команда B0h/D0h: прочитать атрибуты SMART.
        const int header = 48, data = 512;
        var b = stackalloc byte[header + data];
        new Span<byte>(b, header + data).Clear();
        *(ushort*)b = header;
        *(ushort*)(b + 2) = 2;    // чтение
        *(uint*)(b + 8) = data;
        *(uint*)(b + 12) = 5;     // секунд на ответ
        *(nuint*)(b + 24) = header;
        b[40] = 0xD0; b[41] = 1; b[42] = 1; b[43] = 0x4F; b[44] = 0xC2; b[45] = 0xA0; b[46] = 0xB0;
        if (!Kernel32.DeviceIoControl(h, AtaPassThrough, b, header + data, b, header + data, out _, 0)) return null;

        var raw = new Dictionary<byte, long>();
        var normal = new Dictionary<byte, byte>();
        for (var i = 0; i < 30; i++)
        {
            var a = b + header + 2 + i * 12;
            if (a[0] == 0) continue;
            normal[a[0]] = a[3];
            raw[a[0]] = a[5] | (long)a[6] << 8 | (long)a[7] << 16 | (long)a[8] << 24 | (long)a[9] << 32 | (long)a[10] << 40;
        }
        if (raw.Count == 0) return null;
        const byte reallocated = 5, hours = 9, temperature = 194, pending = 197, uncorrectable = 198, lifeLeft = 231, written = 241;
        return new(raw.TryGetValue(temperature, out var t) && (t & 0xFF) is > 0 and < 100 ? (int)(t & 0xFF) : null, raw.GetValueOrDefault(hours) & 0xFFFFFFFF,
            normal.TryGetValue(lifeLeft, out var left) && left is > 0 and <= 100 ? left : null,
            // Контроллеры SandForce считают запись в гибибайтах, остальные в секторах по 512 байт.
            raw.TryGetValue(written, out var w) ? w < 10_000_000 ? w << 30 : w * 512 : null, raw.GetValueOrDefault(reallocated) + raw.GetValueOrDefault(pending) + raw.GetValueOrDefault(uncorrectable));
    }
#else
    public static List<DiskInfo> All()
    {
        var letters = new Dictionary<string, string>();
        foreach (var m in Mounts.All())
            if (DiskOf(m.Device) is { } disk) letters[disk] = letters.GetValueOrDefault(disk, "") + m.Letter;

        var disks = new List<DiskInfo>();
        var block = "/sys/block";
        if (!Directory.Exists(block)) return disks;
        var smart = SmartctlDevices();
        foreach (var name in Directory.GetDirectories(block).Select(Path.GetFileName)
                     .Where(n => n is not null && !n.StartsWith("loop", StringComparison.Ordinal) && !n.StartsWith("zram", StringComparison.Ordinal) && !n.StartsWith("dm-", StringComparison.Ordinal))
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            try
            {
                var size = long.Parse(File.ReadAllText($"{block}/{name}/size").Trim()) * 512;
                var kind = name!.StartsWith("nvme", StringComparison.Ordinal) ? DiskKind.Nvme
                    : File.Exists($"{block}/{name}/queue/rotational") && File.ReadAllText($"{block}/{name}/queue/rotational").Trim() == "1" ? DiskKind.Hdd : DiskKind.Sata;
                var model = ReadLine($"{block}/{name}/device/model") ?? name!;
                disks.Add(new(disks.Count, model, kind, size, letters.GetValueOrDefault(name!, ""), smart.Contains($"/dev/{name}") ? SmartHealth(name!) : null));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { }
        }
        return disks;
    }

    /// /dev/nvme0n1p2 → nvme0n1; /dev/sda3 → sda. UUID=… и прочие метки не разбираем.
    internal static string? DiskOf(string device)
    {
        if (!device.StartsWith("/dev/", StringComparison.Ordinal)) return null;
        var name = Path.GetFileName(device);
        return name.Length > 1 && char.IsDigit(name[^1]) ? System.Text.RegularExpressions.Regex.Replace(name, @"\d+$", "") : name;
    }

    static string? ReadLine(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// smartctl --json --scan: список устройств, за которым SMART следит. Без smartctl — пусто.
    static HashSet<string> SmartctlDevices()
    {
        var devices = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("smartctl", "--json --scan")
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = System.Diagnostics.Process.Start(start);
            if (p is null) return devices;
            foreach (var line in p.StandardOutput.ReadToEnd().Split('\n'))
            {
                var at = line.IndexOf("\"name\"", StringComparison.Ordinal);
                if (at < 0) continue;
                var open = line.IndexOf('"', at + 7);
                var close = open < 0 ? -1 : line.IndexOf('"', open + 1);
                if (open >= 0 && close > open) devices.Add(line[(open + 1)..close]);
            }
            p.WaitForExit(3000);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.InvalidOperationException or IOException) { }
        return devices;
    }

    /// --scan здоровье не приносит: читаем его отдельным вызовом, ключевые поля JSON-а.
    static DiskHealth? SmartHealth(string device)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("smartctl", $"--json -a {device}")
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = System.Diagnostics.Process.Start(start);
            if (p is null) return null;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(15_000);
            using var json = System.Text.Json.JsonDocument.Parse(text);
            var r = json.RootElement;
            int? Int(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetInt32() : null;
            long? Lng(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? (long)v.GetDouble() : null;
            var temperature = Int("temperature");
            return new(temperature is > 0 and < 100 ? temperature : null, Lng("power_on_time.hours") ?? 0,
                Int("nvme_percentage_used") is { } used ? Math.Max(0, 100 - used) : Int("sat_percentage_life_used"),
                Lng("nvme_data_units_written") is { } units ? units * 512_000 : Lng("scattered_data_units_written"),
                (Int("current_pending_sector") ?? 0) + (Lng("elements_in_grown_list") is { } grown ? (long)grown : 0));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.InvalidOperationException or IOException or System.Text.Json.JsonException) { return null; }
    }
#endif
}

/// Точки монтирования реальных файловых систем из /proc/mounts: псевдобуквы «C», «D», … идут в порядке монтирования.
public static class Mounts
{
    public readonly record struct Mount(char Letter, string Device, string Root, string Type, ulong Dev);

    static readonly string[] Pseudo =
    [
        "tmpfs", "proc", "sysfs", "devtmpfs", "devpts", "cgroup", "cgroup2", "pstore", "efivarfs", "securityfs", "debugfs",
        "tracefs", "mqueue", "hugetlbfs", "binfmt_misc", "rpc_pipefs", "fusectl", "configfs", "autofs", "squashfs", "ramfs", "bpf", "tracebpf",
    ];

    public static List<Mount> All()
    {
        var result = new List<Mount>();
        var seenDevices = new HashSet<ulong>();
        string[][] lines;
        try { lines = File.ReadAllLines("/proc/mounts").Select(l => l.Split(' ')).ToArray(); }
        catch (IOException) { return result; }
        var letter = 'C';
        foreach (var f in lines)
        {
            if (f.Length < 4 || Pseudo.Contains(f[2])) continue;
            var root = Unescape(f[1]);
            if (result.Any(m => m.Root == root)) continue; // bind-монтирование той же точки
            var dev = StatDev(root);
            if (dev is null || !seenDevices.Add(dev.Value)) continue; // несколько путей на одну ФС
            result.Add(new Mount(letter++, f[0], root == "/" ? "/" : root.TrimEnd('/'), f[2], dev.Value));
        }
        return result;
    }

    /// Все точки монтирования, включая псевдо-ФС: обход тома пропускает их целиком.
    public static HashSet<string> AllPoints()
    {
        var points = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var line in File.ReadLines("/proc/mounts"))
            {
                var parts = line.Split(' ');
                if (parts.Length < 2) continue;
                var root = Unescape(parts[1]);
                points.Add(root == "/" ? "/" : root.TrimEnd('/'));
            }
        }
        catch (IOException) { }
        return points;
    }

    /// Корень тома под псевдобуквой. Пустая строка у «/» сохраняется.
    public static string RootOf(char letter) =>
        All().FirstOrDefault(m => m.Letter == char.ToUpperInvariant(letter)).Root is { } root ? root
            : throw new DirectoryNotFoundException($"том {char.ToUpperInvariant(letter)} не смонтирован");

    /// Точка монтирования, которой путь обязан начинается: самый длинный совпавший префикс.
    public static string MountPointOf(string path)
    {
        var best = "/";
        foreach (var m in All())
            if (path.StartsWith(m.Root, StringComparison.Ordinal) && m.Root.Length > best.Length &&
                (m.Root == "/" || path.Length > m.Root.Length && path[m.Root.Length] == '/' || path.Length == m.Root.Length))
                best = m.Root;
        return best;
    }

    static ulong? StatDev(string root)
    {
        try { return Stat.Of(root) is { } s ? s.Dev : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// В /proc/mounts пробелы и кавычки записаны восьмеричными escape-последовательностями.
    static string Unescape(string text)
    {
        if (!text.Contains('\\')) return text;
        var chars = new List<char>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 3 >= text.Length) { chars.Add(text[i]); continue; }
            chars.Add(text[(i + 1)..(i + 4)].All(o => o is >= '0' and <= '7') ? (char)Convert.ToInt32(text[(i + 1)..(i + 4)], 8) : text[i + 1]);
            i += 3;
        }
        return new string([.. chars]);
    }
}

/// stat из libc: x86_64-раскладка glibc, поля которые нам нужны.
public static unsafe partial class Stat
{
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct Info
    {
        public readonly ulong Dev, Ino, Nlink;
        public readonly uint Mode, Uid, Gid;
        public readonly uint Pad;
        public readonly ulong Rdev, Size, BlkSize, Blocks;
        public readonly long ATim, ANsec, MTim, MNsec, CTim, CNsec;

        public const uint IfDir = 0x040000, IfLnk = 0xA0000;
        public bool IsDir => (Mode & Fmt) == IfDir;
        public bool IsLink => (Mode & Fmt) == IfLnk;
        const uint Fmt = 0xF000;
    }

    [LibraryImport("libc", EntryPoint = "__xstat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int XStat(int version, string path, Info* buf);

    public static Info? Of(string path)
    {
        Info info;
        if (XStat(1, path, &info) != 0) return null;
        return info;
    }
}