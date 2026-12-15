// Ported from reference/everything/src/parametric/src/assembly/motion.ts (AGPL-3.0-only).
// Motion studies: an assembly's mechanism driven by motors over time.
//
// Each frame is a solve of the mates from the frame before (a warm start),
// with the motors as hard goals: a rotary motor turns its component by what
// its profile turns it in that frame, a linear motor moves it, a mate driver
// sets its mate's value. Coupling mates (gears, racks, screws) measure motion
// from the frame before, so their turns add up over the study. A frame that
// cannot be solved stops the study: a limit is reached, or the mechanism
// locks up (the motors ask for a motion the mates do not allow).
//
// Results come from the frames: positions of a point of a component, its
// turn, or what a mate measures, with velocities and accelerations by finite
// differences.

using System.Collections;
using System.Globalization;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assembly;

/// <summary>A motor ready to run: what it moves and its motion over time.</summary>
public sealed record MotorInput
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>rotary | linear | mate</summary>
    public string Kind { get; init; } = "rotary";
    /// <summary>Rotary and linear: the component moved, and the axis or direction entity (on it, or on another component).</summary>
    public string? Body { get; init; }
    public SolverEntity? Entity { get; init; }
    /// <summary>Mate driver: the mate whose value it sets.</summary>
    public string? Mate { get; init; }
    /// <summary>A rotary motor on a hinge, a linear one on a slider: it turns or slides the mate's second component relative to its first.</summary>
    public SolverMate? On { get; init; }
    /// <summary>Rotary: the turn (radians); linear: the travel (mm), from the start of the study. Mate driver: the mate's value (mm or degrees).</summary>
    public Func<double, double> At { get; init; } = _ => 0;
}

/// <summary>Numbers of a motor's profile, evaluated (degrees, mm, seconds, Hz).</summary>
public sealed class ProfileValues
{
    /// <summary>constant | oscillate | ramp</summary>
    public string Profile { get; init; } = "constant";
    public double? Speed { get; init; }
    public bool? Rpm { get; init; }
    public double? Amplitude { get; init; }
    public double? Frequency { get; init; }
    public double? From { get; init; }
    public double? To { get; init; }
    public bool? Reverse { get; init; }
}

public sealed record MotionSetup
{
    public IReadOnlyList<SolverBody> Bodies { get; init; } = Array.Empty<SolverBody>();
    /// <summary>The mates that hold (conflicting and broken ones left out).</summary>
    public IReadOnlyList<SolverMate> Mates { get; init; } = Array.Empty<SolverMate>();
    public IReadOnlyList<MotorInput> Motors { get; init; } = Array.Empty<MotorInput>();
    public double Duration { get; init; }
    public double Fps { get; init; }
    /// <summary>The assembly's size (see SolveOptions.Scale).</summary>
    public double Scale { get; init; }
    /// <summary>Names of mates and motors, for the messages.</summary>
    public IReadOnlyDictionary<string, string>? Names { get; init; }
}

public sealed class MotionStop
{
    /// <summary>Seconds.</summary>
    public double Time { get; init; }
    /// <summary>limit | locked</summary>
    public string Kind { get; init; } = "locked";
    public string Message { get; init; } = "";
    /// <summary>The mate whose limit was reached, or that could not hold.</summary>
    public string? Mate { get; init; }
}

/// <summary>A frame of a study: the placements as a map, with a fallback to the first frame for the components it leaves out.</summary>
public sealed class MotionFrame : IReadOnlyDictionary<string, Placement>
{
    private readonly Dictionary<string, Placement> moved;
    private readonly IReadOnlyDictionary<string, Placement>? first;

    public MotionFrame(Dictionary<string, Placement> moved, IReadOnlyDictionary<string, Placement>? first = null)
    {
        this.moved = moved;
        this.first = first;
    }

    public Placement? Get(string id) => moved.TryGetValue(id, out var p) ? p : first is not null && first.TryGetValue(id, out var f) ? f : null;

