#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false

// Draws Rewound's icon: the report's deep purple with pink, violet and green glows, and a white "rewind" mark.
// Usage: dotnet run tools/MakeIcon.cs -- <output folder>   (writes rewound.png at 256 px and rewound.ico)

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

string outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

var thread = new Thread(() =>
{
    var pngs = sizes.Select(s => (Size: s, Png: Render(s))).ToList();
    File.WriteAllBytes(Path.Combine(outDir, "rewound.png"), pngs.Last().Png);
    File.WriteAllBytes(Path.Combine(outDir, "rewound.ico"), Ico(pngs));
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();
Console.WriteLine($"Wrote rewound.png and rewound.ico to {Path.GetFullPath(outDir)}");

static byte[] Render(int size)
{
    const double U = 256;   // drawn on a 256 grid, scaled to the size
    var visual = new DrawingVisual();
    using (var dc = visual.RenderOpen())
    {
        dc.PushTransform(new ScaleTransform(size / U, size / U));
        var tile = new RectangleGeometry(new Rect(8, 8, 240, 240), 56, 56);
        dc.PushClip(tile);
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1B, 0x10, 0x30)), null, new Rect(0, 0, U, U));
        Glow(dc, 0.18, 0.18, 0.62, Color.FromRgb(0xFF, 0x4F, 0x8B));
        Glow(dc, 0.88, 0.28, 0.66, Color.FromRgb(0x8B, 0x5C, 0xF6));
        Glow(dc, 0.50, 1.05, 0.70, Color.FromRgb(0x1E, 0xD7, 0x60));
        dc.Pop();

        // Two rounded triangles pointing left: rewind. Small sizes get a bolder, simpler mark.
        var white = Brushes.White;
        var pen = new Pen(white, size <= 24 ? 22 : 16) { LineJoin = PenLineJoin.Round };
        foreach (double x in new[] { 64.0, 130.0 })
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(x, 128), true, true);
                c.LineTo(new Point(x + 62, 84), true, true);
                c.LineTo(new Point(x + 62, 172), true, true);
            }
            dc.DrawGeometry(white, pen, g);
        }
    }
    var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
    bmp.Render(visual);
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(bmp));
    using var ms = new MemoryStream();
    enc.Save(ms);
    return ms.ToArray();
}

static void Glow(DrawingContext dc, double cx, double cy, double radius, Color color)
{
    var brush = new RadialGradientBrush
    {
        Center = new Point(cx, cy), GradientOrigin = new Point(cx, cy), RadiusX = radius, RadiusY = radius,
        GradientStops = { new GradientStop(Color.FromArgb(0xE6, color.R, color.G, color.B), 0), new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1) },
    };
    dc.DrawRectangle(brush, null, new Rect(0, 0, 256, 256));
}

// An .ico with PNG-compressed images (Windows Vista and later read these).
static byte[] Ico(List<(int Size, byte[] Png)> images)
{
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)images.Count);
    int offset = 6 + 16 * images.Count;
    foreach (var (size, png) in images)
    {
        w.Write((byte)(size >= 256 ? 0 : size)); w.Write((byte)(size >= 256 ? 0 : size));
        w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32);
        w.Write(png.Length); w.Write(offset);
        offset += png.Length;
    }
    foreach (var (_, png) in images) w.Write(png);
    return ms.ToArray();
}
