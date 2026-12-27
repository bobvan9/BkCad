// Alignment and scaling helpers for imported bodies.

namespace BkCad.ThreeD.Model;

/// <summary>Rigid motions and uniform scaling applied to imported bodies about world-space pivots.</summary>
public static class PartTransform
{
    public const double InchToMillimetre = 25.4;

    public static double ScaleOf(ImportFeature? feature) =>
        feature?.Scale is { } s && double.IsFinite(s) && s > 0 ? s : 1;

    public static bool IsUnitScale(double scale) => Math.Abs(scale - 1) < 1e-12;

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
        if (doc.MeasureAnnotations is { } annotations)
        {
            foreach (var a in annotations)
            {
                a.A = pivot + Vec.QRotate(r, a.A - pivot);
                a.B = pivot + Vec.QRotate(r, a.B - pivot);
            }
        }
    }

    public static void TranslatePart(PartDocument doc, Vec3 delta)
    {
        foreach (var f in doc.Features.OfType<ImportFeature>())
            f.Offset = (f.Offset ?? Vec3.Zero) + delta;
        if (doc.MeasureAnnotations is { } annotations)
        {
            foreach (var a in annotations)
            {
                a.A += delta;
                a.B += delta;
            }
        }
    }

    /// <summary>True when the whole part can be scaled by the positive, finite factor without overflowing.</summary>
    public static bool CanScale(PartDocument doc, double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0 || IsUnitScale(factor)) return false;
        var any = false;
        foreach (var f in doc.Features.OfType<ImportFeature>())
        {
            any = true;
            var next = ScaleOf(f) * factor;
            if (!double.IsFinite(next) || next <= 0) return false;
        }
        return any;
    }

    /// <summary>Scales an imported body and its offset uniformly about the world origin.</summary>
    public static void ScaleImport(ImportFeature feature, double factor)
    {
        var nextScale = ScaleOf(feature) * factor;
        feature.Scale = IsUnitScale(nextScale) ? null : nextScale;
        var nextT = (feature.Offset ?? Vec3.Zero) * factor;
        feature.Offset = Vec.Len(nextT) < 1e-9 ? null : nextT;
    }

    /// <summary>Scales the whole part uniformly about the world origin.</summary>
    public static bool ScalePart(PartDocument doc, double factor)
    {
        if (!CanScale(doc, factor)) return false;
        foreach (var f in doc.Features.OfType<ImportFeature>()) ScaleImport(f, factor);
        if (doc.MeasureAnnotations is { } annotations)
        {
            foreach (var a in annotations)
            {
                a.A *= factor;
                a.B *= factor;
                if (a.Kind != MeasureAnnotationKind.Angle) a.Value *= factor;
            }
        }
        return true;
    }
}
