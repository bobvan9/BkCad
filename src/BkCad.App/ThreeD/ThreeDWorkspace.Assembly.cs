// Assembly documents in the 3D workspace: the product tree in the left pane,
// per-component visibility, and opening a component as its own part with a
// way back to the assembly.

using System.Text;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Platform;
using BkCad.ThreeD.Render;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace
{
    private sealed record AssemblyReturn(
        PartDocument Doc, PartLocation? Location, AssemblyModel Model,
        HashSet<string> Hidden, HashSet<string> Expanded, string? SelectedId,
        CameraState Camera, bool Dirty);

    private AssemblyModel? _assembly;
    private readonly HashSet<string> _hiddenLeaves = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private AssemblyTreeControl? _tree;
    private AssemblyReturn? _returnAssembly;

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

    private bool VisibleLeaf(AssemblyNode leaf) => !_hiddenLeaves.Contains(leaf.Id);

    private void ResetAssemblyState(AssemblyModel? assembly)
    {
        _assembly = assembly;
        _hiddenLeaves.Clear();
        _expanded.Clear();
        if (assembly != null) _expanded.Add(assembly.Root.Id);
        _tree?.ResetSelection();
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
        var show = _activated && _panel == null && _ribbonTab == "assembly" && (_assembly != null || _returnAssembly != null);
        _tree.Visible = show;
        if (!show) return;
        if (_assembly != null)
            _tree.BindModel(_assembly, _hiddenLeaves, _expanded);
        else if (_returnAssembly != null)
            _tree.BindBack(_session.DocName, _returnAssembly.Doc.Name);
        var s = ChromeStyle.Scale(this);
        var cmPx = (int)Math.Ceiling(RibbonHeightCss * s);
        var statusPx = (int)Math.Ceiling(StatusH * s);
        var y = cmPx;
        var w = Math.Max(1, (int)Math.Round((_leftW - 1) * s));
        var h = Math.Max(1, ClientSize.Height - y - statusPx);
        _tree.SetBounds(0, y, w, h);
        _tree.BringToFront();
    }

    private async Task OpenComponentAsync(AssemblyNode node)
    {
        if (_panel != null || _assembly == null || node.IsAssembly || node.LocalShape == null) return;
        var sourceAssembly = _assembly;
        var sourceDoc = _session.Store.Doc;
        var name = node.Name;
        var shape = node.LocalShape;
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
        if (_closingPanel) return;
        if (!ReferenceEquals(_assembly, sourceAssembly) || !ReferenceEquals(_session.Store.Doc, sourceDoc)) return;

        var snapshot = new AssemblyReturn(
            sourceDoc, _location, sourceAssembly,
            new HashSet<string>(_hiddenLeaves, StringComparer.Ordinal),
            new HashSet<string>(_expanded, StringComparer.Ordinal),
            _tree?.SelectedId, _viewport.Camera.State(), _session.Dirty);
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
        });
        LoadPartDocument(doc, null);
        _returnAssembly = snapshot;
        SetRibbonTab("assembly");
        _session.Store.Dirty = true;
        LayoutTree();
        SyncChrome();
        AddToast("success", null, Loc.F("Opened {0} as a separate part.", name), null, null);
    }

    private void ReturnToAssembly()
    {
        if (_returnAssembly is not { } snap) return;
        _returnAssembly = null;
        ExitModes();
        _location = snap.Location;
        _assembly = snap.Model;
        _hiddenLeaves.Clear();
        foreach (var id in snap.Hidden) _hiddenLeaves.Add(id);
        _expanded.Clear();
        foreach (var id in snap.Expanded) _expanded.Add(id);
        _loading = true;
        try
        {
            _session.LoadDocument(snap.Doc);
        }
        finally
        {
            _loading = false;
        }
        _session.Assembly = _assembly;
        _session.AssemblyVisible = VisibleLeaf;
        _session.Selection.Clear();
        _session.FitPending = false;
        RebuildNow();
        var cam = _viewport.Camera;
        cam.StopAnimation();
        cam.SetState(snap.Camera);
        _session.Store.Dirty = snap.Dirty;
        _start?.HideCard();
        SetRibbonTab("assembly");
        LayoutTree();
        _tree?.SetSelection(snap.SelectedId);
        SyncChrome();
        Invalidate();
    }
}
