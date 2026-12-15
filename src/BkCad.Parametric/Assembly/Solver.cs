// Ported from reference/everything/src/parametric/src/assembly/solver.ts (AGPL-3.0-only).
// Rigid-body mate solver for assemblies.
//
// Every floating component has six degrees of freedom: a translation and a
// rotation about its own centre. Mates are equations between the faces,
// edges and axes of two components (or an assembly plane) placed in the
// assembly; each is a short vector of residuals that is zero when the mate
// holds. The solver runs damped least squares (Levenberg-Marquardt) with
// Tikhonov damping, so a component that the mates leave free stays where it
// is (minimum-norm steps), and reports which components are fully defined,
// the degrees of freedom left (from the rank of the Jacobian) and which mates
// conflict (cannot hold together with the mates before them).
//
// Dragging adds soft goals (the grabbed point follows the cursor, or the
// component turns toward an orientation) that the mates override: a lid on a
// hinge pin turns about the pin as its edge is dragged.
//
// Limits (distance and angle mates kept between two values, a hinge's angle
// range, a slot's ends) are one-sided residuals: zero inside the range, the
// overshoot outside it. They take no degree of freedom away (the rank
// analysis leaves them out) but stop a drag at the limit.
//
// Gear, rack and pinion and screw mates relate motions, not positions: how
// far a component turned or slid since the start of the solve (the
// placements it started from), read from the solver's own rotation
// variables, so a single solve can turn them any amount (a rack pulled far
// in one pointer move, or moved by a mate's new value). Every solve starts
// where the last one ended (a drag step, a motion study frame, the document
// after a commit), so the turns add up: a gear driven round and round keeps
// its ratio past ±180°.

using System.Globalization;
using System.Runtime.CompilerServices;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assembly;

/// <summary>Geometry of a mate entity, in the coordinates of its component (or the assembly for ground).</summary>
public abstract class Geo
{
    public abstract string Kind { get; }
}

/// <summary>A planar face: a point on it and its outward normal.</summary>
public sealed class PlaneGeo : Geo
{
    public override string Kind => "plane";
    public Vec3 O { get; init; }
    public Vec3 N { get; init; }
}

/// <summary>Cylinder, cone or circular edge: a point on the axis, its direction and (cylinder, circle) radius.</summary>
public sealed class AxisGeo : Geo
{
    public override string Kind => "axis";
    public Vec3 P { get; init; }
    public Vec3 D { get; init; }
    public double R { get; init; }
    /// <summary>cylinder | cone | circle</summary>
    public string Surface { get; init; } = "cylinder";
}

public sealed class LineGeo : Geo
{
    public override string Kind => "line";
    public Vec3 P { get; init; }
    public Vec3 D { get; init; }
}

public sealed class PointGeo : Geo
{
    public override string Kind => "point";
    public Vec3 P { get; init; }
}

public sealed class SphereGeo : Geo
{
    public override string Kind => "sphere";
    public Vec3 C { get; init; }
    public double R { get; init; }
}

/// <summary>A whole component (lock mates).</summary>
public sealed class BodyGeo : Geo
{
    public override string Kind => "body";
}

public sealed record ProfileCircle(Vec2 C, double R);

/// <summary>An exact arc of a cam's profile, counter-clockwise from A0 by Span.</summary>
public sealed record ProfileExactArc(Vec2 C, double R, double A0, double Span);

/// <summary>A cam's profile: a closed curve swept along d, in its plane (o, u, v): see camProfile.</summary>
public sealed class ProfileGeo : Geo
{
    public override string Kind => "profile";
    public Vec3 O { get; init; }
    public Vec3 D { get; init; }
    public Vec3 U { get; init; }
    public Vec3 V { get; init; }
    public ProfileCircle? Circle { get; init; }
    /// <summary>Counter-clockwise convex polygon (when not a circle): the arcs divided, with the corners.</summary>
    public Vec2[] Hull { get; init; } = Array.Empty<Vec2>();
    /// <summary>The arcs themselves (counter-clockwise from a0 by span), so contact on them is exact.</summary>
    public ProfileExactArc[] Arcs { get; init; } = Array.Empty<ProfileExactArc>();
    /// <summary>How deep the profile dips inside its convex outline (zero when it is convex).</summary>
    public double Concave { get; init; }
}

public sealed class SolverEntity
{
    /// <summary>The component the geometry belongs to; null for the assembly itself (its planes).</summary>
    public string? Body { get; init; }
    public Geo Geo { get; init; } = new BodyGeo();

    public SolverEntity() { }
    public SolverEntity(string? body, Geo geo) { Body = body; Geo = geo; }
}

public readonly record struct SolverLimit(double Min, double Max);

public sealed class SolverMate
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "coincident";
    public SolverEntity A { get; init; } = new();
    public SolverEntity B { get; init; } = new();
    public bool Aligned { get; init; }
    /// <summary>Distance in mm, angle in degrees.</summary>
    public double Value { get; init; }
    public bool Flip { get; init; }
    /// <summary>Lock: b's placement in a's frame. Hinge: where b was in a's frame at 0° (for its limits).</summary>
    public Placement? Rel { get; init; }
    /// <summary>Second entities: a hinge's coincident faces, a width mate's second groove and tab faces, a slot's second end.</summary>
    public SolverEntity? A2 { get; init; }
    public SolverEntity? B2 { get; init; }
    /// <summary>Hinge: alignment of the coincident faces.</summary>
    public bool? Aligned2 { get; init; }
    /// <summary>Distance (mm) or angle (degrees) range; a hinge's turn range (degrees).</summary>
    public SolverLimit? Limit { get; init; }
    /// <summary>Gear: b's pitch diameter or part of the ratio (value is a's).</summary>
    public double? Value2 { get; init; }
    /// <summary>Rack and pinion: value is the travel per turn (not the pitch diameter). Universal joint: the axes meet at a joint point.</summary>
    public string? By { get; init; }
    /// <summary>Gear, rack and pinion: the other way round; screw: left-hand.</summary>
    public bool? Reverse { get; init; }

    public SolverMate Clone() => new()
    {
        Id = Id, Type = Type, A = A, B = B, Aligned = Aligned, Value = Value, Flip = Flip, Rel = Rel,
        A2 = A2, B2 = B2, Aligned2 = Aligned2, Limit = Limit, Value2 = Value2, By = By, Reverse = Reverse,
    };
}

/// <summary>A motor's motion over one solve (a motion study frame), from where the component starts.</summary>
public abstract class Drive
{
    public abstract string Kind { get; }
    public string Body { get; init; } = "";
    public double Amount { get; init; }
}

public sealed class RotateDrive : Drive
{
    public override string Kind => "rotate";
    public Vec3 Axis { get; init; }
}

public sealed class TranslateDrive : Drive
{
    public override string Kind => "translate";
    public Vec3 Local { get; init; }
    public Vec3 Dir { get; init; }
}

/// <summary>A motor on a hinge or slider: body turns about Axis, or its point Local moves along Dir, relative to Base (both in Base's coordinates).</summary>
public sealed class RelTurnDrive : Drive
{
    public override string Kind => "relTurn";
    public string? Base { get; init; }
    public Vec3 Axis { get; init; }
}

public sealed class RelSlideDrive : Drive
{
    public override string Kind => "relSlide";
    public string? Base { get; init; }
    public Vec3 Local { get; init; }
    public Vec3 Dir { get; init; }
}

public static class Drives
{
    public static IReadOnlyList<string> Bodies(Drive d)
    {
        var b = d switch { RelTurnDrive rt => rt.Base, RelSlideDrive rs => rs.Base, _ => null };
        return b is not null ? new[] { d.Body, b } : new[] { d.Body };
    }
}

public sealed class SolverBody
{
    public string Id { get; init; } = "";
    public bool Fixed { get; init; }
    public Placement Placement { get; init; } = PlacementUtil.Identity;
    /// <summary>The component's centre in its own coordinates: it turns about this point.</summary>
    public Vec3? Center { get; init; }

    public SolverBody WithPlacement(Placement p) => new() { Id = Id, Fixed = Fixed, Placement = p, Center = Center };
}

public abstract class DragGoal
{
    public abstract string Kind { get; }
    public string Body { get; init; } = "";
}

public sealed class MoveDragGoal : DragGoal
{
    public override string Kind => "move";
    public Vec3 Local { get; init; }
    public Vec3 Target { get; init; }
}

public sealed class RotateDragGoal : DragGoal
{
    public override string Kind => "rotate";
    public Quat Q { get; init; }
}

public sealed record SolveOptions
{
    /// <summary>Characteristic length (mm) the residuals are measured against: the assembly's size.</summary>
    public double? Scale { get; init; }
    public int? MaxIter { get; init; }
    public DragGoal? Drag { get; init; }
    /// <summary>Relative resistance of a body to moving (higher moves less).</summary>
    public Func<string, double>? Weight { get; init; }
    /// <summary>Motors: hard goals, held like mates.</summary>
    public IReadOnlyList<Drive>? Drives { get; init; }
}

public sealed class SolveResult
{
    public Dictionary<string, Placement> Placements { get; init; } = new();
    /// <summary>All mates hold.</summary>
    public bool Ok { get; init; }
    /// <summary>Largest residual of each mate (normalised), after solving.</summary>
    public Dictionary<string, double> Residuals { get; init; } = new();
    public int Iterations { get; init; }
    /// <summary>Largest residual of the drives (normalised).</summary>
    public double DriveResidual { get; init; }
}

public sealed class AnalysisResult
{
    /// <summary>under | full | over | error</summary>
    public string Status { get; init; } = "under";
    /// <summary>Remaining degrees of freedom of the floating components.</summary>
    public int Dof { get; init; }
    /// <summary>Floating components every degree of freedom of which the mates fix.</summary>
    public HashSet<string> Defined { get; init; } = new();
    /// <summary>Mates that cannot hold together with the mates before them.</summary>
    public HashSet<string> Conflicts { get; init; } = new();
    /// <summary>Mates whose entities cannot be mated with that mate type.</summary>
    public Dictionary<string, string> Invalid { get; init; } = new();
    public Dictionary<string, Placement> Placements { get; init; } = new();
}

public readonly record struct EqOpts(bool Aligned, double Value, bool Flip, double Scale, Placement? Rel = null);

/// <summary>A circular arc of a cam's profile: centre and radius, and (unless it is a whole circle) its ends and a point between them.</summary>
public sealed class ProfileArc
{
    public Vec3 C { get; init; }
    public double R { get; init; }
    /// <summary>[start, end, middle] points; absent for a whole circle.</summary>
    public Vec3[]? Ends { get; init; }
}

public static class AssemblySolver
{
    public const double TOL = 1e-9;
    /// <summary>How much more a drag resists turning a component than sliding it (see MateSolver.Solve).</summary>
    public const double DRAG_TURN_RESISTANCE = 10;
    /// <summary>A mate whose residual stays above this (relative to the assembly size) does not hold.</summary>
    public const double CONFLICT_TOL = 1e-6;

    private static readonly Placement IDENT = new() { P = Vec3.Zero, Q = Quat.Identity };
    public static Placement IdentityPlacement => IDENT;
    public static bool IsCoupling(SolverMate m) => m.Type == "gear" || m.Type == "rackPinion" || m.Type == "screw";

    // ---------- placements ----------

    public static Vec3 ApplyPlacement(Placement pl, Vec3 p) => Vec.Add(Vec.QRotate(pl.Q, p), pl.P);

    public static Quat RotVecQuat(Vec3 w)
    {
        var a = Vec.Len(w);
        if (a < 1e-12) return Vec.QNormalize(new Quat(w.X / 2, w.Y / 2, w.Z / 2, 1));
        var s = Math.Sin(a / 2) / a;
        return new Quat(w.X * s, w.Y * s, w.Z * s, Math.Cos(a / 2));
    }

    public static Quat QConj(Quat q) => new(-q.X, -q.Y, -q.Z, q.W);

