using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Gargantua.Core.Volume;

[Flags]
public enum NodeFlags : ushort
{
    None = 0,
    Exists = 1,
    Directory = 2,
    /// Junction или symlink: это указатель на чужое место, внутрь не ходим никогда.
    Reparse = 4,
    Hidden = 8,
    System = 16,
    NtfsCompressed = 32,
    Sparse = 64,
    /// Сжат прозрачно системой (compact /exe).
    Wof = 128,
    /// Содержимое лежит в облаке, чтение вызовет скачивание.
    Cloud = 256,
    Encrypted = 512,
    NamedData = 1024,
}

/// Секунды с 1970 года в uint: миллионам файлов не нужны восьмибайтовые даты.
public static class UnixTime
{
    const long FileTimeEpoch = 116_444_736_000_000_000;

    public static uint FromFileTime(long ft)
    {
        var s = (ft - FileTimeEpoch) / 10_000_000;
        return s <= 0 ? 0 : s >= uint.MaxValue ? uint.MaxValue : (uint)s;
    }

    public static uint FromDate(DateTime d) => FromFileTime(d.ToUniversalTime().ToFileTimeUtc());
    public static DateTime ToDate(uint s) => DateTime.UnixEpoch.AddSeconds(s);
}

public readonly record struct RecordName(int Parent, int Offset, int Length);

/// Разбор одной FILE-записи $MFT. Экземпляр переиспользуется потоком, чтобы не плодить мусор на миллионах записей.
public sealed class MftRecord
{
    const uint Magic = 0x454C4946; // "FILE"
    const uint TagWof = 0x80000017, TagMount = 0xA0000003, TagSymlink = 0xA000000C;

    static ReadOnlySpan<char> WofStream => "WofCompressedData";

    public NodeFlags Flags { get; private set; }
    public int BaseRecord { get; private set; }
    public long Size { get; private set; }
    public long Alloc { get; private set; }
    public uint Created { get; private set; }
    public uint Modified { get; private set; }
    public uint Accessed { get; private set; }
    public ushort Sequence { get; private set; }
    public long Changed { get; private set; }
    public List<RecordName> Names { get; } = new(4);

    public string NameText(ReadOnlySpan<byte> raw, int i) => new(NameSpan(raw, i));

    public ReadOnlySpan<char> NameSpan(ReadOnlySpan<byte> raw, int i) =>
        MemoryMarshal.Cast<byte, char>(raw.Slice(Names[i].Offset, Names[i].Length * 2));

    /// Возвращает false для пустых, удалённых и повреждённых записей.
    public bool TryParse(Span<byte> raw)
    {
        Names.Clear();
        Flags = NodeFlags.None;
        BaseRecord = 0;
        Size = Alloc = 0;
        Created = Modified = Accessed = 0;
        Changed = Sequence = 0;

        if (raw.Length < 56 || U32(raw, 0) != Magic) return false;
        var state = U16(raw, 0x16);
        if ((state & 1) == 0) return false;
        if (!Unfix(raw)) return false;

        Flags = NodeFlags.Exists | ((state & 2) != 0 ? NodeFlags.Directory : 0);
        Sequence = U16(raw, 0x10);
        var parent = I64(raw, 0x20) & 0xFFFF_FFFF_FFFF;
        if (parent > int.MaxValue) return false;
        BaseRecord = (int)parent;

        var end = Math.Min(raw.Length, (int)U32(raw, 0x18));
        int at = U16(raw, 0x14);
        while (at + 16 <= end)
        {
            var type = U32(raw, at);
            if (type == 0xFFFFFFFF) break;
            var len = (int)U32(raw, at + 4);
            if (len < 24 || len > end - at) return false;

            var attr = raw.Slice(at, len);
            if (attr[8] == 0 && U32(attr, 0x10) > (long)len - U16(attr, 0x14)) return false;
            switch (type)
            {
                case 0x10: Info(Resident(attr)); break;
                case 0x30: Name(Resident(attr), at + U16(attr, 0x14)); break;
                case 0x80: Data(attr); break;
                case 0xC0: Reparse(attr); break;
            }
            at += len;
        }
        return true;
    }

