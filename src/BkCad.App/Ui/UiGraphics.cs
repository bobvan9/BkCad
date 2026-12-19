using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WGeometry = System.Windows.Media.Geometry;
using Brush = System.Drawing.Brush;
using Color = System.Drawing.Color;
using Pen = System.Drawing.Pen;
using LinearGradientBrush = System.Drawing.Drawing2D.LinearGradientBrush;
using DashStyle = System.Drawing.Drawing2D.DashStyle;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using WPoint = System.Windows.Point;
using WRect = System.Windows.Rect;
using WBrush = System.Windows.Media.Brush;
using WPen = System.Windows.Media.Pen;

namespace BkCad.App.Ui;

public readonly struct GraphicsState
{
    public readonly int Pushes;
    public GraphicsState(int pushes) => Pushes = pushes;
}

/// <summary>
/// A DrawingContext adapter with the GDI+ drawing surface the custom chrome
/// was written against (CSS-pixel coordinates, Save/Restore, clips and
/// transforms). WPF performs the high-DPI scaling and ClearType text.
/// </summary>
public sealed class UiGraphics : IDisposable
{
    private readonly DrawingContext _dc;
    private readonly Stack<int> _clips = new();
    private int _pushes;
    private bool _disposed;

    public double PixelsPerDip { get; }
    public double SurfaceWidth { get; }
    public double SurfaceHeight { get; }

    public SmoothingMode SmoothingMode { get; set; } = SmoothingMode.AntiAlias;
    public TextRenderingHint TextRenderingHint { get; set; } = TextRenderingHint.AntiAlias;
    public PixelOffsetMode PixelOffsetMode { get; set; } = PixelOffsetMode.HighQuality;
    public InterpolationMode InterpolationMode { get; set; } = InterpolationMode.Default;
    public CompositingMode CompositingMode { get; set; } = CompositingMode.SourceOver;
    public CompositingQuality CompositingQuality { get; set; } = CompositingQuality.Default;
    public float DpiX => 96f;
    public float DpiY => 96f;

    public UiGraphics(DrawingContext dc, double surfaceWidth, double surfaceHeight, double pixelsPerDip)
    {
        _dc = dc;
        SurfaceWidth = surfaceWidth;
        SurfaceHeight = surfaceHeight;
        PixelsPerDip = pixelsPerDip;
    }

    public DrawingContext Context => _dc;

    // ---- solid fills -------------------------------------------------------

    public void Clear(Color color) =>
        _dc.DrawRectangle(WpfText.Brush(color), null, new WRect(0, 0, SurfaceWidth, SurfaceHeight));

    public void FillRectangle(Brush b, float x, float y, float w, float h)
    {
        if (w <= 0 || h <= 0) return;
        _dc.DrawRectangle(ToBrush(b), null, new WRect(x, y, w, h));
    }

    public void FillRectangle(Brush b, RectangleF r) => FillRectangle(b, r.X, r.Y, r.Width, r.Height);

    public void FillRectangle(Brush b, Rectangle r) => FillRectangle(b, r.X, r.Y, r.Width, r.Height);

    public void DrawRectangle(Pen p, float x, float y, float w, float h)
    {
        if (w <= 0 || h <= 0) return;
        _dc.DrawRectangle(null, ToPen(p), new WRect(x, y, w, h));
    }

    public void DrawRectangle(Pen p, RectangleF r) => DrawRectangle(p, r.X, r.Y, r.Width, r.Height);

    public void DrawRectangle(Pen p, Rectangle r) => DrawRectangle(p, r.X, r.Y, r.Width, r.Height);

    public void FillEllipse(Brush b, float x, float y, float w, float h)
    {
        if (w <= 0 || h <= 0) return;
        _dc.DrawEllipse(ToBrush(b), null, new WPoint(x + w / 2, y + h / 2), w / 2, h / 2);
    }

    public void FillEllipse(Brush b, RectangleF r) => FillEllipse(b, r.X, r.Y, r.Width, r.Height);

    public void DrawEllipse(Pen p, float x, float y, float w, float h)
    {
        if (w <= 0 || h <= 0) return;
        _dc.DrawEllipse(null, ToPen(p), new WPoint(x + w / 2, y + h / 2), w / 2, h / 2);
    }

    public void DrawEllipse(Pen p, RectangleF r) => DrawEllipse(p, r.X, r.Y, r.Width, r.Height);

