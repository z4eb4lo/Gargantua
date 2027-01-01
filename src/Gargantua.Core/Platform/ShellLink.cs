using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Gargantua.Core.Platform;

/// Чтение и создание ярлыков .lnk; на Linux — .desktop-файлов.
public static partial class ShellLink
{
    public static string? Target(string lnk)
    {
#if WINDOWS
        object? link = null;
        try
        {
            link = new Link();
            ((IPersistFile)link).Load(lnk, 0);
            var path = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(path, path.Capacity, 0, 0);
            return path.Length == 0 ? null : Environment.ExpandEnvironmentVariables(path.ToString());
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        finally { if (link is not null) Marshal.FinalReleaseComObject(link); }
#else
        // На Linux ярлык — .desktop: цель в строке Exec=, до первого аргумента-заполнителя.
        try
        {
            foreach (var line in File.ReadLines(lnk))
                if (line.StartsWith("Exec=", StringComparison.Ordinal))
                {
                    var exec = line["Exec=".Length..].Trim();
                    var quoted = System.Text.RegularExpressions.Regex.Match(exec, "\"([^\"]+)\"");
                    var target = quoted.Success ? quoted.Groups[1].Value : exec.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    return target.Length == 0 ? null : Environment.ExpandEnvironmentVariables(target);
                }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
#endif
    }

    public static void Create(string lnk, string target, string? args = null, string? description = null, string? icon = null)
    {
#if WINDOWS
        var link = new Link();
        try
        {
            var shell = (IShellLinkW)link;
            shell.SetPath(target);
            shell.SetWorkingDirectory(Path.GetDirectoryName(target)!);
            if (args is not null) shell.SetArguments(args);
            if (description is not null) shell.SetDescription(description);
            if (icon is not null) shell.SetIconLocation(icon, 0);
            ((IPersistFile)link).Save(lnk, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
#else
        var lines = new List<string> { "[Desktop Entry]", "Type=Application", $"Exec={target}{(args is null ? "" : " " + args)}" };
        if (description is not null) lines.Add($"Name={description}");
        if (icon is not null) lines.Add($"Icon={icon}");
        File.WriteAllLines(lnk, lines);
#endif
    }

#if WINDOWS
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class Link;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, nint data, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
#endif
}