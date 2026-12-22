// Ported from reference/everything/src/parametric/src/kernel/iges.ts (AGPL-3.0-only).
// IGES export from the geometry kernel's B-rep, and the kernel half of IGES
// import (reading the converted faces, sewing them into solids).
//
// Export writes every face as a trimmed NURBS surface. Planes, cylinders,
// cones, spheres, tori and surfaces of revolution and extrusion become exact
// rational B-spline surfaces; B-spline surfaces are copied; anything else
// (offset surfaces) is interpolated within a tight tolerance. Each boundary is
// written twice, as model-space curves and as curves in the surface's
// parameter space, so readers can use either.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BkCad.Core;
using BkCad.ThreeD.Formats.Iges;
using OCC.Core.Adaptor3d;
using OCC.Core.BRep;
using OCC.Core.BRepAdaptor;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepExtrema;
using OCC.Core.BRepGProp;
using OCC.Core.BRepTools;
using OCC.Core.Geom;
using OCC.Core.Geom2d;
using OCC.Core.Geom2dConvert;
using OCC.Core.GeomAbs;
using OCC.Core.GeomConvert;
using OCC.Core.GProp;
using OCC.Core.gp;
using OCC.Core.IFSelect;
using OCC.Core.Message;
using OCC.Core.ShapeFix;
using OCC.Core.STEPCAFControl;
using OCC.Core.STEPControl;
using OCC.Core.TDataStd;
using OCC.Core.TDF;
using OCC.Core.TDocStd;
using OCC.Core.TopAbs;
using OCC.Core.TopExp;
using OCC.Core.TopLoc;
using OCC.Core.TopoDS;
using OCC.Core.XCAFApp;
using OCC.Core.XCAFDoc;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Kernel;

public sealed class IgesExportItem
{
    public Sh Shape { get; set; } = null!;
    public string? Name { get; set; }
    public string? Color { get; set; }
}

public sealed class IgesExportOptions
{
    public bool? Groups { get; set; }
    public DateTimeOffset? Date { get; set; }
}

public sealed class IgesImport
{
    /// <summary>The model as STEP text, for the regular import path.</summary>
    public string Step { get; set; } = "";
    public int Solids { get; set; }
    /// <summary>Surface bodies (open shells) that could not be closed into solids.</summary>
    public int Sheets { get; set; }
    public int Faces { get; set; }
    /// <summary>Faces that could not be read.</summary>
    public int Skipped { get; set; }
    public List<string> Problems { get; set; } = new();
}

/// <summary>IGES export from the kernel's B-rep and import through the converted STEP.</summary>
public static class Iges
{
    // ---------- reading OpenCascade geometry ----------

    private static double[] Expanded(int n, Func<int, double> knot, Func<int, int> mult)
    {
        var output = new List<double>();
        for (var i = 1; i <= n; i++) for (var m = mult(i); m > 0; m--) output.Add(knot(i));
        return output.ToArray();
    }

    private static double[] XyzArr(gp_Pnt p) => new[] { p.X(), p.Y(), p.Z() };
    private static double[] DirArr(gp_Dir d) => new[] { d.X(), d.Y(), d.Z() };

    /// <summary>A Geom_BSplineCurve's data, unfolded when periodic.</summary>
    private static NurbsCurve CurveData(Geom_BSplineCurve bc)
    {
        var c = bc;
        if (bc.IsPeriodic())
        {
            c = (Geom_BSplineCurve)bc.Copy();
            c.SetNotPeriodic();
        }
        var n = c.NbPoles();
        var poles = new double[n][];
        for (var i = 1; i <= n; i++)
        {
            var p = c.Pole(i);
            poles[i - 1] = new[] { p.X(), p.Y(), p.Z() };
        }
        var weights = c.IsRational() ? Enumerable.Range(0, n).Select(i => c.Weight(i + 1)).ToArray() : null;
        return new NurbsCurve
        {
            Degree = c.Degree(),
            Knots = Expanded(c.NbKnots(), i => c.Knot(i), i => c.Multiplicity(i)),
            Poles = poles,
            Weights = weights,
        };
    }

    /// <summary>A Geom2d_BSplineCurve's data, unfolded when periodic.</summary>
    private static NurbsCurve CurveData(Geom2d_BSplineCurve bc)
    {
        var c = bc;
        if (bc.IsPeriodic())
        {
            c = (Geom2d_BSplineCurve)bc.Copy();
            c.SetNotPeriodic();
        }
        var n = c.NbPoles();
        var poles = new double[n][];
        for (var i = 1; i <= n; i++)
        {
            var p = c.Pole(i);
            poles[i - 1] = new[] { p.X(), p.Y() };
        }
        var weights = c.IsRational() ? Enumerable.Range(0, n).Select(i => c.Weight(i + 1)).ToArray() : null;
        return new NurbsCurve
        {
            Degree = c.Degree(),
            Knots = Expanded(c.NbKnots(), i => c.Knot(i), i => c.Multiplicity(i)),
            Poles = poles,
            Weights = weights,
        };
    }

