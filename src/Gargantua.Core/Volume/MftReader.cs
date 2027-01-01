using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Gargantua.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace Gargantua.Core.Volume;

/// Р§РёС‚Р°РµС‚ $MFT С‚РѕРјР° РЅР°РїСЂСЏРјСѓСЋ, РјРёРЅСѓСЏ С„Р°Р№Р»РѕРІСѓСЋ СЃРёСЃС‚РµРјСѓ: РјРёР»Р»РёРѕРЅС‹ С„Р°Р№Р»РѕРІ Р·Р° СЃРµРєСѓРЅРґС‹ РІРјРµСЃС‚Рѕ РјРёРЅСѓС‚ РѕР±С…РѕРґР° РїР°РїРѕРє.
public static unsafe class MftReader
{
    const uint FsctlVolumeData = 0x00090064, FsctlRetrievalPointers = 0x00090073;
    const int BlockSize = 4 << 20;
    /// РЎР»СѓР¶РµР±РЅС‹Р№ С„Р°Р№Р» $BadClus РѕР±СЉСЏРІР»СЏРµС‚ СЂР°Р·РјРµСЂ РІСЃРµРіРѕ С‚РѕРјР°, РјРµСЃС‚Р° РЅРµ Р·Р°РЅРёРјР°СЏ.
    const int BadClusters = 8;

    [StructLayout(LayoutKind.Sequential)]
    struct VolumeData
    {
        public long Serial, Sectors, TotalClusters, FreeClusters, Reserved;
        public int BytesPerSector, BytesPerCluster, BytesPerRecord, ClustersPerRecord;
        public long MftBytes, MftLcn, Mft2Lcn, ZoneStart, ZoneEnd;
    }

    /// Р—Р°РїРёСЃСЊ-РїСЂРѕРґРѕР»Р¶РµРЅРёРµ: Р°С‚СЂРёР±СѓС‚С‹ С„Р°Р№Р»Р°, РЅРµ РїРѕРјРµСЃС‚РёРІС€РёРµСЃСЏ РІ РѕСЃРЅРѕРІРЅСѓСЋ.
    sealed record Continuation(int Base, long Size, long Clusters, NodeFlags Flags, (int Parent, uint Name)[] Names);

    sealed class Block : IDisposable
    {
        public readonly byte* Data = (byte*)NativeMemory.AlignedAlloc(BlockSize, 4096);
        public int FirstRecord, Bytes;
        public void Dispose() => NativeMemory.AlignedFree(Data);
    }

    /// progress РїРѕР»СѓС‡Р°РµС‚ РґРѕР»СЋ РїСЂРѕС‡РёС‚Р°РЅРЅРѕРіРѕ Рё С‡РёСЃР»Рѕ СѓР¶Рµ РЅР°Р№РґРµРЅРЅС‹С… С„Р°Р№Р»РѕРІ.
    public static VolumeIndex Read(char drive, Action<double, long>? progress = null, CancellationToken stop = default)
    {
        using var volume = Kernel32.Open($@"\\.\{drive}:", Kernel32.GenericRead, Kernel32.NoBuffering | Kernel32.SequentialScan);
        var info = Describe(volume, drive);
        var records = (int)(info.MftBytes / info.BytesPerRecord);
        var store = new NodeStore(records, info.BytesPerCluster);
        var extents = Extents(drive);

        var workers = Math.Clamp(Environment.ProcessorCount - 2, 2, 10);
        var blocks = Enumerable.Range(0, workers * 2).Select(_ => new Block()).ToArray();
        using var free = new BlockingCollection<Block>();
        using var ready = new BlockingCollection<Block>();
        foreach (var b in blocks) free.Add(b);
        var continuations = new ConcurrentBag<List<Continuation>>();
        var aliases = new ConcurrentBag<List<Alias>>();
        var seen = 0L;

        try
        {
            var parsers = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
            {
                var more = new List<Continuation>();
                var extra = new List<Alias>();
                var record = new MftRecord();
                var names = store.Names.NewWriter();
                foreach (var b in ready.GetConsumingEnumerable())
                {
                    var files = 0;
                    for (var at = 0; at + info.BytesPerRecord <= b.Bytes; at += info.BytesPerRecord)
                    {
                        var raw = new Span<byte>(b.Data + at, info.BytesPerRecord);
                        if (!record.TryParse(raw)) continue;
                        Store(store, names, record, raw, b.FirstRecord + at / info.BytesPerRecord, more, extra);
                        if (record.BaseRecord == 0 && (record.Flags & NodeFlags.Directory) == 0) files++;
                    }
                    Interlocked.Add(ref seen, files);
                    free.Add(b);
                }
                continuations.Add(more);
                aliases.Add(extra);
            }, TaskCreationOptions.LongRunning)).ToArray();

