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

    private void WireAssemblyHooks()
    {
        _tree = new AssemblyTreeControl { Visible = false };
        _tree.VisibilityChanged += OnAssemblyVisibilityChanged;
        _tree.SelectionChanged += OnTreeSelectionChanged;
        _tree.ExpandedChanged += () => _commands?.NotifyChanged();
        _tree.OpenPart += node => _ = OpenComponentAsync(node);
        _tree.Back += ReturnToAssembly;
        Controls.Add(_tree);
    }

    private AssemblyNode? SelectedAssemblyNode()
    {
        if (_assembly == null || _tree?.SelectedId is not { } id) return null;
        return FindNode(_assembly.Root, id);
    }

    private void OnTreeSelectionChanged()
    {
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
        if (_assembly == null || SelectedAssemblyNode() is not { } node) return null;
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

    private void ResetAssemblyState(PartWindow win, AssemblyModel? assembly)
    {
        win.Assembly = assembly;
        win.HiddenLeaves.Clear();
        win.Expanded.Clear();
        if (assembly != null) win.Expanded.Add(assembly.Root.Id);
        win.TreeSelectedId = null;
        if (ReferenceEquals(win, _active)) _tree?.ResetSelection();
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
        var show = _activated && _panel == null && _ribbonTab == "assembly" && (_assembly != null || parent != null);
        _tree.Visible = show;
        if (!show) return;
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
        if (parent.Panel != null || parent.Assembly == null || node.IsAssembly || node.WorldShape is not { } shape) return;
        if (FindPartWindow(parent, node.Id) is { } existing)
        {
            SwitchTo(existing);
            return;
        }
        var sourceAssembly = parent.Assembly;
        var sourceDoc = parent.Session.Store.Doc;
        var name = node.Name;
        // The assembly's build already named and meshed this component as placed; the part
        // gets that same placed shape as its file, so a rebuild from the file matches it.
        var source = sourceDoc.Features.OfType<ImportFeature>().FirstOrDefault();
        var rotation = source?.Rotation;
        var offset = source?.Offset;
        var done = AddToast("info", null, Loc.F("Opening part {0}...", name), null, 0);
        string step;
        try
        {
            var bytes = await Task.Run(() => Occ.WriteStepShape(shape, name));
            step = Encoding.UTF8.GetString(bytes);
        }
        catch (Exception e)
        {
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
        });
        var seed = new ComponentSource(sourceAssembly, node.Id, rotation ?? Quat.Identity, offset ?? Vec3.Zero, parent.Session.Builder);
        LoadPartDocument(win, doc, null, component: seed);
        SetRibbonTab("assembly");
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
