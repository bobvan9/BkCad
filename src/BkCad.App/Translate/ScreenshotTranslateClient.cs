using System.Drawing.Imaging;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal enum TranslateWaitPhase
{
    Recognizing,
    WaitingResponse,
    Receiving,
}

/// <summary>
/// Screenshot translation routing: Doubao vision uploads the selected crop to /Translate/Post/Screenshot;
/// the other engines run local OCR first and send only the recognized text to /Translate/Post/Translate.
/// </summary>
internal static class ScreenshotTranslateClient
{
    public const string DoubaoEngine = "doubao";

    public static bool IsVisionEngine(string? engine) =>
        string.Equals(engine?.Trim(), DoubaoEngine, StringComparison.OrdinalIgnoreCase);

    public static async Task<IReadOnlyList<TranslateBlock>> TranslateAsync(
        Bitmap crop,
        string? engine,
        string target,
        CancellationToken ct,
        Action<TranslateWaitPhase>? progress = null,
        Func<Bitmap, CancellationToken, Task<string>>? recognizer = null,
        ErpTranslateClient? client = null)
    {
        var api = client ?? ErpTranslateClient.Shared;
        if (IsVisionEngine(engine))
        {
            progress?.Invoke(TranslateWaitPhase.WaitingResponse);
            using var png = new MemoryStream();
            crop.Save(png, ImageFormat.Png);
            return await api.TranslateScreenshotAsync(png.ToArray(), target, ct).ConfigureAwait(false);
        }

        progress?.Invoke(TranslateWaitPhase.Recognizing);
        string recognized;
        try
        {
            recognized = await (recognizer ?? LocalOcrEngine.RecognizeAsync)(crop, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TranslateApiException("ocr_failed", Loc.F("Local OCR failed: {0}", ex.Message));
        }

        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(recognized))
            throw new TranslateApiException("no_text",
                Loc.T("No text was recognized. Select the text area again."));

        var selectedEngine = engine?.Trim().ToLowerInvariant();
        progress?.Invoke(TranslateWaitPhase.WaitingResponse);
        var text = await api.TranslateAsync(recognized, string.IsNullOrEmpty(selectedEngine) ? null : selectedEngine, target, ct)
            .ConfigureAwait(false);
        return [new TranslateBlock(0, 0, 1000, 1000, recognized, text.Translation, null, 0f, false, null)];
    }
}
