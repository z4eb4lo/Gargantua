using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

public readonly record struct ScreenMode(int Width, int Height, int Hz)
{
    public bool Remote { get; init; }
}

/// Основной экран: режим и частота обновления.
public static unsafe partial class Display
{
    const int CurrentMode = -1;
    const uint HasWidth = 0x80000, HasHeight = 0x100000, HasHz = 0x400000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Size = 220)]
    struct DevMode
    {
        public fixed char DeviceName[32];
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int X, Y;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TrueType, Collate;
        public fixed char FormName[32];
        public ushort LogPixels;
        public uint BitsPerPixel, Width, Height, Flags, Hz;
    }

    [LibraryImport("user32", EntryPoint = "EnumDisplaySettingsW")]
    private static partial int EnumDisplaySettings(nint device, int mode, DevMode* result);

    [LibraryImport("user32", EntryPoint = "ChangeDisplaySettingsExW")]
    private static partial int ChangeDisplaySettings(nint device, DevMode* mode, nint window, uint flags, nint parameter);

    public static ScreenMode Current() => WindowsSession.Local ? Read(CurrentMode) ?? default : new() { Remote = true };

    /// Лучшая частота при том же разрешении.
    public static int BestHz(ScreenMode at)
    {
        if (at.Remote || at.Hz <= 1 || !WindowsSession.Local) return 0;
        var best = at.Hz;
        for (var i = 0; Read(i) is { } m; i++)
            if (m.Width == at.Width && m.Height == at.Height && m.Hz > best) best = m.Hz;
        return best;
    }

    /// По умолчанию меняет частоту временно: в настройки Windows не записывается, после перезагрузки вернётся прежняя.
    public static bool SetHz(int hz, bool forever = false)
    {
        if (hz <= 1 || !WindowsSession.Local) return false;
        var m = new DevMode { Size = (ushort)sizeof(DevMode) };
        if (EnumDisplaySettings(0, CurrentMode, &m) == 0 || m.Hz <= 1 || !WindowsSession.Local) return false;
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
}
