// Ported from reference/everything/src/parametric/src/cam/ops.ts (AGPL-3.0-only).
// Toolpath generation for each kind of operation, in work coordinates.
//
// Everything is derived from drop-cutter heights (cl): where the tool may be
// at height z is where cl <= z. Clearing works level by level on that region:
// its boundary is found exactly (each grid crossing refined by bisection on
// the drop-cutter), the passes inside it are offsets from a distance
// transform of the region, cut from the innermost out so each pass takes one
// stepover of material. Waterline finishing follows the same exact
// boundaries; parallel finishing follows drop-cutter heights along lines.

using System.Globalization;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Cam;

public sealed class CamPart
{
    public MachineFrame Frame { get; set; } = new();
    /// <summary>Triangles in work coordinates.</summary>
    public double[] Tris { get; set; } = Array.Empty<double>();
    public TriIndex Index { get; set; } = new(Array.Empty<double>());
}

/// <summary>A cylindrical face of the part (a hole candidate), in work coordinates.</summary>
public sealed class Cylinder
{
    public string Name { get; set; } = "";
    /// <summary>A point on the axis and its direction.</summary>
    public Vec3 P { get; set; }
    public Vec3 D { get; set; }
    public double Radius { get; set; }
    /// <summary>Its triangles.</summary>
    public double[] Tris { get; set; } = Array.Empty<double>();
    /// <summary>Picked in the operation (else it is a candidate only).</summary>
    public bool Picked { get; set; }
}

public sealed class OpInput
{
    public CamPart Part { get; set; } = new();
    public CamSetup Setup { get; set; } = new();
    public CamOperation Op { get; set; } = null!;
    public CamTool Tool { get; set; } = null!;
    /// <summary>Pocket floors: the triangles of each picked face.</summary>
    public double[][]? Floors { get; set; }
    public List<Cylinder>? Cylinders { get; set; }
    public Action<double>? Progress { get; set; }
    /// <summary>Checked between steps; generation stops when it returns true.</summary>
    public Func<bool>? Cancelled { get; set; }
}

public class CamError : Exception
{
    public CamError(string message) : base(message) { }
}

internal sealed class Cancelled : Exception
{
    public Cancelled(string message) : base(message) { }
}

public static class Ops
{
    public static Toolpath Generate(OpInput input)
    {
        var part = input.Part;
        var setup = input.Setup;
        var op = input.Op;
        var top = part.Frame.Stock.Max.Z;
        var b = new PathBuilder(top + setup.Clearance, top + setup.Retract);
        var g = new Gen(input, b);
        switch (op)
        {
            case FaceOp face: g.Face(face); break;
            case ContourOp contour: g.Contour(contour); break;
            case PocketOp pocket: g.Pocket(pocket); break;
            case DrillOp drill: g.Drill(drill); break;
            case BoreOp bore: g.Bore(bore); break;
            case RoughOp rough: g.Rough(rough); break;
            case ParallelOp parallel: g.Parallel(parallel); break;
            case WaterlineOp waterline: g.Waterline(waterline); break;
        }
        if (b.Length == 0 && b.Warnings.Count == 0) b.Warnings.Add("The operation has nothing to cut.");
        var tp = b.Build();
        var v = VerifyToolpath(part, input.Tool, tp, input.Cancelled);
        if (v.Count > 0)
        {
            tp.Warnings.Add($"The toolpath cuts into the part ({v.Count} place{(v.Count == 1 ? "" : "s")}, up to {v.Depth.ToString("F3", CultureInfo.InvariantCulture)} mm deep). Check it in the simulation.");
        }
        return tp;
    }

