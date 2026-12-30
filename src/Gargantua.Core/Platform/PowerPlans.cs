using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Gargantua.Core.Platform;

/// Схемы электропитания Windows.
public static unsafe partial class PowerPlans
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e"), HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    [LibraryImport("powrprof")] private static partial uint PowerGetActiveScheme(nint root, out Guid* scheme);
    [LibraryImport("powrprof")] private static partial uint PowerSetActiveScheme(nint root, Guid* scheme);
    [LibraryImport("powrprof")] private static partial uint PowerDuplicateScheme(nint root, Guid* source, Guid** target);
    [LibraryImport("powrprof")] private static partial uint PowerDeleteScheme(nint root, Guid* scheme);
    [LibraryImport("powrprof")] private static partial uint PowerWriteFriendlyName(nint root, Guid* scheme, Guid* group, Guid* setting, byte* name, uint size);
    [LibraryImport("powrprof")] private static partial uint PowerReadFriendlyName(nint root, Guid* scheme, Guid* group, Guid* setting, byte* name, ref uint size);
    [LibraryImport("powrprof")] private static partial uint PowerWriteACValueIndex(nint root, Guid* scheme, Guid* group, Guid* setting, uint value);
    [LibraryImport("powrprof")] private static partial uint PowerReadACValueIndex(nint root, Guid* scheme, Guid* group, Guid* setting, out uint value);
    [LibraryImport("kernel32")] private static partial nint LocalFree(nint memory);

    public static Guid Active()
    {
        Check(PowerGetActiveScheme(0, out var at));
        var id = *at;
        LocalFree((nint)at);
        return id;
    }

    public static void Activate(Guid scheme) => Check(PowerSetActiveScheme(0, &scheme));

    public static void Duplicate(Guid source, Guid target, string name)
    {
        var at = &target;
        Check(PowerDuplicateScheme(0, &source, &at));
        var text = Encoding.Unicode.GetBytes(name + '\0');
        fixed (byte* p = text) Check(PowerWriteFriendlyName(0, &target, null, null, p, (uint)text.Length));
    }

    public static bool Delete(Guid scheme) => PowerDeleteScheme(0, &scheme) == 0;

    public static string Name(Guid scheme)
    {
        var buffer = stackalloc byte[512];
        uint size = 512;
        return PowerReadFriendlyName(0, &scheme, null, null, buffer, ref size) == 0 ? Encoding.Unicode.GetString(buffer, (int)size).TrimEnd('\0') : scheme.ToString();
    }

    public static bool Exists(Guid scheme)
    {
        uint size = 0;
        const uint missing = 2, moreData = 234;
        var result = PowerReadFriendlyName(0, &scheme, null, null, null, ref size);
        if (result == missing) return false;
        if (result != moreData) Check(result);
        if (size == 0) throw new InvalidDataException("Windows не сообщила имя плана питания");
        return true;
    }

    public static void Write(Guid scheme, Guid group, Guid setting, uint value) => Check(PowerWriteACValueIndex(0, &scheme, &group, &setting, value));

    public static uint? Read(Guid scheme, Guid group, Guid setting) => PowerReadACValueIndex(0, &scheme, &group, &setting, out var v) == 0 ? v : null;

    static void Check(uint code) { if (code != 0) throw new Win32Exception((int)code); }
}
