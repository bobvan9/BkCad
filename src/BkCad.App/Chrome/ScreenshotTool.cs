// Built-in lightweight region screenshot: it reuses the frozen-screen selection
// overlay from screenshot translate, copies the selected pixels to the clipboard
// and opens them as an editable picture in the PIC workspace.

using System.Drawing;
using System.Runtime.InteropServices;
using BkCad.App.Paint;
using BkCad.App.Translate;
using BkCad.App.Ui;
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
        AppLog.Info("Screenshot: requested.");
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
            AppLog.Info($"Screenshot: copying {capture.Region.Width}x{capture.Region.Height} to clipboard.");
            string? clipboardError = null;
            SKBitmap? picture;
            try
            {
                try
                {
                    CopyToClipboard(capture.Region);
                    AppLog.Info("Screenshot: copied to clipboard.");
                }
                catch (Exception ex)
                {
                    clipboardError = ex.Message;
                    AppLog.Warn("Screenshot: copying the capture to the clipboard failed.", ex);
                }
                picture = BitmapConversion.ToSKBitmap(capture.Region);
            }
            finally
            {
                capture.Region.Dispose();
            }

            var opened = false;
            if (AppWindows.Current is { } windows)
            {
                opened = windows.OpenScreenshot(picture);
            }
            else
            {
                picture.Dispose();
            }
            if (opened)
            {
                AppLog.Info("Screenshot: opened in PIC editor.");
                return;
            }
            if (clipboardError != null)
            {
                ShowNotice(Loc.F("Could not copy the screenshot to the clipboard: {0}", clipboardError),
                    error: true, anchor: capture.ScreenRect);
            }
            else
            {
                ShowNotice(Loc.T("Screenshot copied to clipboard."), error: false, anchor: capture.ScreenRect,
                    autoClose: TimeSpan.FromSeconds(1.8), activate: false);
            }
            AppLog.Info("Screenshot: completed.");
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
        var source = BitmapConversion.ToFrozenBitmapSource(image);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                PaintClipboard.SetImage(source);
                return;
            }
            catch (ExternalException) when (attempt < 4)
            {
                Thread.Sleep(20);
            }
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
            AppLog.Info("Screenshot: showing notice.");
            notice.Show();
            AppLog.Info("Screenshot: notice shown.");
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
