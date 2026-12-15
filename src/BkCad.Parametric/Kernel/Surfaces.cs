// Ported from reference/everything/src/parametric/src/kernel/surfaces.ts (AGPL-3.0-only).
// Surface modeling: the surface feature builders, reference lookup on surface
// bodies, and the mesh and face lists they add to the build result.

using System.Runtime.CompilerServices;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;
using OCC.Core.BRepAdaptor;
using OCC.Core.Message;
using OCC.Core.TopoDS;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

public sealed class SurfaceBody
{
    public string Id { get; set; } = "";
    public Sh Shape { get; set; } = null!;
    public List<NamedFace> Faces { get; set; } = new();
}

/// <summary>The builder services the surface kit asks for.</summary>
internal sealed class SurfaceHost
{
    public Func<string, Exception> Fail { get; set; } = null!;
    public Func<string?, string, Exception> Missing { get; set; } = null!;
    public Action<string> Warn { get; set; } = null!;
    public Func<Feature, string, double> Num { get; set; } = null!;
    public Func<string, BuildState, (List<Region> Regions, Frame Frame, SketchFeature Sketch)> SketchRegions { get; set; } = null!;
    public Func<Region, Frame, Sh> RegionFace { get; set; } = null!;
    public Func<PlaneRef?, BuildState, Frame> ResolvePlane { get; set; } = null!;
    public Func<AxisRef?, BuildState, (Vec3 P, Vec3 D)> ResolveAxis { get; set; } = null!;
    public Func<FaceRef, BuildState, int> ResolveFace { get; set; } = null!;
    public Func<EdgeRef, BuildState, int> ResolveEdge { get; set; } = null!;
    public Func<BuildState, List<NamedEdge>> EdgesOf { get; set; } = null!;
    public Action<string, BuildState, Sh, List<NamedFace>, bool, string?> ApplyTool { get; set; } = null!;
    public Func<string, Sh, BuildState, List<NamedFace>, List<NamedFace>> NameFaces { get; set; } = null!;
}

internal sealed class SurfaceKit
{
    private const string SWEEP_FAILED = "The swept surface could not be created. The profile should start at the path and be roughly perpendicular to it.";
    private const int MAX_KNIT_FACES = 5000;
    private const int MAX_FILL_EDGES = 32;
    private const int MAX_LOFT_PROFILES = 50;

    private static readonly HashSet<string> EXACT = new() { "plane", "cylinder", "sphere" };

    private readonly SurfaceHost h;

    public SurfaceKit(SurfaceHost host)
    {
        h = host;
    }

    private static double Hyp(double a, double b) => Math.Sqrt(a * a + b * b);

    /// <summary>Builds a surface feature into the state. Returns what its preview shows.</summary>
    public string Apply(Feature f, BuildState st)
    {
        switch (f)
        {
            case SurfaceExtrudeFeature se: Extrude(se, st); return "surface";
            case SurfaceRevolveFeature sr: Revolve(sr, st); return "surface";
            case SurfaceSweepFeature ss: Sweep(ss, st); return "surface";
            case SurfaceLoftFeature sl: Loft(sl, st); return "surface";
            case SurfacePlanarFeature sp: Planar(sp, st); return "surface";
            case SurfaceOffsetFeature so: Offset(so, st); return "surface";
            case SurfaceFillFeature sf: Fill(sf, st); return "surface";
            case SurfaceTrimFeature stf: Trim(stf, st); return "surface";
            case SurfaceExtendFeature sx: Extend(sx, st); return "surface";
            case SurfaceKnitFeature sk: return Knit(sk, st);
            case ThickenFeature th: Thicken(th, st); return "body";
            case SurfaceCutFeature sc: CutWith(sc, st); return "body";
            case DeleteFaceFeature df: return DeleteFace(df, st);
        }
        return "none";
    }

    /// <summary>The shape a surface feature's preview shows: the bodies it made.</summary>
    public Sh? PreviewShape(BuildState st, string id)
    {
        var mine = st.Surfaces.Where(b => Surfaces.BodyFeatureOf(b.Id) == id).ToList();
        if (mine.Count == 0) return null;
        return mine.Count == 1 ? mine[0].Shape : Occ.Compound(mine.Select(b => b.Shape).ToList());
    }

    // ---- references ----

    /// <summary>A surface face of that name (nearest the reference's place when several have it).</summary>
    public (SurfaceBody Body, NamedFace Face)? FindFace(FaceRef r, BuildState st)
    {
        (SurfaceBody Body, NamedFace Face)? best = null;
        var bd = double.PositiveInfinity;
        foreach (var body in st.Surfaces)
        {
            foreach (var face in body.Faces)
            {
                if (face.Name != r.Name) continue;
                var d = Vec.Dist(face.Desc.Center, r.Sig.C);
                if (d < bd) { bd = d; best = (body, face); }
            }
        }
        return best;
    }

    /// <summary>A surface edge of that name, or a piece of it (nearest the reference's place).</summary>
    public (SurfaceBody Body, NamedEdge Edge)? FindEdge(EdgeRef r, BuildState st)
    {
        var baseName = TrailingHash.Replace(r.Name, "");
        (SurfaceBody Body, NamedEdge Edge)? best = null;
        var bd = double.PositiveInfinity;
        var exact = false;
        foreach (var body in st.Surfaces)
        {
            foreach (var edge in BodyEdges(body))
            {
                var isExact = edge.Name == r.Name;
                if (!isExact && TrailingHash.Replace(edge.Name, "") != baseName) continue;
                if (exact && !isExact) continue;
                var d = Vec.Dist(edge.Desc.Mid, r.Sig.M);
                if ((isExact && !exact) || d < bd) { bd = d; best = (body, edge); exact = exact || isExact; }
            }
        }
        return best;
    }

    private static readonly System.Text.RegularExpressions.Regex TrailingHash = new("#[0-9]+$");

    /// <summary>A face of a surface body or of the solid.</summary>
    public (Sh Shape, SurfDesc Desc, SurfaceBody? Body) AnyFace(FaceRef r, BuildState st)
    {
        var s = FindFace(r, st);
        if (s != null) return (s.Value.Face.Shape, s.Value.Face.Desc, s.Value.Body);
        if (!st.Faces.Any(f => f.Name == r.Name) && st.Surfaces.Count > 0)
        {
            // Gone by name (trimmed away, renamed): the nearest surface face of that kind nearby.
            (SurfaceBody Body, NamedFace Face)? best = null;
            var bd = double.PositiveInfinity;
            foreach (var body in st.Surfaces)
            {
                var lim = Occ.SizeOf(body.Shape) * 0.05;
                foreach (var face in body.Faces)
                {
                    if (face.Desc.Type != r.Sig.Type) continue;
                    var d = Vec.Dist(face.Desc.Center, r.Sig.C);
                    if (d < lim && d < bd) { bd = d; best = (body, face); }
                }
            }
            if (best != null) return (best.Value.Face.Shape, best.Value.Face.Desc, best.Value.Body);
        }
        var f = st.Faces[h.ResolveFace(r, st)];
        return (f.Shape, f.Desc, null);
    }

    /// <summary>An edge of a surface body or of the solid, with the faces it bounds.</summary>
    public (Sh Shape, EdgeDesc Desc, List<Sh> Faces, SurfaceBody? Body) AnyEdge(EdgeRef r, BuildState st)
    {
        var s = FindEdge(r, st);
        if (s != null)
        {
            var body = s.Value.Body;
            var edge = s.Value.Edge;
            return (edge.Shape, edge.Desc, edge.Faces.Select(i => body.Faces[i].Shape).ToList(), body);
        }
        var e = h.EdgesOf(st)[h.ResolveEdge(r, st)];
        return (e.Shape, e.Desc, e.Faces.Select(i => st.Faces[i].Shape).ToList(), null);
    }

    /// <summary>The surface body a face reference is on.</summary>
    private SurfaceBody BodyOf(FaceRef r, BuildState st, string what)
    {
        var s = FindFace(r, st);
        if (s != null) return s.Value.Body;
        if (st.Surfaces.Count > 0)
        {
            var any = AnyFace(r, st);
            if (any.Body != null) return any.Body;
        }
        if (st.Faces.Any(f => f.Name == r.Name)) throw h.Fail($"The selected face is a face of the solid. Select {what}.");
        throw h.Fail($"A selected surface no longer exists. Edit the feature and select {what} again.");
    }

    /// <summary>Distinct surface bodies of the selected faces, in selection order.</summary>
    private List<SurfaceBody> BodiesOf(List<FaceRef> refs, BuildState st, string what)
    {
        var outp = new List<SurfaceBody>();
        foreach (var r in refs)
        {
            var b = BodyOf(r, st, what);
            if (!outp.Contains(b)) outp.Add(b);
        }
        return outp;
    }

    /// <summary>Plane frame of a planar surface face (sketches and planes on surfaces).</summary>
    public Frame? SurfacePlane(FaceRef r, BuildState st, Vec3? x = null)
    {
        var s = FindFace(r, st);
        if (s == null) return null;
        if (s.Value.Face.Desc.Type != "plane") throw h.Fail("The selected face is not planar");
        return Occ.PlanarFaceFrame(s.Value.Face.Desc, x);
    }

    /// <summary>An axis from a surface edge or face, or null when the reference is not on a surface.</summary>
    public (Vec3 P, Vec3 D)? SurfaceAxis(AxisRef r, BuildState st)
    {
        if (r.Kind == "edge")
        {
            var s = FindEdge(r.Edge!, st);
            if (s == null) return null;
            var e = s.Value.Edge.Desc;
            if (e.Type == "line") return (e.A, e.Dir!.Value);
            if (e.Type == "circle") return (e.Center!.Value, Vec.Normalize(e.Axis!.Value));
            throw h.Fail("The selected edge is not straight or circular");
        }
        if (r.Kind == "face")
        {
            var s = FindFace(r.Face!, st);
            if (s == null) return null;
            var f = s.Value.Face.Desc;
            if (f.Type == "plane") return (f.Center, f.D);
            if (f.Type == "cylinder" || f.Type == "sphere") return (f.P, f.D);
            throw h.Fail("Select a planar or cylindrical face");
        }
        return null;
    }

    /// <summary>A surface edge for a sketch's projected geometry, or null.</summary>
    public EdgeDesc? SurfaceEdgeDesc(EdgeRef r, BuildState st) => FindEdge(r, st)?.Edge.Desc;

