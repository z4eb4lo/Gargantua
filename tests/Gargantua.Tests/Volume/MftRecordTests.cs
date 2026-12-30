using System.Buffers.Binary;
using System.Text;
using Gargantua.Core.Volume;

namespace Gargantua.Tests.Volume;

public class MftRecordTests
{
    [Fact]
    public void Small_file_lives_inside_the_record_and_takes_no_clusters()
    {
        var raw = new RawRecord().Info().Name("notes.txt", parent: 77).ResidentData(312).Seal();

        var rec = Parse(raw);

        Assert.Equal(312, rec.Size);
        Assert.Equal(0, rec.Alloc);
        Assert.False(rec.Flags.HasFlag(NodeFlags.NamedData));
        Assert.Equal(77, rec.Names[0].Parent);
        Assert.Equal("notes.txt", rec.NameText(raw, 0));
    }

    [Fact]
    public void Regular_file_takes_its_allocated_size()
    {
        var raw = new RawRecord().Info().Name("movie.mkv").Data(size: 9_000_000, alloc: 9_003_008).Seal();

        var rec = Parse(raw);

        Assert.Equal(9_000_000, rec.Size);
        Assert.Equal(9_003_008, rec.Alloc);
        Assert.False(rec.Flags.HasFlag(NodeFlags.NamedData));
    }

    [Theory]
    [InlineData(true, 8192)]
    [InlineData(false, 12288)]
    public void Named_data_preserves_the_main_size_and_counts_only_allocated_clusters(bool resident, long allocated)
    {
        var raw = new RawRecord().Info().Name("frame.bgra").Data(7000, 8192);
        var rec = Parse((resident ? raw.ResidentData(32, "Zone.Identifier") : raw.Data(900, 4096, "notes")).Seal());
        Assert.Equal(7000, rec.Size);
        Assert.Equal(allocated, rec.Alloc);
        Assert.Equal(NodeFlags.Exists | NodeFlags.NamedData, rec.Flags);
    }

    [Fact]
    public void Named_continuation_marks_the_base_without_repeating_sizes()
    {
        var rec = Parse(new RawRecord(baseRecord: 1234).Data(9000, 12288, "notes", startVcn: 2).Seal());
        Assert.Equal(1234, rec.BaseRecord);
        Assert.Equal(0, rec.Size);
        Assert.Equal(0, rec.Alloc);
        Assert.True(rec.Flags.HasFlag(NodeFlags.NamedData));
    }

    [Fact]
    public void Sparse_file_takes_only_the_really_allocated_part()
    {
        var raw = new RawRecord().Info().Name("disk.vhdx")
            .Data(size: 64_000_000, alloc: 64_000_000, attrFlags: 0x8000, reallyAllocated: 1_048_576).Seal();

        Assert.Equal(1_048_576, Parse(raw).Alloc);
    }

    [Fact]
    public void Compressed_by_system_file_is_measured_by_its_hidden_stream()
    {
        var raw = new RawRecord().Info().Name("frames.bgra")
            .Data(size: 50_000_000, alloc: 50_003_968, attrFlags: 0x8000, reallyAllocated: 0)
            .Data(size: 7_000_000, alloc: 7_000_064, stream: "WofCompressedData")
            .Reparse(0x80000017).Seal();

        var rec = Parse(raw);

        Assert.Equal(50_000_000, rec.Size);
        Assert.Equal(7_000_064, rec.Alloc);
        Assert.True(rec.Flags.HasFlag(NodeFlags.Wof));
        Assert.False(rec.Flags.HasFlag(NodeFlags.Reparse));
    }

    [Fact]
    public void Junction_is_marked_so_nobody_walks_through_it()
    {
        var raw = new RawRecord(directory: true).Info().Name("Application Data").Reparse(0xA0000003).Seal();

        var rec = Parse(raw);

        Assert.True(rec.Flags.HasFlag(NodeFlags.Directory));
        Assert.True(rec.Flags.HasFlag(NodeFlags.Reparse));
    }

    [Fact]
    public void Short_dos_name_is_not_a_second_link()
    {
        var raw = new RawRecord().Info()
            .Name("PROGRA~1", parent: 5, space: 2)
            .Name("Program Files", parent: 5, space: 1).Seal();

        var rec = Parse(raw);

        var name = Assert.Single(rec.Names);
        Assert.Equal("Program Files", rec.NameText(raw, 0));
        Assert.Equal(5, name.Parent);
    }

    [Fact]
    public void Second_real_name_is_a_hard_link()
    {
        var raw = new RawRecord().Info().Name("a.dll", parent: 40).Name("b.dll", parent: 41).Seal();

        Assert.Equal([40, 41], Parse(raw).Names.Select(n => n.Parent));
    }

    [Fact]
    public void Torn_sector_is_rejected()
    {
        var raw = new RawRecord().Info().Name("x").Data(4096, 4096).Seal();
        raw[1022] ^= 0xFF;

        Assert.False(new MftRecord().TryParse(raw));
    }

