using System.Security.AccessControl;
using System.Security.Principal;

namespace Gargantua.Core.Platform;

/// Кто может писать в папки программы.
public static class FolderRights
{
    const InheritanceFlags Down = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    /// Программа работает с правами администратора и верит своим журналам, поэтому писать сюда может только администратор.
    public static void Seal(string folder) => Apply(folder, FileSystemRights.ReadAndExecute);

    /// Закуток для интерфейса: WebView2 сам отказывается от прав администратора, и в закрытой папке он бы завис при запуске.
    public static string Nook(string folder)
    {
        Apply(folder, FileSystemRights.Modify);
        return folder;
    }

    static void Apply(string folder, FileSystemRights mine)
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var rights = new DirectorySecurity();
        rights.SetOwner(admins);
        rights.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            rights.AddAccessRule(new(sid, FileSystemRights.FullControl, Down, PropagationFlags.None, AccessControlType.Allow));
        rights.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, mine, Down, PropagationFlags.None, AccessControlType.Allow));
        Directory.CreateDirectory(folder);
        new DirectoryInfo(folder).SetAccessControl(rights);
    }
}
