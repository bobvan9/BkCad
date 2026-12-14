// Ported from reference/everything/src/cad/src/io/export/plot.js (AGPL-3.0-only):
// plot (print) layout math shared by the SVG, PDF and raster exporters.
// Paper coordinates are millimetres. Transform maps world coordinates to
// paper millimetres with the origin at the bottom-left corner and y up (the
// PDF convention); TransformDown maps to paper millimetres with the origin
// at the top-left corner and y down (SVG and canvas). Both are affine
// matrices [a, b, c, d, e, f]: X = a*x + c*y + e, Y = b*x + d*y + f.

using System.Globalization;
using BkCad.Core;

namespace BkCad.Io.Export;

/// <summary>Standard paper size in millimetres, portrait (w &lt;= h).</summary>
public sealed record PaperSize(string Id, string Label, double W, double H);

/// <summary>A rectangle in millimetres (or pixels) with y down.</summary>
public readonly record struct PlotRect(double X, double Y, double W, double H);

/// <summary>Resolved plot layout (see computePlot in the reference).</summary>
public sealed class PlotLayout
{
    public double PageW;
    public double PageH;
    public PlotRect Printable;
    public double[] Area = [0, 0, 1, 1];
    public double Scale;
    /// <summary>The true scale: paper mm to real mm (Scale is paper mm per drawing unit).</summary>
    public string ScaleText = "";
    public double[] Transform = [1, 0, 0, 1, 0, 0];
    public double[] TransformDown = [1, 0, 0, -1, 0, 0];
    public PlotRect Clip;
    public PlotRect ClipDown;
}

/// <summary>A linetype pattern converted to an on/off dash array in output units.</summary>
public sealed record DashSpec(double[] Array, double Offset, bool HasDot);

/// <summary>Exporter settings (a structural twin of the reference's settings objects).</summary>
public sealed class PlotSettings
{
    /// <summary>Paper id ('A3', 'Letter', ...) or null for drawing mode.</summary>
    public string? Paper;
    public (double W, double H)? Custom;
    /// <summary>'landscape' or 'portrait'.</summary>
    public string? Orientation;
    /// <summary>[x0, y0, x1, y1] in world units; otherwise drawing bounds are used.</summary>
    public double[]? Area;
    /// <summary>True scale 1:Ratio.</summary>
    public double? Ratio;
    /// <summary>Paper millimetres on paper = drawing units.</summary>
    public (double Paper, double Drawing)? PaperScale;
    public string? Units;
    public double Margins = 10;
    public double? MarginTop, MarginRight, MarginBottom, MarginLeft;
    public bool Center = true;
    public (double X, double Y) Offset;
    public double? Dpi;
    public bool Monochrome;
    public bool Lineweights = true;
    public double? LineweightScale;
    public double? UniformWidth;
    /// <summary>'#rrggbb' | 'white' | 'black' | 'transparent' | null (unset).</summary>
    public string? Background;
    public string LineCap = "round";
    /// <summary>Drawing mode: a fraction of the larger side (SVG) or pixels (raster).</summary>
    public double? Margin;
    public double? Width;
    public double? Height;
    public double? Size;
    public bool NonScalingStroke;
    public double? MinLinePx;
    public string? Title;

    public PlotSettings Clone() => (PlotSettings)MemberwiseClone();
}

public static class Plot
{
    /// <summary>Standard paper sizes in millimetres, portrait (w &lt;= h).</summary>
    public static readonly PaperSize[] PaperSizes =
    [
        new("A0", "ISO A0", 841, 1189),
        new("A1", "ISO A1", 594, 841),
        new("A2", "ISO A2", 420, 594),
        new("A3", "ISO A3", 297, 420),
        new("A4", "ISO A4", 210, 297),
        new("ANSI-A", "ANSI A (Letter)", 215.9, 279.4),
        new("ANSI-B", "ANSI B", 279.4, 431.8),
        new("ANSI-C", "ANSI C", 431.8, 558.8),
        new("ANSI-D", "ANSI D", 558.8, 863.6),
        new("ANSI-E", "ANSI E", 863.6, 1117.6),
        new("ARCH-A", "Arch A", 228.6, 304.8),
        new("ARCH-B", "Arch B", 304.8, 457.2),
        new("ARCH-C", "Arch C", 457.2, 609.6),
        new("ARCH-D", "Arch D", 609.6, 914.4),
        new("ARCH-E", "Arch E", 914.4, 1219.2),
        new("LEGAL", "Legal", 215.9, 355.6),
        new("TABLOID", "Tabloid", 279.4, 431.8),
    ];

