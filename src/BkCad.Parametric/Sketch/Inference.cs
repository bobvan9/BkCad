// Ported from reference/everything/src/parametric/src/app/sketch/inference.ts (AGPL-3.0-only).
// Sketch inference: snapping the cursor to existing points, midpoints,
// curves, the origin, horizontal/vertical directions and alignment with
// other points. The kind of snap decides which relation gets added when a
// point is committed.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Sketch;

public static class SnapKind
{
    public const string None = "none";
    public const string Point = "point";
    public const string Origin = "origin";
    public const string Mid = "mid";
    public const string On = "on";
    public const string H = "h";
    public const string V = "v";
    public const string AlignX = "alignX";
    public const string AlignY = "alignY";
    public const string Center = "center";
}

public sealed class Snap
{
    public Vec2 P { get; set; }
    public Vec2 Raw { get; set; }
    public string Kind { get; set; } = SnapKind.None;
    public string? PointId { get; set; }
    /// <summary>The curve the point lies on ('on' snaps, and direction snaps that end on one).</summary>
    public string? CurveId { get; set; }
    /// <summary>For alignment: the point aligned with (dotted guide).</summary>
    public Vec2? Guide { get; set; }
}

public sealed class SnapOptions
{
    public Vec2? From { get; set; }
    public HashSet<string>? Exclude { get; set; }
    public bool Disabled { get; set; }
    /// <summary>Tolerance in sketch units (pixel radius times pixel size).</summary>
    public double Tol { get; set; }
}

