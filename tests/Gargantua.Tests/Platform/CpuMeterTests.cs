using Gargantua.Core.Platform;
using Microsoft.Win32;

namespace Gargantua.Tests.Platform;

public class CpuMeterTests
{
    [Fact]
    public async Task Meter_covers_the_machine_even_when_the_runtime_limits_its_workers()
    {
        using var keys = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor");
        var processors = keys!.GetSubKeyNames().Count(k => int.TryParse(k, out _));
        using var meter = new CpuMeter();
        await Task.Delay(250, TestContext.Current.CancellationToken);
        var reading = meter.Read();
        Assert.Equal(processors, reading.Threads.Length);
        Assert.All(reading.Threads, t => Assert.InRange(t, 0, 100));
        Assert.Equal(reading.Threads.Max(), reading.Peak);
        Assert.Equal((int)Math.Round(reading.Threads.Average()), reading.Load);
    }
}
