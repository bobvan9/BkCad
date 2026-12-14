// Ported from reference/everything/src/cad/src/io/export/raster.js (AGPL-3.0-only):
// raster output of display lists onto a canvas, and PNG export.
//
// Paper mode (settings.Paper or settings.Custom set): the page is laid out
// with computePlot and drawn at settings.Dpi (default 150) pixels per inch.
// Image mode: the drawing bounds (or settings.Area) are fitted into
// width x height pixels with a margin (settings.Margin px, default 10).

using BkCad.Core;
using BkCad.Io.Export;
using SkiaSharp;

namespace BkCad.Rendering;

public static class PlotRaster
{
    /// <summary>Segments per canvas path before it is stroked and a new one started.</summary>
    private const int MaxPathPoints = 20000;

    private static bool IsPaperMode(PlotSettings s) => s.Paper != null || s.Custom != null;

    /// <summary>Pixel size of the page for paper-mode settings at settings.Dpi.</summary>
    public static (int Width, int Height) PagePixels(PlotSettings s)
    {
        var (w, h) = Plot.PageSize(s);
        var pxPerMm = (s.Dpi ?? 150) / 25.4;
        return (Math.Max(1, (int)Math.Round(w * pxPerMm)), Math.Max(1, (int)Math.Round(h * pxPerMm)));
    }

    /// <summary>Add one subpath to the path, transformed to pixels; returns the point count.</summary>
    private static int TracePath(SKPath path, double[] pts, bool closed, double[] T)
    {
        var n = pts.Length >> 1;
        if (n < 1) return 0;
        double a = T[0], b = T[1], c = T[2], d = T[3], e = T[4], f = T[5];
        var x0 = a * pts[0] + c * pts[1] + e;
        var y0 = b * pts[0] + d * pts[1] + f;
        path.MoveTo((float)x0, (float)y0);
        var moved = false;
        for (var i = 1; i < n; i++)
        {
            var x = pts[2 * i];
            var y = pts[2 * i + 1];
            var px = a * x + c * y + e;
            var py = b * x + d * y + f;
            if (px != x0 || py != y0) moved = true;
            path.LineTo((float)px, (float)py);
        }
        // Canvas drops zero-length segments, so a point needs a tiny real segment.
        if (!moved) path.LineTo((float)(x0 + 0.01), (float)y0);
        if (closed) path.Close();
        return n;
    }

    private static SKStrokeCap CapOf(string cap) => cap switch
    {
        "butt" => SKStrokeCap.Butt,
        "square" => SKStrokeCap.Square,
        _ => SKStrokeCap.Round,
    };

