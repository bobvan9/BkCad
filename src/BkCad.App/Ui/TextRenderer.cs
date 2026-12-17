using BkCad.App.Ui;

namespace System.Windows.Forms
{
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;
using Color = System.Drawing.Color;
using Font = System.Drawing.Font;
using FontFamily = System.Drawing.FontFamily;
using Image = System.Drawing.Image;
using Brush = System.Drawing.Brush;
using SolidBrush = System.Drawing.SolidBrush;
using Pen = System.Drawing.Pen;
using ContentAlignment = System.Drawing.ContentAlignment;
[Flags]
public enum TextFormatFlags
{
    Default = 0,
    Left = 0,
    Top = 0,
    HorizontalCenter = 1,
    Right = 2,
    VerticalCenter = 4,
    Bottom = 8,
    WordBreak = 16,
    SingleLine = 32,
    ExpandTabs = 64,
    NoPadding = 128,
    NoPrefix = 2048,
    PathEllipsis = 0x4000,
    EndEllipsis = 0x8000,
}

/// <summary>Text drawing/measuring with the WinForms TextRenderer surface, on top of UiGraphics.</summary>
public static class TextRenderer
{
    public static void DrawText(UiGraphics g, string text, Font font, Point pt, Color color) =>
        DrawText(g, text, font, pt, color, TextFormatFlags.Default);

    public static void DrawText(UiGraphics g, string text, Font font, Point pt, Color color, TextFormatFlags flags)
    {
        var ft = WpfText.Make(text ?? "", font, color, g.PixelsPerDip, false,
            (flags & TextFormatFlags.EndEllipsis) != 0, 0);
        var y = (double)pt.Y;
        if ((flags & TextFormatFlags.VerticalCenter) != 0) y = pt.Y + (font.Height - ft.Height) / 2;
        g.DrawText(ft, pt.X, y);
    }

    public static void DrawText(UiGraphics g, string text, Font font, Rectangle bounds, Color color) =>
        DrawText(g, text, font, bounds, color, TextFormatFlags.Default);

    public static void DrawText(UiGraphics g, string text, Font font, Rectangle bounds, Color color, TextFormatFlags flags)
    {
        var wrap = (flags & TextFormatFlags.WordBreak) != 0;
        var ft = WpfText.Make(text ?? "", font, color, g.PixelsPerDip, wrap,
            (flags & TextFormatFlags.EndEllipsis) != 0, bounds.Width);
        var y = (double)bounds.Y;
        if ((flags & TextFormatFlags.VerticalCenter) != 0) y = bounds.Y + (bounds.Height - ft.Height) / 2;
        g.DrawText(ft, bounds.X, y);
    }

    public static Size MeasureText(UiGraphics g, string text, Font font, Size proposed, TextFormatFlags flags)
    {
        var ft = WpfText.Make(text ?? "", font, Color.Black, 1.0, false, false, 0);
        return new Size((int)Math.Ceiling(ft.WidthIncludingTrailingWhitespace), (int)Math.Ceiling(ft.Height));
    }

    public static Size MeasureText(string text, Font font) => MeasureText(null!, text, font, Size.Empty, TextFormatFlags.Default);

    public static Size MeasureText(string text, Font font, TextFormatFlags flags) => MeasureText(null!, text, font, Size.Empty, flags);
}
}
