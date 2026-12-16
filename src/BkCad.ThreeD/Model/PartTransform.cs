// Rigid alignment helpers for imported bodies.

namespace BkCad.ThreeD.Model;

/// <summary>Rigid motions applied to imported bodies about world-space pivots.</summary>
public static class PartTransform
{
    public static bool IsIdentity(Quat q)
    {
        var n = Vec.QNormalize(q);
        return Math.Abs(n.X) + Math.Abs(n.Y) + Math.Abs(n.Z) < 1e-9 && Math.Abs(Math.Abs(n.W) - 1) < 1e-9;
    }

    /// <summary>Smallest rotation that makes a plane with the given normal parallel to the XY plane.</summary>
    public static Quat AlignNormalToXy(Vec3 normal)
    {
        var n = Vec.Normalize(normal);
        if (Vec.Len(n) < 0.5) return Quat.Identity;
        var target = n.Z < 0 ? new Vec3(0, 0, -1) : new Vec3(0, 0, 1);
        var dot = Math.Clamp(Vec.Dot(n, target), -1, 1);
        if (dot > 1 - 1e-12) return Quat.Identity;
        var axis = Vec.Cross(n, target);
        if (Vec.Len(axis) < 1e-12) return Quat.Identity;
        return Vec.QNormalize(Vec.QAxisAngle(axis, Math.Acos(dot)));
    }

    /// <summary>Rotation by an angle in degrees about the world Z axis, counterclockwise seen from +Z.</summary>
    public static Quat RotationAboutZ(double degrees) =>
        Vec.QNormalize(Vec.QAxisAngle(new Vec3(0, 0, 1), degrees * Math.PI / 180));

    /// <summary>Adds a world-space rotation about pivot to an imported body's transform.</summary>
    public static void RotateAround(ImportFeature feature, Quat rotation, Vec3 pivot)
    {
        var r = Vec.QNormalize(rotation);
        var oldR = feature.Rotation is { } q ? Vec.QNormalize(q) : Quat.Identity;
        var nextR = Vec.QNormalize(Vec.QMul(r, oldR));
        if (IsIdentity(nextR)) feature.Rotation = null;
        else
        {
            if (nextR.W < 0) nextR = new Quat(-nextR.X, -nextR.Y, -nextR.Z, -nextR.W);
            feature.Rotation = nextR;
        }
        var oldT = feature.Offset ?? Vec3.Zero;
        var nextT = pivot + Vec.QRotate(r, oldT - pivot);
        feature.Offset = Vec.Len(nextT) < 1e-9 ? null : nextT;
    }

    /// <summary>Rotates the whole part rigidly about a world-space pivot.</summary>
    public static void RotatePart(PartDocument doc, Quat rotation, Vec3 pivot)
    {
        var r = Vec.QNormalize(rotation);
        if (IsIdentity(r)) return;
        foreach (var f in doc.Features.OfType<ImportFeature>()) RotateAround(f, r, pivot);
    }
}
