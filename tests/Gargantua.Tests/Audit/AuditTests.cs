using System.Text;
using System.Text.Json;
using Gargantua.Core.Audit;
using Gargantua.Core.Platform;

namespace Gargantua.Tests.Audit;

public class FirmwareTests
{
    /// Собирает таблицу SMBIOS: заголовок структуры, поля по смещениям, затем строки с нулём на конце.
    static byte[] Table(params (byte Type, int Length, (int At, byte[] Bytes)[] Fields, string[] Strings)[] structures)
    {
        var body = new List<byte>();
        foreach (var (type, length, fields, strings) in structures)
        {
            var s = new byte[length];
            (s[0], s[1]) = (type, (byte)length);
            foreach (var (at, bytes) in fields) bytes.CopyTo(s, at);
            body.AddRange(s);
            foreach (var text in strings) { body.AddRange(Encoding.ASCII.GetBytes(text)); body.Add(0); }
            if (strings.Length == 0) body.Add(0);
            body.Add(0);
        }
        return [0, 3, 3, 0, .. BitConverter.GetBytes(body.Count), .. body];
    }

    static byte[] Word(int v) => BitConverter.GetBytes((ushort)v);

    static (byte, int, (int, byte[])[], string[]) Module(int megabytes, int rated, int actual, string slot, string maker, string part) =>
        (17, 0x28, [(0x0C, Word(megabytes)), (0x10, [1]), (0x12, [0x1A]), (0x15, Word(rated)), (0x17, [2]), (0x1A, [3]), (0x20, Word(actual))], [slot, maker, part]);

    [Fact]
    public void Board_bios_and_memory_are_read_from_the_table()
    {
        var f = Firmware.Parse(Table(
            (0, 0x18, [(4, [1]), (5, [2]), (8, [3])], ["American Megatrends", "1.D0", "07/10/2024"]),
            (2, 0x0F, [(4, [1]), (5, [2])], ["Micro-Star International Co., Ltd.", "MAG B560M MORTAR WIFI (MS-7D17)"]),
            Module(8192, 3200, 3333, "ChannelA-DIMM0", "Kingston", "ACR32D4S2S1ME-8   "),
            Module(8192, 3200, 3333, "ChannelA-DIMM1", "Samsung", "M378A1K43EB2-CWE"),
            Module(0, 0, 0, "ChannelB-DIMM0", "", ""),
            (127, 4, [], [])));

        Assert.Equal("1.D0", f.BiosVersion);
        Assert.Equal(new DateOnly(2024, 7, 10), f.BiosDate);
        Assert.Equal("MAG B560M MORTAR WIFI (MS-7D17)", f.Board);
        Assert.Equal(2, f.Memory.Count); // пустой слот не считается
        Assert.Equal(new("ChannelA-DIMM0", "Kingston", "ACR32D4S2S1ME-8", 8L << 30, 3200, 3333), f.Memory[0]);
    }

    [Fact]
    public void Missing_configured_speed_is_not_the_rated_speed()
    {
        var f = Firmware.Parse(Table(Module(8192, 3200, 0, "ChannelA-DIMM0", "Kingston", "KF3200"),
            (17, 0x20, [(0x0C, Word(8192)), (0x15, Word(3200))], [])));
        Assert.Equal(2, f.Memory.Count);
        Assert.All(f.Memory, s => Assert.Equal((3200, 0), (s.RatedMts, s.ActualMts)));
    }

    [Fact]
    public void Broken_table_gives_an_empty_answer_instead_of_a_crash()
    {
        Assert.Empty(Firmware.Parse([]).Memory);
        Assert.Empty(Firmware.Parse([0, 3, 3, 0, 255, 0, 0, 0, 17, 200, 1]).Memory);
    }

    [Fact]
    public void This_machine_introduces_itself()
    {
        var f = Firmware.Read();

        Assert.NotEmpty(f.Board);
        Assert.All(f.Memory, m => Assert.True(m.Bytes >= 1L << 30 && m.ActualMts > 1000));
        Assert.NotEmpty(f.Memory);
    }
}

public class QuietCardTests
{
    static GpuReading At(double watts, int load) => new(50, watts, 2640, 10001, load, 0, 0, 8L << 30, 0, 30, GpuBrake.None);

    [Fact]
    public void Resting_card_is_measured_right_now() => Assert.Equal((20.0, 1), MachineReader.Quiet([At(18, 0), At(22, 2)], At(51, 0)));

    [Fact]
    public void Busy_card_is_judged_by_the_last_quiet_moment() => Assert.Equal((51.0, 0), MachineReader.Quiet([At(90, 50), At(92, 54)], At(51, 0)));

