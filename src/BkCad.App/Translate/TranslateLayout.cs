using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BkCad.App.Translate;

/// <summary>Pure layout helpers for the screenshot translation overlay (fit-to-selection font, wrapping, background sampling).</summary>
internal static class TranslateLayout
{
    public const int DefaultOverlayFontPt = 10;
    public const int MinOverlayFontPt = 6;
    public const int MaxOverlayFontPt = 72;

    public static int ClampOverlayFontPt(int fontPt) =>
        Math.Clamp(fontPt, MinOverlayFontPt, MaxOverlayFontPt);

    public static float OverlayFontPx(float fontPt, float dpiY) => fontPt * dpiY / 72f;

    public const float CoverInflate = 2f;

    public static bool IsNoOp(TranslateBlock block) =>
        string.Equals(block.Text.Trim(), block.Translation.Trim(), StringComparison.OrdinalIgnoreCase);

    public static bool IsDrawable(TranslateBlock block, Size image) => UndrawableReason(block, image).Length == 0;

    public static string UndrawableReason(TranslateBlock block, Size image)
    {
        var reasons = new List<string>();
        if (IsNoOp(block)) reasons.Add("译文同原文");
        var rect = block.ToPixelRect(image);
        if (rect.Width < 4f || rect.Height < 4f) reasons.Add($"框 {rect.Width:0.#}×{rect.Height:0.#}px");
        return string.Join("+", reasons);
    }

    public static string DescribeUndrawable(IReadOnlyList<TranslateBlock> blocks, Size image)
    {
        var parts = new List<string>(blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            var reason = UndrawableReason(blocks[i], image);
            parts.Add($"块{i + 1}：{(reason.Length == 0 ? "可画" : reason)}");
        }
        return string.Join("；", parts);
    }

    public static List<TranslateBlock> Drawable(IReadOnlyList<TranslateBlock> blocks, Size image)
    {
        var list = new List<TranslateBlock>();
        foreach (var block in blocks)
        {
            if (!IsDrawable(block, image)) continue;
            var duplicate = list.FindIndex(existing => IsDuplicateBlock(existing, block, image));
            if (duplicate >= 0)
            {
                if (PreferDuplicate(block, list[duplicate], image)) list[duplicate] = block;
                continue;
            }
            list.Add(block);
        }
        return list;
    }

    /// <summary>Merges every drawable block into one full-selection block; null when nothing is drawable.</summary>
    public static TranslateBlock? SingleBlock(IReadOnlyList<TranslateBlock> blocks, Size image)
    {
        var drawable = Drawable(blocks, image);
        var parts = new List<string>(drawable.Count);
        foreach (var block in drawable)
        {
            var translation = block.Translation.Trim();
            if (translation.Length > 0) parts.Add(translation);
        }
        if (parts.Count == 0) return null;
        return new TranslateBlock(0, 0, 1000, 1000, "", string.Join("\n", parts), null, 0f, false, null);
    }

    private static bool IsDuplicateBlock(TranslateBlock a, TranslateBlock b, Size image)
    {
        var ta = Compact(a.Translation);
        var tb = Compact(b.Translation);
        if (ta.Length == 0 || tb.Length == 0) return false;
        var shorter = Math.Min(ta.Length, tb.Length);
        var longer = Math.Max(ta.Length, tb.Length);
        if (shorter * 10 < longer * 6) return false;
        if (!ta.Contains(tb, StringComparison.Ordinal) && !tb.Contains(ta, StringComparison.Ordinal)) return false;
        var ra = a.ToPixelRect(image);
        var rb = b.ToPixelRect(image);
        var overlap = RectangleF.Intersect(ra, rb);
        if (overlap.Width <= 0 || overlap.Height <= 0) return false;
        var smaller = Math.Min(ra.Width * ra.Height, rb.Width * rb.Height);
        return smaller > 0 && overlap.Width * overlap.Height >= smaller * 0.08f;
    }

    private static bool PreferDuplicate(TranslateBlock candidate, TranslateBlock current, Size image)
    {
        var tc = Compact(candidate.Translation).Length;
        var te = Compact(current.Translation).Length;
        if (tc != te) return tc > te;
        var rc = candidate.ToPixelRect(image);
        var re = current.ToPixelRect(image);
        return rc.Width * rc.Height > re.Width * re.Height;
    }

    private static string Compact(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
            if (!char.IsWhiteSpace(ch)) builder.Append(ch);
        return builder.ToString();
    }

