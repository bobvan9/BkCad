// Ported from reference/everything/src/parametric/src/cam/toolpath.ts (AGPL-3.0-only).
// Toolpaths: the moves of an operation in work coordinates, packed in a
// typed array (kind, x, y, z per move) so large finishing paths stay cheap to
// keep, transfer from the worker and draw. Drilling cycles are kept as cycles
// so the post processor can write them as canned cycles.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Cam;

public static class MoveKind
{
    public const int RAPID = 0;
    public const int FEED = 1;
    /// <summary>Plunges, ramps and helical entries (at the plunge feed).</summary>
    public const int PLUNGE = 2;
    /// <summary>A drilling cycle at (x, y) down to z; its details are in `cycles`.</summary>
    public const int CYCLE = 3;
}

public sealed class CycleInfo
{
    public DrillCycle Cycle { get; set; }
    /// <summary>Height the cycle starts and retracts to (R plane).</summary>
    public double R { get; set; }
    /// <summary>Bottom of the hole.</summary>
    public double Z { get; set; }
    public double Peck { get; set; }
    public double Dwell { get; set; }

    public CycleInfo Clone() => new() { Cycle = Cycle, R = R, Z = Z, Peck = Peck, Dwell = Dwell };
}

public sealed class Toolpath
{
    /// <summary>kind, x, y, z per move.</summary>
    public double[] Moves { get; set; } = Array.Empty<double>();
    public List<CycleInfo> Cycles { get; set; } = new();
    /// <summary>Height rapids between features use (work coordinates).</summary>
    public double Clearance { get; set; }
    /// <summary>Notes about the operation (what was left uncut...).</summary>
    public List<string> Warnings { get; set; } = new();
}

public sealed class PathBuilder
{
    private readonly List<double> data = new();
    public List<CycleInfo> Cycles { get; } = new();
    public List<string> Warnings { get; set; } = new();
    public double X = double.NaN;
    public double Y = double.NaN;
    public double Z = double.NaN;
    public double Clearance { get; }
    public double Retract { get; }

    public PathBuilder(double clearance, double retract)
    {
        Clearance = clearance;
        Retract = retract;
    }

    public int Length => data.Count / 4;

    private void Push(int kind, double x, double y, double z)
    {
        // Repeats add nothing.
        if (x == X && y == Y && z == Z && kind != MoveKind.CYCLE) return;
        data.Add(kind);
        data.Add(x);
        data.Add(y);
        data.Add(z);
        X = x;
        Y = y;
        Z = z;
    }

    public void Rapid(double x, double y, double z) => Push(MoveKind.RAPID, x, y, z);
    public void Feed(double x, double y, double z) => Push(MoveKind.FEED, x, y, z);
    public void Plunge(double x, double y, double z) => Push(MoveKind.PLUNGE, x, y, z);

    /// <summary>Up to the clearance height (if not there), across, and down to `z` at rapid.</summary>
    public void RapidTo(double x, double y, double z)
    {
        if (double.IsNaN(Z))
        {
            Push(MoveKind.RAPID, x, y, Clearance);
        }
        else
        {
            if (Z < Clearance) Push(MoveKind.RAPID, X, Y, Clearance);
            Push(MoveKind.RAPID, x, y, Clearance);
        }
        if (z < Clearance) Push(MoveKind.RAPID, x, y, z);
    }

    /// <summary>Lifts to `z` at rapid, moves across and goes down to `down` at rapid (within the operation).</summary>
    public void Hop(double z, double x, double y, double down)
    {
        if (Z < z) Push(MoveKind.RAPID, X, Y, z);
        Push(MoveKind.RAPID, x, y, Math.Max(z, Z));
        if (down < Z) Push(MoveKind.RAPID, x, y, down);
    }

    public void Cycle(double x, double y, CycleInfo info)
    {
        RapidTo(x, y, info.R);
        data.Add(MoveKind.CYCLE);
        data.Add(x);
        data.Add(y);
        data.Add(Cycles.Count);
        Cycles.Add(info);
        X = x;
        Y = y;
        Z = info.R;
    }

