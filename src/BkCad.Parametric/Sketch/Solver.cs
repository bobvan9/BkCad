// Ported from reference/everything/src/parametric/src/sketch/solver.ts (AGPL-3.0-only).
// Geometric constraint solver for 2D sketches.
//
// Unknowns are point coordinates and circle radii. Each relation or driving
// dimension contributes one or more scalar residual equations. The system is
// split into independent clusters and each cluster is solved with a damped,
// minimum-norm Gauss-Newton iteration (dx = -J^T (J J^T + lambda I)^-1 r), which
// moves geometry as little as possible while satisfying the constraints.
// Jacobians are computed by central differences over each equation's few
// variables, which keeps every constraint definition to a single residual
// function. A rank analysis of the Jacobian reports degrees of freedom, which
// entities are fully defined and which constraints are redundant or conflict.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Sketch;

public enum SketchStatus { under, full, over }

public sealed class Drag
{
    public string Kind = "points"; // "points" | "radius"
    public List<string> Ids = new();
    public List<Vec2> Targets = new();
    public string Id = "";
    public double R;

    public static Drag Points(List<string> ids, List<Vec2> targets) => new() { Kind = "points", Ids = ids, Targets = targets };
    public static Drag Radius(string id, double r) => new() { Kind = "radius", Id = id, R = r };
}

public sealed class SolveOptions
{
    /// <summary>Resolved value of a driving dimension (mm or degrees).</summary>
    public required Func<SkConstraint, double> ValueOf { get; init; }
    public Drag? Drag { get; init; }
    public bool Analyze { get; init; } = true;
    public int? MaxIterations { get; init; }
}

public sealed class SolveResult
{
    public bool Converged { get; set; }
    public double Residual { get; set; }
    public SketchStatus Status { get; set; } = SketchStatus.under;
    public int Dof { get; set; }
    /// <summary>Entities that still have freedom (drawn in the under-defined colour).</summary>
    public HashSet<string> FreeEntities { get; set; } = new();
    /// <summary>Constraints that are redundant or cannot be satisfied.</summary>
    public HashSet<string> BadConstraints { get; set; } = new();
    /// <summary>Constraints that could not be satisfied (subset of badConstraints).</summary>
    public HashSet<string> Conflicting { get; set; } = new();
}

public sealed class SketchSystem
{
    private const double TOL = 1e-9;
    /// <summary>A residual above this means a constraint is not met (reported as conflicting).</summary>
    private const double CONFLICT_TOL = 1e-6;

    internal sealed class Eq
    {
        public int[] Vars = Array.Empty<int>();
        public Func<double[], double> F = _ => 0;
        public string? Cid;
    }

    private sealed class PtAcc
    {
        public int[] V = Array.Empty<int>();
        public Func<double[], Vec2> Get = _ => Vec2.Zero;
    }

    private sealed class LineAcc
    {
        public int[] V = Array.Empty<int>();
        public Func<double[], Vec2> A = _ => Vec2.Zero;
        public Func<double[], Vec2> B = _ => Vec2.Zero;
    }

    private sealed class CircAcc
    {
        public int[] V = Array.Empty<int>();
        public Func<double[], Vec2> C = _ => Vec2.Zero;
        public Func<double[], double> R = _ => 0;
    }

    internal sealed class Cluster
    {
        public List<Eq> Eqs = new();
        public int[] Vars = Array.Empty<int>();
        public Eq[] Added = Array.Empty<Eq>();
    }

    /// <summary>Test hooks standing in for the reference tests' spies on Float64Array and solveAll.</summary>
    internal static Action<int>? AllocObserver;
    internal int SolveAllCalls;

    private static double[] Alloc(int n)
    {
        AllocObserver?.Invoke(n);
        return new double[n];
    }

    public double[] X;
    public readonly bool[] Fixed;
    private readonly Dictionary<string, int> pointVar = new();
    private readonly Dictionary<string, int> radiusVar = new();
    private readonly Dictionary<string, SkEntity> entity = new();
    private List<Eq> eqs = new();
    private readonly int nVars;
    /// <summary>Variables owned by each entity (for definition status).</summary>
    private readonly List<(string Id, int[] Vars)> entityVars = new();
    private readonly Dictionary<string, int[]> entityVarsMap = new();
    /// <summary>Driving dimensions whose value is not a finite number (an expression that does not evaluate).</summary>
    private readonly HashSet<string> unresolved = new();
    private readonly List<SkEntity> entities;
    private readonly List<SkConstraint> constraints;
    private readonly SolveOptions opts;

    public SketchSystem(List<SkEntity> entities, List<SkConstraint> constraints, SolveOptions opts)
    {
        this.entities = entities;
        this.constraints = constraints;
        this.opts = opts;
        // Origin point is two fixed variables at zero.
        var n = 2;
        foreach (var e in entities)
        {
            this.entity[e.Id] = e;
            if (e.T == "point") { pointVar[e.Id] = n; n += 2; }
            else if (e.T == "circle") { radiusVar[e.Id] = n; n += 1; }
        }
        nVars = n;
        X = Alloc(n);
        Fixed = new bool[n];
        Fixed[0] = Fixed[1] = true;
        pointVar["O"] = 0;
        foreach (var e in entities)
        {
            if (e is SkPoint p)
            {
                var i = pointVar[e.Id];
                X[i] = p.X;
                X[i + 1] = p.Y;
            }
            else if (e is SkCircle c) X[radiusVar[e.Id]] = c.R;
        }
        foreach (var e in entities)
        {
            var vs = VarsOfEntity(e);
            entityVars.Add((e.Id, vs));
            entityVarsMap[e.Id] = vs;
        }
        // Geometry projected from the model is where the model puts it.
        foreach (var e in entities) if (e.Ext is not null) foreach (var v in entityVarsMap[e.Id]) Fixed[v] = true;
        BuildEquations();
    }

    private int[] VarsOfEntity(SkEntity e)
    {
        int[] Pv(string id) => pointVar.TryGetValue(id, out var i) ? new[] { i, i + 1 } : Array.Empty<int>();
        switch (e)
        {
            case SkPoint: return Pv(e.Id);
            case SkLine l: return Join(Pv(l.A), Pv(l.B));
            case SkCircle c: return Join(Pv(c.C), new[] { radiusVar[e.Id] });
            case SkArc a: return Join(Pv(a.C), Pv(a.A), Pv(a.B));
            case SkSpline s: return s.Pts.SelectMany(Pv).ToArray();
            default: return Array.Empty<int>();
        }
    }

    private static int[] Join(params int[][] parts)
    {
        var total = 0;
        foreach (var p in parts) total += p.Length;
        var res = new int[total];
        var k = 0;
        foreach (var p in parts) { Array.Copy(p, 0, res, k, p.Length); k += p.Length; }
        return res;
    }

    // ---- accessors producing residual building blocks ----

    private PtAcc? P(string? id)
    {
        if (id is null || !pointVar.TryGetValue(id, out var i)) return null;
        return new PtAcc { V = new[] { i, i + 1 }, Get = x => new Vec2(x[i], x[i + 1]) };
    }

    private string? Kind(string? id)
    {
        if (id == "O") return "origin";
        if (id is null) return null;
        return entity.TryGetValue(id, out var e) ? e.T : null;
    }

    private bool IsPointLike(string? id)
    {
        var k = Kind(id);
        return k is "point" or "origin";
    }

