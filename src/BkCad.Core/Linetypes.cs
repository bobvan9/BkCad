// Ported from reference/everything/src/cad/src/core/linetypes.js (AGPL-3.0-only).
//
// The standard linetype table lives in Tables.cs (Linetype.Standard). A
// pattern is a list of lengths in drawing units at a linetype scale of 1:
// positive = dash, negative = gap, 0 = dot. An empty pattern is continuous.

namespace BkCad.Core;

public static class Linetypes
{
    /// <summary>
    /// Split a polyline (flat [x, y, ...]) into dash pieces following `pattern`
    /// scaled by `scale`. Dots become zero-length pieces. Used by exporters; the
    /// GPU renderer evaluates patterns in its fragment shader instead.
    /// </summary>
    public static List<double[]> DashPolyline(double[] pts, IReadOnlyList<double> pattern, double scale, bool closed = false)
    {
        var n = pts.Length >> 1;
        if (pattern.Count == 0 || n < 2) return [pts[..]];
        var pat = pattern.Select(v => v * scale).ToArray();
        var total = Linetype.PatternLength(pat);
        if (total <= 0) return [pts[..]];
        var output = new List<double[]>();
        var idx = 0;
        var remain = Math.Abs(pat[0]);
        var on = pat[0] >= 0;
        List<double>? cur = on ? [pts[0], pts[1]] : null;
        if (on && pat[0] == 0)
        {
            output.Add([pts[0], pts[1], pts[0], pts[1]]);
            cur = null;
        }
        var segs = closed ? n : n - 1;
        for (var s = 0; s < segs; s++)
        {
            var x0 = pts[s * 2];
            var y0 = pts[s * 2 + 1];
            var e = (s + 1) % n;
            var x1 = pts[e * 2];
            var y1 = pts[e * 2 + 1];
            var len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
            if (len == 0) continue;
            var ux = (x1 - x0) / len;
            var uy = (y1 - y0) / len;
            while (len > 0)
            {
                var step = Math.Min(len, remain);
                var nx = x0 + ux * step;
                var ny = y0 + uy * step;
                if (on && cur != null) cur.AddRange([nx, ny]);
                x0 = nx;
                y0 = ny;
                len -= step;
                remain -= step;
                if (remain <= 1e-12)
                {
                    if (on && cur != null) output.Add([.. cur]);
                    cur = null;
                    idx = (idx + 1) % pat.Length;
                    on = pat[idx] >= 0;
                    remain = Math.Abs(pat[idx]);
                    if (on)
                    {
                        if (pat[idx] == 0)
                        {
                            output.Add([x0, y0, x0, y0]);
                            idx = (idx + 1) % pat.Length;
                            on = pat[idx] >= 0;
                            remain = Math.Abs(pat[idx]);
                            cur = on ? [x0, y0] : null;
                        }
                        else cur = [x0, y0];
                    }
                }
            }
        }
        if (cur != null && cur.Count >= 4) output.Add([.. cur]);
        return output;
    }
}