    /// <summary>Back up to the clearance height.</summary>
    public void Finish()
    {
        if (!double.IsNaN(Z) && Z < Clearance) Push(MoveKind.RAPID, X, Y, Clearance);
    }

    public Toolpath Build()
    {
        Finish();
        return new Toolpath { Moves = data.ToArray(), Cycles = Cycles, Clearance = Clearance, Warnings = Warnings };
    }
}

public static class Toolpaths
{
    /// <summary>
    /// The moves of a toolpath with drilling cycles written out as the moves the
    /// machine makes (for drawing, simulating and machines without canned cycles).
    /// </summary>
    public static void ExpandMoves(Toolpath tp, Action<int, double, double, double, double> visit)
    {
        var m = tp.Moves;
        double cx = double.NaN, cy = double.NaN;
        for (var i = 0; i < m.Length; i += 4)
        {
            var k = (int)m[i];
            if (k != MoveKind.CYCLE) { visit(k, m[i + 1], m[i + 2], m[i + 3], 0); cx = m[i + 1]; cy = m[i + 2]; continue; }
            var c = tp.Cycles[(int)m[i + 3]];
            var x = m[i + 1];
            var y = m[i + 2];
            if (x != cx || y != cy) visit(MoveKind.RAPID, x, y, c.R, 0);
            cx = x;
            cy = y;
            if (c.Cycle == DrillCycle.drill || c.Peck <= 0)
            {
                visit(MoveKind.PLUNGE, x, y, c.Z, c.Dwell);
            }
            else
            {
                // Pecks: down a peck at a time; a full retract (peck) or a short one (chip break) between.
                var depth = c.R;
                var clear = Math.Min(0.5, c.Peck / 4);
                while (depth > c.Z + 1e-9)
                {
                    var next = Math.Max(c.Z, depth - c.Peck);
                    visit(MoveKind.PLUNGE, x, y, next, next <= c.Z + 1e-9 ? c.Dwell : 0);
                    depth = next;
                    if (depth > c.Z + 1e-9)
                    {
                        if (c.Cycle == DrillCycle.peck) { visit(MoveKind.RAPID, x, y, c.R, 0); visit(MoveKind.RAPID, x, y, depth + clear, 0); }
                        else visit(MoveKind.RAPID, x, y, depth + clear, 0);
                    }
                }
            }
            visit(MoveKind.RAPID, x, y, c.R, 0);
        }
    }

    public static PathStats PathStats(Toolpath tp, double feed, double plunge, double rapidFeed)
    {
        double cut = 0, rapid = 0, time = 0, zMin = double.PositiveInfinity, zMax = double.NegativeInfinity;
        var n = 0;
        double px = double.NaN, py = double.NaN, pz = double.NaN;
        ExpandMoves(tp, (k, x, y, z, dwell) =>
        {
            n++;
            if (!double.IsNaN(px))
            {
                var l = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py) + (z - pz) * (z - pz));
                if (k == MoveKind.RAPID) { rapid += l; time += (l / rapidFeed) * 60; }
                else { cut += l; time += (l / Math.Max(1e-6, k == MoveKind.PLUNGE ? plunge : feed)) * 60; }
            }
            time += dwell;
            if (k != MoveKind.RAPID) { zMin = Math.Min(zMin, z); zMax = Math.Max(zMax, z); }
            px = x;
            py = y;
            pz = z;
        });
        return new PathStats { CutLength = cut, RapidLength = rapid, Time = time, ZMin = zMin, ZMax = zMax, Moves = n };
    }
}

public sealed class PathStats
{
    public double CutLength { get; set; }
    public double RapidLength { get; set; }
    /// <summary>Seconds.</summary>
    public double Time { get; set; }
    public double ZMin { get; set; }
    public double ZMax { get; set; }
    public int Moves { get; set; }
}