    /// <summary>A Geom_BSplineSurface's data, unfolded when periodic (on a copy: the model's surface is left alone).</summary>
    private static NurbsSurface SurfaceData(Geom_BSplineSurface bs)
    {
        var s = bs;
        if (bs.IsUPeriodic() || bs.IsVPeriodic())
        {
            s = (Geom_BSplineSurface)bs.Copy();
            if (s.IsUPeriodic()) s.SetUNotPeriodic();
            if (s.IsVPeriodic()) s.SetVNotPeriodic();
        }
        var nu = s.NbUPoles();
        var nv = s.NbVPoles();
        var rational = s.IsURational() || s.IsVRational();
        var poles = new double[nu][][];
        var weights = new double[nu][];
        for (var i = 1; i <= nu; i++)
        {
            var row = new double[nv][];
            var wr = new double[nv];
            for (var j = 1; j <= nv; j++)
            {
                var p = s.Pole(i, j);
                row[j - 1] = new[] { p.X(), p.Y(), p.Z() };
                wr[j - 1] = rational ? s.Weight(i, j) : 1;
            }
            poles[i - 1] = row;
            weights[i - 1] = wr;
        }
        return new NurbsSurface
        {
            DegU = s.UDegree(),
            DegV = s.VDegree(),
            KnotsU = Expanded(s.NbUKnots(), i => s.UKnot(i), i => s.UMultiplicity(i)),
            KnotsV = Expanded(s.NbVKnots(), i => s.VKnot(i), i => s.VMultiplicity(i)),
            Poles = poles,
            Weights = rational ? weights : null,
        };
    }

    /// <summary>A curve with a map from the original parameter to the NURBS parameter.</summary>
    private sealed class MappedCurve
    {
        public NurbsCurve C { get; set; } = null!;
        public Func<double, double> Map { get; set; } = Identity;
        public bool Affine { get; set; }
        public double[]? Breaks { get; set; }
    }

    private static double Identity(double t) => t;

    /// <summary>
    /// An adaptor curve (an edge's, or a swept surface's basis curve) on [t0, t1]
    /// as NURBS whose parameter is known: lines and B-splines keep theirs, arcs
    /// get the tangent half-angle map, anything else is interpolated.
    /// </summary>
    private static MappedCurve AdaptorCurve(Adaptor3d_Curve ad, double t0, double t1, double tol)
    {
        double[] Ev(double t) => XyzArr(ad.Value(t));
        var type = ad.GetType();
        try
        {
            if (type == GeomAbs_CurveType.GeomAbs_Line) return new MappedCurve { C = Nurbs.LineCurve(Ev(t0), Ev(t1), t0, t1), Map = Identity, Affine = true };
            if (type == GeomAbs_CurveType.GeomAbs_Circle || type == GeomAbs_CurveType.GeomAbs_Ellipse)
            {
                // From points: c + cos(t) e1 + sin(t) e2 is exact for both.
                var c = Nurbs.Mul(Nurbs.Add(Ev(0), Ev(Math.PI)), 0.5);
                var e1 = Nurbs.Sub(Ev(0), c);
                var e2 = Nurbs.Sub(Ev(Math.PI / 2), c);
                return new MappedCurve { C = Nurbs.ArcCurve(c, e1, e2, t0, t1), Map = t => Nurbs.AngleToParam(t0, t1, t), Affine = false, Breaks = ArcBreaks(t0, t1) };
            }
            if (type == GeomAbs_CurveType.GeomAbs_BSplineCurve)
            {
                var bc = ad.BSpline();
                return new MappedCurve { C = CurveData(bc), Map = Identity, Affine = true };
            }
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report($"IGES: exact conversion of curve type {type} failed; interpolating", err);
        }
        return new MappedCurve { C = Nurbs.FitCurve(Ev, t0, t1, tol), Map = Identity, Affine = true };
    }

    /// <summary>A face's surface as NURBS with the maps from its (u, v) to the NURBS parameters.</summary>
    private sealed class MappedSurface
    {
        public NurbsSurface S { get; set; } = null!;
        public Func<double, double> Mu { get; set; } = Identity;
        public Func<double, double> Mv { get; set; } = Identity;
        public bool AffineU { get; set; }
        public bool AffineV { get; set; }
        /// <summary>Where the maps are only C1 (arc piece boundaries): curves are interpolated piecewise between them.</summary>
        public double[]? BreaksU { get; set; }
        public double[]? BreaksV { get; set; }
    }

    /// <summary>The angles where arcCurve(..., a0, a1) changes piece.</summary>
    private static double[] ArcBreaks(double a0, double a1)
    {
        var n = Math.Max(1, (int)Math.Ceiling((a1 - a0) / (Math.PI / 2) - 1e-9));
        var output = new double[n - 1];
        for (var i = 0; i < n - 1; i++) output[i] = a0 + ((a1 - a0) * (i + 1)) / n;
        return output;
    }

    /// <summary>Joins clamped cubic curves end to end (C0 joins).</summary>
    private static NurbsCurve JoinCurves(List<NurbsCurve> parts)
    {
        if (parts.Count == 1) return parts[0];
        var p = parts[0].Degree;
        var poles = parts[0].Poles.ToList();
        var knots = parts[0].Knots.Take(parts[0].Knots.Length - 1).ToList();
        foreach (var c in parts.Skip(1))
        {
            poles.AddRange(c.Poles.Skip(1));
            knots.AddRange(c.Knots.Skip(p + 1).Take(c.Knots.Length - p - 2));
        }
        knots.Add(parts[^1].Knots[^1]);
        return new NurbsCurve { Degree = p, Knots = knots.ToArray(), Poles = poles.ToArray(), Weights = null };
    }