    [Fact]
    public void Without_a_quiet_moment_the_truth_is_that_the_card_is_busy() => Assert.Equal((91.0, 52), MachineReader.Quiet([At(90, 50), At(92, 54)], At(88, 40)));

    [Fact]
    public void One_busy_sample_contaminates_the_short_power_window_even_if_average_load_is_low()
    {
        GpuReading[] now = [At(20, 0), At(20, 0), At(115, 20), At(20, 0), At(20, 0)];
        Assert.Equal((19.0, 1), MachineReader.Quiet(now, At(19, 1)));
        var current = MachineReader.Quiet(now, null);
        Assert.True(current.Load >= MachineReader.Resting, $"Потребление под нагрузкой приписано покою: {current}");
    }

    [Fact]
    public void A_busy_sample_without_watts_still_rules_out_a_quiet_window()
    {
        GpuReading[] now = [At(48, 0), At(0, 60), At(60, 2)];
        Assert.Equal((17.0, 0), MachineReader.Quiet(now, At(17, 0)));
        Assert.Equal(0, MachineReader.Quiet(now, null).Watts);
    }

    [Fact]
    public void Missing_load_rules_out_a_quiet_window()
    {
        var gap = At(60, 0) with { Load = null };
        GpuReading[] now = [At(51, 0), gap];
        Assert.Equal((0.0, 0), MachineReader.Quiet(now, null));
        Assert.Equal((18.0, 1), MachineReader.Quiet(now, At(18, 1)));
        Assert.Equal((80.0, 5), MachineReader.Quiet([.. now, At(80, 5)], null));
        Assert.Equal((0.0, 0), MachineReader.Quiet([gap], At(18, 1)));
    }

    [Fact]
    public void No_card_no_numbers() => Assert.Equal((0.0, 0), MachineReader.Quiet([], null));

    [Fact]
    public void Missing_power_limits_are_null_in_the_inspection()
    {
        var m = MachineReader.Read(null, []);
        Assert.Null(m.Gpu);
        Assert.Equal(JsonValueKind.Null, JsonSerializer.SerializeToElement(m.GpuPower).ValueKind);
    }

    [Fact]
    public void Failed_readings_do_not_pull_the_average_to_zero_or_replace_a_live_measurement()
    {
        Assert.Equal((51.0, 0), MachineReader.Quiet([At(51, 0), At(0, 0)], null));
        Assert.Equal((91.0, 52), MachineReader.Quiet([At(90, 50), At(92, 54)], At(0, 0)));
    }
}

public class AuditorTests
{
    static readonly MachineFacts Healthy = new()
    {
        CpuName = "Intel Core i5-11400F", Cores = 6, Threads = 12,
        Firmware = new("1.D0", new(2024, 7, 10), "MSI", "MAG B560M MORTAR", [Stick("ChannelA-DIMM0"), Stick("ChannelB-DIMM0")]),
        Gpu = new("NVIDIA GeForce RTX 5050", "621.40", "98.07", 4, 8, 4, 16, 8L << 30, 8L << 30, 3090, 10001),
        GpuPower = new(110, 140, 130, 130), GpuWatts = 11, GpuLoad = 0, GlobalPowerMode = new(NvProfiles.PowerOptimal, false, true), HardwareScheduling = true, GpuMessageInterrupts = true,
        Screen = new(2560, 1440, 260), BestHz = 260, Trim = true, GameMode = true,
        Disks = [new(0, "KINGSTON SKC3000", DiskKind.Nvme, 1L << 40, "E", new(45, 5521, 99, 18L << 40, 0))],
        Volumes = [new('E', 1L << 40, 200L << 30)], GameDrive = 'E',
    };

    static MemoryModule Stick(string slot, string maker = "Kingston", string part = "KF3200", int actual = 3200) => new(slot, maker, part, 8L << 30, 3200, actual);

    static Check? Get(MachineFacts facts, string id) => Auditor.Judge(facts).SingleOrDefault(c => c.Id == id);

    [Fact]
    public void Healthy_machine_gets_no_complaints() =>
        Assert.DoesNotContain(Auditor.Judge(Healthy), c => c.Grade is Grade.Warn or Grade.Bad);

