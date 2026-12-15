// Ported from reference/everything/src/parametric/src/cam/frame.ts (AGPL-3.0-only).
// The machine frame of a setup: the part as it sits on the machine, with Z
// toward the spindle, and the work origin on the stock. The CAM engine works
// in work coordinates (millimetres from the work origin); toolpaths are drawn
// in the model by mapping them back.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Cam;

public sealed class Box3
{
    public Vec3 Min { get; set; }
    public Vec3 Max { get; set; }
}

public sealed class MachineFrame
{
    /// <summary>Model directions of the machine's X, Y and Z axes.</summary>
    public Vec3 X { get; set; }
    public Vec3 Y { get; set; }
    public Vec3 Z { get; set; }
    /// <summary>Work origin in model coordinates.</summary>
    public Vec3 Origin { get; set; }
    /// <summary>The stock in work coordinates.</summary>
    public Box3 Stock { get; set; } = new();
    /// <summary>The part's bounding box in work coordinates.</summary>
    public Box3 Part { get; set; } = new();
}

public sealed class SetupAxes
{
    public Vec3 X { get; set; }
    public Vec3 Y { get; set; }
    public Vec3 Z { get; set; }
}

public static class MachineFrames
{
    private static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    private static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static (Vec3 Z, Vec3 X) Axis(CamAxis axis) => axis switch
    {
        CamAxis.PY => (new Vec3(0, 1, 0), new Vec3(1, 0, 0)),
        CamAxis.NY => (new Vec3(0, -1, 0), new Vec3(1, 0, 0)),
        CamAxis.PZ => (new Vec3(0, 0, 1), new Vec3(1, 0, 0)),
        CamAxis.NZ => (new Vec3(0, 0, -1), new Vec3(-1, 0, 0)),
        CamAxis.PX => (new Vec3(1, 0, 0), new Vec3(0, 0, -1)),
        CamAxis.NX => (new Vec3(-1, 0, 0), new Vec3(0, 0, 1)),
        _ => (new Vec3(0, 1, 0), new Vec3(1, 0, 0)),
    };

    /// <summary>Machine axes of a setup (before the work origin is placed).</summary>
    public static SetupAxes SetupAxes(CamAxis axis, double rotation)
    {
        var (z, x0) = Axis(axis);
        var y0 = Cross(z, x0);
        var t = (rotation * Math.PI) / 180;
        var c = Math.Round(Math.Cos(t) * 1e12) / 1e12;
        var s = Math.Round(Math.Sin(t) * 1e12) / 1e12;
        var x = new Vec3(c * x0.X + s * y0.X, c * x0.Y + s * y0.Y, c * x0.Z + s * y0.Z);
        return new SetupAxes { X = x, Y = Cross(z, x), Z = z };
    }

