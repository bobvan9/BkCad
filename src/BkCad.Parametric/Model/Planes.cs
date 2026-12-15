// Ported from reference/everything/src/parametric/src/model/planes.ts (AGPL-3.0-only).

namespace BkCad.Parametric.Model;

public static class Planes
{
    /// <summary>
    /// Default planes. Y is up: Front is the XY plane (normal +Z), Top is XZ
    /// (normal +Y, sketch Y pointing to -Z) and Right is YZ (normal +X).
    /// </summary>
    public static readonly IReadOnlyDictionary<BasePlane, Frame> BASE_FRAMES = new Dictionary<BasePlane, Frame>
    {
        [BasePlane.front] = Vec.FrameFrom(new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 0, 1)),
        [BasePlane.top] = Vec.FrameFrom(new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 1, 0)),
        [BasePlane.right] = Vec.FrameFrom(new Vec3(0, 0, 0), new Vec3(0, 0, -1), new Vec3(1, 0, 0)),
    };

    public static readonly IReadOnlyDictionary<BasePlane, string> BASE_PLANE_NAMES = new Dictionary<BasePlane, string>
    {
        [BasePlane.front] = "Front Plane",
        [BasePlane.top] = "Top Plane",
        [BasePlane.right] = "Right Plane",
    };

    /// <summary>The world direction a planar face's frame takes its x axis from: world X, or Z for a face facing along X.</summary>
    public static Vec3 FaceFrameAxis(Vec3 n)
    {
        return Math.Abs(n.X) < 0.99 ? new Vec3(1, 0, 0) : new Vec3(0, 0, -Math.Sign(n.X));
    }

    /// <summary>
    /// Frame of the plane through p with unit normal n: its origin is the world
    /// origin projected on it, its x axis the projection of x (the direction kept
    /// from when the face was picked) or, without one or when the plane has turned
    /// to face along it, of faceFrameAxis.
    /// </summary>
    public static Frame PlaneFrame(Vec3 p, Vec3 n, Vec3? x = null)
    {
        var o = Vec.Sub(Vec3.Zero, Vec.Scale(n, Vec.Dot(Vec.Sub(Vec3.Zero, p), n)));
        var kept = x is { } xv && Vec.Len(Vec.Sub(xv, Vec.Scale(n, Vec.Dot(xv, n)))) > 0.05 ? xv : (Vec3?)null;
        return Vec.FrameFrom(o, kept ?? FaceFrameAxis(n), n);
    }

    /// <summary>What else names a base plane (the assistant's plane arguments): no feature may be named so.</summary>
    public static readonly IReadOnlyDictionary<string, BasePlane> BASE_PLANE_ALIASES = new Dictionary<string, BasePlane>
    {
        ["front"] = BasePlane.front, ["front plane"] = BasePlane.front, ["xy"] = BasePlane.front,
        ["top"] = BasePlane.top, ["top plane"] = BasePlane.top, ["xz"] = BasePlane.top, ["zx"] = BasePlane.top,
        ["right"] = BasePlane.right, ["right plane"] = BasePlane.right, ["yz"] = BasePlane.right, ["zy"] = BasePlane.right,
    };
}