    /// <summary>
    /// Interpolates a mapped parameter-space curve, split where it crosses the
    /// maps' piece boundaries so each piece is smooth.
    /// </summary>
    private static NurbsCurve FitPieces(Func<double, double[]> raw, Func<double[], double[]> map, MappedSurface m, double f, double l, double ptol)
    {
        var cuts = new List<double>();
        const int N = 64;
        var samples = new double[N + 1][];
        for (var i = 0; i <= N; i++) samples[i] = raw(f + ((l - f) * i) / N);
        var sets = new[] { (K: 0, Breaks: m.BreaksU ?? Array.Empty<double>()), (K: 1, Breaks: m.BreaksV ?? Array.Empty<double>()) };
        foreach (var (k, breaks) in sets)
        {
            foreach (var b in breaks)
            {
                for (var i = 0; i < N; i++)
                {
                    var x0 = samples[i][k] - b;
                    var x1 = samples[i + 1][k] - b;
                    if (x0 == 0 || x0 * x1 >= 0) continue;
                    var lo = f + ((l - f) * i) / N;
                    var hi = f + ((l - f) * (i + 1)) / N;
                    var sLo = Math.Sign(x0);
                    for (var it = 0; it < 60; it++)
                    {
                        var mid = (lo + hi) / 2;
                        if (Math.Sign(raw(mid)[k] - b) == sLo) lo = mid;
                        else hi = mid;
                    }
                    cuts.Add((lo + hi) / 2);
                }
            }
        }
        var ts = new List<double> { f };
        ts.AddRange(cuts.Where(t => t > f + (l - f) * 1e-9 && t < l - (l - f) * 1e-9).OrderBy(t => t));
        ts.Add(l);
        var parts = new List<NurbsCurve>();
        for (var i = 0; i + 1 < ts.Count; i++)
        {
            if (ts[i + 1] - ts[i] <= (l - f) * 1e-9) continue;
            var a = ts[i];
            var b = ts[i + 1];
            parts.Add(Nurbs.FitCurve(t => map(raw(t)), a, b, ptol, 513));
        }
        return JoinCurves(parts);
    }

