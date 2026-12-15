// Ported from reference/everything/src/parametric/src/drawing/source.ts (AGPL-3.0-only).
// Where a drawing view's geometry comes from. Every view names a source (absent: 'part', the
// open part's body). An open assembly registers 'assembly' and 'assembly:exploded': the
// combined placed solids to project, their named edges (component id + '#' + the part's edge
// name, as the assembly's graphics area names them, so dimensions and balloons can refer to
// them) and the bill of materials. A sheet metal part registers 'flat', its flat pattern.

using BkCad.Parametric.Kernel;

namespace BkCad.Parametric.Drawing;

public sealed class BomRow
{
    public int Item { get; set; }
    /// <summary>Part number or name.</summary>
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Material { get; set; }
    public int Qty { get; set; }
    /// <summary>Edge names of this row's components start with one of these (a balloon's reference finds its row by them).</summary>
    public List<string> Prefixes { get; set; } = new();
}

public interface DrawingSource
{
    /// <summary>Changes whenever the geometry changes (projections are cached until it does).</summary>
    double Version();
    /// <summary>Bounding box of the geometry, null while there is none.</summary>
    BBox? Bbox();
    /// <summary>Hidden-line projections (each request's id comes back on its result).</summary>
    List<ProjectionResult> Project(List<ProjectionRequest> requests);
    /// <summary>Named model edges, in the same coordinates as the projections.</summary>
    List<EdgeInfo> Edges();
    /// <summary>Bill of materials rows (assemblies).</summary>
    List<BomRow>? Bom() => null;
}
