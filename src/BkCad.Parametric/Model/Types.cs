// Ported from reference/everything/src/parametric/src/model/types.ts (AGPL-3.0-only).
// Part document model. Everything here is plain JSON so a document can be
// saved, diffed for undo, and posted to the geometry worker unchanged.
// Lengths are stored in millimetres and angles in degrees regardless of the
// display unit system.

using System.Text.Json.Serialization;

namespace BkCad.Parametric.Model;

public enum UnitSystem { MMGS, CGS, MKS, IPS }
public enum BasePlane { front, top, right }

public enum FeatureType
{
    sketch, extrude, revolve, fillet, chamfer, shell, hole, linearPattern, circularPattern, mirror, plane, loft, sweep, draft, import,
    surfaceExtrude, surfaceRevolve, surfaceSweep, surfaceLoft, surfacePlanar, surfaceOffset, surfaceFill, surfaceTrim, surfaceExtend, surfaceKnit, thicken, surfaceCut, deleteFace,
    baseFlange, edgeFlange, sketchedBend, hem,
    structuralMember, trimExtend, endCap, gusset, weldBead,
}

/// <summary>A numeric parameter: a literal, or an expression string such as "=Width/2".</summary>
[JsonConverter(typeof(ParamJsonConverter))]
public readonly struct Param : IEquatable<Param>
{
    private readonly double _num;
    private readonly string? _text;
    private readonly bool _isString;

    public Param(double n) { _num = n; _text = null; _isString = false; }
    public Param(string s) { _num = 0; _text = s; _isString = true; }

    public bool IsExpr => _isString;
    public bool IsNumber => !_isString;
    public double Number => _num;
    public string Text => _text ?? "";
    public string ToJsString() => _isString ? (_text ?? "") : Js.Num(_num);

    public static implicit operator Param(double v) => new(v);
    public static implicit operator Param(int v) => new((double)v);
    public static implicit operator Param(string v) => new(v);

    public static bool operator ==(Param a, Param b) => a.Equals(b);
    public static bool operator !=(Param a, Param b) => !a.Equals(b);
    public bool Equals(Param other) => _isString == other._isString && (_isString ? _text == other._text : _num.Equals(other._num));
    public override bool Equals(object? obj) => obj is Param p && Equals(p);
    public override int GetHashCode() => _isString ? (_text?.GetHashCode() ?? 0) : _num.GetHashCode();
    public override string ToString() => ToJsString();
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

public sealed class VertexRef
{
    public Vec3 P { get; set; }
}

/// <summary>Union: base plane, feature, or face (with optional kept x direction).</summary>
public sealed class PlaneRef
{
    public string Kind { get; set; } = "base"; // "base" | "feature" | "face"
    public BasePlane Plane { get; set; }
    public string? Id { get; set; }
    public FaceRef? Face { get; set; }
    public Vec3? X { get; set; }

    public static PlaneRef OfBase(BasePlane plane) => new() { Kind = "base", Plane = plane };
    public static PlaneRef OfFeature(string id) => new() { Kind = "feature", Id = id };
    public static PlaneRef OfFace(FaceRef face, Vec3? x = null) => new() { Kind = "face", Face = face, X = x };
}

/// <summary>Union: base axis, edge, face, or sketch line.</summary>
public sealed class AxisRef
{
    public string Kind { get; set; } = "base"; // "base" | "edge" | "face" | "sketchLine"
    public string Axis { get; set; } = "x"; // "x" | "y" | "z"
    public EdgeRef? Edge { get; set; }
    public FaceRef? Face { get; set; }
    public string? Sketch { get; set; }
    public string? Entity { get; set; }

    public static AxisRef OfBase(string axis) => new() { Kind = "base", Axis = axis };
    public static AxisRef OfEdge(EdgeRef edge) => new() { Kind = "edge", Edge = edge };
    public static AxisRef OfFace(FaceRef face) => new() { Kind = "face", Face = face };
    public static AxisRef OfSketchLine(string sketch, string entity) => new() { Kind = "sketchLine", Sketch = sketch, Entity = entity };
}

/// <summary>Link from projected sketch geometry to the model.</summary>
public sealed class ExtRef
{
    public string Kind { get; set; } = "edge"; // "edge" | "vertex"
    public EdgeRef? Edge { get; set; }
    public List<EdgeRef>? Edges { get; set; }
    public Vec3 P { get; set; }

    public static ExtRef OfEdge(EdgeRef edge) => new() { Kind = "edge", Edge = edge };
    public static ExtRef OfVertex(List<EdgeRef> edges, Vec3 p) => new() { Kind = "vertex", Edges = edges, P = p };
}

// ---- Sketch ----

public abstract class SkEntity
{
    public string Id { get; set; } = "";
    public bool? Construction { get; set; }
    public ExtRef? Ext { get; set; }
    [JsonPropertyName("t")] public abstract string T { get; }
}

public sealed class SkPoint : SkEntity
{
    public double X { get; set; }
    public double Y { get; set; }
    public override string T => "point";
}

public sealed class SkLine : SkEntity
{
    public string A { get; set; } = "";
    public string B { get; set; } = "";
    public override string T => "line";
}

public sealed class SkCircle : SkEntity
{
    public string C { get; set; } = "";
    public double R { get; set; }
    public override string T => "circle";
}

/// <summary>Counter-clockwise arc around c from a to b.</summary>
public sealed class SkArc : SkEntity
{
    public string C { get; set; } = "";
    public string A { get; set; } = "";
    public string B { get; set; } = "";
    public override string T => "arc";
}

/// <summary>Smooth curve through its points (centripetal Catmull-Rom, exported as Beziers).</summary>
public sealed class SkSpline : SkEntity
{
    public List<string> Pts { get; set; } = new();
    public override string T => "spline";
}

/// <summary>A relation or a dimension (distinguished by its type).</summary>
public sealed class SkConstraint
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public List<string> Refs { get; set; } = new();
    /// <summary>Tangent circles: true when one lies inside the other.</summary>
    public bool? Internal { get; set; }
    // Dimension fields
    public Param? Value { get; set; }
    /// <summary>Reference (driven) dimensions report a value without constraining.</summary>
    public bool? Driven { get; set; }
    /// <summary>Label position in sketch coordinates.</summary>
    public Vec2? At { get; set; }
    /// <summary>Dimension name used in equations, e.g. D1.</summary>
    public string? Name { get; set; }
    /// <summary>Angle dimensions: which of the four angles between two lines is meant.</summary>
    public int? Sector { get; set; }

    public SkConstraint Clone() => new()
    {
        Id = Id, Type = Type, Refs = new List<string>(Refs), Internal = Internal, Value = Value, Driven = Driven, At = At, Name = Name, Sector = Sector,
    };
}

