// Ported from reference/everything/src/cad/src/core/spatial.js (AGPL-3.0-only).
//
// Spatial index over model space entities, kept in sync with a Drawing's
// change events. Used for picking, window selection and snapping.
// Construction lines (xline, ray) are infinite and kept in a separate list.
//
// The reference uses an RBush R-tree; this port keeps the same queries over a
// dictionary and scans it, which is simpler and fast enough for typical
// drawings (queries are O(n) in the number of entities).

using BkCad.Core;

namespace BkCad.Geometry;

public sealed class SpatialIndex
{
    private static readonly string[] BoundsHeaderKeys =
        [nameof(Header.LinearFormat), nameof(Header.LinearPrecision), nameof(Header.AngularFormat), nameof(Header.AngularPrecision)];

    private readonly Drawing _drawing;
    private readonly Dictionary<int, double[]> _items = new();
    private readonly HashSet<int> _infinite = new();

    public SpatialIndex(Drawing drawing)
    {
        _drawing = drawing;
        Rebuild();
    }

    private static bool IsComplex(Entity e) =>
        e is TextEntity or MTextEntity or DimensionEntity or LeaderEntity or InsertEntity or PointEntity;

    /// <summary>Objects whose extents depend on text and dimension styles and unit formats.</summary>
    private static bool IsStyled(Entity e) =>
        e is TextEntity or MTextEntity or DimensionEntity or LeaderEntity or InsertEntity;

    private static double HeightOf(Entity e) => e switch
    {
        TextEntity t => t.H,
        MTextEntity m => m.H,
        LeaderEntity ld => ld.H,
        _ => 1,
    };

    /// <summary>Bounds of one entity, including text, dimensions and block references.</summary>
    public double[]? BoundsOf(Entity ent)
    {
        if (!IsComplex(ent))
        {
            var b = BkCad.Geometry.Bounds.EntityBounds(ent);
            if (b is { } bb)
            {
                var box = new double[] { bb.MinX, bb.MinY, bb.MaxX, bb.MaxY };
                if (ent is PolylineEntity { Width: > 0 }) return DrawnBounds(ent, box);
                return box;
            }
        }
        if (ent is PointEntity pt) return [pt.X, pt.Y, pt.X, pt.Y];
        return DrawnBounds(ent, null);
    }

    /// <summary>
    /// Bounds of the entity as drawn (text strokes, blocks, the band of a wide
    /// polyline), joined with `baseBox` when given.
    /// </summary>
    private double[]? DrawnBounds(Entity ent, double[]? baseBox)
    {
        var sink = new BoundsSink();
        var width = ent is PolylineEntity p ? p.Width : 0;
        var tol = baseBox != null
            ? Math.Max(Math.Max(baseBox[2] - baseBox[0], baseBox[3] - baseBox[1]), width) * 1e-4
            : Math.Max(HeightOf(ent) * 0.05, 1e-6);
        if (!(tol > 0)) tol = 1e-6;
        var ctx = EmitContext.Make(_drawing);
        ctx.Tol = tol;
        ctx.PointSize = 0;
        ctx.Patterns = false;
        ctx.Bounds = true;
        // Bounds must not depend on layer visibility, so resolve as if visible.
        ctx.IgnoreVisibility = true;
        try
        {
            Emit.EmitEntity(ent, sink, ctx);
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Drawn bounds for {ent.Type} #{ent.Id} failed", err);
            return baseBox;
        }
        var b = sink.Bounds;
        if (baseBox == null || b == null) return b ?? baseBox;
        return [Math.Min(b[0], baseBox[0]), Math.Min(b[1], baseBox[1]), Math.Max(b[2], baseBox[2]), Math.Max(b[3], baseBox[3])];
    }

    public void Rebuild()
    {
        _items.Clear();
        _infinite.Clear();
        foreach (var ent in _drawing.Entities) Item(ent);
    }

    private double[]? Item(Entity ent)
    {
        if (ent is XLineEntity or RayEntity)
        {
            _infinite.Add(ent.Id);
            return null;
        }
        var b = BoundsOf(ent);
        if (b == null) return null;
        _items[ent.Id] = b;
        return b;
    }

    /// <summary>Apply a Drawing change record.</summary>
    public void ApplyChange(ChangeInfo change)
    {
        // Bulk re-indexing beats item-by-item updates for very large edits.
        var styles = change.Tables && (change.TableNames.Contains("textStyles") || change.TableNames.Contains("dimStyles"));
        var units = change.Header && BoundsHeaderKeys.Any(change.HeaderKeys.Contains);
        var ids = new HashSet<int>(change.Ids);
        // Styles and unit formats only move text, dimensions and the blocks that may hold them.
        if (styles || units)
            foreach (var e in _drawing.Entities)
                if (IsStyled(e))
                    ids.Add(e.Id);
        if (ids.Count > Math.Max(5000, _items.Count / 4))
        {
            Rebuild();
            return;
        }
        // A redefined block moves only the references that use it (or a block nesting it).
        if (change.Blocks.Count > 0)
        {
            var affected = Display.BlocksUsing(_drawing, change.Blocks);
            foreach (var e in _drawing.Entities)
                if (e is InsertEntity ins && affected.Contains(ins.Name))
                    ids.Add(e.Id);
        }
        foreach (var id in ids)
        {
            _items.Remove(id);
            _infinite.Remove(id);
            var ent = _drawing.Get(id);
            if (ent != null) Item(ent);
        }
    }

    /// <summary>Ids whose bounds intersect the rectangle (plus all construction lines if includeInfinite).</summary>
    public List<int> Search(double minX, double minY, double maxX, double maxY, bool includeInfinite = true)
    {
        var output = new List<int>();
        foreach (var (id, b) in _items)
            if (b[0] <= maxX && b[2] >= minX && b[1] <= maxY && b[3] >= minY)
                output.Add(id);
        if (includeInfinite) output.AddRange(_infinite);
        return output;
    }

    /// <summary>Ids whose bounds lie fully inside the rectangle.</summary>
    public List<int> SearchInside(double minX, double minY, double maxX, double maxY)
    {
        var output = new List<int>();
        foreach (var (id, b) in _items)
            if (b[0] >= minX && b[2] <= maxX && b[1] >= minY && b[3] <= maxY)
                output.Add(id);
        return output;
    }

    public double[]? Bounds(int id) => _items.GetValueOrDefault(id);

    /// <summary>Extents of everything (finite entities only), or null when empty.</summary>
    public double[]? Extents(Func<int, bool>? filter = null)
    {
        double[]? output = null;
        foreach (var (id, b) in _items)
        {
            if (filter != null && !filter(id)) continue;
            if (output == null) output = [b[0], b[1], b[2], b[3]];
            else
            {
                if (b[0] < output[0]) output[0] = b[0];
                if (b[1] < output[1]) output[1] = b[1];
                if (b[2] > output[2]) output[2] = b[2];
                if (b[3] > output[3]) output[3] = b[3];
            }
        }
        return output;
    }
}