    /// <summary>The angle (radians, 0 to π) orientation q is turned from q0.</summary>
    public static double TurnAngle(Quat q, Quat q0)
    {
        var d = Vec.QMul(q, QConj(q0));
        return 2 * Math.Atan2(Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z), Math.Abs(d.W));
    }

    /// <summary>How far (radians, in (-π, π]) orientation q is turned from q0 about the unit direction d (both in the same frame).</summary>
    public static double TurnAbout(Quat q, Quat q0, Vec3 d)
    {
        var dq = Vec.QMul(q, QConj(q0));
        var s = dq.W < 0 ? -1 : 1;
        return 2 * Math.Atan2(s * (dq.X * d.X + dq.Y * d.Y + dq.Z * d.Z), s * dq.W);
    }

    /// <summary>The components a mate's entities belong to (each once).</summary>
    public static List<string> MateBodies(SolverMate m)
    {
        // Most mates have one entity on each side (the hot path of every drag step).
        if (m.A2 is null && m.B2 is null)
        {
            if (m.A.Body is not null)
                return m.B.Body is not null && m.B.Body != m.A.Body ? new List<string> { m.A.Body, m.B.Body } : new List<string> { m.A.Body };
            return m.B.Body is not null ? new List<string> { m.B.Body } : new List<string>();
        }
        var outList = new List<string>();
        foreach (var e in new[] { m.A, m.B, m.A2, m.B2 })
            if (e?.Body is not null && !outList.Contains(e.Body)) outList.Add(e.Body);
        return outList;
    }

    /// <summary>Rotation vector (axis times angle) of a quaternion.</summary>
    public static Vec3 QuatRotVec(Quat q)
    {
        var s = q.W < 0 ? -1 : 1;
        var v = new Vec3(q.X * s, q.Y * s, q.Z * s);
        var sin = Vec.Len(v);
        if (sin < 1e-12) return Vec.Scale(v, 2);
        var angle = 2 * Math.Atan2(sin, q.W * s);
        return Vec.Scale(v, angle / sin);
    }

    /// <summary>Placement of b in a's frame.</summary>
    public static Placement RelativePlacement(Placement a, Placement b)
    {
        var qa = QConj(a.Q);
        return new Placement { P = Vec.QRotate(qa, Vec.Sub(b.P, a.P)), Q = Vec.QNormalize(Vec.QMul(qa, b.Q)) };
    }

    public static Placement ComposePlacement(Placement a, Placement rel)
        => new() { P = Vec.Add(Vec.QRotate(a.Q, rel.P), a.P), Q = Vec.QNormalize(Vec.QMul(a.Q, rel.Q)) };

    /// <summary>The geometry placed in the assembly.</summary>
    public static Geo PlaceGeo(Geo g, Placement? pl)
    {
        if (pl is null) return g;
        Vec3 Pt(Vec3 p) => ApplyPlacement(pl, p);
        Vec3 Dir(Vec3 d) => Vec.QRotate(pl.Q, d);
        return g switch
        {
            PlaneGeo pg => new PlaneGeo { O = Pt(pg.O), N = Dir(pg.N) },
            AxisGeo ag => new AxisGeo { P = Pt(ag.P), D = Dir(ag.D), R = ag.R, Surface = ag.Surface },
            LineGeo lg => new LineGeo { P = Pt(lg.P), D = Dir(lg.D) },
            PointGeo pt => new PointGeo { P = Pt(pt.P) },
            SphereGeo sg => new SphereGeo { C = Pt(sg.C), R = sg.R },
            _ => g,
        };
    }

    // ---------- mate equations ----------

    public static Vec3? DirOf(Geo g) => g switch
    {
        PlaneGeo p => p.N,
        AxisGeo a => a.D,
        LineGeo l => l.D,
        _ => null,
    };

    public static Vec3? PointOf(Geo g) => g switch
    {
        PlaneGeo p => p.O,
        AxisGeo a => a.P,
        LineGeo l => l.P,
        PointGeo pt => pt.P,
        SphereGeo s => s.C,
        _ => null,
    };

    private static bool IsAxisLike(Geo g) => g is AxisGeo or LineGeo;
    private static bool IsPointLike(Geo g) => g is PointGeo or SphereGeo || (g is AxisGeo a && a.Surface == "circle");
    private static bool IsCylinder(Geo g) => g is AxisGeo a && a.Surface != "cone";

    private static double[] Arr(Vec3 v) => new[] { v.X, v.Y, v.Z };

    private static double[] Cat(params double[][] parts)
    {
        var list = new List<double>();
        foreach (var p in parts) list.AddRange(p);
        return list.ToArray();
    }

    /// <summary>Why two entities cannot take a mate type, or null when they can.</summary>
    public static string? MateProblem(string type, Geo a, Geo b)
    {
        return Equations(type, a, b, new EqOpts(true, 1, false, 1), null, null) is not null
            ? null
            : (a.Kind == "body" || b.Kind == "body" ? "Whole components" : $"{DescribeGeo(a)} and {DescribeGeo(b)}") + $" cannot take a {type} mate";
    }

    public static string DescribeGeo(Geo g) => g switch
    {
        PlaneGeo => "a plane",
        AxisGeo a => a.Surface == "circle" ? "a circular edge" : a.Surface == "cone" ? "a cone" : "a cylinder",
        LineGeo => "a straight edge",
        PointGeo => "a point",
        SphereGeo => "a sphere",
        _ => "a component",
    };

    /// <summary>The mate types two entities can take, most likely first.</summary>
    public static List<string> FittingMates(Geo a, Geo b)
    {
        var all = new List<string> { "coincident", "concentric", "distance", "parallel", "perpendicular", "angle", "tangent", "lock" };
        var fit = all.Where(t => MateProblem(t, a, b) is null).ToList();
        // Two round entities are first of all concentric; a plane and a cylinder tangent.
        var first = (IsCylinder(a) || a is SphereGeo) && (IsCylinder(b) || b is SphereGeo) ? "concentric"
            : (a is PlaneGeo && (IsCylinder(b) || b is SphereGeo)) || (b is PlaneGeo && (IsCylinder(a) || a is SphereGeo)) ? "tangent" : null;
        return first is not null && fit.Contains(first) ? new[] { first }.Concat(fit.Where(t => t != first)).ToList() : fit;
    }

    /// <summary>
    /// Residuals of a mate between two placed entities (lengths divided by the
    /// assembly scale), or null when the entities cannot take that mate.
    /// </summary>
    public static double[]? Equations(string type, Geo a, Geo b, EqOpts o, Placement? pa, Placement? pb, bool swapped = false)
    {
        var L = o.Scale;
        var s = o.Flip ? -1 : 1;
        double[] Match(Vec3 da, Vec3 db) => o.Aligned ? Arr(Vec.Sub(da, db)) : Arr(Vec.Add(da, db));
        // The same mate with the entities the other way round (once).
        double[]? Sw() => swapped ? null : Equations(type, b, a, o, pb, pa, true);
        double[] Div(Vec3 v) => new[] { v.X / L, v.Y / L, v.Z / L };
        if (type == "lock")
        {
            if (a is not BodyGeo || b is not BodyGeo || o.Rel is null) return null;
            var A = pa ?? IDENT;
            var B = pb ?? IDENT;
            var rel = RelativePlacement(A, B);
            var qe = Vec.QMul(QConj(o.Rel.Q), rel.Q);
            var w = QuatRotVec(qe);
            return Cat(Div(Vec.Sub(rel.P, o.Rel.P)), new[] { w.X, w.Y, w.Z });
        }
        if (a is BodyGeo || b is BodyGeo) return null;
        switch (type)
        {
            case "coincident":
            {
                if (a is PlaneGeo ap && b is PlaneGeo bp) return Cat(Match(ap.N, bp.N), new[] { Vec.Dot(Vec.Sub(bp.O, ap.O), ap.N) / L });
                if (b is PlaneGeo) return Sw();
                if (a is PlaneGeo apl)
                {
                    if (b is AxisGeo bax && bax.Surface == "circle") return Cat(Arr(Vec.Cross(apl.N, bax.D)), new[] { Vec.Dot(Vec.Sub(bax.P, apl.O), apl.N) / L });
                    if (IsAxisLike(b)) return new[] { Vec.Dot(DirOf(b)!.Value, apl.N), Vec.Dot(Vec.Sub(PointOf(b)!.Value, apl.O), apl.N) / L };
                    return new[] { Vec.Dot(Vec.Sub(PointOf(b)!.Value, apl.O), apl.N) / L };
                }
                if (a is AxisGeo aa && aa.Surface == "circle" && b is AxisGeo bb && bb.Surface == "circle") return Cat(Match(aa.D, bb.D), Div(Vec.Sub(aa.P, bb.P)));
                if (IsAxisLike(a) && IsAxisLike(b)) return Cat(Match(DirOf(a)!.Value, DirOf(b)!.Value), Div(Vec.Cross(Vec.Sub(PointOf(b)!.Value, PointOf(a)!.Value), DirOf(a)!.Value)));
                if (IsPointLike(a) && IsPointLike(b)) return Div(Vec.Sub(PointOf(a)!.Value, PointOf(b)!.Value));
                if (IsAxisLike(a)) return Div(Vec.Cross(Vec.Sub(PointOf(b)!.Value, PointOf(a)!.Value), DirOf(a)!.Value));
                if (IsAxisLike(b)) return Sw();
                return null;
            }
            case "concentric":
            {
                if (a is AxisGeo aa && b is AxisGeo bb) return Cat(Match(aa.D, bb.D), Div(Vec.Cross(Vec.Sub(bb.P, aa.P), aa.D)));
                if (a is SphereGeo sa && b is SphereGeo sb) return Div(Vec.Sub(sa.C, sb.C));
                if (a is AxisGeo ax && (b is SphereGeo || b is PointGeo)) return Div(Vec.Cross(Vec.Sub(PointOf(b)!.Value, ax.P), ax.D));
                if (b is AxisGeo && (a is SphereGeo || a is PointGeo)) return Sw();
                return null;
            }
            case "parallel":
            {
                var da = DirOf(a);
                var db = DirOf(b);
                if (da is null || db is null) return null;
                if ((a is PlaneGeo) != (b is PlaneGeo)) return new[] { Vec.Dot(da.Value, db.Value) };
                return Match(da.Value, db.Value);
            }
            case "perpendicular":
            {
                var da = DirOf(a);
                var db = DirOf(b);
                if (da is null || db is null) return null;
                if ((a is PlaneGeo) != (b is PlaneGeo)) return Arr(Vec.Cross(da.Value, db.Value));
                return new[] { Vec.Dot(da.Value, db.Value) };
            }
            case "angle":
            {
                var da = DirOf(a);
                var db = DirOf(b);
                if (da is null || db is null) return null;
                var c = Math.Cos(o.Value * Math.PI / 180);
                var t = o.Aligned ? c : -c;
                // At 0° or 180° the angle is a parallel condition: written as one so its
                // gradient does not vanish where it holds (the DOF count would be wrong).
                if (Math.Abs(Math.Abs(t) - 1) < 1e-12) return t > 0 ? Arr(Vec.Sub(da.Value, db.Value)) : Arr(Vec.Add(da.Value, db.Value));
                return new[] { Vec.Dot(da.Value, db.Value) - t };
            }
            case "distance":
            {
                var D = o.Value;
                if (a is PlaneGeo ap && b is PlaneGeo bp) return Cat(Match(ap.N, bp.N), new[] { (Vec.Dot(Vec.Sub(bp.O, ap.O), ap.N) - s * D) / L });
                if (b is PlaneGeo) return Sw();
                if (a is PlaneGeo apl)
                {
                    if (IsAxisLike(b) && !(b is AxisGeo bax && bax.Surface == "circle")) return new[] { Vec.Dot(DirOf(b)!.Value, apl.N), (Vec.Dot(Vec.Sub(PointOf(b)!.Value, apl.O), apl.N) - s * D) / L };
                    var p = PointOf(b);
                    return p is null ? null : new[] { (Vec.Dot(Vec.Sub(p.Value, apl.O), apl.N) - s * D) / L };
                }
                // A zero distance is a coincidence: written as one, as a length's gradient vanishes at zero.
                var zero = Math.Abs(D) < 1e-12;
                if (IsPointLike(a) && IsPointLike(b)) return zero ? Div(Vec.Sub(PointOf(a)!.Value, PointOf(b)!.Value)) : new[] { (Vec.Len(Vec.Sub(PointOf(a)!.Value, PointOf(b)!.Value)) - D) / L };
                if (IsAxisLike(a) && IsAxisLike(b) && !IsPointLike(a) && !IsPointLike(b))
                {
                    var off = Vec.Cross(Vec.Sub(PointOf(b)!.Value, PointOf(a)!.Value), DirOf(a)!.Value);
                    return Cat(Match(DirOf(a)!.Value, DirOf(b)!.Value), zero ? Div(off) : new[] { (Vec.Len(off) - D) / L });
                }
                if (IsAxisLike(a) && IsPointLike(b))
                {
                    var off = Vec.Cross(Vec.Sub(PointOf(b)!.Value, PointOf(a)!.Value), DirOf(a)!.Value);
                    return zero ? Div(off) : new[] { (Vec.Len(off) - D) / L };
                }
                if (IsAxisLike(b) && IsPointLike(a)) return Sw();
                return null;
            }
            case "tangent":
            {
                if (a is PlaneGeo ap && IsCylinder(b) && ((AxisGeo)b).Surface == "cylinder")
                {
                    var bax = (AxisGeo)b;
                    return new[] { Vec.Dot(bax.D, ap.N), (Vec.Dot(Vec.Sub(bax.P, ap.O), ap.N) - s * bax.R) / L };
                }
                if (a is PlaneGeo ap2 && b is SphereGeo bs) return new[] { (Vec.Dot(Vec.Sub(bs.C, ap2.O), ap2.N) - s * bs.R) / L };
                if (b is PlaneGeo) return Sw();
                if (a is AxisGeo aa && aa.Surface == "cylinder" && b is AxisGeo bb && bb.Surface == "cylinder") return Cat(Match(aa.D, bb.D), new[] { (Vec.Len(Vec.Cross(Vec.Sub(bb.P, aa.P), aa.D)) - (aa.R + bb.R)) / L });
                if (a is SphereGeo sa && b is SphereGeo sb) return new[] { (Vec.Len(Vec.Sub(sa.C, sb.C)) - (sa.R + sb.R)) / L };
                if (a is AxisGeo aa2 && aa2.Surface == "cylinder" && b is SphereGeo bs2) return new[] { (Vec.Len(Vec.Cross(Vec.Sub(bs2.C, aa2.P), aa2.D)) - (aa2.R + bs2.R)) / L };
                if (b is AxisGeo && a is SphereGeo) return Sw();
                return null;
            }
        }
        return null;
    }

    /// <summary>The alignment, side and value a new mate takes from where its entities are now.</summary>
    public static (bool Aligned, bool Flip, double Value) InitialMateSettings(string type, Geo a, Geo b)
    {
        var da = DirOf(a);
        var db = DirOf(b);
        var aligned = da is not null && db is not null ? Vec.Dot(da.Value, db.Value) >= 0 : true;
        var flip = false;
        double value = 0;
        if (type == "distance" || type == "tangent")
        {
            var plane = a is PlaneGeo ? a : b is PlaneGeo ? b : null;
            var other = plane == a ? b : a;
            var p = PointOf(other);
            if (plane is not null && p is not null)
            {
                var d = Vec.Dot(Vec.Sub(p.Value, PointOf(plane)!.Value), DirOf(plane)!.Value);
                flip = d < 0;
                value = Math.Abs(d);
            }
            else
            {
                var pa = PointOf(a);
                var pb = PointOf(b);
                if (pa is not null && pb is not null)
                    value = da is not null && IsAxisLike(a) && IsAxisLike(b)
                        ? Vec.Len(Vec.Cross(Vec.Sub(pb.Value, pa.Value), Vec.Normalize(da.Value)))
                        : Vec.Len(Vec.Sub(pa.Value, pb.Value));
            }
        }
        if (type == "angle" && da is not null && db is not null)
        {
            var c = Math.Max(-1, Math.Min(1, Vec.Dot(da.Value, db.Value)));
            value = Math.Acos(Math.Abs(c)) * 180 / Math.PI;
            return (c >= 0, flip, value);
        }
        return (aligned, flip, value);
    }

    // ---------- limits ----------

    /// <summary>
    /// A distance mate's conditions apart from the distance (parallel faces...) and
    /// the distance it measures (signed for a plane: on the flipped side it is the
    /// distance below), or null when the entities cannot take one.
    /// </summary>
    public static (double[] Eq, double D)? DistanceParts(Geo a, Geo b, EqOpts o, bool swapped = false)
    {
        var s = o.Flip ? -1 : 1;
        double[] Match(Vec3 da, Vec3 db) => o.Aligned ? Arr(Vec.Sub(da, db)) : Arr(Vec.Add(da, db));
        (double[] Eq, double D)? Sw() => swapped ? null : DistanceParts(b, a, o, true);
        if (a is BodyGeo || b is BodyGeo) return null;
        if (a is PlaneGeo ap && b is PlaneGeo bp) return (Match(ap.N, bp.N), s * Vec.Dot(Vec.Sub(bp.O, ap.O), ap.N));
        if (b is PlaneGeo) return Sw();
        if (a is PlaneGeo apl)
        {
            var p = PointOf(b);
            if (p is null) return null;
            var eq = IsAxisLike(b) && !(b is AxisGeo bax && bax.Surface == "circle") ? new[] { Vec.Dot(DirOf(b)!.Value, apl.N) } : Array.Empty<double>();
            return (eq, s * Vec.Dot(Vec.Sub(p.Value, apl.O), apl.N));
        }
        if (IsPointLike(a) && IsPointLike(b)) return (Array.Empty<double>(), Vec.Len(Vec.Sub(PointOf(a)!.Value, PointOf(b)!.Value)));
        if (IsAxisLike(a) && IsAxisLike(b) && !IsPointLike(a) && !IsPointLike(b)) return (Match(DirOf(a)!.Value, DirOf(b)!.Value), Vec.Len(Vec.Cross(Vec.Sub(PointOf(b)!.Value, PointOf(a)!.Value), DirOf(a)!.Value)));
        if (IsAxisLike(a) && IsPointLike(b)) return (Array.Empty<double>(), Vec.Len(Vec.Cross(Vec.Sub(PointOf(b)!.Value, PointOf(a)!.Value), DirOf(a)!.Value)));
        if (IsAxisLike(b) && IsPointLike(a)) return Sw();
        return null;
    }

    /// <summary>The angle (degrees, 0 to 180) between two entities' directions, measured as an angle mate with that alignment does.</summary>
    public static double? AngleOf(Geo a, Geo b, bool aligned)
    {
        var da = DirOf(a);
        var db = DirOf(b);
        if (da is null || db is null) return null;
        return Math.Acos(Math.Max(-1, Math.Min(1, (aligned ? 1 : -1) * Vec.Dot(da.Value, db.Value)))) * 180 / Math.PI;
    }

    /// <summary>The overshoot of v past [min, max] (zero inside).</summary>
    private static double Outside(double v, double min, double max) => v > max ? v - max : v < min ? v - min : 0;

    /// <summary>
    /// The overshoot of a turn t (radians, in (-π, π]) past [min, max], read on
    /// the circle: a hinge kept between 0° and 270° is inside at 190° (which
    /// reads as -170°), and past the nearer end outside the range.
    /// </summary>
    private static double OutsideTurn(double t, double min, double max)
    {
        const double full = 2 * Math.PI;
        if (max - min >= full) return 0;
        var u = min + ((((t - min) % full) + full) % full);
        if (u <= max) return 0;
        var over = u - max;
        var under = u - (min + full);
        return over <= -under ? over : under;
    }

    /// <summary>A distance or angle mate kept between limits: its other conditions, and the overshoot (when ineq).</summary>
    internal static double[]? LimitEquations(string type, Geo a, Geo b, EqOpts o, SolverLimit lim, bool ineq)
    {
        if (type == "angle")
        {
            var da = DirOf(a);
            var db = DirOf(b);
            if (da is null || db is null || a is BodyGeo || b is BodyGeo) return null;
            // On the cosine (smooth where the angle is 0° or 180°): cos falls as the angle grows.
            var c = (o.Aligned ? 1 : -1) * Vec.Dot(da.Value, db.Value);
            return ineq ? new[] { Outside(c, Math.Cos(lim.Max * Math.PI / 180), Math.Cos(lim.Min * Math.PI / 180)) } : Array.Empty<double>();
        }
        var d = DistanceParts(a, b, o);
        if (d is null) return null;
        return Cat(d.Value.Eq, ineq ? new[] { Outside(d.Value.D, lim.Min, lim.Max) / o.Scale } : Array.Empty<double>());
    }

    // ---------- mechanical mates ----------

    /// <summary>The entities of a mechanical mate placed in the assembly, with the placements of their components now and at the start of the solve.</summary>
    public sealed class MechContext
    {
        public SolverMate M { get; init; } = new();
        public Geo Ga { get; init; } = new BodyGeo();
        public Geo Gb { get; init; } = new BodyGeo();
        public Geo? Ga2 { get; init; }
        public Geo? Gb2 { get; init; }
        public Placement Pa { get; init; } = IDENT;
        public Placement Pb { get; init; } = IDENT;
        public Placement Ra { get; init; } = IDENT;
        public Placement Rb { get; init; } = IDENT;
        public Func<SolverEntity, Placement> Now { get; init; } = _ => IDENT;
        public Func<SolverEntity, Placement> Start { get; init; } = _ => IDENT;
        /// <summary>How far an entity's component turned about a direction (in the assembly) since the start, in radians.</summary>
        public Func<SolverEntity, Vec3, double> Turned { get; init; } = (_, _) => 0;
        public double L { get; init; }
        public bool Ineq { get; init; }
    }

    /// <summary>A hinge's turn (radians) from where it was at 0° (rel), about a's axis.</summary>
    private static double? HingeTurn(SolverMate m, Placement pa, Placement pb)
    {
        if (m.Rel is null || m.A.Geo is not AxisGeo ax) return null;
        var rel = RelativePlacement(pa, pb);
        return TurnAbout(rel.Q, m.Rel.Q, Vec.Normalize(ax.D));
    }

    /// <summary>
    /// Rack and pinion: which way the rack moves as the pinion turns forward,
    /// from where the rack is beside the pinion (its teeth move with the pinion's near side).
    /// </summary>
    private static double RackSense(Vec3 dp, Vec3 cp, Vec3 u, Vec3 pr)
    {
        var w = Vec.Sub(pr, cp);
        var n = Vec.Sub(Vec.Sub(w, Vec.Scale(dp, Vec.Dot(w, dp))), Vec.Scale(u, Vec.Dot(w, u)));
        var s = Vec.Dot(Vec.Cross(dp, n), u);
        return s < 0 ? -1 : 1;
    }

    internal static double[]? MechanicalEquations(MechContext c)
    {
        var m = c.M;
        var ga = c.Ga;
        var gb = c.Gb;
        var ga2 = c.Ga2;
        var gb2 = c.Gb2;
        var L = c.L;
        var o = new EqOpts(m.Aligned, m.Value, m.Flip, L);
        switch (m.Type)
        {
            case "hinge":
            {
                if (ga2 is null || gb2 is null) return null;
                var conc = Equations("concentric", ga, gb, o, null, null);
                var plane = Equations("coincident", ga2, gb2, o with { Aligned = m.Aligned2 ?? false }, null, null);
                if (conc is null || plane is null || ga is not AxisGeo || gb is not AxisGeo || ga2 is not PlaneGeo || gb2 is not PlaneGeo) return null;
                if (m.Limit is null) return Cat(conc, plane);
                var t = HingeTurn(m, c.Pa, c.Pb);
                if (t is null) return null;
                var lim = m.Limit.Value;
                // (Kept at one angle, the limit is an equation: it takes the turn away.)
                return Cat(conc, plane, c.Ineq || lim.Min == lim.Max ? new[] { OutsideTurn(t.Value, lim.Min * Math.PI / 180, lim.Max * Math.PI / 180) } : Array.Empty<double>());
            }
            case "gear":
            {
                if (!IsAxisLike(ga) || !IsAxisLike(gb) || m.A.Body is null || m.B.Body is null) return null;
                var da = Vec.Normalize(DirOf(ga)!.Value);
                var db0 = Vec.Normalize(DirOf(gb)!.Value);
                // Parallel axes turn about the same direction: external gears turn opposite ways. Which
                // way round is told where the solve started (bevel gears' axes are square: that the
                // way did not change with every tiny tilt of them).
                var sense = Vec.Dot(Vec.Normalize(Vec.QRotate(c.Ra.Q, DirOf(m.A.Geo)!.Value)), Vec.Normalize(Vec.QRotate(c.Rb.Q, DirOf(m.B.Geo)!.Value)));
                var db = sense < -1e-9 ? Vec.Scale(db0, -1) : db0;
                var ta = c.Turned(m.A, da);
                var tb = c.Turned(m.B, db);
                var va = m.Value;
                var vb = m.Value2 ?? 0;
                if (!(va > 0) || !(vb > 0)) return null;
                return new[] { (va * ta + (m.Reverse == true ? -1 : 1) * vb * tb) / Math.Max(va, vb) };
            }
            case "rackPinion":
            {
                // a: the pinion (an axis), b: the rack (a straight edge, along which it moves).
                if (!IsAxisLike(ga) || gb is not LineGeo || m.B.Geo is not LineGeo || !(m.Value > 0)) return null;
                var dp = Vec.Normalize(DirOf(ga)!.Value);
                var u = Vec.Normalize(((LineGeo)gb).D);
                var turn = m.A.Body is not null ? c.Turned(m.A, dp) : 0;
                var local = ((LineGeo)m.B.Geo).P;
                var moved = Vec.Dot(Vec.Sub(ApplyPlacement(c.Pb, local), ApplyPlacement(c.Rb, local)), u);
                var sense = RackSense(PlaceGeoDir(m.A.Geo, c.Ra), PointOf(PlaceGeo(m.A.Geo, c.Ra))!.Value, Vec.Normalize(Vec.QRotate(c.Rb.Q, ((LineGeo)m.B.Geo).D)), ApplyPlacement(c.Rb, local));
                var perRadian = m.By == "revolution" ? m.Value / (2 * Math.PI) : m.Value / 2;
                return new[] { (moved - (m.Reverse == true ? -1 : 1) * sense * perRadian * turn) / L };
            }
            case "screw":
            {
                var conc = Equations("concentric", ga, gb, o, null, null);
                if (conc is null || ga is not AxisGeo || gb is not AxisGeo || m.A.Geo is not AxisGeo || m.B.Geo is not AxisGeo || m.Value == 0 || double.IsNaN(m.Value)) return null;
                // b's turn and travel along a's axis, in a's frame (a nut on a screw that itself moves).
                var dl = Vec.Normalize(((AxisGeo)m.A.Geo).D);
                var rel = RelativePlacement(c.Pa, c.Pb);
                var rel0 = RelativePlacement(c.Ra, c.Rb);
                var dw = Vec.Normalize(Vec.QRotate(c.Pa.Q, dl));
                var turn = c.Turned(m.B, dw) - c.Turned(m.A, dw);
                var travel = Vec.Dot(Vec.Sub(ApplyPlacement(rel, ((AxisGeo)m.B.Geo).P), ApplyPlacement(rel0, ((AxisGeo)m.B.Geo).P)), dl);
                return Cat(conc, new[] { (travel - ((m.Reverse == true ? -1 : 1) * m.Value * turn) / (2 * Math.PI)) / L });
            }
            case "width":
            {
                if (ga2 is null || gb2 is null || ga is not PlaneGeo p1 || gb is not PlaneGeo p2 || ga2 is not PlaneGeo p3 || gb2 is not PlaneGeo p4) return null;
                // The tab's mid plane on the groove's: parallel, and centred.
                Vec3 Mid(Vec3 p, Vec3 q) => Vec.Scale(Vec.Add(p, q), 0.5);
                return Cat(Arr(Vec.Cross(p1.N, p2.N)), new[] { Vec.Dot(Vec.Sub(Mid(p2.O, p4.O), Mid(p1.O, p3.O)), p1.N) / L });
            }
            case "slider":
            {
                if (m.Rel is null) return null;
                var rel = RelativePlacement(c.Pa, c.Pb);
                double[] rows;
                Vec3 dir;
                if (ga2 is null || gb2 is null)
                {
                    // Axes or straight edges: on one line, and no turn about it from where it was added.
                    if (!IsAxisLike(ga) || !IsAxisLike(gb) || !IsAxisLike(m.A.Geo)) return null;
                    dir = Vec.Normalize(DirOf(m.A.Geo)!.Value);
                    var da = Vec.Normalize(DirOf(ga)!.Value);
                    var db = Vec.Normalize(DirOf(gb)!.Value);
                    rows = Cat(m.Aligned ? Arr(Vec.Sub(da, db)) : Arr(Vec.Add(da, db)), Arr(Vec.Scale(Vec.Cross(Vec.Sub(PointOf(gb)!.Value, PointOf(ga)!.Value), da), 1 / L)), new[] { TurnAbout(rel.Q, SliderStart(m, dir), dir) });
                }
                else
                {
                    // Two pairs of faces flush: they slide along the line where the faces meet.
                    var p1 = Equations("coincident", ga, gb, o, null, null);
                    var p2 = Equations("coincident", ga2, gb2, o with { Aligned = m.Aligned2 ?? false }, null, null);
                    if (p1 is null || p2 is null || m.A.Geo is not PlaneGeo mag || m.A2?.Geo is not PlaneGeo ma2) return null;
                    dir = Vec.Normalize(Vec.Cross(mag.N, ma2.N));
                    rows = Cat(p1, p2);
                }
                if (m.Limit is null) return rows;
                var lim = m.Limit.Value;
                return Cat(rows, c.Ineq || lim.Min == lim.Max ? new[] { Outside(SliderTravel(m, rel, dir), lim.Min, lim.Max) / L } : Array.Empty<double>());
            }
            case "cam":
            {
                if (m.A.Geo is not ProfileGeo prof) return null;
                // The follower in the cam's coordinates, then in its profile's plane.
                var qi = new Quat(-c.Pa.Q.X, -c.Pa.Q.Y, -c.Pa.Q.Z, c.Pa.Q.W);
                Vec3 Local(Vec3 p) => Vec.QRotate(qi, Vec.Sub(p, c.Pa.P));
                Vec2 In2(Vec3 p) { var w = Vec.Sub(Local(p), prof.O); return new Vec2(Vec.Dot(w, prof.U), Vec.Dot(w, prof.V)); }
                if (gb is PointGeo gp) return new[] { ProfileDistance(prof, In2(gp.P)) / L };
                if (gb is SphereGeo gs) return new[] { (ProfileDistance(prof, In2(gs.C)) - gs.R) / L };
                if (gb is AxisGeo gax) return new[] { (ProfileDistance(prof, In2(gax.P)) - gax.R) / L };
                if (gb is PlaneGeo gpl)
                {
                    // A flat face touches the cam where the cam reaches furthest toward it (the cam on its outer side).
                    var n = Vec.QRotate(qi, Vec.Scale(gpl.N, m.Flip ? -1 : 1));
                    var n2 = new Vec2(Vec.Dot(n, prof.U), Vec.Dot(n, prof.V));
                    var nl = Math.Sqrt(n2.X * n2.X + n2.Y * n2.Y);
                    if (nl < 1e-9) return null;
                    var u2 = new Vec2(n2.X / nl, n2.Y / nl);
                    var o2 = In2(gpl.O);
                    return new[] { (-ProfileSupport(prof, new Vec2(-u2.X, -u2.Y)) - (o2.X * u2.X + o2.Y * u2.Y)) / L };
                }
                return null;
            }
            case "universal":
            {
                if (m.Rel is null || !IsAxisLike(ga) || !IsAxisLike(gb) || m.A.Body is null || m.B.Body is null) return null;
                var y = Yokes(m);
                if (y is null) return null;
                // The cross piece holds the two yokes square to each other.
                var rows = new[] { Vec.Dot(Vec.QRotate(c.Pa.Q, y.Value.A), Vec.QRotate(c.Pb.Q, y.Value.B)) };
                if (m.By != "point") return rows;
                // The axes meet at the joint point, `value` along a's axis.
                var j = ApplyPlacement(c.Pa, Vec.Add(PointOf(m.A.Geo)!.Value, Vec.Scale(Vec.Normalize(DirOf(m.A.Geo)!.Value), m.Value)));
                return Cat(rows, Arr(Vec.Scale(Vec.Cross(Vec.Sub(j, PointOf(gb)!.Value), Vec.Normalize(DirOf(gb)!.Value)), 1 / L)));
            }
            case "slot":
            {
                if (ga2 is null || !IsAxisLike(ga) || !IsAxisLike(ga2)) return null;
                var da = Vec.Normalize(DirOf(ga)!.Value);
                var p1 = PointOf(ga)!.Value;
                var w = Vec.Sub(PointOf(ga2)!.Value, p1);
                var along = Vec.Sub(w, Vec.Scale(da, Vec.Dot(w, da)));
                var length = Vec.Len(along);
                var pb = PointOf(gb);
                if (length < 1e-9 || pb is null) return null;
                var u = Vec.Scale(along, 1 / length);
                var ns = Vec.Cross(da, u);
                var off = Vec.Sub(pb.Value, p1);
                // An axis (a pin) stays parallel to the slot's ends; it, or a point, stays on the plane through them, between the ends.
                var par = gb is AxisGeo or LineGeo ? Arr(Vec.Cross(da, Vec.Normalize(DirOf(gb)!.Value))) : Array.Empty<double>();
                var list = new List<double>(par) { Vec.Dot(off, ns) / L };
                if (c.Ineq) list.Add(Outside(Vec.Dot(off, u), 0, length) / L);
                return list.ToArray();
            }
        }
        return null;
    }

    private static Vec3 PlaceGeoDir(Geo g, Placement pl) => Vec.Normalize(Vec.QRotate(pl.Q, DirOf(g) ?? new Vec3(0, 0, 1)));

    /// <summary>A slider's travel (mm) from where it was added: b's entity along the slide, in a's coordinates.</summary>
    private static double SliderTravel(SolverMate m, Placement rel, Vec3 dir)
    {
        var p = PointOf(m.B.Geo) ?? Vec3.Zero;
        return Vec.Dot(Vec.Sub(ApplyPlacement(rel, p), ApplyPlacement(m.Rel!, p)), dir);
    }

    /// <summary>
    /// Where b was in a's frame (its orientation) when a slider on straight edges
    /// was added, turned over (half a turn across b's edge) when the slider's
    /// alignment is the other way from the edges' there: its turn about the
    /// slide is measured from that.
    /// </summary>
    private static Quat SliderStart(SolverMate m, Vec3 dir)
    {
        var q = m.Rel!.Q;
        var db = Vec.Normalize(DirOf(m.B.Geo)!.Value);
        if ((Vec.Dot(dir, Vec.QRotate(q, db)) >= 0) == m.Aligned) return q;
        var e = Vec.Perpendicular(db);
        return Vec.QMul(q, new Quat(e.X, e.Y, e.Z, 0));
    }

    /// <summary>The direction a slider slides, in a's coordinates.</summary>
    public static Vec3? SliderDirection(SolverMate m)
    {
        if (m.A2?.Geo is PlaneGeo p2 && m.A.Geo is PlaneGeo p1)
        {
            var d = Vec.Cross(p1.N, p2.N);
            return Vec.Len(d) > 1e-9 ? Vec.Normalize(d) : null;
        }
        var d0 = DirOf(m.A.Geo);
        return d0 is not null ? Vec.Normalize(d0.Value) : null;
    }

    /// <summary>The yokes of a universal joint, each in its shaft's coordinates.</summary>
    private static (Vec3 A, Vec3 B)? Yokes(SolverMate m)
    {
        var da = DirOf(m.A.Geo);
        var db = DirOf(m.B.Geo);
        if (da is null || db is null || m.Rel is null) return null;
        var a = Vec.Normalize(da.Value);
        var bInA = Vec.Normalize(Vec.QRotate(m.Rel.Q, db.Value));
        var off = Vec.Sub(bInA, Vec.Scale(a, Vec.Dot(bInA, a)));
        var ya = Vec.Len(off) > 1e-9 ? Vec.Normalize(off) : Vec.Perpendicular(a);
        var yb = Vec.Normalize(Vec.Cross(bInA, ya));
        return (ya, Vec.QRotate(new Quat(-m.Rel.Q.X, -m.Rel.Q.Y, -m.Rel.Q.Z, m.Rel.Q.W), yb));
    }

    // ---------- cam profiles ----------

    /// <summary>
    /// A cam's profile from its round faces (arcs about axes along d) and the
    /// corners of its other faces (points), all in the cam's coordinates.
    /// </summary>
    public static ProfileGeo CamProfile(Vec3 d0, IReadOnlyList<ProfileArc> arcs, IReadOnlyList<Vec3> points)
    {
        var d = Vec.Normalize(d0);
        var u = Vec.Perpendicular(d);
        var v = Vec.Cross(d, u);
        var o = arcs.Count > 0 ? arcs[0].C : points.Count > 0 ? points[0] : Vec3.Zero;
        Vec2 In2(Vec3 p) { var w = Vec.Sub(p, o); return new Vec2(Vec.Dot(w, u), Vec.Dot(w, v)); }
        var whole = arcs.Where(a => a.Ends is null).ToList();
        if (arcs.Count == 1 && whole.Count == 1)
        {
            var c = In2(whole[0].C);
            var r = whole[0].R;
            // Corners of other faces on the circle (its caps' edges, say) change nothing.
            if (points.All(p =>
            {
                var q = In2(p);
                var dx = q.X - c.X;
                var dy = q.Y - c.Y;
                return Math.Abs(Math.Sqrt(dx * dx + dy * dy) - r) < 1e-6 * Math.Max(1, r);
            }))
                return new ProfileGeo { O = o, D = d, U = u, V = v, Circle = new ProfileCircle(c, r), Hull = Array.Empty<Vec2>(), Arcs = Array.Empty<ProfileExactArc>(), Concave = 0 };
        }
        var pts = points.Select(In2).ToList();
        var exact = new List<ProfileExactArc>();
        foreach (var a in arcs)
        {
            var c = In2(a.C);
            double Ang(Vec3 p) { var q = In2(p); return Math.Atan2(q.Y - c.Y, q.X - c.X); }
            double a0 = 0, sweep = 2 * Math.PI;
            if (a.Ends is not null)
            {
                // From one end through the middle point to the other.
                a0 = Ang(a.Ends[0]);
                var am = Ang(a.Ends[2]);
                var a1 = Ang(a.Ends[1]);
                double Ccw(double x) { var m = 2 * Math.PI; return ((x - a0) % m + m) % m; }
                sweep = Ccw(am) <= Ccw(a1) ? Ccw(a1) : Ccw(a1) - 2 * Math.PI;
            }
            exact.Add(new ProfileExactArc(c, a.R, sweep >= 0 ? a0 : a0 + sweep, Math.Abs(sweep)));
            var n = Math.Max(8, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 180)));
            for (var k = 0; k <= n; k++)
            {
                var t = a0 + sweep * k / n;
                pts.Add(new Vec2(c.X + a.R * Math.Cos(t), c.Y + a.R * Math.Sin(t)));
            }
        }
        var hull = ConvexHull(pts);
        double concave = 0;
        foreach (var p in pts) concave = Math.Max(concave, -PolygonDistance(hull, p));
        return new ProfileGeo { O = o, D = d, U = u, V = v, Circle = null, Hull = hull, Arcs = exact.ToArray(), Concave = concave };
    }

    /// <summary>Whether the direction of w lies on an arc (counter-clockwise from a0 by span).</summary>
    private static bool OnArc(ProfileExactArc a, Vec2 w) => (((Math.Atan2(w.Y, w.X) - a.A0) % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI) <= a.Span + 1e-12;

    /// <summary>Counter-clockwise convex hull (monotone chain).</summary>
    private static Vec2[] ConvexHull(List<Vec2> pts)
    {
        var p = pts.OrderBy(q => q.X).ThenBy(q => q.Y).ToArray();
        if (p.Length < 3) return p;
        double Turn(Vec2 o, Vec2 a, Vec2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var lower = new List<Vec2>();
        var upper = new List<Vec2>();
        foreach (var x in p)
        {
            while (lower.Count >= 2 && Turn(lower[^2], lower[^1], x) <= 1e-12) lower.RemoveAt(lower.Count - 1);
            lower.Add(x);
        }
        for (var i = p.Length - 1; i >= 0; i--)
        {
            var x = p[i];
            while (upper.Count >= 2 && Turn(upper[^2], upper[^1], x) <= 1e-12) upper.RemoveAt(upper.Count - 1);
            upper.Add(x);
        }
        return lower.Take(lower.Count - 1).Concat(upper.Take(upper.Count - 1)).ToArray();
    }

    /// <summary>Signed distance from a point to a convex polygon (negative inside).</summary>
    private static double PolygonDistance(Vec2[] h, Vec2 x)
    {
        var inside = true;
        var best = double.PositiveInfinity;
        var depth = double.PositiveInfinity;
        for (var i = 0; i < h.Length; i++)
        {
            var a = h[i];
            var b = h[(i + 1) % h.Length];
            var ex = b.X - a.X;
            var ey = b.Y - a.Y;
            var l2 = ex * ex + ey * ey;
            if (l2 == 0) l2 = 1;
            var wx = x.X - a.X;
            var wy = x.Y - a.Y;
            var side = (ex * wy - ey * wx) / Math.Sqrt(l2);
            if (side < 0) inside = false;
            depth = Math.Min(depth, side);
            var t = Math.Max(0, Math.Min(1, (wx * ex + wy * ey) / l2));
            var dx = wx - t * ex;
            var dy = wy - t * ey;
            best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy));
        }
        return inside ? -depth : best;
    }

    /// <summary>Signed distance from a point in the profile's plane to its outline.</summary>
    public static double ProfileDistance(ProfileGeo p, Vec2 x)
    {
        if (p.Circle is not null)
        {
            var dx = x.X - p.Circle.C.X;
            var dy = x.Y - p.Circle.C.Y;
            return Math.Sqrt(dx * dx + dy * dy) - p.Circle.R;
        }
        var poly = PolygonDistance(p.Hull, x);
        // The arcs a point faces give its exact distance; the polygon's chords lie a little inside them.
        var outD = double.PositiveInfinity;
        var inside = double.NegativeInfinity;
        foreach (var a in p.Arcs)
        {
            var w = new Vec2(x.X - a.C.X, x.Y - a.C.Y);
            if (!OnArc(a, w)) continue;
            var d = Math.Sqrt(w.X * w.X + w.Y * w.Y) - a.R;
            outD = Math.Min(outD, d);
            inside = Math.Max(inside, d);
        }
        // Outside (or between a chord and its arc): the nearest of the edges and arcs, none nearer than the outline.
        if (poly >= 0) return Math.Min(poly, outD);
        // Inside, near an arc (no deeper than the sag of its chords, 1° apart): the arc's.
        var maxR = p.Arcs.Length > 0 ? p.Arcs.Max(a => a.R) : 1;
        return inside >= poly - 4e-5 * Math.Max(1, maxR) ? inside : poly;
    }

    /// <summary>How far the outline reaches along a unit direction (its support function).</summary>
    public static double ProfileSupport(ProfileGeo p, Vec2 u)
    {
        if (p.Circle is not null) return p.Circle.C.X * u.X + p.Circle.C.Y * u.Y + p.Circle.R;
        var best = double.NegativeInfinity;
        foreach (var q in p.Hull) best = Math.Max(best, q.X * u.X + q.Y * u.Y);
        foreach (var a in p.Arcs)
            if (OnArc(a, u)) best = Math.Max(best, a.C.X * u.X + a.C.Y * u.Y + a.R);
        return best;
    }

    private static double JsRound(double x) => Math.Floor(x + 0.5);
    private static string Fmt(double v) => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>Why the entities (and values) of a mechanical mate do not make one, or null when they do.</summary>
    public static string? MechanicalProblem(SolverMate m)
    {
        var a = m.A;
        var b = m.B;
        var a2 = m.A2;
        var b2 = m.B2;
        bool Axis(SolverEntity? e) => e is not null && (e.Geo is AxisGeo or LineGeo);
        bool Round(SolverEntity? e) => e is not null && e.Geo is AxisGeo;
        bool Plane(SolverEntity? e) => e is not null && e.Geo is PlaneGeo;
        bool Parallel(SolverEntity x, SolverEntity y) => x.Body == y.Body && Math.Abs(Vec.Dot(Vec.Normalize(DirOf(x.Geo)!.Value), Vec.Normalize(DirOf(y.Geo)!.Value))) > 0.9999;
        switch (m.Type)
        {
            case "slider":
                if (a.Body is null && b.Body is null) return "A slider needs a component";
                if (m.Rel is null) return "The slider has no stored position";
                if (a2 is not null || b2 is not null)
                {
                    if (!Plane(a) || !Plane(a2) || !Plane(b) || !Plane(b2)) return "A slider needs a straight edge or axis on each component, or two planar faces on each";
                    if (a2!.Body != a.Body || b2!.Body != b.Body) return "Each component's two faces must be faces of that component";
                    if (Math.Abs(Vec.Dot(Vec.Normalize(DirOf(a.Geo)!.Value), Vec.Normalize(DirOf(a2!.Geo)!.Value))) > 0.999) return "The two faces on each component must not be parallel (the slider moves along the line where they meet)";
                }
                else if (!Axis(a) || !Axis(b)) return "A slider needs a straight edge or axis on each component, or two planar faces on each";
                return m.Limit is not null && !(m.Limit.Value.Min <= m.Limit.Value.Max) ? "The smallest travel must not be more than the largest" : null;
            case "cam":
            {
                if (a.Geo is not ProfileGeo prof) return "A cam mate needs the faces of the cam's profile and a follower";
                if (a.Body is null || a.Body == b.Body) return "The cam and the follower must be different components";
                if (b.Geo.Kind is not ("point" or "sphere" or "axis" or "plane")) return "The follower must be a vertex, a round face or edge (a roller) or a planar face";
                var size = prof.Circle is not null ? prof.Circle.R : prof.Hull.Length > 0 ? Math.Max(1, prof.Hull.Max(q => Math.Sqrt(q.X * q.X + q.Y * q.Y))) : 1;
                if (prof.Concave > 1e-6 * Math.Max(1, size))
                {
                    var deep = JsRound(prof.Concave * 1000) / 1000;
                    return "The cam's profile has a hollow " + Fmt(deep) + " mm deep: a follower cannot stay in contact there. Cam mates follow convex profiles (an eccentric, lobes and flats).";
                }
                return b.Geo is PlaneGeo bp && Math.Abs(Vec.Dot(Vec.Normalize(bp.N), prof.D)) > 0.999 ? "The flat follower face must face the cam across its axis, not along it" : null;
            }
            case "universal":
            {
                if (!Axis(a) || !Axis(b) || a.Body is null || b.Body is null) return "A universal joint needs a round face or edge (or an axis) on each of two shafts";
                if (m.Rel is null) return "The universal joint has no stored position";
                // Square to each other the yokes cannot both cross the shafts' plane: such a joint cannot turn.
                var dU = Math.Abs(Vec.Dot(Vec.Normalize(DirOf(a.Geo)!.Value), Vec.Normalize(Vec.QRotate(m.Rel.Q, DirOf(b.Geo)!.Value))));
                return dU < 1e-3 ? "The shafts of a universal joint must not be at 90" + (char)0xB0 + " to each other (it cannot turn there)" : null;
            }
            case "hinge":
                if (!Round(a) || !Round(b) || !Plane(a2) || !Plane(b2)) return "A hinge needs two round faces or edges (the pin and its hole) and two planar faces that touch";
                if (a2!.Body != a.Body || b2!.Body != b.Body) return "Each planar face of a hinge must be on the component of the round entity selected with it";
                if (m.Limit is not null && !(m.Limit.Value.Min <= m.Limit.Value.Max)) return "The smallest angle must not be more than the largest";
                return null;
            case "gear":
                if (!Axis(a) || !Axis(b) || a.Body is null || b.Body is null) return "A gear mate needs a round face or edge (or an axis) on each of two components";
                return m.Value > 0 && (m.Value2 ?? 0) > 0 ? null : "The gear values must be more than zero";
            case "rackPinion":
                if (!Round(a) || b.Geo.Kind != "line" || b.Body is null) return "A rack and pinion mate needs a straight edge of the rack and a round face or edge of the pinion";
                return m.Value > 0 ? null : "The pitch diameter (or travel per turn) must be more than zero";
            case "screw":
                if (!Round(a) || !Round(b) || a.Body is null || b.Body is null) return "A screw mate needs a round face or edge on each of two components";
                return m.Value != 0 && !double.IsNaN(m.Value) ? null : "The pitch must not be zero";
            case "width":
                if (!Plane(a) || !Plane(a2) || !Plane(b) || !Plane(b2)) return "A width mate needs two planar faces of the groove and two of the tab";
                if (!Parallel(a, a2!) || !Parallel(b, b2!)) return "The two groove faces (and the two tab faces) must be parallel faces of one component";
                return a.Body == b.Body ? "The groove and the tab must be on different components" : null;
            case "slot":
                if (!Round(a) || !Round(a2)) return "A slot mate needs the two round ends of the slot and a pin (a round face or edge, an axis or a point)";
                if (!Parallel(a, a2!)) return "The two ends must be on the same component, and parallel";
                if (Vec.Len(Vec.Cross(Vec.Sub(PointOf(a2!.Geo)!.Value, PointOf(a.Geo)!.Value), Vec.Normalize(DirOf(a.Geo)!.Value))) < 1e-6) return "Select the two ends of the slot (they are the same axis)";
                if (b.Geo is PlaneGeo or BodyGeo) return "The pin must be a round face or edge, a straight edge or a point";
                return a.Body == b.Body ? "The pin and the slot must be on different components" : null;
        }
        return null;
    }

    /// <summary>
    /// What a mate measures where the components are (a result of a motion
    /// study): the distance or angle between its entities, a hinge's turn, a
    /// pin's travel along its slot; null for the others.
    /// </summary>
    public static (double Value, string Kind)? MateMeasure(SolverMate m, IReadOnlyDictionary<string, Placement> pl, double L = 100)
    {
        Placement? At(SolverEntity? e) => e?.Body is not null && pl.TryGetValue(e.Body, out var p) ? p : null;
        var ga = PlaceGeo(m.A.Geo, At(m.A));
        var gb = PlaceGeo(m.B.Geo, At(m.B));
        if (m.Type == "distance")
        {
            var d = DistanceParts(ga, gb, new EqOpts(m.Aligned, m.Value, m.Flip, L));
            return d is null ? null : (d.Value.D, "length");
        }
        if (m.Type == "angle")
        {
            var a = AngleOf(ga, gb, m.Aligned);
            return a is null ? null : (a.Value, "angle");
        }
        if (m.Type == "hinge")
        {
            var pa = At(m.A) ?? IDENT;
            var pb = At(m.B) ?? IDENT;
            var rel = m.Rel;
            if (rel is null || m.A.Geo is not AxisGeo ax) return null;
            return (TurnAbout(RelativePlacement(pa, pb).Q, rel.Q, Vec.Normalize(ax.D)) * 180 / Math.PI, "angle");
        }
        if (m.Type == "slider" && m.Rel is not null)
        {
            var dir = SliderDirection(m);
            return dir is null ? null : (SliderTravel(m, RelativePlacement(At(m.A) ?? IDENT, At(m.B) ?? IDENT), dir.Value), "length");
        }
        if (m.Type == "slot" && m.A2 is not null)
        {
            var ga2 = PlaceGeo(m.A2.Geo, At(m.A2));
            var da = DirOf(ga);
            var p1 = PointOf(ga);
            var p2 = PointOf(ga2);
            var pb = PointOf(gb);
            if (da is null || p1 is null || p2 is null || pb is null) return null;
            var d = Vec.Normalize(da.Value);
            var w = Vec.Sub(p2.Value, p1.Value);
            var along = Vec.Sub(w, Vec.Scale(d, Vec.Dot(w, d)));
            return Vec.Len(along) > 1e-9 ? (Vec.Dot(Vec.Sub(pb.Value, p1.Value), Vec.Normalize(along)), "length") : null;
        }
        return null;
    }
}