    // ---- adding and replacing bodies ----

    private void AddBody(BuildState st, string id, Sh shape, List<NamedFace> faces, List<SurfaceBody>? replace = null)
    {
        if (Occ.IsEmpty(shape)) throw h.Fail("The surface has no faces");
        var keep = st.Surfaces.Where(b => replace == null || !replace.Contains(b)).ToList();
        keep.Add(new SurfaceBody { Id = id, Shape = shape, Faces = faces });
        st.Surfaces = keep;
    }

    private List<NamedFace> Named(string featId, Sh shape, Func<int, SurfDesc, Sh, string> name)
    {
        var outp = new List<NamedFace>();
        var subs = Occ.SubShapes(shape, TopoKind.face);
        for (var k = 0; k < subs.Count; k++)
        {
            var f = subs[k];
            var desc = Occ.DescribeFace(f);
            outp.Add(new NamedFace { Shape = f, Desc = desc, Name = $"{featId}:{name(k, desc, f)}", Feature = featId });
        }
        return outp;
    }

    /// <summary>Faces sewn into one shell where they meet, keeping their names.</summary>
    private (Sh Shape, List<NamedFace> Faces) SewNamed(string featId, List<NamedFace> faces)
    {
        if (faces.Count == 1) return (faces[0].Shape, faces);
        var all = Occ.Compound(faces.Select(f => f.Shape).ToList());
        var tol = Math.Max(1e-6, Occ.SizeOf(all) * 1e-7);
        var shape = Occ.Sew(faces.Select(f => f.Shape).ToList(), tol).Shape;
        return (shape, Inherit(shape, faces, tol, (k, desc) => ($"{featId}:n{k}", featId)));
    }

    private (SketchFeature Sketch, Frame Frame) SketchOf(string? id, BuildState st, string what)
    {
        SketchFeature? sketch = null;
        if (!string.IsNullOrEmpty(id)) st.Sketches.TryGetValue(id!, out sketch);
        Frame frame = default;
        var hasFrame = !string.IsNullOrEmpty(id) && st.Frames.TryGetValue(id!, out frame);
        if (sketch == null || !hasFrame) throw h.Missing(id, what);
        return (sketch, frame);
    }

    // ---- extruded, revolved, swept, lofted, planar ----

    private void Extrude(SurfaceExtrudeFeature f, BuildState st)
    {
        var (sketch, frame) = SketchOf(f.Sketch, st, "profile sketch");
        var pieces = CurvePieces(sketch, frame);
        if (pieces.Count == 0) throw h.Fail("The sketch has no curves to extrude");
        var d1 = h.Num(f, "depth");
        if (!(d1 > 0)) throw h.Fail("Depth must be greater than zero");
        var dir = Vec.Scale(frame.N, f.Flip ? -1 : 1);
        double start = 0, total = d1;
        if (f.End == "midPlane") start = -d1 / 2;
        else if (f.Dir2 != null)
        {
            var d2 = h.Num(f, "dir2.depth");
            if (!(d2 > 0)) throw h.Fail("Direction 2 depth must be greater than zero");
            start = -d2; total = d1 + d2;
        }
        var faces = new List<NamedFace>();
        foreach (var p in pieces)
        {
            foreach (var e in p.Edges)
            {
                var face = Occ.Prism(e, Vec.Scale(dir, total));
                if (start != 0) face = Occ.Translated(face, Vec.Scale(dir, start));
                foreach (var s in Occ.SubShapes(face, TopoKind.face))
                    faces.Add(new NamedFace { Shape = s, Desc = Occ.DescribeFace(s), Name = $"{f.Id}:side:{p.Src}", Feature = f.Id });
            }
        }
        var (shape, named) = SewNamed(f.Id, faces);
        AddBody(st, f.Id, shape, named);
    }

    /// <summary>The axis of a revolve: the reference, or the sketch's free-standing centerline.</summary>
    private (Vec3 P, Vec3 D) RevolveAxis(SurfaceRevolveFeature f, SketchFeature sketch, Frame frame, BuildState st)
    {
        if (f.Axis != null) return h.ResolveAxis(f.Axis, st);
        var ix = new SketchIndex(sketch.Entities);
        var lines = sketch.Entities.Where(e => e is SkLine && e.Construction == true).ToList();
        var onProfile = new HashSet<string>(sketch.Entities.Where(e => e is not SkPoint && e.Construction != true).SelectMany(SketchGeom.PointIdsOf));
        var cl = lines.OfType<SkLine>().FirstOrDefault(l => l.Ext == null && !onProfile.Contains(l.A) && !onProfile.Contains(l.B)) ?? lines.OfType<SkLine>().FirstOrDefault();
        if (cl == null) throw h.Fail("Select an axis of revolution (or add a centerline to the sketch)");
        var a = Vec.ToWorld(frame, ix.Pt(cl.A));
        var b = Vec.ToWorld(frame, ix.Pt(cl.B));
        return (a, Vec.Normalize(Vec.Sub(b, a)));
    }

    private void Revolve(SurfaceRevolveFeature f, BuildState st)
    {
        var (sketch, frame) = SketchOf(f.Sketch, st, "profile sketch");
        var axis = RevolveAxis(f, sketch, frame, st);
        var pieces = CurvePieces(sketch, frame);
        var angle = h.Num(f, "angle");
        if (!(angle > 0)) throw h.Fail("Angle must be greater than zero");
        if (angle > 360 + 1e-9) throw h.Fail("The angle cannot be more than 360 degrees");
        var d = Vec.Scale(axis.D, f.Flip ? -1 : 1);
        bool OnAxis(Vec3 p)
        {
            var v = Vec.Sub(p, axis.P);
            return Vec.Len(Vec.Sub(v, Vec.Scale(d, Vec.Dot(v, d)))) < 1e-7 * (1 + Vec.Len(p));
        }
        var faces = new List<NamedFace>();
        foreach (var p in pieces)
        {
            foreach (var e in p.Edges)
            {
                var ed = Occ.DescribeEdge(e);
                // A curve on the axis sweeps nothing.
                if (OnAxis(ed.A) && OnAxis(ed.B) && OnAxis(ed.Mid)) continue;
                Sh face;
                try
                {
                    face = Occ.Revolution(e, axis.P, d, Math.Min(angle, 360));
                }
                catch
                {
                    throw h.Fail(CrossesAxis(e, axis.P, d, frame.N) ? "The profile crosses the axis of revolution. Keep the curves on one side of the axis." : "The revolved surface could not be created");
                }
                if (f.End == "midPlane" && angle < 360) face = Occ.Rotated(face, axis.P, d, -angle * Math.PI / 360);
                foreach (var s in Occ.SubShapes(face, TopoKind.face))
                    faces.Add(new NamedFace { Shape = s, Desc = Occ.DescribeFace(s), Name = $"{f.Id}:side:{p.Src}", Feature = f.Id });
            }
        }
        if (faces.Count == 0) throw h.Fail("The sketch has no curves to revolve (other than the axis)");
        var (shape, named) = SewNamed(f.Id, faces);
        AddBody(st, f.Id, shape, named);
    }

    /// <summary>One wire through a sketch's curves; `extra` when it has more than one chain.</summary>
    private (Sh Wire, bool Closed, Frame Frame, bool Extra) SketchWire(string? id, BuildState st, string what)
    {
        var (sketch, frame) = SketchOf(id, st, what);
        var cs = Chains(CurvePieces(sketch, frame));
        if (cs.Count == 0) throw h.Fail($"The {what} ({sketch.Name}) has no curves");
        var c = cs[0];
        Sh wire;
        try
        {
            wire = Occ.AssembleWire(c.Pieces.SelectMany(p => p.Edges).ToList());
        }
        catch
        {
            throw h.Fail($"The curves of the {what} ({sketch.Name}) do not join into one chain");
        }
        return (wire, c.Closed, frame, cs.Count > 1);
    }

    private void Sweep(SurfaceSweepFeature f, BuildState st)
    {
        if (string.IsNullOrEmpty(f.Profile) || string.IsNullOrEmpty(f.Path)) throw h.Fail("Select a profile and a path");
        if (f.Profile == f.Path) throw h.Fail("The profile and the path are the same sketch. Draw the path in a sketch of its own.");
        var prof = SketchWire(f.Profile, st, "profile sketch");
        var path = SketchWire(f.Path, st, "path sketch");
        if (prof.Extra || path.Extra) h.Warn("Only the first chain of curves of each sketch was used; the others were ignored");
        Sh shape;
        try
        {
            shape = Occ.GenericSweep(prof.Wire, path.Wire, true);
        }
        catch
        {
            throw h.Fail(SWEEP_FAILED);
        }
        if (Occ.IsEmpty(shape) || !(Occ.AreaOf(shape) > 0)) throw h.Fail(SWEEP_FAILED);
        AddBody(st, f.Id, shape, Named(f.Id, shape, (k, d, fa) => $"s{k}"));
    }

    private void Loft(SurfaceLoftFeature f, BuildState st)
    {
        if (f.Profiles.Count < 2) throw h.Fail("Select at least two profiles");
        // Hundreds of sections (a damaged file) kept the geometry engine busy for minutes.
        if (f.Profiles.Count > MAX_LOFT_PROFILES) throw h.Fail($"Select at most {MAX_LOFT_PROFILES} profiles to loft");
        var profs = f.Profiles.Select(id => SketchWire(id, st, "profile sketch")).ToList();
        if (profs.Any(p => p.Closed) && profs.Any(p => !p.Closed)) throw h.Fail("The profiles must be all open or all closed");
        for (var i = 1; i < profs.Count; i++)
        {
            var a = profs[i - 1].Frame;
            var b = profs[i].Frame;
            var size = Math.Max(1, Math.Max(Vec.Len(a.O), Vec.Len(b.O)));
            if (Math.Abs(Vec.Dot(a.N, b.N)) > 1 - 1e-9 && Math.Abs(Vec.Dot(Vec.Sub(b.O, a.O), a.N)) < 1e-9 * size)
                throw h.Fail("Two of the profiles lie in the same plane. Sketch each profile on its own plane.");
        }
        if (profs.Any(p => p.Extra)) h.Warn("Only the first chain of curves of each profile was used; the others were ignored");
        var shape = Occ.ThruSectionsSurface(profs.Select(p => p.Wire).ToList(), f.Ruled);
        if (shape == null || Occ.IsEmpty(shape) || !(Occ.AreaOf(shape) > 0)) throw h.Fail("The lofted surface could not be created from these profiles");
        AddBody(st, f.Id, shape, Named(f.Id, shape, (k, d, fa) => $"l{k}"));
    }

