// Ported from reference/everything/src/parametric/src/kernel/sheetmetal.ts (AGPL-3.0-only).
// Sheet metal features and the flat pattern.
//
// Alongside the body, a sheet metal part keeps a model of its sheet built
// from the feature definitions: flat regions (panels) and the bends joining
// them. Every panel is a planar face in one common flat-pattern plane (z = 0,
// the sheet spanning z = 0..T) with the rigid placement that takes it to the
// folded part. A bend is a strip of the flat pattern, as wide as its bend
// allowance, between the panel it starts from (fixed) and the panel it
// carries (moving); the moving panel's placement is the fixed one's followed
// by the bend's motion. Features change both the body (with booleans, so cuts,
// fillets and holes made in between are kept) and this model, from which the
// flat pattern is laid out: panels where they are, bends as strips, with the
// body's material in each panel (holes and cuts through the sheet) found by
// sectioning it at the panel's mid-plane.

using System.Globalization;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;
using OCC.Core.BRepAdaptor;
using OCC.Core.BRepTools;
using OCC.Core.gp;
using OCC.Core.TopoDS;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

// ---- the sheet model ----

public sealed class SmPanel
{
    public string Id { get; set; } = "";
    /// <summary>Planar face in the flat-pattern plane (z = 0).</summary>
    public Sh Face { get; set; } = null!;
    /// <summary>Flat-pattern coordinates to the folded part.</summary>
    public Frame Xf { get; set; }
}

public sealed class SmBend
{
    public string Id { get; set; } = "";
    public string Feature { get; set; } = "";
    public string Fixed { get; set; } = "";
    public string Moving { get; set; } = "";
    /// <summary>Start of the bend line on the fixed panel, its direction u and the direction w across it toward the moving panel (flat).</summary>
    public Vec2 S0 { get; set; }
    public Vec2 U { get; set; }
    public Vec2 W { get; set; }
    public double Length { get; set; }
    /// <summary>Flat width (bend allowance).</summary>
    public double Width { get; set; }
    public double Angle { get; set; }
    public double Radius { get; set; }
    /// <summary>Bends toward +z of the flat pattern.</summary>
    public bool Up { get; set; }
}

public sealed class SheetParams : BendParams
{
    public string Relief { get; set; } = "rectangular";
    public double ReliefRatio { get; set; }
}

public sealed class SheetModel
{
    /// <summary>The Base Flange holding the parameters.</summary>
    public string Owner { get; set; } = "";
    public SheetParams P { get; set; } = new();
    public List<SmPanel> Panels { get; set; } = new();
    public List<SmBend> Bends { get; set; } = new();
}

/// <summary>What sheet metal features use of the model builder.</summary>
internal sealed class SheetHost
{
    public required Func<string, Exception> Fail { get; init; }
    public required Func<string?, string, Exception> Missing { get; init; }
    public required Action<string> Warn { get; init; }
    public required Func<string, BuildState, (List<Region> Regions, Frame Frame, SketchFeature Sketch)> SketchRegions { get; init; }
    public required Func<Region, Frame, Sh> RegionFace { get; init; }
    public required Func<List<Region>, Vec2, string> NearestSrc { get; init; }
    public required Action<string, BuildState, Sh, List<NamedFace>, bool, string?> ApplyTool { get; init; }
    public required Func<string, Sh, BuildState, List<NamedFace>, List<NamedFace>> NameFaces { get; init; }
    public required Func<BuildState, List<NamedEdge>> EdgesOf { get; init; }
    public required Func<EdgeRef, BuildState, int> ResolveEdge { get; init; }
}

// ---- rigid placements (Frame: o + x*px + y*py + n*pz) ----

public static class SmXf
{
    public static Vec3 Apply(Frame f, Vec3 p) => new(
        f.O.X + f.X.X * p.X + f.Y.X * p.Y + f.N.X * p.Z,
        f.O.Y + f.X.Y * p.X + f.Y.Y * p.Y + f.N.Y * p.Z,
        f.O.Z + f.X.Z * p.X + f.Y.Z * p.Y + f.N.Z * p.Z);

    public static Vec3 Dir(Frame f, Vec3 d) => new(
        f.X.X * d.X + f.Y.X * d.Y + f.N.X * d.Z,
        f.X.Y * d.X + f.Y.Y * d.Y + f.N.Y * d.Z,
        f.X.Z * d.X + f.Y.Z * d.Y + f.N.Z * d.Z);

    public static Vec3 Local(Frame f, Vec3 p)
    {
        var d = Vec.Sub(p, f.O);
        return new Vec3(Vec.Dot(d, f.X), Vec.Dot(d, f.Y), Vec.Dot(d, f.N));
    }

    public static Frame Inverse(Frame f)
    {
        var x = new Vec3(f.X.X, f.Y.X, f.N.X);
        var y = new Vec3(f.X.Y, f.Y.Y, f.N.Y);
        var n = new Vec3(f.X.Z, f.Y.Z, f.N.Z);
        return new Frame(new Vec3(-Vec.Dot(f.X, f.O), -Vec.Dot(f.Y, f.O), -Vec.Dot(f.N, f.O)), x, y, n);
    }

    /// <summary>a after b.</summary>
    public static Frame Compose(Frame a, Frame b) => new(Apply(a, b.O), Dir(a, b.X), Dir(a, b.Y), Dir(a, b.N));

    public static Sh Placed(Sh shape, Frame f)
    {
        var tr = new gp_Trsf();
        tr.SetValues(f.X.X, f.Y.X, f.N.X, f.O.X, f.X.Y, f.Y.Y, f.N.Y, f.O.Y, f.X.Z, f.Y.Z, f.N.Z, f.O.Z);
        return Occ.TransformShape(shape, tr);
    }
}

internal sealed class SheetMetalKit
{
    private readonly SheetHost h;
    public SheetMetalKit(SheetHost h) { this.h = h; }

    private sealed class Piece
    {
        public Sh Solid = null!;
        public List<NamedFace> Faces = new();
    }

    private sealed class FlangeSpec
    {
        public double Angle;
        public double Radius;
        /// <summary>How far the panel is cut back from the edge for the bend.</summary>
        public double Trim;
        /// <summary>Length of the flat part of the flange.</summary>
        public double Straight;
        public bool Flip;
        public double Offset1;
        public double Offset2;
    }

    private sealed class SheetEdgeSel
    {
        public SmPanel Panel = null!;
        public Vec2 P;
        public Vec2 U;
        public Vec2 W;
        public double L;
        public double T0;
        public double T1;
        public bool Top;
    }

    private static readonly Vec3 Ez = new(0, 0, 1);

