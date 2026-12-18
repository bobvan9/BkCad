// Ported from reference/everything/src/cad/src/editor/overlay.js (AGPL-3.0-only).
//
// The 2D layer over the drawing view for interaction feedback: cursor, snap
// markers, tracking lines, selection windows, grips, the coordinate system
// icon and dimension readouts. The editor hands over a state each time it
// wants it redrawn; the canvas renders the latest state above the scene.

using BkCad.App.Chrome;
using BkCad.Editor;
using SkiaSharp;

namespace BkCad.App;

public sealed class OverlayPainter : IOverlayPainter
{
    private OverlayState? _state;
    public bool Dark = true;

    private SKColor _cursor => Dark ? new(0xe8, 0xec, 0xf2) : new(0x20, 0x26, 0x2f);
    private static readonly SKColor Accent = new(0x4d, 0x8d, 0xff);
    private SKColor _snap => Dark ? new(0x4a, 0xde, 0x80) : new(0x0f, 0x8a, 0x3b);
    private SKColor _track => Dark ? new(0x4a, 0xde, 0x80, 0xcc) : new(0x0f, 0x8a, 0x3b, 0xd9);
    private static readonly SKColor GripHover = new(0xe0, 0x5a, 0xd8);
    private static readonly SKColor GripHot = new(0xef, 0x44, 0x44);
    private SKColor _windowFill => Dark ? new(0x4d, 0x8d, 0xff, 36) : new(0x1f, 0x6f, 0xeb, 26);
    private SKColor _windowStroke => Accent;
    private SKColor _crossFill => Dark ? new(0x4a, 0xde, 0x80, 31) : new(0x0f, 0x8a, 0x3b, 26);
    private SKColor _crossStroke => Dark ? new(0x4a, 0xde, 0x80) : new(0x0f, 0x8a, 0x3b);
    private SKColor _tipBg => Dark ? new(0x27, 0x2d, 0x37, 245) : new(0xff, 0xff, 0xff, 247);
    private SKColor _tipFg => Dark ? new(0xe5, 0xe9, 0xef) : new(0x1c, 0x22, 0x2b);
    private SKColor _tipBorder => Dark ? new(0x4a, 0x54, 0x62) : new(0xb8, 0xc0, 0xcb);
    private SKColor _axisX => Dark ? new(0xf8, 0x71, 0x71) : new(0xc9, 0x36, 0x36);
    private SKColor _axisY => Dark ? new(0x4a, 0xde, 0x80) : new(0x1e, 0x7f, 0x45);
    private SKColor _rubber => Dark ? new(0xe8, 0xec, 0xf2, 140) : new(0x20, 0x26, 0x2f, 140);

    private readonly SKTypeface _font = LoadFace(false);
    private readonly SKTypeface _bold = LoadFace(true);

    private static SKTypeface LoadFace(bool bold)
    {
        var path = bold ? UiFonts.BoldPath : UiFonts.RegularPath;
        if (path != null)
        {
            try
            {
                if (SKTypeface.FromFile(path) is { } face) return face;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Bundled overlay font could not be loaded; the installed family is used.", ex);
            }
        }
        return SKTypeface.FromFamilyName(UiFonts.FamilyName, bold ? SKFontStyle.Bold : SKFontStyle.Normal)
            ?? SKTypeface.Default;
    }

    private double _w, _h;

    public OverlayState? State => _state;

    /// <summary>The editor's request: remember the state; the canvas paints it on the next frame.</summary>
    public void Draw(OverlayState state) => _state = state;

    /// <summary>Paint the latest overlay state onto the device-pixel canvas (CSS pixel sizes).</summary>
    public void Render(SKCanvas canvas, double w, double h, double dpr)
    {
        _w = w;
        _h = h;
        var s = _state;
        if (s == null) return;
        canvas.Save();
        canvas.ResetMatrix();
        canvas.Scale((float)dpr);

        if (s.Ucs is { } ucs) Ucs(canvas, ucs.Sx, ucs.Sy);
        if (s.Window is { } win) Window(canvas, win);
        if (s.Rubber.Count > 0) Rubber(canvas, s.Rubber);
        if (s.Tracks.Count > 0) Tracks(canvas, s.Tracks);
        foreach (var p in s.TrackPoints) TrackPoint(canvas, p.Sx, p.Sy);
        if (s.Grips.Count > 0) Grips(canvas, s.Grips, s.GripSize > 0 ? s.GripSize : 5);
        foreach (var r in s.Readouts) Label(canvas, r.Sx, r.Sy, r.Text, r.Align ?? "center", 11);
        if (s.Snap is { } sn) SnapMarker(canvas, sn);
        if (s.Cursor is { } cur && s.CursorStyle != "none") Cursor(canvas, s, cur);
        if (s.Tooltip is { } tip)
        {
            var y = tip.Sy;
            foreach (var line in tip.Lines)
            {
                Label(canvas, tip.Sx, y, line, "left", 12);
                y += 22;
            }
        }
        canvas.Restore();
    }

