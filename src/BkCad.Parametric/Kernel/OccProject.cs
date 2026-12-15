// Ported from reference/everything/src/parametric/src/kernel/occ.ts (hidden-line projection) (AGPL-3.0-only).

using System.Globalization;
using System.Text;
using BkCad.Parametric.Model;
using OCC.Core.BRep;
using OCC.Core.BRepAdaptor;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepGProp;
using OCC.Core.BRepPrimAPI;
using OCC.Core.GCPnts;
using OCC.Core.GeomAbs;
using OCC.Core.gp;
using OCC.Core.HLRAlgo;
using OCC.Core.HLRBRep;
using OCC.Core.TopAbs;
using OCC.Core.TopExp;
using OCC.Core.TopoDS;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

public sealed class ProjectionLines
{
    public List<string> Visible { get; set; } = new();
    public List<string> Hidden { get; set; } = new();
    public double[]? Bounds { get; set; }
}

public static partial class Occ
{
    private readonly record struct P2(double X, double Y);

    private sealed class PathPiece
    {
        public P2 A;
        public P2 B;
        public string Fwd = "";
        public string Rev = "";
    }

    private static string Fmt(double v)
    {
        var s = (Math.Floor(v * 1e4 + 0.5) / 1e4).ToString(CultureInfo.InvariantCulture);
        return s == "-0" ? "0" : s;
    }

    private static string PtText(P2 p) => Fmt(p.X) + " " + Fmt(p.Y);

    /// <summary>
    /// A projected edge (in the projection plane, z = 0) as SVG path pieces with y pointing down:
    /// lines and arcs of circles and ellipses exactly, other curves as polylines within `tol`.
    /// Grows `box` ([minX, minY, maxX, maxY]) by the edge's exact extent when given.
    /// </summary>
    private static PathPiece? EdgePiece(Sh edge, double tol, double[]? box)
    {
        var ad = new BRepAdaptor_Curve(TopoDS.Edge(edge));
        void Grow(P2 p)
        {
            if (box == null) return;
            box[0] = Math.Min(box[0], p.X);
            box[1] = Math.Min(box[1], p.Y);
            box[2] = Math.Max(box[2], p.X);
            box[3] = Math.Max(box[3], p.Y);
        }
        P2 At(double u)
        {
            var p = ad.Value(u);
            return new P2(p.X(), -p.Y());
        }
        var f = ad.FirstParameter();
        var l = ad.LastParameter();
        if (!(l > f)) return null;
        var t = ad.GetType();
        if (t == GeomAbs_CurveType.GeomAbs_Line)
        {
            var a = At(f);
            var b = At(l);
            Grow(a);
            Grow(b);
            return new PathPiece { A = a, B = b, Fwd = "L" + PtText(b), Rev = "L" + PtText(a) };
        }
        if (t == GeomAbs_CurveType.GeomAbs_Circle || t == GeomAbs_CurveType.GeomAbs_Ellipse)
        {
            gp_Ax2 pos;
            double ra, rb;
            if (t == GeomAbs_CurveType.GeomAbs_Circle)
            {
                var conic = ad.Circle();
                pos = conic.Position();
                ra = conic.Radius();
                rb = ra;
            }
            else
            {
                var conic = ad.Ellipse();
                pos = conic.Position();
                ra = conic.MajorRadius();
                rb = conic.MinorRadius();
            }
            var loc = pos.Location();
            var xd = pos.XDirection();
            var yd = pos.YDirection();
            // On paper (y down): p(u) = c + ra cos(u) X + rb sin(u) Y.
            var c = new P2(loc.X(), -loc.Y());
            var X = new P2(xd.X(), -xd.Y());
            var Y = new P2(yd.X(), -yd.Y());
            P2 P(double u) => new(c.X + ra * Math.Cos(u) * X.X + rb * Math.Sin(u) * Y.X, c.Y + ra * Math.Cos(u) * X.Y + rb * Math.Sin(u) * Y.Y);
            // The extremes along x and y, where they fall within the arc.
            foreach (var u0 in new[] { Math.Atan2(rb * Y.X, ra * X.X), Math.Atan2(rb * Y.Y, ra * X.Y) })
                for (var u = u0 - 2 * Math.PI * Math.Ceiling((u0 - f) / (2 * Math.PI) + 1); u <= l; u += Math.PI)
                    if (u >= f) Grow(P(u));
            var a = P(f);
            var b = P(l);
            Grow(a);
            Grow(b);
            // From X toward Y is SVG's direction of positive angles (sweep flag 1) when X x Y > 0.
            var sweep = X.X * Y.Y - X.Y * Y.X > 0 ? 1 : 0;
            var rot = Fmt(Math.Atan2(X.Y, X.X) * 180 / Math.PI);
            string Arc(double from, double to, int s)
            {
                var large = Math.Abs(to - from) > Math.PI ? 1 : 0;
                return "A" + Fmt(ra) + " " + Fmt(rb) + " " + rot + " " + large + " " + s + " " + PtText(P(to));
            }
            if (l - f < 1.5 * Math.PI) return new PathPiece { A = a, B = b, Fwd = Arc(f, l, sweep), Rev = Arc(l, f, 1 - sweep) };
            // A whole circle or ellipse is two arcs (one arc cannot end where it starts).
            var m = (f + l) / 2;
            return new PathPiece { A = a, B = b, Fwd = Arc(f, m, sweep) + Arc(m, l, sweep), Rev = Arc(l, m, 1 - sweep) + Arc(m, f, 1 - sweep) };
        }
        var pts = new List<P2>();
        var us = new List<double>();
        var td = new GCPnts_TangentialDeflection(ad, f, l, 0.1, tol, 2, 1e-9, 1e-7);
        var n = td.NbPoints();
        for (var i = 1; i <= n; i++)
        {
            var q = td.Value(i);
            pts.Add(new P2(q.X(), -q.Y()));
            us.Add(td.Parameter(i));
        }
        if (pts.Count < 2) return null;
        foreach (var p in pts) Grow(p);
        if (box != null)
        {
            // The curve's extremes lie between the points drawn: find them (the overall dimensions
            // must not read short by the chord's sag).
            foreach (var (axis, sign) in new[] { (0, 1.0), (0, -1.0), (1, 1.0), (1, -1.0) })
            {
                var best = 0;
                for (var j = 0; j < pts.Count; j++)
                {
                    var qv = axis == 0 ? pts[j].X : pts[j].Y;
                    var cv = axis == 0 ? pts[best].X : pts[best].Y;
                    if (sign * qv > sign * cv) best = j;
                }
                var lo = us[Math.Max(0, best - 1)];
                var hi = us[Math.Min(us.Count - 1, best + 1)];
                for (var k = 0; k < 60 && hi - lo > 1e-12; k++)
                {
                    var m1 = lo + (hi - lo) / 3;
                    var m2 = hi - (hi - lo) / 3;
                    var p1 = At(m1);
                    var p2 = At(m2);
                    var v1 = axis == 0 ? p1.X : p1.Y;
                    var v2 = axis == 0 ? p2.X : p2.Y;
                    if (sign * v1 < sign * v2) lo = m1;
                    else hi = m2;
                }
                Grow(At((lo + hi) / 2));
            }
        }
        var fwd = new StringBuilder();
        for (var i = 1; i < pts.Count; i++) fwd.Append('L').Append(PtText(pts[i]));
        var rev = new StringBuilder();
        for (var i = pts.Count - 2; i >= 0; i--) rev.Append('L').Append(PtText(pts[i]));
        return new PathPiece { A = pts[0], B = pts[pts.Count - 1], Fwd = fwd.ToString(), Rev = rev.ToString() };
    }

