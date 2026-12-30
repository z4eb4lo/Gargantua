using Gargantua.Core.Audit;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Tests.Devour;

namespace Gargantua.Tests.Audit;

public sealed class GpuIdleRepairTests : OnDisk
{
    // У каждой сессии драйвера своя копия. Сохранение может вернуться без ошибки и ничего не записать.
    sealed class Driver
    {
        public Dictionary<nint, uint?> Power = new() { [1] = 1, [2] = null, [3] = 0, [4] = 5 };
        public bool IgnoreSave, Missing;
        public INvProfiles Open() => new Profiles(this);
    }

    sealed class Profiles(Driver driver) : INvProfiles
    {
        readonly Dictionary<nint, uint?> _power = new(driver.Power);
        public nint Base() => 1;
        public nint ForApp(string exe) => exe switch
        {
            "genshinimpact.exe" when !driver.Missing => 2, "yuanshen.exe" => 3, "other.exe" => 4, _ => 0,
        };
        public NvSetting? Get(nint profile, uint setting) => _power[profile] is { } own
            ? new(own, true, false) : new(_power[1] ?? 5, false, false);
        public void Set(nint profile, uint setting, uint value) => _power[profile] = value;
        public void Reset(nint profile, uint setting) => _power[profile] = null;
        public void Save() { if (!driver.IgnoreSave) driver.Power = new(_power); }
        public void Dispose() { }
    }

    readonly Driver _driver = new();
    readonly List<Game> _library = [];
    Repairs Manager() => new([new GpuIdleRepair(() => _library, _driver.Open)], At("repairs.json"));

    public GpuIdleRepairTests()
    {
        Put("GenshinImpact.exe");
        _library.Add(new("genshin", "Genshin Impact", Root, ["GenshinImpact.exe", "YuanShen.exe"], "HoYoPlay"));
    }

    [Fact]
    public void Cancellation_during_the_final_driver_check_leaves_no_undo_after_restart()
    {
        using var stop = new CancellationTokenSource();
        var opens = 0;
        var fix = new GpuIdleRepair(() => _library, () =>
        {
            if (++opens == 2) stop.Cancel();
            return _driver.Open();
        });
        var manager = new Repairs([fix], At("repairs.json"));
        Assert.Throws<OperationCanceledException>(() => manager.Fix("gpu-idle", stop.Token));
        Assert.Equal(1u, _driver.Power[1]);
        Assert.Null(_driver.Power[2]);
        Assert.False(manager.CanUndo("gpu-idle"));
        Assert.False(Manager().CanUndo("gpu-idle"));
    }

    [Fact]
    public void Profile_read_failure_is_local_to_power_diagnostics()
    {
        Assert.Null(MachineReader.GlobalPowerMode(() => throw new NvApiException("GetBaseProfile", -1)));
        Assert.Equal(new NvSetting(NvProfiles.PowerMax, true, false), MachineReader.GlobalPowerMode(_driver.Open));
    }

    [Fact]
    public void Unsupported_profile_value_is_not_interpreted_as_factory_default()
    {
        _driver.Power[1] = 999;
        Assert.Null(MachineReader.GlobalPowerMode(_driver.Open));
    }

    [Fact]
    public void Only_the_installed_game_gets_the_maximum_and_undo_uses_the_original_set()
    {
        Put("Other.exe");
        _library.Add(new("other", "Другая игра", Root, ["Other.exe"], "Epic"));
        var r = Manager();
        r.Fix("gpu-idle", Stop);
        Assert.Null(_driver.Power[1]);
        Assert.Equal(1u, _driver.Power[2]);
        Assert.Equal(0u, _driver.Power[3]);
        Assert.Equal(5u, _driver.Power[4]);
        _library.Clear();
        var later = Manager();
        later.Undo("gpu-idle", Stop);
        Assert.Equal(1u, _driver.Power[1]);
        Assert.Null(_driver.Power[2]);
        Assert.False(later.CanUndo("gpu-idle"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void No_profile_or_no_game_leaves_the_global_mode_alone(bool installed)
    {
        if (installed) _driver.Missing = true;
        else _library.Clear();
        var r = Manager();
        Assert.Throws<InvalidOperationException>(() => r.Fix("gpu-idle", Stop));
        Assert.Equal(1u, _driver.Power[1]);
        Assert.False(r.CanUndo("gpu-idle"));
    }

    [Fact]
    public void Unconfirmed_driver_write_is_reported_and_undo_can_be_retried()
    {
        _driver.IgnoreSave = true;
        var r = Manager();
        Assert.Throws<InvalidOperationException>(() => r.Fix("gpu-idle", Stop));
        Assert.True(r.CanUndo("gpu-idle"));
        _driver.IgnoreSave = false;
        r.Fix("gpu-idle", Stop);
        _driver.IgnoreSave = true;
        Assert.Throws<InvalidOperationException>(() => r.Undo("gpu-idle", Stop));
        Assert.True(Manager().CanUndo("gpu-idle"));
        _driver.IgnoreSave = false;
        Manager().Undo("gpu-idle", Stop);
        Assert.Equal(1u, _driver.Power[1]);
        Assert.Null(_driver.Power[2]);
    }

    [Fact]
    public void Repeat_does_not_add_an_unrecorded_profile()
    {
        var r = Manager();
        r.Fix("gpu-idle", Stop);
        Put("YuanShen.exe");
        r.Fix("gpu-idle", Stop);
        Assert.Equal(0u, _driver.Power[3]);
        r.Undo("gpu-idle", Stop);
        Assert.Equal(0u, _driver.Power[3]);
    }

    [Fact]
    public void Lost_driver_profile_preserves_the_backup_without_changing_other_values()
    {
        var r = Manager();
        r.Fix("gpu-idle", Stop);
        _driver.Missing = true;
        Assert.Throws<InvalidOperationException>(() => r.Undo("gpu-idle", Stop));
        Assert.Null(_driver.Power[1]);
        Assert.True(Manager().CanUndo("gpu-idle"));
        _driver.Missing = false;
        Manager().Undo("gpu-idle", Stop);
        Assert.Null(_driver.Power[2]);
    }

    [Fact]
    public void An_older_backup_still_restores_a_separate_game_setting()
    {
        _driver.Power[1] = null;
        _driver.Power[2] = 1;
        _driver.Power[4] = 1;
        Put("repairs.json", """{"gpu-idle":"{\"Base\":1,\"Games\":{\"genshinimpact.exe\":null,\"other.exe\":0}}"}""");
        Manager().Undo("gpu-idle", Stop);
        Assert.Equal(1u, _driver.Power[1]);
        Assert.Null(_driver.Power[2]);
        Assert.Equal(0u, _driver.Power[4]);
        Assert.False(Manager().CanUndo("gpu-idle"));
    }
}
