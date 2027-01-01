using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Gargantua.Core.Platform;

public readonly record struct ScreenMode(int Width, int Height, int Hz)
{
    public bool Remote { get; init; }
    internal bool Valid => !Remote && Width > 0 && Height > 0 && Hz is > 1 and <= ushort.MaxValue;
}

/// Основной экран: режим и частота обновления.
public static unsafe partial class Display
{
#if WINDOWS
    const int CurrentMode = -1, SavedMode = -2;
    const uint HasWidth = 0x80000, HasHeight = 0x100000, HasHz = 0x400000;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode, Size = 220)]
    struct DevMode
    {
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public fixed char DeviceName[32];
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int X, Y;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TrueType, Collate;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public fixed char FormName[32];
        public ushort LogPixels;
        public uint BitsPerPixel, Width, Height, Flags, Hz;
    }

    [System.Runtime.InteropServices.LibraryImport("user32", EntryPoint = "EnumDisplaySettingsW")]
    private static partial int EnumDisplaySettings(nint device, int mode, DevMode* result);

    [System.Runtime.InteropServices.LibraryImport("user32", EntryPoint = "ChangeDisplaySettingsExW")]
    private static partial int ChangeDisplaySettings(nint device, DevMode* mode, nint window, uint flags, nint parameter);

    public static ScreenMode Current() => WindowsSession.Local ? Read(CurrentMode) ?? default : new() { Remote = true };
    internal static ScreenMode Saved() => WindowsSession.Local ? Read(SavedMode) ?? default : new() { Remote = true };

    internal static bool Supports(ScreenMode mode)
    {
        if (!mode.Valid || !WindowsSession.Local) return false;
        for (var i = 0; Read(i) is { } m; i++)
            if (m == mode) return true;
        return false;
    }

    /// Лучшая частота при том же разрешении.
    public static int BestHz(ScreenMode at)
    {
        if (!at.Valid || !WindowsSession.Local) return 0;
        var best = at.Hz;
        for (var i = 0; Read(i) is { } m; i++)
            if (m.Width == at.Width && m.Height == at.Height && m.Hz > best) best = m.Hz;
        return best;
    }

    /// По умолчанию меняет частоту временно: в настройки Windows не записывается, после перезагрузки вернётся прежняя.
    public static bool SetHz(int hz, bool forever = false, ScreenMode? expected = null)
    {
        var before = expected ?? Current();
        if (!before.Valid || !Supports(before with { Hz = hz })) return false;
        var m = new DevMode { Size = (ushort)sizeof(DevMode) };
        if (EnumDisplaySettings(0, CurrentMode, &m) == 0 || !WindowsSession.Local ||
            m.Width != before.Width || m.Height != before.Height || m.Hz != before.Hz) return false;
        m.Hz = (uint)hz;
        m.Fields = HasWidth | HasHeight | HasHz;
        const uint saveToRegistry = 1;
        return ChangeDisplaySettings(0, &m, 0, forever ? saveToRegistry : 0, 0) == 0;
    }

    static ScreenMode? Read(int index)
    {
        var m = new DevMode { Size = (ushort)sizeof(DevMode) };
        return EnumDisplaySettings(0, index, &m) == 0 ? null : new((int)m.Width, (int)m.Height, m.Hz > 1 ? (int)m.Hz : 0);
    }
#else
    // X11: xrandr показывает текущий режим (*) и все поддерживаемые частоты. Wayland без xrandr — Remote.

    static (string Output, ScreenMode Mode, (int Hz)[] Rates)? Query()
    {
        try
        {
            var start = new ProcessStartInfo("xrandr", "--query") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(start);
            if (p is null) return null;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            if (!p.HasExited || p.ExitCode != 0) return null;
            string? output = null, current = null;
            var rates = new List<int>();
            foreach (var line in text.Split('\n'))
            {
                var connected = Regex.Match(line, @"^(\S+) connected");
                if (connected.Success)
                {
                    output = connected.Groups[1].Value;
                    var mode = Regex.Match(line, @"connected (?:primary |secondary )?(\d+)x(\d+)\+\d+\+[\d.]+mm");
                    current = mode.Success ? $"{mode.Groups[1].Value}x{mode.Groups[2].Value}" : null;
                    rates.Clear();
                    continue;
                }
                if (output is null || !line.StartsWith("   ")) continue;
                var rate = Regex.Match(line, @"^\s*(\d+)x(\d+)\s+([\d.]+)([\*+])");
                if (!rate.Success) continue;
                var hz = (int)Math.Round(double.Parse(rate.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture));
                if (hz <= 1) continue;
                rates.Add(hz);
                if (rate.Groups[4].Value == "*" && current == $"{rate.Groups[1].Value}x{rate.Groups[2].Value}")
                    current = $"{rate.Groups[1].Value}x{rate.Groups[2].Value}";
            }
            if (output is null || current is null) return null;
            var size = current.Split('x');
            return (output, new(int.Parse(size[0]), int.Parse(size[1]), BestOf(rates)), [.. rates.Distinct().OrderBy(h => h)]);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }

    static int BestOf(List<int> rates) => rates.Count == 0 ? 0 : rates.Max();

    public static ScreenMode Current()
    {
        var q = Query();
        return q is null ? new ScreenMode { Remote = true } : q.Value.Mode;
    }

    internal static ScreenMode Saved() => Current();

    internal static bool Supports(ScreenMode mode)
    {
        var q = Query();
        return q is not null && q.Value.Mode.Width == mode.Width && q.Value.Mode.Height == mode.Height && q.Value.Rates.Contains(mode.Hz);
    }

    /// Лучшая частота при том же разрешении.
    public static int BestHz(ScreenMode at)
    {
        var q = Query();
        if (q is null || q.Value.Mode.Width != at.Width || q.Value.Mode.Height != at.Height) return 0;
        return q.Value.Rates.Length == 0 ? at.Hz : q.Value.Rates.Max();
    }

    /// Смена частоты через xrandr: временная, до перезагрузки X-сеанса.
    public static bool SetHz(int hz, bool forever = false, ScreenMode? expected = null)
    {
        var before = expected ?? Current();
        if (!before.Valid || !Supports(before with { Hz = hz })) return false;
        var q = Query();
        if (q is null) return false;
        try
        {
            var start = new ProcessStartInfo("xrandr", $"--output {q.Value.Output} --mode {before.Width}x{before.Height} --rate {hz}")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(start);
            p?.WaitForExit(5000);
            return p is { HasExited: true, ExitCode: 0 };
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
    }
#endif
}