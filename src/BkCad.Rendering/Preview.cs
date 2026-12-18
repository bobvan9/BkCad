// Ported from reference/everything/src/cad/src/ui/preview.js (AGPL-3.0-only):
// small Skia previews of entity lists (block thumbnails) drawn through the
// same display-list pipeline as the main view.

using BkCad.Core;
using BkCad.Geometry;
using SkiaSharp;

namespace BkCad.Rendering;

public static class Preview
{
    /// <summary>Emit entities for a preview pass (the reference's makeContext + CanvasSink).</summary>
    public static List<DisplayItem> Record(Drawing drawing, IReadOnlyList<Entity> entities, double tol,
        double pointSize, double[]? view = null)
    {
        var ctx = new EmitContext
        {
            Drawing = drawing,
            Fg = new Rgb(128, 128, 128),
            Tol = tol,
            PointSize = pointSize,
            View = view ?? [-1e6, -1e6, 1e6, 1e6],
            Ltscale = drawing.Header.Ltscale != 0 ? drawing.Header.Ltscale : 1,
            Plot = true,
            Patterns = true,
            IgnoreVisibility = true,
        };
        var sink = new RecordingSink();
        foreach (var e in entities)
        {
            try
            {
                Emit.EmitEntity(e, sink, ctx);
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Preview entity {e.Type} #{e.Id} failed", err);
            }
        }
        return sink.Items;
    }

    /// <summary>Bounds of what the preview will draw, or null (the reference's BoundsSink pass).</summary>
    public static double[]? BoundsOf(Drawing drawing, IReadOnlyList<Entity> entities)
    {
        var items = Record(drawing, entities, 1e-3, 0);
        return Display.RecordedBounds(items);
    }

    /// <summary>Draw entities fitted with a margin; `fg` is the color for index 7.</summary>
    public static void Draw(SKCanvas canvas, Drawing drawing, IReadOnlyList<Entity> entities, double w, double h,
        Rgb fg, double[]? bounds = null, double margin = 6, double lineWidth = 1)
    {
        var b = bounds ?? BoundsOf(drawing, entities);
        if (b == null) return;
        var bw = Math.Max(b[2] - b[0], 1e-9);
        var bh = Math.Max(b[3] - b[1], 1e-9);
        var s = Math.Min((w - margin * 2) / bw, (h - margin * 2) / bh);
        var tx = w / 2 - (b[0] + b[2]) / 2 * s;
        var ty = h / 2 + (b[1] + b[3]) / 2 * s;
        // Previews show patterns as patterns (as on paper), never as a density tint.
        var items = Record(drawing, entities, 0.5 / s, 3 / s, b);
        DrawItems(canvas, items, s, tx, ty, fg, lineWidth);
    }

    public static void DrawItems(SKCanvas canvas, IReadOnlyList<DisplayItem> items, double s, double tx, double ty,
        Rgb fg, double lineWidth = 1)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            StrokeWidth = (float)lineWidth,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
        };
        foreach (var it in items)
        {
            switch (it)
            {
                case LineItem li:
                {
                    paint.Color = ColorOf(li.Style, fg);
                    // Points and zero-length dashes (pattern dots) draw as one-pixel squares.
                    if (li.Pts.Length == 2 ||
                        (li.Pts.Length == 4 && li.Pts[0] == li.Pts[2] && li.Pts[1] == li.Pts[3]))
                    {
                        var x = (float)(li.Pts[0] * s + tx);
                        var y = (float)(-li.Pts[1] * s + ty);
                        paint.Style = SKPaintStyle.Fill;
                        canvas.DrawRect(x - 0.5f, y - 0.5f, 1, 1, paint);
                    }
                    else
                    {
                        using var path = MakePath(li.Pts, li.Closed, s, tx, ty);
                        paint.Style = SKPaintStyle.Stroke;
                        canvas.DrawPath(path, paint);
                    }
                    break;
                }
                case FillItem fi:
                {
                    using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
                    foreach (var ring in fi.Rings) AddPolyline(path, ring, s, tx, ty, close: true);
                    paint.Color = ColorOf(fi.Style, fg);
                    paint.Style = SKPaintStyle.Fill;
                    canvas.DrawPath(path, paint);
                    break;
                }
            }
        }
    }

    private static SKColor ColorOf(DisplayStyle style, Rgb fg)
    {
        var rgb = style.Aci7 ? fg : style.Rgb;
        var a = (byte)Math.Clamp(Math.Round(255 * Math.Clamp(style.Alpha, 0, 1)), 0, 255);
        return new SKColor(rgb.R, rgb.G, rgb.B, a);
    }

    private static void AddPolyline(SKPath path, double[] pts, double s, double tx, double ty, bool close)
    {
        if (pts.Length < 2) return;
        path.MoveTo((float)(pts[0] * s + tx), (float)(-pts[1] * s + ty));
        for (var i = 2; i < pts.Length; i += 2)
            path.LineTo((float)(pts[i] * s + tx), (float)(-pts[i + 1] * s + ty));
        if (close) path.Close();
    }

    private static SKPath MakePath(double[] pts, bool closed, double s, double tx, double ty)
    {
        var path = new SKPath();
        AddPolyline(path, pts, s, tx, ty, closed);
        return path;
    }
}
