using Gargantua.Core.Audit;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Core.Quasar.Stages;

namespace Gargantua.Tests.Quasar;

public sealed class HardwareStageTests
{
    sealed class Card : IGpuControls
    {
        public int Watts = 130, Core = -30, Memory = 75, Ceiling = 140, Default = 130;
        public int Writes;
        public bool Stuck, Round, Unavailable, RoundReturn;
        public int? ResetCoreAtMemory;
        public Action? OnPowerRead;
        public Action<bool>? OnOffsetRead, OnOffsetWrite;
        public Action? OnPowerWrite;
        public GpuPowerRange Power()
        {
            OnPowerRead?.Invoke();
            return Unavailable ? throw new NvmlException("Power", 3, "недоступно") : new(110, Ceiling, Default, Watts);
        }
        public GpuOffset Offset(bool memory)
        {
            OnOffsetRead?.Invoke(memory);
            return new(memory ? Memory : Core, -500, 3000);
        }
        public void SetPower(int watts)
        {
            Writes++;
            if (!Stuck) Watts = Round && watts == 140 ? 138 : RoundReturn && watts == 130 ? 128 : watts;
            OnPowerWrite?.Invoke();
        }
        public void SetOffset(bool memory, int mhz)
        {
            Writes++;
            if (Stuck) return;
            if (memory) Memory = mhz; else Core = Round && mhz == 105 ? 90 : mhz;
            if (memory && mhz == ResetCoreAtMemory) Core = 0;
            if (!memory && RoundReturn && mhz == -30) Memory = 0;
            OnOffsetWrite?.Invoke(memory);
        }
    }

    static readonly Ignition Game = new(null, 0, new() { Off = [], CoreOffset = 105, MemoryOffset = 600 });

    [Theory]
    [InlineData("gpu-clocks", "{}")]
    [InlineData("gpu-clocks", """{"Core":45}""")]
    [InlineData("gpu-clocks", """{"Core":10,"Core":20,"Memory":400}""")]
    [InlineData("gpu-clocks", """{"Core":0,"Memory":100,"AppliedCore":105}""")]
    [InlineData("gpu-clocks", """{"Core":0,"Memory":100,"AppliedCore":105,"AppliedMemory":4000}""")]
    [InlineData("gpu-clocks", """{"Core":0,"Memory":100,"AppliedCore":-501,"AppliedMemory":600}""")]
    [InlineData("gpu-clocks", """{"Core":-501,"Memory":100}""")]
    [InlineData("gpu-clocks", """{"Core":17,"Memory":4000}""")]
    [InlineData("gpu-power", """{"Before":130}""")]
    [InlineData("gpu-power", """{"Target":140}""")]
    [InlineData("gpu-power", """{"Before":125,"Before":130,"Target":140}""")]
    [InlineData("gpu-power", """{"Before":141,"Target":140}""")]
    [InlineData("gpu-power", "0")]
    public void Damaged_snapshot_never_changes_the_card_or_disappears(string stage, string snapshot)
    {
        var card = new Card { Watts = 140, Core = 105, Memory = 600 };
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "quasar.json");
            new Journal(path).Put(stage, snapshot);
            var engine = new QuasarEngine([new GpuPowerStage(card), new GpuClocksStage(card)], new(path));

            var report = Assert.Single(engine.Recover());

