// Skia renderer for the display list (the WebGL renderer in
// reference/everything/src/cad/src/render/renderer.js cannot be ported; this
// keeps its look: theme colors, grid, band ordering, highlight overlays).
//
// Entities are turned into display primitives through Emit (the reference's
// core/tessellate.js) each frame; the camera transform is applied to the
// canvas, paths are built in world coordinates, and stroke widths and dash
// lengths are converted to world units, so what is drawn matches what the
// exporters print.

using System.Runtime.CompilerServices;
using BkCad.Core;
using BkCad.Geometry;
using SkiaSharp;

namespace BkCad.Rendering;

/// <summary>Screen colors (the reference renderer's default theme).</summary>
public sealed class Theme
{
    public Rgb Fg = new(255, 255, 255);
    public SKColor Bg = new(33, 38, 46);
    public SKColor GridMinor = new(255, 255, 255, 11);
    public SKColor GridMajor = new(255, 255, 255, 23);
    public SKColor AxisX = new(217, 89, 89, 140);
    public SKColor AxisY = new(89, 191, 102, 140);
    public Rgb Highlight = new(69, 143, 255);
    public double HoverAlpha = 0.75;
}

/// <summary>Renderer options (as in the reference renderer's options object).</summary>
public sealed class RenderOptions
{
    public bool Grid = true;
    public bool LwDisplay;
    public double GridSpacing = 10;
    public double GridMajor = 5;
    public double LwScale = 1;
}

/// <summary>Draws a drawing through a camera onto an SKCanvas (device pixels).</summary>
public sealed class Painter
{
    /// <summary>Chord tolerance in screen pixels (the reference's TOL_PX).</summary>
    public const double TolPx = 0.25;

    public Theme Theme { get; } = new();
    public RenderOptions Options { get; } = new();
    public Camera Camera { get; }
    public HashSet<string> Warnings { get; } = new();

    public Painter(Camera camera) => Camera = camera;

    /// <summary>Render context for the current view; also reused by the editor for previews and picks.</summary>
    public EmitContext MakeContext(Drawing drawing)
    {
        var view = Camera.Bounds();
        return new EmitContext
        {
            Drawing = drawing,
            Fg = Theme.Fg,
            Tol = TolPx / Camera.Scale,
            View = view,
            PointSize = 6 / Camera.Scale,
            Ltscale = drawing.Header.Ltscale != 0 ? drawing.Header.Ltscale : 1,
            Warnings = Warnings,
            Patterns = true,
            // The screen draws very large curves on their true curve when zoomed in.
            Clip = new Tessellate.FineClip { Box = () => view },
        };
    }

    /// <summary>
    /// Draw background, grid, the drawing's entities in draw order, the hover
    /// and selection overlays, then whatever `extras` emits (previews), all in
    /// world space. `dpr` scales CSS pixels to device pixels. `drag` moves the
    /// selected objects (the reference renderer's drag matrix); `hidden` ids
    /// are left out (the reference renderer's hidden set).
    /// </summary>
    public void Draw(SKCanvas canvas, Drawing drawing, double dpr = 1, IReadOnlySet<int>? selection = null,
        int? hover = null, Action<IDisplaySink, EmitContext>? extras = null,
        Matrix2D? drag = null, IReadOnlySet<int>? hidden = null, SpatialIndex? index = null)
    {
        DrawScene(canvas, drawing, dpr, selection, hover, drag, hidden, index);
        DrawOverlays(canvas, drawing, dpr, selection, hover, extras, drag, hidden);
    }

