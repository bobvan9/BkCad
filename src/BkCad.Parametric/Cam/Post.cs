// Ported from reference/everything/src/parametric/src/cam/post.ts (AGPL-3.0-only).
// Post processing: toolpaths to G-code for a controller. Straight feeds that
// follow circles are written as arcs (G2/G3, helical when the height changes
// steadily), drilling as canned cycles where the controller has them.

using System.Globalization;
using System.Text;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Cam;

public sealed class PostOperation
{
    public string Name { get; set; } = "";
    public CamTool Tool { get; set; } = new();
    public double Rpm { get; set; }
    public double Feed { get; set; }
    public double Plunge { get; set; }
    public Toolpath Toolpath { get; set; } = new();
}

public sealed class PostSetup
{
    public string Name { get; set; } = "";
    public double WorkOffset { get; set; }
    public List<PostOperation> Ops { get; set; } = new();
}

public sealed class PostJob
{
    /// <summary>Program name (the part's).</summary>
    public string Name { get; set; } = "";
    public CamPost Post { get; set; } = new();
    public string Units { get; set; } = "mm";
    public List<PostSetup> Setups { get; set; } = new();
    /// <summary>Comment lines for the header (date, generator...).</summary>
    public List<string>? Notes { get; set; }
}

public static class Post
{
    private sealed class Dialect
    {
        public bool Percent;
        public bool ONumber;
        public string ToolChange = "m6";
        public bool LengthComp;
        public bool Home;
        public bool Canned;
        /// <summary>G82 dwell word: milliseconds (Fanuc, Haas) or seconds.</summary>
        public bool DwellMs;
        public string End = "M30";
    }

    private static readonly Dictionary<CamController, Dialect> DIALECTS = new()
    {
        [CamController.fanuc] = new Dialect { Percent = true, ONumber = true, ToolChange = "m6", LengthComp = true, Home = true, Canned = true, DwellMs = true, End = "M30" },
        [CamController.haas] = new Dialect { Percent = true, ONumber = true, ToolChange = "m6", LengthComp = true, Home = true, Canned = true, DwellMs = true, End = "M30" },
        [CamController.mach3] = new Dialect { Percent = false, ONumber = false, ToolChange = "m6", LengthComp = true, Home = false, Canned = true, DwellMs = false, End = "M30" },
        [CamController.linuxcnc] = new Dialect { Percent = true, ONumber = false, ToolChange = "m6", LengthComp = true, Home = false, Canned = true, DwellMs = false, End = "M2" },
        // Grbl has no tool changer, no tool length offsets and no canned cycles.
        [CamController.grbl] = new Dialect { Percent = false, ONumber = false, ToolChange = "pause", LengthComp = false, Home = false, Canned = false, DwellMs = false, End = "M30" },
    };

