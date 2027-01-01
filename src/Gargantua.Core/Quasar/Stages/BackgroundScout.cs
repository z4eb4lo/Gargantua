using System.Diagnostics;
using System.Runtime.InteropServices;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Quasar.Stages;

/// Два снимка по запросу вкладки «Фон». Не открывает процессы и не меняет их настройки.
public static partial class BackgroundScout
{
    public sealed record Row(string Name, int Count, long Bytes, double Cpu);

#if WINDOWS
    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out int process);

    public static int FrontPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        return id;
    }
#else
    // На Linux активное окно спрашиваем у xdotool: без него фронт неизвестен, и Focus всегда «не в игре».
    public static int FrontPid()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("xdotool")
            {
                ArgumentList = { "getactivewindow", "getwindowpid" },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (process is null || !int.TryParse(process.StandardOutput.ReadToEnd().Trim(), out var id) || !process.WaitForExit(1000)) return 0;
            return id;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return 0; }
    }
#endif

    public static IReadOnlyList<Row> Look(int game)
    {
        var start = Stopwatch.GetTimestamp();
        var before = ProcessList.Snapshot();
        Thread.Sleep(650);
        return Report(before, ProcessList.Snapshot(), Stopwatch.GetElapsedTime(start), CpuMeter.LogicalProcessors, Environment.ProcessId, game);
    }

    internal static IReadOnlyList<Row> Report(IReadOnlyList<ProcessInfo> before, IReadOnlyList<ProcessInfo> after, TimeSpan elapsed, int threads, int own, int game)
    {
        var ticks = before.ToDictionary(p => (p.Id, p.StartTicks), p => p.CpuTicks);
        var available = (double)elapsed.Ticks * threads;
        long Spent(ProcessInfo p) => Math.Max(0, p.CpuTicks - ticks.GetValueOrDefault((p.Id, p.StartTicks), p.CpuTicks));
        // На Linux у всех процессов сеанс 0: резать по сеансу там нечего.
        return [.. after.Where(p => SessionVisible(p) && p.Id != own && p.Id != game)
            .GroupBy(p => p.ShortName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Row(g.Key, g.Count(), g.Sum(p => p.PrivateBytes), Math.Round(Math.Min(100, 100 * g.Sum(Spent) / available), 1)))
            .Where(p => p.Bytes >= 20L << 20 || p.Cpu > 0)
            .OrderByDescending(p => p.Cpu).ThenByDescending(p => p.Bytes)];

#if WINDOWS
        static bool SessionVisible(ProcessInfo p) => p.Session != 0;
#else
        static bool SessionVisible(ProcessInfo _) => true;
#endif
    }
}
