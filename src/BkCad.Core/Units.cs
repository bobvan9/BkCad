// Ported from reference/everything/src/cad/src/core/units.js (AGPL-3.0-only).
//
// Formatting and parsing of lengths and angles following the drawing header
// (linearFormat, linearPrecision, angularFormat, angularPrecision, units).
//
// Architectural and engineering formats treat one drawing unit as one inch.
// For the fractional formats the precision p selects the smallest fraction
// 1 / 2^p (p = 0..8, so denominators 1, 2, 4, ... 256).

using System.Globalization;
using System.Text.RegularExpressions;

namespace BkCad.Core;

public static partial class Units
{
    private const double RadDeg = 180 / Math.PI;
    private const string Degree = "\u00B0";

    private static int ClampInt(double v, int lo, int hi, int dflt)
    {
        var n = Math.Floor(v + 0.5);
        return double.IsFinite(n) ? (int)Math.Min(hi, Math.Max(lo, n)) : dflt;
    }

    private static int ClampInt(int v, int lo, int hi) => Math.Min(hi, Math.Max(lo, v));

    private static string NonFinite(double value) =>
        double.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity";

    /// <summary>
    /// Fixed-point string with `precision` decimals. With trimZeros, trailing
    /// zeros (and a bare decimal point) are removed. Never returns '-0'.
    /// </summary>
    public static string FormatNumber(double value, int precision = 4, bool trimZeros = false)
    {
        if (!double.IsFinite(value)) return NonFinite(value);
        var s = value.ToString("F" + ClampInt(precision, 0, 12), CultureInfo.InvariantCulture);
        if (trimZeros && s.Contains('.')) s = TrailingZerosRe().Replace(s, "");
        if (NegativeZeroRe().IsMatch(s)) s = s[1..];
        return s;
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }

    /// <summary>'w n/d', 'n/d' or 'w' from a whole part and a reduced fraction.</summary>
    private static string FractionText(long whole, long num, long den)
    {
        if (num == 0) return whole.ToString(CultureInfo.InvariantCulture);
        var g = Gcd(num, den);
        var f = $"{num / g}/{den / g}";
        return whole != 0 ? $"{whole} {f}" : f;
    }

    /// <summary>
    /// Format a length. Formats: 'decimal' (12.5000), 'architectural' (3'-4 1/2"),
    /// 'engineering' (3'-4.50"), 'fractional' (4 1/2), 'scientific' (1.2500E+01).
    /// Feet are omitted below one foot in the architectural and engineering forms.
    /// </summary>
    public static string FormatLinear(double value, Header? header) =>
        FormatLinear(value, header?.LinearFormat ?? "decimal", header?.LinearPrecision ?? 4);

    public static string FormatLinear(double value, string format, int precision, bool trimZeros = false)
    {
        if (!double.IsFinite(value)) return NonFinite(value);
        var neg = value < 0;
        var v = Math.Abs(value);
        switch (format)
        {
            case "scientific":
            {
                var p = ClampInt(precision, 0, 12);
                var es = value.ToString("E" + p, CultureInfo.InvariantCulture);
                var ei = es.IndexOf('E');
                var mant = es[..ei];
                var ex = int.Parse(es[(ei + 1)..], CultureInfo.InvariantCulture);
                if (trimZeros && mant.Contains('.')) mant = TrailingZerosRe().Replace(mant, "");
                return $"{mant}E{(ex < 0 ? "-" : "+")}{Math.Abs(ex).ToString(CultureInfo.InvariantCulture).PadLeft(2, '0')}";
            }
            case "fractional":
            {
                var den = 1L << ClampInt(precision, 0, 8);
                var n = (long)Math.Floor(v * den + 0.5);
                var whole = n / den;
                var s = FractionText(whole, n - whole * den, den);
                return neg && n != 0 ? "-" + s : s;
            }
            case "architectural":
            {
                var den = 1L << ClampInt(precision, 0, 8);
                var n = (long)Math.Floor(v * den + 0.5);
                var feet = n / (12 * den);
                var rem = n - feet * 12 * den;
                var whole = rem / den;
                var frac = rem - whole * den;
                var inch = FractionText(whole, frac, den);
                // After feet a bare fraction keeps its zero inches: 1'-0 1/2", not 1'-1/2".
                var s = feet != 0 ? $"{feet}'-{(whole == 0 && frac != 0 ? "0 " : "")}{inch}\"" : $"{inch}\"";
                return neg && n != 0 ? "-" + s : s;
            }
            case "engineering":
            {
                var p = ClampInt(precision, 0, 8);
                var scale = Math.Pow(10, p);
                var n = Math.Floor(v * scale + 0.5);
                var feet = Math.Floor(n / (12 * scale));
                var inch = FormatNumber((n - feet * 12 * scale) / scale, p, trimZeros);
                var s = feet != 0 ? $"{feet}'-{inch}\"" : $"{inch}\"";
                return neg && n != 0 ? "-" + s : s;
            }
            default:
                return FormatNumber(value, precision, trimZeros);
        }
    }