public sealed class MateSolver
{
    public IReadOnlyList<SolverBody> Bodies { get; }
    public IReadOnlyList<SolverMate> Mates { get; }

    public MateSolver(IReadOnlyList<SolverBody> bodies, IReadOnlyList<SolverMate> mates)
    {
        Bodies = bodies;
        Mates = mates;
    }

    private sealed class SolverSystem
    {
        public List<string> Vars { get; init; } = new();
        public Dictionary<string, int> Index { get; init; } = new();
        public Dictionary<string, SolverBody> Bodies { get; init; } = new();
        public Dictionary<string, Vec3> Centers { get; init; } = new();
    }

    private sealed class TurnStore
    {
        private readonly ConditionalWeakTable<Dictionary<string, Placement>, Dictionary<string, Vec3>> _t = new();
        public void Set(Dictionary<string, Placement> pl, Dictionary<string, Vec3> turns) => _t.AddOrUpdate(pl, turns);
        public Dictionary<string, Vec3>? Get(Dictionary<string, Placement> pl) => _t.TryGetValue(pl, out var v) ? v : null;
    }

    private sealed class Group
    {
        public List<SolverBody> Bodies { get; } = new();
        public List<SolverMate> Mates { get; } = new();
    }

    private static Placement PlacementWith(Placement @base, Vec3 center, double[] x, int o, double L)
    {
        var w = new Vec3(x[o + 3], x[o + 4], x[o + 5]);
        var dq = AssemblySolver.RotVecQuat(w);
        // Turn about the component's centre (in the assembly), then move.
        var c = AssemblySolver.ApplyPlacement(@base, center);
        var p = Vec.Add(Vec.Add(Vec.QRotate(dq, Vec.Sub(@base.P, c)), c), new Vec3(x[o] * L, x[o + 1] * L, x[o + 2] * L));
        return new Placement { P = p, Q = Vec.QNormalize(Vec.QMul(dq, @base.Q)) };
    }

