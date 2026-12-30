using Gargantua.Core.Junk;
using Gargantua.Core.Junk.Detectors;
using Gargantua.Core.Volume;
using static Gargantua.Tests.Junk.FindingAsserts;

namespace Gargantua.Tests.Junk;

public class AppCachesTests
{
    const string Local = @"C:\Users\me\AppData\Local", Roaming = @"C:\Users\me\AppData\Roaming";

    [Fact]
    public void Browser_cache_is_recognised_by_its_structure_and_named_after_the_app()
    {
        var f = Assert.Single(new Scene()
            .File($@"{Local}\Google\Chrome\User Data\Default\Cache\Cache_Data\data_3", 400 * MB)
            .File($@"{Local}\Google\Chrome\User Data\Default\Code Cache\js\index", 60 * MB)
            .File($@"{Local}\Google\Chrome\User Data\Default\Service Worker\CacheStorage\x\y", 90 * MB)
            .File($@"{Local}\Google\Chrome\User Data\Default\History", 50 * MB)
            .Run(new AppCaches()));

        Assert.Contains("Chrome", f.Title);
        Assert.Equal(460 * MB, f.Bytes);
        Assert.DoesNotContain(f.Paths(), p => p.Contains("CacheStorage"));
        Assert.DoesNotContain(f.Paths(), p => p.EndsWith("History"));
    }

    [Fact]
    public void Caches_of_open_browsers_are_not_preselected()
    {
        var f = Assert.Single(new Scene()
            .With(x => x with { Running = [@"C:\Program Files\Google\Chrome\Application\chrome.exe"] })
            .File($@"{Local}\Google\Chrome\User Data\Default\Cache\Cache_Data\data_3", 400 * MB)
            .Run(new AppCaches()));
        Assert.False(f.Selected);
    }

    [Fact]
    public void Arbitrary_cache_data_folder_with_personal_files_stays() =>
        Assert.Empty(new Scene().File($@"{Roaming}\Notes\Cache\Cache_Data\notes.sqlite", 400 * MB).Run(new AppCaches()));

    [Fact]
    public void Shader_cache_of_the_video_card_is_protected() =>
        Assert.Empty(new Scene()
            .File($@"{Local}\NVIDIA\DXCache\big.nvph", 2 * GB)
            .File($@"{Local}\D3DSCache\x\y.bin", GB)
            .Run(new AppCaches()));

    [Fact]
    public void Folder_named_cache_without_browser_structure_is_not_touched() =>
        Assert.Empty(new Scene().File($@"{Roaming}\MyEditor\Cache\projects.db", GB).Run(new AppCaches()));
}

public class PackageCachesTests
{
    [Fact]
    public void Only_packages_nobody_opened_for_a_month_are_taken()
    {
        var f = Assert.Single(new Scene()
            .With(x => x with { CacheRoots = new Dictionary<string, string> { ["NuGet"] = @"D:\nuget" } })
            .File(@"D:\nuget\skia\2.88.0\lib\a.dll", 200 * MB, days: 90, readDays: 60)
            .File(@"D:\nuget\skia\3.1.0\lib\a.dll", 200 * MB, days: 90, readDays: 2)
            .Run(new PackageCaches()));

        Assert.Equal([@"D:\nuget\skia\2.88.0"], f.Paths());
        Assert.False(f.Selected);
        Assert.Equal(Method.Quarantine, f.Method);
    }

    [Fact]
    public void Space_held_by_hardlinks_elsewhere_is_not_promised() =>
        Assert.Empty(new Scene()
            .With(x => x with { CacheRoots = new Dictionary<string, string> { ["uv"] = @"D:\uv" } })
            .File(@"D:\uv\archive-v0\abc\torch.dll", 2 * GB, days: 90)
            .Link(@"D:\proj\.venv\torch.dll", @"D:\uv\archive-v0\abc\torch.dll")
            .Run(new PackageCaches()));
}

public class OldVersionsTests
{
    [Fact]
    public void Older_versions_kept_by_the_updater_are_taken_newest_stays()
    {
        const string app = @"C:\Users\me\AppData\Local\Chatty";
        var f = Assert.Single(new Scene()
            .File($@"{app}\Update.exe", MB)
            .File($@"{app}\app-1.0.9002\chatty.exe", 150 * MB, days: 60).File($@"{app}\app-1.0.999\chatty.exe", 150 * MB, days: 90)
            .File($@"{app}\app-1.0.9010\chatty.exe", 150 * MB, days: 10)
            .Run(new OldVersions()));

        Assert.Equal([$@"{app}\app-1.0.9002", $@"{app}\app-1.0.999"], f.Paths());
        Assert.False(f.Selected);
    }

