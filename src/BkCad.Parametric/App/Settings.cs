// Ported from reference/everything/src/parametric/src/app/settings.ts (AGPL-3.0-only).
// Application preferences; browser and account preferences are treated as untrusted persisted data.

using System.Text.Json.Nodes;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.App;

public sealed record Settings
{
    public bool ShowPlanes { get; set; }
    public bool ShowOrigin { get; set; }
    public bool ShowSketches { get; set; } = true;
    public bool ShowRelations { get; set; } = true;
    public bool ShowDimensions { get; set; } = true;
    public bool InvertZoom { get; set; }
    public int Quality { get; set; } = 1;
    public bool AutoNormalTo { get; set; } = true;
    public string DefaultUnits { get; set; } = "MMGS";
}

public static class AppSettings
{
    public static readonly Settings Default = new();

    /// <summary>Treat browser and account preferences as untrusted persisted data.</summary>
    public static Settings NormalizeSettings(JsonNode? value, Settings? fallback = null)
    {
        var result = (fallback ?? Default) with { };
        if (value is not JsonObject raw) return result;
        if (OwnBool(raw, "showPlanes") is bool showPlanes) result.ShowPlanes = showPlanes;
        if (OwnBool(raw, "showOrigin") is bool showOrigin) result.ShowOrigin = showOrigin;
        if (OwnBool(raw, "showSketches") is bool showSketches) result.ShowSketches = showSketches;
        if (OwnBool(raw, "showRelations") is bool showRelations) result.ShowRelations = showRelations;
        if (OwnBool(raw, "showDimensions") is bool showDimensions) result.ShowDimensions = showDimensions;
        if (OwnBool(raw, "invertZoom") is bool invertZoom) result.InvertZoom = invertZoom;
        if (OwnBool(raw, "autoNormalTo") is bool autoNormalTo) result.AutoNormalTo = autoNormalTo;
        if (raw.TryGetPropertyValue("quality", out var q) && JsonUtil.Number(q) is double n && (n == 0 || n == 1 || n == 2)) result.Quality = (int)n;
        if (raw.TryGetPropertyValue("defaultUnits", out var u) && JsonUtil.Str(u) is string units && (units == "MMGS" || units == "CGS" || units == "MKS" || units == "IPS"))
        {
            result.DefaultUnits = units;
        }
        return result;
    }

    private static bool? OwnBool(JsonObject raw, string key) => raw.TryGetPropertyValue(key, out var v) ? JsonUtil.Bool(v) : null;
}