public static class ConstraintUtil
{
    public static readonly IReadOnlySet<string> DimensionTypes = new HashSet<string> { "distance", "hdistance", "vdistance", "radius", "diameter", "angle" };
    public static bool IsDimension(SkConstraint c) => DimensionTypes.Contains(c.Type);
    public static bool IsDimensionType(string type) => DimensionTypes.Contains(type);
}

// ---- Features ----

public abstract class Feature
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool? Suppressed { get; set; }
    public bool? Hidden { get; set; }
    [JsonPropertyName("type")] public abstract FeatureType Type { get; }
}

public sealed class SketchFeature : Feature
{
    public PlaneRef Plane { get; set; } = PlaneRef.OfBase(BasePlane.front);
    public List<SkEntity> Entities { get; set; } = new();
    public List<SkConstraint> Constraints { get; set; } = new();
    /// <summary>Plane frame resolved at the last rebuild (kept for display while editing).</summary>
    public Frame? Frame { get; set; }
    public override FeatureType Type => FeatureType.sketch;
}

public sealed class ExtrudeDir2
{
    public string End { get; set; } = "blind"; // "blind" | "throughAll"
    public Param Depth { get; set; }
}

public sealed class ThinOptions
{
    public Param Thickness { get; set; }
    /// <summary>one side (direction of the profile normal), the other side, or both.</summary>
    public string Side { get; set; } = "outside";
}