    private void Planar(SurfacePlanarFeature f, BuildState st)
    {
        if (!string.IsNullOrEmpty(f.Sketch))
        {
            var (regions, frame, sketch) = h.SketchRegions(f.Sketch!, st);
            var faces = new List<NamedFace>();
            for (var k = 0; k < regions.Count; k++)
            {
                var r = regions[k];
                foreach (var s in Occ.SubShapes(h.RegionFace(r, frame), TopoKind.face))
                    faces.Add(new NamedFace { Shape = s, Desc = Occ.DescribeFace(s), Name = $"{f.Id}:p{k}", Feature = f.Id });
            }
            var (shape, named) = SewNamed(f.Id, faces);
            AddBody(st, f.Id, shape, named);
            return;
        }
        if (f.Edges.Count == 0) throw h.Fail("Select a sketch with a closed profile, or a closed loop of edges");
        var edges = Distinct(f.Edges.Select(r => AnyEdge(r, st).Shape).ToList());
        if (!ClosesLoop(edges)) throw h.Fail("The selected edges must form one closed loop lying in a plane");
        Sh? face = null;
        try
        {
            var wire = Occ.AssembleWire(edges);
            face = Occ.PlanarFaceFromWire(wire);
        }
        catch
        {
            face = null;
        }
        if (face == null) throw h.Fail("The selected edges must form one closed loop lying in a plane");
        if (!(Occ.AreaOf(face) > 0)) throw h.Fail("The selected edges must form one closed loop lying in a plane");
        AddBody(st, f.Id, face, Named(f.Id, face, (k, d, fa) => $"p{k}"));
    }

    // ---- offset and fill ----

    private void Offset(SurfaceOffsetFeature f, BuildState st)
    {
        if (f.Faces.Count == 0) throw h.Fail("Select faces to offset");
        var src = Distinct(f.Faces.Select(r => AnyFace(r, st).Shape).ToList());
        var d = h.Num(f, "distance") * (f.Flip ? -1 : 1);
        Sh shape;
        if (Math.Abs(d) < 1e-12)
        {
            // A copy: new faces of the same geometry, sewn where they meet.
            shape = src.Count == 1
                ? Occ.CopyShape(src[0])
                : Occ.Sew(src.Select(Occ.CopyShape).ToList(), Math.Max(1e-6, Occ.SizeOf(Occ.Compound(src)) * 1e-7)).Shape;
        }
        else
        {
            var baseShape = src.Count == 1
                ? src[0]
                : Occ.Sew(src, Math.Max(1e-6, Occ.SizeOf(Occ.Compound(src)) * 1e-7)).Shape;
            Sh? Run(bool simple)
            {
                var s = simple ? Occ.OffsetBySimple(baseShape, d) : Occ.OffsetByJoin(baseShape, d, new Message_ProgressRange());
                if (s == null) return null;
                return Occ.IsEmpty(s) || !OffsetHolds(s, baseShape, Math.Abs(d)) ? null : s;
            }
            var outp = Run(false) ?? Run(true);
            if (outp == null) throw h.Fail("The faces could not be offset by this distance. Try a smaller distance.");
            shape = outp;
        }
        AddBody(st, f.Id, shape, Named(f.Id, shape, (k, d0, fa) => $"o{k}"));
    }

    private void Fill(SurfaceFillFeature f, BuildState st)
    {
        if (f.Edges.Count < 1) throw h.Fail("Select the edges around the opening to fill");
        if (f.Edges.Count > MAX_FILL_EDGES) throw h.Fail($"Select at most {MAX_FILL_EDGES} edges to fill");
        var edges = Distinct(f.Edges.Select(r => AnyEdge(r, st).Shape).ToList());
        // The boundary must close: an open set of edges is filled with made-up edges.
        if (!ClosesLoop(edges)) throw h.Fail("The selected edges must form one closed boundary");
        var shape = Occ.MakeFilling(edges);
        if (shape == null) throw h.Fail("The opening could not be filled. Check that the edges form one closed boundary.");
        if (Occ.IsEmpty(shape) || !(Occ.AreaOf(shape) > 0)) throw h.Fail("The opening could not be filled");
        AddBody(st, f.Id, shape, Named(f.Id, shape, (k, d, fa) => $"fill{k}"));
    }

    // ---- trim and extend ----

    /// <summary>The trim tool as a shape spanning the targets, and its normal at a point.</summary>
    private (Sh Shape, Func<Vec3, Vec3?> Normal) TrimTool(SurfaceTrimFeature f, BuildState st, List<SurfaceBody> targets)
    {
        var t = f.Tool;
        if (t == null) throw h.Fail("Select a trim tool: a plane, a sketch or a surface");
        var box = Occ.Bbox(Occ.Compound(targets.Select(b => b.Shape).ToList()));
        var center = box is { } bx ? Vec.Scale(Vec.Add(bx.Min, bx.Max), 0.5) : new Vec3(0, 0, 0);
        var size = box is { } bz ? Vec.Dist(bz.Min, bz.Max) : 100;
        if (t.Kind == "plane")
        {
            var fr = h.ResolvePlane(t.Plane, st);
            var shape = Occ.BigPlane(fr, 2 * size + Vec.Dist(fr.O, center) + 1);
            return (shape, _ => fr.N);
        }
        if (t.Kind == "sketch")
        {
            var (sketch, frame) = SketchOf(t.Sketch, st, "trim sketch");
            var pieces = CurvePieces(sketch, frame);
            if (pieces.Count == 0) throw h.Fail("The trim sketch has no curves");
            var reach = 2 * size + Math.Abs(Vec.Dot(Vec.Sub(center, frame.O), frame.N)) + 1;
            var faces = new List<Sh>();
            foreach (var p in pieces)
                foreach (var e in p.Edges)
                    faces.Add(Occ.Translated(Occ.Prism(e, Vec.Scale(frame.N, 2 * reach)), Vec.Scale(frame.N, -reach)));
            var shape = faces.Count == 1 ? faces[0] : Occ.Compound(faces);
            return (shape, p => { var face = NearestFace(shape, p); return face != null ? Occ.NormalAt(face, p) : null; });
        }
        var tool = BodyOf(t.Face!, st, "a surface as the trim tool");
        if (targets.Contains(tool)) throw h.Fail("The trim tool cannot be one of the surfaces to trim");
        return (tool.Shape, p => { var face = NearestFace(tool.Shape, p); return face != null ? Occ.NormalAt(face, p) : null; });
    }

    private void Trim(SurfaceTrimFeature f, BuildState st)
    {
        if (f.Faces.Count == 0) throw h.Fail("Select the surfaces to trim");
        var targets = BodiesOf(f.Faces, st, "a surface to trim");
        var tool = TrimTool(f, st, targets);
        var results = new List<(Sh Shape, List<NamedFace> Faces, SurfaceBody From)>();
        var crossed = false;
        foreach (var body in targets)
        {
            var tol = Math.Max(1e-6, Occ.SizeOf(body.Shape) * 1e-6);
            var split = Occ.SplitShape(body.Shape, new List<Sh> { tool.Shape });
            if (split == null) throw h.Fail("The surface could not be trimmed with this tool");
            var faces = Occ.SubShapes(split, TopoKind.face);
            var comps = Components(faces, tool.Shape, tol);
            if (comps.Count > 1) crossed = true;
            List<int> keep;
            if (f.Keep.Count > 0)
            {
                var pts = f.Keep.Select(Occ.VertexAt).ToList();
                keep = new List<int>();
                foreach (var v in pts)
                {
                    var best = -1;
                    var bd = double.PositiveInfinity;
                    for (var ci = 0; ci < comps.Count; ci++)
                    {
                        foreach (var fi in comps[ci])
                        {
                            var d = Occ.Nearest(v, faces[fi])?.D ?? double.PositiveInfinity;
                            if (d < bd) { bd = d; best = ci; }
                        }
                    }
                    if (best >= 0 && !keep.Contains(best)) keep.Add(best);
                }
            }
            else
            {
                keep = new List<int>();
                for (var ci = 0; ci < comps.Count; ci++)
                {
                    var c = comps[ci];
                    var p = InteriorPoint(faces[c[0]], tool.Shape, tol);
                    var q = Occ.Nearest(Occ.VertexAt(p), tool.Shape);
                    var n = q.HasValue ? tool.Normal(q.Value.P2) : null;
                    if (!q.HasValue || n == null) continue;
                    var side = Vec.Dot(Vec.Sub(p, q.Value.P2), n.Value);
                    if ((side > 0) != f.Flip) keep.Add(ci);
                }
            }
            var kept = new List<Sh>();
            foreach (var ci in keep)
                foreach (var fi in comps[ci]) kept.Add(faces[fi]);
            if (kept.Count == 0)
            {
                throw h.Fail(comps.Count > 1
                    ? "Nothing of the surface is left on that side. Flip the side to keep, or pick the pieces to keep."
                    : "The trim tool does not cross the surface. Select a tool that reaches across it.");
            }
            var shape = kept.Count == 1 ? kept[0] : Occ.Sew(kept, tol).Shape;
            results.Add((shape, Inherit(shape, body.Faces, tol, (k, desc) => ($"{f.Id}:t{k}", f.Id)), body));
        }
        if (!crossed) h.Warn("The trim tool does not cross the surface, so nothing was trimmed");
        for (var k = 0; k < results.Count; k++)
        {
            var r = results[k];
            AddBody(st, k > 0 ? $"{f.Id}.{k + 1}" : f.Id, r.Shape, r.Faces, new List<SurfaceBody> { r.From });
        }
    }

