// Moves pixels between the picture workspace and the Windows clipboard: images are written as a
// WPF bitmap plus a PNG stream so other apps can paste them, and read from WPF's bitmap or
// PNG formats, falling back to image files copied in File Explorer.

using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.App.Paint;

internal static class PaintClipboard
{
    private static readonly string[] PngFormats = { "PNG", "image/png" };
    private const int ReadAttempts = 4;
    private const int ReadRetryDelayMs = 15;

    // Skia stores RGBA8888 premultiplied as AABBGGRR in a little-endian uint; WPF's Pbgra32 is AARRGGBB.
    private static uint SwapRedBlue(uint p) =>
        ((p & 0x000000FFu) << 16) | (p & 0x0000FF00u) | ((p >> 16) & 0x000000FFu) | (p & 0xFF000000u);

    public static void SetImage(SKBitmap bitmap) => SetImage(ToBitmapSource(bitmap));

    public static void SetImage(SKBitmap bitmap, string payload) => WriteImage(ToBitmapSource(bitmap), payload);

    public static void SetImage(BitmapSource source) => WriteImage(source, null);

    public static void SetPayload(string payload, string? text = null)
    {
        var data = new System.Windows.DataObject();
        data.SetData(AppClipboard.PayloadFormat, payload, false);
        if (!string.IsNullOrEmpty(text)) data.SetText(text);
        AppClipboard.WriteDataObject(data);
    }

    public static string ReadPayload() => AppClipboard.ReadPayload();

    private static void WriteImage(BitmapSource source, string? payload)
    {
        var data = new System.Windows.DataObject();
        data.SetData(System.Windows.DataFormats.Bitmap, source, true);
        var png = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(png);
        png.Position = 0;
        data.SetData("PNG", png, false);
        if (!string.IsNullOrEmpty(payload))
            data.SetData(AppClipboard.PayloadFormat, payload, false);
        try
        {
            AppClipboard.WriteDataObject(data);
        }
        catch
        {
            png.Dispose();
            throw;
        }
    }

    public static SKBitmap? ReadBitmap()
    {
        // Windows can briefly hand back an empty read right after the clipboard changes owner, so
        // keep the PNG and fallback lookups separate and retry each a few times before giving up.
        for (var attempt = 0; attempt < ReadAttempts; attempt++)
        {
            if (ReadPng(log: attempt + 1 == ReadAttempts) is { } png) return png;
            if (attempt + 1 < ReadAttempts) Thread.Sleep(ReadRetryDelayMs);
        }
        for (var attempt = 0; attempt < ReadAttempts; attempt++)
        {
            if (ReadWpfBitmap(log: attempt + 1 == ReadAttempts) is { } image) return image;
            if (attempt + 1 < ReadAttempts) Thread.Sleep(ReadRetryDelayMs);
        }
        return null;
    }

    private static SKBitmap? ReadPng(bool log)
    {
        // PNG keeps transparency (and is what screenshot tools leave).
        foreach (var format in PngFormats)
        {
            try
            {
                var value = Clipboard.GetData(format);
                if (DecodeData(value) is { } decoded) return decoded;
            }
            catch (Exception ex) when (IsClipboardError(ex) || IsDecodeError(ex))
            {
                if (log) AppLog.Warn($"PIC: clipboard format '{format}' could not be read.", ex);
            }
        }
        return null;
    }

    private static SKBitmap? ReadWpfBitmap(bool log)
    {
        // The WPF bitmap image is the fallback for apps that only put a DIB/Bitmap on the clipboard.
        try
        {
            var source = Clipboard.GetImageSource();
            if (source != null && FromBitmapSource(source) is { } fromImage) return fromImage;
        }
        catch (Exception ex) when (IsClipboardError(ex) || IsDecodeError(ex))
        {
            if (log) AppLog.Warn("PIC: clipboard image could not be read.", ex);
        }
        return null;
    }

    public static string[] ImageFiles()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var files = Clipboard.GetFileDropList().Where(ImageFile.IsSupported).ToArray();
                if (files.Length > 0 || attempt >= ReadAttempts - 1) return files;
            }
            catch (Exception ex) when (IsClipboardError(ex))
            {
                if (attempt >= ReadAttempts - 1)
                {
                    AppLog.Warn("PIC: clipboard file list could not be read.", ex);
                    return Array.Empty<string>();
                }
            }
            Thread.Sleep(ReadRetryDelayMs);
        }
    }

    private static bool IsClipboardError(Exception ex) => ex is ExternalException or ThreadStateException;

    private static bool IsDecodeError(Exception ex) =>
        ex is InvalidDataException or NotSupportedException or IOException or ArgumentException;

    private static SKBitmap? DecodeData(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case BitmapSource source:
                return FromBitmapSource(source);
            case byte[] bytes:
                return bytes.Length > 0 ? ImageCodec.Decode(bytes) : null;
            case Stream stream:
            {
                if (stream.CanSeek) stream.Position = 0;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return copy.Length > 0 ? ImageCodec.Decode(copy.ToArray()) : null;
            }
            default:
                return null;
        }
    }

    private static BitmapSource ToBitmapSource(SKBitmap src)
    {
        int w = src.Width, h = src.Height;
        var pixels = new byte[w * h * 4];
        unsafe
        {
            var sp = (uint*)src.GetPixels().ToPointer();
            var stride = src.RowBytes / 4;
            fixed (byte* dp0 = pixels)
            {
                var dp = (uint*)dp0;
                for (var y = 0; y < h; y++)
                {
                    var row = sp + y * stride;
                    var dst = dp + y * w;
                    for (var x = 0; x < w; x++) dst[x] = SwapRedBlue(row[x]);
                }
            }
        }
        var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        source.Freeze();
        return source;
    }

    private static SKBitmap? FromBitmapSource(BitmapSource source)
    {
        int w = source.PixelWidth, h = source.PixelHeight;
        if (w <= 0 || h <= 0 || (long)w * h > ImageCodec.MaxPixels) return null;
        var bgra = source.Format == PixelFormats.Pbgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var pixels = new byte[w * h * 4];
        bgra.CopyPixels(pixels, w * 4, 0);
        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        try
        {
            unsafe
            {
                var dp = (uint*)dst.GetPixels().ToPointer();
                var stride = dst.RowBytes / 4;
                fixed (byte* sp0 = pixels)
                {
                    var sp = (uint*)sp0;
                    for (var y = 0; y < h; y++)
                    {
                        var row = sp + y * w;
                        var dstRow = dp + y * stride;
                        for (var x = 0; x < w; x++) dstRow[x] = SwapRedBlue(row[x]);
                    }
                }
            }
        }
        catch
        {
            dst.Dispose();
            throw;
        }
        return dst;
    }
}
