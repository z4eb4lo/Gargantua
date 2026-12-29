using Gargantua.Core.Junk;
using Gargantua.Core.Junk.Detectors;
using static Gargantua.Tests.Junk.FindingAsserts;

namespace Gargantua.Tests.Junk;

public class TornDownloadsTests
{
    [Fact]
    public void Half_downloaded_model_with_the_finished_one_nearby_falls_at_once()
    {
        var f = Assert.Single(new Scene()
            .File(@"E:\models\qwen\.cache\huggingface\download\abc.incomplete", 5 * GB, days: 30)
            .File(@"E:\models\qwen\model.gguf", 6 * GB, days: 29)
            .Run(new TornDownloads()));

        Assert.Equal([@"E:\models\qwen\.cache\huggingface\download\abc.incomplete"], f.Paths());
        Assert.Equal(Tier.Falling, f.Tier);
        Assert.Contains(f.Facts, x => x.Contains("model.gguf"));
    }

    [Fact]
    public void Lonely_torn_download_goes_to_quarantine()
    {
        var f = Assert.Single(new Scene().File(@"D:\data\sample.tar.download", 260 * MB, days: 30).Run(new TornDownloads()));

        Assert.Equal(Tier.Orbit, f.Tier);
    }

    [Fact]
    public void Running_download_and_program_files_are_left_alone() =>
        Assert.Empty(new Scene()
            .File(@"C:\Users\me\Downloads\film.mkv.crdownload", 2 * GB, days: 0.1)
            .File(@"C:\Program Files\App\data.part", 2 * GB, days: 300)
            .Run(new TornDownloads()));
}

public class StaleTempTests
{
    static Scene Base() => new Scene().With(x => x with { TempDirs = [@"D:\Temp"], Running = [@"D:\Temp\portable\app.exe"] });

    [Fact]
    public void Only_folders_untouched_as_a_whole_are_taken()
    {
        var f = Assert.Single(Base()
            .File(@"D:\Temp\old\a.bin", 100 * MB, days: 30)
            .File(@"D:\Temp\work\old.bin", 900 * MB, days: 30).File(@"D:\Temp\work\now.txt", 10, days: 0.1)
            .File(@"D:\Temp\portable\app.exe", 90 * MB, days: 50)
            .File(@"D:\Temp\just-unpacked\ancient.dll", 90 * MB, days: 900, bornDays: 0.2)
            .Run(new StaleTemp()));

        Assert.Equal([@"D:\Temp\old"], f.Paths());
        Assert.Equal(Tier.Falling, f.Tier);
    }
}

public class SpentInstallersTests
{
    [Fact]
    public void Installer_of_an_already_installed_version_is_spent()
    {
        var f = Assert.Single(new Scene()
            .With(x => x with { Apps = [new("Quattro VPN", "0.35.10", null, null)] })
            .Exe(@"C:\Users\me\Downloads\Quattro-0.35.10-Setup.exe", 30 * MB, "Quattro VPN", "0.35.10", days: 20)
            .Exe(@"C:\Users\me\Downloads\Quattro-0.36.0-Setup.exe", 30 * MB, "Quattro VPN", "0.36.0", days: 20)
            .Exe(@"C:\Users\me\Downloads\Unknown-Setup.exe", 30 * MB, "Unknown", "1.0", days: 20)
            .Run(new SpentInstallers()));

        Assert.Equal([@"C:\Users\me\Downloads\Quattro-0.35.10-Setup.exe"], f.Paths());
        Assert.True(f.Selected);
    }

    [Fact]
    public void Mac_images_are_offered_but_never_preselected()
    {
        var f = Assert.Single(new Scene().File(@"C:\Users\me\Downloads\Office for Mac.dmg", 3 * GB, days: 29).Run(new SpentInstallers()));

        Assert.False(f.Selected);
        Assert.Equal(Method.Quarantine, f.Method);
    }
}