    private void Extend(SurfaceExtendFeature f, BuildState st)
    {
        if (f.Edges.Count == 0) throw h.Fail("Select boundary edges of a surface to extend");
        var d = h.Num(f, "distance");
        if (!(d > 0)) throw h.Fail("Distance must be greater than zero");
        var picks = new List<(SurfaceBody Body, NamedEdge Edge, NamedFace Face)>();
        foreach (var r in f.Edges)
        {
            var s = FindEdge(r, st);
            if (s == null) throw h.Fail("Select boundary edges of a surface body (the solid cannot be extended)");
            var (body, edge) = s.Value;
            if (edge.Faces.Count != 1) throw h.Fail("Select edges on the boundary of the surface");
            picks.Add((body, edge, body.Faces[edge.Faces[0]]));
        }
        picks = picks.Where((p, i) => picks.FindIndex(q => ReferenceEquals(q.Edge, p.Edge)) == i).ToList();
        foreach (var body in picks.Select(p => p.Body).Distinct().ToList())
        {
            var mine = picks.Where(p => ReferenceEquals(p.Body, body)).ToList();
            var tol = Math.Max(1e-6, Occ.SizeOf(body.Shape) * 1e-6);
            var pieces = new List<NamedFace>();
            var replaced = new List<NamedFace>();
            if (f.Mode == "same")
            {
                // Each face grows on the sides of its parameter range the selected edges lie on.
                foreach (var face in mine.Select(p => p.Face).Distinct().ToList())
                {
                    bool umin = false, umax = false, vmin = false, vmax = false;
                    Occ.UVBounds(face.Shape, out var uMin, out var uMax, out var vMin, out var vMax);
                    var span = Math.Max(Math.Max(uMax - uMin, vMax - vMin), 1e-12);
                    foreach (var p in mine.Where(q => ReferenceEquals(q.Face, face)))
                    {
                        // The edge's ends and middle all lie on one side of the face's
                        // parameter range: a circle bounding a flat disc touches all four
                        // at its points, and extending one side made a rectangle of it.
                        string? side = null;
                        foreach (var pt in new[] { p.Edge.Desc.Mid, p.Edge.Desc.A, p.Edge.Desc.B })
                        {
                            var at = Occ.SurfaceParams(face.Shape, pt);
                            if (at == null) throw h.Fail("The surface could not be extended at the selected edge");
                            var (u, v) = at.Value;
                            var dists = new (string Key, double D)[]
                            {
                                ("umin", Math.Abs(u - uMin)), ("umax", Math.Abs(u - uMax)),
                                ("vmin", Math.Abs(v - vMin)), ("vmax", Math.Abs(v - vMax)),
                            };
                            var on = dists.Where(x => x.D <= span * 1e-3).Select(x => x.Key).ToList();
                            if (on.Count == 0 || (side != null && !on.Contains(side))) side = null;
                            else if (side == null) side = on[0];
                            if (side == null) throw h.Fail("Same-surface extension works on the edges along the sides of a surface. Use Linear for this edge.");
                        }
                        switch (side)
                        {
                            case "umin": umin = true; break;
                            case "umax": umax = true; break;
                            case "vmin": vmin = true; break;
                            default: vmax = true; break;
                        }
                    }
                    var ext = Occ.ExtendFace(face.Shape, d, umin, umax, vmin, vmax);
                    if (ext == null || Occ.IsEmpty(ext) || !(Occ.AreaOf(ext) > face.Desc.Area)) throw h.Fail("The surface could not be extended by this distance");
                    replaced.Add(face);
                    pieces.Add(new NamedFace { Shape = ext, Desc = Occ.DescribeFace(ext), Name = face.Name, Feature = face.Feature });
                }
            }
            else
            {
                // A strip along each edge, tangent to the surface and straight out from it.
                foreach (var p in mine)
                {
                    var mid = p.Edge.Desc.Mid;
                    var n = Occ.NormalAt(p.Face.Shape, mid);
                    var t = EdgeTangent(p.Edge.Shape, mid);
                    if (n == null || t == null) throw h.Fail("The surface could not be extended at the selected edge");
                    // Away from the face: a step that way from the edge is off it.
                    var eps = Occ.SizeOf(p.Face.Shape) * 1e-3;
                    var outward0 = Vec.Normalize(Vec.Cross(t.Value, n.Value));
                    var probe = Occ.Nearest(Occ.VertexAt(Vec.Add(mid, Vec.Scale(outward0, eps))), p.Face.Shape)?.D ?? eps;
                    var sign = probe < eps * 0.5 ? -1 : 1;
                    var outDir = Vec.Scale(outward0, sign);
                    var strip = p.Edge.Desc.Type == "line" ? new StripResult(true, null) : RuledStrip(p.Edge.Shape, p.Face.Shape, outDir, sign, d);
                    if (strip == null) throw h.Fail("The surface could not be extended at the selected edge");
                    Sh shape;
                    if (!strip.Value.Straight) shape = strip.Value.Shape!;
                    else
                    {
                        try
                        {
                            shape = Occ.Prism(p.Edge.Shape, Vec.Scale(outDir, d));
                        }
                        catch
                        {
                            throw h.Fail("The surface could not be extended at the selected edge");
                        }
                    }
                    if (!(Occ.AreaOf(shape) > d * p.Edge.Desc.Length * 0.5)) throw h.Fail("The surface could not be extended at the selected edge");
                    foreach (var s in Occ.SubShapes(shape, TopoKind.face))
                        pieces.Add(new NamedFace { Shape = s, Desc = Occ.DescribeFace(s), Name = $"{f.Id}:x:{p.Face.Name}", Feature = f.Id });
                }
            }
            var rest = body.Faces.Where(x => !replaced.Any(rf => ReferenceEquals(rf, x))).ToList();
            var all = new List<NamedFace>(rest);
            all.AddRange(pieces);
            var shapeOut = all.Count == 1 ? all[0].Shape : Occ.Sew(all.Select(x => x.Shape).ToList(), tol).Shape;
            var nCount = st.Surfaces.Count(b => Surfaces.BodyFeatureOf(b.Id) == f.Id);
            AddBody(st, nCount > 0 ? $"{f.Id}.{nCount + 1}" : f.Id, shapeOut, Inherit(shapeOut, all, tol, (k, desc) => ($"{f.Id}:x{k}", f.Id)), new List<SurfaceBody> { body });
        }
    }

    // ---- knit, thicken, cut, delete face ----

    private string Knit(SurfaceKnitFeature f, BuildState st)
    {
        if (f.Faces.Count == 0) throw h.Fail("Select the surfaces to knit");
        var bodies = BodiesOf(f.Faces, st, "surfaces to knit");
        var tol = h.Num(f, "tolerance");
        if (!(tol > 0)) throw h.Fail("The knit tolerance must be greater than zero");
        var faces = bodies.SelectMany(b => b.Faces).ToList();
        if (faces.Count > MAX_KNIT_FACES) throw h.Fail($"Too many faces to knit (more than {MAX_KNIT_FACES})");
        if (bodies.Count < 2 && !f.Solid) h.Warn("Only one surface is selected: there is nothing to knit it to");
        Occ.SewResult res;
        try
        {
            res = Occ.Sew(bodies.Select(b => b.Shape).ToList(), tol);
        }
        catch
        {
            throw h.Fail("The surfaces could not be knit");
        }
        // A tolerance near the surfaces' size sews their edges together into nothing.
        if (Occ.IsEmpty(res.Shape)) throw h.Fail("The surfaces could not be knit with this tolerance. Use a smaller knit tolerance: about the size of the gaps to close.");
        var shells = Occ.SubShapes(res.Shape, TopoKind.shell);
        var named = Inherit(res.Shape, faces, Math.Max(tol, 1e-6), (k, desc) => ($"{f.Id}:k{k}", f.Id));
        if (f.Solid)
        {
            // Sewing leaves a single closed face (a revolved sphere) as a face, not a shell.
            if (shells.Count == 0 && res.Free == 0)
            {
                var all = Occ.SubShapes(res.Shape, TopoKind.face);
                if (all.Count == 1) shells = new List<Sh> { Occ.ClosedShellOfFace(all[0]) };
            }
            if (res.Free > 0 || shells.Count != 1)
            {
                throw h.Fail(res.Free > 0
                    ? $"The surfaces do not form a closed volume ({res.Free} open {(res.Free == 1 ? "edge" : "edges")}). Close the gaps or raise the knit tolerance, or knit without Create solid."
                    : "The surfaces do not form a closed volume. Close the gaps or raise the knit tolerance, or knit without Create solid.");
            }
            var solid = Occ.SolidFromShellOrNull(shells[0]);
            if (solid == null) throw h.Fail("The surfaces do not form a closed volume");
            var tool = Inherit(solid, named, Math.Max(tol, 1e-6), (k, desc) => ($"{f.Id}:k{k}", f.Id));
            st.Surfaces = st.Surfaces.Where(b => !bodies.Contains(b)).ToList();
            h.ApplyTool(f.Id, st, solid, tool, false, "The knit solid adds no material: it lies inside the part.");
            return "body";
        }
        if (shells.Count > 1 || (bodies.Count > 1 && res.Free > 0 && shells.Count + Occ.SubShapes(res.Shape, TopoKind.face, TopoKind.shell).Count > 1))
            h.Warn("Some of the surfaces could not be knit: they do not meet within the knit tolerance");
        AddBody(st, f.Id, res.Shape, named, bodies);
        return "surface";
    }

    private void Thicken(ThickenFeature f, BuildState st)
    {
        if (f.Faces.Count == 0) throw h.Fail("Select a surface to thicken");
        var body = BodyOf(f.Faces[0], st, "a surface to thicken");
        var t = h.Num(f, "thickness");
        if (!(t > 0)) throw h.Fail("Thickness must be greater than zero");
        var area = Occ.AreaOf(body.Shape);
        var solid = ThickSolid(body.Shape, f.Side == "back" ? -t : t, f.Side == "both", area);
        if (solid == null) throw h.Fail("The surface could not be thickened. Try a smaller thickness, or thicken smooth surfaces one by one.");
        var tool = Named(f.Id, solid, (k, d, fa) => $"t{k}");
        st.Surfaces = st.Surfaces.Where(b => !ReferenceEquals(b, body)).ToList();
        h.ApplyTool(f.Id, st, solid, tool, f.Cut, "The thickened surface adds no material: it lies inside the part.");
    }