    /// <summary>Placements with all mates (and the drag goal) satisfied as far as possible.</summary>
    public SolveResult Solve(SolveOptions? opts = null, IReadOnlyList<SolverMate>? mates = null, IReadOnlyDictionary<string, Placement>? start = null)
    {
        opts ??= new SolveOptions();
        mates ??= Mates;
        var L = opts.Scale is > 0 ? opts.Scale.Value : 100;
        var bodies = new Dictionary<string, SolverBody>();
        foreach (var b in Bodies)
        {
            var pl = start is not null && start.TryGetValue(b.Id, out var sp) ? sp : b.Placement;
            bodies[b.Id] = b.WithPlacement(pl);
        }
        var involved = new List<string>();
        var involvedSet = new HashSet<string>();
        void Involve(string id) { if (involvedSet.Add(id)) involved.Add(id); }
        foreach (var m in mates) foreach (var id in AssemblySolver.MateBodies(m)) Involve(id);
        if (opts.Drag is not null) Involve(opts.Drag.Body);
        var drives = opts.Drives ?? Array.Empty<Drive>();
        foreach (var d in drives) foreach (var id in Drives.Bodies(d)) Involve(id);
        var vars = involved.Where(id => bodies.ContainsKey(id) && !bodies[id].Fixed).ToList();
        var index = new Dictionary<string, int>();
        for (var i = 0; i < vars.Count; i++) index[vars[i]] = i;
        var centers = new Dictionary<string, Vec3>();
        foreach (var id in vars) centers[id] = bodies[id].Center ?? Vec3.Zero;
        var sys = new SolverSystem { Vars = vars, Index = index, Bodies = bodies, Centers = centers };
        var placements = new Dictionary<string, Placement>();
        foreach (var kv in bodies) placements[kv.Key] = kv.Value.Placement;
        // Where the components start: what gear, rack and pinion and screw mates, and motors, measure motion from.
        var @ref = placements;
        var weights = vars.Select(id => Math.Sqrt(Math.Max(1e-6, opts.Weight?.Invoke(id) ?? 1))).ToArray();
        var n = vars.Count * 6;
        var residuals = new Dictionary<string, double>();
        // Gear, rack and pinion and screw mates read the components' turns from the variables (see MateResidual).
        var coupled = mates.Any(AssemblySolver.IsCoupling);
        var turnsOf = coupled ? new TurnStore() : null;
        double EvalMates(Dictionary<string, Placement> pl)
        {
            residuals.Clear();
            double worst = 0;
            foreach (var m in mates)
            {
                var r = MateResidual(m, pl, L, @ref, true, turnsOf?.Get(pl));
                var v = r is null ? double.PositiveInfinity : r.Length == 0 ? 0 : Math.Max(0, r.Max(Math.Abs));
                residuals[m.Id] = v;
                worst = Math.Max(worst, v);
            }
            return worst;
        }
        // A component no mate holds is carried by a move drag without turning, as if picked up.
        var drag = opts.Drag;
        if (drag is MoveDragGoal && sys.Index.ContainsKey(drag.Body) && drives.Count == 0 && !mates.Any(m => AssemblySolver.MateBodies(m).Contains(drag.Body)))
        {
            var pl = placements[drag.Body];
            var moved = new Dictionary<string, Placement>(placements)
            {
                [drag.Body] = new Placement { P = Vec.Add(pl.P, Vec.Sub(((MoveDragGoal)drag).Target, AssemblySolver.ApplyPlacement(pl, ((MoveDragGoal)drag).Local))), Q = pl.Q },
            };
            return Solve(opts with { Drag = null }, mates, moved);
        }
        double DriveWorst(Dictionary<string, Placement> pl)
        {
            var arr = DriveResidual(drives, pl, @ref, L);
            return arr.Length == 0 ? 0 : Math.Max(0, arr.Max(Math.Abs));
        }
        if (n == 0)
        {
            var worst0 = EvalMates(placements);
            var dw0 = DriveWorst(placements);
            return new SolveResult { Placements = placements, Ok = worst0 < AssemblySolver.CONFLICT_TOL && dw0 < AssemblySolver.CONFLICT_TOL, Residuals = residuals, Iterations = 0, DriveResidual = dw0 };
        }
        // While a move drag pulls, turning costs more than sliding: a component
        // its mates let slide follows the cursor without spinning, and one they
        // only let turn (a lid on a hinge) still turns.
        double[] VarWeights(bool withDrag)
        {
            var list = new List<double>(n);
            for (var i = 0; i < vars.Count; i++)
                for (var j = 0; j < 6; j++)
                    list.Add(weights[i] * (withDrag && drag?.Kind == "move" && j >= 3 ? AssemblySolver.DRAG_TURN_RESISTANCE : 1));
            return list.ToArray();
        }
        var x = new double[n];
        Dictionary<string, Placement> At(double[] xv)
        {
            var outMap = new Dictionary<string, Placement>(placements);
            for (var i = 0; i < vars.Count; i++)
            {
                var id = vars[i];
                outMap[id] = PlacementWith(bodies[id].Placement, sys.Centers[id], xv, i * 6, L);
            }
            turnsOf?.Set(outMap, TurnsAt(vars, xv));
            return outMap;
        }
        const double dragWeight = 0.05;
        double[] Rows(Dictionary<string, Placement> pl, bool withDrag)
        {
            var outRows = new List<double>();
            var turns = turnsOf?.Get(pl);
            foreach (var m in mates) outRows.AddRange(MateResidual(m, pl, L, @ref, true, turns) ?? Array.Empty<double>());
            if (drives.Count > 0) outRows.AddRange(DriveResidual(drives, pl, @ref, L));
            if (withDrag && opts.Drag is not null) outRows.AddRange(DragResidual(opts.Drag, pl, L).Select(v => v * dragWeight));
            return outRows.ToArray();
        }
        var maxIter = opts.MaxIter ?? 60;
        var iterations = 0;
        void Run(bool withDrag, int iters)
        {
            var vw = VarWeights(withDrag);
            var lambda = 1e-6;
            var r = Rows(At(x), withDrag);
            var cost = SumSq(r);
            var perturbations = 0;
            for (var it = 0; it < iters; it++)
            {
                iterations++;
                var mateCost = withDrag ? SumSq(Rows(At(x), false)) : cost;
                if (!withDrag && Math.Sqrt(mateCost) < AssemblySolver.TOL) break;
                var J = Jacobian(x, sys, placements, mates, withDrag ? opts.Drag : null, dragWeight, r.Length, n, vw, L, drives, coupled);
                var g = new double[n];
                var A = new double[n][];
                for (var i = 0; i < n; i++) A[i] = new double[n];
                for (var i = 0; i < r.Length; i++)
                {
                    var Ji = J[i];
                    for (var p = 0; p < n; p++)
                    {
                        var v = Ji[p];
                        if (v == 0) continue;
                        g[p] += v * r[i];
                        var Ap = A[p];
                        for (var q = p; q < n; q++) Ap[q] += v * Ji[q];
                    }
                }
                for (var p = 0; p < n; p++) for (var q = 0; q < p; q++) A[p][q] = A[q][p];
                var improved = false;
                var step = Array.Empty<double>();
                for (var tries = 0; tries < 12; tries++)
                {
                    var M = new double[n][];
                    for (var p = 0; p < n; p++)
                    {
                        M[p] = new double[n];
                        for (var q = 0; q < n; q++) M[p][q] = A[p][q] + (p == q ? lambda : 0);
                    }
                    var d = CholeskySolve(M, g.Select(v => -v).ToArray());
                    if (d is null) { lambda *= 10; continue; }
                    step = d.Select((v, i) => v / vw[i]).ToArray();
                    var xn = x.Select((v, i) => v + step[i]).ToArray();
                    var rn = Rows(At(xn), withDrag);
                    var cn = SumSq(rn);
                    if (cn < cost)
                    {
                        x = xn; r = rn; cost = cn;
                        lambda = Math.Max(1e-12, lambda / 4);
                        improved = true;
                        break;
                    }
                    lambda *= 6;
                }
                var stepSize = step.Length == 0 ? 0 : Math.Max(0, step.Max(Math.Abs));
                if (!improved || stepSize < 1e-13)
                {
                    // Stuck where the gradient vanishes (a face turned exactly the
                    // wrong way for its alignment): give the bodies a turn and go on.
                    if (!withDrag && Math.Sqrt(cost) > AssemblySolver.CONFLICT_TOL && perturbations < 3)
                    {
                        perturbations++;
                        var pert = new[] { 0.7, -0.5, 0.3 };
                        x = x.Select((v, i) => i % 6 >= 3 ? v + pert[i % 3] * (perturbations % 2 == 1 ? 1 : -1) : v).ToArray();
                        r = Rows(At(x), withDrag);
                        cost = SumSq(r);
                        lambda = 1e-3;
                        continue;
                    }
                    break;
                }
                if (withDrag && stepSize < 1e-9) break;
            }
        }
        if (opts.Drag is not null)
        {
            Run(true, Math.Min(maxIter, 30));
            // Then exactly onto the mates, moving as little as possible.
            Run(false, maxIter);
        }
        else Run(false, maxIter);
        var final = At(x);
        var worst = EvalMates(final);
        var dw = DriveWorst(final);
        return new SolveResult { Placements = final, Ok = worst < AssemblySolver.CONFLICT_TOL && dw < AssemblySolver.CONFLICT_TOL, Residuals = residuals, Iterations = iterations, DriveResidual = dw };
    }

