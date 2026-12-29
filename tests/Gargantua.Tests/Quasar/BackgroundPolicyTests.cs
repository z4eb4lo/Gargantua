using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;

namespace Gargantua.Tests.Quasar;

public class BackgroundPolicyTests
{
    const long Mb = 1 << 20;
    const int Explorer = 100, Services = 50, Own = 900;

    readonly List<ProcessInfo> _all =
    [
        new(Services, 8, "services.exe", 5 * Mb, 5 * Mb, 0, 1, 5, 0, null),
        new(Explorer, 90, "explorer.exe", 200 * Mb, 200 * Mb, 0, 10, 50, 1, null),
        new(Own, Explorer, "Gargantua.exe", 80 * Mb, 80 * Mb, 0, 20, 20, 1, null),
        new(901, Own, "msedgewebview2.exe", 300 * Mb, 300 * Mb, 0, 21, 20, 1, null),
    ];

    void Run(int id, int parent, string name, long mb = 300, long started = 0, int session = 1) =>
        _all.Add(new(id, parent, name, mb * Mb, mb * Mb, 0, started == 0 ? id : started, 10, session, null));

    Sentence Of(int id, int[]? sounding = null, int[]? busy = null, int game = 0, int front = 0, Dictionary<string, Fate>? fates = null) =>
        BackgroundPolicy.Judge(_all, new(game, Own, front, (sounding ?? []).ToHashSet(), (busy ?? []).ToHashSet(), fates ?? []))[id];

    [Theory]
    [InlineData("xray.exe")]
    [InlineData("quattro_vpn.exe")]
    [InlineData("tailscaled.exe")]
    [InlineData("AmneziaVPN-service.exe")]
    [InlineData("TgWsProxy_windows.exe")]
    [InlineData("winws.exe")]
    public void Network_helpers_are_untouchable_even_against_the_users_own_rule(string name)
    {
        Run(200, Explorer, name);
        Run(201, 200, "helper.exe");
        var rule = new Dictionary<string, Fate>(StringComparer.OrdinalIgnoreCase) { [Path.GetFileNameWithoutExtension(name)] = Fate.Freeze };

        Assert.Equal(Fate.Leave, Of(200, fates: rule).Fate);
        Assert.Equal(Fate.Leave, Of(201, fates: rule).Fate);
    }

    [Fact]
    public void Silent_browser_is_frozen_as_a_whole_family()
    {
        Run(300, Explorer, "chrome.exe"); Run(301, 300, "chrome.exe", 40); Run(302, 301, "chrome.exe", 10);

        Assert.Equal(Fate.Freeze, Of(300).Fate);
        Assert.Equal(Fate.Freeze, Of(301).Fate);
        Assert.Equal(Fate.Freeze, Of(302).Fate);
    }

    [Fact]
    public void Browser_playing_music_is_left_alone_with_all_its_processes()
    {
        Run(300, Explorer, "chrome.exe"); Run(301, 300, "chrome.exe"); Run(302, 300, "chrome.exe");

        Assert.Equal(Fate.Leave, Of(300, sounding: [302]).Fate);
        Assert.Equal(Fate.Leave, Of(301, sounding: [302]).Fate);
    }

    [Fact]
    public void Browser_that_is_downloading_is_only_confined()
    {
        Run(300, Explorer, "chrome.exe"); Run(301, 300, "chrome.exe");

        Assert.Equal(Fate.Confine, Of(300, busy: [301]).Fate);
    }

    [Theory]
    [InlineData("opencode.exe")]
    [InlineData("claude.exe")]
    [InlineData("codex.exe")]
    [InlineData("python.exe")]
    [InlineData("blender.exe")]
    public void Working_agents_and_long_jobs_are_never_frozen(string name)
    {
        Run(400, Explorer, "Code.exe"); Run(401, 400, name);

        Assert.Equal(Fate.Confine, Of(401).Fate);
        Assert.Equal(Fate.Confine, Of(400).Fate); // редактор, внутри которого идёт работа, тоже остаётся живым
    }