    private void CutWith(SurfaceCutFeature f, BuildState st)
    {
        if (f.Face == null) throw h.Fail("Select the surface to cut with");
        if (st.Body == null) throw h.Fail("There is no solid body to cut");
        var tool = BodyOf(f.Face, st, "a surface to cut with");
        var body = st.Body;
        var split = Occ.SplitShape(body, new List<Sh> { tool.Shape });
        if (split == null) throw h.Fail("The body could not be cut with this surface");
        var solids = Occ.SubShapes(split, TopoKind.solid);
        var tol = Math.Max(1e-6, Occ.SizeOf(body) * 1e-6);
        var kept = new List<Sh>();
        var removed = 0;
        foreach (var s in solids)
        {
            // A piece is removed when it lies on the side of the surface its normal
            // points to: its faces on the surface face the other way from it.
            var side = 0;
            foreach (var face in Occ.SubShapes(s, TopoKind.face))
            {
                var p = Occ.FaceMidPoint(face);
                var q = Occ.Nearest(Occ.VertexAt(p), tool.Shape);
                if (!q.HasValue || q.Value.D > tol * 10) continue;
                var nTool = NearestFace(tool.Shape, q.Value.P2);
                var a = nTool != null ? Occ.NormalAt(nTool, q.Value.P2) : null;
                var b = Occ.NormalAt(face, p);
                if (a == null || b == null) continue;
                side = Vec.Dot(a.Value, b.Value) < 0 ? 1 : -1;
                break;
            }
            if ((side > 0) != f.Flip && side != 0) removed++;
            else kept.Add(s);
        }
        if (removed == 0) throw h.Fail("The surface does not cut the body. Make it reach across the body (extend it), or flip the side.");
        if (kept.Count == 0) throw h.Fail("The cut removes all material");
        var result = kept.Count == 1 ? kept[0] : Occ.Compound(kept);
        var toolFaces = tool.Faces.Select((x, k) => new NamedFace { Shape = x.Shape, Desc = x.Desc, Name = $"{f.Id}:c{k}", Feature = f.Id }).ToList();
        st.Faces = h.NameFaces(f.Id, result, st, toolFaces);
        st.Body = result;
        st.Edges = null;
    }

    private string DeleteFace(DeleteFaceFeature f, BuildState st)
    {
        if (f.Faces.Count == 0) throw h.Fail("Select faces of the solid to delete");
        if (st.Body == null) throw h.Fail("There is no solid body to delete faces from");
        var gone = new HashSet<int>();
        foreach (var r in f.Faces)
        {
            if (FindFace(r, st) != null) throw h.Fail("Select faces of the solid. To remove part of a surface, trim it.");
            gone.Add(h.ResolveFace(r, st));
        }
        var rest = new List<NamedFace>();
        for (var i = 0; i < st.Faces.Count; i++) if (!gone.Contains(i)) rest.Add(st.Faces[i]);
        if (rest.Count == 0) throw h.Fail("Deleting every face leaves nothing");
        if (f.Mode == "patch")
        {
            var tol = Math.Max(1e-6, Occ.SizeOf(st.Body) * 1e-7);
            var holes = BoundaryLoops(rest.Select(x => x.Shape).ToList());
            var patches = new List<NamedFace>();
            for (var k = 0; k < holes.Count; k++)
            {
                var filled = FillLoop(holes[k]);
                if (filled == null) throw h.Fail("The hole left by the deleted faces could not be patched");
                foreach (var s in Occ.SubShapes(filled, TopoKind.face))
                    patches.Add(new NamedFace { Shape = s, Desc = Occ.DescribeFace(s), Name = $"{f.Id}:patch{k}", Feature = f.Id });
            }
            var all = new List<NamedFace>(rest);
            all.AddRange(patches);
            var sewed = Occ.Sew(all.Select(x => x.Shape).ToList(), tol);
            var shells = Occ.SubShapes(sewed.Shape, TopoKind.shell);
            var solid = sewed.Free == 0 && shells.Count == 1 ? Occ.SolidFromShellOrNull(shells[0]) : null;
            if (solid == null) throw h.Fail("The patched faces do not close the body");
            st.Faces = Inherit(solid, all, tol, (k, desc) => ($"{f.Id}:n{k}", f.Id));
            st.Body = solid;
            st.Edges = null;
            return "body";
        }
        // The remaining faces share their edges already: one shell of them.
        var shape = Occ.ShellOf(rest.Select(x => x.Shape).ToList());
        var faces = rest.Select(x => new NamedFace { Shape = x.Shape, Name = x.Name, Desc = x.Desc, Feature = x.Feature }).ToList();
        st.Body = null;
        st.Faces = new List<NamedFace>();
        st.Edges = null;
        AddBody(st, f.Id, shape, faces);
        return "surface";
    }

    // ---------- output ----------

    private static T[] Cat<T>(List<T[]> parts)
    {
        var n = parts.Sum(p => p.Length);
        var outp = new T[n];
        var o = 0;
        foreach (var p in parts)
        {
            Array.Copy(p, 0, outp, o, p.Length);
            o += p.Length;
        }
        return outp;
    }

    /// <summary>The solid's mesh and lists with every surface body's faces and edges after them.</summary>
    public ModelBuilder.MeshCache Mesh(ModelBuilder.MeshCache baseCache, BuildState st, double quality)
    {
        var box = Box(st);
        var diag = box != null ? Vec.Dist(box.Min, box.Max) : 1;
        var q = Math.Max(0, Math.Min(2, quality));
        var qi = (int)q;
        double[] factors = { 0.002, 0.0006, 0.0002 };
        double[] angles = { 0.5, 0.25, 0.12 };
        var tol = Math.Max(diag * factors[qi], 1e-4);
        var ang = angles[qi];
        var pos = new List<float[]>();
        var nrm = new List<float[]>();
        var idx = new List<uint[]>();
        var vf = new List<float[]>();
        var ep = new List<float[]>();
        var eid = new List<float[]>();
        var vtx = new List<float[]>();
        var m0 = baseCache.Mesh;
        if (m0 != null)
        {
            pos.Add(m0.Positions); nrm.Add(m0.Normals); idx.Add(m0.Indices); vf.Add(m0.VertexFace);
            ep.Add(m0.EdgePositions); eid.Add(m0.EdgeIds); vtx.Add(m0.Vertices);
        }
        var vCount = m0 != null ? (uint)(m0.Positions.Length / 3) : 0u;
        var faces = new List<FaceInfo>(baseCache.Faces);
        var edges = new List<EdgeInfo>(baseCache.Edges);
        foreach (var body in st.Surfaces)
        {
            var f0 = faces.Count;
            var e0 = edges.Count;
            var m = BodyMeshOf(body, tol, ang);
            var shifted = new uint[m.Indices.Length];
            for (var i = 0; i < m.Indices.Length; i++) shifted[i] = m.Indices[i] + vCount;
            vCount += (uint)(m.Positions.Length / 3);
            var vface = new float[m.VFace.Length];
            for (var i = 0; i < vface.Length; i++) vface[i] = m.VFace[i] + f0;
            var ids = new float[m.Ids.Length];
            for (var i = 0; i < ids.Length; i++) ids[i] = m.Ids[i] + e0;
            pos.Add(m.Positions); nrm.Add(m.Normals); idx.Add(shifted); vf.Add(vface);
            ep.Add(m.Lines); eid.Add(ids); vtx.Add(m.Vertices);
            var bes = BodyEdges(body);
            foreach (var x in body.Faces)
            {
                var d = x.Desc;
                var info = new FaceInfo { Name = x.Name, Type = d.Type, Center = d.Center, Area = d.Area, Feature = x.Feature, Body = body.Id };
                if (d.Type == "plane") { info.Normal = d.D; info.Frame = Occ.PlanarFaceFrame(d); }
                if (d.Type == "cylinder" || d.Type == "sphere") { info.Axis = new AxisInfo { P = d.P, D = d.D }; info.Radius = d.R; }
                faces.Add(info);
            }
            foreach (var e in bes)
            {
                edges.Add(new EdgeInfo
                {
                    Name = e.Name,
                    Type = e.Desc.Type,
                    A = e.Desc.A,
                    B = e.Desc.B,
                    Mid = e.Desc.Mid,
                    Length = e.Desc.Length,
                    Faces = e.Faces.Select(i => f0 + i).ToList(),
                    Dir = e.Desc.Dir,
                    Center = e.Desc.Center,
                    Axis = e.Desc.Axis,
                    Radius = e.Desc.Radius,
                    Body = body.Id,
                });
            }
        }
        var mesh = new MeshData
        {
            Positions = Cat(pos),
            Normals = Cat(nrm),
            Indices = Cat(idx),
            VertexFace = Cat(vf),
            EdgePositions = Cat(ep),
            EdgeIds = Cat(eid),
            Vertices = Cat(vtx),
        };
        return new ModelBuilder.MeshCache { Mesh = mesh, Faces = faces, Edges = edges };
    }

    /// <summary>Bounding box of the solid and the surface bodies.</summary>
    public BBox? Box(BuildState st)
    {
        // Each body's box is kept: a box of a curved surface takes milliseconds, and
        // every rebuild (an edit of the solid) asked for the boxes of all of them again.
        var boxes = new List<(Vec3 Min, Vec3 Max)>();
        if (st.Body != null && Occ.Bbox(st.Body) is { } sb) boxes.Add(sb);
        foreach (var b in st.Surfaces) if (BodyBox(b) is { } bb) boxes.Add(bb);
        if (boxes.Count == 0) return null;
        var min = new Vec3(
            boxes.Min(b => b.Min.X),
            boxes.Min(b => b.Min.Y),
            boxes.Min(b => b.Min.Z));
        var max = new Vec3(
            boxes.Max(b => b.Max.X),
            boxes.Max(b => b.Max.Y),
            boxes.Max(b => b.Max.Z));
        return new BBox { Min = min, Max = max };
    }

    /// <summary>The solid with the surface bodies (less those of hidden features), for export and drawings.</summary>
    public Sh? AllShapes(BuildState st, HashSet<string>? hidden = null)
    {
        var shown = hidden != null && hidden.Count > 0
            ? st.Surfaces.Where(b => !hidden.Contains(Surfaces.BodyFeatureOf(b.Id))).ToList()
            : st.Surfaces;
        var shapes = new List<Sh>();
        if (st.Body != null) shapes.Add(st.Body);
        shapes.AddRange(shown.Select(b => b.Shape));
        if (shapes.Count == 0) return null;
        return shapes.Count == 1 ? shapes[0] : Occ.Compound(shapes);
    }

    /// <summary>Total area of the surface bodies.</summary>
    public double Area(BuildState st) => st.Surfaces.Sum(b => Occ.AreaOf(b.Shape));

    /// <summary>A face or edge of a surface body by its index in the build result's lists (after the solid's).</summary>
    public Sh? ShapeAt(BuildState st, string kind, int index, int solidCount)
    {
        var i = index - solidCount;
        if (i < 0) return null;
        foreach (var b in st.Surfaces)
        {
            var list = kind == "face" ? b.Faces.Select(f => f.Shape).ToList() : BodyEdges(b).Select(e => e.Shape).ToList();
            if (i < list.Count) return list[i];
            i -= list.Count;
        }
        return null;
    }