    /// <summary>
    /// Background, grid and the entities only. Split from the highlights so a
    /// viewer can keep this frame and repaint just the highlights on top of it
    /// when the hover or the selection changes.
    /// </summary>
    public void DrawScene(SKCanvas canvas, Drawing drawing, double dpr = 1, IReadOnlySet<int>? selection = null,
        int? hover = null, Matrix2D? drag = null, IReadOnlySet<int>? hidden = null, SpatialIndex? index = null)
    {
        canvas.ResetMatrix();
        canvas.Clear(Theme.Bg);
        DrawGrid(canvas, dpr);
        var ctx = MakeContext(drawing);
        canvas.Save();
        canvas.Scale((float)dpr);
        canvas.Translate((float)(Camera.Width / 2), (float)(Camera.Height / 2));
        canvas.Scale((float)Camera.Scale, (float)-Camera.Scale);

        // Off-screen geometry is not tessellated: a zoomed-in view of a big
        // drawing then only pays for the objects it shows. The margin covers
        // stroke width and the joins of objects just over the edge.
        var view = ctx.View;
        var margin = Camera.Pixel * 4;
        var bands = Display.DrawBands(drawing.Entities);
        var groups = new List<(int Band, List<DisplayItem> Items)>(drawing.Entities.Count);
        foreach (var e in drawing.Entities)
        {
            if (hidden?.Contains(e.Id) ?? false) continue;
            var marked = (selection?.Contains(e.Id) ?? false) || (hover is { } hv0 && hv0 == e.Id);
            if (!marked && index?.Bounds(e.Id) is { } box &&
                (box[2] < view[0] - margin || box[0] > view[2] + margin ||
                 box[3] < view[1] - margin || box[1] > view[3] + margin))
                continue;
            if (!bands.Of.TryGetValue(e.Id, out var band)) band = 0;
            var toDraw = e;
            if (drag is { } dm && (selection?.Contains(e.Id) ?? false)) toDraw = Transform.TransformEntity(e, dm);
            groups.Add((band, RecordEntity(toDraw, ctx)));
        }
        var sink = new CanvasSink(canvas, Camera.Scale, Options, Camera.Cx, Camera.Cy);
        sink.PaintItems(Display.BandOrder(groups));
        sink.Flush();
        canvas.Restore();
    }

    /// <summary>
    /// Hover and selection highlights and whatever `extras` emits, over a scene
    /// the caller has already put on the canvas. Only the marked objects are
    /// emitted, so this stays cheap on a huge drawing.
    /// </summary>
    public void DrawOverlays(SKCanvas canvas, Drawing drawing, double dpr = 1, IReadOnlySet<int>? selection = null,
        int? hover = null, Action<IDisplaySink, EmitContext>? extras = null,
        Matrix2D? drag = null, IReadOnlySet<int>? hidden = null)
    {
        var ctx = MakeContext(drawing);
        canvas.Save();
        canvas.Scale((float)dpr);
        canvas.Translate((float)(Camera.Width / 2), (float)(Camera.Height / 2));
        canvas.Scale((float)Camera.Scale, (float)-Camera.Scale);

        var overlays = new Dictionary<int, List<DisplayItem>>();
        foreach (var id in MarkedIds(selection, hover, hidden))
        {
            if (drawing.Get(id) is not { } e) continue;
            var toDraw = e;
            if (drag is { } dm && (selection?.Contains(e.Id) ?? false)) toDraw = Transform.TransformEntity(e, dm);
            overlays[e.Id] = RecordEntity(toDraw, ctx);
        }

        var sink = new CanvasSink(canvas, Camera.Scale, Options, Camera.Cx, Camera.Cy);

        // Highlights and previews, as in the reference: hover first, the
        // selection over it, previews last.
        if (hover is { } hv && !(selection?.Contains(hv) ?? false) && overlays.TryGetValue(hv, out var hoverItems))
            sink.Overlay(hoverItems, Theme.Highlight, Theme.HoverAlpha, 1);
        if (selection is { Count: > 0 })
        {
            var sel = new List<DisplayItem>();
            foreach (var id in selection)
                if (overlays.TryGetValue(id, out var items))
                    sel.AddRange(items);
            sink.Overlay(sel, Theme.Highlight, 1, 1);
        }
        extras?.Invoke(sink, ctx);
        sink.Flush();
        canvas.Restore();
    }