    public void DrawLine(Pen p, float x1, float y1, float x2, float y2) =>
        _dc.DrawLine(ToPen(p), new WPoint(x1, y1), new WPoint(x2, y2));

    public void DrawLine(Pen p, PointF a, PointF b) => DrawLine(p, a.X, a.Y, b.X, b.Y);

    public void DrawLine(Pen p, Point a, Point b) => DrawLine(p, a.X, a.Y, b.X, b.Y);

    public void FillPath(Brush b, GraphicsPath path) =>
        _dc.DrawGeometry(ToBrush(b), null, ToGeometry(path));

    public void DrawPath(Pen p, GraphicsPath path) =>
        _dc.DrawGeometry(null, ToPen(p), ToGeometry(path));

    public void FillPolygon(Brush b, PointF[] points)
    {
        if (points.Length < 3) return;
        _dc.DrawGeometry(ToBrush(b), null, Polygon(points, true));
    }

    public void DrawPolygon(Pen p, PointF[] points)
    {
        if (points.Length < 2) return;
        _dc.DrawGeometry(null, ToPen(p), Polygon(points, false));
    }

    public void FillClosedCurve(Brush b, PointF[] points)
    {
        if (points.Length < 3) return;
        _dc.DrawGeometry(ToBrush(b), null, ClosedCurve(points));
    }

    public void DrawClosedCurve(Pen p, PointF[] points)
    {
        if (points.Length < 3) return;
        _dc.DrawGeometry(null, ToPen(p), ClosedCurve(points));
    }

