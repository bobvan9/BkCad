// Ported from reference/everything/src/cad/src/core/hatch/patterns.js (AGPL-3.0-only).
//
// Hatch pattern library.
//
// A pattern is { Name, Description, Families }. Each family is one infinite
// set of parallel lines, using the same fields as a DXF hatch pattern line:
//
//   Angle   line direction in degrees, counter-clockwise from +X
//   X, Y    origin: line 0 passes through it and its dash pattern starts there
//   Dx, Dy  offset from line k to line k + 1, in the line's own frame:
//           Dx along the line direction, Dy perpendicular to it (Dy > 0)
//   Dashes  positive = dash, negative = gap, 0 = dot; [] = continuous
//
// Line k passes through (X, Y) + k * (Dx * u + Dy * v), where u is the line
// direction and v is u rotated 90 degrees counter-clockwise; its dash pattern
// starts at that point. Values are in drawing units at pattern scale 1 and
// are sized for drawings in millimetres. 'SOLID' has no families and means a
// solid fill.

namespace BkCad.Core;

/// <summary>One line family of a hatch pattern.</summary>
public sealed class HatchFamily
{
    public double Angle { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Dx { get; set; }
    public double Dy { get; set; }
    public double[] Dashes { get; set; } = [];

    public HatchFamily Copy() => new() { Angle = Angle, X = X, Y = Y, Dx = Dx, Dy = Dy, Dashes = (double[])Dashes.Clone() };
}

public sealed class HatchPattern
{
    public string Name = "";
    public string Description = "";
    public IReadOnlyList<HatchFamily> Families = [];

    private const double D2R = Math.PI / 180;
    private static readonly double S3 = Math.Sqrt(3);
    private static readonly HatchFamily[] HexRow = [Line(0, -0.5, S3 / 2, 1.5, S3 / 2, [1, -2])];
    private static readonly double[] ConcreteA = [9, 0];
    private static readonly double[] ConcreteB = [3.5, 8];
    private static readonly double[] GravelA = [8, 0];
    private static readonly double[] GravelB = [3, 7];

    public static readonly HatchPattern[] Patterns = BuildDefs();
    private static readonly Dictionary<string, HatchPattern> ByName =
        Patterns.ToDictionary(p => p.Name.ToUpperInvariant(), p => p);

    /// <summary>Family with the offset given in the line's own frame.</summary>
    private static HatchFamily Line(double angle, double x, double y, double dx, double dy, double[]? dashes = null) =>
        new() { Angle = angle, X = x, Y = y, Dx = dx, Dy = dy, Dashes = dashes ?? [] };

    /// <summary>Rotate families (directions and origins) by `deg` about (0, 0).</summary>
    private static List<HatchFamily> Rotate(IReadOnlyList<HatchFamily> fams, double deg)
    {
        var c = Math.Cos(deg * D2R);
        var s = Math.Sin(deg * D2R);
        return fams.Select(f =>
        {
            var r = f.Copy();
            r.Angle = f.Angle + deg;
            r.X = f.X * c - f.Y * s;
            r.Y = f.X * s + f.Y * c;
            return r;
        }).ToList();
    }

    /// <summary>Scale every length of the families by k.</summary>
    private static List<HatchFamily> Scaled(IReadOnlyList<HatchFamily> fams, double k) =>
        fams.Select(f =>
        {
            var r = f.Copy();
            r.X = f.X * k;
            r.Y = f.Y * k;
            r.Dx = f.Dx * k;
            r.Dy = f.Dy * k;
            r.Dashes = f.Dashes.Select(d => d * k).ToArray();
            return r;
        }).ToList();

    /// <summary>Integers (g, x, y) with a * x + b * y = g = gcd(a, b) >= 0.</summary>
    private static (long G, long X, long Y) Egcd(long a, long b)
    {
        if (b == 0) return a < 0 ? (-a, -1, 0) : (a, 1, 0);
        var (g, x, y) = Egcd(b, a % b);
        return (g, y, x - a / b * y);
    }

    /// <summary>Item of a lattice motif: ['seg', x, y, m, n, f] or ['dot', x, y].</summary>
    private readonly record struct LatticeItem(string Kind, double X, double Y, long M, long N, double F);

