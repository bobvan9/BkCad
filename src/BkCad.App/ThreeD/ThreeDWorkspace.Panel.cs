// The PropertyManager side of the parametric workspace: the panel host in the
// left pane, the OK/Cancel corner over the viewport and the panel lifecycle
// (app.ts openPanel / closePanel / exitModes / preview rebuild).

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Render;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace
{
    private ThreeDPmControl _pm = null!;
    private PropertyPanel? _panel;
    private int _confirmHot;
    private int _confirmDown;
    private bool _closingPanel;

    internal DocStore Store => _session.Store;
    internal List<FaceInfo> Faces => _session.Faces;
    internal List<EdgeInfo> Edges => _session.Edges;
    internal BBox? BBox => _session.Bbox;
    internal MeshData? Mesh => _session.Mesh;
    internal bool MeshOnly => _session.MeshOnly;
    internal Selection Sel => _session.Selection;
    internal Vec3? LastPickPoint => _viewport.LastPoint;

    internal string CameraViewName() => _viewport.Camera.ViewName() ?? "";

    internal Renderer Renderer => _viewport.Renderer;

    internal MeasureResult Measure(MeasureTarget a, MeasureTarget b) => _session.Measure(a, b);

    internal MassProperties? GetMassProperties() => _session.MassProperties();

    internal void RefreshPanel()
    {
        if (_panel != null) ShowPmHost();
    }

    internal UnitContext UnitCtx() => new()
    {
        Units = _session.Store.Doc.Units,
        Decimals = _session.Store.Doc.Decimals,
    };

    private void WirePanelHooks()
    {
        _pm = new ThreeDPmControl { Visible = false, OnOkCancel = ok => ClosePanel(ok) };
        Controls.Add(_pm);
        _pm.BringToFront();
        _viewport.FilterOf = PickFilterNow;
        _viewport.ExtraHighlightsOf = ViewportExtraHighlights;
    }

    private PickFilter PickFilterNow()
    {
        if (_panel == null) return new PickFilter { Face = true, Edge = true, Vertex = true, Plane = true };
        var f = _panel.Filter();
        return new PickFilter
        {
            Face = f.Face || f.PlanarOnly,
            Edge = f.Edge,
            Vertex = f.Vertex,
            Plane = f.Plane,
            PlanarOnly = f.PlanarOnly,
        };
    }

    private List<SelItem>? PanelExtraHighlights()
    {
        if (_panel == null) return null;
        var output = new List<SelItem>();
        foreach (var b in _panel.Boxes)
        {
            foreach (var it in b.Items)
            {
                var r = it.Item != null && (it.Item.Kind == SelKinds.Face || it.Item.Kind == SelKinds.Edge)
                    ? SelItem.RemapItem(it.Item, _session.Faces, _session.Edges)
                    : it.Item;
                if (r != null) output.Add(r);
                if (it.Highlights != null) output.AddRange(it.Highlights());
            }
        }
        return output;
    }

    /// <summary>What the view highlights besides its own selection: the panel's referenced entities
    /// and the component picked in the assembly tree.</summary>
    private List<SelItem>? ViewportExtraHighlights()
    {
        var panel = PanelExtraHighlights();
        var tree = AssemblyHighlightItems();
        if (tree == null || tree.Count == 0) return panel;
        if (panel == null) return tree;
        panel.AddRange(tree);
        return panel;
    }

    // ---- panel lifecycle (app.ts openPanel / closePanel / exitModes) ----

    internal void RequestRebuild()
    {
        if (_closingPanel || _loading) return;
        RebuildNow();
    }

    internal void OpenPanel(PropertyPanel p)
    {
        if (_panel != null) ClosePanel(false);
        _panel = p;
        p.OnFilterChange = () => _viewport.RehoverSoon();
        _viewport.RehoverSoon();
        var fromPane = _pm.ContainsFocus;
        var fromBody = !fromPane && !_viewport.Focused && !_start.Focused;
        ShowPmHost();
        if (fromPane || fromBody) _pm.Focus();
        SetStatus(p.Title);
        _viewport.RefreshStates();
        RequestRebuild();
        _commands.NotifyChanged();
        Invalidate();
    }

    internal void ClosePanel(bool ok)
    {
        var p = _panel;
        if (p == null) return;
        var fromPane = _pm.ContainsFocus;
        var fromBody = !fromPane && !_viewport.Focused && !_start.Focused;
        if (ok)
        {
            if (!p.CheckFields()) return;
            bool done;
            _closingPanel = true;
            try
            {
                try { done = p.Ok(); }
                catch (Exception e) { p.SetMessage("error", ThreeDText.Error(e.Message)); return; }
            }
            finally { _closingPanel = false; }
            if (!done) return;
        }
        else
        {
            _closingPanel = true;
            try { p.Cancel(); }
            finally { _closingPanel = false; }
        }
        p.Dispose();
        _panel = null;
        _confirmHot = 0;
        _confirmDown = 0;
        _pm.Unmount();
        _viewport.RehoverSoon();
        if (ok) _session.Selection.Clear();
        ShowPmHost();
        if (fromPane || fromBody) FocusViewport();
        SetStatus(DefaultStatus());
        RequestRebuild();
        _viewport.RefreshStates();
        _commands.NotifyChanged();
        Invalidate();
    }

    internal void ExitModes()
    {
        if (_panel == null) return;
        var p = _panel;
        _panel = null;
        _confirmHot = 0;
        _confirmDown = 0;
        _closingPanel = true;
        try
        {
            p.Cancel();
            p.Dispose();
        }
        finally
        {
            _closingPanel = false;
        }
        _pm.Unmount();
    }

    internal void InsertFeature(Feature f)
    {
        _session.Store.Change(Loc.F("Add {0}", f.Name), doc =>
        {
            doc.Features.Add(f);
            if (doc.Material == null) doc.Material = Materials.DefaultImportMaterial();
        });
    }

    internal void RefreshViewOverlays() => _viewport.RefreshOverlays();

    internal void SetView(string name) => _viewport.SetView(name);

    // ---- the panel host in the left pane ----

    private void LayoutPm()
    {
        if (_pm == null) return;
        var show = _activated && _panel != null;
        _pm.Visible = show;
        if (!show) return;
        var s = ChromeStyle.Scale(this);
        var cmPx = (int)Math.Ceiling(RibbonHeightCss * s);
        var statusPx = (int)Math.Ceiling(StatusH * s);
        var y = cmPx;
        var w = Math.Max(1, (int)Math.Round((_leftW - 1) * s));
        var h = Math.Max(1, ClientSize.Height - y - statusPx);
        _pm.SetBounds(0, y, w, h);
        _pm.Relayout();
    }

    // ---- the OK / Cancel corner over the viewport ----

    private static RectangleF ConfirmOkRect(float w) => new(w - 10 - 40, 8, 40, 40);

    private static RectangleF ConfirmCancelRect(float w) => new(w - 10 - 40, 52, 40, 40);

    internal int HitConfirm(float x, float y)
    {
        if (_panel?.Confirm != true) return 0;
        var w = _viewport.ClientSize.Width / ChromeStyle.Scale(_viewport);
        if (ConfirmOkRect(w).Contains(x, y)) return 1;
        if (ConfirmCancelRect(w).Contains(x, y)) return 2;
        return 0;
    }

    private void PaintConfirmCorner(UiGraphics g, float w)
    {
        if (_panel?.Confirm != true) return;
        for (var slot = 1; slot <= 2; slot++)
        {
            var r = slot == 1 ? ConfirmOkRect(w) : ConfirmCancelRect(w);
            var bg = _confirmDown == slot ? ThreeDTheme.Color("--active")
                : _confirmHot == slot ? ThreeDTheme.Color("--hover")
                : ThreeDTheme.Color("--panel", 230);
            ChromeStyle.Fill(g, r, 5, bg);
            ChromeStyle.Stroke(g, r, 5, ThreeDTheme.Color("--border"));
            ChromeStyle.Icon(g, ThreeDIcon(slot == 1 ? "check" : "close"),
                new RectangleF(r.X + 9, r.Y + 9, 22, 22),
                ThreeDTheme.Color(slot == 1 ? "--success" : "--danger"));
        }
    }
}
