// Ported from reference/everything/src/parametric/src/assistant/units.ts (AGPL-3.0-only).
// Units and numbers as the assistant sees them. The document stores
// millimetres and degrees; the model reads and writes lengths in the part's
// display unit (mm, cm, m or in), so a tool argument of 25 in an inch part is
// 25 inches. Parameters may also be expressions ("=Width/2") or values with an
// explicit unit ("12mm", "0.5in").

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assistant;

/// <summary>Thrown for arguments the model must correct; the message is sent back to it.</summary>
public sealed class ToolError : Exception
{
    public ToolError(string message) : base(message) { }
}

public static class ArgKind
{
    public const string Length = "length";
    public const string Angle = "angle";
    public const string Count = "count";
}

public sealed class Units
{
    private readonly DocStore store;

    public Units(DocStore store) => this.store = store;

    /// <summary>Told when an expression over variables is taken as its value now (coordinates and shape sizes do not stay linked).</summary>
    public Action<string, string, double>? onUnlinked;

    public double scale => Model.Units.UNIT_SYSTEMS[store.Doc.Units].Scale;
    public string unit => Model.Units.UNIT_SYSTEMS[store.Doc.Units].Length;

    /// <summary>Shortest decimal text, at most <paramref name="digits"/> decimals, never "-0".</summary>
    public static string Num(double v, int digits = 4)
    {
        if (!double.IsFinite(v)) return Js.Num(v);
        var rounded = Math.Round(v, digits, MidpointRounding.AwayFromZero);
        return Js.Num(rounded);
    }

    /// <summary>Like num, but a value under 1 keeps six significant digits (a part's volume in m³ is not 0).</summary>
    public static string Qty(double v, int digits)
    {
        return Math.Abs(v) >= 1 || v == 0 || !double.IsFinite(v) ? Num(v, digits) : Js.Num(Js.RoundSig(v, 6));
    }

    /// <summary>Number.toLocaleString('en-US').</summary>
    public static string Locale(double v) => v.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>A length in mm as display-unit text.</summary>
    public string Len(double mm, bool withUnit = false)
    {
        // A ten-thousandth of a millimetre in every unit (metres need 7 decimals, not 5).
        var s = Num(mm / scale, 4 + Math.Max(0, (int)Math.Round(Math.Log10(scale))));
        return withUnit ? $"{s} {unit}" : s;
    }

    public string Area(double mm2) => $"{Qty(mm2 / Math.Pow(scale, 2), 3)} {unit}²";

    public string Volume(double mm3) => $"{Qty(mm3 / Math.Pow(scale, 3), 3)} {unit}³";

    public string Pt(Vec3 p) => $"({Len(p.X)}, {Len(p.Y)}, {Len(p.Z)})";

    public string Pt(Vec2 p) => $"({Len(p.X)}, {Len(p.Y)})";

    /// <summary>Unit vector text; axis-aligned ones as ±X/±Y/±Z.</summary>
    public string Dir(Vec3 v)
    {
        string[] names = { "X", "Y", "Z" };
        double[] comps = { v.X, v.Y, v.Z };
        for (int i = 0; i < 3; i++)
        {
            if (Math.Abs(Math.Abs(comps[i]) - 1) < 1e-6) return $"{(comps[i] > 0 ? '+' : '-')}{names[i]}";
        }
        return $"({Num(v.X, 4)}, {Num(v.Y, 4)}, {Num(v.Z, 4)})";
    }

    /// <summary>A stored parameter as the model sees it: a number in display units (or degrees), or the expression.</summary>
    public Param ParamOf(Param p, string kind)
    {
        if (p.IsExpr) return p;
        // A millionth of a millimetre in every unit, as len gives lengths: a value copied back keeps its size.
        var digits = kind == ArgKind.Length ? 6 + Math.Max(0, (int)Math.Round(Math.Log10(scale))) : 6;
        var shown = kind == ArgKind.Length ? p.Number / scale : p.Number;
        return new Param(double.Parse(Num(shown, digits), CultureInfo.InvariantCulture));
    }

    /// <summary>A stored parameter as a JSON field of an argument object: a number in display units, or the expression text.</summary>
    public JsonNode ParamJson(Param p, string kind)
    {
        var q = ParamOf(p, kind);
        return q.IsExpr ? JsonValue.Create(q.Text)! : JsonValue.Create(q.Number)!;
    }

    /// <summary>A stored length parameter's value now in mm (NaN when it does not evaluate).</summary>
    public double EvalLength(Param p)
    {
        try { return store.EvalParam(p, ArgKind.Length); }
        catch { return double.NaN; }
    }