    private static LatticeItem Seg(double x, double y, long m, long n, double f) => new("seg", x, y, m, n, f);
    private static LatticeItem Dot(double x, double y) => new("dot", x, y, 0, 0, 0);

    /// <summary>
    /// Families that repeat a small motif on the lattice spanned by A and B
    /// (det(A, B) > 0). Each item becomes one family whose period is the
    /// lattice vector along it.
    /// </summary>
    private static List<HatchFamily> Lattice(double[] a, double[] b, params LatticeItem[] items)
    {
        var output = new List<HatchFamily>();
        foreach (var it in items)
        {
            var m = it.Kind == "dot" ? 1 : it.M;
            var n = it.Kind == "dot" ? 0 : it.N;
            var (g, gx, gy) = Egcd(m, n);
            if (g != 1) throw new InvalidOperationException("lattice direction must be primitive");
            var px = m * a[0] + n * b[0];
            var py = m * a[1] + n * b[1];
            var qx = -gy * a[0] + gx * b[0];
            var qy = -gy * a[1] + gx * b[1];
            var len = Math.Sqrt(px * px + py * py);
            var ux = px / len;
            var uy = py / len;
            double[] dashes = it.Kind == "dot" ? [0, -len] : [it.F * len, -(1 - it.F) * len];
            output.Add(Line(Math.Atan2(py, px) / D2R, it.X, it.Y, qx * ux + qy * uy, qy * ux - qx * uy, dashes));
        }
        return output;
    }

    /// <summary>Triangle motif: corners s, s + f*A, s + f*B (sign 1) or the point reflection (sign -1).</summary>
    private static LatticeItem[] Triangle(double[] a, double[] b, double x, double y, double f, long sign = 1)
    {
        var ax = sign * f * a[0];
        var ay = sign * f * a[1];
        var bx = sign * f * b[0];
        var by = sign * f * b[1];
        return
        [
            Seg(x, y, sign, 0, f),
            Seg(x + ax, y + ay, -sign, sign, f),
            Seg(x + bx, y + by, 0, -sign, f),
        ];
    }

    /// <summary>
    /// Pebble motif: an irregular quadrilateral with sides along A, A + B, B - A
    /// and -B (sign -1 reflects it). The side fractions close the outline.
    /// </summary>
    private static LatticeItem[] Pebble(double[] a, double[] b, double x, double y, double fa, double fb, long sign = 1)
    {
        var c = fa + fb;
        var d = fa + 2 * fb;
        (long M, long N, double F)[] steps = [(1, 0, fa), (1, 1, fb), (-1, 1, c), (0, -1, d)];
        var items = new List<LatticeItem>();
        var cx = x;
        var cy = y;
        foreach (var (m, n, f) in steps)
        {
            var mm = m * sign;
            var nn = n * sign;
            items.Add(Seg(cx, cy, mm, nn, f));
            cx += f * (mm * a[0] + nn * b[0]);
            cy += f * (mm * a[1] + nn * b[1]);
        }
        return [.. items];
    }

    /// <summary>Round to 1e-9, normalize the angle into [0, 360) and clear negative zeros.</summary>
    private static List<HatchFamily> Clean(IReadOnlyList<HatchFamily> fams)
    {
        static double R(double v)
        {
            var r = Math.Floor(v * 1e9 + 0.5) / 1e9;
            return r == 0 ? 0 : r;
        }
        static double Deg(double a)
        {
            var v = R((a % 360 + 360) % 360);
            return v >= 360 ? 0 : v;
        }
        return fams.Select(f => new HatchFamily
        {
            Angle = Deg(f.Angle), X = R(f.X), Y = R(f.Y), Dx = R(f.Dx), Dy = R(f.Dy),
            Dashes = f.Dashes.Select(R).ToArray(),
        }).ToList();
    }