    /// <summary>
    /// Jacobian of the residual rows (mates, then the drag goal) by central
    /// differences: each mate depends on the variables of its two components only.
    /// Columns are divided by the variables' weights (vw, one per variable).
    /// </summary>
    private double[][] Jacobian(double[] x, SolverSystem sys, Dictionary<string, Placement> @base, IReadOnlyList<SolverMate> mates, DragGoal? drag, double dragWeight, int m, int n, double[] vw, double L, IReadOnlyList<Drive>? drives = null, bool coupled = false)
    {
        var J = new double[m][];
        for (var i = 0; i < m; i++) J[i] = new double[n];
        const double h = 1e-6;
        var current = new Dictionary<string, Placement>(@base);
        for (var i = 0; i < sys.Vars.Count; i++)
        {
            var id = sys.Vars[i];
            current[id] = PlacementWith(sys.Bodies[id].Placement, sys.Centers[id], x, i * 6, L);
        }
        // One component moved at a time, in one map put back after each.
        var work = new Dictionary<string, Placement>(current);
        var turns = coupled ? TurnsAt(sys.Vars, x) : null;
        Dictionary<string, Placement> Perturbed(string id, int j, double d)
        {
            var i = sys.Index[id];
            var xv = new double[6];
            for (var k = 0; k < 6; k++) xv[k] = x[i * 6 + k];
            xv[j] += d;
            work[id] = PlacementWith(sys.Bodies[id].Placement, sys.Centers[id], xv, 0, L);
            if (turns is not null) turns[id] = new Vec3(xv[3], xv[4], xv[5]);
            return work;
        }
        void Block(int row, IEnumerable<string?> bodies, Func<Dictionary<string, Placement>, double[]> f)
        {
            foreach (var id in new HashSet<string?>(bodies))
            {
                if (id is null || !sys.Index.ContainsKey(id)) continue;
                var k = sys.Index[id] * 6;
                for (var j = 0; j < 6; j++)
                {
                    var rp = f(Perturbed(id, j, h));
                    var rm = f(Perturbed(id, j, -h));
                    for (var i = 0; i < rp.Length; i++) J[row + i][k + j] = (rp[i] - rm[i]) / (2 * h) / vw[k + j];
                }
                work[id] = current[id];
                if (turns is not null) turns[id] = new Vec3(x[k + 3], x[k + 4], x[k + 5]);
            }
        }
        var rowIdx = 0;
        foreach (var mt in mates)
        {
            var mtLocal = mt;
            double[] F(Dictionary<string, Placement> pl) => MateResidual(mtLocal, pl, L, @base, true, turns) ?? Array.Empty<double>();
            var len0 = F(current).Length;
            Block(rowIdx, AssemblySolver.MateBodies(mt), F);
            rowIdx += len0;
        }
        if (drives is not null)
        {
            foreach (var d in drives)
            {
                var dl = d;
                Block(rowIdx, Drives.Bodies(d), pl => DriveResidual(new[] { dl }, pl, @base, L));
                rowIdx++;
            }
        }
        if (drag is not null)
        {
            var dragL = drag;
            Block(rowIdx, new[] { dragL.Body }, pl => DragResidual(dragL, pl, L).Select(v => v * dragWeight).ToArray());
        }
        return J;
    }

