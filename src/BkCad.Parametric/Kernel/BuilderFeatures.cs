// Ported from reference/everything/src/parametric/src/kernel/build.ts (AGPL-3.0-only).
// The feature-specific half of ModelBuilder (see ModelBuilder.cs).

using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;
using OCC.Core.BRepFilletAPI;
using OCC.Core.BRepOffsetAPI;
using OCC.Core.ChFi3d;
using OCC.Core.TopoDS;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

public sealed partial class ModelBuilder
{
    private static double JsRound(double x) => Math.Floor(x + 0.5);

    private void ApplyPlane(PlaneFeature f, BuildState st)
    {
        var baseFrame = ResolvePlane(f.Ref, st);
        var off = Num(f, "offset") * (f.Flip ? -1 : 1);
        st.Frames[f.Id] = new Frame(Vec.Add(baseFrame.O, Vec.Scale(baseFrame.N, off)), baseFrame.X, baseFrame.Y, baseFrame.N);
    }

    /// <summary>Distance from a plane point along dir to just past the far side of the body.</summary>
    private double ThroughAllDepth(BuildState st, Vec3 origin, Vec3 dir, bool cut = true)
    {
        var b = st.Body != null ? BoxOf(st.Body) : null;
        if (b is null)
        {
            if (!cut) throw new FeatureError("Through All needs a body to extrude through. Use Blind.");
            return 1000;
        }
        var far = 0.0;
        for (var i = 0; i < 8; i++)
        {
            var c = new Vec3(
                (i & 1) != 0 ? b.Max.X : b.Min.X,
                (i & 2) != 0 ? b.Max.Y : b.Min.Y,
                (i & 4) != 0 ? b.Max.Z : b.Min.Z);
            far = Math.Max(far, Vec.Dot(Vec.Sub(c, origin), dir));
        }
        // A cut goes a little past the body, which avoids coincident faces in
        // the boolean; a boss stops at the far side of the body.
        return cut ? far + Math.Max(1e-3, Vec.Dist(b.Min, b.Max) * 0.01) : far;
    }

    private void ApplyExtrude(ExtrudeFeature f, BuildState st)
    {
        if (f.Thin != null) throw new FeatureError(ThinUnsupported);
        var (regions, frame, _) = SketchRegions(f.Sketch, st, f.Contours);
        var sign = (f.Cut ? -1 : 1) * (f.Flip ? -1 : 1);
        var dir = Vec.Scale(frame.N, sign);
        var d1 = f.End == "throughAll" ? ThroughAllDepth(st, frame.O, dir, f.Cut) : Num(f, "depth");
        const string noBody = "There is no body to extrude through in this direction. Reverse the direction or use Blind.";
        if (d1 <= 0) throw new FeatureError(f.End == "throughAll" ? noBody : "Depth must be greater than zero");
        double start = 0;
        var total = d1;
        if (f.End == "midPlane") { start = -d1 / 2; total = d1; }
        else if (f.Dir2 != null)
        {
            var d2 = f.Dir2.End == "throughAll" ? ThroughAllDepth(st, frame.O, Vec.Scale(dir, -1), f.Cut) : Num(f, "dir2.depth");
            // Reversing Direction 1 cannot fix Direction 2: say which one has no body.
            if (!(d2 > 0)) throw new FeatureError(f.Dir2.End == "throughAll" ? "There is no body to extrude through in Direction 2. Use Blind for it, or turn Direction 2 off." : "Direction 2 depth must be greater than zero");
            start = -d2;
            total = d1 + d2;
        }
        d1 = total;
        var draft = f.Draft.IsNumber ? f.Draft.Number : (f.Draft.Text.Length > 0 ? Num(f, "draft") : 0);
        if (draft < 0) throw new FeatureError("The draft angle cannot be negative. Use Draft outward to taper the other way.");
        if (draft >= 90) throw new FeatureError("The draft angle must be less than 90 degrees");
        Sh ExtrudeAll(double from, double length, Vec3 d)
        {
            var pieces = new List<Sh>();
            foreach (var r in regions)
            {
                var solid = RegionSolid(r, frame, face => Occ.BasicFaceExtrusion(face, Vec.Scale(d, length)));
                if (from != 0) solid = Occ.Translated(solid, Vec.Scale(d, from));
                pieces.Add(solid);
            }
            return pieces.Count == 1 ? pieces[0] : Occ.FuseAll(pieces);
        }
        Sh tool;
        if (draft > 1e-9)
        {
            // A taper that closes the profile (or, outward, one of its holes)
            // before the end would carry on through the apex and widen again: a
            // cone would become an hourglass with no error.
            var inset = Math.Max(total + start, -start) * Math.Tan(draft * Math.PI / 180);
            foreach (var r in regions)
            {
                var room = f.DraftOutward
                    ? r.Holes.Select(h => Inradius(h.Segs, new List<List<Seg2>>())).DefaultIfEmpty(double.PositiveInfinity).Min()
                    : Inradius(r.Outer.Segs, r.Holes.Select(h => h.Segs).ToList());
                if (inset >= room * (1 - 1e-9)) throw new FeatureError("The draft closes the profile before the end of the extrusion. Use a smaller draft angle or depth.");
            }
            // Both directions taper away from the sketch plane, which keeps the
            // sketched profile (like other CAD systems do).
            var angle = draft * (f.DraftOutward ? -1 : 1);
            touchingHoles = false;
            try
            {
                tool = DraftLateral(ExtrudeAll(0, total + start, dir), frame, dir, 0, angle);
                if (start < 0)
                {
                    var back = Vec.Scale(dir, -1);
                    tool = Occ.Fuse(tool, DraftLateral(ExtrudeAll(0, -start, back), frame, back, 0, angle));
                }
            }
            catch (Exception)
            {
                // The faces of a hole touching the outline meet at a single line, which cannot be tapered.
                if (touchingHoles) throw new FeatureError("The draft cannot taper a hole that touches the outline or another hole. Move the hole off it, or extrude without draft.");
                throw;
            }
        }
        else tool = ExtrudeAll(start, d1, dir);
        string Classify(SurfDesc d, int _k, Sh shape)
        {
            if (d.Type == "plane" && Math.Abs(Vec.Dot(d.D, frame.N)) > 1 - 1e-6)
            {
                var s = Vec.Dot(Vec.Sub(d.Center, frame.O), dir);
                return Math.Abs(s - start) < Math.Abs(s - (start + d1)) ? "cap0" : "cap1";
            }
            return "side:" + NearestSrc(regions, Vec.ToLocal(frame, Occ.FaceMidPoint(shape)));
        }
        ApplyTool(f.Id, st, tool, NameTool(f.Id, tool, Classify), f.Cut);
    }