public sealed class ExtrudeFeature : Feature
{
    public string Sketch { get; set; } = "";
    public bool Cut { get; set; }
    public string End { get; set; } = "blind"; // blind | throughAll | midPlane
    public Param Depth { get; set; }
    public bool Flip { get; set; }
    public ExtrudeDir2? Dir2 { get; set; }
    public Param Draft { get; set; }
    public bool DraftOutward { get; set; }
    public ThinOptions? Thin { get; set; }
    /// <summary>Optional sample points (sketch coordinates) choosing which regions to use.</summary>
    public List<Vec2>? Contours { get; set; }
    public override FeatureType Type => FeatureType.extrude;
}

public sealed class RevolveFeature : Feature
{
    public string Sketch { get; set; } = "";
    public bool Cut { get; set; }
    /// <summary>null picks the sketch's first centerline.</summary>
    public AxisRef? Axis { get; set; }
    public string End { get; set; } = "blind"; // blind | midPlane
    public Param Angle { get; set; }
    public bool Flip { get; set; }
    public ThinOptions? Thin { get; set; }
    public List<Vec2>? Contours { get; set; }
    public override FeatureType Type => FeatureType.revolve;
}

public sealed class FilletFeature : Feature
{
    public List<EdgeRef> Edges { get; set; } = new();
    public List<FaceRef> Faces { get; set; } = new();
    public Param Radius { get; set; }
    public override FeatureType Type => FeatureType.fillet;
}

public sealed class ChamferFeature : Feature
{
    public List<EdgeRef> Edges { get; set; } = new();
    public List<FaceRef> Faces { get; set; } = new();
    public string Mode { get; set; } = "distance"; // distance | distanceAngle | twoDistance
    public Param Distance { get; set; }
    public Param Distance2 { get; set; }
    public Param Angle { get; set; }
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.chamfer;
}

public sealed class ShellFeature : Feature
{
    public List<FaceRef> Faces { get; set; } = new();
    public Param Thickness { get; set; }
    public bool Outward { get; set; }
    public override FeatureType Type => FeatureType.shell;
}

public sealed class HoleFeature : Feature
{
    /// <summary>Sketch whose points mark hole centres; the sketch plane sets the direction.</summary>
    public string Sketch { get; set; } = "";
    public string Kind { get; set; } = "simple"; // simple | counterbore | countersink
    public Param Diameter { get; set; }
    public string End { get; set; } = "throughAll"; // blind | throughAll
    public Param Depth { get; set; }
    public Param CbDiameter { get; set; }
    public Param CbDepth { get; set; }
    public Param CsDiameter { get; set; }
    public Param CsAngle { get; set; }
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.hole;
}

public sealed class PatternDir
{
    public AxisRef? Ref { get; set; }
    public Param Spacing { get; set; }
    public Param Count { get; set; }
    public bool Flip { get; set; }
    public PatternDir Clone() => new() { Ref = Ref, Spacing = Spacing, Count = Count, Flip = Flip };
}

public sealed class LinearPatternFeature : Feature
{
    public List<string> Seeds { get; set; } = new();
    public PatternDir Dir1 { get; set; } = new();
    public PatternDir? Dir2 { get; set; }
    public override FeatureType Type => FeatureType.linearPattern;
}

public sealed class CircularPatternFeature : Feature
{
    public List<string> Seeds { get; set; } = new();
    public AxisRef? Axis { get; set; }
    public Param Angle { get; set; }
    public Param Count { get; set; }
    public bool Equal { get; set; }
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.circularPattern;
}

public sealed class MirrorFeature : Feature
{
    /// <summary>Features to mirror; empty mirrors the whole body.</summary>
    public List<string> Seeds { get; set; } = new();
    public PlaneRef? Plane { get; set; }
    public override FeatureType Type => FeatureType.mirror;
}

public sealed class PlaneFeature : Feature
{
    public PlaneRef? Ref { get; set; }
    public Param Offset { get; set; }
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.plane;
}

public sealed class LoftFeature : Feature
{
    public List<string> Profiles { get; set; } = new();
    public bool Cut { get; set; }
    public bool Ruled { get; set; }
    public override FeatureType Type => FeatureType.loft;
}

public sealed class SweepFeature : Feature
{
    public string? Profile { get; set; }
    public string? Path { get; set; }
    public bool Cut { get; set; }
    public override FeatureType Type => FeatureType.sweep;
}

public sealed class DraftFeature : Feature
{
    public List<FaceRef> Faces { get; set; } = new();
    public PlaneRef? Neutral { get; set; }
    public Param Angle { get; set; }
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.draft;
}