            try { Pump(volume, info, extents, records, free, ready, progress is null ? null : share => progress(share, Interlocked.Read(ref seen)), stop); }
            finally { ready.CompleteAdding(); Task.WaitAll(parsers, CancellationToken.None); }
        }
        finally { foreach (var b in blocks) b.Dispose(); }

        foreach (var c in continuations.SelectMany(x => x)) Merge(store, c);
        foreach (var a in aliases.SelectMany(x => x)) store.Aliases.Add(a);

        return new VolumeIndex(drive, store, info.TotalClusters * info.BytesPerCluster, info.FreeClusters * info.BytesPerCluster)
            { Serial = (uint)info.Serial };
    }

    static VolumeData Describe(SafeFileHandle volume, char drive)
    {
        VolumeData info;
        if (!Kernel32.DeviceIoControl(volume, FsctlVolumeData, null, 0, &info, sizeof(VolumeData), out _, 0))
            throw new NotSupportedException($"{drive}: РЅРµ NTFS", new Win32Exception());
        return info;
    }

    /// Р—Р°РїСЂР°С€РёРІР°РµРј РѕРґРЅСѓ Р·Р°РїРёСЃСЊ: NTFS РІРѕР·РІСЂР°С‰Р°РµС‚ Р±Р»РёР¶Р°Р№С€РёР№ Р·Р°РЅСЏС‚С‹Р№ РЅРѕРјРµСЂ, РЅРµ РїСЂРµРІРѕСЃС…РѕРґСЏС‰РёР№ Р·Р°РїСЂРѕС€РµРЅРЅС‹Р№.
    /// РњРµРЅСЊС€РёР№ РЅРѕРјРµСЂ РёР»Рё РЅРѕРІРѕРµ РїРѕРєРѕР»РµРЅРёРµ РѕР·РЅР°С‡Р°СЋС‚, С‡С‚Рѕ РїСЂРµР¶РЅРµРіРѕ РѕР±СЉРµРєС‚Р° РЅР° РёСЃС…РѕРґРЅРѕРј С‚РѕРјРµ Р±РѕР»СЊС€Рµ РЅРµС‚.
    internal static bool ConfirmedAbsent(char drive, uint serial, ulong reference)
    {
        const uint fsctlGetNtfsFileRecord = 0x00090068;
        const ulong mask = 0xFFFF_FFFF_FFFF;
        var index = reference & mask;
        using var volume = Kernel32.Open($@"\\.\{drive}:", Kernel32.GenericRead);
        VolumeData info;
        if (!Kernel32.DeviceIoControl(volume, FsctlVolumeData, null, 0, &info, sizeof(VolumeData), out _, 0) ||
            (uint)info.Serial != serial || info.BytesPerRecord is < 512 or > 65536 || index < 16 ||
            (long)index >= info.MftBytes / info.BytesPerRecord || reference >> 48 == 0) return false;

        var data = new byte[16 + info.BytesPerRecord];
        fixed (byte* p = data)
        {
            if (!Kernel32.DeviceIoControl(volume, fsctlGetNtfsFileRecord, &index, sizeof(ulong), p, data.Length, out var read, 0) ||
                read < 12 + info.BytesPerRecord || BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8)) != info.BytesPerRecord) return false;
        }
        var found = BinaryPrimitives.ReadUInt64LittleEndian(data) & mask;
        var record = data.AsSpan(12, info.BytesPerRecord);
        // Р—Р°РїРёСЃСЊ РЅР° РёСЃС…РѕРґРЅРѕРј РЅРѕРјРµСЂРµ РѕСЃРІРѕР±РѕР¶РґРµРЅР° NTFS вЂ” РѕР±СЉРµРєС‚ СѓС€С‘Р»: СЃР»РѕС‚ РїСѓСЃС‚ РёР»Рё РїРµСЂРµРёСЃРїРѕР»СЊР·РѕРІР°РЅ.
        // Запись на исходном номере освобождена NTFS — объект ушёл: слот пуст или переиспользован.
        if (found < index || !record.StartsWith("FILE"u8) || (record[0x16] & 1) == 0) return true;
        var sequence = BinaryPrimitives.ReadUInt16LittleEndian(record[0x10..]);
        return sequence != 0 && sequence != reference >> 48;
    }

    static void Pump(SafeFileHandle volume, VolumeData info, List<(long Lcn, long Clusters)> extents, int records,
        BlockingCollection<Block> free, BlockingCollection<Block> ready, Action<double>? progress, CancellationToken stop)
    {
        var total = (long)records * info.BytesPerRecord;
        var done = 0L;
        foreach (var (lcn, clusters) in extents)
        {
            var offset = lcn * info.BytesPerCluster;
            var left = Math.Min(clusters * info.BytesPerCluster, total - done);
            while (left > 0)
            {
                stop.ThrowIfCancellationRequested();
                var block = free.Take(stop);
                // РҐРІРѕСЃС‚ РїРѕСЃР»РµРґРЅРµРіРѕ РєСѓСЃРєР° РѕРєСЂСѓРіР»СЏРµРј РґРѕ РєР»Р°СЃС‚РµСЂР°: РЅРµР±СѓС„РµСЂРёР·РѕРІР°РЅРЅРѕРµ С‡С‚РµРЅРёРµ С‚СЂРµР±СѓРµС‚ РІС‹СЂР°РІРЅРёРІР°РЅРёСЏ.
                var want = (int)Math.Min(BlockSize, (left + info.BytesPerCluster - 1) / info.BytesPerCluster * info.BytesPerCluster);
                var read = Kernel32.ReadAt(volume, block.Data, want, offset);
                if (read <= 0) { free.Add(block, CancellationToken.None); return; }
                block.Bytes = (int)Math.Min(read, left);
                block.FirstRecord = (int)(done / info.BytesPerRecord);
                ready.Add(block, CancellationToken.None);
                offset += read;
                done += block.Bytes;
                left -= block.Bytes;
                progress?.Invoke((double)done / total);
            }
        }
    }

    static void Store(NodeStore s, NamePool.Writer names, MftRecord r, ReadOnlySpan<byte> raw, int id,
        List<Continuation> more, List<Alias> extra)
    {
        if (id >= s.Records) return;
        if (r.BaseRecord != 0)
        {
            var own = new (int, uint)[r.Names.Count];
            for (var i = 0; i < own.Length; i++) own[i] = (r.Names[i].Parent, names.Add(r.NameSpan(raw, i)));
            more.Add(new(r.BaseRecord, r.Size, s.ToClusters(r.Alloc), r.Flags & ~(NodeFlags.Exists | NodeFlags.Directory), own));
            return;
        }
        s.Flags[id] = r.Flags;
        s.Sequence[id] = r.Sequence;
        s.Changed[id] = r.Changed;
        s.Size[id] = r.Size;
        s.Clusters[id] = id == BadClusters ? 0 : s.ToClusters(r.Alloc);
        (s.Created[id], s.Modified[id], s.Accessed[id]) = (r.Created, r.Modified, r.Accessed);
        for (var i = 0; i < r.Names.Count; i++)
        {
            var name = names.Add(r.NameSpan(raw, i));
            if (i == 0) (s.Parent[id], s.Name[id]) = (r.Names[i].Parent, name);
            else extra.Add(new(id, r.Names[i].Parent, name));
        }
        s.Links[id] = (ushort)r.Names.Count;
    }

    static void Merge(NodeStore s, Continuation c)
    {
        if ((uint)c.Base >= s.Records || (s.Flags[c.Base] & NodeFlags.Exists) == 0) return;
        s.Size[c.Base] += c.Size;
        s.Clusters[c.Base] += (uint)c.Clusters;
        s.Flags[c.Base] |= c.Flags;
        foreach (var (parent, name) in c.Names)
        {
            if (s.Name[c.Base] == 0) (s.Parent[c.Base], s.Name[c.Base]) = (parent, name);
            else s.Aliases.Add(new(c.Base, parent, name));
            s.Links[c.Base]++;
        }
    }

    /// Р“РґРµ РЅР° РґРёСЃРєРµ Р»РµР¶Р°С‚ РєСѓСЃРєРё СЃР°РјРѕРіРѕ $MFT.
    static List<(long Lcn, long Clusters)> Extents(char drive)
    {
        using var mft = Kernel32.Open($@"\\?\{drive}:\$MFT", Kernel32.FileReadAttributes, Kernel32.BackupSemantics);
        var result = new List<(long, long)>();
        var buffer = new byte[64 << 10];
        var start = 0L;
        fixed (byte* p = buffer)
            while (true)
            {
                var ok = Kernel32.DeviceIoControl(mft, FsctlRetrievalPointers, &start, sizeof(long), p, buffer.Length, out _, 0);
                const int moreData = 234;
                var code = ok ? 0 : Marshal.GetLastPInvokeError();
                if (!ok && code != moreData) throw new Win32Exception(code);
                var count = *(int*)p;
                var vcn = *(long*)(p + 8);
                for (var i = 0; i < count; i++)
                {
                    var next = *(long*)(p + 16 + i * 16);
                    result.Add((*(long*)(p + 24 + i * 16), next - vcn));
                    vcn = next;
                }
                if (ok) return result;
                start = vcn;
            }
    }
}