    private static readonly Dictionary<string, string> PaperAliases = new()
    {
        ["LETTER"] = "ANSI-A",
        ["LEDGER"] = "TABLOID",
    };

    /// <summary>Thinnest printable line in millimetres (used for lineweight 0).</summary>
    public const double ThinMm = 0.05;

    /// <summary>Uniform width in millimetres used when lineweights are turned off.</summary>
    public const double UniformMm = 0.1;

    /// <summary>Millimetres per PDF point.</summary>
    public const double MmPerPt = 25.4 / 72;

    /// <summary>The default display style for items without one (black, thinnest default).</summary>
    public static DisplayStyle DefaultStyle { get; } = new() { Rgb = new Rgb(0, 0, 0), Aci7 = true, Lw = -1 };

    /// <summary>Find a paper size by id (case-insensitive, 'Letter' and 'Ledger' accepted).</summary>
    public static PaperSize? FindPaper(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var key = System.Text.RegularExpressions.Regex.Replace(id.ToUpperInvariant(), @"[\s_]+", "-");
        key = PaperAliases.TryGetValue(key, out var alias) ? alias : key;
        return PaperSizes.FirstOrDefault(p => p.Id == key);
    }

    /// <summary>
    /// Lineweight in hundredths of a millimetre to millimetres. Negative or
    /// missing values use the default lineweight (0.25 mm); 0 is the thinnest
    /// printable line (never scaled). ignore: uniform thin lines of uniform mm.
    /// </summary>
    public static double LineweightMm(double lw, bool ignore = false, double scale = 1, double? uniform = null)
    {
        if (ignore) return uniform ?? UniformMm;
        if (lw == 0) return ThinMm;
        var mm = !(lw > 0) ? Schema.DefaultLineweight / 100.0 : lw / 100.0;
        return Math.Max(mm * scale, ThinMm);
    }

