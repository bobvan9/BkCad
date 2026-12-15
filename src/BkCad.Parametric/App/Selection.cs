// Ported from reference/everything/src/parametric/src/app/selection.ts (AGPL-3.0-only).
// Selection and pre-selection (hover) of model entities, reference geometry,
// features and sketch entities.

using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.App;

public static class SelKinds
{
    public const string Face = "face";
    public const string Edge = "edge";
    public const string Vertex = "vertex";
    public const string Plane = "plane";
    public const string Origin = "origin";
    public const string Axis = "axis";
    public const string Feature = "feature";
    public const string Sk = "sk";
    public const string SkDim = "skdim";
    public const string SkRel = "skrel";
    /// <summary>A line or arc of a sketch picked in the 3D view (weldment member paths).</summary>
    public const string SkSeg = "skseg";
}

public sealed class SelItem
{
    public string Kind { get; set; } = SelKinds.Face;
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public Vec3 P { get; set; }
    /// <summary>Plane items: base plane or feature plane reference.</summary>
    public PlaneRef? Ref { get; set; }
    public string Axis { get; set; } = "";
    public string Id { get; set; } = "";
    public string Sketch { get; set; } = "";
    public string Entity { get; set; } = "";

    public static SelItem Face(int index, string name) => new() { Kind = SelKinds.Face, Index = index, Name = name };
    public static SelItem Edge(int index, string name) => new() { Kind = SelKinds.Edge, Index = index, Name = name };
    public static SelItem Vertex(Vec3 p) => new() { Kind = SelKinds.Vertex, P = p };
    public static SelItem Plane(PlaneRef planeRef) => new() { Kind = SelKinds.Plane, Ref = planeRef };
    public static SelItem Origin() => new() { Kind = SelKinds.Origin };
    public static SelItem AxisOf(string axis) => new() { Kind = SelKinds.Axis, Axis = axis };
    public static SelItem Feature(string id) => new() { Kind = SelKinds.Feature, Id = id };
    public static SelItem Sk(string id) => new() { Kind = SelKinds.Sk, Id = id };
    public static SelItem SkDim(string id) => new() { Kind = SelKinds.SkDim, Id = id };
    public static SelItem SkRel(string id) => new() { Kind = SelKinds.SkRel, Id = id };
    public static SelItem SkSeg(string sketch, string entity) => new() { Kind = SelKinds.SkSeg, Sketch = sketch, Entity = entity };

    public SelItem WithIndex(int index) => new() { Kind = Kind, Index = index, Name = Name };

    public static bool SameItem(SelItem a, SelItem b)
    {
        if (a.Kind != b.Kind) return false;
        switch (a.Kind)
        {
            case SelKinds.Face:
            case SelKinds.Edge:
                return a.Index == b.Index;
            case SelKinds.Vertex:
                return Math.Abs(a.P.X - b.P.X) + Math.Abs(a.P.Y - b.P.Y) + Math.Abs(a.P.Z - b.P.Z) < 1e-9;
            case SelKinds.Plane:
            {
                if (a.Ref == null || b.Ref == null) return a.Ref == null && b.Ref == null;
                var r = b.Ref;
                return a.Ref.Kind == r.Kind && (a.Ref.Kind == "base" ? a.Ref.Plane == r.Plane : a.Ref.Id == r.Id);
            }
            case SelKinds.Origin:
                return true;
            case SelKinds.Axis:
                return a.Axis == b.Axis;
            case SelKinds.SkSeg:
                return a.Sketch == b.Sketch && a.Entity == b.Entity;
            default:
                return a.Id == b.Id;
        }
    }

    public static FaceRef FaceRefOf(FaceInfo f) => new()
    {
        Name = f.Name,
        Sig = new FaceSig { Type = f.Type, C = f.Center, N = f.Normal, Area = f.Area },
    };

    /// <summary>A planar face as a plane reference, keeping the direction its frame's x axis comes from now.</summary>
    public static PlaneRef FacePlaneRef(FaceInfo f) => PlaneRef.OfFace(FaceRefOf(f), f.Normal is Vec3 n ? Planes.FaceFrameAxis(n) : null);

