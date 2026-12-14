// Ported from reference/everything/src/cad/src/core/geom/bulge.js (AGPL-3.0-only).
//
// Polyline bulge math. A segment from p1 to p2 with bulge b is a circular arc
// of sweep 4 * atan(b): positive = counter-clockwise, 0 = straight.

namespace BkCad.Geometry;

/// <summary>Arc of a bulged segment: A0 is the angle at p1, A1 at p2 (traversal order), Sweep signed.</summary>
public readonly record struct BulgeArc(double Cx, double Cy, double R, double A0, double A1, bool Ccw, double Sweep)
{
    public Pt Center => new(Cx, Cy);
}

public static class Bulge
{
    /// <summary>Bulges smaller than this are treated as straight segments.</summary>
    public const double BulgeEps = 1e-12;

    /// <summary>Arc of a bulged segment; null for straight or zero-length segments.</summary>
    public static BulgeArc? ArcFromBulge(double x1, double y1, double x2, double y2, double b)
    {
        if (!(Math.Abs(b) > BulgeEps)) return null;
        var dx = x2 - x1;
        var dy = y2 - y1;
        var c = Math.Sqrt(dx * dx + dy * dy);
        if (c == 0) return null;
        var k = (1 - b * b) / (4 * b);
        var cx = (x1 + x2) / 2 - dy * k;
        var cy = (y1 + y2) / 2 + dx * k;
        var r = c * (1 + b * b) / (4 * Math.Abs(b));
        return new BulgeArc(cx, cy, r,
            Math.Atan2(y1 - cy, x1 - cx),
            Math.Atan2(y2 - cy, x2 - cx),
            b > 0,
            4 * Math.Atan(b));
    }

    /// <summary>Bulge of an arc traversed from a0 to a1, CCW when ccw is true.</summary>
    public static double BulgeFromArc(double a0, double a1, bool ccw = true)
        => ccw ? Math.Tan(Vec.CcwSweep(a0, a1) / 4) : -Math.Tan(Vec.CcwSweep(a1, a0) / 4);

    /// <summary>Bulge for a signed sweep angle.</summary>
    public static double BulgeFromSweep(double sweep) => Math.Tan(sweep / 4);

    /// <summary>Midpoint of a bulged segment (on the arc).</summary>
    public static Pt BulgeMidpoint(double x1, double y1, double x2, double y2, double b)
    {
        var h = b / 2;
        return new Pt((x1 + x2) / 2 + (y2 - y1) * h, (y1 + y2) / 2 - (x2 - x1) * h);
    }

    /// <summary>Length of a bulged segment.</summary>
    public static double BulgeLength(double x1, double y1, double x2, double y2, double b)
    {
        var c = Math.Sqrt(Vec.Dist2(x1, y1, x2, y2));
        if (!(Math.Abs(b) > BulgeEps)) return c;
        var s = Math.Abs(4 * Math.Atan(b));
        return c * (1 + b * b) * s / (4 * Math.Abs(b));
    }

    /// <summary>Point at fraction f (0..1, by sweep for arcs) along a bulged segment.</summary>
    public static Pt BulgePoint(double x1, double y1, double x2, double y2, double b, double f, BulgeArc? arc = null)
    {
        var a = arc ?? ArcFromBulge(x1, y1, x2, y2, b);
        if (a is not { } ra) return new Pt(x1 + (x2 - x1) * f, y1 + (y2 - y1) * f);
        var ang = ra.A0 + ra.Sweep * f;
        return new Pt(ra.Cx + ra.R * Math.Cos(ang), ra.Cy + ra.R * Math.Sin(ang));
    }

    /// <summary>Unit tangent (direction of travel) at fraction f along a bulged segment.</summary>
    public static Pt BulgeTangent(double x1, double y1, double x2, double y2, double b, double f, BulgeArc? arc = null)
    {
        var a = arc ?? ArcFromBulge(x1, y1, x2, y2, b);
        if (a is not { } ra)
        {
            var l = Math.Sqrt(Vec.Dist2(x1, y1, x2, y2)) is var d && d > 0 ? d : 1;
            return new Pt((x2 - x1) / l, (y2 - y1) / l);
        }
        var ang = ra.A0 + ra.Sweep * f;
        var s = ra.Sweep > 0 ? 1 : -1;
        return new Pt(-Math.Sin(ang) * s, Math.Cos(ang) * s);
    }
}
