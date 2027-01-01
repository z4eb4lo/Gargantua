using System.Security.AccessControl;
using System.Security.Principal;

namespace Gargantua.Core.Platform;

/// Кто может писать в папки программы.
public static partial class FolderRights
{
#if WINDOWS
    const InheritanceFlags Down = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
#endif

    /// Программа работает с правами администратора и верит своим журналам, поэтому писать сюда может только администратор.
    public static void Seal(string folder) => Apply(folder, FileSystemRights.ReadAndExecute);

    /// Закуток для интерфейса: WebView2 сам отказывается от прав администратора, и в закрытой папке он бы завис при запуске.
    public static string Nook(string folder)
    {
        Apply(folder, FileSystemRights.Modify);
        return folder;
    }

#if WINDOWS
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
#else
    // На Linux «администратор» — тот, кто владелец или root: папка принадлежит нам, другим пишущих прав нет.
    [System.Runtime.InteropServices.LibraryImport("libc", SetLastError = true, StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf8)]
    private static partial int Chmod(string path, uint mode);

    static void Apply(string folder, FileSystemRights mine)
    {
        Directory.CreateDirectory(folder);
        // Сеанс принадлежит только администратору: 0555 — читать могут все, пишет только root (он обходит режим).
        // Закуток (Modify) пишет и группа: 0775.
        var mode = mine == FileSystemRights.Modify ? 0b1_111_111_101u : 0b1_010_101_101u;
        try { Chmod(folder, mode); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
    }
#endif
}