    /// Последние два байта каждого сектора заменены контрольной меткой: проверяем её и возвращаем настоящие байты.
    static bool Unfix(Span<byte> raw)
    {
        int usa = U16(raw, 4), count = U16(raw, 6);
        if (count < 2 || usa + count * 2 > raw.Length) return false;
        var usn = U16(raw, usa);
        for (var i = 1; i < count; i++)
        {
            var tail = i * 512 - 2;
            if (tail + 2 > raw.Length) break;
            if (U16(raw, tail) != usn) return false;
            raw[tail] = raw[usa + i * 2];
            raw[tail + 1] = raw[usa + i * 2 + 1];
        }
        return true;
    }

    void Info(ReadOnlySpan<byte> body)
    {
        if (body.Length < 0x24) return;
        Created = UnixTime.FromFileTime(I64(body, 0));
        Modified = UnixTime.FromFileTime(I64(body, 8));
        Changed = I64(body, 0x10);
        Accessed = UnixTime.FromFileTime(I64(body, 0x18));
        var attrs = (FileAttributes)U32(body, 0x20);
        if ((attrs & FileAttributes.Hidden) != 0) Flags |= NodeFlags.Hidden;
        if ((attrs & FileAttributes.System) != 0) Flags |= NodeFlags.System;
        if ((attrs & FileAttributes.Encrypted) != 0) Flags |= NodeFlags.Encrypted;
        const uint recallOnOpen = 0x40000, recallOnData = 0x400000;
        if (((uint)attrs & (recallOnOpen | recallOnData | (uint)FileAttributes.Offline)) != 0) Flags |= NodeFlags.Cloud;
    }

    void Name(ReadOnlySpan<byte> body, int offset)
    {
        if (body.Length < 66) return;
        const byte dosOnly = 2;
        int chars = body[64];
        if (body[65] == dosOnly || chars == 0 || 66 + chars * 2 > body.Length) return;
        Names.Add(new((int)(I64(body, 0) & 0xFFFF_FFFF_FFFF), offset + 66, chars));
    }

    void Data(ReadOnlySpan<byte> attr)
    {
        int nameLen = attr[9];
        var unnamed = nameLen == 0;
        if (!unnamed) Flags |= NodeFlags.NamedData;
        if (attr[8] == 0)
        {
            if (unnamed) Size = U32(attr, 0x10);
            return;
        }
        if (attr.Length < 0x40 || I64(attr, 0x10) != 0) return; // продолжение потока размеров не несёт

        var kind = U16(attr, 0x0C);
        var squeezed = (kind & 0x80FF) != 0 && attr.Length >= 0x48;
        Alloc += squeezed ? I64(attr, 0x40) : I64(attr, 0x28);

        if (unnamed)
        {
            Size = I64(attr, 0x30);
            if ((kind & 0xFF) != 0) Flags |= NodeFlags.NtfsCompressed;
            if ((kind & 0x8000) != 0) Flags |= NodeFlags.Sparse;
        }
        else
        {
            int nameAt = U16(attr, 0x0A);
            if (nameAt + nameLen * 2 <= attr.Length &&
                MemoryMarshal.Cast<byte, char>(attr.Slice(nameAt, nameLen * 2)).SequenceEqual(WofStream))
                Flags |= NodeFlags.Wof;
        }
    }

    void Reparse(ReadOnlySpan<byte> attr)
    {
        var body = Resident(attr);
        var tag = body.Length >= 4 ? U32(body, 0) : 0;
        if (tag == TagWof) Flags |= NodeFlags.Wof;
        else if (tag is TagMount or TagSymlink || (Flags & NodeFlags.Directory) != 0 && !IsCloud(tag)) Flags |= NodeFlags.Reparse;
        else if (IsCloud(tag)) Flags |= NodeFlags.Cloud;
    }

    static bool IsCloud(uint tag) => (tag & 0xFFFF0FFF) == 0x9000001A;

    static ReadOnlySpan<byte> Resident(ReadOnlySpan<byte> attr)
    {
        if (attr[8] != 0) return default;
        var len = (int)U32(attr, 0x10);
        int at = U16(attr, 0x14);
        return len < 0 || len > attr.Length - at ? default : attr.Slice(at, len);
    }

    static ushort U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
    static long I64(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadInt64LittleEndian(b[at..]);
}
