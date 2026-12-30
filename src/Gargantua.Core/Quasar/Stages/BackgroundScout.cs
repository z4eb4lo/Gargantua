using System.Diagnostics;
using System.Runtime.InteropServices;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Quasar.Stages;

/// Два снимка по запросу вкладки «Фон». Не открывает процессы и не меняет их настройки.
public static partial class BackgroundScout
{
    public sealed record Row(string Name, int Count, long Bytes, double Cpu);

    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out int process);

    public static int FrontPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        return id;
    }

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
        return [.. after.Where(p => p.Session != 0 && p.Id != own && p.Id != game)
            .GroupBy(p => p.ShortName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Row(g.Key, g.Count(), g.Sum(p => p.PrivateBytes), Math.Round(Math.Min(100, 100 * g.Sum(Spent) / available), 1)))
            .Where(p => p.Bytes >= 20L << 20 || p.Cpu > 0)
            .OrderByDescending(p => p.Cpu).ThenByDescending(p => p.Bytes)];
    }
}
