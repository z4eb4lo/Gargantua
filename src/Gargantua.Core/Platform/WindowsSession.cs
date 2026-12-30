using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

internal static partial class WindowsSession
{
    [LibraryImport("kernel32")]
    private static partial int ProcessIdToSessionId(int pid, out int session);

    [LibraryImport("kernel32")]
    private static partial uint WTSGetActiveConsoleSessionId();

    [LibraryImport("user32")]
    private static partial int GetSystemMetrics(int index);

    // У процесса сеанс один, а физическая консоль может перейти к другому пользователю.
    public static int Id { get; } = ProcessIdToSessionId(Environment.ProcessId, out var id) != 0 ? id : 0;
    public static bool Local => IsLocal(Id, WTSGetActiveConsoleSessionId(), GetSystemMetrics(0x1000) != 0);
    internal static bool IsLocal(int session, uint console, bool remote) => !remote && session > 0 && session == console;
}
