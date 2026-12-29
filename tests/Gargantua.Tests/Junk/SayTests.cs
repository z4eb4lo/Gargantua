using Gargantua.Core.Junk;

namespace Gargantua.Tests.Junk;

public class SayTests
{
    [Theory]
    [InlineData(@"D:\old\notes", @"D:\new\tool", "notes", "tool")]
    [InlineData(@"D:\old\release_win-x64", @"D:\new\release_win-x64", @"old\release_win-x64", @"new\release_win-x64")]
    [InlineData(@"D:\old\a\qBittorrent", @"D:\new\a\qBittorrent", @"old\…\qBittorrent", @"new\…\qBittorrent")]
    [InlineData(@"D:\tools\x", @"E:\tools\x", @"D:\…\x", @"E:\…\x")]
    public void Twins_get_names_that_tell_them_apart(string a, string b, string nameA, string nameB) =>
        Assert.Equal((nameA, nameB), Say.Pair(a, b));
}
