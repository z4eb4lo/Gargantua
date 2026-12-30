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

    [Fact]
    public void Damaged_note_does_not_prevent_the_calibration()
    {
        File.WriteAllText(Note, "что-то оборвано");

        Assert.Equal((0, 0), Limits(new(Note)));
    }
}
