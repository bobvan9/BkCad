using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace BkCad.App.Ui;

internal static class BitmapConversion
{
    internal static SKBitmap ToSKBitmap(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        try
        {
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                var row = new byte[width * 4];
                var pixels = new byte[result.RowBytes * height];
                for (var y = 0; y < height; y++)
                {
                    var offset = data.Stride >= 0 ? y * data.Stride : (height - 1 - y) * -data.Stride;
                    Marshal.Copy(IntPtr.Add(data.Scan0, offset), row, 0, row.Length);
                    var rowStart = y * result.RowBytes;
                    for (var x = 0; x < width; x++)
                    {
                        var si = x * 4;
                        var di = rowStart + si;
                        pixels[di] = row[si + 2];
                        pixels[di + 1] = row[si + 1];
                        pixels[di + 2] = row[si];
                        pixels[di + 3] = 255;
                    }
                }
                Marshal.Copy(pixels, 0, result.GetPixels(), pixels.Length);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal static BitmapSource ToFrozenBitmapSource(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var pixels = new byte[width * height * 4];
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            var rowBytes = width * 4;
            var stride = data.Stride;
            for (var y = 0; y < height; y++)
            {
                var offset = stride >= 0 ? y * stride : (height - 1 - y) * -stride;
                var rowStart = y * rowBytes;
                Marshal.Copy(IntPtr.Add(data.Scan0, offset), pixels, rowStart, rowBytes);
                // GDI+ leaves the X byte unset; Pbgra32 needs an opaque alpha.
                for (var i = rowStart + 3; i < rowStart + rowBytes; i += 4) pixels[i] = 255;
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        source.Freeze();
        return source;
    }
}
