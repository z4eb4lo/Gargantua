using Gargantua.Core.Audit;

namespace Gargantua.Tests.Audit;

public sealed class TuneMemoryTests : IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N")[..12]);
    string Note => Path.Combine(_folder, "tuning.txt");

    public TuneMemoryTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);

    static (int, int) Limits(TuneMemory m) => (m.Limits.FrozeAtCore, m.Limits.FrozeAtMemory);

    [Fact]
    public void Finished_or_cancelled_calibration_leaves_no_black_spot()
    {
        var m = new TuneMemory(Note);
        m.Trying(135, 0);
        m.Survived();

        Assert.Equal((0, 0), Limits(new(Note)));
        Assert.False(File.Exists(Note));
    }

    [Fact]
    public void Point_that_hung_the_computer_is_remembered_even_after_a_later_success()
    {
        new TuneMemory(Note).Trying(225, 0); // дальше была только кнопка питания

        var second = new TuneMemory(Note);
        Assert.Equal((225, 0), Limits(second));
        second.Trying(45, 0);
        second.Trying(0, 300);
        second.Survived();

        Assert.Equal((225, 0), Limits(new(Note)));
    }

    [Fact]
    public void Second_hang_on_memory_does_not_erase_the_first_one_on_the_core()
    {
        new TuneMemory(Note).Trying(225, 0);
        new TuneMemory(Note).Trying(0, 1800);

        Assert.Equal((225, 1800), Limits(new(Note)));
    }

    [Theory]
    [InlineData("что-то оборвано")]
    [InlineData("225 0 0")]
    [InlineData("225 0 0 x")]
    [InlineData("-45 0")]
    [InlineData("0 999999")]
    [InlineData("0 0 370 0")]
    [InlineData("")]
    public void A_damaged_record_of_a_crash_blocks_a_new_trial_and_stays_intact(string text)
    {
        File.WriteAllText(Note, text);
        var error = Assert.Throws<InvalidOperationException>(() => new TuneMemory(Note));
        Assert.Contains("tuning.txt", error.Message);
        Assert.Equal(text, File.ReadAllText(Note));
    }

    [Fact]
    public void An_interrupted_first_note_is_not_a_clean_slate()
    {
        File.WriteAllText(Note + ".new", "0 0 225 0");
        Assert.Throws<InvalidOperationException>(() => new TuneMemory(Note));
        Assert.Equal("0 0 225 0", File.ReadAllText(Note + ".new"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Subsequent_probes_and_cleanup_do_not_replace_another_failure_note(bool nextProbe)
    {
        var m = new TuneMemory(Note);
        m.Trying(45, 0);
        File.WriteAllText(Note, "0 0 0 900");
        Assert.Throws<InvalidOperationException>(() => { if (nextProbe) m.Trying(90, 0); else m.Survived(); });
        Assert.Equal("0 0 0 900", File.ReadAllText(Note));
    }
}