    // ---------- surface body edges ----------

    private static readonly ConditionalWeakTable<SurfaceBody, List<NamedEdge>> BodyEdgeCache = new();

    /// <summary>Edges of a surface body, named by the faces they bound (a boundary edge by its one face).</summary>
    public static List<NamedEdge> BodyEdges(SurfaceBody b)
    {
        if (BodyEdgeCache.TryGetValue(b, out var cached)) return cached;
        var edges = Occ.SubShapes(b.Shape, TopoKind.edge);
        var index = new Occ.ShapeIndex(edges);
        var adj = new List<int>[edges.Count];
        for (var i = 0; i < edges.Count; i++) adj[i] = new List<int>();
        for (var fi = 0; fi < b.Faces.Count; fi++)
        {
            foreach (var e in Occ.SubShapes(b.Faces[fi].Shape, TopoKind.edge))
            {
                var j = index.Find(e);
                if (j >= 0 && !adj[j].Contains(fi)) adj[j].Add(fi);
            }
        }
        var named = new List<NamedEdge>();
        for (var i = 0; i < edges.Count; i++)
        {
            var names = adj[i].Select(fi => b.Faces[fi].Name).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            named.Add(new NamedEdge
            {
                Shape = edges[i],
                Desc = Occ.DescribeEdge(edges[i]),
                Faces = adj[i],
                Name = names.Count > 0 ? string.Join("|", names) : $"{b.Id}:free",
            });
        }
        var groups = new Dictionary<string, List<int>>();
        for (var i = 0; i < named.Count; i++)
        {
            if (groups.TryGetValue(named[i].Name, out var g)) g.Add(i);
            else groups[named[i].Name] = new List<int> { i };
        }
        foreach (var ids0 in groups.Values)
        {
            if (ids0.Count < 2) continue;
            var ids = ids0.OrderBy(x => x, Comparer<int>.Create((x, y) => CmpVec(named[x].Desc.Mid, named[y].Desc.Mid))).ToList();
            for (var k = 0; k < ids.Count; k++) named[ids[k]].Name += "#" + k;
        }
        BodyEdgeCache.Remove(b);
        BodyEdgeCache.Add(b, named);
        return named;
    }

    // ---------- geometry helpers ----------

    /// <summary>Faces of a shape with names: those on the surface of a source face take its name, the rest from fallback.</summary>
    private static List<NamedFace> Inherit(Sh shape, List<NamedFace> sources, double tol, Func<int, SurfDesc, (string Name, string Feature)> fallback)
    {
        var cache = new Occ.SurfaceCache();
        var k = 0;
        var outp = new List<NamedFace>();
        foreach (var f in Occ.SubShapes(shape, TopoKind.face))
        {
            var desc = Occ.DescribeFace(f);
            NamedFace? best = null;
            var bd = double.PositiveInfinity;
            foreach (var s in sources)
            {
                if (s.Desc.Type != desc.Type) continue;
                if (!Occ.SharesSurface(f, s.Shape, cache) && !(EXACT.Contains(desc.Type) && Occ.SameSurface(desc, s.Desc, tol))) continue;
                var d = Vec.Dist(desc.Center, s.Desc.Center);
                if (d < bd) { bd = d; best = s; }
            }
            if (best != null)
            {
                outp.Add(new NamedFace { Shape = f, Desc = desc, Name = best.Name, Feature = best.Feature });
            }
            else
            {
                var fb = fallback(k++, desc);
                outp.Add(new NamedFace { Shape = f, Desc = desc, Name = fb.Name, Feature = fb.Feature });
            }
        }
        return outp;
    }

    private static int CmpVec(Vec3 a, Vec3 b)
    {
        for (var i = 0; i < 3; i++)
        {
            var d = Math.Floor(a[i] * 1e6 + 0.5) - Math.Floor(b[i] * 1e6 + 0.5);
            if (d != 0) return d < 0 ? -1 : 1;
        }
        return 0;
    }

    // ---------- sketch curves ----------

    private sealed class Piece
    {
        public List<Sh> Edges = new();
        public Vec2? A;
        public Vec2? B;
        public string Src = "";
    }

    /// <summary>The sketch's curves (not construction geometry) as 3D edges, with their end points.</summary>
    private static List<Piece> CurvePieces(SketchFeature sk, Frame fr)
    {
        var ix = new SketchIndex(sk.Entities);
        var outp = new List<Piece>();
        Vec3 W(string id) => Vec.ToWorld(fr, ix.Pt(id));
        foreach (var e in sk.Entities)
        {
            if (e.Construction == true) continue;
            if (e is SkLine ln)
            {
                var a = ix.Pt(ln.A);
                var b = ix.Pt(ln.B);
                if (Hyp(a.X - b.X, a.Y - b.Y) < 1e-9) continue;
                outp.Add(new Piece { Edges = new List<Sh> { Occ.MakeLine(W(ln.A), W(ln.B)) }, A = a, B = b, Src = e.Id });
            }
            else if (e is SkArc arc)
            {
                var c = ix.Pt(arc.C);
                var a = ix.Pt(arc.A);
                var b = ix.Pt(arc.B);
                var r = Hyp(a.X - c.X, a.Y - c.Y);
                var a0 = Math.Atan2(a.Y - c.Y, a.X - c.X);
                var a1 = Math.Atan2(b.Y - c.Y, b.X - c.X);
                if (a1 <= a0) a1 += 2 * Math.PI;
                var am = (a0 + a1) / 2;
                var mid = Vec.ToWorld(fr, new Vec2(c.X + r * Math.Cos(am), c.Y + r * Math.Sin(am)));
                outp.Add(new Piece { Edges = new List<Sh> { Occ.MakeThreePointArc(W(arc.A), mid, W(arc.B)) }, A = a, B = b, Src = e.Id });
            }
            else if (e is SkSpline sp)
            {
                var pts = sp.Pts.Select(p => ix.Pt(p)).ToList();
                if (pts.Count < 2) continue;
                var edges = SketchGeom.SplineBeziers(pts).Select(bz => Occ.MakeBezierCurve(bz.Select(p => Vec.ToWorld(fr, p)).ToList())).ToList();
                outp.Add(new Piece { Edges = edges, A = pts[0], B = pts[pts.Count - 1], Src = e.Id });
            }
            else if (e is SkCircle ci)
            {
                if (ci.R > 0) outp.Add(new Piece { Edges = new List<Sh> { Occ.MakeCircle(ci.R, W(ci.C), fr.N) }, Src = e.Id });
            }
        }
        return outp;
    }

    private sealed class Chain
    {
        public List<Piece> Pieces = new();
        public bool Closed;
    }

    /// <summary>Connected chains of pieces, each in order end to end (closed curves alone).</summary>
    private static List<Chain> Chains(List<Piece> pieces)
    {
        var size = 0.0;
        foreach (var p in pieces)
            foreach (var q in new[] { p.A, p.B })
                if (q is { } v) size = Math.Max(size, Math.Max(Math.Abs(v.X), Math.Abs(v.Y)));
        var tol = 1e-6 * (1 + size);
        bool Same(Vec2 p, Vec2 q) => Hyp(p.X - q.X, p.Y - q.Y) < tol;
        var rest = new List<Piece>(pieces);
        var outp = new List<Chain>();
        while (rest.Count > 0)
        {
            var first = rest[0];
            rest.RemoveAt(0);
            if (first.A == null || first.B == null)
            {
                outp.Add(new Chain { Pieces = new List<Piece> { first }, Closed = true });
                continue;
            }
            var chain = new List<Piece> { first };
            var head = first.A.Value;
            var tail = first.B.Value;
            while (true)
            {
                var i = rest.FindIndex(p => p.A != null && p.B != null && (Same(p.A.Value, tail) || Same(p.B.Value, tail) || Same(p.A.Value, head) || Same(p.B.Value, head)));
                if (i < 0 || Same(head, tail)) break;
                var p = rest[i];
                rest.RemoveAt(i);
                if (Same(p.A!.Value, tail)) { chain.Add(p); tail = p.B!.Value; }
                else if (Same(p.B!.Value, tail)) { chain.Add(p); tail = p.A!.Value; }
                else if (Same(p.A!.Value, head)) { chain.Insert(0, p); head = p.B!.Value; }
                else { chain.Insert(0, p); head = p.A!.Value; }
            }
            outp.Add(new Chain { Pieces = chain, Closed = Same(head, tail) });
        }
        return outp;
    }

    // ---------- meshes of surface bodies ----------

    private sealed class BodyMesh
    {
        public float[] Positions = Array.Empty<float>();
        public float[] Normals = Array.Empty<float>();
        public uint[] Indices = Array.Empty<uint>();
        /// <summary>Face of each vertex, by its index in the body's faces.</summary>
        public float[] VFace = Array.Empty<float>();
        public float[] Lines = Array.Empty<float>();
        /// <summary>Edge of each line point, by its index in bodyEdges.</summary>
        public float[] Ids = Array.Empty<float>();
        public float[] Vertices = Array.Empty<float>();
    }

    private sealed class BodyMeshEntry
    {
        public double Tol;
        public double Ang;
        public BodyMesh M = null!;
    }

    private sealed class BoxEntry
    {
        public (Vec3 Min, Vec3 Max)? Box;
    }

    private static readonly ConditionalWeakTable<SurfaceBody, BodyMeshEntry> BodyMeshCache = new();
    private static readonly ConditionalWeakTable<SurfaceBody, BoxEntry> BodyBoxCache = new();

    private static (Vec3 Min, Vec3 Max)? BodyBox(SurfaceBody b)
    {
        if (BodyBoxCache.TryGetValue(b, out var h)) return h.Box;
        var box = Occ.Bbox(b.Shape);
        BodyBoxCache.Remove(b);
        BodyBoxCache.Add(b, new BoxEntry { Box = box });
        return box;
    }

    private static int PickClaimed(List<int> cands, HashSet<int> claimed, int fallback)
    {
        foreach (var c in cands) if (!claimed.Contains(c)) return c;
        if (cands.Count > 0) return cands[0];
        return fallback;
    }