public sealed class ImportFeature : Feature
{
    public string Format { get; set; } = "step"; // step | brep
    /// <summary>Key into PartDocument.blobs holding the file text.</summary>
    public string Blob { get; set; } = "";
    public string FileName { get; set; } = "";
    public override FeatureType Type => FeatureType.import;
}

// ---- Surfaces ----

public sealed class SurfaceDir2
{
    public Param Depth { get; set; }
}

public sealed class SurfaceExtrudeFeature : Feature
{
    public string Sketch { get; set; } = "";
    public string End { get; set; } = "blind"; // blind | midPlane
    public Param Depth { get; set; }
    public bool Flip { get; set; }
    /// <summary>Second direction (Blind), or null.</summary>
    public SurfaceDir2? Dir2 { get; set; }
    public override FeatureType Type => FeatureType.surfaceExtrude;
}

public sealed class SurfaceRevolveFeature : Feature
{
    public string Sketch { get; set; } = "";
    /// <summary>null picks the sketch's first centerline.</summary>
    public AxisRef? Axis { get; set; }
    public string End { get; set; } = "blind"; // blind | midPlane
    public Param Angle { get; set; }
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.surfaceRevolve;
}

public sealed class SurfaceSweepFeature : Feature
{
    public string? Profile { get; set; }
    public string? Path { get; set; }
    public override FeatureType Type => FeatureType.surfaceSweep;
}

public sealed class SurfaceLoftFeature : Feature
{
    public List<string> Profiles { get; set; } = new();
    public bool Ruled { get; set; }
    public override FeatureType Type => FeatureType.surfaceLoft;
}

/// <summary>A planar surface from the closed regions of a sketch, or from a closed loop of edges.</summary>
public sealed class SurfacePlanarFeature : Feature
{
    public string? Sketch { get; set; }
    public List<EdgeRef> Edges { get; set; } = new();
    public override FeatureType Type => FeatureType.surfacePlanar;
}

/// <summary>Offset copies of faces (of the solid or of surfaces); a distance of zero copies them.</summary>
public sealed class SurfaceOffsetFeature : Feature
{
    public List<FaceRef> Faces { get; set; } = new();
    public Param Distance { get; set; }
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.surfaceOffset;
}

/// <summary>A patch filling a closed boundary of edges.</summary>
public sealed class SurfaceFillFeature : Feature
{
    public List<EdgeRef> Edges { get; set; } = new();
    public override FeatureType Type => FeatureType.surfaceFill;
}

public sealed class TrimTool
{
    public string Kind { get; set; } = "sketch"; // sketch | plane | surface
    public string? Sketch { get; set; }
    public PlaneRef? Plane { get; set; }
    public FaceRef? Face { get; set; }
}

/// <summary>Trims surface bodies with a sketch, plane or another surface, keeping the pieces picked (or one side).</summary>
public sealed class SurfaceTrimFeature : Feature
{
    /// <summary>A face of each surface body to trim.</summary>
    public List<FaceRef> Faces { get; set; } = new();
    public TrimTool? Tool { get; set; }
    /// <summary>Points on the pieces to keep; empty keeps the side the tool's normal points to (flip: the other).</summary>
    public List<Vec3> Keep { get; set; } = new();
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.surfaceTrim;
}

/// <summary>Extends a surface past its boundary edges.</summary>
public sealed class SurfaceExtendFeature : Feature
{
    public List<EdgeRef> Edges { get; set; } = new();
    public Param Distance { get; set; }
    /// <summary>same: the surface carries on as it is; linear: tangent to it, straight.</summary>
    public string Mode { get; set; } = "same"; // same | linear
    public override FeatureType Type => FeatureType.surfaceExtend;
}

/// <summary>Sews surface bodies into one, and into a solid when they close a volume.</summary>
public sealed class SurfaceKnitFeature : Feature
{
    /// <summary>A face of each surface body to knit.</summary>
    public List<FaceRef> Faces { get; set; } = new();
    public Param Tolerance { get; set; }
    public bool Solid { get; set; }
    public override FeatureType Type => FeatureType.surfaceKnit;
}

