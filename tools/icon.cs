#:package System.Drawing.Common@10.*
#:property TreatWarningsAsErrors=false
#:property NoWarn=CA1416

// Собирает app.ico из снимка сцены: dotnet run tools/icon.cs -- <снимок 1024x1024.png> <app.ico> [контрольный лист.png]
// Крупные размеры берутся с настоящей чёрной дыры, мелкие рисуются отдельно: в 16 точках от диска остались бы крошки.
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

const int Crop = 940, Cx = 512, Cy = 503;
int[] photo = [256, 128, 96, 64, 48, 40, 32], drawn = [24, 20, 16];

var (size, light, solid) = Load(args[0]);
var frames = photo.Select(n => (n, Shrink(size, light, solid, n))).Concat(drawn.Select(n => (n, Draw(n)))).ToArray();
Save(args[1], frames);
if (args.Length > 2) Sheet(args[2], frames);
Console.WriteLine($"{args[1]}: {string.Join(", ", frames.Select(f => f.n))}");

// Цвет в линейном свете и маска «здесь дыра, а не фон».
static (int, float[], float[]) Load(string path)
{
    using var bitmap = new Bitmap(path);
    var n = bitmap.Width;
    var raw = new int[n * n];
    var data = bitmap.LockBits(new(0, 0, n, n), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    Marshal.Copy(data.Scan0, raw, 0, raw.Length);
    bitmap.UnlockBits(data);

    var light = new float[n * n * 3];
    for (var i = 0; i < raw.Length; i++)
    {
        var (r, g, b) = (Lin(raw[i] >> 16 & 255), Lin(raw[i] >> 8 & 255), Lin(raw[i] & 255));
        // Теплее и плотнее, чем в сцене: на панели задач нет звёздного неба, которое оттеняет белое.
        light[i * 3] = MathF.Min(1, r * 1.3f);
        light[i * 3 + 1] = MathF.Min(1, MathF.Pow(g, 1.3f) * 0.96f);
        light[i * 3 + 2] = MathF.Min(1, MathF.Pow(b, 2.1f) * 0.82f);
    }

    // Фон затекает от угла по тёмному. Куда не дотёк, то и есть дыра.
    var outside = new bool[n * n];
    var flow = new Stack<int>();
    flow.Push(0);
    outside[0] = true;
    while (flow.TryPop(out var i))
        foreach (var j in new[] { i % n > 0 ? i - 1 : -1, i % n < n - 1 ? i + 1 : -1, i - n, i + n })
            if (j >= 0 && j < raw.Length && !outside[j] && light[j * 3] < 0.10f) { outside[j] = true; flow.Push(j); }
    var solid = outside.Select(o => o ? 0f : 1f).ToArray();
    for (var pass = 0; pass < 3; pass++) solid = Blur(solid, n, 5);
    return (n, light, solid);
}

static float[] Blur(float[] a, int n, int r)
{
    var (b, c) = (new float[a.Length], new float[a.Length]);
    for (var y = 0; y < n; y++) for (var x = 0; x < n; x++) { var s = 0f; for (var k = -r; k <= r; k++) s += a[y * n + Math.Clamp(x + k, 0, n - 1)]; b[y * n + x] = s / (2 * r + 1); }
    for (var y = 0; y < n; y++) for (var x = 0; x < n; x++) { var s = 0f; for (var k = -r; k <= r; k++) s += b[Math.Clamp(y + k, 0, n - 1) * n + x]; c[y * n + x] = s / (2 * r + 1); }
    return c;
}

// Уменьшение по площади в линейном свете: тонкие яркие нити не тускнеют.
static Bitmap Shrink(int n, float[] light, float[] solid, int to)
{
    var bitmap = new Bitmap(to, to, PixelFormat.Format32bppArgb);
    var step = Crop / (double)to;
    // Мелкому значку нужно больше света, чтобы кольцо читалось.
    var gain = to >= 96 ? 1f : to >= 48 ? 1.25f : 1.55f;
    for (var y = 0; y < to; y++)
        for (var x = 0; x < to; x++)
        {
            double r = 0, g = 0, b = 0, a = 0, w = 0;
            var (x0, y0) = (Cx - Crop / 2.0 + x * step, Cy - Crop / 2.0 + y * step);
            for (var v = (int)y0; v < y0 + step; v++)
                for (var u = (int)x0; u < x0 + step; u++)
                {
                    if (u < 0 || v < 0 || u >= n || v >= n) { w++; continue; }
                    var i = v * n + u;
                    var (p, q, s) = (light[i * 3], light[i * 3 + 1], light[i * 3 + 2]);
                    r += p; g += q; b += s; w++;
                    a += Math.Max(solid[i], Math.Pow(Math.Max(p, Math.Max(q, s)), 1 / 2.2));
                }
            (r, g, b, a) = (r / w * gain, g / w * gain, b / w * gain, Math.Min(1, a / w));
            if (a < 0.012) continue;
            int Out(double c) => (int)Math.Round(255 * Math.Min(1, Math.Pow(Math.Min(1, c), 1 / 2.2) / a));
            bitmap.SetPixel(x, y, Color.FromArgb((int)Math.Round(a * 255), Out(r), Out(g), Out(b)));
        }
    return bitmap;
}

// Для мелких размеров: чёрный круг, кольцо и наклонённый диск, выровненные по точкам.
static Bitmap Draw(int n)
{
    const int k = 8;
    using var big = new Bitmap(n * k, n * k, PixelFormat.Format32bppPArgb);
    using (var g = Graphics.FromImage(big))
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (c, r) = (n * k / 2f, n * k * 0.315f);
        var pen = Math.Max(1.55f, n * 0.092f) * k;
        for (var i = 3; i > 0; i--) { using var glow = new Pen(Color.FromArgb(34, 255, 140, 50), pen + i * n * k * 0.05f); g.DrawEllipse(glow, c - r, c - r, 2 * r, 2 * r); }
        using (var hole = new SolidBrush(Color.FromArgb(255, 5, 5, 6))) g.FillEllipse(hole, c - r, c - r, 2 * r, 2 * r);
        using (var gold = new LinearGradientBrush(new RectangleF(0, 0, n * k, n * k), Color.FromArgb(255, 240, 128, 40), Color.FromArgb(255, 255, 206, 140), 0f))
        using (var ring = new Pen(gold, pen)) g.DrawEllipse(ring, c - r, c - r, 2 * r, 2 * r);
        g.TranslateTransform(c, c);
        g.RotateTransform(-17);
        var (half, thick) = (n * k * 0.5f, Math.Max(1.15f, n * 0.075f) * k);
        using var disk = new GraphicsPath();
        disk.AddBezier(-half, 0, -half / 2, -thick, half / 2, -thick, half, 0);
        disk.AddBezier(half, 0, half / 2, thick, -half / 2, thick, -half, 0);
        using (var edge = new Pen(Color.FromArgb(150, 5, 5, 6), k * 0.7f)) g.DrawPath(edge, disk);
        using var fire = new LinearGradientBrush(new RectangleF(-half, -half, 2 * half, 2 * half), Color.FromArgb(255, 255, 168, 84), Color.FromArgb(255, 255, 246, 232), 0f);
        g.FillPath(fire, disk);
    }
    var small = new Bitmap(n, n, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(small))
    {
        (g.InterpolationMode, g.PixelOffsetMode, g.CompositingMode) = (InterpolationMode.HighQualityBicubic, PixelOffsetMode.HighQuality, CompositingMode.SourceCopy);
        g.DrawImage(big, new Rectangle(0, 0, n, n));
    }
    return small;
}

