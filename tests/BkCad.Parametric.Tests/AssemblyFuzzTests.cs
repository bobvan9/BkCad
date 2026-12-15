// Ported from reference/everything/src/parametric/tests/assembly-fuzz.test.ts (AGPL-3.0-only).
// Random small assemblies (a fixed seed each): plain and mechanical mates with
// limits, gears, racks, screws, slots, width, cams and universal joints between
// 3 to 8 components, one of them grounded. Every one must keep the invariants:
// the degrees of freedom are the rank deficiency of the mates' Jacobian, every
// motion called free keeps the mates (to second order), nothing turns NaN or
// throws, solving again where it was saved changes nothing, and a motion study
// on each hinge or slider stays within every limit and stops with a message.

using System.Globalization;
using System.Text.RegularExpressions;
using BkCad.Parametric;
using BkCad.Parametric.Assembly;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class AssemblyFuzzTests
{
    private static readonly Vec3 Z = new(0, 0, 1);
    private static readonly Vec3 X = new(1, 0, 0);

    private static Func<double> Rng(int seed)
    {
        var s = unchecked((uint)seed);
        return () =>
        {
            s = unchecked(s * 1664525u + 1013904223u);
            return s / 4294967296.0;
        };
    }

    private static T Pick<T>(Func<double> r, IReadOnlyList<T> a) => a[(int)Math.Floor(r() * a.Count)];

    private static (List<SolverBody> Bodies, List<SolverMate> Mates) MakeAssembly(int seed)
    {
        var r = Rng(seed);
        var nb = 3 + (int)Math.Floor(r() * 6);
        var bodies = new List<SolverBody>
        {
            new() { Id = "g", Fixed = true, Placement = new Placement { P = Vec3.Zero, Q = Quat.Identity }, Center = Vec3.Zero },
        };
        for (var i = 1; i < nb; i++)
        {
            var q = Vec.QNormalize(new Quat(r() - 0.5, r() - 0.5, r() - 0.5, 1 + r()));
            var fixedFlag = r() < 0.1;
            var px = (r() - 0.5) * 80; var py = (r() - 0.5) * 80; var pz = (r() - 0.5) * 80;
            var q0 = r() < 0.5;
            var cx = r() * 10; var cy = r() * 10; var cz = r() * 10;
            bodies.Add(new SolverBody
            {
                Id = $"b{i}",
                Fixed = fixedFlag,
                Placement = new Placement { P = new Vec3(px, py, pz), Q = q0 ? Quat.Identity : q },
                Center = new Vec3(cx, cy, cz),
            });
        }
        var pl = bodies.ToDictionary(b => b.Id, b => b.Placement);
        Placement Rel(string a, string b) => AssemblySolver.RelativePlacement(pl[a], pl[b]);
        Geo Axis(Vec3 p, Vec3? d = null, double rad = 2) => new AxisGeo { P = p, D = d ?? Z, R = rad, Surface = "cylinder" };
        Geo Plane(Vec3 o, Vec3 n) => new PlaneGeo { O = o, N = n };
        Geo Line(Vec3 p, Vec3 d) => new LineGeo { P = p, D = d };
        var mates = new List<SolverMate>();
        var nm = 1 + (int)Math.Floor(r() * (nb + 2));
        var k = 0;
        for (var i = 0; i < nm; i++)
        {
            var ids = bodies.Select(b => b.Id).ToList();
            var a = Pick(r, ids);
            var b = Pick(r, ids);
            if (b == a) b = ids[(ids.IndexOf(a) + 1) % ids.Count];
            var mid = $"m{++k}";
            var aligned = r() < 0.7;
            var flip = r() < 0.2;
            SolverLimit Lim(double lo, double hi)
            {
                var x = lo + r() * (hi - lo);
                var y = lo + r() * (hi - lo);
                return r() < 0.15 ? new SolverLimit(x, x) : new SolverLimit(Math.Min(x, y), Math.Max(x, y));
            }
            var types = new[] { "coincident", "concentric", "distance", "angle", "parallel", "hinge", "hinge", "slider", "gear", "rackPinion", "screw", "width", "slot", "cam", "universal", "distance", "angle" };
            var t = Pick(r, types);
            Vec3 P() => new(Js.Round((r() - 0.5) * 20), Js.Round((r() - 0.5) * 20), Js.Round((r() - 0.5) * 20));
            Vec3 N() => Pick(r, new[] { X, Z, new Vec3(0, 1, 0), new Vec3(0, 0, -1), new Vec3(-1, 0, 0) });
            SolverMate m;
            switch (t)
            {
                case "coincident":
                case "parallel":
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = 0, Flip = flip, A = new SolverEntity(a, Plane(P(), N())), B = new SolverEntity(b, Plane(P(), N())) };
                    break;
                case "concentric":
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = 0, Flip = flip, A = new SolverEntity(a, Axis(P(), N())), B = new SolverEntity(b, Axis(P(), N())) };
                    break;
                case "distance":
                {
                    var value = r() * 30;
                    Geo ga = r() < 0.5 ? Plane(P(), N()) : new PointGeo { P = P() };
                    Geo gb = r() < 0.5 ? Plane(P(), N()) : new PointGeo { P = P() };
                    SolverLimit? limit = r() < 0.6 ? Lim(-10, 40) : null;
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = value, Flip = flip, A = new SolverEntity(a, ga), B = new SolverEntity(b, gb), Limit = limit };
                    break;
                }
                case "angle":
                {
                    var value = r() * 180;
                    var ga = Plane(P(), N());
                    var gb = Plane(P(), N());
                    SolverLimit? limit = r() < 0.6 ? Lim(0, 180) : null;
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = value, Flip = flip, A = new SolverEntity(a, ga), B = new SolverEntity(b, gb), Limit = limit };
                    break;
                }
                case "hinge":
                {
                    var ga = Axis(P());
                    var gb = Axis(P());
                    var aligned2 = r() < 0.3;
                    Placement? relp = null; SolverLimit? hlim = null;
                    if (r() < 0.5) { relp = Rel(a, b); hlim = Lim(-200, 200); }
                    m = new SolverMate
                    {
                        Id = mid, Type = t, Aligned = aligned, Value = 0, Flip = flip,
                        A = new SolverEntity(a, ga), B = new SolverEntity(b, gb),
                        A2 = new SolverEntity(a, Plane(Vec3.Zero, Z)), B2 = new SolverEntity(b, Plane(Vec3.Zero, new Vec3(0, 0, -1))),
                        Aligned2 = aligned2, Rel = relp, Limit = hlim,
                    };
                    break;
                }
                case "slider":
                {
                    var relp = Rel(a, b);
                    var ga = Line(P(), X);
                    var gb = Line(P(), X);
                    SolverLimit? limit = r() < 0.5 ? Lim(-30, 30) : null;
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = 0, Flip = flip, Rel = relp, A = new SolverEntity(a, ga), B = new SolverEntity(b, gb), Limit = limit };
                    break;
                }
                case "gear":
                {
                    var value = 5 + r() * 40;
                    var value2 = 5 + r() * 40;
                    var reverse = r() < 0.3;
                    var ga = Axis(P());
                    var gb = Axis(P(), r() < 0.3 ? X : Z);
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = value, Flip = flip, Value2 = value2, Reverse = reverse, A = new SolverEntity(a, ga), B = new SolverEntity(b, gb) };
                    break;
                }
                case "rackPinion":
                {
                    var value = 5 + r() * 40;
                    var by = r() < 0.3 ? "revolution" : null;
                    var ga = Axis(P());
                    var gb = Line(P(), Pick(r, new[] { X, new Vec3(0, 1, 0), Z }));
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = value, Flip = flip, By = by, A = new SolverEntity(a, ga), B = new SolverEntity(b, gb) };
                    break;
                }
                case "screw":
                {
                    var value = (r() - 0.5) * 6;
                    var ga = Axis(P());
                    var gb = Axis(P());
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = value, Flip = flip, A = new SolverEntity(a, ga), B = new SolverEntity(b, gb) };
                    break;
                }
                case "width":
                {
                    var w = 5 + r() * 10;
                    var tw = r() * 8;
                    m = new SolverMate
                    {
                        Id = mid, Type = t, Aligned = aligned, Value = 0, Flip = flip,
                        A = new SolverEntity(a, Plane(new Vec3(-w, 0, 0), X)),
                        A2 = new SolverEntity(a, Plane(new Vec3(w, 0, 0), new Vec3(-1, 0, 0))),
                        B = new SolverEntity(b, Plane(new Vec3(-tw, 0, 0), new Vec3(-1, 0, 0))),
                        B2 = new SolverEntity(b, Plane(new Vec3(tw, 0, 0), X)),
                    };
                    break;
                }
                case "slot":
                {
                    var ga = Axis(new Vec3(0, 0, 0));
                    var x2 = r() < 0.1 ? 0.0 : 5 + r() * 30;
                    var ga2 = Axis(new Vec3(x2, 0, 0));
                    Geo gb = r() < 0.5 ? Axis(P()) : new PointGeo { P = P() };
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = 0, Flip = flip, A = new SolverEntity(a, ga), A2 = new SolverEntity(a, ga2), B = new SolverEntity(b, gb) };
                    break;
                }
                case "cam":
                {
                    ProfileGeo prof;
                    if (r() < 0.5)
                    {
                        var cy = -3 - r() * 5;
                        var rad = 10 + r() * 10;
                        prof = AssemblySolver.CamProfile(Z, new[] { new ProfileArc { C = new Vec3(0, cy, 0), R = rad } }, Array.Empty<Vec3>());
                    }
                    else
                    {
                        var p4x = r() < 0.3 ? 0.0 : -10;
                        var p4y = r() < 0.3 ? 4.0 : 10;
                        prof = AssemblySolver.CamProfile(Z, Array.Empty<ProfileArc>(), new[] { new Vec3(-10, -10, 0), new Vec3(10, -10, 0), new Vec3(10, 10, 0), new Vec3(p4x, p4y, 0) });
                    }
                    var opts = new Geo[] { new PointGeo { P = P() }, Axis(P(), Z, 3), Plane(P(), new Vec3(0, -1, 0)), Plane(P(), Z) };
                    var gb = Pick(r, opts);
                    m = new SolverMate { Id = mid, Type = t, Aligned = aligned, Value = 0, Flip = flip, A = new SolverEntity(a, prof), B = new SolverEntity(b, gb) };
                    break;
                }
                default:
                {
                    var relp = Rel(a, b);
                    var ga = Axis(P());
                    var bp = P();
                    var bd = r() < 0.5 ? Z : Vec.Normalize(new Vec3(0.3, 0, 1));
                    var gb = Axis(bp, bd);
                    string? by = null;
                    var value = 0.0;
                    if (r() < 0.3) { by = "point"; value = r() * 10; }
                    m = new SolverMate { Id = mid, Type = "universal", Aligned = aligned, Value = value, Flip = flip, Rel = relp, A = new SolverEntity(a, ga), B = new SolverEntity(b, gb), By = by };
                    break;
                }
            }
            mates.Add(m);
        }
        return (bodies, mates);
    }

    private static bool FinitePl(IEnumerable<Placement> pls) => pls.All(p =>
        double.IsFinite(p.P.X) && double.IsFinite(p.P.Y) && double.IsFinite(p.P.Z) &&
        double.IsFinite(p.Q.X) && double.IsFinite(p.Q.Y) && double.IsFinite(p.Q.Z) && double.IsFinite(p.Q.W));

    private static double Hypot(double[] xs) => Math.Sqrt(xs.Sum(v => v * v));

    private static Placement PlacementWith(Placement @base, Vec3 center, double[] x, double L)
    {
        var dq = AssemblySolver.RotVecQuat(new Vec3(x[3], x[4], x[5]));
        var c = AssemblySolver.ApplyPlacement(@base, center);
        var p = Vec.Add(Vec.Add(Vec.QRotate(dq, Vec.Sub(@base.P, c)), c), new Vec3(x[0] * L, x[1] * L, x[2] * L));
        return new Placement { P = p, Q = Vec.QNormalize(Vec.QMul(dq, @base.Q)) };
    }

    private static void FuzzOne(int seed, List<string> log)
    {
        var (bodies, mates) = MakeAssembly(seed);
        const double L = 100;
        var s = new MateSolver(bodies, mates);
        AnalysisResult an;
        try { an = s.Analyze(new SolveOptions { Scale = L }); }
        catch (Exception e) { log.Add($"seed {seed}: analyze threw {e}"); return; }
        if (!FinitePl(an.Placements.Values)) { log.Add($"seed {seed}: non-finite placements"); return; }
        // (a) DOF vs rank of an independent Jacobian of the active mates (all floating bodies).
        var active = mates.Where(m => !an.Conflicts.Contains(m.Id) && !an.Invalid.ContainsKey(m.Id)).ToList();
        var floating = bodies.Where(b => !b.Fixed).ToList();
        var n = floating.Count * 6;
        var pl = an.Placements;
        var rows = new List<double[]>();
        bool AllHold()
        {
            foreach (var m in active)
            {
                var r1 = s.MateResidual(m, pl, L, pl, true) ?? new[] { double.PositiveInfinity };
                if (!r1.All(v => Math.Abs(v) < 1e-6)) return false;
            }
            return true;
        }
        var allHold = AllHold();
        foreach (var m in active)
        {
            var r0 = s.MateResidual(m, pl, L, pl, false) ?? Array.Empty<double>();
            var blk = r0.Select(_ => new double[n]).ToArray();
            for (var bi = 0; bi < floating.Count; bi++)
            {
                var b = floating[bi];
                for (var j = 0; j < 6; j++)
                {
                    var x = new double[6];
                    x[j] = 1e-6;
                    var p1 = new Dictionary<string, Placement>(pl) { [b.Id] = PlacementWith(pl[b.Id], b.Center ?? Vec3.Zero, x, L) };
                    var rp = s.MateResidual(m, p1, L, pl, false) ?? Array.Empty<double>();
                    x[j] = -1e-6;
                    var p2 = new Dictionary<string, Placement>(pl) { [b.Id] = PlacementWith(pl[b.Id], b.Center ?? Vec3.Zero, x, L) };
                    var rm = s.MateResidual(m, p2, L, pl, false) ?? Array.Empty<double>();
                    for (var i = 0; i < r0.Length; i++) blk[i][bi * 6 + j] = (rp[i] - rm[i]) / 2e-6;
                }
            }
            rows.AddRange(blk);
        }
        var dof = n - AssemblyLinalg.MatrixRank(rows, n);
        // Every motion the rank calls free keeps the mates to second order (a residual with a vanishing gradient would not).
        if (allHold && n > 0)
        {
            var (_, basis) = AssemblyLinalg.NullSpace(rows, n);
            foreach (var v in basis)
            {
                var mx = v.Max(x => Math.Abs(x));
                var moved = new Dictionary<string, Placement>(pl);
                for (var bi = 0; bi < floating.Count; bi++)
                {
                    var b = floating[bi];
                    var slice = new double[6];
                    for (var j = 0; j < 6; j++) slice[j] = (v[bi * 6 + j] / mx) * 1e-4;
                    moved[b.Id] = PlacementWith(pl[b.Id], b.Center ?? Vec3.Zero, slice, L);
                }
                var worst = 0.0; var who = "";
                foreach (var m in active)
                {
                    if (m.Type == "cam") continue;
                    var rr = s.MateResidual(m, moved, L, pl, false) ?? Array.Empty<double>();
                    foreach (var x in rr)
                        if (Math.Abs(x) > worst) { worst = Math.Abs(x); who = $"{m.Id} {m.Type}"; }
                }
                if (worst > 1e-5)
                {
                    log.Add($"seed {seed}: a free motion breaks {who} by {worst.ToString("0.00e+0", CultureInfo.InvariantCulture)}");
                    break;
                }
            }
        }
        if (dof != an.Dof && allHold) log.Add($"seed {seed}: dof {an.Dof} reported, rank says {dof} (status {an.Status}, types {string.Join(",", active.Select(m => m.Type))})");
        // (b) drags never produce NaN or throw.
        var r = Rng(seed + 7);
        foreach (var b in floating.Take(3))
        {
            var isMove = r() < 0.5;
            DragGoal drag;
            if (isMove)
            {
                var tx = (r() - 0.5) * 100; var ty = (r() - 0.5) * 100; var tz = (r() - 0.5) * 100;
                drag = new MoveDragGoal { Body = b.Id, Local = Vec3.Zero, Target = new Vec3(tx, ty, tz) };
            }
            else
            {
                drag = new RotateDragGoal { Body = b.Id, Q = Vec.QNormalize(new Quat(r() - 0.5, r() - 0.5, r() - 0.5, r())) };
            }
            try
            {
                var d = s.Solve(new SolveOptions { Scale = L, Drag = drag, MaxIter = 25 }, active, pl);
                if (!FinitePl(d.Placements.Values)) log.Add($"seed {seed}: drag gave non-finite placements");
            }
            catch (Exception e) { log.Add($"seed {seed}: drag threw {e}"); }
        }
        // (c) solving again from the solved (saved) placements keeps them.
        if (an.Status != "over" && allHold)
        {
            var again = new MateSolver(bodies.Select(b => b.WithPlacement(pl[b.Id])).ToList(), mates).Analyze(new SolveOptions { Scale = L });
            var worst = 0.0;
            foreach (var (id, p) in again.Placements)
            {
                var q = pl[id];
                var qMinus = new[] { p.Q.X - q.Q.X, p.Q.Y - q.Q.Y, p.Q.Z - q.Q.Z, p.Q.W - q.Q.W };
                var qPlus = new[] { p.Q.X + q.Q.X, p.Q.Y + q.Q.Y, p.Q.Z + q.Q.Z, p.Q.W + q.Q.W };
                worst = Math.Max(worst, Math.Max(Vec.Len(Vec.Sub(p.P, q.P)), Math.Min(Hypot(qMinus), Hypot(qPlus))));
            }
            if (worst > 1e-3) log.Add($"seed {seed}: re-solve moved by {worst.ToString("0.00e+0", CultureInfo.InvariantCulture)}");
            if (again.Dof != an.Dof || again.Status != an.Status) log.Add($"seed {seed}: re-solve status {an.Status}/{an.Dof} -> {again.Status}/{again.Dof}");
        }
        // (d) a motion study over each hinge or slider.
        foreach (var m in active.Where(x => x.Type == "hinge" || x.Type == "slider").ToList())
        {
            if (mates.All(x => ReferenceEquals(x, m))) continue;
            var kind = m.Type == "hinge" ? "rotary" : "linear";
            var motor = new MotorInput
            {
                Id = "mo", Name = "Motor", Kind = kind, On = m,
                At = Motion.ProfileOf(kind, new ProfileValues { Profile = "oscillate", Amplitude = m.Type == "hinge" ? 120 : 25, Frequency = 0.5 }, 2),
            };
            if (m.A.Body is not null && m.B.Body is not null && bodies.Find(b => b.Id == m.A.Body)?.Fixed == true && bodies.Find(b => b.Id == m.B.Body)?.Fixed == true) continue;
            MotionResult res;
            try
            {
                res = Motion.ComputeMotion(new MotionSetup
                {
                    Bodies = bodies.Select(b => b.WithPlacement(pl[b.Id])).ToList(),
                    Mates = active,
                    Motors = new[] { motor },
                    Duration = 2,
                    Fps = 15,
                    Scale = L,
                    Names = mates.ToDictionary(x => x.Id, x => $"Mate {x.Id}"),
                });
            }
            catch (Exception e) { log.Add($"seed {seed}: motion threw {e}"); continue; }
            if (!res.Frames.All(f => FinitePl(f.Values))) log.Add($"seed {seed}: motion NaN");
            if (res.Stop is not null && (string.IsNullOrEmpty(res.Stop.Message) || Regex.IsMatch(res.Stop.Message, "undefined|NaN")))
                log.Add($"seed {seed}: bad stop message {res.Stop.Message}");
            foreach (var x in active)
            {
                if (x.Limit is null) continue;
                foreach (var f in res.Frames)
                {
                    var v = AssemblySolver.MateMeasure(x, f, L);
                    if (v is null) continue;
                    var val = v.Value.Value;
                    double lo = x.Limit.Value.Min, hi = x.Limit.Value.Max;
                    if (x.Type == "hinge")
                    {
                        if (hi - lo >= 360) continue;
                        var mid = (lo + hi) / 2;
                        val = mid + ((((val - mid + 180) % 360) + 360) % 360) - 180;
                    }
                    var tol = 1e-3;
                    if (x.Type == "angle" || x.Type == "distance" || x.Type == "slider" || x.Type == "hinge")
                    {
                        if (x.Type == "distance" && lo < 0 && !(x.A.Geo.Kind == "plane" || x.B.Geo.Kind == "plane")) continue;
                        if (val < lo - tol || val > hi + tol)
                        {
                            log.Add($"seed {seed}: {x.Type} limit [{lo.ToString("F2", CultureInfo.InvariantCulture)}, {hi.ToString("F2", CultureInfo.InvariantCulture)}] exceeded: {val.ToString("F4", CultureInfo.InvariantCulture)} (motor on {m.Type} {m.Id}, frame ok)");
                            break;
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void RandomAssembliesKeepTheSolverInvariants()
    {
        var log = new List<string>();
        // Seeds 5, 187 (and 402) and 2107 found a rack checked where it started, bevel gears flipping sense and a turned-over slider.
        foreach (var seed in Enumerable.Range(1, 40).Concat(new[] { 187, 402, 2107 })) FuzzOne(seed, log);
        Assert.Empty(log);
    }
}