    /// <summary>Bounding box of triangles (9 numbers each) seen along the given axes.</summary>
    public static Box3? BoxAlong(ReadOnlySpan<double> tris, SetupAxes axes)
    {
        var min = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
        var max = new[] { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
        for (var i = 0; i + 2 < tris.Length; i += 3)
        {
            var p = new Vec3(tris[i], tris[i + 1], tris[i + 2]);
            var q = new[] { Dot(p, axes.X), Dot(p, axes.Y), Dot(p, axes.Z) };
            for (var k = 0; k < 3; k++)
            {
                if (q[k] < min[k]) min[k] = q[k];
                if (q[k] > max[k]) max[k] = q[k];
            }
        }
        if (!double.IsFinite(min[0])) return null;
        return new Box3 { Min = new Vec3(min[0], min[1], min[2]), Max = new Vec3(max[0], max[1], max[2]) };
    }

    /// <summary>The machine frame of a setup for a part with these triangles (model coordinates).</summary>
    public static MachineFrame? MachineFrame(CamSetup setup, ReadOnlySpan<double> tris)
    {
        var axes = SetupAxes(setup.Axis, setup.Rotation);
        var b = BoxAlong(tris, axes);
        if (b == null) return null;
        var st = setup.Stock;
        double sminX, sminY, sminZ, smaxX, smaxY, smaxZ;
        if (st.Mode == CamStockMode.@fixed)
        {
            var cx = (b.Min.X + b.Max.X) / 2;
            var cy = (b.Min.Y + b.Max.Y) / 2;
            var size = st.Size ?? Array.Empty<double>();
            var w = Math.Max(size.Length > 0 ? size[0] : 0, b.Max.X - b.Min.X);
            var d = Math.Max(size.Length > 1 ? size[1] : 0, b.Max.Y - b.Min.Y);
            var hgt = Math.Max(size.Length > 2 ? size[2] : 0, b.Max.Z - b.Min.Z);
            var top = b.Max.Z + st.Top;
            sminX = cx - w / 2;
            sminY = cy - d / 2;
            sminZ = Math.Min(top - hgt, b.Min.Z);
            smaxX = cx + w / 2;
            smaxY = cy + d / 2;
            smaxZ = top;
        }
        else
        {
            sminX = b.Min.X - st.Side;
            sminY = b.Min.Y - st.Side;
            sminZ = b.Min.Z - st.Bottom;
            smaxX = b.Max.X + st.Side;
            smaxY = b.Max.Y + st.Side;
            smaxZ = b.Max.Z + st.Top;
        }
        Vec3 o;
        switch (setup.Origin)
        {
            case CamOrigin.topCenter: o = new Vec3((sminX + smaxX) / 2, (sminY + smaxY) / 2, smaxZ); break;
            case CamOrigin.topFrontLeft: o = new Vec3(sminX, sminY, smaxZ); break;
            case CamOrigin.topBackLeft: o = new Vec3(sminX, smaxY, smaxZ); break;
            case CamOrigin.bottomFrontLeft: o = new Vec3(sminX, sminY, sminZ); break;
            default: o = new Vec3(0, 0, 0); break;
        }
        var origin = new Vec3(
            axes.X.X * o.X + axes.Y.X * o.Y + axes.Z.X * o.Z,
            axes.X.Y * o.X + axes.Y.Y * o.Y + axes.Z.Y * o.Z,
            axes.X.Z * o.X + axes.Y.Z * o.Y + axes.Z.Z * o.Z);
        Vec3 Sub(Vec3 p) => new(p.X - o.X, p.Y - o.Y, p.Z - o.Z);
        return new MachineFrame
        {
            X = axes.X,
            Y = axes.Y,
            Z = axes.Z,
            Origin = origin,
            Stock = new Box3 { Min = Sub(new Vec3(sminX, sminY, sminZ)), Max = Sub(new Vec3(smaxX, smaxY, smaxZ)) },
            Part = new Box3 { Min = Sub(b.Min), Max = Sub(b.Max) },
        };
    }

    /// <summary>Triangles in work coordinates (a new array).</summary>
    public static double[] ToWork(ReadOnlySpan<double> tris, MachineFrame f)
    {
        var output = new double[tris.Length];
        for (var i = 0; i + 2 < tris.Length; i += 3)
        {
            var px = tris[i] - f.Origin.X;
            var py = tris[i + 1] - f.Origin.Y;
            var pz = tris[i + 2] - f.Origin.Z;
            output[i] = px * f.X.X + py * f.X.Y + pz * f.X.Z;
            output[i + 1] = px * f.Y.X + py * f.Y.Y + pz * f.Y.Z;
            output[i + 2] = px * f.Z.X + py * f.Z.Y + pz * f.Z.Z;
        }
        return output;
    }

    /// <summary>A point in work coordinates to model coordinates.</summary>
    public static Vec3 ToModel(MachineFrame f, double x, double y, double z) => new(
        f.Origin.X + f.X.X * x + f.Y.X * y + f.Z.X * z,
        f.Origin.Y + f.X.Y * x + f.Y.Y * y + f.Z.Y * z,
        f.Origin.Z + f.X.Z * x + f.Y.Z * y + f.Z.Z * z);

    /// <summary>A model direction in work coordinates.</summary>
    public static Vec3 DirToWork(MachineFrame f, Vec3 d) => new(Dot(d, f.X), Dot(d, f.Y), Dot(d, f.Z));

    public static Vec3 PointToWork(MachineFrame f, Vec3 p)
    {
        var q = new Vec3(p.X - f.Origin.X, p.Y - f.Origin.Y, p.Z - f.Origin.Z);
        return new Vec3(Dot(q, f.X), Dot(q, f.Y), Dot(q, f.Z));
    }
}