    private LineAcc? Line(string? id)
    {
        if (id is null || !entity.TryGetValue(id, out var e) || e is not SkLine l) return null;
        var a = P(l.A);
        var b = P(l.B);
        if (a is null || b is null) return null;
        return new LineAcc { V = Join(a.V, b.V), A = a.Get, B = b.Get };
    }

    /// <summary>Circle or arc: centre accessor and radius accessor.</summary>
    private CircAcc? Circ(string? id)
    {
        if (id is null || !entity.TryGetValue(id, out var e)) return null;
        if (e is SkCircle)
        {
            var c = P(((SkCircle)e).C);
            var ri = radiusVar[e.Id];
            if (c is null) return null;
            return new CircAcc { V = Join(c.V, new[] { ri }), C = c.Get, R = x => x[ri] };
        }
        if (e is SkArc a)
        {
            var c = P(a.C);
            var pa = P(a.A);
            if (c is null || pa is null) return null;
            return new CircAcc
            {
                V = Join(c.V, pa.V),
                C = c.Get,
                R = x => { var p = c.Get(x); var q = pa.Get(x); return Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y)); },
            };
        }
        return null;
    }

    private void Add(IEnumerable<int> vars, Func<double[], double> f, string? cid)
    {
        var seen = new HashSet<int>();
        var list = new List<int>();
        foreach (var v in vars) if (seen.Add(v)) list.Add(v);
        eqs.Add(new Eq { Vars = list.ToArray(), F = f, Cid = cid });
    }

    private void BuildEquations()
    {
        // Internal: arc end points stay on the arc's circle.
        var mirrored = MirroredArcs();
        foreach (var e in entities)
        {
            if (e is not SkArc arc || mirrored.Contains(arc.Id)) continue;
            var c = P(arc.C); var a = P(arc.A); var b = P(arc.B);
            if (c is null || a is null || b is null) continue;
            Add(Join(c.V, a.V, b.V), x =>
            {
                var cc = c.Get(x); var aa = a.Get(x); var bb = b.Get(x);
                return Math.Sqrt((bb.X - cc.X) * (bb.X - cc.X) + (bb.Y - cc.Y) * (bb.Y - cc.Y)) - Math.Sqrt((aa.X - cc.X) * (aa.X - cc.X) + (aa.Y - cc.Y) * (aa.Y - cc.Y));
            }, null);
        }
        foreach (var c in constraints)
        {
            if (ConstraintUtil.IsDimension(c))
            {
                if (!(c.Driven ?? false)) BuildDimension(c);
            }
            else BuildRelation(c);
        }
    }

    /// <summary>
    /// Arcs whose centre and end points are mirror images (symmetric relations
    /// about one line, as Mirror Entities makes them) of an earlier arc's. Their
    /// end points stay on their circle because the source arc's do, so that
    /// equation would only make every mirrored arc redundant (over defined).
    /// </summary>
    private HashSet<string> MirroredArcs()
    {
        var outp = new HashSet<string>();
        var partners = new Dictionary<string, HashSet<string>>();
        static string Key(string axis, string p) => axis + "\n" + p;
        void Pair(string axis, string p, string q)
        {
            var k = Key(axis, p);
            if (partners.TryGetValue(k, out var set)) set.Add(q);
            else partners[k] = new HashSet<string> { q };
        }
        var axes = new List<string>();
        var axesSet = new HashSet<string>();
        var onAxis = new HashSet<string>();
        foreach (var c in constraints)
        {
            if (ConstraintUtil.IsDimension(c) || c.Refs.Count < 2) continue;
            if (c.Type == "symmetric" && c.Refs.Count == 3)
            {
                var p = c.Refs[0]; var q = c.Refs[1]; var axis = c.Refs[2];
                if (!IsPointLike(p) || !IsPointLike(q) || Line(axis) is null) continue;
                Pair(axis, p, q);
                Pair(axis, q, p);
                if (axesSet.Add(axis)) axes.Add(axis);
            }
            else if (c.Type == "coincident" && c.Refs.Count == 2)
            {
                onAxis.Add(Key(c.Refs[1], c.Refs[0]));
                onAxis.Add(Key(c.Refs[0], c.Refs[1]));
            }
        }
        if (axes.Count == 0) return outp;
        // A point held on the axis is its own mirror image.
        bool Mirrors(string axis, string p, string q)
        {
            if (partners.TryGetValue(Key(axis, p), out var set) && set.Contains(q)) return true;
            if (p != q) return false;
            var l = (SkLine)entity[axis];
            return p == l.A || p == l.B || onAxis.Contains(Key(axis, p));
        }
        var arcs = entities.OfType<SkArc>().ToList();
        for (var j = 1; j < arcs.Count; j++)
        {
            var f = arcs[j];
            foreach (var axis in axes)
            {
                for (var i = 0; i < j; i++)
                {
                    var e = arcs[i];
                    if (Mirrors(axis, e.C, f.C) && Mirrors(axis, e.A, f.B) && Mirrors(axis, e.B, f.A)) { outp.Add(f.Id); goto nextArc; }
                }
            }
            nextArc:;
        }
        return outp;
    }

    private void PointOnCurve(string? pid, string? cid, string owner)
    {
        var p = P(pid);
        if (p is null) return;
        var k = Kind(cid);
        if (k == "line")
        {
            var l = Line(cid)!;
            Add(Join(p.V, l.V), x => SignedDist(p.Get(x), l.A(x), l.B(x)), owner);
        }
        else if (k == "circle" || k == "arc")
        {
            var c = Circ(cid)!;
            Add(Join(p.V, c.V), x => { var pp = p.Get(x); var cc = c.C(x); return Math.Sqrt((pp.X - cc.X) * (pp.X - cc.X) + (pp.Y - cc.Y) * (pp.Y - cc.Y)) - c.R(x); }, owner);
        }
        else if (k == "spline")
        {
            var e = (SkSpline)entity[cid!];
            var ps = e.Pts.Select(id => P(id)).ToList();
            if (ps.Count < 2 || ps.Any(q => q is null)) return;
            var pa = ps.Select(q => q!).ToList();
            Add(Join(p.V, pa.SelectMany(q => q.V).ToArray()), x => SplineSignedDist(p.Get(x), pa.Select(q => q.Get(x)).ToList()), owner);
        }
    }

    private void CoincidentPoints(string? a, string? b, string owner)
    {
        var p = P(a); var q = P(b);
        if (p is null || q is null) return;
        Add(Join(p.V, q.V), x => p.Get(x).X - q.Get(x).X, owner);
        Add(Join(p.V, q.V), x => p.Get(x).Y - q.Get(x).Y, owner);
    }

    private void BuildRelation(SkConstraint c)
    {
        var refs = c.Refs;
        string? r0 = refs.Count > 0 ? refs[0] : null;
        string? r1 = refs.Count > 1 ? refs[1] : null;
        var id = c.Id;
        switch (c.Type)
        {
            case "coincident":
            {
                if (IsPointLike(r0) && IsPointLike(r1)) CoincidentPoints(r0, r1, id);
                else if (IsPointLike(r0)) PointOnCurve(r0, r1, id);
                else if (IsPointLike(r1)) PointOnCurve(r1, r0, id);
                break;
            }
            case "horizontal":
            case "vertical":
            {
                var axis = c.Type == "horizontal" ? 1 : 0;
                PtAcc? a = null;
                PtAcc? b = null;
                if (refs.Count == 1)
                {
                    if (r0 is not null && entity.TryGetValue(r0, out var l) && l is SkLine line)
                    {
                        a = P(line.A);
                        b = P(line.B);
                    }
                }
                else
                {
                    a = P(r0);
                    b = P(r1);
                }
                if (a is not null && b is not null)
                {
                    var A = a; var B = b;
                    Add(Join(A.V, B.V), x => A.Get(x)[axis] - B.Get(x)[axis], id);
                }
                break;
            }
            case "parallel":
            case "perpendicular":
            {
                for (var i = 1; i < refs.Count; i++)
                {
                    var l1 = Line(refs[0]);
                    var l2 = Line(refs[i]);
                    if (l1 is null || l2 is null) continue;
                    var par = c.Type == "parallel";
                    Add(Join(l1.V, l2.V), x =>
                    {
                        var d1 = Dir(l1.A(x), l1.B(x)); var d2 = Dir(l2.A(x), l2.B(x));
                        var len1 = Math.Sqrt(d1.X * d1.X + d1.Y * d1.Y); var len2 = Math.Sqrt(d2.X * d2.X + d2.Y * d2.Y);
                        var n = len1 * len2;
                        if (n == 0) n = 1e-12;
                        return (par ? d1.X * d2.Y - d1.Y * d2.X : d1.X * d2.X + d1.Y * d2.Y) / n;
                    }, id);
                }
                break;
            }
            case "collinear":
            {
                for (var i = 1; i < refs.Count; i++)
                {
                    if (!entity.TryGetValue(refs[i], out var l2) || l2 is not SkLine sl) continue;
                    PointOnCurve(sl.A, r0, id);
                    PointOnCurve(sl.B, r0, id);
                }
                break;
            }
            case "equal":
            {
                for (var i = 1; i < refs.Count; i++)
                {
                    var a = refs[0]; var b = refs[i];
                    var la = Line(a); var lb = Line(b);
                    if (la is not null && lb is not null)
                    {
                        Add(Join(la.V, lb.V), x => Len(la.A(x), la.B(x)) - Len(lb.A(x), lb.B(x)), id);
                        continue;
                    }
                    var ca = Circ(a); var cb = Circ(b);
                    if (ca is not null && cb is not null) Add(Join(ca.V, cb.V), x => ca.R(x) - cb.R(x), id);
                }
                break;
            }
            case "concentric":
            {
                var ca = Circ(r0); var cb = Circ(r1);
                entity.TryGetValue(r0 ?? "", out var ea);
                entity.TryGetValue(r1 ?? "", out var eb);
                string? CenterOf(SkEntity? e, string? rid) => e switch
                {
                    SkCircle c => c.C,
                    SkArc a => a.C,
                    _ => IsPointLike(rid) ? rid : null,
                };
                var pa = ca is not null ? CenterOf(ea, r0) : CenterOf(null, r0);
                var pb = cb is not null ? CenterOf(eb, r1) : CenterOf(null, r1);
                if (pa is not null && pb is not null) CoincidentPoints(pa, pb, id);
                break;
            }
            case "tangent":
            {
                string? lineId = null;
                var circs = new List<string>();
                foreach (var r in refs)
                {
                    var k = Kind(r);
                    if (k == "line") lineId = r;
                    else if (k == "circle" || k == "arc") circs.Add(r);
                }
                // When the curves share an end point, "distance to centre equals the
                // radius" has a zero gradient at the solution. Requiring the radius at
                // the shared point to be perpendicular to the line (or the two centres
                // to be collinear with it) is equivalent and well conditioned.
                var shared = SharedEndPoint(refs);
                if (lineId is not null && circs.Count >= 1)
                {
                    var l = Line(lineId)!; var cc = Circ(circs[0])!;
                    var p = shared is not null ? P(shared) : null;
                    if (p is not null)
                    {
                        Add(Join(l.V, cc.V, p.V), x =>
                        {
                            var d = Dir(l.A(x), l.B(x));
                            var pp = p.Get(x); var ce = cc.C(x);
                            var rx = pp.X - ce.X; var ry = pp.Y - ce.Y;
                            var n = (Math.Sqrt(d.X * d.X + d.Y * d.Y) * Math.Sqrt(rx * rx + ry * ry));
                            if (n == 0) n = 1e-12;
                            return (rx * d.X + ry * d.Y) / n;
                        }, id);
                    }
                    else Add(Join(l.V, cc.V), x => Math.Abs(SignedDist(cc.C(x), l.A(x), l.B(x))) - cc.R(x), id);
                }
                else if (circs.Count == 2 && shared is not null)
                {
                    var a = Circ(circs[0])!; var b = Circ(circs[1])!;
                    var p = P(shared)!;
                    Add(Join(a.V, b.V, p.V), x =>
                    {
                        var pp = p.Get(x); var c1 = a.C(x); var c2 = b.C(x);
                        var ux = pp.X - c1.X; var uy = pp.Y - c1.Y;
                        var wx = pp.X - c2.X; var wy = pp.Y - c2.Y;
                        var n = Math.Sqrt(ux * ux + uy * uy) * Math.Sqrt(wx * wx + wy * wy);
                        if (n == 0) n = 1e-12;
                        return (ux * wy - uy * wx) / n;
                    }, id);
                }
                else if (circs.Count == 2)
                {
                    var a = Circ(circs[0])!; var b = Circ(circs[1])!;
                    var isInternal = c.Internal ?? false;
                    Add(Join(a.V, b.V), x =>
                    {
                        var d = Len(a.C(x), b.C(x));
                        return isInternal ? d - Math.Abs(a.R(x) - b.R(x)) : d - (a.R(x) + b.R(x));
                    }, id);
                }
                break;
            }
            case "midpoint":
            {
                var pid = IsPointLike(r0) ? r0 : r1;
                var lid = pid == r0 ? r1 : r0;
                var p = P(pid); var l = Line(lid);
                if (p is null || l is null) break;
                Add(Join(p.V, l.V), x => p.Get(x).X - (l.A(x).X + l.B(x).X) / 2, id);
                Add(Join(p.V, l.V), x => p.Get(x).Y - (l.A(x).Y + l.B(x).Y) / 2, id);
                break;
            }
            case "symmetric":
            {
                // refs: point/entity a, point/entity b, symmetry line (last).
                var lid = refs[^1];
                var l = Line(lid);
                if (l is null) break;
                var pairs = new List<(string, string)>();
                entity.TryGetValue(r0 ?? "", out var ea);
                entity.TryGetValue(r1 ?? "", out var eb);
                if (IsPointLike(r0) && IsPointLike(r1)) pairs.Add((r0!, r1!));
                else if (ea is SkLine la && eb is SkLine lb)
                {
                    // Each end pairs with the end nearer its mirror image: two lines
                    // drawn in the same direction pair crosswise, and pairing them
                    // start-to-start would fold both lines onto the axis.
                    Vec2 At(string id2) => P(id2)?.Get(X) ?? new Vec2(double.NaN, double.NaN);
                    var laPt = l.A(X); var lbPt = l.B(X);
                    // The two residuals of a symmetric point pair, as below.
                    double Miss(string p, string q)
                    {
                        var a = At(p); var b = At(q); var d = Dir(laPt, lbPt);
                        return Math.Abs(SignedDist(new Vec2((a.X + b.X) / 2, (a.Y + b.Y) / 2), laPt, lbPt))
                            + Math.Abs((b.X - a.X) * d.X + (b.Y - a.Y) * d.Y) / (Len(laPt, lbPt) == 0 ? 1e-12 : Len(laPt, lbPt));
                    }
                    if (Miss(la.A, lb.B) + Miss(la.B, lb.A) < Miss(la.A, lb.A) + Miss(la.B, lb.B)) { pairs.Add((la.A, lb.B)); pairs.Add((la.B, lb.A)); }
                    else { pairs.Add((la.A, lb.A)); pairs.Add((la.B, lb.B)); }
                }
                else if ((ea is SkCircle or SkArc) && (eb is SkCircle or SkArc))
                {
                    string CenterOf2(SkEntity e) => e is SkCircle sc ? sc.C : ((SkArc)e).C;
                    pairs.Add((CenterOf2(ea!), CenterOf2(eb!)));
                    var ca = Circ(r0)!; var cb = Circ(r1)!;
                    Add(Join(ca.V, cb.V), x => ca.R(x) - cb.R(x), id);
                }
                foreach (var (ia, ib) in pairs)
                {
                    var p = P(ia); var q = P(ib);
                    if (p is null || q is null) continue;
                    Add(Join(p.V, q.V, l.V), x =>
                    {
                        var a = p.Get(x); var b = q.Get(x);
                        return SignedDist(new Vec2((a.X + b.X) / 2, (a.Y + b.Y) / 2), l.A(x), l.B(x));
                    }, id);
                    Add(Join(p.V, q.V, l.V), x =>
                    {
                        var a = p.Get(x); var b = q.Get(x); var d = Dir(l.A(x), l.B(x));
                        var len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
                        return ((b.X - a.X) * d.X + (b.Y - a.Y) * d.Y) / (len == 0 ? 1e-12 : len);
                    }, id);
                }
                break;
            }
            case "fix":
            {
                foreach (var r in refs)
                {
                    if (!entity.TryGetValue(r, out var e)) continue;
                    foreach (var v in VarsOfEntity(e)) Fixed[v] = true;
                }
                break;
            }
        }
    }

    private void BuildDimension(SkConstraint d)
    {
        // Evaluated once per solve: an expression's value cannot change while
        // solving, and re-evaluating it (and the variables it uses) in every
        // residual and Jacobian column made each drag frame pay for it thousands
        // of times. A value that cannot be resolved holds nothing and is reported.
        var value = opts.ValueOf(d);
        if (!double.IsFinite(value)) { unresolved.Add(d.Id); return; }
        var id = d.Id;
        var refs = d.Refs;
        var kinds = refs.Select(r => Kind(r)).ToList();
        switch (d.Type)
        {
            case "radius":
            case "diameter":
            {
                var c = Circ(refs.Count > 0 ? refs[0] : null);
                if (c is null) return;
                var k = d.Type == "diameter" ? 2 : 1;
                Add(c.V, x => k * c.R(x) - value, id);
                return;
            }
            case "angle":
            {
                var l1 = Line(refs.Count > 0 ? refs[0] : null);
                if (l1 is null) return;
                var l2 = refs.Count > 1 ? Line(refs[1]) : null;
                var sector = d.Sector ?? 0;
                var s1 = (sector & 1) != 0 ? -1 : 1;
                var s2 = (sector & 2) != 0 ? -1 : 1;
                Add(Join(l1.V, l2?.V ?? Array.Empty<int>()), x =>
                {
                    var a = Dir(l1.A(x), l1.B(x));
                    var b = l2 is not null ? Dir(l2.A(x), l2.B(x)) : new Vec2(1, 0);
                    var ang = Math.Atan2(s1 * a.X * s2 * b.Y - s1 * a.Y * s2 * b.X, s1 * a.X * s2 * b.X + s1 * a.Y * s2 * b.Y);
                    return Vec.WrapAngle(Math.Abs(ang) - (value * Math.PI) / 180);
                }, id);
                return;
            }
            case "hdistance":
            case "vdistance":
            {
                var axis = d.Type == "hdistance" ? 0 : 1;
                var pts = DimPoints(refs);
                if (pts is null) return;
                var (p, q) = pts.Value;
                Add(Join(p.V, q.V), x => Math.Abs(q.Get(x)[axis] - p.Get(x)[axis]) - value, id);
                return;
            }
            case "distance":
            {
                // point-point, line length, point-line, parallel line-line, centre distances.
                if (refs.Count == 1 && kinds[0] == "line")
                {
                    var l = Line(refs[0])!;
                    Add(l.V, x => Len(l.A(x), l.B(x)) - value, id);
                    return;
                }
                var li = kinds.IndexOf("line");
                if (refs.Count == 2 && li >= 0)
                {
                    var other = refs[1 - li];
                    var l = Line(refs[li])!;
                    var ok = Kind(other);
                    if (ok == "line")
                    {
                        var l2 = Line(other)!;
                        Add(Join(l.V, l2.V), x =>
                        {
                            var a = l2.A(x); var b = l2.B(x);
                            return Math.Abs(SignedDist(new Vec2((a.X + b.X) / 2, (a.Y + b.Y) / 2), l.A(x), l.B(x))) - value;
                        }, id);
                        return;
                    }
                    var pt = CenterOrPoint(other);
                    if (pt is null) return;
                    Add(Join(l.V, pt.V), x => Math.Abs(SignedDist(pt.Get(x), l.A(x), l.B(x))) - value, id);
                    return;
                }
                var pts = DimPoints(refs);
                if (pts is null) return;
                var (p, q) = pts.Value;
                Add(Join(p.V, q.V), x => Len(p.Get(x), q.Get(x)) - value, id);
                return;
            }
        }
    }

    /// <summary>End point shared by two curves (lines and arcs), if any.</summary>
    private string? SharedEndPoint(List<string> refs)
    {
        List<string> Ends(string id)
        {
            if (!entity.TryGetValue(id, out var e)) return new List<string>();
            if (e is SkLine l) return new List<string> { l.A, l.B };
            if (e is SkArc a) return new List<string> { a.A, a.B };
            return new List<string>();
        }
        if (refs.Count < 2) return null;
        var a = Ends(refs[0]); var b = Ends(refs[1]);
        foreach (var p in a) if (b.Contains(p)) return p;
        return null;
    }

    private PtAcc? CenterOrPoint(string? id)
    {
        if (id is not null && entity.TryGetValue(id, out var e))
        {
            if (e is SkCircle c) return P(c.C);
            if (e is SkArc a) return P(a.C);
        }
        return P(id);
    }

    private (PtAcc P, PtAcc Q)? DimPoints(List<string> refs)
    {
        if (refs.Count == 1)
        {
            if (entity.TryGetValue(refs[0], out var e) && e is SkLine l)
            {
                var a = P(l.A); var b = P(l.B);
                return a is not null && b is not null ? (a, b) : null;
            }
            return null;
        }
        var pa = CenterOrPoint(refs.Count > 0 ? refs[0] : null);
        var pb = CenterOrPoint(refs.Count > 1 ? refs[1] : null);
        return pa is not null && pb is not null ? (pa, pb) : null;
    }

    // ---- numerical core ----

    private double Residuals(List<Eq> list, double[] r)
    {
        double s = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var v = list[i].F(X);
            r[i] = double.IsFinite(v) ? v : 1e6;
            s += r[i] * r[i];
        }
        return Math.Sqrt(s);
    }

    private readonly record struct JacRow(int[] Cols, double[] Vals);

    /// <summary>Sparse Jacobian rows over the free variables of a cluster.</summary>
    private JacRow[] Jacobian(List<Eq> list, Dictionary<int, int> local)
    {
        var rows = new JacRow[list.Count];
        for (var ei = 0; ei < list.Count; ei++)
        {
            var eq = list[ei];
            var free = eq.Vars.Where(v => !Fixed[v] && local.ContainsKey(v)).ToList();
            var c = new int[free.Count];
            var val = Alloc(free.Count);
            for (var k = 0; k < free.Count; k++)
            {
                var v = free[k];
                var x0 = X[v];
                var h = 1e-7 * Math.Max(1, Math.Abs(x0));
                X[v] = x0 + h;
                var fp = eq.F(X);
                X[v] = x0 - h;
                var fm = eq.F(X);
                X[v] = x0;
                c[k] = local[v];
                var g = (fp - fm) / (2 * h);
                val[k] = double.IsFinite(g) ? g : 0;
            }
            rows[ei] = new JacRow(c, val);
        }
        return rows;
    }

    private bool SolveCluster(List<Eq> clusterEqs, int[] vars, int maxIter)
    {
        var m = clusterEqs.Count;
        var n = vars.Length;
        var local = new Dictionary<int, int>();
        for (var i = 0; i < n; i++) local[vars[i]] = i;
        var r = Alloc(m);
        var rTry = Alloc(m);
        var norm = Residuals(clusterEqs, r);
        if (norm < TOL) return true;
        if (n == 0) return false;
        var lambda = 1e-10;
        // J J^T is stored by rows, each from the first row sharing a variable with
        // it to the diagonal (its envelope, the only part the factorisation
        // touches). A full m x m array cost hundreds of megabytes for a large
        // connected sketch, allocated and cleared on every drag frame.
        var first = new int[m];
        var minRow = new int[n];
        Array.Fill(minRow, -1);
        for (var i = 0; i < m; i++)
        {
            var f = i;
            foreach (var v in clusterEqs[i].Vars)
            {
                if (Fixed[v] || !local.TryGetValue(v, out var k)) continue;
                if (minRow[k] < 0) minRow[k] = i;
                if (minRow[k] < f) f = minRow[k];
            }
            first[i] = f;
        }
        var off = new int[m + 1];
        for (var i = 0; i < m; i++) off[i + 1] = off[i] + i - first[i] + 1;
        int At(int i, int j) => off[i] + j - first[i];
        var A = Alloc(off[m]);
        var y = Alloc(m);
        var dx = Alloc(n);
        var saved = Alloc(n);
        for (var iter = 0; iter < maxIter; iter++)
        {
            var jac = Jacobian(clusterEqs, local);
            var cols = jac.Select(j => j.Cols).ToArray();
            var vals = jac.Select(j => j.Vals).ToArray();
            // A = J J^T, built column-wise to exploit sparsity.
            Array.Clear(A);
            var byCol = new List<(int Row, double V)>[n];
            for (var i = 0; i < n; i++) byCol[i] = new List<(int, double)>();
            for (var i = 0; i < m; i++)
                for (var k = 0; k < cols[i].Length; k++)
                    byCol[cols[i][k]].Add((i, vals[i][k]));
            foreach (var list in byCol)
            {
                for (var a = 0; a < list.Count; a++)
                {
                    var ra = list[a];
                    for (var b = a; b < list.Count; b++)
                    {
                        var rb = list[b];
                        // Rows are listed in order, so rb.row >= ra.row: the lower triangle.
                        A[At(rb.Row, ra.Row)] += ra.V * rb.V;
                    }
                }
            }
            double trace = 0;
            for (var i = 0; i < m; i++) trace += A[At(i, i)];
            var mu = lambda * Math.Max(trace / m, 1e-12);
            for (var i = 0; i < m; i++) A[At(i, i)] += mu;
            Array.Copy(r, y, m);
            if (!CholSolve(A, off, first, y, m)) { lambda *= 100; if (lambda > 1e6) return false; continue; }
            Array.Clear(dx);
            for (var i = 0; i < m; i++)
            {
                var yi = y[i];
                if (yi == 0) continue;
                var c = cols[i]; var v = vals[i];
                for (var k = 0; k < c.Length; k++) dx[c[k]] -= v[k] * yi;
            }
            for (var k = 0; k < n; k++) saved[k] = X[vars[k]];
            // Backtracking line search on the residual norm.
            var alpha = 1.0;
            var improved = false;
            for (var ls = 0; ls < 12; ls++)
            {
                for (var k = 0; k < n; k++) X[vars[k]] = saved[k] + alpha * dx[k];
                var nn = Residuals(clusterEqs, rTry);
                if (nn < norm || nn < TOL)
                {
                    norm = nn;
                    Array.Copy(rTry, r, m);
                    improved = true;
                    break;
                }
                alpha *= 0.5;
            }
            if (!improved)
            {
                for (var k = 0; k < n; k++) X[vars[k]] = saved[k];
                lambda *= 100;
                if (lambda > 1e6) return norm < TOL;
                continue;
            }
            lambda = Math.Max(1e-12, lambda / 10);
            if (norm < TOL) return true;
        }
        return norm < TOL * 100;
    }

    /// <summary>Splits equations into clusters connected through free variables.</summary>
    /// <summary>`eqs` in solving order; `added` in the order the equations were built (for blame).</summary>
    internal List<Cluster> Clusters()
    {
        var parent = new int[nVars];
        for (var i = 0; i < nVars; i++) parent[i] = i;
        int Find(int a)
        {
            while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; }
            return a;
        }
        foreach (var eq in eqs)
        {
            var free = eq.Vars.Where(v => !Fixed[v]).ToList();
            for (var i = 1; i < free.Count; i++)
            {
                var a = Find(free[0]); var b = Find(free[i]);
                if (a != b) parent[a] = b;
            }
        }
        var groups = new Dictionary<int, (List<Eq> Eqs, List<int> Vars, HashSet<int> VarSet)>();
        var orphan = new List<Eq>();
        foreach (var eq in eqs)
        {
            var free = eq.Vars.Where(v => !Fixed[v]).ToList();
            if (free.Count == 0) { orphan.Add(eq); continue; }
            var root = Find(free[0]);
            if (!groups.TryGetValue(root, out var g))
            {
                g = (new List<Eq>(), new List<int>(), new HashSet<int>());
                groups[root] = g;
            }
            g.Eqs.Add(eq);
            foreach (var v in free) if (g.VarSet.Add(v)) g.Vars.Add(v);
        }
        // Equations in the order of the geometry they act on: neighbouring rows
        // of J J^T then overlap, which keeps its envelope (all the Cholesky
        // factorisation touches) narrow. In the order the constraints were added
        // it could span the whole cluster: 2000 chained lines took over a second
        // per drag frame.
        int First(Eq eq) { var m = double.PositiveInfinity; foreach (var v in eq.Vars) if (!Fixed[v] && v < m) m = v; return (int)m; }
        var outp = new List<Cluster>();
        foreach (var g in groups.Values)
        {
            var keyed = g.Eqs.Select((eq, idx) => (Eq: eq, K: First(eq), Idx: idx)).OrderBy(x => x.K).ThenBy(x => x.Idx).ToList();
            outp.Add(new Cluster { Eqs = keyed.Select(x => x.Eq).ToList(), Vars = g.Vars.ToArray(), Added = g.Eqs.ToArray() });
        }
        if (orphan.Count > 0) outp.Add(new Cluster { Eqs = orphan, Vars = Array.Empty<int>(), Added = orphan.ToArray() });
        return outp;
    }

    private bool SolveAll(int maxIter)
    {
        SolveAllCalls++;
        var ok = true;
        foreach (var c in Clusters()) if (!SolveCluster(c.Eqs, c.Vars, maxIter)) ok = false;
        return ok;
    }

    public SolveResult Run()
    {
        var maxIter = opts.MaxIterations ?? 60;
        var drag = opts.Drag;
        var initial = (double[])X.Clone();
        bool converged;
        var folded = new List<string>();
        if (drag is not null)
        {
            var backup = (double[])X.Clone();
            var fixedBackup = (bool[])Fixed.Clone();
            var dragVars = new List<int>();
            if (drag.Kind == "points")
            {
                for (var k = 0; k < drag.Ids.Count; k++)
                {
                    var id = drag.Ids[k];
                    if (!pointVar.TryGetValue(id, out var i) || id == "O") continue;
                    X[i] = drag.Targets[k].X;
                    X[i + 1] = drag.Targets[k].Y;
                    dragVars.Add(i); dragVars.Add(i + 1);
                }
            }
            else
            {
                if (radiusVar.TryGetValue(drag.Id, out var i)) { X[i] = drag.R; dragVars.Add(i); }
            }
            var userFixed = dragVars.Any(v => fixedBackup[v]);
            if (userFixed)
            {
                Array.Copy(backup, X, X.Length);
                converged = SolveAll(maxIter);
            }
            else
            {
                foreach (var v in dragVars) Fixed[v] = true;
                converged = SolveAll(maxIter);
                Array.Copy(fixedBackup, Fixed, Fixed.Length);
                if (!converged)
                {
                    // Cannot reach the target exactly: project back onto the constraints
                    // starting from the dragged position.
                    converged = SolveAll(maxIter);
                    if (!converged) { Array.Copy(backup, X, X.Length); converged = SolveAll(maxIter); }
                }
            }
        }
        else
        {
            // A large angle change solved in one go swings the line along its
            // tangent and lands it far longer than it was (90 degrees more made a
            // free line half as long again, 150 degrees three times as long). Turning
            // there in steps keeps its length close to what it was.
            converged = LargeAngleChange() ? SolveByContinuation(maxIter, true) : false;
            if (!converged) { Array.Copy(initial, X, X.Length); converged = SolveAll(maxIter); }
            // A big change (a dimension well below its old value) can jump to a
            // solution where a fillet or tangent arc folds back over its line. Walk
            // there in small steps from the old shape instead; if the shape still
            // folds, the values cannot be met without inverting it: keep the old
            // shape and report the conflict rather than inverted geometry.
            if (NewCusps(initial).Count > 0)
            {
                // An arc whose radius nothing sets shrinks through zero and flips:
                // first try keeping such radii (they are free, so any value solves).
                var cusps = new List<string>();
                foreach (var attempt in new Func<bool>[] { () => SolveKeepingRadii(maxIter), () => SolveByContinuation(maxIter) })
                {
                    Array.Copy(initial, X, X.Length);
                    converged = attempt();
                    cusps = NewCusps(initial);
                    if (converged && cusps.Count == 0) break;
                }
                if (cusps.Count > 0)
                {
                    Array.Copy(initial, X, X.Length);
                    converged = false;
                    folded = cusps;
                }
            }
        }
        // Constraints that cannot all be met (a relation or dimension that
        // conflicts with the others) leave their geometry where it was, as the
        // cusps above do, and a drag cannot pull it into a compromise either. A
        // least-squares compromise between them distorted the whole shape (a
        // rectangle no longer square, its sides at odd lengths) and spread the
        // blame over every constraint it bent.
        if (!converged) KeepUnsolvedClusters(initial);
        // Overflow (e.g. from an absurd dimension value) must never reach the
        // document as NaN coordinates: keep the geometry as it was instead.
        if (!X.All(double.IsFinite))
        {
            Array.Copy(initial, X, X.Length);
            converged = false;
        }

        var r = Alloc(eqs.Count);
        var residual = Residuals(eqs, r);
        var conflicting = new HashSet<string>();
        for (var i = 0; i < eqs.Count; i++) if (Math.Abs(r[i]) > CONFLICT_TOL && eqs[i].Cid is not null) conflicting.Add(eqs[i].Cid!);
        foreach (var id in folded) conflicting.Add(id);
        foreach (var id in unresolved) conflicting.Add(id);

        var res = new SolveResult
        {
            Converged = converged,
            Residual = residual,
            Status = SketchStatus.under,
            Dof = 0,
            FreeEntities = new HashSet<string>(),
            BadConstraints = new HashSet<string>(conflicting),
            Conflicting = conflicting,
        };
        if (opts.Analyze) Analyze(res);
        if (conflicting.Count > 0) res.Status = SketchStatus.over;
        return res;
    }

    /// <summary>Puts every cluster that still misses one of its equations back where it started.</summary>
    private void KeepUnsolvedClusters(double[] initial)
    {
        foreach (var c in Clusters())
        {
            if (c.Vars.Length == 0) continue;
            var r = Alloc(c.Eqs.Count);
            Residuals(c.Eqs, r);
            if (r.Any(v => Math.Abs(v) > CONFLICT_TOL)) foreach (var v in c.Vars) X[v] = initial[v];
        }
    }

    /// <summary>Whether an angle dimension is far (over 10 degrees) from its value.</summary>
    private bool LargeAngleChange()
    {
        var angles = new HashSet<string>();
        foreach (var c in constraints) if (ConstraintUtil.IsDimension(c) && c.Type == "angle" && !(c.Driven ?? false)) angles.Add(c.Id);
        if (angles.Count == 0) return false;
        return eqs.Any(e => e.Cid is not null && angles.Contains(e.Cid) && Math.Abs(e.F(X)) > (10 * Math.PI) / 180);
    }

    /// <summary>
    /// Solves from the current values towards the real system through blended
    /// systems f(x) - (1 - t) f(x0) for t from 0 to 1 (each solved from the last),
    /// which follows the solution branch of the starting shape.
    /// </summary>
    private bool SolveByContinuation(int maxIter, bool stopOnFailure = false)
    {
        var savedEqs = eqs;
        var r0 = Alloc(savedEqs.Count);
        Residuals(savedEqs, r0);
        const int steps = 16;
        try
        {
            for (var k = 1; k < steps; k++)
            {
                var w = 1 - (double)k / steps;
                var wrapped = new List<Eq>(savedEqs.Count);
                for (var i = 0; i < savedEqs.Count; i++)
                {
                    var e = savedEqs[i];
                    if (r0[i] != 0)
                    {
                        var orig = e.F; var ww = w; var r0i = r0[i];
                        wrapped.Add(new Eq { Vars = e.Vars, Cid = e.Cid, F = x => orig(x) - ww * r0i });
                    }
                    else wrapped.Add(e);
                }
                eqs = wrapped;
                // A step that cannot be met (conflicting constraints) will not lead
                // anywhere better: let the caller solve directly instead of paying
                // for every remaining step.
                if (!SolveAll(maxIter) && stopOnFailure) return false;
            }
        }
        finally
        {
            eqs = savedEqs;
        }
        return SolveAll(maxIter);
    }

    /// <summary>Solves with the radius of every arc in an end-point tangency held.</summary>
    private bool SolveKeepingRadii(int maxIter)
    {
        var savedEqs = eqs;
        var held = new HashSet<string>();
        foreach (var c in constraints)
        {
            if (c.Type != "tangent" || SharedEndPoint(c.Refs) is null) continue;
            foreach (var r in c.Refs) if (Kind(r) == "arc") held.Add(r);
        }
        eqs = new List<Eq>(savedEqs);
        try
        {
            foreach (var id in held)
            {
                var cc = Circ(id);
                if (cc is null) continue;
                var r0 = cc.R(X);
                Add(cc.V, x => cc.R(x) - r0, null);
            }
            if (!SolveAll(maxIter)) return false;
        }
        finally
        {
            eqs = savedEqs;
        }
        return SolveAll(maxIter);
    }

    /// <summary>
    /// Tangent relations between curves sharing an end point (a fillet, a
    /// tangent arc) that leave the point smoothly in the shape `before` but
    /// double back on each other (a cusp) in the current one.
    /// </summary>
    private List<string> NewCusps(double[] before)
    {
        var outp = new List<string>();
        Vec2? Leaving(double[] x, string id, string p)
        {
            if (!entity.TryGetValue(id, out var e)) return null;
            var at = P(p)!.Get(x);
            if (e is SkLine l)
            {
                var q = P(l.A == p ? l.B : l.A)?.Get(x);
                return q is { } qq ? qq - at : null;
            }
            if (e is not SkArc a) return null;
            var c = P(a.C)?.Get(x);
            if (c is null) return null;
            // Arcs run counter-clockwise from a to b.
            var s = a.A == p ? 1 : -1;
            var cc = c.Value;
            return new Vec2(-(at.Y - cc.Y) * s, (at.X - cc.X) * s);
        }
        double? CosAt(double[] x, List<string> refs, string p)
        {
            var u = Leaving(x, refs[0], p); var w = Leaving(x, refs[1], p);
            if (u is null || w is null) return null;
            var uu = u.Value; var ww = w.Value;
            var l = Math.Sqrt(uu.X * uu.X + uu.Y * uu.Y) * Math.Sqrt(ww.X * ww.X + ww.Y * ww.Y);
            return l > 1e-18 ? (uu.X * ww.X + uu.Y * ww.Y) / l : null;
        }
        foreach (var c in constraints)
        {
            if (c.Type != "tangent" || c.Refs.Count != 2) continue;
            var p = SharedEndPoint(c.Refs);
            if (p is null || P(p) is null) continue;
            var was = CosAt(before, c.Refs, p); var now = CosAt(X, c.Refs, p);
            if (was is not null && now is not null && was < 0 && now > 0.5) outp.Add(c.Id);
        }
        return outp;
    }

    /// <summary>Rank analysis: redundant constraints, free variables and entity status.</summary>
    private void Analyze(SolveResult res)
    {
        // Clusters share no free variable, so each is analysed on its own columns
        // (the same reduction as over the whole sketch, block by block). Rows as
        // wide as every free variable of the sketch made each edit of a sketch
        // with a thousand separate shapes take most of a second.
        var undetermined = new byte[nVars];
        var rank = 0;
        var n = 0;
        for (var v = 0; v < nVars; v++) if (!Fixed[v]) { n++; undetermined[v] = 1; }
        foreach (var c in Clusters()) rank += AnalyzeCluster(c.Added, c.Vars, res, undetermined);
        res.Dof = n - rank;
        foreach (var (id, vs) in entityVars)
        {
            if (vs.Any(v => !Fixed[v] && undetermined[v] != 0)) res.FreeEntities.Add(id);
        }
        res.Status = res.BadConstraints.Count > 0 ? SketchStatus.over : res.Dof == 0 ? SketchStatus.full : SketchStatus.under;
    }

    /// <summary>
    /// Row-reduces one cluster's Jacobian in the order its equations were built.
    /// A row that reduces to zero is redundant and is blamed on the later
    /// constraint. Clears `undetermined` for the variables the cluster fixes and
    /// returns its rank.
    ///
    /// The basis is kept fully reduced (a pivot column is zero in every other
    /// basis row) and sparse. Pivots go to a column no basis row uses yet when
    /// one is large enough, so reducing the basis adds no entries: always taking
    /// the largest entry filled every row of a long dimensioned chain, which took
    /// seconds and hundreds of megabytes per edit at a thousand lines.
    /// </summary>
    private int AnalyzeCluster(Eq[] clusterEqs, int[] vars, SolveResult res, byte[] undetermined)
    {
        var local = new Dictionary<int, int>();
        for (var i = 0; i < vars.Length; i++) local[vars[i]] = i;
        var n = vars.Length;
        var jac = Jacobian(clusterEqs.ToList(), local);
        var cols = jac.Select(j => j.Cols).ToArray();
        var vals = jac.Select(j => j.Vals).ToArray();
        var bCols = new List<int[]>();
        var bVals = new List<double[]>();
        var pivots = new List<int>();
        var pivotRow = new int[n];
        Array.Fill(pivotRow, -1);
        /// <summary>Basis rows with a non-zero in each (non-pivot) column.</summary>
        var holders = new HashSet<int>[n];
        for (var i = 0; i < n; i++) holders[i] = new HashSet<int>();
        var row = Alloc(n);
        var mark = new byte[n];
        var touched = new List<int>();
        void Touch(int c) { if (mark[c] == 0) { mark[c] = 1; touched.Add(c); } }
        void Clear() { foreach (var c in touched) { row[c] = 0; mark[c] = 0; } touched.Clear(); }
        for (var i = 0; i < clusterEqs.Length; i++)
        {
            for (var k = 0; k < cols[i].Length; k++) { Touch(cols[i][k]); row[cols[i][k]] += vals[i][k]; }
            var scale = 0.0;
            foreach (var c in touched) scale = Math.Max(scale, Math.Abs(row[c]));
            if (scale < 1e-12)
            {
                if (clusterEqs[i].Cid is not null) res.BadConstraints.Add(clusterEqs[i].Cid!);
                Clear();
                continue;
            }
            // Subtracting a basis row adds entries only in non-pivot columns, so
            // the pivot columns the row starts with are all there is to clear.
            foreach (var c in touched.ToList())
            {
                var bi = pivotRow[c]; var f = row[c];
                if (bi < 0 || f == 0) continue;
                var bc = bCols[bi]; var bv = bVals[bi];
                for (var k = 0; k < bc.Length; k++) { Touch(bc[k]); row[bc[k]] -= f * bv[k]; }
                row[c] = 0;
            }
            var best = 0.0;
            foreach (var c in touched) best = Math.Max(best, Math.Abs(row[c]));
            if (best < 1e-8 * scale)
            {
                if (clusterEqs[i].Cid is not null) res.BadConstraints.Add(clusterEqs[i].Cid!);
                Clear();
                continue;
            }
            var piv = -1; var pivUsers = int.MaxValue; var pivMag = 0.0;
            foreach (var c in touched)
            {
                var a = Math.Abs(row[c]);
                if (a < 0.1 * best) continue;
                var users = holders[c].Count;
                if (users < pivUsers || (users == pivUsers && a > pivMag)) { piv = c; pivUsers = users; pivMag = a; }
            }
            var inv = 1 / row[piv];
            var nc = new List<int>(); var nv = new List<double>();
            foreach (var c in touched)
            {
                if (c == piv) { nc.Add(c); nv.Add(1); } else if (row[c] != 0) { nc.Add(c); nv.Add(row[c] * inv); }
            }
            Clear();
            var idx = pivots.Count;
            // Keep the basis fully reduced: clear the new pivot column elsewhere.
            foreach (var bi in holders[piv].ToList())
            {
                var bc = bCols[bi]; var bv = bVals[bi];
                var pivIdx = Array.IndexOf(bc, piv);
                var f = pivIdx >= 0 ? bv[pivIdx] : 0.0;
                for (var k = 0; k < bc.Length; k++) { Touch(bc[k]); row[bc[k]] = bv[k]; }
                for (var k = 0; k < nc.Count; k++) { Touch(nc[k]); row[nc[k]] -= f * nv[k]; }
                row[piv] = 0;
                var oc = new List<int>(); var ov = new List<double>();
                foreach (var c in touched) if (row[c] != 0) { oc.Add(c); ov.Add(row[c]); }
                foreach (var c in bc) if (c != pivots[bi]) holders[c].Remove(bi);
                foreach (var c in oc) if (c != pivots[bi]) holders[c].Add(bi);
                bCols[bi] = oc.ToArray();
                bVals[bi] = ov.ToArray();
                Clear();
            }
            bCols.Add(nc.ToArray());
            bVals.Add(nv.ToArray());
            pivots.Add(piv);
            pivotRow[piv] = idx;
            foreach (var c in nc) if (c != piv) holders[c].Add(idx);
        }
        for (var bi = 0; bi < pivots.Count; bi++)
        {
            var bc = bCols[bi]; var bv = bVals[bi];
            var free = false;
            for (var k = 0; k < bc.Length; k++) if (bc[k] != pivots[bi] && Math.Abs(bv[k]) > 1e-7) { free = true; break; }
            if (!free) undetermined[vars[pivots[bi]]] = 0;
        }
        return pivots.Count;
    }

    /// <summary>Writes solved coordinates back into the entity objects.</summary>
    public void WriteBack()
    {
        foreach (var e in entities)
        {
            if (e is SkPoint p)
            {
                var i = pointVar[e.Id];
                p.X = X[i];
                p.Y = X[i + 1];
            }
            else if (e is SkCircle c) c.R = Math.Abs(X[radiusVar[e.Id]]);
        }
    }

    private static Vec2 Dir(Vec2 a, Vec2 b) => new(b.X - a.X, b.Y - a.Y);
    private static double Len(Vec2 a, Vec2 b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    /// <summary>Signed distance from p to the infinite line through a and b.</summary>
    private static double SignedDist(Vec2 p, Vec2 a, Vec2 b)
    {
        var dx = b.X - a.X; var dy = b.Y - a.Y;
        var l = Math.Sqrt(dx * dx + dy * dy);
        if (l == 0) l = 1e-12;
        return (dx * (p.Y - a.Y) - dy * (p.X - a.X)) / l;
    }

    /// <summary>
    /// Signed distance from p to a spline through pts: the distance along the
    /// normal at the closest point. Past an open end it is the distance to the end
    /// tangent, so the residual stays smooth there (like a line's infinite
    /// extension).
    /// </summary>
    public static double SplineSignedDist(Vec2 p, List<Vec2> pts)
    {
        var bz = SketchGeom.SplineBeziers(pts);
        if (bz.Count == 0) return 0;
        // Coarse search for the closest segment and parameter.
        var bi = 0; var bt = 0.0; var bd = double.PositiveInfinity;
        const int N = 16;
        for (var i = 0; i < bz.Count; i++)
        {
            for (var j = 0; j <= N; j++)
            {
                var q = SketchGeom.BezierPoint(bz[i], (double)j / N);
                var d = (q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y);
                if (d < bd) { bd = d; bi = i; bt = (double)j / N; }
            }
        }
        // Newton refinement of (B(t) - p) . B'(t) = 0 within that segment.
        var b = bz[bi];
        var t = bt;
        for (var it = 0; it < 30; it++)
        {
            var q = SketchGeom.BezierPoint(b, t); var d1 = BezD1(b, t); var d2 = BezD2(b, t);
            var ex = q.X - p.X; var ey = q.Y - p.Y;
            var g = ex * d1.X + ey * d1.Y;
            var h = d1.X * d1.X + d1.Y * d1.Y + ex * d2.X + ey * d2.Y;
            if (!(h > 0)) break;
            var nt = Math.Min(1, Math.Max(0, t - g / h));
            var done = Math.Abs(nt - t) < 1e-15;
            t = nt;
            if (done) break;
        }
        var qf = SketchGeom.BezierPoint(b, t); var d1f = BezD1(b, t);
        var l = Math.Sqrt(d1f.X * d1f.X + d1f.Y * d1f.Y);
        if (l < 1e-12) return Math.Sqrt((p.X - qf.X) * (p.X - qf.X) + (p.Y - qf.Y) * (p.Y - qf.Y));
        return (d1f.X * (p.Y - qf.Y) - d1f.Y * (p.X - qf.X)) / l;
    }

    private static Vec2 BezD1(Vec2[] b, double t)
    {
        var u = 1 - t;
        var a = 3 * u * u; var c = 6 * u * t; var d = 3 * t * t;
        return new Vec2(
            a * (b[1].X - b[0].X) + c * (b[2].X - b[1].X) + d * (b[3].X - b[2].X),
            a * (b[1].Y - b[0].Y) + c * (b[2].Y - b[1].Y) + d * (b[3].Y - b[2].Y));
    }

    private static Vec2 BezD2(Vec2[] b, double t)
    {
        var u = 1 - t;
        return new Vec2(
            6 * u * (b[2].X - 2 * b[1].X + b[0].X) + 6 * t * (b[3].X - 2 * b[2].X + b[1].X),
            6 * u * (b[2].Y - 2 * b[1].Y + b[0].Y) + 6 * t * (b[3].Y - 2 * b[2].Y + b[1].Y));
    }

    /// <summary>
    /// In-place Cholesky solve of a symmetric positive definite system stored by
    /// rows of its lower triangle, row i holding columns first[i]..i from off[i].
    /// Nothing left of a row's first entry fills in, so the factor fits in the
    /// same storage, at a fraction of the dense cost for the near-banded systems
    /// of chained sketch geometry.
    /// </summary>
    private static bool CholSolve(double[] A, int[] off, int[] first, double[] b, int n)
    {
        for (var i = 0; i < n; i++)
        {
            var fi = first[i]; var oi = off[i] - fi;
            for (var j = fi; j <= i; j++)
            {
                var fj = first[j]; var oj = off[j] - fj;
                var s = A[oi + j];
                for (var k = Math.Max(fi, fj); k < j; k++) s -= A[oi + k] * A[oj + k];
                if (j < i) A[oi + j] = s / A[oj + j];
                else
                {
                    if (s <= 1e-300) return false;
                    A[oi + i] = Math.Sqrt(s);
                }
            }
        }
        for (var i = 0; i < n; i++)
        {
            var oi = off[i] - first[i];
            var t = b[i];
            for (var k = first[i]; k < i; k++) t -= A[oi + k] * b[k];
            b[i] = t / A[oi + i];
        }
        for (var i = n - 1; i >= 0; i--)
        {
            var oi = off[i] - first[i];
            var xi = b[i] / A[oi + i];
            b[i] = xi;
            for (var k = first[i]; k < i; k++) b[k] -= A[oi + k] * xi;
        }
        return true;
    }
}

public static class Solver
{
    /// <summary>Convenience: solve a sketch in place and return the analysis.</summary>
    public static SolveResult SolveSketch(List<SkEntity> entities, List<SkConstraint> constraints, SolveOptions opts)
    {
        var sys = new SketchSystem(entities, constraints, opts);
        var res = sys.Run();
        sys.WriteBack();
        return res;
    }
}