    private Sh DraftLateral(Sh tool, Frame fr, Vec3 dir, double start, double angleDeg)
    {
        var origin = Vec.Add(fr.O, Vec.Scale(dir, start));
        var builder = new BRepOffsetAPI_DraftAngle(tool);
        var pln = Occ.Plane(origin, dir);
        var gd = Occ.Gdir(dir);
        try
        {
            foreach (var face in Occ.SubShapes(tool, TopoKind.face))
            {
                var d = Occ.DescribeFace(face);
                if (d.Type == "plane" && Math.Abs(Vec.Dot(d.D, dir)) > 1 - 1e-6) continue;
                builder.Add(TopoDS.Face(face), gd, angleDeg * Math.PI / 180, pln, true);
                if (!builder.AddDone()) throw new FeatureError("Draft could not be applied to the profile");
            }
            builder.Build();
            return builder.Shape();
        }
        catch (FeatureError)
        {
            throw;
        }
        catch (Exception)
        {
            throw new FeatureError("Draft could not be applied to the profile");
        }
    }

    private void ApplyRevolve(RevolveFeature f, BuildState st)
    {
        if (f.Thin != null) throw new FeatureError(ThinUnsupported);
        var (regions, frame, sketch) = SketchRegions(f.Sketch, st, f.Contours);
        (Vec3 P, Vec3 D) axis;
        if (f.Axis != null) axis = ResolveAxis(f.Axis, st);
        else
        {
            var ix = new SketchIndex(sketch.Entities);
            var lines = sketch.Entities.OfType<SkLine>().Where(l => l.Construction == true).ToList();
            // Construction lines ending on the profile (a center rectangle's
            // diagonals, the full length a sketch fillet keeps) are part of the
            // shape: a centerline standing free of it is the axis, wherever it is listed.
            var onProfile = new HashSet<string>();
            foreach (var e in sketch.Entities)
            {
                if (e is SkPoint || e.Construction == true) continue;
                foreach (var id in SketchGeom.PointIdsOf(e)) onProfile.Add(id);
            }
            var cl = lines.FirstOrDefault(l => l.Ext == null && !onProfile.Contains(l.A) && !onProfile.Contains(l.B)) ?? lines.FirstOrDefault();
            if (cl is null) throw new FeatureError("Select an axis of revolution (or add a centerline to the sketch)");
            var a = Vec.ToWorld(frame, ix.Pt(cl.A));
            var b = Vec.ToWorld(frame, ix.Pt(cl.B));
            axis = (a, Vec.Normalize(Vec.Sub(b, a)));
        }
        var angle = Num(f, "angle");
        if (angle <= 0) throw new FeatureError("Angle must be greater than zero");
        // More than a turn used to be cut to one without a word.
        if (angle > 360 + 1e-9) throw new FeatureError("The angle cannot be more than 360 degrees");
        // Map a 3D point back into the sketch plane by undoing the rotation.
        var a2 = Vec.ToLocal(frame, axis.P);
        var b2 = Vec.ToLocal(frame, Vec.Add(axis.P, axis.D));
        var d2x = b2.X - a2.X;
        var d2y = b2.Y - a2.Y;
        var dl = Math.Sqrt(d2x * d2x + d2y * d2y);
        if (dl == 0) dl = 1;
        d2x /= dl;
        d2y /= dl;
        var perp = new Vec2(-d2y, d2x);
        if (Math.Abs(Vec.Dot(axis.D, frame.N)) < 1e-6 && Math.Abs(Vec.Dot(Vec.Sub(axis.P, frame.O), frame.N)) < 1e-6 * (1 + Vec.Len(axis.P)))
        {
            // A profile on both sides of an in-plane axis would sweep through itself.
            double lo = 0, hi = 0, size = 0;
            foreach (var r in regions)
            {
                foreach (var q in r.Outer.Poly)
                {
                    var s = (q.X - a2.X) * perp.X + (q.Y - a2.Y) * perp.Y;
                    lo = Math.Min(lo, s);
                    hi = Math.Max(hi, s);
                    size = Math.Max(size, Math.Abs(s));
                }
            }
            var tol = 1e-6 * (1 + size);
            if (lo < -tol && hi > tol) throw new FeatureError("The profile crosses the axis of revolution. Keep it on one side of the axis.");
        }
        var sgn = f.Flip ? -1 : 1;
        var d = Vec.Scale(axis.D, sgn);
        var pieces = new List<Sh>();
        foreach (var r in regions)
        {
            var solid = RegionSolid(r, frame, face => Occ.Revolution(face, axis.P, d, angle));
            if (f.End == "midPlane" && angle < 360) solid = Occ.Rotated(solid, axis.P, d, -angle * Math.PI / 360);
            pieces.Add(solid);
        }
        var tool = pieces.Count == 1 ? pieces[0] : Occ.FuseAll(pieces);
        var s0 = regions[0].Sample;
        double side = Math.Sign((s0.X - a2.X) * perp.X + (s0.Y - a2.Y) * perp.Y);
        if (side == 0) side = 1;
        // Mid-plane revolves were turned back by half the angle; undo that to
        // compare with the sketch plane.
        var back = f.End == "midPlane" && angle < 360 ? angle * Math.PI / 360 : 0;
        bool InPlane(Vec3 p) => Math.Abs(Vec.Dot(Vec.Sub(p, frame.O), frame.N)) < 1e-6 * (1 + Vec.Len(p));
        bool OnSide(Vec2 q) => side * ((q.X - a2.X) * perp.X + (q.Y - a2.Y) * perp.Y) >= -1e-6 * (1 + Math.Sqrt(q.X * q.X + q.Y * q.Y));
        string Classify(SurfDesc desc, int _k, Sh shape)
        {
            if (desc.Type == "plane" && Math.Abs(Vec.Dot(desc.D, axis.D)) < 1e-6)
                return InPlane(RotatePoint(desc.Center, axis.P, d, back)) ? "cap0" : "cap1";
            // A full surface of revolution has its centroid on the axis, so locate
            // the face by the profile curve that generated it: its edge in the
            // sketch plane on the profile's side (the middle of that edge, as the
            // middle of its ends can lie on another curve, like the chord of an arc).
            foreach (var e in Occ.SubShapes(shape, TopoKind.edge))
            {
                var ed = Occ.DescribeEdge(e);
                var ends = new[] { ed.A, ed.B, ed.Mid }.Select(p => RotatePoint(p, axis.P, d, back)).ToArray();
                if (!ends.All(InPlane)) continue;
                var mid = Vec.ToLocal(frame, ends[2]);
                if (OnSide(mid)) return "side:" + NearestSrc(regions, mid);
            }
            var pts = Occ.SubShapes(shape, TopoKind.vertex)
                .Select(v => RotatePoint(Occ.VertexPoint(v), axis.P, d, back))
                .Where(InPlane)
                .Select(p => Vec.ToLocal(frame, p))
                .Where(OnSide)
                .ToList();
            if (pts.Count > 0)
            {
                var c = new Vec2(pts.Average(q => q.X), pts.Average(q => q.Y));
                return "side:" + NearestSrc(regions, c);
            }
            var v = Vec.Sub(desc.Center, axis.P);
            var axial = Vec.Dot(v, axis.D);
            var rho = Vec.Len(Vec.Sub(v, Vec.Scale(axis.D, axial)));
            var p = new Vec2(a2.X + d2x * axial + perp.X * rho * side, a2.Y + d2y * axial + perp.Y * rho * side);
            return "side:" + NearestSrc(regions, p);
        }
        ApplyTool(f.Id, st, tool, NameTool(f.Id, tool, Classify), f.Cut);
    }

