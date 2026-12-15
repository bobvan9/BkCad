// Ported from reference/everything/src/parametric/src/cam/simulate.ts (AGPL-3.0-only).
// Material removal simulation on a height map of the stock (a z-map): each
// move of each toolpath lowers the stock under the tool to the tool's
// surface. Records snapshots for playback, rapid moves that cut, material
// reaching above the flutes, and compares the result with the part (gouges
// and what is left to cut).

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Cam;

public sealed class SimStep
{
    public Toolpath Toolpath { get; set; } = new();
    public CamTool Tool { get; set; } = new();
    public double Feed { get; set; }
    public double Plunge { get; set; }
}

public sealed class SimInput
{
    public Box3 Stock { get; set; } = new();
    public TriIndex Part { get; set; } = new(Array.Empty<double>());
    public List<SimStep> Steps { get; set; } = new();
    public double RapidFeed { get; set; }
    /// <summary>Stock cell size (absent: chosen from the stock's size).</summary>
    public double? Cell { get; set; }
    /// <summary>Number of playback snapshots.</summary>
    public int? Snapshots { get; set; }
    /// <summary>Largest display grid side.</summary>
    public int? DisplaySide { get; set; }
    public Func<bool>? Cancelled { get; set; }
    public Action<double>? Progress { get; set; }
}

public sealed class SimSnapshot
{
    /// <summary>Seconds into the program.</summary>
    public double Time { get; set; }
    /// <summary>Stock heights on the display grid.</summary>
    public float[] Z { get; set; } = Array.Empty<float>();
}

public sealed class SimResult
{
    /// <summary>Display grid (stock heights of snapshots and the part's top use it).</summary>
    public GridSpec Grid { get; set; } = new();
    public double Bottom { get; set; }
    public double Top { get; set; }
    public List<SimSnapshot> Snapshots { get; set; } = new();
    /// <summary>Height of the part's top surface on the display grid (NO_CONTACT where there is none).</summary>
    public float[] PartTop { get; set; } = Array.Empty<float>();
    /// <summary>Tool positions for playback: x, y, z, seconds, step index, move kind per point (6 numbers each).</summary>
    public float[] Timeline { get; set; } = Array.Empty<float>();
    /// <summary>Total program time (seconds).</summary>
    public double Time { get; set; }
    /// <summary>Cells cut deeper than the part, and the deepest gouge.</summary>
    public int Gouges { get; set; }
    public double MaxGouge { get; set; }
    /// <summary>Rapid moves that cut stock, per step.</summary>
    public int[] RapidCuts { get; set; } = Array.Empty<int>();
    /// <summary>Feed moves where the stock reached above the flutes, per step.</summary>
    public int[] ShankHits { get; set; } = Array.Empty<int>();
    /// <summary>Thickest material left over the part, and the area left thicker than 0.1 mm (mm^2).</summary>
    public double MaxRemaining { get; set; }
    public double RemainingArea { get; set; }
    /// <summary>Removed volume (mm^3).</summary>
    public double Removed { get; set; }
}

