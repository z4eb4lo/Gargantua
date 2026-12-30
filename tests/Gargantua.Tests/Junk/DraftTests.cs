using Gargantua.Core.Junk;
using Gargantua.Core.Junk.Detectors;
using static Gargantua.Tests.Junk.FindingAsserts;

namespace Gargantua.Tests.Junk;

public class TornDownloadsTests
{
    [Fact]
    public void A_nearby_model_does_not_prove_a_partial_download_is_spent()
    {
        var f = Assert.Single(new Scene()
            .File(@"E:\models\qwen\.cache\huggingface\download\abc.incomplete", 5 * GB, days: 30)
            .File(@"E:\models\qwen\model.gguf", 6 * GB, days: 29)
            .Run(new TornDownloads()));

        Assert.Equal([@"E:\models\qwen\.cache\huggingface\download\abc.incomplete"], f.Paths());
        Assert.Equal(Method.Quarantine, f.Method);
        Assert.False(f.Selected);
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
        Assert.Equal(Method.Quarantine, f.Method);
        Assert.False(f.Selected);
    }

    [Fact]
    public void Working_directory_of_the_assistant_is_off_limits() =>
        Assert.Empty(Base().File(@"D:\Temp\opencode\work\rescue.bin", 4 * GB, days: 180).Run(new StaleTemp()));
}

public class SpentInstallersTests
{
    [Fact]
    public void A_matching_installer_is_offered_but_not_selected()
    {
        var f = Assert.Single(new Scene()
            .With(x => x with { Apps = [new("Quattro VPN", "0.35.10", null, null)] })
            .Exe(@"C:\Users\me\Downloads\Quattro-0.35.10-Setup.exe", 30 * MB, "Quattro VPN", "0.35.10", days: 20)
            .Exe(@"C:\Users\me\Downloads\Quattro-0.36.0-Setup.exe", 30 * MB, "Quattro VPN", "0.36.0", days: 20)
            .Exe(@"C:\Users\me\Downloads\Unknown-Setup.exe", 30 * MB, "Unknown", "1.0", days: 20)
            .Run(new SpentInstallers()));

        Assert.Equal([@"C:\Users\me\Downloads\Quattro-0.35.10-Setup.exe"], f.Paths());
        Assert.False(f.Selected);
    }

    [Fact]
    public void Portable_program_with_a_matching_product_name_is_not_an_installer() =>
        Assert.Empty(new Scene()
            .With(x => x with { Apps = [new("Quattro VPN", "0.35.10", null, null)] })
            .Exe(@"C:\Users\me\Downloads\QuattroPortable.exe", 30 * MB, "Quattro VPN", "0.35.10", days: 20)
            .Run(new SpentInstallers()));

    [Fact]
    public void Mac_images_are_offered_but_never_preselected()
    {
        var f = Assert.Single(new Scene().File(@"C:\Users\me\Downloads\Office for Mac.dmg", 3 * GB, days: 29).Run(new SpentInstallers()));

        Assert.False(f.Selected);
        Assert.Equal(Method.Quarantine, f.Method);
    }
}
