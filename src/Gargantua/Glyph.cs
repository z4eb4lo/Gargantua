using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Gargantua;

/// Знак утилиты: светящееся кольцо, перечёркнутое диском. Рисуется кодом, чтобы быть чётким в любом размере.
public static partial class Glyph
{
    public static readonly Color Ember = Color.FromArgb(255, 154, 60), Quasar = Color.FromArgb(142, 197, 255), Warm = Color.FromArgb(244, 239, 230), Void = Color.FromArgb(5, 5, 6);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    public static Icon Icon(Color color)
    {
        var size = SystemInformation.SmallIconSize.Width;
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap)) Draw(g, new(0, 0, size, size), color);
        var handle = bitmap.GetHicon();
        try { using var raw = System.Drawing.Icon.FromHandle(handle); return (Icon)raw.Clone(); }
        finally { DestroyIcon(handle); }
    }

    public static void Draw(Graphics g, RectangleF box, Color color)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (cx, cy, r) = (box.X + box.Width / 2, box.Y + box.Height / 2, box.Width * 0.31f);
        for (var i = 3; i > 0; i--)
        {
            using var glow = new Pen(Color.FromArgb(26, color), box.Width * (0.09f + i * 0.06f));
            g.DrawEllipse(glow, cx - r, cy - r, r * 2, r * 2);
        }
        using (var hole = new SolidBrush(Void)) g.FillEllipse(hole, cx - r, cy - r, r * 2, r * 2);
        using (var ring = new Pen(color, Math.Max(1.4f, box.Width * 0.085f))) g.DrawEllipse(ring, cx - r, cy - r, r * 2, r * 2);

        // Диск: линза, тонкая на концах, с тем же наклоном, что у значка программы.
        var (half, thick) = (box.Width * 0.49f, Math.Max(1.1f, box.Width * 0.055f));
        using var disk = new GraphicsPath();
        disk.AddBezier(cx - half, cy, cx - half / 2, cy - thick, cx + half / 2, cy - thick, cx + half, cy);
        disk.AddBezier(cx + half, cy, cx + half / 2, cy + thick, cx - half / 2, cy + thick, cx - half, cy);
        using (var tilt = new Matrix()) { tilt.RotateAt(-17, new(cx, cy)); disk.Transform(tilt); }
        using var light = new SolidBrush(Color.FromArgb(255, (color.R + 255) / 2, (color.G + 255) / 2, (color.B + 255) / 2));
        g.FillPath(light, disk);
    }
}
