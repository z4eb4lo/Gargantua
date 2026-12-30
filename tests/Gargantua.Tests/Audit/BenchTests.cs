using System.Diagnostics;
using System.Text.Json;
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
    public void Adding_a_measurement_preserves_a_damaged_history(string content) => AssertProtected(content);

    void AssertProtected(string content)
    {
        var path = Put("bench.json", content);
        var store = new BenchStore(path);
        Assert.Empty(store.List());
        Assert.Throws<InvalidOperationException>(() => store.Add(Sample(1)));
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("\"Single\":150", "\"Single\":0")]
    [InlineData("\"Bandwidth\":40", "\"Bandwidth\":1e500")]
    [InlineData("\"Random\":116", "\"Random\":-5")]
    [InlineData("\"Letter\":\"E\"", "\"Letter\":\"?\"")]
    [InlineData("\"L1\":1", "\"L1\":1,\"L1\":99")]
    public void Invalid_measurements_never_reach_the_window_or_replace_the_original_file(string from, string to)
    {
        var good = JsonSerializer.Serialize(new[] { Sample(1) });
        var bad = good.Replace(from, to);
        Assert.NotEqual(good, bad);
        AssertProtected(bad);
    }

    [Fact]
    public void Duplicate_drive_results_do_not_break_the_chart()
    {
        var invalid = Sample(2) with { Disks = [new('E', 6000, 100), new('E', 800, 200)] };
        AssertProtected(JsonSerializer.Serialize(new[] { invalid }));
    }

    [Fact]
    public void Failed_measurement_does_not_poison_future_startup()
    {
        var path = At("bench.json");
        var store = new BenchStore(path);
        store.Add(Sample(1));
        var invalid = Sample(2) with { Cpu = new(0, 0, 0, 0) };
        Assert.Throws<InvalidOperationException>(() => store.Add(invalid));
        Assert.Equal(1, Assert.Single(store.List()).At.Day);
    }

    [Fact]
    public void An_interrupted_first_benchmark_keeps_the_only_copy()
    {
        var interrupted = Put("bench.json.new", "первый результат");
        var path = At("bench.json");
        var store = new BenchStore(path);
        Assert.Throws<InvalidOperationException>(() => store.Add(Sample(2)));
        Assert.False(File.Exists(path));
        Assert.Equal("первый результат", File.ReadAllText(interrupted));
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
