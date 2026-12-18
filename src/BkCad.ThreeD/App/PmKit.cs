// Ported from reference/everything/src/parametric/src/app/pm.ts (AGPL-3.0-only).
// Unit-aware parameter text: formatting, parsing, stepping and validation rules
// shared by the feature panels.

using System.Globalization;
using System.Text.RegularExpressions;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.App;

public sealed class PickFilter
{
    public bool Face { get; set; }
    public bool Edge { get; set; }
    public bool Vertex { get; set; }
    public bool Plane { get; set; }
    /// <summary>Only planar faces count as faces.</summary>
    public bool PlanarOnly { get; set; }
    /// <summary>Only faces and edges with a radius (cylinders, spheres, circles) count.</summary>
    public bool RadiusOnly { get; set; }
    /// <summary>Only edges with a direction (straight lines) count as edges.</summary>
    public bool LinearOnly { get; set; }
}

public sealed class UnitContext
{
    public UnitSystem Units { get; set; } = UnitSystem.MMGS;
    public int Decimals { get; set; } = 2;
}

public readonly struct ParsedParam
{
    public bool Ok { get; init; }
    public double Num { get; init; }
    public string Error { get; init; }
}

public static class Pm
{
    private static readonly Regex NumRx = new(@"\A[+-]?(\d+\.?\d*|\.\d+)(e[+-]?\d+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Display text for a value in the document's units.</summary>
    public static string ParamText(double v, string kind, UnitContext ctx)
    {
        if (kind == "length") return Units.FormatEditable(v / Units.UNIT_SYSTEMS[ctx.Units].Scale);
        return Units.FormatEditable(v);
    }

    public static string UnitSuffix(string kind, UnitContext ctx)
    {
        return kind == "length" ? Units.UNIT_SYSTEMS[ctx.Units].Length : kind == "angle" ? "deg" : "";
    }

    public static string LimitText(double v, string kind, UnitContext ctx)
    {
        var suffix = UnitSuffix(kind, ctx);
        return ParamText(v, kind, ctx) + (suffix.Length > 0 ? " " + suffix : "");
    }

    /// <summary>Parses typed text (a number in display units, optionally with a unit suffix) into millimetres/degrees.</summary>
    public static ParsedParam ParseParam(string text, string kind, UnitContext ctx, bool whole = false)
    {
        var t = text.Trim()
            .Replace('\u2212', '-').Replace('\u2012', '-').Replace('\u2013', '-').Replace('\uFE63', '-').Replace('\uFF0D', '-');
        if (t.Length == 0) return new ParsedParam { Ok = false, Error = "Enter a value" };
        var m = NumRx.Match(t);
        if (!m.Success) return new ParsedParam { Ok = false, Error = "Enter a number" };
        if (!double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
            return new ParsedParam { Ok = false, Error = $"The number {m.Value} is too large" };
        var rest = t[m.Length..].Trim();
        double num;
        if (rest.Length == 0)
        {
            num = kind == "length" ? v * Units.UNIT_SYSTEMS[ctx.Units].Scale : v;
        }
        else if (kind == "length")
        {
            if (!TryLength(v, rest, out num)) return new ParsedParam { Ok = false, Error = $"Unknown unit \"{rest}\"" };
        }
        else if (kind == "angle")
        {
            if (!Units.ANGLE_SUFFIX.TryGetValue(rest, out var f)) return new ParsedParam { Ok = false, Error = $"Unknown unit \"{rest}\"" };
            num = v * f;
        }
        else
        {
            return new ParsedParam { Ok = false, Error = $"A unit (\"{rest}\") cannot be used here; give a plain number" };
        }
        if (!double.IsFinite(num)) return new ParsedParam { Ok = false, Error = "Result is too large" };
        // A typed count of 2.5 is a slip to point out, not to round quietly.
        if (whole && kind == "count" && Math.Floor(num) != num)
            return new ParsedParam { Ok = false, Error = "Enter a whole number" };
        var n = kind == "count" ? Js.Round(num) : num;
        return new ParsedParam { Ok = true, Num = n };
    }

    private static bool TryLength(double v, string rest, out double mm)
    {
        mm = 0;
        var i = 0;
        while (i < rest.Length && !char.IsWhiteSpace(rest[i])) i++;
        var unit = rest[..i];
        if (!Units.LENGTH_SUFFIX.TryGetValue(unit, out var factor)) return false;
        mm = v * factor;
        var tail = rest[i..].Trim();
        if (tail.Length == 0) return true;
        // Feet and inches written together (5' 6" or 5ft 6in) are one length.
        if (unit != "ft" && unit != "'") return false;
        var m = NumRx.Match(tail);
        if (!m.Success || !double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var iv) || !double.IsFinite(iv)) return false;
        var unit2 = tail[m.Length..].Trim();
        if (unit2 != "\"" && unit2 != "in") return false;
        mm += iv * Units.LENGTH_SUFFIX["in"];
        return true;
    }

    /// <summary>The title shown for a value out of range, or null when it is in range.</summary>
    public static string? RangeError(double num, string kind, UnitContext ctx, double? min, double? max)
    {
        if (min != null && num < min)
            // A tiny minimum stands for "more than zero" (1e-6 mm reads 3.937007874015748e-8 in inches).
            return min > 0 && min <= 1e-6 ? "Must be greater than 0" : "Must be at least " + LimitText(min.Value, kind, ctx);
        if (max != null && num > max)
            return "Must be at most " + LimitText(max.Value, kind, ctx);
        return null;
    }

    /// <summary>One spin-button step from a parsed value, clamped to the field's range.</summary>
    public static double StepValue(double baseNum, string kind, UnitContext ctx, double? min, double? max, int dir)
    {
        var scale = kind == "length" ? Units.UNIT_SYSTEMS[ctx.Units].Scale : 1;
        var inc = kind == "count" ? 1 : kind == "angle" ? 1
            : ctx.Units == UnitSystem.IPS ? 0.1 * scale
            : ctx.Units == UnitSystem.MKS ? 0.01 * scale
            : 1 * scale;
        var next = baseNum + dir * inc;
        // A tiny minimum stands for "more than zero": stepping below it keeps the
        // value rather than landing on 0.000001 (and Up then on 1.000001).
        if (min != null && next < min) next = min > 0 && min <= 1e-6 ? Math.Max(baseNum, min.Value) : min.Value;
        if (max != null) next = Math.Min(max.Value, next);
        return next;
    }

    public static string Fmt(double v, string kind, UnitContext ctx)
    {
        if (kind == "length") return $"{Units.FormatNumber(v / Units.UNIT_SYSTEMS[ctx.Units].Scale, ctx.Decimals)} {Units.UNIT_SYSTEMS[ctx.Units].Length}";
        if (kind == "angle") return Units.FormatNumber(v, 2) + "°";
        return Js.Num(v);
    }
}