    private void Cursor(SKCanvas canvas, OverlayState s, (double Sx, double Sy) cur)
    {
        var x = (float)(Math.Floor(cur.Sx + 0.5) + 0.5);
        var y = (float)(Math.Floor(cur.Sy + 0.5) + 0.5);
        var pb = s.Pickbox > 0 ? s.Pickbox : 4;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = _cursor,
        };
        if (s.CursorStyle is "cross" or "both")
        {
            var size = s.CrossSize > 0 ? s.CrossSize : 40;
            var gap = s.CursorStyle == "both" ? (float)pb : 0f;
            using var path = new SKPath();
            path.MoveTo(x - (float)size, y);
            path.LineTo(x - gap, y);
            path.MoveTo(x + gap, y);
            path.LineTo(x + (float)size, y);
            path.MoveTo(x, y - (float)size);
            path.LineTo(x, y - gap);
            path.MoveTo(x, y + gap);
            path.LineTo(x, y + (float)size);
            canvas.DrawPath(path, paint);
        }
        if (s.CursorStyle is "pick" or "both")
            canvas.DrawRect(new SKRect(x - (float)pb, y - (float)pb, x + (float)pb, y + (float)pb), paint);
    }

    private void SnapMarker(SKCanvas canvas, OverlaySnap sn)
    {
        var x = (float)sn.Sx;
        var y = (float)sn.Sy;
        const float r = 6;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2, Color = _snap,
        };
        using var path = new SKPath();
        switch (sn.Mode)
        {
            case "end":
                path.AddRect(new SKRect(x - r, y - r, x + r, y + r));
                break;
            case "mid":
                path.MoveTo(x, y - r - 1);
                path.LineTo(x + r + 1, y + r);
                path.LineTo(x - r - 1, y + r);
                path.Close();
                break;
            case "cen":
                path.AddCircle(x, y, r);
                break;
            case "gcen":
                path.AddCircle(x, y, r);
                path.MoveTo(x - r * 0.7f, y - r * 0.7f);
                path.LineTo(x + r * 0.7f, y + r * 0.7f);
                path.MoveTo(x + r * 0.7f, y - r * 0.7f);
                path.LineTo(x - r * 0.7f, y + r * 0.7f);
                break;
            case "node":
                path.AddCircle(x, y, r);
                path.MoveTo(x - r, y - r);
                path.LineTo(x + r, y + r);
                path.MoveTo(x + r, y - r);
                path.LineTo(x - r, y + r);
                break;
            case "quad":
                path.MoveTo(x, y - r - 1);
                path.LineTo(x + r + 1, y);
                path.LineTo(x, y + r + 1);
                path.LineTo(x - r - 1, y);
                path.Close();
                break;
            case "int":
                path.MoveTo(x - r, y - r);
                path.LineTo(x + r, y + r);
                path.MoveTo(x + r, y - r);
                path.LineTo(x - r, y + r);
                break;
            case "per":
                path.MoveTo(x - r, y - r);
                path.LineTo(x - r, y + r);
                path.LineTo(x + r, y + r);
                path.MoveTo(x - r, y);
                path.LineTo(x, y);
                path.LineTo(x, y + r);
                break;
            case "tan":
                path.AddCircle(x, y + 1, r - 1);
                path.MoveTo(x - r - 1, y - r + 1);
                path.LineTo(x + r + 1, y - r + 1);
                break;
            case "nea":
                path.MoveTo(x - r, y - r);
                path.LineTo(x + r, y - r);
                path.LineTo(x - r, y + r);
                path.LineTo(x + r, y + r);
                path.Close();
                break;
            case "ins":
                path.AddRect(new SKRect(x - r, y - r, x, y));
                path.AddRect(new SKRect(x, y, x + r, y + r));
                break;
            case "ext":
                path.MoveTo(x - r, y);
                path.LineTo(x + r, y);
                path.MoveTo(x - 2, y - 3);
                path.LineTo(x + 2, y - 3);
                break;
            case "grid":
                path.MoveTo(x - r, y);
                path.LineTo(x + r, y);
                path.MoveTo(x, y - r);
                path.LineTo(x, y + r);
                break;
            default:
                path.AddRect(new SKRect(x - r, y - r, x + r, y + r));
                break;
        }
        canvas.DrawPath(path, paint);
        if (sn.Label != null)
            // Above and to the right, clear of the cursor tooltip below it.
            Label(canvas, x + 14, y - 20, sn.Label, "left", 11);
    }

    private void Window(SKCanvas canvas, OverlayWindow w)
    {
        var x = (float)Math.Min(w.X1, w.X2);
        var y = (float)Math.Min(w.Y1, w.Y2);
        var wd = (float)Math.Abs(w.X2 - w.X1);
        var hd = (float)Math.Abs(w.Y2 - w.Y1);
        using var fill = new SKPaint
        {
            IsAntialias = false, Style = SKPaintStyle.Fill, Color = w.Crossing ? _crossFill : _windowFill,
        };
        canvas.DrawRect(new SKRect(x, y, x + wd, y + hd), fill);
        using var stroke = new SKPaint
        {
            IsAntialias = false,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            Color = w.Crossing ? _crossStroke : _windowStroke,
        };
        if (w.Crossing) stroke.PathEffect = SKPathEffect.CreateDash([5, 4], 0);
        var rx = (float)(Math.Round(x) + 0.5);
        var ry = (float)(Math.Round(y) + 0.5);
        canvas.DrawRect(new SKRect(rx, ry, rx + (float)Math.Round(wd), ry + (float)Math.Round(hd)), stroke);
    }

    private void Rubber(SKCanvas canvas, List<RubberSeg> segs)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            Color = _rubber,
            PathEffect = SKPathEffect.CreateDash([6, 4], 0),
        };
        using var path = new SKPath();
        foreach (var r in segs)
        {
            path.MoveTo((float)r.X1, (float)r.Y1);
            path.LineTo((float)r.X2, (float)r.Y2);
        }
        canvas.DrawPath(path, paint);
    }

    private void Tracks(SKCanvas canvas, List<TrackSeg> tracks)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            Color = _track,
            PathEffect = SKPathEffect.CreateDash([2, 4], 0),
        };
        using var path = new SKPath();
        foreach (var t in tracks)
        {
            path.MoveTo((float)t.X1, (float)t.Y1);
            path.LineTo((float)t.X2, (float)t.Y2);
        }
        canvas.DrawPath(path, paint);
    }

    private void TrackPoint(SKCanvas canvas, double sx, double sy)
    {
        var x = (float)sx;
        var y = (float)sy;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, Color = _snap,
        };
        using var path = new SKPath();
        path.MoveTo(x - 4, y);
        path.LineTo(x + 4, y);
        path.MoveTo(x, y - 4);
        path.LineTo(x, y + 4);
        canvas.DrawPath(path, paint);
    }

    private void Grips(SKCanvas canvas, List<OverlayGrip> grips, double size)
    {
        var g = (float)size;
        using var border = new SKPaint
        {
            IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = new SKColor(0, 0, 0, 115),
        };
        foreach (var p in grips)
        {
            using var fill = new SKPaint
            {
                IsAntialias = false,
                Style = SKPaintStyle.Fill,
                Color = p.State == "hot" ? GripHot : p.State == "hover" ? GripHover : Accent,
            };
            var x = (float)(Math.Round(p.Sx - g) + 0.5);
            var y = (float)(Math.Round(p.Sy - g) + 0.5);
            var rect = new SKRect(x, y, x + g * 2, y + g * 2);
            canvas.DrawRect(rect, fill);
            canvas.DrawRect(rect, border);
        }
    }

    private void Label(SKCanvas canvas, double x, double y, string text, string align, double size)
    {
        text = Loc.T(text);
        using var font = new SKFont(_font, (float)size);
        var w = font.MeasureText(text) + 10;
        const double h = 18;
        var lx = align == "center" ? x - w / 2 : align == "right" ? x - w : x;
        lx = Math.Max(2, Math.Min(_w - w - 2, lx));
        var ly = Math.Max(2, Math.Min(_h - h - 2, y - h / 2));
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = _tipBg };
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = _tipBorder,
        };
        var rect = new SKRect((float)(lx + 0.5), (float)(ly + 0.5), (float)(lx + 0.5 + w), (float)(ly + 0.5 + h));
        canvas.DrawRoundRect(rect, 3, 3, fill);
        canvas.DrawRoundRect(rect, 3, 3, stroke);
        using var fg = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = _tipFg };
        var metrics = font.Metrics;
        var baseline = (float)(ly + h / 2 + 1) - (metrics.Ascent + metrics.Descent) / 2;
        canvas.DrawText(text, (float)(lx + 5.5), baseline, font, fg);
    }

    private void Ucs(SKCanvas canvas, double sx, double sy)
    {
        const float l = 34;
        using var xPaint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = _axisX,
            StrokeCap = SKStrokeCap.Round,
        };
        using var path = new SKPath();
        path.MoveTo((float)sx, (float)sy);
        path.LineTo((float)sx + l, (float)sy);
        path.MoveTo((float)sx + l - 6, (float)sy - 4);
        path.LineTo((float)sx + l, (float)sy);
        path.LineTo((float)sx + l - 6, (float)sy + 4);
        canvas.DrawPath(path, xPaint);
        using var yPaint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = _axisY,
            StrokeCap = SKStrokeCap.Round,
        };
        using var ypath = new SKPath();
        ypath.MoveTo((float)sx, (float)sy);
        ypath.LineTo((float)sx, (float)sy - l);
        ypath.MoveTo((float)sx - 4, (float)sy - l + 6);
        ypath.LineTo((float)sx, (float)sy - l);
        ypath.LineTo((float)sx + 4, (float)sy - l + 6);
        canvas.DrawPath(ypath, yPaint);
        using var font = new SKFont(_bold, 10);
        using var xText = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = _axisX };
        using var yText = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = _axisY };
        var metrics = font.Metrics;
        var dy = -(metrics.Ascent + metrics.Descent) / 2;
        canvas.DrawText("X", (float)sx + l + 4, (float)sy + dy, font, xText);
        canvas.DrawText("Y", (float)sx - 3, (float)sy - l - 8 + dy, font, yText);
    }
}
