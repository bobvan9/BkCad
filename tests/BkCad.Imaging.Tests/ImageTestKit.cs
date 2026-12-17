using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.Imaging.Tests;

internal static class ImageTestKit
{
    public static SKBitmap Solid(int w, int h, SKColor c)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(c);
        return bmp;
    }

    /// <summary>Each pixel gets a unique opaque color derived from its coordinates.</summary>
    public static SKBitmap Pattern(int w, int h)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            bmp.SetPixel(x, y, new SKColor((byte)(10 + x * 7), (byte)(20 + y * 9), (byte)(x * 31 + y * 57), 255));
        return bmp;
    }

    public static byte[] Encode(SKBitmap bmp, ImageFormat format, int quality = 95) => ImageCodec.Encode(bmp, format, quality);
}