    [Fact]
    public void Version_the_system_refers_to_is_kept_even_if_older()
    {
        const string app = @"C:\Users\me\AppData\Local\Chatty";
        var f = Assert.Single(new Scene().With(x => x with { References = [$@"{app}\app-1.0.2\chatty.exe"] })
            .File($@"{app}\Update.exe", MB)
            .File($@"{app}\app-1.0.1\chatty.exe", 150 * MB).File($@"{app}\app-1.0.2\chatty.exe", 150 * MB)
            .File($@"{app}\app-1.0.3\chatty.exe", 150 * MB)
            .Run(new OldVersions()));

        Assert.Equal([$@"{app}\app-1.0.1"], f.Paths());
    }

    [Fact]
    public void Side_by_side_versions_without_an_updater_are_not_versions_of_one_install() =>
        Assert.Empty(new Scene()
            .File(@"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\8.0.1\a.dll", 200 * MB)
            .File(@"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\a.dll", 200 * MB)
            .Run(new OldVersions()));

    [Fact]
    public void Roblox_versions_without_a_link_from_the_system_are_dead()
    {
        const string v = @"C:\Program Files\Roblox\Versions";
        var f = Assert.Single(new Scene().With(x => x with { References = [$@"{v}\version-aaa\RobloxPlayerBeta.exe"] })
            .File($@"{v}\version-aaa\RobloxPlayerBeta.exe", 400 * MB, days: 60)
            .File($@"{v}\version-bbb\RobloxPlayerBeta.exe", 400 * MB, days: 50)
            .Run(new OldVersions()));

        Assert.Equal([$@"{v}\version-bbb"], f.Paths());
    }
}

public class TracesTests
{
    [Fact]
    public void Old_dumps_and_huge_silent_logs_go_fresh_and_personal_ones_stay()
    {
        var f = Assert.Single(new Scene()
            .File(@"C:\Users\me\AppData\Local\CrashDumps\game.exe.123.dmp", 80 * MB, days: 20)
            .File(@"C:\Users\me\AppData\Local\CrashDumps\new.exe.9.dmp", 80 * MB, days: 0.5)
            .File(@"C:\ProgramData\Tool\logs\trace.log", 150 * MB, days: 20)
            .File(@"D:\research\experiment.log", 900 * MB, days: 20)
            .Run(new Traces()));

        Assert.Equal([@"C:\ProgramData\Tool\logs\trace.log", @"C:\Users\me\AppData\Local\CrashDumps\game.exe.123.dmp"], f.Paths());
    }
}

public class UpdateLeftoversTests
{
    [Fact]
    public void Previous_windows_and_old_update_downloads_are_taken()
    {
        var f = Assert.Single(new Scene()
            .File(@"C:\Windows.old\Windows\System32\a.dll", 9 * GB)
            .File(@"C:\Windows\SoftwareDistribution\Download\abc\x.cab", 300 * MB, days: 30)
            .File(@"C:\Windows\SoftwareDistribution\Download\new\x.cab", 300 * MB, days: 1)
            .Run(new UpdateLeftovers()));

        Assert.Equal([@"C:\Windows.old", @"C:\Windows\SoftwareDistribution\Download\abc"], f.Paths());
        Assert.Equal(Method.Advice, f.Method);
        Assert.False(f.Selected);
    }
}

public class GameTailsTests
{
    const string Apps = @"E:\steam\steamapps";
    static Scene Library() => new Scene()
        .Text($@"{Apps}\appmanifest_570.acf", "\"AppState\"\n{\n\t\"appid\"\t\t\"570\"\n\t\"installdir\"\t\t\"dota 2 beta\"\n}")
        .File($@"{Apps}\common\dota 2 beta\game\dota2.exe", 60 * GB);

    [Fact]
    public void Remains_of_removed_games_are_found_installed_ones_are_safe()
    {
        var f = Assert.Single(Library()
            .File($@"{Apps}\common\Dead by Daylight\leftover.pak", 170 * MB)
            .File($@"{Apps}\shadercache\381210\x.foz", 100 * MB)
            .File($@"{Apps}\shadercache\570\x.foz", 900 * MB)
            .File($@"{Apps}\workshop\content\381210\1\a.vpk", 50 * MB)
            .Run(new GameTails()));

        Assert.Equal([$@"{Apps}\common\Dead by Daylight", $@"{Apps}\shadercache\381210", $@"{Apps}\workshop\content\381210"], f.Paths());
        Assert.False(f.Selected);
    }

    [Fact]
    public void Whole_game_without_a_manifest_may_be_a_manual_copy()
    {
        var f = Assert.Single(Library().File($@"{Apps}\common\OldGame\data.pak", 20 * GB).Run(new GameTails()));

        Assert.False(f.Selected);
    }

    [Fact]
    public void Library_without_any_manifest_is_unreadable_not_empty() =>
        Assert.Empty(new Scene().File($@"{Apps}\common\Game\data.pak", 200 * MB).Run(new GameTails()));

