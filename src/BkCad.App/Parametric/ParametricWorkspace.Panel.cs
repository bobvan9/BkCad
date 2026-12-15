// The PropertyManager side of the parametric workspace: the panel host in the
// left pane, the OK/Cancel corner over the viewport and the panel lifecycle
// (app.ts openPanel / closePanel / exitModes / preview rebuild).

using BkCad.App.Chrome;
using BkCad.Parametric;
using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.App.Parametric;

internal sealed partial class ParametricWorkspace
{
    private ParaPmControl _pm = null!;
    private PropertyPanel? _panel;
    private string? _pendingAfterSketch;
    private int _confirmHot;
    private int _confirmDown;
    private bool _syncingPanelExpressions;
    private bool _closingPanel;

    internal DocStore Store => _session.Store;
    internal List<FaceInfo> Faces => _session.Faces;
    internal List<EdgeInfo> Edges => _session.Edges;
    internal Dictionary<string, Frame> Frames => _session.Frames;
    internal BBox? BBox => _session.Bbox;
    internal Selection Sel => _session.Selection;
    internal Vec3? LastPickPoint => _viewport.LastPoint;

    internal string CameraViewName() => _viewport.Camera.ViewName() ?? "";

    internal UnitContext UnitCtx() => new()
    {
        Units = _session.Store.Doc.Units,
        Decimals = _session.Store.Doc.Decimals,
        Variables = Variables,
    };

    internal Dictionary<string, double> Variables() =>
        Expr.EvaluateVariables(_session.Store.Doc.Variables.Select(v => (v.Name, v.Expr)).ToList()).Values;

    private void WirePanelHooks()
    {
        _pm = new ParaPmControl { Visible = false, OnOkCancel = ok => ClosePanel(ok) };
        Controls.Add(_pm);
        _pm.BringToFront();
        _viewport.FilterOf = PickFilterNow;
        _viewport.ExtraHighlightsOf = PanelExtraHighlights;
        _viewport.BuildLimitOf = BuildLimit;
        _viewport.EditingFeatureOf = () => _panel?.EditingId;
    }

    internal List<FaceRef> SelectedFaceRefs()
    {
        var output = new List<FaceRef>();
        foreach (var s in _session.Selection.OfKind(SelKinds.Face))
            if (s.Index >= 0 && s.Index < _session.Faces.Count) output.Add(SelItem.FaceRefOf(_session.Faces[s.Index]));
        return output;
    }

    internal double TypicalSize()
    {
        var b = _session.Bbox;
        var d = b != null ? Math.Max(b.Max.X - b.Min.X, Math.Max(b.Max.Y - b.Min.Y, b.Max.Z - b.Min.Z)) : 50;
        var unit = _session.Store.UnitScale;
        var v = Math.Max(d / 4, 1);
        var mag = Math.Pow(10, Math.Floor(Math.Log10(v / unit)));
        return Js.Round(v / unit / mag) * mag * unit;
    }

    internal bool HasUsableSketch()
    {
        var first = _session.Selection.Items.FirstOrDefault();
        if (first != null && first.Kind == SelKinds.Feature && _session.Store.Feature(first.Id)?.Type == FeatureType.sketch) return true;
        var used = new HashSet<string>(_session.Store.Doc.Features.SelectMany(Features.ConsumedSketches));
        return _session.Store.Doc.Features.Take(_session.Store.BuiltCount)
            .Any(f => f is SketchFeature sk && !used.Contains(sk.Id) && sk.Entities.Count > 0);
    }

    internal int BuildLimit()
    {
        var n = _session.Store.BuiltCount;
        if (_panel?.EditingId != null) n = Math.Min(n, _session.Store.IndexOf(_panel.EditingId));
        return Math.Max(0, n);
    }

    private static bool IsCutPreview(Feature? f) => f switch
    {
        ExtrudeFeature e => e.Cut,
        RevolveFeature r => r.Cut,
        LoftFeature l => l.Cut,
        SweepFeature s => s.Cut,
        _ => false,
    };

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
            Feature = f.Feature,
            Sketch = f.Sketch,
            SketchLine = f.SketchLine,
            SketchPoint = f.SketchPoint,
            Axis = f.Axis,
            SketchSegment = f.SketchSegment,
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

    // ---- panel lifecycle (app.ts openPanel / closePanel / exitModes) ----

    private void SyncPanelExpressions()
    {
        if (_panel == null) return;
        _syncingPanelExpressions = true;
        try
        {
            var unlinked = _panel.SyncExpressions();
            if (unlinked != null)
            {
                ShowLeft("pm");
                if (unlinked.Count > 0)
                    AddToast("warning", "Some pending equations were replaced by their values", string.Join(", ", unlinked), null, 9000);
            }
        }
        finally
        {
            _syncingPanelExpressions = false;
        }
    }