/// <summary>Turns a surface body into a solid of a thickness: added to the solid body, or cut from it.</summary>
public sealed class ThickenFeature : Feature
{
    /// <summary>A face of the surface body to thicken.</summary>
    public List<FaceRef> Faces { get; set; } = new();
    public Param Thickness { get; set; }
    /// <summary>front: along the surface normal; back: against it; both: half each way.</summary>
    public string Side { get; set; } = "front"; // front | back | both
    public bool Cut { get; set; }
    public override FeatureType Type => FeatureType.thicken;
}

/// <summary>Cuts the solid body with a surface, removing the material on the side its normal points to (flip: the other).</summary>
public sealed class SurfaceCutFeature : Feature
{
    public FaceRef? Face { get; set; }
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.surfaceCut;
}

/// <summary>Removes faces from the solid, leaving a surface body (or patching the hole).</summary>
public sealed class DeleteFaceFeature : Feature
{
    public List<FaceRef> Faces { get; set; } = new();
    public string Mode { get; set; } = "delete"; // delete | patch
    public override FeatureType Type => FeatureType.deleteFace;
}

// ---- Sheet metal ----

/// <summary>The part's sheet metal parameters, kept on its first Base Flange.</summary>
public sealed class SheetMetalParams
{
    public Param Thickness { get; set; }
    /// <summary>Inner bend radius.</summary>
    public Param Radius { get; set; }
    public string Allowance { get; set; } = "kFactor"; // kFactor | bendAllowance | bendDeduction
    /// <summary>Position of the neutral fibre as a fraction of the thickness (0 to 1).</summary>
    public double KFactor { get; set; }
    /// <summary>Bend allowance or bend deduction, for those allowance types.</summary>
    public Param AllowanceValue { get; set; }
    public string Relief { get; set; } = "rectangular"; // rectangular | obround | none
    /// <summary>Relief width and extra depth as a multiple of the thickness.</summary>
    public double ReliefRatio { get; set; }
}

/// <summary>
/// Base Flange from a sketch: a closed profile makes a flat plate, an open
/// line/arc chain is thickened and extruded, with a bend at each sharp corner.
/// </summary>
public sealed class BaseFlangeFeature : Feature
{
    public string Sketch { get; set; } = "";
    public SheetMetalParams Sm { get; set; } = new();
    /// <summary>Thickness on the other side of the sketch.</summary>
    public bool Flip { get; set; }
    /// <summary>Thickness centred on the sketch.</summary>
    public bool Mid { get; set; }
    /// <summary>Open profiles: how far the profile is extruded.</summary>
    public Param Depth { get; set; }
    public string DepthEnd { get; set; } = "blind"; // blind | midPlane
    public bool DepthFlip { get; set; }
    public override FeatureType Type => FeatureType.baseFlange;
}

public sealed class EdgeFlangeFeature : Feature
{
    public List<EdgeRef> Edges { get; set; } = new();
    public Param Length { get; set; }
    public Param Angle { get; set; }
    /// <summary>What the length is measured from: outer or inner virtual sharp, or the end of the bend.</summary>
    public string LengthRef { get; set; } = "outer"; // outer | inner | tangent
    public string Position { get; set; } = "materialInside"; // materialInside | materialOutside | bendOutside
    /// <summary>Bend to the other side.</summary>
    public bool Flip { get; set; }
    /// <summary>Distances the flange stops short of each end of the edge (with bend reliefs).</summary>
    public Param Offset1 { get; set; }
    public Param Offset2 { get; set; }
    public override FeatureType Type => FeatureType.edgeFlange;
}

public sealed class SketchedBendFeature : Feature
{
    public string Sketch { get; set; } = "";
    public Param Angle { get; set; }
    public string Position { get; set; } = "centerline"; // centerline | materialInside | materialOutside | bendOutside
    /// <summary>Bend toward the other side of the face.</summary>
    public bool Flip { get; set; }
    /// <summary>Keep the other side of the line fixed.</summary>
    public bool FlipFixed { get; set; }
    public override FeatureType Type => FeatureType.sketchedBend;
}

public sealed class HemFeature : Feature
{
    public List<EdgeRef> Edges { get; set; } = new();
    public string Kind { get; set; } = "closed"; // closed | open
    public Param Length { get; set; }
    /// <summary>Open hems: the gap between the sheet and the hem.</summary>
    public Param Gap { get; set; }
    public string Position { get; set; } = "materialInside"; // materialInside | bendOutside
    public bool Flip { get; set; }
    public override FeatureType Type => FeatureType.hem;
}

