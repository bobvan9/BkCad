// Ported from reference/everything/src/parametric/src/formats/iges/convert.ts (AGPL-3.0-only).
// Converts IGES entities into faces in millimetres: surfaces with their
// boundary loops of model-space curves. Trimmed surfaces (144), bounded
// surfaces (143), bounded planes (108), untrimmed surfaces, manifold solid
// B-reps (186) and subfigure instances (408) are read; curves and points on
// their own are not bodies and are left out.

using BkCad.Core;
using static BkCad.ThreeD.Formats.Iges.IgesConvert;

namespace BkCad.ThreeD.Formats.Iges;

public sealed class Curve3
{
    /// <summary>"line", "circle", "ellipse" or "nurbs".</summary>
    public string Kind { get; set; } = "line";
    public double[] A { get; set; } = Array.Empty<double>();
    public double[] B { get; set; } = Array.Empty<double>();
    /// <summary>Centre.</summary>
    public double[]? C { get; set; }
    /// <summary>Circle/ellipse axes (orthonormal).</summary>
    public double[]? X { get; set; }
    public double[]? Y { get; set; }
    /// <summary>Circle radius.</summary>
    public double R { get; set; }
    public double R1 { get; set; }
    public double R2 { get; set; }
    public double A0 { get; set; }
    public double A1 { get; set; }
    public NurbsCurve? N { get; set; }
}

public sealed class Surf
{
    /// <summary>"plane", "cylinder", "cone", "sphere", "torus", "revolution", "extrusion" or "nurbs".</summary>
    public string Kind { get; set; } = "plane";
    public double[] O { get; set; } = Array.Empty<double>();
    public double[] Z { get; set; } = Array.Empty<double>();
    public double[] X { get; set; } = Array.Empty<double>();
    /// <summary>Extrusion direction.</summary>
    public double[]? D { get; set; }
    /// <summary>Cylinder/cone/sphere radius; the torus's major radius.</summary>
    public double R { get; set; }
    /// <summary>The torus's tube radius.</summary>
    public double Minor { get; set; }
    /// <summary>Cone semi-angle (radians, positive).</summary>
    public double Angle { get; set; }
    public Curve3? Curve { get; set; }
    public NurbsSurface? N { get; set; }
}

public sealed class TrimmedFace
{
    public Surf Surface { get; set; } = new();
    /// <summary>False when the surface's normal is the other way round from the file's surface (the loops run counterclockwise about that one).</summary>
    public bool Sense { get; set; }
    /// <summary>Loops of model-space curves, head to tail; the outer one first.</summary>
    public List<Curve3[]> Loops { get; set; } = new();
}

public sealed class BrepEdgeRef
{
    public int E { get; set; }
    public bool Fwd { get; set; }
}

public sealed class BrepFace
{
    public Surf Surface { get; set; } = new();
    public bool Sense { get; set; }
    public List<BrepEdgeRef[]> Loops { get; set; } = new();
}

public sealed class BrepEdge
{
    public Curve3 Curve { get; set; } = new();
    public int V0 { get; set; }
    public int V1 { get; set; }
}

public sealed class Brep
{
    public List<double[]> Vertices { get; set; } = new();
    public List<BrepEdge> Edges { get; set; } = new();
    /// <summary>The outer shell first, then voids.</summary>
    public List<List<BrepFace>> Shells { get; set; } = new();
}

public sealed class IgesAssemblyOccurrence
{
    public string Name { get; set; } = "";
    public IgesAssemblyNode Target { get; set; } = null!;
    /// <summary>Row-major 3x4 similarity placement in millimetres: [R | T].</summary>
    public double[] Matrix { get; set; } = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 };
}

public sealed class IgesAssemblyNode
{
    public string Name { get; set; } = "";
    public List<TrimmedFace> Faces { get; } = new();
    public List<Brep> Breps { get; } = new();
    public List<IgesAssemblyOccurrence> Occurrences { get; } = new();
    public bool HasGeometry => Faces.Count > 0 || Breps.Count > 0;
    public bool IsAssembly => Occurrences.Count > 0;
}

public sealed class IgesModel
{
    public List<TrimmedFace> Faces { get; set; } = new();
    public List<Brep> Breps { get; set; } = new();
    /// <summary>Product structure for files whose 308/408 subfigures form an assembly.</summary>
    public IgesAssemblyNode? Assembly { get; set; }
    /// <summary>Faces that could not be read.</summary>
    public int Skipped { get; set; }
    public List<string> Problems { get; set; } = new();
    /// <summary>The file's resolution in millimetres (0 when it gives none).</summary>
    public double Resolution { get; set; }
    /// <summary>Largest coordinate, for tolerances.</summary>
    public double Size { get; set; }
}

public static class IgesConvert
{
    // ---------- transforms: [R (3x3, row-major) | T] ----------

