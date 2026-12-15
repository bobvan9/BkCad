// Ported from reference/everything/src/parametric/src/app/pm.ts (AGPL-3.0-only).
// Unit-aware parameter text: formatting, parsing, stepping and validation rules
// shared by the feature panels.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.App;

public sealed class PickFilter
{
    public bool Face { get; set; }
    public bool Edge { get; set; }
    public bool Vertex { get; set; }
    public bool Plane { get; set; }
    /// <summary>Only planar faces count as faces.</summary>
    public bool PlanarOnly { get; set; }
    public bool Feature { get; set; }
    public bool Sketch { get; set; }
    public bool SketchLine { get; set; }
    public bool SketchPoint { get; set; }
    public bool Axis { get; set; }
    /// <summary>Lines and arcs of the sketches shown in the 3D view.</summary>
    public bool SketchSegment { get; set; }
}

public sealed class UnitContext
{
    public UnitSystem Units { get; set; } = UnitSystem.MMGS;
    public int Decimals { get; set; } = 2;
    public Func<Dictionary<string, double>> Variables { get; set; } = () => new Dictionary<string, double>();
}

public readonly struct ParsedParam
{
    public bool Ok { get; init; }
    public Param Value { get; init; }
    public double Num { get; init; }
    public string Error { get; init; }
}

public static class Pm
{
    /// <summary>Display text for a parameter in the document's units.</summary>
    public static string ParamText(Param v, string kind, UnitContext ctx)
    {
        if (v.IsExpr) return v.Text.StartsWith('=') ? v.Text : "=" + v.Text;
        if (kind == "length") return Units.FormatEditable(v.Number / Units.UNIT_SYSTEMS[ctx.Units].Scale);
        return Units.FormatEditable(v.Number);
    }

    public static string UnitSuffix(string kind, UnitContext ctx)
    {
        return kind == "length" ? Units.UNIT_SYSTEMS[ctx.Units].Length : kind == "angle" ? "deg" : "";
    }

    public static string LimitText(Param v, string kind, UnitContext ctx)
    {
        var suffix = UnitSuffix(kind, ctx);
        return ParamText(v, kind, ctx) + (suffix.Length > 0 ? " " + suffix : "");
    }

    /// <summary>Parses typed text into a Param (number in mm/deg, or an "=expr" string).</summary>
    public static ParsedParam ParseParam(string text, string kind, UnitContext ctx, bool allowExpr = true, bool whole = false)
    {
        var t = text.Trim();
        var isExpr = t.StartsWith('=');
        try
        {
            var vars = ctx.Variables;
            var num = Expr.Evaluate(isExpr ? t[1..] : t, new EvalOptions
            {
                Kind = kind == "count" ? "none" : kind,
                BareScale = kind == "length" ? Units.UNIT_SYSTEMS[ctx.Units].Scale : 1,
                Lookup = n =>
                {
                    var map = vars();
                    return map.TryGetValue(n, out var v) ? v : null;
                },
            });
            // A typed count of 2.5 is a slip to point out, not to round quietly (an equation's result is rounded).
            if (whole && kind == "count" && !isExpr && !(double.IsFinite(num) && Math.Floor(num) == num))
                return new ParsedParam { Ok = false, Error = "Enter a whole number" };
            var n = kind == "count" ? Js.Round(num) : num;
            if (isExpr && allowExpr) return new ParsedParam { Ok = true, Value = t, Num = n };
            return new ParsedParam { Ok = true, Value = n, Num = n };
        }
        catch (Exception e)
        {
            return new ParsedParam { Ok = false, Error = e.Message };
        }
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

    /// <summary>True when a draft angle parameter is switched on (an expression, or a positive number).</summary>
    public static bool DraftOn(Param draft) => draft.IsExpr ? draft.Text.StartsWith('=') : draft.Number > 0;

    public static string Fmt(double v, string kind, UnitContext ctx)
    {
        if (kind == "length") return $"{Units.FormatNumber(v / Units.UNIT_SYSTEMS[ctx.Units].Scale, ctx.Decimals)} {Units.UNIT_SYSTEMS[ctx.Units].Length}";
        if (kind == "angle") return Units.FormatNumber(v, 2) + "°";
        return Js.Num(v);
    }
}