// ---- Weldments ----

/// <summary>A line or arc of a sketch, used as the path of a structural member.</summary>
public sealed class SegmentRef
{
    public string Sketch { get; set; } = "";
    public string Entity { get; set; } = "";
}

/// <summary>Segments whose members are joined by the group's corner treatment.</summary>
public sealed class MemberGroup
{
    public List<SegmentRef> Segments { get; set; } = new();
}

public sealed class StructuralMemberFeature : Feature
{
    /// <summary>Profile library keys (see weldment-profiles.ts).</summary>
    public string Standard { get; set; } = "iso";
    public string Profile { get; set; } = "squareTube";
    public string Size { get; set; } = "40x40x3";
    public List<MemberGroup> Groups { get; set; } = new();
    /// <summary>Profile rotation about the member axis, degrees.</summary>
    public Param Rotation { get; set; }
    public bool Mirror { get; set; }
    /// <summary>Profile point placed on the sketch segment.</summary>
    public string Pierce { get; set; } = "centroid";
    /// <summary>Joints between members of one group.</summary>
    public string Corner { get; set; } = "miter"; // miter | butt1 | butt2
    /// <summary>Gap at joints within a group.</summary>
    public Param Gap { get; set; }
    /// <summary>Members of later groups are trimmed or extended to members of earlier groups.</summary>
    public bool TrimGroups { get; set; }
    /// <summary>Gap where a member is trimmed to a member of another group.</summary>
    public Param Gap2 { get; set; }
    public override FeatureType Type => FeatureType.structuralMember;
}

/// <summary>A member of a structural member feature: its feature and segment ("sketch/entity").</summary>
public sealed class MemberRef
{
    public string Feature { get; set; } = "";
    public string Member { get; set; } = "";
}

public sealed class TrimExtendFeature : Feature
{
    /// <summary>Members to trim or extend.</summary>
    public List<MemberRef> Members { get; set; } = new();
    /// <summary>Planar faces, or members, to trim to.</summary>
    public string Boundary { get; set; } = "faces"; // faces | members
    public List<FaceRef> Faces { get; set; } = new();
    public List<MemberRef> BoundaryMembers { get; set; } = new();
    /// <summary>Members that stop short of the boundary are extended to it.</summary>
    public bool AllowExtension { get; set; }
    /// <summary>Members trimmed to members follow their surface (coped) instead of a plane.</summary>
    public bool Coped { get; set; }
    public Param Gap { get; set; }
    public override FeatureType Type => FeatureType.trimExtend;
}

public sealed class EndCapFeature : Feature
{
    /// <summary>End faces of tube or pipe members.</summary>
    public List<FaceRef> Faces { get; set; } = new();
    public Param Thickness { get; set; }
    /// <summary>Distance the cap's edge is set in from the member's edge.</summary>
    public Param Offset { get; set; }
    /// <summary>Outward adds the cap past the end; inward fits it inside the tube.</summary>
    public bool Inward { get; set; }
    public override FeatureType Type => FeatureType.endCap;
}

public sealed class GussetFeature : Feature
{
    /// <summary>Two planar faces meeting at a corner.</summary>
    public List<FaceRef> Faces { get; set; } = new();
    public string Shape { get; set; } = "triangular"; // triangular | polygonal
    public Param D1 { get; set; }
    public Param D2 { get; set; }
    /// <summary>Polygonal: length of the straight edges at the ends of the legs.</summary>
    public Param D3 { get; set; }
    public Param Thickness { get; set; }
    /// <summary>Where the plate lies across its thickness.</summary>
    public string Location { get; set; } = "center"; // center | side1 | side2
    /// <summary>Corner clip for the weld at the inner corner (0 for none).</summary>
    public Param Chamfer { get; set; }
    public override FeatureType Type => FeatureType.gusset;
}

/// <summary>A solid fillet weld: a triangular bead along inside corner edges.</summary>
public sealed class WeldBeadFeature : Feature
{
    public List<EdgeRef> Edges { get; set; } = new();
    /// <summary>Leg length of the weld.</summary>
    public Param Size { get; set; }
    public override FeatureType Type => FeatureType.weldBead;
}