    public static Color? SampleBackground(Bitmap bitmap, Rectangle box)
    {
        var inner = Rectangle.Intersect(box, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        if (inner.Width <= 0 || inner.Height <= 0) return null;

        const int shift = 3;
        const int levels = 1 << (8 - shift);
        const int mask = (1 << shift) - 1;
        var bins = new int[levels * levels * levels];
        if (bitmap.PixelFormat == PixelFormat.Format32bppArgb)
        {
            var data = bitmap.LockBits(inner, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride > 0)
                {
                    var row = new byte[inner.Width * 4];
                    for (var y = 0; y < inner.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        for (var i = 0; i < row.Length; i += 4)
                        {
                            var r = row[i + 2] >> shift;
                            var g = row[i + 1] >> shift;
                            var b = row[i] >> shift;
                            bins[(r * levels + g) * levels + b]++;
                        }
                    }

                    var fastBestBin = 0;
                    for (var i = 1; i < bins.Length; i++)
                        if (bins[i] > bins[fastBestBin]) fastBestBin = i;

                    var fastExact = new int[1 << (3 * shift)];
                    for (var y = 0; y < inner.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        for (var i = 0; i < row.Length; i += 4)
                        {
                            var b = row[i];
                            var g = row[i + 1];
                            var r = row[i + 2];
                            if ((((r >> shift) * levels + (g >> shift)) * levels + (b >> shift)) == fastBestBin)
                                fastExact[((r & mask) << (2 * shift)) | ((g & mask) << shift) | (b & mask)]++;
                        }
                    }

                    var fastBestExact = 0;
                    for (var i = 1; i < fastExact.Length; i++)
                        if (fastExact[i] > fastExact[fastBestExact]) fastBestExact = i;

                    var fastR = fastBestBin / (levels * levels);
                    var fastG = (fastBestBin / levels) % levels;
                    var fastB = fastBestBin % levels;
                    return Color.FromArgb(
                        255,
                        (fastR << shift) | ((fastBestExact >> (2 * shift)) & mask),
                        (fastG << shift) | ((fastBestExact >> shift) & mask),
                        (fastB << shift) | (fastBestExact & mask));
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        for (var y = inner.Top; y < inner.Bottom; y++)
            for (var x = inner.Left; x < inner.Right; x++)
                bins[BinIndex(bitmap.GetPixel(x, y), shift, levels)]++;

        var bestBin = 0;
        for (var i = 1; i < bins.Length; i++)
            if (bins[i] > bins[bestBin]) bestBin = i;

        var exact = new int[1 << (3 * shift)];
        for (var y = inner.Top; y < inner.Bottom; y++)
        {
            for (var x = inner.Left; x < inner.Right; x++)
            {
                var color = bitmap.GetPixel(x, y);
                if (BinIndex(color, shift, levels) == bestBin)
                    exact[((color.R & mask) << (2 * shift)) | ((color.G & mask) << shift) | (color.B & mask)]++;
            }
        }

        var bestExact = 0;
        for (var i = 1; i < exact.Length; i++)
            if (exact[i] > exact[bestExact]) bestExact = i;

        var rHigh = bestBin / (levels * levels);
        var gHigh = (bestBin / levels) % levels;
        var bHigh = bestBin % levels;
        return Color.FromArgb(
            255,
            (rHigh << shift) | ((bestExact >> (2 * shift)) & mask),
            (gHigh << shift) | ((bestExact >> shift) & mask),
            (bHigh << shift) | (bestExact & mask));
    }

    private static int BinIndex(Color color, int shift, int levels) =>
        ((color.R >> shift) * levels + (color.G >> shift)) * levels + (color.B >> shift);

    public static Color ContrastColor(Color background) =>
        RelativeLuminance(background) >= 0.1791 ? Color.Black : Color.White;

    private static double RelativeLuminance(Color color)
    {
        static double Linear(byte value)
        {
            var s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private const int FitSearchCeilingPt = 2048;

    public static int FitOverlayFontPt(int minFontPt, Func<int, bool> overflowsAtPt)
    {
        var min = ClampOverlayFontPt(minFontPt);
        if (overflowsAtPt(min)) return min;
        var lo = min;
        var hi = Math.Min(FitSearchCeilingPt, min * 2);
        while (hi < FitSearchCeilingPt && !overflowsAtPt(hi))
        {
            lo = hi;
            hi = Math.Min(FitSearchCeilingPt, hi * 2);
        }
        if (!overflowsAtPt(hi)) return hi;
        while (lo < hi - 1)
        {
            var mid = lo + (hi - lo) / 2;
            if (overflowsAtPt(mid)) hi = mid;
            else lo = mid;
        }
        return lo;
    }

    internal sealed record WrappedText(IReadOnlyList<string> Lines, float LineHeight, float ContentHeight, bool Overflows);

    public static WrappedText WrapAtFont(
        string text, float width, float fontPx, float boxHeight,
        Func<string, float, SizeF> measure, Func<int, float>? widthForLine = null)
    {
        var lines = WrapLines(text, width, fontPx, measure, widthForLine);
        var lineHeight = Math.Max(1f, measure("国Ag", fontPx).Height);
        var contentHeight = lineHeight * lines.Count;
        return new WrappedText(lines, lineHeight, contentHeight, contentHeight > boxHeight + 0.5f);
    }

    public static RectangleF GrowToMinHeight(RectangleF box, float minHeight, RectangleF bounds)
    {
        var height = Math.Min(Math.Max(box.Height, minHeight), bounds.Height);
        if (height <= box.Height) return box;
        var top = Math.Clamp(box.Top - (height - box.Height) / 2f, bounds.Top, bounds.Bottom - height);
        return new RectangleF(box.X, top, box.Width, height);
    }

    public static float? WidthToFitAtFont(
        string text, RectangleF box, float maxWidth, float fontPx, Func<string, float, SizeF> measure)
    {
        if (maxWidth <= box.Width + 0.5f) return null;
        if (!WrapAtFont(text, box.Width, fontPx, box.Height, measure).Overflows) return null;
        if (WrapAtFont(text, maxWidth, fontPx, box.Height, measure).Overflows) return null;
        var lo = box.Width;
        var hi = maxWidth;
        for (var i = 0; i < 24 && hi - lo > 0.05f; i++)
        {
            var mid = (lo + hi) / 2f;
            if (WrapAtFont(text, mid, fontPx, box.Height, measure).Overflows) lo = mid;
            else hi = mid;
        }
        return hi;
    }

    public static List<string> WrapLines(
        string text, float maxWidth, float size,
        Func<string, float, SizeF> measure, Func<int, float>? widthForLine = null)
    {
        var lines = new List<string>();
        var paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        float LineWidth() => Math.Max(1f, widthForLine is null ? maxWidth : widthForLine(lines.Count));
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length == 0)
            {
                lines.Add("");
                continue;
            }
            var current = new System.Text.StringBuilder();
            foreach (var token in Tokenize(paragraph))
            {
                if (char.IsWhiteSpace(token[0]))
                {
                    if (current.Length > 0) current.Append(token);
                    continue;
                }
                if (measure(current.ToString() + token, size).Width <= LineWidth())
                {
                    current.Append(token);
                    continue;
                }
                if (current.Length > 0)
                {
                    lines.Add(current.ToString().TrimEnd());
                    current.Clear();
                }
                if (measure(token, size).Width <= LineWidth())
                {
                    current.Append(token);
                    continue;
                }
                foreach (var ch in token)
                {
                    if (current.Length > 0 && measure(current.ToString() + ch, size).Width > LineWidth())
                    {
                        lines.Add(current.ToString());
                        current.Clear();
                    }
                    current.Append(ch);
                }
            }
            lines.Add(current.ToString().TrimEnd());
        }
        return lines;
    }

    public static int BlockAt(IReadOnlyList<TranslateBlock> blocks, Size image, Point point)
    {
        for (var i = blocks.Count - 1; i >= 0; i--)
            if (blocks[i].ToPixelRect(image).Contains(point)) return i;
        return -1;
    }

    private static List<string> Tokenize(string paragraph)
    {
        var tokens = new List<string>();
        var latin = new System.Text.StringBuilder();
        foreach (var ch in paragraph)
        {
            if (char.IsWhiteSpace(ch))
            {
                FlushLatin(tokens, latin);
                tokens.Add(ch.ToString());
            }
            else if (IsBreakable(ch))
            {
                FlushLatin(tokens, latin);
                tokens.Add(ch.ToString());
            }
            else
            {
                latin.Append(ch);
            }
        }
        FlushLatin(tokens, latin);
        return tokens;
    }

    private static void FlushLatin(List<string> tokens, System.Text.StringBuilder latin)
    {
        if (latin.Length > 0)
        {
            tokens.Add(latin.ToString());
            latin.Clear();
        }
    }

    private static bool IsBreakable(char c) => c switch
    {
        >= '\u2E80' and <= '\u9FFF' => true,
        >= '\uAC00' and <= '\uD7AF' => true,
        >= '\uF900' and <= '\uFAFF' => true,
        >= '\uFF00' and <= '\uFFEF' => true,
        _ => false,
    };
}
