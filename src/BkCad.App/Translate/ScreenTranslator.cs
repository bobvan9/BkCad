// Screenshot translate: tray menu / start page / global hotkey -> drag a
// screen region -> local OCR + cloud text translation (or Doubao vision for
// the doubao engine) -> in-place overlay on the selected region.

using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal static class ScreenTranslator
{
    private static bool _picking;
    private static bool _enabled = true;
    private static TranslateOverlayWindow? _overlay;
    private static TranslateNoticeWindow? _notice;
    private static CancellationTokenSource? _requestCts;

    /// <summary>The feature switch in Options > General (persisted in translate.txt).</summary>
    public static bool Enabled => _enabled;

    // The translate module switch in Options > General turns everything off
    // regardless of the feature switch above.
    private static bool ModuleOn => AppModules.IsEnabled(AppModule.Translate);

    /// <summary>Reads the saved switch state and applies it to the global shortcuts.</summary>
    public static void Load()
    {
        _enabled = AppStore.LoadTranslateEnabled();
        var active = _enabled && ModuleOn;
        ScreenTranslateHotkey.SetEnabled(active);
        TranslateWindowHotkey.SetEnabled(active);
    }

    /// <summary>
    /// Turns the feature on or off. When turning it on, returns false if the
    /// screenshot shortcut could not be registered (another application owns it).
    /// </summary>
    public static bool SetEnabled(bool enabled)
    {
        _enabled = enabled;
        AppStore.SaveTranslateEnabled(enabled);
        var active = enabled && ModuleOn;
        ScreenTranslateHotkey.SetEnabled(active);
        TranslateWindowHotkey.SetEnabled(active);
        return !active || (ScreenTranslateHotkey.CurrentAvailable && TranslateWindowHotkey.CurrentAvailable);
    }

    /// <summary>Entry point from the global shortcut: only while the feature switch is on.</summary>
    public static void StartFromHotkey()
    {
        if (!_enabled) return;
        Start();
    }

    /// <summary>Entry point from the translation window shortcut: only while the feature switch is on.</summary>
    public static void OpenWindowFromHotkey()
    {
        if (!_enabled) return;
        OnlineTranslateWindow.ShowWindow();
    }

    /// <summary>
    /// Entry point from the tray menu, the launch chooser and the options hotkey test.
    /// The launch page keeps working when the tray entry is switched off.
    /// </summary>
    public static void Start()
    {
        if (!ModuleOn || _picking) return;
        CloseNotice();
        if (string.IsNullOrEmpty(RoamService.Shared.AccessToken))
        {
            AppLog.Warn("Screenshot translate: not signed in to ERP; showing notice.");
            ShowNotice(Loc.T("Sign in to the ERP workspace with \"Remember me\" to use translation."), error: true, anchor: null);
            return;
        }
        _picking = true;
        _requestCts?.Cancel();
        var previous = _overlay;
        _overlay = null;
        var waitForRepaint = false;
        if (previous is { IsClosed: false })
        {
            // Close the previous overlay first so it is neither hidden under nor baked into
            // the new frozen snapshot; wait for the compositor to actually render a frame
            // without it before taking the snapshot.
            previous.Close();
            waitForRepaint = true;
        }
        _ = CaptureAsync(waitForRepaint);
    }

    private static Task WaitForRepaintAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendering(object? sender, EventArgs e)
        {
            System.Windows.Media.CompositionTarget.Rendering -= OnRendering;
            tcs.TrySetResult();
        }
        System.Windows.Media.CompositionTarget.Rendering += OnRendering;
        // Rendering can be suspended (for example minimised): do not wait forever for a frame.
        var fallback = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(150),
        };
        fallback.Tick += (_, _) =>
        {
            fallback.Stop();
            System.Windows.Media.CompositionTarget.Rendering -= OnRendering;
            tcs.TrySetResult();
        };
        fallback.Start();
        return tcs.Task;
    }

    private static async Task CaptureAsync(bool waitForRepaint)
    {
        if (waitForRepaint) await WaitForRepaintAsync();
        ScreenCapture? capture;
        try
        {
            capture = await ScreenCaptureOverlay.PickAsync();
        }
        catch (Exception ex)
        {
            _picking = false;
            AppLog.Warn("Screenshot translate: screen capture failed.", ex);
            ShowNotice(Loc.F("Screen capture failed: {0}", ex.Message), error: true, anchor: null);
            return;
        }
        _picking = false;
        if (capture == null) return;
        try
        {
            await TranslateCaptureAsync(capture);
        }
        catch (Exception ex)
        {
            if (capture.Region is { } region) region.Dispose();
            AppLog.Warn("Screenshot translate: failed before the result overlay was created.", ex);
            ShowNotice(ErrorText(ex), error: true, anchor: capture.ScreenRect);
        }
    }

    private static void ShowNotice(string text, bool error, Rectangle? anchor)
    {
        CloseNotice();
        var notice = new TranslateNoticeWindow(text, error, anchor);
        _notice = notice;
        notice.Closed += (_, _) =>
        {
            if (ReferenceEquals(_notice, notice)) _notice = null;
        };
        notice.Show();
    }

    private static void CloseNotice()
    {
        var notice = _notice;
        _notice = null;
        if (notice is { IsClosed: false }) notice.Close();
    }

    private static async Task TranslateCaptureAsync(ScreenCapture capture)
    {
        var region = capture.Region;
        var settings = AppStore.LoadTranslateSettings();
        TranslateOverlayWindow overlay;
        try
        {
            overlay = new TranslateOverlayWindow(region, capture.ScreenRect, settings.MinFontPt);
        }
        catch
        {
            region.Dispose();
            throw;
        }
        _overlay = overlay;
        overlay.SetWaitingService(TranslateEngines.ShortNameOf(settings.Engine));
        var cts = new CancellationTokenSource();
        _requestCts?.Cancel();
        _requestCts = cts;
        overlay.Closed += (_, _) =>
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
            if (ReferenceEquals(_requestCts, cts)) _requestCts = null;
            if (ReferenceEquals(_overlay, overlay)) _overlay = null;
        };
        overlay.Show();
        try
        {
            var blocks = await ScreenshotTranslateClient.TranslateAsync(
                region, settings.Engine, settings.Target, cts.Token,
                phase => overlay.PostProgress(phase));
            if (overlay.IsClosed || cts.IsCancellationRequested) return;
            var single = TranslateLayout.SingleBlock(blocks, region.Size);
            if (single == null)
            {
                overlay.ShowError(Loc.T("No text to translate was found. It may already be in the target language, or the text box is too small."));
                return;
            }
            overlay.SetResult(single.Translation);
        }
        catch (OperationCanceledException)
        {
            if (overlay.IsClosed || cts.IsCancellationRequested) return;
            overlay.ShowError(Loc.T("The request timed out."));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Screenshot translate failed after the overlay opened.", ex);
            if (overlay.IsClosed) return;
            overlay.ShowError(ErrorText(ex));
        }
    }

    internal static string ErrorText(Exception ex) => ex switch
    {
        TranslateApiException api => api.Message,
        OperationCanceledException => Loc.T("The request timed out."),
        HttpRequestException => Loc.T("Could not reach the translation service. Check the network connection."),
        _ => Loc.T("Translation failed."),
    };
}