    public bool TryGetValue(string key, out Placement value)
    {
        if (moved.TryGetValue(key, out var p)) { value = p; return true; }
        if (first is not null && first.TryGetValue(key, out var f)) { value = f; return true; }
        value = null!;
        return false;
    }

    public bool ContainsKey(string key) => moved.ContainsKey(key) || (first is not null && first.ContainsKey(key));
    public Placement this[string key] => TryGetValue(key, out var v) ? v : throw new KeyNotFoundException(key);
    public int Count => moved.Count;
    public IEnumerable<string> Keys => moved.Keys;
    public IEnumerable<Placement> Values => moved.Values;
    public IEnumerator<KeyValuePair<string, Placement>> GetEnumerator() => moved.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class MotionResult
{
    /// <summary>Seconds, one per frame computed.</summary>
    public List<double> Times { get; init; } = new();
    /// <summary>
    /// Placements of every component in each frame. Frames after the first keep
    /// only the components that move (get and has give the others' placements
    /// from the first frame), so long studies of large assemblies fit in memory.
    /// </summary>
    public List<MotionFrame> Frames { get; init; } = new();
    /// <summary>Why the study stopped before its end, or null.</summary>
    public MotionStop? Stop { get; set; }
    /// <summary>The study's length (seconds), even when it stopped early.</summary>
    public double Duration { get; init; }
}

/// <summary>
/// Steps a study frame by frame (so the caller can share the time: see
/// RunMotion). The first frame is the assembly as it is.
/// </summary>
public sealed class MotionRun
{
    public int Count { get; }
    public double Dt { get; }
    public MotionResult Result { get; }
    private readonly MotionSetup setup;
    private int k;
    private readonly List<SolverMate> solverMates;
    /// <summary>The components the solved mates and the motors reference: the others stay where they are.</summary>
    private readonly List<SolverBody> bodies;

    public MotionRun(MotionSetup setup)
    {
        this.setup = setup;
        Count = (int)Math.Max(1, Motion.JsRound(setup.Duration * setup.Fps));
        Dt = setup.Duration / Count;
        // Only what the motors move is solved: the mates of the components they drive and those linked to them.
        var moving = new HashSet<SolverMate>();
        var floating = new HashSet<string>(setup.Bodies.Where(b => !b.Fixed).Select(b => b.Id));
        foreach (var m in setup.Motors)
        {
            // (A fixed component links nothing: from it, every mate to the ground would be solved.)
            IEnumerable<string> ids;
            if (m.On is not null) ids = AssemblySolver.MateBodies(m.On);
            else if (m.Body is not null) ids = new[] { m.Body };
            else ids = m.Mate is not null ? setup.Mates.Where(x => x.Id == m.Mate).SelectMany(AssemblySolver.MateBodies) : Enumerable.Empty<string>();
            foreach (var id in ids.Where(id => floating.Contains(id)))
                foreach (var x in MateSolver.MatesMoving(id, setup.Bodies, setup.Mates)) moving.Add(x);
        }
        solverMates = setup.Mates.Where(x => moving.Contains(x)).ToList();
        var used = new HashSet<string>(solverMates.SelectMany(AssemblySolver.MateBodies));
        foreach (var m in setup.Motors)
            if (m.On is not null) foreach (var id in AssemblySolver.MateBodies(m.On)) used.Add(id);
            else if (m.Body is not null) used.Add(m.Body);
        bodies = setup.Bodies.Where(b => used.Contains(b.Id)).ToList();
        var first = new Dictionary<string, Placement>();
        foreach (var b in setup.Bodies) first[b.Id] = b.Placement;
        Result = new MotionResult { Duration = setup.Duration };
        Result.Times.Add(0);
        Result.Frames.Add(new MotionFrame(first));
    }

    public bool Done => k >= Count || Result.Stop is not null;

    /// <summary>Frames computed so far, out of count + 1.</summary>
    public double Progress => (double)k / Count;

