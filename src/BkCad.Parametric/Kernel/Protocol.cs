// Ported from reference/everything/src/parametric/src/kernel/protocol.ts (AGPL-3.0-only).
// Messages exchanged between the parametric UI and the geometry kernel.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Kernel;

/// <summary>Features with every Param already evaluated to a number.</summary>
public sealed class BuildRequest
{
    public List<Feature> Features { get; set; } = new();
    /// <summary>Number of features to build (rollback position).</summary>
    public int UpTo { get; set; }
    /// <summary>Large payloads referenced by import features.</summary>
    public Dictionary<string, string> Blobs { get; set; } = new();
    /// <summary>Mesh quality: 0 coarse, 1 normal, 2 fine.</summary>
    public double Quality { get; set; }
    /// <summary>Features with a value whose expression could not be evaluated, with the message. They fail without building (their values stand at zero).</summary>
    public Dictionary<string, string>? Invalid { get; set; }
    /// <summary>Optional preview: build this feature on top of the result without caching.</summary>
    public Feature? Preview { get; set; }
}

public sealed class AxisInfo
{
    public Vec3 P { get; set; }
    public Vec3 D { get; set; }
}

public sealed class FaceInfo
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public Vec3 Center { get; set; }
    public double Area { get; set; }
    /// <summary>Planar faces: outward normal and a frame suitable for sketching.</summary>
    public Vec3? Normal { get; set; }
    public Frame? Frame { get; set; }
    /// <summary>Cylindrical/conical/spherical faces: axis and radius.</summary>
    public AxisInfo? Axis { get; set; }
    public double? Radius { get; set; }
    /// <summary>Feature that last named this face.</summary>
    public string Feature { get; set; } = "";
    /// <summary>The surface body the face is on (a surface feature's id); absent for faces of the solid.</summary>
    public string? Body { get; set; }
}

public sealed class EdgeInfo
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public Vec3 A { get; set; }
    public Vec3 B { get; set; }
    public Vec3 Mid { get; set; }
    public double Length { get; set; }
    public List<int> Faces { get; set; } = new();
    /// <summary>Line edges: direction. Circular edges: centre, axis and radius.</summary>
    public Vec3? Dir { get; set; }
    public Vec3? Center { get; set; }
    public Vec3? Axis { get; set; }
    public double? Radius { get; set; }
    /// <summary>The surface body the edge is on; absent for edges of the solid.</summary>
    public string? Body { get; set; }
}

public sealed class MeshData
{
    public float[] Positions { get; set; } = Array.Empty<float>();
    public float[] Normals { get; set; } = Array.Empty<float>();
    public uint[] Indices { get; set; } = Array.Empty<uint>();
    /// <summary>Face index of every vertex.</summary>
    public float[] VertexFace { get; set; } = Array.Empty<float>();
    /// <summary>Pairs of points, one segment per pair.</summary>
    public float[] EdgePositions { get; set; } = Array.Empty<float>();
    /// <summary>Edge index of every segment end point.</summary>
    public float[] EdgeIds { get; set; } = Array.Empty<float>();
    /// <summary>Unique topological vertices.</summary>
    public float[] Vertices { get; set; } = Array.Empty<float>();
}

public sealed class FeatureStatus
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Warning { get; set; }
    /// <summary>Not built: suppressed, or built on a suppressed feature.</summary>
    public bool? Suppressed { get; set; }
}

public sealed class BBox
{
    public Vec3 Min { get; set; }
    public Vec3 Max { get; set; }
}

public sealed class SketchLink
{
    public List<SkEntity> Entities { get; set; } = new();
    public List<string> Lost { get; set; } = new();
}

public sealed class SurfaceSplit
{
    public int Face { get; set; }
    public int Edge { get; set; }
}

public sealed class BuildResult
{
    public MeshData? Mesh { get; set; }
    /// <summary>The body's mesh is the one sent with the previous result (mesh is then null).</summary>
    public bool? MeshUnchanged { get; set; }
    public List<FaceInfo> Faces { get; set; } = new();
    public List<EdgeInfo> Edges { get; set; } = new();
    public List<FeatureStatus> Status { get; set; } = new();
    /// <summary>Resolved frames of sketches and reference planes.</summary>
    public Dictionary<string, Frame> Frames { get; set; } = new();
    public BBox? Bbox { get; set; }
    /// <summary>Sketches with geometry projected from the model, as built.</summary>
    public Dictionary<string, SketchLink>? Sketches { get; set; }
    /// <summary>Milliseconds spent building (excluding cached steps).</summary>
    public double Ms { get; set; }
    /// <summary>Preview tool body for the feature being edited.</summary>
    public MeshData? Preview { get; set; }
    /// <summary>"tool": draw over the body; "body": replaces the body while editing.</summary>
    public string? PreviewKind { get; set; }
    public string? PreviewError { get; set; }
    /// <summary>Non-fatal problem of the previewed feature (a cut that removes nothing...).</summary>
    public string? PreviewWarning { get; set; }
    /// <summary>Bytes of kernel memory the builder holds after the build.</summary>
    public long? Heap { get; set; }
    /// <summary>Set when there are surface bodies: their faces and edges follow the solid's from these indices.</summary>
    public SurfaceSplit? Surfaces { get; set; }
    /// <summary>Structural members as built (weldment parts only), for the cut list.</summary>
    public List<WeldMemberInfo>? Weldments { get; set; }
}