    [Fact]
    public void Game_with_its_launcher_and_children_is_untouched()
    {
        Run(500, Explorer, "unlockfps_nc.exe"); Run(501, 500, "GenshinImpact.exe", 6000); Run(502, 501, "ZFGameBrowser.exe");
        Run(510, Explorer, "HYP.exe");

        foreach (var id in new[] { 500, 501, 502, 510 }) Assert.Equal(Fate.Leave, Of(id, game: 501).Fate);
    }

    [Theory]
    [InlineData("svchost.exe")]
    [InlineData("dwm.exe")]
    [InlineData("audiodg.exe")]
    [InlineData("ctfmon.exe")]
    [InlineData("csrss.exe")]
    [InlineData("vgc.exe")]
    [InlineData("NVDisplay.Container.exe")]
    [InlineData("PowerToys.FancyZones.exe")]
    public void System_sound_input_and_anticheat_are_untouched(string name)
    {
        Run(600, Services, name, session: 0);
        Assert.Equal(Fate.Leave, Of(600).Fate);
    }

    [Fact]
    public void Unknown_service_is_left_but_known_background_hogs_are_confined()
    {
        Run(700, Services, "SomethingImportant.exe", session: 0);
        Run(701, Services, "SearchIndexer.exe", session: 0);
        Run(702, Services, "TiWorker.exe", session: 0);

        Assert.Equal(Fate.Leave, Of(700).Fate);
        Assert.Equal(Fate.Confine, Of(701).Fate);
        Assert.Equal(Fate.Confine, Of(702).Fate);
    }

    [Fact]
    public void Embedded_browser_shares_the_fate_of_its_host_and_ours_is_untouched()
    {
        Run(300, Explorer, "CurseForge.exe", 400); Run(301, 300, "msedgewebview2.exe");

        Assert.Equal(Fate.Freeze, Of(301).Fate);
        Assert.Equal(Fate.Leave, Of(901).Fate);
    }

    [Fact]
    public void Reused_parent_number_does_not_glue_strangers_together()
    {
        // Номер 300 освободился и достался браузеру, запущенному позже «потомка».
        Run(300, Explorer, "chrome.exe", started: 5000);
        Run(301, 300, "editor.exe", started: 200);

        Assert.Equal(Fate.Freeze, Of(300).Fate);
        Assert.Equal(Fate.Confine, Of(301).Fate);
    }

    [Fact]
    public void Decision_of_the_user_wins_for_ordinary_programs()
    {
        Run(300, Explorer, "chrome.exe"); Run(310, Explorer, "paint.exe");
        var rules = new Dictionary<string, Fate>(StringComparer.OrdinalIgnoreCase) { ["chrome"] = Fate.Leave, ["paint"] = Fate.Freeze };

        Assert.Equal(Fate.Leave, Of(300, fates: rules).Fate);
        Assert.Equal(Fate.Freeze, Of(310, fates: rules).Fate);
    }

    [Fact]
    public void Tiny_program_is_not_worth_freezing()
    {
        Run(300, Explorer, "CurseForge.exe", 40);
        Assert.Equal(Fate.Confine, Of(300).Fate);
    }

    [Fact]
    public void Game_that_is_not_recognised_yet_is_already_protected()
    {
        Run(500, Explorer, "GenshinImpact.exe", 300);
        Run(501, Explorer, "UnknownIndie.exe", 900);

        var verdicts = BackgroundPolicy.Judge(_all, new(0, Own, 0, new HashSet<int>(), new HashSet<int>(), new Dictionary<string, Fate>()) { Games = new HashSet<int> { 500 }, Drawing = new HashSet<int> { 501 } });

        Assert.Equal(Fate.Leave, verdicts[500].Fate);
        Assert.Equal(Fate.Leave, verdicts[501].Fate);
    }

    [Fact]
    public void Window_in_front_is_never_frozen()
    {
        Run(300, Explorer, "chrome.exe"); Run(301, 300, "chrome.exe");
        Assert.Equal(Fate.Leave, Of(301, front: 300).Fate);
    }
}