    private static Vec3 Rotate(Vec3 v, Vec3 d, double a)
    {
        var c = Math.Cos(a);
        var s = Math.Sin(a);
        return Vec.Add(Vec.Add(Vec.Scale(v, c), Vec.Scale(Vec.Cross(d, v), s)), Vec.Scale(d, Vec.Dot(d, v) * (1 - c)));
    }

    private static Vec3 W3(Vec2 v) => new(v.X, v.Y, 0);

    private static Vec2 Add2(Vec2 a, Vec2 b, double k = 1) => new(a.X + b.X * k, a.Y + b.Y * k);

    private static double Dot2(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;

    /// <summary>Axis of a bend in the flat coordinates of its fixed panel.</summary>
    private static (Vec3 C, Vec3 D) BendAxis(SmBend b, double T) => (
        new Vec3(b.S0.X, b.S0.Y, b.Up ? T + b.Radius : -b.Radius),
        b.Up ? Vec.Cross(W3(b.W), Ez) : Vec.Cross(Ez, W3(b.W)));

    /// <summary>The bend's motion in flat coordinates: the moving side is moved back over the bend's width and turned about its axis.</summary>
    public static Frame BendMotion(SmBend b, double T)
    {
        var (c, d) = BendAxis(b, T);
        var a = b.Angle * Math.PI / 180;
        var shift = Vec.Scale(W3(b.W), -b.Width);
        return new Frame(Vec.Add(Rotate(Vec.Sub(shift, c), d, a), c), Rotate(new Vec3(1, 0, 0), d, a), Rotate(new Vec3(0, 1, 0), d, a), Rotate(Ez, d, a));
    }

    // ---- shapes ----

    private static Sh PolyFace(Vec3[] pts)
    {
        var edges = new List<Sh>();
        for (var i = 0; i < pts.Length; i++) edges.Add(Occ.MakeLine(pts[i], pts[(i + 1) % pts.Length]));
        return Occ.MakeFace(Occ.AssembleWire(edges));
    }

    /// <summary>Rectangle in the flat plane from a corner along two directions.</summary>
    private static Sh RectFace(Vec2 o, Vec2 u, double lu, Vec2 w, double lw, double z = 0)
    {
        Vec3 P(double a, double b) => new(o.X + u.X * a + w.X * b, o.Y + u.Y * a + w.Y * b, z);
        return PolyFace(new[] { P(0, 0), P(lu, 0), P(lu, lw), P(0, lw) });
    }

    private static Sh ExtrudeZ(Sh face, double from, double to)
    {
        var f = from != 0 ? Occ.Translated(face, new Vec3(0, 0, from)) : face;
        return Occ.BasicFaceExtrusion(f, new Vec3(0, 0, to - from));
    }

    /// <summary>The solid of a bend in its fixed panel's flat coordinates (z0, z1 widen it past the sheet).</summary>
    private static Sh BendSolid(SmBend b, double T, double z0 = 0, double? z1 = null)
    {
        var top = z1 ?? T;
        var (c, d) = BendAxis(b, T);
        Vec3 P(double t, double z) => new(b.S0.X + b.U.X * t, b.S0.Y + b.U.Y * t, z);
        var face = PolyFace(new[] { P(0, z0), P(b.Length, z0), P(b.Length, top), P(0, top) });
        return Occ.Revolution(face, c, d, b.Angle);
    }

    /// <summary>Faces of a fused flat region merged where they meet (the boolean leaves them apart).</summary>
    private static Sh Unified(Sh shape) => Occ.UnifySameDomain(shape);

    /// <summary>A flat face with its normal toward +z (faces of opposite sides are not merged).</summary>
    private static Sh FacingUp(Sh f) => Occ.DescribeFace(f).D.Z < 0 ? f.Reversed() : f;

    private static double Area(Sh s)
    {
        var total = 0.0;
        foreach (var f in Occ.SubShapes(s, TopoKind.face)) total += Occ.FaceProps(f).Area;
        return total;
    }

    /// <summary>Points along an edge (lines: its ends).</summary>
    private static List<Vec3> EdgePoints(Sh e, int n = 24)
    {
        var d = Occ.DescribeEdge(e);
        if (d.Type == "line") return new List<Vec3> { d.A, d.B };
        var ad = new BRepAdaptor_Curve(TopoDS.Edge(e));
        var f = ad.FirstParameter();
        var l = ad.LastParameter();
        var output = new List<Vec3>();
        for (var i = 0; i <= n; i++) output.Add(Occ.Xyz(ad.Value(f + (l - f) * i / n)));
        return output;
    }

    /// <summary>Whether a flat point lies inside a flat face (even-odd over its boundary).</summary>
    private static bool InsideFlat(Sh face, Vec2 q)
    {
        var inside = false;
        foreach (var e in Occ.SubShapes(face, TopoKind.edge))
        {
            var pts = EdgePoints(e);
            for (var i = 0; i + 1 < pts.Count; i++)
            {
                var a = pts[i];
                var b = pts[i + 1];
                if ((a.Y > q.Y) != (b.Y > q.Y) && q.X < a.X + (q.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y)) inside = !inside;
            }
        }
        return inside;
    }

    /// <summary>A solid made in flat coordinates, placed, with each face named by classify (looking at it in flat coordinates).</summary>
    private static Piece NamedPiece(string featId, Sh flat, Frame xf, Func<SurfDesc, string> classify)
    {
        var faces = new List<NamedFace>();
        foreach (var f in Occ.SubShapes(flat, TopoKind.face))
        {
            var name = $"{featId}:{classify(Occ.DescribeFace(f))}";
            var shape = SmXf.Placed(f, xf);
            faces.Add(new NamedFace { Shape = shape, Desc = Occ.DescribeFace(shape), Name = name, Feature = featId });
        }
        return new Piece { Solid = SmXf.Placed(flat, xf), Faces = faces };
    }

    private static bool Near(double a, double b, double tol) => Math.Abs(a - b) <= tol;

    // ---- dispatch ----

    public void Apply(Feature f, BuildState st)
    {
        switch (f)
        {
            case BaseFlangeFeature bf:
                if (st.Sheet != null) ApplyTab(bf, st);
                else ApplyBaseFlange(bf, st);
                return;
            case EdgeFlangeFeature ef:
                ApplyEdgeFlange(ef, st);
                return;
            case HemFeature hem:
                ApplyHem(hem, st);
                return;
            case SketchedBendFeature sb:
                ApplySketchedBend(sb, st);
                return;
        }
    }

    private double Num(Param v, string label)
    {
        double x;
        if (v.IsNumber) x = v.Number;
        else
        {
            var s = v.Text.Trim();
            if (s.Length == 0) x = 0;
            else if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) x = double.NaN;
        }
        if (!double.IsFinite(x)) throw h.Fail($"{label} has an invalid value");
        return x;
    }