    private static WGeometry Polygon(PointF[] pts, bool closed)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new WPoint(pts[0].X, pts[0].Y), closed, closed);
            for (var i = 1; i < pts.Length; i++) ctx.LineTo(new WPoint(pts[i].X, pts[i].Y), true, false);
        }
        geo.Freeze();
        return geo;
    }

    private static WGeometry ClosedCurve(PointF[] pts)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var n = pts.Length;
            ctx.BeginFigure(new WPoint(pts[0].X, pts[0].Y), true, true);
            // Cardinal spline through the points, matching GDI+'s closed curve closely.
            for (var i = 0; i < n; i++)
            {
                var p0 = pts[(i - 1 + n) % n];
                var p1 = pts[i];
                var p2 = pts[(i + 1) % n];
                var p3 = pts[(i + 2) % n];
                var c1 = new WPoint(p1.X + (p2.X - p0.X) / 6.0, p1.Y + (p2.Y - p0.Y) / 6.0);
                var c2 = new WPoint(p2.X - (p3.X - p1.X) / 6.0, p2.Y - (p3.Y - p1.Y) / 6.0);
                ctx.BezierTo(c1, c2, new WPoint(p2.X, p2.Y), true, false);
            }
        }
        geo.Freeze();
        return geo;
    }

    // ---- images ------------------------------------------------------------

    public void DrawImage(ImageSource img, RectangleF dest) =>
        _dc.DrawImage(img, new WRect(dest.X, dest.Y, dest.Width, dest.Height));

    public void DrawImage(ImageSource img, Rectangle dest) =>
        _dc.DrawImage(img, new WRect(dest.X, dest.Y, dest.Width, dest.Height));

    public void DrawImage(ImageSource img, float x, float y, float w, float h)
    {
        if (w <= 0 || h <= 0) return;
        _dc.DrawImage(img, new WRect(x, y, w, h));
    }

    public void DrawImageUnscaled(BitmapSource img, int x, int y) =>
        _dc.DrawImage(img, new WRect(x, y, img.PixelWidth * 96.0 / img.DpiX, img.PixelHeight * 96.0 / img.DpiY));

    public void DrawImage(System.Drawing.Image img, RectangleF dest)
    {
        if (System.Windows.Forms.UiImages.ToSource(img) is { } src) DrawImage(src, dest);
    }

    public void DrawImage(System.Drawing.Image img, Rectangle dest)
    {
        if (System.Windows.Forms.UiImages.ToSource(img) is { } src) DrawImage(src, dest);
    }

    public void DrawImage(System.Drawing.Image img, float x, float y, float w, float h)
    {
        if (System.Windows.Forms.UiImages.ToSource(img) is { } src) DrawImage(src, x, y, w, h);
    }

    public void DrawImageUnscaled(System.Drawing.Image img, int x, int y)
    {
        if (System.Windows.Forms.UiImages.ToSource(img) is { } src) DrawImageUnscaled(src, x, y);
    }

    public void DrawImageUnscaled(System.Drawing.Image img, float x, float y)
    {
        if (System.Windows.Forms.UiImages.ToSource(img) is { } src)
            _dc.DrawImage(src, new WRect(x, y, src.PixelWidth * 96.0 / src.DpiX, src.PixelHeight * 96.0 / src.DpiY));
    }

    // ---- text --------------------------------------------------------------

    public void DrawText(FormattedText ft, double x, double y) => _dc.DrawText(ft, new WPoint(x, y));

    // ---- state -------------------------------------------------------------

    public GraphicsState Save()
    {
        _clips.Push(-1);
        return new GraphicsState(_pushes);
    }

    public void Restore(GraphicsState state)
    {
        while (_pushes > state.Pushes && _pushes > 0)
        {
            _dc.Pop();
            _pushes--;
            while (_clips.Count > 0 && _clips.Peek() > _pushes) _clips.Pop();
        }
    }

    public void TranslateTransform(float dx, float dy)
    {
        _dc.PushTransform(new TranslateTransform(dx, dy));
        _pushes++;
    }

    public void ScaleTransform(float sx, float sy)
    {
        _dc.PushTransform(new ScaleTransform(sx, sy));
        _pushes++;
    }

    public void RotateTransform(float angle)
    {
        _dc.PushTransform(new RotateTransform(angle));
        _pushes++;
    }

    public void SetClip(RectangleF r)
    {
        var rect = new WRect(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));
        _dc.PushClip(new RectangleGeometry(rect));
        _pushes++;
        _clips.Push(_pushes);
    }

    public void SetClip(Rectangle r) => SetClip(new RectangleF(r.X, r.Y, r.Width, r.Height));

    public void SetClip(float x, float y, float w, float h) => SetClip(new RectangleF(x, y, w, h));

    public void SetClip(GraphicsPath path)
    {
        _dc.PushClip(ToGeometry(path));
        _pushes++;
        _clips.Push(_pushes);
    }

    public void SetClip(RectangleF r, CombineMode mode)
    {
        if (mode == CombineMode.Replace) ResetClip();
        SetClip(r);
    }

    public void SetClip(Rectangle r, CombineMode mode)
    {
        if (mode == CombineMode.Replace) ResetClip();
        SetClip(r);
    }

    public void SetClip(GraphicsPath path, CombineMode mode)
    {
        if (mode == CombineMode.Replace) ResetClip();
        SetClip(path);
    }

    /// <summary>Clears the clip pushed since the last Save (GDI+ ResetClip, without queued transforms).</summary>
    public void ResetClip()
    {
        while (_clips.Count > 0 && _clips.Peek() >= 0)
        {
            var at = _clips.Pop();
            while (_pushes >= at && _pushes > 0)
            {
                _dc.Pop();
                _pushes--;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        while (_pushes > 0)
        {
            _dc.Pop();
            _pushes--;
        }
        _clips.Clear();
    }

    // ---- conversion --------------------------------------------------------

    private static readonly ConditionalWeakTable<GraphicsPath, WGeometry> Geometries = new();
    private static readonly Dictionary<uint, SolidColorBrush> BrushCache = new();

    public static SolidColorBrush ToBrush(Color c)
    {
        var key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        lock (BrushCache)
        {
            if (BrushCache.TryGetValue(key, out var b)) return b;
            b = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));
            b.Freeze();
            if (BrushCache.Count > 4096) BrushCache.Clear();
            BrushCache[key] = b;
            return b;
        }
    }

    private static WBrush ToBrush(Brush b)
    {
        if (b is SolidBrush sb) return ToBrush(sb.Color);
        if (b is LinearGradientBrush lg)
        {
            var w = Math.Max(1, lg.Rectangle.Width);
            var h = Math.Max(1, lg.Rectangle.Height);
            var g = new System.Windows.Media.LinearGradientBrush
            {
                StartPoint = new WPoint(lg.Rectangle.X / w, lg.Rectangle.Y / h),
                EndPoint = new WPoint((lg.Rectangle.X + w) / w, (lg.Rectangle.Y + h) / h),
            };
            foreach (var stop in lg.LinearColors)
                g.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(stop.A, stop.R, stop.G, stop.B),
                    g.GradientStops.Count));
            g.Freeze();
            return g;
        }
        return WpfText.Brush(Color.Transparent);
    }

    private static WPen ToPen(Pen p)
    {
        var wpf = new WPen(ToBrush(p.Brush), Math.Max(1e-4, p.Width));
        wpf.StartLineCap = ToCap(p.StartCap);
        wpf.EndLineCap = ToCap(p.EndCap);
        wpf.DashCap = p.DashCap == DashCap.Round ? PenLineCap.Round : p.DashCap == DashCap.Flat ? PenLineCap.Flat : PenLineCap.Square;
        wpf.LineJoin = p.LineJoin switch
        {
            LineJoin.Round => PenLineJoin.Round,
            LineJoin.Bevel => PenLineJoin.Bevel,
            _ => PenLineJoin.Miter,
        };
        wpf.MiterLimit = p.MiterLimit;
        switch (p.DashStyle)
        {
            case DashStyle.Custom when p.DashPattern is { Length: > 0 }:
                wpf.DashStyle = new System.Windows.Media.DashStyle(p.DashPattern.Select(v => (double)Math.Max(0.01f, v)), 0);
                break;
            case DashStyle.Dash:
                wpf.DashStyle = new System.Windows.Media.DashStyle(new double[] { 3, 1 }, 0);
                break;
            case DashStyle.Dot:
                wpf.DashStyle = new System.Windows.Media.DashStyle(new double[] { 1, 1 }, 0);
                break;
            case DashStyle.DashDot:
                wpf.DashStyle = new System.Windows.Media.DashStyle(new double[] { 3, 1, 1, 1 }, 0);
                break;
            case DashStyle.DashDotDot:
                wpf.DashStyle = new System.Windows.Media.DashStyle(new double[] { 3, 1, 1, 1, 1, 1 }, 0);
                break;
        }
        wpf.Freeze();
        return wpf;
    }

    private static PenLineCap ToCap(LineCap c) => c switch
    {
        LineCap.Round => PenLineCap.Round,
        LineCap.Square => PenLineCap.Square,
        LineCap.Flat => PenLineCap.Flat,
        LineCap.Triangle => PenLineCap.Triangle,
        _ => PenLineCap.Flat,
    };

    private static WGeometry ToGeometry(GraphicsPath path)
    {
        if (Geometries.TryGetValue(path, out var cached)) return cached;
        var geo = BuildGeometry(path);
        Geometries.AddOrUpdate(path, geo);
        return geo;
    }

    private static WGeometry BuildGeometry(GraphicsPath path)
    {
        var pts = path.PathPoints;
        var types = path.PathTypes;
        var geo = new StreamGeometry { FillRule = path.FillMode == FillMode.Alternate ? FillRule.EvenOdd : FillRule.Nonzero };
        using (var ctx = geo.Open())
        {
            var i = 0;
            while (i < pts.Length)
            {
                if ((types[i] & 7) != 0) { i++; continue; }
                // Find the end of this figure to know whether it is closed. GDI+ marks the
                // last point of the figure (the end point of the last curve) with 0x80, so a
                // Bezier step must look at all three of its points.
                var end = i + 1;
                var closed = (types[i] & 0x80) != 0;
                while (end < pts.Length && (types[end] & 7) != 0)
                {
                    var t = types[end] & 7;
                    var step = t == 3 ? 3 : 1;
                    for (var j = 0; j < step && end + j < pts.Length; j++)
                        if ((types[end + j] & 0x80) != 0) closed = true;
                    end += step;
                }
                ctx.BeginFigure(new WPoint(pts[i].X, pts[i].Y), true, closed);
                var k = i + 1;
                while (k < end && k < pts.Length)
                {
                    var t = types[k] & 7;
                    if (t == 1)
                    {
                        ctx.LineTo(new WPoint(pts[k].X, pts[k].Y), true, false);
                        k++;
                    }
                    else if (t == 3 && k + 2 < end)
                    {
                        ctx.BezierTo(new WPoint(pts[k].X, pts[k].Y), new WPoint(pts[k + 1].X, pts[k + 1].Y),
                            new WPoint(pts[k + 2].X, pts[k + 2].Y), true, false);
                        k += 3;
                    }
                    else k++;
                }
                i = end;
            }
        }
        geo.Freeze();
        return geo;
    }
}