    /// <summary>
    /// Draw items onto a canvas. settings: paper-mode plot settings and dpi,
    /// or image-mode width/height (default canvas size), margin, area; plus
    /// monochrome, background, lineweights, lineweightScale, uniformWidth,
    /// lineCap ('round' default), minLinePx (default 1). Image mode
    /// lineweights use settings.Dpi (default 96).
    /// Returns the world-to-pixel transform and pixels per unit.
    /// </summary>
    public static (double[] Transform, double Scale) RenderToCanvas(SKCanvas canvas, IReadOnlyList<DisplayItem> items,
        PlotSettings settings, double canvasWidth = 800, double canvasHeight = 600)
    {
        var bounds = Display.RecordedBounds(items);
        double[] T;
        double scale, W, H, pxPerMm;
        SKRect? clip;
        if (IsPaperMode(settings))
        {
            var plot = Plot.ComputePlot(settings, bounds);
            pxPerMm = (settings.Dpi ?? 150) / 25.4;
            T = plot.TransformDown.Select(v => v * pxPerMm).ToArray();
            scale = plot.Scale * pxPerMm;
            W = plot.PageW * pxPerMm;
            H = plot.PageH * pxPerMm;
            var c = plot.ClipDown;
            clip = SKRect.Create((float)(c.X * pxPerMm), (float)(c.Y * pxPerMm), (float)(c.W * pxPerMm), (float)(c.H * pxPerMm));
        }
        else
        {
            W = settings.Width ?? canvasWidth;
            H = settings.Height ?? canvasHeight;
            pxPerMm = (settings.Dpi ?? 96) / 25.4;
            var fit = Plot.FitToSize(settings.Area ?? bounds, W, H, settings.Margin ?? 10);
            T = fit.Transform;
            scale = fit.Scale;
            clip = settings.Area != null ? SKRect.Create(0, 0, (float)W, (float)H) : null;
        }

        var bg = Plot.ParseBackground(settings.Background);
        var ignoreLw = !settings.Lineweights;
        var lwScale = settings.LineweightScale ?? 1;
        var baseCap = settings.LineCap;
        var minPx = settings.MinLinePx ?? 1;
        var cache = new Dictionary<DisplayStyle, StyleDesc>();

        StyleDesc DescOf(DisplayStyle style)
        {
            if (cache.TryGetValue(style, out var r)) return r;
            var dash = Plot.DashArray(style.Pattern, scale, 0.5);
            r = new StyleDesc
            {
                Color = Plot.PlotColor(style, settings, bg),
                Width = Math.Max(minPx, Plot.LineweightMm(style.Lw, ignoreLw, lwScale, settings.UniformWidth) * pxPerMm),
                Dash = dash?.Array ?? [],
                Offset = dash?.Offset ?? 0,
                Cap = dash is { HasDot: true } ? "round" : baseCap,
                Alpha = Math.Max(0, Math.Min(1, style.Alpha)),
            };
            r.Key = $"{r.Color}|{r.Width}|{string.Join(",", r.Dash)}|{r.Offset}|{r.Cap}|{r.Alpha}";
            cache[style] = r;
            return r;
        }

        canvas.Save();
        try
        {
            if (bg is { } bgg)
            {
                using var bgPaint = new SKPaint { Color = ToColor(bgg), Style = SKPaintStyle.Fill };
                canvas.DrawRect(SKRect.Create(0, 0, (float)W, (float)H), bgPaint);
            }
            if (clip is { } cr) canvas.ClipRect(cr);

            string? openKey = null;
            var points = 0;
            SKPath? path = null;
            SKPaint? strokePaint = null;
            var effects = new List<SKPathEffect>();
            void StrokeOpen()
            {
                if (openKey != null && path != null && strokePaint != null) canvas.DrawPath(path, strokePaint);
                path?.Dispose();
                strokePaint?.Dispose();
                path = null;
                strokePaint = null;
                openKey = null;
                points = 0;
            }
            try
            {
                foreach (var it in items)
                {
                    var ds = DescOf(it.Style);
                    if (it is LineItem li)
                    {
                        if (li.Pts.Length < 2) continue;
                        if (openKey != ds.Key || points > MaxPathPoints)
                        {
                            StrokeOpen();
                            path = new SKPath();
                            strokePaint = new SKPaint
                            {
                                Color = ToColor(ds.Color, ds.Alpha),
                                Style = SKPaintStyle.Stroke,
                                StrokeWidth = (float)ds.Width,
                                StrokeCap = CapOf(ds.Cap),
                                StrokeJoin = SKStrokeJoin.Round,
                                IsAntialias = true,
                            };
                            if (ds.Dash.Length > 0)
                            {
                                var effect = SKPathEffect.CreateDash(ds.Dash.Select(v => (float)v).ToArray(), (float)ds.Offset);
                                effects.Add(effect);
                                strokePaint.PathEffect = effect;
                            }
                            openKey = ds.Key;
                        }
                        points += TracePath(path!, li.Pts, li.Closed, T);
                    }
                    else if (it is FillItem fi)
                    {
                        if (fi.Rings.Length == 0) continue;
                        StrokeOpen();
                        using var fp = new SKPaint
                        {
                            Color = ToColor(ds.Color, ds.Alpha),
                            Style = SKPaintStyle.Fill,
                            IsAntialias = true,
                        };
                        using var fpath = new SKPath { FillType = SKPathFillType.EvenOdd };
                        foreach (var ring in fi.Rings) TracePath(fpath, ring, true, T);
                        canvas.DrawPath(fpath, fp);
                    }
                }
                StrokeOpen();
            }
            finally
            {
                StrokeOpen();
                foreach (var e in effects) e.Dispose();
            }
        }
        finally
        {
            canvas.Restore();
        }
        return (T, scale);
    }

    private sealed class StyleDesc
    {
        public Rgb Color;
        public double Width;
        public double[] Dash = [];
        public double Offset;
        public string Cap = "round";
        public double Alpha = 1;
        public string Key = "";
    }

    private static SKColor ToColor(Rgb c, double alpha = 1) =>
        new(c.R, c.G, c.B, (byte)Math.Round(255 * Math.Max(0, Math.Min(1, alpha))));

    /// <summary>Largest canvas side browsers accept (Chrome fails above it with a zero-size canvas).</summary>
    public const int MaxPngSide = 16384;

    /// <summary>
    /// Settings with the image size resolved and scaled down, keeping the
    /// aspect ratio, so neither side exceeds MaxPngSide: image mode sets
    /// width and height, paper mode lowers dpi.
    /// </summary>
    public static PlotSettings PngSettings(PlotSettings settings)
    {
        var opts = settings.Clone();
        if (IsPaperMode(opts))
        {
            var (width, height) = PagePixels(opts);
            var k = MaxPngSide / (double)Math.Max(width, height);
            if (k < 1) opts.Dpi = (opts.Dpi ?? 150) * k * 0.999;
            return opts;
        }
        var w = Math.Max(1, opts.Width ?? 1600);
        var h = Math.Max(1, opts.Height ?? 1200);
        var kk = Math.Min(1, MaxPngSide / Math.Max(w, h));
        opts.Width = Math.Max(1, Math.Min(MaxPngSide, Math.Round(w * kk)));
        opts.Height = Math.Max(1, Math.Min(MaxPngSide, Math.Round(h * kk)));
        return opts;
    }

    /// <summary>
    /// Render items to PNG bytes. Paper mode sizes the image from the page and
    /// dpi; otherwise width and height (default 1600 x 1200) are used.
    /// The background defaults to white.
    /// </summary>
    public static byte[] ExportPng(IReadOnlyList<DisplayItem> items, PlotSettings settings)
    {
        var opts = settings.Clone();
        if (opts.Background == null) opts.Background = "#ffffff";
        opts = PngSettings(opts);
        int width, height;
        if (IsPaperMode(opts)) (width, height) = PagePixels(opts);
        else
        {
            width = Math.Max(1, (int)(opts.Width ?? 1600));
            height = Math.Max(1, (int)(opts.Height ?? 1200));
        }
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            RenderToCanvas(canvas, items, opts, width, height);
            canvas.Flush();
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
