using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Gargantua.Core.Audit;

/// RatedMts: паспортная скорость модуля, ActualMts: на которой он работает сейчас.
public sealed record MemoryModule(string Slot, string Maker, string Part, long Bytes, int RatedMts, int ActualMts);

public sealed record FirmwareInfo(string BiosVersion, DateOnly BiosDate, string BoardMaker, string Board, IReadOnlyList<MemoryModule> Memory);

/// Паспорт платы из таблицы SMBIOS: BIOS, плата, модули памяти.
public static unsafe partial class Firmware
{
    [LibraryImport("kernel32")]
    private static partial uint GetSystemFirmwareTable(uint provider, uint table, byte* buffer, uint size);

    public static FirmwareInfo Read()
    {
        const uint smbios = 0x52534D42; // 'RSMB'
        var size = GetSystemFirmwareTable(smbios, 0, null, 0);
        var data = new byte[size];
        fixed (byte* p = data) GetSystemFirmwareTable(smbios, 0, p, size);
        return Parse(data);
    }

    public static FirmwareInfo Parse(ReadOnlySpan<byte> raw)
    {
        string bios = "", maker = "", board = "";
        var date = DateOnly.MinValue;
        var memory = new List<MemoryModule>();

        const int header = 8, biosType = 0, boardType = 2, memoryType = 17, endType = 127;
        for (var at = header; at + 4 <= raw.Length;)
        {
            var (type, length) = (raw[at], raw[at + 1]);
            if (length < 4 || at + length > raw.Length) break;
            var fields = raw.Slice(at, length);
            var strings = Strings(raw[(at + length)..], out var used);
            string Text(ReadOnlySpan<byte> f, int offset) => offset < f.Length && f[offset] is > 0 and var n && n <= strings.Count ? strings[n - 1].Trim() : "";
            int Word(ReadOnlySpan<byte> f, int offset) => offset + 2 <= f.Length ? BinaryPrimitives.ReadUInt16LittleEndian(f[offset..]) : 0;

            switch (type)
            {
                case biosType:
                    bios = Text(fields, 5);
                    DateOnly.TryParseExact(Text(fields, 8), "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
                    break;
                case boardType:
                    (maker, board) = (Text(fields, 4), Text(fields, 5));
                    break;
                case memoryType:
                    const int seeExtended = 0x7FFF, inKilobytes = 0x8000;
                    var size = Word(fields, 0x0C);
                    if (size == 0) break; // пустой слот
                    var bytes = size == seeExtended && fields.Length >= 0x20 ? (long)BinaryPrimitives.ReadUInt32LittleEndian(fields[0x1C..]) << 20
                        : (size & inKilobytes) != 0 ? (long)(size & 0x7FFF) << 10 : (long)size << 20;
                    var rated = Word(fields, 0x15);
                    memory.Add(new(Text(fields, 0x10), Text(fields, 0x17), Text(fields, 0x1A), bytes, rated, Word(fields, 0x20) is > 0 and var now ? now : rated));
                    break;
            }
            if (type == endType) break;
            at += length + used;
        }
        return new(bios, date, maker, board, memory);
    }

    /// Строки структуры идут сразу за ней и заканчиваются двойным нулём.
    static List<string> Strings(ReadOnlySpan<byte> tail, out int used)
    {
        var list = new List<string>();
        used = 0;
        while (used < tail.Length)
        {
            var end = tail[used..].IndexOf((byte)0);
            if (end <= 0) { used += 1 + (list.Count == 0 ? 1 : 0); break; }
            list.Add(Encoding.ASCII.GetString(tail.Slice(used, end)));
            used += end + 1;
        }
        return list;
    }
}