    /// <summary>
    /// Checks every move against the part with the drop-cutter. The cutter is
    /// taken `tol` smaller and may dip `tol` below the part: passes along a
    /// vertical wall are chords within the path tolerance of it, and a tool a
    /// hair closer to a wall would otherwise read as cutting the whole wall's
    /// height into it. Returns how many moves cut deeper, and the deepest.
    /// </summary>
    public static (int Count, double Depth) VerifyToolpath(CamPart part, CamTool tool, Toolpath tp, Func<bool>? cancelled = null, double tol = 0.02)
    {
        var dc = new DropCutter(part.Index, Cutters.CutterOf(tool, -tol));
        var m = tp.Moves;
        var count = 0;
        double depth = 0;
        double px = double.NaN, py = double.NaN, pz = double.NaN;
        var top = part.Index.ZMax;
        for (var i = 0; i < m.Length; i += 4)
        {
            var k = (int)m[i];
            if (k == MoveKind.CYCLE) { px = double.NaN; continue; }
            var x = m[i + 1];
            var y = m[i + 2];
            var z = m[i + 3];
            if (!double.IsNaN(px) && Math.Min(pz, z) < top + tol)
            {
                var n = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py)) / 0.4));
                double worst = 0;
                for (var s = n == 1 ? 1 : 0; s <= n; s++)
                {
                    var t = (double)s / n;
                    var zz = pz + (z - pz) * t;
                    var d = dc.Drop(px + (x - px) * t, py + (y - py) * t) - zz;
                    if (d > worst) worst = d;
                }
                if (worst > tol) { count++; depth = Math.Max(depth, worst); }
            }
            px = x;
            py = y;
            pz = z;
            if ((i & 0xffff) == 0 && cancelled?.Invoke() == true) break;
        }
        return (count, depth);
    }

    private static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));

    /// <summary>Heights from just below `top` down to `bottom` (included), `step` apart, with `extra` heights in between.</summary>
    public static List<double> StepLevels(double top, double bottom, double step, double[]? extra = null)
    {
        var output = new List<double>();
        if (!(top > bottom + 1e-9)) return new List<double> { bottom };
        // At least 0.01 mm (as the interface allows): less, or none, would never get down.
        var st = step >= 0.01 ? step : 0.01;
        var n = (int)Math.Max(1, Math.Ceiling((top - bottom) / st - 1e-9));
        for (var i = 1; i <= n; i++) output.Add(i == n ? bottom : top - i * st);
        foreach (var e in extra ?? Array.Empty<double>())
            if (e < top - 1e-6 && e > bottom + 1e-6 && output.All(z => Math.Abs(z - e) > 0.01)) output.Add(e);
        output.Sort((a, c) => c.CompareTo(a));
        return output;
    }

    private sealed class Region
    {
        public GridSpec Grid = new();
        /// <summary>Drop-cutter heights at the grid's nodes.</summary>
        public double[] Cl = Array.Empty<double>();
        /// <summary>Extra limit at the nodes (&gt;= 0 where allowed), or null.</summary>
        public double[]? Limit;
        public Func<double, double, double>? LimitAt;
        public DropCutter Dc = null!;
        /// <summary>Height added to drop-cutter heights (floor allowance).</summary>
        public double Lift;
    }

    private sealed class ClearOptions
    {
        public double Stepover;
        public ClearingPattern Pattern;
        public bool Climb;
        public EntryKind Entry;
        public double RampAngle;
        public double Tol;
        public double MaterialTop;
    }

    private sealed class TabInfo
    {
        public double Count;
        public double Width;
        public double Top;
    }

    private sealed class Ring
    {
        public double[] Pts = Array.Empty<double>();
        public int Level;
        public int Comp;
    }

    private sealed class Hole
    {
        public double X;
        public double Y;
        public double R;
        public double Top;
        public double Bottom;
        public bool Through;
    }

    private sealed class Gen
    {
        private readonly PathBuilder b;
        private readonly OpInput input;
        private readonly CamPart part;
        private readonly CamTool tool;
        private readonly double R;
        private int steps = 0;
        private int done = 0;

        public Gen(OpInput input, PathBuilder b)
        {
            this.input = input;
            this.b = b;
            part = input.Part;
            tool = input.Tool;
            R = input.Tool.Diameter / 2;
        }

        private double StockTop => part.Frame.Stock.Max.Z;
        private double PartTop => part.Frame.Part.Max.Z;
        private double PartBottom => part.Frame.Part.Min.Z;

        /// <summary>
        /// A clearing stepover the tool can take. Wider than the tool, straight
        /// passes leave strips uncut between them, and offset passes leave posts in
        /// their corners from about 0.85 of it. Zero or less would never finish.
        /// </summary>
        private double ClearStep(double v, ClearingPattern pattern)
        {
            var max = Js.Round(tool.Diameter * (pattern == ClearingPattern.offset ? 0.8 : 1) * 1000) / 1000;
            if (v > max)
            {
                b.Warnings.Add($"The stepover is too wide for the tool; {Js.Num(max)} mm is used.");
                return max;
            }
            return v >= 0.01 ? v : 0.01;
        }

        private void Tick()
        {
            done++;
            if (input.Cancelled?.Invoke() == true) throw new Cancelled("cancelled");
            input.Progress?.Invoke(steps != 0 ? Math.Min(1, (double)done / steps) : 0);
        }

        // ---------- regions ----------

        /// <summary>Drop-cutter heights over a box, at a spacing fitting the tool.</summary>
        private Region MakeRegion(double x0, double y0, double x1, double y1, Cutter cutter, double lift = 0, double? cell = null)
        {
            var c = cell ?? Clamp(R / 5, 0.05, 0.5);
            var grid = Grid.GridOver(x0, y0, x1, y1, c, 450_000);
            var dc = new DropCutter(part.Index, cutter);
            var cl = new double[grid.Nx * grid.Ny];
            for (var j = 0; j < grid.Ny; j++)
            {
                var y = grid.Y0 + j * grid.C;
                for (var i = 0; i < grid.Nx; i++) cl[j * grid.Nx + i] = dc.Drop(grid.X0 + i * grid.C, y) + lift;
                if (j % 16 == 0 && input.Cancelled?.Invoke() == true) throw new Cancelled("cancelled");
            }
            return new Region { Grid = grid, Cl = cl, Limit = null, LimitAt = null, Dc = dc, Lift = lift };
        }

        /// <summary>Where the tool can be at height z (1) in a region.</summary>
        private static byte[] Mask(Region r, double z)
        {
            var m = new byte[r.Cl.Length];
            for (var k = 0; k < m.Length; k++) m[k] = r.Cl[k] <= z + 1e-7 && (r.Limit == null || r.Limit[k] >= 0) ? (byte)1 : (byte)0;
            return m;
        }

        /// <summary>
        /// The boundary of where the tool can be at height z, exact: each crossing of
        /// the grid is refined by bisection on the drop-cutter. Inside on the left.
        /// </summary>
        private List<Polyline> Boundary(Region r, double z, double tol)
        {
            var g = r.Grid;
            var f = new double[r.Cl.Length];
            for (var k = 0; k < f.Length; k++) f[k] = Math.Min(z - r.Cl[k], r.Limit != null ? r.Limit[k] : double.PositiveInfinity);
            double At(double x, double y) => Math.Min(z - (r.Dc.Drop(x, y) + r.Lift), r.LimitAt != null ? r.LimitAt(x, y) : double.PositiveInfinity);
            var loops = Grid.Contours(g, f, 0, (ax, ay, bx, by, t) =>
            {
                // Bracket [lo, hi] with f(lo) >= 0 > f(hi).
                double lo = 0, hi = 1;
                var fa = At(ax + (bx - ax) * t, ay + (by - ay) * t);
                if (fa >= 0) lo = t; else hi = t;
                for (var i = 0; i < 16 && (hi - lo) * g.C > 1e-5; i++)
                {
                    var m = (lo + hi) / 2;
                    if (At(ax + (bx - ax) * m, ay + (by - ay) * m) >= 0) lo = m; else hi = m;
                }
                return lo;
            });
            // On a grid coarse for the tool (a large part, a small tool) a chord between two
            // crossings can cut across a corner of the part: points along it where the tool may
            // not be are moved out onto the boundary, square to the chord (the inside is on the left).
            var h = Math.Max(r.Dc.Cutter.R * 0.5, 1e-3);
            double[] Fill(double[] pts, bool closed)
            {
                var n = pts.Length / 2;
                var output = new List<double>();
                for (var i = 0; i < n; i++)
                {
                    var ax = pts[i * 2];
                    var ay = pts[i * 2 + 1];
                    output.Add(ax);
                    output.Add(ay);
                    if (i == n - 1 && !closed) break;
                    var j = (i + 1) % n;
                    var bx = pts[j * 2];
                    var by = pts[j * 2 + 1];
                    var L = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
                    var k = Math.Ceiling(L / h);
                    if (k < 2) continue;
                    var nx = -(by - ay) / L;
                    var ny = (bx - ax) / L;
                    for (var s = 1; s < k; s++)
                    {
                        var px = ax + ((bx - ax) * s) / k;
                        var py = ay + ((by - ay) * s) / k;
                        if (At(px, py) >= 0) continue;
                        double lo = 0, hi = 2 * g.C;
                        if (At(px + nx * hi, py + ny * hi) < 0) continue;
                        for (var it = 0; it < 24 && hi - lo > 1e-5; it++)
                        {
                            var m = (lo + hi) / 2;
                            if (At(px + nx * m, py + ny * m) >= 0) hi = m; else lo = m;
                        }
                        output.Add(px + nx * hi);
                        output.Add(py + ny * hi);
                    }
                }
                return output.ToArray();
            }
            return loops
                .Where(l => Grid.PolyLength(l.Pts, 2, l.Closed) > g.C * 1.5)
                .Select(l => new Polyline { Pts = Grid.Simplify(Fill(l.Pts, l.Closed), tol, 2, l.Closed), Closed = l.Closed })
                .ToList();
        }

        // ---------- path pieces ----------

        /// <summary>Rotates a closed loop to start at its point nearest (x, y).</summary>
        private static double[] StartNear(double[] pts, double x, double y)
        {
            var best = 0;
            var bd = double.PositiveInfinity;
            for (var i = 0; i < pts.Length; i += 2)
            {
                var d = (pts[i] - x) * (pts[i] - x) + (pts[i + 1] - y) * (pts[i + 1] - y);
                if (d < bd) { bd = d; best = i; }
            }
            var output = new double[pts.Length];
            Array.Copy(pts, best, output, 0, pts.Length - best);
            Array.Copy(pts, 0, output, pts.Length - best, best);
            return output;
        }

        /// <summary>Cuts a closed loop at height z from its first point, back to it.</summary>
        private void Loop(double[] pts, double z)
        {
            for (var i = 0; i < pts.Length; i += 2) b.Feed(pts[i], pts[i + 1], z);
            b.Feed(pts[0], pts[1], z);
        }

        /// <summary>
        /// Down along a closed loop from zFrom to z at the ramp angle, then once
        /// round at z and on to the loop's first point.
        /// </summary>
        private void RampLoop(double[] pts, double zFrom, double z, double angle)
        {
            var n = pts.Length / 2;
            var slope = Math.Tan((Clamp(angle, 0.5, 89) * Math.PI) / 180);
            var zc = zFrom;
            b.Plunge(pts[0], pts[1], zc);
            var i = 0;
            var guard = 0;
            // Ramp (possibly several laps on short loops).
            while (zc > z + 1e-9 && guard++ < n * 200)
            {
                var a = i % n;
                var c = (i + 1) % n;
                var l = Math.Sqrt((pts[c * 2] - pts[a * 2]) * (pts[c * 2] - pts[a * 2]) + (pts[c * 2 + 1] - pts[a * 2 + 1]) * (pts[c * 2 + 1] - pts[a * 2 + 1]));
                var dz = l * slope;
                if (zc - dz <= z)
                {
                    var t = l > 0 ? (zc - z) / dz : 1;
                    var x = pts[a * 2] + (pts[c * 2] - pts[a * 2]) * t;
                    var y = pts[a * 2 + 1] + (pts[c * 2 + 1] - pts[a * 2 + 1]) * t;
                    b.Plunge(x, y, z);
                    zc = z;
                    // Once round at depth from here, and on to the first point.
                    for (var k = 1; k <= n; k++) { var q = (a + k) % n; b.Feed(pts[q * 2], pts[q * 2 + 1], z); }
                    b.Feed(x, y, z);
                    for (var q = (a + 1) % n; ; q = (q + 1) % n)
                    {
                        b.Feed(pts[q * 2], pts[q * 2 + 1], z);
                        if (q == 0) break;
                    }
                    return;
                }
                zc -= dz;
                b.Plunge(pts[c * 2], pts[c * 2 + 1], zc);
                i++;
            }
            Loop(pts, z);
        }

        /// <summary>A helix of radius rh around (cx, cy) from zFrom down to z, ending with one circle at z.</summary>
        private void Helix(double cx, double cy, double rh, double zFrom, double z, double pitch, bool ccw, double a0 = 0)
        {
            const int helixSteps = 72;
            var turns = Math.Max(0, (zFrom - z) / Math.Max(pitch, 1e-3));
            var total = Math.Ceiling(turns * helixSteps);
            var dir = ccw ? 1 : -1;
            b.Plunge(cx + rh * Math.Cos(a0), cy + rh * Math.Sin(a0), zFrom);
            for (var s = 1; s <= total; s++)
            {
                var a = a0 + (dir * 2 * Math.PI * s) / helixSteps;
                b.Plunge(cx + rh * Math.Cos(a), cy + rh * Math.Sin(a), zFrom - ((zFrom - z) * s) / total);
            }
            var aEnd = a0 + (dir * 2 * Math.PI * total) / helixSteps;
            for (var s = 1; s <= helixSteps; s++)
            {
                var a = aEnd + (dir * 2 * Math.PI * s) / helixSteps;
                b.Feed(cx + rh * Math.Cos(a), cy + rh * Math.Sin(a), z);
            }
        }

        /// <summary>Down to the start of a cut at (x, y): rapid to just above the material (top), then the plunge feed.</summary>
        private void Enter(double x, double y, double top, double z)
        {
            var above = Math.Min(b.Retract, top + Math.Min(1, b.Retract));
            if (b.Z > b.Retract || double.IsNaN(b.Z) || Math.Sqrt((b.X - x) * (b.X - x) + (b.Y - y) * (b.Y - y)) > 1e-6)
            {
                b.RapidTo(x, y, b.Retract);
                b.Hop(b.Retract, x, y, Math.Max(above, z));
            }
            b.Plunge(x, y, z);
        }

        /// <summary>Is the straight move from a to b inside the region (signed distance &gt;= -slack)?</summary>
        private static bool InsideAlong(GridSpec g, double[] s, double ax, double ay, double bx, double by, double slack)
        {
            var l = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            var n = Math.Max(2, (int)Math.Ceiling(l / (g.C * 0.5)));
            for (var i = 0; i <= n; i++)
            {
                var t = (double)i / n;
                if (Grid.Sample(g, s, ax + (bx - ax) * t, ay + (by - ay) * t) < -slack) return false;
            }
            return true;
        }

        // ---------- clearing ----------

        private void Clear(Region r, List<double> levels, ClearOptions o)
        {
            var g = r.Grid;
            var zPrev = o.MaterialTop;
            foreach (var z in levels)
            {
                Tick();
                var m = Mask(r, z);
                if (!m.Any(v => v != 0)) { zPrev = z; continue; }
                var s = Grid.SignedDistance(g, m);
                var finish = Boundary(r, z, o.Tol).Where(l => l.Closed).ToList();
                if (!o.Climb) foreach (var l in finish) Reverse2(l.Pts);
                var rings = new List<Ring>();
                var label = Components(g, m);
                int CompOf(double[] pts)
                {
                    // A point just to the left of the loop (inside the region).
                    for (var i = 0; i + 3 < pts.Length; i += 2)
                    {
                        var dx = pts[i + 2] - pts[i];
                        var dy = pts[i + 3] - pts[i + 1];
                        var l = Math.Sqrt(dx * dx + dy * dy);
                        if (l < 1e-9) continue;
                        var sgn = o.Climb ? 1 : -1;
                        var x = (pts[i] + pts[i + 2]) / 2 - (dy / l) * g.C * 0.75 * sgn;
                        var y = (pts[i + 1] + pts[i + 3]) / 2 + (dx / l) * g.C * 0.75 * sgn;
                        var ii = (int)Js.Round((x - g.X0) / g.C);
                        var jj = (int)Js.Round((y - g.Y0) / g.C);
                        if (ii >= 0 && jj >= 0 && ii < g.Nx && jj < g.Ny && label[jj * g.Nx + ii] != 0) return label[jj * g.Nx + ii];
                    }
                    return 0;
                }
                foreach (var l in finish) rings.Add(new Ring { Pts = l.Pts, Level = 0, Comp = CompOf(l.Pts) });
                if (o.Pattern == ClearingPattern.offset)
                {
                    for (var k = 1; ; k++)
                    {
                        var lv = k * o.Stepover;
                        var ls = Grid.Contours(g, s, lv).Where(l => l.Closed && Grid.PolyLength(l.Pts, 2, true) > g.C * 2).ToList();
                        if (ls.Count == 0) break;
                        foreach (var l in ls)
                        {
                            var pts = Grid.Simplify(l.Pts, Math.Min(g.C * 0.25, 0.02), 2, true);
                            if (!o.Climb) Reverse2(pts);
                            rings.Add(new Ring { Pts = pts, Level = k, Comp = CompOf(pts) });
                        }
                        if (k > 100000) break;
                    }
                    OffsetPasses(g, s, label, rings, z, zPrev, o);
                }
                else
                {
                    ZigzagPasses(g, s, z, zPrev, o);
                    // Then the walls.
                    foreach (var ring in rings)
                    {
                        var pts = StartNear(ring.Pts, b.X, b.Y);
                        Enter(pts[0], pts[1], zPrev, z);
                        Loop(pts, z);
                    }
                }
                zPrev = z;
            }
        }

        private void OffsetPasses(GridSpec g, double[] s, int[] label, List<Ring> rings, double z, double zPrev, ClearOptions o)
        {
            var comps = new Dictionary<int, List<Ring>>();
            foreach (var r in rings)
            {
                if (!comps.TryGetValue(r.Comp, out var list)) comps[r.Comp] = list = new List<Ring>();
                list.Add(r);
            }
            var left = new HashSet<int>(comps.Keys);
            while (left.Count > 0)
            {
                // The component nearest to the tool.
                var next = -1;
                var bd = double.PositiveInfinity;
                foreach (var c in left)
                {
                    var rs = comps[c];
                    foreach (var r in rs)
                    {
                        var d = double.IsNaN(b.X) ? 0 : (r.Pts[0] - b.X) * (r.Pts[0] - b.X) + (r.Pts[1] - b.Y) * (r.Pts[1] - b.Y);
                        if (d < bd) { bd = d; next = c; }
                    }
                }
                left.Remove(next);
                var crs = comps[next];
                var maxLevel = crs.Aggregate(0, (m, r) => Math.Max(m, r.Level));
                var first = true;
                for (var lv = maxLevel; lv >= 0; lv--)
                {
                    var pending = crs.Where(r => r.Level == lv).ToList();
                    while (pending.Count > 0)
                    {
                        // Nearest loop of this level.
                        var bi = 0;
                        var bdist = double.PositiveInfinity;
                        for (var i = 0; i < pending.Count; i++)
                        {
                            var r = pending[i];
                            for (var k = 0; k < r.Pts.Length; k += 2)
                            {
                                var d = double.IsNaN(b.X) ? 0 : (r.Pts[k] - b.X) * (r.Pts[k] - b.X) + (r.Pts[k + 1] - b.Y) * (r.Pts[k + 1] - b.Y);
                                if (d < bdist) { bdist = d; bi = i; }
                            }
                        }
                        var ring = pending[bi];
                        pending.RemoveAt(bi);
                        var pts = double.IsNaN(b.X) ? ring.Pts : StartNear(ring.Pts, b.X, b.Y);
                        if (first)
                        {
                            first = false;
                            EntryInto(g, s, label, next, pts, z, zPrev, o);
                        }
                        else if (Math.Sqrt(bdist) <= o.Stepover * 1.6 + g.C && b.Z == z && InsideAlong(g, s, b.X, b.Y, pts[0], pts[1], g.C * 0.25))
                        {
                            b.Feed(pts[0], pts[1], z);
                            Loop(pts, z);
                        }
                        else
                        {
                            Enter(pts[0], pts[1], zPrev, z);
                            Loop(pts, z);
                        }
                    }
                }
            }
        }

        /// <summary>Into the material at the first pass of a region: a helix at its deepest point, a ramp or a plunge.</summary>
        private void EntryInto(GridSpec g, double[] s, int[] label, int comp, double[] pts, double z, double zPrev, ClearOptions o)
        {
            var zFrom = Math.Min(zPrev + 0.5, b.Retract);
            // Outside the stock: no material to enter.
            var st = part.Frame.Stock;
            bool Outside(double x, double y) => x < st.Min.X - R || x > st.Max.X + R || y < st.Min.Y - R || y > st.Max.Y + R;
            if (Outside(pts[0], pts[1]))
            {
                Enter(pts[0], pts[1], zPrev, z);
                Loop(pts, z);
                return;
            }
            if (o.Entry == EntryKind.helix && Grid.Area(pts) * (o.Climb ? 1 : -1) > 0)
            {
                // The deepest point of the region inside this pass (a region can have several
                // innermost passes, one in each of its wider parts).
                var best = -1;
                var bv = double.NegativeInfinity;
                var x0 = double.PositiveInfinity;
                var y0 = double.PositiveInfinity;
                var x1 = double.NegativeInfinity;
                var y1 = double.NegativeInfinity;
                for (var k = 0; k < pts.Length; k += 2)
                {
                    x0 = Math.Min(x0, pts[k]);
                    x1 = Math.Max(x1, pts[k]);
                    y0 = Math.Min(y0, pts[k + 1]);
                    y1 = Math.Max(y1, pts[k + 1]);
                }
                var i0 = (int)Math.Max(0, Math.Ceiling((x0 - g.X0) / g.C));
                var i1 = (int)Math.Min(g.Nx - 1, Math.Floor((x1 - g.X0) / g.C));
                var j0 = (int)Math.Max(0, Math.Ceiling((y0 - g.Y0) / g.C));
                var j1 = (int)Math.Min(g.Ny - 1, Math.Floor((y1 - g.Y0) / g.C));
                for (var j = j0; j <= j1; j++)
                    for (var i = i0; i <= i1; i++)
                    {
                        var k = j * g.Nx + i;
                        if (label[k] == comp && s[k] > bv && Grid.PointInPolygon(pts, g.X0 + i * g.C, g.Y0 + j * g.C)) { bv = s[k]; best = k; }
                    }
                var rh = Math.Min(bv * 0.9, R * 0.9);
                if (best >= 0 && rh >= R * 0.15)
                {
                    var cx = g.X0 + (best % g.Nx) * g.C;
                    var cy = g.Y0 + Math.Floor((double)best / g.Nx) * g.C;
                    var start = StartNear(pts, cx + rh, cy);
                    if (InsideAlong(g, s, cx + rh, cy, start[0], start[1], g.C * 0.25))
                    {
                        var pitch = 2 * Math.PI * rh * Math.Tan((Clamp(o.RampAngle, 0.5, 45) * Math.PI) / 180);
                        b.RapidTo(cx + rh, cy, b.Retract);
                        b.Hop(b.Retract, cx + rh, cy, Math.Max(zFrom, z));
                        Helix(cx, cy, rh, Math.Max(zFrom, z), z, pitch, o.Climb);
                        b.Feed(start[0], start[1], z);
                        Loop(start, z);
                        return;
                    }
                }
            }
            if (o.Entry != EntryKind.plunge && Grid.PolyLength(pts, 2, true) > R)
            {
                b.RapidTo(pts[0], pts[1], b.Retract);
                b.Hop(b.Retract, pts[0], pts[1], Math.Max(zFrom, z));
                RampLoop(pts, Math.Max(zFrom, z), z, o.RampAngle);
                return;
            }
            Enter(pts[0], pts[1], zPrev, z);
            Loop(pts, z);
        }

        private void ZigzagPasses(GridSpec g, double[] s, double z, double zPrev, ClearOptions o)
        {
            var y0 = g.Y0;
            var y1 = g.Y0 + (g.Ny - 1) * g.C;
            var row = 0;
            (double X, double Y)? prevEnd = null;
            for (var y = y0 + o.Stepover * 0.5; y <= y1; y += o.Stepover, row++)
            {
                // Runs along the row where the region is.
                var runs = new List<(double A, double B)>();
                double? start = null;
                var step = g.C * 0.5;
                var x1 = g.X0 + (g.Nx - 1) * g.C;
                for (var x = g.X0; x <= x1 + 1e-9; x += step)
                {
                    var v = Grid.Sample(g, s, x, y);
                    if (v >= 0 && start == null) start = x;
                    if ((v < 0 || x + step > x1 + 1e-9) && start != null)
                    {
                        var end = v < 0 ? x - step : x;
                        if (end - start.Value > g.C) runs.Add((start.Value, end));
                        start = null;
                    }
                }
                if (row % 2 != 0) runs.Reverse();
                foreach (var (ra, rb) in runs)
                {
                    var (xa, xb) = row % 2 != 0 ? (rb, ra) : (ra, rb);
                    if (prevEnd != null && b.Z == z && Math.Abs(prevEnd.Value.Y - y) <= o.Stepover * 1.01 + 1e-9 && InsideAlong(g, s, prevEnd.Value.X, prevEnd.Value.Y, xa, y, g.C * 0.25))
                    {
                        b.Feed(xa, y, z);
                    }
                    else if (o.Entry != EntryKind.plunge && Math.Abs(xb - xa) > R)
                    {
                        // Ramp back and forth along the start of the run.
                        var zFrom = Math.Max(Math.Min(zPrev + 0.5, b.Retract), z);
                        b.RapidTo(xa, y, b.Retract);
                        b.Hop(b.Retract, xa, y, zFrom);
                        var slope = Math.Tan((Clamp(o.RampAngle, 0.5, 89) * Math.PI) / 180);
                        var len = Math.Min(Math.Abs(xb - xa), Math.Max(R * 2, 1));
                        var dir = Math.Sign(xb - xa);
                        var zc = zFrom;
                        var fwd = true;
                        var guard = 0;
                        while (zc > z + 1e-9 && guard++ < 1000)
                        {
                            var nz = Math.Max(z, zc - len * slope);
                            var frac = (zc - nz) / (len * slope);
                            var x = fwd ? xa + dir * len * frac : xa + dir * len * (1 - frac);
                            b.Plunge(x, y, nz);
                            zc = nz;
                            fwd = !fwd;
                        }
                        b.Feed(xa, y, z);
                    }
                    else
                    {
                        Enter(xa, y, zPrev, z);
                    }
                    b.Feed(xb, y, z);
                    prevEnd = (xb, y);
                }
            }
        }

        // ---------- operations ----------

        public void Face(FaceOp op)
        {
            var st = part.Frame.Stock;
            var zEnd = PartTop + op.Leave;
            var levels = StepLevels(StockTop, zEnd, op.Stepdown);
            var a = (op.Angle * Math.PI) / 180;
            var ca = Math.Cos(a);
            var sa = Math.Sin(a);
            // Stock corners in the pass frame (u along the passes, v across).
            var corners = new[] { (X: st.Min.X, Y: st.Min.Y), (X: st.Max.X, Y: st.Min.Y), (X: st.Max.X, Y: st.Max.Y), (X: st.Min.X, Y: st.Max.Y) };
            var us = corners.Select(c => c.X * ca + c.Y * sa).ToArray();
            var vs = corners.Select(c => -c.X * sa + c.Y * ca).ToArray();
            var u0 = us.Min() - R - 2;
            var u1 = us.Max() + R + 2;
            var v0 = vs.Min();
            var v1 = vs.Max();
            var lo = v0 + 0.4 * R;
            var hi = v1 - 0.4 * R;
            var n = hi > lo ? (int)Math.Ceiling((hi - lo) / ClearStep(op.Stepover, ClearingPattern.zigzag)) + 1 : 1;
            double VAt(int i) => n == 1 ? (v0 + v1) / 2 : lo + ((hi - lo) * i) / (n - 1);
            (double X, double Y) Xy(double u, double v) => (u * ca - v * sa, u * sa + v * ca);
            steps = levels.Count;
            foreach (var z in levels)
            {
                Tick();
                for (var i = 0; i < n; i++)
                {
                    var v = VAt(i);
                    var (ua, ub) = i % 2 != 0 ? (u1, u0) : (u0, u1);
                    var (xa, ya) = Xy(ua, v);
                    var (xb, yb) = Xy(ub, v);
                    if (i == 0)
                    {
                        // Off the stock: straight down.
                        b.RapidTo(xa, ya, b.Retract);
                        b.Plunge(xa, ya, z);
                    }
                    else b.Feed(xa, ya, z);
                    b.Feed(xb, yb, z);
                }
                b.RapidTo(b.X, b.Y, b.Retract);
            }
        }

        public void Contour(ContourOp op)
        {
            var pb = part.Frame.Part;
            var lead = Math.Max(0, op.Lead);
            var margin = R + op.Leave + lead * 2 + 3;
            var cutter = Cutters.CutterOf(tool, op.Leave);
            var bottom = PartBottom - Math.Max(0, op.Breakthrough);
            var levels = StepLevels(StockTop, bottom, op.Stepdown);
            steps = levels.Count + 1;
            var r = MakeRegion(pb.Min.X - margin, pb.Min.Y - margin, pb.Max.X + margin, pb.Max.Y + margin, cutter, 0, Clamp(R / 6, 0.05, 0.4));
            Tick();
            var climb = op.Direction != CamDirection.conventional;
            var tabTop = PartBottom + Math.Max(0, op.Tabs.Height);
            var tabs = op.Tabs.Count > 0;
            var zPrev = StockTop;
            foreach (var z in levels)
            {
                Tick();
                var all = Boundary(r, z, 0.005).Where(l => l.Closed).ToList();
                // Loops round the part (clockwise, the part on the right), outermost only.
                var around = all.Where(l => Grid.Area(l.Pts) < 0).ToList();
                var outer = around.Where(l => !around.Any(o => !ReferenceEquals(o, l) && Math.Abs(Grid.Area(o.Pts)) > Math.Abs(Grid.Area(l.Pts)) && Grid.PointInPolygon(o.Pts, l.Pts[0], l.Pts[1]))).ToList();
                var pending = outer.Select(l => climb ? l.Pts : Reverse2((double[])l.Pts.Clone())).ToList();
                while (pending.Count > 0)
                {
                    var bi = 0;
                    var bd = double.PositiveInfinity;
                    for (var i = 0; i < pending.Count; i++)
                    {
                        var p = pending[i];
                        var d = double.IsNaN(b.X) ? 0 : (p[0] - b.X) * (p[0] - b.X) + (p[1] - b.Y) * (p[1] - b.Y);
                        if (d < bd) { bd = d; bi = i; }
                    }
                    var pts = pending[bi];
                    pending.RemoveAt(bi);
                    pts = double.IsNaN(b.X) ? pts : StartNear(pts, b.X, b.Y);
                    pts = StartOnStraight(pts);
                    var withTabs = tabs && z < tabTop - 1e-6;
                    ContourPass(pts, z, zPrev, lead, climb, op.RampAngle, withTabs ? new TabInfo { Count = op.Tabs.Count, Width = op.Tabs.Width, Top = tabTop } : null);
                }
                zPrev = z;
            }
        }

        private void ContourPass(double[] pts, double z, double zPrev, double lead, bool climb, double rampAngle, TabInfo? tabs)
        {
            var n = pts.Length / 2;
            var x0 = pts[0];
            var y0 = pts[1];
            var tx = pts[2] - x0;
            var ty = pts[3] - y0;
            var tl = Math.Sqrt(tx * tx + ty * ty);
            if (tl == 0) tl = 1;
            var T = (X: tx / tl, Y: ty / tl);
            // Air is on the left when climbing (the part on the right), on the right otherwise.
            var side = climb ? 1 : -1;
            var N = (X: -T.Y * side, Y: T.X * side);
            var zStart = Math.Min(zPrev, StockTop) + 0.5;
            void Arc(double cx, double cy, double from, double sweep, double zz, bool feed)
            {
                const int arcSteps = 12;
                for (var i = 1; i <= arcSteps; i++)
                {
                    var a = from + (sweep * i) / arcSteps;
                    var px = cx + lead * Math.Cos(a);
                    var py = cy + lead * Math.Sin(a);
                    if (feed) b.Feed(px, py, zz); else b.Plunge(px, py, zz);
                }
            }
            // Lead-in: a quarter arc from the air side, tangent at the start.
            if (lead > 1e-6)
            {
                var cx = x0 + N.X * lead;
                var cy = y0 + N.Y * lead;
                var aStart = Math.Atan2(-T.Y, -T.X);
                var sx = cx + lead * Math.Cos(aStart);
                var sy = cy + lead * Math.Sin(aStart);
                // The lead starts beside the slot the passes above cut, where the tool's edge may
                // still be in stock: down from the retract height at the plunge feed.
                b.RapidTo(sx, sy, b.Retract);
                b.Plunge(sx, sy, zStart);
                var aEnd = Math.Atan2(-N.Y, -N.X);
                var sweep = aEnd - aStart;
                while (sweep > Math.PI) sweep -= 2 * Math.PI;
                while (sweep < -Math.PI) sweep += 2 * Math.PI;
                Arc(cx, cy, aStart, sweep, zStart, true);
            }
            else
            {
                b.RapidTo(x0, y0, b.Retract);
                b.Plunge(x0, y0, zStart);
            }
            // Ramp down along the loop, then once round at depth.
            if (tabs == null) RampLoop(pts, zStart, z, rampAngle);
            else
            {
                RampLoop(pts, zStart, Math.Max(z, tabs.Top), rampAngle);
                // Lifted over the tabs on the last levels.
                var len = Grid.PolyLength(pts, 2, true);
                var span = tabs.Width + R * 2;
                var count = (int)tabs.Count;
                var centers = Enumerable.Range(0, count).Select(i => ((i + 0.5) * len) / tabs.Count).ToArray();
                bool InTab(double sPos) => centers.Any(c => Math.Abs(sPos - c) < span / 2);
                double ZAt(double sPos) => InTab(sPos) ? Math.Max(z, tabs.Top) : z;
                var sPos = 0.0;
                b.Plunge(x0, y0, ZAt(0));
                for (var i = 1; i <= n; i++)
                {
                    var a = (i - 1) % n;
                    var c = i % n;
                    var ax = pts[a * 2];
                    var ay = pts[a * 2 + 1];
                    var cx = pts[c * 2];
                    var cy = pts[c * 2 + 1];
                    var l = Math.Sqrt((cx - ax) * (cx - ax) + (cy - ay) * (cy - ay));
                    // Split the segment where it enters or leaves a tab.
                    var cuts = new List<double> { 0, 1 };
                    foreach (var ct in centers)
                        foreach (var e in new[] { ct - span / 2, ct + span / 2 })
                        {
                            var t = (e - sPos) / (l != 0 ? l : 1);
                            if (t > 0 && t < 1) cuts.Add(t);
                        }
                    cuts.Sort((p, q) => p.CompareTo(q));
                    for (var k = 1; k < cuts.Count; k++)
                    {
                        var t0 = cuts[k - 1];
                        var t1 = cuts[k];
                        var zz = ZAt(sPos + l * (t0 + t1) / 2);
                        var px = ax + (cx - ax) * t0;
                        var py = ay + (cy - ay) * t0;
                        if (Math.Abs(b.Z - zz) > 1e-9) b.Plunge(px, py, zz);
                        b.Feed(ax + (cx - ax) * t1, ay + (cy - ay) * t1, zz);
                    }
                    sPos += l;
                }
            }
            // Lead-out: a quarter arc back to the air side.
            if (lead > 1e-6)
            {
                var ex = b.X;
                var ey = b.Y;
                var cx = ex + N.X * lead;
                var cy = ey + N.Y * lead;
                var aStart = Math.Atan2(-N.Y, -N.X);
                var aEnd = Math.Atan2(T.Y, T.X);
                var sweep = aEnd - aStart;
                while (sweep > Math.PI) sweep -= 2 * Math.PI;
                while (sweep < -Math.PI) sweep += 2 * Math.PI;
                Arc(cx, cy, aStart, sweep, b.Z, true);
            }
            b.Rapid(b.X, b.Y, b.Retract);
        }

        public void Pocket(PocketOp op)
        {
            var floors = input.Floors ?? Array.Empty<double[]>();
            if (floors.Length == 0) throw new CamError("Pick the floor faces of the pockets.");
            // Group the floors by height.
            var groups = new List<(double Z, List<double[]> Tris)>();
            foreach (var t in floors)
            {
                double zs = 0;
                var n = 0;
                var flat = true;
                for (var i = 0; i < t.Length; i += 9)
                {
                    var ux = t[i + 3] - t[i];
                    var uy = t[i + 4] - t[i + 1];
                    var uz = t[i + 5] - t[i + 2];
                    var vx = t[i + 6] - t[i];
                    var vy = t[i + 7] - t[i + 1];
                    var vz = t[i + 8] - t[i + 2];
                    var nx = uy * vz - uz * vy;
                    var ny = uz * vx - ux * vz;
                    var nz = ux * vy - uy * vx;
                    var l = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (l > 1e-12 && Math.Abs(nz) / l < 0.999) flat = false;
                    zs += t[i + 2] + t[i + 5] + t[i + 8];
                    n += 3;
                }
                if (!flat || n == 0) { b.Warnings.Add("A picked face is not flat and facing the tool; it was skipped."); continue; }
                var z = Js.Round((zs / n) * 1e4) / 1e4;
                var gi = groups.FindIndex(g => Math.Abs(g.Z - z) < 1e-3);
                if (gi >= 0) groups[gi].Tris.Add(t); else groups.Add((z, new List<double[]> { t }));
            }
            var order = groups.OrderByDescending(g => g.Z).ToList();
            var stepover = ClearStep(op.Stepover, op.Pattern);
            steps = order.Sum(g => StepLevels(StockTop, g.Z + op.FloorLeave, op.Stepdown).Count + 1);
            foreach (var (zf, tris) in order)
            {
                var x0 = double.PositiveInfinity;
                var y0 = double.PositiveInfinity;
                var x1 = double.NegativeInfinity;
                var y1 = double.NegativeInfinity;
                foreach (var t in tris)
                    for (var i = 0; i < t.Length; i += 3)
                    {
                        x0 = Math.Min(x0, t[i]);
                        x1 = Math.Max(x1, t[i]);
                        y0 = Math.Min(y0, t[i + 1]);
                        y1 = Math.Max(y1, t[i + 1]);
                    }
                var m = R + 2;
                var r = MakeRegion(x0 - m, y0 - m, x1 + m, y1 + m, Cutters.CutterOf(tool, op.Leave), 0);
                Tick();
                // Near the floor: the tool must reach over it.
                var g = r.Grid;
                var on = new byte[g.Nx * g.Ny];
                foreach (var t in tris) RasterTriangles(g, t, on);
                var d2 = Grid.Edt(g, k => on[k] != 0);
                var dist = new double[d2.Length];
                for (var k = 0; k < d2.Length; k++) dist[k] = Math.Sqrt(d2[k]) * g.C;
                var reach = R * 0.98;
                r.Limit = dist.Select(d => reach - d).ToArray();
                r.LimitAt = (x, y) => reach - Grid.Sample(g, dist, x, y);
                var levels = StepLevels(StockTop, zf + op.FloorLeave, op.Stepdown);
                Clear(r, levels, new ClearOptions
                {
                    Stepover = stepover,
                    Pattern = op.Pattern,
                    Climb = op.Direction != CamDirection.conventional,
                    Entry = op.Entry,
                    RampAngle = op.RampAngle,
                    Tol = 0.005,
                    MaterialTop = StockTop,
                });
            }
        }

        public void Rough(RoughOp op)
        {
            var st = part.Frame.Stock;
            var m = R + 2;
            var cutter = Cutters.CutterOf(tool, op.Leave);
            var flats = FlatHeights(part.Tris, PartBottom, StockTop).Select(h => h + op.FloorLeave).ToArray();
            var levels = StepLevels(StockTop, PartBottom + op.FloorLeave, op.Stepdown, flats);
            steps = levels.Count + 1;
            var r = MakeRegion(st.Min.X - m, st.Min.Y - m, st.Max.X + m, st.Max.Y + m, cutter, op.FloorLeave);
            Tick();
            // The tool stays within the stock (plus most of its radius, to cut its edges).
            var gx = R * 0.9;
            double Lim(double x, double y) => Math.Min(Math.Min(x - (st.Min.X - gx), st.Max.X + gx - x), Math.Min(y - (st.Min.Y - gx), st.Max.Y + gx - y));
            var g = r.Grid;
            r.Limit = new double[g.Nx * g.Ny];
            for (var j = 0; j < g.Ny; j++) for (var i = 0; i < g.Nx; i++) r.Limit[j * g.Nx + i] = Lim(g.X0 + i * g.C, g.Y0 + j * g.C);
            r.LimitAt = Lim;
            Clear(r, levels, new ClearOptions
            {
                Stepover = ClearStep(op.Stepover, op.Pattern),
                Pattern = op.Pattern,
                Climb = op.Direction != CamDirection.conventional,
                Entry = op.Entry,
                RampAngle = op.RampAngle,
                Tol = 0.01,
                MaterialTop = StockTop,
            });
        }

        /// <summary>Holes that open toward the tool, from the cylinders.</summary>
        private List<Hole> Holes(bool picked, double? diameter)
        {
            var cyl = (input.Cylinders ?? new List<Cylinder>()).Where(c => Math.Abs(Math.Abs(c.D.Z) - 1) < 1e-3 && (!picked || c.Picked)).ToList();
            // Merge faces of the same hole (split cylinders).
            var holes = new List<Hole>();
            foreach (var c in cyl)
            {
                var top = double.NegativeInfinity;
                var bottom = double.PositiveInfinity;
                for (var i = 2; i < c.Tris.Length; i += 3) { top = Math.Max(top, c.Tris[i]); bottom = Math.Min(bottom, c.Tris[i]); }
                if (!double.IsFinite(top)) continue;
                var h = holes.FirstOrDefault(o => Math.Sqrt((o.X - c.P.X) * (o.X - c.P.X) + (o.Y - c.P.Y) * (o.Y - c.P.Y)) < 1e-3 && Math.Abs(o.R - c.Radius) < 1e-3);
                if (h != null) { h.Top = Math.Max(h.Top, top); h.Bottom = Math.Min(h.Bottom, bottom); }
                else holes.Add(new Hole { X = c.P.X, Y = c.P.Y, R = c.Radius, Top = top, Bottom = bottom });
            }
            var pin = new DropCutter(part.Index, Cutters.MakeCutter("flat", 1e-3, 0, 0));
            var output = new List<Hole>();
            foreach (var h in holes)
            {
                if (diameter != null && Math.Abs(2 * h.R - diameter.Value) > Math.Max(0.05, diameter.Value * 0.01)) continue;
                // A hole, not a boss: nothing at its centre down to its bottom.
                var centre = pin.Drop(h.X, h.Y);
                if (centre > h.Bottom + 1e-3) continue;
                // Reachable from above: a cutter nearly as wide goes down to the bottom.
                var wide = new DropCutter(part.Index, Cutters.MakeCutter("flat", h.R * 0.95, 0, 0)).Drop(h.X, h.Y);
                if (wide > h.Bottom + 1e-3) continue;
                // Through when that cutter goes on past the bottom (a drill point's depth): not a
                // counterbore, whose floor stops it though its centre is open (the smaller hole).
                var point = h.R / Math.Tan((59 * Math.PI) / 180);
                output.Add(new Hole { X = h.X, Y = h.Y, R = h.R, Top = h.Top, Bottom = h.Bottom, Through = wide < h.Bottom - point - 1e-2 });
            }
            return NearestOrder(output);
        }

        public void Drill(DrillOp op)
        {
            var anyPicked = (input.Cylinders ?? new List<Cylinder>()).Any(c => c.Picked);
            var holes = Holes(anyPicked, anyPicked ? null : tool.Diameter);
            if (holes.Count == 0)
            {
                b.Warnings.Add(anyPicked
                    ? "None of the picked faces is a hole that opens toward the tool."
                    : $"No hole of the tool's diameter ({Js.Num(tool.Diameter)} mm) opens toward the tool. Pick the holes to drill.");
                return;
            }
            var cutter = Cutters.CutterOf(tool);
            var tip = cutter.Kind == "cone" ? cutter.R * cutter.K : 0;
            steps = holes.Count;
            foreach (var h in holes)
            {
                Tick();
                if (Math.Abs(2 * h.R - tool.Diameter) > Math.Max(0.05, h.R * 0.02))
                    b.Warnings.Add($"A hole of {(2 * h.R).ToString("F3", CultureInfo.InvariantCulture)} mm is drilled with a {Js.Num(tool.Diameter)} mm tool.");
                var z = h.Through ? h.Bottom - Math.Max(0, op.Breakthrough) - (op.TipThrough ? tip : 0) : h.Bottom;
                if (h.Through)
                {
                    // Not on into the part below the hole (within the hole's width).
                    var below = new DropCutter(part.Index, Cutters.CutterOf(tool.Type, Math.Min(tool.Diameter, h.R * 1.9), tool.CornerRadius, tool.TipAngle)).Drop(h.X, h.Y);
                    if (z < below)
                    {
                        z = below;
                        b.Warnings.Add($"A hole of {(2 * h.R).ToString("F3", CultureInfo.InvariantCulture)} mm is drilled short of its breakthrough: the part is below it.");
                    }
                }
                // From the retract height over the stock: the stock over the hole may not be cut yet.
                b.Cycle(h.X, h.Y, new CycleInfo
                {
                    Cycle = op.Cycle,
                    R = b.Retract,
                    Z = z,
                    Peck = op.Cycle == DrillCycle.drill ? 0 : Math.Max(0.05, op.Peck),
                    Dwell = Math.Max(0, op.Dwell),
                });
            }
        }

        public void Bore(BoreOp op)
        {
            var anyPicked = (input.Cylinders ?? new List<Cylinder>()).Any(c => c.Picked);
            var holes = Holes(anyPicked, null).Where(h => h.R - op.Leave > R * 1.05).ToList();
            if (holes.Count == 0)
            {
                b.Warnings.Add(anyPicked ? "No picked hole is larger than the tool." : "Pick the holes to bore; they must be larger than the tool.");
                return;
            }
            if (!anyPicked) b.Warnings.Add("No holes picked: every hole larger than the tool is bored.");
            steps = holes.Count;
            var climb = op.Direction != CamDirection.conventional;
            foreach (var h in holes)
            {
                Tick();
                var rh = h.R - op.Leave - R;
                var z = h.Through ? h.Bottom - Math.Max(0, op.Breakthrough) : h.Bottom;
                // Down from over the stock (it may not be cut over the hole yet).
                var zFrom = StockTop + 0.5;
                // A helix at the wall alone would leave a core standing in a hole wider than
                // two tools: helices from the middle out, a tool radius apart, the wall's last.
                var radii = new List<double> { rh };
                var inner = R * 0.5;
                var n = rh > R ? (int)Math.Ceiling((rh - inner) / R) : 0;
                for (var k = 1; k <= n; k++) radii.Insert(0, rh - ((rh - inner) * k) / n);
                for (var i = 0; i < radii.Count; i++)
                {
                    var rr = radii[i];
                    if (i == 0) b.RapidTo(h.X + rr, h.Y, b.Retract);
                    else { b.Rapid(b.X, b.Y, zFrom); b.Rapid(h.X + rr, h.Y, zFrom); }
                    Helix(h.X, h.Y, rr, zFrom, z, Math.Max(0.05, op.Pitch), climb);
                }
                // Away from the wall and out through the middle.
                b.Feed(h.X, h.Y, z);
                b.Rapid(h.X, h.Y, b.Retract);
            }
        }

        public void Parallel(ParallelOp op)
        {
            var cutter = Cutters.CutterOf(tool, op.Leave);
            var dc = new DropCutter(part.Index, cutter);
            var pb = part.Frame.Part;
            var st = part.Frame.Stock;
            var box = op.Boundary == ParallelBoundary.stock
                ? (X0: st.Min.X, Y0: st.Min.Y, X1: st.Max.X, Y1: st.Max.Y)
                : (X0: pb.Min.X - R, Y0: pb.Min.Y - R, X1: pb.Max.X + R, Y1: pb.Max.Y + R);
            var floor = PartBottom;
            var a = (op.Angle * Math.PI) / 180;
            var ca = Math.Cos(a);
            var sa = Math.Sin(a);
            var cs = new[] { (X: box.X0, Y: box.Y0), (X: box.X1, Y: box.Y0), (X: box.X1, Y: box.Y1), (X: box.X0, Y: box.Y1) };
            var us = cs.Select(c => c.X * ca + c.Y * sa).ToArray();
            var vs = cs.Select(c => -c.X * sa + c.Y * ca).ToArray();
            var u0 = us.Min();
            var u1 = us.Max();
            var v0 = vs.Min();
            var v1 = vs.Max();
            (double X, double Y) Xy(double u, double v) => (u * ca - v * sa, u * sa + v * ca);
            bool InBox(double x, double y) => x >= box.X0 - 1e-9 && x <= box.X1 + 1e-9 && y >= box.Y0 - 1e-9 && y <= box.Y1 + 1e-9;
            var ds = Clamp(Math.Min(op.Stepover, R / 4), 0.05, 0.25);
            var step = Math.Max(op.Stepover, 0.01);
            var nLines = Math.Max(1, (int)Math.Floor((v1 - v0) / step) + 1);
            var vStart = v0 + ((v1 - v0) - (nLines - 1) * step) / 2;
            steps = nLines;
            double? ZAt(double x, double y)
            {
                var z = dc.Drop(x, y);
                if (z <= DropCutter.NO_CONTACT / 2) return op.Boundary == ParallelBoundary.stock ? floor + op.Leave : null;
                return z + op.Leave;
            }
            var runs = new List<double[]>();
            for (var li = 0; li < nLines; li++)
            {
                Tick();
                var v = vStart + li * step;
                var nu = Math.Max(1, (int)Math.Ceiling((u1 - u0) / ds));
                var cur = new List<double>();
                var lineRuns = new List<double[]>();
                for (var k = 0; k <= nu; k++)
                {
                    var u = u0 + ((u1 - u0) * k) / nu;
                    var (x, y) = Xy(u, v);
                    var z = InBox(x, y) ? ZAt(x, y) : null;
                    if (z == null) { if (cur.Count >= 6) lineRuns.Add(cur.ToArray()); cur.Clear(); continue; }
                    cur.Add(x);
                    cur.Add(y);
                    cur.Add(z.Value);
                }
                if (cur.Count >= 6) lineRuns.Add(cur.ToArray());
                if (li % 2 != 0) { lineRuns.Reverse(); foreach (var r in lineRuns) Reverse3(r); }
                foreach (var r in lineRuns) runs.Add(Grid.Simplify(r, Math.Max(op.Tolerance, 1e-4), 3));
            }
            LinkRuns(runs, dc, op.Leave, op.Stepover, ds);
        }

        /// <summary>Cuts 3D runs in order, staying down over short gaps (following the surface) and lifting over long ones.</summary>
        private void LinkRuns(List<double[]> runs, DropCutter dc, double lift, double stepover, double ds)
        {
            foreach (var r in runs)
            {
                var x = r[0];
                var y = r[1];
                var z = r[2];
                var gap = double.IsNaN(b.X) ? double.PositiveInfinity : Math.Sqrt((x - b.X) * (x - b.X) + (y - b.Y) * (y - b.Y));
                if (gap <= stepover * 2 + ds && b.Z < b.Retract)
                {
                    // Follow the surface across.
                    var n = Math.Max(1, (int)Math.Ceiling(gap / ds));
                    var px = b.X;
                    var py = b.Y;
                    for (var k = 1; k < n; k++)
                    {
                        var qx = px + ((x - px) * k) / n;
                        var qy = py + ((y - py) * k) / n;
                        var qz = dc.Drop(qx, qy);
                        b.Feed(qx, qy, Math.Max(qz + lift, Math.Min(b.Z, z)));
                    }
                    b.Feed(x, y, z);
                }
                else
                {
                    // Finishing follows roughing that leaves stock: down from the retract height at the plunge feed.
                    b.RapidTo(x, y, b.Retract);
                    b.Plunge(x, y, z);
                }
                for (var i = 3; i < r.Length; i += 3) b.Feed(r[i], r[i + 1], r[i + 2]);
            }
        }

        public void Waterline(WaterlineOp op)
        {
            var pb = part.Frame.Part;
            var m = R + op.Leave + 3;
            var cutter = Cutters.CutterOf(tool, op.Leave);
            var topZ = PartTop + op.Leave;
            var levels = StepLevels(topZ, PartBottom + op.Leave + 1e-3, op.Stepdown);
            steps = levels.Count + 1;
            var r = MakeRegion(pb.Min.X - m, pb.Min.Y - m, pb.Max.X + m, pb.Max.Y + m, cutter, op.Leave, Clamp(R / 6, 0.05, 0.4));
            Tick();
            var climb = op.Direction != CamDirection.conventional;
            foreach (var z in levels)
            {
                Tick();
                var loops = Boundary(r, z, Math.Max(op.Tolerance, 1e-4)).Where(l => l.Closed).ToList();
                var pending = loops.Select(l => climb ? l.Pts : Reverse2((double[])l.Pts.Clone())).ToList();
                while (pending.Count > 0)
                {
                    var bi = 0;
                    var bd = double.PositiveInfinity;
                    for (var i = 0; i < pending.Count; i++)
                    {
                        var p = pending[i];
                        for (var k = 0; k < p.Length; k += 2)
                        {
                            var d = double.IsNaN(b.X) ? 0 : (p[k] - b.X) * (p[k] - b.X) + (p[k + 1] - b.Y) * (p[k + 1] - b.Y);
                            if (d < bd) { bd = d; bi = i; }
                        }
                    }
                    var raw = pending[bi];
                    pending.RemoveAt(bi);
                    var pts = double.IsNaN(b.X) ? raw : StartNear(raw, b.X, b.Y);
                    b.RapidTo(pts[0], pts[1], b.Retract);
                    b.Plunge(pts[0], pts[1], z);
                    Loop(pts, z);
                    b.Rapid(b.X, b.Y, b.Retract);
                }
            }
        }
    }

    /// <summary>Reverses a 2D point list in place (keeping its first point first).</summary>
    private static double[] Reverse2(double[] pts)
    {
        var n = pts.Length / 2;
        var output = new double[pts.Length];
        output[0] = pts[0];
        output[1] = pts[1];
        var k = 2;
        for (var i = n - 1; i >= 1; i--)
        {
            output[k++] = pts[i * 2];
            output[k++] = pts[i * 2 + 1];
        }
        Array.Copy(output, pts, pts.Length);
        return pts;
    }

    private static void Reverse3(double[] pts)
    {
        var n = pts.Length / 3;
        for (int i = 0, j = n - 1; i < j; i++, j--)
            for (var k = 0; k < 3; k++)
            {
                var t = pts[i * 3 + k];
                pts[i * 3 + k] = pts[j * 3 + k];
                pts[j * 3 + k] = t;
            }
    }

    /// <summary>Starts a closed loop in the middle of its longest segment (leads and tabs sit better there than on a corner).</summary>
    private static double[] StartOnStraight(double[] pts)
    {
        var n = pts.Length / 2;
        var best = 0;
        var bl = -1.0;
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            var l = Math.Sqrt((pts[j * 2] - pts[i * 2]) * (pts[j * 2] - pts[i * 2]) + (pts[j * 2 + 1] - pts[i * 2 + 1]) * (pts[j * 2 + 1] - pts[i * 2 + 1]));
            if (l > bl) { bl = l; best = i; }
        }
        var jj = (best + 1) % n;
        var mx = (pts[best * 2] + pts[jj * 2]) / 2;
        var my = (pts[best * 2 + 1] + pts[jj * 2 + 1]) / 2;
        var output = new List<double> { mx, my };
        for (var k = 1; k <= n; k++)
        {
            var q = (best + k) % n;
            output.Add(pts[q * 2]);
            output.Add(pts[q * 2 + 1]);
        }
        return output.ToArray();
    }

    /// <summary>4-connected components of a node mask (labels from 1; 0 outside).</summary>
    private static int[] Components(GridSpec g, byte[] m)
    {
        var label = new int[m.Length];
        var next = 0;
        var stack = new List<int>();
        for (var k = 0; k < m.Length; k++)
        {
            if (m[k] == 0 || label[k] != 0) continue;
            next++;
            label[k] = next;
            stack.Add(k);
            while (stack.Count > 0)
            {
                var p = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                var i = p % g.Nx;
                var j = (p - i) / g.Nx;
                if (i > 0) { var q = p - 1; if (m[q] != 0 && label[q] == 0) { label[q] = next; stack.Add(q); } }
                if (i < g.Nx - 1) { var q = p + 1; if (m[q] != 0 && label[q] == 0) { label[q] = next; stack.Add(q); } }
                if (j > 0) { var q = p - g.Nx; if (m[q] != 0 && label[q] == 0) { label[q] = next; stack.Add(q); } }
                if (j < g.Ny - 1) { var q = p + g.Nx; if (m[q] != 0 && label[q] == 0) { label[q] = next; stack.Add(q); } }
            }
        }
        return label;
    }

    /// <summary>Sets the nodes covered by the triangles (projected on XY).</summary>
    private static void RasterTriangles(GridSpec g, double[] t, byte[] output)
    {
        for (var o = 0; o + 8 < t.Length; o += 9)
        {
            var ax = t[o];
            var ay = t[o + 1];
            var bx = t[o + 3];
            var by = t[o + 4];
            var cx = t[o + 6];
            var cy = t[o + 7];
            var i0 = (int)Math.Max(0, Math.Ceiling((Math.Min(ax, Math.Min(bx, cx)) - g.X0) / g.C));
            var i1 = (int)Math.Min(g.Nx - 1, Math.Floor((Math.Max(ax, Math.Max(bx, cx)) - g.X0) / g.C));
            var j0 = (int)Math.Max(0, Math.Ceiling((Math.Min(ay, Math.Min(by, cy)) - g.Y0) / g.C));
            var j1 = (int)Math.Min(g.Ny - 1, Math.Floor((Math.Max(ay, Math.Max(by, cy)) - g.Y0) / g.C));
            var d = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (Math.Abs(d) < 1e-14) continue;
            for (var j = j0; j <= j1; j++)
            {
                var y = g.Y0 + j * g.C;
                for (var i = i0; i <= i1; i++)
                {
                    var x = g.X0 + i * g.C;
                    var w1 = ((bx - x) * (cy - y) - (cx - x) * (by - y)) / d;
                    var w2 = ((cx - x) * (ay - y) - (ax - x) * (cy - y)) / d;
                    var w3 = 1 - w1 - w2;
                    if (w1 >= -1e-9 && w2 >= -1e-9 && w3 >= -1e-9) output[j * g.Nx + i] = 1;
                }
            }
        }
    }

    /// <summary>Heights of the part's flat areas facing the tool, between two heights.</summary>
    public static List<double> FlatHeights(double[] tris, double lo, double hi)
    {
        var output = new List<double>();
        for (var o = 0; o + 8 < tris.Length; o += 9)
        {
            var ux = tris[o + 3] - tris[o];
            var uy = tris[o + 4] - tris[o + 1];
            var uz = tris[o + 5] - tris[o + 2];
            var vx = tris[o + 6] - tris[o];
            var vy = tris[o + 7] - tris[o + 1];
            var vz = tris[o + 8] - tris[o + 2];
            var nx = uy * vz - uz * vy;
            var ny = uz * vx - ux * vz;
            var nz = ux * vy - uy * vx;
            var l = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (l < 1e-12 || Math.Abs(nz) / l < 0.99999) continue;
            var z = (tris[o + 2] + tris[o + 5] + tris[o + 8]) / 3;
            if (z <= lo + 1e-6 || z >= hi - 1e-6) continue;
            if (output.All(h => Math.Abs(h - z) > 0.005)) output.Add(z);
        }
        return output;
    }

    private static List<Hole> NearestOrder(List<Hole> items)
    {
        var left = items.ToList();
        var output = new List<Hole>();
        double x = 0, y = 0;
        while (left.Count > 0)
        {
            var bi = 0;
            var bd = double.PositiveInfinity;
            for (var i = 0; i < left.Count; i++)
            {
                var h = left[i];
                var d = (h.X - x) * (h.X - x) + (h.Y - y) * (h.Y - y);
                if (d < bd) { bd = d; bi = i; }
            }
            var picked = left[bi];
            left.RemoveAt(bi);
            output.Add(picked);
            x = picked.X;
            y = picked.Y;
        }
        return output;
    }

    /// <summary>Was generation stopped (a newer request replaced it)?</summary>
    public static bool IsCancelled(Exception e) => e is Cancelled;
}
