namespace Gargantua.Core.Volume;

/// Собирает индекс из перечисленных путей: для папок вне NTFS и для проверки детекторов без настоящего диска.
public sealed class IndexBuilder(char drive, long totalBytes = 1_000_000_000_000, long freeBytes = 100_000_000_000)
{
    static readonly DateTime Default = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    sealed record Entry(int Parent, string Name, long Size, long Alloc, DateTime Modified, DateTime Created, DateTime Accessed, NodeFlags Flags);

    readonly List<Entry> _nodes = [];
    readonly Dictionary<string, int> _ids = new(StringComparer.OrdinalIgnoreCase) { [""] = VolumeIndex.RootId };
    readonly List<(int Target, int Parent, string Name)> _links = [];

    public IndexBuilder File(string path, long size, DateTime? modified = null, DateTime? created = null,
        DateTime? accessed = null, long? alloc = null, NodeFlags flags = NodeFlags.None)
    {
        Add(path, size, alloc ?? (size + 4095) / 4096 * 4096, modified, created, accessed, flags);
        return this;
    }

    public IndexBuilder Dir(string path, DateTime? modified = null, DateTime? created = null, NodeFlags flags = NodeFlags.None)
    {
        Add(path, 0, 0, modified, created, null, flags | NodeFlags.Directory);
        return this;
    }

    public IndexBuilder Link(string path, string existing)
    {
        _links.Add((_ids[existing], ParentOf(path), System.IO.Path.GetFileName(path)));
        return this;
    }

    public VolumeIndex Build()
    {
        var store = new NodeStore(VolumeIndex.RootId + 1 + _nodes.Count, 4096);
        var names = store.Names.NewWriter();
        store.Flags[VolumeIndex.RootId] = NodeFlags.Exists | NodeFlags.Directory;
        store.Parent[VolumeIndex.RootId] = VolumeIndex.RootId;
        store.Name[VolumeIndex.RootId] = names.Add(".");
        for (var i = 0; i < _nodes.Count; i++)
        {
            var (id, n) = (VolumeIndex.RootId + 1 + i, _nodes[i]);
            store.Parent[id] = n.Parent;
            store.Name[id] = names.Add(n.Name);
            store.Size[id] = n.Size;
            store.Clusters[id] = store.ToClusters(n.Alloc);
            store.Modified[id] = UnixTime.FromDate(n.Modified);
            store.Created[id] = UnixTime.FromDate(n.Created);
            store.Accessed[id] = UnixTime.FromDate(n.Accessed);
            store.Flags[id] = n.Flags | NodeFlags.Exists;
            store.Links[id] = 1;
        }
        foreach (var (target, parent, name) in _links)
        {
            store.Aliases.Add(new(target, parent, names.Add(name)));
            store.Links[target]++;
        }
        return new VolumeIndex(drive, store, totalBytes, freeBytes);
    }

    int Add(string path, long size, long alloc, DateTime? modified, DateTime? created, DateTime? accessed, NodeFlags flags)
    {
        var m = modified ?? Default;
        var id = VolumeIndex.RootId + 1;
        var parent = ParentOf(path, created ?? m);
        id += _nodes.Count;
        _nodes.Add(new(parent, System.IO.Path.GetFileName(path), size, alloc, m, created ?? m, accessed ?? m, flags));
        _ids[path] = id;
        return id;
    }

    /// Недостающие папки появляются вместе со своим первым файлом, как на настоящем диске.
    int ParentOf(string path, DateTime? born = null)
    {
        var dir = System.IO.Path.GetDirectoryName(path) ?? "";
        return _ids.TryGetValue(dir, out var id) ? id : Add(dir, 0, 0, born, born, null, NodeFlags.Directory);
    }
}
