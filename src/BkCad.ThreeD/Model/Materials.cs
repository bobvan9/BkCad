// Ported from reference/everything/src/parametric/src/model/materials.ts (AGPL-3.0-only).
// Material presets: density (kg/m^3) for mass properties, and the elastic
// properties a static stress analysis needs: elastic modulus and yield and
// tensile strength in MPa, Poisson's ratio. Values are typical published
// figures for the grade named (room temperature); real parts vary with
// temper, heat treatment and, for plastics, with moisture and print settings.

namespace BkCad.ThreeD.Model;

public sealed record ElasticProps(double E, double Nu, double Yield, double Uts);

public static class Materials
{
    public static readonly List<MaterialRef> MATERIALS = new()
    {
        new() { Name = "Plain Carbon Steel", Density = 7800, E = 200000, Nu = 0.29, Yield = 250, Uts = 400 },
        new() { Name = "Stainless Steel (304)", Density = 8000, E = 193000, Nu = 0.29, Yield = 215, Uts = 505 },
        new() { Name = "Alloy Steel", Density = 7700, E = 205000, Nu = 0.29, Yield = 415, Uts = 655 },
        new() { Name = "Cast Iron", Density = 7200, E = 110000, Nu = 0.26, Yield = 200, Uts = 200 },
        new() { Name = "Aluminum 6061", Density = 2700, E = 68900, Nu = 0.33, Yield = 276, Uts = 310 },
        new() { Name = "Aluminum 7075", Density = 2810, E = 71700, Nu = 0.33, Yield = 503, Uts = 572 },
        new() { Name = "Brass", Density = 8500, E = 100000, Nu = 0.33, Yield = 240, Uts = 370 },
        new() { Name = "Copper", Density = 8900, E = 117000, Nu = 0.34, Yield = 70, Uts = 220 },
        new() { Name = "Titanium (Ti-6Al-4V)", Density = 4430, E = 113800, Nu = 0.34, Yield = 880, Uts = 950 },
        new() { Name = "ABS", Density = 1040, E = 2200, Nu = 0.35, Yield = 40, Uts = 44 },
        new() { Name = "PLA", Density = 1240, E = 3500, Nu = 0.36, Yield = 50, Uts = 60 },
        new() { Name = "PETG", Density = 1270, E = 2100, Nu = 0.38, Yield = 50, Uts = 53 },
        new() { Name = "Nylon 6/6", Density = 1140, E = 2800, Nu = 0.39, Yield = 70, Uts = 80 },
        new() { Name = "Acrylic (PMMA)", Density = 1190, E = 3200, Nu = 0.37, Yield = 70, Uts = 70 },
        new() { Name = "Polycarbonate", Density = 1200, E = 2400, Nu = 0.37, Yield = 62, Uts = 66 },
        // Wood is anisotropic (stiffer and stronger along the grain several times over):
        // an isotropic analysis would mislead, so it has no elastic properties.
        new() { Name = "Oak", Density = 750 },
        new() { Name = "Pine", Density = 510 },
        new() { Name = "Glass", Density = 2500, E = 70000, Nu = 0.22, Yield = 40, Uts = 40 },
    };

    /// <summary>The material assigned to an imported body when the part has none: Aluminum 6061.</summary>
    public static MaterialRef DefaultImportMaterial() =>
        MATERIALS.First(m => m.Name == "Aluminum 6061").Clone();

    /// <summary>Notes shown with a preset's analysis properties.</summary>
    public static readonly IReadOnlyDictionary<string, string> MATERIAL_NOTES = new Dictionary<string, string>
    {
        ["Cast Iron"] = "Brittle (gray iron): no yield point, so its tensile strength stands in for yield.",
        ["ABS"] = "Typical values: plastics vary with grade, temperature and moisture.",
        ["PLA"] = "Typical values for molded plastic: 3D printed parts are weaker and stiffer along the layers than across them.",
        ["PETG"] = "Typical values for molded plastic: 3D printed parts are weaker and stiffer along the layers than across them.",
        ["Nylon 6/6"] = "Typical dry values: nylon absorbs moisture and becomes softer and weaker.",
        ["Acrylic (PMMA)"] = "Brittle: its tensile strength stands in for yield. Typical values.",
        ["Polycarbonate"] = "Typical values: plastics vary with grade, temperature and moisture.",
        ["Oak"] = "Wood is anisotropic: it cannot be analyzed as an isotropic material.",
        ["Pine"] = "Wood is anisotropic: it cannot be analyzed as an isotropic material.",
        ["Glass"] = "Brittle: its design tensile strength stands in for yield.",
    };

    /// <summary>Whether a value is a usable elastic property set (Poisson's ratio below 0.5: incompressible solids cannot be analyzed this way).</summary>
    public static bool ValidElastic(MaterialRef m)
    {
        static bool Pos(double? v) => v is { } x && double.IsFinite(x) && x > 0;
        return Pos(m.E) && m.Nu is { } nu && double.IsFinite(nu) && nu >= 0 && nu < 0.5 && Pos(m.Yield) && Pos(m.Uts);
    }

    /// <summary>
    /// The elastic properties of the part's material: its own, else those of the
    /// preset of that name and density (parts saved before materials had them).
    /// Null when it has none (wood, a custom material without them, no material).
    /// </summary>
    public static ElasticProps? ElasticOf(MaterialRef? m)
    {
        if (m is null) return null;
        if (ValidElastic(m)) return new ElasticProps(m.E!.Value, m.Nu!.Value, m.Yield!.Value, m.Uts!.Value);
        if (m.E is not null) return null;
        var preset = MATERIALS.FirstOrDefault(p => p.Name == m.Name && p.Density == m.Density);
        return preset is not null && ValidElastic(preset) ? new ElasticProps(preset.E!.Value, preset.Nu!.Value, preset.Yield!.Value, preset.Uts!.Value) : null;
    }

    /// <summary>A material read from a file: the elastic properties are kept only as a complete, valid set.</summary>
    public static MaterialRef NormalizeMaterial(MaterialRef m)
    {
        return ValidElastic(m)
            ? new MaterialRef { Name = m.Name, Density = m.Density, E = m.E, Nu = m.Nu, Yield = m.Yield, Uts = m.Uts }
            : new MaterialRef { Name = m.Name, Density = m.Density };
    }
}
