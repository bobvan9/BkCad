using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

/// <summary>Ported from reference/everything/src/parametric/tests/helpers.ts.</summary>
public static class H
{
    private static int n;
    public static string Uid(string p) => $"{p}{++n}";

    /// <summary>Same rule as vitest's toBeCloseTo: |expected - actual| &lt; 10^-digits / 2.</summary>
    public static void CloseTo(double expected, double actual, int digits = 2)
    {
        if (!(Math.Abs(expected - actual) < Math.Pow(10, -digits) / 2))
            throw new Xunit.Sdk.XunitException($"Expected {actual} to be close to {expected} (digits: {digits}, diff: {Math.Abs(expected - actual)})");
    }

    /// <summary>Closed polygon sketch entities from a list of points.</summary>
    public static List<SkEntity> Polygon((double X, double Y)[] pts, string? prefix = null)
    {
        prefix ??= Uid("poly");
        var ents = new List<SkEntity>();
        for (var i = 0; i < pts.Length; i++) ents.Add(new SkPoint { Id = $"{prefix}p{i}", X = pts[i].X, Y = pts[i].Y });
        for (var i = 0; i < pts.Length; i++) ents.Add(new SkLine { Id = $"{prefix}l{i}", A = $"{prefix}p{i}", B = $"{prefix}p{(i + 1) % pts.Length}" });
        return ents;
    }

    public static List<SkEntity> Rect(double x0, double y0, double x1, double y1, string? prefix = null)
        => Polygon(new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) }, prefix);

    public static List<SkEntity> Circle(double cx, double cy, double r, string? id = null)
    {
        id ??= Uid("c");
        return new List<SkEntity>
        {
            new SkPoint { Id = $"{id}c", X = cx, Y = cy },
            new SkCircle { Id = id, C = $"{id}c", R = r },
        };
    }

    public static SketchFeature Sketch(string id, List<SkEntity> entities, PlaneRef? plane = null, List<SkConstraint>? constraints = null)
        => new() { Id = id, Name = id, Plane = plane ?? PlaneRef.OfBase(BasePlane.front), Entities = entities, Constraints = constraints ?? new() };

    public static ExtrudeFeature Extrude(string id, string sketchId, double depth, Action<ExtrudeFeature>? extra = null)
    {
        var f = new ExtrudeFeature
        {
            Id = id, Name = id, Sketch = sketchId, Cut = false, End = "blind", Depth = depth, Flip = false,
            Dir2 = null, Draft = 0, DraftOutward = false, Thin = null,
        };
        extra?.Invoke(f);
        return f;
    }

    public static RevolveFeature Revolve(string id, string sketchId, double angle = 360, Action<RevolveFeature>? extra = null)
    {
        var f = new RevolveFeature { Id = id, Name = id, Sketch = sketchId, Cut = false, Axis = null, End = "blind", Angle = angle, Flip = false, Thin = null };
        extra?.Invoke(f);
        return f;
    }
}
