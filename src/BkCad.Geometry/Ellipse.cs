// Ported from reference/everything/src/cad/src/core/geom/ellipse.js (AGPL-3.0-only).
//
// Ellipse helpers. An ellipse entity is P(t) = C + M cos t + N sin t where
// M = (Mx, My) is the major semi-axis and N = ratio * (-My, Mx) the minor
// semi-axis. t is the parametric angle; arcs run CCW from start to end.

using BkCad.Core;

namespace BkCad.Geometry;

public readonly record struct EllipseAxes(double A, double B, double Ux, double Uy);

public static class Ellipse
{
    /// <summary>Semi-axes (Ux, Uy = unit major direction).</summary>
    public static EllipseAxes Axes(EllipseEntity e)
    {
        var a = Math.Sqrt(e.Mx * e.Mx + e.My * e.My);
        var ux = a > 0 ? e.Mx / a : 1;
        var uy = a > 0 ? e.My / a : 0;
        return new EllipseAxes(a, a * Math.Abs(e.Ratio), ux, uy);
    }

    /// <summary>True when the ellipse is closed (start and end describe a full turn).</summary>
    public static bool IsFull(EllipseEntity e)
    {
        var s = e.Start;
        var t = e.End;
        return Math.Abs(t - s) >= Vec.TwoPi - 1e-12 || Vec.NormAngle(t - s) == 0;
    }

    /// <summary>Parametric sweep of an ellipse in (0, 2PI].</summary>
    public static double Sweep(EllipseEntity e) =>
        IsFull(e) ? Vec.TwoPi : Vec.CcwSweep(e.Start, e.End);

    /// <summary>Point at parameter t.</summary>
    public static Pt Point(EllipseEntity e, double t)
    {
        var c = Math.Cos(t);
        var s = Math.Sin(t);
        var r = e.Ratio;
        return new Pt(e.Cx + e.Mx * c - r * e.My * s, e.Cy + e.My * c + r * e.Mx * s);
    }

    /// <summary>Derivative dP/dt at parameter t.</summary>
    public static Pt Deriv(EllipseEntity e, double t)
    {
        var c = Math.Cos(t);
        var s = Math.Sin(t);
        var r = e.Ratio;
        return new Pt(-e.Mx * s - r * e.My * c, -e.My * s + r * e.Mx * c);
    }

    /// <summary>Parametric angle of a point after mapping the ellipse to a unit circle.</summary>
    public static double ParamOf(EllipseEntity e, double x, double y)
    {
        var (a, b, ux, uy) = Axes(e);
        var dx = x - e.Cx;
        var dy = y - e.Cy;
        var u = (dx * ux + dy * uy) / (a != 0 ? a : 1);
        var v = (-dx * uy + dy * ux) / (b != 0 ? b : 1);
        return Vec.NormAngle(Math.Atan2(v, u));
    }

    /// <summary>
    /// Parameter of the closest point on the full ellipse to (x, y). Solves the
    /// normal-foot equation in the axis frame with a safeguarded Newton iteration.
    /// </summary>
    public static double ClosestParamFull(EllipseEntity e, double x, double y)
    {
        var (a, b, ux, uy) = Axes(e);
        var dx = x - e.Cx;
        var dy = y - e.Cy;
        double u = dx * ux + dy * uy;
        double v = -dx * uy + dy * ux;
        if (!(a > 0)) return 0;
        var su = u < 0 ? -1 : 1;
        var sv = v < 0 ? -1 : 1;
        u = Math.Abs(u);
        v = Math.Abs(v);
        double px, py;
        if (!(b > a * 1e-12))
        {
            // Degenerate (flat) ellipse: closest point on the major axis segment.
            var t = Math.Acos(Vec.Clamp(su * u / a, -1, 1));
            return Vec.NormAngle(sv < 0 ? -t : t);
        }
        if (v > 0)
        {
            if (u > 0)
            {
                // F(t) = (a u / (t + a^2))^2 + (b v / (t + b^2))^2 - 1, decreasing on t > -b^2.
                var a2 = a * a;
                var b2 = b * b;
                var au = a * u;
                var bv = b * v;
                var lo = -b2 + bv;
                var hi = -b2 + Math.Sqrt(au * au + bv * bv);
                var t = hi;
                for (var it = 0; it < 64; it++)
                {
                    var p = au / (t + a2);
                    var q = bv / (t + b2);
                    var f = p * p + q * q - 1;
                    if (f > 0) lo = t;
                    else hi = t;
                    var df = -2 * p * p / (t + a2) - 2 * q * q / (t + b2);
                    var tn = df < 0 ? t - f / df : (lo + hi) / 2;
                    if (!(tn > lo && tn < hi)) tn = (lo + hi) / 2;
                    if (Math.Abs(tn - t) <= 1e-15 * Math.Max(1, Math.Abs(t)) || hi - lo <= 1e-15 * Math.Max(1, Math.Abs(hi)))
                    {
                        t = tn;
                        break;
                    }
                    t = tn;
                }
                px = a2 * u / (t + a2);
                py = b2 * v / (t + b2);
                if (!(t + b2 > 1e-4 * b2))
                {
                    // A hair off the major axis the root sits on the pole at -b^2 and py
                    // is noise (or 0 / 0): take the point of the ellipse above px unless
                    // the computed one is closer.
                    var pc = Math.Min(1, px / a);
                    var qx = a * pc;
                    var qy = b * Math.Sqrt(1 - pc * pc);
                    var n = Math.Sqrt(px / a * (px / a) + py / b * (py / b));
                    var rx = px / n;
                    var ry = py / n;
                    if (!((rx - u) * (rx - u) + (ry - v) * (ry - v) <= (qx - u) * (qx - u) + (qy - v) * (qy - v)))
                    {
                        px = qx;
                        py = qy;
                    }
                }
            }
            else
            {
                px = 0;
                py = b;
            }
        }
        else
        {
            var d = a * a - b * b;
            if (a * u < d)
            {
                px = a * a * u / d;
                var r = px / a;
                py = b * Math.Sqrt(Math.Max(0, 1 - r * r));
            }
            else
            {
                px = a;
                py = 0;
            }
        }
        return Vec.NormAngle(Math.Atan2(sv * py / b, su * px / a));
    }

