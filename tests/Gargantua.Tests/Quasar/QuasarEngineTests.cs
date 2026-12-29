using Gargantua.Core.Quasar;

namespace Gargantua.Tests.Quasar;

public sealed class QuasarEngineTests : IDisposable
{
    static readonly Game Genshin = new("genshin", "Genshin Impact", @"E:\Genshin", ["GenshinImpact.exe"], "HoYoPlay");
    readonly string _folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N")[..12]);
    readonly Dictionary<string, string> _world = new() { ["a"] = "было-a", ["b"] = "было-b", ["c"] = "было-c" };
    readonly List<string> _log = [];

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    /// Ступень, меняющая одно значение в «мире». Journal должен быть на диске раньше, чем мир изменится.
    sealed class Knob(string id, QuasarEngineTests t, bool breaks = false, string? skip = null, bool stuck = false) : IStage
    {
        public string Id => id;
        public string Title => "Ступень " + id;
        public string About => "";
        public Plan Prepare(Ignition x) => skip is null ? Plan.With(t._world[id]) : Plan.Skip(skip);

        public string Apply(Ignition x, string snapshot)
        {
            Assert.Contains(id, File.ReadAllText(Path.Combine(t._folder, "quasar.json")));
            t._world[id] = "стало";
            t._log.Add("+" + id);
            return breaks ? throw new InvalidOperationException("железо упёрлось") : "стало";
        }

        public void Revert(string snapshot)
        {
            if (stuck) throw new InvalidOperationException("не отдаёт");
            t._world[id] = snapshot;
            t._log.Add("-" + id);
        }
    }

    QuasarEngine Engine(params IStage[] stages) => new(stages, new Journal(Path.Combine(_folder, "quasar.json")));
    static Ignition On(params string[] off) => new(Genshin, 1, new QuasarSettings { Off = [.. off] });

    [Fact]
    public void Everything_returns_to_the_exact_previous_state_in_reverse_order()
    {
        var q = Engine(new Knob("a", this), new Knob("b", this));

        q.Ignite(On());
        Assert.True(q.IsOn);
        Assert.Equal("стало", _world["a"]);
        q.Extinguish();

        Assert.False(q.IsOn);
        Assert.Equal(["+a", "+b", "-b", "-a"], _log);
        Assert.Equal("было-a", _world["a"]);
        Assert.Equal("было-b", _world["b"]);
    }

    [Fact]
    public void Broken_stage_is_rolled_back_and_does_not_stop_the_others()
    {
        var q = Engine(new Knob("a", this), new Knob("b", this, breaks: true), new Knob("c", this));

        var report = q.Ignite(On());

        Assert.Equal([StageStatus.Applied, StageStatus.Failed, StageStatus.Applied], report.Select(r => r.Status));
        Assert.Equal("железо упёрлось", report[1].Detail);
        Assert.Equal("было-b", _world["b"]);
        Assert.Equal("стало", _world["c"]);
    }

    [Fact]
    public void After_a_power_cut_the_next_start_restores_everything()
    {
        Engine(new Knob("a", this), new Knob("b", this)).Ignite(On());

        var afterReboot = Engine(new Knob("a", this), new Knob("b", this));
        Assert.True(afterReboot.HasLeftovers);
        afterReboot.Recover();

        Assert.Equal("было-a", _world["a"]);
        Assert.Equal("было-b", _world["b"]);
        Assert.False(Engine().HasLeftovers);
    }

    [Fact]
    public void Second_ignition_does_not_mistake_the_boosted_state_for_the_original()
    {
        var q = Engine(new Knob("a", this));
        q.Ignite(On());
        q.Ignite(On());
        q.Extinguish();

        Assert.Equal("было-a", _world["a"]);
        Assert.Equal(["+a", "-a"], _log);
    }

    [Fact]
    public void Ignition_over_leftovers_of_a_crash_first_restores_the_original()
    {
        Engine(new Knob("a", this)).Ignite(On());

        var q = Engine(new Knob("a", this));
        q.Ignite(On());
        q.Extinguish();

        Assert.Equal("было-a", _world["a"]);
    }

    [Fact]
    public void Switched_off_and_unneeded_stages_explain_themselves()
    {
        var report = Engine(new Knob("a", this), new Knob("b", this, skip: "уже 260 Гц")).Ignite(On("a"));

        Assert.All(report, r => Assert.Equal(StageStatus.Skipped, r.Status));
        Assert.Equal("выключена в настройках", report[0].Detail);
        Assert.Equal("уже 260 Гц", report[1].Detail);
        Assert.Empty(_log);
    }

    [Fact]
    public void Stage_that_refused_to_revert_is_kept_for_the_next_attempt()
    {
        var q = Engine(new Knob("a", this), new Knob("b", this, stuck: true));
        q.Ignite(On());

        var report = q.Extinguish();

        Assert.Equal("было-a", _world["a"]);
        Assert.Contains(report, r => r is { Id: "b", Status: StageStatus.Failed });
        var next = Engine(new Knob("a", this), new Knob("b", this));
        Assert.True(next.HasLeftovers);
        next.Recover();
        Assert.Equal("было-b", _world["b"]);
    }

    [Fact]
    public void Damaged_journal_does_not_prevent_the_start()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "quasar.json"), "{ оборвано на полусло");

        var q = Engine(new Knob("a", this));

        Assert.False(q.HasLeftovers);
        Assert.Single(q.Ignite(On()));
    }
}