    private SheetModel SheetOf(BuildState st, string what)
    {
        if (st.Sheet is null || st.Body is null) throw h.Fail($"{what} needs a sheet metal part. Start with a Base Flange.");
        return st.Sheet;
    }

    private static Vec3 ToWorld3(Frame f, Vec2 p) => Vec.Add(f.O, Vec.Add(Vec.Scale(f.X, p.X), Vec.Scale(f.Y, p.Y)));

    // ---- base flange ----

    private void ApplyBaseFlange(BaseFlangeFeature f, BuildState st)
    {
        var p = new SheetParams
        {
            Thickness = Num(f.Sm.Thickness, "Thickness"), Radius = Num(f.Sm.Radius, "Bend radius"), Allowance = f.Sm.Allowance,
            KFactor = Num(f.Sm.KFactor, "K-factor"), AllowanceValue = Num(f.Sm.AllowanceValue, "Bend allowance"), Relief = f.Sm.Relief,
            ReliefRatio = Num(f.Sm.ReliefRatio, "Relief ratio"),
        };
        var bad = Model.SheetMetal.SheetParamsError(p);
        if (bad != null) throw h.Fail(bad);
        if (p.Relief != "none" && !(p.ReliefRatio > 0)) throw h.Fail("The relief ratio must be greater than zero");
        if (!st.Sketches.TryGetValue(f.Sketch, out var sketch) || !st.Frames.TryGetValue(f.Sketch, out var frame)) throw h.Missing(f.Sketch, "profile sketch");
        var T = p.Thickness;
        if (Profiles.BuildProfiles(sketch.Entities).Regions.Count > 0)
        {
            // Closed profile: a flat plate.
            var (regions, _, _) = h.SketchRegions(f.Sketch, st);
            if (regions.Count != 1) throw h.Fail("A base flange needs one closed profile (it may have holes)");
            // Thickness along the sketch normal (or against it), its frame kept right-handed.
            var at = f.Flip ? new Frame(frame.O, frame.X, Vec.Scale(frame.Y, -1), Vec.Scale(frame.N, -1)) : frame;
            var xf0 = f.Mid ? at with { O = Vec.Sub(at.O, Vec.Scale(at.N, T / 2)) } : at;
            var flatFace = SmXf.Placed(h.RegionFace(regions[0], frame), SmXf.Inverse(at));
            var piece = NamedPiece(f.Id, ExtrudeZ(flatFace, 0, T), xf0, d =>
            {
                if (d.Type == "plane" && Math.Abs(d.D.Z) > 1 - 1e-6) return d.Center.Z < T / 2 ? "cap0" : "cap1";
                return "side:" + h.NearestSrc(regions, Vec.ToLocal(frame, SmXf.Apply(at, new Vec3(d.Center.X, d.Center.Y, 0))));
            });
            h.ApplyTool(f.Id, st, piece.Solid, piece.Faces, false, null);
            st.Sheet = new SheetModel { Owner = f.Id, P = p, Panels = new() { new SmPanel { Id = $"{f.Id}:p0", Face = flatFace, Xf = xf0 } }, Bends = new() };
            return;
        }
        // Open profile: thickened along the chain and extruded, with bends at the corners.
        var chain = Model.SheetMetal.OpenChain(sketch.Entities);
        if (chain.Error != null) throw h.Fail(chain.Error == "The profile is closed" ? "The sketch has no closed or open profile" : chain.Error);
        var zl = f.Mid ? T / 2 : f.Flip ? T : 0;
        var lay = Model.SheetMetal.LayoutOpenProfile(chain.Segs!, p, zl);
        if (lay.Error != null) throw h.Fail(lay.Error);
        var D = Num(f.Depth, "Depth");
        if (!(D > 0)) throw h.Fail("Depth must be greater than zero");
        // Flat y runs against the sketch normal, so a blind depth along the normal is y in [-D, 0].
        double y0, y1;
        if (f.DepthEnd == "midPlane") { y0 = -D / 2; y1 = D / 2; }
        else if (f.DepthFlip) { y0 = 0; y1 = D; }
        else { y0 = -D; y1 = 0; }
        var r0 = lay.Runs![0];
        var d0 = Vec.Normalize(Vec.Sub(ToWorld3(frame, Add2(r0.A, r0.D)), ToWorld3(frame, r0.A)));
        var nL = Vec.Cross(frame.N, d0);
        var xf = new Frame(Vec.Sub(ToWorld3(frame, r0.A), Vec.Add(Vec.Scale(nL, zl), Vec.Scale(d0, r0.X0))), d0, Vec.Scale(frame.N, -1), nL);
        var panels = new List<SmPanel>();
        var bends = new List<SmBend>();
        var pieces = new List<Piece>();
        var last = lay.Runs.Count - 1;
        string CapName(double y) => Near(y, f.DepthEnd == "midPlane" ? y0 : 0, 1e-6 * D) ? "cap0" : "cap1";
        for (var i = 0; i < lay.Runs.Count; i++)
        {
            var run = lay.Runs[i];
            var face = RectFace(new Vec2(run.X0, y0), new Vec2(1, 0), run.X1 - run.X0, new Vec2(0, 1), y1 - y0);
            var id = $"{f.Id}:p{i}";
            panels.Add(new SmPanel { Id = id, Face = face, Xf = xf });
            var ii = i;
            pieces.Add(NamedPiece(f.Id, ExtrudeZ(face, 0, T), xf, d =>
            {
                if (Math.Abs(d.D.Z) > 1 - 1e-6) return $"{run.Src}:{(d.Center.Z < T / 2 ? "a" : "b")}";
                if (Math.Abs(d.D.Y) > 1 - 1e-6) return CapName(d.Center.Y);
                if (ii == 0 && Near(d.Center.X, run.X0, 1e-6 * D)) return "end0";
                if (ii == last && Near(d.Center.X, run.X1, 1e-6 * D)) return "end1";
                return $"{run.Src}:joint";
            }));
            if (i == last) continue;
            var lb = lay.Bends![i];
            var b = new SmBend
            {
                Id = $"{f.Id}:b{i}", Feature = f.Id, Fixed = id, Moving = $"{f.Id}:p{i + 1}", S0 = new Vec2(lb.X, y0), U = new Vec2(0, 1), W = new Vec2(1, 0), Length = y1 - y0,
                Width = lb.Width, Angle = lb.Angle, Radius = lb.Radius, Up = lb.Up,
            };
            bends.Add(b);
            pieces.Add(NamedPiece(f.Id, BendSolid(b, T), xf, d =>
            {
                if (d.Type == "cylinder") return $"bend:{lb.Src}:{(Near(d.R, b.Radius, 1e-6 * T + 1e-9) ? "in" : "out")}";
                if (d.Type == "plane" && Math.Abs(d.D.Y) > 1 - 1e-6) return CapName(d.Center.Y);
                return $"bend:{lb.Src}:joint";
            }));
            xf = SmXf.Compose(xf, BendMotion(b, T));
        }
        var tool = Occ.FuseAll(pieces.Select(x => x.Solid).ToList());
        // The pieces only touch, unless the profile crosses itself or its sides come closer than the thickness.
        var expected = (y1 - y0) * (lay.Runs.Sum(r => (r.X1 - r.X0) * T) + bends.Sum(b => b.Angle * Math.PI / 180 * T * (b.Radius + T / 2)));
        if (Occ.VolumeOf(tool) < expected * (1 - 1e-6)) throw h.Fail("The profile crosses itself, or its sides come closer than the sheet thickness");
        h.ApplyTool(f.Id, st, tool, pieces.SelectMany(x => x.Faces).ToList(), false, null);
        st.Sheet = new SheetModel { Owner = f.Id, P = p, Panels = panels, Bends = bends };
    }