    /// <summary>Edges selected directly plus every edge of the selected faces (`from`: edge to the selected face it came from).</summary>
    private List<int> CollectEdges(BuildState st, List<EdgeRef> edges, List<FaceRef> faces, Dictionary<int, int>? from = null)
    {
        var all = EdgesOf(st);
        var seen = new HashSet<int>();
        var output = new List<int>();
        void Add(int i) { if (seen.Add(i)) output.Add(i); }
        foreach (var e in edges) foreach (var i in ResolveEdgePieces(e, st, true)) Add(i);
        foreach (var fr in faces)
        {
            var fi = ResolveFace(fr, st);
            for (var i = 0; i < all.Count; i++)
            {
                if (!all[i].Faces.Contains(fi)) continue;
                Add(i);
                if (from != null) from[i] = fi;
            }
        }
        if (output.Count == 0) throw new FeatureError("Select edges or faces");
        return output;
    }

    private void ApplyFillet(FilletFeature f, BuildState st)
    {
        if (st.Body is null) throw new FeatureError("There is no body to fillet");
        var r = Num(f, "radius");
        if (r <= 0) throw new FeatureError("Radius must be greater than zero");
        var ids = CollectEdges(st, f.Edges, f.Faces);
        var all = EdgesOf(st);
        var builder = new BRepFilletAPI_MakeFillet(st.Body, ChFi3d_FilletShape.ChFi3d_Rational);
        Sh body;
        try
        {
            foreach (var i in ids) builder.Add(r, TopoDS.Edge(all[i].Shape));
            builder.Build();
            body = builder.Shape();
        }
        catch (Exception)
        {
            throw new FeatureError("The fillet could not be created. Try a smaller radius or fewer edges.");
        }
        // OpenCascade sometimes returns a degenerate solid instead of failing.
        if (Degenerate(body, st.Body)) throw new FeatureError("The fillet could not be created. Try a smaller radius.");
        var mids = ids.Select(i => (M: all[i].Desc.Mid, Name: all[i].Name)).ToList();
        st.Faces = NameFaces(f.Id, body, st, new List<NamedFace>(), (d, _) => $"{f.Id}:f:{NearestName(mids, d.Center)}");
        st.Body = body;
        st.Edges = null;
    }

