// Ported from reference/everything/src/parametric/src/cam/engine.ts (AGPL-3.0-only).
// What the CAM worker (and the tests) run: the part placed in a setup's
// machine frame, an operation's toolpath, and the simulation of a setup.

using System.Buffers.Binary;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Cam;

/// <summary>A cylindrical face of the part in model coordinates (a hole candidate).</summary>
public sealed class ModelCylinder
{
    public string Name { get; set; } = "";
    public Vec3 P { get; set; }
    public Vec3 D { get; set; }
    public double Radius { get; set; }
    public float[] Tris { get; set; } = Array.Empty<float>();
}

public sealed class GenerateJob
{
    public CamSetup Setup { get; set; } = new();
    public CamOperation Op { get; set; } = null!;
    public CamTool Tool { get; set; } = null!;
    /// <summary>Pocket floors (model coordinates).</summary>
    public float[][]? Floors { get; set; }
    public List<ModelCylinder>? Cylinders { get; set; }
    /// <summary>Names of the cylinders picked in the operation.</summary>
    public List<string>? Picked { get; set; }
}

public sealed class SimulateJob
{
    public List<SimStep> Steps { get; set; } = new();
    public double RapidFeed { get; set; }
}

public static class Engine
{
    /// <summary>Binary STL to triangles (9 numbers each).</summary>
    public static float[] StlTriangles(byte[] data)
    {
        if (data.Length < 84) return Array.Empty<float>();
        var n = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(80));
        var count = (int)Math.Min(n, (uint)((data.Length - 84) / 50));
        var output = new float[count * 9];
        for (var t = 0; t < count; t++)
        {
            var o = 84 + t * 50 + 12;
            for (var k = 0; k < 9; k++) output[t * 9 + k] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(o + k * 4));
        }
        return output;
    }

    public static CamPart? PlacePart(CamSetup setup, float[] tris)
    {
        var t = new double[tris.Length];
        for (var i = 0; i < tris.Length; i++) t[i] = tris[i];
        var frame = MachineFrames.MachineFrame(setup, t);
        if (frame == null) return null;
        var work = MachineFrames.ToWork(t, frame);
        return new CamPart { Frame = frame, Tris = work, Index = new TriIndex(work) };
    }

    public static List<Cylinder> WorkCylinders(MachineFrame frame, List<ModelCylinder> cyl, HashSet<string> picked)
    {
        var list = new List<Cylinder>();
        foreach (var c in cyl)
        {
            var t = new double[c.Tris.Length];
            for (var i = 0; i < t.Length; i++) t[i] = c.Tris[i];
            list.Add(new Cylinder
            {
                Name = c.Name,
                P = MachineFrames.PointToWork(frame, c.P),
                D = MachineFrames.DirToWork(frame, c.D),
                Radius = c.Radius,
                Tris = MachineFrames.ToWork(t, frame),
                Picked = picked.Contains(c.Name),
            });
        }
        return list;
    }

    public static Toolpath GenerateFor(CamPart part, GenerateJob job, Action<double>? progress = null, Func<bool>? cancelled = null)
    {
        double[][]? floors = null;
        if (job.Floors != null)
        {
            floors = new double[job.Floors.Length][];
            for (var i = 0; i < job.Floors.Length; i++)
            {
                var f = job.Floors[i];
                var t = new double[f.Length];
                for (var k = 0; k < t.Length; k++) t[k] = f[k];
                floors[i] = MachineFrames.ToWork(t, part.Frame);
            }
        }
        return Ops.Generate(new OpInput
        {
            Part = part,
            Setup = job.Setup,
            Op = job.Op,
            Tool = job.Tool,
            Floors = floors,
            Cylinders = job.Cylinders != null ? WorkCylinders(part.Frame, job.Cylinders, new HashSet<string>(job.Picked ?? new List<string>())) : null,
            Progress = progress,
            Cancelled = cancelled,
        });
    }

    public static SimResult SimulateFor(CamPart part, SimulateJob job, Action<double>? progress = null, Func<bool>? cancelled = null) =>
        Simulator.Simulate(new SimInput
        {
            Stock = part.Frame.Stock,
            Part = part.Index,
            Steps = job.Steps,
            RapidFeed = job.RapidFeed,
            Progress = progress,
            Cancelled = cancelled,
        });
}