    /// <summary>Degrees as d/m/s text; precision 0 = degrees, 1..2 = minutes, 3..4 = seconds, more = decimal seconds.</summary>
    private static string FormatDms(double deg, int precision, bool symbol)
    {
        var dbl = symbol ? Degree : "d";
        var a = Math.Abs(deg);
        var p = ClampInt(precision, 0, 8);
        string s;
        bool zero;
        if (p == 0)
        {
            var t = Math.Floor(a + 0.5);
            zero = t == 0;
            s = $"{t.ToString(CultureInfo.InvariantCulture)}{dbl}";
        }
        else if (p <= 2)
        {
            var t = (long)Math.Floor(a * 60 + 0.5);
            zero = t == 0;
            s = $"{t / 60}{dbl}{t % 60}'";
        }
        else
        {
            var sp = Math.Max(0, p - 4);
            var k = Math.Pow(10, sp);
            var t = Math.Floor(a * 3600 * k + 0.5);
            zero = t == 0;
            var d = Math.Floor(t / (3600 * k));
            var rem = t - d * 3600 * k;
            var m = Math.Floor(rem / (60 * k));
            var sec = (rem - m * 60 * k) / k;
            s = $"{d.ToString(CultureInfo.InvariantCulture)}{dbl}{m.ToString(CultureInfo.InvariantCulture)}'{sec.ToString("F" + sp, CultureInfo.InvariantCulture)}\"";
        }
        return deg < 0 && !zero ? "-" + s : s;
    }

    /// <summary>
    /// Format an angle given in radians. Formats: 'deg' (30.5), 'dms' (12d30'15"),
    /// 'rad' (0.5236r), 'grad' (13.89g). `symbol` uses the degree sign;
    /// `trimZeros` trims trailing decimal zeros.
    /// </summary>
    public static string FormatAngle(double radians, Header? header, bool symbol = false, bool trimZeros = false) =>
        FormatAngle(radians, header?.AngularFormat ?? "deg", header?.AngularPrecision ?? 0, symbol, trimZeros);

    public static string FormatAngle(double radians, string format, int precision, bool symbol = false, bool trimZeros = false)
    {
        switch (format)
        {
            case "dms":
                return FormatDms(radians * RadDeg, precision, symbol);
            case "rad":
                return FormatNumber(radians, precision, trimZeros) + "r";
            case "grad":
                return FormatNumber(radians * 200 / Math.PI, precision, trimZeros) + "g";
            default:
                return FormatNumber(radians * RadDeg, precision, trimZeros) + (symbol ? Degree : "");
        }
    }

    /// <summary>
    /// A direction in [0, full turn) as displayed: one just below 0 reads 0,
    /// not 360. Use FormatAngle for measured angles, where a full turn is 360.
    /// </summary>
    public static string FormatDirection(double radians, Header? header, bool symbol = false, bool trimZeros = false)
    {
        const double tau = Math.PI * 2;
        var text = FormatAngle((radians % tau + tau) % tau, header, symbol, trimZeros);
        return text == FormatAngle(tau, header, symbol, trimZeros) ? FormatAngle(0, header, symbol, trimZeros) : text;
    }

    [GeneratedRegex(@"^(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?$")]
    private static partial Regex NumRe();

    [GeneratedRegex(@"^(\d+)\s*/\s*(\d+)$")]
    private static partial Regex FracRe();

    [GeneratedRegex(@"^(\d+)(?:\s*-\s*|\s+)(\d+)\s*/\s*(\d+)$")]
    private static partial Regex MixedRe();