    private static BodyMesh BodyMeshOf(SurfaceBody body, double tol, double ang)
    {
        if (BodyMeshCache.TryGetValue(body, out var hit) && hit.Tol == tol && hit.Ang == ang) return hit.M;
        var m = Occ.MeshShape(body.Shape, tol, ang);
        var fIndex = new Occ.ShapeIndex(body.Faces.Select(x => x.Shape).ToList());
        var vface = new float[m.Positions.Length / 3];
        var claimed = new HashSet<int>();
        for (var g = 0; g + 2 < m.FaceGroups.Length; g += 3)
        {
            var start = m.FaceGroups[g];
            var count = m.FaceGroups[g + 1];
            var cands = fIndex.FindHash(m.FaceGroups[g + 2]);
            var fi = PickClaimed(cands, claimed, 0);
            claimed.Add(fi);
            for (var t = start; t < start + count; t++) vface[m.Indices[t]] = fi;
        }
        var bes = BodyEdges(body);
        var eIndex = new Occ.ShapeIndex(bes.Select(e => e.Shape).ToList());
        var em = Occ.MeshEdgesOf(body.Shape, tol, ang);
        var lines = new List<float>();
        var ids = new List<float>();
        var claimedE = new HashSet<int>();
        for (var g = 0; g + 2 < em.Groups.Length; g += 3)
        {
            var start = em.Groups[g];
            var count = em.Groups[g + 1];
            var cands = eIndex.FindHash(em.Groups[g + 2]);
            var ei = PickClaimed(cands, claimedE, 0);
            claimedE.Add(ei);
            var e = ei >= 0 && ei < bes.Count ? bes[ei] : null;
            // Seams (a closed face meeting itself) are not drawn.
            if (e != null && e.Faces.Count == 1 && Occ.IsClosedInFace(e.Shape, body.Faces[e.Faces[0]].Shape)) continue;
            for (var k = start; k < start + count; k++)
            {
                lines.Add(em.Lines[k * 3]);
                lines.Add(em.Lines[k * 3 + 1]);
                lines.Add(em.Lines[k * 3 + 2]);
                ids.Add(ei);
            }
        }
        var vs = Occ.SubShapes(body.Shape, TopoKind.vertex).Select(Occ.VertexPoint).ToList();
        var vertices = new float[vs.Count * 3];
        for (var i = 0; i < vs.Count; i++)
        {
            vertices[i * 3] = (float)vs[i].X;
            vertices[i * 3 + 1] = (float)vs[i].Y;
            vertices[i * 3 + 2] = (float)vs[i].Z;
        }
        var outp = new BodyMesh
        {
            Positions = m.Positions,
            Normals = m.Normals,
            Indices = m.Indices,
            VFace = vface,
            Lines = lines.ToArray(),
            Ids = ids.ToArray(),
            Vertices = vertices,
        };
        BodyMeshCache.Remove(body);
        BodyMeshCache.Add(body, new BodyMeshEntry { Tol = tol, Ang = ang, M = outp });
        return outp;
    }

    /// <summary>
    /// Whether an offset of `base` by d is one: no face collapsed to nothing, and
    /// no part of it nearer the base than d. Offsetting a curved face inward by
    /// its radius or more turns it inside out.
    /// </summary>
    private static bool OffsetHolds(Sh outp, Sh baseShape, double d)
    {
        var size = Math.Max(Math.Max(Occ.SizeOf(baseShape), d), 1);
        if (Occ.SubShapes(outp, TopoKind.face).Any(f => !(Occ.AreaOf(f) > size * size * 1e-9))) return false;
        var q = Occ.Nearest(outp, baseShape);
        return q.HasValue && q.Value.D > d * (1 - 1e-3) - size * 1e-6;
    }

