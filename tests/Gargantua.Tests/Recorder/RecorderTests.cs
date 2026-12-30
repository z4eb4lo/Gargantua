using System.IO.Compression;
using System.Text.Json;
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
    public void Long_stream_keeps_correct_stats_when_frame_count_times_1000_exceeds_int_range()
    {
        const int count = 2_147_484;
        // При 4 мс на кадр за секунду проходит ровно 250 кадров.
        var s = FrameStats.Of(Frames(count, 4f));

        Assert.Equal(new FrameSummary(count, 250, 250, 250, 4, 0), s);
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
    public void A_sustained_drop_from_250_to_60_fps_does_not_count_every_frame_as_a_stutter()
    {
        var frames = Frames(1200, 16.67f);
        frames[900] = 100;
        Assert.Equal(1, FrameStats.Of([.. Frames(400, 4), .. frames]).Stutters);
    }

    [Fact]
    public void Bad_timestamps_cannot_spoil_the_whole_recording()
    {
        Assert.Equal(FrameStats.Of([5, 6]), FrameStats.Of([5, 0, float.NaN, -4, 6, float.PositiveInfinity]));
        Assert.Equal(default, FrameStats.Of([0, -1]));
    }

    [Fact]
    public void Nothing_recorded_gives_zeros() => Assert.Equal(new FrameSummary(0, 0, 0, 0, 0, 0), FrameStats.Of([]));
}

public class MemoryStateTests
{
    [Theory]
    [InlineData(0, 0, null)]
    [InlineData(-1, 0, null)]
    [InlineData(1, -1, null)]
    [InlineData(1, 2, null)]
    [InlineData(1, 0, 0)]
    [InlineData(2097152, 2097151, 1)]
    [InlineData(2097152, 2097152, 2)]
    [InlineData(long.MaxValue, long.MaxValue, null)]
    public void Only_valid_memory_readings_yield_available_megabytes(long total, long available, int? expected) =>
        Assert.Equal(expected, new MemoryState(total, available, null).AvailableMb);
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

    static Sample WithoutCpu(Sample x) => new()
    {
        T = x.T, Fps = x.Fps, Worst = x.Worst, Front = x.Front, GpuLoad = x.GpuLoad,
        GpuMhz = x.GpuMhz, Vram = x.Vram, FreeRam = x.FreeRam, CpuMhz = x.CpuMhz,
    };