    /// <summary>
    /// A mate's residuals with the components where pl puts them; null when
    /// it cannot be formed. ref: where the components started (what coupling
    /// mates measure motion from). ineq: with the rows of limits (left out of
    /// the rank analysis: a limit takes no freedom away). turns: how far each
    /// moving component turned from ref (a rotation vector, which unlike the
    /// orientation itself goes on past half a turn); without it the turns are
    /// read from the orientations.
    /// </summary>
    public double[]? MateResidual(SolverMate m, Dictionary<string, Placement> pl, double L, Dictionary<string, Placement>? @ref = null, bool ineq = true, Dictionary<string, Vec3>? turns = null)
    {
        @ref ??= pl;
        var pa = m.A.Body is not null && pl.TryGetValue(m.A.Body, out var p1) ? p1 : null;
        var pb = m.B.Body is not null && pl.TryGetValue(m.B.Body, out var p2) ? p2 : null;
        if ((m.A.Body is not null && pa is null) || (m.B.Body is not null && pb is null)) return null;
        if (MateInfo.IsMechanical(m.Type)) return MechanicalResidual(m, pl, @ref, pa, pb, L, ineq, turns);
        var o = new EqOpts(m.Aligned, m.Value, m.Flip, L, m.Rel);
        if (m.Limit is not null && (m.Type == "distance" || m.Type == "angle"))
        {
            // Kept at one value it is that value's mate (it takes the freedom away).
            if (m.Limit.Value.Min == m.Limit.Value.Max) return AssemblySolver.Equations(m.Type, AssemblySolver.PlaceGeo(m.A.Geo, pa), AssemblySolver.PlaceGeo(m.B.Geo, pb), o with { Value = m.Limit.Value.Min }, pa, pb);
            return AssemblySolver.LimitEquations(m.Type, AssemblySolver.PlaceGeo(m.A.Geo, pa), AssemblySolver.PlaceGeo(m.B.Geo, pb), o, m.Limit.Value, ineq);
        }
        return AssemblySolver.Equations(m.Type, AssemblySolver.PlaceGeo(m.A.Geo, pa), AssemblySolver.PlaceGeo(m.B.Geo, pb), o, pa, pb);
    }

