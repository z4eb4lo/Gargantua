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
        public Func<Trial, Trial>? Reading { get; init; }

        public (int Min, int Max) CoreRange => (-1000, 1000);
        public (int Min, int Max) MemoryRange => (-2000, 6000);
        public (int Core, int Memory) Current => (Core, Memory);

        public void Set(int core, int memory) => (Core, Memory) = (core, memory);

        public Trial Run(TimeSpan time, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            Tried.Add((Core, Memory));
            HighestCore = Math.Max(HighestCore, Core);
            HighestMemory = Math.Max(HighestMemory, Memory);
            if (Core >= coreCrash) throw new GpuLostException(unchecked((int)0x887A0005));
            var bandwidth = Memory <= memoryPeak ? 300 * (1 + Memory / 10_000.0) : 300 * (1 + memoryPeak / 10_000.0) * (1 - (Memory - memoryPeak) / 2_000.0);
            var trial = new Trial(Core > coreLimit ? 3 : 0, 1000 * (1 + Core / 3000.0), bandwidth, 70, 140, 2900 + Core);
            return Reading?.Invoke(trial) ?? trial;
        }
    }

    static TuneResult Tune(FakeCard card, TuneLimits? limits = null) => new Tuner(card, limits ?? new()).Run(null, TestContext.Current.CancellationToken);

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
