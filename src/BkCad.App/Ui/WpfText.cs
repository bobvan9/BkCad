using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using BkCad.App.Chrome;
using Color = System.Drawing.Color;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfBrush = System.Windows.Media.Brush;

namespace BkCad.App.Ui;

/// <summary>WPF text helpers turning System.Drawing.Font descriptors into WPF typefaces.</summary>
internal static class WpfText
{
    private static readonly Dictionary<(string, bool, bool), WpfFontFamily> Families = new();
    private static readonly Dictionary<(string, bool, bool), Typeface> Typefaces = new();
    private static readonly Dictionary<uint, SolidColorBrush> Brushes = new();

    public static double PxSize(Font font)
    {
        var unit = font.Unit;
        return unit == GraphicsUnit.Pixel ? font.Size : font.Size * 96.0 / 72.0;
    }

    private static WpfFontFamily Family(string name)
    {
        var key = (name, false, false);
        if (Families.TryGetValue(key, out var f)) return f;
        if (name == UiFonts.FamilyName && UiFonts.Folder is { } dir)
        {
            try
            {
                f = new WpfFontFamily(new Uri(dir + Path.DirectorySeparatorChar), "./#" + UiFonts.FamilyName);
                lock (Families) Families[key] = f;
                return f;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Bundled WPF font could not be loaded by path; falling back to the family name.", ex);
            }
        }
        try { f = new WpfFontFamily(name); }
        catch (Exception ex)
        {
            AppLog.Warn($"WPF font family '{name}' could not be created; using the UI family.", ex);
            f = new WpfFontFamily(ChromeStyle.UiFamily());
        }
        lock (Families) Families[key] = f;
        return f;
    }

    public static Typeface TypefaceFor(Font font)
    {
        var key = (font.Name, font.Bold, font.Italic);
        if (Typefaces.TryGetValue(key, out var t)) return t;
        t = new Typeface(Family(font.Name), font.Italic ? FontStyles.Italic : FontStyles.Normal,
            font.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        lock (Typefaces) Typefaces[key] = t;
        return t;
    }

    public static SolidColorBrush Brush(Color c)
    {
        var key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        lock (Brushes)
        {
            if (Brushes.TryGetValue(key, out var b)) return b;
            b = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));
            b.Freeze();
            if (Brushes.Count > 2048) Brushes.Clear();
            Brushes[key] = b;
            return b;
        }
    }

    /// <summary>Layout height of text wrapped to the given width (CSS pixels).</summary>
    public static double WrappedHeight(string text, Font font, double maxWidth, int maxLines = 64)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var ft = Make(text, font, Color.Black, 1.0, wrap: true, ellipsis: false, Math.Max(1, maxWidth), maxLines);
        return ft.Height;
    }

    /// <summary>Builds a FormattedText laid out as one line (or wrapped when wrap is set).</summary>
    public static FormattedText Make(string text, Font font, Color color, double pixelsPerDip,
        bool wrap, bool ellipsis, double maxWidth, int maxLines = 64)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
            TypefaceFor(font), PxSize(font), (WpfBrush)Brush(color), pixelsPerDip)
        {
            TextAlignment = TextAlignment.Left,
        };
        if (wrap)
        {
            ft.MaxTextWidth = Math.Max(1, maxWidth);
            ft.MaxLineCount = maxLines;
            ft.Trimming = ellipsis ? TextTrimming.CharacterEllipsis : TextTrimming.None;
        }
        else
        {
            ft.MaxLineCount = 1;
            ft.MaxTextWidth = maxWidth > 0 ? maxWidth : 1e6;
            ft.Trimming = ellipsis ? TextTrimming.CharacterEllipsis : TextTrimming.None;
        }
        return ft;
    }
}
