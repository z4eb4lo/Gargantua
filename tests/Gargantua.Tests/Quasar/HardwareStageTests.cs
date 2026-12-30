using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Core.Quasar.Stages;

namespace Gargantua.Tests.Quasar;

public sealed class HardwareStageTests
{
    sealed class Card : IGpuControls
    {
        public int Watts = 130, Core = -30, Memory = 75;
        public bool Stuck, Round;
        public GpuPowerRange Power() => new(110, 140, 130, Watts);
        public GpuOffset Offset(bool memory) => new(memory ? Memory : Core, -500, 3000);
        public void SetPower(int watts) { if (!Stuck) Watts = Round && watts == 140 ? 138 : watts; }
        public void SetOffset(bool memory, int mhz)
        {
            if (Stuck) return;
            if (memory) Memory = mhz; else Core = Round && mhz == 105 ? 90 : mhz;
        }
    }

    static readonly Ignition Game = new(null, 0, new() { Off = [], CoreOffset = 105, MemoryOffset = 600 });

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
