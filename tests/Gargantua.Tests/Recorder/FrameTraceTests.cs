using Gargantua.Core.Platform;

namespace Gargantua.Tests.Recorder;

public class FrameTraceTests
{
    [Fact]
    public void Program_that_has_not_drawn_yet_gives_no_frames_instead_of_a_crash()
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "Нужны права администратора");

        using var trace = new FrameTrace(Environment.ProcessId);

        Assert.Empty(trace.Drain());
    }
}