    /// <summary>A stored angle parameter's value now in degrees (NaN when it does not evaluate).</summary>
    public double EvalAngle(Param p)
    {
        try { return store.EvalParam(p, ArgKind.Angle); }
        catch { return double.NaN; }
    }

    /// <summary>Evaluated value of a stored parameter, as display text with unit.</summary>
    public string ParamText(Param p, string kind)
    {
        double v;
        try
        {
            v = store.EvalParam(p, kind);
        }
        catch (Exception e)
        {
            return $"error ({e.Message})";
        }
        var shown = kind == ArgKind.Length ? Len(v, true) : kind == ArgKind.Angle ? $"{Num(v)}°" : Js.Num(v);
        return p.IsExpr ? $"{shown} ({p.Text})" : shown;
    }

    /// <summary>
    /// A parameter from a tool argument: numbers are display units (degrees for
    /// angles); strings are expressions over the global variables or values with
    /// a unit. Expressions that use variables are kept so they stay linked.
    /// </summary>
    public Param ParseParam(JsonNode? v, string kind, string what)
    {
        // A count of 2.5 was built as 3 copies and reported done.
        double Whole(double n)
        {
            if (!Js.IsInteger(n)) throw new ToolError($"{what}: a whole number of instances, not {Num(n, 6)}");
            return n;
        }
        if (JsonUtil.Number(v) is double numVal)
        {
            if (!double.IsFinite(numVal)) throw new ToolError($"{what}: not a finite number");
            if (kind == ArgKind.Count) return new Param(Whole(numVal));
            return new Param(kind == ArgKind.Length ? numVal * scale : numVal);
        }
        var sv = JsonUtil.Str(v);
        if (sv is null || string.IsNullOrWhiteSpace(sv)) throw new ToolError($"{what}: expected a number or an expression");
        var text = Regex.Replace(sv.Trim(), @"^=\s*", "");
        var evalKind = kind == ArgKind.Count ? "none" : kind;
        var bareScale = kind == ArgKind.Length ? scale : 1;
        // Plain values ("12", "12mm", "0.5in", "2*pi") need no variables.
        double? r = null;
        try
        {
            r = Expr.Evaluate(text, new EvalOptions { Kind = evalKind, BareScale = bareScale });
        }
        catch
        {
            /* may use variables */
        }
        if (r != null) return new Param(kind == ArgKind.Count ? Whole(r.Value) : r.Value);
        var (values, errors) = Expr.EvaluateVariables(store.Doc.Variables.Select(x => (x.Name, x.Expr)).ToList());
        try
        {
            Expr.Evaluate(text, new EvalOptions { Kind = evalKind, BareScale = bareScale, Lookup = n => values.TryGetValue(n, out var val) ? val : null });
        }
        catch (Exception e)
        {
            var bad = errors.Keys.ToList();
            throw new ToolError($"{what}: {e.Message}{(bad.Count > 0 ? $" (variables with errors: {string.Join(", ", bad)})" : "")}");
        }
        return new Param("=" + text);
    }

    /// <summary>A coordinate in display units to mm.</summary>
    public double Coord(JsonNode? v, string what)
    {
        if (JsonUtil.Str(v) is { } s && !string.IsNullOrWhiteSpace(s))
        {
            var p = ParseParam(v, ArgKind.Length, what);
            if (p.IsNumber) return p.Number;
            var mm = store.EvalParam(p, ArgKind.Length);
            onUnlinked?.Invoke(what, p.Text, mm);
            return mm;
        }
        if (JsonUtil.Number(v) is not double n || !double.IsFinite(n)) throw new ToolError($"{what}: expected a number");
        return n * scale;
    }

    /// <summary>A point [x, y] (sketch) or [x, y, z] (world), converted to mm.</summary>
    public List<double> Point(JsonNode? v, string what)
    {
        List<JsonNode?>? arr = null;
        if (v is JsonArray ja) arr = ja.ToList();
        else if (v is JsonObject o)
        {
            arr = o.ContainsKey("z") ? new List<JsonNode?> { o["x"], o["y"], o["z"] } : new List<JsonNode?> { o["x"], o["y"] };
        }
        if (arr is null || (arr.Count != 2 && arr.Count != 3))
            throw new ToolError($"{what}: expected [x, y] in sketch coordinates or [x, y, z] in world coordinates");
        var res = new List<double>(arr.Count);
        for (int i = 0; i < arr.Count; i++) res.Add(Coord(arr[i], $"{what}[{i}]"));
        return res;
    }

    /// <summary>A positive length in display units to mm (not an expression).</summary>
    public double Size(JsonNode? v, string what)
    {
        var mm = Coord(v, what);
        if (!(mm > 0)) throw new ToolError($"{what}: must be greater than zero");
        return mm;
    }
}