    /// <summary>
    /// Parameter of the closest point on an ellipse or elliptical arc to (x, y),
    /// as an absolute parametric angle inside [start, start + sweep].
    /// </summary>
    public static double ClosestParam(EllipseEntity e, double x, double y)
    {
        var t = ClosestParamFull(e, x, y);
        if (IsFull(e)) return t;
        var t0 = Vec.NormAngle(e.Start);
        var sw = Sweep(e);
        if (Vec.AngleInSweep(t, t0, sw, 1e-12)) return t;
        // The global foot is outside the arc: compare the end points and any
        // interior local minimum found by sampling and Newton refinement.
        var best = t0;
        var bestD = D2At(e, t0, x, y);
        var te = t0 + sw;
        var de = D2At(e, te, x, y);
        if (de < bestD) { best = te; bestD = de; }
        const int n = 32;
        var si = -1;
        var sd = double.PositiveInfinity;
        for (var i = 1; i < n; i++)
        {
            var d = D2At(e, t0 + sw * i / n, x, y);
            if (d < sd) { sd = d; si = i; }
        }
        if (si > 0 && sd < bestD)
        {
            var tr = RefineFoot(e, t0 + sw * si / n, t0 + sw * (si - 1) / n, t0 + sw * (si + 1) / n, x, y);
            var dr = D2At(e, tr, x, y);
            if (dr < bestD) best = tr;
        }
        return best;
    }

    private static double D2At(EllipseEntity e, double t, double x, double y)
    {
        var p = Point(e, t);
        var dx = p.X - x;
        var dy = p.Y - y;
        return dx * dx + dy * dy;
    }

    /// <summary>Newton iteration on (P(t) - Q) . P'(t) = 0 kept inside [lo, hi].</summary>
    private static double RefineFoot(EllipseEntity e, double t, double lo, double hi, double x, double y)
    {
        for (var it = 0; it < 30; it++)
        {
            var p = Point(e, t);
            var d = Deriv(e, t);
            // Second derivative is -(P - C).
            var ddx = -(p.X - e.Cx);
            var ddy = -(p.Y - e.Cy);
            var rx = p.X - x;
            var ry = p.Y - y;
            var g = rx * d.X + ry * d.Y;
            var dg = d.X * d.X + d.Y * d.Y + rx * ddx + ry * ddy;
            if (!(Math.Abs(dg) > 0)) break;
            var tn = t - g / dg;
            if (tn < lo) tn = lo;
            if (tn > hi) tn = hi;
            if (Math.Abs(tn - t) < 1e-15) { t = tn; break; }
            t = tn;
        }
        return t;
    }

    /// <summary>Offset of parameter t along the arc from start, near-start values negative.</summary>
    public static double ParamOffset(EllipseEntity e, double t) =>
        Vec.SweepOffset(t, Vec.NormAngle(e.Start), Sweep(e));

    /// <summary>Parametric angle values where x and y reach extremes (tx, ty).</summary>
    public static (double Tx, double Ty) ExtremeParams(EllipseEntity e)
    {
        var r = e.Ratio;
        // x(t) = cx + mx cos t - r my sin t ; y(t) = cy + my cos t + r mx sin t
        return (Math.Atan2(-r * e.My, e.Mx), Math.Atan2(r * e.Mx, e.My));
    }
}