    /// <summary>Solves, then finds conflicting mates (each mate that cannot hold with the ones before it is left out) and the definition of every component.</summary>
    public AnalysisResult Analyze(SolveOptions? opts = null)
    {
        opts ??= new SolveOptions();
        var L = opts.Scale is > 0 ? opts.Scale.Value : 100;
        var invalid = new Dictionary<string, string>();
        var usable = new List<SolverMate>();
        foreach (var m in Mates)
        {
            var problem = Validity(m);
            if (problem is not null) invalid[m.Id] = problem;
            else usable.Add(m);
        }
        var res = Solve(opts, usable);
        var conflicts = new HashSet<string>();
        if (!res.Ok)
        {
            // Add the mates one at a time; one that does not hold with those before it conflicts.
            var kept = new List<SolverMate>();
            var placements = new Dictionary<string, Placement>();
            foreach (var b in Bodies) placements[b.Id] = b.Placement;
            foreach (var m in usable)
            {
                var trial = new List<SolverMate>(kept) { m };
                var r = Solve(opts, trial, placements);
                if (r.Ok) { kept.Add(m); placements = r.Placements; }
                else conflicts.Add(m.Id);
            }
            res = Solve(opts, kept, placements);
        }
        // A rack along its pinion's axis, where the mates put them, is no rack and pinion
        // (told where they end up, so solving again from there says the same).
        var racks = false;
        foreach (var m in usable)
        {
            var why = m.Type == "rackPinion" && !conflicts.Contains(m.Id) ? RackProblem(m, res.Placements) : null;
            if (why is not null) { invalid[m.Id] = why; racks = true; }
        }
        if (racks) res = Solve(opts, usable.Where(m => !conflicts.Contains(m.Id) && !invalid.ContainsKey(m.Id)).ToList(), res.Placements);
        var active = usable.Where(m => !conflicts.Contains(m.Id) && !invalid.ContainsKey(m.Id)).ToList();
        var floating = Bodies.Where(b => !b.Fixed).ToList();
        var pl = res.Placements;
        // The Jacobian of the mates at the solution (all components free to move) is
        // block diagonal over groups of floating components linked by mates between
        // them: each group is analysed on its own, and a component no mate holds
        // simply keeps its six degrees of freedom.
        var parent = new Dictionary<string, string>();
        foreach (var b in floating) parent[b.Id] = b.Id;
        string Root(string id)
        {
            var r = id;
            while (parent[r] != r) r = parent[r];
            parent[id] = r;
            return r;
        }
        foreach (var m in active)
        {
            var ids = AssemblySolver.MateBodies(m).Where(id => parent.ContainsKey(id)).ToList();
            for (var i = 1; i < ids.Count; i++) parent[Root(ids[i])] = Root(ids[0]);
        }
        var groups = new Dictionary<string, Group>();
        foreach (var b in floating)
        {
            var r = Root(b.Id);
            if (!groups.ContainsKey(r)) groups[r] = new Group();
            groups[r].Bodies.Add(b);
        }
        foreach (var m in active)
        {
            var id = AssemblySolver.MateBodies(m).FirstOrDefault(x => parent.ContainsKey(x));
            if (id is not null) groups[Root(id)].Mates.Add(m);
        }
        var dof = 0;
        var defined = new HashSet<string>();
        var work = new Dictionary<string, Placement>(pl);
        foreach (var g in groups.Values)
        {
            var n = g.Bodies.Count * 6;
            if (g.Mates.Count == 0) { dof += n; continue; }
            var index = new Dictionary<string, int>();
            for (var i = 0; i < g.Bodies.Count; i++) index[g.Bodies[i].Id] = i;
            var J = new List<double[]>();
            // Gear, rack and pinion and screw mates hold at the start of every solve whatever their
            // ratio, so one that contradicts the mates before it is found here: see Contradicts.
            Dictionary<string, string>? coupled = null;
            if (g.Mates.Any(AssemblySolver.IsCoupling))
            {
                coupled = new Dictionary<string, string>();
                foreach (var b in g.Bodies) coupled[b.Id] = b.Id;
            }
            string Top(string id)
            {
                var r = id;
                while (coupled![r] != r) r = coupled![r];
                return r;
            }
            foreach (var m in g.Mates)
            {
                var @base = MateResidual(m, pl, L, pl, false);
                if (@base is null) continue;
                var block = new double[@base.Length][];
                for (var i = 0; i < @base.Length; i++) block[i] = new double[n];
                foreach (var id in AssemblySolver.MateBodies(m))
                {
                    if (id is null || !index.ContainsKey(id)) continue;
                    var idx = index[id];
                    var center = g.Bodies[idx].Center ?? Vec3.Zero;
                    for (var j = 0; j < 6; j++)
                    {
                        var xvv = new double[6];
                        xvv[j] = 1e-6;
                        work[id] = PlacementWith(pl[id], center, xvv, 0, L);
                        var rp = MateResidual(m, work, L, pl, false)!;
                        xvv[j] = -1e-6;
                        work[id] = PlacementWith(pl[id], center, xvv, 0, L);
                        var rm = MateResidual(m, work, L, pl, false)!;
                        for (var r = 0; r < @base.Length; r++) block[r][idx * 6 + j] = (rp[r] - rm[r]) / 2e-6;
                    }
                    work[id] = pl[id];
                }
                if (coupled is not null)
                {
                    var ids = AssemblySolver.MateBodies(m).Where(id => index.ContainsKey(id)).ToList();
                    // Only where the mates before it already link its components (a loop) can it contradict them.
                    if (AssemblySolver.IsCoupling(m) && ids.Count > 1 && ids.All(id => Top(id) == Top(ids[0])) && Contradicts(J, block[^1], ids.Select(id => index[id]).ToArray(), n))
                    {
                        conflicts.Add(m.Id);
                        continue;
                    }
                    foreach (var id in ids.Skip(1)) coupled[Top(id)] = Top(ids[0]);
                }
                J.AddRange(block);
            }
            // A component is fully defined when no motion the mates allow moves it:
            // every vector of the Jacobian's null space is zero on its six variables.
            var (rank, basis) = AssemblyLinalg.NullSpace(J, n);
            dof += n - rank;
            for (var i = 0; i < g.Bodies.Count; i++)
            {
                var k = i * 6;
                if (basis.All(v =>
                {
                    double all = 0, own = 0;
                    for (var j = 0; j < n; j++) all = Math.Max(all, Math.Abs(v[j]));
                    for (var j = k; j < k + 6; j++) own = Math.Max(own, Math.Abs(v[j]));
                    return own <= 1e-6 * all;
                })) defined.Add(g.Bodies[i].Id);
            }
        }
        var status = conflicts.Count > 0 ? "over" : invalid.Count > 0 ? "error" : dof == 0 ? "full" : "under";
        return new AnalysisResult { Status = status, Dof = dof, Defined = defined, Conflicts = conflicts, Invalid = invalid, Placements = res.Placements };
    }

    private string? Validity(SolverMate m)
    {
        if (m.A.Body is not null && m.A.Body == m.B.Body) return "Both entities are on the same component";
        if (AssemblySolver.MateBodies(m).Count == 0) return "A mate needs at least one component";
        if (m.Type == "lock" && m.Rel is null) return "The lock mate has no stored position";
        if (m.Limit is not null)
        {
            var lim = m.Limit.Value;
            if (!(lim.Min <= lim.Max)) return "The smallest value must not be more than the largest";
            if (m.Type == "angle" && (lim.Min < 0 || lim.Max > 180)) return "Angle limits are between 0" + (char)0xB0 + " and 180" + (char)0xB0;
            if (m.Type == "hinge" && m.Rel is null) return "The hinge has no stored position to measure its angle from";
        }
        if (MateInfo.IsMechanical(m.Type)) return AssemblySolver.MechanicalProblem(m);
        return m.Type == "lock" ? null : AssemblySolver.MateProblem(m.Type, m.A.Geo, m.B.Geo);
    }

    /// <summary>A rack along its pinion's axis (where pl puts them) is no rack and pinion: it would move as a screw.</summary>
    private static string? RackProblem(SolverMate m, Dictionary<string, Placement> pl)
    {
        Placement? At(SolverEntity e) => e.Body is not null && pl.TryGetValue(e.Body, out var p) ? p : null;
        var dp = AssemblySolver.DirOf(AssemblySolver.PlaceGeo(m.A.Geo, At(m.A)));
        var u = AssemblySolver.DirOf(AssemblySolver.PlaceGeo(m.B.Geo, At(m.B)));
        return dp is not null && u is not null && Math.Abs(Vec.Dot(Vec.Normalize(dp.Value), Vec.Normalize(u.Value))) > 0.999 ? "The rack must run across the pinion's axis, not along it" : null;
    }

