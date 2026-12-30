using Gargantua.Core.Audit;
using Gargantua.Core.Platform;

namespace Gargantua.Tests.Audit;

public class TunerTests
{
    /// Карта с известными пределами: выше coreLimit ошибается в вычислениях, выше coreCrash роняет драйвер, выше memoryPeak замедляется.
    sealed class FakeCard(int coreLimit, int coreCrash, int memoryPeak) : ITunable
    {
        public int Core, Memory, HighestCore, HighestMemory;
        public readonly List<(int Core, int Memory)> Tried = [];
        public readonly List<(int Core, int Memory)> Writes = [];
        public Func<Trial, Trial>? Reading { get; init; }
        public Func<Trial, Trial>? LongReading { get; init; }
        public bool LoseClocksDuringTrial;

        public int Temperature { get; set; } = 55;
        public GpuPowerRange Power { get; set; } = new(110, 140, 130, 130);
        public (int Min, int Max) CoreRange { get; set; } = (-1000, 1000);
        public (int Min, int Max) MemoryRange { get; set; } = (-2000, 6000);
        public (int Core, int Memory) Current => (Core, Memory);

        public void Set(int core, int memory)
        {
            Writes.Add((core, memory));
            (Core, Memory) = (core, memory);
        }

        public Trial Run(TimeSpan time, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            Tried.Add((Core, Memory));
            HighestCore = Math.Max(HighestCore, Core);
            HighestMemory = Math.Max(HighestMemory, Memory);
            if (Core >= coreCrash) throw new GpuLostException(unchecked((int)0x887A0005));
            var bandwidth = Memory <= memoryPeak ? 300 * (1 + Memory / 10_000.0) : 300 * (1 + memoryPeak / 10_000.0) * (1 - (Memory - memoryPeak) / 2_000.0);
            var trial = new Trial(Core > coreLimit ? 3 : 0, 1000 * (1 + Core / 3000.0), bandwidth, 70, 140, 2900 + Core);
            if (LoseClocksDuringTrial) (Core, Memory) = (0, 0);
            if (time.TotalSeconds >= 40 && LongReading is not null) return LongReading(trial);
            return Reading?.Invoke(trial) ?? trial;
        }
    }

    static TuneResult Tune(FakeCard card, TuneLimits? limits = null) => new Tuner(card, limits ?? new()).Run(null, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("power")]
    [InlineData("hot")]
    [InlineData("cold")]
    [InlineData("core")]
    [InlineData("memory")]
    [InlineData("factory-core")]
    [InlineData("factory-memory")]
    public void The_card_is_never_written_if_the_first_probe_is_unsafe(string problem)
    {
        var card = new FakeCard(170, 400, 1200) { Core = -45, Memory = 75 };
        switch (problem)
        {
            case "power": card.Power = new(110, 120, 130, 110); break;
            case "hot": card.Temperature = 83; break;
            case "cold": card.Temperature = 0; break;
            case "core": card.CoreRange = (-30, 1000); break;
            case "memory": card.MemoryRange = (-2000, 50); break;
            case "factory-core": card.CoreRange = (-1000, -30); break;
            case "factory-memory": card.MemoryRange = (50, 6000); break;
        }
        Assert.Throws<InvalidOperationException>(() => Tune(card));
        Assert.Empty(card.Writes);
        Assert.Empty(card.Tried);
    }

    [Theory]
    [InlineData("power")]
    [InlineData("temperature")]
    [InlineData("range")]
    public void The_driver_is_checked_again_before_each_increase(string problem)
    {
        var card = new FakeCard(170, 400, 1200) { Core = -45, Memory = 75 };
        Assert.Throws<InvalidOperationException>(() => new Tuner(card, new()).Run(s =>
        {
            if (s is not { Core: 90, Ok: null }) return;
            if (problem == "power") card.Power = default;
            if (problem == "temperature") card.Temperature = 84;
            if (problem == "range") card.CoreRange = (-1000, 60);
        }, TestContext.Current.CancellationToken));
        Assert.DoesNotContain((90, 0), card.Writes);
        Assert.Equal([(0, 0), (45, 0)], card.Tried);
        Assert.Equal((-45, 75), card.Current);
    }

    [Fact]
    public void The_driver_must_still_confirm_the_offsets_after_the_trial()
    {
        var card = new FakeCard(170, 400, 1200) { Core = -45, Memory = 75, LoseClocksDuringTrial = true };
        Assert.Throws<InvalidOperationException>(() => Tune(card));
        Assert.Equal([(0, 0), (45, 0)], card.Tried);
        Assert.Equal((-45, 75), card.Current);
    }

