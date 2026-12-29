using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Gargantua;

/// Своё уведомление: не забирает фокус у игры и не копится в центре уведомлений.
public sealed partial class Toast : Form
{
    const int Life = 5200, FadeIn = 260, FadeOut = 420;

    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    static Toast? _shown;

    readonly string _title, _text;
    readonly Color _color;
    readonly Action? _click;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    readonly long _born = Environment.TickCount64;
    readonly float _scale;
    long? _leaving;

    public static void Show(string title, string text, Color color, Action? click)
    {
        _shown?.Close();
        _shown = new(title, text, color, click);
        _shown.Show();
    }

    Toast(string title, string text, Color color, Action? click)
    {
        (_title, _text, _color, _click) = (title, text, color, click);
        var area = Screen.PrimaryScreen!.WorkingArea;
        _scale = DeviceDpi / 96f;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(12, 11, 13);
        Size = new((int)(400 * _scale), (int)(92 * _scale));
        Location = new(area.Right - Width - (int)(20 * _scale), area.Bottom - Height - (int)(20 * _scale));
        Opacity = 0;
        Cursor = click is null ? Cursors.Default : Cursors.Hand;
        _timer.Tick += (_, _) => Step();
        _timer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int noActivate = 0x08000000, tool = 0x80, top = 0x8;
            var p = base.CreateParams;
            p.ExStyle |= noActivate | tool | top;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int corners = 33, borderColor = 34;
        var (round, line) = (2, 0x2A2624); // цвет рамки в порядке BGR
        DwmSetWindowAttribute(Handle, corners, ref round, 4);
        DwmSetWindowAttribute(Handle, borderColor, ref line, 4);
    }

    void Step()
    {
        var age = Environment.TickCount64 - _born;
        // Пока мышь над уведомлением, оно не уходит.
        if (_leaving is null && age > Life && !Bounds.Contains(Cursor.Position)) _leaving = Environment.TickCount64;
        if (_leaving is { } left)
        {
            var out_ = (Environment.TickCount64 - left) / (double)FadeOut;
            if (out_ >= 1) { Close(); return; }
            Opacity = 1 - out_;
            return;
        }
        if (Opacity < 1) Opacity = 1 - Math.Pow(1 - Math.Min(1, age / (double)FadeIn), 3);
        Invalidate(new Rectangle(0, Height - (int)(3 * _scale), Width, (int)(3 * _scale)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var s = _scale;
        using (var glow = new PathGradientBrush((PointF[])[new(-60 * s, -50 * s), new(170 * s, -50 * s), new(170 * s, 150 * s), new(-60 * s, 150 * s)]) { CenterPoint = new PointF(46 * s, 46 * s), CenterColor = Color.FromArgb(46, _color), SurroundColors = [Color.Transparent] })
            g.FillRectangle(glow, 0, 0, 170 * s, Height);
        Glyph.Draw(g, new(18 * s, 18 * s, 56 * s, 56 * s), _color);
        using var titleFont = new Font("Segoe UI Variable Display Semib", 12.5f);
        using var textFont = new Font("Segoe UI Variable Text", 9.25f);
        TextRenderer.DrawText(g, _title, titleFont, new Rectangle((int)(90 * s), (int)(16 * s), Width - (int)(106 * s), (int)(26 * s)), Glyph.Warm, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, _text, textFont, new Rectangle((int)(90 * s), (int)(43 * s), Width - (int)(106 * s), (int)(38 * s)), Color.FromArgb(176, 168, 158), TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        var rest = Math.Clamp(1 - (Environment.TickCount64 - _born) / (float)Life, 0, 1);
        using var bar = new SolidBrush(Color.FromArgb(150, _color));
        g.FillRectangle(bar, 0, Height - 2 * s, Width * rest, 2 * s);
    }

    protected override void OnClick(EventArgs e) { Close(); _click?.Invoke(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); if (_shown == this) _shown = null; }
        base.Dispose(disposing);
    }
}