public sealed class Variable
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Expr { get; set; } = "";
    public Variable Clone() => new() { Id = Id, Name = Name, Expr = Expr };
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

public class PartDocument
{
    // First in the file for every document kind (an assembly's own fields are declared on its subclass).
    [JsonPropertyOrder(-1)] public string Format { get; set; } = "parametric-part";
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Part1";
    public UnitSystem Units { get; set; } = UnitSystem.MMGS;
    /// <summary>Decimal places shown for lengths.</summary>
    public int Decimals { get; set; } = 2;
    public MaterialRef? Material { get; set; }
    public string Color { get; set; } = "#b8c4d2";
    public List<Variable> Variables { get; set; } = new();
    public List<Feature> Features { get; set; } = new();
    /// <summary>Features at index >= rollback are rolled back (not built). null = none.</summary>
    public int? Rollback { get; set; }
    /// <summary>Large payloads (imported geometry) kept out of undo snapshots.</summary>
    public Dictionary<string, string> Blobs { get; set; } = new();
    /// <summary>2D drawing of the part (sheet with projected views), if created.</summary>
    public DrawingDoc? Drawing { get; set; }
    /// <summary>Machining: tools, setups and operations (see model/cam.ts), if any.</summary>
    public CamDoc? Cam { get; set; }
    /// <summary>Static stress analysis: fixtures, loads and mesh setting (see model/fea.ts), if any.</summary>
    public StaticStudy? Study { get; set; }
    public double NextId { get; set; } = 1;
    public double Created { get; set; }
    public double Modified { get; set; }
}

// ---- Drawings ----

public sealed class DrawingView
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "front"; // front | back | left | right | top | bottom | isometric
    /// <summary>Centre of the view on the sheet, in sheet millimetres (y down).</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public bool Hidden { get; set; }
    /// <summary>Show overall width and height dimensions.</summary>
    public bool Dims { get; set; }
    /// <summary>What the view shows (absent: 'model').</summary>
    public string? Type { get; set; } // model | projected | section | detail | auxiliary | flat
    public string? Parent { get; set; }
    public string? Side { get; set; } // left | right | above | below
    /// <summary>Section and auxiliary views: cutting line [x1, y1, x2, y2].</summary>
    public double[]? Line { get; set; }
    /// <summary>Detail views: the circle on the parent [cx, cy, r].</summary>
    public double[]? Circle { get; set; }
    public double? Scale { get; set; }
    public string? Label { get; set; }
    public bool? Tangent { get; set; }
    public bool? CenterMarks { get; set; }
    public string? Source { get; set; }

    public DrawingView Clone()
    {
        return new DrawingView
        {
            Id = Id, Kind = Kind, X = X, Y = Y, Hidden = Hidden, Dims = Dims, Type = Type, Parent = Parent, Side = Side,
            Line = Line is null ? null : (double[])Line.Clone(), Circle = Circle is null ? null : (double[])Circle.Clone(),
            Scale = Scale, Label = Label, Tangent = Tangent, CenterMarks = CenterMarks, Source = Source,
        };
    }
}

/// <summary>A reference to model geometry seen in a view: a named model edge.</summary>
public sealed class DrawingRef
{
    /// <summary>Model edge name; an assembly source prefixes the component path.</summary>
    public string Edge { get; set; } = "";
    /// <summary>The edge itself, its start or end point, or the centre of a circle or arc.</summary>
    public string At { get; set; } = "edge"; // edge | start | end | center
}

public abstract class DrawingAnnotation
{
    public string Id { get; set; } = "";
}

/// <summary>A dimension measured from model geometry in a view: it follows the model as it changes.</summary>
public sealed class DrawingDimension : DrawingAnnotation
{
    /// <summary>The view it belongs to (it moves with the view and is deleted with it).</summary>
    public string View { get; set; } = "";
    public string Kind { get; set; } = "horizontal"; // horizontal | vertical | aligned | radius | diameter | angle
    /// <summary>One or two references (a line, a circle, two points, two lines...).</summary>
    public List<DrawingRef> Refs { get; set; } = new();
    /// <summary>Where the value sits, in the view's coordinates (model millimetres, y down).</summary>
    public double[] At { get; set; } = new double[2];
    public int? Decimals { get; set; }
    /// <summary>Text before the value, e.g. "2X ".</summary>
    public string? Prefix { get; set; }
}