    private void ApplyChamfer(ChamferFeature f, BuildState st)
    {
        if (st.Body is null) throw new FeatureError("There is no body to chamfer");
        var d1 = Num(f, "distance");
        if (d1 <= 0) throw new FeatureError("Distance must be greater than zero");
        var d2 = f.Mode == "twoDistance" ? Num(f, "distance2") : d1;
        if (d2 <= 0) throw new FeatureError("Distance 2 must be greater than zero");
        var angle = f.Mode == "distanceAngle" ? Num(f, "angle") : 45;
        if (!(angle > 0 && angle < 90)) throw new FeatureError("The chamfer angle must be between 0 and 90 degrees");
        var from = new Dictionary<int, int>();
        var ids = CollectEdges(st, f.Edges, f.Faces, from);
        var all = EdgesOf(st);
        var builder = new BRepFilletAPI_MakeChamfer(st.Body);
        Sh body;
        try
        {
            foreach (var i in ids)
            {
                var e = all[i];
                if (f.Mode == "distance") builder.Add(d1, TopoDS.Edge(e.Shape));
                else
                {
                    // Distance 1 is measured on this face. Round a selected face it is
                    // the neighbour of every edge (Flip: the face itself); it used to
                    // depend on the order of the faces, so the chamfer changed sides
                    // from one edge to the next.
                    int fi;
                    if (from.TryGetValue(i, out var sel))
                    {
                        if (f.Flip) fi = sel;
                        else
                        {
                            fi = sel;
                            foreach (var x in e.Faces) if (x != sel) { fi = x; break; }
                        }
                    }
                    else
                    {
                        var idx = f.Flip ? 1 : 0;
                        fi = idx < e.Faces.Count ? e.Faces[idx] : e.Faces[0];
                    }
                    var face = TopoDS.Face(st.Faces[fi].Shape);
                    if (f.Mode == "twoDistance") builder.Add(d1, d2, TopoDS.Edge(e.Shape), face);
                    else builder.AddDA(d1, angle * Math.PI / 180, TopoDS.Edge(e.Shape), face);
                }
            }
            builder.Build();
            body = builder.Shape();
        }
        catch (Exception)
        {
            throw new FeatureError("The chamfer could not be created. Try a smaller distance.");
        }
        if (Degenerate(body, st.Body)) throw new FeatureError("The chamfer could not be created. Try a smaller distance.");
        var mids = ids.Select(i => (M: all[i].Desc.Mid, Name: all[i].Name)).ToList();
        st.Faces = NameFaces(f.Id, body, st, new List<NamedFace>(), (d, _) => $"{f.Id}:c:{NearestName(mids, d.Center)}");
        st.Body = body;
        st.Edges = null;
    }

    private void ApplyShell(ShellFeature f, BuildState st)
    {
        if (st.Body is null) throw new FeatureError("There is no body to shell");
        var t = Num(f, "thickness");
        if (t <= 0) throw new FeatureError("Thickness must be greater than zero");
        var removed = f.Faces.Select(r => st.Faces[ResolveFace(r, st)].Shape).ToList();
        var solids = Occ.SubShapes(st.Body, TopoKind.solid);
        Sh body;
        if (solids.Count <= 1) body = ShellSolid(st.Body, removed, t, f.Outward, st);
        else
        {
            // Separate bodies are shelled one by one: those with a face to open,
            // or every one when the shell opens no face.
            var parts = new List<Sh>();
            foreach (var solid in solids)
            {
                var own = Occ.SubShapes(solid, TopoKind.face);
                var mine = removed.Where(r => own.Any(o => o.IsSame(r))).ToList();
                parts.Add(removed.Count > 0 && mine.Count == 0 ? solid : ShellSolid(solid, mine, t, f.Outward, st));
            }
            body = Occ.Compound(parts);
        }
        var prev = st.Faces;
        st.Faces = NameFaces(f.Id, body, st, new List<NamedFace>(), (d, _) =>
        {
            // Offset faces are parallel to an original face: name after it.
            var best = "x";
            var bd = double.PositiveInfinity;
            foreach (var p in prev)
            {
                if (p.Desc.Type != d.Type) continue;
                var par = d.Type == "plane" ? Math.Abs(Vec.Dot(p.Desc.D, d.D)) > 1 - 1e-6
                    : d.Type == "cylinder" ? Math.Abs(Vec.Dot(p.Desc.D, d.D)) > 1 - 1e-6 && Vec.Dist(p.Desc.P, d.P) < 1e-4
                    : true;
                if (!par) continue;
                var dd = Vec.Dist(p.Desc.Center, d.Center);
                if (dd < bd) { bd = dd; best = p.Name; }
            }
            return $"{f.Id}:in:{best}";
        });
        st.Body = body;
        st.Edges = null;
    }

    /// <summary>Shells one solid, opening the given faces of it (none: a closed hollow solid).</summary>
    private Sh ShellSolid(Sh solid, List<Sh> removed, double t, bool outward, BuildState st)
    {
        Sh body;
        if (removed.Count == 0)
        {
            // No faces to open: a closed hollow part. The thick-solid builder
            // would return only the offset solid (the cavity), so offset the
            // whole body and take the material between the two surfaces.
            try
            {
                var offset = Occ.MakeOffsetShape(solid, outward ? t : -t);
                // The offset of a body with holes can come back as a closed shell.
                var shells = Occ.SubShapes(offset, TopoKind.solid).Count > 0 ? new List<Sh>() : Occ.SubShapes(offset, TopoKind.shell);
                if (shells.Count == 1) offset = Occ.SolidFromShell(shells[0]);
                body = outward ? Occ.Cut(offset, solid) : Occ.Cut(solid, offset);
            }
            catch (Exception)
            {
                throw ShellError(st, t, removed.Count);
            }
        }
        else
        {
            try
            {
                body = Occ.MakeThickSolid(solid, removed, outward ? t : -t);
            }
            catch (Exception)
            {
                throw ShellError(st, t, removed.Count);
            }
        }
        // A thickness too large for the part can come back as a degenerate or
        // unchanged solid instead of an error. An inward shell always removes
        // material (an outward one is only the new walls, so any size goes).
        var v0 = Occ.VolumeOf(solid);
        if (Degenerate(body, solid) || (!outward && v0 > 0 && Occ.VolumeOf(body) >= v0 * (1 - 1e-6))) throw ShellError(st, t, removed.Count);
        return body;
    }

