// Ported from reference/everything/src/cad/src/io/export/svg.js (AGPL-3.0-only):
// SVG export of a display list (see BkCad.Core Display.cs).
//
// Paper mode (settings.Paper or settings.Custom set): a page-sized SVG in
// millimetres laid out with computePlot, clipped to the plot window. Drawing
// mode: an SVG covering the drawing bounds (or settings.Area) plus a margin,
// in drawing units with y flipped and the lower-left corner moved to the
// origin. Lineweights are then sized for a nominal pixel width (settings.Width
// or settings.Size px, default 1000 on the long side).
//
// Consecutive line items with the same style share one <path> with several
// subpaths (each subpath restarts the dash pattern, like each item would).
// Fills get one <path> each (fill-rule evenodd) so overlapping fills do not
// cancel, grouped in a <g> carrying the shared fill attributes.

using System.Globalization;
using System.Text;
using BkCad.Core;

namespace BkCad.Io.Export;

public static class SvgExport
{
    private const double PxPerMm = 96 / 25.4;

    /// <summary>'#rrggbb' (lowercase) for an RGB triple.</summary>
    public static string HexColor(Rgb rgb) => $"#{rgb.R:x2}{rgb.G:x2}{rgb.B:x2}";

    /// <summary>Length value with up to 4 significant digits (widths, dashes).</summary>
    private static string Len(double v)
    {
        if (!(Math.Abs(v) >= 1e-6)) return "0";
        return Plot.Sig(v);
    }

    /// <summary>Number of decimals that keeps about 6 significant digits over `extent`.</summary>
    private static int DecimalsFor(double extent)
    {
        if (!(extent > 0)) return 3;
        return Math.Max(0, Math.Min(6, 6 - (int)Math.Ceiling(Math.Log10(extent))));
    }

    /// <summary>
    /// Append SVG path data for a flat point list mapped by T, quantized to
    /// 1/q: an absolute moveto followed by relative linetos built from the
    /// rounded integer grid, so rounding errors never accumulate.
    /// </summary>
    private static void PushPath(StringBuilder outSb, double[] pts, bool closed, double[] T, double q)
    {
        var n = pts.Length >> 1;
        if (n < 1) return;
        double a = T[0], b = T[1], c = T[2], d = T[3], e = T[4], f = T[5];
        var px = (long)Math.Round((a * pts[0] + c * pts[1] + e) * q);
        var py = (long)Math.Round((b * pts[0] + d * pts[1] + f) * q);
        outSb.Append('M').Append(Plot.Num(px / q)).Append(' ').Append(Plot.Num(py / q));
        var wrote = false;
        for (var i = 1; i < n; i++)
        {
            var x = pts[2 * i];
            var y = pts[2 * i + 1];
            var qx = (long)Math.Round((a * x + c * y + e) * q);
            var qy = (long)Math.Round((b * x + d * y + f) * q);
            var dx = qx - px;
            var dy = qy - py;
            if (dx == 0 && dy == 0) continue;
            if (!wrote) outSb.Append('l');
            else outSb.Append(' ');
            outSb.Append(Plot.Num(dx / q)).Append(' ').Append(Plot.Num(dy / q));
            wrote = true;
            px = qx;
            py = qy;
        }
        // A zero-length subpath still draws a dot with round caps.
        if (!wrote) outSb.Append("l0 0");
        if (closed) outSb.Append('z');
    }

