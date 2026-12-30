// Paint workspace status bar: picture size, zoom and pointer position.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Paint;

internal sealed class PaintStatusBar : Control
{
    public const float HeightCss = 26;
    private readonly PaintWorkspace _ws;

    public PaintStatusBar(PaintWorkspace ws)
    {
        _ws = ws;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
    }

    public void RefreshState() => Invalidate();

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        var theme = ModuleTheme.Ui(ModuleKind.Pic);
        var w = Width / s;
        using (var bg = new SolidBrush(theme.BgChrome)) g.FillRectangle(bg, 0, 0, w, HeightCss);
        using (var pen = new Pen(theme.Border)) g.DrawLine(pen, 0, 0.5f, w, 0.5f);
        var state = _ws.State;
        if (state == null) return;
        var font = ChromeStyle.Ui(11.5f);
        var size = _ws.HasPendingPaste ? _ws.PastePreviewBounds : new SkiaSharp.SKRectI(0, 0, state.Width, state.Height);
        var sizeText = Loc.F("{0} × {1} px", size.Width, size.Height);
        var zoomText = Loc.F("Zoom {0}", string.Format(CultureInfo.InvariantCulture, "{0:0}%", _ws.Canvas.Zoom * 100));
        var x = 10f;
        var w1 = ChromeStyle.Measure(g, sizeText, font).Width;
        ChromeStyle.Text(g, sizeText, font, theme.FgMuted, new RectangleF(x, 0, w1 + 2, HeightCss), StringAlignment.Near, ellipsis: false);
        x += w1 + 18;
        var w2 = ChromeStyle.Measure(g, zoomText, font).Width;
        ChromeStyle.Text(g, zoomText, font, theme.FgMuted, new RectangleF(x, 0, w2 + 2, HeightCss), StringAlignment.Near, ellipsis: false);
        var pointer = _ws.PointerText;
        if (pointer.Length > 0)
            ChromeStyle.Text(g, pointer, font, theme.FgMuted, new RectangleF(w - 240, 0, 230, HeightCss), StringAlignment.Far, ellipsis: false);
    }
}
