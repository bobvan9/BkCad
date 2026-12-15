// Shared argument helpers for the assistant's tools (the str/list/num
// helpers of refs.ts, tools.ts and sketch.ts).

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assistant;

internal static class Args
{
    /// <summary>str(v): a trimmed string, a number as text, else "".</summary>
    public static string Str(JsonNode? v)
    {
        if (JsonUtil.Str(v) is string s) return s.Trim();
        if (JsonUtil.Number(v) is double n) return Js.Num(n);
        return "";
    }

    /// <summary>list(v): an array as it is, null as empty, anything else as one item.</summary>
    public static List<JsonNode?> List(JsonNode? v)
    {
        if (v is JsonArray ja)
        {
            var l = new List<JsonNode?>(ja.Count);
            foreach (var x in ja) l.Add(x);
            return l;
        }
        if (v is null) return new List<JsonNode?>();
        return new List<JsonNode?> { v };
    }

    /// <summary>The list of a runtime-argument helper (refs.features_): an empty string counts as none.</summary>
    public static List<JsonNode?> ListOrEmptyStr(JsonNode? v)
    {
        if (v is JsonArray ja)
        {
            var l = new List<JsonNode?>(ja.Count);
            foreach (var x in ja) l.Add(x);
            return l;
        }
        if (v is null || (JsonUtil.Str(v) is string s && s.Length == 0)) return new List<JsonNode?>();
        return new List<JsonNode?> { v };
    }

    public static bool IsObj(JsonNode? v) => v is JsonObject;

    /// <summary>Number(v) as JavaScript: numbers as they are, numeric strings parsed, null as 0, else NaN.</summary>
    public static double NumOf(JsonNode? v)
    {
        if (JsonUtil.Number(v) is double d) return d;
        if (JsonUtil.Str(v) is string s)
        {
            s = s.Trim();
            if (s.Length == 0) return 0;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN;
        }
        if (JsonUtil.Bool(v) is bool b) return b ? 1 : 0;
        if (v is null) return 0;
        return double.NaN;
    }
}
