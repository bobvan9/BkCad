// Ported from reference/everything/src/parametric/src/kernel/weldments.ts (AGPL-3.0-only).
// Weldment features: structural members swept along sketch segments, with
// corner treatments, trimming and extending, end caps and gussets.
//
// Each member is built as a solid of its own (so members can be trimmed
// against each other and measured), then fused into the part's single body
// like any boss. What the cut list needs (profile, length, end angles,
// volume) is kept per member in the build state, so it does not need
// separate bodies.
//
// A member runs along a line or arc of a sketch. Its frame at a point of the
// path: D along the path, V the sketch plane normal, U = V x D. The placed
// profile (pierce point at the origin) is drawn in (U, V). Each end of a
// member is cut by one or more planes whose normals point out of the member.

using System.Globalization;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

public sealed class WeldPlane
{
    public Vec3 P;
    /// <summary>Points out of the member.</summary>
    public Vec3 N;
}

public sealed class MemberEnd
{
    public List<WeldPlane> Planes { get; set; } = new();
    /// <summary>Solids cut from the end (a coped end follows the member it meets).</summary>
    public List<Sh> Copes { get; set; } = new();
}

public sealed class MemberPath
{
    public string Kind { get; set; } = "line"; // "line" | "arc"
    // line
    public Vec3 A;
    public Vec3 D;
    public double Len;
    /// <summary>Arc from A, turning about Axis (through C) by Sweep radians.</summary>
    public Vec3 C;
    public Vec3 Axis;
    public double R;
    public double Sweep;
    public Vec3 V;

    public MemberPath Clone() => (MemberPath)MemberwiseClone();
}

public sealed class WeldPlacement
{
    public string Pierce { get; set; } = "centroid";
    public double Rotation;
    public bool Mirror;
}

public sealed class WeldMember
{
    public string Feature { get; set; } = "";
    public string Key { get; set; } = "";
    public int Group;
    public string Standard { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Size { get; set; } = "";
    public string Desc { get; set; } = "";
    public ProfileDims Dims { get; set; } = new();
    public WeldPlacement Placement { get; set; } = new();
    /// <summary>The profile as placed on the path (pierce point at the origin).</summary>
    public ProfileShape Shape { get; set; } = new();
    public double Area;
    public MemberPath Path { get; set; } = new();
    public MemberEnd[] Ends { get; set; } = { new(), new() };
    public Sh Solid { get; set; } = null!;
    public WeldMemberInfo Info { get; set; } = new();
}

public sealed class WeldState
{
    public List<WeldMember> Members { get; set; } = new();
    /// <summary>End caps and gussets: kept so a trim can put back what it took from them.</summary>
    public List<Sh> Extras { get; set; } = new();
}

/// <summary>What the weldment features use of the model builder.</summary>
internal sealed class WeldHost
{
    public required Func<string, Exception> Fail { get; init; }
    public required Action<string> Warn { get; init; }
    public required Func<string, string> Name { get; init; }
    public required Func<string, BuildState, (List<SkEntity> Entities, Frame Frame)> Sketch { get; init; }
    public required Func<FaceRef, BuildState, (string Name, SurfDesc Desc)> Face { get; init; }
    public required Func<EdgeRef, BuildState, (EdgeDesc Desc, List<(SurfDesc Desc, Sh Shape)> Faces)> Edge { get; init; }
    public required Func<string, Sh, Func<int, string>, List<NamedFace>> NameTool { get; init; }
    public required Action<string, BuildState, Sh, List<NamedFace>, bool, string?> ApplyTool { get; init; }
    public required Action<string, BuildState, Sh, List<NamedFace>> SetBody { get; init; }
    public required Func<BuildState, string, Sh?> BodyBefore { get; init; }
    public required Func<BuildState, string, (List<Sh> Adds, List<Sh> Cuts)> ToolsAfter { get; init; }
}

internal sealed class WeldCtx
{
    public required WeldHost H { get; init; }
    public required BuildState St { get; init; }
    public required string FeatureId { get; init; }

    public Exception Err(string m) => H.Fail(m);
    public void Warn(string m) => H.Warn(m);
    public string Name(string id) => H.Name(id);
    public (List<SkEntity> Entities, Frame Frame) Sketch(string id) => H.Sketch(id, St);
    public (string Name, SurfDesc Desc) Face(FaceRef r) => H.Face(r, St);
    public (EdgeDesc Desc, List<(SurfDesc Desc, Sh Shape)> Faces) Edge(EdgeRef r) => H.Edge(r, St);
    public List<NamedFace> NameTool(string prefix, Sh shape, Func<int, string> classify) => H.NameTool(prefix, shape, classify);
    public void ApplyTool(Sh tool, List<NamedFace> faces, string? noGain = null) => H.ApplyTool(FeatureId, St, tool, faces, false, noGain);
    public void SetBody(Sh body, List<NamedFace> faces) => H.SetBody(FeatureId, St, body, faces);
    public Sh? BodyBefore(string id) => H.BodyBefore(St, id);
    public (List<Sh> Adds, List<Sh> Cuts) ToolsAfter(string id) => H.ToolsAfter(St, id);
}

internal sealed class WeldKit
{
    private readonly WeldHost h;

    public WeldKit(WeldHost host) { h = host; }

    public void Apply(Feature f, BuildState st)
    {
        var ctx = new WeldCtx { H = h, St = st, FeatureId = f.Id };
        switch (f)
        {
            case StructuralMemberFeature sm: ApplyStructuralMember(ctx, sm); break;
            case TrimExtendFeature te: ApplyTrimExtend(ctx, te); break;
            case EndCapFeature ec: ApplyEndCap(ctx, ec); break;
            case GussetFeature gf: ApplyGusset(ctx, gf); break;
            case WeldBeadFeature wb: ApplyWeldBead(ctx, wb); break;
        }
    }

    /// <summary>Says so when the feature left the body an invalid solid (later features, export and mass properties would go wrong on it), instead of reporting OK.</summary>
    private static void CheckValid(WeldCtx ctx, string message)
    {
        var b = ctx.St.Body;
        if (b != null && !Occ.IsValid(b)) ctx.Warn(message);
    }

    // ---------- small vector helpers ----------

    private static Vec3 RotateAbout(Vec3 v, Vec3 axis, double ang)
    {
        var c = Math.Cos(ang);
        var s = Math.Sin(ang);
        return Vec.Add(Vec.Add(Vec.Scale(v, c), Vec.Scale(Vec.Cross(axis, v), s)), Vec.Scale(axis, Vec.Dot(axis, v) * (1 - c)));
    }

    /// <summary>A finite number from a resolved parameter (a damaged file may hold text).</summary>
    private static double Value(WeldCtx ctx, Param v, string label)
    {
        double x;
        if (v.IsNumber) x = v.Number;
        else
        {
            var t = v.Text.Trim();
            if (t.Length == 0) x = 0;
            else if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) x = double.NaN;
        }
        if (!double.IsFinite(x)) throw ctx.Err($"{label} has an invalid value");
        return x;
    }

    // ---------- paths ----------

    private readonly record struct PathFrame(Vec3 O, Vec3 D, Vec3 U, Vec3 V);
    private readonly record struct EndF(Vec3 P, Vec3 A, Vec3 U, Vec3 V);
    private readonly record struct PathPoint(double T, double D, Vec3 Q);
    private readonly record struct Lin(double K, double G0, double G1);

    private static Vec3 PathEnd(MemberPath p, int e)
    {
        if (p.Kind == "line") return e == 1 ? Vec.Add(p.A, Vec.Scale(p.D, p.Len)) : p.A;
        return e == 1 ? Vec.Add(p.C, RotateAbout(Vec.Sub(p.A, p.C), p.Axis, p.Sweep)) : p.A;
    }

    /// <summary>Frame of the path at a parameter (length along a line, angle along an arc).</summary>
    private static PathFrame FrameAt(MemberPath p, double t)
    {
        if (p.Kind == "line")
        {
            var u = Vec.Cross(p.V, p.D);
            return new PathFrame(Vec.Add(p.A, Vec.Scale(p.D, t)), p.D, u, p.V);
        }
        var o = Vec.Add(p.C, RotateAbout(Vec.Sub(p.A, p.C), p.Axis, t));
        var d = Vec.Normalize(Vec.Cross(p.Axis, Vec.Sub(o, p.C)));
        return new PathFrame(o, d, Vec.Cross(p.V, d), p.V);
    }

