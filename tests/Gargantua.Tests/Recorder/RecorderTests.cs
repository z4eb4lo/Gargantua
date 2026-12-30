using Gargantua.Core.Platform;
using Gargantua.Core.Recorder;

namespace Gargantua.Tests.Recorder;

public class FrameStatsTests
{
    static float[] Frames(int count, float ms) => [.. Enumerable.Repeat(ms, count)];

    [Fact]
    public void Steady_stream_has_the_same_average_and_lows()
    {
        var s = FrameStats.Of(Frames(10_000, 4f));

        Assert.Equal(250, s.Fps, 0.1);
        Assert.Equal(250, s.Low1, 0.1);
        Assert.Equal(250, s.Low01, 0.1);
        Assert.Equal(0, s.Stutters);
    }

    [Fact]
    public void Average_is_frames_over_time_and_not_an_average_of_fps()
    {
        // Половина кадров по 5 мс, половина по 15 мс: 2000 кадров за 20 секунд = 100 к/с, а не 133.
        var s = FrameStats.Of([.. Frames(1000, 5), .. Frames(1000, 15)]);
        Assert.Equal(100, s.Fps, 0.1);
    }

    [Fact]
    public void One_percent_low_is_the_mean_of_the_slowest_hundredth()
    {
        var s = FrameStats.Of([.. Frames(9_900, 5), .. Frames(100, 20)]);

        Assert.Equal(50, s.Low1, 0.1);
        Assert.Equal(20, s.Worst, 0.001);
    }

    [Fact]
    public void Lone_hitch_is_a_stutter_but_a_slower_scene_is_not()
    {
        var hitch = Frames(3000, 5);
        hitch[1500] = 60;
        Assert.Equal(1, FrameStats.Of(hitch).Stutters);

        Assert.Equal(0, FrameStats.Of([.. Frames(2000, 5), .. Frames(2000, 11)]).Stutters);
    }

    [Fact]
    public void Nothing_recorded_gives_zeros() => Assert.Equal(new FrameSummary(0, 0, 0, 0, 0, 0), FrameStats.Of([]));
}

public class VerdictTests
{
    /// Ровная сессия, в которой меняем только то, что важно тесту.
    static Session Play(double fps = 180, int gpu = 80, int core = 60, double watts = 100, int temp = 65, int vram = 5000, int freeGb = 12, GpuBrake brakes = 0, int cap = 0, int seconds = 600) => new()
    {
        Id = "x", GameId = "genshin", GameName = "Genshin Impact", Started = new(2026, 12, 29, 20, 0, 0, DateTimeKind.Utc), Seconds = seconds, Quasar = true, GpuLimit = 130, VramTotal = 8151, RefreshHz = 260, FpsCap = cap,
        Summary = new((int)(fps * seconds), fps, fps * 0.7, fps * 0.5, 30, 3),
        Samples = [.. Enumerable.Range(0, seconds).Select(t => new Sample
        {
            T = t, Fps = fps, Worst = 1000 / fps * 1.5, GpuLoad = gpu, GpuWatts = watts, GpuTemp = temp, GpuMhz = 2700, Vram = vram, Brakes = brakes,
            CpuLoad = 40, CpuPeak = core, CpuMhz = 4200, FreeRam = freeGb * 1024, Front = true,
        })],
    };

    [Fact] public void Loaded_card_is_the_bottleneck() => Assert.Equal(Bottleneck.Gpu, Verdict.Of(Play(gpu: 98)).Bottleneck);

    [Fact] public void Busy_core_with_an_idle_card_means_the_processor() => Assert.Equal(Bottleneck.Cpu, Verdict.Of(Play(gpu: 70, core: 95)).Bottleneck);

    [Fact] public void Reached_cap_means_hardware_has_a_reserve() => Assert.Equal(Bottleneck.Cap, Verdict.Of(Play(fps: 258, gpu: 75, core: 80, cap: 259)).Bottleneck);

    [Fact]
    public void Screen_rate_counts_as_a_cap_when_the_game_has_none() => Assert.Equal(Bottleneck.Cap, Verdict.Of(Play(fps: 259, gpu: 60)).Bottleneck);

    [Theory]
    [InlineData(237, 32, 0)]
    [InlineData(120, 60, 0)]
    [InlineData(140, 260, 60)]
    public void Rendering_well_above_a_limit_is_not_evidence_of_a_cap(int fps, int hz, int limit)
    {
        var s = Play(fps: fps, gpu: 98, cap: limit) with { RefreshHz = hz };
        Assert.Equal(Bottleneck.Gpu, Verdict.Of(s).Bottleneck);
    }

    [Fact]
    public void A_saturated_card_at_the_refresh_rate_does_not_imply_a_reserve() =>
        Assert.Equal(Bottleneck.Gpu, Verdict.Of(Play(fps: 260, gpu: 99)).Bottleneck);