    /// <summary>
    /// Why a shell failed. A wall as thick as a fillet's radius (or any round
    /// face's) collapses that face when it is offset, which OpenCascade cannot do.
    /// </summary>
    private FeatureError ShellError(BuildState st, double t, int opened)
    {
        var round = st.Faces.Any(f => (f.Desc.Type == "cylinder" || f.Desc.Type == "sphere") && f.Desc.R <= t * (1 + 1e-9));
        // Opening faces that leave walls with nothing between them (all four sides
        // of a box) fails at any thickness, where "a smaller thickness" misled.
        return new FeatureError(round
            ? "The shell could not be created. Make it thinner than the radius of the fillets and rounded faces."
            : opened > 1 ? "The shell could not be created. Try a smaller thickness, or remove fewer faces." : "The shell could not be created. Try a smaller thickness.");
    }

    private void ApplyHole(HoleFeature f, BuildState st)
    {
        var sketch = st.Sketches.TryGetValue(f.Sketch, out var s) ? s : null;
        var hasFr = st.Frames.TryGetValue(f.Sketch, out var frame);
        if (sketch is null || !hasFr) throw Missing(f.Sketch, "hole position sketch");
        var pts = Profiles.SketchPoints(sketch.Entities);
        if (pts.Count == 0) throw new FeatureError("Add sketch points to place holes");
        var r = Num(f, "diameter") / 2;
        if (r <= 0) throw new FeatureError("Diameter must be greater than zero");
        var depth = f.End == "throughAll" ? ThroughAllDepth(st, frame.O, Vec.Scale(frame.N, f.Flip ? 1 : -1)) : Num(f, "depth");
        if (depth <= 0) throw new FeatureError("Depth must be greater than zero");
        // Profile in (radius, depth) coordinates, revolved around the hole axis.
        var prof = new List<(double R, double D)>();
        // A counterbore or countersink as deep as the part leaves no hole below it
        // (a depth typed in the wrong unit): the part's far side along the hole.
        var far = st.Body != null ? ThroughAllDepth(st, frame.O, Vec.Scale(frame.N, f.Flip ? 1 : -1), false) : 0;
        void Through(double d, string what)
        {
            if (far > 0 && d >= far * (1 - 1e-9)) warning = $"The {what} goes through the part, so no hole of the hole diameter is left. Check its depth.";
        }
        if (f.Kind == "counterbore")
        {
            var cr = Num(f, "cbDiameter") / 2;
            var cd = Num(f, "cbDepth");
            if (cr <= r) throw new FeatureError("The counterbore diameter must be larger than the hole");
            if (cd <= 0) throw new FeatureError("Counterbore depth must be greater than zero");
            // A shallower hole would turn the profile back on itself and leave a
            // ring of material in the counterbore.
            if (f.End != "throughAll" && depth <= cd) throw new FeatureError("The hole depth must be greater than the counterbore depth");
            Through(cd, "counterbore");
            var d = Math.Max(depth, cd + 1e-3);
            prof.AddRange(new[] { (0.0, 0.0), (cr, 0.0), (cr, cd), (r, cd), (r, d), (0.0, d) });
        }
        else if (f.Kind == "countersink")
        {
            var sr = Num(f, "csDiameter") / 2;
            var half = Num(f, "csAngle") * Math.PI / 360;
            if (sr <= r) throw new FeatureError("The countersink diameter must be larger than the hole");
            if (half <= 0 || half >= Math.PI / 2) throw new FeatureError("The countersink angle must be between 0 and 180 degrees");
            var sd = (sr - r) / Math.Tan(half);
            // Like a counterbore: a blind hole ending inside its countersink was
            // silently made deeper than asked.
            if (f.End != "throughAll" && depth <= sd) throw new FeatureError("The hole depth must be greater than the countersink depth");
            Through(sd, "countersink");
            prof.AddRange(new[] { (0.0, 0.0), (sr, 0.0), (r, sd), (r, Math.Max(depth, sd + 1e-3)), (0.0, Math.Max(depth, sd + 1e-3)) });
        }
        else prof.AddRange(new[] { (0.0, 0.0), (r, 0.0), (r, depth), (0.0, depth) });
        // Small tip so the top face sits slightly above the surface for a clean cut.
        var dir = Vec.Scale(frame.N, f.Flip ? 1 : -1);
        var tools = new List<Sh>();
        var named = new List<NamedFace>();
        foreach (var p in pts)
        {
            var c = Vec.ToWorld(frame, new Vec2(p.X, p.Y));
            var xAxis = frame.X;
            Vec3 P3((double R, double D) q) => Vec.Add(Vec.Add(c, Vec.Scale(xAxis, q.R)), Vec.Scale(dir, q.D));
            var edges = new List<Sh>();
            for (var i = 0; i < prof.Count; i++) edges.Add(Occ.MakeLine(P3(prof[i]), P3(prof[(i + 1) % prof.Count])));
            var face = Occ.MakeFace(Occ.AssembleWire(edges));
            var tool = Occ.Revolution(face, c, dir, 360);
            tools.Add(tool);
            var pid = p.Id;
            named.AddRange(NameTool(f.Id, tool, (_d, k, _s) => $"{pid}:{k}"));
        }
        var allTools = tools.Count == 1 ? tools[0] : Occ.Compound(tools);
        ApplyTool(f.Id, st, allTools, named, true);
    }

    private List<Tool> SeedTools(string featId, List<string> seeds, BuildState st, string verb = "pattern")
    {
        if (seeds.Count == 0) throw new FeatureError($"Select features to {verb}");
        var output = new List<Tool>();
        foreach (var id in seeds)
        {
            if (st.Tools.TryGetValue(id, out var t))
            {
                if (t.Parts != null) output.AddRange(t.Parts);
                else output.Add(t);
                continue;
            }
            // Say why: the seed is gone, later in the tree, failed, or of a kind
            // that adds no tool body.
            if (!order.TryGetValue(id, out var o)) throw new FeatureError("A seed feature no longer exists");
            if (o.Index > (order.TryGetValue(featId, out var fo) ? fo.Index : int.MaxValue)) throw new FeatureError($"The seed feature {NameOf(id)} comes after this feature in the tree");
            if (SeedTypes.Contains(o.Type)) throw new FeatureError($"The seed feature {NameOf(id)} failed to build");
            throw new FeatureError($"{NameOf(id)} cannot be {verb}ed (only extrudes, revolves, holes, lofts, sweeps and patterns)");
        }
        return output;
    }

