using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BkCad.App.Ui;

internal static class BitmapConversion
{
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
