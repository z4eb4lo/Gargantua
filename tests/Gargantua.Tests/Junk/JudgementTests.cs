using Gargantua.Core.Junk;
using Gargantua.Core.Junk.Detectors;
using static Gargantua.Tests.Junk.FindingAsserts;

namespace Gargantua.Tests.Junk;

/// Случаи, на которых утилита ошибалась на настоящих дисках.
public class JudgementTests
{
    [Fact]
    public void Archive_packed_from_a_folder_is_a_release_not_a_leftover() =>
        Assert.Empty(new Scene()
            .File(@"D:\app\out\App.exe", 200 * MB, days: 40).File(@"D:\app\out\data.bin", 200 * MB, days: 40)
            .Zip(@"D:\app\App-Windows.zip", 150 * MB, 20, new("out/App.exe", 200 * MB), new("out/data.bin", 200 * MB))
            .Run(new UnpackedArchives()));

    [Fact]
    public void Packages_inside_a_portable_program_are_not_a_project() =>
        Assert.Empty(new Scene()
            .File(@"D:\VS Code\resources\app\extensions\copilot\package.json", 100)
            .File(@"D:\VS Code\resources\app\extensions\copilot\node_modules\a.js", 200 * MB)
            .File(@"C:\Users\me\.cache\tool\npm\123\package.json", 100)
            .File(@"C:\Users\me\.cache\tool\npm\123\node_modules\a.js", 200 * MB)
            .With(x => x with { CacheRoots = new Dictionary<string, string> { ["npm"] = @"D:\npm" } })
            .File(@"D:\npm\_npx\af75\package.json", 100)
            .File(@"D:\npm\_npx\af75\node_modules\a.js", 200 * MB)
            .Run(new BuildLeftovers()));

