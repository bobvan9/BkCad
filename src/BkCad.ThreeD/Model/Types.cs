// Ported from reference/everything/src/parametric/src/model/types.ts (AGPL-3.0-only).
// Part document model. Everything here is plain JSON so a document can be
// saved, diffed for undo, and posted to the geometry worker unchanged.
// Lengths are stored in millimetres and angles in degrees regardless of the
// display unit system.

using System.Globalization;
using System.Text.Json.Serialization;

namespace BkCad.ThreeD.Model;

public enum UnitSystem { MMGS, CGS, MKS, IPS }
public enum BasePlane { front, top, right }

public enum FeatureType
{
    import,
}

// ---- Topology references ----

public sealed class FaceSig
{
    public string Type { get; set; } = "";
    public Vec3 C { get; set; }
    public Vec3? N { get; set; }
    public double Area { get; set; }
    public FaceSig Clone() => new() { Type = Type, C = C, N = N, Area = Area };
}

public sealed class EdgeSig
{
    public string Type { get; set; } = "";
    public Vec3 M { get; set; }
    public double Len { get; set; }
    public EdgeSig Clone() => new() { Type = Type, M = M, Len = Len };
}

public sealed class FaceRef
{
    public string Name { get; set; } = "";
    public FaceSig Sig { get; set; } = new();
    public FaceRef Clone() => new() { Name = Name, Sig = Sig.Clone() };
}

public sealed class EdgeRef
{
    public string Name { get; set; } = "";
    public EdgeSig Sig { get; set; } = new();
    public EdgeRef Clone() => new() { Name = Name, Sig = Sig.Clone() };
}

/// <summary>Union: base plane, or a planar face (with optional kept x direction).</summary>
public sealed class PlaneRef
{
    public string Kind { get; set; } = "base"; // "base" | "face"
    public BasePlane Plane { get; set; }
    public FaceRef? Face { get; set; }
    public Vec3? X { get; set; }

    public static PlaneRef OfBase(BasePlane plane) => new() { Kind = "base", Plane = plane };
    public static PlaneRef OfFace(FaceRef face, Vec3? x = null) => new() { Kind = "face", Face = face, X = x };
}

// ---- Features ----

public abstract class Feature
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    [JsonPropertyName("type")] public abstract FeatureType Type { get; }
}

public sealed class ImportFeature : Feature
{
    public string Format { get; set; } = "step"; // step | brep
    /// <summary>Key into PartDocument.blobs holding the file text.</summary>
    public string Blob { get; set; } = "";
    public string FileName { get; set; } = "";
    /// <summary>File the import was read from when its text was not kept in memory; the blob is filled in when saved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourcePath { get; set; }
    /// <summary>Translation applied to the imported body, in millimetres.</summary>
    public Vec3? Offset { get; set; }
    /// <summary>Rotation about the world origin applied before <see cref="Offset"/>.</summary>
    public Quat? Rotation { get; set; }
    /// <summary>Uniform scale about the world origin applied before <see cref="Rotation"/> and <see cref="Offset"/>; null means 1.</summary>
    public double? Scale { get; set; }
    public override FeatureType Type => FeatureType.import;
}

public sealed class MaterialRef
{
    public string Name { get; set; } = "";
    /// <summary>kg/m^3</summary>
    public double Density { get; set; }
    /// <summary>Elastic properties for stress analysis (all four, or none): elastic modulus in MPa.</summary>
    [JsonPropertyName("E")] public double? E { get; set; }
    [JsonPropertyName("nu")] public double? Nu { get; set; }
    [JsonPropertyName("yield")] public double? Yield { get; set; }
    [JsonPropertyName("uts")] public double? Uts { get; set; }

    public MaterialRef Clone() => new() { Name = Name, Density = Density, E = E, Nu = Nu, Yield = Yield, Uts = Uts };
}

public static class MeasureAnnotationKind
{
    public const string Distance = "distance";
    public const string Radius = "radius";
    public const string Diameter = "diameter";
    public const string Angle = "angle";

    public static bool IsKnown(string? kind) => kind is Distance or Radius or Diameter or Angle;
}

/// <summary>A measurement anchored in world-space geometry of the part, in millimetres and degrees.</summary>
public sealed class MeasureAnnotation
{
    public string Kind { get; set; } = MeasureAnnotationKind.Distance;
    /// <summary>Millimetres for lengths, degrees for an angle.</summary>
    public double Value { get; set; }
    /// <summary>First anchor in world millimetres: line start, radius centre, diameter rim or angle anchor.</summary>
    public Vec3 A { get; set; }
    /// <summary>Second anchor in world millimetres: line end, radius rim, opposite diameter rim or the angle anchor again.</summary>
    public Vec3 B { get; set; }

    [JsonIgnore]
    public bool IsValid => MeasureAnnotationKind.IsKnown(Kind) && double.IsFinite(Value)
        && (Kind == MeasureAnnotationKind.Angle ? Value >= 0 && Value <= 180 : Value > 0)
        && Finite(A) && Finite(B);

    private static bool Finite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    public MeasureAnnotation Clone() => new() { Kind = Kind, Value = Value, A = A, B = B };

    public static string FormatLabel(MeasureAnnotation annotation, PartDocument doc) => annotation.Kind switch
    {
        MeasureAnnotationKind.Radius => "R" + FormatLength(annotation.Value, doc),
        MeasureAnnotationKind.Diameter => "Ø" + FormatLength(annotation.Value, doc),
        MeasureAnnotationKind.Angle => Units.FormatAngle(annotation.Value, 2),
        _ => FormatLength(annotation.Value, doc),
    };

    private static string FormatLength(double mm, PartDocument doc)
    {
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var value = mm / u.Scale;
        double places = Math.Max(2, doc.Decimals);
        if (value > 0 && value < 1) places = Math.Max(places, 2 - Math.Floor(Math.Log10(value)));
        var text = places > 8
            ? (value == 0 ? "0" : value.ToString("0.###e+0", CultureInfo.InvariantCulture))
            : Units.FormatNumber(value, places);
        return text + " " + u.Length;
    }
}

public class PartDocument
{
    [JsonPropertyOrder(-1)] public string Format { get; set; } = "parametric-part";
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Part1";
    public UnitSystem Units { get; set; } = UnitSystem.MMGS;
    /// <summary>Decimal places shown for lengths.</summary>
    public int Decimals { get; set; } = 2;
    public MaterialRef? Material { get; set; }
    public string Color { get; set; } = "#b8c4d2";
    /// <summary>True when <see cref="Color"/> was chosen in Appearance and overrides colors imported with the file.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ColorOverride { get; set; }
    /// <summary>Appearance colors of assembly components or sub-assemblies, keyed by assembly node id; the deepest match wins.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? NodeColors { get; set; }
    public List<Feature> Features { get; set; } = new();
    /// <summary>Measurements pinned to the model geometry and shown in the graphics area.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MeasureAnnotation>? MeasureAnnotations { get; set; }
    /// <summary>Large payloads (imported geometry) kept out of undo snapshots.</summary>
    public Dictionary<string, string> Blobs { get; set; } = new();
    public double NextId { get; set; } = 1;
    public double Created { get; set; }
    public double Modified { get; set; }
}
