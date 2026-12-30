using Gargantua.Core.Platform;
using Gargantua.Core.Quasar.Stages;

namespace Gargantua.Tests.Quasar;

public class BackgroundReportTests
{
    static ProcessInfo P(int id, string name, int ms, long start = 1) =>
        new(id, 1, name, 80 << 20, 0, TimeSpan.FromMilliseconds(ms).Ticks, start, 1, 1, null);

    [Fact]
    public void Cpu_share_is_normalised_by_elapsed_time_and_logical_cores()
    {
        var a = P(30, "browser.exe", 100);
        var b = P(33, "BROWSER.exe", 200);
        var rows = BackgroundScout.Report([a, b], [P(30, a.Name, 400), P(33, b.Name, 500)], TimeSpan.FromSeconds(1), 12, 0, 0);
        var browser = Assert.Single(rows);
        Assert.Equal(5, browser.Cpu);
        Assert.Equal(2, browser.Count);
        Assert.Equal(160L << 20, browser.Bytes);
    }

    [Fact]
    public void Newly_started_missing_or_reused_processes_do_not_distort_the_sample()
    {
        var seen = P(10, "old.exe", 100);
        var rows = BackgroundScout.Report([seen, P(11, "exited.exe", 5)], [P(10, "fresh.exe", 900, 2), P(12, "child.exe", 900)], TimeSpan.FromSeconds(1), 12, 0, 0);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, p => Assert.Equal(0, p.Cpu));
    }

    [Theory]
    [InlineData("GenshinImpact.exe", 1, 99)]
    [InlineData("Gargantua.exe", 1, 42)]
    [InlineData("svchost.exe", 0, 200)]
    public void Excludes_game_itself_own_host_and_service_sessions(string name, int session, int id)
    {
        var p = P(id, name, 0) with { Session = session };
        Assert.Empty(BackgroundScout.Report([], [p], TimeSpan.FromSeconds(1), 12, 42, 99));
    }
}