    [GeneratedRegex(@"^(\d+(?:\.\d*)?|\.\d+)\s*[d\u00B0]\s*(?:(\d+(?:\.\d*)?|\.\d+)\s*')?\s*(?:(\d+(?:\.\d*)?|\.\d+)\s*"")?$")]
    private static partial Regex DmsRe();

    [GeneratedRegex(@"\.?0+$")]
    private static partial Regex TrailingZerosRe();

    [GeneratedRegex(@"^-0(\.0*)?$")]
    private static partial Regex NegativeZeroRe();

    /// <summary>Unsigned number, fraction (3/4) or mixed number (1-1/2, 1 1/2); NaN otherwise.</summary>
    private static double ParseUnsigned(string str)
    {
        var s = str.Trim();
        if (NumRe().IsMatch(s)) return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        var m = FracRe().Match(s);
        if (m.Success)
        {
            var den = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            return den != 0 ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / den : double.NaN;
        }
        m = MixedRe().Match(s);
        if (m.Success)
        {
            var den = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            return den != 0
                ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
                  + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / den
                : double.NaN;
        }
        return double.NaN;
    }

    /// <summary>Strip a leading sign; returns (sign, rest).</summary>
    private static (double Sign, string Rem) SplitSign(string? str)
    {
        var s = (str ?? "").Trim();
        if (s.StartsWith('-')) return (-1, s[1..].Trim());
        if (s.StartsWith('+')) return (1, s[1..].Trim());
        return (1, s);
    }

    /// <summary>
    /// Feet and inch marks are accepted when a drawing unit is an inch: in inch
    /// drawings, and whenever lengths are shown in feet and inches (those formats
    /// treat a unit as an inch whatever the insertion units), so that every value
    /// shown can be typed back.
    /// </summary>
    private static bool FeetInches(Header? header)
    {
        if (header?.Units == "in") return true;
        var f = header?.LinearFormat;
        return f is "architectural" or "engineering";
    }

    /// <summary>
    /// Parse a length typed by the user. Accepts plain and scientific numbers,
    /// fractions (3/4) and mixed numbers (1-1/2, 1 1/2). In inch drawings it also
    /// accepts feet and inches: 3'4", 3'-4 1/2", 5', 4.5". Returns NaN when invalid.
    /// </summary>
    public static double ParseLength(string? str, Header? header = null)
    {
        var (sign, s) = SplitSign(str);
        if (s.Length == 0) return double.NaN;
        if (FeetInches(header))
        {
            var q = s.IndexOf('\'');
            if (q >= 0)
            {
                var feet = ParseUnsigned(s[..q]);
                var rest = s[(q + 1)..].Trim();
                if (rest.StartsWith('-')) rest = rest[1..].Trim();
                if (rest.EndsWith('"')) rest = rest[..^1].Trim();
                var inches = rest.Length > 0 ? ParseUnsigned(rest) : 0;
                return sign * (feet * 12 + inches);
            }
            if (s.EndsWith('"')) return sign * ParseUnsigned(s[..^1]);
        }
        return sign * ParseUnsigned(s);
    }

    /// <summary>
    /// Parse an angle and return radians (NaN when invalid). Accepts 30d15'10"
    /// (or the degree sign), 1.2r (radians) and 50g (grads). A bare number is in
    /// the header's angular unit: degrees unless angularFormat is 'rad' or 'grad'.
    /// </summary>
    public static double ParseAngle(string? str, Header? header = null)
    {
        var (sign, raw) = SplitSign(str);
        var s = raw.ToLowerInvariant();
        if (s.Length == 0) return double.NaN;
        var last = s[^1];
        if (last == 'r') return sign * ParseUnsigned(s[..^1]);
        if (last == 'g') return sign * ParseUnsigned(s[..^1]) * Math.PI / 200;
        var m = DmsRe().Match(s);
        if (m.Success)
        {
            var deg = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
                + (m.Groups[2].Success ? double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 60 : 0)
                + (m.Groups[3].Success ? double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) / 3600 : 0);
            return sign * deg / RadDeg;
        }
        var v = ParseUnsigned(s);
        var fmt = header?.AngularFormat;
        if (fmt == "rad") return sign * v;
        if (fmt == "grad") return sign * v * Math.PI / 200;
        return sign * v / RadDeg;
    }
}