    [Theory]
    [InlineData(59, 70, Bottleneck.Unknown)]
    [InlineData(260, 70, Bottleneck.Cap)]
    [InlineData(59, 99, Bottleneck.Gpu)]
    public void Missing_cpu_does_not_imply_a_balanced_load_or_hide_known_limits(int fps, int gpu, Bottleneck expected)
    {
        var s = Play(fps: fps, gpu: gpu);
        var v = Verdict.Of(s with { Samples = [.. s.Samples.Select(WithoutCpu)] });
        Assert.Equal(expected, v.Bottleneck);
        if (expected == Bottleneck.Unknown) Assert.Contains("процессор", v.Headline);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Impossible_peak_does_not_point_to_an_idle_or_saturated_cpu(int peak) =>
        Assert.Equal(Bottleneck.Unknown, Verdict.Of(Play(core: peak)).Bottleneck);

    [Fact]
    public void Gaps_in_opposite_sensors_leave_too_few_paired_readings_for_a_comparison()
    {
        var s = Play(core: 98);
        var v = Verdict.Of(s with { Samples = [.. s.Samples.Select(x => (x.T % 3) switch
        {
            1 => WithoutLoad(x),
            2 => WithoutCpu(x),
            _ => x,
        })] });
        Assert.Equal(Bottleneck.Unknown, v.Bottleneck);
    }

    [Theory]
    [InlineData(97, Bottleneck.Cpu)]
    [InlineData(70, Bottleneck.Mixed)]
    public void Missing_cpu_samples_do_not_lower_the_average_peak(int core, Bottleneck expected)
    {
        var s = Play(core: core);
        var v = Verdict.Of(s with { Samples = [.. s.Samples.Select(x => x.T % 4 == 0 ? WithoutCpu(x) : x)] });
        Assert.Equal(expected, v.Bottleneck);
        Assert.Contains($"{core} %", v.Detail);
    }

    [Fact]
    public void A_hitch_without_a_cpu_reading_is_not_explained_by_loading()
    {
        var s = Hitchy(60);
        var v = Verdict.Of(s with { Samples = [.. s.Samples.Select(x => x.Worst > 40 ? WithoutCpu(x) : x)] });
        var note = Assert.Single(v.Notes, n => n.Kind == "hitch");
        Assert.DoesNotContain("подгрузк", note.Text);
        Assert.Contains("данных", note.Text);
    }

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

    static Sample WithoutLoad(Sample x) => new()
    {
        T = x.T, Fps = x.Fps, Worst = x.Worst, Front = true, CpuPeak = x.CpuPeak, FreeRam = x.FreeRam,
        GpuMhz = x.GpuMhz, GpuTemp = x.GpuTemp, GpuWatts = x.GpuWatts, Vram = x.Vram,
    };

    [Theory]
    [InlineData(180)]
    [InlineData(260)]
    public void Clocks_and_temperature_cannot_replace_the_load_sensor(int fps)
    {
        var s = Play(fps: fps, core: 98);
        var v = Verdict.Of(s with { Samples = [.. s.Samples.Select(WithoutLoad)] });
        Assert.Equal(Bottleneck.Unknown, v.Bottleneck);
        Assert.Contains(v.Notes, x => x.Kind == "calm" && x.Text.Contains("65 °C"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Impossible_load_is_not_evidence_of_a_bottleneck(int load) =>
        Assert.Equal(Bottleneck.Unknown, Verdict.Of(Play(gpu: load, core: 99)).Bottleneck);

    [Fact]
    public void Missing_load_is_excluded_from_both_the_average_and_evidence_against_the_processor()
    {
        var s = Play(gpu: 80, core: 97);
        var v = Verdict.Of(s with { Samples = [.. s.Samples.Select(x => x.T % 4 == 0 ? WithoutLoad(x) : x)] });
        Assert.Equal(Bottleneck.Cpu, v.Bottleneck);
        Assert.Contains("80 %", v.Detail);
        var unknown = Verdict.Of(s with { Samples = [.. s.Samples.Select(x => x.T % 2 == 0 ? WithoutLoad(x) : x)] });
        Assert.Equal(Bottleneck.Unknown, unknown.Bottleneck);
    }

    [Fact]
    public void A_reported_zero_load_still_counts_when_the_other_sensors_work()
    {
        var v = Verdict.Of(Play(gpu: 0, core: 97));
        Assert.Equal(Bottleneck.Cpu, v.Bottleneck);
        Assert.Contains("на 0 %", v.Detail);
    }

    [Fact]
    public void Power_wall_is_named_with_its_share_of_time()
    {
        var v = Verdict.Of(Play(gpu: 98, watts: 129, brakes: GpuBrake.PowerCap));

        Assert.Equal(Bottleneck.Gpu, v.Bottleneck);
        Assert.Contains(v.Notes, n => n.Kind == "power" && n.Text.Contains("100 %"));
    }

    [Fact] public void Overheating_is_reported() => Assert.Contains(Verdict.Of(Play(brakes: GpuBrake.SwThermal, temp: 84)).Notes, n => n.Kind == "heat");

    [Theory]
    [InlineData(GpuBrake.HwSlowdown)]
    [InlineData(GpuBrake.HwSlowdown | GpuBrake.HwPowerBrake)]
    public void A_non_specific_hardware_slowdown_is_not_diagnosed_as_overheating(GpuBrake brake)
    {
        var notes = Verdict.Of(Play(brakes: brake)).Notes;
        Assert.DoesNotContain(notes, n => n.Kind == "heat");
        Assert.Contains(notes, n => n.Kind == "slowdown");
    }

    [Fact]
    public void Missing_sensor_readings_are_not_reported_as_zero_degree_or_zero_watt_limits()
    {
        var v = Verdict.Of(Play(temp: 0, brakes: GpuBrake.HwThermal | GpuBrake.PowerCap) with { GpuLimit = 0 });
        Assert.Contains(v.Notes, n => n.Kind == "heat");
        Assert.Contains(v.Notes, n => n.Kind == "power");
        Assert.DoesNotContain(v.Notes, n => n.Text.Contains("0 °C") || n.Text.Contains("0 Вт"));
    }

    [Fact] public void Full_video_memory_is_reported() => Assert.Contains(Verdict.Of(Play(vram: 7900)).Notes, n => n.Kind == "vram");

    [Fact] public void Low_ram_is_reported() => Assert.Contains(Verdict.Of(Play(freeGb: 1)).Notes, n => n.Kind == "ram");

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(5, 0, false)]
    [InlineData(6, 0, true)]
    [InlineData(6, 2047, true)]
    [InlineData(6, 2048, false)]
    public void Low_ram_requires_more_than_five_percent_of_all_active_seconds(int measured, int mb, bool expected)
    {
        var s = Play(seconds: 100);
        var samples = s.Samples.Select(x => x with { FreeRam = x.T < measured ? mb : null });
        Assert.Equal(expected, Verdict.Of(s with { Samples = [.. samples] }).Notes.Any(n => n.Kind == "ram"));
    }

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_or_low_ram_during_hitches_cannot_rule_out_memory_pressure(bool missing)
    {
        var s = Hitchy(60);
        var samples = s.Samples.Select(x => x.Worst <= 40 ? x : x with { FreeRam = missing ? null : 1024 });
        var note = Assert.Single(Verdict.Of(s with { Samples = [.. samples] }).Notes, n => n.Kind == "hitch");
        Assert.DoesNotContain("подгрузк", note.Text);
        Assert.DoesNotContain("не упирались", note.Text);
    }

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    public void Loading_requires_simultaneous_headroom_at_most_hitches(int clear, bool loading)
    {
        var s = Hitchy(60);
        var samples = s.Samples.Select(x => x.Worst <= 40 || x.T / 50 < clear ? x with { FreeRam = 2048 }
            : (x.T / 50 % 3) switch
            {
                0 => x with { CpuPeak = 95 },
                1 => x with { Vram = 8000 },
                _ => x with { FreeRam = 2047 },
            });
        var note = Assert.Single(Verdict.Of(s with { Samples = [.. samples] }).Notes, n => n.Kind == "hitch");
        Assert.Equal(loading, note.Text.Contains("подгрузк"));
        Assert.DoesNotContain("Мало данных", note.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_video_memory_cannot_rule_out_memory_pressure(bool missingTotal)
    {
        var s = Hitchy(60);
        if (missingTotal) s = s with { VramTotal = 0 };
        else s = s with { Samples = [.. s.Samples.Select(x => x.Worst < 40 ? x : new Sample { T = x.T, Worst = x.Worst, Fps = x.Fps, Front = true, CpuPeak = x.CpuPeak, GpuLoad = x.GpuLoad })] };
        var note = Assert.Single(Verdict.Of(s).Notes, n => n.Kind == "hitch");
        Assert.DoesNotContain("подгрузк", note.Text);
        Assert.Contains("данных", note.Text);
    }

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

    [Fact]
    public void Archive_distinguishes_an_idle_processor_from_missing_measurements()
    {
        var store = new SessionStore(_folder);
        var s = Recording("cpu");
        store.Save(s with { Samples = [s.Samples[0], s.Samples[1] with { CpuLoad = 0, CpuPeak = 0 }] });
        var points = store.Load(s.Id)!.Samples;
        Assert.NotEqual(points[0].CpuLoad, points[1].CpuLoad);
        Assert.NotEqual(points[0].CpuPeak, points[1].CpuPeak);
        Assert.Equal(0, points[1].CpuLoad);
        Assert.Equal(0, points[1].CpuPeak);
    }

    [Fact]
    public void Archive_distinguishes_missing_ram_from_measured_zero()
    {
        var store = new SessionStore(_folder);
        var s = Recording("ram");
        store.Save(s with { Samples = [s.Samples[0], s.Samples[1] with { FreeRam = 0 }] });
        var samples = store.Load(s.Id)!.Samples;
        Assert.Equal(new int?[] { null, 0 }, samples.Select(x => x.FreeRam));
    }

    [Fact]
    public void Legacy_ram_readings_keep_gaps_and_known_values()
    {
        Archive("ram", """{"Id":"ram","GameId":"test","GameName":"Проба","Seconds":2,"Summary":{"Frames":200,"Fps":200}}""",
            """[{"T":1,"Front":true,"Fps":200},{"T":2,"Fps":20,"FreeRam":4096}]""");
        var samples = new SessionStore(_folder).Load("ram")!.Samples;
        Assert.Equal(new int?[] { null, 4096 }, samples.Select(x => x.FreeRam));
    }

    static Session Recording(string id) => new()
    {
        Id = id, GameId = "test", GameName = "Проба", Seconds = 2, Started = DateTime.UtcNow,
        Summary = new(200, 200, 170, 160, 6.25, 0),
        Samples = [new() { T = 1, Fps = 200, Front = true }, new() { T = 2, Fps = 20 }],
    };

    void Archive(string id, string header, string? samples)
    {
        Directory.CreateDirectory(_folder);
        using var file = File.Create(Path.Combine(_folder, id + ".json.gz"));
        using var zip = new GZipStream(file, CompressionLevel.Fastest);
        using var writer = new StreamWriter(zip);
        writer.WriteLine(header);
        if (samples is not null) writer.WriteLine(samples);
    }

    [Fact]
    public void Unusable_headers_and_duplicate_internal_ids_do_not_break_the_list()
    {
        var store = new SessionStore(_folder);
        var good = Recording("good");
        store.Save(good);
        Archive("copy", JsonSerializer.Serialize(good with { Samples = [] }), "[]");
        Archive("bad", """{"Id":"bad","GameId":null,"GameName":"Проба","Summary":{"Fps":200}}""", null);
        Archive("nan", """{"Id":"nan","GameId":"test","GameName":"Проба","Summary":{"Frames":123,"Fps":"NaN"}}""", null);
        Archive("inf", """{"Id":"inf","GameId":"test","GameName":"Проба","Summary":{"Frames":123,"Fps":1e999}}""", null);
        Assert.Equal("good", Assert.Single(store.List()).Id);
        Assert.Null(store.Load("copy"));
    }

    [Theory]
    [InlineData("\"ActiveSeconds\":-1")]
    [InlineData("\"ActiveSeconds\":300")]
    [InlineData("\"ActiveSeconds\":2,\"ActiveSeconds\":1")]
    [InlineData("\"GpuLimit\":-1")]
    [InlineData("\"VramTotal\":-1")]
    [InlineData("\"RefreshHz\":-60")]
    [InlineData("\"FpsCap\":-60")]
    public void Corrupt_headers_cannot_count_toward_the_five_minute_comparison(string extra)
    {
        var store = new SessionStore(_folder);
        Archive("test", $$"""{"Id":"test","GameId":"test","GameName":"Проба","Seconds":2,{{extra}},"Summary":{"Frames":200,"Fps":200} }""",
            """[{"T":1,"Front":true,"Fps":200}]""");
        Assert.Empty(store.List());
        Assert.Null(store.Load("test"));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData("\"Stutters\":201")]
    [InlineData("\"Stutters\":-1")]
    [InlineData("\"Low1\":-1")]
    [InlineData("\"Low01\":-1")]
    [InlineData("\"Worst\":-1")]
    [InlineData("\"Fps\":60")]
    public void Contradictory_frame_statistics_do_not_appear_in_the_archive(string field)
    {
        var store = new SessionStore(_folder);
        Archive("test", $$"""{"Id":"test","GameId":"test","GameName":"Проба","Seconds":2,"Summary":{"Frames":200,"Fps":200,{{field}} } }""", null);
        Assert.Empty(store.List());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[]")]
    [InlineData("[null]")]
    [InlineData("""[{"T":1,"Fps":1e999}]""")]
    [InlineData("""[{"T":1,"Fps":200,"GpuWatts":"NaN"}]""")]
    [InlineData("""[{"T":-1,"Fps":200}]""")]
    [InlineData("""[{"T":1,"Fps":200,"Fps":120}]""")]
    [InlineData("""[{"T":1,"Fps":200,"Worst":-1}]""")]
    [InlineData("""[{"T":1,"Fps":200,"CpuLoad":-1}]""")]
    [InlineData("""[{"T":1,"Fps":200,"CpuPeak":101}]""")]
    [InlineData("""[{"T":1,"Fps":200,"GpuLoad":255}]""")]
    [InlineData("""[{"T":1,"Fps":200,"GpuWatts":-1}]""")]
    [InlineData("""[{"T":1,"Fps":200,"GpuMhz":-1}]""")]
    [InlineData("""[{"T":1,"Fps":200,"FreeRam":-1}]""")]
    [InlineData("""[{"T":1,"Fps":200,"Vram":-1}]""")]
    public void A_missing_or_invalid_sample_stream_is_never_passed_to_the_graph(string? samples)
    {
        var store = new SessionStore(_folder);
        Archive("test", JsonSerializer.Serialize(Recording("test") with { Samples = [] }), samples);
        Assert.Equal("test", Assert.Single(store.List()).Id);
        Assert.Null(store.Load("test"));
    }

    [Fact]
    public void Saving_the_same_recording_name_does_not_overwrite_the_original()
    {
        var store = new SessionStore(_folder);
        var s = Recording("flight");
        store.Save(s);
        Assert.Throws<IOException>(() => store.Save(s with { GameName = "Вторая" }));
        Assert.Equal(s.GameName, store.Load("flight")!.GameName);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void The_session_header_counts_only_seconds_with_frames_in_focus(bool one, bool two, bool mixed)
    {
        var store = new SessionStore(_folder);
        var saved = store.Save(Recording("modes") with
        {
            Seconds = 4,
            Samples = [
                new() { T = 1, Fps = 200, Front = true, Quasar = one },
                new() { T = 2, Fps = 20, Quasar = true },
                new() { T = 3, Fps = 200, Front = true, Quasar = two },
                new() { T = 4, Front = true, Quasar = false },
            ],
        });
        foreach (var s in new[] { saved, Assert.Single(store.List()), store.Load(saved.Id)! })
            Assert.Equal((2, one || two, mixed), (s.ActiveSeconds, s.Quasar, s.Mixed));
    }

    [Fact]
    public void Loading_the_old_format_keeps_its_profile_and_excludes_background_intervals()
    {
        var store = new SessionStore(_folder);
        Archive("old", """{"Id":"old","GameId":"test","GameName":"Проба","Seconds":2,"Quasar":true,"Summary":{"Frames":200,"Fps":200}}""",
            """[{"T":1,"Front":true,"Fps":200},{"T":2,"Fps":20}]""");
        var restored = store.Load("old")!;
        Assert.Equal(1, Assert.Single(store.List()).ActiveSeconds);
        Assert.True(restored.Quasar);
        Assert.Equal(1, restored.ActiveSeconds);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 299)]
    [InlineData(false, 0)]
    public void Legacy_profile_survives_incomplete_sample_modes(bool mixed, int known)
    {
        var store = new SessionStore(_folder);
        var header = new { Id = "old", GameId = "test", GameName = "Проба", Seconds = 300,
            Quasar = true, Mixed = mixed, Summary = new { Frames = 18000, Fps = 60 } };
        var samples = Enumerable.Range(1, 300).Select(t => t <= known
            ? $$"""{"T":{{t}},"Front":true,"Fps":60,"Quasar":true}"""
            : $$"""{"T":{{t}},"Front":true,"Fps":60}""");
        Archive("old", JsonSerializer.Serialize(header), "[" + string.Join(",", samples) + "]");
        var path = Path.Combine(_folder, "old.json.gz");
        var before = File.ReadAllBytes(path);
        foreach (var s in new[] { Assert.Single(store.List()), store.Load("old")! })
            Assert.Equal((300, true, mixed), (s.ActiveSeconds, s.Quasar, s.Mixed));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Legacy_list_counts_focused_seconds_and_recovers_mixed_profile_without_rewriting()
    {
        var store = new SessionStore(_folder);
        Archive("old", """{"Id":"old","GameId":"test","GameName":"Проба","Seconds":300,"Quasar":true,"Summary":{"Frames":18000,"Fps":60}}""",
            """[{"T":1,"Front":true,"Fps":60},{"T":2,"Fps":60},{"T":3,"Front":true,"Fps":1},{"T":4,"Front":true,"Fps":60,"Quasar":false}]""");
        var path = Path.Combine(_folder, "old.json.gz");
        var before = File.ReadAllBytes(path);
        var card = Assert.Single(store.List());
        Assert.Empty(card.Samples);
        foreach (var s in new[] { card, store.Load("old")! })
            Assert.Equal((2, true, true), (s.ActiveSeconds, s.Quasar, s.Mixed));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Explicit_zero_activity_also_requires_counting_samples()
    {
        var store = new SessionStore(_folder);
        Archive("zero", """{"Id":"zero","GameId":"test","GameName":"Проба","Seconds":300,"ActiveSeconds":0,"Summary":{"Frames":18000,"Fps":60}}""",
            """[{"T":1,"Front":true,"Fps":60,"Quasar":true}]""");
        var card = Assert.Single(store.List());
        Assert.Equal((1, true), (card.ActiveSeconds, card.Quasar));
        Assert.Equal(store.Load("zero")!.ActiveSeconds, card.ActiveSeconds);
        Assert.Empty(card.Samples);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[")]
    [InlineData("""[{"T":1,"Front":true,"Fps":60,"FreeRam":-1}]""")]
    public void Damaged_samples_leave_legacy_header_without_unconfirmed_time(string? samples)
    {
        var store = new SessionStore(_folder);
        Archive("old", """{"Id":"old","GameId":"test","GameName":"Проба","Seconds":300,"Summary":{"Frames":18000,"Fps":60}}""", samples);
        var card = Assert.Single(store.List());
        Assert.Equal(("old", 0), (card.Id, card.ActiveSeconds));
        Assert.Empty(card.Samples);
        Assert.Null(store.Load("old"));
    }

    [Fact]
    public void Impossible_sample_count_cannot_inflate_legacy_time()
    {
        var store = new SessionStore(_folder);
        Archive("old", """{"Id":"old","GameId":"test","GameName":"Проба","Seconds":1,"Summary":{"Frames":60,"Fps":60}}""",
            """[{"T":0,"Front":true,"Fps":60},{"T":1,"Front":true,"Fps":60},{"T":2,"Front":true,"Fps":60}]""");
        var path = Path.Combine(_folder, "old.json.gz");
        var before = File.ReadAllBytes(path);
        Assert.Equal(0, Assert.Single(store.List()).ActiveSeconds);
        Assert.Null(store.Load("old", out var revision));
        Assert.Equal("", revision);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Legacy_activity_can_include_one_initial_sample_before_the_first_second()
    {
        var store = new SessionStore(_folder);
        Archive("old", """{"Id":"old","GameId":"test","GameName":"Проба","Seconds":1,"Summary":{"Frames":60,"Fps":60}}""",
            """[{"T":0,"Front":true,"Fps":60},{"T":1,"Front":true,"Fps":60}]""");
        Assert.Equal(2, Assert.Single(store.List()).ActiveSeconds);
        var session = store.Load("old", out var revision);
        Assert.NotNull(session);
        Assert.Equal(2, session.ActiveSeconds);
        Assert.NotEmpty(revision);
    }

    [Fact]
    public void Verified_nonzero_activity_needs_only_the_header_for_listing()
    {
        var store = new SessionStore(_folder);
        Archive("fast", """{"Id":"fast","GameId":"test","GameName":"Проба","Seconds":300,"ActiveSeconds":299,"Summary":{"Frames":18000,"Fps":60}}""", null);
        Assert.Equal(299, Assert.Single(store.List()).ActiveSeconds);
        Assert.Null(store.Load("fast"));
    }

    [Fact]
    public void Missing_measurements_and_real_zeroes_are_distinct_after_reopening_an_archive()
    {
        var store = new SessionStore(_folder);
        var s = Recording("sensors");
        store.Save(s with { Samples = [s.Samples[0], s.Samples[1] with { GpuLoad = 0, Vram = 0 }] });
        var samples = JsonSerializer.SerializeToElement(store.Load(s.Id)!.Samples);
        foreach (var name in new[] { "GpuLoad", "Vram" })
        {
            Assert.Equal(JsonValueKind.Null, samples[0].GetProperty(name).ValueKind);
            Assert.Equal(0, samples[1].GetProperty(name).GetInt32());
        }
    }

    [Theory]
    [InlineData("другой/сеанс")]
    [InlineData("поток:архив")]
    public void A_game_identifier_is_not_a_path(string id)
    {
        var store = new SessionStore(_folder);
        Assert.Throws<ArgumentException>(() => store.Save(Recording(id)));
        Assert.Null(store.Load(id));
    }
}