    private static bool Near(P2 p, P2 q) => Math.Abs(p.X - q.X) < 1e-6 && Math.Abs(p.Y - q.Y) < 1e-6;

    /// <summary>The edges of a compound as SVG paths, joining edges that run on from one another.</summary>
    private static List<string> CompoundPaths(Sh comp, double tol, double[]? box)
    {
        var paths = new List<string>();
        if (comp.IsNull()) return paths;
        var ex = new TopExp_Explorer(comp, TopAbs_ShapeEnum.TopAbs_EDGE, TopAbs_ShapeEnum.TopAbs_SHAPE);
        var path = "";
        P2? end = null;
        while (ex.More())
        {
            var cur = ex.Current();
            var e = TopoDS.Edge(cur);
            ex.Next();
            var piece = EdgePiece(e, tol, box);
            if (piece == null) continue;
            if (end is { } en && Near(en, piece.A)) { path += piece.Fwd; end = piece.B; }
            else if (end is { } en2 && Near(en2, piece.B)) { path += piece.Rev; end = piece.A; }
            else
            {
                if (path.Length > 0) paths.Add(path);
                path = "M" + PtText(piece.A) + piece.Fwd;
                end = piece.B;
            }
        }
        if (path.Length > 0) paths.Add(path);
        return paths;
    }

