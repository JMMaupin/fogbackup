using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// FogBackup icon, drawn as vectors on a 256 px grid then rendered at each size.
// Small sizes (≤ 24 px): simplified drawing, thicker strokes.
//   dotnet run --project tools/IconGen -- <output folder>

namespace IconGen;

static class Program
{
    static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    [STAThread]
    static int Main(string[] args)
    {
        var outDir = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(outDir);
        var frames = Sizes.Select(s => (s, Png(Render(s)))).ToList();
        WriteIco(Path.Combine(outDir, "FogBackup.ico"), frames);
        File.WriteAllBytes(Path.Combine(outDir, "FogBackup-256.png"), frames.Last().Item2);
        File.WriteAllBytes(Path.Combine(outDir, "preview.png"), Png(Preview()));
        Console.WriteLine($"FogBackup.ico: {frames.Count} sizes ({string.Join(", ", Sizes)})");
        return 0;
    }

    // Drawing on a 256 grid, scaled to the requested size
    static DrawingVisual Draw(double size, bool small)
    {
        var v = new DrawingVisual();
        using var dc = v.RenderOpen();
        dc.PushTransform(new ScaleTransform(size / 256.0, size / 256.0));

        // Background: blue rounded square (subtle gradient, like Fluent icons)
        var bg = new LinearGradientBrush(Color.FromRgb(0x2B, 0x8C, 0xE6), Color.FromRgb(0x00, 0x5F, 0xB8), new Point(0, 0), new Point(1, 1));
        var inset = small ? 8.0 : 16.0;
        dc.DrawRoundedRectangle(bg, null, new Rect(inset, inset, 256 - 2 * inset, 256 - 2 * inset), small ? 44 : 52, small ? 44 : 52);

        var white = Brushes.White;
        // Disk: white casing
        var driveTop = small ? 140.0 : 146.0;
        var driveH = small ? 72.0 : 62.0;
        dc.DrawRoundedRectangle(white, null, new Rect(small ? 44 : 54, driveTop, small ? 168 : 148, driveH), 16, 16);
        if (!small)
        {
            // slot and indicator light
            var slot = new Pen(new SolidColorBrush(Color.FromRgb(0x9C, 0xC6, 0xEE)), 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(slot, new Point(78, driveTop + driveH / 2), new Point(140, driveTop + driveH / 2));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x00, 0x5F, 0xB8)), null, new Point(178, driveTop + driveH / 2), 9, 9);
        }

        // Upward arrow: the backup goes from the disk to the server
        var stroke = small ? 26.0 : 20.0;
        var pen = new Pen(white, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var top = small ? 46.0 : 50.0;
        var bottom = small ? 116.0 : 122.0;
        dc.DrawLine(pen, new Point(128, bottom), new Point(128, top + 6));
        var head = small ? 40.0 : 36.0;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(128 - head, top + head), false, false);
            c.LineTo(new Point(128, top), true, true);
            c.LineTo(new Point(128 + head, top + head), true, true);
        }
        dc.DrawGeometry(null, pen, g);
        dc.Pop();
        return v;
    }

    static BitmapSource Render(int size)
    {
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(Draw(size, small: size <= 24));
        return bmp;
    }

    // Preview: all sizes side by side, on a light then a dark background
    static BitmapSource Preview()
    {
        const int w = 760, h = 340;
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)), null, new Rect(0, 0, w, h / 2));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), null, new Rect(0, h / 2, w, h / 2));
            foreach (var row in new[] { 0, h / 2 })
            {
                double x = 20;
                foreach (var s in new[] { 16, 24, 32, 48, 64, 128 })
                {
                    dc.DrawImage(Render(s), new Rect(x, row + (h / 2 - s) / 2, s, s));
                    x += s + 36;
                }
            }
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        return bmp;
    }

    static byte[] Png(BitmapSource b)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    // .ico file: header, one entry per size, PNG images (Windows Vista and later)
    static void WriteIco(string path, List<(int Size, byte[] Png)> frames)
    {
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write((ushort)frames.Count);
        var offset = 6 + 16 * frames.Count;
        foreach (var (size, png) in frames)
        {
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in frames)
            w.Write(png);
    }
}