    /// <summary>The panel a sketch plane lies on (its plane level with the panel's top or bottom face), with the side.</summary>
    private static (SmPanel Panel, bool Top)? PanelOfPlane(SheetModel sheet, Frame frame, Vec3? at = null)
    {
        var T = sheet.P.Thickness;
        var tol = Math.Max(1e-6, T * 1e-5);
        foreach (var panel in sheet.Panels)
        {
            var c = Vec.Dot(frame.N, panel.Xf.N);
            if (Math.Abs(c) < 1 - 1e-7) continue;
            var z = SmXf.Local(panel.Xf, frame.O).Z;
            var top = Near(z, T, tol) && c > 0;
            if (!top && !(Near(z, 0, tol) && c < 0)) continue;
            if (at is { } point)
            {
                var q = SmXf.Local(panel.Xf, point);
                if (!InsideFlat(panel.Face, new Vec2(q.X, q.Y))) continue;
            }
            return (panel, top);
        }
        return null;
    }

    private static SheetModel ReplacePanels(SheetModel sheet, List<SmPanel> panels, List<SmBend>? bends = null) => new()
    {
        Owner = sheet.Owner, P = sheet.P, Panels = panels, Bends = bends ?? sheet.Bends,
    };

    // ---- tab ----

    private void ApplyTab(BaseFlangeFeature f, BuildState st)
    {
        var sheet = SheetOf(st, "A tab");
        if (!st.Sketches.TryGetValue(f.Sketch, out var sketch) || !st.Frames.TryGetValue(f.Sketch, out var frame)) throw h.Missing(f.Sketch, "profile sketch");
        if (Profiles.BuildProfiles(sketch.Entities).Regions.Count == 0) throw h.Fail("This part already has a base flange: another one is a tab, which needs a closed profile on a flat face of the sheet");
        var (regions, _, _) = h.SketchRegions(f.Sketch, st);
        var T = sheet.P.Thickness;
        var on = PanelOfPlane(sheet, frame);
        if (on is null) throw h.Fail("Sketch the tab on a flat face of the sheet metal part");
        var panel = on.Value.Panel;
        var top = on.Value.Top;
        var toFlat = SmXf.Inverse(panel.Xf);
        var faces = new List<Sh>();
        foreach (var r in regions)
        {
            var flat = SmXf.Placed(h.RegionFace(r, frame), toFlat);
            faces.Add(top ? Occ.Translated(flat, new Vec3(0, 0, -T)) : flat);
        }
        var flatFace = faces.Count == 1 ? faces[0] : Occ.FuseAll(faces);
        var piece = NamedPiece(f.Id, ExtrudeZ(flatFace, 0, T), panel.Xf, d =>
        {
            if (d.Type == "plane" && Math.Abs(d.D.Z) > 1 - 1e-6) return d.Center.Z < T / 2 ? "cap0" : "cap1";
            return "side:" + h.NearestSrc(regions, Vec.ToLocal(frame, SmXf.Apply(panel.Xf, new Vec3(d.Center.X, d.Center.Y, top ? T : 0))));
        });
        var before = st.Body != null ? Occ.SubShapes(st.Body, TopoKind.solid).Count : 0;
        h.ApplyTool(f.Id, st, piece.Solid, piece.Faces, false, "The tab adds no material: it lies on the sheet already.");
        if (st.Body != null && Occ.SubShapes(st.Body, TopoKind.solid).Count > before) throw h.Fail("The tab must touch the edge of the face it is sketched on");
        var merged = Unified(Occ.Fuse(panel.Face, flatFace));
        var faceList = Occ.SubShapes(merged, TopoKind.face);
        var panels = sheet.Panels.Select(x => ReferenceEquals(x, panel) ? new SmPanel { Id = x.Id, Face = faceList.Count == 1 ? faceList[0] : merged, Xf = x.Xf } : x).ToList();
        st.Sheet = ReplacePanels(sheet, panels);
    }

    // ---- edge flanges and hems ----