    private static double PathLength(MemberPath p) => p.Kind == "line" ? p.Len : p.Sweep;

    /// <summary>End point, outward direction and cross-section axes at an end.</summary>
    private static EndF EndFrame(MemberPath p, int e)
    {
        var f = FrameAt(p, e == 1 ? PathLength(p) : 0);
        return new EndF(f.O, e == 1 ? f.D : Vec.Scale(f.D, -1), f.U, f.V);
    }

    private static MemberPath ReversePath(MemberPath p)
    {
        var r = p.Clone();
        r.A = PathEnd(p, 1);
        if (p.Kind == "line") r.D = Vec.Scale(p.D, -1);
        else r.Axis = Vec.Scale(p.Axis, -1);
        return r;
    }

    /// <summary>Closest point of the path to x: its parameter and distance.</summary>
    private static PathPoint ClosestOnPath(MemberPath p, Vec3 x)
    {
        if (p.Kind == "line")
        {
            var t = Math.Max(0, Math.Min(p.Len, Vec.Dot(Vec.Sub(x, p.A), p.D)));
            var qa = Vec.Add(p.A, Vec.Scale(p.D, t));
            return new PathPoint(t, Vec.Dist(qa, x), qa);
        }
        var rel = Vec.Sub(x, p.C);
        var inPlane = Vec.Sub(rel, Vec.Scale(p.Axis, Vec.Dot(rel, p.Axis)));
        var r0 = Vec.Sub(p.A, p.C);
        var ang = Math.Atan2(Vec.Dot(Vec.Cross(r0, inPlane), p.Axis), Vec.Dot(r0, inPlane));
        if (ang < 0) ang += 2 * Math.PI;
        // Past the end: the nearer end.
        if (ang > p.Sweep) ang = ang - p.Sweep < 2 * Math.PI - ang ? p.Sweep : 0;
        var q = Vec.Add(p.C, RotateAbout(r0, p.Axis, ang));
        return new PathPoint(ang, Vec.Dist(q, x), q);
    }

    /// <summary>Linear function of profile coordinates: k + g.(x, y).</summary>
    private static double LinMax(List<PSeg> outer, Lin f) => f.K + WeldmentProfiles.OutlineMax(outer, f.G0, f.G1);

    private static double LinMin(List<PSeg> outer, Lin f) => f.K - WeldmentProfiles.OutlineMax(outer, -f.G0, -f.G1);

    /// <summary>Where profile point (x, y) of an end's cross-section meets a plane, as a distance along the outward direction from the end point.</summary>
    private static Lin Reach(EndF fr, WeldPlane pl)
    {
        var an = Vec.Dot(fr.A, pl.N);
        return new Lin(Vec.Dot(Vec.Sub(pl.P, fr.P), pl.N) / an, -Vec.Dot(fr.U, pl.N) / an, -Vec.Dot(fr.V, pl.N) / an);
    }

    /// <summary>How far past an end point the member reaches (max over its outline; several planes cut in turn).</summary>
    private static double EndReach(ProfileShape shape, MemberPath path, int e, List<WeldPlane> planes)
    {
        var fr = EndFrame(path, e);
        var lins = planes.Select(pl => Reach(fr, pl)).ToList();
        if (lins.Count == 0) return double.PositiveInfinity;
        if (lins.Count == 1) return LinMax(shape.Outer, lins[0]);
        var best = double.NegativeInfinity;
        foreach (var q in WeldmentProfiles.OutlinePoints(shape.Outer, 2))
            best = Math.Max(best, lins.Min(l => l.K + l.G0 * q.X + l.G1 * q.Y));
        return best;
    }

    /// <summary>Degrees between an end's direction and its first cutting plane's normal (0: square).</summary>
    private static double EndAngle(MemberPath path, int e, MemberEnd end)
    {
        if (end.Planes.Count == 0) return 0;
        var pl = end.Planes[0];
        var c = Math.Min(1, Math.Abs(Vec.Dot(EndFrame(path, e).A, pl.N)));
        var deg = Math.Acos(c) * 180 / Math.PI;
        return deg < 1e-7 ? 0 : deg;
    }

    // ---------- solids ----------

    private static Vec3 P3(Vec3 o, Vec3 u, Vec3 v, Vec2 q) => Vec.Add(o, Vec.Add(Vec.Scale(u, q.X), Vec.Scale(v, q.Y)));

    private static Sh SegEdge(PSeg s, Vec3 o, Vec3 u, Vec3 v, Vec3 d)
    {
        if (s is PLineSeg l) return Occ.MakeLine(P3(o, u, v, l.A), P3(o, u, v, l.B));
        var a = (PArcSeg)s;
        Vec2 At(double t) => new(a.C.X + a.R * Math.Cos(t), a.C.Y + a.R * Math.Sin(t));
        if (Math.Abs(a.A1 - a.A0) >= 2 * Math.PI - 1e-9) return Occ.MakeCircle(a.R, P3(o, u, v, a.C), a.A1 > a.A0 ? d : Vec.Scale(d, -1));
        return Occ.MakeThreePointArc(P3(o, u, v, At(a.A0)), P3(o, u, v, At((a.A0 + a.A1) / 2)), P3(o, u, v, At(a.A1)));
    }

    /// <summary>The profile as a face in a cross-section plane (its outline only grown by grow, for a cope with a gap).</summary>
    private static Sh ProfileFace(ProfileShape shape, Vec3 o, Vec3 u, Vec3 v, Vec3 d, bool outerOnly = false, double grow = 0)
    {
        Sh Wire(List<PSeg> loop) => Occ.AssembleWire(loop.Select(s => SegEdge(s, o, u, v, d)).ToList());
        var face = Occ.MakeFace(outerOnly && grow > 0 ? Occ.OffsetWire2D(Wire(shape.Outer), grow) : Wire(shape.Outer));
        if (!outerOnly && shape.Holes.Count > 0) face = Occ.AddHolesInFace(face, shape.Holes.Select(Wire).ToList());
        return face;
    }

