// Ported from reference/everything/src/parametric/src/math helpers (AGPL-3.0-only).
// JavaScript-compatible number text formatting and rounding used by the model.

using System.Globalization;

namespace BkCad.Parametric;

public static class Js
{
    /// <summary>String(number) as JavaScript writes it.</summary>
    public static string Num(double v)
    {
        if (double.IsNaN(v)) return "NaN";
        if (double.IsPositiveInfinity(v)) return "Infinity";
        if (double.IsNegativeInfinity(v)) return "-Infinity";
        if (v == 0) return "0";
        var abs = Math.Abs(v);
        if (abs >= 1e21 || abs < 1e-6)
        {
            var e = v.ToString("E", CultureInfo.InvariantCulture);
            var ei = e.IndexOf('E');
            var mant = e[..ei];
            if (mant.Contains('.')) mant = mant.TrimEnd('0').TrimEnd('.');
            var exp = int.Parse(e[(ei + 1)..], CultureInfo.InvariantCulture);
            return $"{mant}e{(exp >= 0 ? "+" : "-")}{Math.Abs(exp)}";
        }
        var s = v.ToString("R", CultureInfo.InvariantCulture);
        if (!s.Contains('E') && !s.Contains('e')) return s;
        try
        {
            var d = decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            return d.ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            return s;
        }
    }

    /// <summary>Math.round: nearest integer, ties toward +Infinity.</summary>
    public static double Round(double x)
    {
        if (double.IsNaN(x) || double.IsInfinity(x) || x == 0) return x;
        var f = Math.Floor(x);
        return x - f >= 0.5 ? f + 1 : f;
    }

    /// <summary>Math.trunc.</summary>
    public static double Trunc(double x) => Math.Truncate(x);

    /// <summary>Number(v.toPrecision(digits)): round to significant digits and parse back.</summary>
    public static double RoundSig(double v, int digits)
    {
        if (!double.IsFinite(v) || v == 0) return v;
        return double.Parse(v.ToString("G" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    public static bool IsInteger(double v) => double.IsFinite(v) && Math.Floor(v) == v;

    public const double MAX_SAFE_INTEGER = 9007199254740991;
    public static bool IsSafeInteger(double v) => IsInteger(v) && Math.Abs(v) <= MAX_SAFE_INTEGER;
}
