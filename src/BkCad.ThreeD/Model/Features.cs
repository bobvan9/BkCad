// Ported from reference/everything/src/parametric/src/model/features.ts (AGPL-3.0-only).
// Feature display names.

namespace BkCad.ThreeD.Model;

public static class Features
{
    public static readonly IReadOnlyDictionary<FeatureType, string> BASE_NAMES = BuildBaseNames();

    private static Dictionary<FeatureType, string> BuildBaseNames()
    {
        var d = new Dictionary<FeatureType, string>
        {
            [FeatureType.import] = "Imported",
        };
        return d;
    }

    public static readonly IReadOnlyDictionary<FeatureType, string> FEATURE_LABELS = BuildFeatureLabels();

    private static Dictionary<FeatureType, string> BuildFeatureLabels()
    {
        var d = new Dictionary<FeatureType, string>
        {
            [FeatureType.import] = "Imported Body",
        };
        return d;
    }

    public static string FeatureIcon(Feature f) => f switch
    {
        ImportFeature => "part",
        _ => JsonUtil.EnumName(f.Type),
    };

    /// <summary>Next free display name such as "Imported3".</summary>
    public static string NextName(PartDocument doc, string baseName)
    {
        var n = 1;
        var names = new HashSet<string>(doc.Features.Select(f => f.Name));
        while (names.Contains($"{baseName}{n}")) n++;
        return $"{baseName}{n}";
    }

    public static string DefaultName(PartDocument doc, FeatureType type, bool cut = false) => NextName(doc, BASE_NAMES[type]);
}
