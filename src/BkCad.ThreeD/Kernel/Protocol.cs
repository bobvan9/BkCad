// Ported from reference/everything/src/parametric/src/kernel/protocol.ts (AGPL-3.0-only).
// Messages exchanged between the parametric UI and the geometry kernel.

using BkCad.ThreeD.Model;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Kernel;

/// <summary>Features to build.</summary>
public sealed class BuildRequest
{
    public List<Feature> Features { get; set; } = new();
    /// <summary>Large payloads referenced by import features.</summary>
    public Dictionary<string, string> Blobs { get; set; } = new();
    /// <summary>Shapes already read for import blobs by the file check, reused by the build.</summary>
    public Dictionary<string, Sh>? Prepared { get; set; }
    /// <summary>Mesh quality: 0 coarse, 1 normal, 2 fine.</summary>
    public double Quality { get; set; }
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
    /// <summary>Feature that named this face.</summary>
    public string Feature { get; set; } = "";
    /// <summary>File-supplied sRGB color (RGBA, alpha 255) overriding the model color; null keeps the model color.</summary>
    public byte[]? Color { get; set; }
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
    /// <summary>Chord tolerance in model units the faces were tessellated with; 0 for an exact mesh.</summary>
    public double ChordTolerance { get; set; }
    /// <summary>
    /// Pull towards the viewer per edge id, in model units: the depth the edge overlay needs to
    /// stay visible over its own faces. Zero for a straight edge between planar faces, whose mesh
    /// is exact; otherwise <see cref="ChordTolerance"/>. Empty: every edge pulls by the chord tolerance.
    /// </summary>
    public float[] EdgePull { get; set; } = Array.Empty<float>();
}

public sealed class FeatureStatus
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Warning { get; set; }
}

public sealed class BBox
{
    public Vec3 Min { get; set; }
    public Vec3 Max { get; set; }
}

public sealed class BuildResult
{
    public AssemblyModel.DisplayPreview? DisplayOnly { get; init; }
    public MeshData? Mesh { get; set; }
    public List<FaceInfo> Faces { get; set; } = new();
    public List<EdgeInfo> Edges { get; set; } = new();
    public List<FeatureStatus> Status { get; set; } = new();
    public BBox? Bbox { get; set; }
    /// <summary>Milliseconds spent building (excluding cached steps).</summary>
    public double Ms { get; set; }
    /// <summary>The body is a fixed triangle mesh (an STL import), not a B-rep solid.</summary>
    public bool MeshOnly { get; set; }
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