    /// <summary>
    /// Computes the next frame; false once the study is over (or stopped). A
    /// frame the solver cannot reach in one step (a fast motor turns a part more
    /// than half a turn in it, which no solve can tell from the turn back), or in
    /// which a part turns more than a quarter turn (a small gear driven by a
    /// large one), is computed again in smaller steps, each kept as a frame of
    /// its own (so the turns read from the frames add up).
    /// </summary>
    public bool Step()
    {
        if (Done) return false;
        var t0 = k * Dt; var t1 = (k + 1) * Dt;
        var prev = ToDict(Result.Frames[^1]);
        k++;
        // A mate driver taking its mate past what the mate can be stops the study there, the last frame where it gets to.
        var outStop = Leaves(t0, t1);
        if (outStop is not null)
        {
            if (outStop.Value.Time > t0 + 1e-9)
            {
                var r = Span(prev, t0, outStop.Value.Time);
                if (r.R.Ok) { Result.Times.Add(outStop.Value.Time); Result.Frames.Add(new MotionFrame(r.R.Placements, Result.Frames[0])); }
            }
            Result.Stop = outStop.Value.Stop;
            return false;
        }
        SpanResult? failed = null;
        foreach (var parts in new[] { 1, 4, 16 })
        {
            var times = new List<double>(); var frames = new List<MotionFrame>();
            var from = prev; var fast = false;
            failed = null;
            for (var j = 1; j <= parts; j++)
            {
                var ta = t0 + ((t1 - t0) * (j - 1)) / parts; var tb = j == parts ? t1 : t0 + ((t1 - t0) * j) / parts;
                var r = Span(from, ta, tb);
                if (!r.R.Ok) { failed = r; break; }
                if (parts < 16 && bodies.Any(b => !b.Fixed && AssemblySolver.TurnAngle(QOf(r.R.Placements, b), QOf(from, b)) > Math.PI / 2)) { fast = true; break; }
                times.Add(tb);
                frames.Add(new MotionFrame(r.R.Placements, Result.Frames[0]));
                from = r.R.Placements;
            }
            if (failed is null && !fast)
            {
                Result.Times.AddRange(times);
                Result.Frames.AddRange(frames);
                return !Done;
            }
        }
        var f = failed!;
        Result.Stop = WhyStopped(f.Solver, f.R.Placements, f.From, f.Mates, f.R.Residuals, t1);
        return false;
    }

    private static Dictionary<string, Placement> ToDict(IReadOnlyDictionary<string, Placement> frame)
    {
        var d = new Dictionary<string, Placement>(frame.Count);
        foreach (var kv in frame) d[kv.Key] = kv.Value;
        return d;
    }

    private static Quat QOf(IReadOnlyDictionary<string, Placement> pl, SolverBody b) => pl.TryGetValue(b.Id, out var p) ? p.Q : b.Placement.Q;

    /// <summary>
    /// The first time in (t0, t1] a mate driver takes its mate's value out of
    /// what the mate can be: a distance below zero (the other side is the
    /// mate's flip, not a negative distance), an angle outside 0° to 180°.
    /// </summary>
    private (double Time, MotionStop Stop)? Leaves(double t0, double t1)
    {
        (double Time, MotionStop Stop)? first = null;
        foreach (var m in setup.Motors)
        {
            if (m.Kind != "mate") continue;
            var mate = setup.Mates.FirstOrDefault(x => x.Id == m.Mate);
            if (mate is null || (mate.Type != "distance" && mate.Type != "angle")) continue;
            var hi = mate.Type == "angle" ? 180 : double.PositiveInfinity;
            bool Bad(double t) { var v = m.At(t); return !(v >= -1e-9 && v <= hi + 1e-9); }
            if (!Bad(t1)) continue;
            // Where it crosses (the value moves on smoothly within a frame).
            double lo = t0, up = t1;
            for (var i = 0; i < 50 && up - lo > 1e-9; i++) { var mid = (lo + up) / 2; if (Bad(mid)) up = mid; else lo = mid; }
            if (first is not null && first.Value.Time <= lo) continue;
            string Name(string id) => setup.Names is not null && setup.Names.TryGetValue(id, out var nm) ? nm : id;
            var time = Motion.JsRound(lo * 1e4) / 1e4;
            var why = mate.Type == "distance"
                ? "below zero (a distance cannot be negative: the other side is the mate's Flip option)"
                : $"{(m.At(up) < 0 ? "below 0" + (char)0xB0 : "past 180" + (char)0xB0)} (an angle mate measures 0{(char)0xB0} to 180{(char)0xB0})";
            var motorName = setup.Names is not null && setup.Names.TryGetValue(m.Id, out var mn) ? mn : m.Name;
            first = (lo, new MotionStop
            {
                Time = time, Kind = "limit", Mate = mate.Id,
                Message = $"{motorName} takes {Name(mate.Id)} {why} at {Motion.Fmt(time)} s: the motion stops there.",
            });
        }
        return first;
    }

