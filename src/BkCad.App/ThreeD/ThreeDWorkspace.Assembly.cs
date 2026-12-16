// Assembly documents in the 3D workspace: the product tree in the left pane,
// per-component visibility, and opening a component as its own part with a
// way back to the assembly.

using System.Text;
using BkCad.App.Chrome;
using BkCad.Editor;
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
        _tree.SelectionChanged += () => _commands?.NotifyChanged();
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
