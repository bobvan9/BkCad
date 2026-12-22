// The Assembly Nodes pane of the 3D workspace: the STEP product tree with
// expand/collapse, visibility checkboxes and part/assembly icons, and the way
// back when a single component is opened as its own part.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD.Kernel;
using MenuItem = BkCad.App.Chrome.MenuItem;
using static BkCad.App.ThreeD.ThreeDWorkspace;

namespace BkCad.App.ThreeD;

internal sealed class AssemblyTreeControl : Control
{
    private const float HeaderH = 34f;
    private const float RowH = 28f;
    private const float ScrollW = 8f;
    private const float FooterH = 30f;

    private enum CheckState { Off, On, Mixed }
    private enum Part { None, Row, Chev, Check, Back, ExpandAll, CollapseAll }

    private sealed class Row
    {
        public AssemblyNode Node = null!;
        public int Depth;
        public int Index;
    }

    private struct RowGeom
    {
        public RectangleF RowRect;
        public RectangleF Chev;
        public RectangleF Check;
        public RectangleF Icon;
        public float TextX;
        public bool HasChev;
        public bool HasCheck;
    }

    private struct Hit
    {
        public Row? Row;
        public Part Part;
    }

    private readonly List<Row> _rows = new();
    private AssemblyModel? _model;
    private HashSet<string> _hidden = new();
    private HashSet<string> _expanded = new();
    private string? _selectedId;
    private string? _partName;
    private string? _backName;
    private float _scroll;
    private RectangleF _backRect;
    private int _hotRow = -1;
    private Part _hotPart = Part.None;
    private bool _backHot;
    private long _lastClickMs = -100000;
    private int _lastRowIndex = -1;
    private bool _thumbDrag;
    private float _dragStartY;
    private float _dragStartScroll;

    public event Action? VisibilityChanged;
    public event Action? SelectionChanged;
    public event Action? ExpandedChanged;
    public event Action<AssemblyNode>? OpenPart;
    public event Action? Back;

