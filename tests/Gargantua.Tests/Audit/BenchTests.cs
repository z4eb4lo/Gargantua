using System.Diagnostics;
using Gargantua.Core.Audit;
using Gargantua.Tests.Devour;

namespace Gargantua.Tests.Audit;

public class BenchTests : OnDisk
{
    static Measurement Sample(int day) => new(new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc),
        new(1, 3, 14, 45, 40), new(150, 1280, 4187, 4187), [new('E', 6100, 116)], false);

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    public void Adding_a_measurement_preserves_a_damaged_history(string content)
    {
        var path = Put("bench.json", content);
        var store = new BenchStore(path);
        Assert.Empty(store.List());
        Assert.Throws<InvalidOperationException>(() => store.Add(Sample(1)));
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public void When_a_previous_result_cannot_be_read_a_new_result_does_not_replace_it()
    {
        var path = At("bench.json");
        var store = new BenchStore(path);
        store.Add(Sample(1));
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<InvalidOperationException>(() => store.Add(Sample(2)));
        Assert.Equal(1, Assert.Single(store.List()).At.Day);
    }

    [Fact]
    public void A_full_history_keeps_the_twenty_most_recent_results()
    {
        var path = At("bench.json");
        var store = new BenchStore(path);
        for (var i = 1; i <= 21; i++) store.Add(Sample(i));
        var saved = new BenchStore(path).List();
        Assert.Equal(20, saved.Count);
        Assert.Equal(21, saved[0].At.Day);
        Assert.Equal(2, saved[^1].At.Day);
        Assert.Equal(6100, Assert.Single(saved[0].Disks).Sequential);
    }

    [Fact]
    public void Cancelling_a_multicore_measurement_releases_the_cpu_before_the_game_starts()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var watch = new Stopwatch();
        var reachedDisk = false;
        Assert.ThrowsAny<OperationCanceledException>(() => Bench.Run(false, (stage, _) =>
        {
            if (stage == "Процессор")
            {
                watch.Start();
                // Две секунды один поток, затем должны успеть стартовать все остальные.
                cancel.CancelAfter(2900);
            }
            if (stage.StartsWith("Диск", StringComparison.Ordinal)) { reachedDisk = true; cancel.Cancel(); }
        }, cancel.Token));
        Assert.False(reachedDisk);
        Assert.True(watch.IsRunning && watch.ElapsedMilliseconds < 5000,
            $"Остановка пробы ЦП заняла {watch.ElapsedMilliseconds - 2900} мс после запроса отмены");
    }
}