    [Fact]
    public void Deleted_record_is_skipped()
    {
        var raw = new RawRecord(inUse: false).Info().Name("ghost").Seal();

        Assert.False(new MftRecord().TryParse(raw));
    }

    [Fact]
    public void Extension_record_points_to_its_base_and_continuation_does_not_repeat_size()
    {
        var raw = new RawRecord(baseRecord: 1234).Data(size: 500, alloc: 4096, startVcn: 16).Seal();

        var rec = Parse(raw);

        Assert.Equal(1234, rec.BaseRecord);
        Assert.Equal(0, rec.Alloc);
    }

    [Fact]
    public void Times_come_from_standard_information()
    {
        var written = new DateTime(2026, 11, 22, 10, 0, 0, DateTimeKind.Utc);
        var raw = new RawRecord().Info(modified: written).Name("x").Seal();

        Assert.Equal(written, UnixTime.ToDate(Parse(raw).Modified));
    }

    static MftRecord Parse(byte[] raw)
    {
        var rec = new MftRecord();
        Assert.True(rec.TryParse(raw));
        return rec;
    }

    /// Собирает настоящую FILE-запись байт за байтом, как она лежит на диске.
    sealed class RawRecord
    {
        readonly byte[] _b = new byte[1024];
        int _at = 56;

        public RawRecord(bool inUse = true, bool directory = false, long baseRecord = 0)
        {
            "FILE"u8.CopyTo(_b);
            U16(0x04, 48);
            U16(0x06, 3);
            U16(0x14, 56);
            U16(0x16, (ushort)((inUse ? 1 : 0) | (directory ? 2 : 0)));
            U64(0x20, baseRecord == 0 ? 0 : baseRecord | (3L << 48));
        }

        public RawRecord Info(DateTime? modified = null)
        {
            var ft = (modified ?? new DateTime(2026, 5, 5, 0, 0, 0, DateTimeKind.Utc)).ToFileTimeUtc();
            var body = new byte[72];
            for (var i = 0; i < 4; i++) BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(i * 8), ft);
            return Resident(0x10, body);
        }

        public RawRecord Name(string name, int parent = 5, byte space = 1)
        {
            var body = new byte[66 + name.Length * 2];
            BinaryPrimitives.WriteInt64LittleEndian(body, (uint)parent | (7L << 48));
            body[64] = (byte)name.Length;
            body[65] = space;
            Encoding.Unicode.GetBytes(name).CopyTo(body, 66);
            return Resident(0x30, body);
        }

        public RawRecord ResidentData(int size, string stream = "") => Resident(0x80, new byte[size], stream);

        public RawRecord Reparse(uint tag)
        {
            var body = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(body, tag);
            return Resident(0xC0, body);
        }

        public RawRecord Data(long size, long alloc, string stream = "", ushort attrFlags = 0, long reallyAllocated = 0, long startVcn = 0)
        {
            var header = (attrFlags & 0x8001) != 0 ? 72 : 64;
            var runs = header + stream.Length * 2;
            var len = Align(runs + 8);
            Attr(0x80, len, nonResident: 1, (byte)stream.Length, (ushort)header, attrFlags);
            U64(_at + 0x10, startVcn);
            U16(_at + 0x20, (ushort)runs);
            U64(_at + 0x28, alloc);
            U64(_at + 0x30, size);
            U64(_at + 0x38, size);
            if (header == 72) U64(_at + 0x40, reallyAllocated);
            Encoding.Unicode.GetBytes(stream).CopyTo(_b, _at + header);
            _at += len;
            return this;
        }

        public byte[] Seal()
        {
            U32(_at, 0xFFFFFFFF);
            U32(0x18, (uint)(_at + 8));
            const ushort usn = 0x0042;
            U16(48, usn);
            foreach (var (slot, end) in new[] { (50, 510), (52, 1022) })
            {
                _b[slot] = _b[end];
                _b[slot + 1] = _b[end + 1];
                U16(end, usn);
            }
            return _b;
        }

        RawRecord Resident(uint type, byte[] body, string stream = "")
        {
            var offset = Align(24 + stream.Length * 2);
            var len = Align(offset + body.Length);
            Attr(type, len, 0, (byte)stream.Length, 24, 0);
            U32(_at + 0x10, (uint)body.Length);
            U16(_at + 0x14, (ushort)offset);
            Encoding.Unicode.GetBytes(stream).CopyTo(_b, _at + 24);
            body.CopyTo(_b, _at + offset);
            _at += len;
            return this;
        }

        void Attr(uint type, int len, byte nonResident, byte nameLen, ushort nameAt, ushort flags)
        {
            U32(_at, type);
            U32(_at + 4, (uint)len);
            _b[_at + 8] = nonResident;
            _b[_at + 9] = nameLen;
            U16(_at + 10, nameAt);
            U16(_at + 12, flags);
        }

        static int Align(int n) => (n + 7) & ~7;
        void U16(int at, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(_b.AsSpan(at), v);
        void U32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(_b.AsSpan(at), v);
        void U64(int at, long v) => BinaryPrimitives.WriteInt64LittleEndian(_b.AsSpan(at), v);
    }
}
