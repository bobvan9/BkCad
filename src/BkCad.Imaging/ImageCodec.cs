using SkiaSharp;

namespace BkCad.Imaging;

/// <summary>Decoding (with EXIF orientation applied) and encoding of images.</summary>
public static class ImageCodec
{
    /// <summary>Refuse images with more pixels than this (memory guard, 100 megapixels).</summary>
    public const long MaxPixels = 100_000_000;

    public static SKBitmap Decode(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        return Decode(stream);
    }

    public static SKBitmap Decode(string path)
    {
        using var stream = File.OpenRead(path);
        return Decode(stream);
    }

    public static SKBitmap Decode(Stream stream)
    {
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("The file is not a supported image.");
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0) throw new InvalidDataException("The image has no pixels.");
        if ((long)info.Width * info.Height > MaxPixels) throw new InvalidDataException("The image is too large.");
        var target = new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(target);
        try
        {
            var result = codec.GetPixels(target, bitmap.GetPixels());
            if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput)
                throw new InvalidDataException("The image could not be decoded.");
            var origin = codec.EncodedOrigin;
            if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default) return bitmap;
            var oriented = ApplyOrientation(bitmap, origin);
            bitmap.Dispose();
            return oriented;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static SKBitmap ApplyOrientation(SKBitmap src, SKEncodedOrigin origin)
    {
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = src.Width, h = src.Height;
        int nw = swap ? h : w, nh = swap ? w : h;
        var dst = new SKBitmap(new SKImageInfo(nw, nh, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        SKMatrix m = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        canvas.SetMatrix(m);
        canvas.DrawBitmap(src, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), null);
        return dst;
    }

    /// <summary>Encodes the bitmap. JPEG has no alpha channel, so transparent areas become white.</summary>
    public static byte[] Encode(SKBitmap bitmap, ImageFormat format, int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        if (format == ImageFormat.Jpeg)
        {
            using var flat = FlattenOnWhite(bitmap);
            using var image = SKImage.FromBitmap(flat);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
            return data.ToArray();
        }
        using (var image = SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(format == ImageFormat.Png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Webp, quality))
            return data.ToArray();
    }

    public static SKBitmap FlattenOnWhite(SKBitmap src)
    {
        var dst = new SKBitmap(new SKImageInfo(src.Width, src.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(src, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), null);
        return dst;
    }
}