    internal void RequestRebuild()
    {
        if (_syncingPanelExpressions || _closingPanel || _loading) return;
        RebuildNow();
    }

    internal void OpenPanel(PropertyPanel p)
    {
        if (_panel != null) ClosePanel(false);
        _panel = p;
        p.OnFilterChange = () => _viewport.RehoverSoon();
        _viewport.RehoverSoon();
        var fromPane = _pm.ContainsFocus || _treeFocused || _filterBox.Focused;
        var fromBody = !fromPane && !_viewport.Focused && !_start.Focused;
        ShowLeft("pm");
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
        var fromPane = _pm.ContainsFocus || _treeFocused || _filterBox.Focused;
        var fromBody = !fromPane && !_viewport.Focused && !_start.Focused;
        if (ok)
        {
            if (!p.CheckFields()) return;
            bool done;
            _closingPanel = true;
            try
            {
                try { done = p.Ok(); }
                catch (Exception e) { p.SetMessage("error", e.Message); return; }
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
        var id = p.FocusFeatureId;
        p.Dispose();
        _panel = null;
        _confirmHot = 0;
        _confirmDown = 0;
        _pm.Unmount();
        _viewport.RehoverSoon();
        if (ok) _session.Selection.Clear();
        ShowLeft("tree");
        if (fromPane || fromBody) FocusTreeFeature(id);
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

    private void FocusTreeFeature(string? id)
    {
        _treeFocused = true;
        _treeKeyFocus = true;
        _treeBarFocus = false;
        _ribbonTabFocused = false;
        if (id != null && _treeRows.Any(r => r.Key == id)) _treeFocusKey = id;
        if (!_treeRows.Any(r => r.Key == _treeFocusKey)) _treeFocusKey = "part";
        if (IsHandleCreated) Focus();
        InvalidateTree();
        Invalidate();
    }

    internal void EditFeature(string id)
    {
        var f = _session.Store.Feature(id);
        if (f == null) return;
        if (f.Type == FeatureType.sketch) return;
        var p = FeaturePanels.PanelFor(this, f, true);
        if (p != null) OpenPanel(p);
    }

    internal void InsertFeature(Feature f)
    {
        _session.Store.Change($"Add {f.Name}", doc =>
        {
            var at = doc.Rollback == null ? doc.Features.Count : doc.Rollback.Value;
            doc.Features.Insert(Math.Clamp(at, 0, doc.Features.Count), f);
            if (doc.Rollback != null) doc.Rollback = at + 1;
        });
    }

    internal void ReplaceFeature(Feature f)
    {
        _session.Store.Change($"Edit {f.Name}", doc =>
        {
            var i = doc.Features.FindIndex(x => x.Id == f.Id);
            if (i >= 0) doc.Features[i] = f;
        });
    }

    internal void RefreshViewOverlays() => _viewport.RefreshOverlays();

    internal void SetView(string name) => _viewport.SetView(name);

    // ---- the panel host in the left pane ----

    private void LayoutPm()
    {
        if (_pm == null) return;
        var show = _activated && _leftTab == "pm" && _panel != null;
        _pm.Visible = show;
        if (!show) return;
        var s = ChromeStyle.Scale(this);
        var cmPx = (int)Math.Ceiling(RibbonHeightCss * s);
        var tabsPx = (int)Math.Ceiling(TabsH * s);
        var statusPx = (int)Math.Ceiling(StatusH * s);
        var y = cmPx + tabsPx;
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

    private void PaintConfirmCorner(Graphics g, float w)
    {
        if (_panel?.Confirm != true) return;
        for (var slot = 1; slot <= 2; slot++)
        {
            var r = slot == 1 ? ConfirmOkRect(w) : ConfirmCancelRect(w);
            var bg = _confirmDown == slot ? ParametricTheme.Color("--active")
                : _confirmHot == slot ? ParametricTheme.Color("--hover")
                : ParametricTheme.Color("--panel", 230);
            ChromeStyle.Fill(g, r, 5, bg);
            ChromeStyle.Stroke(g, r, 5, ParametricTheme.Color("--border"));
            ChromeStyle.Icon(g, ParaIcon(slot == 1 ? "check" : "close"),
                new RectangleF(r.X + 9, r.Y + 9, 22, 22),
                ParametricTheme.Color(slot == 1 ? "--success" : "--danger"));
        }
    }
}