    /// <summary>A large box on the outer side of a plane, around a point of it.</summary>
    private static Sh HalfSpaceBox(WeldPlane pl, Vec3 near, double size)
    {
        var c = Vec.Sub(near, Vec.Scale(pl.N, Vec.Dot(Vec.Sub(near, pl.P), pl.N)));
        var e1 = Vec.Perpendicular(pl.N);
        var e2 = Vec.Cross(pl.N, e1);
        Vec3 Corner(double i, double j) => Vec.Add(c, Vec.Add(Vec.Scale(e1, i * size), Vec.Scale(e2, j * size)));
        var pts = new[] { Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1) };
        var lines = new List<Sh>();
        for (var i = 0; i < 4; i++) lines.Add(Occ.MakeLine(pts[i], pts[(i + 1) % 4]));
        var face = Occ.MakeFace(Occ.AssembleWire(lines));
        return Occ.BasicFaceExtrusion(face, Vec.Scale(pl.N, size * 2));
    }

    /// <summary>Largest distance of the profile from its pierce point.</summary>
    private static double ProfileRadius(ProfileShape shape)
    {
        var r = 0.0;
        foreach (var q in WeldmentProfiles.OutlinePoints(shape.Outer, 10)) r = Math.Max(r, Math.Sqrt(q.X * q.X + q.Y * q.Y));
        return r;
    }

    /// <summary>
    /// An end cut square by one plane: a straight member is swept exactly to it.
    /// An arc member's sweep ends on a plane through its end point only (past the
    /// end, a sweep's end face turns about the arc's axis).
    /// </summary>
    private static bool IsSquare(EndF fr, MemberEnd end, double tol, bool line) =>
        end.Planes.Count == 1 && end.Copes.Count == 0 && Vec.Dot(fr.A, end.Planes[0].N) > 1 - 1e-12
        && (line || Math.Abs(Vec.Dot(Vec.Sub(end.Planes[0].P, fr.P), end.Planes[0].N)) < tol);

    /// <summary>The member's solid: the profile swept along its path past both ends, cut by its end planes.</summary>
    private static Sh MemberSolid(WeldCtx ctx, ProfileShape shape, MemberPath path, MemberEnd[] ends, bool outerOnly = false, double grow = 0)
    {
        var size = ProfileRadius(shape);
        var margin = 1 + size * 0.05;
        var cuts = new List<WeldPlane>();
        Sh solid;
        // Distance each end reaches past its end point; square ends are swept exactly.
        var ext = new double[2];
        for (var e = 0; e < 2; e++)
        {
            var fr = EndFrame(path, e);
            var end = ends[e];
            foreach (var pl in end.Planes)
                if (Vec.Dot(fr.A, pl.N) < 1e-6) throw ctx.Err("An end of a member is cut along its length. Check the trim faces and corner treatment.");
            if (IsSquare(fr, end, 1e-9 * (1 + Vec.Len(fr.P)), path.Kind == "line"))
            {
                ext[e] = Vec.Dot(Vec.Sub(end.Planes[0].P, fr.P), fr.A);
                continue;
            }
            cuts.AddRange(end.Planes);
            var far = double.NegativeInfinity;
            foreach (var pl in end.Planes) far = Math.Max(far, LinMax(shape.Outer, Reach(fr, pl)));
            if (end.Copes.Count > 0) far = Math.Max(far, size * 2);
            ext[e] = far + margin;
        }
        if (path.Kind == "line")
        {
            var t0 = -ext[0];
            var t1 = path.Len + ext[1];
            if (t1 - t0 < 1e-6) throw ctx.Err("A member has no length left after trimming");
            var f = FrameAt(path, t0);
            var face = ProfileFace(shape, f.O, f.U, f.V, f.D, outerOnly, grow);
            solid = Occ.BasicFaceExtrusion(face, Vec.Scale(path.D, t1 - t0));
        }
        else
        {
            // Radii of the profile about the arc's axis: it must stay clear of the axis.
            var f0 = FrameAt(path, 0);
            var radial = Vec.Normalize(Vec.Sub(f0.O, path.C));
            var s = Vec.Dot(f0.U, radial);
            var inner = path.R - WeldmentProfiles.OutlineMax(shape.Outer, -s, 0);
            if (inner <= 1e-6 * path.R) throw ctx.Err("The profile does not fit inside the arc: make the arc radius larger than the profile");
            var room = 2 * Math.PI - path.Sweep;
            var d0 = Math.Max(0, ext[0]) / inner;
            var d1 = Math.Max(0, ext[1]) / inner;
            if (ext[0] < 0) d0 = ext[0] / path.R;
            if (ext[1] < 0) d1 = ext[1] / path.R;
            if (d0 + d1 > room - 1e-3)
            {
                var k = Math.Max(0, room - 1e-3) / (d0 + d1);
                if (d0 > 0) d0 *= k;
                if (d1 > 0) d1 *= k;
            }
            var total = path.Sweep + d0 + d1;
            if (total <= 1e-6) throw ctx.Err("A member has no length left after trimming");
            var f = FrameAt(path, -d0);
            var face = ProfileFace(shape, f.O, f.U, f.V, f.D, outerOnly, grow);
            solid = Occ.Revolution(face, path.C, path.Axis, total * 180 / Math.PI);
        }
        var mid = FrameAt(path, PathLength(path) / 2).O;
        var big = (size + Math.Max(Math.Abs(ext[0]), Math.Abs(ext[1])) + (path.Kind == "line" ? path.Len : path.R * 2)) * 2 + 10;
        foreach (var pl in cuts) solid = Occ.Cut(solid, HalfSpaceBox(pl, mid, big));
        for (var e = 0; e < 2; e++) foreach (var c in ends[e].Copes) solid = Occ.Cut(solid, c);
        if (Occ.IsEmpty(solid)) throw ctx.Err("A member has no length left after trimming");
        if (ends[0].Copes.Count > 0 || ends[1].Copes.Count > 0)
        {
            // A cope to an open section (a beam, channel or angle) leaves the piece
            // that ran on past the flange, between the flanges: only the member's
            // own piece is kept, the one at its other end (or nearest its middle
            // when both ends are coped).
            var parts = Occ.SubShapes(solid, TopoKind.solid);
            if (parts.Count > 1)
            {
                var at = ends[0].Copes.Count == 0 ? PathEnd(path, 0) : ends[1].Copes.Count == 0 ? PathEnd(path, 1) : mid;
                var best = parts[0];
                var bd = double.PositiveInfinity;
                foreach (var p in parts) { var d = PointDistance(p, at); if (d < bd) { bd = d; best = p; } }
                solid = best;
            }
        }
        return solid;
    }

    /// <summary>Overall length of a member along its axis (long point to long point).</summary>
    private static double MemberLength(ProfileShape shape, MemberPath path, MemberEnd[] ends, Sh solid)
    {
        var coped = ends[0].Copes.Count > 0 || ends[1].Copes.Count > 0;
        if (path.Kind == "line")
        {
            if (coped)
            {
                // The cope's surface decides: measure the solid along the member.
                var z = new Vec3(0, 0, 1);
                var d = path.D;
                var ax = Vec.Cross(d, z);
                var s = Vec.Len(ax);
                var turned = s < 1e-12
                    ? (Vec.Dot(d, z) > 0 ? solid : Occ.Rotated(solid, new Vec3(0, 0, 0), new Vec3(1, 0, 0), Math.PI))
                    : Occ.Rotated(solid, new Vec3(0, 0, 0), Vec.Scale(ax, 1 / s), Math.Atan2(s, Vec.Dot(d, z)));
                var b = Occ.Bbox(turned);
                return b is { } bb ? bb.Max.Z - bb.Min.Z : 0;
            }
            return path.Len + EndReach(shape, path, 0, ends[0].Planes) + EndReach(shape, path, 1, ends[1].Planes);
        }
        // An arc member: along the path of its centroid.
        var c = WeldmentProfiles.SectionProps(shape).Centroid;
        var f0 = FrameAt(path, 0);
        var radial = Vec.Normalize(Vec.Sub(f0.O, path.C));
        var rc = Math.Abs(path.R + c.X * Vec.Dot(f0.U, radial));
        var len = rc * path.Sweep;
        for (var e = 0; e < 2; e++)
        {
            var fr = EndFrame(path, e);
            var pl = ends[e].Planes;
            if (pl.Count > 0)
                len += pl.Min(p => { var l = Reach(fr, p); return l.K + l.G0 * c.X + l.G1 * c.Y; }) * (rc / path.R);
        }
        return len;
    }

    private static WeldMemberInfo MemberInfo(WeldMember m)
    {
        var info = new WeldMemberInfo
        {
            Feature = m.Feature, Member = m.Key, Group = m.Group, Standard = m.Standard, Profile = m.Profile, Size = m.Size, Desc = m.Desc,
            Length = MemberLength(m.Shape, m.Path, m.Ends, m.Solid),
            Angle1 = EndAngle(m.Path, 0, m.Ends[0]),
            Angle2 = EndAngle(m.Path, 1, m.Ends[1]),
            Volume = Occ.VolumeOf(m.Solid),
            Area = m.Area,
        };
        if (m.Path.Kind == "arc") { info.Curved = true; info.Radius = m.Path.R; }
        return info;
    }

    private static WeldMember FinishMember(WeldCtx ctx, WeldMember m)
    {
        m.Solid = MemberSolid(ctx, m.Shape, m.Path, m.Ends);
        m.Info = MemberInfo(m);
        return m;
    }

    // ---------- joints ----------

    private sealed class Shaped
    {
        public required ProfileShape Shape;
        public required MemberPath Path;
    }

    private sealed class Section
    {
        public Vec3 O, D, U, V, P;
        public double Dist, T;
    }

    /// <summary>Cross-section frame of a member at the point of its path nearest x.</summary>
    private static Section SectionAt(MemberPath path, Vec3 x)
    {
        var c = ClosestOnPath(path, x);
        var f = FrameAt(path, c.T);
        return new Section { O = f.O, D = f.D, U = f.U, V = f.V, P = c.Q, Dist = c.D, T = c.T };
    }

    /// <summary>
    /// Members turning less than this (degrees) at a corner, or from a member of
    /// an earlier group, run in line: butted, the trimmed member would be cut along its length to the
    /// other's side face, and the one running through would reach far past the
    /// corner (a 40 mm tube turning 0.1 degrees reached 23 m).
    /// </summary>
    private static readonly double InLineCos = Math.Cos(5 * Math.PI / 180);

    /// <summary>The plane a member ending at P (outward direction a) is trimmed to where it meets member S: the face of S toward it, set back by the gap. Null when the two run in line.</summary>
    private static WeldPlane? TrimPlane(Shaped s0, Vec3 P, Vec3 a, double gap)
    {
        var s = SectionAt(s0.Path, P);
        var perp = Vec.Sub(a, Vec.Scale(s.D, Vec.Dot(a, s.D)));
        if (Vec.Len(perp) < 1e-6) return null;
        var w = Vec.Normalize(perp);
        var near = LinMin(s0.Shape.Outer, new Lin(0, Vec.Dot(s.U, w), Vec.Dot(s.V, w)));
        return new WeldPlane { P = Vec.Add(s.P, Vec.Scale(w, near - gap)), N = w };
    }

    /// <summary>How far a member running through a joint must reach past P to cover the end of the member trimmed to it.</summary>
    private static double ThroughReach(Shaped t0, int te, WeldPlane tPlane, Vec3 P, Vec3 b)
    {
        var fr = EndFrame(t0.Path, te);
        var a = fr.A;
        var w = tPlane.N;
        var aw = Vec.Dot(a, w);
        if (Math.Abs(aw) < 1e-9) return 0;
        var k = Vec.Dot(a, b) / aw;
        var b0 = Vec.Dot(Vec.Sub(fr.P, P), b) + Vec.Dot(Vec.Sub(tPlane.P, fr.P), w) * k;
        var g0 = Vec.Dot(fr.U, b) - Vec.Dot(fr.U, w) * k;
        var g1 = Vec.Dot(fr.V, b) - Vec.Dot(fr.V, w) * k;
        return b0 + WeldmentProfiles.OutlineMax(t0.Shape.Outer, g0, g1);
    }

    // ---------- structural member ----------

    private sealed class Draft
    {
        public string Key = "";
        public int Group;
        public MemberPath Path = new();
        public MemberEnd[] Ends = { new(), new() };
        /// <summary>Ends joined to another member (they are not cut square).</summary>
        public bool[] Joined = new bool[2];
        /// <summary>Free ends reaching past their end point to cover a member trimmed to them.</summary>
        public double[] Extend = new double[2];
    }

    /// <summary>The angle (radians) within which the kernel merges faces as one (its simplify tolerance).</summary>
    private const double NearlyStraight = 1e-3;

    /// <summary>Moves an end of a line member's path to q.</summary>
    private static void MoveLineEnd(Draft d, int e, Vec3 q)
    {
        if (d.Path.Kind != "line") return;
        var other = PathEnd(d.Path, e == 1 ? 0 : 1);
        var a = e == 1 ? other : q;
        var b = e == 1 ? q : other;
        var l = Vec.Dist(a, b);
        d.Path = new MemberPath { Kind = "line", A = a, D = Vec.Scale(Vec.Sub(b, a), 1 / l), Len = l, V = d.Path.V };
    }

    private static readonly Dictionary<string, string> SegmentKinds = new() { ["circle"] = "circles", ["spline"] = "splines", ["point"] = "points" };

    private static Shaped ShapedOf(Draft d, ProfileShape shape) => new() { Shape = shape, Path = d.Path };

    private static WeldMember CloneMember(WeldMember m) => new()
    {
        Feature = m.Feature, Key = m.Key, Group = m.Group, Standard = m.Standard, Profile = m.Profile, Size = m.Size, Desc = m.Desc,
        Dims = m.Dims, Placement = m.Placement, Shape = m.Shape, Area = m.Area,
        Path = m.Path.Clone(), Ends = new[] { m.Ends[0], m.Ends[1] }, Solid = m.Solid, Info = m.Info,
    };

    private void ApplyStructuralMember(WeldCtx ctx, StructuralMemberFeature f)
    {
        var prof = WeldmentProfiles.FindProfile(f.Standard, f.Profile, f.Size);
        if (prof is null) throw ctx.Err("Select a profile standard, type and size from the library");
        var pierce = WeldmentProfiles.PIERCE_POINTS.Any(p => p.Value == f.Pierce) ? f.Pierce : "centroid";
        var placement = new WeldPlacement { Pierce = pierce, Rotation = Value(ctx, f.Rotation, "Rotation angle"), Mirror = f.Mirror };
        var raw = WeldmentProfiles.ProfileShapeOf(f.Profile, prof.Dims);
        var shape = WeldmentProfiles.PlaceProfile(raw, placement.Pierce, placement.Rotation, placement.Mirror);
        var area = WeldmentProfiles.SectionProps(raw).Area;
        var gap = Value(ctx, f.Gap, "Gap");
        var gap2 = f.TrimGroups ? Value(ctx, f.Gap2, "Gap between groups") : 0;
        if (gap < 0 || gap2 < 0) throw ctx.Err("The gap cannot be negative");
        var segs = new List<(SegmentRef S, int Gi)>();
        for (var gi = 0; gi < f.Groups.Count; gi++)
            foreach (var sg in f.Groups[gi].Segments) segs.Add((sg, gi));
        if (segs.Count == 0) throw ctx.Err("Select sketch lines or arcs for the members");

        // Paths of the segments, in world coordinates.
        var drafts = new List<Draft>();
        var seen = new HashSet<string>();
        var ixs = new Dictionary<string, (SketchIndex Ix, Frame Frame, List<SkEntity> Entities)>();
        // "Line 3 of Sketch1", numbered as the panel lists them, for a message about one member.
        var labels = new Dictionary<string, string>();
        var size = 1.0;
        foreach (var (s, gi) in segs)
        {
            var key = Weldments.MemberKey(s);
            if (seen.Contains(key)) throw ctx.Err("A sketch segment is selected twice. Each segment makes one member.");
            seen.Add(key);
            if (!ixs.TryGetValue(s.Sketch, out var sk))
            {
                var got = ctx.Sketch(s.Sketch);
                sk = (new SketchIndex(got.Entities), got.Frame, got.Entities);
                ixs[s.Sketch] = sk;
            }
            var ent = sk.Ix.Get(s.Entity);
            if (ent is null) throw ctx.Err($"A selected segment is no longer in {ctx.Name(s.Sketch)}. Edit the feature and select the segments again.");
            if (ent.T != "line" && ent.T != "arc")
                throw ctx.Err($"Members run along lines and arcs; {(SegmentKinds.TryGetValue(ent.T, out var kindName) ? kindName : "these curves")} cannot be member paths");
            labels[key] = $"{(ent.T == "arc" ? "Arc" : "Line")} {sk.Entities.Where(x => x.T == ent.T).ToList().IndexOf(ent) + 1} of {ctx.Name(s.Sketch)}";
            var fr = sk.Frame;
            Vec3 W(string id) => Vec.ToWorld(fr, sk.Ix.Pt(id));
            MemberPath path;
            if (ent.T == "line")
            {
                var ln = (SkLine)ent;
                var a = W(ln.A);
                var b = W(ln.B);
                var l = Vec.Dist(a, b);
                if (l < 1e-9) throw ctx.Err($"A selected line in {ctx.Name(s.Sketch)} has no length");
                path = new MemberPath { Kind = "line", A = a, D = Vec.Scale(Vec.Sub(b, a), 1 / l), Len = l, V = fr.N };
            }
            else
            {
                var ar = (SkArc)ent;
                var c2 = sk.Ix.Pt(ar.C);
                var a2 = sk.Ix.Pt(ar.A);
                var b2 = sk.Ix.Pt(ar.B);
                var r = Math.Sqrt((a2.X - c2.X) * (a2.X - c2.X) + (a2.Y - c2.Y) * (a2.Y - c2.Y));
                var sweep = Math.Atan2(b2.Y - c2.Y, b2.X - c2.X) - Math.Atan2(a2.Y - c2.Y, a2.X - c2.X);
                while (sweep <= 1e-12) sweep += 2 * Math.PI;
                if (r < 1e-9) throw ctx.Err($"A selected arc in {ctx.Name(s.Sketch)} has no radius");
                path = new MemberPath { Kind = "arc", C = W(ar.C), Axis = fr.N, R = r, A = W(ar.A), Sweep = sweep, V = fr.N };
            }
            foreach (var q in new[] { PathEnd(path, 0), PathEnd(path, 1) })
                size = Math.Max(size, Math.Max(Math.Abs(q.X), Math.Max(Math.Abs(q.Y), Math.Abs(q.Z))));
            drafts.Add(new Draft { Key = key, Group = gi, Path = path });
        }
        var tol = 1e-6 * size * 10;
        bool Same(Vec3 p, Vec3 q) => Vec.Dist(p, q) < tol;

        // Two lines meeting at a point less than NEARLY_STRAIGHT radians off
        // straight have side faces the kernel takes for one plane (it merges faces
        // that close), which left an invalid body: their meeting point is moved
        // onto the line between their far ends, so they run exactly in line.
        foreach (var A in drafts)
        {
            for (var ea = 0; ea < 2; ea++)
            {
                if (A.Path.Kind != "line") continue;
                var P = PathEnd(A.Path, ea);
                var at = new List<(Draft D, int E)>();
                foreach (var d in drafts)
                {
                    if (d == A) continue;
                    for (var e2 = 0; e2 < 2; e2++) if (Same(PathEnd(d.Path, e2), P)) at.Add((d, e2));
                }
                if (at.Count != 1 || at[0].D.Path.Kind != "line") continue;
                var B = at[0].D;
                var eb = at[0].E;
                var FA = PathEnd(A.Path, ea == 1 ? 0 : 1);
                var FB = PathEnd(B.Path, eb == 1 ? 0 : 1);
                var c = Vec.Dot(Vec.Normalize(Vec.Sub(P, FA)), Vec.Normalize(Vec.Sub(FB, P)));
                if (c >= 1 - 1e-15 || c < Math.Cos(NearlyStraight)) continue;
                var ab = Vec.Sub(FB, FA);
                var q = Vec.Add(FA, Vec.Scale(ab, Vec.Dot(Vec.Sub(P, FA), ab) / Vec.Dot(ab, ab)));
                MoveLineEnd(A, ea, q);
                MoveLineEnd(B, eb, q);
            }
        }

        // Orient each group's chains so members follow each other.
        var groups = new List<List<Draft>>();
        for (var gi = 0; gi < f.Groups.Count; gi++) groups.Add(drafts.Where(d => d.Group == gi).ToList());
        foreach (var g in groups)
        {
            var done = new HashSet<Draft>();
            foreach (var first in g)
            {
                if (done.Contains(first)) continue;
                done.Add(first);
                var queue = new Queue<Draft>();
                queue.Enqueue(first);
                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    var a = PathEnd(cur.Path, 0);
                    var b = PathEnd(cur.Path, 1);
                    foreach (var o in g)
                    {
                        if (done.Contains(o)) continue;
                        var oa = PathEnd(o.Path, 0);
                        var ob = PathEnd(o.Path, 1);
                        bool? rev = null;
                        if (Same(oa, b) || Same(ob, a)) rev = false;
                        else if (Same(ob, b) || Same(oa, a)) rev = true;
                        if (rev is null) continue;
                        if (rev == true) o.Path = ReversePath(o.Path);
                        done.Add(o);
                        queue.Enqueue(o);
                    }
                }
            }
        }

        // Corners within groups.
        foreach (var g in groups)
        {
            var ends = new List<(Draft D, int E, Vec3 P)>();
            foreach (var d in g) for (var e = 0; e < 2; e++) ends.Add((d, e, PathEnd(d.Path, e)));
            var used = new HashSet<int>();
            for (var i = 0; i < ends.Count; i++)
            {
                if (used.Contains(i)) continue;
                var at = new List<int>();
                for (var j = 0; j < ends.Count; j++)
                    if (j != i && !used.Contains(j) && ends[j].D != ends[i].D && Same(ends[j].P, ends[i].P)) at.Add(j);
                if (at.Count == 0) continue;
                if (at.Count > 1) throw ctx.Err("Three or more members of a group meet at one point. Put the extra members in another group.");
                used.Add(i);
                used.Add(at[0]);
                var A = ends[i];
                var B = ends[at[0]];
                // A arrives at the corner (its end), B leaves it (its start).
                if (A.E == 0 && B.E == 1) (A, B) = (B, A);
                var fa = EndFrame(A.D.Path, A.E);
                var fb = EndFrame(B.D.Path, B.E);
                var P = fa.P;
                A.D.Joined[A.E] = true;
                B.D.Joined[B.E] = true;
                if (f.Corner == "miter")
                {
                    var mv = Vec.Sub(fa.A, fb.A);
                    if (Vec.Len(mv) < 1e-9) throw ctx.Err("Two members of a group fold back on each other at a corner");
                    var m = Vec.Normalize(mv);
                    A.D.Ends[A.E].Planes.Add(new WeldPlane { P = Vec.Sub(P, Vec.Scale(m, gap / 2)), N = m });
                    B.D.Ends[B.E].Planes.Add(new WeldPlane { P = Vec.Add(P, Vec.Scale(m, gap / 2)), N = Vec.Scale(m, -1) });
                    continue;
                }
                // End butt 1: the arriving member runs through and the next one is trimmed to it; butt 2 the other way.
                Draft S; int se; Draft T; int te;
                if (f.Corner == "butt1") { S = A.D; se = A.E; T = B.D; te = B.E; }
                else { S = B.D; se = B.E; T = A.D; te = A.E; }
                var fs = EndFrame(S.Path, se);
                var ft = EndFrame(T.Path, te);
                // The two ends point (nearly) opposite ways where the members run on in line.
                var tp = Vec.Dot(fa.A, fb.A) < -InLineCos ? null : TrimPlane(ShapedOf(S, shape), P, ft.A, gap);
                if (tp is null)
                {
                    // Members (nearly) in line: they meet on the plane halfway between them (square when exactly in line).
                    var m = Vec.Normalize(Vec.Sub(fa.A, fb.A));
                    A.D.Ends[A.E].Planes.Add(new WeldPlane { P = Vec.Sub(P, Vec.Scale(m, gap / 2)), N = m });
                    B.D.Ends[B.E].Planes.Add(new WeldPlane { P = Vec.Add(P, Vec.Scale(m, gap / 2)), N = Vec.Scale(m, -1) });
                    continue;
                }
                T.Ends[te].Planes.Add(tp);
                var ext = ThroughReach(ShapedOf(T, shape), te, tp, P, fs.A);
                S.Ends[se].Planes.Add(new WeldPlane { P = Vec.Add(P, Vec.Scale(fs.A, ext)), N = fs.A });
            }
        }

        // Members of later groups trimmed or extended to members of earlier groups.
        if (f.TrimGroups)
        {
            for (var gi = 1; gi < groups.Count; gi++)
            {
                foreach (var T in groups[gi])
                {
                    for (var te = 0; te < 2; te++)
                    {
                        if (T.Joined[te]) continue;
                        var ft = EndFrame(T.Path, te);
                        foreach (var S in groups.Take(gi).SelectMany(x => x))
                        {
                            var s = ClosestOnPath(S.Path, ft.P);
                            if (s.D > tol) continue;
                            // Running on (nearly) in line from a free end of S: they meet on the plane halfway between them.
                            var se = -1;
                            for (var e2 = 0; e2 < 2; e2++)
                                if (!S.Joined[e2] && Same(PathEnd(S.Path, e2), ft.P) && Vec.Dot(EndFrame(S.Path, e2).A, ft.A) < -InLineCos) { se = e2; break; }
                            if (se >= 0)
                            {
                                var m = Vec.Normalize(Vec.Sub(ft.A, EndFrame(S.Path, se).A));
                                T.Ends[te].Planes.Add(new WeldPlane { P = Vec.Sub(ft.P, Vec.Scale(m, gap2 / 2)), N = m });
                                S.Ends[se].Planes.Add(new WeldPlane { P = Vec.Add(ft.P, Vec.Scale(m, gap2 / 2)), N = Vec.Scale(m, -1) });
                                S.Joined[se] = true;
                                continue;
                            }
                            var tp = TrimPlane(ShapedOf(S, shape), ft.P, ft.A, gap2);
                            if (tp is null) continue;
                            T.Ends[te].Planes.Add(tp);
                            // A free end of S at the joint reaches out to cover T.
                            for (var se2 = 0; se2 < 2; se2++)
                            {
                                if (S.Joined[se2] || !Same(PathEnd(S.Path, se2), ft.P)) continue;
                                var fs = EndFrame(S.Path, se2);
                                S.Extend[se2] = Math.Max(S.Extend[se2], ThroughReach(ShapedOf(T, shape), te, tp, fs.P, fs.A));
                            }
                        }
                        if (T.Ends[te].Planes.Count > 0) T.Joined[te] = true;
                    }
                }
            }
        }

        // Free ends are cut square at their end points.
        foreach (var d in drafts)
        {
            for (var e = 0; e < 2; e++)
            {
                if (d.Ends[e].Planes.Count > 0) continue;
                var fr = EndFrame(d.Path, e);
                d.Ends[e].Planes.Add(new WeldPlane { P = Vec.Add(fr.P, Vec.Scale(fr.A, d.Extend[e])), N = fr.A });
            }
        }

        var members = new List<WeldMember>();
        foreach (var d in drafts)
        {
            try
            {
                var m = new WeldMember
                {
                    Feature = f.Id, Key = d.Key, Group = d.Group, Standard = f.Standard, Profile = f.Profile, Size = f.Size, Desc = prof.Desc,
                    Dims = prof.Dims, Placement = placement, Shape = shape, Area = area, Path = d.Path, Ends = d.Ends,
                };
                members.Add(FinishMember(ctx, m));
            }
            catch (FeatureError e)
            {
                // Which of many members it is.
                if (labels.TryGetValue(d.Key, out var label)) throw ctx.Err($"{label}: {e.Message}");
                throw;
            }
        }
        var named = members.SelectMany(m => ctx.NameTool(f.Id, m.Solid, k => $"{m.Key}:{k}")).ToList();
        var tool = members.Count == 1 ? members[0].Solid : Occ.FuseAll(members.Select(m => m.Solid).ToList());
        ctx.ApplyTool(tool, named, "The members add no material: they lie inside the part.");
        CheckValid(ctx, "The result is not a valid solid where the members meet. Try another corner treatment or a small gap.");
        var prev = ctx.St.Weld;
        ctx.St.Weld = new WeldState
        {
            Members = (prev?.Members ?? new List<WeldMember>()).Concat(members).ToList(),
            Extras = prev?.Extras ?? new List<Sh>(),
        };
    }

    // ---------- trim / extend ----------

    private WeldMember FindMember(WeldCtx ctx, MemberRef r, string what)
    {
        var m = ctx.St.Weld?.Members.FirstOrDefault(x => Weldments.SameMember(new MemberRef { Feature = x.Feature, Member = x.Key }, r));
        if (m is null) throw ctx.Err($"A {what} no longer exists. Edit the feature and select it again.");
        return m;
    }

    /// <summary>
    /// Puts a changed member into the body: what the old one alone added is
    /// removed, and what the new one reaches past the old one is fused. Features
    /// built since the member keep their effect: a boss there keeps its material,
    /// and a hole cut through the member stays open.
    /// </summary>
    private Sh ReplaceMember(WeldCtx ctx, WeldMember old, WeldMember next, List<Sh> others)
    {
        var body = ctx.St.Body;
        if (body is null) throw ctx.Err("There is no body");
        var since = ctx.ToolsAfter(old.Feature);
        // The part of the old member the new one leaves out, less what other features own there.
        var removed = Occ.Cut(old.Solid, next.Solid);
        if (!Occ.IsEmpty(removed))
        {
            var keep = new List<Sh>();
            var before = ctx.BodyBefore(old.Feature);
            if (before != null && !Occ.IsEmpty(before)) keep.Add(before);
            foreach (var o in others) if (o != null && !Occ.IsEmpty(o)) keep.Add(o);
            foreach (var a in since.Adds) if (!Occ.IsEmpty(a)) keep.Add(a);
            if (keep.Count > 0) removed = Occ.Cut(removed, keep.Count == 1 ? keep[0] : Occ.Compound(keep));
            if (!Occ.IsEmpty(removed) && Occ.VolumeOf(removed) > 1e-9) body = Occ.Cut(body, removed);
        }
        var added = Occ.Cut(next.Solid, old.Solid);
        if (!Occ.IsEmpty(added) && since.Cuts.Count > 0)
            added = Occ.Cut(added, since.Cuts.Count == 1 ? since.Cuts[0] : Occ.Compound(since.Cuts));
        return Occ.IsEmpty(added) || Occ.VolumeOf(added) <= 1e-9 ? body : Occ.Fuse(body, added);
    }

    private void ApplyTrimExtend(WeldCtx ctx, TrimExtendFeature f)
    {
        if (ctx.St.Weld is null || ctx.St.Weld.Members.Count == 0) throw ctx.Err("There are no structural members to trim. Add a Structural Member first.");
        if (f.Members.Count == 0) throw ctx.Err("Select the members to trim or extend");
        var targets = f.Members.Select(r => FindMember(ctx, r, "member to trim")).ToList();
        var gap = Value(ctx, f.Gap, "Gap");
        if (gap < 0) throw ctx.Err("The gap cannot be negative");
        var planes = new List<WeldPlane>();
        var bounds = new List<WeldMember>();
        if (f.Boundary == "faces")
        {
            if (f.Faces.Count == 0) throw ctx.Err("Select the faces to trim to");
            foreach (var r in f.Faces)
            {
                var fc = ctx.Face(r);
                if (fc.Desc.Type != "plane") throw ctx.Err("Members can be trimmed to planar faces only");
                planes.Add(new WeldPlane { P = fc.Desc.P, N = fc.Desc.D });
            }
        }
        else
        {
            if (f.BoundaryMembers.Count == 0) throw ctx.Err("Select the members to trim to");
            foreach (var r in f.BoundaryMembers) bounds.Add(FindMember(ctx, r, "boundary member"));
        }
        var weld = ctx.St.Weld;
        var faces = new List<NamedFace>();
        var shortCount = 0;
        foreach (var target in targets)
        {
            var m = weld.Members.First(x => x.Feature == target.Feature && x.Key == target.Key);
            if (bounds.Contains(m) || bounds.Any(b => b.Feature == m.Feature && b.Key == m.Key)) throw ctx.Err("A member cannot be trimmed to itself");
            // The end nearer the boundary is the one trimmed.
            var dists = new double[2];
            for (var e2 = 0; e2 < 2; e2++)
            {
                var P = PathEnd(m.Path, e2);
                var ds = planes.Select(pl => Math.Abs(Vec.Dot(Vec.Sub(P, pl.P), pl.N)))
                    .Concat(bounds.Select(b => ClosestOnPath(b.Path, P).D)).ToList();
                dists[e2] = ds.Min();
            }
            var e = dists[1] < dists[0] ? 1 : 0;
            var fr = EndFrame(m.Path, e);
            var mid = FrameAt(m.Path, PathLength(m.Path) / 2).O;
            var end = new MemberEnd();
            if (planes.Count > 0)
            {
                // The nearest face's plane, facing away from the member.
                var best = planes[0];
                var bd = double.PositiveInfinity;
                foreach (var pl in planes) { var d = Math.Abs(Vec.Dot(Vec.Sub(fr.P, pl.P), pl.N)); if (d < bd) { bd = d; best = pl; } }
                var n = Vec.Dot(Vec.Sub(mid, best.P), best.N) > 0 ? Vec.Scale(best.N, -1) : best.N;
                if (Math.Abs(Vec.Dot(fr.A, n)) < 1e-3) throw ctx.Err("A member runs along the face it is trimmed to");
                end.Planes.Add(new WeldPlane { P = Vec.Sub(best.P, Vec.Scale(n, gap)), N = n });
            }
            else
            {
                var best = bounds[0];
                var bd = double.PositiveInfinity;
                foreach (var b in bounds) { var d = ClosestOnPath(b.Path, fr.P).D; if (d < bd) { bd = d; best = b; } }
                var tp = TrimPlane(new Shaped { Shape = best.Shape, Path = best.Path }, fr.P, fr.A, gap);
                if (tp is null) throw ctx.Err("A member runs along the member it is trimmed to");
                if (f.Coped)
                {
                    // To the boundary's axis, then the boundary's outline (grown by the gap) is cut away.
                    var s = SectionAt(best.Path, fr.P);
                    end.Planes.Add(new WeldPlane { P = Vec.Sub(s.P, Vec.Scale(tp.N, gap)), N = tp.N });
                    var env = MemberSolid(ctx, best.Shape, best.Path, best.Ends, outerOnly: true, grow: gap);
                    end.Copes.Add(env);
                }
                else end.Planes.Add(tp);
            }
            // Whether the new end lies past the old one (an extension), measured on the path.
            double Axis(WeldPlane pl) => Vec.Dot(Vec.Sub(pl.P, fr.P), pl.N) / Vec.Dot(fr.A, pl.N);
            var was = m.Ends[e].Planes.Min(Axis);
            var now = end.Planes.Min(Axis);
            if (now > was + 1e-6 * (1 + Vec.Len(fr.P)) && !f.AllowExtension) { shortCount++; continue; }
            var next = CloneMember(m);
            next.Ends = e == 1 ? new[] { m.Ends[0], end } : new[] { end, m.Ends[1] };
            next = FinishMember(ctx, next);
            var others = weld.Members.Where(x => x != m).Select(x => x.Solid).Concat(weld.Extras).ToList();
            ctx.St.Body = ReplaceMember(ctx, m, next, others);
            faces.AddRange(ctx.NameTool(m.Feature, next.Solid, k => $"{m.Key}:{k}"));
            weld = new WeldState { Members = weld.Members.Select(x => x == m ? next : x).ToList(), Extras = weld.Extras };
        }
        if (shortCount > 0)
            ctx.Warn(shortCount == 1 ? "A member does not reach the boundary. Turn on Allow extension to extend it." : $"{shortCount} members do not reach the boundary. Turn on Allow extension to extend them.");
        ctx.SetBody(ctx.St.Body!, faces);
        // A flat end trimmed to a round member touches it along a line only.
        static bool Round(WeldMember b) => b.Path.Kind == "arc" || b.Profile == "pipe" || b.Profile == "roundBar";
        CheckValid(ctx, bounds.Count > 0 && !f.Coped && bounds.Any(Round)
            ? "The result is not a valid solid: the trimmed end touches the boundary member along a line. Turn on Coped cut."
            : "The result is not a valid solid where the trimmed members meet the boundary. Try Coped cut or a small gap.");
        ctx.St.Weld = weld;
    }

    // ---------- end cap ----------

    /// <summary>The member an end face belongs to and which end it is.</summary>
    private (WeldMember M, int E) MemberEndOfFace(WeldCtx ctx, FaceRef rf)
    {
        var fc = ctx.Face(rf);
        var id = Weldments.MemberOfFace(fc.Name);
        var m = id is null ? null : ctx.St.Weld?.Members.FirstOrDefault(x => x.Feature == id.Feature && x.Key == id.Member);
        if (m is null || fc.Desc.Type != "plane") throw ctx.Err("Select the flat end face of a structural member");
        var ds = new double[2];
        for (var e = 0; e < 2; e++)
        {
            var fr = EndFrame(m.Path, e);
            ds[e] = Math.Abs(Math.Abs(Vec.Dot(fc.Desc.D, fr.A)) - 1) < 1e-6
                ? Math.Abs(Vec.Dot(Vec.Sub(fc.Desc.Center, fr.P), fr.A)) + Vec.Dist(fc.Desc.Center, fr.P) * 1e-3
                : double.PositiveInfinity;
        }
        if (!double.IsFinite(Math.Min(ds[0], ds[1]))) throw ctx.Err("End caps go on square-cut member ends. Select an end face square to the member.");
        return (m, ds[1] < ds[0] ? 1 : 0);
    }

    private void ApplyEndCap(WeldCtx ctx, EndCapFeature f)
    {
        if (f.Faces.Count == 0) throw ctx.Err("Select the end faces of tube or pipe members");
        var t = Value(ctx, f.Thickness, "Thickness");
        var off = Value(ctx, f.Offset, "Offset");
        if (!(t > 0)) throw ctx.Err("Thickness must be greater than zero");
        if (off < 0) throw ctx.Err("The offset cannot be negative");
        var solids = new List<Sh>();
        var named = new List<NamedFace>();
        for (var i = 0; i < f.Faces.Count; i++)
        {
            var (m, e) = MemberEndOfFace(ctx, f.Faces[i]);
            if (!WeldmentProfiles.IsHollow(m.Profile)) throw ctx.Err("End caps go on tube and pipe members");
            var fr = EndFrame(m.Path, e);
            if (m.Ends[e].Planes.Count != 1 || m.Ends[e].Copes.Count > 0 || Vec.Dot(fr.A, m.Ends[e].Planes[0].N) < 1 - 1e-9)
                throw ctx.Err("End caps go on square-cut member ends. Select an end face square to the member.");
            var d = m.Dims;
            var wall = d.T ?? 0;
            var inset = off + (f.Inward ? wall : 0);
            ProfileShape cap;
            if (m.Profile == "pipe")
            {
                var r = (d.D ?? 0) / 2 - inset;
                if (r <= 1e-6) throw ctx.Err("The offset is too large for this profile");
                cap = new ProfileShape { Outer = new List<PSeg> { new PArcSeg { C = new Vec2(0, 0), R = r, A0 = 0, A1 = 2 * Math.PI } }, Holes = new() };
            }
            else
            {
                var B = (d.B ?? 0) - 2 * inset;
                var H = (d.H ?? 0) - 2 * inset;
                if (B <= 1e-6 || H <= 1e-6) throw ctx.Err("The offset is too large for this profile");
                var rr = Math.Max(0, (f.Inward ? d.ri ?? 0 : d.ro ?? 0) - off);
                var sq = WeldmentProfiles.ProfileShapeOf("squareTube", new ProfileDims { B = B, H = H, T = Math.Min(B, H) / 4, ro = rr, ri = 0 });
                cap = new ProfileShape { Outer = sq.Outer, Holes = new() };
            }
            // Placed on the member like its profile (the same pierce point, turn and mirror).
            var full = WeldmentProfiles.ProfileShapeOf(m.Profile, m.Dims);
            var placed = WeldmentProfiles.PlaceWith(cap, WeldmentProfiles.PiercePointOf(full, m.Placement.Pierce), m.Placement.Rotation, m.Placement.Mirror);
            // The end face lies where the end plane crosses the path.
            var pl = m.Ends[e].Planes[0];
            var o = Vec.Add(fr.P, Vec.Scale(fr.A, Vec.Dot(Vec.Sub(pl.P, fr.P), pl.N)));
            var start = f.Inward ? Vec.Sub(o, Vec.Scale(fr.A, t)) : o;
            var face = ProfileFace(placed, start, fr.U, fr.V, fr.A);
            var solid = Occ.BasicFaceExtrusion(face, Vec.Scale(fr.A, t));
            if (f.Inward && MemberLength(m.Shape, m.Path, m.Ends, m.Solid) <= t) throw ctx.Err("The member is shorter than the cap is thick");
            solids.Add(solid);
            named.AddRange(ctx.NameTool(f.Id, solid, k => $"cap{i}:{k}"));
        }
        var tool = solids.Count == 1 ? solids[0] : Occ.FuseAll(solids);
        ctx.ApplyTool(tool, named, f.Inward ? "The end caps add no material: the tube is already closed there." : null);
        CheckValid(ctx, "The result is not a valid solid where the end caps meet the part. Try another offset or thickness.");
        var prev = ctx.St.Weld;
        ctx.St.Weld = new WeldState
        {
            Members = prev?.Members ?? new List<WeldMember>(),
            Extras = (prev?.Extras ?? new List<Sh>()).Concat(solids).ToList(),
        };
    }

    // ---------- gusset ----------

    private void ApplyGusset(WeldCtx ctx, GussetFeature f)
    {
        if (f.Faces.Count != 2) throw ctx.Err("Select two planar faces that meet at a corner");
        var f1 = ctx.Face(f.Faces[0]);
        var f2 = ctx.Face(f.Faces[1]);
        if (f1.Desc.Type != "plane" || f2.Desc.Type != "plane") throw ctx.Err("Select two planar faces that meet at a corner");
        var n1 = f1.Desc.D;
        var n2 = f2.Desc.D;
        var l0 = Vec.Cross(n1, n2);
        if (Vec.Len(l0) < 0.02) throw ctx.Err("The faces are parallel. Select two faces that meet at a corner.");
        var l = Vec.Normalize(l0);
        var d1 = Value(ctx, f.D1, "Distance 1");
        var d2 = Value(ctx, f.D2, "Distance 2");
        var t = Value(ctx, f.Thickness, "Thickness");
        var ch = Value(ctx, f.Chamfer, "Chamfer distance");
        var d3 = f.Shape == "polygonal" ? Value(ctx, f.D3, "Distance 3") : 0;
        if (!(d1 > 0) || !(d2 > 0)) throw ctx.Err("The gusset distances must be greater than zero");
        if (!(t > 0)) throw ctx.Err("Thickness must be greater than zero");
        if (ch < 0 || ch >= Math.Min(d1, d2)) throw ctx.Err("The chamfer must be shorter than the gusset sides");
        if (f.Shape == "polygonal" && (!(d3 > 0) || d3 >= d1 || d3 >= d2)) throw ctx.Err("Distance 3 must be greater than zero and shorter than distances 1 and 2");
        // The corner: where the two face planes meet, midway between the faces along that line.
        var k1 = Vec.Dot(n1, f1.Desc.P);
        var k2 = Vec.Dot(n2, f2.Desc.P);
        var k3 = Vec.Dot(l, Vec.Scale(Vec.Add(f1.Desc.Center, f2.Desc.Center), 0.5));
        var det = Vec.Dot(n1, Vec.Cross(n2, l));
        var c = Vec.Scale(Vec.Add(Vec.Add(Vec.Scale(Vec.Cross(n2, l), k1), Vec.Scale(Vec.Cross(l, n1), k2)), Vec.Scale(Vec.Cross(n1, n2), k3)), 1 / det);
        // Legs along each face, toward the other face's side.
        var e1 = Vec.Normalize(Vec.Sub(n2, Vec.Scale(n1, Vec.Dot(n1, n2))));
        var e2 = Vec.Normalize(Vec.Sub(n1, Vec.Scale(n2, Vec.Dot(n1, n2))));
        Vec3 At(double s1, double s2) => Vec.Add(c, Vec.Add(Vec.Scale(e1, s1), Vec.Scale(e2, s2)));
        var pts = new List<Vec3>();
        if (ch > 0) pts.Add(At(ch, 0));
        else pts.Add(At(0, 0));
        pts.Add(At(d1, 0));
        if (f.Shape == "polygonal") { pts.Add(At(d1, d3)); pts.Add(At(d3, d2)); }
        pts.Add(At(0, d2));
        if (ch > 0) pts.Add(At(0, ch));
        var off = f.Location == "center" ? -t / 2 : f.Location == "side1" ? 0 : -t;
        var moved = pts.Select(p => Vec.Add(p, Vec.Scale(l, off))).ToList();
        var lines = new List<Sh>();
        for (var i = 0; i < moved.Count; i++) lines.Add(Occ.MakeLine(moved[i], moved[(i + 1) % moved.Count]));
        var face = Occ.MakeFace(Occ.AssembleWire(lines));
        var solid = Occ.BasicFaceExtrusion(face, Vec.Scale(l, t));
        ctx.ApplyTool(solid, ctx.NameTool(f.Id, solid, k => $"g{k}"), "The gusset adds no material: it lies inside the part.");
        CheckValid(ctx, "The result is not a valid solid where the gusset meets the part. Try other distances, a chamfer or another location.");
        var prev = ctx.St.Weld;
        ctx.St.Weld = new WeldState
        {
            Members = prev?.Members ?? new List<WeldMember>(),
            Extras = (prev?.Extras ?? new List<Sh>()).Concat(new[] { solid }).ToList(),
        };
    }

    // ---------- fillet weld bead ----------

    /// <summary>Distance from a point to a shape.</summary>
    private static double PointDistance(Sh shape, Vec3 p)
    {
        try { return Occ.DistShapeShape(Occ.MakeVertex(p), shape).Distance; }
        catch { return double.PositiveInfinity; }
    }

    private void ApplyWeldBead(WeldCtx ctx, WeldBeadFeature f)
    {
        if (f.Edges.Count == 0) throw ctx.Err("Select the inside corner edges to weld");
        var s = Value(ctx, f.Size, "Bead size");
        if (!(s > 0)) throw ctx.Err("The bead size must be greater than zero");
        var solids = new List<Sh>();
        foreach (var rf in f.Edges)
        {
            var e = ctx.Edge(rf);
            if (e.Desc.Type != "line") throw ctx.Err("Fillet beads follow straight edges");
            if (e.Faces.Count != 2 || e.Faces.Any(x => x.Desc.Type != "plane")) throw ctx.Err("Fillet beads go along edges between two flat faces");
            var n1 = e.Faces[0].Desc.D;
            var n2 = e.Faces[1].Desc.D;
            var c = Vec.Dot(n1, n2);
            if (Math.Abs(c) > 0.999) throw ctx.Err("The faces at the edge are in line: there is no corner to weld");
            // The legs run along each face, away from the edge.
            var e1 = Vec.Normalize(Vec.Sub(n2, Vec.Scale(n1, c)));
            var e2 = Vec.Normalize(Vec.Sub(n1, Vec.Scale(n2, c)));
            var E = e.Desc.A;
            // At an inside corner each face goes on along its leg from the edge.
            var eps = Math.Min(s, e.Desc.Length) * 0.02;
            bool On(int k, Vec3 dir) => PointDistance(e.Faces[k].Shape, Vec.Add(e.Desc.Mid, Vec.Scale(dir, eps))) < eps * 1e-3;
            if (!On(0, e1) || !On(1, e2)) throw ctx.Err("Fillet beads go along inside corners, where two faces meet at less than 180 degrees");
            var pts = new[] { E, Vec.Add(E, Vec.Scale(e1, s)), Vec.Add(E, Vec.Scale(e2, s)) };
            var lines = new List<Sh>();
            for (var i = 0; i < 3; i++) lines.Add(Occ.MakeLine(pts[i], pts[(i + 1) % 3]));
            var face = Occ.MakeFace(Occ.AssembleWire(lines));
            solids.Add(Occ.BasicFaceExtrusion(face, Vec.Sub(e.Desc.B, e.Desc.A)));
        }
        var tool = solids.Count == 1 ? solids[0] : Occ.FuseAll(solids);
        var named = solids.SelectMany((x, i) => ctx.NameTool(f.Id, x, k => $"w{i}:{k}")).ToList();
        ctx.ApplyTool(tool, named, "The bead adds no material: the corner is already filled.");
        CheckValid(ctx, "The result is not a valid solid where the bead meets the part. Try another bead size.");
        var prev = ctx.St.Weld;
        ctx.St.Weld = new WeldState
        {
            Members = prev?.Members ?? new List<WeldMember>(),
            Extras = (prev?.Extras ?? new List<Sh>()).Concat(solids).ToList(),
        };
    }
}