    private void DrawGrid(SKCanvas canvas, double dpr)
    {
        if (!Options.Grid) return;
        var cam = Camera;
        var scale = cam.Scale * dpr;
        var wDev = cam.Width * dpr;
        var hDev = cam.Height * dpr;
        // Pick a minor spacing about 10 CSS px or more apart (as in the reference).
        var sp = Options.GridSpacing != 0 ? Options.GridSpacing : 10;
        var major = Options.GridMajor != 0 ? Options.GridMajor : 5;
        while (sp * cam.Scale < 10) sp *= major;
        while (sp * cam.Scale > 10 * major * major) sp /= major;
        var spMajor = sp * major;
        var fade = Math.Clamp((sp * cam.Scale - 10) / 20, 0, 1);
        var minX = cam.Cx - cam.Width / 2 / cam.Scale;
        var maxX = cam.Cx + cam.Width / 2 / cam.Scale;
        var minY = cam.Cy - cam.Height / 2 / cam.Scale;
        var maxY = cam.Cy + cam.Height / 2 / cam.Scale;
        if (fade > 0.001)
            GridLines(canvas, sp, WithAlpha(Theme.GridMinor, fade), scale, wDev, hDev, minX, maxX, minY, maxY);
        GridLines(canvas, spMajor, Theme.GridMajor, scale, wDev, hDev, minX, maxX, minY, maxY);
        if (minY <= 0 && 0 <= maxY)
        {
            var sy = (float)(hDev / 2 + cam.Cy * scale);
            using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = Theme.AxisX };
            canvas.DrawLine(0, sy, (float)wDev, sy, paint);
        }
        if (minX <= 0 && 0 <= maxX)
        {
            var sx = (float)(wDev / 2 - cam.Cx * scale);
            using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = Theme.AxisY };
            canvas.DrawLine(sx, 0, sx, (float)hDev, paint);
        }
    }

    private static void GridLines(SKCanvas canvas, double sp, SKColor color, double scale, double wDev, double hDev,
        double minX, double maxX, double minY, double maxY)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            Color = color,
        };
        for (var x = Math.Ceiling(minX / sp) * sp; x <= maxX; x += sp)
        {
            var sx = (float)((x - (minX + maxX) / 2) * scale + wDev / 2);
            canvas.DrawLine(sx, 0, sx, (float)hDev, paint);
        }
        for (var y = Math.Ceiling(minY / sp) * sp; y <= maxY; y += sp)
        {
            var sy = (float)(hDev / 2 - (y - (minY + maxY) / 2) * scale);
            canvas.DrawLine(0, sy, (float)wDev, sy, paint);
        }
    }

    private static SKColor WithAlpha(SKColor c, double fade)
    {
        var a = (byte)Math.Round(c.Alpha * Math.Clamp(fade, 0, 1));
        return new SKColor(c.Red, c.Green, c.Blue, a);
    }

    /// <summary>Ids whose highlight an overlay-only repaint has to redraw.</summary>
    private static IEnumerable<int> MarkedIds(IReadOnlySet<int>? selection, int? hover, IReadOnlySet<int>? hidden)
    {
        if (hover is { } hv && !(selection?.Contains(hv) ?? false) && !(hidden?.Contains(hv) ?? false))
            yield return hv;
        if (selection is { Count: > 0 })
            foreach (var id in selection)
                if (!(hidden?.Contains(id) ?? false)) yield return id;
    }

    /// <summary>Primitives of one entity; a malformed entity must never take the whole view down.</summary>
    public List<DisplayItem> RecordEntity(Entity ent, EmitContext ctx)
    {
        var sink = new SceneSink();
        try
        {
            Emit.EmitEntity(ent, sink, ctx);
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Paint entity {ent.Type} #{ent.Id} failed", err);
        }
        return sink.Items;
    }

    /// <summary>
    /// Collects primitives without copying their points: Emit builds a fresh
    /// array for every primitive and never rewrites it, so the paint loop can
    /// hold the references. (RecordingSink clones, which exporters need because
    /// they keep the items long after the drawing changes.)
    /// </summary>
    private sealed class SceneSink : IDisplaySink
    {
        public readonly List<DisplayItem> Items = new(4);

        public void Line(double[] pts, bool closed, DisplayStyle style) =>
            Items.Add(new LineItem { Closed = closed, Pts = pts, Style = style });

        public void Fill(double[][] rings, DisplayStyle style) =>
            Items.Add(new FillItem { Rings = rings, Style = style });
    }

    /// <summary>Visible extents of the drawing (construction lines excluded), or null.</summary>
    public double[]? Bounds(Drawing drawing)
    {
        var ctx = MakeContext(drawing);
        ctx.Bounds = true;
        var sink = new BoundsSink();
        foreach (var e in drawing.Entities)
        {
            if (e is XLineEntity or RayEntity) continue;
            try
            {
                Emit.EmitEntity(e, sink, ctx);
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Extents for {e.Type} #{e.Id} failed", err);
            }
        }
        return sink.Bounds;
    }
}

/// <summary>
/// Draws display items onto an SKCanvas whose current transform maps
/// camera-relative world units (world minus origin) to CSS pixels.
/// </summary>
public sealed class CanvasSink : IDisplaySink
{
    private readonly SKCanvas _canvas;
    private readonly double _scale;
    private readonly RenderOptions _options;
    // Skia paths and matrices are float, which only has whole units at the
    // millions-of-units coordinates real drawings sit at; the camera centre is
    // subtracted in double first so zoomed views stay smooth far from the origin.
    private readonly double _originX;
    private readonly double _originY;
    // The reference appends every segment of the frame into one batch and draws
    // it in a single call (renderer.js, batch.js). Building one SKPath per item
    // instead costs around a second per frame on a 59k-object drawing, so lines
    // are grouped per style here — the closest CPU equivalent — and flushed in
    // the order their style first appeared.
    private readonly List<LineBatch> _batches = [];
    private readonly Dictionary<StyleKey, LineBatch> _open = [];

