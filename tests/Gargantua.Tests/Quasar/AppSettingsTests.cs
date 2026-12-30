using Gargantua.Core.Quasar;
using Gargantua.Tests.Devour;

namespace Gargantua.Tests.Quasar;

public class AppSettingsTests : OnDisk
{
    const string Name = "settings.json";
    const string Saved = """
        {"quasar":{"off":["gpu-clocks"],"auto":[],"gpuWatts":125,"coreOffset":30,"memoryOffset":100,"record":false,"fates":{}},
         "ignored":["70c120c6d3c94492"],"sound":false,"reducedMotion":true}
        """;

    [Fact]
    public void First_launch_enables_the_game_profile_without_overclocking()
    {
        var path = At(Name);
        var first = AppSettings.Load(path);
        Assert.Contains("genshin", first.Quasar.Auto);
        Assert.Contains("gpu-clocks", first.Quasar.Off);
        Assert.False(File.Exists(path));
        first.Save(path);
        Assert.Contains("genshin", AppSettings.Load(path).Quasar.Auto);
    }

    [Fact]
    public void Old_background_choices_do_not_prevent_loading_the_hardware_and_cleanup_settings()
    {
        var path = Put(Name, Saved);
        var loaded = AppSettings.Load(path);
        Assert.Empty(loaded.Quasar.Auto);
        Assert.Contains("gpu-clocks", loaded.Quasar.Off);
        Assert.True(loaded.ReducedMotion);
        Assert.False(loaded.Sound);
        (loaded with { Sound = true }).Save(path);
        var saved = AppSettings.Load(path);
        Assert.True(saved.Sound);
        Assert.False(saved.Quasar.Record);
        Assert.Equal(125, saved.Quasar.GpuWatts);
        Assert.Equal(30, saved.Quasar.CoreOffset);
        Assert.Equal(100, saved.Quasar.MemoryOffset);
        Assert.Equal("70c120c6d3c94492", Assert.Single(saved.Ignored));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"quasar":null,"ignored":[]}""")]
    [InlineData("""{"quasar":{"off":[],"gpuWatts":125,"record":false},"ignored":[]}""")]
    [InlineData("""{"quasar":{"off":[],"auto":["genshin"],"record":true},"ignored":[]}""")]
    [InlineData("""{"quasar":{"off":[],"auto":["genshin"],"gpuWatts":0},"ignored":[]}""")]
    [InlineData("""{"quasar":{"auto":["genshin"],"gpuWatts":0,"record":true},"ignored":[]}""")]
    [InlineData("""{"quasar":{"off":[],"auto":["genshin"],"gpuWatts":0,"record":true}}""")]
    public void Damaged_or_incomplete_settings_cannot_turn_on_automatic_hardware_changes(string json)
    {
        var loaded = AppSettings.Load(Put(Name, json));
        Assert.Empty(loaded.Quasar.Auto);
        Assert.False(loaded.Quasar.Record);
        Assert.Contains("gpu-clocks", loaded.Quasar.Off);
    }

    [Theory]
    [InlineData("\"off\":[\"gpu-clocks\"]", "\"off\":null")]
    [InlineData("\"off\":[\"gpu-clocks\"]", "\"off\":[null]")]
    [InlineData("\"auto\":[]", "\"auto\":null")]
    [InlineData("\"auto\":[]", "\"auto\":[],\"auto\":[\"genshin\"]")]
    [InlineData("\"auto\":[]", "\"auto\":[\" \"]")]
    [InlineData("\"gpuWatts\":125", "\"gpuWatts\":-1")]
    [InlineData("\"coreOffset\":30", "\"coreOffset\":601")]
    [InlineData("\"memoryOffset\":100", "\"memoryOffset\":4001")]
    [InlineData("[\"70c120c6d3c94492\"]", "null")]
    [InlineData("[\"70c120c6d3c94492\"]", "[null]")]
    public void Changing_sound_must_not_overwrite_unreadable_preferences(string original, string broken)
    {
        var bad = Saved.Replace(original, broken);
        Assert.NotEqual(Saved, bad);
        var path = Put(Name, bad);
        var settings = AppSettings.Load(path);
        Assert.Throws<InvalidOperationException>(() => (settings with { Sound = true }).Save(path));
        Assert.Equal(bad, File.ReadAllText(path));
    }

    [Fact]
    public void Locked_settings_are_not_mistaken_for_first_launch_or_replaced_after_unlock()
    {
        var path = Put(Name, Saved);
        AppSettings loaded;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) loaded = AppSettings.Load(path);
        Assert.Empty(loaded.Quasar.Auto);
        Assert.Throws<InvalidOperationException>(() => loaded.Save(path));
        Assert.Equal(Saved, File.ReadAllText(path));
    }

    [Fact]
    public void Interrupted_initial_write_preserves_the_only_copy()
    {
        var interrupted = Put(Name + ".new", Saved);
        var path = At(Name);
        var loaded = AppSettings.Load(path);
        Assert.Empty(loaded.Quasar.Auto);
        Assert.Throws<InvalidOperationException>(() => loaded.Save(path));
        Assert.False(File.Exists(path));
        Assert.Equal(Saved, File.ReadAllText(interrupted));
    }

    [Fact]
    public void A_late_sound_toggle_cannot_erase_an_exclusion_added_after_launch()
    {
        var path = Put(Name, Saved);
        var old = AppSettings.Load(path);
        var latest = Saved.Replace("70c120c6d3c94492", "0123456789abcdef");
        File.WriteAllText(path, latest);
        Assert.Throws<InvalidOperationException>(() => (old with { Sound = true }).Save(path));
        Assert.Equal(latest, File.ReadAllText(path));
    }

    [Fact]
    public void Successive_edits_from_the_same_loaded_settings_are_kept()
    {
        var path = At(Name);
        var first = AppSettings.Load(path) with { Sound = false };
        first.Save(path);
        var second = first with { ReducedMotion = true };
        second.Save(path);
        var third = second with { Ignored = ["6543210987654321"] };
        third.Save(path);
        var loaded = AppSettings.Load(path);
        Assert.True(loaded.ReducedMotion);
        Assert.False(loaded.Sound);
        Assert.Equal("6543210987654321", Assert.Single(loaded.Ignored));
    }

    [Fact]
    public void Invalid_edit_cannot_replace_the_last_usable_copy()
    {
        var path = Put(Name, Saved);
        var loaded = AppSettings.Load(path);
        var edit = loaded with { Quasar = loaded.Quasar with { Auto = null! } };
        Assert.Throws<InvalidOperationException>(() => edit.Save(path));
        Assert.Equal(Saved, File.ReadAllText(path));
    }
}