    [Theory]
    [InlineData("\"appid\" \"570\" \"installdir\" \"Другой\" \"installdir\" \"Игра\"")]
    [InlineData("\"appid\" \"840\" \"installdir\" \"Игра\"")]
    [InlineData("\"appid\" \"570\" \"installdir\" \"..\"")]
    [InlineData("\"appid\" \"570\" \"installdir\" \"Игра\\..\"")]
    public void An_ambiguous_manifest_is_not_evidence_of_uninstallation(string text)
    {
        var files = new Scene().Text($@"{Apps}\appmanifest_570.acf", text)
            .File($@"{Apps}\common\Игра\saves\slot.sav", 8 * MB)
            .File($@"{Apps}\workshop\content\840\mod.bin", 8 * MB);
        Assert.Empty(files.Run(new GameTails()));
    }
}

public class ColdGiantsTests
{
    [Fact]
    public void Highest_untouched_folder_is_reported_once_as_advice()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\Archive\Models\qwen\1.bin", 30 * GB, days: 120).File(@"D:\Archive\Models\qwen\2.bin", 30 * GB, days: 120)
            .File(@"D:\Archive\notes.txt", 100, days: 1)
            .File(@"D:\Media\film.mkv", 20 * GB, days: 120, readDays: 3)
            .Run(new ColdGiants()));

        Assert.Equal([@"D:\Archive\Models"], f.Paths());
        Assert.Equal(Method.Advice, f.Method);
        Assert.False(f.Selected);
    }
}

public class SqueezeTests
{
    [Fact]
    public void Named_streams_are_excluded_from_samples_totals_and_authorized_files()
    {
        const string first = @"D:\frames\a.bgra", second = @"D:\frames\b.bgra";
        IReadOnlyList<string> samples = [];
        var context = new Scene().With(x => x with { PredictRatio = paths => { samples = paths; return 0.25; } })
            .File(first, GB).File(second, 3 * GB)
            .File(@"D:\frames\extra.bgra", 8 * GB, flags: NodeFlags.NamedData).Build();
        var f = Assert.Single(new Squeeze().Detect(context));
        Assert.Equal(4 * GB, f.Bytes);
        Assert.Equal(GB, f.BytesAfter);
        Assert.Equal(2, f.Files);
        Assert.Equal(12, samples.Count);
        Assert.Equal(3, samples.Count(p => p == first));
        Assert.Equal(9, samples.Count(p => p == second));
        var ix = context.Volumes['D'];
        Assert.True(Assert.Single(f.Targets).Compressible!.SetEquals([ix.Reference(ix.Find(first)), ix.Reference(ix.Find(second))]));
    }

    [Fact]
    public void Named_streams_cannot_push_a_folder_over_the_threshold()
    {
        var calls = 0;
        var offers = new Scene().With(x => x with { PredictRatio = _ => { calls++; return 0.25; } })
            .File(@"D:\frames\a.bgra", 768 * MB)
            .File(@"D:\frames\extra.bgra", 8 * GB, flags: NodeFlags.NamedData).Run(new Squeeze());
        Assert.Empty(offers);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Loose_data_is_offered_with_the_measured_forecast()
    {
        var f = Assert.Single(new Scene().With(x => x with { PredictRatio = _ => 0.25 })
            .File(@"D:\work\frames\1.bgra", 2 * GB, days: 30).File(@"D:\work\frames\2.bgra", 2 * GB, days: 30)
            .File(@"D:\work\frames\video.mp4", 5 * GB, days: 30)
            .Run(new Squeeze()));

        Assert.Equal(Method.Squeeze, f.Method);
        Assert.Equal(4 * GB, f.Bytes);
        Assert.Equal(1 * GB, f.BytesAfter);
        Assert.Equal(2, f.Files);
    }

    [Fact]
    public void Tiny_gain_is_not_worth_it() =>
        Assert.Empty(new Scene().With(x => x with { PredictRatio = _ => 0.93 })
            .File(@"D:\work\frames\1.wav", 4 * GB, days: 30).Run(new Squeeze()));

    [Fact]
    public void Already_compressed_and_freshly_written_files_are_skipped() =>
        Assert.Empty(new Scene().With(x => x with { PredictRatio = _ => 0.2 })
            .File(@"D:\work\done\1.bgra", 4 * GB, days: 30, flags: NodeFlags.Wof)
            .File(@"D:\work\live\1.bgra", 4 * GB, days: 0.5)
            .Run(new Squeeze()));

    [Fact]
    public void Temporary_folder_is_a_workplace_and_is_left_alone()
    {
        var f = Assert.Single(new Scene().With(x => x with { PredictRatio = _ => 0.2, TempDirs = [@"D:\Caches\Temp"] })
            .File(@"D:\Caches\Temp\render\1.bgra", 4 * GB, days: 30)
            .File(@"D:\Caches\sounds\1.wav", 3 * GB, days: 30)
            .Run(new Squeeze()));

        Assert.Equal([@"D:\Caches\sounds"], f.Paths());
        Assert.Equal(3 * GB, f.Bytes);
    }
}
