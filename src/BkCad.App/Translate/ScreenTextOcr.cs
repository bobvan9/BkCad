// Windows built-in OCR (Windows.Media.Ocr) over a captured screen region.

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using BkCad.Editor;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace BkCad.App.Translate;

internal readonly record struct RecognizedWord(string Text, double X, double Y, double Width, double Height);

internal static class ScreenTextOcr
{
    private static readonly object Gate = new();
    private static OcrEngine? _engine;
    private static bool _tried;

    public static bool IsSupported => Engine() != null;

    public static OcrEngine? Engine()
    {
        lock (Gate)
        {
            if (_tried) return _engine;
            _tried = true;
            try { _engine = PickEngine(); }
            catch (Exception ex)
            {
                AppLog.Warn("Screen OCR engine could not be created.", ex);
                _engine = null;
            }
            return _engine;
        }
    }

    private static OcrEngine? PickEngine()
    {
        // Prefer the UI language's recognizer; the Chinese engine also reads Latin text.
        Language? zh = null, en = null;
        var others = new List<Language>();
        foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
        {
            var tag = lang.LanguageTag ?? "";
            if (zh == null && tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) zh = lang;
            else if (en == null && tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)) en = lang;
            else others.Add(lang);
        }
        var order = new List<Language?>();
        if (Loc.IsZh) { order.Add(zh); order.Add(en); }
        else { order.Add(en); order.Add(zh); }
        order.AddRange(others);
        foreach (var lang in order)
            if (lang != null && OcrEngine.TryCreateFromLanguage(lang) is { } engine) return engine;
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public static async Task<string> RecognizeAsync(Bitmap region)
    {
        var lines = await RecognizeWordLinesAsync(region).ConfigureAwait(false);
        var text = new List<string>(lines.Count);
        foreach (var words in lines)
        {
            var joined = JoinWords(words);
            if (joined.Length > 0) text.Add(joined);
        }
        return string.Join("\n", text);
    }

    internal static async Task<IReadOnlyList<IReadOnlyList<RecognizedWord>>> RecognizeWordLinesAsync(Bitmap region, double scale = 0)
    {
        var engine = Engine() ?? throw new InvalidOperationException(Loc.T("No Windows OCR language pack is installed."));
        var auto = region.Width * (long)region.Height <= 4_000_000 ? 2.0 : 1.0;
        using var prepared = Prepare(region, (int)Math.Min(int.MaxValue, OcrEngine.MaxImageDimension), scale > 0 ? scale : auto);
        var png = EncodePng(prepared);
        using var stream = new InMemoryRandomAccessStream();
        using (var output = stream.GetOutputStreamAt(0))
        using (var writer = new DataWriter(output))
        {
            writer.WriteBytes(png);
            await writer.StoreAsync();
        }
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var software = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(software);
        var lines = new List<IReadOnlyList<RecognizedWord>>();
        foreach (var line in result.Lines)
        {
            var words = new List<RecognizedWord>(line.Words.Count);
            foreach (var w in line.Words)
            {
                var r = w.BoundingRect;
                words.Add(new RecognizedWord(w.Text, r.X, r.Y, r.Width, r.Height));
            }
            if (words.Count == 0)
            {
                var fallback = line.Text?.Trim() ?? "";
                if (fallback.Length > 0) words.Add(new RecognizedWord(fallback, 0, 0, 0, 0));
            }
            lines.Add(words);
        }
        return lines;
    }

    private static Bitmap Prepare(Bitmap region, int maxDim, double scale)
    {
        // Small UI glyphs recognize better enlarged; keep huge selections as-is.
        var fit = Math.Min(1.0, Math.Min(maxDim / (region.Width * scale), maxDim / (region.Height * scale)));
        scale *= fit;
        var w = Math.Max(1, (int)Math.Round(region.Width * scale));
        var h = Math.Max(1, (int)Math.Round(region.Height * scale));
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        using var attrs = new ImageAttributes();
        attrs.SetWrapMode(WrapMode.TileFlipXY);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(region, new Rectangle(0, 0, w, h), 0, 0, region.Width, region.Height, GraphicsUnit.Pixel, attrs);
        return dst;
    }

    private static byte[] EncodePng(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>Rebuilds a line from OCR word boxes: gaps become spaces between Latin words, not between CJK glyphs.</summary>
    public static string JoinWords(IReadOnlyList<RecognizedWord> words)
    {
        var sb = new StringBuilder();
        var havePrev = false;
        RecognizedWord prev = default;
        foreach (var raw in words)
        {
            var text = raw.Text.Trim();
            if (text.Length == 0) continue;
            if (havePrev)
            {
                var gap = raw.X - (prev.X + prev.Width);
                var height = Math.Max(1, Math.Min(prev.Height, raw.Height));
                var last = prev.Text[^1];
                var first = text[0];
                var wide = IsWide(last) || IsWide(first);
                var space = wide
                    ? !IsCjkPunct(last) && !IsCjkPunct(first) && gap > height * 0.5
                    : gap > height * 0.15;
                if (space) sb.Append(' ');
            }
            sb.Append(text);
            prev = raw with { Text = text };
            havePrev = true;
        }
        return sb.ToString();
    }

    private static bool IsWide(char c) =>
        (c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFF00 && c <= 0xFFEF);

    private static bool IsCjkPunct(char c) =>
        (c >= 0x2010 && c <= 0x2027) || (c >= 0x3000 && c <= 0x303F) ||
        (c >= 0xFF00 && c <= 0xFF0F) || (c >= 0xFF1A && c <= 0xFF20) ||
        (c >= 0xFF3B && c <= 0xFF40) || (c >= 0xFF5B && c <= 0xFF65);
}