    [Fact]
    public void An_extra_folder_in_a_python_environment_is_preserved()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\code\DeepCam\run.py", 100).File(@"D:\code\DeepCam\venv\pyvenv.cfg", 100)
            .File(@"D:\code\DeepCam\venv\Lib\site-packages\torch\a.dll", GB).File(@"D:\code\DeepCam\venv\models\note.txt", 10)
            .Run(new BuildLeftovers()));

        Assert.Equal([@"D:\code\DeepCam\venv\Lib"], f.Paths());
        Assert.False(f.Selected);
    }

    [Fact]
    public void Small_builds_keep_independent_choices_when_new_projects_appear()
    {
        var scene = new Scene();
        foreach (var n in new[] { "lab1", "lab2", "lab3" })
            scene.File($@"D:\code\{n}\{n}.sln", 100).File($@"D:\code\{n}\.vs\index.db", 80 * MB);

        var all = scene.Run(new BuildLeftovers());

        Assert.Equal(3, all.Select(f => f.Id).Distinct().Count());
        Assert.Equal(240 * MB, all.Sum(f => f.Bytes));
        Assert.All(all, f => Assert.Single(f.Targets));
    }

    [Fact]
    public void Second_copy_of_a_whole_program_waits_for_a_human()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\kit\qbit\qBittorrent\qbittorrent.exe", 150 * MB, days: 300).File(@"D:\kit\qbit\qBittorrent\a.dll", 50 * MB, days: 300)
            .File(@"D:\qBittorrent\qbittorrent.exe", 150 * MB, days: 300).File(@"D:\qBittorrent\a.dll", 50 * MB, days: 300)
            .Run(new MirrorTrees()));

        Assert.False(f.Selected);
    }

    [Fact]
    public void Folders_repeating_inside_one_program_are_its_own_business() =>
        Assert.Empty(new Scene()
            .File(@"D:\Premiere Portable\Premiere.exe", MB)
            .File(@"D:\Premiere Portable\App\Graphics\t\a.bin", 150 * MB).File(@"D:\Premiere Portable\App\Graphics\t\b.bin", 50 * MB)
            .File(@"D:\Premiere Portable\Data\Templates\t\a.bin", 150 * MB).File(@"D:\Premiere Portable\Data\Templates\t\b.bin", 50 * MB)
            .Run(new MirrorTrees()));

    [Fact]
    public void Repeating_pieces_of_programs_are_not_duplicates() =>
        Assert.Empty(new Scene().With(x => x with { Fingerprint = _ => 1 })
            .File(@"D:\ai\one\torch_cpu.dll", 260 * MB).File(@"D:\ai\two\torch_cpu.dll", 260 * MB)
            .Run(new DuplicateFiles()));

    [Fact]
    public void Swarm_of_small_repeats_in_one_place_is_one_finding()
    {
        var scene = new Scene().With(x => x with { Fingerprint = p => (ulong)p[^5] });
        for (var i = 1; i <= 5; i++)
            scene.File($@"D:\lab\runs\a\s{i}.wav", 100 * MB + i * 4096).File($@"D:\lab\runs\b\s{i}.wav", 100 * MB + i * 4096);

        var f = Assert.Single(scene.Run(new DuplicateFiles()));

        Assert.Equal(5, f.Targets.Count);
        Assert.All(f.Targets, t => Assert.NotNull(t.Twin));
        Assert.False(f.Selected);
    }

    [Fact]
    public void Squeeze_offers_a_whole_program_instead_of_its_inner_folders()
    {
        var f = Assert.Single(new Scene().With(x => x with { PredictRatio = _ => 0.4 })
            .File(@"D:\matlab\VersionInfo.xml", 100, days: 60).File(@"D:\matlab\license.txt", 100, days: 60)
            .File(@"D:\matlab\readme.txt", 100, days: 60).File(@"D:\matlab\patents.txt", 100, days: 60)
            .File(@"D:\matlab\bin\win64\a.dll", 5 * GB, days: 60).File(@"D:\matlab\toolbox\b.dll", 3 * GB, days: 60)
            .Run(new Squeeze()));

        Assert.Equal([@"D:\matlab"], f.Paths());
        Assert.Contains("matlab", f.Title);
    }

    [Fact]
    public void Dozens_of_past_publications_are_one_decision()
    {
        var scene = new Scene();
        foreach (var n in new[] { "live", "pub1", "pub2", "pub3" })
            scene.File($@"D:\app\{n}\rt\core.dll", 150 * MB, days: 50).File($@"D:\app\{n}\rt\ui.dll", 50 * MB, days: 50)
                .File($@"D:\app\{n}\app.exe", MB, days: n == "live" ? 1 : 40);

        var f = Assert.Single(scene.Run(new MirrorTrees()));

        Assert.Equal([@"D:\app\pub1\rt", @"D:\app\pub2\rt", @"D:\app\pub3\rt"], f.Paths());
        Assert.All(f.Targets, t => Assert.Equal(@"D:\app\live\rt", t.Twin));
        Assert.Equal(600 * MB, f.Bytes);
    }

    [Fact]
    public void Squeeze_forecast_skips_games_and_everything_already_claimed()
    {
        var scene = new Scene()
            .With(x => x with { PredictRatio = _ => 0.5, Games = [new("Dota", @"E:\steam\steamapps\common\dota")] })
            .File(@"E:\steam\a.txt", 10).File(@"E:\steam\b.txt", 10).File(@"E:\steam\c.txt", 10).File(@"E:\steam\d.txt", 10)
            .File(@"E:\steam\steamapps\common\dota\big.dll", 9 * GB, days: 60)
            .File(@"E:\code\1.txt", 10).File(@"E:\code\2.txt", 10).File(@"E:\code\3.txt", 10).File(@"E:\code\4.txt", 10)
            .File(@"E:\code\old\venv\x.dll", 5 * GB, days: 60).File(@"E:\code\raw\y.wav", 2 * GB, days: 60);
        var context = scene.Build();
        context.Claim([@"E:\code\old\venv"]);

        var f = Assert.Single(new Squeeze().Detect(context));

        Assert.Equal([@"E:\code"], f.Paths());
        Assert.Equal(2 * GB, f.Bytes);
    }

    [Fact]
    public void Squeeze_looks_deeper_when_the_whole_folder_is_too_dense()
    {
        var f = Assert.Single(new Scene()
            .With(x => x with { PredictRatio = p => p.All(s => s.Contains("frames")) ? 0.2 : 0.95 })
            .File(@"D:\lab\a.py", 10).File(@"D:\lab\b.py", 10).File(@"D:\lab\c.py", 10).File(@"D:\lab\d.py", 10)
            .File(@"D:\lab\music\1.wav", 20 * GB, days: 60).File(@"D:\lab\frames\1.bgra", 3 * GB, days: 60)
            .Run(new Squeeze()));

        Assert.Equal([@"D:\lab\frames"], f.Paths());
    }
}