    /// <summary>Applies transformed copies of seed tools (in seed order).</summary>
    private void ApplyInstances(string featId, BuildState st, List<Tool> seeds, List<Func<Sh, Sh>> transforms)
    {
        if (transforms.Count == 0) throw new FeatureError("The pattern has no instances");
        var parts = new List<Tool>();
        var body = st.Body;
        foreach (var seed in seeds)
        {
            var inst = new List<Sh>();
            var named = new List<NamedFace>();
            for (var i = 0; i < transforms.Count; i++)
            {
                var s = transforms[i](seed.Shape);
                inst.Add(s);
                var faces = Occ.SubShapes(s, TopoKind.face);
                for (var k = 0; k < faces.Count; k++)
                {
                    var shape = faces[k];
                    var baseName = k < seed.Faces.Count ? seed.Faces[k].Name : $"{featId}:n{k}";
                    named.Add(new NamedFace { Shape = shape, Desc = Occ.DescribeFace(shape), Name = $"{baseName}@{featId}.{i + 1}", Feature = featId });
                }
            }
            var tool = inst.Count == 1 ? inst[0] : Occ.Compound(inst);
            if (seed.Cut)
            {
                if (body is null) throw new FeatureError("There is no material to cut");
                var v0 = VolumeOfBody(body);
                body = Occ.Cut(body, tool);
                if (v0 > 0 && !Occ.IsEmpty(body) && VolumeOfBody(body) >= v0 * (1 - 1e-9)) warning = "The copies of a cut do not remove any material. Check the direction and spacing.";
            }
            else if (body != null)
            {
                var v0 = VolumeOfBody(body);
                body = Occ.Fuse(body, tool);
                if (v0 > 0 && VolumeOfBody(body) <= v0 * (1 + 1e-9)) warning = "The copies add no material: they lie inside the part. Check the direction and spacing.";
            }
            else body = Occ.FuseAll(new List<Sh> { tool });
            parts.Add(new Tool { Shape = tool, Cut = seed.Cut, Faces = named });
        }
        if (body is null || Occ.IsEmpty(body)) throw new FeatureError("The pattern removed all material");
        var allNamed = parts.SelectMany(p => p.Faces).ToList();
        st.Faces = NameFaces(featId, body, st, allNamed, null, true);
        st.Body = body;
        st.Edges = null;
        var combined = parts.Count == 1 ? parts[0].Shape : Occ.Compound(parts.Select(p => p.Shape).ToList());
        var mixed = parts.Any(p => p.Cut) && parts.Any(p => !p.Cut);
        st.Tools[featId] = new Tool { Shape = combined, Cut = parts.All(p => p.Cut), Faces = allNamed, Parts = mixed ? parts : null };
    }

    private Vec3 DirVector(PatternDir d, BuildState st, string which)
    {
        // "Select a direction or axis" did not say which of the two directions lacks one.
        if (d.Ref is null) throw new FeatureError($"Select a direction for {which}");
        var ax = ResolveAxis(d.Ref, st);
        return Vec.Scale(ax.D, d.Flip ? -1 : 1);
    }

    private void ApplyLinearPattern(LinearPatternFeature f, BuildState st)
    {
        var seeds = SeedTools(f.Id, f.Seeds, st);
        var n1 = JsRound(Num(f, "dir1.count"));
        if (!(n1 >= 1 && n1 <= 1000)) throw new FeatureError("Instance count must be between 1 and 1000");
        var v1 = Vec.Scale(DirVector(f.Dir1, st, "Direction 1"), Num(f, "dir1.spacing"));
        // Zero spacing stacks every instance on the seed: nothing would change.
        if (n1 > 1 && Vec.Len(v1) < 1e-9) throw new FeatureError("Direction 1 spacing must not be zero");
        double n2 = 1;
        var v2 = new Vec3(0, 0, 0);
        if (f.Dir2 != null)
        {
            n2 = JsRound(Num(f, "dir2.count"));
            if (!(n2 >= 1 && n2 <= 1000)) throw new FeatureError("Instance count must be between 1 and 1000");
            v2 = Vec.Scale(DirVector(f.Dir2, st, "Direction 2"), Num(f, "dir2.spacing"));
            if (n2 > 1 && Vec.Len(v2) < 1e-9) throw new FeatureError("Direction 2 spacing must not be zero");
        }
        if (n1 * n2 > 2000) throw new FeatureError("Too many instances (maximum 2000)");
        // "Between 1 and 1000" allows 1 in one direction; the pattern needs a copy somewhere.
        if (n1 * n2 == 1) throw new FeatureError("The pattern has only the original. Set 2 or more instances.");
        var tfs = new List<Func<Sh, Sh>>();
        for (var i = 0; i < (int)n1; i++)
        {
            for (var j = 0; j < (int)n2; j++)
            {
                if (i == 0 && j == 0) continue;
                var v = Vec.Add(Vec.Scale(v1, i), Vec.Scale(v2, j));
                tfs.Add(s => Occ.Translated(s, v));
            }
        }
        ApplyInstances(f.Id, st, seeds, tfs);
    }

