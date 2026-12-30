using System.Diagnostics;
using System.Runtime.InteropServices;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar.Stages;
using Gargantua.Core.Recorder;

/// Окно Direct3D с заранее известным ритмом кадров: эталон для счётчика.
static partial class Metronome
{
    [LibraryImport("user32", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowEx(uint exStyle, string type, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint parameter);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [StructLayout(LayoutKind.Sequential)] struct Message { public nint Window; public uint Id; public nuint W; public nint L; public uint Time; public int X, Y; public uint Private; }
    [LibraryImport("user32", EntryPoint = "PeekMessageW")]
    private static partial int PeekMessage(out Message message, nint window, uint first, uint last, uint remove);
    [LibraryImport("user32", EntryPoint = "DispatchMessageW")]
    private static partial nint DispatchMessage(in Message message);
    [LibraryImport("user32")] private static partial int IsWindowVisible(nint window);

    /// Рисует с заданным шагом, раз в секунду вставляя рывок, и печатает собственный итог последней строкой.
    public static void Run(double stepMs, double hitchMs, int seconds, bool front = false)
    {
        const uint popup = 0x80000000, visible = 0x10000000, noActivate = 0x08000000, tool = 0x80;
        var window = CreateWindowEx(front ? 0 : noActivate | tool, "STATIC", "Метроном", popup | visible, 40, 40, 320, 200, 0, 0, 0, 0);
        if (front) QuasarLive.BringToFront(window);
        using var d3d = new Direct3D(window, 320, 200);
        var tick = Stopwatch.Frequency / 1000.0;
        var frames = new List<float>();
        long last = 0, end = Stopwatch.GetTimestamp() + seconds * Stopwatch.Frequency;
        var next = Stopwatch.GetTimestamp();
        var n = 0;
        var active = 0;
        while (Stopwatch.GetTimestamp() < end)
        {
            if (front)
            {
                while (PeekMessage(out var message, 0, 0, 0, 1) != 0) DispatchMessage(in message);
                if (IsWindowVisible(window) == 0) break;
                if (BackgroundScout.FrontPid() == Environment.ProcessId) active++;
            }
            n++;
            next += (long)((n % (int)(1000 / stepMs) == 0 ? hitchMs : stepMs) * tick);
            while (Stopwatch.GetTimestamp() < next) Thread.SpinWait(20);
            d3d.Present(testOnly: true); // проверочный вызов кадром не считается
            var now = Stopwatch.GetTimestamp();
            d3d.Present();
            if (last != 0) frames.Add((float)((now - last) / tick));
            last = now;
        }
        if (front) Console.WriteLine($"Метроном на переднем плане: {active}/{n} кадров");
        Console.WriteLine(FrameStats.Of(frames.ToArray()));
        DestroyWindow(window);
    }

    /// Запускает метроном отдельным процессом и сверяет его собственный счёт с показаниями ETW.
    public static void Verify(double step, double hitch, int seconds)
    {
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["metronome", step.ToString(), hitch.ToString(), seconds.ToString()]) { RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 })!;
        using var trace = new FrameTrace(p.Id);
        var seen = new List<float>();
        while (!p.HasExited) { Thread.Sleep(500); seen.AddRange(trace.Drain()); }
        Thread.Sleep(1500);
        seen.AddRange(trace.Drain());
        Console.WriteLine("сам метроном: " + p.StandardOutput.ReadToEnd().Trim());
        Console.WriteLine("счётчик ETW:  " + FrameStats.Of(seen.ToArray()));
    }
}
