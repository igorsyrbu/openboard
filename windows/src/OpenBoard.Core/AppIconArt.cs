using System.IO.Compression;

namespace OpenBoard.Core;

// The app icon's ten styles in black and white, each in a Light look (white tile) and a Dark look (black
// tile): the drawings of the macOS app's AppIconArt.swift, as shapes in a 100 × 100 grid. Drawn here by a
// small anti-aliased rasterizer, so the shipped .ico, the live icon in the taskbar, and the previews in
// Settings › Icon all come from one place, and tests can check them anywhere.

public static class AppIconArt
{
    private abstract record Shape(double Alpha);
    private sealed record Box(double X, double Y, double W, double H, double R, double Alpha, double Stroke = 0) : Shape(Alpha);
    private sealed record Disc(double X, double Y, double R, double Alpha, double Stroke = 0) : Shape(Alpha);
    private sealed record Line((double X, double Y)[] Points, double Width, double Alpha) : Shape(Alpha);
    /// <summary>An arc from <paramref name="From"/> to <paramref name="To"/> degrees, increasing (y points down).</summary>
    private sealed record Arc(double X, double Y, double R, double From, double To, double Width, double Alpha) : Shape(Alpha);
    /// <summary>The left half of a disc.</summary>
    private sealed record LeftHalf(double X, double Y, double R, double Alpha) : Shape(Alpha);

    private static Shape[] Glyph(AppIconStyle style)
    {
        const double full = 1, soft = 0.5;
        return style switch
        {
            AppIconStyle.Columns => new Shape[] { new Box(12, 12, 21, 76, 8, full), new Box(39.5, 12, 21, 52, 8, full), new Box(67, 12, 21, 30, 8, full) },
            AppIconStyle.Roadmap => new Shape[] { new Box(10, 16, 46, 16, 8, full), new Box(28, 42, 50, 16, 8, full), new Box(50, 68, 40, 16, 8, soft) },
            AppIconStyle.Checkmark => new Shape[] { new Disc(50, 50, 38, full, 9), new Line(new[] { (32.0, 51.0), (45.0, 64.0), (69.0, 38.0) }, 10, full) },
            AppIconStyle.Stack => new Shape[] { new Box(24, 12, 52, 9, 4.5, 0.4), new Box(16, 26, 68, 10, 5, 0.7), new Box(8, 42, 84, 46, 11, full) },
            AppIconStyle.Cycle => new Shape[]
            {
                new Arc(50, 50, 34, -50, 250, 11, full),
                new Disc(50 + 34 * Math.Cos(Math.PI * -70 / 180), 50 + 34 * Math.Sin(Math.PI * -70 / 180), 9, full),
            },
            AppIconStyle.Forward => new Shape[]
            {
                new Line(new[] { (22.0, 22.0), (48.0, 50.0), (22.0, 78.0) }, 12, soft),
                new Line(new[] { (50.0, 22.0), (76.0, 50.0), (50.0, 78.0) }, 12, full),
            },
            AppIconStyle.Modules => new Shape[]
            {
                new Box(16, 16, 28, 28, 8, full, 7), new Box(56, 16, 28, 28, 8, full, 7), new Box(16, 56, 28, 28, 8, full, 7),
                new Box(52.5, 52.5, 35, 35, 10, full),
            },
            AppIconStyle.Progress => new Shape[] { new Disc(50, 50, 37, full, 9), new LeftHalf(50, 50, 23, full) },
            AppIconStyle.Checklist => new Shape[]
            {
                new Disc(20, 20, 9, full), new Box(38, 14, 52, 12, 6, soft),
                new Disc(20, 50, 9, full), new Box(38, 44, 40, 12, 6, soft),
                new Disc(20, 80, 7.5, full, 4.5), new Box(38, 74, 52, 12, 6, full),
            },
            _ => new Shape[] { new Disc(50, 50, 37, full, 9), new Disc(50, 50, 19, soft, 9), new Disc(50, 50, 7, full) },
        };
    }

