using Gargantua.Core.Junk;
using Gargantua.Core.Junk.Detectors;
using static Gargantua.Tests.Junk.FindingAsserts;

namespace Gargantua.Tests.Junk;

public class MirrorTreesTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cancellation_is_observed_even_when_no_files_match(bool trees)
    {
        var scene = new Scene();
        for (int i = 0; i < 2048; i++) scene.File($@"D:\files\{i}.txt", i + 1);
        var x = scene.Build();
        using var stop = new CancellationTokenSource();
        var context = new ScanContext(x.Volumes, x.Facts, stop.Token);
        IDetector detector = trees ? new MirrorTrees() : new DuplicateFiles();
        using var it = detector.Detect(context).GetEnumerator();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => it.MoveNext());
    }

    static Scene Pair() => new Scene()
        .File(@"D:\live\p1\a.bin", 300 * MB, days: 50).File(@"D:\live\p1\b.bin", 200 * MB, days: 51)
        .File(@"D:\live\p2\fresh.bin", 10 * MB, days: 1)
        .File(@"D:\old\p1\a.bin", 300 * MB, days: 50).File(@"D:\old\p1\b.bin", 200 * MB, days: 51);

    [Fact]
    public void Stale_copy_is_offered_and_points_to_the_living_twin()
    {
        var f = Assert.Single(Pair().Run(new MirrorTrees()));

        Assert.Equal([@"D:\old\p1"], f.Paths());
        Assert.Equal(@"D:\live\p1", f.Targets[0].Twin);
        Assert.Equal(500 * MB, f.Bytes);
        Assert.Equal(Method.Quarantine, f.Method);
    }

    [Fact]
    public void Files_that_exist_only_in_the_copy_are_never_taken()
    {
        var f = Assert.Single(Pair().File(@"D:\old\p1\unique.txt", 5 * MB, days: 60).Run(new MirrorTrees()));

        Assert.Equal([@"D:\old\p1\a.bin", @"D:\old\p1\b.bin"], f.Paths());
    }

    [Fact]
    public void Same_names_and_sizes_with_other_dates_are_not_twins() =>
        Assert.Empty(new Scene()
            .File(@"D:\v1\p\a.bin", 300 * MB, days: 50).File(@"D:\v1\p\b.bin", 1 * MB, days: 50)
            .File(@"D:\v2\p\a.bin", 300 * MB, days: 20).File(@"D:\v2\p\b.bin", 1 * MB, days: 20)
            .Run(new MirrorTrees()));

    [Fact]
    public void Hardlinked_trees_free_nothing_and_are_not_offered() =>
        Assert.Empty(new Scene()
            .File(@"E:\a\p\m1.gguf", 9 * GB).File(@"E:\a\p\m2.gguf", 9 * GB)
            .Link(@"E:\b\p\m1.gguf", @"E:\a\p\m1.gguf").Link(@"E:\b\p\m2.gguf", @"E:\a\p\m2.gguf")
            .Run(new MirrorTrees()));

    [Fact]
    public void Of_three_copies_at_least_one_always_survives()
    {
        var scene = new Scene();
        foreach (var root in new[] { "one", "two", "three" })
            scene.File($@"D:\{root}\p\a.bin", 300 * MB, days: 50).File($@"D:\{root}\p\b.bin", 200 * MB, days: 50);

        var found = scene.Run(new MirrorTrees());

        var gone = found.SelectMany(f => f.Paths()).Select(p => p.Split('\\')[1]).ToHashSet();
        var kept = found.SelectMany(f => f.Targets).Select(t => t.Twin!.Split('\\')[1]).ToHashSet();
        Assert.Equal(2, gone.Count);
        Assert.Empty(gone.Intersect(kept));
    }

    [Fact]
    public void Copy_on_another_disk_may_be_a_backup_and_is_not_preselected()
    {
        var f = Assert.Single(new Scene()
            .File(@"C:\work\p\a.bin", 300 * MB, days: 50).File(@"C:\work\p\b.bin", 200 * MB, days: 5)
            .File(@"D:\arch\p\a.bin", 300 * MB, days: 50).File(@"D:\arch\p\c.bin", 200 * MB, days: 90)
            .File(@"C:\work\p\s\1.bin", 200 * MB, days: 50).File(@"C:\work\p\s\2.bin", 200 * MB, days: 50)
            .File(@"D:\arch\p\s\1.bin", 200 * MB, days: 50).File(@"D:\arch\p\s\2.bin", 200 * MB, days: 50)
            .Run(new MirrorTrees()));

        Assert.False(f.Selected);
        Assert.All(f.Paths(), p => Assert.StartsWith(@"D:\", p));
    }

    [Fact]
    public void Program_folders_are_none_of_our_business() =>
        Assert.Empty(new Scene()
            .File(@"C:\Program Files\A\p\a.bin", 300 * MB).File(@"C:\Program Files\A\p\b.bin", 300 * MB)
            .File(@"C:\Program Files\B\p\a.bin", 300 * MB).File(@"C:\Program Files\B\p\b.bin", 300 * MB)
            .Run(new MirrorTrees()));
}

public class DuplicateFilesTests
{
    [Fact]
    public void Cancellation_during_fingerprinting_skips_the_remaining_files()
    {
        using var stop = new CancellationTokenSource();
        int reads = 0;
        var x = Same(@"D:\a\one.zip", @"D:\b\two.zip").File(@"D:\c\three.zip", 3 * GB).Build();
        var context = new ScanContext(x.Volumes, x.Facts with
        {
            Fingerprint = _ => { reads++; stop.Cancel(); return null; }
        }, stop.Token);
        Assert.Throws<OperationCanceledException>(() => new DuplicateFiles().Detect(context).ToArray());
        Assert.Equal(1, reads);
    }

    static Scene Same(string a, string b) => new Scene()
        .With(x => x with { Fingerprint = p => p.Contains("other") ? 2UL : 1UL })
        .File(a, 3 * GB, days: 20).File(b, 3 * GB, days: 18);

    [Fact]
    public void Copy_in_downloads_goes_the_sorted_one_stays()
    {
        var f = Assert.Single(Same(@"C:\Users\me\Downloads\lab.zip", @"D:\uni\sem5\lab.zip").Run(new DuplicateFiles()));

        Assert.Equal([@"C:\Users\me\Downloads\lab.zip"], f.Paths());
        Assert.Equal(@"D:\uni\sem5\lab.zip", f.Targets[0].Twin);
        Assert.True(f.Selected);
    }

    [Fact]
    public void Same_size_with_different_content_is_not_a_duplicate() =>
        Assert.Empty(Same(@"C:\Users\me\Downloads\lab.zip", @"D:\uni\other.zip").Run(new DuplicateFiles()));

    [Fact]
    public void Two_equally_sorted_copies_wait_for_a_human() =>
        Assert.False(Assert.Single(Same(@"D:\a\lab.zip", @"D:\b\lab.zip").Run(new DuplicateFiles())).Selected);

    [Fact]
    public void Hardlinks_are_one_file() =>
        Assert.Empty(new Scene().With(x => x with { Fingerprint = _ => 1 })
            .File(@"E:\a\m.gguf", 9 * GB).Link(@"E:\b\m.gguf", @"E:\a\m.gguf").Run(new DuplicateFiles()));
}

public class UnpackedArchivesTests
{
    [Fact]
    public void Archive_outside_downloads_is_verified_only_after_a_decision()
    {
        var f = Assert.Single(new Scene()
            .Zip(@"D:\pack\album.zip", 400 * MB, 30, new("album/", 0), new("album/1.wav", 300 * MB), new("album/2.wav", 200 * MB))
            .File(@"D:\pack\album\1.wav", 300 * MB, days: 400, bornDays: 29).File(@"D:\pack\album\2.wav", 200 * MB, days: 400, bornDays: 29)
            .Run(new UnpackedArchives()));

        Assert.Equal([@"D:\pack\album.zip"], f.Paths());
        Assert.False(f.Selected);
        Assert.Equal(Method.Quarantine, f.Method);
        Assert.Equal(2, f.Targets[0].Unpacked?.Length);
    }

    [Fact]
    public void Archive_unpacked_only_partly_stays() =>
        Assert.Empty(new Scene()
            .Zip(@"D:\pack\album.zip", 400 * MB, 30, new("1.wav", 300 * MB), new("2.wav", 200 * MB))
            .File(@"D:\pack\album\1.wav", 300 * MB)
            .Run(new UnpackedArchives()));

    [Fact]
    public void Archive_of_unknown_format_is_judged_by_folder_size_and_waits_for_a_human()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\pack\game.7z", 400 * MB, days: 30)
            .File(@"D:\pack\game\data.bin", 900 * MB, days: 90, bornDays: 29)
            .Run(new UnpackedArchives()));

        Assert.False(f.Selected);
    }
}
