using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Gargantua.Core.Platform;

internal static unsafe partial class Kernel32
{
#if WINDOWS
    public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, FileReadAttributes = 0x80, FileReadData = 1;
    public const uint ShareAll = 7, OpenExisting = 3;
    public const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000, NoBuffering = 0x20000000,
        SequentialScan = 0x08000000, RandomAccessHint = 0x10000000;

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, int inputSize,
        void* output, int outputSize, out int returned, nint overlapped);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(SafeFileHandle file, void* buffer, int count, out int read, NativeOverlapped* at);

    public static SafeFileHandle Open(string path, uint access, uint flags = 0)
    {
        var h = CreateFile(path, access, ShareAll, 0, OpenExisting, flags, 0);
        if (h.IsInvalid)
        {
            var e = new Win32Exception();
            h.Dispose();
            throw new IOException($"{path}: {e.Message}", e);
        }
        return h;
    }

    public static int ReadAt(SafeFileHandle file, void* buffer, int count, long offset)
    {
        var at = new NativeOverlapped { OffsetLow = (int)offset, OffsetHigh = (int)(offset >> 32) };
        if (ReadFile(file, buffer, count, out var read, &at)) return read;
        const int endOfFile = 38;
        var code = Marshal.GetLastPInvokeError();
        return code == endOfFile ? 0 : throw new Win32Exception(code);
    }
#else
    // На Linux системные вызовы идут напрямую в libc: stat/readlink — в MftReader и FileTree, объёмы — в Mounts и Disks.
    // Для бенчмарка дисков: open с O_DIRECT обходит кэш, pread читает с нужного смещения.
    public const uint GenericRead = 0, NoBuffering = 0x4000; // O_RDONLY; O_DIRECT (x86_64)

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open64(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint Pread64(int fd, void* buffer, nuint count, long offset);

    public static SafeFileHandle Open(string path, uint access, uint flags = 0)
    {
        var fd = Open64(path, (int)(access | flags));
        if (fd < 0)
        {
            var e = new Win32Exception(Marshal.GetLastPInvokeError());
            throw new IOException($"{path}: {e.Message}", e);
        }
        return new SafeFileHandle(fd, true);
    }

    public static int ReadAt(SafeFileHandle file, void* buffer, int count, long offset)
    {
        var read = Pread64((int)file.DangerousGetHandle(), buffer, (nuint)count, offset);
        return read < 0 ? throw new Win32Exception(Marshal.GetLastPInvokeError()) : (int)read;
    }
#endif
}