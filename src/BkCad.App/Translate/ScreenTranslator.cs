// Screenshot translate: tray menu / start page / global hotkey -> drag a
// screen region -> Windows OCR -> Edge translate -> floating result panel.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal static class ScreenTranslator
{
    private static bool _busy;
    private static bool _enabled = true;

    /// <summary>The feature switch behind the tray menu's check item (persisted in translate.txt).</summary>
    public static bool Enabled => _enabled;

    /// <summary>Reads the saved switch state and applies it to the global shortcut.</summary>
    public static void Load()
    {
        _enabled = AppStore.LoadTranslateEnabled();
        ScreenTranslateHotkey.SetEnabled(_enabled);
    }

    /// <summary>
    /// Turns the feature on or off. When turning it on, returns false if the
    /// shortcut could not be registered (another application owns it).
    /// </summary>
    public static bool SetEnabled(bool enabled)
    {
        _enabled = enabled;
        AppStore.SaveTranslateEnabled(enabled);
        ScreenTranslateHotkey.SetEnabled(enabled);
        return !enabled || ScreenTranslateHotkey.CurrentAvailable;
    }

    /// <summary>Entry point from the tray menu, the launch chooser and the global hotkey.</summary>
    public static void Start()
    {
        if (!_enabled || _busy) return;
        _busy = true;
        _ = RunAsync();
    }

    private static async Task RunAsync()
    {
        try
        {
            var capture = await ScreenCaptureOverlay.PickAsync();
            if (capture == null) return;
            using var region = capture.Region;

            var panel = new TranslatePanel(capture.ScreenRect);
            panel.SetBusy("Recognizing text...");
            panel.Show();

            string original;
            try
            {
                original = (await Task.Run(() => ScreenTextOcr.RecognizeAsync(region))).Trim();
            }
            catch (Exception ex)
            {
                panel.ShowError(ex is InvalidOperationException ? ex.Message : Loc.T("Text recognition failed."));
                return;
            }
            if (original.Length == 0)
            {
                panel.ShowError(Loc.T("No text was recognized. Try selecting the text again."));
                return;
            }
            panel.SetOriginal(original);
            panel.RetryRequested = () => _ = TranslateIntoAsync(panel, original);
            await TranslateIntoAsync(panel, original);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ErrorText(ex), "BkCad", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _busy = false;
        }
    }

    private static async Task TranslateIntoAsync(TranslatePanel panel, string original)
    {
        panel.SetBusy("Translating...");
        try
        {
            var result = await BingTranslateClient.TranslateAsync(original);
            if (panel.IsDisposed) return;
            panel.SetResult(DirectionLabel(result), result.Text);
        }
        catch (Exception ex)
        {
            if (panel.IsDisposed) return;
            panel.ShowError(ErrorText(ex));
        }
    }

    internal static string DirectionLabel(TranslationResult result)
    {
        var src = result.SourceLanguage;
        if (src.Length == 0) return "";
        var from = BingTranslateClient.IsChineseLanguage(src) ? "中文"
            : src.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "English"
            : src;
        var to = result.TargetLanguage == "en" ? "English" : "中文";
        return $"{from} → {to}";
    }

    internal static string ErrorText(Exception ex) => ex switch
    {
        OperationCanceledException => Loc.T("The request timed out."),
        HttpRequestException => Loc.T("Could not reach the translation service. Check the network connection."),
        _ => Loc.T("Translation failed."),
    };
}