    /// <summary>Groups faces into pieces connected across edges that do not lie on the tool.</summary>
    private static List<List<int>> Components(List<Sh> faces, Sh tool, double tol)
    {
        var edgeFaces = new Dictionary<int, List<(Sh E, List<int> F)>>();
        for (var fi = 0; fi < faces.Count; fi++)
        {
            foreach (var e in Occ.SubShapes(faces[fi], TopoKind.edge))
            {
                var h = Occ.HashOf(e);
                if (!edgeFaces.TryGetValue(h, out var l)) edgeFaces[h] = l = new List<(Sh, List<int>)>();
                var hitIdx = l.FindIndex(x => x.E.IsSame(e));
                if (hitIdx >= 0)
                {
                    if (!l[hitIdx].F.Contains(fi)) l[hitIdx].F.Add(fi);
                }
                else
                {
                    l.Add((e, new List<int> { fi }));
                }
            }
        }
        var parent = Enumerable.Range(0, faces.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        foreach (var l in edgeFaces.Values)
        {
            foreach (var (e, f) in l)
            {
                if (f.Count < 2) continue;
                var mid = Occ.DescribeEdge(e).Mid;
                var q = Occ.Nearest(Occ.VertexAt(mid), tool);
                if (q.HasValue && q.Value.D < tol * 10) continue;
                for (var k = 1; k < f.Count; k++) parent[Find(f[k])] = Find(f[0]);
            }
        }
        var groups = new Dictionary<int, List<int>>();
        for (var i = 0; i < faces.Count; i++)
        {
            var r = Find(i);
            if (groups.TryGetValue(r, out var g)) g.Add(i);
            else groups[r] = new List<int> { i };
        }
        return groups.Values.ToList();
    }

    /// <summary>
    /// A point on a face, as far from `avoid` as can be found: the middle of its
    /// parameter range lies outside a face with a hole, so a grid over that range
    /// is tried, keeping the points that are on the face.
    /// </summary>
    private static Vec3 InteriorPoint(Sh face, Sh avoid, double tol)
    {
        var ad = new BRepAdaptor_Surface(TopoDS.Face(face), true);
        var u0 = ad.FirstUParameter();
        var u1 = ad.LastUParameter();
        var v0 = ad.FirstVParameter();
        var v1 = ad.LastVParameter();
        Vec3 At(double u, double v) => Occ.Xyz(ad.Value(u0 + (u1 - u0) * u, v0 + (v1 - v0) * v));
        var pts = new List<Vec3> { At(0.5, 0.5) };
        const int n = 6;
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
                pts.Add(At((i + 0.5) / n, (j + 0.5) / n));
        var best = pts[0];
        var bd = -1.0;
        foreach (var p in pts)
        {
            var v = Occ.VertexAt(p);
            if ((Occ.Nearest(v, face)?.D ?? double.PositiveInfinity) > tol) continue;
            var d = Occ.Nearest(v, avoid)?.D ?? 0;
            if (d > bd) { bd = d; best = p; }
        }
        return best;
    }

    /// <summary>
    /// Shapes less repeats: a file that names one edge or face twice made two
    /// overlapping strips or offsets of it.
    /// </summary>
    private static List<Sh> Distinct(List<Sh> shapes)
    {
        var outp = new List<Sh>();
        foreach (var s in shapes)
            if (!outp.Any(o => ReferenceEquals(o, s) || o.IsSame(s))) outp.Add(s);
        return outp;
    }

    /// <summary>The face of a shape nearest a point.</summary>
    private static Sh? NearestFace(Sh shape, Vec3 p)
    {
        var faces = Occ.SubShapes(shape, TopoKind.face);
        if (faces.Count == 1) return faces[0];
        var v = Occ.VertexAt(p);
        Sh? best = null;
        var bd = double.PositiveInfinity;
        foreach (var f in faces)
        {
            var d = Occ.Nearest(v, f)?.D ?? double.PositiveInfinity;
            if (d < bd) { bd = d; best = f; }
        }
        return best;
    }

    private readonly record struct StripResult(bool Straight, Sh? Shape);

    /// <summary>
    /// A strip of width d straight out from a curved edge of a face, tangent to
    /// the face, where the outward direction turns along the edge: ruled between
    /// the edge and the curve d out from it. Straight when the direction does not
    /// turn, so a prism makes the strip exactly; null when the strip cannot be made.
    /// </summary>
    private static StripResult? RuledStrip(Sh edge, Sh face, Vec3 outMid, int sign, double d)
    {
        try
        {
            var ad = new BRepAdaptor_Curve(TopoDS.Edge(edge));
            var far = new List<Vec3>();
            var turns = false;
            var f = ad.FirstParameter();
            var l = ad.LastParameter();
            const int N = 64;
            for (var i = 0; i <= N; i++)
            {
                var q = new gp_Pnt();
                var v = new gp_Vec();
                ad.D1(f + (l - f) * i / N, ref q, ref v);
                var p = Occ.Xyz(q);
                var t = Occ.Xyz(v);
                var n = Occ.NormalAt(face, p);
                if (n == null || !(Vec.Len(t) > 1e-12)) return null;
                var outward = Vec.Scale(Vec.Normalize(Vec.Cross(Vec.Normalize(t), n.Value)), sign);
                if (Vec.Dot(outward, outMid) < 1 - 1e-9) turns = true;
                far.Add(Vec.Add(p, Vec.Scale(outward, d)));
            }
            if (!turns) return new StripResult(true, null);
            if (Occ.DescribeEdge(edge).Closed) far[far.Count - 1] = far[0];
            var farEdge = Occ.MakeBSplineApproximation(far, Math.Max(1e-6, d * 1e-5));
            var wire1 = Occ.AssembleWire(new List<Sh> { edge });
            var wire2 = Occ.AssembleWire(new List<Sh> { farEdge });
            var s = Occ.ThruSectionsSurface(new List<Sh> { wire1, wire2 }, true);
            if (s == null || Occ.IsEmpty(s)) return null;
            return new StripResult(false, s);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Whether an edge has points on both sides of an axis lying in its plane (normal n).</summary>
    private static bool CrossesAxis(Sh edge, Vec3 p, Vec3 d, Vec3 n)
    {
        try
        {
            var ad = new BRepAdaptor_Curve(TopoDS.Edge(edge));
            var f = ad.FirstParameter();
            var l = ad.LastParameter();
            var sides = new HashSet<int>();
            var size = Math.Max(1, Occ.DescribeEdge(edge).Length);
            for (var i = 0; i <= 32; i++)
            {
                var q = ad.Value(f + (l - f) * i / 32);
                var s = Vec.Dot(Vec.Cross(d, Vec.Sub(Occ.Xyz(q), p)), n);
                if (Math.Abs(s) > 1e-7 * size) sides.Add(Math.Sign(s));
            }
            return sides.Count > 1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Unit tangent of an edge at the point of it nearest p.</summary>
    private static Vec3? EdgeTangent(Sh edge, Vec3 p)
    {
        try
        {
            var ad = new BRepAdaptor_Curve(TopoDS.Edge(edge));
            var f = ad.FirstParameter();
            var l = ad.LastParameter();
            var best = f;
            var bd = double.PositiveInfinity;
            for (var i = 0; i <= 32; i++)
            {
                var t = f + (l - f) * i / 32;
                var q = ad.Value(t);
                var d = Vec.Dist(Occ.Xyz(q), p);
                if (d < bd) { bd = d; best = t; }
            }
            var q2 = new gp_Pnt();
            var v = new gp_Vec();
            ad.D1(best, ref q2, ref v);
            var outp = Occ.Xyz(v);
            return Vec.Len(outp) > 1e-12 ? Vec.Normalize(outp) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// A solid made by thickening a surface by t along its normal (negative:
    /// against it; both: half each way). A smooth surface is offset as a whole;
    /// across sharp edges between faces that offset leaves gaps, so each face is
    /// thickened alone and the slabs joined, with a wedge filling the corner
    /// outside each sharp (straight) edge, as the offset faces would meet there.
    /// </summary>
    private static Sh? ThickSolid(Sh shape, double t, bool both, double area)
    {
        // A thickened surface takes at least a third of area x thickness (a sphere
        // thickened inward to its centre; less means its offset turned inside out)
        // and no more than its box grown by the thickness.
        var box = Occ.Bbox(shape);
        var grown = box is { } b0
            ? (b0.Max.X - b0.Min.X + 2 * Math.Abs(t)) * (b0.Max.Y - b0.Min.Y + 2 * Math.Abs(t)) * (b0.Max.Z - b0.Min.Z + 2 * Math.Abs(t))
            : double.PositiveInfinity;
        bool Plausible(double v) => v > (area * Math.Abs(t) / 3) * (1 - 1e-6) && v < grown * (1 + 1e-6);
        Sh? Make(Sh baseShape)
        {
            var start = both ? Occ.OffsetBySimple(baseShape, -t / 2) : baseShape;
            return start != null ? Occ.ThickSolidSimple(start, t) : null;
        }
        var sharp = SharpEdges(shape);
        if (sharp == null) return null;
        if (sharp.Count == 0)
        {
            var whole = Make(shape);
            if (whole != null && !Occ.IsEmpty(whole)) return Plausible(Occ.VolumeOf(whole)) && Occ.IsValid(whole) ? whole : null;
            // A closed surface (a sphere) has no edge to thicken from: the solid
            // between it and its offset, the larger less the smaller.
            var shells = Occ.SubShapes(shape, TopoKind.shell);
            var faces = Occ.SubShapes(shape, TopoKind.face);
            var shell = shells.Count == 1 ? shells[0] : shells.Count == 0 && faces.Count == 1 ? Occ.ClosedShellOfFace(faces[0]) : null;
            if (shell == null || Occ.Sew(new List<Sh> { shell }, 1e-6).Free > 0) return null;
            var a = both ? -t / 2 : 0;
            var b = both ? t / 2 : t;
            Sh? SolidAt(double off)
            {
                var s = off != 0 ? Occ.OffsetBySimple(shell, off) : shell;
                // Offset inward past its centre, a sphere comes out inside out (see OffsetHolds).
                if (s == null || (off != 0 && !OffsetHolds(s, shell, Math.Abs(off)))) return null;
                var sh = Occ.SubShapes(s, TopoKind.shell);
                return sh.Count == 1 ? Occ.SolidFromShellOrNull(sh[0]) : null;
            }
            var sa = SolidAt(a);
            var sb = SolidAt(b);
            if (sa == null || sb == null) return null;
            var big = Occ.VolumeOf(sa) > Occ.VolumeOf(sb) ? sa : sb;
            var small = Occ.VolumeOf(sa) > Occ.VolumeOf(sb) ? sb : sa;
            try
            {
                var outp = Occ.Cut(big, small);
                return Plausible(Occ.VolumeOf(outp)) && Occ.IsValid(outp) ? outp : null;
            }
            catch
            {
                return null;
            }
        }
        // Wedges are built for straight edges only.
        if (sharp.Any(e => e.Desc.Type != "line")) return null;
        var pieces = new List<Sh>();
        foreach (var f in Occ.SubShapes(shape, TopoKind.face))
        {
            var slab = Make(f);
            if (slab == null || !(Occ.VolumeOf(slab) > 0)) return null;
            pieces.Add(slab);
        }
        var sides = both ? new[] { t / 2, -t / 2 } : new[] { t };
        foreach (var e in sharp)
        {
            var kk = 1 + Vec.Dot(e.Na, e.Nb);
            if (kk < 1e-6) return null;
            foreach (var s in sides)
            {
                var P = e.Desc.A;
                var quad = new[]
                {
                    P,
                    Vec.Add(P, Vec.Scale(e.Na, s)),
                    Vec.Add(P, Vec.Scale(Vec.Add(e.Na, e.Nb), s / kk)),
                    Vec.Add(P, Vec.Scale(e.Nb, s)),
                };
                try
                {
                    var wire = Occ.AssembleWire(Enumerable.Range(0, 4).Select(i => Occ.MakeLine(quad[i], quad[(i + 1) % 4])).ToList());
                    var face = Occ.MakeFace(wire);
                    pieces.Add(Occ.Prism(face, Vec.Sub(e.Desc.B, e.Desc.A)));
                }
                catch
                {
                    // Faces meeting flat (no corner to fill) make no quad.
                }
            }
        }
        var fused = Occ.FuseParts(pieces[0], pieces.Skip(1).ToList());
        if (fused == null) return null;
        var outShape = Occ.UnifySameDomain(fused);
        return Plausible(Occ.VolumeOf(outShape)) && Occ.IsValid(outShape) ? outShape : null;
    }

    private sealed class SharpEdge
    {
        public EdgeDesc Desc = null!;
        public Vec3 Na;
        public Vec3 Nb;
    }

    /// <summary>Edges between two faces of a shell whose normals differ there, with the normals at the edge's start (null when a normal cannot be found).</summary>
    private static List<SharpEdge>? SharpEdges(Sh shape)
    {
        var faces = Occ.SubShapes(shape, TopoKind.face);
        if (faces.Count < 2) return new List<SharpEdge>();
        var edges = Occ.SubShapes(shape, TopoKind.edge);
        var index = new Occ.ShapeIndex(edges);
        var adj = new List<int>[edges.Count];
        for (var i = 0; i < edges.Count; i++) adj[i] = new List<int>();
        for (var fi = 0; fi < faces.Count; fi++)
        {
            foreach (var e in Occ.SubShapes(faces[fi], TopoKind.edge))
            {
                var j = index.Find(e);
                if (j >= 0 && !adj[j].Contains(fi)) adj[j].Add(fi);
            }
        }
        var outp = new List<SharpEdge>();
        for (var i = 0; i < edges.Count; i++)
        {
            if (adj[i].Count != 2) continue;
            var desc = Occ.DescribeEdge(edges[i]);
            var na = Occ.NormalAt(faces[adj[i][0]], desc.Mid);
            var nb = Occ.NormalAt(faces[adj[i][1]], desc.Mid);
            if (na == null || nb == null) return null;
            if (Vec.Dot(na.Value, nb.Value) < Math.Cos(Math.PI / 180))
            {
                var a = Occ.NormalAt(faces[adj[i][0]], desc.A);
                var b = Occ.NormalAt(faces[adj[i][1]], desc.A);
                if (a == null || b == null) return null;
                outp.Add(new SharpEdge { Desc = desc, Na = a.Value, Nb = b.Value });
            }
        }
        return outp;
    }

    /// <summary>Whether edges join into one closed loop: every end point is shared by two of them.</summary>
    private static bool ClosesLoop(List<Sh> edges)
    {
        if (edges.Count == 0) return false;
        var ends = new List<Vec3>();
        foreach (var e in edges)
        {
            var d = Occ.DescribeEdge(e);
            if (d.Closed)
            {
                if (edges.Count == 1) return true;
                return false;
            }
            ends.Add(d.A);
            ends.Add(d.B);
        }
        var size = 1.0;
        foreach (var p in ends) size = Math.Max(size, Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z))));
        var tol = 1e-5 * size;
        return ends.All(p => ends.Count(q => Vec.Dist(p, q) < tol) == 2);
    }

    /// <summary>Closed loops of the edges bounding only one of the faces (the holes left in them).</summary>
    private static List<List<Sh>> BoundaryLoops(List<Sh> faces)
    {
        var seen = new Dictionary<int, List<(Sh E, int N)>>();
        foreach (var f in faces)
        {
            foreach (var e in Occ.SubShapes(f, TopoKind.edge))
            {
                var h = Occ.HashOf(e);
                if (!seen.TryGetValue(h, out var l)) seen[h] = l = new List<(Sh, int)>();
                var hitIdx = l.FindIndex(x => x.E.IsSame(e));
                if (hitIdx >= 0) l[hitIdx] = (l[hitIdx].E, l[hitIdx].N + 1);
                else l.Add((e, 1));
            }
        }
        var free = seen.Values.SelectMany(l => l).Where(x => x.N == 1).Select(x => x.E).ToList();
        var ends = free.Select(e => Occ.SubShapes(e, TopoKind.vertex).Select(Occ.VertexPoint).ToList()).ToList();
        var used = new HashSet<int>();
        var loops = new List<List<Sh>>();
        const double tol = 1e-6;
        for (var i = 0; i < free.Count; i++)
        {
            if (used.Contains(i)) continue;
            used.Add(i);
            var loop = new List<Sh> { free[i] };
            var start = ends[i][0];
            var tail = ends[i][^1];
            for (var guard = 0; guard < free.Count && Vec.Dist(start, tail) > tol; guard++)
            {
                var j = -1;
                for (var k = 0; k < free.Count; k++)
                {
                    if (!used.Contains(k) && ends[k].Any(p => Vec.Dist(p, tail) < tol)) { j = k; break; }
                }
                if (j < 0) break;
                used.Add(j);
                loop.Add(free[j]);
                tail = Vec.Dist(ends[j][0], tail) < tol ? ends[j][^1] : ends[j][0];
            }
            loops.Add(loop);
        }
        return loops;
    }

    /// <summary>A patch over a closed loop of edges.</summary>
    private static Sh? FillLoop(List<Sh> edges)
    {
        if (edges.Count > MAX_FILL_EDGES) return null;
        var s = Occ.MakeFilling(edges);
        return s == null || Occ.IsEmpty(s) ? null : s;
    }
}