    [Fact]
    public void Cancelling_before_the_first_probe_does_not_send_an_unnecessary_restore()
    {
        var card = new FakeCard(170, 400, 1200) { Core = -30, Memory = 150 };
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => new Tuner(card, new()).Run(_ => cancel.Cancel(), cancel.Token));
        Assert.Empty(card.Writes);
        Assert.Equal((-30, 150), card.Current);
    }

    [Theory]
    [InlineData(960)]
    [InlineData(1000)]
    [InlineData(1002)]
    public void Correct_answers_do_not_justify_increasing_a_core_that_is_not_getting_faster(int speed)
    {
        var card = new FakeCard(1000, 400, 1200)
        {
            Reading = t => t.Mhz == 2900 ? t : t with { Compute = speed },
        };
        var result = Tune(card);
        Assert.Equal(0, result.Core);
        Assert.Equal(45, card.HighestCore);
        Assert.True(result.Memory > 0);
        Assert.Contains(result.Steps, s => s is { Phase: TunePhase.Core, Ok: false } && s.Note.Length > 0);
    }

    [Theory]
    [InlineData(980, 340)]
    [InlineData(1100, 280)]
    [InlineData(1002, 300.6)]
    public void A_long_probe_without_a_real_gain_cannot_recommend_an_overclock(double compute, double bandwidth)
    {
        var card = new FakeCard(170, 400, 1200)
        {
            Core = -60, Memory = 150,
            LongReading = t => t with { Compute = compute, Bandwidth = bandwidth },
        };
        var result = Tune(card);
        Assert.Equal((0, 0), (result.Core, result.Memory));
        Assert.Equal((0d, 0d), (result.ComputeGain, result.BandwidthGain));
        Assert.Contains(result.Steps, s => s is { Phase: TunePhase.Proof, Ok: false } && s.Note.Length > 0);
        Assert.Equal((-60, 150), card.Current);
    }

    [Fact]
    public void A_slow_first_reading_cannot_turn_normal_performance_into_a_large_gain()
    {
        var first = true;
        var card = new FakeCard(170, 400, 1200)
        {
            Reading = t =>
            {
                if (!first) return t;
                first = false;
                return t with { Compute = 600, Bandwidth = 180 };
            },
        };
        var result = Tune(card);
        Assert.Equal((90, 900), (result.Core, result.Memory));
        Assert.Equal(0.03, result.ComputeGain, 5);
        Assert.Equal(0.09, result.BandwidthGain, 5);
        Assert.Equal((0, 0), card.Current);
    }

    [Fact]
    public void A_factory_recheck_without_a_gain_cannot_recommend_an_overclock()
    {
        var first = true;
        var card = new FakeCard(170, 400, 1200)
        {
            Core = -30, Memory = 75,
            Reading = t =>
            {
                if (!first) return t;
                first = false;
                return t with { Compute = 600, Bandwidth = 180 };
            },
            LongReading = t => t with { Compute = 1000, Bandwidth = 300 },
        };
        var result = Tune(card);
        Assert.Equal((0, 0), (result.Core, result.Memory));
        Assert.Equal((0d, 0d), (result.ComputeGain, result.BandwidthGain));
        Assert.Equal((-30, 75), card.Current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_power_limit_change_during_proof_makes_the_comparison_unusable(bool lost)
    {
        FakeCard? card = null;
        card = new FakeCard(170, 400, 1200)
        {
            Core = -45, Memory = 75,
            LongReading = t =>
            {
                card!.Power = lost ? default : new(110, 140, 130, 140);
                return t;
            },
        };
        var error = Assert.Throws<InvalidOperationException>(() => Tune(card));
        Assert.Contains("мощност", error.Message);
        Assert.Equal((-45, 75), card.Current);
    }

    [Fact]
    public void A_slower_pair_is_stepped_back_and_verified_again()
    {
        var card = new FakeCard(170, 400, 1200)
        {
            LongReading = t => t.Mhz > 2950 ? t with { Compute = 990 } : t,
        };
        var result = Tune(card);
        Assert.Equal((45, 600), (result.Core, result.Memory));
        Assert.Equal([false, true], result.Steps.Where(s => s.Phase == TunePhase.Proof).Select(s => s.Ok!.Value));
        Assert.True(result.ComputeGain > 0.01 && result.BandwidthGain > 0.05);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(83)]
    [InlineData(95)]
    public void Missing_or_high_temperature_stops_the_test_and_returns_previous_clocks(int temperature)
    {
        var card = new FakeCard(170, 400, 1200)
        {
            Core = -45, Memory = 75,
            Reading = t => t.Mhz == 2900 ? t : t with { Temperature = temperature },
        };
        var error = Assert.Throws<InvalidOperationException>(() => Tune(card));
        Assert.Contains("температур", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([(0, 0), (45, 0)], card.Tried);
        Assert.Equal((-45, 75), card.Current);
    }

    [Theory]
    [InlineData(0, 120)]
    [InlineData(100, 0)]
    [InlineData(double.NaN, 130)]
    [InlineData(90, double.PositiveInfinity)]
    public void An_invalid_baseline_cannot_be_used_to_calculate_gains(double compute, double bandwidth)
    {
        var card = new FakeCard(170, 400, 1200)
        {
            Reading = t => t with { Compute = compute, Bandwidth = bandwidth },
        };
        Assert.Throws<InvalidOperationException>(() => Tune(card));
        Assert.Equal((0, 0), Assert.Single(card.Tried));
    }

    [Fact]
    public void Result_stays_below_the_point_where_the_card_starts_to_err()
    {
        var card = new FakeCard(coreLimit: 170, coreCrash: 400, memoryPeak: 1200);

        var r = Tune(card);

        Assert.InRange(r.Core, 60, 170 - Tuner.CoreMargin);
        Assert.InRange(r.Memory, 400, 1200);
        Assert.True(r.ComputeGain > 0.01);
        Assert.True(r.BandwidthGain > 0.02);
    }

    [Fact]
    public void Driver_reset_stops_the_climb_and_steps_well_back()
    {
        var card = new FakeCard(coreLimit: 1000, coreCrash: 180, memoryPeak: 800);

        var r = Tune(card);

        Assert.True(r.Core <= 180 - Tuner.CoreMargin, $"итог {r.Core}");
        Assert.Equal(1, card.Tried.Count(t => t.Core >= 180));
        Assert.Equal(1, r.Resets);
    }

    [Fact]
    public void Card_without_headroom_is_left_at_factory_clocks()
    {
        var r = Tune(new FakeCard(coreLimit: 10, coreCrash: 30, memoryPeak: 0));

        Assert.Equal((0, 0), (r.Core, r.Memory));
    }

    [Fact]
    public void Climb_never_goes_beyond_the_allowed_ceiling()
    {
        var card = new FakeCard(5000, 5000, 9000);

        Tune(card, new() { MaxCore = 120, MaxMemory = 600 });

        Assert.Equal((120, 600), (card.HighestCore, card.HighestMemory));
    }

    [Fact]
    public void Cancellation_after_proof_does_not_publish_a_successful_tune()
    {
        using var cancel = new CancellationTokenSource();
        var card = new FakeCard(170, 400, 1200) { Core = -15, Memory = 75 };
        Assert.Throws<OperationCanceledException>(() => new Tuner(card, new()).Run(s =>
        {
            if (s is { Phase: TunePhase.Proof, Ok: true }) cancel.Cancel();
            Assert.NotEqual(TunePhase.Done, s.Phase);
        }, cancel.Token));
        Assert.Equal((-15, 75), card.Current);
    }

    [Fact]
    public void Cancellation_restores_existing_offsets_and_never_tries_the_cancelled_point()
    {
        var card = new FakeCard(170, 400, 1200) { Core = -60, Memory = 100 };
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => new Tuner(card, new()).Run(s =>
        {
            if (s.Core == 90) cancel.Cancel();
        }, cancel.Token));
        Assert.Equal((-60, 100), card.Current);
        Assert.DoesNotContain(card.Tried, t => t.Core == 90);
    }

    [Fact]
    public void Clocks_are_back_to_normal_whatever_happens()
    {
        var done = new FakeCard(170, 400, 1200);
        Tune(done);
        Assert.Equal((0, 0), (done.Core, done.Memory));

        var cancelled = new FakeCard(170, 400, 1200);
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => new Tuner(cancelled, new()).Run(p => { if (p.Core > 60) stop.Cancel(); }, stop.Token));
        Assert.Equal((0, 0), (cancelled.Core, cancelled.Memory));
    }

    [Fact]
    public void Point_that_froze_the_machine_last_time_is_not_tried_again()
    {
        var card = new FakeCard(1000, 1000, 800);

        var r = Tune(card, new() { FrozeAtCore = 150 });

        Assert.True(card.HighestCore < 150);
        Assert.True(r.Core <= 150 - Tuner.CoreMargin);
    }
}

public class LatencyXrayTests
{
    [Fact]
    public void Time_is_charged_to_the_driver_that_owns_the_routine()
    {
        var map = new DriverMap([("nvlddmkm.sys", 0x1000, 0x1000), ("storport.sys", 0x5000, 0x500)]);
        var x = new LatencyTally(map);

        x.Add(0x1010, micros: 40, isr: false);
        x.Add(0x1FFF, micros: 310, isr: false);
        x.Add(0x5001, micros: 12, isr: true);
        x.Add(0x9999, micros: 5, isr: false);

        var r = x.Summary(seconds: 2);
        Assert.Equal(["nvlddmkm.sys", "storport.sys", "?"], r.Drivers.Select(d => d.Name));
        Assert.Equal(new("nvlddmkm.sys", 2, 350, 310), r.Drivers[0]);
        Assert.Equal(310, r.Worst);
        Assert.Equal(4, r.Calls);
    }
}
