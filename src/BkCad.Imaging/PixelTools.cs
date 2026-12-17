using SkiaSharp;

namespace BkCad.Imaging;

/// <summary>Pixel tools on RGBA8888 premultiplied bitmaps.</summary>
public static class PixelTools
{
    /// <summary>Draws a round-capped segment; <paramref name="erase"/> clears pixels to transparent.</summary>
    public static void StrokeLine(SKBitmap target, SKPoint a, SKPoint b, SKColor color, float width, bool erase = false)
    {
        using var canvas = new SKCanvas(target);
        using var paint = StrokePaint(color, width, erase);
        canvas.DrawLine(a, b, paint);
    }

    public static void StrokePath(SKBitmap target, IReadOnlyList<SKPoint> points, SKColor color, float width, bool erase = false)
    {
        if (points.Count == 0) return;
        using var canvas = new SKCanvas(target);
        using var paint = StrokePaint(color, width, erase);
        if (points.Count == 1)
        {
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawCircle(points[0], MathF.Max(0.5f, width / 2f), paint);
            return;
        }
        using var builder = new SKPathBuilder();
        builder.MoveTo(points[0]);
        for (var i = 1; i < points.Count; i++) builder.LineTo(points[i]);
        using var path = builder.Detach();
        canvas.DrawPath(path, paint);
    }

    /// <summary>Scanline flood fill from a seed pixel. Returns the number of pixels changed.</summary>
    public static unsafe int FloodFill(SKBitmap bitmap, int x, int y, SKColor color, int tolerance = 0)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0 || x < 0 || y < 0 || x >= bitmap.Width || y >= bitmap.Height) return 0;
        tolerance = Math.Clamp(tolerance, 0, 255);
        var ptr = (uint*)bitmap.GetPixels().ToPointer();
        var stride = bitmap.RowBytes / 4;
        int w = bitmap.Width, h = bitmap.Height;
        var seed = ptr[y * stride + x];
        var fill = Premultiply(color);
        bool Match(int px, int py)
        {
            var p = ptr[py * stride + px];
            if (p == fill) return false;
            if (p == seed) return true;
            if (tolerance == 0) return false;
            return Diff(p & 0xFF, seed & 0xFF) <= tolerance && Diff(p >> 8 & 0xFF, seed >> 8 & 0xFF) <= tolerance &&
                   Diff(p >> 16 & 0xFF, seed >> 16 & 0xFF) <= tolerance && Diff(p >> 24, seed >> 24) <= tolerance;
        }
        static int Diff(uint a, uint b) => a > b ? (int)(a - b) : (int)(b - a);
        var changed = 0;
        var stack = new Stack<(int X, int Y)>();
        if (Match(x, y)) stack.Push((x, y));
        while (stack.Count > 0)
        {
            var (sx, sy) = stack.Pop();
            if (!Match(sx, sy)) continue;
            var lx = sx;
            while (lx > 0 && Match(lx - 1, sy)) lx--;
            var rx = sx;
            while (rx < w - 1 && Match(rx + 1, sy)) rx++;
            for (var i = lx; i <= rx; i++) { ptr[sy * stride + i] = fill; changed++; }
            for (var ny = sy - 1; ny <= sy + 1; ny += 2)
            {
                if (ny < 0 || ny >= h) continue;
                var i = lx;
                while (i <= rx)
                {
                    if (!Match(i, ny)) { i++; continue; }
                    stack.Push((i, ny));
                    while (i <= rx && Match(i, ny)) i++;
                }
            }
        }
        return changed;
    }

    public static SKColor Pick(SKBitmap bitmap, int x, int y)
    {
        if (x < 0 || y < 0 || x >= bitmap.Width || y >= bitmap.Height) return SKColors.Transparent;
        return bitmap.GetPixel(x, y);
    }

    /// <summary>Straight color to the RGBA8888 premultiplied word stored on little-endian machines.</summary>
    public static uint Premultiply(SKColor c)
    {
        var a = (uint)c.Alpha;
        var r = (uint)c.Red * a / 255;
        var g = (uint)c.Green * a / 255;
        var b = (uint)c.Blue * a / 255;
        return a << 24 | b << 16 | g << 8 | r;
    }

    private static SKPaint StrokePaint(SKColor color, float width, bool erase) => new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = MathF.Max(1f, width),
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        Color = erase ? SKColors.Transparent : color,
        BlendMode = erase ? SKBlendMode.Clear : SKBlendMode.SrcOver,
    };
}
