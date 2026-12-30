using Gargantua.Core.Junk;
using Gargantua.Core.Junk.Detectors;
using static Gargantua.Tests.Junk.FindingAsserts;

namespace Gargantua.Tests.Junk;

public class BuildLeftoversTests
{
    static Scene Rust(double sourceDays) => new Scene()
        .File(@"D:\code\game\Cargo.toml", 300, sourceDays)
        .File(@"D:\code\game\Cargo.lock", 9000, sourceDays)
        .File(@"D:\code\game\src\main.rs", 5000, sourceDays)
        .File(@"D:\code\game\target\debug\game.exe", 3 * GB, sourceDays);

    [Fact]
    public void Build_output_of_a_quiet_project_can_be_recovered()
    {
        var f = Assert.Single(Rust(60).Run(new BuildLeftovers()));

        Assert.Equal([@"D:\code\game\target"], f.Paths());
        Assert.Equal(Method.Quarantine, f.Method);
        Assert.False(f.Selected);
    }

    [Fact]
    public void Recently_touched_project_is_offered_but_not_preselected() =>
        Assert.False(Assert.Single(Rust(10).Run(new BuildLeftovers())).Selected);

    [Fact]
    public void Project_in_work_is_not_shown() => Assert.Empty(Rust(1).Run(new BuildLeftovers()));

    [Fact]
    public void Folder_that_only_looks_like_build_output_is_ignored() =>
        Assert.Empty(new Scene().File(@"D:\photos\target\rifle.raw", 3 * GB).File(@"D:\notes\env\a.txt", GB).Run(new BuildLeftovers()));

    [Fact]
    public void Python_environment_leaves_its_package_list()
    {
        const string site = @"D:\ml\venv\Lib\site-packages";
        var f = Assert.Single(new Scene()
            .File(@"D:\ml\train.py", 5000)
            .File(@"D:\ml\venv\pyvenv.cfg", 100)
            .File($@"{site}\torch-2.5.1+cu124.dist-info\METADATA", 100)
            .File($@"{site}\numpy-2.1.0.dist-info\METADATA", 100)
            .File($@"{site}\torch\lib\torch.dll", 2 * GB)
            .Run(new BuildLeftovers()));

        Assert.Equal([@"D:\ml\venv"], f.Paths());
        Assert.Equal(Method.Quarantine, f.Method);
        Assert.Equal(@"D:\ml\requirements.gargantua.txt", f.Recipe!.Path);
        Assert.Contains("numpy==2.1.0\ntorch==2.5.1+cu124", f.Recipe.Text.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Environment_mixed_with_the_project_keeps_the_project()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\testML\pyvenv.cfg", 100)
            .File(@"D:\testML\Lib\site-packages\torch\torch.dll", 2 * GB)
            .File(@"D:\testML\Scripts\python.exe", 300_000)
            .File(@"D:\testML\main.py", 4000)
            .File(@"D:\testML\weights.pt", 500 * MB)
            .Run(new BuildLeftovers()));

        Assert.Equal([@"D:\testML\Lib", @"D:\testML\Scripts"], f.Paths());
    }

    [Fact]
    public void Environment_started_recently_is_alive_even_if_sources_are_old() =>
        Assert.Empty(new Scene()
            .File(@"D:\ai\comfy\main.py", 5000, days: 200)
            .File(@"D:\ai\comfy\venv\pyvenv.cfg", 100, days: 200, readDays: 2)
            .File(@"D:\ai\comfy\venv\Lib\site-packages\torch\torch.dll", 2 * GB, days: 200)
            .Run(new BuildLeftovers()));

    [Fact]
    public void Running_environment_is_untouchable() =>
        Assert.Empty(new Scene().With(x => x with { Running = [@"D:\ml\venv\Scripts\python.exe"] })
            .File(@"D:\ml\venv\pyvenv.cfg", 100)
            .File(@"D:\ml\venv\Lib\site-packages\torch\torch.dll", 2 * GB)
            .Run(new BuildLeftovers()));

    [Fact]
    public void Nested_modules_are_not_counted_separately_and_one_project_is_one_finding()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\web\package.json", 100).File(@"D:\web\package-lock.json", 100)
            .File(@"D:\web\node_modules\a\index.js", 200 * MB)
            .File(@"D:\web\node_modules\a\node_modules\b\index.js", 100 * MB)
            .File(@"D:\web\.next\cache\x.pack", 100 * MB)
            .Run(new BuildLeftovers()));

        Assert.Equal([@"D:\web\.next", @"D:\web\node_modules"], f.Paths());
        Assert.Equal(400 * MB, f.Bytes);
        Assert.False(f.Selected);
        Assert.Equal(Method.Quarantine, f.Method);
    }
}