/// <summary>The flat pattern of a sheet metal part, and the solid showing it (placed on the part's base flange).</summary>
public sealed class FlatPatternResult
{
    public FlatPattern? Pattern { get; set; }
    public string? Error { get; set; }
    public MeshData? Mesh { get; set; }
}

public sealed class PrincipalProps
{
    public Vec3 Moments { get; set; }
    public Vec3[] Axes { get; set; } = new Vec3[3];
}

public sealed class MassProperties
{
    /// <summary>The body has closed solid volume. Without it (only surfaces) there is no mass, centre of mass or inertia to report: those values are zero.</summary>
    public bool Solid { get; set; }
    public double Volume { get; set; }
    public double Area { get; set; }
    public Vec3 Center { get; set; }
    /// <summary>Inertia tensor about the centre of mass (per unit density), row-major 3x3.</summary>
    public double[] Inertia { get; set; } = new double[9];
    public PrincipalProps Principal { get; set; } = new();
    /// <summary>Area of the surface bodies (not part of the solid's volume or area), when there are any.</summary>
    public double? SurfaceArea { get; set; }
}

/// <summary>A face, edge or vertex to measure from/to.</summary>
public sealed class MeasureTarget
{
    public string Kind { get; set; } = "vertex"; // face | edge | vertex
    public int Index { get; set; }
    public Vec3 P { get; set; }

    public static MeasureTarget Face(int index) => new() { Kind = "face", Index = index };
    public static MeasureTarget Edge(int index) => new() { Kind = "edge", Index = index };
    public static MeasureTarget Vertex(Vec3 p) => new() { Kind = "vertex", P = p };
}

public sealed class MeasureResult
{
    public double Distance { get; set; }
    public Vec3 P1 { get; set; }
    public Vec3 P2 { get; set; }
}

public sealed class ProjectionSection
{
    public Vec3 P { get; set; }
    public Vec3 N { get; set; }
}

public sealed class ProjectionRequest
{
    public string Id { get; set; } = "";
    /// <summary>Direction from the model toward the viewer.</summary>
    public Vec3 Dir { get; set; }
    /// <summary>Paper x axis in model space.</summary>
    public Vec3 X { get; set; }
    /// <summary>Whether to find the hidden lines too (default true).</summary>
    public bool? Hidden { get; set; }
    /// <summary>Whether to draw smooth (tangent) edges (default true).</summary>
    public bool? Smooth { get; set; }
    /// <summary>Section views: the body is cut by the plane through p with normal n, and only the part n points to ((x - p) . n &gt;= 0) is projected.</summary>
    public ProjectionSection? Section { get; set; }
    /// <summary>Features whose surface bodies are hidden: left out of the view.</summary>
    public List<string>? HideSurfaces { get; set; }
}

public class ProjectionResult
{
    public string Id { get; set; } = "";
    /// <summary>SVG path data in model millimetres, y pointing down.</summary>
    public List<string> Visible { get; set; } = new();
    public List<string> Hidden { get; set; } = new();
    /// <summary>[minX, minY, maxX, maxY] of the visible lines (y down).</summary>
    public double[]? Bounds { get; set; }
    /// <summary>Section views: outlines of the cut faces, polylines [x0, y0, x1, y1, ...] in the same coordinates.</summary>
    public List<double[]>? Cut { get; set; }
    /// <summary>Assembly section views: which component each cut outline belongs to (each is hatched its own way).</summary>
    public List<int>? CutGroups { get; set; }
}

/// <summary>A face's surface where the stress analysis can use it (a roller holds it along the true normal).</summary>
public sealed class FeaFaceSurface
{
    public string Kind { get; set; } = ""; // plane | sphere | revolution
    public Vec3 N { get; set; }
    public Vec3 C { get; set; }
    public Vec3 P { get; set; }
    public Vec3 D { get; set; }
    public bool Cylinder { get; set; }
}

/// <summary>The solid's boundary triangulated for the stress analysis mesher.</summary>
public sealed class FeaSurface
{
    public float[] Positions { get; set; } = Array.Empty<float>();
    public uint[] Indices { get; set; } = Array.Empty<uint>();
    /// <summary>Face of each triangle: an index into the build result's faces.</summary>
    public int[] TriFace { get; set; } = Array.Empty<int>();
    /// <summary>Exact volume of the solid (mm^3).</summary>
    public double Volume { get; set; }
    public string[] FaceNames { get; set; } = Array.Empty<string>();
    /// <summary>The surface of each face (by index, as triFace).</summary>
    public FeaFaceSurface?[] Surfaces { get; set; } = Array.Empty<FeaFaceSurface?>();
}

/// <summary>Structural member volumes after later cuts (see WeldVolumes in ModelBuilder).</summary>
public sealed class WeldVolumes
{
    public List<WeldVolumeEntry> Volumes { get; set; } = new();
    /// <summary>A later feature other than a cut changed the body: its change is not measured.</summary>
    public bool Approximate { get; set; }
}

public sealed class WeldVolumeEntry
{
    public string Feature { get; set; } = "";
    public string Member { get; set; } = "";
    public double Volume { get; set; }
}
