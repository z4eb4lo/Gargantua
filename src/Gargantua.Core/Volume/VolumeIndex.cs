using System.Runtime.InteropServices;
using System.Text;

namespace Gargantua.Core.Volume;

/// Р’РµСЃСЊ С‚РѕРј РІ РїР°РјСЏС‚Рё. РЈР·РµР» = РЅРѕРјРµСЂ FILE-Р·Р°РїРёСЃРё; Р»РёС€РЅРёРµ Р¶С‘СЃС‚РєРёРµ СЃСЃС‹Р»РєРё РїРѕР»СѓС‡Р°СЋС‚ РЅРѕРјРµСЂР° РїРѕСЃР»Рµ РїРѕСЃР»РµРґРЅРµР№ Р·Р°РїРёСЃРё.
/// Р”Р»СЏ РїР°РїРѕРє Size, Alloc, Files, Modified Рё Accessed РґР°СЋС‚ РёС‚РѕРіРё РїРѕ РІСЃРµРјСѓ РїРѕРґРґРµСЂРµРІСѓ.
public sealed class VolumeIndex
{
    public const int RootId = 5;

    readonly NodeStore _s;
    /// Номера детей хранятся сдвинутыми на единицу: ноль значит «нет», а узел 0 существует, это сам $MFT.
    readonly int[] _firstChild, _nextSibling, _files;

    internal VolumeIndex(char drive, NodeStore store, long totalBytes, long freeBytes)
    {
        Drive = char.ToUpperInvariant(drive);
        _s = store;
        TotalBytes = totalBytes;
        FreeBytes = freeBytes;
        _firstChild = new int[store.Records];
        _nextSibling = new int[store.Records + store.Aliases.Count];
        _files = new int[store.Records];
        LinkChildren();
        SumUp();
    }

    public char Drive { get; }
    public int Root => RootId;
    public long TotalBytes { get; }
    public long FreeBytes { get; }
    public int ClusterSize => _s.ClusterSize;
    public int DirCount { get; private set; }

    /// Р’РµСЂС…РЅСЏСЏ РіСЂР°РЅРёС†Р° РЅРѕРјРµСЂРѕРІ СѓР·Р»РѕРІ РІРјРµСЃС‚Рµ СЃ РґРѕРїРѕР»РЅРёС‚РµР»СЊРЅС‹РјРё СЃСЃС‹Р»РєР°РјРё.
    public int Limit => _s.Records + _s.Aliases.Count;

    public int Target(int id) => id < _s.Records ? id : _s.Aliases[id - _s.Records].Target;
    public bool IsAlias(int id) => id >= _s.Records;
    public NodeFlags Flags(int id) => _s.Flags[Target(id)];
    public bool Exists(int id) => id >= 0 && id < Limit && (Flags(id) & NodeFlags.Exists) != 0;
    public bool IsDir(int id) => (Flags(id) & NodeFlags.Directory) != 0;
    public bool IsLink(int id) => (Flags(id) & NodeFlags.Reparse) != 0;
    public int Parent(int id) => id < _s.Records ? _s.Parent[id] : _s.Aliases[id - _s.Records].Parent;
    public long Size(int id) => _s.Size[Target(id)];
    public long Alloc(int id) => (long)_s.Clusters[Target(id)] * _s.ClusterSize;
    public int Files(int id) => IsDir(id) ? _files[Target(id)] : 1;
    public int Links(int id) => _s.Links[Target(id)];
    public uint ModifiedUnix(int id) => _s.Modified[Target(id)];
    public DateTime Modified(int id) => UnixTime.ToDate(_s.Modified[Target(id)]);
    public DateTime Accessed(int id) => UnixTime.ToDate(_s.Accessed[Target(id)]);
    public DateTime Created(int id) => UnixTime.ToDate(_s.Created[Target(id)]);

    public ReadOnlySpan<byte> NameUtf8(int id) =>
        _s.Names.Get(id < _s.Records ? _s.Name[id] : _s.Aliases[id - _s.Records].Name);

    public string Name(int id) => id == RootId ? $"{Drive}:" : Encoding.UTF8.GetString(NameUtf8(id));

