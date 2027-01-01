namespace Gargantua.Core.Platform;

public readonly record struct MemoryState(long Total, long Available, long? Standby)
{
    internal int? AvailableMb => Total > 0 && Available >= 0 && Available <= Total && (Available >> 20) <= int.MaxValue
        ? (int)(Available >> 20) : null;
}

public static unsafe partial class Memory
{
#if WINDOWS
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Status { public uint Length, Load; public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MemoryLists { public nuint Zero, Free, Modified, ModifiedNoWrite, Bad; public fixed ulong Standby[8]; public fixed ulong Repurposed[8]; public nuint ModifiedPagefile; }

    [System.Runtime.InteropServices.LibraryImport("kernel32", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref Status status);

    [System.Runtime.InteropServices.LibraryImport("ntdll")]
    private static partial int NtQuerySystemInformation(int kind, void* buffer, int size, out int needed);

    /// Standby: файлы, оставшиеся в ОЗУ про запас. Это и есть полезный кэш, а не «занятая память».
    public static unsafe MemoryState Read()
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
#else
    /// /proc/meminfo: Standby — это кэш ядра и страниц, которые можно отдать сразу.
    public static MemoryState Read()
    {
        long total = 0, available = -1, cached = 0, buffers = 0, reclaimable = 0;
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                var colon = line.IndexOf(':');
                if (colon < 0) continue;
                var name = line[..colon];
                var parts = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 1 || !long.TryParse(parts[0], out var kb)) continue;
                switch (name)
                {
                    case "MemTotal": total = kb * 1024; break;
                    case "MemAvailable": available = kb * 1024; break;
                    case "Cached": cached = kb * 1024; break;
                    case "Buffers": buffers = kb * 1024; break;
                    case "SReclaimable": reclaimable = kb * 1024; break;
                }
            }
        }
        catch (IOException) { return default; }
        return new(total, available, total > 0 && available >= 0 ? cached + buffers + reclaimable : null);
    }
#endif
}