using Gargantua.Core.Volume;

namespace Gargantua.Tests.Volume;

public class VolumeIndexTests
{
    static readonly DateTime Old = new(2026, 1, 10, 8, 0, 0, DateTimeKind.Utc);
    static readonly DateTime Fresh = new(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void Path_round_trips_with_cyrillic_and_ignores_case()
    {
        var ix = new IndexBuilder('D').File(@"ВУЗ\5семестр\Схема.zip", 10).Build();

        var id = ix.Find(@"d:\вуз\5СЕМЕСТР\схема.ZIP");

        Assert.Equal(@"D:\ВУЗ\5семестр\Схема.zip", ix.PathOf(id));
    }

    [Fact]
    public void Missing_path_is_not_found()
    {
        var ix = new IndexBuilder('D').File(@"a\b.txt", 10).Build();

        Assert.Equal(-1, ix.Find(@"D:\a\c.txt"));
        Assert.Equal(-1, ix.Find(@"D:\a\b.txt\deeper"));
        Assert.Equal(-1, ix.Find(@"E:\a\b.txt"));
    }

    [Fact]
    public void Root_is_addressable()
    {
        var ix = new IndexBuilder('D').File("a.txt", 10).Build();

        Assert.Equal(ix.Root, ix.Find(@"D:\"));
        Assert.Equal(@"D:\", ix.PathOf(ix.Root));
    }

    [Fact]
    public void File_dated_in_the_future_does_not_keep_its_folder_young()
    {
        var tomorrow = DateTime.UtcNow.AddYears(3);
        var ix = new IndexBuilder('D').File(@"proj\a.txt", 10, modified: Old).File(@"proj\broken-clock.txt", 10, modified: tomorrow, created: Fresh, accessed: tomorrow).Build();

        Assert.Equal(Fresh, ix.Modified(ix.Find(@"D:\proj")));
        Assert.Equal(Old, ix.Accessed(ix.Find(@"D:\proj")));
    }

    [Fact]
    public void Folder_totals_cover_the_whole_subtree()
    {
        var ix = new IndexBuilder('D')
            .File(@"proj\src\main.rs", 5000, modified: Fresh, alloc: 8192)
            .File(@"proj\readme.md", 100, modified: Old, alloc: 4096)
            .File(@"other\big.bin", 900_000, modified: Fresh, alloc: 901_120)
            .Build();

        var proj = ix.Find(@"D:\proj");

        Assert.Equal(5100, ix.Size(proj));
        Assert.Equal(12288, ix.Alloc(proj));
        Assert.Equal(2, ix.Files(proj));
        Assert.Equal(Fresh, ix.Modified(proj));
        Assert.Equal(913_408, ix.Alloc(ix.Root));
        Assert.Equal(3, ix.Files(ix.Root));
    }

    [Fact]
    public void Empty_folder_has_zero_totals()
    {
        var ix = new IndexBuilder('D').Dir("empty").File("x", 1).Build();

        var id = ix.Find(@"D:\empty");

        Assert.True(ix.IsDir(id));
        Assert.Equal(0, ix.Alloc(id));
        Assert.Equal(0, ix.Files(id));
    }

    [Fact]
    public void Walk_visits_every_descendant_once()
    {
        var ix = new IndexBuilder('D')
            .File(@"a\1", 1).File(@"a\b\2", 1).File(@"a\b\c\3", 1).File(@"z\4", 1)
            .Build();

        var names = ix.Walk(ix.Find(@"D:\a")).Select(ix.Name).Order().ToArray();

        Assert.Equal(["1", "2", "3", "b", "c"], names);
    }

    [Fact]
    public void Record_zero_is_a_normal_child_of_the_root()
    {
        // На настоящем томе запись 0 это сам $MFT, и лежит он в корне.
        var store = new NodeStore(7, 4096);
        var names = store.Names.NewWriter();
        void Put(int id, string name, NodeFlags flags, uint clusters) =>
            (store.Name[id], store.Parent[id], store.Flags[id], store.Clusters[id], store.Links[id]) = (names.Add(name), 5, flags | NodeFlags.Exists, clusters, 1);
        Put(0, "$MFT", NodeFlags.None, 100);
        Put(5, ".", NodeFlags.Directory, 0);
        Put(6, "a.txt", NodeFlags.None, 1);

        var ix = new VolumeIndex('C', store, 1, 1);

        Assert.Equal(["$MFT", "a.txt"], ix.Walk(ix.Root).Select(ix.Name).Order());
        Assert.Equal(101 * 4096, ix.Alloc(ix.Root));
    }

    [Fact]
    public void Folders_are_found_by_name_anywhere_on_the_volume()
    {
        var ix = new IndexBuilder('D')
            .File(@"one\Node_Modules\x.js", 1)
            .File(@"two\deep\node_modules\y.js", 1)
            .File(@"three\node_modules", 1)
            .Build();

        var found = ix.DirsNamed("node_modules").Select(ix.PathOf).Order().ToArray();

        Assert.Equal([@"D:\one\Node_Modules", @"D:\two\deep\node_modules"], found);
    }
}

public class ReclaimTests
{
    [Fact]
    public void Hardlinked_file_frees_space_only_when_every_name_goes()
    {
        var ix = new IndexBuilder('E')
            .File(@"text\model.gguf", 1_000_000, alloc: 1_003_520)
            .Link(@"smart\model.gguf", @"text\model.gguf")
            .File(@"text\readme.md", 10, alloc: 4096)
            .Build();
        var text = ix.Find(@"E:\text");
        var smart = ix.Find(@"E:\smart");

        Assert.Equal(4096, Reclaim.Of(ix, [text]));
        Assert.Equal(0, Reclaim.Of(ix, [smart]));
        Assert.Equal(1_003_520 + 4096, Reclaim.Of(ix, [text, smart]));
    }

    [Fact]
    public void Nested_roots_are_not_counted_twice()
    {
        var ix = new IndexBuilder('E').File(@"a\b\f", 10, alloc: 4096).Build();

        Assert.Equal(4096, Reclaim.Of(ix, [ix.Find(@"E:\a"), ix.Find(@"E:\a\b"), ix.Find(@"E:\a\b\f")]));
    }

    [Fact]
    public void Volume_total_counts_a_hardlinked_file_once()
    {
        var ix = new IndexBuilder('E')
            .File(@"a\f", 10, alloc: 4096)
            .Link(@"b\f", @"a\f")
            .Build();

        Assert.Equal(4096, ix.Alloc(ix.Root));
    }
}
