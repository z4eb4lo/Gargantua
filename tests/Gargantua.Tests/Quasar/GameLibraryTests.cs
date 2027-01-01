using System.Text.Json;
using Gargantua.Core.Quasar;
using Gargantua.Tests.Devour;

namespace Gargantua.Tests.Quasar;

public class GameLibraryTests : OnDisk
{
    string Steam(string root, string id, string dir)
    {
        Put($@"{root}\steamapps\common\Игра\game.exe");
        return Put($@"{root}\steamapps\appmanifest_570.acf", $"\"appid\" \"{id}\"\n\"installdir\" \"{dir}\"\n\"name\" \"Игра\"");
    }

    [Fact]
    public void Two_installs_are_recognised_but_have_only_one_profile_switch()
    {
        Steam("first", "570", "Игра");
        Steam("second", "570", "Игра");
        Put(@"first\steamapps\libraryfolders.vdf", "\"path\" \"" + At("second").Replace(@"\", @"\\") + "\"");
        var games = GameLibrary.SteamGames(At("first")).ToArray();
        Assert.Equal(2, games.Length);
        foreach (var root in new[] { "first", "second" })
            Assert.Contains(games, g => g.Folder == At($@"{root}\steamapps\common\Игра"));
        var rows = JsonSerializer.SerializeToElement(Bridge.Games(games, [
            new() { Id = "one", GameId = "steam-570", GameName = "Игра", ActiveSeconds = 120 },
            new() { Id = "two", GameId = "steam-570", GameName = "Игра", ActiveSeconds = 240 },
        ]), Bridge.Json);
        var game = Assert.Single(rows.EnumerateArray());
        Assert.Equal("steam-570", game.GetProperty("id").GetString());
        Assert.Equal(360, game.GetProperty("seconds").GetInt64());
    }

    [Theory]
    [InlineData("570", "")]
    [InlineData("570", "..")]
    [InlineData("570", ".")]
    [InlineData("570", "Игра\\..")]
    [InlineData("123", "Игра")]
    [InlineData("../bad", "Игра")]
    [InlineData("", "Игра")]
    public void Broken_steam_manifest_cannot_match_an_unrelated_program(string id, string dir)
    {
        Put(@"one\steamapps\libraryfolders.vdf");
        Steam("one", id, dir);
        Assert.Empty(GameLibrary.SteamGames(At("one")));
    }

    [Fact]
    public void Rooted_install_dir_cannot_turn_an_unrelated_directory_into_a_game()
    {
        Put(@"one\steamapps\libraryfolders.vdf");
        Put(@"personal\other.exe");
        Steam("one", "570", At("personal"));
        Assert.Empty(GameLibrary.SteamGames(At("one")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\"path\" \"\"")]
    [InlineData("\"path\" \"bad\0path\"")]
    public void A_missing_or_invalid_library_index_does_not_hide_the_main_library(string? index)
    {
        if (index is not null) Put(@"one\steamapps\libraryfolders.vdf", index);
        Steam("one", "570", "Игра");
        Assert.Equal("steam-570", Assert.Single(GameLibrary.SteamGames(At("one"))).Id);
    }

    [Fact]
    public void Ambiguous_steam_directory_does_not_enable_an_automatic_profile()
    {
        Put(@"one\steamapps\libraryfolders.vdf");
        var path = Steam("one", "570", "Игра");
        File.AppendAllText(path, "\n\"InstallDir\" \"Другой каталог\"");
        Assert.Empty(GameLibrary.SteamGames(At("one")));
    }

    [Fact]
    public void A_locked_manifest_does_not_discard_nearby_games()
    {
        Put(@"one\steamapps\libraryfolders.vdf");
        var path = Put(@"one\steamapps\appmanifest_110.acf");
        using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Steam("one", "570", "Игра");
        Assert.Equal("steam-570", Assert.Single(GameLibrary.SteamGames(At("one"))).Id);
    }

    [Fact]
    public void Epic_matches_only_the_manifest_executable()
    {
        Put(@"Epic\game.item", Epic("one"));
        var game = Assert.Single(GameLibrary.EpicGames(At("Epic")));
        Assert.Equal("Game.exe", Assert.Single(game.Processes));
        Running? Match(string path) => GameWatcher.Match([new(1, 1, "Game.exe", 0, 0, 0, 1, 40, 1, At(path))], [game], p => p.Path, 1);
        Assert.NotNull(Match(@"Epic\Игра\bin\Game.exe"));
        Assert.Null(Match(@"Epic\Игра\Game.exe"));
        Assert.Null(Match(@"Epic\Игра\other\Game.exe"));
    }

    string Epic(string name, string exe = "bin/Game.exe")
    {
        Put(@"Epic\Игра\bin\Game.exe");
        return JsonSerializer.Serialize(new { InstallLocation = At(@"Epic\Игра"), AppName = name, DisplayName = "Игра", LaunchExecutable = exe });
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"InstallLocation":1}""")]
    public void A_damaged_epic_manifest_does_not_abort_game_detection(string bad)
    {
        Put(@"manifests\001.item", bad);
        Put(@"manifests\002.item", Epic("Test"));
        var game = Assert.Single(GameLibrary.EpicGames(At("manifests")));
        Assert.Equal("epic-Test", game.Id);
        Assert.Equal("Game.exe", Assert.Single(game.Processes));
    }

    [Fact]
    public void An_ambiguous_epic_identifier_is_ignored()
    {
        Put(@"manifests\001.item", "{\"AppName\":\"first\"," + Epic("second")[1..]);
        Assert.Empty(GameLibrary.EpicGames(At("manifests")));
    }

    [Fact]
    public void Linux_style_steam_libraries_are_found_with_forward_slashes()
    {
        var sep = Path.DirectorySeparatorChar;
        string Vdf(string path) => sep == '\\' ? path.Replace(@"\", @"\\") : path;
        var first = At($"steam{sep}first");
        var second = At($"steam{sep}second");
        foreach (var root in new[] { first, second })
        {
            Directory.CreateDirectory(Path.Combine(root, "steamapps", "common", "Игра"));
            File.WriteAllText(Path.Combine(root, "steamapps", "common", "Игра", "game.exe"), "");
            File.WriteAllText(Path.Combine(root, "steamapps", "appmanifest_570.acf"), "\"appid\" \"570\"\n\"installdir\" \"Игра\"\n\"name\" \"Игра\"");
        }
        File.WriteAllText(Path.Combine(first, "steamapps", "libraryfolders.vdf"), "\"path\" \"" + Vdf(second) + "\"");
        var games = GameLibrary.SteamGames(first).ToArray();
        Assert.Equal(2, games.Length);
        foreach (var root in new[] { first, second })
            Assert.Contains(games, g => g.Folder == Path.Combine(root, "steamapps", "common", "Игра"));
    }

    [Theory]
    [InlineData("", "bin/Game.exe")]
    [InlineData("..\\bad", "bin/Game.exe")]
    [InlineData("game:tag", "bin/Game.exe")]
    [InlineData("test", "")]
    [InlineData("test", "../Game.exe")]
    [InlineData("test", "missing.exe")]
    public void An_incomplete_epic_install_cannot_enable_recording(string id, string executable)
    {
        Put(@"manifests\001.item", Epic(id, executable));
        Assert.Empty(GameLibrary.EpicGames(At("manifests")));
    }
}