    private sealed class SpanResult
    {
        public SolveResult R { get; init; } = new();
        public MateSolver Solver { get; init; } = null!;
        public List<SolverMate> Mates { get; init; } = new();
        public Dictionary<string, Placement> From { get; init; } = new();
    }

    private static SolverMate WithValue(SolverMate x, double value) => new()
    {
        Id = x.Id, Type = x.Type, A = x.A, B = x.B, Aligned = x.Aligned, Value = value, Flip = x.Flip, Rel = x.Rel,
        A2 = x.A2, B2 = x.B2, Aligned2 = x.Aligned2, Limit = x.Limit, Value2 = x.Value2, By = x.By, Reverse = x.Reverse,
    };

    /// <summary>Solves the motion from `prev` (at time t0) to time t1.</summary>
    private SpanResult Span(Dictionary<string, Placement> prev, double t0, double t1)
    {
        var s = setup;
        var drives = new List<Drive>();
        var mates = solverMates;
        foreach (var m in s.Motors)
        {
            if (m.Kind == "mate")
            {
                var v = m.At(t1);
                mates = mates.Select(x => x.Id == m.Mate ? WithValue(x, v) : x).ToList();
                continue;
            }
            if (m.On is not null) { var d = MotionDrives.MountedDrive(m.On, prev, s.Bodies, m.Kind, m.At(t1) - m.At(t0)); if (d is not null) drives.Add(d); continue; }
            if (m.Body is null || m.Entity is null) continue;
            var g = AssemblySolver.PlaceGeo(m.Entity.Geo, m.Entity.Body is not null && prev.TryGetValue(m.Entity.Body, out var pe) ? pe : null);
            var dir = MotionDrives.DirectionOf(g);
            if (dir is null) continue;
            var amount = m.At(t1) - m.At(t0);
            if (m.Kind == "rotary") drives.Add(new RotateDrive { Body = m.Body, Axis = dir.Value, Amount = amount });
            else
            {
                // A point of the moved component: the entity's, when it is on it.
                var local = m.Entity.Body == m.Body ? MotionDrives.PointOfGeo(m.Entity.Geo) ?? Vec3.Zero : s.Bodies.FirstOrDefault(b => b.Id == m.Body)?.Center ?? Vec3.Zero;
                drives.Add(new TranslateDrive { Body = m.Body, Local = local, Dir = dir.Value, Amount = amount });
            }
        }
        var bodyList = bodies.Select(b => prev.TryGetValue(b.Id, out var p) ? b.WithPlacement(p) : b).ToList();
        var solver = new MateSolver(bodyList, mates);
        return new SpanResult
        {
            R = solver.Solve(new SolveOptions { Scale = s.Scale, Drives = drives, MaxIter = 80 }),
            Solver = solver, Mates = mates, From = prev,
        };
    }

