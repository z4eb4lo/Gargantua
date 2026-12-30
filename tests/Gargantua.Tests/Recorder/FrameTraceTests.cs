using System.Diagnostics;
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

    [Fact]
    public void A_second_reader_cannot_close_a_live_recording()
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "Нужны права администратора");
        using (var first = new FrameTrace(Environment.ProcessId))
        {
            var error = Assert.Throws<System.ComponentModel.Win32Exception>(() =>
            {
                using var second = new FrameTrace(Environment.ProcessId);
            });
            Assert.Equal(183, error.NativeErrorCode);
            Assert.Empty(first.Drain());
        }
        using var next = new FrameTrace(Environment.ProcessId);
        Assert.Empty(next.Drain());
    }
}

public class FrameTimingsTests
{
    static long At(int milliseconds) => milliseconds * Stopwatch.Frequency / 1000;

    [Fact]
    public void Focus_boundary_excludes_both_the_gap_and_late_background_frames()
    {
        var frames = new FrameTimings();
        frames.Present(1, At(10));
        frames.Present(1, At(15));
        frames.Present(2, At(10));
        frames.Reset(At(3000));
        frames.Present(1, At(2500));
        frames.Present(1, At(3000));
        frames.Present(1, At(3100));
        frames.Present(1, At(3105));
        frames.Present(2, At(3005));
        Assert.Equal(5f, Assert.Single(frames.Drain()));
    }

    [Fact]
    public void Reordered_or_repeated_events_never_move_the_frame_clock_backwards()
    {
        var frames = new FrameTimings();
        foreach (var t in new[] { 10, 15, 15, 11, 20 }) frames.Present(1, At(t));
        Assert.Equal(new float[] { 5, 5 }, frames.Drain());
    }

    [Fact]
    public void Long_frame_after_an_empty_sample_still_counts_when_focus_never_changed()
    {
        var frames = new FrameTimings();
        frames.Present(1, At(10));
        Assert.Empty(frames.Drain());
        frames.Present(1, At(1310));
        Assert.Equal(1300f, Assert.Single(frames.Drain()));
    }

    [Fact]
    public void Only_the_busiest_window_enters_each_sample()
    {
        var frames = new FrameTimings();
        foreach (var t in new[] { 10, 15, 20 }) frames.Present(1, At(t));
        foreach (var t in new[] { 20, 45 }) frames.Present(2, At(t));
        Assert.Equal(new float[] { 5, 5 }, frames.Drain());
        frames.Present(2, At(55));
        Assert.Equal(10f, Assert.Single(frames.Drain()));
    }
}
