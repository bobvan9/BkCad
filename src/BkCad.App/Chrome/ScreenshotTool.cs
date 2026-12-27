// Built-in lightweight region screenshot: it reuses the frozen-screen selection
// overlay from screenshot translate, copies the selected pixels to the clipboard
// and shows a short passive notice near the selection.

using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using BkCad.App.Paint;
using BkCad.App.Translate;
using BkCad.Editor;
using SkiaSharp;

namespace BkCad.App.Chrome;

internal static class ScreenshotTool
{
    private static bool _capturing;
    private static TranslateNoticeWindow? _notice;

    public static void Start()
    {
        if (_capturing) return;
        _capturing = true;
        _ = RunAsync();
    }

    private static async Task RunAsync()
    {
        try
        {
            CloseNotice();
            ScreenCapture? capture;
            try
            {
                capture = await ScreenCaptureOverlay.PickAsync(
                    Loc.T("Drag to select an area to capture. Esc or right-click to cancel."));
            }
            catch (Exception ex)
            {
                AppLog.Warn("Screenshot: screen capture failed.", ex);
                ShowNotice(Loc.F("Screen capture failed: {0}", ex.Message), error: true, anchor: null);
                return;
            }
            if (capture == null) return;
            try
            {
                CopyToClipboard(capture.Region);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Screenshot: copying the capture to the clipboard failed.", ex);
                ShowNotice(Loc.F("Could not copy the screenshot to the clipboard: {0}", ex.Message),
                    error: true, anchor: capture.ScreenRect);
                return;
            }
            finally
            {
                capture.Region.Dispose();
            }
            ShowNotice(Loc.T("Screenshot copied to clipboard."), error: false, anchor: capture.ScreenRect,
                autoClose: TimeSpan.FromSeconds(1.8), activate: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Screenshot failed.", ex);
        }
        finally
        {
            _capturing = false;
        }
    }

    internal static void CopyToClipboard(Bitmap image)
    {
        using var bitmap = ToSkBitmap(image);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                PaintClipboard.SetImage(bitmap);
                return;
            }
            catch (ExternalException) when (attempt < 4)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static SKBitmap ToSkBitmap(Bitmap source)
    {
        var width = source.Width;
        var height = source.Height;
        var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        try
        {
            var data = source.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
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
                source.UnlockBits(data);
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static void ShowNotice(string text, bool error, Rectangle? anchor,
        TimeSpan? autoClose = null, bool activate = true)
    {
        try
        {
            CloseNotice();
            var notice = new TranslateNoticeWindow(text, error, anchor, autoClose, activate, Loc.T("Screenshot"));
            _notice = notice;
            notice.Closed += (_, _) =>
            {
                if (ReferenceEquals(_notice, notice)) _notice = null;
            };
            notice.Show();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Screenshot: notice could not be shown.", ex);
        }
    }

    private static void CloseNotice()
    {
        var notice = _notice;
        _notice = null;
        if (notice is { IsClosed: false }) notice.Close();
    }
}