            Assert.Equal((140, 105, 600), (card.Watts, card.Core, card.Memory));
            Assert.Equal(StageStatus.Failed, report.Status);
            Assert.True(engine.HasLeftovers);
            Assert.Equal(snapshot, Assert.Single(new Journal(path).Entries).Snapshot);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Values_outside_the_driver_range_are_refused_before_any_writes()
    {
        var card = new Card { Watts = 0, Memory = -900 };
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new QuasarEngine([new GpuPowerStage(card), new GpuClocksStage(card)], new(Path.Combine(folder, "quasar.json")));
            var report = engine.Ignite(Game);
            Assert.Equal((0, -30, -900), (card.Watts, card.Core, card.Memory));
            Assert.All(report, r => Assert.Equal(StageStatus.Failed, r.Status));
            Assert.False(engine.IsOn);
            Assert.False(engine.HasLeftovers);
            Assert.Throws<InvalidOperationException>(() => GpuClocksStage.Capture(card));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Missing_driver_readings_must_not_look_like_a_later_manual_change()
    {
        var card = new Card();
        var power = new GpuPowerStage(card);
        var clocks = new GpuClocksStage(card);
        var p = power.Prepare(Game).Snapshot!;
        var c = clocks.Prepare(Game).Snapshot!;
        power.Apply(Game, p);
        clocks.Apply(Game, c);
        card.Watts = 0;
        card.Memory = -901;

        Assert.Throws<InvalidOperationException>(() => power.Revert(p));
        Assert.Throws<InvalidOperationException>(() => clocks.Revert(c));
        Assert.Equal((0, 105, -901), (card.Watts, card.Core, card.Memory));

        card.Watts = 140;
        card.Memory = 600;
        clocks.Revert(c);
        power.Revert(p);
        Assert.Equal((130, -30, 75), (card.Watts, card.Core, card.Memory));
    }

    [Fact]
    public void Missing_limits_do_not_interrupt_other_checks_or_expose_fake_slider_values()
    {
        var card = new Card { Unavailable = true };
        Assert.Null(MachineReader.PowerLimits(card));
        card.Unavailable = false;
        Assert.Equal(130, MachineReader.PowerLimits(card)?.CurrentWatts);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 140)]
    [InlineData(150, 140)]
    [InlineData(110, 120)]
    public void Out_of_range_readings_have_no_power_controls(int watts, int max)
    {
        var card = new Card { Watts = watts, Ceiling = max };
        Assert.Null(MachineReader.PowerLimits(card));
    }

