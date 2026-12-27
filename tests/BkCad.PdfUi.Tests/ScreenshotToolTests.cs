using System.Drawing;
using System.Drawing.Imaging;
using BkCad.App.Chrome;
using BkCad.App.Paint;
using BkCad.App.Translate;
using BkCad.App.Ui;
using SkiaSharp;

namespace BkCad.PdfUi.Tests;

public sealed class ScreenshotToolTests
{
    [Fact]
    public void CopyToClipboard_CopiesCapturePixelsInOrder()
    {
        UiHost.Run(() =>
        {
            using var capture = MakeCapture();
            ScreenshotTool.CopyToClipboard(capture);

            var formats = RetryClipboard(() => System.Windows.Clipboard.GetDataObject()?.GetFormats(false));
            Assert.NotNull(formats);
            Assert.Contains(System.Windows.DataFormats.Bitmap, formats!);
            Assert.Contains("PNG", formats!);

            using var read = PaintClipboard.ReadBitmap();
            Assert.NotNull(read);
            Assert.Equal(2, read!.Width);
            Assert.Equal(2, read.Height);
            Assert.Equal(new SKColor(0xE5, 0x39, 0x35), read.GetPixel(0, 0));
            Assert.Equal(new SKColor(0x43, 0xA0, 0x47), read.GetPixel(1, 0));
            Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), read.GetPixel(0, 1));
            Assert.Equal(new SKColor(0xFB, 0x8C, 0x00), read.GetPixel(1, 1));
        }, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void ToSKBitmap_CopiesCaptureAsOpaqueRgba()
    {
        using var capture = MakeCapture();
        using var bitmap = BitmapConversion.ToSKBitmap(capture);

        Assert.Equal(2, bitmap.Width);
        Assert.Equal(2, bitmap.Height);
        Assert.Equal(SKColorType.Rgba8888, bitmap.ColorType);
        Assert.Equal(SKAlphaType.Premul, bitmap.AlphaType);
        Assert.Equal(new SKColor(0xE5, 0x39, 0x35), bitmap.GetPixel(0, 0));
        Assert.Equal(new SKColor(0x43, 0xA0, 0x47), bitmap.GetPixel(1, 0));
        Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), bitmap.GetPixel(0, 1));
        Assert.Equal(new SKColor(0xFB, 0x8C, 0x00), bitmap.GetPixel(1, 1));
    }

    [Fact]
    public void SuccessNotice_RendersNeutralPassivePill()
    {
        UiHost.Run(() =>
        {
            var notice = new TranslateNoticeWindow("Screenshot copied to clipboard.", false,
                new Rectangle(100, 100, 200, 80), TimeSpan.FromSeconds(1.8), activate: false, title: "Screenshot");
            try
            {
                Assert.False(notice.ShowActivated);
                var w = (int)Math.Ceiling(notice.NoticeWidth);
                var h = (int)Math.Ceiling(notice.NoticeHeight);
                var visual = new System.Windows.Media.DrawingVisual();
                using (var dc = visual.RenderOpen()) notice.Draw(dc, w, h);
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(visual);
                var px = new byte[w * h * 4];
                bmp.CopyPixels(px, w * 4, 0);
                byte A(int x, int y) => px[(y * w + x) * 4 + 3];
                byte B(int x, int y) => px[(y * w + x) * 4 + 0];
                byte G(int x, int y) => px[(y * w + x) * 4 + 1];
                byte R(int x, int y) => px[(y * w + x) * 4 + 2];

                Assert.True(A(0, 0) < 64, $"corner should stay transparent, alpha={A(0, 0)}");
                var midY = h / 2;
                Assert.True(A(2, midY) > 200 && R(2, midY) > 240 && G(2, midY) > 240 && B(2, midY) > 240,
                    $"neutral background missing at (2,{midY})");
            }
            finally
            {
                notice.Close();
            }
        }, TimeSpan.FromSeconds(30));
    }

    private static Bitmap MakeCapture()
    {
        var bmp = new Bitmap(2, 2, PixelFormat.Format32bppRgb);
        bmp.SetPixel(0, 0, Color.FromArgb(0xE5, 0x39, 0x35));
        bmp.SetPixel(1, 0, Color.FromArgb(0x43, 0xA0, 0x47));
        bmp.SetPixel(0, 1, Color.FromArgb(0x1E, 0x88, 0xE5));
        bmp.SetPixel(1, 1, Color.FromArgb(0xFB, 0x8C, 0x00));
        return bmp;
    }

    private static T? RetryClipboard<T>(Func<T?> read) where T : class
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (read() is { } value) return value;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
            {
                if (attempt >= 40) throw;
            }
            if (attempt >= 40) return null;
            Thread.Sleep(20);
        }
    }
}
