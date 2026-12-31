// The reference draws dash patterns through Canvas 2D's setLineDash, which
// repeats an odd list to make it even. Skia's SKPathEffect.CreateDash throws
// "The intervals must have an even number of entries" instead, and DXF
// linetypes happily define odd lists ("DASHED" style patterns, a single dash,
// a dash with no closing gap). Every Skia dash in this assembly goes through
// here so the screen and the printed sheet keep the reference's behaviour and
// cannot bring a frame down.

namespace BkCad.Rendering;

public static class Dashes
{
    /// <summary>
    /// Skia dash intervals for `pattern` (world units), or null when the
    /// pattern is not a usable dash: empty, non-finite, or all zeros. An odd
    /// list is repeated to an even one, as Canvas 2D does.
    /// </summary>
    public static float[]? Intervals(ReadOnlySpan<double> pattern)
    {
        if (pattern.Length == 0) return null;
        var values = new float[pattern.Length];
        var any = false;
        for (var i = 0; i < pattern.Length; i++)
        {
            var v = Math.Abs(pattern[i]);
            if (!double.IsFinite(v)) return null;
            values[i] = (float)v;
            if (values[i] > 0) any = true;
        }
        // An all-zero list would ask Skia for an infinitely dense dash, which
        // is a solid line in effect; draw it as one.
        if (!any) return null;
        if (values.Length % 2 == 1)
        {
            var even = new float[values.Length * 2];
            Array.Copy(values, 0, even, 0, values.Length);
            Array.Copy(values, 0, even, values.Length, values.Length);
            return even;
        }
        return values;
    }
}
