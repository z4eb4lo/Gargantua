using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Gargantua.Core.Platform;

public enum PriorityClass : uint { Normal = 0x20, Idle = 0x40, High = 0x80, BelowNormal = 0x4000, AboveNormal = 0x8000 }

/// Логический процессор: номер набора, номер потока, номер физического ядра.
public readonly record struct CpuSet(uint Id, int Logical, int Core);

/// Управление чужими процессами. К процессу игры отсюда не обращается никто: это решает BackgroundPolicy.
public static unsafe partial class ProcessControl
{
    const uint SetQuota = 0x100, SetInformation = 0x200, QueryInformation = 0x400, SuspendResume = 0x800, QueryLimited = 0x1000, SetLimited = 0x2000;
    const int IoPriorityKind = 33;

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessDefaultCpuSets(SafeProcessHandle process, uint* ids, uint count);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessDefaultCpuSets(SafeProcessHandle process, uint* ids, uint count, out uint needed);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemCpuSetInformation(byte* info, uint size, out uint needed, nint process, uint flags);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial uint GetPriorityClass(SafeProcessHandle process);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPriorityClass(SafeProcessHandle process, uint priority);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32EmptyWorkingSet(SafeProcessHandle process);

    [LibraryImport("ntdll")]
    private static partial int NtSetInformationProcess(SafeProcessHandle process, int kind, int* value, int size);

    [LibraryImport("ntdll")]
    private static partial int NtQueryInformationProcess(SafeProcessHandle process, int kind, int* value, int size, out int needed);

    [LibraryImport("ntdll")]
    private static partial int NtCreateProcessStateChange(out nint change, uint access, nint attributes, SafeProcessHandle process, ulong reserved);

    [LibraryImport("ntdll")]
    private static partial int NtChangeProcessState(nint change, SafeProcessHandle process, int state, nint extended, nuint size, ulong reserved);

    [LibraryImport("ntdll")]
    private static partial int NtClose(nint handle);

    [LibraryImport("ntdll")]
    private static partial int RtlAdjustPrivilege(uint privilege, [MarshalAs(UnmanagedType.U1)] bool enable, [MarshalAs(UnmanagedType.U1)] bool thread, [MarshalAs(UnmanagedType.U1)] out bool was);

    /// Права администратора у нас есть, но включить их нужно явно: иначе системные службы не поддадутся.
    public static void RaisePrivileges()
    {
        const uint profile = 13, debug = 20;
        RtlAdjustPrivilege(debug, true, false, out _);
        RtlAdjustPrivilege(profile, true, false, out _);
    }

    public static CpuSet[] CpuSets()
    {
        GetSystemCpuSetInformation(null, 0, out var size, 0, 0);
        var buffer = stackalloc byte[(int)size];
        if (!GetSystemCpuSetInformation(buffer, size, out size, 0, 0)) return [];
        var sets = new List<CpuSet>();
        for (var at = buffer; at < buffer + size; at += *(uint*)at) // Size, Type, Id, Group, Logical, Core, …
            sets.Add(new(*(uint*)(at + 8), at[14], at[15]));
        return [.. sets];
    }

    /// Прижатый процесс: что было до нас, чтобы вернуть ровно это.
    public sealed record Manners(int Id, long Start, string Name, uint Priority, int Io, uint[] CpuSets);

    public static Manners? Inspect(ProcessInfo p)
    {
        using var h = OpenProcess(QueryLimited | SetLimited | SetInformation | QueryInformation, false, p.Id);
        if (h.IsInvalid) return null;
        var priority = GetPriorityClass(h);
        int io;
        if (priority == 0 || NtQueryInformationProcess(h, IoPriorityKind, &io, sizeof(int), out _) < 0) return null;
        GetProcessDefaultCpuSets(h, null, 0, out var count);
        var ids = new uint[count];
        fixed (uint* at = ids) if (count > 0 && !GetProcessDefaultCpuSets(h, at, count, out _)) return null;
        return new(p.Id, p.StartTicks, p.Name, priority, io, ids);
    }

    /// Мягко прижимает к указанным ядрам, понижает приоритет процессора и диска.
    public static bool Confine(int id, uint[] cpuSets)
    {
        const int low = 1;
        return Apply(id, (uint)PriorityClass.BelowNormal, low, cpuSets);
    }

    public static bool Restore(Manners was) => Apply(was.Id, was.Priority, was.Io, was.CpuSets);

    static bool Apply(int id, uint priority, int io, uint[] cpuSets)
    {
        using var h = OpenProcess(QueryLimited | SetLimited | SetInformation, false, id);
        if (h.IsInvalid) return false;
        fixed (uint* ids = cpuSets)
            return SetProcessDefaultCpuSets(h, cpuSets.Length == 0 ? null : ids, (uint)cpuSets.Length) & SetPriorityClass(h, priority) &
                   NtSetInformationProcess(h, IoPriorityKind, &io, sizeof(int)) >= 0;
    }

    /// Отдаёт физическую память процесса системе. Данные не теряются, вернутся при первом обращении.
    public static bool Trim(int id)
    {
        using var h = OpenProcess(QueryLimited | SetQuota, false, id);
        return !h.IsInvalid && K32EmptyWorkingSet(h);
    }

    /// Остановленный процесс. Если утилита умрёт, ядро закроет её объекты и само возобновит работу программы.
    public sealed class Ice : IDisposable
    {
        readonly SafeProcessHandle _process;
        readonly nint _change;
        bool _frozen, _closed;

        Ice(SafeProcessHandle process, nint change) => (_process, _change) = (process, change);

        public static Ice? Take(int id)
        {
            const uint allAccess = 0x000F0001;
            var h = OpenProcess(SetInformation | SuspendResume | QueryLimited, false, id);
            if (h.IsInvalid || NtCreateProcessStateChange(out var change, allAccess, 0, h, 0) < 0) { h.Dispose(); return null; }
            return new(h, change);
        }

        public bool Freeze() => _frozen || Set(true);
        public bool Thaw() => !_frozen || Set(false);

        bool Set(bool freeze)
        {
            if (_closed || NtChangeProcessState(_change, _process, freeze ? 0 : 1, 0, 0, 0) < 0) return false;
            _frozen = freeze;
            return true;
        }

        public void Dispose()
        {
            if (_closed) return;
            Thaw();
            _closed = true;
            NtClose(_change);
            _process.Dispose();
        }
    }
}
