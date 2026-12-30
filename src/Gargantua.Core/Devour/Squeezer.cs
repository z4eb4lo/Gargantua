using System.ComponentModel;
using System.Runtime.InteropServices;
using Gargantua.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace Gargantua.Core.Devour;

public enum SqueezeOutcome { Squeezed, NotWorth, Skipped }

/// Прозрачное сжатие файлов средствами Windows (WOF, алгоритм LZX): тот же механизм, что у «compact /exe:lzx».
/// Программы читают такой файл как обычный, при записи система сама вернёт ему прежний вид.
public static unsafe partial class Squeezer
{
    const uint ProviderFile = 2, DeleteExternalBacking = 0x90314;
    const int NotBeneficial = unchecked((int)0x80070158), NotBacked = 342;

    [StructLayout(LayoutKind.Sequential)]
    struct CompressionInfo { public uint Algorithm, Flags; }

    [LibraryImport("wofutil")]
    private static partial int WofSetFileDataLocation(SafeFileHandle file, uint provider, void* info, uint length);

    [LibraryImport("kernel32", EntryPoint = "GetCompressedFileSizeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetCompressedFileSize(string path, out uint high);

    /// Сколько файл занимает на диске на самом деле.
    public static long SizeOnDisk(string path)
    {
        Marshal.SetLastSystemError(0);
        var low = GetCompressedFileSize(path, out var high);
        if (low == uint.MaxValue && Marshal.GetLastPInvokeError() is var code and not 0) throw new Win32Exception(code);
        return ((long)high << 32) | low;
    }

    public static SqueezeOutcome Squeeze(string path)
    {
        try
        {
            // FileShare.Read: если кто-то пишет в файл, открыть не получится, и это правильно.
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Squeeze(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SqueezeOutcome.Skipped; }
    }

    internal static SqueezeOutcome Squeeze(SafeFileHandle file)
    {
        var info = new CompressionInfo { Algorithm = 1 }; // LZX
        var hr = WofSetFileDataLocation(file, ProviderFile, &info, (uint)sizeof(CompressionInfo));
        if (hr == NotBeneficial) return SqueezeOutcome.NotWorth;
        return hr >= 0 ? SqueezeOutcome.Squeezed : SqueezeOutcome.Skipped;
    }

    public static bool Release(string path)
    {
        try
        {
            // Именно на чтение: открытие на запись распаковывает файл само, и команда ниже вернула бы ошибку.
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Kernel32.DeviceIoControl(file, DeleteExternalBacking, null, 0, null, 0, out _, 0) || Marshal.GetLastPInvokeError() == NotBacked;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// Доля от исходного размера после сжатия. Не формула: куски настоящих файлов сжимаются тем же алгоритмом в служебной папке.
    public static double? Predict(IReadOnlyList<string> samples, string scratch)
    {
        const int piece = 1 << 20;
        Directory.CreateDirectory(scratch);
        long raw = 0, packed = 0;
        Parallel.For(0, samples.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var probe = Path.Combine(scratch, $"probe-{Environment.CurrentManagedThreadId}-{i}.bin");
            try
            {
                var buffer = GC.AllocateUninitializedArray<byte>(piece);
                int read;
                using (var source = File.OpenHandle(samples[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var length = RandomAccess.GetLength(source);
                    // Место куска своё у каждого образца: из большого файла берутся разные участки.
                    var at = length <= piece ? 0 : (long)((length - piece) * ((i * 0.618034) % 1.0)) & ~4095L;
                    read = RandomAccess.Read(source, buffer, at);
                }
                if (read < 32 << 10) return;
                File.WriteAllBytes(probe, buffer.AsSpan(0, read));
                var size = Squeeze(probe) == SqueezeOutcome.Squeezed ? SizeOnDisk(probe) : read;
                Interlocked.Add(ref raw, read);
                Interlocked.Add(ref packed, Math.Min(size, read));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { }
            finally { try { File.Delete(probe); } catch (IOException) { } }
        });
        return raw == 0 ? null : (double)packed / raw;
    }
}
