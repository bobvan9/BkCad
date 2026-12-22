// The "Close all" button pinned at the right edge of a module's tab strip.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal struct TabBarCloseAllButton
{
    public const string Label = "Close all";
    private const float Padding = 10f;
    private const float Margin = 6f;
    private const float Height = 22f;
    public RectangleF Rect;

    public void Layout(Font font, float barWidth, float barHeight)
    {
        var w = Math.Max(56f, ChromeStyle.Measure(null, Label, font).Width + Padding * 2);
        Rect = new RectangleF(Math.Max(0, barWidth - w - Margin), (barHeight - Height) / 2f, w, Height);
    }

    public bool Contains(PointF p) => Rect.Contains(p);

    public void Paint(UiGraphics g, Font font, bool hot, Color fill, Color hover, Color border, Color fg, Color hotFg)
    {
        ChromeStyle.Box(g, Rect, 4, hot ? hover : fill, border);
        ChromeStyle.Text(g, Label, font, hot ? hotFg : fg, Rect, StringAlignment.Center);
    }
}