    /// <summary>Number with up to 4 significant digits, no exponent for normal plot scales.</summary>
    public static string Sig(double v)
    {
        var p = double.Parse(v.ToString("G4", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return Num(p);
    }

    /// <summary>Shortest round-trip decimal text (JavaScript's Number.toString).</summary>
    public static string Num(double v) => v.ToString("G", CultureInfo.InvariantCulture);

    /// <summary>Scale text 'p:d' (paper mm : drawing units) for a scale of s mm per unit.</summary>
    public static string ScaleText(double s)
    {
        if (!(s > 0) || !double.IsFinite(s)) return "";
        return s <= 1 ? $"1:{Sig(1 / s)}" : $"{Sig(s)}:1";
    }

    /// <summary>
    /// The largest standard scale (1, 2 or 5 times a power of ten) at which a
    /// plot of s paper mm per drawing unit (for example the fit scale) still
    /// fits. Returns paper mm on paper = drawing units.
    /// </summary>
    public static (double Paper, double Drawing) StandardScale(double s, string? units)
    {
        var unitMm = Units(units);
        if (!(s > 0) || !double.IsFinite(s)) return (1, 1);
        var r = unitMm / s; // drawing size : paper size, both in mm
        var ratio = 1.0;
        for (var k = (int)Math.Floor(Math.Log10(r)) - 1; ; k++)
        {
            var found = false;
            foreach (var n in new[] { 1, 2, 5 })
            {
                var m = k < 0 ? n / Math.Pow(10, -k) : n * Math.Pow(10, k);
                if (m >= r * (1 - 1e-9))
                {
                    ratio = m;
                    found = true;
                    break;
                }
            }
            if (found) break;
        }
        var paper = unitMm;
        var drawing = ratio;
        // Reduce to small whole numbers where possible: 1 mm = 100 units, 10 mm = 1 unit (m).
        var g = Math.Min(paper, drawing);
        static bool Whole(double v) => Math.Abs(v - Math.Round(v)) < 1e-9;
        if (drawing < 1 || (Whole(paper / g) && Whole(drawing / g)))
        {
            paper /= g;
            drawing /= g;
        }
        static double P6(double v) => double.Parse(v.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return (P6(paper), P6(drawing));
    }

    /// <summary>Millimetres per drawing unit for a drawing units name.</summary>
    public static double Units(string? units) =>
        units != null && Schema.UnitMm.TryGetValue(units, out var mm) ? mm : 1;

    /// <summary>Page size in millimetres for the settings, orientation applied.</summary>
    public static (double W, double H) PageSize(PlotSettings s)
    {
        double w, h;
        if (s.Custom is { W: > 0, H: > 0 } c)
        {
            w = c.W;
            h = c.H;
        }
        else
        {
            var ps = FindPaper(s.Paper) ?? FindPaper("A4")!;
            w = ps.W;
            h = ps.H;
        }
        if ((s.Orientation == "landscape" && w < h) || (s.Orientation == "portrait" && w > h)) (w, h) = (h, w);
        return (w, h);
    }

    private static double ResolveScale(PlotSettings s, double aw, double ah, double pw, double ph)
    {
        if (s.PaperScale is { Paper: > 0, Drawing: > 0 } ps)
            return ps.Paper / ps.Drawing;
        if (s.Ratio is > 0 and var ratio)
            return Units(s.Units) / ratio;
        var sx = aw > 0 ? pw / aw : double.PositiveInfinity;
        var sy = ah > 0 ? ph / ah : double.PositiveInfinity;
        var fit = Math.Min(sx, sy);
        return double.IsFinite(fit) && fit > 0 ? fit : 1;
    }

    private static PlotRect Intersect(PlotRect a, PlotRect b)
    {
        var x0 = Math.Max(a.X, b.X);
        var y0 = Math.Max(a.Y, b.Y);
        var x1 = Math.Min(a.X + a.W, b.X + b.W);
        var y1 = Math.Min(a.Y + a.H, b.Y + b.H);
        return new PlotRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    /// <summary>Flip a y-up rectangle on a page of height pageH into y-down coordinates.</summary>
    public static PlotRect RectDown(PlotRect r, double pageH) => new(r.X, pageH - r.Y - r.H, r.W, r.H);

    /// <summary>Compute the plot layout; drawingBounds is used when the area is missing.</summary>
    public static PlotLayout ComputePlot(PlotSettings s, double[]? drawingBounds = null)
    {
        var (pageW, pageH) = PageSize(s);
        var top = s.MarginTop ?? s.Margins;
        var right = s.MarginRight ?? s.Margins;
        var bottom = s.MarginBottom ?? s.Margins;
        var left = s.MarginLeft ?? s.Margins;
        var printable = new PlotRect(left, bottom,
            Math.Max(0, pageW - left - right), Math.Max(0, pageH - top - bottom));
        var src = s.Area ?? drawingBounds ?? [0, 0, 1, 1];
        double[] area =
        [
            Math.Min(src[0], src[2]),
            Math.Min(src[1], src[3]),
            Math.Max(src[0], src[2]),
            Math.Max(src[1], src[3]),
        ];
        var aw = area[2] - area[0];
        var ah = area[3] - area[1];
        var scale = ResolveScale(s, aw, ah, printable.W, printable.H);
        double e, f;
        if (s.Center)
        {
            e = printable.X + printable.W / 2 - scale * (area[0] + aw / 2);
            f = printable.Y + printable.H / 2 - scale * (area[1] + ah / 2);
        }
        else
        {
            e = printable.X - scale * area[0];
            f = printable.Y - scale * area[1];
        }
        e += s.Offset.X;
        f += s.Offset.Y;
        var mapped = new PlotRect(scale * area[0] + e, scale * area[1] + f, scale * aw, scale * ah);
        // A degenerate area (a single point or line) must not clip everything away.
        var clip = aw > 0 && ah > 0 ? Intersect(printable, mapped) : printable;
        return new PlotLayout
        {
            PageW = pageW,
            PageH = pageH,
            Printable = printable,
            Area = area,
            Scale = scale,
            ScaleText = ScaleText(scale / Units(s.Units)),
            Transform = [scale, 0, 0, scale, e, f],
            TransformDown = [scale, 0, 0, -scale, e, pageH - f],
            Clip = clip,
            ClipDown = RectDown(clip, pageH),
        };
    }

    /// <summary>
    /// Fit a world rectangle into a width x height viewport (any units) with a
    /// margin, centered, y down. Returns the transform and pixels per unit.
    /// </summary>
    public static (double[] Transform, double Scale) FitToSize(double[]? bounds, double width, double height, double margin = 0)
    {
        var b = bounds ?? [0, 0, 1, 1];
        var aw = b[2] - b[0];
        var ah = b[3] - b[1];
        var pw = Math.Max(1e-9, width - 2 * margin);
        var ph = Math.Max(1e-9, height - 2 * margin);
        var s = Math.Min(aw > 0 ? pw / aw : double.PositiveInfinity, ah > 0 ? ph / ah : double.PositiveInfinity);
        if (!double.IsFinite(s) || s <= 0) s = 1;
        var e = width / 2 - s * (b[0] + aw / 2);
        var f = height / 2 + s * (b[1] + ah / 2);
        return ([s, 0, 0, -s, e, f], s);
    }

    /// <summary>
    /// Convert a linetype pattern (drawing units: positive dash, negative gap,
    /// 0 dot) into an on/off dash array in output units (k output units per
    /// drawing unit). Returns null for a solid line. The array always starts
    /// with a dash and has an even length; Offset is the dash phase that makes
    /// the pattern start where the original starts.
    /// </summary>
    public static DashSpec? DashArray(double[]? pattern, double k = 1, double minTotal = 0)
    {
        if (pattern == null || pattern.Length == 0) return null;
        var runs = new List<(bool On, double Len)>();
        foreach (var v in pattern)
        {
            var on = v >= 0;
            var len = Math.Abs(v) * k;
            if (runs.Count > 0 && runs[^1].On == on) runs[^1] = (on, runs[^1].Len + len);
            else runs.Add((on, len));
        }
        double offset = 0;
        if (runs.Count > 1 && runs[0].On == runs[^1].On)
        {
            var last = runs[^1];
            runs.RemoveAt(runs.Count - 1);
            runs[0] = (runs[0].On, runs[0].Len + last.Len);
            offset = last.Len;
        }
        if (runs.Count < 2) return null;
        var total = runs.Sum(r => r.Len);
        if (!(total > 0) || total < minTotal) return null;
        if (!runs[0].On)
        {
            var first = runs[0];
            runs.RemoveAt(0);
            runs.Add(first);
            var shifted = (offset - first.Len + total) % total;
            if (shifted < 0) shifted += total;
            offset = shifted;
        }
        var hasDot = false;
        var array = new double[runs.Count];
        for (var i = 0; i < runs.Count; i++)
        {
            array[i] = runs[i].Len;
            if (runs[i].On && runs[i].Len == 0) hasDot = true;
        }
        return new DashSpec(array, offset, hasDot);
    }

    /// <summary>Parse a background option ('#rrggbb', 'white', 'black' or null) to RGB or null.</summary>
    public static Rgb? ParseBackground(string? bg)
    {
        if (bg == null || bg is "none" or "transparent") return null;
        if (bg.Length == 7 && bg[0] == '#' &&
            bg.Skip(1).All(Uri.IsHexDigit))
        {
            var n = Convert.ToInt32(bg[1..], 16);
            return new Rgb((byte)((n >> 16) & 255), (byte)((n >> 8) & 255), (byte)(n & 255));
        }
        if (bg == "white") return new Rgb(255, 255, 255);
        if (bg == "black") return new Rgb(0, 0, 0);
        return null;
    }

    /// <summary>True when an RGB color is dark (luma below the midpoint).</summary>
    public static bool IsDark(Rgb rgb) => 0.299 * rgb.R + 0.587 * rgb.G + 0.114 * rgb.B < 128;

    /// <summary>
    /// Output color for a display-list style. Monochrome prints everything in
    /// the ink color: black on white (or no) paper, white on a dark background.
    /// Index 7 prints in the ink color too.
    /// </summary>
    public static Rgb PlotColor(DisplayStyle? style, PlotSettings s, Rgb? bg = null)
    {
        bg ??= ParseBackground(s.Background);
        var ink = bg is { } b && IsDark(b) ? new Rgb(255, 255, 255) : new Rgb(0, 0, 0);
        if (s.Monochrome || (style ?? DefaultStyle).Aci7) return ink;
        return (style ?? DefaultStyle).Rgb;
    }

    /// <summary>
    /// Chord tolerance for curves in an exported image of the area. Vector
    /// files are looked at closely and printed: 1/20000 of the area is 0.02 mm
    /// on the A3 page of the PDF, as in a plot. For a PNG half a pixel is enough.
    /// </summary>
    public static double ExportTolerance(string kind, double[] area, double pngWidth)
    {
        var extent = Math.Max(area[2] - area[0], area[3] - area[1]);
        if (kind != "png") return extent / 20000;
        var w = Math.Max(100, Math.Min(16000, pngWidth > 0 ? pngWidth : 2400));
        return extent / Math.Max(4000, 2 * w);
    }

    /// <summary>A3 with the orientation that matches the area's aspect (the export dialog's aw4).</summary>
    public static (string Id, string Orientation) Aw4(double[] area) =>
        ("A3", area[2] - area[0] >= area[3] - area[1] ? "landscape" : "portrait");
}