    private static MappedSurface FaceSurface(TopoDS_Face face, double u0, double u1, double v0, double v1, double tol)
    {
        var ad = new BRepAdaptor_Surface(face, true);
        double[] P(double u, double v) => XyzArr(ad.Value(u, v));
        double Handedness(double[] X, double[] Y, double[] Z) => Nurbs.Dot(Y, Nurbs.Cross(Z, X)) < 0 ? -1 : 1;
        Func<double, double> Angular(double a, double b) => t => Nurbs.AngleToParam(a, b, t);
        (double[] O, double[] X, double[] Y, double[] Z) Frame(gp_Ax3 ax3) =>
            (XyzArr(ax3.Location()), DirArr(ax3.XDirection()), DirArr(ax3.YDirection()), DirArr(ax3.Direction()));

        MappedSurface? Exact()
        {
            var t = ad.GetType();
            if (t == GeomAbs_SurfaceType.GeomAbs_Plane)
            {
                var pl = ad.Plane();
                var pos = pl.Position();
                var (O, X, Y, _) = Frame(pos);
                double[] At(double u, double v) => Nurbs.Add(O, Nurbs.Add(Nurbs.Mul(X, u), Nurbs.Mul(Y, v)));
                var s = new NurbsSurface
                {
                    DegU = 1,
                    DegV = 1,
                    KnotsU = new[] { u0, u0, u1, u1 },
                    KnotsV = new[] { v0, v0, v1, v1 },
                    Poles = new[] { new[] { At(u0, v0), At(u0, v1) }, new[] { At(u1, v0), At(u1, v1) } },
                    Weights = null,
                };
                return new MappedSurface { S = s, Mu = Identity, Mv = Identity, AffineU = true, AffineV = true };
            }
            if (t == GeomAbs_SurfaceType.GeomAbs_Cylinder)
            {
                var g = ad.Cylinder();
                var (O, X, Y, Z) = Frame(g.Position());
                var R = g.Radius();
                var h = Handedness(X, Y, Z);
                var gen = Nurbs.LineCurve(Nurbs.Add(O, Nurbs.Add(Nurbs.Mul(X, R), Nurbs.Mul(Z, v0))), Nurbs.Add(O, Nurbs.Add(Nurbs.Mul(X, R), Nurbs.Mul(Z, v1))), v0, v1);
                return new MappedSurface { S = Nurbs.RevolveCurve(gen, O, Z, u0, u1, h), Mu = Angular(u0, u1), Mv = Identity, AffineU = false, AffineV = true, BreaksU = ArcBreaks(u0, u1) };
            }
            if (t == GeomAbs_SurfaceType.GeomAbs_Sphere)
            {
                var g = ad.Sphere();
                var (O, X, Y, Z) = Frame(g.Position());
                var R = g.Radius();
                var h = Handedness(X, Y, Z);
                var gen = Nurbs.ArcCurve(O, Nurbs.Mul(X, R), Nurbs.Mul(Z, R), v0, v1);
                return new MappedSurface { S = Nurbs.RevolveCurve(gen, O, Z, u0, u1, h), Mu = Angular(u0, u1), Mv = Angular(v0, v1), AffineU = false, AffineV = false, BreaksU = ArcBreaks(u0, u1), BreaksV = ArcBreaks(v0, v1) };
            }
            if (t == GeomAbs_SurfaceType.GeomAbs_Cone)
            {
                // gp_Cone is not used: the frame comes from points on the surface.
                double[] Centre(double v) => Nurbs.Mul(Nurbs.Add(P(0, v), P(Math.PI, v)), 0.5);
                var Ca = Centre(v0);
                var Cb = Centre(v1);
                var Z = Nurbs.Unit(Nurbs.Sub(Cb, Ca));
                var va = Nurbs.Distance(P(0, v0), Ca) > Nurbs.Distance(P(0, v1), Cb) ? v0 : v1;
                var C = Centre(va);
                var X = Nurbs.Unit(Nurbs.Sub(P(0, va), C));
                var Y = Nurbs.Unit(Nurbs.Sub(P(Math.PI / 2, va), C));
                var gen = Nurbs.LineCurve(P(0, v0), P(0, v1), v0, v1);
                return new MappedSurface { S = Nurbs.RevolveCurve(gen, C, Z, u0, u1, Handedness(X, Y, Z)), Mu = Angular(u0, u1), Mv = Identity, AffineU = false, AffineV = true, BreaksU = ArcBreaks(u0, u1) };
            }
            if (t == GeomAbs_SurfaceType.GeomAbs_Torus)
            {
                var A = P(0, 0);
                var B = P(Math.PI, 0);
                var O = Nurbs.Mul(Nurbs.Add(A, B), 0.5);
                var X = Nurbs.Unit(Nurbs.Sub(A, O));
                var Y = Nurbs.Unit(Nurbs.Sub(P(Math.PI / 2, 0), O));
                var outer = Nurbs.Distance(A, O);
                var inner = Nurbs.Dot(Nurbs.Sub(P(0, Math.PI), O), X);
                var R = (outer + inner) / 2;
                var r = (outer - inner) / 2;
                var Z = Nurbs.Unit(Nurbs.Sub(P(0, Math.PI / 2), Nurbs.Add(O, Nurbs.Mul(X, R))));
                var gen = Nurbs.ArcCurve(Nurbs.Add(O, Nurbs.Mul(X, R)), Nurbs.Mul(X, r), Nurbs.Mul(Z, r), v0, v1);
                return new MappedSurface { S = Nurbs.RevolveCurve(gen, O, Z, u0, u1, Handedness(X, Y, Z)), Mu = Angular(u0, u1), Mv = Angular(v0, v1), AffineU = false, AffineV = false, BreaksU = ArcBreaks(u0, u1), BreaksV = ArcBreaks(v0, v1) };
            }
            if (t == GeomAbs_SurfaceType.GeomAbs_SurfaceOfRevolution)
            {
                var ax = ad.AxeOfRevolution();
                var O = XyzArr(ax.Location());
                var Z = DirArr(ax.Direction());
                var basis = ad.BasisCurve();
                var g = AdaptorCurve(basis, v0, v1, tol);
                return new MappedSurface { S = Nurbs.RevolveCurve(g.C, O, Z, u0, u1, 1), Mu = Angular(u0, u1), Mv = g.Map, AffineU = false, AffineV = g.Affine, BreaksU = ArcBreaks(u0, u1), BreaksV = g.Breaks };
            }
            if (t == GeomAbs_SurfaceType.GeomAbs_SurfaceOfExtrusion)
            {
                var D = DirArr(ad.Direction());
                var basis = ad.BasisCurve();
                var g = AdaptorCurve(basis, u0, u1, tol);
                return new MappedSurface { S = Nurbs.ExtrudeCurve(g.C, D, v0, v1), Mu = g.Map, Mv = Identity, AffineU = g.Affine, AffineV = true, BreaksU = g.Breaks };
            }
            if (t == GeomAbs_SurfaceType.GeomAbs_BSplineSurface)
            {
                var bs = ad.BSpline();
                return new MappedSurface { S = SurfaceData(bs), Mu = Identity, Mv = Identity, AffineU = true, AffineV = true };
            }
            if (t == GeomAbs_SurfaceType.GeomAbs_BezierSurface)
            {
                var bs = GeomConvert.SurfaceToBSplineSurface(BRep_Tool.Surface(face));
                return new MappedSurface { S = SurfaceData(bs), Mu = Identity, Mv = Identity, AffineU = true, AffineV = true };
            }
            return null;
        }

        MappedSurface? m = null;
        try { m = Exact(); }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report($"IGES: exact conversion of surface type {ad.GetType()} failed; interpolating", err);
            m = null;
        }
        // The conversion must reproduce the face's surface (located faces of
        // swept surfaces, and anything unexpected, fall back to interpolation).
        if (m != null)
        {
            var um = (u0 + u1) / 2;
            var vm = (v0 + v1) / 2;
            var samples = new[]
            {
                new[] { u0, v0 }, new[] { u1, v1 }, new[] { um, vm },
                new[] { u0 * 0.3 + u1 * 0.7, v0 * 0.8 + v1 * 0.2 },
                new[] { u0 * 0.9 + u1 * 0.1, v0 * 0.4 + v1 * 0.6 },
            };
            foreach (var s in samples)
            {
                var u = s[0];
                var v = s[1];
                if (Nurbs.Distance(Nurbs.SurfacePoint(m.S, m.Mu(u), m.Mv(v)), P(u, v)) > tol * 10) { m = null; break; }
            }
        }
        return m ?? new MappedSurface { S = Nurbs.FitSurface(P, u0, u1, v0, v1, tol), Mu = Identity, Mv = Identity, AffineU = true, AffineV = true };
    }

    private static bool IsReversed(Sh s) => s.Orientation() == TopAbs_Orientation.TopAbs_REVERSED;

    /// <summary>An edge's model-space curve along its own parameter.</summary>
    private static EdgeCurve EdgeCurveOf(Sh edgeShape, double tol)
    {
        var edge = TopoDS.Edge(edgeShape);
        var ad = new BRepAdaptor_Curve(edge);
        var f = ad.FirstParameter();
        var l = ad.LastParameter();
        double[] Ev(double t) => XyzArr(ad.Value(t));
        if (ad.GetType() == GeomAbs_CurveType.GeomAbs_Line) return new EdgeCurve { Line = new[] { Ev(f), Ev(l) } };
        NurbsCurve? c = null;
        try
        {
            double cf = 0, cl = 0;
            var r = BRep_Tool.Curve(edge, ref cf, ref cl);
            if (r == null) throw new InvalidOperationException();
            var tc = new Geom_TrimmedCurve(r, f, l, true, true);
            var bc = GeomConvert.CurveToBSplineCurve(tc);
            c = CurveData(bc);
            // Located edges and unexpected curves: the result must run between the edge's ends.
            if (Nurbs.Distance(c.Poles[0], Ev(f)) > tol * 10 || Nurbs.Distance(c.Poles[^1], Ev(l)) > tol * 10) c = null;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("IGES: exact edge curve conversion failed; interpolating", err);
            c = null;
        }
        return new EdgeCurve { Curve = c ?? Nurbs.FitCurve(Ev, f, l, tol) };
    }

    /// <summary>An edge's curve in the face's parameter space, mapped into the NURBS surface's parameters, along the edge's own parameter.</summary>
    private static (NurbsCurve C, double[] A, double[] B) EdgePcurve(Sh edgeShape, TopoDS_Face face, MappedSurface m, double ptol)
    {
        var edge = TopoDS.Edge(edgeShape);
        var ad = new BRepAdaptor_Curve2d(edge, face);
        var f = ad.FirstParameter();
        var l = ad.LastParameter();
        var c2 = ad.Curve();
        double[] Raw(double t) { var p = ad.Value(t); return new[] { p.X(), p.Y() }; }
        double[] Map(double[] p) => new[] { m.Mu(p[0]), m.Mv(p[1]) };
        double[] Ev(double t) => Map(Raw(t));
        var a = Ev(f);
        var b = Ev(l);
        var type = ad.GetType();
        if (type == GeomAbs_CurveType.GeomAbs_Line)
        {
            var p = Raw(f);
            var q = Raw(l);
            // The map acts on u and v separately: lines along u or v, and any line under affine maps, stay straight.
            var straight = Math.Abs(p[0] - q[0]) < 1e-12 || Math.Abs(p[1] - q[1]) < 1e-12 || (m.AffineU && m.AffineV);
            if (straight) return (Nurbs.LineCurve(a, b, f, l), a, b);
        }
        else if (m.AffineU && m.AffineV && c2 != null)
        {
            try
            {
                var tc = new Geom2d_TrimmedCurve(c2, f, l, true, true);
                var bc = Geom2dConvert.CurveToBSplineCurve(tc);
                var c = Nurbs.MapCurve(CurveData(bc), Map);
                if (Nurbs.Distance(Nurbs.CurvePoint(c, c.Knots[0]), a) < ptol && Nurbs.Distance(Nurbs.CurvePoint(c, c.Knots[^1]), b) < ptol) return (c, a, b);
            }
            catch (Exception err) when (err is not OutOfMemoryException)
            {
                Diagnostics.Report("IGES: parameter-space curve conversion failed; interpolating", err);
            }
        }
        return (FitPieces(Raw, Map, m, f, l, ptol), a, b);
    }

    private sealed class LoopEdge
    {
        public EdgeCurve? Model { get; set; }
        public NurbsCurve Param { get; set; } = null!;
        public double[] A { get; set; } = Array.Empty<double>();
        public double[] B { get; set; } = Array.Empty<double>();
    }

    /// <summary>Orders a wire's edges head to tail in the parameter plane (exploration order is not guaranteed).</summary>
    private static List<LoopEdge> Chain(List<LoopEdge> edges, double tol)
    {
        if (edges.Count < 2) return edges;
        var rest = edges.Skip(1).ToList();
        var output = new List<LoopEdge> { edges[0] };
        while (rest.Count > 0)
        {
            var tail = output[^1].B;
            var best = -1;
            var bestD = double.PositiveInfinity;
            for (var i = 0; i < rest.Count; i++)
            {
                var d = Nurbs.Distance(rest[i].A, tail);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (bestD > tol) return edges;
            output.Add(rest[best]);
            rest.RemoveAt(best);
        }
        return output;
    }

    private static EdgeCurve ReverseEdge(EdgeCurve e) =>
        e.Line != null ? new EdgeCurve { Line = new[] { e.Line[1], e.Line[0] } } : new EdgeCurve { Curve = Nurbs.ReverseCurve(e.Curve!) };

    private static IgesFace ConvertFace(Sh faceShape, double tol)
    {
        var face = TopoDS.Face(faceShape);
        Occ.UVBounds(face, out var UMin, out var UMax, out var VMin, out var VMax);
        if (!(UMax > UMin) || !(VMax > VMin)) throw new FeatureError("A face has no area");
        var m = FaceSurface(face, UMin, UMax, VMin, VMax, tol);
        var span = Math.Max(UMax - UMin, VMax - VMin);
        var ptol = span * 1e-8;
        var outer = BRepTools.OuterWire(face);
        var loops = new List<(bool Outer, List<LoopEdge> Edges)>();
        foreach (var w in SubShapesOriented(face, TopAbs_ShapeEnum.TopAbs_WIRE))
        {
            var edges = new List<LoopEdge>();
            foreach (var e in SubShapesOriented(w, TopAbs_ShapeEnum.TopAbs_EDGE))
            {
                var rev = IsReversed(e);
                var pc = EdgePcurve(e, face, m, ptol);
                var model = BRep_Tool.Degenerated(TopoDS.Edge(e)) ? null : EdgeCurveOf(e, tol);
                if (rev)
                {
                    edges.Add(new LoopEdge
                    {
                        Model = model != null ? ReverseEdge(model) : null,
                        Param = Nurbs.ReverseCurve(pc.C),
                        A = pc.B,
                        B = pc.A,
                    });
                }
                else
                {
                    edges.Add(new LoopEdge { Model = model, Param = pc.C, A = pc.A, B = pc.B });
                }
            }
            loops.Add((!outer.IsNull() && w.IsSame(outer), Chain(edges, span * 1e-6)));
        }
        loops = loops.OrderByDescending(l => l.Outer ? 1 : 0).ToList();
        var s = m.S;
        Func<NurbsCurve, NurbsCurve> fix = c => c;
        // A reversed face's normal is the surface's turned over: reverse U so the
        // written surface faces outwards (mirroring the loops back to counterclockwise).
        if (IsReversed(faceShape))
        {
            var (a, b, _, _) = Nurbs.SurfaceDomain(s);
            s = Nurbs.ReverseSurfaceU(s);
            fix = c => Nurbs.MapCurve(c, p => new[] { a + b - p[0], p[1] });
        }
        var output = loops.Where(l => l.Edges.Count > 0).Select(l => new IgesLoop
        {
            Model = l.Edges.Where(e => e.Model != null).Select(e => e.Model!).ToList(),
            Param = l.Edges.Select(e => fix(e.Param)).ToList(),
        }).ToList();
        return new IgesFace { Surface = s, Loops = output };
    }

    /// <summary>Sub-shapes with their orientation composed from the parent (seam edges appear twice).</summary>
    private static List<Sh> SubShapesOriented(Sh shape, TopAbs_ShapeEnum kind)
    {
        var output = new List<Sh>();
        var ex = new TopExp_Explorer(shape, kind, TopAbs_ShapeEnum.TopAbs_SHAPE);
        while (ex.More())
        {
            var cur = ex.Current();
            output.Add(kind == TopAbs_ShapeEnum.TopAbs_WIRE ? TopoDS.Wire(cur) : TopoDS.Edge(cur));
            ex.Next();
        }
        return output;
    }

    private static double SizeOf(List<Sh> shapes)
    {
        double d = 0;
        foreach (var s in shapes)
        {
            var b = Occ.Bbox(s);
            if (b is { } v) d = Math.Max(d, Vec.Dist(v.Min, v.Max));
        }
        return d != 0 ? d : 1;
    }

    private static double MaxTolerance(Sh shape)
    {
        double t = 0;
        foreach (var v in Occ.SubShapes(shape, TopoKind.vertex)) t = Math.Max(t, BRep_Tool.Tolerance(TopoDS.Vertex(v)));
        return t;
    }

    private static readonly Regex HexColorRe = new("^#?([0-9a-f]{6})$", RegexOptions.IgnoreCase);

    private static double[]? HexColor(string? c)
    {
        var m = HexColorRe.Match(c ?? "");
        if (!m.Success) return null;
        var n = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new[] { (n >> 16) / 255.0, ((n >> 8) & 255) / 255.0, (n & 255) / 255.0 };
    }

    /// <summary>An IGES file of the given bodies (millimetres). Assemblies put each body in a named group.</summary>
    public static byte[] Export(List<IgesExportItem> items, string name, IgesExportOptions? opts = null)
    {
        if (items.Count == 0) throw new FeatureError("There is no geometry to export");
        var size = SizeOf(items.Select(i => i.Shape).ToList());
        var tol = Math.Max(1e-7, size * 1e-8);
        var resolution = 1e-6;
        var bodies = new List<IgesBody>();
        foreach (var it in items)
        {
            resolution = Math.Max(resolution, MaxTolerance(it.Shape));
            var faces = Occ.SubShapes(it.Shape, TopoKind.face).Select(f => ConvertFace(f, tol)).ToList();
            bodies.Add(new IgesBody { Name = it.Name, Color = HexColor(it.Color), Faces = faces });
        }
        var safe = name.Trim();
        if (safe.Length == 0) safe = "Part";
        var text = IgesWrite.WriteIges(bodies, new IgesWriteOptions
        {
            Name = safe,
            FileName = safe + ".igs",
            Resolution = Math.Min(resolution, 0.01),
            Groups = opts?.Groups,
            Date = opts?.Date,
        });
        return Encoding.UTF8.GetBytes(text);
    }

    // ---------- import ----------

    private static double FaceArea(Sh face)
    {
        var p = new GProp_GProps();
        BRepGProp.SurfaceProperties(face, p, false, false);
        return Math.Abs(p.Mass());
    }

    /// <summary>Shells of a sewn result (a lone face becomes a shell of its own).</summary>
    private static List<Sh> ShellsOf(Sh shape)
    {
        var shells = Occ.SubShapes(shape, TopoKind.shell);
        var loose = Occ.SubShapes(shape, TopoKind.face, TopoKind.shell);
        foreach (var f in loose)
        {
            var b = new TopoDS_Builder();
            var sh = new TopoDS_Shell();
            b.MakeShell(sh);
            b.Add(sh, f);
            shells.Add(sh);
        }
        return shells;
    }

    /// <summary>A closed shell as a solid facing outwards, or null when the shell is open.</summary>
    private static Sh? SolidOf(Sh shell)
    {
        try
        {
            if (!BRep_Tool.IsClosed(shell)) return null;
            var fix = new ShapeFix_Solid();
            var solid = fix.SolidFromShell(TopoDS.Shell(shell));
            if (solid == null || solid.IsNull()) return null;
            return Occ.VolumeOf(solid) > 0 ? solid : null;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("IGES: shell could not be made solid", err);
            return null;
        }
    }

    /// <summary>
    /// Closed shells as solids: a shell inside another one is a hollow in it (its
    /// faces were written as loose surfaces, with nothing saying which side is
    /// material), and a shell inside a hollow is a solid again.
    /// </summary>
    private static List<Sh> NestSolids(List<Sh> solids, double tol)
    {
        if (solids.Count < 2) return solids;
        var items = solids.Select(s => (S: s, V: Occ.VolumeOf(s), Box: Occ.Bbox(s))).OrderByDescending(it => it.V).ToList();
        bool Inside((Vec3 Min, Vec3 Max)? a, (Vec3 Min, Vec3 Max)? b)
        {
            if (a is not { } x || b is not { } y) return false;
            return x.Min.X >= y.Min.X - 1e-9 && x.Min.Y >= y.Min.Y - 1e-9 && x.Min.Z >= y.Min.Z - 1e-9
                && x.Max.X <= y.Max.X + 1e-9 && x.Max.Y <= y.Max.Y + 1e-9 && x.Max.Z <= y.Max.Z + 1e-9;
        }
        var parent = Enumerable.Repeat(-1, items.Count).ToArray();
        for (var i = 1; i < items.Count; i++)
        {
            // The smallest larger shell around it.
            for (var j = i - 1; j >= 0; j--)
            {
                if (!Inside(items[i].Box, items[j].Box)) continue;
                var within = Enclosed(items[i].S, items[j].S, tol);
                bool isWithin;
                if (within == null)
                {
                    double shared = 0;
                    try { shared = Occ.VolumeOf(Occ.Common(items[j].S, items[i].S)); }
                    catch (Exception err) when (err is not OutOfMemoryException)
                    {
                        Diagnostics.Report("IGES: common volume of nested shells failed", err);
                        shared = 0;
                    }
                    isWithin = shared > items[i].V * 0.999;
                }
                else isWithin = within.Value;
                if (isWithin) { parent[i] = j; break; }
            }
        }
        int Depth(int i) => parent[i] < 0 ? 0 : 1 + Depth(parent[i]);
        var output = new List<Sh>();
        for (var i = 0; i < items.Count; i++)
        {
            if (Depth(i) % 2 != 0) continue;
            var holes = new List<(Sh S, double V)>();
            for (var k = 0; k < items.Count; k++) if (parent[k] == i) holes.Add((items[k].S, items[k].V));
            output.Add(holes.Count > 0 ? Hollowed(items[i].S, items[i].V, holes) : items[i].S);
        }
        return output;
    }

    /// <summary>Whether a point (a vertex) is inside or on a solid: the distance between them is zero then.</summary>
    private static bool Holds(Sh solid, Sh point, double tol)
    {
        var ext = new BRepExtrema_DistShapeShape();
        var progress = new Message_ProgressRange();
        ext.LoadS1(solid);
        ext.LoadS2(point);
        ext.Perform(progress);
        return ext.IsDone() && ext.Value() <= tol;
    }

    /// <summary>
    /// Whether one closed shell lies inside another, from some of its vertices
    /// (closed shells of one model do not cross); null when it has none.
    /// </summary>
    private static bool? Enclosed(Sh inner, Sh outer, double tol)
    {
        var vs = Occ.SubShapes(inner, TopoKind.vertex);
        if (vs.Count == 0) return null;
        var n = Math.Min(vs.Count, 8);
        for (var k = 0; k < n; k++) if (!Holds(outer, vs[(int)Math.Floor((double)(k * vs.Count) / n)], tol)) return false;
        return true;
    }

    /// <summary>
    /// A solid with hollows: its shell, and each hollow's shell turned inwards (no
    /// boolean, which is slow on spline surfaces and loses accuracy there).
    /// </summary>
    private static Sh Hollowed(Sh solid, double volume, List<(Sh S, double V)> holes)
    {
        var want = volume - holes.Sum(h => h.V);
        try
        {
            var mk = new BRepBuilderAPI_MakeSolid(TopoDS.Solid(solid));
            foreach (var h in holes)
                foreach (var sh in Occ.SubShapes(h.S, TopoKind.shell))
                    mk.Add(TopoDS.Shell(sh.Reversed()));
            var output = mk.Solid();
            if (output != null && !output.IsNull() && Math.Abs(Occ.VolumeOf(output) - want) <= 1e-6 * volume) return output;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("IGES: building a hollowed solid failed; cutting holes instead", err);
        }
        var body = solid;
        foreach (var h in holes) body = Occ.Cut(body, h.S);
        return body;
    }

    /// <summary>
    /// Reads an IGES file into STEP text: its faces are read by the kernel's STEP
    /// reader (which repairs small gaps), sewn into shells, and closed shells
    /// become solids. Subfigure assemblies keep their product tree and placements.
    /// </summary>
    public static IgesImport Import(string text, string name)
    {
        IgesModel model;
        try
        {
            model = IgesConvert.ConvertIgesForImport(IgesParse.ParseIges(text), name);
        }
        catch (IgesError e)
        {
            throw new FeatureError(e.Message);
        }
        var size = model.Size > 0 ? model.Size : 1;
        // Sew at the file's resolution where it gives a sensible one, else 0.1 micrometre; a gap of
        // up to 0.1 mm (and 0.1% of the model) is closed if the finer tolerances leave open edges.
        // Neither is more than 0.1% of the model: a small part's file can give a resolution
        // close to the size of its smaller edges, which would then be merged away.
        var coarse = Math.Min(0.1, size * 1e-3);
        var fine = Math.Min(Math.Min(Math.Max(model.Resolution, 1e-4), 0.01), coarse);
        if (model.Assembly != null) return ImportAssembly(model, model.Assembly, name, fine, coarse);
        var built = TryBuildShape(model.Faces, model.Breps, name, fine, coarse);
        if (built == null) throw new FeatureError("The IGES file contains no geometry that could be read");
        var (shape, solidCount, sheets, faceCount) = built.Value;
        return new IgesImport
        {
            Step = Encoding.UTF8.GetString(Occ.WriteStepShape(shape, name)),
            Solids = solidCount,
            Sheets = sheets,
            Faces = faceCount,
            Skipped = model.Skipped,
            Problems = model.Problems,
        };
    }

    private static (Sh Shape, int Solids, int Sheets, int Faces)? TryBuildShape(
        IReadOnlyList<TrimmedFace> modelFaces, IReadOnlyList<Brep> modelBreps, string name, double fine, double coarse)
    {
        var read = Occ.ReadStep(IgesStep.GeometryToStep(modelFaces, modelBreps, name, fine));
        var solids = Occ.SubShapes(read, TopoKind.solid);
        // Faces with no area (slivers some modellers leave where blends meet) bound
        // nothing: kept, they would come in as surfaces or specks of solid of their own.
        var loose = Occ.SubShapes(read, TopoKind.face, TopoKind.solid).Where(f => FaceArea(f) > fine * fine).ToList();
        var parts = new List<Sh>(solids);
        var sheets = 0;
        if (loose.Count > 0)
        {
            var best = Occ.Sew(loose, fine);
            var tried = fine;
            for (var t = fine * 10; best.Free > 0 && t <= coarse * 1.0001; t *= 10)
            {
                var next = Occ.Sew(loose, t);
                tried = t;
                if (next.Free < best.Free) best = next;
            }
            // The coarsest tolerance, unless the steps above ended on it.
            if (best.Free > 0 && coarse > tried * 1.0001)
            {
                var next = Occ.Sew(loose, coarse);
                if (next.Free < best.Free) best = next;
            }
            var closed = new List<Sh>();
            foreach (var sh in ShellsOf(best.Shape))
            {
                var solid = SolidOf(sh);
                if (solid != null) closed.Add(solid);
                else { parts.Add(sh); sheets++; }
            }
            parts.InsertRange(0, NestSolids(closed, fine));
        }
        if (parts.Count == 0) return null;
        Sh result = parts.Count == 1 ? parts[0] : Occ.Compound(parts);
        var solidCount = parts.Count - sheets;
        var repair = Occ.Repair(result);
        if (repair.Changed)
        {
            result = repair.Shape;
            var openShells = Occ.SubShapes(result, TopoKind.shell, TopoKind.solid).Count;
            var looseFaces = Occ.SubShapes(result, TopoKind.face, TopoKind.shell).Count;
            sheets = openShells + looseFaces;
            solidCount = Occ.SubShapes(result, TopoKind.solid).Count;
        }
        return (result, solidCount, sheets, Occ.SubShapes(result, TopoKind.face).Count);
    }

    private static IgesImport ImportAssembly(IgesModel model, IgesAssemblyNode root, string name, double fine, double coarse)
    {
        var leafShapes = new Dictionary<IgesAssemblyNode, Sh>();
        var leafStats = new Dictionary<IgesAssemblyNode, (int Solids, int Sheets, int Faces)>();
        var available = new Dictionary<IgesAssemblyNode, bool>();
        bool Prepare(IgesAssemblyNode n)
        {
            if (available.TryGetValue(n, out var known)) return known;
            bool ok;
            if (!n.IsAssembly)
            {
                var built = n.HasGeometry ? TryBuildShape(n.Faces, n.Breps, n.Name, fine, coarse) : null;
                ok = built != null;
                if (built is { } b)
                {
                    leafShapes[n] = b.Shape;
                    leafStats[n] = (b.Solids, b.Sheets, b.Faces);
                }
            }
            else
            {
                for (var i = n.Occurrences.Count - 1; i >= 0; i--)
                    if (!Prepare(n.Occurrences[i].Target)) n.Occurrences.RemoveAt(i);
                ok = n.Occurrences.Count > 0;
            }
            available[n] = ok;
            return ok;
        }
        if (!Prepare(root)) throw new FeatureError("The IGES file contains no geometry that could be read");
        (int Solids, int Sheets, int Faces) Totals(IgesAssemblyNode n)
        {
            if (!n.IsAssembly) return leafStats[n];
            (int Solids, int Sheets, int Faces) sum = (0, 0, 0);
            foreach (var occ in n.Occurrences)
            {
                var s = Totals(occ.Target);
                sum = (sum.Solids + s.Solids, sum.Sheets + s.Sheets, sum.Faces + s.Faces);
            }
            return sum;
        }
        var totals = Totals(root);
        return new IgesImport
        {
            Step = WriteAssemblyStep(root, leafShapes),
            Solids = totals.Solids,
            Sheets = totals.Sheets,
            Faces = totals.Faces,
            Skipped = model.Skipped,
            Problems = model.Problems,
        };
    }

    private static string WriteAssemblyStep(IgesAssemblyNode root, Dictionary<IgesAssemblyNode, Sh> leafShapes)
    {
        var app = XCAFApp_Application.GetApplication();
        var doc = new TDocStd_Document("MDTV-XCAF");
        app.InitDocument(doc);
        var shapeTool = XCAFDoc_DocumentTool.ShapeTool(doc.Main());
        var labels = new Dictionary<IgesAssemblyNode, TDF_Label>();
        TDF_Label LabelOf(IgesAssemblyNode n)
        {
            if (labels.TryGetValue(n, out var hit)) return hit;
            if (!n.IsAssembly)
            {
                var label = shapeTool.AddShape(leafShapes[n]);
                TDataStd_Name.Set(label, CleanStepName(n.Name, "Part"));
                labels[n] = label;
                return label;
            }
            var assemblyLabel = shapeTool.NewShape();
            labels[n] = assemblyLabel;
            TDataStd_Name.Set(assemblyLabel, CleanStepName(n.Name, "Assembly"));
            foreach (var occ in n.Occurrences)
            {
                var child = LabelOf(occ.Target);
                shapeTool.AddComponent(assemblyLabel, child, LocationOf(occ.Matrix));
            }
            return assemblyLabel;
        }
        LabelOf(root);
        shapeTool.UpdateAssemblies();
        var writer = new STEPCAFControl_Writer();
        writer.SetNameMode(true);
        writer.SetColorMode(false);
        if (!writer.Transfer(doc, STEPControl_StepModelType.STEPControl_AsIs)) throw new FeatureError("STEP export failed");
        using var ms = new MemoryStream();
        if (writer.WriteStream(ms) != IFSelect_ReturnStatus.IFSelect_RetDone) throw new FeatureError("STEP export failed");
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string CleanStepName(string? s, string fallback)
    {
        var t = (s ?? "").Replace('\0', ' ').Trim();
        return t.Length > 0 ? t : fallback;
    }

    private static TopLoc_Location LocationOf(double[] m)
    {
        var t = new gp_Trsf();
        t.SetValues(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11]);
        return new TopLoc_Location(t);
    }
}
