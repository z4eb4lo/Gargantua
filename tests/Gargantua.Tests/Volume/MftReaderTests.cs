using System.Security.Principal;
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
    public void Known_file_has_the_same_size_and_time_as_the_file_system_reports()
    {
        Assert.SkipUnless(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator), "нужны права администратора");
        var real = new FileInfo(@"C:\Windows\explorer.exe");

        var ix = MftReader.Read('C', stop: TestContext.Current.CancellationToken);
        var id = ix.Find(real.FullName);

        Assert.Equal(real.Length, ix.Size(id));
        Assert.Equal(real.LastWriteTimeUtc, ix.Modified(id), TimeSpan.FromSeconds(1));
    }
}
