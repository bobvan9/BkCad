// Ported from reference/everything/src/parametric/src/model/units.ts (AGPL-3.0-only).

using System.Globalization;
using System.Text.Json.Serialization;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Model;

public sealed record UnitInfo(UnitSystem Id, string Label, string Length, double Scale, string Mass, double MassScale);

public static class Units
{
    public static readonly IReadOnlyDictionary<UnitSystem, UnitInfo> UNIT_SYSTEMS = new Dictionary<UnitSystem, UnitInfo>
    {
        [UnitSystem.MMGS] = new(UnitSystem.MMGS, "MMGS (millimeter, gram, second)", "mm", 1, "g", 0.001),
        [UnitSystem.CGS] = new(UnitSystem.CGS, "CGS (centimeter, gram, second)", "cm", 10, "g", 0.001),
        [UnitSystem.MKS] = new(UnitSystem.MKS, "MKS (meter, kilogram, second)", "m", 1000, "kg", 1),
        [UnitSystem.IPS] = new(UnitSystem.IPS, "IPS (inch, pound, second)", "in", 25.4, "lb", 0.45359237),
    };

    /// <summary>Length unit suffixes accepted in typed values, in millimetres.</summary>
    public static readonly IReadOnlyDictionary<string, double> LENGTH_SUFFIX = new Dictionary<string, double>
    {
        ["mm"] = 1,
        ["cm"] = 10,
        ["m"] = 1000,
        ["in"] = 25.4,
        ["\""] = 25.4,
        ["ft"] = 304.8,
        ["'"] = 304.8,
        ["um"] = 0.001,
    };

    public static readonly IReadOnlyDictionary<string, double> ANGLE_SUFFIX = new Dictionary<string, double>
    {
        ["deg"] = 1,
        ["°"] = 1,
        ["rad"] = 180 / Math.PI,
    };

    public static string FormatNumber(double v, double decimals)
    {
        if (!double.IsFinite(v)) return "?";
        var d = (int)Math.Max(0, Math.Min(8, Math.Truncate(decimals)));
        var s = v.ToString("F" + d.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        // Avoid "-0.00" for tiny negative values.
        if (IsNegZeroText(s)) return s[1..];
        return s;
    }

    private static bool IsNegZeroText(string s)
    {
        if (s.Length < 2 || s[0] != '-' || s[1] != '0') return false;
        for (var i = 2; i < s.Length; i++)
        {
            if (s[i] == '.') continue;
            if (s[i] != '0') return false;
        }
        return true;
    }

    /// <summary>
    /// Shortest text for an editable value (no forced decimals), to 15 significant
    /// digits: a value converted between units reads as typed (0.048 in, not the
    /// 0.04800000000000001 that 1.2192 mm / 25.4 gives) and keeps its precision.
    /// </summary>
    public static string FormatEditable(double v)
    {
        if (!double.IsFinite(v)) return "0";
        var rounded = double.Parse(v.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return rounded.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatLength(double mm, UnitSystem units, double decimals, bool withUnit = false)
    {
        var u = UNIT_SYSTEMS[units];
        var s = FormatNumber(mm / u.Scale, decimals);
        return withUnit ? $"{s} {u.Length}" : s;
    }

    public static string FormatAngle(double deg, double decimals = 2)
    {
        return $"{FormatNumber(deg, decimals)}°";
    }

    public static double ToDisplay(double mm, UnitSystem units) => mm / UNIT_SYSTEMS[units].Scale;
    public static double FromDisplay(double v, UnitSystem units) => v * UNIT_SYSTEMS[units].Scale;
}