public class UntangleTests
{
    static Finding F(string kind, Tier tier, double confidence, bool selected, Method method, params Target[] targets) => new()
    {
        Kind = kind, Family = Family.Twins, Title = kind, Why = "", After = "", Facts = [], Tier = tier, Confidence = confidence,
        Targets = targets, Bytes = targets.Sum(t => t.Bytes), Files = targets.Sum(t => t.Files), Selected = selected, Method = method, Anchor = targets[0].Path,
    };

    static Target T(string path, long bytes, string? twin = null) => new(path, true, bytes, 1, bytes, 0) { Twin = twin };

    [Fact]
    public void Build_output_inside_a_stale_copy_is_counted_once_as_part_of_the_copy()
    {
        var mirror = F("mirror", Tier.Orbit, 0.93, true, Method.Quarantine, T(@"D:\old\p", 100, @"D:\live\p"));
        var build = F("build", Tier.Falling, 0.95, true, Method.Delete, T(@"D:\old\p\target", 40));

        Assert.Equal(mirror, Assert.Single(ScanEngine.Untangle([build, mirror])));
    }

    [Fact]
    public void Even_generated_files_inside_the_living_copy_are_protected()
    {
        var mirror = F("mirror", Tier.Orbit, 0.93, true, Method.Quarantine, T(@"D:\old\p", 100, @"D:\live\p"));
        var build = F("build", Tier.Falling, 0.95, true, Method.Delete, T(@"D:\live\p\target", 40));

        Assert.Equal(mirror, Assert.Single(ScanEngine.Untangle([build, mirror])));
    }

    [Fact]
    public void Last_copy_is_never_offered_by_a_neighbouring_finding()
    {
        var mirror = F("mirror", Tier.Orbit, 0.93, true, Method.Quarantine, T(@"D:\old\p", 100, @"D:\live\p"));
        var duplicate = F("duplicate", Tier.Orbit, 0.93, true, Method.Quarantine, T(@"D:\live\p\big.zip", 90, @"D:\old\p\big.zip"));

        Assert.Equal(mirror, Assert.Single(ScanEngine.Untangle([duplicate, mirror])));
    }

    [Fact]
    public void A_second_choice_cannot_implicitly_swallow_a_smaller_choice()
    {
        var inner = F("torn-download", Tier.Falling, 0.99, true, Method.Delete, T(@"E:\models\q\x.incomplete", 30));
        var outer = F("leftover", Tier.Orbit, 0.6, false, Method.Quarantine, T(@"E:\models\q", 100));

        var result = ScanEngine.Untangle([outer, inner]);

        Assert.Equal(inner, Assert.Single(result));
    }

    [Fact]
    public void Ignoring_a_project_keeps_it_out_of_other_folders_and_their_children()
    {
        var saved = F("build", Tier.Orbit, .8, false, Method.Quarantine, T(@"D:\project\obj", 40));
        var old = F("leftover", Tier.Orbit, .7, false, Method.Quarantine, T(@"D:\project", 100));
        var small = F("cache", Tier.Falling, .95, true, Method.Delete, T(@"D:\project\obj\files", 20));
        var separate = F("test", Tier.Orbit, .7, false, Method.Quarantine, T(@"D:\project2", 10));
        var chosen = ScanEngine.Untangle([small, old, separate, saved], f => f.Id == saved.Id);
        Assert.Equal(separate, Assert.Single(chosen));
    }

    [Fact]
    public void Same_subject_keeps_its_id_between_scans_even_when_its_contents_change()
    {
        var yesterday = F("build", Tier.Falling, 0.95, true, Method.Delete, T(@"D:\p\target", 40));
        var today = yesterday with { Targets = [T(@"D:\p\target", 90), T(@"D:\p\.next", 10)] };

        Assert.Equal(yesterday.Id, today.Id);
    }
}
