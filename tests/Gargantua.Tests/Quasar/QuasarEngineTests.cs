using Gargantua.Core.Quasar;
using Gargantua.Core.Quasar.Stages;
using Gargantua.Core.Recorder;
using Gargantua.Core.Platform;

namespace Gargantua.Tests.Quasar;

public sealed class QuasarEngineTests : IDisposable
{
    static readonly Game Genshin = new("genshin", "Genshin Impact", @"E:\Genshin", ["GenshinImpact.exe"], "HoYoPlay");
    readonly string _folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N")[..12]);
    readonly Dictionary<string, string> _world = new() { ["a"] = "было-a", ["b"] = "было-b", ["c"] = "было-c" };
    readonly List<string> _log = [];

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    /// Ступень, меняющая одно значение в «мире». Journal должен быть на диске раньше, чем мир изменится.
    sealed class Knob(string id, QuasarEngineTests t, bool breaks = false, string? skip = null) : IStage
    {
        /// Не откатывается, пока это так.
        public bool Stuck;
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
            if (Stuck) throw new InvalidOperationException("не отдаёт");
            t._world[id] = snapshot;
            t._log.Add("-" + id);
        }
    }

    [Fact]
    public void Only_hardware_is_tuned_and_overclocking_is_opt_in()
    {
        var stages = typeof(IStage).Assembly.GetTypes().Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(IStage)));
        Assert.Equal([typeof(GpuClocksStage), typeof(GpuPowerStage), typeof(PowerStage), typeof(ScreenStage)], stages.OrderBy(t => t.Name));
        var settings = new QuasarSettings();
        Assert.Contains("gpu-clocks", settings.Off);
        Assert.Contains("genshin", settings.Auto);
    }

    QuasarEngine Engine(params IStage[] stages) => new(stages, new Journal(Path.Combine(_folder, "quasar.json")));
    static Ignition On(params string[] off) => new(Genshin, 1, new QuasarSettings { Off = [.. off] });

    [Fact]
    public void Automatic_ignition_resumes_once_after_an_old_journal_was_recovered()
    {
        using var sensors = new SensorHub(null);
        var watcher = new GameWatcher(() => [Genshin]);
        var knob = new Knob("a", this) { Stuck = true };
        var engine = Engine(knob);
        engine.Ignite(On());
        engine.Extinguish();
        using var controller = new QuasarController(engine, watcher, new(sensors, new(_folder), null), () => new() { Record = false });
        ProcessInfo[] game = [new(123, 1, "GenshinImpact.exe", 0, 0, 0, 1, 1, WindowsSession.Id, @"E:\Genshin\GenshinImpact.exe")];
        watcher.Observe(game);
        Assert.Equal(QuasarMood.Off, controller.Mood);
        knob.Stuck = false;
        watcher.Observe(game);
        Assert.Equal(QuasarMood.On, controller.Mood);
        controller.Extinguish();
        watcher.Observe(game);
        Assert.Equal(QuasarMood.Off, controller.Mood);
        Assert.Equal(["+a", "-a", "+a", "-a"], _log);
    }

    [Fact]
    public void A_late_tray_action_cannot_turn_hardware_back_on_after_shutdown()
    {
        using var sensors = new SensorHub(null);
        var engine = Engine(new Knob("a", this));
        var controller = new QuasarController(engine, new(() => []), new(sensors, new(_folder), null), () => new());
        controller.Dispose();
        controller.IgniteByHand();
        Assert.Empty(_log);
        Assert.False(engine.IsOn);
    }

    [Fact]
    public void Obsolete_background_entries_are_archived_without_blocking_hardware()
    {
        var path = Path.Combine(_folder, "quasar.json");
        var old = new Journal(path);
        old.Put("services", "старый снимок");
        old.Put("a", "было-a");
        var engine = Engine(new Knob("a", this));
        engine.Recover();
        Assert.False(engine.HasLeftovers);
        Assert.Equal(["-a"], _log);
        Assert.Equal("старый снимок", Assert.Single(new Journal(path + ".legacy").Entries).Snapshot);
        Assert.Equal(StageStatus.Applied, Assert.Single(engine.Ignite(On())).Status);
        engine.Extinguish();
    }

    [Fact]
    public async Task Watcher_keeps_polling_during_calibration_so_it_can_cancel_it_for_a_game()
    {
        var engine = Engine(new Knob("a", this));
        using ManualResetEventSlim busy = new(), finish = new();
        var stop = TestContext.Current.CancellationToken;
        var tune = Task.Run(() => engine.Temporary("a", () => "было-a", () =>
        {
            busy.Set();
            finish.Wait(stop);
            return 0;
        }), stop);
        busy.Wait(stop);
        var beat = Task.Run(() => engine.Tick(), stop);
        try { Assert.Same(beat, await Task.WhenAny(beat, Task.Delay(1500, stop))); }
        finally { finish.Set(); await tune; await beat; }
    }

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
        var q = Engine(new Knob("a", this), new Knob("b", this, skip: "уже 260 Гц"));
        var report = q.Ignite(On("a"));

        Assert.All(report, r => Assert.Equal(StageStatus.Skipped, r.Status));
        Assert.False(q.IsOn);
        Assert.Null(q.Now);
        Assert.Equal("выключена в настройках", report[0].Detail);
        Assert.Equal("уже 260 Гц", report[1].Detail);
        Assert.Empty(_log);
    }

    [Fact]
    public void Stage_that_refused_to_revert_is_kept_for_the_next_attempt()
    {
        var q = Engine(new Knob("a", this), new Knob("b", this) { Stuck = true });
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
    public void Failed_revert_never_lets_the_boosted_state_pass_for_the_original()
    {
        var knob = new Knob("a", this) { Stuck = true };
        var q = Engine(knob);
        q.Ignite(On());
        q.Extinguish();
        Assert.Equal("стало", _world["a"]);

        q.Ignite(On());
        knob.Stuck = false;
        q.Extinguish();

        Assert.Equal("было-a", _world["a"]);
    }

    [Fact]
    public void What_did_not_revert_at_once_is_retried_while_the_quasar_is_off()
    {
        var knob = new Knob("a", this) { Stuck = true };
        var q = Engine(knob);
        q.Ignite(On());
        q.Extinguish();
        q.Tick();
        Assert.True(q.HasLeftovers);

        knob.Stuck = false;
        q.Tick();

        Assert.Equal("было-a", _world["a"]);
        Assert.False(q.HasLeftovers);
    }

    [Fact]
    public void Calibration_cannot_run_during_a_game_and_recovers_after_interruption()
    {
        var q = Engine(new Knob("a", this));
        q.Ignite(On());
        Assert.Throws<InvalidOperationException>(() => q.Temporary("a", () => _world["a"], () => 1));
        q.Extinguish();
        Assert.Throws<OperationCanceledException>(() => q.Temporary<int>("a", () => _world["a"], () =>
        {
            Assert.True(Engine().HasLeftovers);
            _world["a"] = "во время калибровки";
            throw new OperationCanceledException();
        }));
        Assert.Equal("было-a", _world["a"]);
        Assert.False(q.HasLeftovers);
    }

    [Fact]
    public void Failed_journal_write_does_not_change_anything_even_to_revert()
    {
        var q = Engine(new Knob("a", this));
        Directory.CreateDirectory(Path.Combine(_folder, "quasar.json.new"));
        Assert.Equal(StageStatus.Failed, Assert.Single(q.Ignite(On())).Status);
        Assert.Empty(q.Extinguish());
        Assert.Empty(_log);
    }

    [Fact]
    public void A_locked_journal_cannot_be_forgotten_by_the_running_engine()
    {
        var q = Engine(new Knob("a", this));
        q.Ignite(On());
        var path = Path.Combine(_folder, "quasar.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(StageStatus.Failed, Assert.Single(q.Extinguish()).Status);
            Assert.True(q.HasLeftovers);
            Assert.Equal(StageStatus.Failed, Assert.Single(q.Last).Status);
        }
        q.Tick();
        Assert.False(q.HasLeftovers);
        Assert.Empty(q.Last);
    }

    [Fact]
    public void Damaged_journal_does_not_prevent_the_start_but_blocks_overwrite()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "quasar.json"), "{ оборвано на полусло");

        var q = Engine(new Knob("a", this));

        Assert.False(q.HasLeftovers);
        Assert.Equal(StageStatus.Failed, Assert.Single(q.Ignite(On())).Status);
        Assert.Empty(_log);
        Assert.Equal("{ оборвано на полусло", File.ReadAllText(Path.Combine(_folder, "quasar.json")));
    }
}