    /// <summary>Export display-list items to an SVG string.</summary>
    public static string ExportSvg(IReadOnlyList<DisplayItem> items, PlotSettings settings)
    {
        var paperMode = settings.Paper != null || settings.Custom != null;
        var bg = Plot.ParseBackground(settings.Background);
        var ignoreLw = !settings.Lineweights;
        var lwScale = settings.LineweightScale ?? 1;
        var cap = settings.LineCap;
        double[] T;
        double k, unitsPerMm, q, vbW, vbH;
        string widthAttr, heightAttr;
        PlotRect? clip;

        if (paperMode)
        {
            var plot = Plot.ComputePlot(settings, Display.RecordedBounds(items));
            T = plot.TransformDown;
            k = plot.Scale;
            unitsPerMm = 1;
            q = 1000;
            vbW = plot.PageW;
            vbH = plot.PageH;
            widthAttr = Plot.Num(Math.Round(vbW * 1000) / 1000) + "mm";
            heightAttr = Plot.Num(Math.Round(vbH * 1000) / 1000) + "mm";
            clip = plot.ClipDown;
        }
        else
        {
            var b = settings.Area ?? Display.RecordedBounds(items) ?? [0, 0, 1, 1];
            var x0 = Math.Min(b[0], b[2]);
            var y0 = Math.Min(b[1], b[3]);
            var w = Math.Abs(b[2] - b[0]);
            var h = Math.Abs(b[3] - b[1]);
            var ext = Math.Max(w, h);
            if (ext == 0) ext = 1;
            var mg = (settings.Margin ?? 0.02) * ext;
            vbW = w + 2 * mg;
            if (vbW == 0) vbW = 1;
            vbH = h + 2 * mg;
            if (vbH == 0) vbH = 1;
            q = Math.Pow(10, DecimalsFor(Math.Max(vbW, vbH)));
            vbW = Math.Ceiling(vbW * q) / q;
            vbH = Math.Ceiling(vbH * q) / q;
            T = [1, 0, 0, -1, mg - x0, y0 + h + mg];
            k = 1;
            var W = settings.Width ?? 0;
            var H = settings.Height ?? 0;
            if (!(W > 0) && !(H > 0))
            {
                var size = settings.Size ?? 1000;
                if (vbW >= vbH) W = size;
                else H = size;
            }
            if (!(W > 0)) W = H * vbW / vbH;
            if (!(H > 0)) H = W * vbH / vbW;
            W = Math.Max(1, Math.Round(W));
            H = Math.Max(1, Math.Round(H));
            widthAttr = Plot.Num(W);
            heightAttr = Plot.Num(H);
            var pxPerUnit = Math.Min(W / vbW, H / vbH);
            unitsPerMm = PxPerMm / pxPerUnit;
            clip = null;
        }

        var nonScaling = !paperMode && settings.NonScalingStroke;
        var minDash = 0.02 * unitsPerMm;
        var cache = new Dictionary<DisplayStyle, (string Line, string Fill)>();

        (string Line, string Fill) AttrsOf(DisplayStyle style)
        {
            if (cache.TryGetValue(style, out var r)) return r;
            var color = HexColor(Plot.PlotColor(style, settings, bg));
            var alpha = style.Alpha;
            var lwMm = Plot.LineweightMm(style.Lw, ignoreLw, lwScale, settings.UniformWidth);
            var dash = Plot.DashArray(style.Pattern, k, minDash);
            var line = $" stroke=\"{color}\"";
            if (dash != null)
            {
                line += $" stroke-width=\"{Len(lwMm * unitsPerMm)}\"";
                line += $" stroke-dasharray=\"{string.Join(" ", dash.Array.Select(Len))}\"";
                if (dash.Offset != 0) line += $" stroke-dashoffset=\"{Len(dash.Offset)}\"";
                if (dash.HasDot && cap != "round") line += " stroke-linecap=\"round\"";
            }
            else if (nonScaling)
            {
                line += $" stroke-width=\"{Len(lwMm * PxPerMm)}\" vector-effect=\"non-scaling-stroke\"";
            }
            else
            {
                line += $" stroke-width=\"{Len(lwMm * unitsPerMm)}\"";
            }
            var fill = $" fill=\"{color}\" fill-rule=\"evenodd\"";
            if (alpha < 1)
            {
                line += $" stroke-opacity=\"{Len(Math.Max(0, alpha))}\"";
                fill += $" fill-opacity=\"{Len(Math.Max(0, alpha))}\"";
            }
            r = ("L" + line, "F" + fill);
            cache[style] = r;
            return r;
        }

        string Fix(double v) => Plot.Num(Math.Round(v * q) / q);
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" version=\"1.1\" width=\"{widthAttr}\" height=\"{heightAttr}\" viewBox=\"0 0 {Fix(vbW)} {Fix(vbH)}\">\n");
        if (bg is { } bgg) sb.Append($"<rect x=\"0\" y=\"0\" width=\"{Fix(vbW)}\" height=\"{Fix(vbH)}\" fill=\"{HexColor(bgg)}\"/>\n");
        if (clip is { } cl)
        {
            sb.Append($"<defs><clipPath id=\"plot-clip\"><rect x=\"{Fix(cl.X)}\" y=\"{Fix(cl.Y)}\" width=\"{Fix(cl.W)}\" height=\"{Fix(cl.H)}\"/></clipPath></defs>\n");
            sb.Append($"<g clip-path=\"url(#plot-clip)\" fill=\"none\" stroke-linecap=\"{cap}\" stroke-linejoin=\"round\">\n");
        }
        else
        {
            sb.Append($"<g fill=\"none\" stroke-linecap=\"{cap}\" stroke-linejoin=\"round\">\n");
        }

        // open: '' (nothing open), 'path' (a line <path> open), 'g' (a fill <g> open)
        var open = "";
        var curKey = "";
        void Close()
        {
            if (open == "path") sb.Append("\"/>\n");
            else if (open == "g") sb.Append("</g>\n");
            open = "";
            curKey = "";
        }

        foreach (var it in items)
        {
            var a = AttrsOf(it.Style);
            if (it is LineItem li)
            {
                if (li.Pts.Length < 2) continue;
                if (curKey != a.Line)
                {
                    Close();
                    sb.Append("<path").Append(a.Line[1..]).Append(" d=\"");
                    open = "path";
                    curKey = a.Line;
                }
                PushPath(sb, li.Pts, li.Closed, T, q);
            }
            else if (it is FillItem fi)
            {
                if (fi.Rings.Length == 0) continue;
                if (curKey != a.Fill)
                {
                    Close();
                    sb.Append("<g").Append(a.Fill[1..]).Append(" stroke=\"none\">\n");
                    open = "g";
                    curKey = a.Fill;
                }
                sb.Append("<path d=\"");
                foreach (var ring in fi.Rings) PushPath(sb, ring, true, T, q);
                sb.Append("\"/>\n");
            }
        }
        Close();
        sb.Append("</g>\n</svg>\n");
        return sb.ToString();
    }
}
