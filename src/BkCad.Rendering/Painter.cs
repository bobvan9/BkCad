// Skia renderer for the display list (the WebGL renderer in
// reference/everything/src/cad/src/render/renderer.js cannot be ported; this
// keeps its look: theme colors, grid, band ordering, highlight overlays).
//
// Entities are turned into display primitives through Emit (the reference's
// core/tessellate.js) each frame; the camera transform is applied to the
// canvas, paths are built in world coordinates, and stroke widths and dash
// lengths are converted to world units, so what is drawn matches what the
// exporters print.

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

    private static bool _warned;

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
        Matrix2D? drag = null, IReadOnlySet<int>? hidden = null)
    {
        canvas.ResetMatrix();
        canvas.Clear(Theme.Bg);
        DrawGrid(canvas, dpr);
        var ctx = MakeContext(drawing);
        canvas.Save();
        canvas.Scale((float)dpr);
        canvas.Translate((float)(Camera.Width / 2), (float)(Camera.Height / 2));
        canvas.Scale((float)Camera.Scale, (float)-Camera.Scale);

        var bands = Display.DrawBands(drawing.Entities);
        var groups = new List<(int Band, List<DisplayItem> Items)>(drawing.Entities.Count);
        var overlays = new Dictionary<int, List<DisplayItem>>();
        foreach (var e in drawing.Entities)
        {
            if (hidden?.Contains(e.Id) ?? false) continue;
            if (!bands.Of.TryGetValue(e.Id, out var band)) band = 0;
            var toDraw = e;
            if (drag is { } dm && (selection?.Contains(e.Id) ?? false)) toDraw = Transform.TransformEntity(e, dm);
            var items = RecordEntity(toDraw, ctx);
            groups.Add((band, items));
            if ((selection?.Contains(e.Id) ?? false) || (hover is { } h && h == e.Id)) overlays[e.Id] = items;
        }
        var sink = new CanvasSink(canvas, Camera.Scale, Options, Camera.Cx, Camera.Cy);
        sink.PaintItems(Display.BandOrder(groups));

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

    /// <summary>Primitives of one entity; a malformed entity must never take the whole view down.</summary>
    public List<DisplayItem> RecordEntity(Entity ent, EmitContext ctx)
    {
        var sink = new RecordingSink();
        try
        {
            Emit.EmitEntity(ent, sink, ctx);
        }
        catch (Exception err)
        {
            if (!_warned)
            {
                _warned = true;
                System.Diagnostics.Debug.WriteLine($"Could not draw entity {ent.Id}: {err}");
            }
        }
        return sink.Items;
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
            catch (Exception)
            {
                // Bounds are advisory; a bad entity is skipped like in RecordEntity.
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
        foreach (var it in items) PaintItem(it);
    }

    public void PaintItem(DisplayItem item)
    {
        switch (item)
        {
            case FillItem f:
                PaintFill(f.Rings, ColorOf(f.Style.Rgb, f.Style.Alpha));
                break;
            case LineItem l:
                PaintLine(l.Pts, l.Closed, l.Style.Rgb, l.Style.Alpha, l.Style.Pattern, l.Style.Lw, 0);
                break;
        }
    }

    /// <summary>Redraw items in one color (selection/hover overlays); fills at 35% as in the reference.</summary>
    public void Overlay(IEnumerable<DisplayItem> items, Rgb color, double alpha, double widthExtraCss)
    {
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
        PaintLine(pts, closed, style.Rgb, style.Alpha, style.Pattern, style.Lw, 0);

    public void Fill(double[][] rings, DisplayStyle style) => PaintFill(rings, ColorOf(style.Rgb, style.Alpha));

    public void Segs(double[] segs, DisplayStyle style)
    {
        for (var i = 0; i + 3 < segs.Length; i += 4)
            PaintLine([segs[i], segs[i + 1], segs[i + 2], segs[i + 3]], false, style.Rgb, style.Alpha, style.Pattern, style.Lw, 0);
    }

    private void PaintLine(double[] pts, bool closed, Rgb rgb, double alpha, double[] pattern, double lineweight, double widthExtraCss)
    {
        if (pts.Length < 4) return;
        var width = (WidthCss(lineweight) + widthExtraCss) / _scale;
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)width,
            StrokeCap = SKStrokeCap.Square,
            StrokeJoin = SKStrokeJoin.Miter,
            StrokeMiter = 2,
            Color = ColorOf(rgb, alpha),
        };
        if (pattern.Length > 0)
        {
            var intervals = new float[pattern.Length];
            for (var i = 0; i < pattern.Length; i++) intervals[i] = (float)Math.Abs(pattern[i]);
            paint.PathEffect = SKPathEffect.CreateDash(intervals, 0);
        }
        using var path = new SKPath();
        path.MoveTo((float)(pts[0] - _originX), (float)(pts[1] - _originY));
        for (var i = 2; i + 1 < pts.Length; i += 2)
            path.LineTo((float)(pts[i] - _originX), (float)(pts[i + 1] - _originY));
        if (closed) path.Close();
        _canvas.DrawPath(path, paint);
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