/// <summary>Text on the sheet, with an optional leader arrow.</summary>
public sealed class DrawingNote : DrawingAnnotation
{
    /// <summary>The view it belongs to, or null for the sheet.</summary>
    public string? View { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Text position: in the view's coordinates with a view, else in sheet millimetres.</summary>
    public double[] At { get; set; } = new double[2];
    /// <summary>Arrow tip of the leader (same coordinates as `at`).</summary>
    public double[]? Leader { get; set; }
    /// <summary>Text height in sheet millimetres (absent: 3.5).</summary>
    public double? Size { get; set; }
}

public sealed class DrawingCenterMark : DrawingAnnotation
{
    public string View { get; set; } = "";
    public DrawingRef Ref { get; set; } = new();
}

/// <summary>A centreline midway between two parallel edges (the sides of a cylinder or slot).</summary>
public sealed class DrawingCenterline : DrawingAnnotation
{
    public string View { get; set; } = "";
    public List<DrawingRef> Refs { get; set; } = new();
}

/// <summary>Size and kind of the hole whose circle is referenced, with a leader.</summary>
public sealed class DrawingHoleCallout : DrawingAnnotation
{
    public string View { get; set; } = "";
    public DrawingRef Ref { get; set; } = new();
    public double[] At { get; set; } = new double[2];
}

/// <summary>Item balloon: a circle with the item number and a leader to an edge of a component or member.</summary>
public sealed class DrawingBalloon : DrawingAnnotation
{
    public string View { get; set; } = "";
    public DrawingRef Ref { get; set; } = new();
    public double[] At { get; set; } = new double[2];
    /// <summary>Item number override (absent: the BOM row of the component the edge belongs to).</summary>
    public int? Item { get; set; }
    /// <summary>Where the leader meets a straight edge, as a fraction of it from its start.</summary>
    public double? T { get; set; }
}

/// <summary>Bill of materials table of a view's source (rows come from the source, so it follows the assembly).</summary>
public sealed class DrawingBom : DrawingAnnotation
{
    /// <summary>Top left corner on the sheet, in millimetres (with anchor 'bottomRight': its bottom right corner).</summary>
    public double[] At { get; set; } = new double[2];
    public string? Source { get; set; }
    public string? Anchor { get; set; } // "bottomRight"
}

/// <summary>Cut list table of a weldment part (rows from the part's structural members as built).</summary>
public sealed class DrawingCutList : DrawingAnnotation
{
    public double[] At { get; set; } = new double[2];
    public string? Anchor { get; set; } // "bottomRight"
}

public sealed class DrawingDoc
{
    public string Sheet { get; set; } = "A4"; // A4 | A3 | A2 | A1 | Letter | Tabloid | ANSI C | ANSI D
    public bool Landscape { get; set; }
    /// <summary>Model to paper scale, e.g. 0.5 for 1:2.</summary>
    public double Scale { get; set; } = 1;
    public List<DrawingView> Views { get; set; } = new();
    public string Title { get; set; } = "";
    public string DrawnBy { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Annotations: dimensions, notes, centre marks... (absent: none).</summary>
    public List<DrawingAnnotation>? Annotations { get; set; }
    /// <summary>Projection angle of projected views and of the title block's symbol (absent: third angle).</summary>
    public string? Projection { get; set; } // third | first
    /// <summary>The title block: 'full' adds the projection symbol, revision and sheet number.</summary>
    public string? TitleBlock { get; set; } // basic | full
    public string? Revision { get; set; }
}

public static class SheetSizes
{
    public static readonly IReadOnlySet<string> All = new HashSet<string> { "A4", "A3", "A2", "A1", "Letter", "Tabloid", "ANSI C", "ANSI D" };
}

public static class ViewKinds
{
    public static readonly IReadOnlySet<string> All = new HashSet<string> { "front", "back", "left", "right", "top", "bottom", "isometric" };
    public static readonly IReadOnlySet<string> Types = new HashSet<string> { "model", "projected", "section", "detail", "auxiliary", "flat" };
    public static readonly IReadOnlySet<string> Sides = new HashSet<string> { "left", "right", "above", "below" };
}
