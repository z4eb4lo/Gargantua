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
public static unsafe class Disks
{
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
}
