using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;

namespace Gargantua.Tests.Quasar;

public class GameWatcherTests
{
    static readonly Game Genshin = new("genshin", "Genshin Impact", @"E:\Genshin Impact game", ["GenshinImpact.exe"], "HoYoPlay");
    static readonly Game Dota = new("steam-570", "Dota 2", @"E:\steam\steamapps\common\dota 2 beta", [], "Steam");

    static ProcessInfo P(int id, string path, long mb = 2000) => new(id, 1, Path.GetFileName(path), mb << 20, mb << 20, 0, id, 40, 1, path);

    static Running? Find(params ProcessInfo[] all) => GameWatcher.Match(all, [Genshin, Dota], p => p.Path, 1);

    [Theory]
    [InlineData("HoYoPlay")]
    [InlineData("проверка")]
    public void Known_launch_path_excludes_backups_for_both_installs(string source)
    {
        var first = Genshin with { Source = source };
        var second = first with { Folder = @"D:\Games" };
        var copies = new[] { first, second };
        foreach (var game in copies)
        {
            var backup = P(10, game.Folder + @"\backup\GenshinImpact.exe");
            var actual = P(11, game.Folder + @"\GENSHINIMPACT.EXE");
            Assert.Null(GameWatcher.Match([backup], copies, p => p.Path, 1));
            Assert.Equal(game, GameWatcher.Match([backup, actual], copies, p => p.Path, 1)?.Game);
        }
        Assert.NotNull(GameWatcher.Match([P(5, @"D:\Riot\Game\lol.exe")],
            [new("lol", "League", @"D:\Riot", ["lol.exe"], "Riot")], p => p.Path, 1));
    }

    [Fact]
    public void Game_with_a_known_process_is_recognised_at_once_even_while_it_is_small() =>
        Assert.Equal(10, Find(P(5, @"C:\Windows\explorer.exe"), P(10, @"E:\Genshin Impact game\GenshinImpact.exe", 20))?.Pid);

    [Fact]
    public void Unknown_path_and_system_session_do_not_trigger_automatic_hardware_changes()
    {
        var p = P(10, @"E:\Genshin Impact game\GenshinImpact.exe");
        Assert.Null(Find(p with { Path = null }));
        Assert.Null(Find(p with { Session = 0 }));
    }

    [Theory]
    [InlineData(@"E:\Genshin Impact game\GenshinImpact.exe")]
    [InlineData(@"E:\steam\steamapps\common\dota 2 beta\dota2.exe")]
    public void Games_from_another_desktop_session_are_ignored(string path)
    {
        var other = P(9, path, 8000) with { Session = 2 };
        Assert.Null(Find(other));
        Assert.Equal(10, Find(other, P(10, path))?.Pid);
        Assert.Equal(9, GameWatcher.Match([other], [Genshin, Dota], p => p.Path, 2)?.Pid);
        Assert.Null(GameWatcher.Match([other], [Genshin, Dota], p => p.Path, 0));
    }

    [Fact]
    public void Namesake_from_another_folder_is_not_the_game() =>
        Assert.Null(Find(P(10, @"C:\Temp\GenshinImpact.exe")));

    [Fact]
    public void Steam_game_is_recognised_by_its_folder() =>
        Assert.Equal("steam-570", Find(P(20, @"E:\steam\steamapps\common\dota 2 beta\game\bin\win64\dota2.exe"))?.Game.Id);

    [Theory]
    [InlineData("UnityCrashHandler64.exe")]
    [InlineData("CrashReportClient.exe")]
    [InlineData("start_protected_game.exe")]
    [InlineData("EasyAntiCheat_EOS.exe")]
    [InlineData("GameLauncher.exe")]
    [InlineData("vc_redist.x64.exe")]
    public void Helpers_in_the_game_folder_are_not_the_game(string helper) =>
        Assert.Null(Find(P(20, @"E:\steam\steamapps\common\dota 2 beta\" + helper)));

    [Fact]
    public void Small_unknown_process_waits_until_it_grows() =>
        Assert.Null(Find(P(20, @"E:\steam\steamapps\common\dota 2 beta\stub.exe", 30)));

    [Fact]
    public void Of_several_processes_the_heaviest_is_the_game() =>
        Assert.Equal(21, Find(P(20, @"E:\steam\steamapps\common\dota 2 beta\ui.exe", 300), P(21, @"E:\steam\steamapps\common\dota 2 beta\dota2.exe", 4000))?.Pid);

    [Fact]
    public void Folder_with_a_similar_name_is_a_different_folder() =>
        Assert.Null(Find(P(20, @"E:\steam\steamapps\common\dota 2 beta tools\editor.exe")));
}