    private MotionStop WhyStopped(MateSolver solver, Dictionary<string, Placement> pl, Dictionary<string, Placement> prev, List<SolverMate> mates, Dictionary<string, double> residuals, double t)
    {
        string Name(string id) => setup.Names is not null && setup.Names.TryGetValue(id, out var nm) ? nm : id;
        var time = Motion.JsRound(t * 1e4) / 1e4;
        // A limit reached: its one-sided row is what does not hold.
        foreach (var m in mates)
        {
            if (!(m.Limit is not null || m.Type == "slot")) continue;
            var all = solver.MateResidual(m, pl, setup.Scale, prev, true) ?? Array.Empty<double>();
            var eq = solver.MateResidual(m, pl, setup.Scale, prev, false) ?? Array.Empty<double>();
            // (Kept at one value, the limit is an equation: the mate not holding is the limit reached.)
            var fixedLimit = m.Limit is { } lim && lim.Min == lim.Max && (residuals.TryGetValue(m.Id, out var rv) ? rv : 0) > AssemblySolver.CONFLICT_TOL;
            if (fixedLimit || (Math.Abs(all.Length > 0 ? all[^1] : 0) > AssemblySolver.CONFLICT_TOL && all.Length > eq.Length))
            {
                return new MotionStop { Time = time, Kind = "limit", Mate = m.Id, Message = $"{Name(m.Id)} reached its limit at {Motion.Fmt(time)} s: the motion stops there." };
            }
        }
        string? worst = null; double w = 0;
        foreach (var kv in residuals) if (kv.Value > w) { w = kv.Value; worst = kv.Key; }
        var which = worst is not null && w > AssemblySolver.CONFLICT_TOL ? $" ({Name(worst)} cannot hold)" : "";
        return new MotionStop
        {
            Time = time, Kind = "locked",
            Mate = worst is not null && w > AssemblySolver.CONFLICT_TOL ? worst : null,
            Message = $"The mechanism locks up at {Motion.Fmt(time)} s{which}: the motors ask for a motion the mates do not allow.",
        };
    }
}

/// <summary>
/// The drive of a motor on a hinge or slider: the second component turns
/// about the hinge's axis, or slides along the slider, relative to the first
/// (in the first's coordinates). When the second is fixed, the first moves
/// the other way, measured in the second's coordinates.
/// </summary>
internal static class MotionDrives
{
    public static Drive? MountedDrive(SolverMate on, IReadOnlyDictionary<string, Placement> prev, IReadOnlyList<SolverBody> bodies, string kind, double amount)
    {
        bool Fixed(string? id) => string.IsNullOrEmpty(id) || (bodies.FirstOrDefault(b => b.Id == id)?.Fixed ?? false);
        Vec3? dir = kind == "rotary"
            ? on.A.Geo switch { AxisGeo ag => Vec.Normalize(ag.D), LineGeo lg => Vec.Normalize(lg.D), _ => (Vec3?)null }
            : AssemblySolver.SliderDirection(on);
        if (dir is null) return null;
        var pa = on.A.Body is not null && prev.TryGetValue(on.A.Body, out var pa0) ? pa0 : PlacementUtil.Identity;
        var pb = on.B.Body is not null && prev.TryGetValue(on.B.Body, out var pb0) ? pb0 : PlacementUtil.Identity;
        var pointB = PointOfGeo(on.B.Geo) ?? Vec3.Zero;
        var pointA = PointOfGeo(on.A.Geo) ?? Vec3.Zero;
        if (!Fixed(on.B.Body))
        {
            return kind == "rotary"
                ? new RelTurnDrive { Body = on.B.Body!, Base = on.A.Body, Axis = dir.Value, Amount = amount }
                : new RelSlideDrive { Body = on.B.Body!, Base = on.A.Body, Local = pointB, Dir = dir.Value, Amount = amount };
        }
        if (Fixed(on.A.Body)) return null;
        // a's direction in b's coordinates (where they are now).
        var inB = Vec.QRotate(AssemblySolver.QConj(pb.Q), Vec.QRotate(pa.Q, dir.Value));
        return kind == "rotary"
            ? new RelTurnDrive { Body = on.A.Body!, Base = on.B.Body, Axis = inB, Amount = -amount }
            : new RelSlideDrive { Body = on.A.Body!, Base = on.B.Body, Local = pointA, Dir = inB, Amount = -amount };
    }

