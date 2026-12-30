using System.Security.Principal;
using Gargantua.Core.Devour;
using Gargantua.Core.Volume;

namespace Gargantua.Tests.Volume;

/// Проверка на настоящих дисках этого ПК. Только чтение; без прав администратора пропускается.
[Trait("где", "эта машина")]
public class MftReaderTests
{
    [Fact]
    public void Everything_found_adds_up_to_the_used_space()
    {
        Assert.SkipUnless(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator), "нужны права администратора");
        var drive = new DriveInfo("E");
        Assert.SkipUnless(drive is { IsReady: true, DriveFormat: "NTFS" }, "нет диска E:");

        var ix = MftReader.Read('E', stop: TestContext.Current.CancellationToken);

        var used = ix.TotalBytes - ix.FreeBytes;
        Assert.InRange(ix.Alloc(ix.Root), used * 0.99, used * 1.01);
        Assert.True(ix.Files(ix.Root) > 1000);
    }

    [Fact]
    public void Count_of_files_grows_while_reading_and_never_overshoots()
    {
        Assert.SkipUnless(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator), "нужны права администратора");
        Assert.SkipUnless(new DriveInfo("E") is { IsReady: true, DriveFormat: "NTFS" }, "нет диска E:");
        var steps = new List<(double Share, long Files)>();

        var ix = MftReader.Read('E', (share, files) => { lock (steps) steps.Add((share, files)); }, TestContext.Current.CancellationToken);

        Assert.Equal(steps.Select(s => s.Files).Order(), steps.Select(s => s.Files));
        Assert.True(steps[^1].Files > 0);
        Assert.True(steps[^1].Files <= ix.Files(ix.Root) * 1.01, $"{steps[^1].Files} против {ix.Files(ix.Root)}");
    }

    [Fact]
    public void Known_file_has_the_same_size_and_time_as_the_file_system_reports()
    {
        Assert.SkipUnless(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator), "нужны права администратора");
        var real = new FileInfo(@"C:\Windows\explorer.exe");

        var ix = MftReader.Read('C', stop: TestContext.Current.CancellationToken);
        var id = ix.Find(real.FullName);

        Assert.Equal(real.Length, ix.Size(id));
        Assert.Equal(real.LastWriteTimeUtc, ix.Modified(id), TimeSpan.FromSeconds(1));
        using var file = FileTree.Open(real.FullName);
        Assert.Equal(FileTree.Read(file, out _), FileStamp.From(ix, id));
    }
}
