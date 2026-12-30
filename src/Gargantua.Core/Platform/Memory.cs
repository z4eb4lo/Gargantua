using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

public readonly record struct MemoryState(long Total, long Available, long? Standby)
{
    internal int? AvailableMb => Total > 0 && Available >= 0 && Available <= Total && (Available >> 20) <= int.MaxValue
        ? (int)(Available >> 20) : null;
}

public static unsafe partial class Memory
{
    [StructLayout(LayoutKind.Sequential)]
    struct Status { public uint Length, Load; public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended; }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryLists { public nuint Zero, Free, Modified, ModifiedNoWrite, Bad; public fixed ulong Standby[8]; public fixed ulong Repurposed[8]; public nuint ModifiedPagefile; }

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref Status status);

    [LibraryImport("ntdll")]
    private static partial int NtQuerySystemInformation(int kind, void* buffer, int size, out int needed);

    /// Standby: файлы, оставшиеся в ОЗУ про запас. Это и есть полезный кэш, а не «занятая память».
    public static MemoryState Read()
    {
        var s = new Status { Length = (uint)sizeof(Status) };
        if (!GlobalMemoryStatusEx(ref s)) return default;
        const int memoryLists = 80;
        MemoryLists lists;
        long? standby = null;
        if (NtQuerySystemInformation(memoryLists, &lists, sizeof(MemoryLists), out _) >= 0)
        {
            standby = 0;
            for (var i = 0; i < 8; i++) standby += (long)lists.Standby[i] * 4096;
        }
        return new((long)s.Total, (long)s.Available, standby);
    }
}