    public static Vec3? DirectionOf(Geo g) => g switch
    {
        PlaneGeo p => Vec.Normalize(p.N),
        AxisGeo a => Vec.Normalize(a.D),
        LineGeo l => Vec.Normalize(l.D),
        _ => null,
    };

    public static Vec3? PointOfGeo(Geo g) => g switch
    {
        PlaneGeo p => p.O,
        AxisGeo a => a.P,
        LineGeo l => l.P,
        PointGeo pt => pt.P,
        SphereGeo s => s.C,
        _ => null,
    };
}

public static class Motion
{
    /// <summary>
    /// A motor's motion over time. Rotary motors give radians, linear ones mm;
    /// a mate driver gives its mate's value, starting from `base` (the value the
    /// mate has) unless it ramps between two values.
    /// </summary>
    public static Func<double, double> ProfileOf(string kind, ProfileValues p, double duration, double @base = 0)
    {
        var sign = p.Reverse == true ? -1 : 1;
        // Rotary values are in degrees (rpm for speeds when asked), turned into radians.
        var k = kind == "rotary" ? Math.PI / 180 : 1;
        var speed = (p.Speed ?? 0) * (kind == "rotary" && p.Rpm == true ? 6 : 1);
        if (p.Profile == "constant") return t => @base + sign * k * speed * t;
        if (p.Profile == "oscillate")
        {
            var a = p.Amplitude ?? 0; var f = p.Frequency ?? 0;
            return t => @base + sign * k * a * Math.Sin(2 * Math.PI * f * t);
        }
        var from = p.From ?? 0; var to = p.To ?? 0;
        return t => from + ((to - from) * Math.Min(1, Math.Max(0, t / Math.Max(duration, 1e-9))));
    }

    /// <summary>Runs a whole study at once (tests; the app runs it in slices, see AssemblyMode).</summary>
    public static MotionResult ComputeMotion(MotionSetup setup)
    {
        var run = new MotionRun(setup);
        while (run.Step()) { }
        return run.Result;
    }

    // ---------- results ----------

    /// <summary>`most` frames (or all of them) spread evenly over a study's time: their indices, the first and last included.</summary>
    public static int[] FramesSpread(IReadOnlyList<double> times, int most)
    {
        var n = times.Count; var m = Math.Min(n, Math.Max(1, most));
        if (m < 2) return new[] { 0 };
        if (m == n) return Enumerable.Range(0, n).ToArray();
        var end = times[n - 1]; var output = new List<int>();
        for (var k = 0; k < m; k++)
        {
            var t = (end * k) / (m - 1);
            var lo = 0; var hi = n - 1;
            while (lo < hi) { var mid = (lo + hi + 1) >> 1; if (times[mid] <= t) lo = mid; else hi = mid - 1; }
            var near = lo + 1 < n && times[lo + 1] - t < t - times[lo] ? lo + 1 : lo;
            // Each a frame of its own, with room left for the rest.
            output.Add(Math.Min(Math.Max(near, k != 0 ? output[k - 1] + 1 : 0), n - m + k));
        }
        return output.ToArray();
    }