public static class Inference
{
    public static Snap SnapPoint(SketchFeature sk, Vec2 raw, SnapOptions o)
    {
        if (o.Disabled) return new Snap { P = raw, Raw = raw, Kind = SnapKind.None };
        var ix = new SketchIndex(sk.Entities);
        var tol = o.Tol;
        var ex = o.Exclude ?? new HashSet<string>();
        // 1. Existing points (end points, centres, sketch points) and the origin.
        Snap? best = null;
        var bestD = tol;
        if (!ex.Contains(SketchGeom.ORIGIN_ID))
        {
            var d = Vec.Dist2(raw, new Vec2(0, 0));
            if (d < bestD) { bestD = d; best = new Snap { P = new Vec2(0, 0), Raw = raw, Kind = SnapKind.Origin, PointId = SketchGeom.ORIGIN_ID }; }
        }
        var centerIds = new HashSet<string>();
        foreach (var e in sk.Entities)
        {
            if (e is SkCircle c) centerIds.Add(c.C);
            else if (e is SkArc a) centerIds.Add(a.C);
        }
        foreach (var e in sk.Entities)
        {
            if (e is not SkPoint ept || ex.Contains(e.Id)) continue;
            var d = Vec.Dist2(raw, new Vec2(ept.X, ept.Y));
            // A real point at the origin (a chain's first point) wins over the origin
            // itself, so drawing back to it closes the chain instead of adding a
            // second point there.
            var atOrigin = best?.Kind == SnapKind.Origin && Math.Sqrt(ept.X * ept.X + ept.Y * ept.Y) <= tol * 1e-6;
            if (d < bestD || atOrigin)
            {
                bestD = d;
                best = new Snap { P = new Vec2(ept.X, ept.Y), Raw = raw, Kind = centerIds.Contains(e.Id) ? SnapKind.Center : SnapKind.Point, PointId = e.Id };
            }
        }
        if (best != null) return best;
        // 2. Midpoints of lines.
        foreach (var e in sk.Entities)
        {
            if (e is not SkLine l || ex.Contains(e.Id) || ex.Contains(l.A) || ex.Contains(l.B)) continue;
            var a = ix.Pt(l.A);
            var b = ix.Pt(l.B);
            var m = new Vec2((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            var d = Vec.Dist2(raw, m);
            if (d < bestD * 0.9) { bestD = d; best = new Snap { P = m, Raw = raw, Kind = SnapKind.Mid, CurveId = e.Id }; }
        }
        if (best != null) return best;
        // 3. Horizontal / vertical from the previous point.
        var pt = raw;
        var kind = SnapKind.None;
        Vec2? guide = null;
        if (o.From is Vec2 from)
        {
            var dx = raw.X - from.X;
            var dy = raw.Y - from.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len > tol * 2)
            {
                var tan = Math.Tan((3 * Math.PI) / 180);
                if (Math.Abs(dy) < Math.Abs(dx) * tan) { pt = new Vec2(raw.X, from.Y); kind = SnapKind.H; }
                else if (Math.Abs(dx) < Math.Abs(dy) * tan) { pt = new Vec2(from.X, raw.Y); kind = SnapKind.V; }
            }
        }
        // 4. On a curve (only when not already snapped to a direction).
        if (kind == SnapKind.None)
        {
            var bd = tol * 0.8;
            Snap? on = null;
            foreach (var e in sk.Entities)
            {
                if (e is SkPoint || ex.Contains(e.Id) || SketchGeom.PointIdsOf(e).Any(id => ex.Contains(id))) continue;
                var r = SketchGeom.DistanceToCurve(ix, e, raw, bd);
                if (r.D < bd) { bd = r.D; on = new Snap { P = r.Q, Raw = raw, Kind = SnapKind.On, CurveId = e.Id }; }
            }
            if (on != null) return on;
        }
        else if (o.From is Vec2 from2)
        {
            // A direction snap near a curve lands where the guide crosses it, so the
            // point lies exactly on the curve (and is kept there): taken straight
            // from the cursor it stopped a little short of or past the curve, which
            // left a gap that kept the profile from closing.
            var bd = tol * 0.8;
            Snap? on = null;
            var guidePrim = new SketchGeom.Prim
            {
                Kind = "seg", A = from2,
                B = kind == SnapKind.H ? new Vec2(from2.X + 1, from2.Y) : new Vec2(from2.X, from2.Y + 1),
            };
            foreach (var e in sk.Entities)
            {
                if (e is SkPoint || ex.Contains(e.Id) || SketchGeom.PointIdsOf(e).Any(id => ex.Contains(id))) continue;
                if (!(SketchGeom.DistanceToCurve(ix, e, raw, bd).D < bd)) continue;
                foreach (var prim in SketchGeom.PrimsOf(ix, e))
                {
                    foreach (var q in SketchGeom.IntersectPrims(guidePrim, prim, true))
                    {
                        var d = Vec.Dist2(q, raw);
                        if (d < bd) { bd = d; on = new Snap { P = q, Raw = raw, Kind = kind, CurveId = e.Id }; }
                    }
                }
            }
            if (on != null) return on;
        }
        // 5. Alignment guides with existing points (no relation added).
        if (kind != SnapKind.H && kind != SnapKind.V)
        {
            Snap? ax = null;
            var ad = tol * 0.6;
            foreach (var e in sk.Entities)
            {
                if (e is not SkPoint ept || ex.Contains(e.Id)) continue;
                var dX = Math.Abs(raw.X - ept.X);
                var dY = Math.Abs(raw.Y - ept.Y);
                if (dX < ad) { ad = dX; ax = new Snap { P = new Vec2(ept.X, raw.Y), Raw = raw, Kind = SnapKind.AlignX, Guide = new Vec2(ept.X, ept.Y) }; }
                if (dY < ad) { ad = dY; ax = new Snap { P = new Vec2(raw.X, ept.Y), Raw = raw, Kind = SnapKind.AlignY, Guide = new Vec2(ept.X, ept.Y) }; }
            }
            if (ax != null) return ax;
        }
        return new Snap { P = pt, Raw = raw, Kind = kind, Guide = guide };
    }

    public static readonly Dictionary<string, string> SNAP_GLYPH = new()
    {
        [SnapKind.Point] = "coincident",
        [SnapKind.Origin] = "coincident",
        [SnapKind.Center] = "concentric",
        [SnapKind.Mid] = "midpoint",
        [SnapKind.On] = "coincident",
        [SnapKind.H] = "horizontal",
        [SnapKind.V] = "vertical",
    };
}