    public CanvasSink(SKCanvas canvas, double scale, RenderOptions? options = null, double originX = 0, double originY = 0)
    {
        _canvas = canvas;
        _scale = scale;
        _options = options ?? new RenderOptions();
        _originX = originX;
        _originY = originY;
    }

    public void PaintItems(IEnumerable<DisplayItem> items)
    {
        foreach (var it in items) Accumulate(it);
    }

    /// <summary>
    /// Draw everything batched so far. Highlights, previews and fills call this
    /// first, so they stay on top of the geometry they cover.
    /// </summary>
    public void Flush()
    {
        if (_batches.Count == 0) return;
        foreach (var b in _batches) DrawBatch(b);
        _batches.Clear();
        _open.Clear();
    }

    private void Accumulate(DisplayItem item)
    {
        switch (item)
        {
            case FillItem f:
                if (f.Rings.Length == 0) break;
                BatchFor(new StyleKey(f.Style, true), f.Style, true).Items.Add(f);
                break;
            case LineItem l:
                if (l.Pts.Length < 4) break;
                BatchFor(new StyleKey(l.Style, false), l.Style, false).Items.Add(l);
                break;
        }
    }

    private LineBatch BatchFor(StyleKey key, DisplayStyle style, bool fill)
    {
        if (_open.TryGetValue(key, out var batch)) return batch;
        batch = new LineBatch(style, fill);
        _open[key] = batch;
        _batches.Add(batch);
        return batch;
    }