    private static double RoundBox(double px, double py, double x, double y, double w, double h, double r)
    {
        var cx = x + w / 2;
        var cy = y + h / 2;
        var qx = Math.Abs(px - cx) - (w / 2 - r);
        var qy = Math.Abs(py - cy) - (h / 2 - r);
        var outside = Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2));
        return outside + Math.Min(Math.Max(qx, qy), 0) - r;
    }

    private static double Segment(double px, double py, (double X, double Y) a, (double X, double Y) b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var t = Math.Clamp(((px - a.X) * dx + (py - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        return Math.Sqrt(Math.Pow(px - a.X - t * dx, 2) + Math.Pow(py - a.Y - t * dy, 2));
    }

    /// <summary>Signed distance from a point of the 100 grid to the shape's edge: negative inside.</summary>
    private static double Distance(Shape shape, double x, double y) => shape switch
    {
        Box box when box.Stroke > 0 => Math.Abs(RoundBox(x, y, box.X, box.Y, box.W, box.H, box.R)) - box.Stroke / 2,
        Box box => RoundBox(x, y, box.X, box.Y, box.W, box.H, box.R),
        Disc disc when disc.Stroke > 0 => Math.Abs(Math.Sqrt(Math.Pow(x - disc.X, 2) + Math.Pow(y - disc.Y, 2)) - disc.R) - disc.Stroke / 2,
        Disc disc => Math.Sqrt(Math.Pow(x - disc.X, 2) + Math.Pow(y - disc.Y, 2)) - disc.R,
        Line line => Enumerable.Range(0, line.Points.Length - 1).Min(index => Segment(x, y, line.Points[index], line.Points[index + 1])) - line.Width / 2,
        Arc arc => ArcDistance(arc, x, y) - arc.Width / 2,
        LeftHalf half => Math.Max(Math.Sqrt(Math.Pow(x - half.X, 2) + Math.Pow(y - half.Y, 2)) - half.R, x - half.X),
        _ => double.MaxValue,
    };

    private static double ArcDistance(Arc arc, double x, double y)
    {
        var angle = Math.Atan2(y - arc.Y, x - arc.X) * 180 / Math.PI;
        var from = arc.From;
        var relative = ((angle - from) % 360 + 360) % 360;
        if (relative <= arc.To - from) return Math.Abs(Math.Sqrt(Math.Pow(x - arc.X, 2) + Math.Pow(y - arc.Y, 2)) - arc.R);
        (double, double) End(double degrees) => (arc.X + arc.R * Math.Cos(degrees * Math.PI / 180), arc.Y + arc.R * Math.Sin(degrees * Math.PI / 180));
        var (ax, ay) = End(arc.From);
        var (bx, by) = End(arc.To);
        return Math.Min(Math.Sqrt(Math.Pow(x - ax, 2) + Math.Pow(y - ay, 2)), Math.Sqrt(Math.Pow(x - bx, 2) + Math.Pow(y - by, 2)));
    }

    /// <summary>
    /// The icon as premultiplied-free BGRA pixels (<paramref name="size"/> square): the tile with a margin
    /// of <paramref name="margin"/> of the side, a top-to-bottom gradient, and the mark at 58 %.
    /// </summary>
    public static byte[] Render(AppIconStyle style, AppIconLook look, int size, double margin = 0.04)
    {
        var dark = look == AppIconLook.Dark;
        var (top, bottom) = dark ? (0.16, 0.04) : (1.0, 0.91);
        var ink = dark ? 1.0 : 0.06;
        var shapes = Glyph(style);
        var pixels = new byte[size * size * 4];
        var tile = size * (1 - 2 * margin);
        var origin = size * margin;
        var radius = tile * 0.225;
        var glyphSide = tile * 0.58;
        var glyphOrigin = origin + (tile - glyphSide) / 2;
        var gridPerPixel = 100 / glyphSide;
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                var px = column + 0.5;
                var py = row + 0.5;
                var tileCoverage = Math.Clamp(0.5 - RoundBox(px, py, origin, origin, tile, tile, radius), 0, 1);
                if (tileCoverage <= 0) continue;
                var gray = top + (bottom - top) * Math.Clamp((py - origin) / tile, 0, 1);
                var gx = (px - glyphOrigin) * gridPerPixel;
                var gy = (py - glyphOrigin) * gridPerPixel;
                foreach (var shape in shapes)
                {
                    var coverage = Math.Clamp(0.5 - Distance(shape, gx, gy) / gridPerPixel, 0, 1) * shape.Alpha;
                    gray += (ink - gray) * coverage;
                }
                var value = (byte)Math.Round(Math.Clamp(gray, 0, 1) * 255);
                var index = (row * size + column) * 4;
                pixels[index] = value;
                pixels[index + 1] = value;
                pixels[index + 2] = value;
                pixels[index + 3] = (byte)Math.Round(tileCoverage * 255);
            }
        }
        return pixels;
    }

    /// <summary>A PNG file of BGRA pixels.</summary>
    public static byte[] Png(byte[] bgra, int size)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)size);
        WriteBigEndian(header, 4, (uint)size);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        Chunk(output, "IHDR", header);
        using var raw = new MemoryStream();
        using (var zlib = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            var line = new byte[size * 4 + 1];
            for (var row = 0; row < size; row++)
            {
                line[0] = 0;
                for (var column = 0; column < size; column++)
                {
                    var from = (row * size + column) * 4;
                    var to = 1 + column * 4;
                    line[to] = bgra[from + 2];
                    line[to + 1] = bgra[from + 1];
                    line[to + 2] = bgra[from];
                    line[to + 3] = bgra[from + 3];
                }
                zlib.Write(line);
            }
        }
        Chunk(output, "IDAT", raw.ToArray());
        Chunk(output, "IEND", Array.Empty<byte>());
        return output.ToArray();
    }

    /// <summary>A Windows .ico holding PNG images at the standard sizes.</summary>
    public static byte[] Ico(AppIconStyle style, AppIconLook look)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        var images = sizes.Select(size => Png(Render(style, look, size, size <= 32 ? 0.0 : 0.04), size)).ToList();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var index = 0; index < sizes.Length; index++)
        {
            writer.Write((byte)(sizes[index] >= 256 ? 0 : sizes[index]));
            writer.Write((byte)(sizes[index] >= 256 ? 0 : sizes[index]));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write((uint)images[index].Length);
            writer.Write((uint)offset);
            offset += images[index].Length;
        }
        foreach (var image in images) writer.Write(image);
        writer.Flush();
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, (uint)data.Length);
        output.Write(length);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc(typeBytes, data));
        output.Write(crc);
    }

    private static void WriteBigEndian(byte[] buffer, int at, uint value)
    {
        buffer[at] = (byte)(value >> 24);
        buffer[at + 1] = (byte)(value >> 16);
        buffer[at + 2] = (byte)(value >> 8);
        buffer[at + 3] = (byte)value;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(byte[] type, byte[] data)
    {
        var c = 0xFFFFFFFF;
        foreach (var b in type.Concat(data)) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}