    public static EdgeRef EdgeRefOf(EdgeInfo e) => new()
    {
        Name = e.Name,
        Sig = new EdgeSig { Type = e.Type, M = e.Mid, Len = e.Length },
    };

    /// <summary>
    /// An item picked before a rebuild, on the rebuilt part: faces and edges are
    /// found again by name; a vertex stays only while an edge still ends there.
    /// Returns the same object when nothing changed and null when it vanished.
    /// </summary>
    public static SelItem? RemapItem(SelItem it, List<FaceInfo> faces, List<EdgeInfo> edges)
    {
        if (it.Kind == SelKinds.Vertex)
        {
            // Every vertex of the solid ends an edge; one that moved or went is no longer there to select.
            // (Picked vertices come from single-precision mesh data, hence the relative tolerance.)
            var p = it.P;
            var tol = 1e-5 * (1 + Math.Abs(p.X) + Math.Abs(p.Y) + Math.Abs(p.Z));
            return edges.Any(e => Math.Abs(e.A.X - p.X) + Math.Abs(e.A.Y - p.Y) + Math.Abs(e.A.Z - p.Z) < tol
                || Math.Abs(e.B.X - p.X) + Math.Abs(e.B.Y - p.Y) + Math.Abs(e.B.Z - p.Z) < tol) ? it : null;
        }
        if (it.Kind == SelKinds.Face)
        {
            if (it.Index >= 0 && it.Index < faces.Count && faces[it.Index].Name == it.Name) return it;
            var i = faces.FindIndex(f => f.Name == it.Name);
            return i >= 0 ? it.WithIndex(i) : null;
        }
        if (it.Kind == SelKinds.Edge)
        {
            if (it.Index >= 0 && it.Index < edges.Count && edges[it.Index].Name == it.Name) return it;
            var i = edges.FindIndex(e => e.Name == it.Name);
            return i >= 0 ? it.WithIndex(i) : null;
        }
        return it;
    }
}

public sealed class Selection
{
    public List<SelItem> Items { get; private set; } = new();
    public SelItem? Hover { get; private set; }
    private readonly List<Action<bool>> listeners = new();

    /// <summary>Listeners learn whether only the pre-selection (hover) changed.</summary>
    public Action On(Action<bool> fn)
    {
        listeners.Add(fn);
        return () => listeners.Remove(fn);
    }

    private void Emit(bool hoverOnly = false)
    {
        foreach (var fn in listeners.ToList()) fn(hoverOnly);
    }

    public bool Has(SelItem it) => Items.Any(x => SelItem.SameItem(x, it));

    public void Set(List<SelItem> items)
    {
        Items = new List<SelItem>(items);
        Emit();
    }

    public void Add(SelItem it)
    {
        if (!Has(it))
        {
            Items.Add(it);
            Emit();
        }
    }

    public void Remove(SelItem it)
    {
        var n = Items.Count;
        Items = Items.Where(x => !SelItem.SameItem(x, it)).ToList();
        if (Items.Count != n) Emit();
    }

    public void Toggle(SelItem it)
    {
        if (Has(it)) Remove(it);
        else Add(it);
    }

    public void Clear()
    {
        if (Items.Count == 0) return;
        Items = new List<SelItem>();
        Emit();
    }

    public void SetHover(SelItem? it)
    {
        var same = (it == null && Hover == null) || (it != null && Hover != null && SelItem.SameItem(it, Hover));
        if (same) return;
        Hover = it;
        Emit(true);
    }

    public List<SelItem> OfKind(string kind) => Items.Where(x => x.Kind == kind).ToList();

    /// <summary>After a rebuild: re-map faces/edges by name, dropping items (and vertices) that vanished.</summary>
    public void Revalidate(List<FaceInfo> faces, List<EdgeInfo> edges)
    {
        var changed = false;
        SelItem? Remap(SelItem it)
        {
            var r = SelItem.RemapItem(it, faces, edges);
            if (!ReferenceEquals(r, it)) changed = true;
            return r;
        }
        Items = Items.Select(Remap).Where(x => x != null).Select(x => x!).ToList();
        if (Hover != null) Hover = Remap(Hover);
        if (changed) Emit();
    }
}