    /// <summary>
    /// Groups of placements that moved the same rigid way from `from` to `to`
    /// (a group number for each): two components in one group did not move
    /// relative to each other, so they overlap now just as they did there.
    /// </summary>
    public static int[] SameMotionGroups(IReadOnlyList<Placement> from, IReadOnlyList<Placement> to)
    {
        var keys = new Dictionary<string, int>();
        var result = new int[to.Count];
        for (var i = 0; i < to.Count; i++)
        {
            var a = from[i]; var b = to[i];
            // The motion: a turn dq, then a move dp (b = dq a + dp).
            var dq = Vec.QMul(b.Q, AssemblySolver.QConj(a.Q));
            if (dq.W < 0) dq = new Quat(-dq.X, -dq.Y, -dq.Z, -dq.W);
            var r = Vec.QRotate(dq, a.P);
            var dp = Vec.Sub(b.P, r);
            var key = string.Join(",", new[] { dq.X, dq.Y, dq.Z, dq.W, dp.X, dp.Y, dp.Z }
                .Select((v, j) => JsRound(v * (j < 4 ? 1e9 : 1e6)).ToString("0", CultureInfo.InvariantCulture)));
            if (!keys.TryGetValue(key, out var idx)) { idx = keys.Count; keys[key] = idx; }
            result[i] = idx;
        }
        return result;
    }

    /// <summary>Where a point of a component (its local coordinates) is in each frame.</summary>
    public static Vec3[] PointPath(MotionResult res, string body, Vec3 local) =>
        res.Frames.Select(f => AssemblySolver.ApplyPlacement(f.Get(body) ?? PlacementUtil.Identity, local)).ToArray();

    /// <summary>
    /// A component's turn in each frame as a rotation vector (radians) added up
    /// frame by frame: about a fixed axis it is the axis times the whole angle,
    /// past a full turn.
    /// </summary>
    public static Vec3[] TurnPath(MotionResult res, string body)
    {
        var output = new List<Vec3>();
        var acc = Vec3.Zero;
        Quat? prev = null;
        foreach (var f in res.Frames)
        {
            var q = f.Get(body)?.Q ?? Quat.Identity;
            if (prev is not null) acc = Vec.Add(acc, AssemblySolver.QuatRotVec(Vec.QMul(q, AssemblySolver.QConj(prev.Value))));
            output.Add(acc);
            prev = q;
        }
        return output.ToArray();
    }

    /// <summary>What a mate measures in each frame (degrees unwrapped past ±180°), or null when it measures nothing.</summary>
    public static (double[] Values, string Kind)? MateSeries(MotionResult res, SolverMate mate, double L = 100)
    {
        var first = AssemblySolver.MateMeasure(mate, res.Frames[0], L);
        if (first is null) return null;
        var values = new List<double>();
        var last = first.Value.Value; var acc = first.Value.Value;
        foreach (var f in res.Frames)
        {
            var v = AssemblySolver.MateMeasure(mate, f, L)?.Value ?? last;
            if (first.Value.Kind == "angle" && mate.Type == "hinge")
            {
                var d = v - last;
                d -= 360 * JsRound(d / 360);
                acc += d;
            }
            else acc = v;
            last = v;
            values.Add(acc);
        }
        return (values.ToArray(), first.Value.Kind);
    }

