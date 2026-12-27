// Ported from reference/everything/src/parametric/tests/settings.test.ts (AGPL-3.0-only).
// Preferences normalization: untrusted persisted settings fall back to defaults per field.

using System.Text.Json.Nodes;
using BkCad.ThreeD.App;

namespace BkCad.ThreeD.Tests;

public class SettingsTests
{
    [Fact]
    public void IgnoresMalformedTopLevelSettingsAndInheritedValues()
    {
        // The last value stands in for Object.create({...}): no own properties, so nothing is read from the prototype.
        var values = new JsonNode?[]
        {
            null, JsonValue.Create(false), JsonValue.Create(42), JsonValue.Create("IPS"), new JsonArray(), new JsonObject(),
        };
        foreach (var value in values) Assert.Equal(AppSettings.Default, AppSettings.NormalizeSettings(value));
    }

    [Fact]
    public void RetainsValidPreferencesWhileIgnoringUnknownAndWronglyTypedValues()
    {
        var input = new JsonObject
        {
            ["defaultUnits"] = "IPS", ["quality"] = 0, ["showPlanes"] = true,
            ["invertZoom"] = "false", ["showOrigin"] = 1, ["obsolete"] = true,
        };
        var expected = AppSettings.Default with { DefaultUnits = "IPS", Quality = 0, ShowPlanes = true };
        Assert.Equal(expected, AppSettings.NormalizeSettings(input));
    }

    [Fact]
    public void AcceptsEverySupportedUnitSystemAndImageQuality()
    {
        foreach (var defaultUnits in new[] { "MMGS", "CGS", "MKS", "IPS" })
        {
            foreach (var quality in new[] { 0, 1, 2 })
            {
                var s = AppSettings.NormalizeSettings(new JsonObject { ["defaultUnits"] = defaultUnits, ["quality"] = quality });
                Assert.Equal(defaultUnits, s.DefaultUnits);
                Assert.Equal(quality, s.Quality);
            }
        }
    }

    [Fact]
    public void RejectsNonnumericNonfiniteFractionalAndOutOfRangeImageQuality()
    {
        var qualities = new JsonNode?[]
        {
            null, JsonValue.Create("2"), JsonValue.Create(double.NaN), JsonValue.Create(double.PositiveInfinity),
            JsonValue.Create(-1), JsonValue.Create(0.5), JsonValue.Create(1.5), JsonValue.Create(3), new JsonObject(),
        };
        foreach (var quality in qualities)
        {
            Assert.Equal(1, AppSettings.NormalizeSettings(new JsonObject { ["quality"] = quality }).Quality);
        }
    }

    [Fact]
    public void RejectsUnknownAndPrototypeUnitNames()
    {
        var names = new JsonNode?[]
        {
            null, JsonValue.Create(1), new JsonObject(), JsonValue.Create("unknown"), JsonValue.Create("toString"), JsonValue.Create("__proto__"),
        };
        foreach (var name in names)
        {
            Assert.Equal("MMGS", AppSettings.NormalizeSettings(new JsonObject { ["defaultUnits"] = name }).DefaultUnits);
        }
    }

    [Fact]
    public void PreservesLocalChoicesWhenAccountPreferencesAreMissingOrInvalid()
    {
        var local = AppSettings.NormalizeSettings(new JsonObject { ["defaultUnits"] = "IPS", ["quality"] = 2, ["invertZoom"] = true });
        var before = local with { };
        Assert.Equal(local with { ShowPlanes = true },
            AppSettings.NormalizeSettings(new JsonObject { ["defaultUnits"] = null, ["quality"] = "bad", ["showPlanes"] = true }, local));
        Assert.Equal(local, AppSettings.NormalizeSettings(null, local));
        Assert.Equal(before, local);
        Assert.Equal("MMGS", AppSettings.Default.DefaultUnits);
    }

    [Fact]
    public void RetainsShowPmiPreferenceAndDefaultsItOn()
    {
        Assert.True(AppSettings.Default.ShowPmi);
        Assert.False(AppSettings.NormalizeSettings(new JsonObject { ["showPmi"] = false }).ShowPmi);
        Assert.True(AppSettings.NormalizeSettings(new JsonObject { ["showPmi"] = "false" }).ShowPmi);
        var local = AppSettings.Default with { ShowPmi = false };
        Assert.False(AppSettings.NormalizeSettings(new JsonObject { ["showPmi"] = null }, local).ShowPmi);
        Assert.True(AppSettings.NormalizeSettings(new JsonObject { ["showPmi"] = true }, local).ShowPmi);
    }
}