    public AssemblyTreeControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleName = Loc.T("Assembly Nodes");
    }

    public string? SelectedId => _selectedId;

    public AssemblyNode? SelectedNode()
    {
        if (_model == null || _selectedId == null) return null;
        return FindNode(_model.Root, _selectedId);
    }

    public bool HasCollapsed => _model != null && AnyCollapsed(_model.Root);

    public bool HasExpanded => _model != null && AnyExpanded(_model.Root);

    public void SetSelection(string? id)
    {
        if (_selectedId == id) return;
        _selectedId = id;
        Invalidate();
        SelectionChanged?.Invoke();
    }

    public void ResetSelection()
    {
        var had = _selectedId != null;
        _selectedId = null;
        _lastRowIndex = -1;
        Invalidate();
        if (had) SelectionChanged?.Invoke();
    }

    /// <summary>Highlights <paramref name="node"/> and brings it into view: expands any collapsed
    /// ancestors and scrolls the list so its row is visible.</summary>
    public void SelectAndReveal(AssemblyNode node)
    {
        if (_model == null || !Contains(_model.Root, node.Id)) return;
        var expandedChanged = false;
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
            if (parent.Children.Count > 0 && _expanded.Add(parent.Id)) expandedChanged = true;
        var changed = _selectedId != node.Id;
        _selectedId = node.Id;
        _lastRowIndex = -1;
        BuildRows();
        var index = _rows.FindIndex(r => r.Node.Id == node.Id);
        if (index >= 0)
        {
            var s = ChromeStyle.Scale(this);
            var h = Height / s;
            var view = Math.Max(0, ListBottom(h) - HeaderH);
            var top = index * RowH;
            if (top < _scroll) _scroll = top;
            else if (view > 0 && top + RowH > _scroll + view) _scroll = top + RowH - view;
            _scroll = Math.Clamp(_scroll, 0, MaxScroll(h));
        }
        Invalidate();
        if (changed) SelectionChanged?.Invoke();
        if (expandedChanged) ExpandedChanged?.Invoke();
    }

    public void BindModel(AssemblyModel model, HashSet<string> hidden, HashSet<string> expanded)
    {
        var prev = _selectedId;
        if (!ReferenceEquals(_model, model))
        {
            _selectedId = null;
            _scroll = 0;
            _hotRow = -1;
            _hotPart = Part.None;
        }
        _model = model;
        _hidden = hidden;
        _expanded = expanded;
        _partName = null;
        _backName = null;
        if (_selectedId != null && !Contains(model.Root, _selectedId)) _selectedId = null;
        Invalidate();
        if (prev != _selectedId) SelectionChanged?.Invoke();
    }

    public void BindBack(string partName, string? assemblyName)
    {
        var prev = _selectedId;
        if (_model != null || _partName != partName || _backName != assemblyName)
        {
            _scroll = 0;
            _hotRow = -1;
            _hotPart = Part.None;
            _model = null;
            _selectedId = null;
        }
        _partName = partName;
        _backName = assemblyName;
        Invalidate();
        if (prev != _selectedId) SelectionChanged?.Invoke();
    }

    /// <summary>Drops the bound model when its window closes so the tree does not keep it alive.</summary>
    public void ForgetModel(AssemblyModel? model)
    {
        if (model == null || !ReferenceEquals(_model, model)) return;
        ClearModel();
    }

    public void ClearModel()
    {
        if (_model == null && _partName == null && _backName == null && _selectedId == null) return;
        _rows.Clear();
        _model = null;
        _hidden = new HashSet<string>();
        _expanded = new HashSet<string>();
        _selectedId = null;
        _partName = null;
        _backName = null;
        _hotRow = -1;
        _hotPart = Part.None;
        _lastRowIndex = -1;
        _scroll = 0;
        Invalidate();
    }

    public void ShowAll()
    {
        if (_model == null) return;
        var changed = false;
        foreach (var leaf in _model.Leaves)
        {
            if (!leaf.HasGeometry) continue;
            if (_hidden.Remove(leaf.Id)) changed = true;
        }
        if (!changed) return;
        Invalidate();
        VisibilityChanged?.Invoke();
    }

    /// <summary>Hides every other component so only <paramref name="node"/> stays in the view.</summary>
    public void HideOthers(AssemblyNode node)
    {
        if (_model == null) return;
        var changed = false;
        foreach (var leaf in _model.Leaves)
        {
            if (!leaf.HasGeometry) continue;
            if (leaf.Id == node.Id)
            {
                if (_hidden.Remove(leaf.Id)) changed = true;
            }
            else if (_hidden.Add(leaf.Id)) changed = true;
        }
        if (!changed) return;
        Invalidate();
        VisibilityChanged?.Invoke();
    }

    /// <summary>Shows every other component again; <paramref name="node"/> keeps its own visibility.</summary>
    public void ShowOthers(AssemblyNode node)
    {
        if (_model == null) return;
        var changed = false;
        foreach (var leaf in _model.Leaves)
        {
            if (!leaf.HasGeometry || leaf.Id == node.Id) continue;
            if (_hidden.Remove(leaf.Id)) changed = true;
        }
        if (!changed) return;
        Invalidate();
        VisibilityChanged?.Invoke();
    }

    private bool CanHideOthers(AssemblyNode node)
    {
        if (_model == null) return false;
        foreach (var leaf in _model.Leaves)
        {
            if (!leaf.HasGeometry) continue;
            if (leaf.Id == node.Id ? _hidden.Contains(leaf.Id) : !_hidden.Contains(leaf.Id)) return true;
        }
        return false;
    }

    private bool CanShowOthers(AssemblyNode node)
    {
        if (_model == null) return false;
        foreach (var leaf in _model.Leaves)
            if (leaf.HasGeometry && leaf.Id != node.Id && _hidden.Contains(leaf.Id)) return true;
        return false;
    }

    public void ExpandAll()
    {
        if (_model == null) return;
        var changed = false;
        void Walk(AssemblyNode node)
        {
            if (node.Children.Count == 0) return;
            if (_expanded.Add(node.Id)) changed = true;
            foreach (var child in node.Children) Walk(child);
        }
        Walk(_model.Root);
        if (!changed) return;
        _lastRowIndex = -1;
        Invalidate();
        ExpandedChanged?.Invoke();
    }

    public void CollapseAll()
    {
        if (_model == null) return;
        var changed = _expanded.Count > 1 || (_expanded.Count == 1 && !_expanded.Contains(_model.Root.Id));
        _expanded.Clear();
        if (_model.Root.Children.Count > 0) _expanded.Add(_model.Root.Id);
        if (!changed) return;
        _lastRowIndex = -1;
        Invalidate();
        ExpandedChanged?.Invoke();
    }

    private static AssemblyNode? FindNode(AssemblyNode node, string id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
            if (FindNode(child, id) is { } hit) return hit;
        return null;
    }

    private bool AnyCollapsed(AssemblyNode node)
    {
        if (node.Children.Count == 0) return false;
        if (!_expanded.Contains(node.Id)) return true;
        foreach (var child in node.Children)
            if (AnyCollapsed(child)) return true;
        return false;
    }

    private bool AnyExpanded(AssemblyNode node)
    {
        foreach (var child in node.Children)
        {
            if (child.Children.Count == 0) continue;
            if (_expanded.Contains(child.Id) || AnyExpanded(child)) return true;
        }
        return false;
    }

    private bool HeaderEnabled(Part part) => part switch
    {
        Part.ExpandAll => HasCollapsed,
        Part.CollapseAll => HasExpanded,
        _ => false,
    };

    // The two header actions share the right side of the header; the title gives way.
    private static (RectangleF Expand, RectangleF Collapse) HeaderButtons(float w)
    {
        const float height = 22f;
        const float pad = 7f;
        const float gap = 4f;
        var font = ChromeStyle.Ui(11f);
        var expandW = Math.Max(22f, ChromeStyle.Measure("Expand All", font).Width + pad * 2);
        var collapseW = Math.Max(22f, ChromeStyle.Measure("Collapse All", font).Width + pad * 2);
        var y = (HeaderH - height) / 2f;
        var collapseX = w - 8f - collapseW;
        var expandX = collapseX - gap - expandW;
        return (new RectangleF(expandX, y, expandW, height), new RectangleF(collapseX, y, collapseW, height));
    }

    private Part HeaderButtonAt(PointF p, float w)
    {
        if (_model == null || p.Y < 0 || p.Y >= HeaderH) return Part.None;
        var (expand, collapse) = HeaderButtons(w);
        if (expand.Contains(p)) return Part.ExpandAll;
        if (collapse.Contains(p)) return Part.CollapseAll;
        return Part.None;
    }

    private static bool Contains(AssemblyNode node, string id)
    {
        if (node.Id == id) return true;
        foreach (var child in node.Children)
            if (Contains(child, id)) return true;
        return false;
    }

    // ---- tree logic ----

    private void BuildRows()
    {
        _rows.Clear();
        if (_model == null) return;
        AddRow(_model.Root, 0);

        void AddRow(AssemblyNode node, int depth)
        {
            _rows.Add(new Row { Node = node, Depth = depth, Index = _rows.Count });
            if (node.Children.Count == 0 || !_expanded.Contains(node.Id)) return;
            foreach (var child in node.Children) AddRow(child, depth + 1);
        }
    }

    private CheckState CheckStateOf(AssemblyNode node)
    {
        if (node.IsLeaf) return _hidden.Contains(node.Id) ? CheckState.Off : CheckState.On;
        var total = 0;
        var shown = 0;
        foreach (var leaf in node.LeafNodes())
        {
            if (!leaf.HasGeometry) continue;
            total++;
            if (!_hidden.Contains(leaf.Id)) shown++;
        }
        if (total == 0 || shown == total) return CheckState.On;
        return shown == 0 ? CheckState.Off : CheckState.Mixed;
    }

    private bool IsEffectivelyHidden(AssemblyNode node) =>
        node.IsLeaf ? _hidden.Contains(node.Id) : CheckStateOf(node) == CheckState.Off;

    public void ToggleVisible(AssemblyNode node)
    {
        if (node.IsLeaf)
        {
            if (!_hidden.Remove(node.Id)) _hidden.Add(node.Id);
        }
        else
        {
            var show = CheckStateOf(node) != CheckState.On;
            foreach (var leaf in node.LeafNodes())
            {
                if (!leaf.HasGeometry) continue;
                if (show) _hidden.Remove(leaf.Id);
                else _hidden.Add(leaf.Id);
            }
        }
        Invalidate();
        VisibilityChanged?.Invoke();
    }

    private void ToggleExpanded(AssemblyNode node)
    {
        if (node.Children.Count == 0) return;
        if (!_expanded.Remove(node.Id)) _expanded.Add(node.Id);
        Invalidate();
        ExpandedChanged?.Invoke();
    }

    /// <summary>Always notifies, even for the row already selected: clicking that row again is how a
    /// viewport pick (which mutes the component highlight) hands the highlight back to the tree.</summary>
    private void Select(AssemblyNode node)
    {
        _selectedId = node.Id;
        Invalidate();
        SelectionChanged?.Invoke();
    }

    // ---- layout helpers ----

    private static PointF CssPoint(Control c, Point loc)
    {
        var s = ChromeStyle.Scale(c);
        return new PointF(loc.X / s, loc.Y / s);
    }

    private float ListBottom(float h) => _model != null ? Math.Max(HeaderH, h - FooterH) : h;

    private float MaxScroll(float h)
    {
        var content = _rows.Count * RowH;
        var view = Math.Max(0, ListBottom(h) - HeaderH);
        return Math.Max(0, content - view);
    }

    private (RectangleF Track, RectangleF Thumb, float Max) ScrollMetrics(float w, float h)
    {
        var bottom = ListBottom(h);
        var track = new RectangleF(w - ScrollW - 2, HeaderH + 4, ScrollW, Math.Max(1, bottom - HeaderH - 8));
        var content = Math.Max(1, _rows.Count * RowH);
        var view = Math.Max(1, bottom - HeaderH);
        var max = Math.Max(0, content - view);
        var thumbH = Math.Min(track.Height, Math.Max(26, track.Height * Math.Min(1, view / content)));
        var usable = Math.Max(0, track.Height - thumbH);
        var y = track.Y + (max > 0 ? usable * (_scroll / max) : 0);
        return (track, new RectangleF(track.X, y, track.Width, thumbH), max);
    }

    private static RowGeom LayoutRow(Row row, float y, float w)
    {
        var geo = new RowGeom();
        geo.RowRect = new RectangleF(4, y + 1, Math.Max(0, w - 8), RowH - 2);
        var hasChildren = row.Node.Children.Count > 0;
        if (row.Depth == 0)
        {
            const float baseX = 8;
            geo.HasChev = hasChildren;
            geo.Chev = new RectangleF(baseX, y + (RowH - 16) / 2f, 16, 16);
            geo.Icon = new RectangleF(baseX + 18, y + (RowH - 16) / 2f, 16, 16);
            geo.TextX = baseX + 18 + 16 + 6;
        }
        else
        {
            var x = 8 + row.Depth * 14f;
            geo.HasChev = hasChildren;
            geo.HasCheck = true;
            geo.Chev = new RectangleF(x, y + (RowH - 16) / 2f, 16, 16);
            geo.Check = new RectangleF(x + 18, y + (RowH - 14) / 2f, 14, 14);
            geo.Icon = new RectangleF(x + 38, y + (RowH - 16) / 2f, 16, 16);
            geo.TextX = x + 38 + 16 + 6;
        }
        return geo;
    }

    private Hit HitTest(PointF p, float w, float h)
    {
        var none = new Hit { Row = null, Part = Part.None };
        if (p.Y < HeaderH || p.Y >= ListBottom(h) || _rows.Count == 0) return none;
        if (_scroll > MaxScroll(h)) _scroll = MaxScroll(h);
        var contentY = p.Y - HeaderH + _scroll;
        var index = (int)Math.Floor(contentY / RowH);
        if (index < 0 || index >= _rows.Count) return none;
        var row = _rows[index];
        var y = HeaderH + index * RowH - _scroll;
        var geo = LayoutRow(row, y, w);
        if (geo.HasCheck && RectangleF.Inflate(geo.Check, 3, 3).Contains(p)) return new Hit { Row = row, Part = Part.Check };
        if (geo.HasChev && RectangleF.Inflate(geo.Chev, 2, 2).Contains(p)) return new Hit { Row = row, Part = Part.Chev };
        if (geo.RowRect.Contains(p)) return new Hit { Row = row, Part = Part.Row };
        return none;
    }

    // ---- painting ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = Width / s;
        var h = Height / s;
        using (var bg = new SolidBrush(ThreeDTheme.Color("--panel"))) g.FillRectangle(bg, 0, 0, w, h);
        var titleRight = w - 24;
        if (_model != null)
        {
            var (expand, collapse) = HeaderButtons(w);
            titleRight = expand.Left - 6 - 12;
            DrawHeaderButton(g, expand, "Expand All", Part.ExpandAll);
            DrawHeaderButton(g, collapse, "Collapse All", Part.CollapseAll);
        }
        ChromeStyle.Text(g, "Assembly Nodes", ChromeStyle.Ui(13, bold: true), ThreeDTheme.Color("--text"),
            new RectangleF(12, 0, Math.Max(0, titleRight), HeaderH));
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
            g.DrawLine(pen, 0, HeaderH - 0.5f, w, HeaderH - 0.5f);
        if (_model == null && _partName != null)
        {
            PaintBack(g, w);
            return;
        }
        if (_model == null) return;
        BuildRows();
        var listBottom = ListBottom(h);
        var maxScroll = MaxScroll(h);
        if (_scroll > maxScroll) _scroll = maxScroll;
        if (_scroll < 0) _scroll = 0;
        var saved = g.Save();
        g.SetClip(new RectangleF(0, HeaderH, w, Math.Max(0, listBottom - HeaderH)), System.Drawing.Drawing2D.CombineMode.Intersect);
        for (var i = 0; i < _rows.Count; i++)
        {
            var y = HeaderH + i * RowH - _scroll;
            if (y + RowH <= HeaderH || y >= listBottom) continue;
            DrawRow(g, _rows[i], y, w);
        }
        g.Restore(saved);
        if (maxScroll > 0)
        {
            var (_, thumb, _) = ScrollMetrics(w, h);
            ChromeStyle.Fill(g, thumb, 3, ThreeDTheme.Color("--border-strong"));
        }
        PaintFooter(g, w, h);
    }

    private void DrawHeaderButton(UiGraphics g, RectangleF r, string label, Part part)
    {
        var enabled = HeaderEnabled(part);
        var hot = enabled && _hotPart == part;
        if (hot) ChromeStyle.Box(g, r, 4, ThreeDTheme.Color("--hover"), ThreeDTheme.Color("--border-strong"));
        else ChromeStyle.Box(g, r, 4, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border"));
        var color = !enabled ? ThreeDTheme.Color("--text-3")
            : hot ? ThreeDTheme.Color("--text")
            : ThreeDTheme.Color("--text-2");
        ChromeStyle.Text(g, label, ChromeStyle.Ui(11f), color, r, StringAlignment.Center, wrap: false, ellipsis: false);
    }

    private void PaintFooter(UiGraphics g, float w, float h)
    {
        if (_model == null) return;
        var top = h - FooterH;
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
            g.DrawLine(pen, 0, top + 0.5f, w, top + 0.5f);
        var parts = 0;
        var hidden = 0;
        foreach (var leaf in _model.Leaves)
        {
            if (!leaf.HasGeometry) continue;
            parts++;
            if (_hidden.Contains(leaf.Id)) hidden++;
        }
        var subs = CountSubassemblies(_model.Root);
        var line = parts == 1 ? Loc.F("{0} part", parts) : Loc.F("{0} parts", parts);
        line += " · " + (subs == 1 ? Loc.F("{0} subassembly", subs) : Loc.F("{0} subassemblies", subs));
        if (hidden > 0) line += " · " + Loc.F("{0} hidden", hidden);
        ChromeStyle.Text(g, line, ChromeStyle.Ui(11.5f), ThreeDTheme.Color("--text-2"),
            new RectangleF(12, top + 1, Math.Max(0, w - 24), FooterH - 1), StringAlignment.Near, wrap: false, ellipsis: true);
    }

    private static int CountSubassemblies(AssemblyNode node)
    {
        var n = 0;
        foreach (var child in node.Children)
            if (child.Children.Count > 0) n += 1 + CountSubassemblies(child);
        return n;
    }

    private void DrawRow(UiGraphics g, Row row, float y, float w)
    {
        var node = row.Node;
        var geo = LayoutRow(row, y, w);
        var hidden = IsEffectivelyHidden(node);
        var selected = _selectedId == node.Id;
        if (selected)
            ChromeStyle.Box(g, geo.RowRect, 4, ThreeDTheme.Color("--accent-weak"), ThreeDTheme.Color("--accent-border"));
        else if (_hotRow == row.Index && _hotPart == Part.Row)
            ChromeStyle.Fill(g, geo.RowRect, 4, ThreeDTheme.Color("--hover"));
        if (geo.HasChev)
        {
            if (_hotRow == row.Index && _hotPart == Part.Chev)
                ChromeStyle.Fill(g, RectangleF.Inflate(geo.Chev, -1, -1), 3, ThreeDTheme.Color("--hover"));
            ThreeDPmControl.PaintChevron(g, geo.Chev, !_expanded.Contains(node.Id));
        }
        if (geo.HasCheck) PaintCheckBox(g, geo.Check, CheckStateOf(node));
        var iconColor = hidden ? ThreeDTheme.Color("--text-3") : ThreeDTheme.Color("--accent");
        ChromeStyle.Icon(g, ThreeDIcon(node.IsAssembly ? "assembly" : "part"), geo.Icon, iconColor);
        var font = ChromeStyle.Ui(12.5f, bold: row.Depth == 0);
        var color = hidden ? ThreeDTheme.Color("--text-3")
            : row.Depth == 0 ? ThreeDTheme.Color("--accent")
            : ThreeDTheme.Color("--text");
        var textRight = MaxScroll(Height / ChromeStyle.Scale(this)) > 0 ? ScrollW + 4 : 0;
        var textRect = new RectangleF(geo.TextX, y, Math.Max(0, w - geo.TextX - 8 - textRight), RowH);
        ChromeStyle.Text(g, node.Name, font, color, textRect, StringAlignment.Near, wrap: false, ellipsis: true);
    }

    private static void PaintCheckBox(UiGraphics g, RectangleF box, CheckState state)
    {
        if (state != CheckState.Mixed)
        {
            ThreeDPmControl.PaintCheck(g, box, state == CheckState.On);
            return;
        }
        var accent = ThreeDTheme.Color("--accent");
        ChromeStyle.Box(g, box, 3, accent, accent);
        ChromeStyle.Icon(g, ThreeDIcon("minus"), RectangleF.Inflate(box, -2.5f, -2.5f), ThreeDTheme.Color("--accent-text"));
    }

    private void PaintBack(UiGraphics g, float w)
    {
        var left = 14f;
        var width = Math.Max(40f, w - left * 2);
        var bodyFont = ChromeStyle.Ui(12.5f);
        var message = Loc.F("Viewing part {0} on its own.", _partName ?? "");
        var textH = ThreeDPmControl.WrapHeight(g, message, bodyFont, width);
        var y = HeaderH + 16f;
        ChromeStyle.Text(g, message, bodyFont, ThreeDTheme.Color("--text"),
            new RectangleF(left, y, width, textH + 2), StringAlignment.Near, wrap: true, ellipsis: false);
        y += textH + 8;
        var btnFont = ChromeStyle.Ui(12.5f, bold: true);
        var btnW = Math.Min(width, 10 + 16 + 6 + ChromeStyle.Measure(g, "Back to Assembly", btnFont).Width + 14);
        _backRect = new RectangleF(left, y, btnW, 32);
        var hot = _backHot || _hotPart == Part.Back;
        ChromeStyle.Fill(g, _backRect, 5, ThreeDTheme.Color(hot ? "--active" : "--accent-weak"));
        ChromeStyle.Stroke(g, _backRect, 5, ThreeDTheme.Color("--accent-border"));
        ChromeStyle.Icon(g, ThreeDIcon("chevronLeft"), new RectangleF(_backRect.X + 10, _backRect.Y + 8, 16, 16),
            ThreeDTheme.Color("--accent"));
        var textX = _backRect.X + 10 + 16 + 6;
        ChromeStyle.Text(g, "Back to Assembly", btnFont, ThreeDTheme.Color("--accent"),
            new RectangleF(textX, _backRect.Y, Math.Max(0, _backRect.Right - textX - 8), _backRect.Height));
        y = _backRect.Bottom + 14;
        if (!string.IsNullOrEmpty(_backName))
        {
            ChromeStyle.Text(g, Loc.F("Assembly: {0}", _backName), ChromeStyle.Ui(11.5f), ThreeDTheme.Color("--text-3"),
                new RectangleF(left, y, width, 18), StringAlignment.Near, wrap: false, ellipsis: true);
        }
    }

    // ---- pointer input ----

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var p = CssPoint(this, e.Location);
        var s = ChromeStyle.Scale(this);
        var w = Width / s;
        var h = Height / s;
        if (_model == null && _partName != null)
        {
            if (e.Button == MouseButtons.Left && _backRect.Contains(p)) Back?.Invoke();
            return;
        }
        if (_model == null) return;
        if (e.Button == MouseButtons.Left)
        {
            var button = HeaderButtonAt(p, w);
            if (button != Part.None)
            {
                if (HeaderEnabled(button))
                {
                    if (button == Part.ExpandAll) ExpandAll();
                    else CollapseAll();
                }
                return;
            }
        }
        BuildRows();
        if (e.Button == MouseButtons.Left && TryScrollbarDown(p, w, h)) return;
        var hit = HitTest(p, w, h);
        if (hit.Row == null) return;
        if (e.Button == MouseButtons.Right)
        {
            Select(hit.Row.Node);
            ShowNodeMenu(hit.Row.Node, PointToScreen(e.Location));
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        var node = hit.Row.Node;
        switch (hit.Part)
        {
            case Part.Check:
                _lastRowIndex = -1;
                ToggleVisible(node);
                return;
            case Part.Chev:
                _lastRowIndex = -1;
                ToggleExpanded(node);
                return;
            case Part.Row:
                var now = Environment.TickCount64;
                var isDouble = _lastRowIndex == hit.Row.Index && now - _lastClickMs <= SystemInformation.DoubleClickTime;
                _lastRowIndex = hit.Row.Index;
                _lastClickMs = now;
                Select(node);
                if (!isDouble) return;
                _lastRowIndex = -1;
                if (node.IsLeaf && node.HasGeometry) OpenPart?.Invoke(node);
                else if (node.Children.Count > 0) ToggleExpanded(node);
                return;
        }
    }

    private bool TryScrollbarDown(PointF p, float w, float h)
    {
        if (MaxScroll(h) <= 0) return false;
        if (p.X < w - ScrollW - 2 || p.Y < HeaderH || p.Y >= ListBottom(h)) return false;
        var (track, thumb, max) = ScrollMetrics(w, h);
        if (p.Y < thumb.Top || p.Y > thumb.Bottom)
        {
            var usable = Math.Max(0, track.Height - thumb.Height);
            var frac = usable > 0 ? Math.Clamp((p.Y - track.Y - thumb.Height / 2f) / usable, 0, 1) : 0;
            _scroll = frac * max;
            Invalidate();
        }
        _dragStartScroll = _scroll;
        _dragStartY = p.Y;
        _thumbDrag = true;
        Capture = true;
        return true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = CssPoint(this, e.Location);
        var s = ChromeStyle.Scale(this);
        var w = Width / s;
        var h = Height / s;
        if (_thumbDrag)
        {
            BuildRows();
            var max = MaxScroll(h);
            var (track, thumb, _) = ScrollMetrics(w, h);
            var usable = Math.Max(0, track.Height - thumb.Height);
            if (usable > 0 && max > 0)
                _scroll = Math.Clamp(_dragStartScroll + (p.Y - _dragStartY) * (max / usable), 0, max);
            Invalidate();
            return;
        }
        if (_model == null && _partName != null)
        {
            var inside = _backRect.Contains(p);
            if (inside != _backHot)
            {
                _backHot = inside;
                Invalidate();
            }
            Cursor = inside ? Cursors.Hand : Cursors.Default;
            Tooltips.Hover(this, inside ? new TipSpec("Return to the assembly.") : null, PointToScreen(e.Location));
            return;
        }
        if (_model == null) return;
        var headerPart = HeaderButtonAt(p, w);
        if (headerPart != Part.None)
        {
            var enabled = HeaderEnabled(headerPart);
            var hotPart = enabled ? headerPart : Part.None;
            if (_hotRow != -1 || _hotPart != hotPart)
            {
                _hotRow = -1;
                _hotPart = hotPart;
                Invalidate();
            }
            Cursor = enabled ? Cursors.Hand : Cursors.Default;
            var headerTip = headerPart == Part.ExpandAll
                ? new TipSpec("Expand All", "Expand every subassembly in the tree.")
                : new TipSpec("Collapse All", "Collapse every subassembly in the tree.");
            Tooltips.Hover(this, headerTip, PointToScreen(e.Location));
            return;
        }
        BuildRows();
        var hit = HitTest(p, w, h);
        var part = hit.Part;
        var rowIdx = hit.Row?.Index ?? -1;
        if (rowIdx != _hotRow || part != _hotPart)
        {
            _hotRow = rowIdx;
            _hotPart = part;
            Invalidate();
        }
        Cursor = part is Part.Chev or Part.Check ? Cursors.Hand : Cursors.Default;
        TipSpec? tip = null;
        if (hit.Row != null)
        {
            var node = hit.Row.Node;
            if (part == Part.Check)
                tip = new TipSpec(node.IsLeaf ? "Show or hide this component" : "Show or hide the whole assembly");
            else if (part == Part.Chev)
                tip = new TipSpec(_expanded.Contains(node.Id) ? "Collapse" : "Expand");
            else if (part == Part.Row)
                tip = node.IsLeaf && node.HasGeometry
                    ? new TipSpec(node.Name, "Double-click to open this part on its own.")
                    : node.Children.Count > 0
                        ? new TipSpec(node.Name, "Double-click to expand or collapse.")
                        : new TipSpec(node.Name);
        }
        Tooltips.Hover(this, tip, PointToScreen(e.Location));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hotRow != -1 || _hotPart != Part.None || _backHot)
        {
            _hotRow = -1;
            _hotPart = Part.None;
            _backHot = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
        Tooltips.Hide();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_thumbDrag && e.Button == MouseButtons.Left)
        {
            _thumbDrag = false;
            Capture = false;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_model == null) return;
        BuildRows();
        var s = ChromeStyle.Scale(this);
        var max = MaxScroll(Height / s);
        if (max <= 0) return;
        _scroll = Math.Clamp(_scroll - Math.Sign(e.Delta) * RowH * 1.5f, 0, max);
        Invalidate();
    }

    private void ShowNodeMenu(AssemblyNode node, Point screen)
    {
        var items = new List<MenuItem>();
        if (node.HasAnyGeometry)
        {
            items.Add(new MenuItem
            {
                Label = "Open Part",
                Icon = MenuIcon.FromName(ThreeDIcon("part")),
                Action = () => OpenPart?.Invoke(node),
            });
            items.Add(new MenuItem { Separator = true });
        }
        if (node.IsLeaf)
        {
            var hidden = _hidden.Contains(node.Id);
            items.Add(new MenuItem
            {
                Label = hidden ? "Show" : "Hide",
                Icon = MenuIcon.FromName(ThreeDIcon(hidden ? "eye" : "eyeOff")),
                Action = () => ToggleVisible(node),
            });
            if (node.HasGeometry)
            {
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem
                {
                    Label = "Hide Others",
                    Icon = MenuIcon.FromName(ThreeDIcon("eyeOff")),
                    Disabled = !CanHideOthers(node),
                    Action = () => HideOthers(node),
                });
                items.Add(new MenuItem
                {
                    Label = "Show Others",
                    Icon = MenuIcon.FromName(ThreeDIcon("eye")),
                    Disabled = !CanShowOthers(node),
                    Action = () => ShowOthers(node),
                });
            }
        }
        else
        {
            var allShown = CheckStateOf(node) == CheckState.On;
            items.Add(new MenuItem
            {
                Label = allShown ? "Hide" : "Show",
                Icon = MenuIcon.FromName(ThreeDIcon(allShown ? "eyeOff" : "eye")),
                Action = () => ToggleVisible(node),
            });
            if (node.Children.Count > 0)
            {
                var expanded = _expanded.Contains(node.Id);
                items.Add(new MenuItem
                {
                    Label = expanded ? "Collapse" : "Expand",
                    Action = () => ToggleExpanded(node),
                });
            }
        }
        var form = FindForm();
        if (form == null) return;
        Tooltips.Hide();
        MenuPopup.ShowMenu(form, items, new Rectangle(screen.X, screen.Y, 0, 0), theme: ThreeDTheme.Ui());
    }
}
