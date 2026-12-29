// A shared custom clipboard format lets BkCad's PDF and picture windows hand structured
// content to one another while still publishing plain text or a bitmap for other programs.

using System.Runtime.InteropServices;
using WpfClipboard = System.Windows.Clipboard;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDataObject = System.Windows.DataObject;

namespace BkCad.App;

internal static class AppClipboard
{
    public const string PayloadFormat = "BkCad.Clipboard";
    private const int ReadAttempts = 4;
    private const int WriteAttempts = 4;
    private const int RetryDelayMs = 15;

    public static void WritePayload(string? payload, string? text = null)
    {
        var data = new WpfDataObject();
        if (!string.IsNullOrEmpty(payload)) data.SetData(PayloadFormat, payload, false);
        if (!string.IsNullOrEmpty(text)) data.SetText(text);
        WriteDataObject(data);
    }

    public static void WriteDataObject(WpfDataObject data)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                WpfClipboard.SetDataObject(data, true);
                return;
            }
            catch (Exception ex) when (IsClipboardError(ex) && attempt < WriteAttempts - 1)
            {
                Thread.Sleep(RetryDelayMs);
            }
        }
    }

    public static (string Data, string Text) Read()
    {
        for (var attempt = 0; attempt < ReadAttempts; attempt++)
        {
            try
            {
                var data = WpfClipboard.GetDataObject();
                if (data == null)
                {
                    if (attempt + 1 < ReadAttempts)
                    {
                        Thread.Sleep(RetryDelayMs);
                        continue;
                    }
                    return ("", "");
                }
                var payload = data.GetDataPresent(PayloadFormat)
                    ? data.GetData(PayloadFormat) as string ?? ""
                    : "";
                var text = data.GetDataPresent(WpfDataFormats.UnicodeText)
                    ? data.GetData(WpfDataFormats.UnicodeText) as string ?? ""
                    : "";
                if (payload.Length > 0 || text.Length > 0 || attempt + 1 >= ReadAttempts)
                    return (payload, text);
            }
            catch (Exception ex) when (IsClipboardError(ex))
            {
                if (attempt + 1 >= ReadAttempts)
                {
                    AppLog.Warn("Clipboard could not be read.", ex);
                    return ("", "");
                }
            }
            Thread.Sleep(RetryDelayMs);
        }
        return ("", "");
    }

    public static string ReadPayload()
    {
        var (payload, _) = Read();
        return payload;
    }

    private static bool IsClipboardError(Exception ex) => ex is ExternalException or ThreadStateException;
}