    private void ApplyCircularPattern(CircularPatternFeature f, BuildState st)
    {
        var seeds = SeedTools(f.Id, f.Seeds, st);
        var ax = ResolveAxis(f.Axis, st);
        var n = JsRound(Num(f, "count"));
        if (!(n >= 2 && n <= 1000)) throw new FeatureError("Instance count must be between 2 and 1000");
        var total = Num(f, "angle");
        // A full turn either way spaces the instances round the whole circle.
        var step = f.Equal ? (Math.Abs(Math.Abs(total) - 360) < 1e-9 ? total / n : total / (n - 1)) : total;
        var d = Vec.Scale(ax.D, f.Flip ? -1 : 1);
        var tfs = new List<Func<Sh, Sh>>();
        for (var i = 1; i < (int)n; i++)
        {
            // An instance a whole number of turns round lands on the seed (0° or 360° spacing).
            var turns = step * i / 360;
            if (Math.Abs(turns - JsRound(turns)) < 1e-9) throw new FeatureError("Pattern instances fall on top of each other. Check the angle.");
            var a = step * i * Math.PI / 180;
            var p = ax.P;
            var dd = d;
            tfs.Add(s => Occ.Rotated(s, p, dd, a));
        }
        ApplyInstances(f.Id, st, seeds, tfs);
    }

    private void ApplyMirror(MirrorFeature f, BuildState st)
    {
        var fr = ResolvePlane(f.Plane, st);
        if (f.Seeds.Count == 0)
        {
            if (st.Body is null) throw new FeatureError("There is no body to mirror");
            var m = Occ.Mirrored(st.Body, fr.O, fr.N);
            var tf = NameTool(f.Id, m, (_d, k, _s) => $"m{k}");
            // Name mirrored faces after their originals.
            var orig = st.Faces;
            for (var k = 0; k < tf.Count; k++) if (k < orig.Count) tf[k].Name = $"{orig[k].Name}@{f.Id}";
            ApplyTool(f.Id, st, m, tf, false, "The mirror adds no material: the part is already symmetric about the mirror plane.", true);
            return;
        }
        ApplyInstances(f.Id, st, SeedTools(f.Id, f.Seeds, st, "mirror"), new List<Func<Sh, Sh>> { s => Occ.Mirrored(s, fr.O, fr.N) });
    }

    /// <summary>The first closed region of a profile sketch, as an outer wire and hole wires.</summary>
    private (List<Seg2> Outer, List<List<Seg2>> Holes, Frame Frame, bool Extra) ProfileLoops(string sketchId, BuildState st)
    {
        var (regions, frame, _) = SketchRegions(sketchId, st);
        var r = regions[0];
        return (r.Outer.Segs, r.Holes.Select(h => h.Segs).ToList(), frame, regions.Count > 1);
    }

    private void ApplyLoft(LoftFeature f, BuildState st)
    {
        if (f.Profiles.Count < 2) throw new FeatureError("Select at least two profiles");
        var profs = f.Profiles.Select(id => ProfileLoops(id, st)).ToList();
        // Profiles drawn in one plane make no solid; "could not be created" did not say why.
        for (var i = 1; i < profs.Count; i++)
        {
            var a = profs[i - 1].Frame;
            var b = profs[i].Frame;
            var size = Math.Max(1, Math.Max(Vec.Len(a.O), Vec.Len(b.O)));
            if (Math.Abs(Vec.Dot(a.N, b.N)) > 1 - 1e-9 && Math.Abs(Vec.Dot(Vec.Sub(b.O, a.O), a.N)) < 1e-9 * size)
                throw new FeatureError($"The profiles {NameOf(f.Profiles[i - 1])} and {NameOf(f.Profiles[i])} lie in the same plane. Sketch each profile on its own plane.");
        }
        // Inner loops make a hollow loft when every profile has exactly one
        // (more than one cannot be matched between profiles reliably).
        var hollow = profs.All(p => p.Holes.Count == 1);
        if (profs.Any(p => p.Extra) || (!hollow && profs.Any(p => p.Holes.Count > 0))) warning = ExtraContours;
        const string failed = "The loft could not be created from these profiles";
        Sh tool;
        try
        {
            tool = Occ.Loft(profs.Select(p => LoopWire(p.Outer, p.Frame)).ToList(), f.Ruled);
        }
        catch (Exception)
        {
            throw new FeatureError(failed);
        }
        if (Flat(tool)) throw new FeatureError(failed);
        if (hollow)
        {
            Sh core;
            try
            {
                core = Occ.Loft(profs.Select(p => LoopWire(p.Holes[0], p.Frame)).ToList(), f.Ruled);
            }
            catch (Exception)
            {
                throw new FeatureError(failed);
            }
            tool = Occ.Cut(tool, core);
            if (Occ.IsEmpty(tool) || Flat(tool)) throw new FeatureError(failed);
        }
        ApplyTool(f.Id, st, tool, NameTool(f.Id, tool, (_d, k, _s) => $"l{k}"), f.Cut);
    }