    public string PathOf(int id)
    {
        if (id == RootId) return $@"{Drive}:\";
        var parts = new Stack<string>();
        for (var at = id; at != RootId && parts.Count < 512; at = Parent(at)) parts.Push(Name(at));
        return $@"{Drive}:\{string.Join('\\', parts)}";
    }

    public int Find(string path)
    {
        if (path.Length < 2 || path[1] != ':' || char.ToUpperInvariant(path[0]) != Drive) return -1;
        var at = RootId;
        foreach (var part in path[2..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            if ((at = Child(at, part)) < 0) return -1;
        return at;
    }

    public int Child(int dir, string name)
    {
        if (!IsDir(dir)) return -1;
        foreach (var c in Children(dir))
            if (NameIs(c, name)) return c;
        return -1;
    }

    public bool NameIs(int id, string name)
    {
        var raw = NameUtf8(id);
        // ASCII-РёРјСЏ СЃРѕРІРїР°РґР°РµС‚ РїРѕ РґР»РёРЅРµ РІ Р±Р°Р№С‚Р°С…, С‚Р°Рє РѕС‚СЃРµРєР°РµС‚СЃСЏ РїРѕС‡С‚Рё РІСЃС‘ Р±РµР· СЃРѕР·РґР°РЅРёСЏ СЃС‚СЂРѕРє.
        if (raw.Length < name.Length || raw.Length > name.Length * 3) return false;
        return Encoding.UTF8.GetString(raw).Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    public ChildList Children(int dir) => new(this, IsDir(dir) ? _firstChild[Target(dir)] : 0);

    /// Р’СЃРµ РїРѕС‚РѕРјРєРё РїР°РїРєРё Р±РµР· РЅРµС‘ СЃР°РјРѕР№. РџРѕ СЃСЃС‹Р»РєР°Рј РЅРµ С…РѕРґРёС‚: Сѓ РЅРёС… РІ $MFT РЅРµС‚ СЃРІРѕРёС… РґРµС‚РµР№.
    public IEnumerable<int> Walk(int dir)
    {
        var stack = new Stack<int>();
        stack.Push(dir);
        while (stack.Count > 0)
            foreach (var c in Children(stack.Pop()))
            {
                yield return c;
                if (IsDir(c)) stack.Push(c);
            }
    }

    public IEnumerable<int> Dirs()
    {
        for (var id = RootId; id < _s.Records; id++)
            if ((_s.Flags[id] & (NodeFlags.Exists | NodeFlags.Directory)) == (NodeFlags.Exists | NodeFlags.Directory) && _s.Name[id] != 0)
                yield return id;
    }

    public IEnumerable<int> AllFiles()
    {
        for (var id = 0; id < _s.Records; id++)
            if ((_s.Flags[id] & (NodeFlags.Exists | NodeFlags.Directory)) == NodeFlags.Exists && _s.Name[id] != 0)
                yield return id;
    }

    public IEnumerable<int> DirsNamed(string name) => Dirs().Where(id => NameIs(id, name));

    public bool IsInside(int id, int dir)
    {
        for (var at = id; ; at = Parent(at))
        {
            if (at == dir) return true;
            if (at == RootId || Parent(at) == at) return false;
        }
    }

    void LinkChildren()
    {
        // РћР±СЂР°С‚РЅС‹Р№ РїРѕСЂСЏРґРѕРє, С‡С‚РѕР±С‹ СЃРїРёСЃРєРё РґРµС‚РµР№ С€Р»Рё РїРѕ РІРѕР·СЂР°СЃС‚Р°РЅРёСЋ РЅРѕРјРµСЂРѕРІ.
        for (var id = Limit - 1; id >= 0; id--)
        {
            if (id == RootId || !Exists(id) || (id < _s.Records && _s.Name[id] == 0)) continue;
            var p = Parent(id);
            if (p < 0 || p >= _s.Records || (_s.Flags[p] & NodeFlags.Directory) == 0) continue;
            _nextSibling[id] = _firstChild[p];
            _firstChild[p] = id + 1;
        }
    }

    void SumUp()
    {
        // РЎРЅР°С‡Р°Р»Р° РѕР±С…РѕРґ СЃРІРµСЂС…Сѓ РІРЅРёР·, Р·Р°С‚РµРј СЃР»РѕР¶РµРЅРёРµ РІ РѕР±СЂР°С‚РЅРѕРј РїРѕСЂСЏРґРєРµ: СЂРµРєСѓСЂСЃРёРё РЅРµС‚, РіР»СѓР±РёРЅР° РЅРµ РІР°Р¶РЅР°.
        var order = new List<int>(1 << 16) { RootId };
        for (var i = 0; i < order.Count; i++)
            foreach (var c in Children(order[i]))
                if (c < _s.Records && IsDir(c)) order.Add(c);
        DirCount = order.Count;

        var flags = _s.Flags;
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var dir = order[i];
            long size = 0, clusters = 0;
            var files = 0;
            uint modified = 0, accessed = 0;
            foreach (var c in Children(dir))
            {
                if (c >= _s.Records) continue; // РІС‚РѕСЂР°СЏ СЃСЃС‹Р»РєР° РЅР° СѓР¶Рµ РїРѕСЃС‡РёС‚Р°РЅРЅС‹Р№ С„Р°Р№Р»
                size += _s.Size[c];
                clusters += _s.Clusters[c];
                files += (flags[c] & NodeFlags.Directory) != 0 ? _files[c] : 1;
                modified = Math.Max(modified, _s.Modified[c]);
                accessed = Math.Max(accessed, _s.Accessed[c]);
            }
            _s.Size[dir] = size;
            _s.Clusters[dir] = (uint)Math.Min(clusters, uint.MaxValue);
            _files[dir] = files;
            // РЈ РїСѓСЃС‚РѕР№ РїР°РїРєРё РЅРµС‚ С„Р°Р№Р»РѕРІ, РїРѕ РєРѕС‚РѕСЂС‹Рј СЃСѓРґРёС‚СЊ Рѕ СЃРІРµР¶РµСЃС‚Рё: РѕСЃС‚Р°РІР»СЏРµРј РµС‘ СЃРѕР±СЃС‚РІРµРЅРЅС‹Рµ РґР°С‚С‹.
            if (files > 0) (_s.Modified[dir], _s.Accessed[dir]) = (modified, accessed);
        }
    }

    public readonly struct ChildList(VolumeIndex owner, int first)
    {
        public Enumerator GetEnumerator() => new(owner, first);

        public int[] ToArray()
        {
            var list = new List<int>();
            foreach (var c in this) list.Add(c);
            return [.. list];
        }

        public struct Enumerator(VolumeIndex owner, int next)
        {
            int _next = next;
            public int Current { get; private set; }

            public bool MoveNext()
            {
                if (_next == 0) return false;
                Current = _next - 1;
                _next = owner._nextSibling[Current];
                return true;
            }
        }
    }
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct Alias(int Target, int Parent, uint Name);

/// РџР»РѕСЃРєРёРµ РјР°СЃСЃРёРІС‹ РїРѕ РЅРѕРјРµСЂСѓ Р·Р°РїРёСЃРё. Р—Р°РїРѕР»РЅСЏСЋС‚СЃСЏ РїР°СЂР°Р»Р»РµР»СЊРЅРѕ: РєР°Р¶РґСѓСЋ Р·Р°РїРёСЃСЊ РїРёС€РµС‚ СЂРѕРІРЅРѕ РѕРґРёРЅ РїРѕС‚РѕРє.
internal sealed class NodeStore(int records, int clusterSize)
{
    public readonly int Records = records;
    public readonly int ClusterSize = clusterSize;
    public readonly int[] Parent = new int[records];
    public readonly uint[] Name = new uint[records];
    public readonly long[] Size = new long[records];
    public readonly uint[] Clusters = new uint[records];
    public readonly uint[] Created = new uint[records], Modified = new uint[records], Accessed = new uint[records];
    public readonly NodeFlags[] Flags = new NodeFlags[records];
    public readonly ushort[] Links = new ushort[records];
    public readonly NamePool Names = new();
    public readonly List<Alias> Aliases = [];

    public uint ToClusters(long bytes) => (uint)Math.Min((bytes + ClusterSize - 1) / ClusterSize, uint.MaxValue);
}