static void Save(string path, (int n, Bitmap image)[] frames)
{
    using var file = new BinaryWriter(File.Create(path));
    var blobs = frames.Select(f => { using var m = new MemoryStream(); f.image.Save(m, ImageFormat.Png); return m.ToArray(); }).ToArray();
    file.Write((short)0); file.Write((short)1); file.Write((short)frames.Length);
    var at = 6 + 16 * frames.Length;
    for (var i = 0; i < frames.Length; i++)
    {
        file.Write((byte)frames[i].n); file.Write((byte)frames[i].n); file.Write((short)0);
        file.Write((short)1); file.Write((short)32); file.Write(blobs[i].Length); file.Write(at);
        at += blobs[i].Length;
    }
    foreach (var b in blobs) file.Write(b);
}

// Лист для проверки глазами: все размеры на тёмном и светлом, мелкие ещё и в увеличении.
static void Sheet(string path, (int n, Bitmap image)[] frames)
{
    using var sheet = new Bitmap(1180, 640);
    using (var g = Graphics.FromImage(sheet))
    {
        g.Clear(Color.FromArgb(32, 32, 34));
        using (var pale = new SolidBrush(Color.FromArgb(240, 240, 242))) g.FillRectangle(pale, 0, 320, 1180, 320);
        for (var row = 0; row < 2; row++)
        {
            var x = 16;
            foreach (var (n, image) in frames) { g.DrawImage(image, new Rectangle(x, row * 320 + 16, n, n)); x += n + 14; }
            (g.InterpolationMode, g.PixelOffsetMode) = (InterpolationMode.NearestNeighbor, PixelOffsetMode.Half);
            x = 290;
            foreach (var (n, image) in frames.Where(f => f.n <= 32)) { g.DrawImage(image, new Rectangle(x, row * 320 + 160, n * 5, n * 5)); x += n * 5 + 14; }
            (g.InterpolationMode, g.PixelOffsetMode) = (InterpolationMode.Default, PixelOffsetMode.Default);
        }
    }
    sheet.Save(path, ImageFormat.Png);
}

static float Lin(int v) => MathF.Pow(v / 255f, 2.2f);
