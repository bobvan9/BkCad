using System.Drawing.Drawing2D;
using WColor = System.Windows.Media.Color;
using WGradientStop = System.Windows.Media.GradientStop;
using WLinearGradientBrush = System.Windows.Media.LinearGradientBrush;
using WPoint = System.Windows.Point;
using WRect = System.Windows.Rect;

namespace BkCad.App.Chrome;

internal static class AppIcon
{
    private const string IconResource = "BkCad.App.Resources.bkcad.ico";
    private static Icon? _small;

    public static Icon? Small
    {
        get
        {
            if (_small != null) return _small;
            try
            {
                using var s = typeof(AppIcon).Assembly.GetManifestResourceStream(IconResource);
                if (s != null) _small = new Icon(s, new Size(48, 48));
            }
            catch (Exception ex)
            {
                AppLog.Warn("App icon resource could not be loaded.", ex);
            }
            return _small;
        }
    }

    private static readonly WLinearGradientBrush TileBrush = MakeTileBrush();

    private static WLinearGradientBrush MakeTileBrush()
    {
        var b = new WLinearGradientBrush { StartPoint = new WPoint(0, 0), EndPoint = new WPoint(1, 1) };
        void Stop(double at, uint rgb) =>
            b.GradientStops.Add(new WGradientStop(WColor.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), at));
        Stop(0.00, 0x3798FF);
        Stop(0.12, 0x3192FF);
        Stop(0.50, 0x0C73FA);
        Stop(0.85, 0x0049C5);
        Stop(1.00, 0x0045C2);
        b.Freeze();
        return b;
    }

    /// <summary>Draws the BkCad logo as vectors: the blue tile with the gauge ring, set square,
    /// compass arm, pivot ring and cyan point, on the 256 grid of the brand artwork.</summary>
    public static void Draw(UiGraphics g, RectangleF box)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        var k = Math.Min(box.Width, box.Height) / 256f;
        if (k <= 0) return;
        var state = g.Save();
        g.TranslateTransform(box.X, box.Y);
        g.ScaleTransform(k, k);

        g.Context.DrawRoundedRectangle(TileBrush, null, new WRect(0, 0, 256, 256), 56, 56);

        var white = Color.White;
        // Fine strokes get a floor in CSS pixels so the mark stays legible at 22px in the title bar.
        float W(float units, float minCss) => Math.Max(units, minCss / k);

        // Gauge ring, cut at the baseline, with the right edge continuing down from the tangent.
        var ringState = g.Save();
        g.SetClip(new RectangleF(0, 0, 256, 207.4f));
        using (var pen = new Pen(white, W(2.5f, 0.55f)))
            g.DrawEllipse(pen, 127.5f - 108.8f, 138.5f - 108.8f, 217.6f, 217.6f);
        g.Restore(ringState);
        using (var pen = new Pen(white, W(2.5f, 0.55f)))
        {
            g.DrawLine(pen, 236.5f, 138.5f, 236.5f, 207.2f);
            g.DrawLine(pen, 180f, 207.2f, 236.5f, 207.2f);
        }

        // Baseline under the set square, the wide left arm and the right arm.
        using (var brush = new SolidBrush(white))
        {
            g.FillRectangle(brush, 55.5f, 204.9f, 125f, W(4.6f, 0.85f));
            g.FillPolygon(brush, new[]
            {
                new PointF(138.2f, 124.5f), new PointF(48f, 205f), new PointF(64.5f, 205f), new PointF(135.5f, 133f),
            });
            g.FillPolygon(brush, new[]
            {
                new PointF(137.5f, 124.5f), new PointF(180.5f, 206.8f), new PointF(173f, 206.8f), new PointF(135f, 133.5f),
            });
        }

        // Compass arm, pivot ring and the cut-out triangle inside the square.
        using (var pen = new Pen(white, W(2.3f, 0.5f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(pen, 50.5f, 198.5f, 126.5f, 105.8f);
        using (var pen = new Pen(white, W(5.3f, 0.95f)))
            g.DrawEllipse(pen, 47f - 11.35f, 209f - 11.35f, 22.7f, 22.7f);
        using (var tri = new GraphicsPath())
        using (var pen = new Pen(white, W(2f, 0.45f)) { LineJoin = LineJoin.Miter })
        {
            tri.AddLines(new[]
            {
                new PointF(128.8f, 166.5f), new PointF(141.5f, 184.8f), new PointF(107.5f, 184.8f),
            });
            tri.CloseFigure();
            g.DrawPath(pen, tri);
        }

        // Cyan point of the gauge.
        var dotR = Math.Max(5f, 0.7f / k);
        using (var brush = new SolidBrush(Color.FromArgb(0x12, 0xDC, 0xFF)))
            g.FillEllipse(brush, 188.5f - dotR, 138f - dotR, dotR * 2, dotR * 2);

        g.Restore(state);
    }
}