    [Fact]
    public void Fast_frames_without_load_do_not_prove_a_low_cap() =>
        Assert.Equal(Bottleneck.Mixed, Verdict.Of(Play(fps: 237, gpu: 35) with { RefreshHz = 32 }).Bottleneck);

    [Fact]
    public void Missing_gpu_samples_do_not_look_like_a_cool_card_waiting_for_the_cpu()
    {
        var s = Play(core: 97);
        var v = Verdict.Of(s with { Samples = [.. s.Samples.Select(x => x with { GpuMhz = 0, GpuTemp = 0, GpuLoad = 0, GpuWatts = 0, Vram = 0 })] });
        Assert.Equal(Bottleneck.Unknown, v.Bottleneck);
        Assert.DoesNotContain(v.Notes, n => n.Kind == "calm");
    }

    [Fact]
    public void Power_wall_is_named_with_its_share_of_time()
    {
        var v = Verdict.Of(Play(gpu: 98, watts: 129, brakes: GpuBrake.PowerCap));

        Assert.Equal(Bottleneck.Gpu, v.Bottleneck);
        Assert.Contains(v.Notes, n => n.Kind == "power" && n.Text.Contains("100 %"));
    }

    [Fact] public void Overheating_is_reported() => Assert.Contains(Verdict.Of(Play(brakes: GpuBrake.SwThermal, temp: 84)).Notes, n => n.Kind == "heat");

    [Fact] public void Full_video_memory_is_reported() => Assert.Contains(Verdict.Of(Play(vram: 7900)).Notes, n => n.Kind == "vram");

    [Fact] public void Low_ram_is_reported() => Assert.Contains(Verdict.Of(Play(freeGb: 1)).Notes, n => n.Kind == "ram");

    [Fact]
    public void Healthy_session_has_only_good_news() => Assert.Equal(["calm"], Verdict.Of(Play()).Notes.Select(n => n.Kind));

    /// Каждая пятидесятая секунда с рывком в 70 мс, занятость процессора в этот миг задаёт тест.
    static Session Hitchy(int peak, int vram = 5000)
    {
        var s = Play();
        return s with { Samples = [.. s.Samples.Select(x => x.T % 50 == 7 ? x with { Worst = 70, CpuPeak = peak, Vram = vram } : x)] };
    }

    [Fact]
    public void Hitches_with_a_choked_processor_are_blamed_on_it()
    {
        var n = Assert.Single(Verdict.Of(Hitchy(99)).Notes, n => n.Kind == "hitch");

        Assert.Contains("12 из 600", n.Text);
        Assert.Contains("процессор", n.Text);
    }

    [Fact]
    public void Hitches_with_full_video_memory_are_blamed_on_it() =>
        Assert.Contains("видеопамять", Assert.Single(Verdict.Of(Hitchy(60, vram: 8000)).Notes, n => n.Kind == "hitch").Text);

    [Fact]
    public void Hitches_with_nothing_busy_point_at_loading() =>
        Assert.Contains("подгрузк", Assert.Single(Verdict.Of(Hitchy(60)).Notes, n => n.Kind == "hitch").Text);

    [Fact]
    public void Time_spent_outside_the_game_does_not_count()
    {
        var s = Play(gpu: 98);
        var idle = s.Samples.Select(x => x with { T = x.T + 600, Front = false, GpuLoad = 3, Fps = 10 });

        Assert.Equal(Bottleneck.Gpu, Verdict.Of(s with { Samples = [.. s.Samples, .. idle] }).Bottleneck);
    }

    [Fact] public void Too_short_session_gets_no_verdict() => Assert.Equal(Bottleneck.Unknown, Verdict.Of(Play(seconds: 10)).Bottleneck);
}

public class SessionStoreTests : IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N")[..12]);
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    [Fact]
    public void Saved_session_reads_back_the_same_and_the_list_does_not_need_samples()
    {
        var store = new SessionStore(_folder);
        var s = new Session
        {
            Id = "20261229-200000-genshin", GameId = "genshin", GameName = "Genshin Impact", Started = new(2026, 12, 29, 20, 0, 0, DateTimeKind.Utc), Seconds = 2, Quasar = true, GpuLimit = 140, VramTotal = 8151,
            RefreshHz = 260, FpsCap = 0, Summary = new(400, 200, 150, 100, 12.5, 1),
            Samples = [new() { T = 0, Fps = 199.5, GpuLoad = 90, Front = true, Brakes = GpuBrake.PowerCap }, new() { T = 1, Fps = 200.5, GpuLoad = 91, Front = true }],
        };

        store.Save(s);

        Assert.Equal(s.Samples, store.Load(s.Id)!.Samples);
        var card = Assert.Single(store.List());
        Assert.Equal((s.Id, s.Summary), (card.Id, card.Summary));
    }

    [Fact]
    public void Broken_file_does_not_hide_the_others()
    {
        var store = new SessionStore(_folder);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "broken.json.gz"), "мусор");

        Assert.Empty(store.List());
        Assert.Null(store.Load("broken"));
    }
}
