using System.Runtime.InteropServices;
using Gargantua.Core.Audit;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar.Stages;

namespace Gargantua.Tests.Audit;

public partial class DisplaySessionTests
{
    [LibraryImport("user32")]
    private static partial int GetSystemMetrics(int index);

    [Theory]
    [InlineData(2, 2u, false, true)]
    [InlineData(1, 2u, false, false)]
    [InlineData(1, 1u, true, false)]
    [InlineData(1, uint.MaxValue, false, false)]
    [InlineData(0, 0u, false, false)]
    public void Only_the_physical_console_can_drive_the_monitor(int session, uint console, bool remote, bool local) =>
        Assert.Equal(local, WindowsSession.IsLocal(session, console, remote));

    [Theory]
    [InlineData("60")]
    [InlineData("260")]
    [InlineData("""{"Width":2560,"Height":1440,"Hz":60,"Remote":false}""")]
    public void Local_monitor_backups_accept_legacy_rates_and_the_original_resolution(string previous) =>
        Assert.True(new ScreenRepair().Valid(previous));

    // Проверяем только чтение в живом сеансе. Менять режим физического экрана из тестов нельзя.
    [Fact]
    public void Remote_desktop_cannot_supply_a_monitor_refresh_or_a_repair_snapshot()
    {
        if (GetSystemMetrics(0x1000) == 0) return;
        var mode = Display.Current();
        Assert.True(mode.Remote);
        Assert.Equal(0, mode.Hz);
        Assert.Equal(0, Display.BestHz(mode));
        Assert.Throws<InvalidOperationException>(() => new ScreenRepair().Capture());
        var plan = new ScreenStage().Prepare(new(null, 0, new()));
        Assert.Null(plan.Snapshot);
        Assert.Contains("удалён", plan.Reason);
    }
}
