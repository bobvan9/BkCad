using SkiaSharp;

namespace BkCad.Imaging;

/// <summary>Pixel transforms: quarter turns, flips, crop, resize and arbitrary rotation.</summary>
public static class ImageTransforms
{
    private static readonly SKSamplingOptions HighQuality = new(new SKCubicResampler(1f / 3f, 1f / 3f));

    public static SKBitmap Rotate90(SKBitmap src, bool clockwise)
    {
        Require(src);
        int w = src.Width, h = src.Height;
        var dst = NewBitmap(h, w);
        if (clockwise) CopyMapped(src, dst, (x, y) => (h - 1 - y, x));
        else CopyMapped(src, dst, (x, y) => (y, w - 1 - x));
        return dst;
    }

    public static SKBitmap Rotate180(SKBitmap src)
    {
        Require(src);
        int w = src.Width, h = src.Height;
        var dst = NewBitmap(w, h);
        CopyMapped(src, dst, (x, y) => (w - 1 - x, h - 1 - y));
        return dst;
    }

    public static SKBitmap Flip(SKBitmap src, bool horizontal)
    {
        Require(src);
        int w = src.Width, h = src.Height;
        var dst = NewBitmap(w, h);
        if (horizontal) CopyMapped(src, dst, (x, y) => (w - 1 - x, y));
        else CopyMapped(src, dst, (x, y) => (x, h - 1 - y));
        return dst;
    }

    public static SKBitmap Crop(SKBitmap src, SKRectI rect)
    {
        Require(src);
        rect.Intersect(new SKRectI(0, 0, src.Width, src.Height));
        if (rect.Width <= 0 || rect.Height <= 0) throw new ArgumentOutOfRangeException(nameof(rect));
        var dst = NewBitmap(rect.Width, rect.Height);
        unsafe
        {
            var sp = (uint*)src.GetPixels().ToPointer();
            var dp = (uint*)dst.GetPixels().ToPointer();
            int ss = src.RowBytes / 4, ds = dst.RowBytes / 4;
            for (var y = 0; y < rect.Height; y++)
                new Span<uint>(sp + (rect.Top + y) * ss + rect.Left, rect.Width).CopyTo(new Span<uint>(dp + y * ds, rect.Width));
        }
        return dst;
    }

    public static SKBitmap Resize(SKBitmap src, int width, int height)
    {
        Require(src);
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (width == src.Width && height == src.Height) return src.Copy(SKColorType.Rgba8888) ?? src.Copy();
        var dst = NewBitmap(width, height);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(src, new SKRect(0, 0, src.Width, src.Height), new SKRect(0, 0, width, height), HighQuality, null);
        return dst;
    }

    /// <summary>Scales the image down so its longer edge is at most <paramref name="maxLongEdge"/>; never scales up.</summary>
    public static SKBitmap ResizeToFit(SKBitmap src, int maxLongEdge)
    {
        Require(src);
        if (maxLongEdge < 1) throw new ArgumentOutOfRangeException(nameof(maxLongEdge));
        int w = src.Width, h = src.Height, longEdge = Math.Max(w, h);
        if (longEdge <= maxLongEdge) return src.Copy(SKColorType.Rgba8888) ?? src.Copy();
        int nw, nh;
        if (w >= h)
        {
            nw = maxLongEdge;
            nh = Math.Max(1, (int)Math.Round((double)h * maxLongEdge / w, MidpointRounding.AwayFromZero));
        }
        else
        {
            nh = maxLongEdge;
            nw = Math.Max(1, (int)Math.Round((double)w * maxLongEdge / h, MidpointRounding.AwayFromZero));
        }
        return Resize(src, nw, nh);
    }

    /// <summary>Rotates by an arbitrary clockwise angle (in degrees) and grows the canvas to fit the result.</summary>
    public static SKBitmap RotateArbitrary(SKBitmap src, float degrees, SKColor background)
    {
        Require(src);
        var angle = degrees % 360f;
        if (angle < 0) angle += 360f;
        if (angle < 0.001f || 360f - angle < 0.001f) return src.Copy(SKColorType.Rgba8888) ?? src.Copy();
        if (MathF.Abs(angle - 90f) < 0.001f) return Rotate90(src, true);
        if (MathF.Abs(angle - 180f) < 0.001f) return Rotate180(src);
        if (MathF.Abs(angle - 270f) < 0.001f) return Rotate90(src, false);
        float rad = angle * MathF.PI / 180f;
        float c = MathF.Abs(MathF.Cos(rad)), s = MathF.Abs(MathF.Sin(rad));
        int nw = Math.Max(1, (int)MathF.Ceiling(src.Width * c + src.Height * s - 1e-3f));
        int nh = Math.Max(1, (int)MathF.Ceiling(src.Width * s + src.Height * c - 1e-3f));
        var dst = NewBitmap(nw, nh);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(background);
        canvas.Translate(nw / 2f, nh / 2f);
        canvas.RotateDegrees(angle);
        canvas.Translate(-src.Width / 2f, -src.Height / 2f);
        canvas.DrawBitmap(src, 0, 0, HighQuality, null);
        return dst;
    }

    private static SKBitmap NewBitmap(int width, int height) =>
        new(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));

    private static void Require(SKBitmap src)
    {
        if (src == null) throw new ArgumentNullException(nameof(src));
        if (src.Width < 1 || src.Height < 1) throw new ArgumentException("The image has no pixels.", nameof(src));
    }

    private static unsafe void CopyMapped(SKBitmap src, SKBitmap dst, Func<int, int, (int X, int Y)> map)
    {
        var sp = (uint*)src.GetPixels().ToPointer();
        var dp = (uint*)dst.GetPixels().ToPointer();
        int ss = src.RowBytes / 4, ds = dst.RowBytes / 4;
        for (var y = 0; y < src.Height; y++)
        {
            var row = sp + y * ss;
            for (var x = 0; x < src.Width; x++)
            {
                var (dx, dy) = map(x, y);
                dp[dy * ds + dx] = row[x];
            }
        }
    }
}
