using System.Security.AccessControl;
using System.Security.Principal;
using Gargantua.Core.Platform;

namespace Gargantua.Tests.Platform;

public sealed class FolderRightsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N")[..12]);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// Что достанется процессу этого же человека, но без прав администратора: только правила на него самого.
    static FileSystemRights PlainUserRights(string folder)
    {
        var me = WindowsIdentity.GetCurrent().User!;
        return new DirectoryInfo(folder).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Equals(me)).Aggregate((FileSystemRights)0, (sum, r) => sum | r.FileSystemRights);
    }

    [Fact]
    public void Sealed_folder_can_be_read_but_not_written_without_admin_rights()
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "нужны права администратора");

        FolderRights.Seal(_root);

        var rights = PlainUserRights(_root);
        Assert.True(rights.HasFlag(FileSystemRights.ReadAndExecute));
        Assert.False(rights.HasFlag(FileSystemRights.WriteData));
    }

    [Fact]
    public void Interface_gets_a_writable_nook_inside_the_sealed_folder()
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "нужны права администратора");
        FolderRights.Seal(_root);

        var nook = FolderRights.Nook(Path.Combine(_root, "webview"));

        Assert.True(PlainUserRights(nook).HasFlag(FileSystemRights.Modify));
        Assert.False(PlainUserRights(_root).HasFlag(FileSystemRights.WriteData)); // сама папка осталась закрытой
    }

    [Fact]
    public void Sealing_again_does_not_lock_the_nook()
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "нужны права администратора");
        FolderRights.Seal(_root);
        var nook = FolderRights.Nook(Path.Combine(_root, "webview"));

        FolderRights.Seal(_root); // так происходит при каждом запуске

        Assert.True(PlainUserRights(nook).HasFlag(FileSystemRights.Modify));
    }
}