    private void DrawBatch(LineBatch batch)
    {
        if (batch.Items.Count == 0) return;
        if (batch.Fill)
        {
            // Fills of one colour share a path: bands of a wide polyline join
            // without seams, and the even-odd rule still cuts the holes a hatch
            // island makes inside its own item.
            using var fillPath = new SKPath { FillType = SKPathFillType.EvenOdd };
            var any = false;
            foreach (var item in batch.Items)
            {
                foreach (var r in ((FillItem)item).Rings)
                {
                    if (r.Length < 6) continue;
                    fillPath.MoveTo((float)(r[0] - _originX), (float)(r[1] - _originY));
                    for (var i = 2; i + 1 < r.Length; i += 2)
                        fillPath.LineTo((float)(r[i] - _originX), (float)(r[i + 1] - _originY));
                    fillPath.Close();
                    any = true;
                }
            }
            if (!any) return;
            using var fillPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = ColorOf(batch.Style.Rgb, batch.Style.Alpha),
            };
            _canvas.DrawPath(fillPath, fillPaint);
            return;
        }
        using var paint = MakePaint(batch.Style.Rgb, batch.Style.Alpha, batch.Style.Pattern, batch.Style.Lw, 0);
        using var path = new SKPath();
        foreach (var item in batch.Items)
        {
            var l = (LineItem)item;
            var pts = l.Pts;
            path.MoveTo((float)(pts[0] - _originX), (float)(pts[1] - _originY));
            for (var i = 2; i + 1 < pts.Length; i += 2)
                path.LineTo((float)(pts[i] - _originX), (float)(pts[i + 1] - _originY));
            if (l.Closed) path.Close();
        }
        _canvas.DrawPath(path, paint);
    }

    public void PaintItem(DisplayItem item) => Accumulate(item);

    /// <summary>Redraw items in one color (selection/hover overlays); fills at 35% as in the reference.</summary>
    public void Overlay(IEnumerable<DisplayItem> items, Rgb color, double alpha, double widthExtraCss)
    {
        Flush();   // highlights are drawn over the geometry they mark
        foreach (var it in items)
        {
            switch (it)
            {
                case FillItem f:
                    PaintFill(f.Rings, ColorOf(color, alpha * 0.35));
                    break;
                case LineItem l:
                    PaintLine(l.Pts, l.Closed, color, alpha, [], l.Style.Lw, widthExtraCss);
                    break;
            }
        }
    }

    public void Line(double[] pts, bool closed, DisplayStyle style) =>
        Accumulate(new LineItem { Pts = pts, Closed = closed, Style = style });

    public void Fill(double[][] rings, DisplayStyle style) =>
        Accumulate(new FillItem { Rings = rings, Style = style });

    public void Segs(double[] segs, DisplayStyle style)
    {
        for (var i = 0; i + 3 < segs.Length; i += 4)
            Line([segs[i], segs[i + 1], segs[i + 2], segs[i + 3]], false, style);
    }

    private void PaintLine(double[] pts, bool closed, Rgb rgb, double alpha, double[] pattern, double lineweight, double widthExtraCss)
    {
        if (pts.Length < 4) return;
        using var paint = MakePaint(rgb, alpha, pattern, lineweight, widthExtraCss);
        using var path = new SKPath();
        path.MoveTo((float)(pts[0] - _originX), (float)(pts[1] - _originY));
        for (var i = 2; i + 1 < pts.Length; i += 2)
            path.LineTo((float)(pts[i] - _originX), (float)(pts[i + 1] - _originY));
        if (closed) path.Close();
        _canvas.DrawPath(path, paint);
    }

    private SKPaint MakePaint(Rgb rgb, double alpha, double[] pattern, double lineweight, double widthExtraCss)
    {
        var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)((WidthCss(lineweight) + widthExtraCss) / _scale),
            StrokeCap = SKStrokeCap.Square,
            StrokeJoin = SKStrokeJoin.Miter,
            StrokeMiter = 2,
            Color = ColorOf(rgb, alpha),
        };
        if (Dashes.Intervals(pattern) is { } intervals)
            paint.PathEffect = SKPathEffect.CreateDash(intervals, 0);
        return paint;
    }

    /// <summary>
    /// Style of a batch, plus whether it collects fills. Two styles draw the
    /// same when colour, alpha, width and dash match; the dash is the
    /// linetype's base pattern scaled by ltscale, so the shared base pattern
    /// array identifies it.
    /// </summary>
    private readonly struct StyleKey(DisplayStyle s, bool fill) : IEquatable<StyleKey>
    {
        private readonly int _rgb = (s.Rgb.R << 16) | (s.Rgb.G << 8) | s.Rgb.B;
        private readonly byte _alpha = (byte)Math.Round(255 * Math.Clamp(s.Alpha, 0, 1));
        private readonly double _lw = s.Lw;
        private readonly int _lwIndex = s.LwIndex;
        private readonly double _lts = s.Ltscale;
        private readonly object? _pattern = s.BasePattern;
        private readonly bool _fill = fill;

        public bool Equals(StyleKey o) =>
            _fill == o._fill && _rgb == o._rgb && _alpha == o._alpha && _lw == o._lw &&
            _lwIndex == o._lwIndex && _lts == o._lts && ReferenceEquals(_pattern, o._pattern);

        public override bool Equals(object? obj) => obj is StyleKey k && Equals(k);

        public override int GetHashCode() =>
            HashCode.Combine(_fill, _rgb, _alpha, _lw, _lwIndex, _lts,
                _pattern is null ? 0 : RuntimeHelpers.GetHashCode(_pattern));
    }

    private sealed class LineBatch(DisplayStyle style, bool fill)
    {
        public readonly DisplayStyle Style = style;
        public readonly bool Fill = fill;
        public readonly List<DisplayItem> Items = [];
    }

    /// <summary>
    /// Stroke width in CSS pixels: one pixel, or the plotted width when
    /// lineweight display is on (mm -> 96 dpi pixels), never below one pixel.
    /// </summary>
    private double WidthCss(double lineweight) =>
        _options.LwDisplay && lineweight > 0
            ? Math.Max(1, lineweight / 100.0 * (96 / 25.4) * _options.LwScale)
            : 1;

    private void PaintFill(double[][] rings, SKColor color)
    {
        if (rings.Length == 0) return;
        using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        foreach (var r in rings)
        {
            if (r.Length < 6) continue;
            path.MoveTo((float)(r[0] - _originX), (float)(r[1] - _originY));
            for (var i = 2; i + 1 < r.Length; i += 2)
                path.LineTo((float)(r[i] - _originX), (float)(r[i + 1] - _originY));
            path.Close();
        }
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = color,
        };
        _canvas.DrawPath(path, paint);
    }

    private static SKColor ColorOf(Rgb rgb, double alpha) =>
        new(rgb.R, rgb.G, rgb.B, (byte)Math.Round(255 * Math.Clamp(alpha, 0, 1)));
}