    private static HatchPattern[] BuildDefs()
    {
        var defs = new List<HatchPattern>
        {
            new() { Name = "SOLID", Description = "Solid fill", Families = [] },
            new()
            {
                Name = "LINES", Description = "Single diagonal lines at 45 degrees, 3 apart",
                Families = [Line(45, 0, 0, 0, 3)],
            },
            new()
            {
                Name = "CROSS", Description = "Diagonal crosshatch, 3 apart",
                Families = [Line(45, 0, 0, 0, 3), Line(135, 0, 0, 0, 3)],
            },
            new()
            {
                Name = "DIAMOND", Description = "Flat diamonds from lines at 30 and 150 degrees",
                Families = [Line(30, 0, 0, 0, 3), Line(150, 0, 0, 0, 3)],
            },
            new()
            {
                Name = "GRID", Description = "Square grid, 5 x 5",
                Families = [Line(0, 0, 0, 0, 5), Line(90, 0, 0, 0, 5)],
            },
            new()
            {
                Name = "DOTS", Description = "Staggered dots, 3 apart",
                Families = [Line(0, 0, 0, 1.5, 3, [0, -3])],
            },
            new()
            {
                Name = "DASH", Description = "Staggered horizontal dashes",
                Families = [Line(0, 0, 0, 2.5, 2.5, [2.5, -2.5])],
            },
            new()
            {
                Name = "BRICK", Description = "Running bond brickwork, 8 x 4 units",
                Families = [Line(0, 0, 0, 0, 4), Line(90, 0, 0, 4, 4, [4, -4])],
            },
            new()
            {
                Name = "BLOCK", Description = "Stacked blocks with aligned joints, 10 x 5 units",
                Families = [Line(0, 0, 0, 0, 5), Line(90, 0, 0, 0, 10)],
            },
            new()
            {
                Name = "PLANKS", Description = "Boards 18 long and 4 wide with joints shifted by a third",
                Families = [Line(0, 0, 0, 0, 4), .. Lattice([18, 0], [6, 4], Seg(0, 0, -1, 3, 1.0 / 3))],
            },
            new()
            {
                Name = "HERRINGBONE", Description = "Herringbone paving, 5 x 2.5 units at 45 degrees",
                Families = Scaled(Rotate([Line(0, -1, 0, 1, 1, [3, -1]), Line(90, 0, 0, -1, 1, [3, -1])], 45), 2.5),
            },
            new()
            {
                Name = "BASKET", Description = "Basket weave: 3 x 3 squares with alternating pairs of lines",
                Families =
                [
                    Line(0, 0, 0, 0, 3),
                    Line(90, 0, 0, 0, 3),
                    Line(0, 0, 1, 3, 3, [3, -3]),
                    Line(0, 0, 2, 3, 3, [3, -3]),
                    Line(90, 1, 3, 3, 3, [3, -3]),
                    Line(90, 2, 3, 3, 3, [3, -3]),
                ],
            },
            new()
            {
                Name = "HONEYCOMB", Description = "Regular hexagons with sides of 3",
                Families = Scaled([.. HexRow, .. Rotate(HexRow, 60), .. Rotate(HexRow, 120)], 3),
            },
            new()
            {
                Name = "TRIANGLES", Description = "Equilateral triangles with sides of 4",
                Families = [Line(0, 0, 0, 0, 2 * S3), Line(60, 0, 0, 0, 2 * S3), Line(120, 0, 0, 0, 2 * S3)],
            },
            new()
            {
                Name = "RIPPLE", Description = "Rows of shallow zigzags made of straight dashes",
                Families = Lattice([4, 0], [0, 3], Seg(0, 0, 1, 1, 0.5), Seg(0, 0, -1, 1, 0.5)),
            },
            new()
            {
                Name = "BATTING", Description = "Soft insulation: tall zigzags between band lines 6 apart",
                Families =
                [
                    Line(0, 0, 0, 0, 6),
                    .. Lattice([3, 0], [0, 6], Seg(0, 0, 1, 2, 0.5), Seg(0, 0, -1, 2, 0.5)),
                ],
            },
            new()
            {
                Name = "STEEL", Description = "Pairs of diagonal lines 0.8 apart, pairs 4 apart",
                Families = [Line(45, 0, 0, 0, 4), Line(45, -0.8 * Math.Sqrt(0.5), 0.8 * Math.Sqrt(0.5), 0, 4)],
            },
            new()
            {
                Name = "AGGREGATE", Description = "Concrete-like mix of small triangles, dots and short dashes",
                Families = Lattice(ConcreteA, ConcreteB,
                [
                    .. Triangle(ConcreteA, ConcreteB, 0.8, 1.2, 0.15, 1),
                    .. Triangle(ConcreteA, ConcreteB, 7.5, 6.2, 0.11, -1),
                    Dot(5, 2.5), Dot(2.6, 5.4), Dot(9.1, 3.9),
                    Seg(6, 0.9, 1, 1, 0.06), Seg(4.2, 3.2, 0, 1, 0.1), Seg(10.6, 5.6, -1, 1, 0.1),
                ]),
            },
            new()
            {
                Name = "SOIL",
                Description = "Earth-like bundles of three short lines, alternating horizontal and vertical",
                Families =
                [
                    Line(0, 0.75, 1.5, 6, 6, [4.5, -7.5]),
                    Line(0, 0.75, 3, 6, 6, [4.5, -7.5]),
                    Line(0, 0.75, 4.5, 6, 6, [4.5, -7.5]),
                    Line(90, 1.5, 6.75, 6, 6, [4.5, -7.5]),
                    Line(90, 3, 6.75, 6, 6, [4.5, -7.5]),
                    Line(90, 4.5, 6.75, 6, 6, [4.5, -7.5]),
                ],
            },
            new()
            {
                Name = "PEBBLES", Description = "Gravel-like scattered irregular stones",
                Families = Lattice(GravelA, GravelB,
                [
                    .. Pebble(GravelA, GravelB, 0.5, 0.6, 0.12, 0.08, 1),
                    .. Pebble(GravelA, GravelB, 9.2, 5.6, 0.09, 0.05, -1),
                    Dot(6.2, 1.4), Dot(4.3, 5.2),
                ]),
            },
            new()
            {
                Name = "SAND", Description = "Dense irregular dots",
                Families = Lattice([2.6, 0], [0.9, 2.3], Dot(0, 0), Dot(1.45, 0.85), Dot(0.55, 1.55)),
            },
        };
        foreach (var p in defs) p.Families = Clean(p.Families);
        return defs.ToArray();
    }