    /// <summary>A mechanical mate's residuals (see MateResidual).</summary>
    private static double[]? MechanicalResidual(SolverMate m, Dictionary<string, Placement> pl, Dictionary<string, Placement> @ref, Placement? pa, Placement? pb, double L, bool ineq, Dictionary<string, Vec3>? turns)
    {
        Placement Now(SolverEntity e) => e.Body is not null && pl.TryGetValue(e.Body, out var p) ? p : AssemblySolver.IdentityPlacement;
        Placement Start(SolverEntity e) => e.Body is not null ? (@ref.TryGetValue(e.Body, out var p) ? p : Now(e)) : AssemblySolver.IdentityPlacement;
        foreach (var e in new[] { m.A2, m.B2 })
            if (e?.Body is not null && !pl.ContainsKey(e.Body)) return null;
        double Turned(SolverEntity e, Vec3 d)
        {
            if (e.Body is null) return 0;
            if (turns is null) return AssemblySolver.TurnAbout(Now(e).Q, Start(e).Q, d);
            return turns.TryGetValue(e.Body, out var w) ? Vec.Dot(w, d) : 0;
        }
        return AssemblySolver.MechanicalEquations(new AssemblySolver.MechContext
        {
            M = m,
            Ga = AssemblySolver.PlaceGeo(m.A.Geo, pa),
            Gb = AssemblySolver.PlaceGeo(m.B.Geo, pb),
            Ga2 = m.A2 is not null ? AssemblySolver.PlaceGeo(m.A2.Geo, m.A2.Body is not null ? Now(m.A2) : null) : null,
            Gb2 = m.B2 is not null ? AssemblySolver.PlaceGeo(m.B2.Geo, m.B2.Body is not null ? Now(m.B2) : null) : null,
            Pa = Now(m.A), Pb = Now(m.B), Ra = Start(m.A), Rb = Start(m.B),
            Now = Now, Start = Start, Turned = Turned, L = L, Ineq = ineq,
        });
    }

    /// <summary>
    /// The mates that can move a component: those of the floating components
    /// linked to it through mates between floating components.
    /// </summary>
    public static List<SolverMate> MatesMoving(string body, IReadOnlyList<SolverBody> bodies, IReadOnlyList<SolverMate> mates)
    {
        var floating = new HashSet<string>(bodies.Where(b => !b.Fixed).Select(b => b.Id));
        var linked = new HashSet<string> { body };
        // The floating components of each mate, found once (this runs on every drag step).
        var each = mates.Select(m => AssemblySolver.MateBodies(m).Where(id => floating.Contains(id)).ToList()).ToList();
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var ids in each)
            {
                if (ids.Count > 1 && ids.Any(id => linked.Contains(id)) && ids.Any(id => !linked.Contains(id)))
                {
                    foreach (var id in ids) linked.Add(id);
                    grew = true;
                }
            }
        }
        return mates.Where(m => AssemblySolver.MateBodies(m).Any(id => linked.Contains(id))).ToList();
    }

    /// <summary>
    /// Whether a coupling mate (its row c of the Jacobian) contradicts the mates
    /// before it (rows J, n variables).
    /// </summary>
    private static bool Contradicts(IReadOnlyList<double[]> J, double[] c, int[] bodies, int n)
    {
        var (_, basis) = AssemblyLinalg.NullSpace(J, n);
        if (basis.Count == 0) return false;
        double vmax = 0, cmax = 0;
        foreach (var v in basis) foreach (var x in v) vmax = Math.Max(vmax, Math.Abs(x));
        foreach (var x in c) cmax = Math.Max(cmax, Math.Abs(x));
        // What the mate asks of each motion the others allow.
        var g = new double[basis.Count];
        for (var bi = 0; bi < basis.Count; bi++)
        {
            double s = 0;
            var v = basis[bi];
            for (var j = 0; j < v.Length; j++) s += v[j] * c[j];
            g[bi] = s;
        }
        var gg = g.Sum(x => x * x);
        if (Math.Sqrt(gg) <= 1e-7 * cmax * vmax) return false;
        var moved = false;
        foreach (var b in bodies)
        {
            for (var j = b * 6; j < b * 6 + 6; j++)
            {
                var row = new double[basis.Count];
                for (var bi = 0; bi < basis.Count; bi++) row[bi] = basis[bi][j];
                var rmax = row.Max(Math.Abs);
                if (rmax <= 1e-6 * vmax) continue;
                moved = true;
                // With the mate, this variable can still change unless it changes only along g.
                double k = 0;
                for (var bi = 0; bi < row.Length; bi++) k += row[bi] * g[bi];
                k /= gg;
                for (var bi = 0; bi < row.Length; bi++)
                    if (Math.Abs(row[bi] - k * g[bi]) > 1e-6 * rmax) return false;
            }
        }
        return moved;
    }

    /// <summary>How far each drive is from its motion: radians for turns, lengths over L for moves.</summary>
    private static double[] DriveResidual(IReadOnlyList<Drive> drives, Dictionary<string, Placement> pl, Dictionary<string, Placement> @ref, double L)
    {
        var ID = AssemblySolver.IdentityPlacement;
        var outArr = new double[drives.Count];
        for (var i = 0; i < drives.Count; i++)
        {
            var d = drives[i];
            var p = pl.TryGetValue(d.Body, out var pp) ? pp : null;
            var p0 = @ref.TryGetValue(d.Body, out var p00) ? p00 : null;
            if (p is null || p0 is null) { outArr[i] = 0; continue; }
            if (d is RotateDrive rd) outArr[i] = AssemblySolver.TurnAbout(p.Q, p0.Q, rd.Axis) - d.Amount;
            else if (d is TranslateDrive td) outArr[i] = (Vec.Dot(Vec.Sub(AssemblySolver.ApplyPlacement(p, td.Local), AssemblySolver.ApplyPlacement(p0, td.Local)), td.Dir) - d.Amount) / L;
            else
            {
                string? baseId = d switch { RelTurnDrive rt => rt.Base, RelSlideDrive rs => rs.Base, _ => null };
                var b = baseId is not null && pl.TryGetValue(baseId, out var bpl) ? bpl : ID;
                var b0 = baseId is not null && @ref.TryGetValue(baseId, out var bpl0) ? bpl0 : ID;
                var rel = AssemblySolver.RelativePlacement(b, p);
                var rel0 = AssemblySolver.RelativePlacement(b0, p0);
                if (d is RelTurnDrive rtd) outArr[i] = AssemblySolver.TurnAbout(rel.Q, rel0.Q, rtd.Axis) - d.Amount;
                else
                {
                    var rsd = (RelSlideDrive)d;
                    outArr[i] = (Vec.Dot(Vec.Sub(AssemblySolver.ApplyPlacement(rel, rsd.Local), AssemblySolver.ApplyPlacement(rel0, rsd.Local)), rsd.Dir) - d.Amount) / L;
                }
            }
        }
        return outArr;
    }

    private static double[] DragResidual(DragGoal goal, Dictionary<string, Placement> pl, double L)
    {
        if (!pl.TryGetValue(goal.Body, out var p)) return Array.Empty<double>();
        if (goal is MoveDragGoal md)
        {
            var w = AssemblySolver.ApplyPlacement(p, md.Local);
            return new[] { (w.X - md.Target.X) / L, (w.Y - md.Target.Y) / L, (w.Z - md.Target.Z) / L };
        }
        var rd = (RotateDragGoal)goal;
        var v = AssemblySolver.QuatRotVec(Vec.QMul(AssemblySolver.QConj(rd.Q), p.Q));
        return new[] { v.X, v.Y, v.Z };
    }

    private static double SumSq(double[] r)
    {
        double s = 0;
        foreach (var v in r) s += v * v;
        return s;
    }

    /// <summary>The rotation vectors of the variables (each component's turn from where the solve started).</summary>
    private static Dictionary<string, Vec3> TurnsAt(IReadOnlyList<string> vars, double[] x)
    {
        var map = new Dictionary<string, Vec3>();
        for (var i = 0; i < vars.Count; i++) map[vars[i]] = new Vec3(x[i * 6 + 3], x[i * 6 + 4], x[i * 6 + 5]);
        return map;
    }

    /// <summary>Solves the symmetric positive definite system A x = b (null when it is not positive definite).</summary>
    private static double[]? CholeskySolve(double[][] A, double[] b)
    {
        var n = b.Length;
        var Lm = new double[n][];
        for (var i = 0; i < n; i++) Lm[i] = new double[n];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j <= i; j++)
            {
                var s = A[i][j];
                for (var k = 0; k < j; k++) s -= Lm[i][k] * Lm[j][k];
                if (i == j)
                {
                    if (!(s > 0)) return null;
                    Lm[i][i] = Math.Sqrt(s);
                }
                else Lm[i][j] = s / Lm[j][j];
            }
        }
        var y = new double[n];
        for (var i = 0; i < n; i++)
        {
            var s = b[i];
            for (var k = 0; k < i; k++) s -= Lm[i][k] * y[k];
            y[i] = s / Lm[i][i];
        }
        var x = new double[n];
        for (var i = n - 1; i >= 0; i--)
        {
            var s = y[i];
            for (var k = i + 1; k < n; k++) s -= Lm[k][i] * x[k];
            x[i] = s / Lm[i][i];
        }
        return x;
    }
}

/// <summary>Numerical linear algebra for the mate solver (rank and null space by pivoted QR).</summary>
public static class AssemblyLinalg
{
    /// <summary>Numerical rank of an m×n matrix (Householder QR with column pivoting).</summary>
    public static int MatrixRank(IReadOnlyList<double[]> rowsIn, int n, double tol = 1e-7) => PivotedQR(rowsIn, n, tol).Rank;

    /// <summary>Rank and a basis of the null space of an m×n matrix (from its pivoted QR factorisation).</summary>
    public static (int Rank, List<double[]> Basis) NullSpace(IReadOnlyList<double[]> rowsIn, int n, double tol = 1e-7)
    {
        var (A, cols, rank) = PivotedQR(rowsIn, n, tol);
        var basis = new List<double[]>();
        // R = [R11 R12] in pivot order: each free column f gives z with z_f = 1 and R11 z_pivots = -R12_f.
        for (var f = rank; f < n; f++)
        {
            var z = new double[n];
            z[cols[f]] = 1;
            for (var i = rank - 1; i >= 0; i--)
            {
                var s = A[i][cols[f]];
                for (var c = i + 1; c < rank; c++) s += A[i][cols[c]] * z[cols[c]];
                z[cols[i]] = -s / A[i][cols[i]];
            }
            basis.Add(z);
        }
        return (rank, basis);
    }

    private static (double[][] A, int[] Cols, int Rank) PivotedQR(IReadOnlyList<double[]> rowsIn, int n, double tol)
    {
        var m = rowsIn.Count;
        var cols = Enumerable.Range(0, n).ToArray();
        if (m == 0 || n == 0) return (Array.Empty<double[]>(), cols, 0);
        var A = rowsIn.Select(r => r.ToArray()).ToArray();
        var norms = new double[n];
        for (var j = 0; j < n; j++)
        {
            double s = 0;
            for (var i = 0; i < m; i++) s += A[i][j] * A[i][j];
            norms[j] = Math.Sqrt(s);
        }
        var scaleRef = Math.Max(1, norms.Max());
        var rank = 0;
        for (var k = 0; k < Math.Min(m, n); k++)
        {
            // Pivot: the remaining column with the largest norm below row k.
            var best = -1;
            double bestNorm = 0;
            for (var c = k; c < n; c++)
            {
                double s = 0;
                for (var i = k; i < m; i++) { var val = A[i][cols[c]]; s += val * val; }
                if (s > bestNorm) { bestNorm = s; best = c; }
            }
            if (best < 0 || Math.Sqrt(bestNorm) <= tol * scaleRef) break;
            (cols[k], cols[best]) = (cols[best], cols[k]);
            var j = cols[k];
            // Householder reflection zeroing column j below row k.
            var pivot = A[k][j];
            if (pivot == 0) pivot = 1;
            var alpha = -Math.Sign(pivot) * Math.Sqrt(bestNorm);
            var v = new double[m];
            for (var i = k; i < m; i++) v[i] = A[i][j];
            v[k] -= alpha;
            double vn = 0;
            foreach (var x in v) vn += x * x;
            if (vn > 0)
            {
                for (var c = k; c < n; c++)
                {
                    var jc = cols[c];
                    double s = 0;
                    for (var i = k; i < m; i++) s += v[i] * A[i][jc];
                    var f = 2 * s / vn;
                    for (var i = k; i < m; i++) A[i][jc] -= f * v[i];
                }
            }
            rank++;
        }
        return (A, cols, rank);
    }
}
