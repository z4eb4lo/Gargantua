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
        public Action? BeforeWrite;
        public string Id => id;
        public string Title => "Ступень " + id;
        public string About => "";
        public Plan Prepare(Ignition x) => skip is null ? Plan.With(t._world[id]) : Plan.Skip(skip);

        public string Apply(Ignition x, string snapshot)
        {
            Assert.Contains(id, File.ReadAllText(Path.Combine(t._folder, "quasar.json")));
            BeforeWrite?.Invoke();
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_the_machine_owner_can_open_a_journal_and_act(bool sameUser)
    {
        var name = "Gargantua-Test-" + Guid.NewGuid().ToString("N");
        var stage = new Knob("a", this);
        using (var first = MachineOwner.TryEnter(name))
        {
            Assert.NotNull(first);
            Engine(stage).Ignite(On());
            using var second = MachineOwner.TryEnter(name);
            if (second != null)
            {
                if (sameUser) Engine(stage).Recover();
                else new QuasarEngine([stage], new(Path.Combine(_folder, "other", "quasar.json"))).Ignite(On());
            }
            Assert.Equal(["+a"], _log);
            Assert.False(Directory.Exists(Path.Combine(_folder, "other")));
        }
        using var next = MachineOwner.TryEnter(name);
        Assert.NotNull(next);
        Engine(stage).Recover();
        Engine(stage).Recover();
        Assert.Equal(["+a", "-a"], _log);
    }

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

    [Theory]
    [InlineData("exit")]
    [InlineData("stay")]
    [InlineData("disabled")]
    [InlineData("reused")]
    [InlineData("dismiss")]
    [InlineData("close")]
    public async Task Calibration_defers_game_until_another_observation(string mode)
    {
        using var sensors = new SensorHub(null);
        var watcher = new GameWatcher(() => [Genshin]);
        var settings = new QuasarSettings { Record = false };
        var engine = Engine(new Knob("a", this));
        using var controller = new QuasarController(engine, watcher, new(sensors, new(_folder), null), () => settings);
        using ManualResetEventSlim busy = new(), finish = new();
        var stop = TestContext.Current.CancellationToken;
        var tune = Task.Run(() => controller.Calibrate("a", () => "было-a", () =>
        {
            busy.Set();
            if (!finish.Wait(TimeSpan.FromSeconds(6), stop)) throw new TimeoutException();
            return 0;
        }), stop);
        Assert.True(busy.Wait(TimeSpan.FromSeconds(2), stop));
        int started = 0, beats = 0;
        watcher.Started += _ => started++;
        watcher.Beat += () => beats++;
        ProcessInfo game = new(123, 1, "GenshinImpact.exe", 0, 0, 0, 1, 1, WindowsSession.Id, @"E:\Genshin\GenshinImpact.exe");
        var poll = Task.Run(() => { watcher.Observe([game]); watcher.Observe([game]); }, stop);
        try
        {
            await poll.WaitAsync(TimeSpan.FromSeconds(1), stop);
            Assert.Equal((1, 1), (started, beats));
            Assert.Throws<InvalidOperationException>(() => controller.Repair(() => Assert.Fail()));
            if (mode == "dismiss") controller.Extinguish();
            if (mode == "close") controller.Dispose();
            if (mode == "exit") watcher.Observe([]);
            if (mode == "disabled") settings = settings with { Auto = [] };
            if (mode == "reused") watcher.Observe([game with { StartTicks = 99, Name = "other.exe" }]);
        }
        finally { finish.Set(); await tune; await poll; }
        Assert.Equal(["-a"], _log);
        watcher.Observe(mode is "exit" or "reused" ? [] : [game]);
        Assert.Equal(mode == "stay" ? QuasarMood.On : QuasarMood.Off, controller.Mood);
    }

    [Fact]
    public void Measurement_refuses_transitions_and_pending_rollback_without_running_the_load()
    {
        using var sensors = new SensorHub(null);
        var knob = new Knob("a", this) { Stuck = true };
        var engine = Engine(knob);
        using var controller = new QuasarController(engine, new(() => []), new(sensors, new(_folder), null), () => new());
        var attempts = 0;
        var runs = 0;
        void Check()
        {
            if (controller.Mood == QuasarMood.On) return;
            attempts++;
            Assert.Throws<InvalidOperationException>(() => controller.Measure(TestContext.Current.CancellationToken,
                (_, _) => ++runs, _ => Assert.Fail()));
        }
        controller.Changed += Check;
        controller.IgniteByHand();
        controller.Extinguish();
        controller.Changed -= Check;
        Assert.True(engine.HasLeftovers);
        Assert.True(attempts >= 3);
        Assert.Equal(0, runs);
        knob.Stuck = false;
        engine.Recover();
    }

    [Fact]
    public async Task Measure_names_a_busy_gate_as_another_operation()
    {
        using var sensors = new SensorHub(null);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var stop = TestContext.Current.CancellationToken;
        var knob = new Knob("a", this) { BeforeWrite = () => { entered.Set(); release.Wait(TimeSpan.FromSeconds(10), stop); } };
        var engine = Engine(knob);
        using var controller = new QuasarController(engine, new(() => []), new(sensors, new(_folder), null), () => new());
        var ignite = Task.Run(() => { controller.IgniteByHand(); return 0; }, stop);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        var error = Assert.Throws<InvalidOperationException>(() => controller.Measure(TestContext.Current.CancellationToken,
            (_, _) => 0, _ => Assert.Fail()));
        Assert.Contains("другой операцией", error.Message);
        release.Set();
        await ignite;
    }

    [Fact]
    public void Calibration_reports_probe_memory_and_rollback_failures_together()
    {
        var engine = Engine(new Knob("a", this) { Stuck = true });
        var path = Path.Combine(_folder, "tuning.txt");
        var memory = new Gargantua.Core.Audit.TuneMemory(path);
        var error = Assert.Throws<AggregateException>(() => engine.Temporary("a", () => "было-a", () =>
            memory.Run<int>(() => { File.WriteAllText(path, "changed"); throw new IOException("температура"); })));
        Assert.Contains("температура", error.ToString());
        Assert.Contains("tuning.txt", error.ToString());
        Assert.Contains("не отдаёт", error.ToString());
        Assert.True(engine.HasLeftovers);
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
        var beat = Task.Run(() => (engine.Tick(), engine.CanIgnite), stop);
        try
        {
            Assert.Same(beat, await Task.WhenAny(beat, Task.Delay(1500, stop)));
            Assert.Equal((false, false), await beat);
        }
        finally { finish.Set(); await tune; await beat; }
        Assert.True(engine.CanIgnite);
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
    public void Journal_that_appears_after_startup_is_not_replaced_by_a_new_profile()
    {
        var q = Engine(new Knob("a", this));
        Assert.True(q.CanIgnite);
        var path = Path.Combine(_folder, "quasar.json");
        new Journal(path).Put("b", "чужая попытка");
        var expected = File.ReadAllText(path);

        Assert.False(q.CanIgnite);
        var report = Assert.Single(q.Ignite(On()));

        Assert.Equal(StageStatus.Failed, report.Status);
        Assert.Contains("quasar.json", report.Detail);
        Assert.Empty(_log);
        Assert.False(q.IsOn);
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Throws<InvalidOperationException>(() => q.Temporary("a", () => "исходное", () => 1));
        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("quasar.json")]
    [InlineData("quasar.json.new")]
    public void A_conflict_stops_a_temporary_test_before_it_touches_the_device(string file)
    {
        var q = Engine(new Knob("a", this));
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, file), "обрыв");
        Assert.Throws<InvalidOperationException>(() => q.Temporary("a", () =>
        {
            _log.Add("снимок");
            return "было";
        }, () => 1));
        Assert.Empty(_log);
        Assert.Contains("quasar.json", q.JournalError);
    }

    [Theory]
    [InlineData("quasar.json")]
    [InlineData("quasar.json.new")]
    public void Damaged_files_found_at_ignition_remain_for_manual_recovery(string name)
    {
        var q = Engine(new Knob("a", this));
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "обрыв");
        Assert.Equal(StageStatus.Failed, Assert.Single(q.Ignite(On())).Status);
        Assert.Empty(_log);
        Assert.Contains("quasar.json", q.JournalError);
        Assert.Equal("обрыв", File.ReadAllText(path));
    }

    [Fact]
    public void Even_if_the_file_changes_during_play_restore_our_clocks_and_leave_the_new_file_intact()
    {
        var q = Engine(new Knob("a", this), new Knob("b", this));
        q.Ignite(On());
        var path = Path.Combine(_folder, "quasar.json");
        File.WriteAllText(path, "обрыв");
        var result = q.Extinguish();
        Assert.Equal(("было-a", "было-b"), (_world["a"], _world["b"]));
        Assert.Contains(result, r => r.Status == StageStatus.Failed);
        Assert.Equal("обрыв", File.ReadAllText(path));
        Assert.Contains("quasar.json", q.JournalError);
        var count = _log.Count;
        q.Tick();
        q.Ignite(On());
        Assert.Equal(count, _log.Count);
        Assert.False(q.IsOn);
        Assert.Equal("обрыв", File.ReadAllText(path));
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

    [Theory]
    [InlineData("""[{"Stage":"a","Snapshot":"lost","Snapshot":"second","At":"2026-01-02T03:04:05Z"}]""")]
    [InlineData("""[{"Stage":"b","Stage":"a","Snapshot":"first","At":"2026-01-02T03:04:05Z"}]""")]
    [InlineData("""[{"Stage":"a","Snapshot":"first"}]""")]
    [InlineData("""[{"Stage":"a","Snapshot":"  ","At":"2026-01-02T03:04:05Z"}]""")]
    public void An_ambiguous_journal_cannot_supply_a_recovery_value(string text)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "quasar.json");
        File.WriteAllText(path, text);
        var q = Engine(new Knob("a", this));
        q.Recover();
        q.Ignite(On());
        Assert.Empty(_log);
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Equal(StageStatus.Failed, Assert.Single(q.Last).Status);
    }

    [Fact]
    public void An_exclusive_writer_cannot_inherit_a_revision_for_the_old_journal()
    {
        var path = Path.Combine(_folder, "quasar.json");
        var journal = new Journal(path);
        journal.Put("a", "было-a");
        var changed = System.Text.Encoding.UTF8.GetBytes("""[{"Stage":"a","Snapshot":"чужое","At":"2026-01-02T03:04:05Z"}]""");
        using (var file = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            file.SetLength(0);
            file.Write(changed);
            file.Flush(true);
            Assert.Throws<InvalidOperationException>(() => journal.Remember("a", "уточнение"));
        }
        var engine = Engine(new Knob("a", this));
        engine.Recover();
        Assert.Empty(_log);
        Assert.NotNull(engine.JournalError);
        Assert.NotNull(journal.Check());
        Assert.Equal(changed, File.ReadAllBytes(path));
        Assert.True(File.Exists(path + ".new"));
    }

    [Fact]
    public void An_exclusive_lock_does_not_allow_overwriting_someone_elses_temporary_file()
    {
        var path = Path.Combine(_folder, "quasar.json");
        var journal = new Journal(path);
        journal.Put("a", "было-a");
        File.WriteAllText(path + ".new", "чужие данные");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<InvalidOperationException>(() => journal.Remember("a", "уточнение"));
        Assert.Equal("чужие данные", File.ReadAllText(path + ".new"));
        Assert.False(File.Exists(path + ".new.new"));
        Assert.NotNull(new Journal(path).Error);
    }

    [Fact]
    public void Refusal_by_the_driver_after_begin_is_cleanup_only_even_if_delete_fails()
    {
        var path = Path.Combine(_folder, "quasar.json");
        FileStream? held = null;
        var knob = new Knob("a", this)
        {
            BeforeWrite = () =>
            {
                held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                throw new StageChangedException("Временная схема уже занята");
            }
        };
        try { Assert.Equal(StageStatus.Failed, Assert.Single(Engine(knob).Ignite(On())).Status); }
        finally { held?.Dispose(); }
        Assert.NotNull(held);
        _world["a"] = "вручную";
        Engine(knob).Recover();
        Assert.Empty(_log);
        Assert.Equal("вручную", _world["a"]);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Unrelated_new_file_beside_a_valid_old_journal_blocks_recovery_without_losing_either()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "quasar.json");
        const string old = """[{"Stage":"a","Snapshot":"исходное","At":"2026-01-02T03:04:05Z"}]""";
        File.WriteAllText(path, old);
        var other = old.Replace("исходное", "постороннее");
        File.WriteAllText(path + ".new", other);
        var q = Engine(new Knob("a", this));
        q.Recover();
        Assert.Empty(_log);
        Assert.Contains("quasar.json", q.JournalError);
        Assert.Equal(old, File.ReadAllText(path));
        Assert.Equal(other, File.ReadAllText(path + ".new"));
        File.Delete(path + ".new");
        Engine(new Knob("a", this)).Recover();
        Assert.Equal("исходное", _world["a"]);
    }

    [Fact]
    public void An_interrupted_first_journal_write_is_preserved_and_explained()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "quasar.json.new");
        File.WriteAllText(path, "единственная копия");
        var q = Engine(new Knob("a", this));
        q.Ignite(On());
        Assert.Empty(_log);
        Assert.Contains("quasar.json.new", Assert.Single(q.Last).Detail);
        Assert.Equal("единственная копия", File.ReadAllText(path));
    }
}