    internal static readonly double[] IDENT = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 };

    internal static double[] ScaleMat(double s) => new[] { s, 0, 0, 0, 0, s, 0, 0, 0, 0, s, 0 };

    internal static double[] Apply(double[] m, double[] p)
    {
        var z = p.Length > 2 ? p[2] : 0;
        return new[]
        {
            m[0] * p[0] + m[1] * p[1] + m[2] * z + m[3],
            m[4] * p[0] + m[5] * p[1] + m[6] * z + m[7],
            m[8] * p[0] + m[9] * p[1] + m[10] * z + m[11],
        };
    }

    internal static double[] ApplyDir(double[] m, double[] d) => new[]
    {
        m[0] * d[0] + m[1] * d[1] + m[2] * d[2],
        m[4] * d[0] + m[5] * d[1] + m[6] * d[2],
        m[8] * d[0] + m[9] * d[1] + m[10] * d[2],
    };

    /// <summary>a after b.</summary>
    internal static double[] Compose(double[] a, double[] b)
    {
        var o = new double[12];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++) o[r * 4 + c] = a[r * 4] * b[c] + a[r * 4 + 1] * b[4 + c] + a[r * 4 + 2] * b[8 + c];
            o[r * 4 + 3] = a[r * 4] * b[3] + a[r * 4 + 1] * b[7] + a[r * 4 + 2] * b[11] + a[r * 4 + 3];
        }
        return o;
    }

    /// <summary>How much a transform scales lengths (uniform scaling assumed).</summary>
    internal static double ScaleOf(double[] m)
    {
        var s = Math.Cbrt(Math.Abs(m[0] * (m[5] * m[10] - m[6] * m[9]) - m[1] * (m[4] * m[10] - m[6] * m[8]) + m[2] * (m[4] * m[9] - m[5] * m[8])));
        return s == 0 || double.IsNaN(s) ? 1 : s;
    }

    internal static double[] Perpendicular(double[] z) =>
        Nurbs.Unit(Math.Abs(z[0]) < 0.9 ? Nurbs.Cross(z, new double[] { 1, 0, 0 }) : Nurbs.Cross(z, new double[] { 0, 1, 0 }));

    internal static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    internal static bool Near(double[] a, double[] b, double tol) => Nurbs.Distance(a, b) <= tol;

    // ---------- curves ----------

    public static double[] CurveStart(Curve3 c) => c.Kind switch
    {
        "line" => c.A,
        "circle" => Nurbs.Add(c.C!, Nurbs.Add(Nurbs.Mul(c.X!, c.R * Math.Cos(c.A0)), Nurbs.Mul(c.Y!, c.R * Math.Sin(c.A0)))),
        "ellipse" => Nurbs.Add(c.C!, Nurbs.Add(Nurbs.Mul(c.X!, c.R1 * Math.Cos(c.A0)), Nurbs.Mul(c.Y!, c.R2 * Math.Sin(c.A0)))),
        _ => Nurbs.CurvePoint(c.N!, Nurbs.CurveDomain(c.N!).A),
    };

    public static double[] CurveEnd(Curve3 c) => c.Kind switch
    {
        "line" => c.B,
        "circle" => Nurbs.Add(c.C!, Nurbs.Add(Nurbs.Mul(c.X!, c.R * Math.Cos(c.A1)), Nurbs.Mul(c.Y!, c.R * Math.Sin(c.A1)))),
        "ellipse" => Nurbs.Add(c.C!, Nurbs.Add(Nurbs.Mul(c.X!, c.R1 * Math.Cos(c.A1)), Nurbs.Mul(c.Y!, c.R2 * Math.Sin(c.A1)))),
        _ => Nurbs.CurvePoint(c.N!, Nurbs.CurveDomain(c.N!).B),
    };

    public static Curve3 Reverse(Curve3 c) => c.Kind switch
    {
        "line" => new Curve3 { Kind = "line", A = c.B, B = c.A },
        // Mirror the angle: t -> -t with y -> -y keeps the points.
        "circle" => new Curve3 { Kind = c.Kind, C = c.C, X = c.X, Y = Nurbs.Mul(c.Y!, -1), R = c.R, R1 = c.R1, R2 = c.R2, A0 = -c.A1, A1 = -c.A0 },
        "ellipse" => new Curve3 { Kind = c.Kind, C = c.C, X = c.X, Y = Nurbs.Mul(c.Y!, -1), R = c.R, R1 = c.R1, R2 = c.R2, A0 = -c.A1, A1 = -c.A0 },
        _ => new Curve3 { Kind = "nurbs", N = Nurbs.ReverseCurve(c.N!) },
    };

    /// <summary>A curve as one NURBS (exact).</summary>
    public static NurbsCurve ToNurbs(Curve3 c) => c.Kind switch
    {
        "line" => Nurbs.LineCurve(c.A, c.B),
        "circle" => Nurbs.ArcCurve(c.C!, Nurbs.Mul(c.X!, c.R), Nurbs.Mul(c.Y!, c.R), c.A0, c.A1),
        "ellipse" => Nurbs.ArcCurve(c.C!, Nurbs.Mul(c.X!, c.R1), Nurbs.Mul(c.Y!, c.R2), c.A0, c.A1),
        _ => c.N!,
    };

    /// <summary>Joins curves end to end into one NURBS (degree raised to the highest, C0 joins).</summary>
    public static NurbsCurve JoinNurbs(List<NurbsCurve> list)
    {
        if (list.Count == 1) return Nurbs.ClampCurve(list[0]);
        var deg = list.Max(c => c.Degree);
        var t = 0.0;
        var parts = new List<NurbsCurve>();
        foreach (var c0 in list)
        {
            var c = Nurbs.ClampCurve(c0);
            while (c.Degree < deg) c = Nurbs.ElevateDegree(c);
            var dist = Nurbs.Distance(c.Poles[0], c.Poles[c.Poles.Length - 1]);
            var len = Math.Max(1e-9, dist == 0 || double.IsNaN(dist) ? 1 : dist);
            c = Nurbs.ReparamCurve(c, t, t + len);
            t += len;
            parts.Add(c);
        }
        var rational = parts.Any(c => c.Weights != null);
        var poles = parts[0].Poles.ToList();
        var weights = parts[0].Weights != null ? parts[0].Weights.ToList() : parts[0].Poles.Select(_ => 1.0).ToList();
        var knots = parts[0].Knots.Take(parts[0].Knots.Length - 1).ToList();
        foreach (var c in parts.Skip(1))
        {
            var w = c.Weights != null ? c.Weights.ToList() : c.Poles.Select(_ => 1.0).ToList();
            // Scale the weights so the shared pole has one weight (the curve is unchanged).
            var f = weights[weights.Count - 1] / w[0];
            w = w.Select(x => x * f).ToList();
            poles.AddRange(c.Poles.Skip(1));
            weights.AddRange(w.Skip(1));
            knots.AddRange(c.Knots.Skip(deg + 1).Take(Math.Max(0, c.Knots.Length - deg - 2)));
        }
        knots.Add(t);
        return new NurbsCurve { Degree = deg, Knots = knots.ToArray(), Poles = poles.ToArray(), Weights = rational ? weights.ToArray() : null };
    }

    /// <summary>Orders a loop head to tail, reversing pieces drawn the other way.</summary>
    internal static List<Curve3> OrientLoop(List<Curve3> loop, double tol)
    {
        var output = new List<Curve3>();
        for (var i = 0; i < loop.Count; i++)
        {
            var c = loop[i];
            if (output.Count > 0)
            {
                var prev = CurveEnd(output[output.Count - 1]);
                if (!Near(CurveStart(c), prev, tol) && Near(CurveEnd(c), prev, tol)) c = Reverse(c);
            }
            else if (loop.Count > 1)
            {
                // The first piece: it must lead into the second.
                var next = loop[1];
                var e = CurveEnd(c);
                if (!Near(e, CurveStart(next), tol) && !Near(e, CurveEnd(next), tol))
                {
                    var s = CurveStart(c);
                    if (Near(s, CurveStart(next), tol) || Near(s, CurveEnd(next), tol)) c = Reverse(c);
                }
            }
            output.Add(c);
        }
        return output;
    }

    internal static bool IsDegenerate(Curve3 c, double tol)
    {
        if (c.Kind == "line") return Near(c.A, c.B, tol);
        if (c.Kind == "circle") return c.R <= tol;
        if (c.Kind == "nurbs") return c.N!.Poles.All(p => Near(p, c.N.Poles[0], tol));
        return false;
    }

    // ---------- conversion ----------

    public static IgesModel ConvertIges(IgesFile file) => new Converter(file).Run();

    /// <summary>Converts for import, keeping 308/408 subfigure structure as an assembly when present.</summary>
    internal static IgesModel ConvertIgesForImport(IgesFile file, string name) => new Converter(file).Run(true, name);

    // ---------- recognising exact geometry ----------

    /// <summary>The boundary of a NURBS surface's whole domain, without collapsed sides.</summary>
    internal static Curve3[] NaturalLoop(NurbsSurface s, double tol)
    {
        var (u0, u1, v0, v1) = Nurbs.SurfaceDomain(s);
        var sides = new[]
        {
            Nurbs.IsoCurve(s, "u", v0),
            Nurbs.IsoCurve(s, "v", u1),
            Nurbs.ReverseCurve(Nurbs.IsoCurve(s, "u", v1)),
            Nurbs.ReverseCurve(Nurbs.IsoCurve(s, "v", u0)),
        };
        return sides.Where(c => !c.Poles.All(p => Nurbs.Distance(p, c.Poles[0]) <= tol))
            .Select(n => new Curve3 { Kind = "nurbs", N = n }).ToArray();
    }

    /// <summary>The normal of an exact surface at a point on it (as the kernel orients it), or null where it has none.</summary>
    internal static double[]? ExactNormal(Surf s, double[] p)
    {
        if (s.Kind == "plane") return s.Z;
        if (s.Kind != "cylinder" && s.Kind != "cone" && s.Kind != "sphere" && s.Kind != "torus") return null;
        var d = Nurbs.Sub(p, s.O);
        var h = Nurbs.Dot(d, s.Z);
        var radial = Nurbs.Sub(d, Nurbs.Mul(s.Z, h));
        var rho = Nurbs.Norm(radial);
        if (s.Kind == "sphere") return Nurbs.Norm(d) > 0 ? Nurbs.Unit(d) : null;
        if (!(rho > 0)) return null;
        if (s.Kind == "cylinder") return Nurbs.Mul(radial, 1 / rho);
        if (s.Kind == "cone") return Nurbs.Sub(Nurbs.Mul(radial, Math.Cos(s.Angle) / rho), Nurbs.Mul(s.Z, Math.Sin(s.Angle)));
        var n = Nurbs.Sub(d, Nurbs.Mul(radial, s.R / rho));
        return Nurbs.Norm(n) > 0 ? Nurbs.Unit(n) : null;
    }

    /// <summary>
    /// An exact surface recognised from a NURBS one, and whether it faces the same
    /// way: boundaries run counterclockwise about the file's surface normal, and
    /// the exact surface's own orientation (its axis) may be the other way round.
    /// </summary>
    internal static (Surf Surf, NurbsSurface Nurbs, bool Sense) WithSense(Surf surf, NurbsSurface n)
    {
        var (u0, u1, v0, v1) = Nurbs.SurfaceDomain(n);
        var samples = new[] { (0.5, 0.5), (0.31, 0.63), (0.71, 0.27) };
        foreach (var (fu, fv) in samples)
        {
            var u = u0 + (u1 - u0) * fu; var v = v0 + (v1 - v0) * fv;
            var hu = (u1 - u0) * 1e-6; var hv = (v1 - v0) * 1e-6;
            var su = Nurbs.Sub(Nurbs.SurfacePoint(n, u + hu, v), Nurbs.SurfacePoint(n, u - hu, v));
            var sv = Nurbs.Sub(Nurbs.SurfacePoint(n, u, v + hv), Nurbs.SurfacePoint(n, u, v - hv));
            var normal = Nurbs.Cross(su, sv);
            var want = ExactNormal(surf, Nurbs.SurfacePoint(n, u, v));
            // Skip a point where the NURBS is degenerate (a pole) or the exact surface has no normal.
            if (want == null || !(Nurbs.Norm(normal) > 1e-6 * Nurbs.Norm(su) * Nurbs.Norm(sv))) continue;
            var c = Nurbs.Dot(Nurbs.Unit(normal), want);
            if (Math.Abs(c) > 0.5) return (surf, n, c > 0);
        }
        return (surf, n, true);
    }

    /// <summary>A NURBS surface as a plane, cylinder, cone, sphere or torus when it is one (checked on a grid of points); else NURBS.</summary>
    internal static Surf RecogniseNurbs(NurbsSurface n, double tol)
    {
        var pts = n.Poles.SelectMany(row => row).ToList();
        var o = pts[0];
        var size = Math.Max(1e-9, pts.Max(p => Nurbs.Distance(p, o)));
        var eps = Math.Max(tol, size * 1e-9);
        double[]? x = null, z = null;
        foreach (var p in pts)
        {
            var d = Nurbs.Sub(p, o);
            if (x == null) { if (Nurbs.Norm(d) > eps * 100) x = Nurbs.Unit(d); continue; }
            var c = Nurbs.Cross(x, d);
            if (Nurbs.Norm(c) > eps * 100) { z = Nurbs.Unit(c); break; }
        }
        if (x == null) return new Surf { Kind = "nurbs", N = n };
        if (z == null) return new Surf { Kind = "nurbs", N = n };
        // Coplanar control points: a plane.
        var zz = z;
        if (pts.All(p => Math.Abs(Nurbs.Dot(Nurbs.Sub(p, o), zz)) <= eps))
            return new Surf { Kind = "plane", O = o, Z = zz, X = x };
        return Revolved(n, eps) ?? new Surf { Kind = "nurbs", N = n };
    }

    /// <summary>The circle through three points: centre, unit normal, radius (null when they are in a line).</summary>
    internal static (double[] C, double[] N, double R)? CircleThrough(double[] a, double[] b, double[] c)
    {
        var ab = Nurbs.Sub(b, a); var ac = Nurbs.Sub(c, a);
        var nn = Nurbs.Cross(ab, ac);
        var l2 = Nurbs.Dot(nn, nn);
        if (l2 < 1e-24 * Nurbs.Dot(ab, ab) * Nurbs.Dot(ac, ac) || l2 == 0) return null;
        var centre = Nurbs.Add(a, Nurbs.Mul(Nurbs.Add(Nurbs.Mul(Nurbs.Cross(nn, ab), Nurbs.Dot(ac, ac)), Nurbs.Mul(Nurbs.Cross(ac, nn), Nurbs.Dot(ab, ab))), 1 / (2 * l2)));
        return (centre, Nurbs.Unit(nn), Nurbs.Distance(centre, a));
    }

    /// <summary>
    /// A NURBS curve as the line or circular arc it is (exporters write both as
    /// B-splines; the exact type keeps edges recognisable), else unchanged.
    /// </summary>
    public static Curve3 RecogniseCurve(Curve3 c, double tol)
    {
        if (c.Kind != "nurbs") return c;
        var n = c.N!;
        var (t0, t1) = Nurbs.CurveDomain(n);
        const int N = 16;
        var pts = new double[N + 1][];
        for (var i = 0; i <= N; i++) pts[i] = Nurbs.CurvePoint(n, t0 + ((t1 - t0) * i) / N);
        var a = pts[0]; var b = pts[N];
        var size = Math.Max(1e-12, pts.Max(p => Nurbs.Distance(p, a)));
        var eps = Math.Max(tol, size * 1e-9);
        var chord = Nurbs.Distance(a, b);
        // A line: every point on the chord, in order.
        if (chord > eps * 10)
        {
            var d = Nurbs.Unit(Nurbs.Sub(b, a));
            var along = double.NegativeInfinity;
            var straight = true;
            foreach (var p in pts)
            {
                var s = Nurbs.Dot(Nurbs.Sub(p, a), d);
                if (Nurbs.Norm(Nurbs.Sub(Nurbs.Sub(p, a), Nurbs.Mul(d, s))) > eps || s < along - eps) { straight = false; break; }
                along = s;
            }
            if (straight && n.Poles.All(p => Nurbs.Norm(Nurbs.Cross(Nurbs.Sub(p, a), d)) <= eps * 10))
                return new Curve3 { Kind = "line", A = a, B = b };
        }
        // A circle through three of the points (a third of the way apart, so a closed one works too).
        var circle = CircleThrough(pts[0], pts[(int)Js.Round(N / 3.0)], pts[(int)Js.Round((2.0 * N) / 3.0)]);
        if (circle == null || circle.Value.R < eps * 100) return c;
        var cc = circle.Value.C; var cn = circle.Value.N; var cr = circle.Value.R;
        var mids = new double[2 * N][];
        for (var i = 0; i < 2 * N; i++) mids[i] = Nurbs.CurvePoint(n, t0 + ((t1 - t0) * (i + 0.5)) / (2 * N));
        if (pts.Concat(mids).Any(p => Math.Abs(Nurbs.Distance(p, cc) - cr) > eps || Math.Abs(Nurbs.Dot(Nurbs.Sub(p, cc), cn)) > eps)) return c;
        // Turning direction: the normal makes the points go counterclockwise.
        var x = Nurbs.Unit(Nurbs.Sub(a, cc));
        var z = cn;
        double Turn(double[] p, double[] q) => Nurbs.Dot(Nurbs.Cross(Nurbs.Sub(p, cc), Nurbs.Sub(q, cc)), z);
        if (Turn(pts[0], pts[1]) < 0) z = Nurbs.Mul(z, -1);
        var y = Nurbs.Cross(z, x);
        var angle = 0.0; var prev = 0.0;
        for (var i = 1; i <= N; i++)
        {
            var d = Nurbs.Sub(pts[i], cc);
            var t = Math.Atan2(Nurbs.Dot(d, y), Nurbs.Dot(d, x));
            var step = t - prev;
            while (step < -Math.PI) step += 2 * Math.PI;
            while (step > Math.PI) step -= 2 * Math.PI;
            // Always turning one way.
            if (step < -1e-9) return c;
            angle += step;
            prev = t;
        }
        if (angle < 1e-9) return c;
        return new Curve3 { Kind = "circle", C = cc, X = x, Y = y, R = cr, A0 = 0, A1 = Math.Min(angle, 2 * Math.PI) };
    }

    /// <summary>Distance from a point to an exact surface of revolution.</summary>
    internal static double OffSurface(Surf s, double[] p)
    {
        if (s.Kind == "plane" || s.Kind == "nurbs" || s.Kind == "revolution" || s.Kind == "extrusion") return double.PositiveInfinity;
        var d = Nurbs.Sub(p, s.O);
        var h = Nurbs.Dot(d, s.Z);
        var rho = Nurbs.Norm(Nurbs.Sub(d, Nurbs.Mul(s.Z, h)));
        switch (s.Kind)
        {
            case "cylinder": return Math.Abs(rho - s.R);
            case "cone": return Math.Abs((rho - (s.R + h * Math.Tan(s.Angle))) * Math.Cos(s.Angle));
            case "sphere": return Math.Abs(Nurbs.Norm(d) - s.R);
            case "torus": return Math.Abs(Hypot(rho - s.R, h) - s.Minor);
            default: return double.PositiveInfinity;
        }
    }

    /// <summary>
    /// A NURBS surface whose iso-curves one way are circles about one axis, as
    /// the cylinder, cone, sphere or torus it is (exporters write these as
    /// rational B-splines; the exact type keeps holes and fillets recognisable).
    /// </summary>
    private static Surf? Revolved(NurbsSurface n, double eps)
    {
        var (u0, u1, v0, v1) = Nurbs.SurfaceDomain(n);
        double[] At(string dir, double t, double s) => dir == "u"
            ? Nurbs.SurfacePoint(n, u0 + (u1 - u0) * t, v0 + (v1 - v0) * s)
            : Nurbs.SurfacePoint(n, u0 + (u1 - u0) * s, v0 + (v1 - v0) * t);
        var fracs = new[] { 0.0, 0.13, 0.31, 0.5, 0.69, 0.87, 1.0 };
        foreach (var dir in new[] { "u", "v" })
        {
            // Circles along `dir` at several positions across it.
            var circles = new List<(double[] C, double[] N, double R)>();
            var ok = true;
            foreach (var s in new[] { 0.07, 0.5, 0.93 })
            {
                // Not the two ends: on a full circle they are one point.
                var c = CircleThrough(At(dir, 0.1, s), At(dir, 0.45, s), At(dir, 0.8, s));
                if (c == null || fracs.Any(t => Math.Abs(Nurbs.Distance(At(dir, t, s), c.Value.C) - c.Value.R) > eps) || fracs.Any(t => Math.Abs(Nurbs.Dot(Nurbs.Sub(At(dir, t, s), c.Value.C), c.Value.N)) > eps))
                { ok = false; break; }
                circles.Add(c.Value);
            }
            if (!ok) continue;
            var Z = circles[0].N;
            if (circles.Any(c => Nurbs.Norm(Nurbs.Cross(c.N, Z)) > 1e-7)) continue;
            var O = circles[0].C;
            if (circles.Any(c => Nurbs.Norm(Nurbs.Cross(Nurbs.Sub(c.C, O), Z)) > eps)) continue;
            // The generatrix in (height along the axis, distance from it).
            var gen = fracs.Select(s =>
            {
                var p = At(dir, 0, s);
                var d = Nurbs.Sub(p, O);
                var h = Nurbs.Dot(d, Z);
                return (P: p, H: h, Rho: Nurbs.Norm(Nurbs.Sub(d, Nurbs.Mul(Z, h))));
            }).ToList();
            var radial = Nurbs.Sub(gen[3].P, Nurbs.Add(O, Nurbs.Mul(Z, gen[3].H)));
            var X = Nurbs.Norm(radial) > eps ? Nurbs.Unit(radial) : Perpendicular(Z);
            double[] Foot(double h) => Nurbs.Add(O, Nurbs.Mul(Z, h));
            Surf? cand = null;
            var first = gen[0]; var last = gen[gen.Count - 1];
            if (gen.All(g => Math.Abs(g.Rho - first.Rho) <= eps)) cand = new Surf { Kind = "cylinder", O = Foot(first.H), Z = Z, X = X, R = first.Rho };
            else if (Math.Abs(last.H - first.H) > eps)
            {
                var slope = (last.Rho - first.Rho) / (last.H - first.H);
                if (gen.All(g => Math.Abs(first.Rho + slope * (g.H - first.H) - g.Rho) <= eps))
                {
                    // The cone's axis points the way its radius grows.
                    cand = new Surf { Kind = "cone", O = Foot(first.H), Z = slope < 0 ? Nurbs.Mul(Z, -1) : Z, X = X, R = first.Rho, Angle = Math.Atan(Math.Abs(slope)) };
                }
            }
            if (cand == null)
            {
                // A circular generatrix: centred on the axis (sphere) or off it (torus).
                var c2 = CircleThrough(new double[] { first.H, first.Rho, 0 }, new double[] { gen[3].H, gen[3].Rho, 0 }, new double[] { last.H, last.Rho, 0 });
                if (c2 != null)
                {
                    var hc = c2.Value.C[0]; var rc = c2.Value.C[1];
                    cand = Math.Abs(rc) <= eps
                        ? new Surf { Kind = "sphere", O = Foot(hc), Z = Z, X = X, R = c2.Value.R }
                        : new Surf { Kind = "torus", O = Foot(hc), Z = Z, X = X, R = rc, Minor = c2.Value.R };
                }
            }
            if (cand == null) continue;
            var good = true;
            foreach (var a in fracs)
                foreach (var b in fracs)
                    if (good && OffSurface(cand, At(dir, a, b)) > eps * 10) good = false;
            if (good) return cand;
        }
        return null;
    }

    /// <summary>A surface of revolution as a cylinder, cone, sphere or torus when its generatrix allows.</summary>
    internal static Surf Revolution(Curve3 g, double[] o, double[] z, double tol)
    {
        (double H, double[] Foot, double R) ToAxis(double[] pnt)
        {
            var h = Nurbs.Dot(Nurbs.Sub(pnt, o), z);
            var foot = Nurbs.Add(o, Nurbs.Mul(z, h));
            return (h, foot, Nurbs.Distance(pnt, foot));
        }
        if (g.Kind == "line")
        {
            var d = Nurbs.Sub(g.B, g.A);
            var L = Nurbs.Norm(d);
            var A = ToAxis(g.A); var B = ToAxis(g.B);
            // Coplanar with the axis (a meridian line).
            var radial = Nurbs.Sub(g.A, A.Foot);
            var xr = Nurbs.Norm(radial) > tol ? Nurbs.Unit(radial) : Perpendicular(z);
            var off = Math.Abs(Nurbs.Dot(d, Nurbs.Cross(z, xr)));
            if (L > tol && off <= tol * 10)
            {
                if (Math.Abs(A.R - B.R) <= tol)
                    return A.R > tol
                        ? new Surf { Kind = "cylinder", O = A.Foot, Z = z, X = xr, R = A.R }
                        : new Surf { Kind = "revolution", Curve = g, O = o, Z = z };
                if (Math.Abs(A.H - B.H) <= tol) return new Surf { Kind = "plane", O = A.Foot, Z = z, X = xr };
                // Radius grows along the cone's own axis.
                var grows = (B.R - A.R) * (B.H - A.H) > 0;
                var zz = grows ? z : Nurbs.Mul(z, -1);
                var angle = Math.Atan2(Math.Abs(B.R - A.R), Math.Abs(B.H - A.H));
                return new Surf { Kind = "cone", O = A.Foot, Z = zz, X = xr, R = A.R, Angle = angle };
            }
        }
        if (g.Kind == "circle")
        {
            var n = Nurbs.Cross(g.X!, g.Y!);
            var C = ToAxis(g.C!);
            // The circle's plane contains the axis.
            if (Math.Abs(Nurbs.Dot(n, z)) <= 1e-9 && Math.Abs(Nurbs.Dot(Nurbs.Sub(g.C!, o), n)) <= tol)
            {
                var radial = Nurbs.Sub(g.C!, C.Foot);
                var xr = Nurbs.Norm(radial) > tol ? Nurbs.Unit(radial) : Perpendicular(z);
                if (C.R <= tol) return new Surf { Kind = "sphere", O = C.Foot, Z = z, X = xr, R = g.R };
                return new Surf { Kind = "torus", O = C.Foot, Z = z, X = xr, R = C.R, Minor = g.R };
            }
        }
        return new Surf { Kind = "revolution", Curve = g, O = o, Z = z };
    }

    /// <summary>A tabulated cylinder as a plane or cylinder when its directrix allows.</summary>
    internal static Surf Extrusion(Curve3 g, double[] d, double tol)
    {
        if (g.Kind == "line")
        {
            var z = Nurbs.Cross(Nurbs.Sub(g.B, g.A), d);
            if (Nurbs.Norm(z) > tol * tol) return new Surf { Kind = "plane", O = g.A, Z = Nurbs.Unit(z), X = Nurbs.Unit(Nurbs.Sub(g.B, g.A)) };
        }
        if (g.Kind == "circle")
        {
            var n = Nurbs.Cross(g.X!, g.Y!);
            if (Nurbs.Norm(Nurbs.Cross(n, Nurbs.Unit(d))) <= 1e-9) return new Surf { Kind = "cylinder", O = g.C!, Z = n, X = g.X!, R = g.R };
        }
        return new Surf { Kind = "extrusion", Curve = g, D = d };
    }

    private static double OrZero(double x) => x == 0 || double.IsNaN(x) ? 0 : x;

    private static readonly HashSet<int> FaceTypes = new() { 144, 143, 186, 108, 128, 118, 120, 122, 114, 408 };

    private sealed class Converter
    {
        private sealed class GeometrySource
        {
            public List<IgesEntity> Entities { get; init; } = new();
            public double[] BaseTransform { get; init; } = IDENT;
        }

        private readonly IgesFile file;
        private List<TrimmedFace> faces = new();
        private List<Brep> breps = new();
        private int skipped;
        private readonly List<string> problems = new();
        private readonly double tol;
        private double size;
        private readonly Dictionary<int, double[]> transforms = new();

        public Converter(IgesFile file)
        {
            this.file = file;
            tol = Math.Max(OrZero(file.Resolution) * file.Unit, 1e-6);
        }

        private IgesEntity ent(int de)
        {
            if (!file.Entities.TryGetValue(de, out var e)) throw new IgesError($"Entity {de} is missing");
            return e;
        }

        private static double p(IgesEntity e, int i, double fallback = 0) =>
            IgesParse.Num(i < e.Params.Length ? e.Params[i] : null, fallback);

        private static int ip(IgesEntity e, int i, double fallback = 0) =>
            IgesParse.Int(i < e.Params.Length ? e.Params[i] : null, fallback);

        /// <summary>The transform an entity's coordinates are placed with (its 124, after the parent's).</summary>
        private double[] placed(IgesEntity e, double[] parent) =>
            e.Transform > 0 ? Compose(parent, matrix(e.Transform)) : parent;

        private double[] matrix(int de, int depth = 0)
        {
            if (transforms.TryGetValue(de, out var hit)) return hit;
            var e = ent(de);
            if (e.Type != 124 || depth > 50) return IDENT;
            var defaults = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 };
            var v = new double[12];
            for (var i = 0; i < 12; i++) v[i] = p(e, i, defaults[i]);
            var m = e.Transform > 0 && e.Transform != de ? Compose(matrix(e.Transform, depth + 1), v) : v;
            transforms[de] = m;
            return m;
        }

        private void note(double[] pt)
        {
            foreach (var x in pt) size = Math.Max(size, Math.Abs(x));
        }

        public IgesModel Run(bool keepAssembly = false, string fallbackName = "")
        {
            var all = file.Entities.Values.ToList();
            var units = ScaleMat(file.Unit);
            bool IsRoot(IgesEntity e) => e.Subordinate == 0 || e.Subordinate == 2;
            var visible = all.Where(e => IsRoot(e) && !e.Blank).ToList();
            // Everything blanked: take what there is (some systems blank whole models).
            var roots = (visible.Any(e => FaceTypes.Contains(e.Type)) ? visible : all.Where(IsRoot).ToList()).Where(e => e.Use != 5).ToList();
            if (keepAssembly)
            {
                IgesAssemblyNode? assembly = null;
                try { assembly = BuildAssembly(roots, units, fallbackName); }
                catch (Exception err) when (err is not OutOfMemoryException) { assembly = null; }
                if (assembly != null)
                {
                    return new IgesModel
                    {
                        Assembly = assembly, Skipped = skipped, Problems = problems,
                        Resolution = OrZero(file.Resolution) * file.Unit, Size = size,
                    };
                }
                // An unreadable or non-similarity assembly is read flat; drop what the attempt recorded.
                faces.Clear();
                breps.Clear();
                skipped = 0;
                problems.Clear();
                size = 0;
            }
            foreach (var e in roots) root(e, units, 0);
            if (faces.Count == 0 && breps.Count == 0)
            {
                var curves = all.Any(e => e.Type == 100 || e.Type == 102 || e.Type == 104 || e.Type == 106 || e.Type == 110 || e.Type == 112 || e.Type == 126);
                throw new IgesError(skipped > 0
                    ? $"None of the surfaces in this IGES file could be read ({(problems.Count > 0 ? problems[0] : "unsupported entities")})."
                    : curves ? "This IGES file has only curves or points: there are no surfaces or solids to import." : "This IGES file has no surfaces or solids to import.");
            }
            return new IgesModel
            {
                Faces = faces, Breps = breps, Skipped = skipped, Problems = problems,
                Resolution = OrZero(file.Resolution) * file.Unit, Size = size,
            };
        }

        /// <summary>
        /// Builds the product tree from 408 instances and 308 definitions. Returns null when
        /// the file is not a real assembly, or when a placement cannot be a stepped similarity.
        /// </summary>
        private IgesAssemblyNode? BuildAssembly(List<IgesEntity> roots, double[] units, string fallbackName)
        {
            if (!roots.Any(e => e.Type == 408)) return null;
            var invUnits = ScaleMat(1.0 / file.Unit);
            var owned = new HashSet<int>();
            foreach (var d in file.Entities.Values)
            {
                if (d.Type != 308) continue;
                var count = ip(d, 2);
                for (var i = 0; i < count; i++) owned.Add(ip(d, 3 + i));
            }
            var synthetic = new IgesAssemblyNode { Name = CleanName(fallbackName, "Assembly") };
            var defs = new Dictionary<int, IgesAssemblyNode>();
            var sources = new Dictionary<IgesAssemblyNode, GeometrySource>();
            var active = new HashSet<int>();

            string DefName(IgesEntity def)
            {
                var raw = def.Params.Length > 1 ? def.Params[1] : "";
                var name = IgesParse.Holleriths(raw).Replace('\0', ' ').Trim();
                if (name.Length == 0 && raw.Length > 0) name = raw.Replace('\0', ' ').Trim();
                if (name.Length == 0) name = def.Label.Replace('\0', ' ').Trim();
                return name;
            }

            IgesAssemblyNode? BuildDef(int defId, int depth)
            {
                if (depth > 64 || !active.Add(defId)) return null;
                try
                {
                    if (defs.TryGetValue(defId, out var cached)) return cached;
                    if (!file.Entities.TryGetValue(defId, out var def) || def.Type != 308) return null;
                    var name = DefName(def);
                    var defD = placed(def, IDENT);
                    var baseTransform = Compose(units, defD);
                    var direct = new List<IgesEntity>();
                    var nested = new List<IgesEntity>();
                    var count = ip(def, 2);
                    for (var i = 0; i < count; i++)
                    {
                        if (!file.Entities.TryGetValue(ip(def, 3 + i), out var child)) continue;
                        if (child.Type == 408) nested.Add(child);
                        else if (child.Type != 308 && FaceTypes.Contains(child.Type)) direct.Add(child);
                    }
                    var occurrences = new List<IgesAssemblyOccurrence>();
                    foreach (var inst in nested)
                    {
                        var target = BuildDef(ip(inst, 0), depth + 1);
                        if (target == null) continue;
                        var place = InstancePlacement(inst, defD, units, invUnits);
                        occurrences.Add(new IgesAssemblyOccurrence { Name = target.Name, Target = target, Matrix = place });
                    }
                    IgesAssemblyNode node;
                    if (occurrences.Count == 0)
                    {
                        if (direct.Count == 0) return null;
                        node = new IgesAssemblyNode { Name = name.Length > 0 ? name : $"Part {defId}" };
                        sources[node] = new GeometrySource { Entities = direct, BaseTransform = baseTransform };
                    }
                    else
                    {
                        node = new IgesAssemblyNode { Name = name.Length > 0 ? name : $"Assembly {defId}" };
                        if (direct.Count > 0)
                        {
                            var part = new IgesAssemblyNode { Name = name.Length > 0 ? name : $"Part {defId}" };
                            sources[part] = new GeometrySource { Entities = direct, BaseTransform = baseTransform };
                            node.Occurrences.Add(new IgesAssemblyOccurrence { Name = part.Name, Target = part, Matrix = (double[])IDENT.Clone() });
                        }
                        node.Occurrences.AddRange(occurrences);
                    }
                    defs[defId] = node;
                    return node;
                }
                finally
                {
                    active.Remove(defId);
                }
            }

            var directRoots = new List<IgesEntity>();
            foreach (var e in roots)
            {
                if (owned.Contains(e.De)) continue;
                if (e.Type == 408)
                {
                    var target = BuildDef(ip(e, 0), 0);
                    if (target == null) continue;
                    var place = InstancePlacement(e, IDENT, units, invUnits);
                    synthetic.Occurrences.Add(new IgesAssemblyOccurrence { Name = target.Name, Target = target, Matrix = place });
                }
                else if (e.Type != 308 && FaceTypes.Contains(e.Type))
                {
                    directRoots.Add(e);
                }
            }
            if (directRoots.Count > 0)
            {
                var leaf = new IgesAssemblyNode { Name = CleanName(fallbackName, "Part") };
                sources[leaf] = new GeometrySource { Entities = directRoots, BaseTransform = units };
                synthetic.Occurrences.Add(new IgesAssemblyOccurrence { Name = leaf.Name, Target = leaf, Matrix = (double[])IDENT.Clone() });
            }
            if (synthetic.Occurrences.Count == 0) return null;
            if (synthetic.Occurrences.Count == 1 && !synthetic.Occurrences[0].Target.IsAssembly) return null;
            FillGeometry(synthetic, sources);
            return PruneAssembly(synthetic) ? synthetic : null;
        }

        private double[] InstancePlacement(IgesEntity inst, double[] parentDef, double[] units, double[] invUnits)
        {
            var sc = p(inst, 4, 1);
            if (sc == 0 || double.IsNaN(sc)) sc = 1;
            var local = new double[] { sc, 0, 0, p(inst, 1), 0, sc, 0, p(inst, 2), 0, 0, sc, p(inst, 3) };
            var rel = Compose(placed(inst, IDENT), local);
            var place = Compose(Compose(Compose(units, parentDef), rel), invUnits);
            if (!UsablePlacement(place)) throw new IgesError($"subfigure instance {inst.De} has a transform that is not a uniform positive scale with rotation");
            return place;
        }

        private static bool UsablePlacement(double[] m)
        {
            for (var i = 0; i < 12; i++) if (!double.IsFinite(m[i])) return false;
            var n0 = m[0] * m[0] + m[4] * m[4] + m[8] * m[8];
            var n1 = m[1] * m[1] + m[5] * m[5] + m[9] * m[9];
            var n2 = m[2] * m[2] + m[6] * m[6] + m[10] * m[10];
            if (!(n0 > 1e-24) || !(n1 > 1e-24) || !(n2 > 1e-24)) return false;
            var s0 = Math.Sqrt(n0); var s1 = Math.Sqrt(n1); var s2 = Math.Sqrt(n2);
            var hi = Math.Max(s0, Math.Max(s1, s2)); var lo = Math.Min(s0, Math.Min(s1, s2));
            if (hi - lo > 1e-5 * hi) return false;
            var d01 = m[0] * m[1] + m[4] * m[5] + m[8] * m[9];
            var d02 = m[0] * m[2] + m[4] * m[6] + m[8] * m[10];
            var d12 = m[1] * m[2] + m[5] * m[6] + m[9] * m[10];
            if (Math.Abs(d01) > 1e-5 * s0 * s1 || Math.Abs(d02) > 1e-5 * s0 * s2 || Math.Abs(d12) > 1e-5 * s1 * s2) return false;
            var det = m[0] * (m[5] * m[10] - m[6] * m[9]) - m[1] * (m[4] * m[10] - m[6] * m[8]) + m[2] * (m[4] * m[9] - m[5] * m[8]);
            return det > 0;
        }

        private void FillGeometry(IgesAssemblyNode assembly, Dictionary<IgesAssemblyNode, GeometrySource> sources)
        {
            var done = new HashSet<IgesAssemblyNode>();
            void Walk(IgesAssemblyNode node)
            {
                if (!done.Add(node)) return;
                if (sources.TryGetValue(node, out var src))
                {
                    var savedFaces = faces;
                    var savedBreps = breps;
                    faces = node.Faces;
                    breps = node.Breps;
                    try
                    {
                        foreach (var e in src.Entities) root(e, src.BaseTransform, 0);
                    }
                    finally
                    {
                        faces = savedFaces;
                        breps = savedBreps;
                    }
                }
                foreach (var occ in node.Occurrences) Walk(occ.Target);
            }
            Walk(assembly);
        }

        private static bool PruneAssembly(IgesAssemblyNode node)
        {
            var memo = new Dictionary<IgesAssemblyNode, bool>();
            bool Prune(IgesAssemblyNode n)
            {
                if (memo.TryGetValue(n, out var hit)) return hit;
                bool ok;
                if (!n.IsAssembly) ok = n.HasGeometry;
                else
                {
                    for (var i = n.Occurrences.Count - 1; i >= 0; i--)
                        if (!Prune(n.Occurrences[i].Target)) n.Occurrences.RemoveAt(i);
                    ok = n.Occurrences.Count > 0;
                }
                memo[n] = ok;
                return ok;
            }
            return Prune(node);
        }

        private static string CleanName(string? s, string fallback)
        {
            var t = (s ?? "").Replace('\0', ' ').Trim();
            return t.Length > 0 ? t : fallback;
        }

        private void fail(IgesEntity e, Exception err)
        {
            skipped++;
            var msg = err.Message;
            if (problems.Count < 20) problems.Add($"{e.Type}#{e.De}: {msg}");
        }

        private void root(IgesEntity e, double[] m, int depth)
        {
            if (depth > 20) return;
            try
            {
                switch (e.Type)
                {
                    case 144: trimmed(e, m); break;
                    case 143: bounded(e, m); break;
                    case 186: msbo(e, m); break;
                    case 108: if (e.Form == 1) boundedPlane(e, m); break;
                    // An untrimmed surface on its own is a face over its whole domain.
                    case 128: case 118: case 120: case 122: case 114: untrimmed(e, m); break;
                    case 408: instance(e, m, depth); break;
                }
            }
            catch (Exception err)
            {
                fail(e, err);
            }
        }

        // ----- faces -----

        private void trimmed(IgesEntity e, double[] parent)
        {
            var m = placed(e, parent);
            var (surf, nurbs, sense) = surface(ip(e, 0), m);
            var n1 = ip(e, 1); var n2 = ip(e, 2);
            var loops = new List<Curve3[]>();
            if (n1 == 0)
            {
                if (nurbs == null) throw new IgesError("an unbounded surface has no outer boundary");
                loops.Add(NaturalLoop(nurbs, tol));
            }
            else loops.Add(curveOnSurface(ip(e, 3), m, nurbs).ToArray());
            for (var i = 0; i < n2; i++) loops.Add(curveOnSurface(ip(e, 4 + i), m, nurbs).ToArray());
            addFace(surf, sense, loops);
        }

        private void bounded(IgesEntity e, double[] parent)
        {
            var m = placed(e, parent);
            var (surf, _, sense) = surface(ip(e, 1), m);
            var n = ip(e, 2);
            var loops = new List<Curve3[]>();
            for (var i = 0; i < n; i++)
            {
                var b = ent(ip(e, 3 + i));
                var bm = placed(b, m);
                var k = ip(b, 3);
                var loop = new List<Curve3>();
                var at = 4;
                for (var j = 0; j < k; j++)
                {
                    var crv = ip(b, at); var sense2 = ip(b, at + 1, 1); var nk = ip(b, at + 2);
                    var cs = curves(crv, bm);
                    if (sense2 == 2) cs = cs.AsEnumerable().Reverse().Select(Reverse).ToList();
                    loop.AddRange(cs);
                    at += 3 + nk;
                }
                loops.Add(loop.ToArray());
            }
            addFace(surf, sense, loops);
        }

        private void boundedPlane(IgesEntity e, double[] parent)
        {
            var m = placed(e, parent);
            var (surf, _, _) = surface(e.De, parent);
            var ptr = ip(e, 4);
            if (ptr == 0) return;
            addFace(surf, true, new List<Curve3[]> { curves(ptr, m).ToArray() });
        }

        private void untrimmed(IgesEntity e, double[] m)
        {
            var (surf, nurbs, sense) = surface(e.De, m);
            if (nurbs == null) throw new IgesError("an unbounded surface has no boundary");
            addFace(surf, sense, new List<Curve3[]> { NaturalLoop(nurbs, tol) });
        }

        private void addFace(Surf surface, bool sense, List<Curve3[]> loops)
        {
            var clean = new List<Curve3[]>();
            foreach (var l in loops)
            {
                var filtered = l.Where(c => !IsDegenerate(c, tol * 0.01)).Select(c => RecogniseCurve(c, tol)).ToList();
                var oriented = OrientLoop(filtered, Math.Max(tol * 10, 1e-4));
                if (oriented.Count > 0) clean.Add(oriented.ToArray());
            }
            if (clean.Count == 0) throw new IgesError("the face has no boundary");
            foreach (var l in clean) foreach (var c in l) note(CurveStart(c));
            faces.Add(new TrimmedFace { Surface = surface, Sense = sense, Loops = clean });
        }

        /// <summary>A 142's boundary as model-space curves; from the parameter-space curve when there is no model-space one.</summary>
        private List<Curve3> curveOnSurface(int de, double[] parent, NurbsSurface? nurbs)
        {
            var e = ent(de);
            if (e.Type != 142) return curves(de, parent);
            var m = placed(e, parent);
            var bptr = ip(e, 2); var cptr = ip(e, 3);
            if (cptr != 0)
            {
                try { return curves(cptr, m); }
                catch (Exception err)
                {
                    if (bptr == 0 || nurbs == null) throw;
                    Diagnostics.Report($"IGES: model-space boundary curve {cptr} of boundary {de} failed; parameter-space curve is used", err);
                }
            }
            if (bptr == 0 || nurbs == null) throw new IgesError("a boundary has no curve");
            var output = new List<Curve3>();
            foreach (var c2 in paramCurves(bptr))
            {
                var (a, b) = Nurbs.CurveDomain(c2);
                double[] ev(double t) { var q = Nurbs.CurvePoint(c2, t); return Nurbs.SurfacePoint(nurbs, q[0], q[1]); }
                output.Add(new Curve3 { Kind = "nurbs", N = Nurbs.FitCurve(ev, a, b, Math.Max(tol, 1e-7)) });
            }
            return output;
        }

        /// <summary>Curves in a surface's parameter space, as 2D NURBS.</summary>
        private List<NurbsCurve> paramCurves(int de) =>
            curves(de, IDENT, true).Select(c => Nurbs.MapCurve(ToNurbs(c), q => new[] { q[0], q[1] })).ToList();

        // ----- curves -----

        /// <summary>Model-space curve pieces in order (composites flattened).</summary>
        public List<Curve3> curves(int de, double[] parent, bool param = false, int depth = 0)
        {
            var e = ent(de);
            if (depth > 50) throw new IgesError("composite curves nest too deeply");
            var m = param ? IDENT : placed(e, parent);
            var s = ScaleOf(m);
            switch (e.Type)
            {
                case 110:
                    return new List<Curve3>
                    {
                        new() { Kind = "line", A = Apply(m, new[] { p(e, 0), p(e, 1), p(e, 2) }), B = Apply(m, new[] { p(e, 3), p(e, 4), p(e, 5) }) },
                    };
                case 100:
                {
                    var zt = p(e, 0);
                    var c = new[] { p(e, 1), p(e, 2) }; var a = new[] { p(e, 3), p(e, 4) }; var b = new[] { p(e, 5), p(e, 6) };
                    var r = Hypot(a[0] - c[0], a[1] - c[1]);
                    var a0 = Math.Atan2(a[1] - c[1], a[0] - c[0]);
                    var a1 = Math.Atan2(b[1] - c[1], b[0] - c[0]);
                    if (Hypot(a[0] - b[0], a[1] - b[1]) <= 1e-9 * Math.Max(1, r)) a1 = a0 + 2 * Math.PI;
                    while (a1 <= a0 + 1e-12) a1 += 2 * Math.PI;
                    var x = ApplyDir(m, new double[] { 1, 0, 0 }); var y = ApplyDir(m, new double[] { 0, 1, 0 });
                    return new List<Curve3>
                    {
                        new() { Kind = "circle", C = Apply(m, new[] { c[0], c[1], zt }), X = Nurbs.Unit(x), Y = Nurbs.Unit(y), R = r * s, A0 = a0, A1 = a1 },
                    };
                }
                case 102:
                {
                    var n = ip(e, 0);
                    var output = new List<Curve3>();
                    for (var i = 0; i < n; i++) output.AddRange(curves(ip(e, 1 + i), m, param, depth + 1));
                    return output;
                }
                case 104: return new List<Curve3> { conic(e, m) };
                case 106: return polyline(e, m);
                case 112: return new List<Curve3> { new() { Kind = "nurbs", N = Nurbs.MapCurve(parametricSpline(e), q => Apply(m, q)) } };
                case 126:
                {
                    var n = bspline(e);
                    return new List<Curve3> { new() { Kind = "nurbs", N = param ? n : Nurbs.MapCurve(n, q => Apply(m, q)) } };
                }
                case 116: throw new IgesError("a boundary is a single point");
                default: throw new IgesError($"curve type {e.Type} is not supported");
            }
        }

        private NurbsCurve bspline(IgesEntity e)
        {
            var K = ip(e, 0); var M = ip(e, 1);
            var poly = ip(e, 4) == 1;
            var nk = K + M + 2;
            if (K < 0 || M < 1 || K + 1 < M || nk > 1e7) throw new IgesError("a B-spline curve has invalid sizes");
            var at = 6;
            var knots = new double[nk];
            for (var i = 0; i < nk; i++) knots[i] = p(e, at + i);
            at += nk;
            var weights = new double[K + 1];
            for (var i = 0; i <= K; i++) weights[i] = p(e, at + i, 1);
            at += K + 1;
            var poles = new double[K + 1][];
            for (var i = 0; i <= K; i++) poles[i] = new[] { p(e, at + 3 * i), p(e, at + 3 * i + 1), p(e, at + 3 * i + 2) };
            at += 3 * (K + 1);
            var v0 = p(e, at, knots[M]); var v1 = p(e, at + 1, knots[K + 1]);
            var c = new NurbsCurve { Degree = M, Knots = knots, Poles = poles, Weights = poly || weights.All(w => w == 1) ? null : weights };
            if (c.Weights != null && weights.Any(w => !(w > 0))) throw new IgesError("a B-spline curve has invalid weights");
            return Nurbs.ClampCurve(c, Math.Min(v0, v1), Math.Max(v0, v1));
        }

        private NurbsCurve parametricSpline(IgesEntity e)
        {
            const int deg = 3;
            var ndim = ip(e, 2); var n = ip(e, 3);
            if (n < 1 || n > 1e6) throw new IgesError("a parametric spline has no segments");
            var T = new double[n + 1];
            for (var i = 0; i <= n; i++) T[i] = p(e, 4 + i);
            var at = 5 + n;
            var poles = new List<double[]>();
            var knots = new List<double> { T[0], T[0], T[0], T[0] };
            for (var i = 0; i < n; i++)
            {
                var h = T[i + 1] - T[i];
                var co = new double[12];
                for (var k = 0; k < 12; k++) co[k] = p(e, at + k);
                at += 12;
                // Power basis in s = t - T[i] to Bezier over [0, h].
                double[] Axis(int k)
                {
                    var a = co[4 * k]; var b = co[4 * k + 1] * h; var c = co[4 * k + 2] * h * h; var d = co[4 * k + 3] * h * h * h;
                    return new[] { a, a + b / 3, a + (2 * b) / 3 + c / 3, a + b + c + d };
                }
                var xs = Axis(0); var ys = Axis(1); var zs = ndim == 2 ? new double[] { 0, 0, 0, 0 } : Axis(2);
                var bez = new double[4][];
                for (var k = 0; k < 4; k++) bez[k] = new[] { xs[k], ys[k], zs[k] };
                if (i == 0) poles.Add(bez[0]);
                poles.Add(bez[1]); poles.Add(bez[2]); poles.Add(bez[3]);
                if (i < n - 1) { knots.Add(T[i + 1]); knots.Add(T[i + 1]); knots.Add(T[i + 1]); }
            }
            knots.Add(T[n]); knots.Add(T[n]); knots.Add(T[n]); knots.Add(T[n]);
            return new NurbsCurve { Degree = deg, Knots = knots.ToArray(), Poles = poles.ToArray(), Weights = null };
        }

        private Curve3 conic(IgesEntity e, double[] m)
        {
            var A = p(e, 0); var B = p(e, 1); var C = p(e, 2); var D = p(e, 3); var E = p(e, 4); var F = p(e, 5);
            var zt = p(e, 6); var x1 = p(e, 7); var y1 = p(e, 8); var x2 = p(e, 9); var y2 = p(e, 10);
            // Centre and axes of A x^2 + B xy + C y^2 + D x + E y + F = 0.
            var det = 4 * A * C - B * B;
            var theta = 0.5 * Math.Atan2(B, A - C);
            // The major axis along x' (the smaller coefficient there).
            double Along(double t) => A * Math.Pow(Math.Cos(t), 2) + B * Math.Cos(t) * Math.Sin(t) + C * Math.Pow(Math.Sin(t), 2);
            if (Math.Abs(Along(theta)) > Math.Abs(Along(theta + Math.PI / 2))) theta += Math.PI / 2;
            var cs = Math.Cos(theta); var sn = Math.Sin(theta);
            double[] Local(double x, double y, double cx, double cy) => new[] { (x - cx) * cs + (y - cy) * sn, -(x - cx) * sn + (y - cy) * cs };
            var s = ScaleOf(m);
            if (e.Form == 1 || (e.Form == 0 && det > 0))
            {
                var cx = (B * E - 2 * C * D) / det; var cy = (B * D - 2 * A * E) / det;
                var Fc = A * cx * cx + B * cx * cy + C * cy * cy + D * cx + E * cy + F;
                var Ar = A * cs * cs + B * cs * sn + C * sn * sn; var Cr = A * sn * sn - B * cs * sn + C * cs * cs;
                var ra = Math.Sqrt(-Fc / Ar); var rb = Math.Sqrt(-Fc / Cr);
                if (!(ra > 0) || !(rb > 0)) throw new IgesError("an ellipse has invalid coefficients");
                var p0 = Local(x1, y1, cx, cy); var p1 = Local(x2, y2, cx, cy);
                var a0 = Math.Atan2(p0[1] / rb, p0[0] / ra);
                var a1 = Math.Atan2(p1[1] / rb, p1[0] / ra);
                if (Hypot(x1 - x2, y1 - y2) <= 1e-9 * Math.Max(ra, rb)) a1 = a0 + 2 * Math.PI;
                while (a1 <= a0 + 1e-12) a1 += 2 * Math.PI;
                var X = Nurbs.Unit(ApplyDir(m, new double[] { cs, sn, 0 })); var Y = Nurbs.Unit(ApplyDir(m, new double[] { -sn, cs, 0 }));
                var c = Apply(m, new[] { cx, cy, zt });
                if (Math.Abs(ra - rb) <= 1e-12 * ra) return new Curve3 { Kind = "circle", C = c, X = X, Y = Y, R = ra * s, A0 = a0, A1 = a1 };
                return new Curve3 { Kind = "ellipse", C = c, X = X, Y = Y, R1 = ra * s, R2 = rb * s, A0 = a0, A1 = a1 };
            }
            // Parabolas and hyperbolas: sampled along x' or y' between the end points.
            double[] ev(double t)
            {
                // Solve the conic for the other coordinate near the straight path between the ends.
                var x = x1 + (x2 - x1) * t; var y = y1 + (y2 - y1) * t;
                // Newton along the conic's gradient from the chord point.
                var px = x; var py = y;
                for (var k = 0; k < 30; k++)
                {
                    var f = A * px * px + B * px * py + C * py * py + D * px + E * py + F;
                    var gx = 2 * A * px + B * py + D; var gy = B * px + 2 * C * py + E;
                    var g2 = gx * gx + gy * gy;
                    if (g2 < 1e-300) break;
                    px -= (f * gx) / g2; py -= (f * gy) / g2;
                    if (Math.Abs(f) < 1e-14) break;
                }
                return Apply(m, new[] { px, py, zt });
            }
            return new Curve3 { Kind = "nurbs", N = Nurbs.FitCurve(ev, 0, 1, Math.Max(tol, 1e-7)) };
        }

        private List<Curve3> polyline(IgesEntity e, double[] m)
        {
            var ipf = ip(e, 0); var n = ip(e, 1);
            if (n < 2 || n > 1e7) throw new IgesError("a polyline has too few points");
            var pts = new List<double[]>();
            if (ipf == 1)
            {
                var zt = p(e, 2);
                for (var i = 0; i < n; i++) pts.Add(new[] { p(e, 3 + 2 * i), p(e, 4 + 2 * i), zt });
            }
            else
            {
                var stride = ipf == 3 ? 6 : 3;
                for (var i = 0; i < n; i++) pts.Add(new[] { p(e, 2 + stride * i), p(e, 3 + stride * i), p(e, 4 + stride * i) });
            }
            var w = pts.Select(q => Apply(m, q)).ToList();
            if (e.Form == 63 && !Near(w[0], w[w.Count - 1], 1e-12)) w.Add(w[0]);
            var output = new List<Curve3>();
            for (var i = 0; i + 1 < w.Count; i++) if (!Near(w[i], w[i + 1], 1e-12)) output.Add(new Curve3 { Kind = "line", A = w[i], B = w[i + 1] });
            return output;
        }

        /// <summary>A curve entity as a single NURBS (composites joined).</summary>
        private (Curve3 Curve, NurbsCurve Nurbs) singleCurve(int de, double[] m)
        {
            var cs = OrientLoop(curves(de, m), Math.Max(tol * 10, 1e-6));
            if (cs.Count == 1) return (cs[0], ToNurbs(cs[0]));
            var n = JoinNurbs(cs.Select(ToNurbs).ToList());
            return (new Curve3 { Kind = "nurbs", N = n }, n);
        }

        // ----- surfaces -----

        /// <summary>A surface entity: its exact form for STEP, and NURBS where it has a parametrisation (for natural boundaries and parameter-space curves).</summary>
        private (Surf Surf, NurbsSurface? Nurbs, bool Sense) surface(int de, double[] parent)
        {
            var e = ent(de);
            var m = placed(e, parent);
            var s = ScaleOf(m);
            switch (e.Type)
            {
                case 128:
                {
                    var n = Nurbs.MapSurface(bsplineSurface(e), q => Apply(m, q));
                    return WithSense(RecogniseNurbs(n, tol), n);
                }
                case 108:
                {
                    var A = p(e, 0); var B = p(e, 1); var C = p(e, 2); var D = p(e, 3);
                    var l2 = A * A + B * B + C * C;
                    if (!(l2 > 0)) throw new IgesError("a plane has no normal");
                    var n = new double[] { A, B, C };
                    var o = Apply(m, Nurbs.Mul(n, D / l2));
                    var z = Nurbs.Unit(ApplyDir(m, n));
                    return (new Surf { Kind = "plane", O = o, Z = z, X = Perpendicular(z) }, null, true);
                }
                case 190: case 192: case 194: case 196: case 198: return (analytic(e, m, s), null, true);
                case 118:
                {
                    var c0 = singleCurve(ip(e, 0), m).Nurbs;
                    var c1 = singleCurve(ip(e, 1), m).Nurbs;
                    if (ip(e, 2) == 1) c1 = Nurbs.ReverseCurve(c1);
                    var n = Nurbs.RuledSurface(c0, c1);
                    if (n == null) throw new IgesError("a ruled surface could not be built");
                    return WithSense(RecogniseNurbs(n, tol), n);
                }
                case 120:
                {
                    var axes = curves(ip(e, 0), m);
                    var axis = axes.Count > 0 ? axes[0] : null;
                    if (axis == null || axis.Kind != "line") throw new IgesError("a surface of revolution has no axis line");
                    var g = singleCurve(ip(e, 1), m);
                    var a0 = p(e, 2); var a1 = p(e, 3, 2 * Math.PI);
                    var o = axis.A; var z = Nurbs.Unit(Nurbs.Sub(axis.B, axis.A));
                    var n = Nurbs.RevolveCurve(g.Nurbs, o, z, Math.Min(a0, a1), Math.Max(a0, a1));
                    return WithSense(Revolution(g.Curve, o, z, tol), n);
                }
                case 122:
                {
                    var g = singleCurve(ip(e, 0), m);
                    var end = Apply(m, new[] { p(e, 1), p(e, 2), p(e, 3) });
                    var d = Nurbs.Sub(end, CurveStart(g.Curve));
                    var n = Nurbs.ExtrudeCurve(Nurbs.ReparamCurve(g.Nurbs, 0, 1), d, 0, 1);
                    return WithSense(Extrusion(g.Curve, d, tol), n);
                }
                case 114:
                {
                    var n = Nurbs.MapSurface(parametricSurface(e), q => Apply(m, q));
                    return WithSense(RecogniseNurbs(n, tol), n);
                }
                case 140: throw new IgesError("offset surfaces are not supported");
                default: throw new IgesError($"surface type {e.Type} is not supported");
            }
        }

        private NurbsSurface bsplineSurface(IgesEntity e)
        {
            var K1 = ip(e, 0); var K2 = ip(e, 1); var M1 = ip(e, 2); var M2 = ip(e, 3);
            var poly = ip(e, 6) == 1;
            var n1 = K1 + M1 + 2; var n2 = K2 + M2 + 2;
            if (K1 < 0 || K2 < 0 || M1 < 1 || M2 < 1 || (long)(K1 + 1) * (K2 + 1) > 4000000) throw new IgesError("a B-spline surface has invalid sizes");
            var at = 9;
            var knotsU = new double[n1];
            for (var i = 0; i < n1; i++) knotsU[i] = p(e, at + i);
            at += n1;
            var knotsV = new double[n2];
            for (var i = 0; i < n2; i++) knotsV[i] = p(e, at + i);
            at += n2;
            var nu = K1 + 1; var nv = K2 + 1;
            var weights = new double[nu][];
            for (var i = 0; i < nu; i++) { weights[i] = new double[nv]; for (var j = 0; j < nv; j++) weights[i][j] = 1; }
            for (var j = 0; j < nv; j++) for (var i = 0; i < nu; i++) weights[i][j] = p(e, at + j * nu + i, 1);
            at += nu * nv;
            var poles = new double[nu][][];
            for (var i = 0; i < nu; i++) poles[i] = new double[nv][];
            for (var j = 0; j < nv; j++)
            {
                for (var i = 0; i < nu; i++)
                {
                    var k = at + 3 * (j * nu + i);
                    poles[i][j] = new[] { p(e, k), p(e, k + 1), p(e, k + 2) };
                }
            }
            at += 3 * nu * nv;
            var range = new[] { p(e, at, knotsU[M1]), p(e, at + 1, knotsU[K1 + 1]), p(e, at + 2, knotsV[M2]), p(e, at + 3, knotsV[K2 + 1]) };
            var rational = !poly && weights.Any(r => r.Any(w => w != 1));
            if (rational && weights.Any(r => r.Any(w => !(w > 0)))) throw new IgesError("a B-spline surface has invalid weights");
            var s = new NurbsSurface { DegU = M1, DegV = M2, KnotsU = knotsU, KnotsV = knotsV, Poles = poles, Weights = rational ? weights : null };
            return Nurbs.ClampSurface(s, new[] { Math.Min(range[0], range[1]), Math.Max(range[0], range[1]), Math.Min(range[2], range[3]), Math.Max(range[2], range[3]) });
        }

        /// <summary>
        /// 114: bicubic polynomial patches. Each patch has 16 coefficients per axis
        /// for s^k t^l (s = u - TU(i), t = v - TV(j)), listed with k varying
        /// fastest; patches are listed by u segment, then v segment, each list
        /// ending with an unused patch.
        /// </summary>
        private NurbsSurface parametricSurface(IgesEntity e)
        {
            var M = ip(e, 2); var N = ip(e, 3);
            if (M < 1 || N < 1 || (long)(M + 1) * (N + 1) > 1000000) throw new IgesError("a parametric spline surface has no patches");
            var TU = new double[M + 1];
            for (var i = 0; i <= M; i++) TU[i] = p(e, 4 + i);
            var TV = new double[N + 1];
            for (var i = 0; i <= N; i++) TV[i] = p(e, 5 + M + i);
            var at = 6 + M + N;
            var poles = new double[3 * M + 1][][];
            for (var i = 0; i < 3 * M + 1; i++) poles[i] = new double[3 * N + 1][];
            // Power basis to Bernstein for a cubic on [0, 1].
            var P = new[]
            {
                new double[] { 1, 0, 0, 0 },
                new double[] { 1, 1.0 / 3, 0, 0 },
                new double[] { 1, 2.0 / 3, 1.0 / 3, 0 },
                new double[] { 1, 1, 1, 1 },
            };
            for (var i = 0; i <= M; i++)
            {
                for (var j = 0; j <= N; j++)
                {
                    var @base = at;
                    at += 48;
                    if (i == M || j == N) continue;
                    var hu = TU[i + 1] - TU[i]; var hv = TV[j + 1] - TV[j];
                    double Coef(int ax, int k, int l) => p(e, @base + ax * 16 + l * 4 + k) * Math.Pow(hu, k) * Math.Pow(hv, l);
                    for (var r = 0; r < 4; r++)
                    {
                        for (var c = 0; c < 4; c++)
                        {
                            var pt = new double[3];
                            for (var ax = 0; ax < 3; ax++)
                            {
                                var v = 0.0;
                                for (var k = 0; k < 4; k++) for (var l = 0; l < 4; l++) v += P[r][k] * P[c][l] * Coef(ax, k, l);
                                pt[ax] = v;
                            }
                            poles[3 * i + r][3 * j + c] = pt;
                        }
                    }
                }
            }
            double[] Knots(double[] T) => new[] { T[0] }.Concat(T.SelectMany(t => new[] { t, t, t })).Append(T[T.Length - 1]).ToArray();
            return new NurbsSurface { DegU = 3, DegV = 3, KnotsU = Knots(TU), KnotsV = Knots(TV), Poles = poles, Weights = null };
        }

        private Surf analytic(IgesEntity e, double[] m, double s)
        {
            double[] Point(int de) { var q = ent(de); return Apply(placed(q, m), new[] { p(q, 0), p(q, 1), p(q, 2) }); }
            double[] Dir(int de) { var q = ent(de); return Nurbs.Unit(ApplyDir(placed(q, m), new[] { p(q, 0), p(q, 1), p(q, 2) })); }
            double[] Frame(double[] z, int refPtr)
            {
                if (refPtr == 0) return Perpendicular(z);
                var r = Dir(refPtr);
                var x = Nurbs.Sub(r, Nurbs.Mul(z, Nurbs.Dot(r, z)));
                return Nurbs.Norm(x) > 1e-12 ? Nurbs.Unit(x) : Perpendicular(z);
            }
            switch (e.Type)
            {
                case 190:
                {
                    var z = Dir(ip(e, 1));
                    return new Surf { Kind = "plane", O = Point(ip(e, 0)), Z = z, X = Frame(z, e.Form == 1 ? ip(e, 2) : 0) };
                }
                case 192:
                {
                    var z = Dir(ip(e, 1));
                    return new Surf { Kind = "cylinder", O = Point(ip(e, 0)), Z = z, X = Frame(z, e.Form == 1 ? ip(e, 3) : 0), R = p(e, 2) * s };
                }
                case 194:
                {
                    var z = Dir(ip(e, 1));
                    return new Surf { Kind = "cone", O = Point(ip(e, 0)), Z = z, X = Frame(z, e.Form == 1 ? ip(e, 4) : 0), R = p(e, 2) * s, Angle = (p(e, 3) * Math.PI) / 180 };
                }
                case 196:
                {
                    var z = e.Form == 1 && ip(e, 2) != 0 ? Dir(ip(e, 2)) : new double[] { 0, 0, 1 };
                    return new Surf { Kind = "sphere", O = Point(ip(e, 0)), Z = z, X = Frame(z, e.Form == 1 ? ip(e, 3) : 0), R = p(e, 1) * s };
                }
                default:
                {
                    var z = Dir(ip(e, 1));
                    return new Surf { Kind = "torus", O = Point(ip(e, 0)), Z = z, X = Frame(z, e.Form == 1 ? ip(e, 4) : 0), R = p(e, 2) * s, Minor = p(e, 3) * s };
                }
            }
        }

        // ----- solids -----

        private void msbo(IgesEntity e, double[] parent)
        {
            var m = placed(e, parent);
            var brep = new Brep();
            var vIndex = new Dictionary<string, int>();
            var eIndex = new Dictionary<string, int>();
            int Vertex(int list, int i)
            {
                var key = $"{list}:{i}";
                if (vIndex.TryGetValue(key, out var k)) return k;
                var v = ent(list);
                var vm = placed(v, m);
                var at = 1 + 3 * (i - 1);
                var pnt = Apply(vm, new[] { p(v, at), p(v, at + 1), p(v, at + 2) });
                note(pnt);
                k = brep.Vertices.Count;
                brep.Vertices.Add(pnt);
                vIndex[key] = k;
                return k;
            }
            int Edge(int list, int i)
            {
                var key = $"{list}:{i}";
                if (eIndex.TryGetValue(key, out var k)) return k;
                var el = ent(list);
                var em = placed(el, m);
                var at = 1 + 5 * (i - 1);
                var cs = curves(ip(el, at), em);
                var v0 = Vertex(ip(el, at + 1), ip(el, at + 2));
                var v1 = Vertex(ip(el, at + 3), ip(el, at + 4));
                var curve = RecogniseCurve(cs.Count == 1 ? cs[0] : new Curve3 { Kind = "nurbs", N = JoinNurbs(OrientLoop(cs, 1e-6).Select(ToNurbs).ToList()) }, tol);
                k = brep.Edges.Count;
                brep.Edges.Add(new BrepEdge { Curve = curve, V0 = v0, V1 = v1 });
                eIndex[key] = k;
                return k;
            }
            List<BrepFace> Shell(int de, bool sense)
            {
                var sh = ent(de);
                var sm = placed(sh, m);
                var n = ip(sh, 0);
                var output = new List<BrepFace>();
                for (var i = 0; i < n; i++)
                {
                    var fd = ip(sh, 1 + 2 * i);
                    var of = ip(sh, 2 + 2 * i, 1) == 1;
                    try
                    {
                        var f = ent(fd);
                        var fm = placed(f, sm);
                        var (surf, _, same) = surface(ip(f, 0), fm);
                        var nl = ip(f, 1);
                        var loops = new List<BrepEdgeRef[]>();
                        for (var l = 0; l < nl; l++)
                        {
                            var lp = ent(ip(f, 3 + l));
                            var ne = ip(lp, 0);
                            var loop = new List<BrepEdgeRef>();
                            var at = 1;
                            for (var k = 0; k < ne; k++)
                            {
                                var type = ip(lp, at); var list = ip(lp, at + 1); var ndx = ip(lp, at + 2); var o = ip(lp, at + 3, 1);
                                var nk = ip(lp, at + 4);
                                at += 5 + 2 * nk;
                                if (type == 1) continue; // a vertex loop
                                loop.Add(new BrepEdgeRef { E = Edge(list, ndx), Fwd = o == 1 });
                            }
                            if (loop.Count > 0) loops.Add(loop.ToArray());
                        }
                        if (loops.Count > 0) output.Add(new BrepFace { Surface = surf, Sense = (of == sense) == same, Loops = loops });
                    }
                    catch (Exception err)
                    {
                        fail(ent(fd), err);
                    }
                }
                return output;
            }
            brep.Shells.Add(Shell(ip(e, 0), ip(e, 1, 1) == 1));
            var nv = ip(e, 2);
            for (var i = 0; i < nv; i++) brep.Shells.Add(Shell(ip(e, 3 + 2 * i), ip(e, 4 + 2 * i, 1) == 1));
            if (brep.Shells[0].Count > 0) breps.Add(brep);
        }

        private void instance(IgesEntity e, double[] parent, int depth)
        {
            var def = ent(ip(e, 0));
            if (def.Type != 308) return;
            var sc = p(e, 4, 1);
            if (sc == 0 || double.IsNaN(sc)) sc = 1;
            var local = new double[] { sc, 0, 0, p(e, 1), 0, sc, 0, p(e, 2), 0, 0, sc, p(e, 3) };
            var m = Compose(placed(e, parent), local);
            var n = ip(def, 2);
            var dm = placed(def, m);
            for (var i = 0; i < n; i++)
                if (file.Entities.TryGetValue(ip(def, 3 + i), out var child)) root(child, dm, depth + 1);
        }
    }
}
