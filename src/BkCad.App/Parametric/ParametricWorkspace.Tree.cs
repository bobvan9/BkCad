// FeatureManager design tree (app/tree.ts): part, material, default planes,
// origin and the feature history with absorbed sketches, filter, error
// badges, rename, context menus, keyboard navigation and the rollback bar.

using System.Diagnostics;
using BkCad.App.Chrome;
using BkCad.Parametric;
using BkCad.Parametric.App;
using BkCad.Parametric.Model;

namespace BkCad.App.Parametric;

internal sealed partial class ParametricWorkspace
{
    private sealed class ParaTreeRow
    {
        public string Key = "";
        public SelItem? Item;
        public string Label = "";
        public string Icon = "";
        public int Depth;
        public Feature? Feature;
        public bool Children;
        public bool Expanded;
        public string? Muted;
        public Action? Action;
        public bool Suppressed;
    }

    private List<ParaTreeRow> _treeRows = new();
    private int _treeBarIndex;
    private List<(RectangleF Rect, RectangleF Twisty, ParaTreeRow Row, bool Clipped)> _rowRects = new();
    private RectangleF _barLayoutRect = RectangleF.Empty;
    private string _treeHoverKey = "";
    private bool _barHot;
    private bool _barDrag;
    private readonly HashSet<string> _expanded = new();
    private string _filter = "";
    private bool _noMatchVisible;
    private string? _renamingId;
    private bool _renameInvalid;
    private bool _renameClosing;
    private RectangleF _renameRectCss;
    private string _treeFocusKey = "part";
    private string _treeAnchor = "";
    private bool _treeBarFocus;
    private bool _treeFocused;
    private bool _treeKeyFocus;
    private string _lastTreeClickKey = "";
    private long _lastTreeClickTick;
    private readonly TextBox _filterBox;
    private readonly TextBox _renameBox;

    private void InvalidateTree()
    {
        BuildTreeRows();
        Invalidate();
        if (_renamingId != null) PositionRenameBox();
    }

    private void BuildTreeRows()
    {
        _rowRects.Clear();
        var doc = _session.Store.Doc;
        var rows = new List<ParaTreeRow>
        {
            new() { Key = "part", Label = doc.Name, Icon = ParaIcon("part"), Depth = 0 },
        };
        // Weldments: the cut list, with the number of members built.
        if (doc.Features.Any(f => f.Type == FeatureType.structuralMember))
        {
            rows.Add(new ParaTreeRow
            {
                Key = "cutlist",
                Label = $"Cut list ({_session.Weldments.Count})",
                Icon = ParaIcon("cutList"),
                Depth = 1,
                Action = () => _commands.Run("cutList"),
            });
        }
        rows.Add(new ParaTreeRow
        {
            Key = "material",
            Label = doc.Material != null ? doc.Material.Name : "Material",
            Muted = doc.Material != null ? "" : " <not specified>",
            Icon = ParaIcon("material"),
            Depth = 1,
            Action = () => _commands.Run("material"),
        });
        foreach (var bp in new[] { BasePlane.front, BasePlane.top, BasePlane.right })
        {
            rows.Add(new ParaTreeRow
            {
                Key = "plane:" + bp,
                Item = SelItem.Plane(PlaneRef.OfBase(bp)),
                Label = Planes.BASE_PLANE_NAMES[bp],
                Icon = ParaIcon("plane"),
                Depth = 1,
            });
        }
        rows.Add(new ParaTreeRow
        {
            Key = "origin",
            Item = SelItem.Origin(),
            Label = "Origin",
            Icon = ParaIcon("origin"),
            Depth = 1,
        });
        var consumedBy = new Dictionary<string, string>();
        foreach (var f in doc.Features)
            foreach (var s in Features.ConsumedSketches(f))
                if (!consumedBy.ContainsKey(s)) consumedBy[s] = f.Id;
        foreach (var f in doc.Features)
        {
            if (f.Type == FeatureType.sketch && consumedBy.TryGetValue(f.Id, out var ownerId))
            {
                var owner = doc.Features.FirstOrDefault(x => x.Id == ownerId);
                // Show absorbed sketches only under their (later) owner.
                if (owner != null && doc.Features.IndexOf(owner) > doc.Features.IndexOf(f)) continue;
            }
            var kids = EarlierSketchesOf(f);
            var expanded = _expanded.Contains(f.Id);
            rows.Add(new ParaTreeRow
            {
                Key = f.Id,
                Item = SelItem.Feature(f.Id),
                Label = f.Name,
                Icon = ParaIcon(Features.FeatureIcon(f)),
                Depth = 1,
                Feature = f,
                Children = kids.Count > 0,
                Expanded = expanded,
            });
            // A filter also searches the sketches nested under collapsed features.
            if (expanded || _filter.Length > 0)
            {
                foreach (var k in kids)
                {
                    rows.Add(new ParaTreeRow
                    {
                        Key = k.Id,
                        Item = SelItem.Feature(k.Id),
                        Label = k.Name,
                        Icon = ParaIcon(Features.FeatureIcon(k)),
                        Depth = 2,
                        Feature = k,
                    });
                }
            }
        }
        if (_filter.Length > 0)
            rows = rows.Where(r => r.Depth == 0 || r.Label.ToLowerInvariant().Contains(_filter, StringComparison.Ordinal)).ToList();
        _treeRows = rows;
        // Rollback bar sits after the last built top-level feature.
        _treeBarIndex = _treeRows.Count;
        var built = _session.Store.BuiltCount;
        for (var i = 0; i < _treeRows.Count; i++)
        {
            var r = _treeRows[i];
            if (r.Feature != null && r.Depth == 1 && _session.Store.IndexOf(r.Feature.Id) >= built)
            {
                _treeBarIndex = i;
                break;
            }
        }
        _noMatchVisible = _filter.Length > 0 && _treeRows.Count <= 1;
        if (!_treeRows.Any(r => r.Key == _treeFocusKey)) _treeFocusKey = "part";
    }