    /// <summary>
    /// First and second derivatives of samples at times t: central differences,
    /// and at the first and last samples one-sided differences as accurate (the
    /// slope through three samples; the second derivative carried on in a line
    /// from the two beside it).
    /// </summary>
    public static (double[] D1, double[] D2) Derivatives(IReadOnlyList<double> t, IReadOnlyList<double> v)
    {
        var n = v.Count;
        var d1 = new double[n]; var d2 = new double[n];
        if (n < 2) return (d1, d2);
        if (n < 3)
        {
            var dt = t[1] - t[0];
            d1[0] = d1[1] = (v[1] - v[0]) / (dt == 0 ? 1 : dt);
            return (d1, d2);
        }
        // The slope of the parabola through each sample and the two beside it (steps h1 before, h2 after:
        // the frames of a study are not evenly spaced where it took smaller steps).
        for (var i = 1; i < n - 1; i++)
        {
            var h1 = t[i] - t[i - 1]; var h2 = t[i + 1] - t[i];
            d1[i] = (-h2 / (h1 * (h1 + h2))) * v[i - 1] + ((h2 - h1) / (h1 * h2)) * v[i] + (h1 / (h2 * (h1 + h2))) * v[i + 1];
        }
        // The slope at an end of the parabola through it and the two samples beside it (steps h1 then h2 away).
        double End(double f0, double f1, double f2, double h1, double h2) => (-(2 * h1 + h2) / (h1 * (h1 + h2))) * f0 + ((h1 + h2) / (h1 * h2)) * f1 - (h1 / (h2 * (h1 + h2))) * f2;
        d1[0] = End(v[0], v[1], v[2], t[1] - t[0], t[2] - t[1]);
        d1[n - 1] = -End(v[n - 1], v[n - 2], v[n - 3], t[n - 1] - t[n - 2], t[n - 2] - t[n - 3]);
        for (var i = 0; i < n; i++)
        {
            var j = Math.Min(n - 2, Math.Max(1, i));
            var h1 = t[j] - t[j - 1]; var h2 = t[j + 1] - t[j];
            // Second difference on uneven steps (the last frame of a study can be shorter).
            d2[i] = (2 * ((v[j + 1] - v[j]) / h2 - (v[j] - v[j - 1]) / h1)) / (h1 + h2);
        }
        if (n >= 4)
        {
            d2[0] = d2[1] + ((d2[1] - d2[2]) * (t[1] - t[0])) / (t[2] - t[1]);
            d2[n - 1] = d2[n - 2] + ((d2[n - 2] - d2[n - 3]) * (t[n - 1] - t[n - 2])) / (t[n - 2] - t[n - 3]);
        }
        return (d1, d2);
    }

    /// <summary>The magnitude of each vector.</summary>
    public static double[] Magnitudes(IReadOnlyList<Vec3> vs) => vs.Select(v => Vec.Len(v)).ToArray();

    /// <summary>Components and magnitude of vectors differentiated: the velocity or acceleration of a path.</summary>
    public static (Vec3[] D1, Vec3[] D2) VectorDerivatives(IReadOnlyList<double> t, IReadOnlyList<Vec3> vs)
    {
        var axes = Enumerable.Range(0, 3).Select(k => Derivatives(t, vs.Select(v => v[k]).ToArray())).ToArray();
        var d1 = Enumerable.Range(0, vs.Count).Select(i => new Vec3(axes[0].D1[i], axes[1].D1[i], axes[2].D1[i])).ToArray();
        var d2 = Enumerable.Range(0, vs.Count).Select(i => new Vec3(axes[0].D2[i], axes[1].D2[i], axes[2].D2[i])).ToArray();
        return (d1, d2);
    }

    /// <summary>CSV of named columns (the first is the time).</summary>
    public static string ResultsCsv(IReadOnlyList<CsvColumn> columns)
    {
        var n = 0;
        foreach (var c in columns) if (c.Values.Length > n) n = c.Values.Length;
        static string Cell(string s) => s.IndexOfAny(new[] { '"', ',', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var rows = new List<string> { string.Join(",", columns.Select(c => Cell(c.Name))) };
        for (var i = 0; i < n; i++)
            rows.Add(string.Join(",", columns.Select(c =>
            {
                var v = i < c.Values.Length ? c.Values[i] : double.NaN;
                return double.IsFinite(v) ? JsNum(v) : "";
            })));
        return string.Join("\n", rows);
    }

    /// <summary>The angle (degrees) a turn path turns about a direction.</summary>
    public static double[] DegreesAbout(IReadOnlyList<Vec3> path, Vec3 axis)
    {
        var n = Vec.Normalize(axis);
        return path.Select(v => (Vec.Dot(v, n) * 180) / Math.PI).ToArray();
    }

    internal static double JsRound(double x) => Math.Floor(x + 0.5);
    internal static string Fmt(double v) => v.ToString(CultureInfo.InvariantCulture);
    private static string JsNum(double v)
    {
        var r = JsRound(v * 1e9) / 1e9;
        if (r == 0) return "0";
        return r.ToString("R", CultureInfo.InvariantCulture);
    }
}

public sealed record CsvColumn(string Name, double[] Values);
