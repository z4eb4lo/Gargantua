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
#if WINDOWS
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
        FileTree.VerifyStreams(file, directory: false);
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
    public static double? Predict(IReadOnlyList<string> samples, string scratch) => Predict(samples, scratch, default);

    internal static double? Predict(IReadOnlyList<string> samples, string scratch, CancellationToken stop)
    {
        const int piece = 1 << 20;
        // Каждый образец представляет равную долю объёма, даже если прочитан короткий кусок.
        var ratios = new double?[samples.Count];
        Parallel.For(0, samples.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop }, i =>
        {
            try
            {
                stop.ThrowIfCancellationRequested();
                var path = samples[i];
                stop.ThrowIfCancellationRequested();
                var buffer = GC.AllocateUninitializedArray<byte>(piece);
                int read;
                using (FileTree.PinParents(path))
                using (var source = FileTree.Open(path, readOnly: true))
                {
                    var stamp = FileTree.Read(source, out var links);
                    if (stamp.Link || links != 1 || stamp.Size < 0) return;
                    FileTree.VerifyStreams(source, directory: false);
                    var length = stamp.Size;
                    // Место куска своё у каждого образца: из большого файла берутся разные участки.
                    var at = length <= piece ? 0 : (long)((length - piece) * ((i * 0.618034) % 1.0)) & ~4095L;
                    stop.ThrowIfCancellationRequested();
                    read = RandomAccess.Read(source, buffer, at);
                }
                if (read < 32 << 10) return;
                var probe = Path.Combine(scratch, $"probe-{Guid.NewGuid():N}.bin");
                using var parents = FileTree.PinParents(probe, create: true);
                stop.ThrowIfCancellationRequested();
                using var file = File.OpenHandle(probe, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, FileOptions.DeleteOnClose);
                RandomAccess.Write(file, buffer.AsSpan(0, read), 0);
                stop.ThrowIfCancellationRequested();
                var size = Squeeze(file) == SqueezeOutcome.Squeezed ? SizeOnDisk(probe) : read;
                ratios[i] = (double)Math.Min(size, read) / read;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { }
        });
        stop.ThrowIfCancellationRequested();
        // Недоступная доля остаётся целиком. Без единого измерения прогноза нет.
        return ratios.Any(r => r.HasValue) ? ratios.Average(r => r ?? 1.0) : null;
    }
#else
    /// Прозрачного сжатия уровня файловой системы (WOF/compact) на Linux нет: место возвращается как есть.
    public static long SizeOnDisk(string path) => new FileInfo(path).Length;

    public static SqueezeOutcome Squeeze(string path)
    {
        Log.Write($"Сжатие {path}: на Linux нет прозрачного сжатия файлов, файл оставлен без изменений");
        return SqueezeOutcome.NotWorth;
    }

    internal static SqueezeOutcome Squeeze(SafeFileHandle file) => SqueezeOutcome.NotWorth;

    public static bool Release(string path) => false;

    /// Экономии 0: доля после сжатия равна прежнему размеру.
    public static double? Predict(IReadOnlyList<string> samples, string scratch) => 1.0;

    internal static double? Predict(IReadOnlyList<string> samples, string scratch, CancellationToken stop) => 1.0;
#endif
}