    [Theory]
    [InlineData("power")]
    [InlineData("clocks")]
    [InlineData("tune")]
    public void An_impossible_factory_limit_blocks_new_changes(string operation)
    {
        var card = new Card { Watts = 110, Ceiling = 120 };
        Assert.ThrowsAny<InvalidOperationException>(() =>
        {
            if (operation == "tune") GpuClocksStage.Capture(card);
            else
            {
                IStage stage = operation == "power" ? new GpuPowerStage(card) : new GpuClocksStage(card);
                var plan = stage.Prepare(Game);
                stage.Apply(Game, plan.Snapshot!);
            }
        });
        Assert.Equal(0, card.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Factory_limit_is_checked_again_before_writing_but_is_not_needed_to_revert(bool power)
    {
        var card = new Card();
        IStage stage = power ? new GpuPowerStage(card) : new GpuClocksStage(card);
        var plan = stage.Prepare(Game);
        card.Default = 0;
        Assert.ThrowsAny<InvalidOperationException>(() => stage.Apply(Game, plan.Snapshot!));
        Assert.Equal(0, card.Writes);

        card.Default = 130;
        stage.Apply(Game, plan.Snapshot!);
        card.Default = 0;
        stage.Revert(plan.Snapshot!);
        Assert.Equal((130, -30, 75), (card.Watts, card.Core, card.Memory));
    }

    [Fact]
    public void Absence_of_power_data_blocks_calibration_but_not_clock_recovery()
    {
        var card = new Card();
        var stage = new GpuClocksStage(card);
        var plan = stage.Prepare(Game);
        stage.Apply(Game, plan.Snapshot!);
        card.Unavailable = true;
        Assert.Throws<NvmlException>(() => GpuClocksStage.Capture(card));
        stage.Revert(plan.Snapshot!);
        Assert.Equal((-30, 75), (card.Core, card.Memory));
    }

    [Fact]
    public void A_memory_write_that_resets_the_core_is_not_a_successful_ignition()
    {
        var card = new Card { ResetCoreAtMemory = 600 };
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new QuasarEngine([new GpuClocksStage(card)], new(Path.Combine(folder, "quasar.json")));
            var report = Assert.Single(engine.Ignite(Game));
            Assert.Equal(StageStatus.Failed, report.Status);
            Assert.Equal((-30, 75), (card.Core, card.Memory));
            Assert.False(engine.IsOn);
            Assert.False(engine.HasLeftovers);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restore_keeps_both_clocks_even_if_the_driver_resets_the_core_when_restoring_memory(bool changed)
    {
        var card = new Card { ResetCoreAtMemory = 75 };
        var stage = new GpuClocksStage(card);
        var plan = stage.Prepare(Game);
        stage.Apply(Game, plan.Snapshot!);
        if (changed) card.Core = 45;
        stage.Revert(plan.Snapshot!);
        Assert.Equal((changed ? 45 : -30, 75), (card.Core, card.Memory));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Losing_limits_between_prepare_and_apply_does_not_undo_someone_elses_change(bool power, bool unavailable)
    {
        var card = new Card();
        var calls = 0;
        card.OnPowerRead = () =>
        {
            if (++calls == 2) (card.Default, card.Watts, card.Core, card.Unavailable) = (0, 125, 45, unavailable);
        };
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            IStage stage = power ? new GpuPowerStage(card) : new GpuClocksStage(card);
            var engine = new QuasarEngine([stage], new(Path.Combine(folder, "quasar.json")));
            var report = Assert.Single(engine.Ignite(Game));
            Assert.Equal(StageStatus.Failed, report.Status);
            Assert.Equal(0, card.Writes);
            Assert.Equal((125, 45, 75), (card.Watts, card.Core, card.Memory));
            Assert.False(engine.HasLeftovers);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Refused_apply_only_retries_cleanup_even_after_restart(bool power, bool restart)
    {
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "quasar.json");
        var card = new Card();
        var other = new Card();
        FileStream? held = null;
        var reads = 0;
        card.OnPowerRead = () =>
        {
            if (++reads != 2) return;
            held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            (card.Watts, card.Core) = (125, 45);
        };
        QuasarEngine Start() => new(power
            ? [new GpuClocksStage(other), new GpuPowerStage(card)]
            : [new GpuPowerStage(other), new GpuClocksStage(card)], new(path));
        try
        {
            var engine = Start();
            Assert.Equal([StageStatus.Applied, StageStatus.Failed], engine.Ignite(Game).Select(r => r.Status));
            Assert.NotNull(held);
            held.Dispose();
            if (restart) engine = Start();
            engine.Extinguish();
            Assert.Equal(0, card.Writes);
            Assert.Equal((125, 45), (card.Watts, card.Core));
            Assert.Equal((130, -30, 75), (other.Watts, other.Core, other.Memory));
            Assert.False(File.Exists(path));
        }
        finally { held?.Dispose(); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false, false, FileShare.Read)]
    [InlineData(true, false, FileShare.Read)]
    [InlineData(true, true, FileShare.Read)]
    [InlineData(false, false, FileShare.None)]
    [InlineData(true, false, FileShare.None)]
    [InlineData(true, true, FileShare.None)]
    public void Rollback_remembers_the_measured_limit_if_the_journal_is_locked(bool restart, bool manual, FileShare sharing)
    {
        var card = new Card();
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "quasar.json");
            var engine = new QuasarEngine([new GpuPowerStage(card)], new(path));
            Assert.Equal(StageStatus.Applied, Assert.Single(engine.Ignite(Game)).Status);
            var original = File.ReadAllText(path);
            card.RoundReturn = true;
            using (File.Open(path, FileMode.Open, FileAccess.Read, sharing))
            {
                Assert.Equal(StageStatus.Failed, Assert.Single(engine.Extinguish()).Status);
                Assert.Equal(128, card.Watts);
            }
            Assert.Equal(original, File.ReadAllText(path));
            card.RoundReturn = false;
            if (manual) card.Watts = 125;
            if (restart) engine = new([new GpuPowerStage(card)], new(path));
            Assert.True(engine.Tick());
            Assert.Equal(manual ? 125 : 130, card.Watts);
            Assert.False(engine.HasLeftovers);
            Assert.False(File.Exists(path));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("родитель")]
    [InlineData("снимок")]
    [InlineData("после чтения")]
    [InlineData("обрыв")]
    public void Recovery_refuses_a_mismatched_or_damaged_revision(string conflict)
    {
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "quasar.json");
            var card = new Card();
            QuasarEngine Start() => new([new GpuPowerStage(card)], new(path));
            var engine = Start();
            engine.Ignite(Game);
            card.RoundReturn = true;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) engine.Extinguish();
            card.RoundReturn = false;
            var next = conflict == "после чтения" ? Start() : null;
            if (conflict == "родитель") File.AppendAllText(path, " ");
            else if (conflict == "обрыв") File.WriteAllText(path + ".new.new", "{");
            else File.WriteAllText(path + ".new", File.ReadAllText(path + ".new").Replace("130", "120"));
            var files = Directory.GetFiles(folder).ToDictionary(p => p, File.ReadAllText);
            next ??= Start();
            next.Recover();
            Assert.Equal(128, card.Watts);
            Assert.NotNull(next.JournalError);
            foreach (var (file, text) in files) Assert.Equal(text, File.ReadAllText(file));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false, FileShare.Read)]
    [InlineData(true, FileShare.Read)]
    [InlineData(false, FileShare.None)]
    [InlineData(true, FileShare.None)]
    public void Locked_journal_keeps_both_intermediate_values_across_restart(bool manual, FileShare sharing)
    {
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "quasar.json");
            var card = new Card();
            QuasarEngine Start() => new([new GpuPowerStage(card), new GpuClocksStage(card)], new(path));
            var engine = Start();
            engine.Ignite(Game);
            card.RoundReturn = true;
            using (File.Open(path, FileMode.Open, FileAccess.Read, sharing))
                Assert.All(engine.Extinguish(), r => Assert.Equal(StageStatus.Failed, r.Status));
            Assert.Equal((128, -30, 0), (card.Watts, card.Core, card.Memory));
            if (manual) (card.Memory, card.Watts) = (150, 125);
            card.RoundReturn = false;
            var next = Start();
            next.Recover();
            Assert.Equal(manual ? (125, -30, 150) : (130, -30, 75), (card.Watts, card.Core, card.Memory));
            Assert.True(next.CanIgnite);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Recovery_knows_what_the_driver_actually_left_after_a_failed_return(bool power, bool manual)
    {
        var card = new Card();
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "quasar.json");
            QuasarEngine Start() => new([power ? new GpuPowerStage(card) : new GpuClocksStage(card)], new(path));
            var engine = Start();
            Assert.Equal(StageStatus.Applied, Assert.Single(engine.Ignite(Game)).Status);
            card.RoundReturn = true;
            Assert.Equal(StageStatus.Failed, Assert.Single(engine.Extinguish()).Status);
            Assert.True(engine.HasLeftovers);
            Assert.Equal(power ? (128, -30, 75) : (130, -30, 0), (card.Watts, card.Core, card.Memory));
            if (manual) (card.Watts, card.Memory) = (125, 150);
            card.RoundReturn = false;
            var restarted = Start();
            Assert.Equal(StageStatus.Reverted, Assert.Single(restarted.Recover()).Status);
            Assert.Equal(manual ? (125, -30, 150) : (130, -30, 75), (card.Watts, card.Core, card.Memory));
            Assert.False(restarted.HasLeftovers);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("power", false)]
    [InlineData("power", true)]
    [InlineData("core", false)]
    [InlineData("core", true)]
    [InlineData("memory", false)]
    [InlineData("memory", true)]
    public void Unknown_return_requires_confirmation_after_restart(string part, bool legacy)
    {
        var card = new Card();
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "quasar.json");
        var power = part == "power";
        QuasarEngine Start() => new([power ? new GpuPowerStage(card) : new GpuClocksStage(card)], new(path));
        try
        {
            if (legacy)
                new Journal(path).Put(power ? "gpu-power" : "gpu-clocks", power ? "130" : """{"Core":-30,"Memory":75}""");
            var engine = Start();
            if (!legacy) Assert.Equal(StageStatus.Applied, Assert.Single(engine.Ignite(Game)).Status);
            card.Watts = 140;
            card.Core = part == "memory" && !legacy ? 45 : 105;
            card.Memory = part == "core" && !legacy ? 150 : 600;
            card.Writes = 0;
            int reads = 0;
            void Lost() { reads++; throw new IOException("датчик"); }
            card.OnPowerWrite = () => { card.Watts = 128; card.OnPowerRead = Lost; throw new IOException("драйвер"); };
            card.OnOffsetWrite = memory =>
            {
                if (memory != (part == "memory")) return;
                if (memory) card.Memory = 0; else card.Core = 0;
                card.OnOffsetRead = m => { if (m) Lost(); };
                throw new IOException("драйвер");
            };
            using (legacy ? null : File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var failed = Assert.Single(legacy ? engine.Recover() : engine.Extinguish());
                Assert.Equal(StageStatus.Failed, failed.Status);
                Assert.Contains("драйвер", failed.Detail);
            }
            Assert.Equal(2, reads);
            card.OnPowerRead = card.OnPowerWrite = null;
            card.OnOffsetRead = card.OnOffsetWrite = null;
            card.Writes = 0;
            foreach (var retry in new[] { Start(), Start() })
            {
                var report = Assert.Single(retry.Recover());
                Assert.Equal(StageStatus.Failed, report.Status);
                Assert.Contains(power ? "130" : part == "memory" && !legacy ? "45" : "-30", report.Detail);
                Assert.True(retry.HasLeftovers);
                Assert.Equal(0, card.Writes);
                card.Watts = 125;
                card.Core = 15;
            }
            card.Watts = 130;
            card.Core = part == "memory" && !legacy ? 45 : -30;
            card.Memory = part == "core" && !legacy ? 150 : 75;
            Assert.Equal(StageStatus.Reverted, Assert.Single(Start().Recover()).Status);
            Assert.Equal(0, card.Writes);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Legacy_power_return_points_at_the_old_record_not_a_plain_target()
    {
        var card = new Card { Watts = 140 };
        var power = new GpuPowerStage(card);
        card.OnPowerWrite = () =>
        {
            card.Watts = 128;
            card.OnPowerRead = () => throw new IOException("датчик");
            throw new IOException("драйвер");
        };
        var error = Assert.Throws<StageRetryException>(() => power.Revert("130"));
        Assert.Contains("драйвер", error.Message);
        Assert.Contains("старой записи", error.Message);
        Assert.Contains("130", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reached_goal_with_driver_error_is_confirmed_without_a_second_write(bool power)
    {
        Replay(power, card =>
        {
            card.OnPowerWrite = () => throw new IOException("драйвер");
            card.OnOffsetWrite = memory => { if (!memory) throw new IOException("драйвер"); };
        }, card => Assert.Equal((130, -30, 75), (card.Watts, card.Core, card.Memory)),
            card => Assert.Equal(0, card.Writes), "драйвер");
    }

    [Fact]
    public void Unverified_clock_return_cannot_reapply_a_superseded_pair_after_a_manual_edit()
    {
        var card = new Card();
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        QuasarEngine Start() => new([new GpuPowerStage(card), new GpuClocksStage(card)], new(Path.Combine(folder, "quasar.json")));
        try
        {
            var engine = Start();
            engine.Ignite(Game);
            card.Core = 45;
            card.OnOffsetWrite = _ => card.OnOffsetRead = memory => { if (memory) throw new IOException("датчик"); };
            engine.Extinguish();
            Assert.Equal(130, card.Watts);
            Assert.True(engine.HasLeftovers);
            card.OnOffsetRead = card.OnOffsetWrite = null;
            (card.Core, card.Memory, card.Writes) = (105, 600, 0);
            Assert.Equal(StageStatus.Failed, Assert.Single(Start().Recover()).Status);
            Assert.Equal(0, card.Writes);
            (card.Core, card.Memory) = (45, 75);
            Assert.Equal(StageStatus.Reverted, Assert.Single(Start().Recover()).Status);
            Assert.Equal(0, card.Writes);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    static void Replay(bool power, Action<Card> fail, Action<Card> beforeRestart, Action<Card> recovered,
        string diagnostic = "", bool locked = false)
    {
        var card = new Card();
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "quasar.json");
        QuasarEngine Start() => new([power ? new GpuPowerStage(card) : new GpuClocksStage(card)], new(path));
        try
        {
            var engine = Start();
            Assert.Equal(StageStatus.Applied, Assert.Single(engine.Ignite(Game)).Status);
            card.Writes = 0;
            fail(card);
            using (locked ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            {
                var report = Assert.Single(engine.Extinguish());
                Assert.Equal(StageStatus.Failed, report.Status);
                if (diagnostic != "") Assert.Contains(diagnostic, report.Detail);
            }
            Assert.True(engine.HasLeftovers);
            Assert.True(File.Exists(path));
            card.OnOffsetRead = card.OnOffsetWrite = null;
            card.OnPowerRead = card.OnPowerWrite = null;
            card.RoundReturn = card.Stuck = false;
            beforeRestart(card);
            card.Writes = 0;
            var next = Start();
            Assert.Equal(StageStatus.Reverted, Assert.Single(next.Recover()).Status);
            recovered(card);
            Assert.False(next.HasLeftovers);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(105, null, -30, false)]
    [InlineData(45, null, 45, true)]
    [InlineData(105, 15, 15, false)]
    [InlineData(105, 105, 105, true)]
    public void Failed_core_write_remembers_the_reset_and_respects_later_edits(int core, int? edit, int expected, bool locked)
    {
        Replay(false, card =>
        {
            card.Core = core;
            card.ResetCoreAtMemory = 75;
            card.OnOffsetWrite = memory =>
            {
                if (memory) return;
                card.Core = 0;
                throw new NvmlException("SetCore", 3, "отказ");
            };
        }, card =>
        {
            Assert.Equal((0, 75, 2), (card.Core, card.Memory, card.Writes));
            if (edit.HasValue) card.Core = edit.Value;
        }, card => Assert.Equal((expected, 75, edit.HasValue ? 0 : 1), (card.Core, card.Memory, card.Writes)), "SetCore", locked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_memory_write_still_restores_core_and_reports_first_failure(bool coreFails)
    {
        Replay(false, card => card.OnOffsetWrite = memory =>
        {
            if (memory)
            {
                card.Memory = 60;
                throw new NvmlException("SetMemory", 3, "отказ");
            }
            if (coreFails) throw new NvmlException("SetCore", 3, "отказ");
        }, card => Assert.Equal((-30, 60, 2), (card.Core, card.Memory, card.Writes)),
            card => Assert.Equal((-30, 75), (card.Core, card.Memory)), "SetMemory");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(125)]
    [InlineData(140)]
    public void Failed_power_write_remembers_actual_limit_until_edited(int? edit)
    {
        Replay(true, card =>
        {
            card.RoundReturn = true;
            card.OnPowerWrite = () => throw new NvmlException("SetPower", 3, "отказ");
        }, card =>
        {
            Assert.Equal((128, 1), (card.Watts, card.Writes));
            if (edit.HasValue) card.Watts = edit.Value;
        }, card => Assert.Equal((edit ?? 130, edit.HasValue ? 0 : 1), (card.Watts, card.Writes)), "SetPower");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void First_bad_verification_gets_one_more_read_for_recovery(bool power, bool zero)
    {
        var reads = 0;
        Replay(power, card =>
        {
            card.RoundReturn = true;
            void Read()
            {
                if (++reads == 1 && !zero) throw new NvmlException("Read", 3, "отказ");
                if (zero) card.Watts = reads == 1 ? 0 : 128;
            }
            card.OnPowerWrite = () => card.OnPowerRead = Read;
            card.OnOffsetWrite = memory => { if (!memory) card.OnOffsetRead = m => { if (m) Read(); }; };
        }, card =>
        {
            Assert.Equal(2, reads);
            Assert.Equal(power ? 1 : 2, card.Writes);
        }, card => Assert.Equal((130, -30, 75), (card.Watts, card.Core, card.Memory)), zero ? "" : "Read");
    }

    [Theory]
    [InlineData(true, "unchanged")]
    [InlineData(false, "unchanged")]
    [InlineData(true, "missing")]
    [InlineData(false, "invalid")]
    [InlineData(true, "before")]
    [InlineData(false, "before")]
    public void Unconfirmed_return_keeps_original_retry_and_never_writes_after_failed_precheck(bool power, string fault)
    {
        var reads = 0;
        Replay(power, card =>
        {
            card.Stuck = fault == "unchanged";
            card.OnPowerRead = () =>
            {
                if (fault == "before" || fault == "missing" && card.Writes > 0)
                {
                    reads++;
                    throw new NvmlException("Power", 3, "отказ");
                }
            };
            card.OnOffsetRead = memory =>
            {
                if (!memory) return;
                if (fault == "before" && ++reads == 2) throw new NvmlException("Offset", 3, "отказ");
                if (fault == "invalid" && card.Writes == 2) { reads++; card.Memory = 4000; }
            };
        }, card =>
        {
            if (fault == "before") Assert.Equal(0, card.Writes);
            if (fault is "missing" or "invalid") Assert.Equal(2, reads);
            if (power) card.Watts = 140;
            else (card.Core, card.Memory) = (105, 600);
        }, card => Assert.Equal((130, -30, 75), (card.Watts, card.Core, card.Memory)));
    }

    [Fact]
    public void Power_target_is_checked_again_if_the_driver_changes_its_limits()
    {
        var card = new Card();
        var power = new GpuPowerStage(card);
        var plan = power.Prepare(Game);
        card.Ceiling = 135;
        Assert.ThrowsAny<InvalidOperationException>(() => power.Apply(Game, plan.Snapshot!));
        Assert.Equal(0, card.Writes);
        Assert.Equal(130, card.Watts);
    }

    [Fact]
    public void Unsupported_memory_target_must_not_even_temporarily_change_the_core()
    {
        var card = new Card();
        var request = Game with { Settings = Game.Settings with { MemoryOffset = 3500 } };
        var clocks = new GpuClocksStage(card);
        Assert.Throws<InvalidOperationException>(() =>
        {
            var plan = clocks.Prepare(request);
            clocks.Apply(request, plan.Snapshot!);
        });
        Assert.Equal(0, card.Writes);
        Assert.Equal((-30, 75), (card.Core, card.Memory));
    }

    [Fact]
    public void Changed_request_after_prepare_must_not_install_values_missing_from_the_journal()
    {
        var card = new Card();
        var clocks = new GpuClocksStage(card);
        var plan = clocks.Prepare(Game);
        var later = Game with { Settings = Game.Settings with { MemoryOffset = 850 } };
        clocks.Apply(later, plan.Snapshot!);
        Assert.Equal((105, 600), (card.Core, card.Memory));
        clocks.Revert(plan.Snapshot!);
        Assert.Equal((-30, 75), (card.Core, card.Memory));
    }

    [Fact]
    public void Already_set_offsets_do_not_count_as_an_applied_stage()
    {
        var plan = new GpuClocksStage(new Card { Core = 105, Memory = 600 }).Prepare(Game);
        Assert.Null(plan.Snapshot);
        Assert.NotEmpty(plan.Reason!);
    }

    [Fact]
    public void Legacy_and_pending_snapshots_still_restore_the_card()
    {
        var card = new Card { Watts = 140, Core = 105, Memory = 600 };
        new GpuPowerStage(card).Revert("130");
        new GpuClocksStage(card).Revert("""{"Core":-30,"Memory":75}""");
        Assert.Equal((130, -30, 75), (card.Watts, card.Core, card.Memory));
    }

    [Fact]
    public void A_missing_display_mode_is_not_a_completed_rollback()
    {
        Assert.Throws<InvalidDataException>(() => new ScreenStage().Revert("{}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Revert_respects_later_manual_changes(bool changed)
    {
        var card = new Card();
        var power = new GpuPowerStage(card);
        var clocks = new GpuClocksStage(card);
        var p = power.Prepare(Game).Snapshot!;
        var c = clocks.Prepare(Game).Snapshot!;
        power.Apply(Game, p);
        clocks.Apply(Game, c);
        Assert.Equal((140, 105, 600), (card.Watts, card.Core, card.Memory));
        if (changed) (card.Watts, card.Core) = (120, 45);
        clocks.Revert(c);
        power.Revert(p);
        Assert.Equal(changed ? (120, 45, 75) : (130, -30, 75), (card.Watts, card.Core, card.Memory));
    }

    [Fact]
    public void Driver_rounding_is_rolled_back_even_if_the_requested_value_was_never_seen()
    {
        var card = new Card { Round = true };
        var folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new QuasarEngine([new GpuPowerStage(card), new GpuClocksStage(card)], new(Path.Combine(folder, "quasar.json")));
            var report = engine.Ignite(Game);
            Assert.All(report, r => Assert.Equal(StageStatus.Failed, r.Status));
            Assert.Equal((130, -30, 75), (card.Watts, card.Core, card.Memory));
            Assert.False(engine.IsOn);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Unconfirmed_driver_write_is_not_reported_as_success()
    {
        var card = new Card();
        var power = new GpuPowerStage(card);
        var clocks = new GpuClocksStage(card);
        var p = power.Prepare(Game).Snapshot!;
        var c = clocks.Prepare(Game).Snapshot!;
        power.Apply(Game, p);
        card.Stuck = true;
        Assert.Throws<InvalidOperationException>(() => power.Revert(p));
        Assert.Throws<InvalidOperationException>(() => clocks.Apply(Game, c));
        Assert.Throws<InvalidOperationException>(() => new GpuPowerStage(null).Revert(p));
    }
}
