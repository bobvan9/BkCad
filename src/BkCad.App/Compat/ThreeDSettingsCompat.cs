using System.Text.Json.Nodes;

namespace BkCad.ThreeD.App;

public sealed record Settings
{
    public bool ShowPlanes { get; set; }
    public bool ShowOrigin { get; set; } = true;
    public bool ShowPmi { get; set; } = true;
    public bool InvertZoom { get; set; }
    public int Quality { get; set; } = 1;
    public string DefaultUnits { get; set; } = "MMGS";
}

public static class AppSettings
{
    public static readonly Settings Default = new();

    public static Settings NormalizeSettings(JsonNode? value, Settings? fallback = null)
    {
        var result = (fallback ?? Default) with { };
        if (value is not JsonObject raw) return result;
        if (OwnBool(raw, "showPlanes") is bool showPlanes) result.ShowPlanes = showPlanes;
        if (OwnBool(raw, "showOrigin") is bool showOrigin) result.ShowOrigin = showOrigin;
        if (OwnBool(raw, "showPmi") is bool showPmi) result.ShowPmi = showPmi;
        if (OwnBool(raw, "invertZoom") is bool invertZoom) result.InvertZoom = invertZoom;
        if (raw.TryGetPropertyValue("quality", out var q) && Number(q) is double n && (n == 0 || n == 1 || n == 2)) result.Quality = (int)n;
        if (raw.TryGetPropertyValue("defaultUnits", out var u) && Str(u) is string units && (units == "MMGS" || units == "CGS" || units == "MKS" || units == "IPS"))
            result.DefaultUnits = units;
        return result;
    }

    private static bool? OwnBool(JsonObject raw, string key) => raw.TryGetPropertyValue(key, out var v) ? Bool(v) : null;

    private static string? Str(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.String && jv.TryGetValue<string>(out var s) ? s : null;

    private static double? Number(JsonNode? v)
    {
        if (v is not JsonValue jv || jv.GetValueKind() != System.Text.Json.JsonValueKind.Number) return null;
        if (jv.TryGetValue<double>(out var d)) return d;
        if (jv.TryGetValue<int>(out var i)) return i;
        if (jv.TryGetValue<long>(out var l)) return l;
        if (jv.TryGetValue<float>(out var f)) return f;
        if (jv.TryGetValue<decimal>(out var m)) return (double)m;
        return jv.GetValue<double>();
    }

    private static bool? Bool(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False && jv.TryGetValue<bool>(out var b) ? b : null;
}