    /// <summary>Pattern by name (case-insensitive), or null.</summary>
    public static HatchPattern? Get(string? name) => ByName.GetValueOrDefault((name ?? "").ToUpperInvariant());

    /// <summary>Pattern names, in menu order.</summary>
    public static string[] Names() => Patterns.Select(p => p.Name).ToArray();

    /// <summary>Total length of one repetition of a dash list.</summary>
    public static double DashPeriod(IReadOnlyList<double> dashes)
    {
        double s = 0;
        foreach (var d in dashes) s += Math.Abs(d);
        return s;
    }

    /// <summary>
    /// Families reflected across the pattern's X axis (directions negated). The
    /// offset keeps Dy > 0: line k of the result is line -k of the reflection.
    /// </summary>
    public static List<HatchFamily> MirrorFamilies(IReadOnlyList<HatchFamily> fams) =>
        fams.Select(f =>
        {
            var r = f.Copy();
            r.Angle = (360 - f.Angle % 360) % 360;
            r.Y = -f.Y == 0 ? 0 : -f.Y;
            r.Dx = f.Dy > 0 ? (-f.Dx == 0 ? 0 : -f.Dx) : f.Dx;
            r.Dy = Math.Abs(f.Dy);
            return r;
        }).ToList();

    /// <summary>
    /// Pattern a hatch entity draws: the library pattern of its name, else the
    /// imported definition it carries (families), reflected when ent.Mirror is
    /// set (the hatch was mirrored). null for solid fills and unknown patterns.
    /// </summary>
    public static HatchPattern? HatchPatternOf(HatchEntity ent)
    {
        if (string.IsNullOrEmpty(ent.Pattern) || string.Equals(ent.Pattern, "SOLID", StringComparison.OrdinalIgnoreCase)) return null;
        var pat = Get(ent.Pattern);
        if (pat == null && ent.Families is { Count: > 0 })
        {
            pat = new HatchPattern
            {
                Name = ent.Pattern,
                Families = ent.Families.Select(f => new HatchFamily
                {
                    Angle = f.Angle, X = f.X0, Y = f.Y0, Dx = f.Dx, Dy = f.Dy,
                    Dashes = f.Dashes?.ToArray() ?? [],
                }).ToList(),
            };
        }
        if (pat == null || !ent.Mirror) return pat;
        return new HatchPattern { Name = pat.Name, Description = pat.Description, Families = MirrorFamilies(pat.Families) };
    }
}
