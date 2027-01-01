using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Gargantua.Core;

namespace Gargantua;

/// Значок в трею через Ayatana StatusNotifierItem. Если библиотеки нет, программа работает без трея.
sealed partial class Tray : IDisposable
{
    const string Ayatana = "libayatana-appindicator3.so.1";
    const string Gtk = "libgtk-3.so.0";
    const string Glib = "libgobject-2.0.so.0";

    [LibraryImport(Ayatana, StringMarshalling = StringMarshalling.Utf8)] private static partial nint ayatana_app_indicator_new(string id, string iconName, int category);
    [LibraryImport(Ayatana)] private static partial void ayatana_app_indicator_set_status(nint indicator, int status);
    [LibraryImport(Ayatana)] private static partial void ayatana_app_indicator_set_menu(nint indicator, nint menu);
    [LibraryImport(Ayatana, StringMarshalling = StringMarshalling.Utf8)] private static partial void ayatana_app_indicator_set_icon_full(nint indicator, string iconName, string title);
    [LibraryImport(Glib, StringMarshalling = StringMarshalling.Utf8)] private static partial nint g_signal_connect_data(nint instance, string signal, nint callback, nint data, nint destroy, uint flags);
    [LibraryImport(Gtk)] private static partial nint gtk_menu_new();
    [LibraryImport(Gtk, StringMarshalling = StringMarshalling.Utf8)] private static partial nint gtk_menu_item_new_with_label(string label);
    [LibraryImport(Gtk)] private static partial void gtk_menu_shell_append(nint shell, nint item);
    [LibraryImport(Gtk)] private static partial void gtk_widget_show_all(nint widget);
    [LibraryImport(Gtk)] private static partial void gtk_main();
    [LibraryImport(Gtk)] private static partial void gtk_main_quit();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void VoidHandler(nint self, nint data);

    // Делегаты держим в полях: сборщик иначе выгружет их прямо под работающим меню.
    VoidHandler? _open, _quit, _activate;
    readonly Thread _thread;

    public Tray(Action open, Action quit)
    {
        _thread = new Thread(() => Run(open, quit)) { IsBackground = true, Name = "Трей" };
        _thread.Start();
    }

    void Run(Action open, Action quit)
    {
        try
        {
            var indicator = ayatana_app_indicator_new("gargantua", "drive-harddisk", 2); // 2 = hardware
            ayatana_app_indicator_set_status(indicator, 1); // 1 = active
            if (IconFile() is { } icon) ayatana_app_indicator_set_icon_full(indicator, icon, "Гаргантюа");

            var menu = gtk_menu_new();
            var openItem = gtk_menu_item_new_with_label("Открыть");
            var quitItem = gtk_menu_item_new_with_label("Выход");
            _open = new VoidHandler((_, _) => open());
            _quit = new VoidHandler((_, _) => { quit(); gtk_main_quit(); });
            g_signal_connect_data(openItem, "activate", Marshal.GetFunctionPointerForDelegate(_open), 0, 0, 0);
            g_signal_connect_data(quitItem, "activate", Marshal.GetFunctionPointerForDelegate(_quit), 0, 0, 0);
            gtk_menu_shell_append(menu, openItem);
            gtk_menu_shell_append(menu, quitItem);
            ayatana_app_indicator_set_menu(indicator, menu);
            gtk_widget_show_all(menu);

            // Клик по значку открывает окно так же, как пункт меню.
            _activate = new VoidHandler((_, _) => open());
            g_signal_connect_data(indicator, "activate", Marshal.GetFunctionPointerForDelegate(_activate), 0, 0, 0);
            gtk_main();
        }
        catch (Exception e)
        {
            Log.Write($"Трей недоступен: {e.Message}");
        }
    }

    public void Dispose()
    {
        try { gtk_main_quit(); }
        catch (Exception e) { Log.Write($"Трей: {e.Message}"); }
    }

    /// Значка нет в теме оформления — рисуем чёрную дыру сами и кладём рядом с настройками.
    static string? IconFile()
    {
        try
        {
            var path = Home.At("gargantua.png");
            if (!File.Exists(path)) File.WriteAllBytes(path, Png(64, 64, Pixel));
            return path;
        }
        catch (Exception e) { Log.Write($"Значок: {e.Message}"); return null; }
    }

    static (byte R, byte G, byte B) Pixel(int x, int y)
    {
        var (dx, dy) = (x - 32, y - 32);
        var radius = Math.Sqrt(dx * dx + dy * dy);
        if (radius < 13) return (10, 9, 12); // горизонт событий
        if (radius < 20)
        {
            var t = (radius - 13) / 7.0;
            return ((byte)(232 - 60 * t), (byte)(120 - 50 * t), (byte)(48 - 20 * t)); // аккреционный диск
        }
        return (16, 15, 17);
    }

    static byte[] Png(int width, int height, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var raw = new byte[height * (1 + width * 4)];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = pixel(x, y);
                var at = y * (1 + width * 4) + 1 + x * 4;
                raw[at] = r; raw[at + 1] = g; raw[at + 2] = b; raw[at + 3] = 255;
            }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(raw);

        var ihdr = new byte[13];
        WriteBigEndian(ihdr, 0, width);
        WriteBigEndian(ihdr, 4, height);
        ihdr[8] = 8; // глубина цвета
        ihdr[9] = 6; // RGBA
        byte[] header = [89, 80, 78, 71, 13, 10, 26, 10];
        return [.. header, .. Chunk("IHDR", ihdr), .. Chunk("IDAT", compressed.ToArray()), .. Chunk("IEND", [])];
    }

    static void WriteBigEndian(byte[] target, int at, int value)
    {
        target[at] = (byte)(value >> 24);
        target[at + 1] = (byte)(value >> 16);
        target[at + 2] = (byte)(value >> 8);
        target[at + 3] = (byte)value;
    }

    static byte[] Chunk(string type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BitConverter.GetBytes(data.Length).CopyTo(chunk, 0);
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        BitConverter.GetBytes(Crc32(chunk[4..^4])).CopyTo(chunk[^4..]);
        return chunk;
    }

    static readonly uint[] CrcTable =
    [
        .. Enumerable.Range(0, 256).Select(n =>
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        })
    ];

    static uint Crc32(ReadOnlySpan<byte> data)
    {
        var c = uint.MaxValue;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c;
    }
}