    /// <summary>Comment text safe inside parentheses.</summary>
    private static string Comment(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            if (ch == '(' || ch == ')') continue;
            sb.Append(ch >= 0x20 && ch <= 0x7e ? ch : '?');
        }
        var t = sb.ToString().Trim();
        if (t.Length > 120) t = t.Substring(0, 120);
        return "(" + t + ")";
    }

    private static string Fixed(double v, int decimals) => v.ToString("F" + decimals, CultureInfo.InvariantCulture);

    public static string PostProcess(PostJob job)
    {
        var d = DIALECTS[job.Post.Controller];
        var inch = job.Units == "in";
        var k = inch ? 1 / 25.4 : 1;
        var dec = inch ? 4 : 3;
        string Num(double v)
        {
            var s = Fixed(v * k, dec);
            if (s.Contains('.')) s = s.TrimEnd('0');
            if (s == "-0." || s == "-0") s = "0.";
            return s;
        }
        string FeedNum(double v)
        {
            var f = v * k;
            var s = Fixed(f, inch ? 2 : 1);
            s = s.TrimEnd('0');
            return s;
        }
        var lines = new List<string>();
        var n = 0;
        void Out(string s)
        {
            // Sequence numbers start again after N99999 (five digits on most controllers).
            if (job.Post.LineNumbers && s.Length > 0 && !s.StartsWith('%') && !s.StartsWith('O')) { n = n >= 99990 ? 10 : n + 10; lines.Add($"N{n} {s}"); }
            else lines.Add(s);
        }
        if (d.Percent) lines.Add("%");
        if (d.ONumber) lines.Add($"O{Js.Num(job.Post.Program).PadLeft(4, '0')} {Comment(job.Name)}");
        else Out(Comment(job.Name));
        foreach (var note in job.Notes ?? new List<string>()) Out(Comment(note));
        // Tool list.
        var tools = new List<CamTool>();
        var toolAt = new Dictionary<double, int>();
        foreach (var s in job.Setups)
            foreach (var o in s.Ops)
            {
                if (toolAt.TryGetValue(o.Tool.Number, out var idx)) tools[idx] = o.Tool;
                else { toolAt[o.Tool.Number] = tools.Count; tools.Add(o.Tool); }
            }
        foreach (var t in tools.OrderBy(t => t.Number)) Out(Comment($"T{Js.Num(t.Number)} D={Num(t.Diameter)} {t.Name}"));
        Out(job.Post.Controller == CamController.grbl ? "G90 G94 G17" : "G90 G94 G17 G40 G49 G80");
        Out(inch ? "G20" : "G21");
        if (d.Home) { Out("G28 G91 Z0."); Out("G90"); }

        // Modal state.
        double x = double.NaN, y = double.NaN, z = double.NaN, f = double.NaN;
        var motion = "";
        double? tool = null;
        var lengthDone = false;
        string Words(double nx, double ny, double nz)
        {
            var s = "";
            if (Num(nx) != Num(x)) s += $" X{Num(nx)}";
            if (Num(ny) != Num(y)) s += $" Y{Num(ny)}";
            if (Num(nz) != Num(z)) s += $" Z{Num(nz)}";
            return s;
        }
        void Rapid(double nx, double ny, double nz)
        {
            var w = Words(nx, ny, nz);
            if (w.Length == 0) return;
            Out($"{(motion == "G0" ? "" : "G0")}{w}".Trim());
            motion = "G0";
            x = nx;
            y = ny;
            z = nz;
        }
        void Linear(double nx, double ny, double nz, double feed)
        {
            var w = Words(nx, ny, nz);
            if (w.Length == 0) return;
            var fw = FeedNum(feed) != FeedNum(f) ? $" F{FeedNum(feed)}" : "";
            Out($"{(motion == "G1" ? "" : "G1")}{w}{fw}".Trim());
            motion = "G1";
            x = nx;
            y = ny;
            z = nz;
            f = feed;
        }
        void Arc(bool cw, double nx, double ny, double nz, double cx, double cy, double feed)
        {
            // An arc ending where it starts (as written) is a full circle to the controller.
            if (Num(nx) == Num(x) && Num(ny) == Num(y)) { Linear(nx, ny, nz, feed); return; }
            var g = cw ? "G2" : "G3";
            var w = $" X{Num(nx)} Y{Num(ny)}";
            if (Num(nz) != Num(z)) w += $" Z{Num(nz)}";
            w += $" I{Num(cx - x)} J{Num(cy - y)}";
            var fw = FeedNum(feed) != FeedNum(f) ? $" F{FeedNum(feed)}" : "";
            Out($"{g}{w}{fw}");
            motion = g;
            x = nx;
            y = ny;
            z = nz;
            f = feed;
        }
        void Dwell(double sec)
        {
            if (sec <= 0) return;
            // Fanuc: X in seconds; Haas: P without a decimal point in milliseconds (its mills have no X
            // dwell word); the others: P in seconds.
            var c = job.Post.Controller;
            Out(c == CamController.fanuc ? $"G4 X{Fixed(sec, 2)}" : c == CamController.haas ? $"G4 P{Js.Num(Js.Round(sec * 1000))}" : $"G4 P{Fixed(sec, 2)}");
        }

        double? offset = null;
        foreach (var setup in job.Setups)
        {
            Out(Comment(setup.Name));
            // A later setup: the tool is positioned again in its work offset, and the program stops for
            // the part to be turned when the setup uses the same offset as the one before.
            var newSetup = tool != null;
            var refixture = newSetup && setup.WorkOffset == offset;
            offset = setup.WorkOffset;
            foreach (var op in setup.Ops)
            {
                // Nothing to cut (no holes found...): no tool change, and the next operation still gets the
                // tool length offset.
                if (op.Toolpath.Moves.Length < 4) continue;
                Out(Comment(op.Name));
                var t = op.Tool;
                if (tool != t.Number || newSetup)
                {
                    var stopped = false;
                    if (tool != null)
                    {
                        Out("M9");
                        Out("M5");
                        if (d.Home) { Out("G28 G91 Z0."); Out("G90"); }
                    }
                    if (newSetup && refixture) { Out(Comment($"Set up the part for {setup.Name}")); Out("M0"); stopped = true; }
                    if (tool != t.Number)
                    {
                        if (d.ToolChange == "m6") Out($"T{Js.Num(t.Number)} M6");
                        else { Out(Comment($"Change to T{Js.Num(t.Number)} {t.Name}")); if (tool != null && !stopped) Out("M0"); }
                    }
                    newSetup = false;
                    tool = t.Number;
                    lengthDone = false;
                    x = y = z = f = double.NaN;
                    motion = "";
                }
                Out($"S{Js.Num(Js.Round(op.Rpm))} M3");
                Out($"G{Js.Num(setup.WorkOffset)}");
                if (t.Coolant) Out("M8");
                var moves = op.Toolpath.Moves;
                // The first move: across at the clearance height, then down with the length offset.
                var clear = op.Toolpath.Clearance;
                if (!lengthDone)
                {
                    if (moves.Length >= 4)
                    {
                        // Up first, where the tool is, then across.
                        if (!d.LengthComp && Num(z) != Num(clear)) { Out($"G0 Z{Num(clear)}"); z = clear; motion = "G0"; }
                        var fx = moves[1];
                        var fy = moves[2];
                        if (d.LengthComp)
                        {
                            Out($"G0 X{Num(fx)} Y{Num(fy)}");
                            Out($"G43 Z{Num(clear)} H{Js.Num(t.Number)}");
                            x = fx;
                            y = fy;
                            z = clear;
                            motion = "G0";
                        }
                        else Rapid(fx, fy, clear);
                        lengthDone = true;
                    }
                }
                // Moves, with arcs fitted over runs of feeds.
                double FeedOf(int kind) => kind == MoveKind.PLUNGE ? op.Plunge : op.Feed;
                void FlushRun(List<double> run, int kind)
                {
                    if (run.Count == 0) return;
                    var pts = new List<double> { x, y, z };
                    pts.AddRange(run);
                    var arr = pts.ToArray();
                    if (job.Post.Arcs)
                    {
                        WriteArcs(arr, 0.005, (px, py, pz) => Linear(px, py, pz, FeedOf(kind)), (cw, px, py, pz, cx, cy) => Arc(cw, px, py, pz, cx, cy, FeedOf(kind)));
                    }
                    else
                    {
                        for (var i = 3; i < arr.Length; i += 3) Linear(arr[i], arr[i + 1], arr[i + 2], FeedOf(kind));
                    }
                }
                var run = new List<double>();
                var runKind = -1;
                var cycles = op.Toolpath.Cycles;
                var canned = d.Canned && job.Post.CannedCycles;
                var inCycle = "";
                void EndCycle()
                {
                    if (inCycle.Length > 0) { Out("G80"); inCycle = ""; motion = ""; }
                }
                for (var i = 0; i < moves.Length; i += 4)
                {
                    var kind = (int)moves[i];
                    double mx = moves[i + 1], my = moves[i + 2], mz = moves[i + 3];
                    if (kind != runKind || kind == MoveKind.RAPID || kind == MoveKind.CYCLE) { FlushRun(run, runKind); run.Clear(); runKind = kind; }
                    if (kind == MoveKind.RAPID) { EndCycle(); Rapid(mx, my, mz); continue; }
                    if (kind == MoveKind.CYCLE)
                    {
                        var c = cycles[(int)mz];
                        var peck = c.Cycle != DrillCycle.drill && c.Peck > 0;
                        var dwellCanned = c.Dwell > 0 && !peck && (job.Post.Controller == CamController.fanuc || job.Post.Controller == CamController.haas || job.Post.Controller == CamController.linuxcnc);
                        if (canned && (c.Dwell <= 0 || dwellCanned))
                        {
                            if (Num(z) != Num(c.R) && inCycle.Length == 0) Rapid(x, y, c.R);
                            var code = peck ? (c.Cycle == DrillCycle.peck ? "G83" : "G73") : c.Dwell > 0 ? "G82" : "G81";
                            if (inCycle != code)
                            {
                                var extra = peck ? $" Q{Num(c.Peck)}" : c.Dwell > 0 ? $" P{(d.DwellMs ? Js.Num(Js.Round(c.Dwell * 1000)) : Fixed(c.Dwell, 2))}" : "";
                                Out($"G98 {code} X{Num(mx)} Y{Num(my)} Z{Num(c.Z)} R{Num(c.R)}{extra} F{FeedNum(op.Plunge)}");
                                inCycle = code;
                                f = op.Plunge;
                            }
                            else Out($"X{Num(mx)} Y{Num(my)}");
                            x = mx;
                            y = my;
                            z = c.R;
                        }
                        else
                        {
                            EndCycle();
                            var single = new Toolpath { Moves = new[] { (double)MoveKind.CYCLE, mx, my, mz }, Cycles = cycles, Clearance = clear, Warnings = new List<string>() };
                            Toolpaths.ExpandMoves(single, (kk, ex, ey, ez, dw) =>
                            {
                                if (kk == MoveKind.RAPID) Rapid(ex, ey, ez);
                                else { Linear(ex, ey, ez, op.Plunge); Dwell(dw); }
                            });
                        }
                        continue;
                    }
                    EndCycle();
                    run.Add(mx);
                    run.Add(my);
                    run.Add(mz);
                }
                FlushRun(run, runKind);
                EndCycle();
            }
        }
        Out("M9");
        Out("M5");
        if (d.Home) { Out("G28 G91 Z0."); Out("G90"); }
        Out(d.End);
        if (d.Percent) lines.Add("%");
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// Writes a polyline (x, y, z triples; the first point is where the tool is)
    /// as lines and arcs: runs of at least four short segments whose points stay
    /// within `tol` of a circle in XY (their chords' middles within 4 x tol), that
    /// turn one way less than half a turn and descend evenly become one arc.
    /// </summary>
    public static void WriteArcs(double[] pts, double tol, Action<double, double, double> line, Action<bool, double, double, double, double, double> arc)
    {
        var n = pts.Length / 3;
        var i = 0;
        (double X, double Y, double Z) P(int k) => (pts[k * 3], pts[k * 3 + 1], pts[k * 3 + 2]);
        while (i < n - 1)
        {
            var best = -1;
            (double Cx, double Cy, bool Cw)? bestFit = null;
            for (var j = i + 4; j < n && j - i <= 400; j++)
            {
                var fit = FitArc(pts, i, j, tol);
                if (fit == null) break;
                best = j;
                bestFit = fit;
            }
            if (best > 0 && bestFit != null)
            {
                var (ex, ey, ez) = P(best);
                arc(bestFit.Value.Cw, ex, ey, ez, bestFit.Value.Cx, bestFit.Value.Cy);
                i = best;
            }
            else
            {
                var (ex, ey, ez) = P(i + 1);
                line(ex, ey, ez);
                i++;
            }
        }
    }

    private static (double Cx, double Cy, bool Cw)? FitArc(double[] pts, int i, int j, double tol)
    {
        var m = (i + j) >> 1;
        double ax = pts[i * 3], ay = pts[i * 3 + 1], bx = pts[m * 3], by = pts[m * 3 + 1], cx = pts[j * 3], cy = pts[j * 3 + 1];
        var d = 2 * (ax * (by - cy) + bx * (cy - ay) + cx * (ay - by));
        if (Math.Abs(d) < 1e-12) return null;
        var a2 = ax * ax + ay * ay;
        var b2 = bx * bx + by * by;
        var c2 = cx * cx + cy * cy;
        var ox = (a2 * (by - cy) + b2 * (cy - ay) + c2 * (ay - by)) / d;
        var oy = (a2 * (cx - bx) + b2 * (ax - cx) + c2 * (bx - ax)) / d;
        var r = Math.Sqrt((ax - ox) * (ax - ox) + (ay - oy) * (ay - oy));
        if (r < 0.05 || r > 5000) return null;
        // One direction, under half a turn, every point and chord middle on the circle.
        double sweep = 0;
        var dir = 0;
        var z0 = pts[i * 3 + 2];
        var z1 = pts[j * 3 + 2];
        for (var k = i; k < j; k++)
        {
            double px = pts[k * 3], py = pts[k * 3 + 1], qx = pts[(k + 1) * 3], qy = pts[(k + 1) * 3 + 1];
            var a0 = Math.Atan2(py - oy, px - ox);
            var a1 = Math.Atan2(qy - oy, qx - ox);
            var da = a1 - a0;
            while (da > Math.PI) da -= 2 * Math.PI;
            while (da < -Math.PI) da += 2 * Math.PI;
            // Short steps only: a polygon's corners also lie on a circle.
            if (Math.Abs(da) < 1e-12 || Math.Abs(da) > Math.PI / 12) return null;
            var s = Math.Sign(da);
            if (dir == 0) dir = s;
            else if (s != dir) return null;
            sweep += da;
            if (Math.Abs(Math.Sqrt((qx - ox) * (qx - ox) + (qy - oy) * (qy - oy)) - r) > tol) return null;
            var mx = (px + qx) / 2;
            var my = (py + qy) / 2;
            // The arc bulges from the chords the points were sampled on; a little more is allowed there.
            if (Math.Abs(Math.Sqrt((mx - ox) * (mx - ox) + (my - oy) * (my - oy)) - r) > tol * 4) return null;
        }
        if (Math.Abs(sweep) >= Math.PI * 0.999) return null;
        // Height changes evenly with the angle (a helix) or not at all.
        double acc = 0;
        for (var k = i + 1; k <= j; k++)
        {
            double px = pts[(k - 1) * 3], py = pts[(k - 1) * 3 + 1], qx = pts[k * 3], qy = pts[k * 3 + 1];
            var da = Math.Atan2(qy - oy, qx - ox) - Math.Atan2(py - oy, px - ox);
            while (da > Math.PI) da -= 2 * Math.PI;
            while (da < -Math.PI) da += 2 * Math.PI;
            acc += da;
            var zk = z0 + ((z1 - z0) * acc) / sweep;
            if (Math.Abs(zk - pts[k * 3 + 2]) > tol) return null;
        }
        return (ox, oy, dir < 0);
    }
}
