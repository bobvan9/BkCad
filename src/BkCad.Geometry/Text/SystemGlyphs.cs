using System.Collections.Concurrent;
using BkCad.Core;
using SkiaSharp;

namespace BkCad.Geometry;

/// <summary>
/// Outline fallback for code points the built-in stroke font does not cover.
/// Glyphs come from the system's installed typefaces (found through SkiaSharp's
/// font manager) and are normalized to the built-in glyph space: baseline at
/// y = 0, cap height 1, y up. Their flattened outlines serve as strokes, so the
/// text layout, measuring and painting paths handle them like any other glyph.
/// </summary>
public static class SystemGlyphs
{
    // Same side bearing as the built-in font; also the padding for a glyph without an advance metric.
    private const double Sb = 0.12;
    // Curve flattening tolerance in font units of the 100-unit em the outline is read at.
    private const float Tolerance = 0.3f;
    private const int MaxDepth = 8;

    private static readonly ConcurrentDictionary<int, Glyph?> Cache = new();

    /// <summary>Glyph a system typeface draws for a code point, or null when none covers it.</summary>
    public static Glyph? Resolve(int codePoint)
    {
        if (codePoint <= 0 || codePoint > 0x10ffff) return null;
        return Cache.GetOrAdd(codePoint, Build);
    }

    private static Glyph? Build(int cp)
    {
        try
        {
            using var typeface = SKFontManager.Default.MatchCharacter(cp);
            if (typeface is null) return null;
            using var font = new SKFont(typeface, 100f);
            if (!font.ContainsGlyph(cp)) return null;
            var id = font.GetGlyph(cp);
            using var path = font.GetGlyphPath(id);
            if (path is null) return null;
            var metrics = font.Metrics;
            var cap = metrics.CapHeight;
            if (!(cap > 0)) cap = metrics.XHeight / (float)TextFont.XHeight;
            if (!(cap > 0)) cap = -metrics.Ascent * (float)TextFont.XHeight;
            if (!(cap > 0) || float.IsNaN(cap)) return null;

            var strokes = Flatten(path, cap);
            if (strokes.Count == 0) return null;
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
            double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
            foreach (var s in strokes)
            {
                for (var i = 0; i + 1 < s.Length; i += 2)
                {
                    var (x, y) = (s[i], s[i + 1]);
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    if (y > y1) y1 = y;
                }
            }
            var widths = font.GetGlyphWidths(new[] { id }, null!);
            double advance = widths.Length > 0 && widths[0] > 0 ? widths[0] / (double)cap : 0;
            if (!(advance > 0) || double.IsNaN(advance) || double.IsInfinity(advance)) advance = x1 + Sb;

            var glyph = new Glyph
            {
                Code = cp,
                Advance = advance,
                Bounds = [x0, y0, x1, y1],
                Strokes = strokes,
            };
            var room = TextFont.MonoAdvance - 2 * Sb;
            var scale = x1 - x0 > room ? room / (x1 - x0) : 1;
            glyph.MonoScale = scale;
            glyph.MonoShift = (TextFont.MonoAdvance - glyph.Advance * scale) / 2;
            return glyph;
        }
        catch (Exception err)
        {
            Diagnostics.Report($"System glyph outline for U+{cp:X4} failed", err);
            return null;
        }
    }

    private static List<double[]> Flatten(SKPath path, float cap)
    {
        var strokes = new List<double[]>();
        var pts = new List<double>();
        var p = new SKPoint[4];
        using var it = path.CreateIterator(false);
        SKPathVerb verb;
        while ((verb = it.Next(p)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    Flush(pts, strokes);
                    Add(pts, p[0], cap);
                    break;
                case SKPathVerb.Line:
                    Add(pts, p[1], cap);
                    break;
                case SKPathVerb.Quad:
                    Quad(pts, p[0], p[1], p[2], 0, cap);
                    break;
                case SKPathVerb.Conic:
                    Conic(pts, p[0], p[1], p[2], it.ConicWeight(), cap);
                    break;
                case SKPathVerb.Cubic:
                    Cubic(pts, p[0], p[1], p[2], p[3], 0, cap);
                    break;
                case SKPathVerb.Close:
                    if (pts.Count >= 4 && !Near(pts[0], pts[1], pts[^2], pts[^1]))
                    {
                        pts.Add(pts[0]);
                        pts.Add(pts[1]);
                    }
                    Flush(pts, strokes);
                    break;
            }
        }
        Flush(pts, strokes);
        return strokes;
    }

    private static void Add(List<double> pts, SKPoint p, float cap)
    {
        // Font outlines are y-down; glyph space is y-up with the baseline at 0.
        var x = p.X / cap;
        var y = -p.Y / cap;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;
        if (pts.Count >= 2 && Near(pts[^2], pts[^1], x, y)) return;
        pts.Add(x);
        pts.Add(y);
    }

    private static bool Near(double ax, double ay, double bx, double by) =>
        Math.Abs(ax - bx) < 1e-9 && Math.Abs(ay - by) < 1e-9;

    private static void Flush(List<double> pts, List<double[]> strokes)
    {
        if (pts.Count >= 4) strokes.Add(pts.ToArray());
        pts.Clear();
    }

    private static void Quad(List<double> pts, SKPoint p0, SKPoint p1, SKPoint p2, int depth, float cap)
    {
        if (depth >= MaxDepth || DistToChord(p1, p0, p2) <= Tolerance)
        {
            Add(pts, p2, cap);
            return;
        }
        var a = Mid(p0, p1);
        var b = Mid(p1, p2);
        var c = Mid(a, b);
        Quad(pts, p0, a, c, depth + 1, cap);
        Quad(pts, c, b, p2, depth + 1, cap);
    }

    private static void Conic(List<double> pts, SKPoint p0, SKPoint p1, SKPoint p2, float weight, float cap)
    {
        if (!(weight > 0) || float.IsNaN(weight) || float.IsInfinity(weight))
        {
            Add(pts, p2, cap);
            return;
        }
        var quads = SKPath.ConvertConicToQuads(p0, p1, p2, weight, 2);
        for (var i = 0; i + 2 < quads.Length; i += 2)
            Quad(pts, quads[i], quads[i + 1], quads[i + 2], 0, cap);
    }

    private static void Cubic(List<double> pts, SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, int depth, float cap)
    {
        if (depth >= MaxDepth || Math.Max(DistToChord(p1, p0, p3), DistToChord(p2, p0, p3)) <= Tolerance)
        {
            Add(pts, p3, cap);
            return;
        }
        var a = Mid(p0, p1);
        var b = Mid(p1, p2);
        var c = Mid(p2, p3);
        var d = Mid(a, b);
        var e = Mid(b, c);
        var f = Mid(d, e);
        Cubic(pts, p0, a, d, f, depth + 1, cap);
        Cubic(pts, f, e, c, p3, depth + 1, cap);
    }

    private static SKPoint Mid(SKPoint a, SKPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    /// <summary>Distance of q from the segment a-b.</summary>
    private static float DistToChord(SKPoint q, SKPoint a, SKPoint b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        var len2 = dx * dx + dy * dy;
        if (len2 <= 1e-12f)
        {
            float qx = q.X - a.X, qy = q.Y - a.Y;
            return MathF.Sqrt(qx * qx + qy * qy);
        }
        var t = Math.Clamp(((q.X - a.X) * dx + (q.Y - a.Y) * dy) / len2, 0f, 1f);
        float px = a.X + t * dx - q.X, py = a.Y + t * dy - q.Y;
        return MathF.Sqrt(px * px + py * py);
    }
}