    /// <summary>The panel and boundary of a selected sheet edge.</summary>
    private SheetEdgeSel SheetEdge(SheetModel sheet, BuildState st, EdgeRef edgeRef)
    {
        var T = sheet.P.Thickness;
        // A reference read from a file may lack its signature: then only its name finds the edge.
        var at = h.ResolveEdge(edgeRef, st);
        if (at < 0) throw h.Fail("A selected edge no longer exists. Edit the feature and select it again.");
        var edges = h.EdgesOf(st);
        var edge = edges[at];
        var d = Occ.DescribeEdge(edge.Shape);
        if (d.Type != "line") throw h.Fail("Select straight edges of the sheet (an edge along a flat face)");
        var tol = Math.Max(1e-6, T * 1e-4);
        var across = false;
        foreach (var panel in sheet.Panels)
        {
            var a = SmXf.Local(panel.Xf, d.A);
            var b = SmXf.Local(panel.Xf, d.B);
            bool OnFace(double z) => Near(z, 0, tol) || Near(z, T, tol);
            if (!Near(a.Z, b.Z, tol) || !OnFace(a.Z))
            {
                if (OnFace(a.Z) && OnFace(b.Z) && Near(Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)), 0, tol)) across = true;
                continue;
            }
            foreach (var e in Occ.SubShapes(panel.Face, TopoKind.edge))
            {
                var s = Occ.DescribeEdge(e);
                if (s.Type != "line") continue;
                var p = new Vec2(s.A.X, s.A.Y);
                var q = new Vec2(s.B.X, s.B.Y);
                var L = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
                var u = new Vec2((q.X - p.X) / L, (q.Y - p.Y) / L);
                double Off(Vec3 pt) => Math.Abs((pt.X - p.X) * u.Y - (pt.Y - p.Y) * u.X);
                if (Off(a) > tol || Off(b) > tol) continue;
                var ta = Dot2(new Vec2(a.X - p.X, a.Y - p.Y), u);
                var tb = Dot2(new Vec2(b.X - p.X, b.Y - p.Y), u);
                var t0 = Math.Max(0, Math.Min(ta, tb));
                var t1 = Math.Min(L, Math.Max(ta, tb));
                if (t1 - t0 < tol) continue;
                // Across the edge, out of the panel.
                var w = new Vec2(u.Y, -u.X);
                var mid = Add2(p, u, (t0 + t1) / 2);
                if (InsideFlat(panel.Face, Add2(mid, w, Math.Min(T, L) * 1e-3))) w = new Vec2(-w.X, -w.Y);
                return new SheetEdgeSel { Panel = panel, P = p, U = u, W = w, L = L, T0 = t0, T1 = t1, Top = Near(a.Z, T, tol) };
            }
        }
        if (across) throw h.Fail("Select an edge along a face of the sheet, not one across its thickness");
        throw h.Fail("The selected edge is not an outside edge of a flat region of the sheet. Select an edge along the boundary of a flat face.");
    }

    private void AddFlange(BuildState st, string featId, int k, EdgeRef edgeRef, FlangeSpec spec, string what)
    {
        var sheet = st.Sheet!;
        var T = sheet.P.Thickness;
        var sel = SheetEdge(sheet, st, edgeRef);
        var panel = sel.Panel;
        var p = sel.P;
        var u = sel.U;
        var w = sel.W;
        var L = sel.L;
        var t0 = sel.T0 + spec.Offset1;
        var t1 = sel.T1 - spec.Offset2;
        if (t1 - t0 < 1e-6) throw h.Fail($"The offsets leave no {what}");
        if (!(spec.Straight > 1e-6)) throw h.Fail($"The {what} is too short for the bend radius and thickness");
        var up = sel.Top != spec.Flip;
        var tag = $"e{k}";
        // Cut the panel back where the bend goes (a strip along the edge), with reliefs where the flange stops short of the panel's edge.
        var s0 = Add2(Add2(p, u, t0), w, -spec.Trim);
        var panelFace = panel.Face;
        if (spec.Trim > 1e-9)
        {
            var strip = RectFace(s0, u, t1 - t0, w, spec.Trim);
            if (Area(Occ.Common(panel.Face, strip)) < (t1 - t0) * spec.Trim * (1 - 1e-6)) throw h.Fail($"The face is too narrow for the {what} with this position, or has a hole or cut where its bend goes. Use Bend Outside or move the hole.");
            var eps = Math.Max(T * 0.01, 1e-4);
            var tools = new List<Sh> { ExtrudeZ(RectFace(s0, u, t1 - t0, w, spec.Trim + eps), -eps, T + eps) };
            var rw = sheet.P.ReliefRatio * T;
            if (sheet.P.Relief != "none")
            {
                var ends = new List<double>();
                if (t0 > 1e-6) ends.Add(t0 - rw);
                if (t1 < L - 1e-6) ends.Add(t1);
                foreach (var at in ends)
                {
                    var depth = spec.Trim + rw;
                    var corner = Add2(Add2(p, u, at), w, -depth);
                    if (sheet.P.Relief == "rectangular") tools.Add(ExtrudeZ(RectFace(corner, u, rw, w, depth + eps), -eps, T + eps));
                    else
                    {
                        tools.Add(ExtrudeZ(RectFace(Add2(corner, w, rw / 2), u, rw, w, depth - rw / 2 + eps), -eps, T + eps));
                        var c = Add2(Add2(corner, w, rw / 2), u, rw / 2);
                        tools.Add(Occ.MakeCylinder(rw / 2, T + 2 * eps, new Vec3(c.X, c.Y, -eps), new Vec3(0, 0, 1)));
                    }
                }
            }
            var cutter = NamedPiece(featId, tools.Count == 1 ? tools[0] : Occ.FuseAll(tools), panel.Xf, d => d.Type == "plane" && Math.Abs(Dot2(new Vec2(d.D.X, d.D.Y), w)) > 1 - 1e-6 ? $"{tag}:trim" : $"{tag}:relief");
            h.ApplyTool(featId, st, cutter.Solid, cutter.Faces, true, null);
            panelFace = Occ.Cut(panel.Face, strip);
        }
        var b = new SmBend
        {
            Id = $"{featId}:{tag}", Feature = featId, Fixed = panel.Id, Moving = $"{featId}:{tag}", S0 = s0, U = u, W = w, Length = t1 - t0,
            Width = Model.SheetMetal.BendAllowance(spec.Angle, spec.Radius, sheet.P), Angle = spec.Angle, Radius = spec.Radius, Up = up,
        };
        if (!(b.Width > 0)) throw h.Fail("The bend allowance must be greater than zero");
        var xf = SmXf.Compose(panel.Xf, BendMotion(b, T));
        var face = RectFace(Add2(s0, w, b.Width), u, b.Length, w, spec.Straight);
        string Side(Vec3 c) => Dot2(new Vec2(c.X - s0.X, c.Y - s0.Y), u) < b.Length / 2 ? $"{tag}:side0" : $"{tag}:side1";
        var bend = NamedPiece(featId, BendSolid(b, T), panel.Xf, d =>
        {
            if (d.Type == "cylinder") return $"{tag}:bend:{(Near(d.R, b.Radius, 1e-6 * T + 1e-9) ? "in" : "out")}";
            if (d.Type == "plane" && Math.Abs(Dot2(new Vec2(d.D.X, d.D.Y), u)) > 1 - 1e-6) return Side(d.Center);
            return $"{tag}:joint";
        });
        var flange = NamedPiece(featId, ExtrudeZ(face, 0, T), xf, d =>
        {
            if (Math.Abs(d.D.Z) > 1 - 1e-6) return $"{tag}:flange:{((d.Center.Z > T / 2) == up ? "in" : "out")}";
            if (Math.Abs(Dot2(new Vec2(d.D.X, d.D.Y), u)) > 1 - 1e-6) return Side(d.Center);
            return Dot2(new Vec2(d.Center.X - s0.X, d.Center.Y - s0.Y), w) > b.Width + spec.Straight / 2 ? $"{tag}:end" : $"{tag}:joint";
        });
        var tool = Occ.Fuse(bend.Solid, flange.Solid);
        // The bend only touches its panel, so the body gains all of the new wall unless the wall runs into the part.
        var before = Occ.VolumeOf(st.Body!);
        var added = Occ.VolumeOf(tool);
        h.ApplyTool(featId, st, tool, bend.Faces.Concat(flange.Faces).ToList(), false, null);
        if (Occ.VolumeOf(st.Body!) < before + added * (1 - 1e-6)) throw h.Fail(what == "flange" ? "The flange runs into the part. Shorten it, change its angle or direction, or stop it short of other flanges with offsets." : $"The {what} runs into the part. Shorten it or reverse its direction.");
        var panels = sheet.Panels.Select(x => ReferenceEquals(x, panel) ? new SmPanel { Id = x.Id, Face = panelFace, Xf = x.Xf } : x).ToList();
        panels.Add(new SmPanel { Id = b.Moving, Face = face, Xf = xf });
        st.Sheet = ReplacePanels(sheet, panels, sheet.Bends.Append(b).ToList());
    }

    private void ApplyEdgeFlange(EdgeFlangeFeature f, BuildState st)
    {
        var sheet = SheetOf(st, "An edge flange");
        if (f.Edges.Count == 0) throw h.Fail("Select one or more edges of the sheet");
        var T = sheet.P.Thickness;
        var R0 = sheet.P.Radius;
        var angle = Num(f.Angle, "Angle");
        if (!(angle > 0 && angle < 180)) throw h.Fail("The flange angle must be more than 0 and less than 180 degrees");
        var length = Num(f.Length, "Flange length");
        if (!(length > 0)) throw h.Fail("The flange length must be greater than zero");
        var trim = f.Position == "materialInside" ? Model.SheetMetal.Setback(angle, R0 + T) : f.Position == "materialOutside" ? Model.SheetMetal.Setback(angle, R0) : 0;
        var straight = length - (f.LengthRef == "outer" ? Model.SheetMetal.Setback(angle, R0 + T) : f.LengthRef == "inner" ? Model.SheetMetal.Setback(angle, R0) : 0);
        var offset1 = Num(f.Offset1, "Offset 1");
        var offset2 = Num(f.Offset2, "Offset 2");
        if (offset1 < 0 || offset2 < 0) throw h.Fail("Offsets cannot be negative");
        for (var k = 0; k < f.Edges.Count; k++)
            AddFlange(st, f.Id, k, f.Edges[k], new FlangeSpec { Angle = angle, Radius = R0, Trim = trim, Straight = straight, Flip = f.Flip, Offset1 = offset1, Offset2 = offset2 }, "flange");
    }

    private void ApplyHem(HemFeature f, BuildState st)
    {
        var sheet = SheetOf(st, "A hem");
        if (f.Edges.Count == 0) throw h.Fail("Select one or more edges of the sheet");
        var T = sheet.P.Thickness;
        var gap = f.Kind == "closed" ? Model.SheetMetal.CLOSED_HEM_GAP * T : Num(f.Gap, "Gap");
        if (!(gap > 0)) throw h.Fail("The gap of an open hem must be greater than zero");
        var length = Num(f.Length, "Length");
        if (!(length > 0)) throw h.Fail("The hem length must be greater than zero");
        var radius = gap / 2;
        var straight = length - (radius + T);
        var trim = f.Position == "materialInside" ? radius + T : 0;
        for (var k = 0; k < f.Edges.Count; k++)
            AddFlange(st, f.Id, k, f.Edges[k], new FlangeSpec { Angle = 180, Radius = radius, Trim = trim, Straight = straight, Flip = f.Flip, Offset1 = 0, Offset2 = 0 }, "hem");
    }

    // ---- sketched bend ----

    private static SmBend CopyBend(SmBend x, string? fixedId = null, string? movingId = null) => new()
    {
        Id = x.Id, Feature = x.Feature, Fixed = fixedId ?? x.Fixed, Moving = movingId ?? x.Moving, S0 = x.S0, U = x.U, W = x.W,
        Length = x.Length, Width = x.Width, Angle = x.Angle, Radius = x.Radius, Up = x.Up,
    };

    private void ApplySketchedBend(SketchedBendFeature f, BuildState st)
    {
        var sheet = SheetOf(st, "A sketched bend");
        var body = st.Body!;
        if (!st.Sketches.TryGetValue(f.Sketch, out var sketch) || !st.Frames.TryGetValue(f.Sketch, out var frame)) throw h.Missing(f.Sketch, "bend line sketch");
        var lines = sketch.Entities.Where(e => e.T == "line" && !(e.Construction ?? false)).ToList();
        var others = sketch.Entities.Where(e => e.T != "point" && e.T != "line" && !(e.Construction ?? false)).ToList();
        if (lines.Count != 1 || others.Count > 0) throw h.Fail("Sketch a single line for the bend");
        var line = (SkLine)lines[0];
        Vec2 Pt(string id)
        {
            var e = sketch.Entities.Find(x => x.Id == id);
            return e is SkPoint sp ? new Vec2(sp.X, sp.Y) : new Vec2(double.NaN, double.NaN);
        }
        var A = ToWorld3(frame, Pt(line.A));
        var B = ToWorld3(frame, Pt(line.B));
        var T = sheet.P.Thickness;
        var Rb = sheet.P.Radius;
        var angle = Num(f.Angle, "Angle");
        if (!(angle > 0 && angle < 180)) throw h.Fail("The bend angle must be more than 0 and less than 180 degrees");
        // The face under the line (its middle, else another point of a line drawn past the face).
        (SmPanel Panel, bool Top)? on = null;
        foreach (var t in new[] { 0.5, 0.25, 0.75, 0.1, 0.9, 0.4, 0.6, 0.02, 0.98 })
        {
            on = PanelOfPlane(sheet, frame, Vec.Add(A, Vec.Scale(Vec.Sub(B, A), t)));
            if (on != null) break;
        }
        if (on is null) throw h.Fail("Sketch the bend line on a flat face of the sheet metal part");
        var panel = on.Value.Panel;
        var top = on.Value.Top;
        var la = SmXf.Local(panel.Xf, A);
        var lb = SmXf.Local(panel.Xf, B);
        var u = new Vec2(lb.X - la.X, lb.Y - la.Y);
        var ul = Math.Sqrt(u.X * u.X + u.Y * u.Y);
        if (ul < 1e-9) throw h.Fail("The bend line has no length");
        u = new Vec2(u.X / ul, u.Y / ul);
        // The same direction whichever end the line was drawn from; the fixed side is to its left.
        if (u.X < -1e-9 || (Math.Abs(u.X) <= 1e-9 && u.Y < 0)) u = new Vec2(-u.X, -u.Y);
        var w = new Vec2(u.Y, -u.X);
        if (f.FlipFixed) w = new Vec2(-w.X, -w.Y);
        var up = top != f.Flip;
        var width = Model.SheetMetal.BendAllowance(angle, Rb, sheet.P);
        if (!(width > 0)) throw h.Fail("The bend allowance must be greater than zero");
        var start = f.Position == "centerline" ? -width / 2 : f.Position == "materialInside" ? -Model.SheetMetal.Setback(angle, Rb + T) : f.Position == "materialOutside" ? -Model.SheetMetal.Setback(angle, Rb) : 0;
        // Half-planes of the panel's flat face beside and across the bend strip.
        var box = Occ.SubShapes(panel.Face, TopoKind.vertex).Count > 0 ? FlatExtent(panel.Face) : 1000;
        var big = box * 4 + width * 4;
        var origin = Add2(new Vec2(la.X, la.Y), w, start);
        Sh Half(double from, double to) => RectFace(Add2(Add2(origin, u, -big), w, from), u, 2 * big, w, to - from);
        var fixedFace = Occ.Common(panel.Face, Half(-big, 0));
        var stripFace = Occ.Common(panel.Face, Half(0, width));
        var movingFace = Occ.Common(panel.Face, Half(width, big));
        if (Occ.IsEmpty(fixedFace) || Occ.IsEmpty(movingFace) || Occ.IsEmpty(stripFace)) throw h.Fail("The bend line must divide the face in two, with room for the bend on both sides");
        // The bend strip must cross the face straight: a rectangle as wide as the bend allowance.
        var ts = Occ.SubShapes(stripFace, TopoKind.vertex).Select(v =>
        {
            var q = Occ.VertexPoint(v);
            return Dot2(new Vec2(q.X - origin.X, q.Y - origin.Y), u);
        }).ToList();
        var u0 = ts.Min();
        var u1 = ts.Max();
        if (Math.Abs(Area(stripFace) - width * (u1 - u0)) > 1e-6 * Math.Max(1, width * (u1 - u0)))
            throw h.Fail("The bend must cross the face where its edges are square to the bend line, without holes or notches in the bend region");
        var b = new SmBend
        {
            Id = $"{f.Id}:b", Feature = f.Id, Fixed = panel.Id, Moving = $"{f.Id}:p", S0 = Add2(origin, u, u0), U = u, W = w, Length = u1 - u0, Width = width, Angle = angle, Radius = Rb, Up = up,
        };
        // Bends of the panel go with the side they start from.
        double SideOf(Vec2 q) => Dot2(new Vec2(q.X - origin.X, q.Y - origin.Y), w);
        var bends = new List<SmBend>();
        foreach (var x in sheet.Bends)
        {
            if (x.Fixed != panel.Id && x.Moving != panel.Id) { bends.Add(x); continue; }
            var m = x.Fixed == panel.Id ? Add2(x.S0, x.U, x.Length / 2) : Add2(Add2(x.S0, x.U, x.Length / 2), x.W, x.Width);
            var s = SideOf(m);
            if (s > -1e-6 && s < width + 1e-6) throw h.Fail("The bend is too close to another bend");
            if (s < 0) { bends.Add(x); continue; }
            bends.Add(x.Fixed == panel.Id ? CopyBend(x, fixedId: b.Moving) : CopyBend(x, movingId: b.Moving));
        }
        // Everything joined to the moving side moves with it.
        var moving = new HashSet<string> { b.Moving };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var x in bends)
            {
                foreach (var (p0, p1) in new[] { (x.Fixed, x.Moving), (x.Moving, x.Fixed) })
                {
                    if (moving.Contains(p0) && !moving.Contains(p1) && p1 != panel.Id) { moving.Add(p1); grew = true; }
                }
            }
        }
        var motion = BendMotion(b, T);
        var G = SmXf.Compose(SmXf.Compose(panel.Xf, motion), SmXf.Inverse(panel.Xf));
        var eps = Math.Max(T * 0.01, 1e-4);
        Sh Prism(Sh face, Frame xf) => SmXf.Placed(ExtrudeZ(face, -eps, T + eps), xf);
        var region = new List<Sh> { Prism(movingFace, panel.Xf) };
        foreach (var x in sheet.Panels) if (!ReferenceEquals(x, panel) && moving.Contains(x.Id)) region.Add(Prism(x.Face, x.Xf));
        foreach (var x in bends)
        {
            if (!moving.Contains(x.Fixed) || !moving.Contains(x.Moving)) continue;
            var xfFixed = x.Fixed == b.Moving ? panel.Xf : sheet.Panels.First(q => q.Id == x.Fixed).Xf;
            var eIn = Math.Min(eps, x.Radius * 0.5);
            region.Add(SmXf.Placed(BendSolid(x, T, x.Up ? -eps : -eIn, x.Up ? T + eIn : T + eps), xfFixed));
        }
        var movingRegion = Occ.FuseAll(region);
        var strip = Prism(stripFace, panel.Xf);
        var moved = Occ.Common(body, movingRegion);
        if (Occ.IsEmpty(moved)) throw h.Fail("There is no material on the side of the bend that moves");
        var kept = Occ.Cut(body, Occ.Fuse(movingRegion, strip));
        var stripVolume = Occ.VolumeOf(Occ.Common(body, strip));
        if (stripVolume < Area(stripFace) * T * (1 - 1e-6)) h.Warn("Cuts in the bend region were filled in by the bend");
        var keptNames = new HashSet<string>(h.NameFaces(f.Id, kept, st, new List<NamedFace>()).Select(x => x.Name));
        var movedFaces = new List<NamedFace>();
        foreach (var x in h.NameFaces(f.Id, moved, st, new List<NamedFace>()))
        {
            var shape = SmXf.Placed(x.Shape, G);
            movedFaces.Add(new NamedFace { Shape = shape, Desc = Occ.DescribeFace(shape), Name = keptNames.Contains(x.Name) ? $"{f.Id}:m:{x.Name}" : x.Name, Feature = x.Feature });
        }
        var bendPiece = NamedPiece(f.Id, BendSolid(b, T), panel.Xf, d => d.Type == "cylinder" ? $"bend:{(Near(d.R, b.Radius, 1e-6 * T + 1e-9) ? "in" : "out")}" : "bend:side");
        var result = Occ.FuseAll(new List<Sh> { kept, SmXf.Placed(moved, G), bendPiece.Solid });
        // The pieces only touch, unless the moved side lands in the kept one.
        var piecesVol = Occ.VolumeOf(kept) + Occ.VolumeOf(moved) + Occ.VolumeOf(bendPiece.Solid);
        if (Occ.VolumeOf(result) < piecesVol * (1 - 1e-6)) throw h.Fail("The bend folds the sheet into itself. Use a smaller angle, reverse the direction or keep the other side fixed.");
        st.Faces = h.NameFaces(f.Id, result, st, movedFaces.Concat(bendPiece.Faces).ToList());
        st.Body = result;
        st.Edges = null;
        var panels = new List<SmPanel>();
        foreach (var x in sheet.Panels)
        {
            if (ReferenceEquals(x, panel))
            {
                panels.Add(new SmPanel { Id = x.Id, Face = fixedFace, Xf = x.Xf });
                panels.Add(new SmPanel { Id = b.Moving, Face = movingFace, Xf = SmXf.Compose(panel.Xf, motion) });
            }
            else panels.Add(moving.Contains(x.Id) ? new SmPanel { Id = x.Id, Face = x.Face, Xf = SmXf.Compose(G, x.Xf) } : x);
        }
        bends.Add(b);
        st.Sheet = ReplacePanels(sheet, panels, bends);
    }

    private static double FlatExtent(Sh face)
    {
        var m = 0.0;
        foreach (var v in Occ.SubShapes(face, TopoKind.vertex))
        {
            var p = Occ.VertexPoint(v);
            m = Math.Max(m, Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
        }
        return m;
    }

    // ---- flat pattern ----

    private const string NOT_SHOWN = "Material the flat pattern cannot show is left out: features that change the bends (such as cuts across a bend) or add material off the sheet.";

    /// <summary>The flat pattern of the sheet as built, with the solid to show it.</summary>
    public (FlatPattern? Pattern, Sh? Solid, string? Error) FlatPatternOf(BuildState st)
    {
        var sheet = st.Sheet;
        if (sheet is null) return (null, null, "This part has no sheet metal features");
        var body = st.Body;
        if (body is null) return (null, null, "The sheet metal part failed to build");
        var T = sheet.P.Thickness;
        var notes = new List<string>();
        var pieces = new List<Sh>();
        var expected = 0.0;
        foreach (var panel in sheet.Panels)
        {
            var mid = SmXf.Placed(Occ.Translated(panel.Face, new Vec3(0, 0, T / 2)), panel.Xf);
            var sec = Occ.Common(body, mid);
            if (Occ.IsEmpty(sec)) continue;
            var flat = Occ.Translated(SmXf.Placed(sec, SmXf.Inverse(panel.Xf)), new Vec3(0, 0, -T / 2));
            foreach (var face in Occ.SubShapes(flat, TopoKind.face)) { pieces.Add(FacingUp(face)); expected += Occ.FaceProps(face).Area * T; }
        }
        var bends = new List<FlatBend>();
        foreach (var b in sheet.Bends)
        {
            pieces.Add(FacingUp(RectFace(b.S0, b.U, b.Length, b.W, b.Width)));
            expected += b.Angle * Math.PI / 180 * T * (b.Radius + T / 2) * b.Length;
            var a = Add2(b.S0, b.W, b.Width / 2);
            bends.Add(new FlatBend { A = a, B = Add2(a, b.U, b.Length), Up = b.Up, Angle = b.Angle, Radius = b.Radius, Allowance = b.Width, Feature = b.Feature });
        }
        if (pieces.Count == 0) return (null, null, "The sheet has no material left");
        var flatAll = pieces.Count == 1 ? pieces[0] : Unified(Occ.FuseAll(pieces));
        var faces = Occ.SubShapes(flatAll, TopoKind.face);
        var pieceArea = pieces.Sum(x => Occ.FaceProps(x).Area);
        var flatArea = faces.Sum(x => Occ.FaceProps(x).Area);
        if (pieceArea - flatArea > 1e-6 * Math.Max(1, flatArea)) notes.Add("Some regions of the sheet overlap when it is flattened.");
        var v = Occ.VolumeOf(body);
        if (Math.Abs(v - expected) > 1e-4 * Math.Max(1, v)) notes.Add(NOT_SHOWN);
        var loops = new List<FlatLoop>();
        var min = new Vec2(double.PositiveInfinity, double.PositiveInfinity);
        var max = new Vec2(double.NegativeInfinity, double.NegativeInfinity);
        foreach (var face in faces)
        {
            var outer = BRepTools.OuterWire(TopoDS.Face(face));
            foreach (var wire in Occ.SubShapes(face, TopoKind.wire))
            {
                var segs = new List<FlatSeg>();
                foreach (var e in Occ.SubShapes(wire, TopoKind.edge))
                {
                    var d = Occ.DescribeEdge(e);
                    static Vec2 Two(Vec3 p) => new(p.X, p.Y);
                    if (d.Type == "line") segs.Add(new FlatLineSeg { A = Two(d.A), B = Two(d.B) });
                    else if (d.Type == "circle" && d.Closed) segs.Add(new FlatCircleSeg { C = Two(d.Center!.Value), R = d.Radius!.Value });
                    else if (d.Type == "circle")
                    {
                        var c = Two(d.Center!.Value);
                        double Ang(Vec3 p) => Math.Atan2(p.Y - c.Y, p.X - c.X);
                        var ccw = d.Axis!.Value.Z > 0;
                        segs.Add(new FlatArcSeg { C = c, R = d.Radius!.Value, A0 = Ang(ccw ? d.A : d.B), A1 = Ang(ccw ? d.B : d.A) });
                    }
                    else
                    {
                        var pts = EdgePoints(e, 48);
                        for (var i = 0; i + 1 < pts.Count; i++) segs.Add(new FlatLineSeg { A = Two(pts[i]), B = Two(pts[i + 1]) });
                    }
                }
                foreach (var s in segs)
                {
                    List<Vec2> pts;
                    if (s is FlatLineSeg l) pts = new() { l.A, l.B };
                    else if (s is FlatCircleSeg c) pts = new() { new Vec2(c.C.X - c.R, c.C.Y - c.R), new Vec2(c.C.X + c.R, c.C.Y + c.R) };
                    else pts = ArcBox((FlatArcSeg)s);
                    foreach (var p in pts)
                    {
                        min = new Vec2(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y));
                        max = new Vec2(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y));
                    }
                }
                loops.Add(new FlatLoop { Outer = wire.IsSame(outer), Segs = segs });
            }
        }
        var solid = Occ.FuseAll(faces.Select(x => ExtrudeZ(x, 0, T)).ToList());
        var basePanel = sheet.Panels[0];
        var pattern = new FlatPattern { Loops = loops, Bends = bends, Thickness = T, Min = min, Max = max, Notes = notes, Placement = basePanel.Xf };
        return (pattern, SmXf.Placed(solid, basePanel.Xf), null);
    }

    private static List<Vec2> ArcBox(FlatArcSeg s)
    {
        var output = new List<Vec2>();
        var a1 = s.A1;
        while (a1 <= s.A0) a1 += 2 * Math.PI;
        Vec2 At(double a) => new(s.C.X + s.R * Math.Cos(a), s.C.Y + s.R * Math.Sin(a));
        output.Add(At(s.A0));
        output.Add(At(a1));
        for (var k = Math.Ceiling(s.A0 / (Math.PI / 2)); k * (Math.PI / 2) < a1; k++) output.Add(At(k * (Math.PI / 2)));
        return output;
    }
}