    /// <summary>
    /// The seams of closed faces (where a revolved face's profile was) that lie along the silhouette
    /// seen from `dir`. The hidden-line algorithm draws no seam and finds no outline along one on a
    /// torus (or another surface it outlines numerically): a ring seen from the side lost half its
    /// outline. Each such seam comes back as fine line segments a hair outside the surface (on its own
    /// surface the algorithm hides it all), to be drawn as lines of their own; null when there are none.
    /// </summary>
    private static Sh? SilhouetteSeams(Sh shape, Vec3 dir, double hair)
    {
        var seen = new List<Sh>();
        var builder = new TopoDS_Builder();
        var outCompound = new TopoDS_Compound();
        builder.MakeCompound(outCompound);
        var any = false;
        var fx = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_FACE, TopAbs_ShapeEnum.TopAbs_SHAPE);
        while (fx.More())
        {
            var fc = fx.Current();
            fx.Next();
            var face = TopoDS.Face(fc);
            // Planes, cylinders, cones and spheres are outlined exactly, also along their seams.
            var sa = new BRepAdaptor_Surface(face, false);
            var st = sa.GetType();
            if (st is GeomAbs_SurfaceType.GeomAbs_Plane or GeomAbs_SurfaceType.GeomAbs_Cylinder or GeomAbs_SurfaceType.GeomAbs_Cone or GeomAbs_SurfaceType.GeomAbs_Sphere) continue;
            var ex = new TopExp_Explorer(face, TopAbs_ShapeEnum.TopAbs_EDGE, TopAbs_ShapeEnum.TopAbs_SHAPE);
            var gf = new BRepGProp_Face(face, false);
            var p = new gp_Pnt();
            var nv = new gp_Vec();
            var edgeSeen = new List<Sh>();
            while (ex.More())
            {
                var ec = ex.Current();
                ex.Next();
                var edge = TopoDS.Edge(ec);
                // A seam is in its face twice (once each way).
                if (!BRep_Tool.IsClosed(edge, face) || seen.Any(e => e.IsSame(edge))) continue;
                seen.Add(edge);
                edgeSeen.Add(edge);
                continue;
            }
            foreach (var edgeSh in edgeSeen)
            {
                var edge = TopoDS.Edge(edgeSh);
                var c2 = new BRepAdaptor_Curve2d(edge, face);
                var qs = new List<Vec3>();
                var ns = new List<Vec3>();
                var f = c2.FirstParameter();
                var l = c2.LastParameter();
                var isSeam = true;
                for (var i = 0; i <= 128; i++)
                {
                    var uv = c2.Value(f + ((l - f) * i) / 128);
                    gf.Normal(uv.X(), uv.Y(), ref p, ref nv);
                    var nrm = Xyz(nv);
                    var m = Vec.Len(nrm);
                    // At a pole the normal has no length and says nothing.
                    if (m > 1e-12 && Math.Abs(Vec.Dot(nrm, dir)) > 1e-6 * m) { isSeam = false; break; }
                    qs.Add(Xyz(p));
                    ns.Add(m > 1e-12 ? Vec.Scale(nrm, 1 / m) : new Vec3(0, 0, 0));
                }
                if (!isSeam || qs.Count < 2) continue;
                // Out by the hair, and by as much again as the curve sags between the points, so the
                // segments between them stay outside the surface too.
                var sag = 0.0;
                for (var i = 1; i + 1 < qs.Count; i++)
                {
                    var a = qs[i - 1];
                    var b = qs[i + 1];
                    var d = Vec.Sub(b, a);
                    var t = Math.Max(0, Math.Min(1, Vec.Dot(Vec.Sub(qs[i], a), d) / Math.Max(Vec.Dot(d, d), 1e-30)));
                    sag = Math.Max(sag, Vec.Dist(qs[i], new Vec3(a.X + t * d.X, a.Y + t * d.Y, a.Z + t * d.Z)));
                }
                var pts = new List<Vec3>();
                for (var i = 0; i < qs.Count; i++)
                    pts.Add(new Vec3(qs[i].X + (hair + sag) * ns[i].X, qs[i].Y + (hair + sag) * ns[i].Y, qs[i].Z + (hair + sag) * ns[i].Z));
                var ad = new BRepAdaptor_Curve(edge);
                if (ad.GetType() == GeomAbs_CurveType.GeomAbs_Circle)
                {
                    // A circle (a revolved arc's seam, a ring's) stays one: the same circle grown or shrunk by the hair.
                    var circ = ad.Circle();
                    var pos = circ.Position();
                    var loc = pos.Location();
                    var r = Vec.Dist(Vec.Add(qs[64], Vec.Scale(ns[64], hair)), Xyz(loc));
                    var gpCirc = new gp_Circ(pos, r);
                    var mk = new BRepBuilderAPI_MakeEdge(gpCirc, ad.FirstParameter(), ad.LastParameter());
                    builder.Add(outCompound, mk.Edge());
                    any = true;
                }
                else
                {
                    for (var i = 1; i < pts.Count; i++)
                    {
                        if (Vec.Dist(pts[i - 1], pts[i]) < 1e-9) continue;
                        var mk = new BRepBuilderAPI_MakeEdge(Pnt(pts[i - 1]), Pnt(pts[i]));
                        builder.Add(outCompound, mk.Edge());
                        any = true;
                    }
                }
            }
        }
        return any ? outCompound : null;
    }

    /// <summary>
    /// Visible and hidden lines of a shape seen from `dir` (toward the viewer) with `xAxis` across
    /// the paper, as SVG path data in model units with y pointing down, and the visible lines' extent.
    /// </summary>
    public static ProjectionLines ProjectShape(Sh shape, Vec3 dir, Vec3 xAxis, double tol, double hair, bool withHidden = true, bool smooth = true)
    {
        var origin = Pnt(new Vec3(0, 0, 0));
        var n = Gdir(dir);
        var vx = Gdir(xAxis);
        var ax = new gp_Ax2(origin, n, vx);
        var projector = new HLRAlgo_Projector(ax);
        var algo = new HLRBRep_Algo();
        Sh? seams = null;
        try
        {
            algo.Add(shape, 0);
            seams = SilhouetteSeams(shape, dir, hair);
            if (seams != null) algo.Add(seams, 0);
            algo.Projector(projector);
            algo.Update();
            algo.Hide();
            var toShape = new HLRBRep_HLRToShape(algo);
            var box = new[] { double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity };
            List<string> Lines(Func<Sh>[] getters, double[]? b, Sh? of)
            {
                var result = new List<string>();
                foreach (var get in getters)
                {
                    var comp = get();
                    result.AddRange(CompoundPaths(comp, tol, b));
                }
                return result;
            }
            var shapeArg = shape;
            // Sharp edges, smooth (tangent) edges and silhouettes.
            var visibleGetters = smooth
                ? new Func<Sh>[] { () => toShape.VCompound(shapeArg), () => toShape.Rg1LineVCompound(shapeArg), () => toShape.OutLineVCompound(shapeArg) }
                : new Func<Sh>[] { () => toShape.VCompound(shapeArg), () => toShape.OutLineVCompound(shapeArg) };
            var hiddenGetters = smooth
                ? new Func<Sh>[] { () => toShape.HCompound(shapeArg), () => toShape.Rg1LineHCompound(shapeArg), () => toShape.OutLineHCompound(shapeArg) }
                : new Func<Sh>[] { () => toShape.HCompound(shapeArg), () => toShape.OutLineHCompound(shapeArg) };
            var visible = Lines(visibleGetters, box, shape);
            var hidden = withHidden ? Lines(hiddenGetters, null, shape) : new List<string>();
            if (seams != null)
            {
                // The seams along the silhouette, drawn the hair outside it: their extent, less the hair, is the part's.
                var seamBox = new[] { double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity };
                visible.AddRange(Lines(new Func<Sh>[] { () => toShape.VCompound(seams) }, seamBox, seams));
                if (withHidden) hidden.AddRange(Lines(new Func<Sh>[] { () => toShape.HCompound(seams) }, null, seams));
                if (seamBox[0] <= seamBox[2])
                {
                    box[0] = Math.Min(box[0], seamBox[0] + hair);
                    box[1] = Math.Min(box[1], seamBox[1] + hair);
                    box[2] = Math.Max(box[2], seamBox[2] - hair);
                    box[3] = Math.Max(box[3], seamBox[3] - hair);
                }
            }
            return new ProjectionLines
            {
                Visible = visible,
                Hidden = hidden,
                Bounds = box[0] <= box[2] ? box : null,
            };
        }
        finally
        {
            try { for (var i = algo.NbShapes(); i >= 1; i--) algo.Remove(i); } catch { /* best effort */ }
        }
    }

    /// <summary>A half-space box: the part of `body` on the side of the plane through p that n points to ((x - p) . n >= 0).</summary>
    public static Sh HalfOf(Sh body, Vec3 p, Vec3 n, double size)
    {
        var z = Vec.Normalize(n);
        var x = Vec.Perpendicular(z);
        var y = Vec.Cross(z, x);
        var a = new gp_Pnt(-size, -size, 0);
        var b = new gp_Pnt(size, size, size);
        var mk = new BRepPrimAPI_MakeBox(a, b);
        var box = mk.Shape();
        var tr = new gp_Trsf();
        // Columns: the box's x, y and z axes in the model, then its origin.
        tr.SetValues(x.X, y.X, z.X, p.X, x.Y, y.Y, z.Y, p.Y, x.Z, y.Z, z.Z, p.Z);
        return Common(body, TransformShape(box, tr));
    }
}