    private void ApplySweep(SweepFeature f, BuildState st)
    {
        if (string.IsNullOrEmpty(f.Profile) || string.IsNullOrEmpty(f.Path)) throw new FeatureError("Select a profile and a path");
        if (f.Profile == f.Path) throw new FeatureError("The profile and the path are the same sketch. Draw the path in a sketch of its own.");
        var prof = ProfileLoops(f.Profile!, st);
        if (prof.Extra) warning = ExtraContours;
        var pathSk = st.Sketches.TryGetValue(f.Path!, out var ps) ? ps : null;
        var hasFr = st.Frames.TryGetValue(f.Path!, out var pathFr);
        if (pathSk is null || !hasFr) throw Missing(f.Path, "path sketch");
        var ix = new SketchIndex(pathSk.Entities);
        // Path pieces with their sketch end points (none for closed curves).
        var pieces = new List<PathPiece>();
        foreach (var e in pathSk.Entities)
        {
            if (e.Construction == true) continue;
            var w = (string id) => Vec.ToWorld(pathFr, ix.Pt(id));
            if (e is SkLine line) pieces.Add(new PathPiece { Edges = { Occ.MakeLine(w(line.A), w(line.B)) }, A = ix.Pt(line.A), B = ix.Pt(line.B) });
            else if (e is SkArc arc)
            {
                var c = ix.Pt(arc.C);
                var a = ix.Pt(arc.A);
                var b = ix.Pt(arc.B);
                var r = Math.Sqrt((a.X - c.X) * (a.X - c.X) + (a.Y - c.Y) * (a.Y - c.Y));
                var a0 = Math.Atan2(a.Y - c.Y, a.X - c.X);
                var a1 = Math.Atan2(b.Y - c.Y, b.X - c.X);
                if (a1 <= a0) a1 += 2 * Math.PI;
                var am = (a0 + a1) / 2;
                pieces.Add(new PathPiece
                {
                    Edges = { Occ.MakeThreePointArc(w(arc.A), Vec.ToWorld(pathFr, new Vec2(c.X + r * Math.Cos(am), c.Y + r * Math.Sin(am))), w(arc.B)) },
                    A = a,
                    B = b,
                });
            }
            else if (e is SkSpline spline)
            {
                var pts = spline.Pts.Select(p => ix.Pt(p)).ToList();
                pieces.Add(new PathPiece
                {
                    Edges = SketchGeom.SplineBeziers(pts).Select(bz => Occ.MakeBezierCurve(bz.Select(p => Vec.ToWorld(pathFr, p)).ToList())).ToList(),
                    A = pts[0],
                    B = pts[^1],
                });
            }
            else if (e is SkCircle circle) pieces.Add(new PathPiece { Edges = { Occ.MakeCircle(circle.R, Vec.ToWorld(pathFr, ix.Pt(circle.C)), pathFr.N) } });
        }
        var edges = ChainPieces(pieces).SelectMany(p => p.Edges).ToList();
        if (edges.Count == 0) throw new FeatureError("The path sketch is empty");
        Sh tool;
        try
        {
            var spine = Occ.AssembleWire(edges);
            tool = Occ.GenericSweep(LoopWire(prof.Outer, prof.Frame), spine, true);
            // Inner loops of the profile are swept too and removed (a tube profile makes a pipe).
            foreach (var h in prof.Holes) tool = Occ.Cut(tool, Occ.GenericSweep(LoopWire(h, prof.Frame), Occ.AssembleWire(edges), true));
        }
        catch (Exception)
        {
            throw new FeatureError(SweepFailed);
        }
        // A path in the profile's plane sweeps a solid without volume.
        if (Occ.IsEmpty(tool) || Flat(tool)) throw new FeatureError(SweepFailed);
        ApplyTool(f.Id, st, tool, NameTool(f.Id, tool, (_d, k, _s) => $"s{k}"), f.Cut);
    }

    private void ApplyDraft(DraftFeature f, BuildState st)
    {
        if (st.Body is null) throw new FeatureError("There is no body to draft");
        if (f.Faces.Count == 0) throw new FeatureError("Select faces to draft");
        var fr = ResolvePlane(f.Neutral, st);
        var angle = Num(f, "angle");
        if (!(Math.Abs(angle) < 90)) throw new FeatureError("The draft angle must be between -90 and 90 degrees");
        var dir = Vec.Scale(fr.N, f.Flip ? -1 : 1);
        var selected = f.Faces.Select(r => st.Faces[ResolveFace(r, st)]).ToList();
        // It built without a word, like other features that change nothing used to.
        if (Math.Abs(angle) < 1e-9)
        {
            warning = "A draft angle of 0 degrees changes nothing. Enter an angle.";
            return;
        }
        var builder = new BRepOffsetAPI_DraftAngle(st.Body);
        var pln = Occ.Plane(fr.O, dir);
        var gd = Occ.Gdir(dir);
        Sh body;
        try
        {
            foreach (var sel in selected)
            {
                builder.Add(TopoDS.Face(sel.Shape), gd, angle * Math.PI / 180, pln, true);
                if (!builder.AddDone()) throw new FeatureError("Draft cannot be applied to one of the faces");
            }
            builder.Build();
            body = builder.Shape();
        }
        catch (FeatureError)
        {
            throw;
        }
        catch (Exception)
        {
            throw new FeatureError("The draft could not be created");
        }
        if (Degenerate(body, st.Body)) throw new FeatureError("The draft could not be created");
        // A drafted face is named after the face it was made from, not by its
        // place in the body: drafting one more face must not rename the others
        // (which would move a later fillet on one of their edges to another edge).
        var mids = selected.Select(s => (M: s.Desc.Center, Name: s.Name)).ToList();
        st.Faces = NameFaces(f.Id, body, st, new List<NamedFace>(), (d, _) => $"{f.Id}:d:{NearestName(mids, d.Center)}");
        st.Body = body;
        st.Edges = null;
    }

    private void ApplyImport(ImportFeature f, BuildState st, BuildRequest req)
    {
        // Preview imports do not pass through the main step-cache key.
        ImportVersion(f.Blob, req.Blobs.TryGetValue(f.Blob, out var blobText) ? blobText : null);
        if (!importCache.TryGetValue(f.Blob, out var shape))
        {
            if (!req.Blobs.TryGetValue(f.Blob, out var text) || string.IsNullOrEmpty(text)) throw new FeatureError("The imported file data is missing");
            shape = f.Format == "brep" ? Occ.ReadBrep(text) : ReadStepCached(text);
            importCache[f.Blob] = shape;
        }
        var named = NameTool(f.Id, shape, (_d, k, _s) => $"i{k}");
        ApplyTool(f.Id, st, shape, named, false, "The imported body adds no material: it lies inside the part.");
    }
}