    [Fact]
    public void An_unavailable_driver_profile_is_not_reported_as_a_good_power_setting()
    {
        var c = Get(Healthy with { GlobalPowerMode = null }, "gpu-idle")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.Null(c.Fix);
        Assert.Contains("профил", c.Why, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void No_claim_about_idle_power_without_a_sensor()
    {
        var c = Get(Healthy with { GlobalPowerMode = new(NvProfiles.PowerMax, true, false), GpuWatts = 0 }, "gpu-idle")!;
        Assert.DoesNotContain("0 Вт", c.Value);
        Assert.Equal(Grade.Bad, c.Grade);
    }

    [Theory]
    [InlineData("gpu-link")]
    [InlineData("rebar")]
    public void Missing_gpu_identification_data_cannot_confirm_or_rule_out_a_bottleneck(string id)
    {
        var card = Healthy.Gpu! with { PcieMaxWidth = 0, PcieWidth = 0, PcieMaxGen = 0, Bar1 = 0, Vram = 0 };
        var check = Get(Healthy with { Gpu = card }, id)!;
        Assert.Equal(Grade.Note, check.Grade);
        Assert.Null(check.Fix);
        Assert.DoesNotContain("×0", check.Value);
    }

    [Fact]
    public void Gpu_link_separates_current_generation_from_limit()
    {
        var c = Get(Healthy with { Gpu = Healthy.Gpu! with { PcieGen = 1 } }, "gpu-link")!;
        Assert.Equal("PCIe 1.0 ×8", c.Value);
        Assert.Equal(Grade.Note, c.Grade);
        Assert.Contains("4.0", c.Why);
        Assert.Contains("нагруз", c.Why);
        Assert.Equal(Grade.Good, Get(Healthy, "gpu-link")!.Grade);
    }

    [Fact]
    public void Missing_current_generation_is_unknown()
    {
        var c = Get(Healthy with { Gpu = Healthy.Gpu! with { PcieGen = 0 } }, "gpu-link")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.DoesNotContain("PCIe 0", c.Value);
    }

    [Fact]
    public void Small_bar_reports_measured_size_without_promising_frames()
    {
        var c = Get(Healthy with { Gpu = Healthy.Gpu! with { Bar1 = 512L << 20 } }, "rebar")!;
        Assert.Contains("512", c.Why);
        Assert.DoesNotContain("процентов кадров", c.Why);
    }

    [Fact]
    public void Card_that_never_rests_is_reported_with_its_real_consumption()
    {
        var c = Get(Healthy with { GlobalPowerMode = new(NvProfiles.PowerMax, true, false), GpuWatts = 51 }, "gpu-idle")!;

        Assert.Equal(Grade.Bad, c.Grade);
        Assert.Contains("51 Вт", c.Value);
        Assert.NotNull(c.Fix);
    }

    [Theory]
    [InlineData(true, 51, 2)]
    [InlineData(false, 39, 3)]
    [InlineData(false, 19, 4)]
    public void Power_observation_identifies_its_load_instead_of_claiming_the_card_is_idle(bool pinned, int watts, int load)
    {
        var c = Get(Healthy with
        {
            GlobalPowerMode = pinned ? new(NvProfiles.PowerMax, true, false) : Healthy.GlobalPowerMode,
            GpuWatts = watts, GpuLoad = load,
        }, "gpu-idle")!;
        Assert.Contains($"{watts} Вт", c.Value);
        Assert.Contains($"{load} %", c.Value);
        Assert.DoesNotContain("в простое", c.Value);
        Assert.Contains("замер", c.Why, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Without_an_installed_game_the_gpu_check_cannot_offer_a_transfer_to_its_profile()
    {
        var c = Get(Healthy with { GlobalPowerMode = new(NvProfiles.PowerMax, true, false), GameDrive = null }, "gpu-idle")!;
        Assert.Null(c.Fix);
        Assert.Equal(Grade.Bad, c.Grade);
    }

    [Fact]
    public void Idle_profile_explains_the_effect_on_other_programs_before_confirmation()
    {
        var c = Get(Healthy with { GlobalPowerMode = new(NvProfiles.PowerMax, true, false) }, "gpu-idle")!;
        Assert.Contains("Genshin", c.Why);
        Assert.NotEmpty(c.Warning!);
        Assert.Contains("друг", c.Warning!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Consumption_under_load_is_not_passed_off_as_idle()
    {
        var c = Get(Healthy with { GlobalPowerMode = new(NvProfiles.PowerMax, true, false), GpuWatts = 120, GpuLoad = 90 }, "gpu-idle")!;

        Assert.DoesNotContain("120", c.Value);
        Assert.NotNull(c.Fix);
    }

    [Fact]
    public void System_security_and_capture_settings_are_read_only()
    {
        var c = Get(Healthy with { MemoryIntegrity = true, MemoryIntegrityWanted = true, HasVanguard = true }, "hvci")!;

        Assert.Equal(Grade.Good, c.Grade);
        Assert.Null(c.Fix);
        Assert.Null(Get(Healthy with { BackgroundCapture = true }, "capture")?.Fix);
        Assert.Null(Get(Healthy with { GameMode = false }, "game-mode")?.Fix);
    }

    [Fact]
    public void Change_waiting_for_a_restart_says_so_and_is_not_offered_again()
    {
        var c = Get(Healthy with { MemoryIntegrity = true, MemoryIntegrityWanted = false }, "hvci")!;

        Assert.Null(c.Fix);
        Assert.Contains("перезагруз", c.Value, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mixed_kits_and_one_empty_channel_are_noticed()
    {
        var mixed = Get(Healthy with { Firmware = Healthy.Firmware with { Memory = [Stick("ChannelA-DIMM0"), Stick("ChannelA-DIMM1", "Samsung", "M378"), Stick("ChannelB-DIMM0"), Stick("ChannelB-DIMM1", "Samsung", "M378")] } }, "ram")!;
        var single = Get(Healthy with { Firmware = Healthy.Firmware with { Memory = [Stick("ChannelA-DIMM0"), Stick("ChannelA-DIMM1")] } }, "ram")!;
        var slow = Get(Healthy with { Firmware = Healthy.Firmware with { Memory = [Stick("ChannelA-DIMM0", actual: 2133), Stick("ChannelB-DIMM0", actual: 2133)] } }, "ram")!;

        Assert.Equal(Grade.Note, mixed.Grade);
        Assert.Contains("Samsung", mixed.Why);
        Assert.Equal(Grade.Bad, single.Grade);
        Assert.Equal(Grade.Bad, slow.Grade);
        Assert.Contains("XMP", slow.Why);
    }

    [Fact]
    public void Unknown_speed_does_not_diagnose_xmp()
    {
        var c = Get(Healthy with { Firmware = Healthy.Firmware with { Memory = [Stick("ChannelA-DIMM0", actual: 0), Stick("ChannelB-DIMM1")] } }, "ram")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.DoesNotContain("0 МТ/с", c.Value);
        Assert.DoesNotContain("XMP", c.Why);
    }

    [Fact]
    public void Unlabelled_slots_do_not_prove_single_channel()
    {
        var c = Get(Healthy with { Firmware = Healthy.Firmware with { Memory = [Stick("BANK 0"), Stick("BANK 1")] } }, "ram")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.DoesNotContain("один канал", c.Value);
    }

    [Fact]
    public void Two_mixed_sticks_are_not_four()
    {
        var c = Get(Healthy with { Firmware = Healthy.Firmware with { Memory = [Stick("Controller0-ChannelA-DIMM0"), Stick("ChannelB-DIMM1", "Samsung")] } }, "ram")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.Contains("Samsung", c.Why);
        Assert.DoesNotContain("четыре", c.Why, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Screen_below_its_best_rate_can_be_fixed_in_one_click()
    {
        var c = Get(Healthy with { Screen = new(2560, 1440, 60) }, "screen")!;

        Assert.Equal(Grade.Bad, c.Grade);
        Assert.Contains("60", c.Value);
        Assert.NotNull(c.Fix);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 260)]
    [InlineData(60, 0)]
    public void Missing_refresh_does_not_pass_or_offer_a_switch(int now, int best)
    {
        var c = Get(Healthy with { Screen = new(2560, 1440, now), BestHz = best }, "screen")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.Null(c.Fix);
        Assert.DoesNotContain("Гц", c.Value);
    }

    [Fact]
    public void Unknown_screen_has_no_best_rate() => Assert.Equal(0, Display.BestHz(new(2560, 1440, 0)));

    [Fact]
    public void A_virtual_display_never_offers_to_change_the_monitor()
    {
        var c = Get(Healthy with { Screen = new(2560, 1440, 32) { Remote = true } }, "screen")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.Contains("удалён", c.Value);
        Assert.Null(c.Fix);
    }

    [Theory]
    [InlineData(99, 0, 5000, Grade.Good)]
    [InlineData(89, 2, 91593, Grade.Warn)]
    [InlineData(5, 0, 20000, Grade.Bad)]
    [InlineData(null, 40, 30000, Grade.Bad)]
    public void Disk_health_is_graded_by_facts(int? left, long bad, long hours, Grade expected)
    {
        var disk = new DiskInfo(0, "Corsair Force GT", DiskKind.Sata, 240L << 30, "C", new(34, hours, left, null, bad));

        Assert.Equal(expected, Get(Healthy with { Disks = [disk], Volumes = [new('C', 240L << 30, 60L << 30)] }, "disk-C")!.Grade);
    }

    [Fact]
    public void Full_disk_is_sent_to_the_black_hole()
    {
        var disk = new DiskInfo(1, "WDC WD10EZEX", DiskKind.Hdd, 1000L << 30, "D", new(39, 49125, null, null, 0));
        var c = Get(Healthy with { Disks = [disk], Volumes = [new('D', 1000L << 30, 10L << 30)] }, "disk-D")!;

        Assert.Equal(Grade.Bad, c.Grade);
        Assert.Equal("accretion", c.Goto);
    }

    [Fact]
    public void Missing_volume_and_smart_do_not_imply_zero_free_bytes()
    {
        var disk = Healthy.Disks[0] with { Health = null };
        var m = Healthy with { Disks = [disk], Volumes = [] };
        var c = Get(m, "disk-E")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.DoesNotContain("свободно 0", c.Value);
        Assert.Equal(Grade.Bad, Get(m with { Volumes = [new('E', 1000, 0)] }, "disk-E")!.Grade);
        Assert.Equal(Grade.Bad, Get(m with { Disks = [disk with { Health = new(35, 100, 4, null, 0) }] }, "disk-E")!.Grade);
    }

    [Theory]
    [InlineData(0, 4, 4)]
    [InlineData(4, 0, 4)]
    [InlineData(4, 4, 0)]
    public void Partial_nvme_link_cannot_grade_the_slot(int width, int maxGen, int maxWidth)
    {
        var c = Get(Healthy with { NvmeLinks = [new(4, width, maxGen, maxWidth)] }, "nvme-slot")!;
        Assert.Equal(Grade.Note, c.Grade);
        Assert.DoesNotContain("×0", c.Value);
    }

    [Fact]
    public void Unmapped_links_are_not_assigned_to_the_first_nvme()
    {
        var second = Healthy.Disks[0] with { Number = 1, Letters = "F" };
        Assert.Null(Get(Healthy with { Disks = [.. Healthy.Disks, second], NvmeLinks = [new(4, 4, 4, 4), new(3, 2, 4, 4)] }, "nvme-slot"));
    }

    [Fact]
    public void Nvme_alone_does_not_rule_out_a_bottleneck() =>
        Assert.DoesNotContain("упирается не в диск", Get(Healthy, "game-disk")!.Why);

    [Fact]
    public void Drive_in_a_slow_slot_is_noticed()
    {
        Assert.Equal(Grade.Warn, Get(Healthy with { NvmeLinks = [new(3, 4, 4, 4)] }, "nvme-slot")!.Grade);
        Assert.Equal(Grade.Good, Get(Healthy with { NvmeLinks = [new(4, 4, 4, 4)] }, "nvme-slot")!.Grade);
    }

    [Fact]
    public void Game_on_a_hard_drive_is_a_problem()
    {
        var disk = new DiskInfo(1, "WDC WD10EZEX", DiskKind.Hdd, 1000L << 30, "D", new(39, 1000, null, null, 0));

        Assert.Equal(Grade.Warn, Get(Healthy with { Disks = [disk], Volumes = [new('D', 1000L << 30, 500L << 30)], GameDrive = 'D' }, "game-disk")!.Grade);
        Assert.Equal(Grade.Good, Get(Healthy, "game-disk")!.Grade);
    }
}

public class RepairsTests : IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N")[..12]);

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); GC.SuppressFinalize(this); }

    static CancellationToken Stop => TestContext.Current.CancellationToken;

    sealed class Knob(string value, string id = "knob") : IRepair
    {
        public string Value = value;
        public bool Stuck;
        public Action? OnValid, BeforeWrite, AfterWrite;
        public string Id => id;
        public bool Valid(string snapshot) { OnValid?.Invoke(); return !string.IsNullOrWhiteSpace(snapshot); }
        public string Capture() => Value;
        public void Apply(string snapshot, Action begin)
        {
            BeforeWrite?.Invoke();
            begin();
            Value = "починено";
            AfterWrite?.Invoke();
        }
        public void Undo(string was, CancellationToken stop = default) { if (!Stuck) Value = was; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Interrupted_backup_blocks_live_status_before_the_next_command(bool locked)
    {
        var path = Path.Combine(_folder, "repairs.json");
        var other = new Knob("другая настройка", "other");
        var knob = new Knob("исходное");
        var manager = new Repairs([knob, other], path);
        manager.Fix("other", Stop);
        Assert.True(manager.CanUndo("other"));
        var original = File.ReadAllBytes(path);
        File.WriteAllText(path + ".new", "{\"knob\":");
        using (locked ? File.Open(path + ".new", FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            if (locked) Assert.False(manager.CanUndo("other"));
            Assert.Contains("repairs.json.new", manager.Error!);
            Assert.False(manager.CanUndo("other"));
            Assert.Throws<InvalidOperationException>(() => manager.Undo("other", Stop));
            Assert.Throws<InvalidOperationException>(() => manager.Fix("knob", Stop));
        }
        Assert.Equal("починено", other.Value);
        Assert.Equal("исходное", knob.Value);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal("{\"knob\":", File.ReadAllText(path + ".new"));
    }

    [Fact]
    public void Status_during_staging_does_not_prevent_retry_after_cancellation()
    {
        var path = Path.Combine(_folder, "repairs.json");
        var knob = new Knob("исходное");
        var manager = new Repairs([knob], path);
        using var stop = new CancellationTokenSource();
        knob.BeforeWrite = () =>
        {
            Assert.True(File.Exists(path + ".new"));
            Assert.Null(manager.Error);
            Assert.False(manager.CanUndo("knob"));
            stop.Cancel();
        };
        Assert.Throws<OperationCanceledException>(() => manager.Fix("knob", stop.Token));
        Assert.False(File.Exists(path + ".new"));
        knob.BeforeWrite = null;
        manager.Fix("knob", Stop);
        Assert.True(manager.CanUndo("knob"));
        manager.Undo("knob", Stop);
        Assert.Equal("исходное", knob.Value);
    }

    [Fact]
    public void Cancellation_during_validation_cannot_offer_undo_for_an_untouched_device() => CancelFirst(true);

    [Fact]
    public void Cancellation_inside_apply_cannot_offer_undo_for_an_untouched_device() => CancelFirst(false);

    void CancelFirst(bool validation)
    {
        var path = Path.Combine(_folder, "repairs.json");
        using var stop = new CancellationTokenSource();
        var other = new Knob("другая настройка", "other");
        var knob = new Knob("исходное");
        Repairs Start() => new([knob, other], path);
        var manager = Start();
        manager.Fix("other", Stop);
        var original = File.ReadAllBytes(path);
        if (validation) knob.OnValid = stop.Cancel;
        else knob.BeforeWrite = stop.Cancel;
        Assert.Throws<OperationCanceledException>(() => manager.Fix("knob", stop.Token));
        Assert.Equal("исходное", knob.Value);
        knob.Value = "вручную";
        var later = Start();
        Assert.False(manager.CanUndo("knob"));
        Assert.False(later.CanUndo("knob"));
        Assert.Throws<InvalidOperationException>(() => later.Undo("knob", Stop));
        Assert.Equal("вручную", knob.Value);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".new"));
        later.Undo("other", Stop);
        Assert.Equal("другая настройка", other.Value);
    }

    [Fact]
    public void An_interrupted_write_and_a_cancelled_repeat_keep_the_first_original()
    {
        var path = Path.Combine(_folder, "repairs.json");
        using var stop = new CancellationTokenSource();
        var knob = new Knob("исходное") { AfterWrite = () => throw new OperationCanceledException() };
        var manager = new Repairs([knob], path);
        Assert.Throws<OperationCanceledException>(() => manager.Fix("knob", Stop));
        Assert.Equal("починено", knob.Value);
        knob.AfterWrite = null;
        knob.BeforeWrite = stop.Cancel;
        Assert.Throws<OperationCanceledException>(() => manager.Fix("knob", stop.Token));
        var later = new Repairs([knob], path);
        Assert.True(later.CanUndo("knob"));
        later.Undo("knob", Stop);
        Assert.Equal("исходное", knob.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancellation_cannot_promote_a_locked_or_replaced_temporary_backup(bool replace)
    {
        var path = Path.Combine(_folder, "repairs.json");
        using var stop = new CancellationTokenSource();
        FileStream? held = null;
        var knob = new Knob("исходное");
        knob.BeforeWrite = () =>
        {
            if (replace) File.WriteAllText(path + ".new", "чужое");
            else if (File.Exists(path + ".new")) held = File.Open(path + ".new", FileMode.Open, FileAccess.Read, FileShare.Read);
            stop.Cancel();
        };
        var manager = new Repairs([knob], path);
        try { Assert.Throws<OperationCanceledException>(() => manager.Fix("knob", stop.Token)); }
        finally { held?.Dispose(); }
        Assert.False(manager.CanUndo("knob"));
        Assert.False(File.Exists(path));
        Assert.Equal("исходное", knob.Value);
        if (replace) Assert.Equal("чужое", File.ReadAllText(path + ".new"));
        else Assert.NotNull(held);
        var later = new Repairs([knob], path);
        Assert.NotNull(later.Error);
        Assert.False(later.CanUndo("knob"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".new")]
    public void A_foreign_backup_appearing_before_the_write_survives(string suffix)
    {
        var path = Path.Combine(_folder, "repairs.json");
        Directory.CreateDirectory(_folder);
        var knob = new Knob("исходное") { OnValid = () => File.WriteAllText(path + suffix, "{обрыв") };
        var manager = new Repairs([knob], path);
        Assert.Throws<InvalidOperationException>(() => manager.Fix("knob", Stop));
        Assert.Equal("исходное", knob.Value);
        Assert.Equal("{обрыв", File.ReadAllText(path + suffix));
        Assert.False(manager.CanUndo("knob"));
    }

    [Fact]
    public void The_original_backup_must_still_match_at_the_first_device_write()
    {
        var path = Path.Combine(_folder, "repairs.json");
        var other = new Knob("другая настройка", "other");
        var knob = new Knob("исходное") { BeforeWrite = () => File.AppendAllText(path, " ") };
        var manager = new Repairs([knob, other], path);
        manager.Fix("other", Stop);
        var expected = File.ReadAllText(path) + " ";
        Assert.Throws<InvalidOperationException>(() => manager.Fix("knob", Stop));
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".new"));
        Assert.Equal("исходное", knob.Value);
        var later = new Repairs([knob, other], path);
        Assert.False(later.CanUndo("knob"));
        Assert.True(later.CanUndo("other"));
    }

    [Fact]
    public void A_blocked_backup_replacement_does_not_change_the_device_or_the_previous_backup()
    {
        var path = Path.Combine(_folder, "repairs.json");
        var other = new Knob("другая настройка", "other");
        var knob = new Knob("исходное");
        var manager = new Repairs([knob, other], path);
        manager.Fix("other", Stop);
        var expected = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<UnauthorizedAccessException>(() => manager.Fix("knob", Stop));
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".new"));
        Assert.Equal("исходное", knob.Value);
        Assert.False(manager.CanUndo("knob"));
        Assert.True(manager.CanUndo("other"));
    }

    [Fact]
    public void A_registry_string_cannot_be_saved_as_an_integer_to_restore()
    {
        var r = new RegistryRepair("read-only", @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", 0);
        Assert.Throws<InvalidOperationException>(() => r.Capture());
    }

    [Fact]
    public void A_silent_failure_to_restore_preserves_the_original_for_a_retry()
    {
        var path = Path.Combine(_folder, "repairs.json");
        var knob = new Knob("исходное");
        var r = new Repairs([knob], path);
        r.Fix("knob", Stop);
        knob.Stuck = true;
        Assert.Throws<InvalidOperationException>(() => r.Undo("knob", Stop));
        Assert.True(r.CanUndo("knob"));
        knob.Stuck = false;
        var later = new Repairs([knob], path);
        later.Undo("knob", Stop);
        Assert.Equal("исходное", knob.Value);
        Assert.False(later.CanUndo("knob"));
    }

    [Theory]
    [InlineData("gpu-idle", "{}")]
    [InlineData("gpu-idle", """{"Games":{"genshinimpact.exe":null}}""")]
    [InlineData("gpu-idle", """{"Base":1,"Games":null}""")]
    [InlineData("gpu-idle", """{"Base":1,"Games":{"old.exe":0,"old.exe":1}}""")]
    [InlineData("gpu-idle", """{"Base":1,"Games":{"":1}}""")]
    [InlineData("gpu-idle", """{"Base":1,"Games":{"x.exe":0,"X.exe":1}}""")]
    [InlineData("gpu-idle", """{"Base":6,"Games":{"genshinimpact.exe":0}}""")]
    [InlineData("gpu-idle", """{"Base":1,"Games":{"genshinimpact.exe":4294967295}}""")]
    [InlineData("screen", "0")]
    [InlineData("screen", "нет")]
    [InlineData("screen", "2147483647")]
    [InlineData("screen", """{"Width":2560,"Height":1440,"Hz":60,"Remote":true}""")]
    [InlineData("screen", """{"Width":0,"Height":1440,"Hz":60}""")]
    [InlineData("screen", """{"Width":2560,"Height":1440,"Hz":60,"Hz":144}""")]
    [InlineData("screen", """{"Width":2560,"Height":1440}""")]
    [InlineData("hags", "не число")]
    [InlineData("hags", "-1")]
    [InlineData("hags", "42")]
    [InlineData("trim", "100")]
    [InlineData("trim", "4294967296")]
    public void Malformed_device_state_cannot_be_offered_for_undo(string id, string previous)
    {
        var path = Path.Combine(_folder, "repairs.json");
        Directory.CreateDirectory(_folder);
        var json = JsonSerializer.Serialize(new Dictionary<string, string> { [id] = previous });
        File.WriteAllText(path, json);
        // Только загрузка; к устройствам и реестру не обращаемся.
        IRepair[] choices = [new GpuIdleRepair(() => []), new ScreenRepair(),
            new RegistryRepair("hags", "", "", 2), new RegistryRepair("trim", "", "", 0)];
        var r = new Repairs(choices, path);
        Assert.False(r.CanUndo(id));
        Assert.Contains("repairs.json", r.Error!);
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void Fix_remembers_what_was_there_and_gives_it_back_even_after_a_restart()
    {
        var knob = new Knob("как было");
        new Repairs([knob], Path.Combine(_folder, "repairs.json")).Fix("knob", Stop);
        Assert.Equal("починено", knob.Value);

        var later = new Repairs([knob], Path.Combine(_folder, "repairs.json"));
        Assert.True(later.CanUndo("knob"));
        later.Undo("knob", Stop);

        Assert.Equal("как было", knob.Value);
        Assert.False(later.CanUndo("knob"));
    }

    [Fact]
    public void Corrupt_repair_backup_is_preserved_and_prevents_writes()
    {
        var path = Path.Combine(_folder, "repairs.json");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path, "{ оборвано");
        var knob = new Knob("исходное");
        var r = new Repairs([knob], path);
        Assert.Throws<InvalidOperationException>(() => r.Fix("knob", Stop));
        Assert.Equal("исходное", knob.Value);
        Assert.Equal("{ оборвано", File.ReadAllText(path));
    }

    [Fact]
    public void An_interrupted_first_backup_is_not_replaced_by_a_new_fix()
    {
        var path = Path.Combine(_folder, "repairs.json");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path + ".new", "единственная копия");
        var knob = new Knob("сейчас");
        var r = new Repairs([knob], path);
        Assert.Throws<InvalidOperationException>(() => r.Fix("knob", Stop));
        Assert.Equal("сейчас", knob.Value);
        Assert.Equal("единственная копия", File.ReadAllText(path + ".new"));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("""{"knob":"исходное","knob":"чужое"}""")]
    [InlineData("""{"knob":null}""")]
    [InlineData("""{"knob":"  "}""")]
    [InlineData("""{"":"исходное"}""")]
    public void Unusable_previous_state_cannot_be_applied_or_replaced(string text)
    {
        var path = Path.Combine(_folder, "repairs.json");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path, text);
        var knob = new Knob("сейчас");
        var r = new Repairs([knob], path);
        Assert.False(r.CanUndo("knob"));
        Assert.Throws<InvalidOperationException>(() => r.Fix("knob", Stop));
        Assert.Throws<InvalidOperationException>(() => r.Undo("knob", Stop));
        Assert.Equal("сейчас", knob.Value);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Changes_to_the_backup_after_startup_do_not_silently_disappear(bool cancel)
    {
        var path = Path.Combine(_folder, "repairs.json");
        var knob = new Knob("исходное");
        var r = new Repairs([knob], path);
        r.Fix("knob", Stop);
        File.WriteAllText(path, """{"knob":"другая копия"}""");
        Assert.Throws<InvalidOperationException>(() => { if (cancel) r.Undo("knob", Stop); else r.Fix("knob", Stop); });
        Assert.Equal("починено", knob.Value);
        Assert.Equal("""{"knob":"другая копия"}""", File.ReadAllText(path));
    }

    [Fact]
    public void Repeated_writes_cannot_bypass_a_failed_backup()
    {
        var knob = new Knob("исходное");
        var path = Path.Combine(_folder, "repairs.json");
        var r = new Repairs([knob], path);
        Directory.CreateDirectory(path + ".new");
        Assert.Throws<UnauthorizedAccessException>(() => r.Fix("knob", Stop));
        Assert.Throws<UnauthorizedAccessException>(() => r.Fix("knob", Stop));
        Assert.False(r.CanUndo("knob"));
        Assert.Equal("исходное", knob.Value);
    }

    [Fact]
    public void Second_fix_does_not_forget_the_original_state()
    {
        var knob = new Knob("как было");
        var r = new Repairs([knob], Path.Combine(_folder, "repairs.json"));
        r.Fix("knob", Stop);
        r.Fix("knob", Stop);
        r.Undo("knob", Stop);

        Assert.Equal("как было", knob.Value);
    }
}