    private void PaintTree(Graphics g, float innerW, float bodyH)
    {
        // Filter box.
        var filterRect = new RectangleF(8, 41, innerW - 16, 26);
        ChromeStyle.Box(g, filterRect, 5, ParametricTheme.Color("--panel-2"), ParametricTheme.Color("--border"));
        ChromeStyle.Icon(g, ParaIcon("search"), new RectangleF(17, 47, 14, 14), ParametricTheme.Color("--text-3"));

        var y = 73f;
        if (_noMatchVisible)
        {
            var text = "Nothing in the design tree matches the filter.";
            var h = (float)Math.Ceiling(WrapHeight(g, text, ChromeStyle.Ui(12), innerW - 16 - 22)) + 18 + 2;
            var box = new RectangleF(8, y, innerW - 16, h);
            ChromeStyle.Box(g, box, 5, ParametricTheme.Color("--accent-weak"), ParametricTheme.Color("--accent-border"));
            ChromeStyle.Text(g, text, ChromeStyle.Ui(12), ParametricTheme.Color("--text"),
                new RectangleF(box.X + 11, box.Y + 9, box.Width - 22, box.Height - 18), StringAlignment.Near, wrap: true, ellipsis: false);
            y += h + 4;
        }
        // .tree padding-top.
        y += 4;

        var built = _session.Store.BuiltCount;
        var labelFont = ChromeStyle.Ui(13);
        _rowRects.Clear();
        var barPlaced = false;
        void PlaceBar(ref float yy)
        {
            PaintRollbackBar(g, ref yy, innerW);
            barPlaced = true;
        }
        for (var i = 0; i < _treeRows.Count; i++)
        {
            if (!barPlaced && i == _treeBarIndex) PlaceBar(ref y);
            var row = _treeRows[i];
            var f = row.Feature;
            var index = f != null ? _session.Store.IndexOf(f.Id) : -1;
            var rect = new RectangleF(0, y, innerW, 24);
            var paddingLeft = 4 + row.Depth * 14;
            var x0 = 1 + paddingLeft;
            var twisty = new RectangleF(x0, y + 5, 14, 14);
            var hovered = _treeHoverKey == row.Key;
            var selected = row.Item != null && _session.Selection.Has(row.Item);
            if (hovered && !selected) ChromeStyle.Fill(g, rect, 0, ParametricTheme.Color("--hover"));
            if (selected)
            {
                ChromeStyle.Fill(g, rect, 0, ParametricTheme.Color("--accent-weak"));
                ChromeStyle.Stroke(g, new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1, rect.Height - 1), 0,
                    ParametricTheme.Color("--accent-border"), 1);
            }
            if (_treeFocused && _treeKeyFocus && !_treeBarFocus && row.Key == _treeFocusKey)
                ChromeStyle.Stroke(g, new RectangleF(1, y + 1, innerW - 2, 22), 0, ParametricTheme.Color("--focus"), 2);

            // Children: twisty, icon, then the label.
            if (row.Children)
                ChromeStyle.Icon(g, ParaIcon(row.Expanded ? "chevronDown" : "chevronRight"),
                    new RectangleF(x0 + 1, y + 6, 12, 12), ParametricTheme.Color("--text-3"));
            var status = f != null ? _session.FeatureStatus(f.Id) : null;
            var suppressed = f?.Suppressed == true || status?.Suppressed == true || row.Suppressed;
            var rolled = f != null && index >= built;
            var error = status != null && !status.Ok;
            var iconColor = error
                ? ParametricTheme.Color("--danger")
                : suppressed || rolled
                    ? ChromeStyle.Mixed(ParametricTheme.Color("--text"), ParametricTheme.Color("--panel"), 0.55f)
                    : ParametricTheme.Color("--text");
            ChromeStyle.Icon(g, row.Icon, new RectangleF(x0 + 19, y + 4, 16, 16), iconColor);

            var labelX = x0 + 40;
            var badge = error ? "error" : status?.Warning != null ? "warn" : null;
            if (badge != null)
            {
                ChromeStyle.Icon(g, ParaIcon(badge == "error" ? "error" : "warning"),
                    new RectangleF(innerW - 8 - 14, y + 5, 14, 14),
                    ParametricTheme.Color(badge == "error" ? "--danger" : "--warning"));
            }
            var labelRight = innerW - 8 - (badge != null ? 18 : 0);
            var clipped = false;
            if (_renamingId != null && _renamingId == row.Feature?.Id)
            {
                _renameRectCss = new RectangleF(labelX, y + 2, Math.Max(80, innerW - labelX - 8), 20);
                var rb = _renameRectCss;
                ChromeStyle.Box(g, rb, 2, ParametricTheme.Color("--panel"),
                    ParametricTheme.Color(_renameInvalid ? "--danger" : "--accent"));
            }
            else
            {
                var labelColor = error
                    ? ParametricTheme.Color("--danger")
                    : suppressed || rolled ? ParametricTheme.Color("--text-3") : ParametricTheme.Color("--text");
                var availW = Math.Max(0f, labelRight - labelX);
                if (!string.IsNullOrEmpty(row.Muted))
                {
                    var lw = ChromeStyle.Measure(g, row.Label, labelFont).Width;
                    var lwRect = Math.Min(lw + 1, availW);
                    ChromeStyle.Text(g, row.Label, labelFont, labelColor, new RectangleF(labelX, y, lwRect, 24), StringAlignment.Near, ellipsis: false);
                    if (availW - lwRect > 0)
                    {
                        var mutedColor = ParametricTheme.Color(hovered ? "--text-2" : "--text-3");
                        ChromeStyle.Text(g, row.Muted, labelFont, mutedColor,
                            new RectangleF(labelX + lwRect, y, availW - lwRect, 24), StringAlignment.Near, ellipsis: false);
                    }
                    clipped = lw > availW + 1;
                }
                else
                {
                    clipped = ChromeStyle.Measure(g, row.Label, labelFont).Width > availW + 1;
                    ChromeStyle.Text(g, row.Label, labelFont, labelColor, new RectangleF(labelX, y, availW, 24));
                }
            }
            _rowRects.Add((rect, twisty, row, clipped));
            y += 24;
        }
        if (!barPlaced) PlaceBar(ref y);
    }

    private void PaintRollbackBar(Graphics g, ref float y, float innerW)
    {
        _barLayoutRect = new RectangleF(6, y + 2, innerW - 12, 8);
        if (_barHot || _barDrag)
            ChromeStyle.Fill(g, new RectangleF(6, y + 4, innerW - 12, 4), 2, ParametricTheme.Color("--accent-hover"));
        else
            ChromeStyle.Fill(g, new RectangleF(6, y + 5, innerW - 12, 3), 2, ParametricTheme.Color("--accent"));
        if (_treeFocused && _treeKeyFocus && _treeBarFocus && !_barDrag)
            ChromeStyle.Stroke(g, new RectangleF(5, y + 1, innerW - 10, 10), 2, ParametricTheme.Color("--focus"), 2);
        y += 12;
    }

    // ---- pointer ----

    private (RectangleF Rect, RectangleF Twisty, ParaTreeRow Row, bool Clipped)? RowAt(PointF p)
    {
        foreach (var r in _rowRects)
            if (r.Rect.Contains(p)) return r;
        return null;
    }

    private void TreeMouseDown(PointF p, bool shift, bool ctrl)
    {
        if (_barLayoutRect.Contains(p))
        {
            _barDrag = true;
            _barHot = true;
            _treeBarFocus = true;
            _treeKeyFocus = false;
            Capture = true;
            Invalidate();
            // One undo step for the whole drag.
            _session.Store.BeginBatch("Rollback", () =>
            {
                _barDrag = false;
                _barHot = false;
                if (IsHandleCreated)
                {
                    InvalidateTree();
                    Invalidate();
                }
            });
            return;
        }
        var hit = RowAt(p);
        if (hit == null) return;
        var row = hit.Value.Row;
        if (row.Children && hit.Value.Twisty.Contains(p))
        {
            ToggleExpand(row.Key);
            return;
        }
        var now = Environment.TickCount64;
        if (row.Key == _lastTreeClickKey && now - _lastTreeClickTick <= 500)
        {
            _lastTreeClickKey = "";
            OnTreeDoubleClick(row);
            return;
        }
        _lastTreeClickKey = row.Key;
        _lastTreeClickTick = now;
        Focus();
        _treeFocused = true;
        _treeKeyFocus = false;
        _treeBarFocus = false;
        _treeHoverKey = row.Key;
        OnTreeClick(row, shift, ctrl);
    }

    private void OnTreeClick(ParaTreeRow row, bool shift, bool ctrl)
    {
        _treeFocusKey = row.Key;
        if (row.Action != null)
        {
            row.Action();
            InvalidateTree();
            return;
        }
        if (row.Item == null)
        {
            InvalidateTree();
            return;
        }
        if (_panel != null && _panel.OnPick(row.Item, true))
        {
            InvalidateTree();
            return;
        }
        if (shift && TrySelectRange(row.Key)) return;
        _treeAnchor = row.Key;
        if (ctrl) _session.Selection.Toggle(row.Item);
        else _session.Selection.Set(new List<SelItem> { row.Item });
        InvalidateTree();
    }

    private void OnTreeDoubleClick(ParaTreeRow row)
    {
        if (row.Feature != null) EditFeature(row.Feature.Id);
        else if (row.Key == "part") _commands.Run("properties");
    }

    private void TreeMouseMove(PointF p, Point? screenPx = null)
    {
        if (_barDrag)
        {
            DragRollbackBar(p.Y);
            return;
        }
        var bar = _barLayoutRect.Contains(p);
        var hit = bar ? null : RowAt(p);
        var row = hit?.Row;
        var key = row?.Key ?? "";
        if (bar != _barHot || key != _treeHoverKey)
        {
            _barHot = bar;
            _treeHoverKey = key;
            _session.Selection.SetHover(row?.Item);
            Cursor = bar ? Cursors.SizeNS : Cursors.Default;
            Invalidate();
        }
        if (row != null && hit!.Value.Clipped)
        {
            var s = ChromeStyle.Scale(this);
            var screen = screenPx ?? PointToScreen(new Point((int)Math.Round(p.X * s),
                (int)Math.Round((p.Y + RibbonHeightCss) * s)));
            Tooltips.Hover(this, new TipSpec(row.Label + (row.Muted ?? "")), screen);
        }
        else if (_hoverTag.Length == 0)
        {
            Tooltips.Hide();
        }
    }

    private void DragRollbackBar(float cssY)
    {
        // Find the feature row under the pointer.
        var idx = _session.Store.Doc.Features.Count;
        foreach (var e in _rowRects)
        {
            if (e.Row.Feature == null || e.Row.Depth != 1) continue;
            if (cssY < e.Rect.Top + e.Rect.Height / 2)
            {
                idx = _session.Store.IndexOf(e.Row.Key);
                break;
            }
        }
        if (idx != _session.Store.BuiltCount) SetRollback(idx);
    }

    private void TreeMouseLeave()
    {
        if (_treeHoverKey.Length > 0 || _barHot)
        {
            _treeHoverKey = "";
            _barHot = false;
            Invalidate();
        }
        _session.Selection.SetHover(null);
    }

    private void TreeContextMenu(PointF p, Point screen)
    {
        var hit = RowAt(p);
        if (hit != null) OpenRowMenu(hit.Value.Row, screen);
    }

    private void OpenRowMenu(ParaTreeRow row, Point screen)
    {
        if (row.Item != null && !_session.Selection.Has(row.Item)) _session.Selection.Set(new List<SelItem> { row.Item });
        if (row.Feature != null) OnFeatureMenu(row.Feature.Id, screen);
        else if (row.Item != null) OpenReferenceMenu(row.Item, screen);
        else if (row.Key == "part") OpenCommandMenu(new[] { "properties", "rename", "equations", "appearance" }, screen, "Part menu");
        else if (row.Key == "material") OpenCommandMenu(new[] { "material" }, screen, "Material menu");
        else if (row.Key == "cutlist") OpenCommandMenu(new[] { "cutList", "cutListCsv" }, screen, "Cut list menu");
    }

    // ---- renaming ----

    private void StartRename(string id)
    {
        var f = _session.Store.Feature(id);
        if (f == null) return;
        _renamingId = id;
        _renameInvalid = false;
        _renameClosing = true;
        _renameBox.Text = f.Name;
        _renameClosing = false;
        _treeFocused = false;
        _treeKeyFocus = false;
        _ribbonTabFocused = false;
        PositionRenameBox();
        _renameBox.Visible = true;
        ApplyTextBoxColors();
        _renameBox.BringToFront();
        _renameBox.Focus();
        _renameBox.SelectAll();
        InvalidateTree();
    }

    private void PositionRenameBox()
    {
        var rect = RectangleF.Empty;
        var found = false;
        foreach (var e in _rowRects)
        {
            if (e.Row.Feature?.Id != _renamingId) continue;
            rect = e.Rect;
            found = true;
            break;
        }
        if (!found) return;
        var row = _rowRects.First(e => e.Row.Feature?.Id == _renamingId).Row;
        var x = 45 + row.Depth * 14;
        var y = rect.Top + 2;
        var w = Math.Max(80, (_leftW - 1) - x - 8);
        _renameRectCss = new RectangleF(x, y, w, 20);
        var s = ChromeStyle.Scale(this);
        var top = RibbonHeightCss + y;
        _renameBox.SetBounds(
            (int)Math.Round((x + 1 + 4) * s),
            (int)Math.Round((top + 1 + 1) * s),
            (int)Math.Round((w - 2 - 8) * s),
            (int)Math.Round(18 * s));
    }

    private string? RenameRefusal(Feature f, string name)
    {
        // Another feature's name or id (in any case), or a base plane's name, is refused.
        var low = name.ToLowerInvariant();
        if (low.Length == 0 || low == f.Name.ToLowerInvariant()) return null;
        if (Planes.BASE_PLANE_ALIASES.TryGetValue(low, out var plane))
            return $"\"{name}\" names the {Planes.BASE_PLANE_NAMES[plane]}. Choose another name.";
        var other = _session.Store.Doc.Features.FirstOrDefault(x => x.Id != f.Id && (x.Name.ToLowerInvariant() == low || x.Id.ToLowerInvariant() == low));
        return other != null
            ? $"\"{(other.Name.ToLowerInvariant() == low ? other.Name : name)}\" is already the name of another feature. Choose another name."
            : null;
    }

    private void RenameKeyEnter()
    {
        // Enter keeps the field open to choose another name; leaving it keeps the old one.
        var f = _session.Store.Feature(_renamingId ?? "");
        if (f == null) return;
        var name = _renameBox.Text.Trim();
        var msg = RenameRefusal(f, name);
        if (msg != null)
        {
            _renameInvalid = true;
            ApplyTextBoxColors();
            SetStatus(msg, true);
            _renameBox.SelectAll();
            InvalidateTree();
            return;
        }
        FinishRename(true);
    }

    private void FinishRename(bool save)
    {
        if (_renamingId == null) return;
        var id = _renamingId;
        var f = _session.Store.Feature(id);
        _renamingId = null;
        _renameClosing = true;
        try
        {
            var name = _renameBox.Text.Trim();
            _renameBox.Visible = false;
            var msg = save && name.Length > 0 && f != null ? RenameRefusal(f, name) : null;
            if (msg != null) SetStatus(msg, true);
            if (save && name.Length > 0 && f != null && name != f.Name && msg == null) RenameFeature(id, name);
        }
        finally
        {
            _renameClosing = false;
        }
        _treeFocusKey = id;
        _treeFocused = true;
        _treeKeyFocus = true;
        _treeBarFocus = false;
        Focus();
        InvalidateTree();
        Invalidate();
    }

    private void CancelRenameSilently()
    {
        if (_renamingId == null) return;
        _renamingId = null;
        _renameClosing = true;
        _renameBox.Visible = false;
        _renameClosing = false;
    }

    // ---- keyboard ----

    private void HandleTreeKey(Keys keyData)
    {
        var code = keyData & Keys.KeyCode;
        var shift = (keyData & Keys.Shift) != 0;
        var ctrl = (keyData & Keys.Control) != 0;

        // Slots in DOM order: the rows and the rollback bar between them.
        var slots = new List<(bool Bar, ParaTreeRow? Row, int Level)>();
        var barAdded = false;
        void AddBar()
        {
            slots.Add((true, null, 2));
            barAdded = true;
        }
        for (var i = 0; i < _treeRows.Count; i++)
        {
            if (!barAdded && i == _treeBarIndex) AddBar();
            slots.Add((false, _treeRows[i], _treeRows[i].Depth + 1));
        }
        if (!barAdded) AddBar();
        if (slots.Count == 0) return;

        var cur = -1;
        if (_treeBarFocus)
        {
            for (var i = 0; i < slots.Count; i++)
                if (slots[i].Bar) { cur = i; break; }
        }
        else
        {
            for (var i = 0; i < slots.Count; i++)
                if (!slots[i].Bar && slots[i].Row!.Key == _treeFocusKey) { cur = i; break; }
        }
        if (cur < 0)
        {
            for (var i = 0; i < slots.Count; i++)
                if (!slots[i].Bar && slots[i].Row!.Key == "part") { cur = i; break; }
            if (cur < 0) cur = 0;
        }

        void Go(int i)
        {
            i = Math.Max(0, Math.Min(slots.Count - 1, i));
            if (slots[i].Bar)
            {
                _treeBarFocus = true;
            }
            else
            {
                _treeBarFocus = false;
                _treeFocusKey = slots[i].Row!.Key;
            }
            _treeKeyFocus = true;
            InvalidateTree();
            Invalidate();
        }

        void Extend(int i)
        {
            var from = slots[cur].Row;
            var anchor = _treeRows.FirstOrDefault(r => r.Key == _treeAnchor);
            if (from?.Item != null && !(anchor?.Item != null && _session.Selection.Has(anchor.Item))) _treeAnchor = from.Key;
            Go(i);
            if (!_treeBarFocus && slots[cur].Row?.Item != null) TrySelectRange(slots[cur].Row!.Key);
        }

        switch (code)
        {
            case Keys.Down:
                if (slots[cur].Bar && shift)
                {
                    SetRollback(_session.Store.BuiltCount + 1);
                    _treeBarFocus = true;
                    InvalidateTree();
                    return;
                }
                if (shift) Extend(cur + 1);
                else Go(cur + 1);
                return;
            case Keys.Up:
                if (slots[cur].Bar && shift)
                {
                    SetRollback(_session.Store.BuiltCount - 1);
                    _treeBarFocus = true;
                    InvalidateTree();
                    return;
                }
                if (shift) Extend(cur - 1);
                else Go(cur - 1);
                return;
            case Keys.Home:
                Go(0);
                return;
            case Keys.End:
                Go(slots.Count - 1);
                return;
            case Keys.Right:
            {
                if (slots[cur].Bar) return;
                var row = slots[cur].Row!;
                if (row.Children && !row.Expanded) ToggleExpand(row.Key);
                else if (row.Children && row.Expanded) Go(cur + 1);
                return;
            }
            case Keys.Left:
            {
                if (!slots[cur].Bar && slots[cur].Row!.Children && slots[cur].Row!.Expanded)
                {
                    ToggleExpand(slots[cur].Row!.Key);
                    return;
                }
                var level = slots[cur].Level;
                for (var i = cur - 1; i >= 0; i--)
                {
                    if (!slots[i].Bar && slots[i].Level < level)
                    {
                        Go(i);
                        return;
                    }
                }
                return;
            }
            case Keys.Return:
            {
                if (slots[cur].Bar) return;
                var row = slots[cur].Row!;
                if (row.Feature != null) EditFeature(row.Key);
                else if (row.Action != null) row.Action();
                else if (row.Key == "part") _commands.Run("properties");
                return;
            }
            case Keys.Space:
            {
                if (slots[cur].Bar) return;
                OnTreeClick(slots[cur].Row!, shift, ctrl);
                return;
            }
            case Keys.F2:
            {
                if (!slots[cur].Bar && _session.Store.Feature(slots[cur].Row!.Key) != null)
                    StartRename(slots[cur].Row!.Key);
                return;
            }
            case Keys.Delete:
            case Keys.Back:
            {
                if (slots[cur].Bar) return;
                var row = slots[cur].Row!;
                if (_session.Store.Feature(row.Key) == null) return;
                // Focus moves on to the row after the deleted ones (else before), not back to the top.
                var keys = slots.Select(s => s.Bar ? null : s.Row!.Key).ToList();
                var order = keys.Skip(cur + 1).Concat(keys.Take(cur).Reverse()).ToList();
                _ = DeleteThenRefocusAsync(TreeTargets(row.Key), row.Key, order);
                return;
            }
            case Keys.F10:
            {
                if (!shift || ctrl || (keyData & Keys.Alt) != 0) return;
                var rect = RectangleF.Empty;
                var found = false;
                if (slots[cur].Bar)
                {
                    rect = _barLayoutRect;
                    found = true;
                }
                else
                {
                    foreach (var e in _rowRects)
                    {
                        if (e.Row.Key != slots[cur].Row!.Key) continue;
                        rect = e.Rect;
                        found = true;
                        break;
                    }
                }
                if (!found) return;
                var s = ChromeStyle.Scale(this);
                var screen = PointToScreen(new Point((int)Math.Round((rect.Left + 24) * s), (int)Math.Round(rect.Bottom * s)));
                if (slots[cur].Bar) OpenBarMenu(screen);
                else OpenRowMenu(slots[cur].Row!, screen);
                return;
            }
            default:
                return;
        }
    }

    private void OpenBarMenu(Point screen)
    {
        // The rollback bar has no context menu of its own; rows only.
    }

    private async Task DeleteThenRefocusAsync(List<string> targets, string deletedKey, List<string?> order)
    {
        await DeleteFeaturesAsync(targets);
        if (_session.Store.Feature(deletedKey) != null) return;
        if (!_treeFocused) return;
        var next = order.FirstOrDefault(k => !string.IsNullOrEmpty(k) && _treeRows.Any(r => r.Key == k));
        if (next != null)
        {
            _treeFocusKey = next;
            _treeBarFocus = false;
            _treeKeyFocus = true;
            InvalidateTree();
            Invalidate();
        }
    }

    private List<string> TreeTargets(string id)
    {
        var sel = _session.Selection.OfKind(SelKinds.Feature).Select(x => x.Id).ToList();
        return sel.Contains(id) ? sel : new List<string> { id };
    }

    private void ToggleExpand(string key)
    {
        if (!_expanded.Remove(key)) _expanded.Add(key);
        InvalidateTree();
    }

    /// <summary>Shift selects the rows from the last one clicked to this one, as in a file list.</summary>
    private bool TrySelectRange(string key)
    {
        var a = _treeRows.FindIndex(r => r.Key == _treeAnchor && r.Item != null);
        var b = _treeRows.FindIndex(r => r.Key == key);
        if (a < 0 || b < 0) return false;
        var items = new List<SelItem>();
        for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++)
            if (_treeRows[i].Item != null) items.Add(_treeRows[i].Item!);
        _session.Selection.Set(items);
        return true;
    }

    private void FilterMoveDown()
    {
        // Down from the filter goes to the first row it matches (the part row stays first).
        ParaTreeRow? target = null;
        if (_filter.Length > 0 && _treeRows.Count > 1) target = _treeRows[1];
        target ??= _treeRows.Count > 0 ? _treeRows[0] : null;
        if (target == null) return;
        _treeFocusKey = target.Key;
        _treeBarFocus = false;
        _treeFocused = true;
        _treeKeyFocus = true;
        Focus();
        InvalidateTree();
        Invalidate();
    }
}
