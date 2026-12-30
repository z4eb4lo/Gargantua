using Gargantua.Core.Junk;
using Gargantua.Core.Junk.Detectors;
using static Gargantua.Tests.Junk.FindingAsserts;

namespace Gargantua.Tests.Junk;

public class DeadBinsTests
{
    [Fact]
    public void Unknown_local_bin_is_advice_only_even_if_the_account_is_missing()
    {
        var f = Assert.Single(new Scene()
            .File(@"C:\$RECYCLE.BIN\S-1-5-21-9-9-9-1000\$RABC.zip", 900 * MB)
            .File(@"C:\$RECYCLE.BIN\S-1-5-21-1-2-3-1001\$RMINE.zip", 500 * MB)
            .Run(new DeadBins()));

        Assert.Equal([@"C:\$RECYCLE.BIN\S-1-5-21-9-9-9-1000"], f.Paths());
        Assert.Equal(900 * MB, f.Bytes);
        Assert.Equal(Method.Advice, f.Method);
        Assert.False(f.Selected);
    }

    [Fact]
    public void Nothing_is_dead_when_accounts_could_not_be_read()
    {
        Assert.Empty(new Scene().With(f => f with { LiveSids = new HashSet<string>() })
            .File(@"C:\$RECYCLE.BIN\S-1-5-21-9-9-9-1000\$RABC.zip", 900 * MB)
            .Run(new DeadBins()));
    }
}

public class ForgottenBinTests
{
    [Fact]
    public void Only_things_thrown_away_long_ago_are_taken_together_with_their_records()
    {
        const string bin = @"C:\$RECYCLE.BIN\S-1-5-21-1-2-3-1001";
        var f = Assert.Single(new Scene()
            .File($@"{bin}\$IOLD.zip", 544, days: 40).File($@"{bin}\$ROLD.zip", 300 * MB, days: 700)
            .File($@"{bin}\$INEW.zip", 544, days: 2).File($@"{bin}\$RNEW.zip", 200 * MB, days: 700)
            .File($@"{bin}\desktop.ini", 129)
            .Run(new ForgottenBin()));

        Assert.Equal([$@"{bin}\$IOLD.zip", $@"{bin}\$ROLD.zip"], f.Paths());
        Assert.Equal(Method.Advice, f.Method);
    }
}

public class OrphanInstallersTests
{
    static Scene Base() => new Scene()
        .File(@"C:\Windows\Installer\live.msi", 50 * MB)
        .File(@"C:\Windows\Installer\LIVE2.msp", 50 * MB)
        .File(@"C:\Windows\Installer\dead.msi", 1100 * MB)
        .File(@"C:\Windows\Installer\fresh.msi", 300 * MB, days: 1);

    [Fact]
    public void A_missing_reference_does_not_authorise_moving_windows_installer_files()
    {
        var f = Assert.Single(Base()
            .With(x => x with { MsiInUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Windows\Installer\live.msi", @"C:\Windows\Installer\live2.msp" } })
            .Run(new OrphanInstallers()));

        Assert.Equal([@"C:\Windows\Installer\dead.msi"], f.Paths());
        Assert.Equal(Method.Advice, f.Method);
        Assert.False(f.Selected);
    }

    [Fact]
    public void Silent_when_the_product_list_is_unavailable() =>
        Assert.Empty(Base().Run(new OrphanInstallers()));

    [Fact]
    public void Silent_when_the_list_looks_broken() =>
        Assert.Empty(Base()
            .With(x => x with { MsiInUse = new HashSet<string> { @"C:\Windows\Installer\other.msi" } })
            .Run(new OrphanInstallers()));
}

public class DriverWrappersTests
{
    const string Grd = @"C:\ProgramData\NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts\grd";

    [Fact]
    public void Package_of_the_installed_driver_goes_newer_one_stays()
    {
        var found = new Scene().With(x => x with { GpuDriver = new(621, 40) })
            .File($@"{Grd}\aaa\621.40-desktop-win10.exe", 800 * MB)
            .File($@"{Grd}\post-processing\aaa\setup.exe", 3000 * MB)
            .File($@"{Grd}\bbb\621.47-desktop-win10.exe", 800 * MB)
            .File($@"{Grd}\post-processing\bbb\setup.exe", 3000 * MB)
            .Run(new DriverWrappers());

        Assert.Equal([$@"{Grd}\aaa", $@"{Grd}\post-processing\aaa"], found.SelectMany(f => f.Paths()));
        Assert.Equal([$@"{Grd}\aaa"], Assert.Single(found, f => f.Selected).Paths());
    }

    [Fact]
    public void Silent_when_installed_version_is_unknown() =>
        Assert.Empty(new Scene().File($@"{Grd}\aaa\621.40-desktop-win10.exe", 800 * MB).Run(new DriverWrappers()));
}

public class StuckImageTests
{
    [Fact]
    public void Abandoned_recovery_image_is_shown_without_touching_mounts()
    {
        var f = Assert.Single(new Scene().With(x => x with { StuckMounts = [@"C:\$WinREAgent\Scratch\Mount"] })
            .File(@"C:\$WinREAgent\Scratch\update.wim", 600 * MB, days: 18)
            .Run(new StuckImage()));

        Assert.Equal([@"C:\$WinREAgent"], f.Paths());
        Assert.Equal(Method.Advice, f.Method);
        Assert.False(f.Selected);
    }

    [Fact]
    public void Fresh_image_belongs_to_a_running_update() =>
        Assert.Empty(new Scene().File(@"C:\$WinREAgent\Scratch\update.wim", 600 * MB, days: 1).Run(new StuckImage()));
}

public class LeftoversTests
{
    [Fact]
    public void Folder_of_a_removed_program_is_noticed_known_ones_are_not()
    {
        var f = Assert.Single(new Scene().With(x => x with
            {
                KnownNames = ["Discord", "Discord Inc.", "NVIDIA Graphics Driver", "Telegram Desktop"],
                References = [@"C:\Users\me\AppData\Roaming\oddname\helper.exe"],
            })
            .File(@"C:\Users\me\AppData\Roaming\discord\x.db", 200 * MB)
            .File(@"C:\Users\me\AppData\Roaming\oddname\helper.exe", 200 * MB)
            .File(@"C:\Users\me\AppData\Local\NVIDIA\DXCache\a.nvph", 900 * MB)
            .File(@"C:\Users\me\AppData\Roaming\SuperOldEditor\cache.bin", 300 * MB, days: 200)
            .File(@"C:\Users\me\AppData\Roaming\FreshUnknown\data.bin", 300 * MB, days: 3)
            .Run(new Leftovers()));

        Assert.Equal([@"C:\Users\me\AppData\Roaming\SuperOldEditor"], f.Paths());
        Assert.Equal(Method.Quarantine, f.Method);
        Assert.False(f.Selected);
    }

    [Fact]
    public void Silent_when_nothing_is_known_about_installed_programs() =>
        Assert.Empty(new Scene().File(@"C:\Users\me\AppData\Roaming\SuperOldEditor\cache.bin", 300 * MB).Run(new Leftovers()));
}
