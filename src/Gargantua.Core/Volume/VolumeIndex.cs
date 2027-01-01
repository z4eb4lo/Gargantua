using System.Runtime.InteropServices;
using System.Text;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Volume;

/// Весь том в памяти. Узел = номер FILE-записи; лишние жёсткие ссылки получают номера после последней записи.
/// Для папок Size, Alloc, Files, Modified и Accessed дают итоги по всему поддереву.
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
    internal uint Serial { get; init; }
#if WINDOWS
    internal ulong Reference(int id) => ((ulong)_s.Sequence[Target(id)] << 48) | (uint)Target(id);
#else
    // На Linux номер записи = inode: настоящий номер объекта на томе.
    internal ulong Reference(int id) => _s.Inode[Target(id)];
#endif
    internal long Changed(int id) => _s.Changed[Target(id)];
    public int Root => RootId;
    public long TotalBytes { get; }
    public long FreeBytes { get; }
    public int ClusterSize => _s.ClusterSize;
    public int DirCount { get; private set; }

    /// Верхняя граница номеров узлов вместе с дополнительными ссылками.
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
        var parts = new Stack<string>();
        for (var at = id; at != RootId && parts.Count < 512; at = Parent(at)) parts.Push(Name(at));
#if WINDOWS
        return $@"{Drive}:\{string.Join('\\', parts)}";
#else
        // Внутренняя модель — «C:\usr\bin», наружу на Linux отдаём POSIX-путь тома.
        if (id == RootId) return Mounts.RootOf(Drive);
        return Mounts.RootOf(Drive).TrimEnd('/') + "/" + string.Join('/', parts);
#endif
    }

    public int Find(string path)
    {
#if WINDOWS
        if (path.Length < 2 || path[1] != ':' || char.ToUpperInvariant(path[0]) != Drive) return -1;
        var rest = path[2..];
#else
        var root = Mounts.RootOf(Drive);
        var rest = path.Length >= 2 && path[1] == ':' && char.ToUpperInvariant(path[0]) == Drive ? path[2..]
            : root == "/" && path.StartsWith('/') ? path[1..]
            : path.StartsWith(root, StringComparison.Ordinal) ? path[root.TrimEnd('/').Length..]
            : null;
        if (rest is null) return -1;
#endif
        var at = RootId;
        foreach (var part in rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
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
        // ASCII-имя совпадает по длине в байтах, так отсекается почти всё без создания строк.
        if (raw.Length < name.Length || raw.Length > name.Length * 3) return false;
        return Encoding.UTF8.GetString(raw).Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    public ChildList Children(int dir) => new(this, IsDir(dir) ? _firstChild[Target(dir)] : 0);

    /// Все потомки папки без неё самой. По ссылкам не ходит: у них в $MFT нет своих детей.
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
        // Обратный порядок, чтобы списки детей шли по возрастанию номеров.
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
        // Сначала обход сверху вниз, затем сложение в обратном порядке: рекурсии нет, глубина не важна.
        var order = new List<int>(1 << 16) { RootId };
        for (var i = 0; i < order.Count; i++)
            foreach (var c in Children(order[i]))
                if (c < _s.Records && IsDir(c)) order.Add(c);
        DirCount = order.Count;

        // Файл с датой из будущего (сбитые часы, распакованный архив) не должен вечно омолаживать папку.
        var horizon = UnixTime.FromDate(DateTime.UtcNow.AddDays(1));
        uint Sane(uint time, uint fallback) => time <= horizon ? time : fallback <= horizon ? fallback : 0;

        var flags = _s.Flags;
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var dir = order[i];
            long size = 0, clusters = 0;
            var files = 0;
            uint modified = 0, accessed = 0;
            foreach (var c in Children(dir))
            {
                if (c >= _s.Records) continue; // вторая ссылка на уже посчитанный файл
                size += _s.Size[c];
                clusters += _s.Clusters[c];
                files += (flags[c] & NodeFlags.Directory) != 0 ? _files[c] : 1;
                modified = Math.Max(modified, Sane(_s.Modified[c], _s.Created[c]));
                accessed = Math.Max(accessed, Sane(_s.Accessed[c], 0));
            }
            _s.Size[dir] = size;
            _s.Clusters[dir] = (uint)Math.Min(clusters, uint.MaxValue);
            _files[dir] = files;
            // У пустой папки нет файлов, по которым судить о свежести: оставляем её собственные даты.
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

/// Плоские массивы по номеру записи. Заполняются параллельно: каждую запись пишет ровно один поток.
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
    public readonly ulong[] Inode = new ulong[records];
    public readonly ushort[] Sequence = new ushort[records];
    public readonly long[] Changed = new long[records];
    public readonly NamePool Names = new();
    public readonly List<Alias> Aliases = [];

    public uint ToClusters(long bytes) => (uint)Math.Min((bytes + ClusterSize - 1) / ClusterSize, uint.MaxValue);
}