public static class Simulator
{
    /// <summary>Simulates the steps in order on fresh stock.</summary>
    public static SimResult Simulate(SimInput input)
    {
        var st = input.Stock;
        var w = st.Max.X - st.Min.X;
        var d = st.Max.Y - st.Min.Y;
        var cell = input.Cell ?? Math.Max(0.05, Math.Sqrt((w * d) / 250_000));
        // Nodes at cell centres.
        var g = Grid.GridOver(st.Min.X + cell / 2, st.Min.Y + cell / 2, st.Max.X - cell / 2, st.Max.Y - cell / 2, cell, 600_000);
        var top = st.Max.Z;
        var bottom = st.Min.Z;
        var z = new float[g.Nx * g.Ny];
        Array.Fill(z, (float)top);
        var startVolume = z.Length * g.C * g.C * (top - bottom);

        // Display grid.
        var side = input.DisplaySide ?? 220;
        var fx = Math.Max(1, (int)Math.Ceiling((double)g.Nx / side));
        var fy = Math.Max(1, (int)Math.Ceiling((double)g.Ny / side));
        var dg = new GridSpec
        {
            X0 = g.X0 + ((fx - 1) * g.C) / 2,
            Y0 = g.Y0 + ((fy - 1) * g.C) / 2,
            C = g.C * fx,
            Nx = (int)Math.Ceiling((double)g.Nx / fx),
            Ny = (int)Math.Ceiling((double)g.Ny / fy),
        };
        // A display cell shows the lowest stock under it (cuts stay visible).
        float[] Down(float[] src)
        {
            var output = new float[dg.Nx * dg.Ny];
            Array.Fill(output, float.PositiveInfinity);
            for (var j = 0; j < g.Ny; j++)
            {
                var dj = Math.Min(dg.Ny - 1, j / fy);
                for (var i = 0; i < g.Nx; i++)
                {
                    var k = dj * dg.Nx + Math.Min(dg.Nx - 1, i / fx);
                    var v = src[j * g.Nx + i];
                    if (v < output[k]) output[k] = v;
                }
            }
            return output;
        }

        // Total time, for evenly spaced snapshots.
        double total = 0;
        foreach (var s in input.Steps)
        {
            double t = 0, px = double.NaN, py = double.NaN, pz = double.NaN;
            Toolpaths.ExpandMoves(s.Toolpath, (k, x, y, zz, dwell) =>
            {
                if (!double.IsNaN(px))
                {
                    var l = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py) + (zz - pz) * (zz - pz));
                    t += (l / Math.Max(1e-6, k == MoveKind.RAPID ? input.RapidFeed : k == MoveKind.PLUNGE ? s.Plunge : s.Feed)) * 60;
                }
                t += dwell;
                px = x;
                py = y;
                pz = zz;
            });
            total += t;
        }
        var nSnap = Math.Max(2, input.Snapshots ?? 90);
        var snapshots = new List<SimSnapshot> { new() { Time = 0, Z = Down(z) } };
        var nextSnap = total / nSnap;
        var timeline = new List<double>();
        var rapidCuts = new List<int>();
        var shankHits = new List<int>();
        double now = 0;

        for (var si = 0; si < input.Steps.Count; si++)
        {
            var s = input.Steps[si];
            var cutter = Cutters.CutterOf(s.Tool);
            var R = cutter.R;
            var flute = Math.Max(s.Tool.FluteLength, 0.1);
            var rapid = 0;
            var shank = 0;
            double px = double.NaN, py = double.NaN, pz = double.NaN;
            // Whether the move being stamped cut stock, and met stock above the flutes.
            var cut = false;
            var hit = false;
            var index = si;
            void StampAt(double x, double y, double tz)
            {
                var i0 = (int)Math.Max(0, Math.Ceiling((x - R - g.X0) / g.C));
                var i1 = (int)Math.Min(g.Nx - 1, Math.Floor((x + R - g.X0) / g.C));
                var j0 = (int)Math.Max(0, Math.Ceiling((y - R - g.Y0) / g.C));
                var j1 = (int)Math.Min(g.Ny - 1, Math.Floor((y + R - g.Y0) / g.C));
                var c = false;
                var over = false;
                for (var j = j0; j <= j1; j++)
                {
                    var cy = g.Y0 + j * g.C - y;
                    for (var i = i0; i <= i1; i++)
                    {
                        var cx = g.X0 + i * g.C - x;
                        var dd = cx * cx + cy * cy;
                        if (dd > R * R) continue;
                        var k = j * g.Nx + i;
                        // Nothing is left below the bottom of the stock (cuts through it stop there).
                        var zc = Math.Max(bottom, tz + cutter.H(Math.Sqrt(dd)));
                        if (zc < z[k] - 1e-4)
                        {
                            if (z[k] > tz + flute + 0.01) over = true;
                            z[k] = (float)zc;
                            c = true;
                        }
                    }
                }
                if (c) cut = true;
                if (over) hit = true;
            }
            // Problems are counted per move, however many samples of it cut.
            void Count(int kind)
            {
                if (cut && kind == MoveKind.RAPID) rapid++;
                if (hit && kind != MoveKind.RAPID) shank++;
            }
            void Move(int kind, double x, double y, double zz, double dwell)
            {
                cut = hit = false;
                if (double.IsNaN(px))
                {
                    // Where the step's tool starts (playback moves it from there, not from the last tool's end).
                    px = x;
                    py = y;
                    pz = zz;
                    StampAt(x, y, zz);
                    Count(kind);
                    timeline.Add(x);
                    timeline.Add(y);
                    timeline.Add(zz);
                    timeline.Add(now);
                    timeline.Add(index);
                    timeline.Add(kind);
                    return;
                }
                var lxy = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                var l = Math.Sqrt(lxy * lxy + (zz - pz) * (zz - pz));
                var dt = (l / Math.Max(1e-6, kind == MoveKind.RAPID ? input.RapidFeed : kind == MoveKind.PLUNGE ? s.Plunge : s.Feed)) * 60 + dwell;
                // Only moves that may reach the stock need stamping.
                if (Math.Min(pz, zz) < top + 1e-6)
                {
                    var n = Math.Max(1, (int)Math.Ceiling(lxy / (g.C * 0.5)));
                    for (var k = 1; k <= n; k++)
                    {
                        var t = (double)k / n;
                        StampAt(px + (x - px) * t, py + (y - py) * t, pz + (zz - pz) * t);
                    }
                    Count(kind);
                }
                now += dt;
                timeline.Add(x);
                timeline.Add(y);
                timeline.Add(zz);
                timeline.Add(now);
                timeline.Add(index);
                timeline.Add(kind);
                while (now >= nextSnap && snapshots.Count < nSnap)
                {
                    snapshots.Add(new SimSnapshot { Time = now, Z = Down(z) });
                    nextSnap += total / nSnap;
                }
                px = x;
                py = y;
                pz = zz;
                if ((timeline.Count / 6) % 2048 == 0)
                {
                    if (input.Cancelled?.Invoke() == true) throw new Exception("cancelled");
                    input.Progress?.Invoke(total != 0 ? now / total : 0);
                }
            }
            Toolpaths.ExpandMoves(s.Toolpath, Move);
            rapidCuts.Add(rapid);
            shankHits.Add(shank);
        }
        snapshots.Add(new SimSnapshot { Time = total, Z = Down(z) });

        // Compare with the part: its top surface under each display cell, and on the stock grid
        // (eroded by a cell so cells on a wall's edge do not read as gouges).
        var pin = new DropCutter(input.Part, Cutters.MakeCutter("flat", 1e-4, 0, 0));
        var fine = new float[g.Nx * g.Ny];
        for (var j = 0; j < g.Ny; j++) for (var i = 0; i < g.Nx; i++) fine[j * g.Nx + i] = (float)pin.Drop(g.X0 + i * g.C, g.Y0 + j * g.C);
        var eroded = new float[fine.Length];
        for (var j = 0; j < g.Ny; j++)
        {
            for (var i = 0; i < g.Nx; i++)
            {
                var m = float.PositiveInfinity;
                for (var dj = -1; dj <= 1; dj++)
                    for (var di = -1; di <= 1; di++)
                    {
                        var ii = Math.Min(g.Nx - 1, Math.Max(0, i + di));
                        var jj = Math.Min(g.Ny - 1, Math.Max(0, j + dj));
                        m = Math.Min(m, fine[jj * g.Nx + ii]);
                    }
                eroded[j * g.Nx + i] = m;
            }
        }
        int gouges = 0, remainingCells = 0;
        double maxGouge = 0, maxRemaining = 0, volume = 0;
        for (var k = 0; k < z.Length; k++)
        {
            volume += (z[k] - bottom) * g.C * g.C;
            var p = eroded[k];
            if (p <= DropCutter.NO_CONTACT / 2) continue;
            var diff = z[k] - p;
            if (diff < -0.02) { gouges++; maxGouge = Math.Max(maxGouge, -diff); }
            if (fine[k] > DropCutter.NO_CONTACT / 2 && z[k] - fine[k] > 0.1) { remainingCells++; maxRemaining = Math.Max(maxRemaining, z[k] - fine[k]); }
        }
        // The part under a display cell, the lowest of its cells as its stock is (a cell on a wall's
        // edge then reads as finished, not as cut into the wall).
        var partTop = Down(fine);
        return new SimResult
        {
            Grid = dg,
            Bottom = bottom,
            Top = top,
            Snapshots = snapshots,
            PartTop = partTop,
            Timeline = timeline.Select(v => (float)v).ToArray(),
            Time = total,
            Gouges = gouges,
            MaxGouge = maxGouge,
            RapidCuts = rapidCuts.ToArray(),
            ShankHits = shankHits.ToArray(),
            MaxRemaining = maxRemaining,
            RemainingArea = remainingCells * g.C * g.C,
            Removed = Math.Max(0, startVolume - volume),
        };
    }
}
