// Assembly documents in the 3D workspace: the product tree in the left pane,
// per-component visibility, and opening a component as its own part window.

using System.Text;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Platform;
using BkCad.ThreeD.Render;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace
{
    private AssemblyTreeControl? _tree;
    private bool _syncingTreeSelection;
    /// <summary>Set while the tree selection follows a viewport pick: the row shows selected but the
    /// view keeps only the picked face, without highlighting its component or ghosting the rest.</summary>
    private bool _treeHighlightMuted;

    private void WireAssemblyHooks()
    {
        _tree = new AssemblyTreeControl { Visible = false };
        _tree.VisibilityChanged += OnAssemblyVisibilityChanged;
        _tree.SelectionChanged += OnTreeSelectionChanged;
        _tree.ExpandedChanged += () => _commands?.NotifyChanged();
        _tree.OpenPart += node => _ = OpenComponentAsync(node);
        _tree.Back += ReturnToAssembly;
        _viewport.DimOthersOf = AssemblyDimOthers;
        Controls.Add(_tree);
    }

    private bool AssemblyDimOthers()
    {
        var items = AssemblyHighlightItems();
        return items is { Count: > 0 };
    }

    internal bool HasAssembly => _assembly != null;

    private AssemblyNode? SelectedAssemblyNode()
    {
        if (_assembly == null || _tree?.SelectedId is not { } id) return null;
        return FindNode(_assembly.Root, id);
    }

    /// <summary>The part or sub-assembly selected in the assembly tree, which Appearance colours on
    /// its own; null when nothing is selected, so Appearance colours the whole part.</summary>
    internal AssemblyNode? AppearanceTarget() =>
        _assembly == null ? null : SelectedAssemblyNode() is { HasAnyGeometry: true } node ? node : null;

    private void OnTreeSelectionChanged()
    {
        _treeHighlightMuted = _syncingTreeSelection;
        _commands?.NotifyChanged();
        if (_assembly != null) _viewport.RefreshStates();
    }

    private int _treeHighlightVersion = -1;
    private string? _treeHighlightId;
    private List<FaceInfo>? _treeHighlightFaces;
    private List<EdgeInfo>? _treeHighlightEdges;
    private List<SelItem> _treeHighlightItems = new();

    /// <summary>The faces and edges of the component selected in the assembly tree, so clicking a
    /// part there highlights it in the view. Cached per build and selection: hover refreshes ask for
    /// it on every mouse move.</summary>
    private List<SelItem>? AssemblyHighlightItems()
    {
        if (_treeHighlightMuted || _assembly == null || SelectedAssemblyNode() is not { } node) return null;
        var faces = _session.Faces;
        var edges = _session.Edges;
        if (_treeHighlightVersion == _session.BuildVersion && _treeHighlightId == node.Id &&
            ReferenceEquals(_treeHighlightFaces, faces) && ReferenceEquals(_treeHighlightEdges, edges))
            return _treeHighlightItems;
        _treeHighlightVersion = _session.BuildVersion;
        _treeHighlightId = node.Id;
        _treeHighlightFaces = faces;
        _treeHighlightEdges = edges;

        var ids = new List<string>();
        foreach (var leaf in node.LeafNodes())
            if (leaf.HasGeometry) ids.Add(leaf.Id);
        var items = new List<SelItem>();
        if (ids.Count > 0)
        {
            // Component faces are named "{feature}:{leafId}:f{k}" and an edge is named by the faces
            // it bounds, so a leaf's id in the middle of a name identifies both.
            bool OnLeaf(string name)
            {
                foreach (var id in ids)
                    if (name.Contains(":" + id + ":f", StringComparison.Ordinal)) return true;
                return false;
            }
            for (var i = 0; i < faces.Count; i++)
                if (OnLeaf(faces[i].Name)) items.Add(SelItem.Face(i, faces[i].Name));
            for (var i = 0; i < edges.Count; i++)
                if (OnLeaf(edges[i].Name)) items.Add(SelItem.Edge(i, edges[i].Name));
        }
        _treeHighlightItems = items;
        return items;
    }

    private static AssemblyNode? FindNode(AssemblyNode node, string id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
            if (FindNode(child, id) is { } hit) return hit;
        return null;
    }

    /// <summary>Marks in the tree the component the view picked (or clears the tree selection when
    /// the pick selected nothing), expanding and scrolling the component into view.</summary>
    private void SyncTreeFromViewport(SelItem? item, bool cleared)
    {
        if (_assembly == null) return;
        // The tree belongs to the assembly pane; in panels only the view's own selection
        // changes, and any component highlight left over from the tree steps aside.
        if (_tree != null && _panel == null && (_assembly != null || ParentWindow != null))
        {
            _syncingTreeSelection = true;
            try
            {
                if (cleared) _tree.ResetSelection();
                else if (AssemblyLeafOf(item) is { } leaf) _tree.SelectAndReveal(leaf);
                else _tree.ResetSelection();
            }
            finally
            {
                _syncingTreeSelection = false;
            }
        }
        // The tree selection follows the view here, so it only marks the row: the view keeps the
        // picked face instead of highlighting the whole component and ghosting the others.
        _treeHighlightMuted = true;
        _viewport.RefreshStates();
    }

    /// <summary>The assembly leaf that owns the picked face, edge or vertex.</summary>
    private AssemblyNode? AssemblyLeafOf(SelItem? item)
    {
        if (_assembly == null || item == null) return null;
        if (item.Kind == SelKinds.Face || item.Kind == SelKinds.Edge)
            return LeafNamedIn(_assembly, item.Name);
        if (item.Kind == SelKinds.Vertex) return LeafAtVertex(item.P);
        return null;
    }

    /// <summary>Assembly faces are named "{feature}:{leafId}:f{k}" and an edge carries the names of
    /// the faces it bounds, so the leaf id inside the name identifies the component.</summary>
    private static AssemblyNode? LeafNamedIn(AssemblyModel assembly, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var leaf in assembly.Leaves)
            if (name.Contains(":" + leaf.Id + ":f", StringComparison.Ordinal)) return leaf;
        return null;
    }

    private AssemblyNode? LeafAtVertex(Vec3 p)
    {
        if (_session.Edges is not { Count: > 0 } edges) return null;
        // Picked vertices come from the single-precision mesh; edges keep the kernel's doubles.
        var tol = 1e-6 * (1 + Math.Abs(p.X) + Math.Abs(p.Y) + Math.Abs(p.Z));
        static bool Near(Vec3 a, Vec3 b, double tol) =>
            Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z) <= tol;
        foreach (var e in edges)
        {
            if (!Near(e.A, p, tol) && !Near(e.B, p, tol)) continue;
            if (LeafNamedIn(_assembly!, e.Name) is { } leaf) return leaf;
        }
        return null;
    }

    private void ResetAssemblyState(PartWindow win, AssemblyModel? assembly)
    {
        win.Assembly = assembly;
        win.HiddenLeaves.Clear();
        win.Expanded.Clear();
        if (assembly != null) win.Expanded.Add(assembly.Root.Id);
        win.TreeSelectedId = null;
        win.TreeSelectionMuted = false;
        if (ReferenceEquals(win, _active))
        {
            _tree?.ResetSelection();
            _treeHighlightMuted = false;
        }
    }

    private void OnAssemblyVisibilityChanged()
    {
        if (_loading) return;
        _session.Selection.Clear();
        _session.FitPending = false;
        RebuildNow();
        _tree?.Invalidate();
    }

    private void LayoutTree()
    {
        if (_tree == null) return;
        var parent = ParentWindow;
        var show = _activated && _panel == null && (_assembly != null || parent != null);
        _tree.Visible = show;
        if (!show)
        {
            if (_assembly == null) _tree.ClearModel();
            return;
        }
        if (_assembly != null)
            _tree.BindModel(_assembly, _hiddenLeaves, _expanded);
        else if (parent != null)
            _tree.BindBack(_session.DocName, parent.Session.DocName);
        var s = ChromeStyle.Scale(this);
        var y = (int)Math.Ceiling((RibbonHeightCss + WindowBarHeightCss) * s);
        var statusPx = (int)Math.Ceiling(StatusH * s);
        var w = Math.Max(1, (int)Math.Round((_leftW - 1) * s));
        var h = Math.Max(1, ClientSize.Height - y - statusPx);
        _tree.SetBounds(0, y, w, h);
        _tree.BringToFront();
    }

    private async Task OpenComponentAsync(AssemblyNode node)
    {
        var parent = _active;
        if (parent.Panel != null || parent.Assembly == null || !node.HasAnyGeometry) return;
        if (FindPartWindow(parent, node.Id) is { } existing)
        {
            SwitchTo(existing);
            return;
        }
        if (node.PlacedShape() is not { } shape) return;
        var sourceAssembly = parent.Assembly;
        var sourceDoc = parent.Session.Store.Doc;
        var name = node.Name;
        // The assembly's build already named and meshed these components as placed; the part
        // gets that same placed shape as its file, so a rebuild from the file matches it.
        var leafIds = new List<string>();
        foreach (var leaf in node.LeafNodes())
            if (leaf.HasGeometry && leaf.WorldShape != null) leafIds.Add(leaf.Id);
        var source = sourceDoc.Features.OfType<ImportFeature>().FirstOrDefault();
        var rotation = source?.Rotation;
        var offset = source?.Offset;
        var scale = PartTransform.ScaleOf(source);
        var done = AddToast("info", null, Loc.F("Opening part {0}...", name), null, 0);
        string step;
        try
        {
            var bytes = await Task.Run(() => Occ.WriteStepShape(shape, name));
            step = Encoding.UTF8.GetString(bytes);
        }
        catch (OutOfMemoryException e)
        {
            AppLog.Error($"3D: not enough memory to open assembly part {name}.", e);
            RemoveToast(done);
            if (_windows.Contains(parent)) ShowOutOfMemory(name);
            return;
        }
        catch (Exception e)
        {
            AppLog.Error($"3D: could not load assembly part {name}.", e);
            RemoveToast(done);
            AddToast("error", "Could not open the part", e.Message);
            return;
        }
        RemoveToast(done);
        if (_closingPanel || !_windows.Contains(parent)) return;
        if (!ReferenceEquals(parent.Assembly, sourceAssembly) || !ReferenceEquals(parent.Session.Store.Doc, sourceDoc)) return;
        if (FindPartWindow(parent, node.Id) is { } again)
        {
            SwitchTo(again);
            return;
        }

        var win = CreateWindow();
        win.Parent = parent;
        win.ParentLeafId = node.Id;
        _windows.Add(win);
        _idleTabs.Track(win);
        SwitchTo(win);
        var baseName = Files.SafeName(name);
        var doc = Document.NewDocument(baseName.Length > 0 ? baseName : "Part1", ParseUnits(_settings.DefaultUnits));
        doc.Material = Materials.DefaultImportMaterial();
        var blobId = NewBlobId(doc);
        doc.Blobs[blobId] = step;
        doc.Features.Add(new ImportFeature
        {
            Id = Document.AllocateId(doc),
            Name = Features.DefaultName(doc, FeatureType.import),
            Format = "step",
            Blob = blobId,
            FileName = name + ".step",
            Rotation = rotation,
            Offset = offset,
            Scale = source?.Scale,
        });
        var seed = new ComponentSource(sourceAssembly, leafIds, rotation ?? Quat.Identity, offset ?? Vec3.Zero, scale, parent.Session.Builder);
        LoadPartDocument(win, doc, null, component: seed);
        win.Session.Store.Dirty = true;
        RefreshWindowBar();
        SyncChrome();
        AddToast("success", null, Loc.F("Opened {0} as a separate part.", name), null, null);
    }

    /// <summary>Back to the assembly window this part was opened from: it is still open as it was left.</summary>
    private void ReturnToAssembly()
    {
        if (ParentWindow is { } parent) SwitchTo(parent);
    }
}
