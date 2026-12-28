// A ribbon in the desktop chrome's style, shared by the workspaces that are not the 2D
// drawing window (Paint, Mail, Remote and the BK2D editor). Tabs across the top switch between pages of commands laid out
// in titled panels of large and small buttons. Measures, colours and states (hover, pressed,
// disabled, compact, collapsed flyout, scroll arrows) follow RibbonControl so every module
// looks the same; callers hand in the tabs as plain definitions.

using System.ComponentModel;
using System.Drawing.Drawing2D;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class RibbonBarItem
{
    public string Id = "";
    public string? Label;
    public Func<string>? LabelOf;
    public string? Icon;
    public Func<string?>? IconOf;
    public Func<Color?>? Swatch;
    public string? Tip;
    public string? Desc;
    public Func<string?>? DescOf;
    public string? Keys;
    public Func<string?>? KeysOf;
    public bool Small;
    public bool IconOnly;
    public bool Danger;
    public bool MenuOnClick;
    public Action? Click;
    public Func<bool>? Disabled;
    public Func<bool>? Checked;
    public Func<List<MenuItem>>? Menu;
}

internal sealed class RibbonBarPanel
{
    public string Title = "";
    public List<RibbonBarItem> Items = new();
}

internal sealed class RibbonBarTab
{
    public string Id = "";
    public string Label = "";
    public List<RibbonBarPanel> Panels = new();
}

internal sealed class RibbonBar : Control
{
    private const float TabbarH = 30;
    private const float BodyH = 94;
    private const float ItemTop = 5;
    private const float TitleH = 20;
    private const float ScrollW = 22;
    private const float CollapseW = 30;
    private const int Column = 3;

    private List<RibbonBarTab> _tabs = new();
    private string _selected = "";
    private bool _collapsed;
    private float _scrollX;
    private bool _compact;
    private float _totalWidth;
    private bool _takesFocus;

    private readonly List<Region> _regions = new();
    private readonly List<Region> _flyoutRegions = new();
    private List<Region> _target;
    private Region? _hover;
    private bool _hoverArrow;
    private string? _pressedTag;
    private bool _pressedArrow;
    private Point _pressPoint;
    private RibbonBarFlyout? _flyout;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<UiTheme> Theme { get; set; } = static () => ThemeManager.Active;

    /// <summary>Raised when the user switches tabs (not when SelectTab is called).</summary>
    public event Action<string>? TabSelected;

    /// <summary>Raised after the ribbon collapses or expands; the host re-lays out its panes.</summary>
    public event Action? HeightChanged;

    private sealed class Region
    {
        public RectangleF Rect;
        public RectangleF Arrow;
        public bool HasArrow;
        public bool Disabled;
        public bool IsTab;
        public Action? Click;
        public Action? ArrowClick;
        public TipSpec? Tip;
        public string Tag = "";
    }

    private sealed class Block
    {
        public float X, Y, W, H;
        public RibbonBarItem? Item;
        public List<Block>? Children;
    }

    private sealed class PanelLayout
    {
        public RibbonBarPanel Panel = null!;
        public float X, Width;
        public List<Block> Blocks = new();
    }

    private sealed class GroupLayout
    {
        public float W;
        public List<RibbonBarItem> Items = new();
    }

    public RibbonBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        _target = _regions;
    }

    /// <summary>Whether a click focuses the bar (so the ribbon can take the arrow keys).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool TakesFocus
    {
        get => _takesFocus;
        set
        {
            _takesFocus = value;
            SetStyle(ControlStyles.Selectable, value);
            if (!value) TabFocusMode = false;
        }
    }

    public bool Collapsed => _collapsed;

    /// <summary>Height in CSS pixels: the tab strip, plus the body while expanded. A single-tab
    /// ribbon has no tab strip and keeps a slim bar with the expand arrow while collapsed.</summary>
    public float HeightCss => HeaderH + (_collapsed ? (SingleTab ? TabbarH : 0) : BodyH);

    private float HeaderH => _tabs.Count > 1 ? TabbarH : 0;

    private bool SingleTab => _tabs.Count == 1;

    public string SelectedTab => _selected;

    /// <summary>True after a tab was clicked or cycled with the arrow keys, until focus moves on.</summary>
    public bool TabFocusMode { get; private set; }

    public void SetTabs(List<RibbonBarTab> tabs)
    {
        var hadHeight = HeightCss;
        _tabs = tabs ?? new List<RibbonBarTab>();
        if (!_tabs.Exists(t => t.Id == _selected))
            _selected = _tabs.Count > 0 ? _tabs[0].Id : "";
        if (_tabs.Count <= 1) _collapsed = false;
        _scrollX = 0;
        _hover = null;
        _pressedTag = null;
        CloseFlyout();
        Invalidate();
        if (hadHeight != HeightCss) HeightChanged?.Invoke();
    }

    /// <summary>Switch tabs without raising TabSelected.</summary>
    public void SelectTab(string id)
    {
        if (!_tabs.Exists(t => t.Id == id)) return;
        if (_selected == id) return;
        _selected = id;
        _scrollX = 0;
        _hover = null;
        _hoverArrow = false;
        _pressedTag = null;
        CloseFlyout();
        Invalidate();
    }

    public void ClearTabFocus() => TabFocusMode = false;

    public void RefreshState() => Invalidate();

    public void SetCollapsed(bool collapsed)
    {
        if (_tabs.Count == 0) collapsed = false;
        if (_collapsed == collapsed) return;
        _collapsed = collapsed;
        CloseFlyout();
        _hover = null;
        _hoverArrow = false;
        _pressedTag = null;
        Invalidate();
        HeightChanged?.Invoke();
    }

    public void ToggleCollapsed() => SetCollapsed(!_collapsed);

    /// <summary>Called from the host's key handler: move the selection along the tab strip.</summary>
    public void CycleTab(Keys code)
    {
        if (_tabs.Count <= 1) return;
        var index = _tabs.FindIndex(t => t.Id == _selected);
        if (index < 0) index = 0;
        var next = code switch
        {
            Keys.Right => (index + 1) % _tabs.Count,
            Keys.Left => (index - 1 + _tabs.Count) % _tabs.Count,
            Keys.Home => 0,
            Keys.End => _tabs.Count - 1,
            _ => -1,
        };
        if (next < 0) return;
        TabFocusMode = true;
        var id = _tabs[next].Id;
        if (id == _selected) return;
        CloseFlyout();
        _selected = id;
        _scrollX = 0;
        _hover = null;
        _hoverArrow = false;
        Invalidate();
        TabSelected?.Invoke(id);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) CloseFlyout();
        base.Dispose(disposing);
    }

    // Painting ---------------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var theme = Theme();
        var w = Width / s;
        e.Graphics.Clear(theme.BgApp);
        _regions.Clear();
        _target = _regions;

        var headerH = HeaderH;
        if (headerH > 0) DrawTabs(e.Graphics, theme, w);

        if (SingleTab && _collapsed)
        {
            DrawCollapsedBar(e.Graphics, theme, w);
            return;
        }
        if (!_collapsed)
        {
            e.Graphics.SetClip(new RectangleF(0, headerH, w, BodyH));
            DrawBody(e.Graphics, theme, w, headerH);
            e.Graphics.ResetClip();
            if (SingleTab)
                DrawCollapseButton(e.Graphics, theme, new RectangleF(w - 6 - 24, 4, 24, 24));
        }
    }

    private void DrawTabs(UiGraphics g, UiTheme theme, float w)
    {
        using (var bg = new SolidBrush(theme.BgApp)) g.FillRectangle(bg, 0, 0, w, TabbarH);
        using var borderPen = new Pen(theme.Border);
        g.DrawLine(borderPen, 0, TabbarH - 0.5f, w, TabbarH - 0.5f);

        var x = 6f;
        var font = ChromeStyle.Ui(12);
        foreach (var tab in _tabs)
        {
            var label = tab.Label;
            var tw = ChromeStyle.Measure(g, label, font).Width + 24;
            var r = new RectangleF(x, 4, tw, 26);
            var selected = tab.Id == _selected;
            if (selected) FillTab(g, r, theme.BgChrome, theme.Border);
            else if (_hover?.Tag == "tab:" + tab.Id) FillTab(g, r, theme.BgHover, null);
            ChromeStyle.Text(g, label, font, selected ? theme.Fg : theme.FgMuted,
                new RectangleF(r.X, r.Y, r.Width, r.Height), StringAlignment.Center);
            var id = tab.Id;
            _target.Add(new Region
            {
                Rect = r,
                IsTab = true,
                Tag = "tab:" + id,
                Tip = new TipSpec(label),
                Click = () => ClickTab(id),
            });
            x += tw + 2;
        }

        DrawCollapseButton(g, theme, new RectangleF(w - 6 - 24, 4, 24, 24));
    }

    private void DrawCollapseButton(UiGraphics g, UiTheme theme, RectangleF cr)
    {
        if (_hover?.Tag == "collapse") ChromeStyle.Fill(g, cr, 4, theme.BgHover);
        ChromeStyle.Icon(g, _collapsed ? "chevron-down" : "chevron-up",
            new RectangleF(cr.X + 4, cr.Y + 4, 16, 16), theme.FgMuted);
        _target.Add(new Region
        {
            Rect = cr,
            Tag = "collapse",
            Tip = new TipSpec(_collapsed ? "Expand the ribbon" : "Minimize the ribbon"),
            Click = ToggleCollapsed,
        });
    }

    private void DrawCollapsedBar(UiGraphics g, UiTheme theme, float w)
    {
        using (var bg = new SolidBrush(theme.BgApp)) g.FillRectangle(bg, 0, 0, w, TabbarH);
        using (var border = new Pen(theme.Border))
            g.DrawLine(border, 0, TabbarH - 0.5f, w, TabbarH - 0.5f);
        _target.Add(new Region
        {
            Rect = new RectangleF(0, 0, w, TabbarH),
            Tag = "collapse-bar",
            Tip = new TipSpec("Expand the ribbon"),
            Click = ToggleCollapsed,
        });
        DrawCollapseButton(g, theme, new RectangleF(w - 6 - 24, (TabbarH - 24) / 2, 24, 24));
    }

    private void ClickTab(string id)
    {
        TabFocusMode = true;
        if (_selected != id)
        {
            _selected = id;
            _scrollX = 0;
            _hover = null;
            _hoverArrow = false;
            _pressedTag = null;
            Invalidate();
            TabSelected?.Invoke(id);
        }
        if (_collapsed) ShowFlyout();
    }

    private static void FillTab(UiGraphics g, RectangleF r, Color fill, Color? border)
    {
        using var path = new GraphicsPath();
        const float rad = 6;
        path.AddLine(r.Left, r.Bottom, r.Left, r.Top + rad);
        path.AddArc(r.Left, r.Top, rad * 2, rad * 2, 180, 90);
        path.AddLine(r.Left + rad, r.Top, r.Right - rad, r.Top);
        path.AddArc(r.Right - rad * 2, r.Top, rad * 2, rad * 2, 270, 90);
        path.AddLine(r.Right, r.Top + rad, r.Right, r.Bottom);
        path.CloseFigure();
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        if (border is { } bc)
        {
            using var pen = new Pen(bc);
            g.DrawPath(pen, path);
        }
    }

    private RibbonBarTab? ActiveTab()
    {
        foreach (var t in _tabs)
            if (t.Id == _selected) return t;
        return _tabs.Count > 0 ? _tabs[0] : null;
    }

    private float BodyWidth(float w) => SingleTab ? Math.Max(1f, w - CollapseW) : w;

    private void DrawBody(UiGraphics g, UiTheme theme, float w, float y)
    {
        using (var bg = new SolidBrush(theme.BgChrome)) g.FillRectangle(bg, 0, y, w, BodyH);
        var tab = ActiveTab();
        if (tab != null)
        {
            var bodyW = BodyWidth(w);
            Layout(g, tab, compact: false, out var total, out var panels);
            _compact = false;
            if (total > bodyW + 1)
            {
                Layout(g, tab, compact: true, out total, out panels);
                _compact = true;
            }
            _scrollX = Math.Clamp(_scrollX, 0, Math.Max(0, total - bodyW));
            var state = g.Save();
            g.SetClip(new RectangleF(0, y, bodyW, BodyH));
            foreach (var p in panels)
            {
                var px = p.X - _scrollX;
                if (px > bodyW || px + p.Width < 0) continue;
                DrawPanel(g, theme, p, px, y);
            }
            g.Restore(state);
            if (total > bodyW + 1)
            {
                if (_scrollX > 1) ScrollArrow(g, theme, bodyW, y, -1);
                if (_scrollX < total - bodyW - 1) ScrollArrow(g, theme, bodyW, y, 1);
            }
        }
        else
        {
            _scrollX = 0;
        }
        using var border = new Pen(theme.Border);
        g.DrawLine(border, 0, y + BodyH - 0.5f, w, y + BodyH - 0.5f);
    }

    private void ScrollArrow(UiGraphics g, UiTheme theme, float w, float y, int dir)
    {
        var r = new RectangleF(dir < 0 ? 0 : w - ScrollW, y, ScrollW, BodyH);
        using (var b = new SolidBrush(theme.BgChrome)) g.FillRectangle(b, r);
        using (var pen = new Pen(theme.Border))
        {
            if (dir < 0) g.DrawLine(pen, r.Right - 0.5f, y, r.Right - 0.5f, y + BodyH);
            else g.DrawLine(pen, r.Left + 0.5f, y, r.Left + 0.5f, y + BodyH);
        }
        var tag = "scroll:" + dir;
        var hot = _hover != null && _hover.Tag == tag && _hover.Rect == r;
        if (hot)
            using (var hb = new SolidBrush(theme.BgHover)) g.FillRectangle(hb, r);
        ChromeStyle.Icon(g, dir < 0 ? "chevron-left" : "chevron-right",
            new RectangleF(r.X + 3, r.Y + (BodyH - 16) / 2, 16, 16), hot ? theme.Fg : theme.FgMuted);
        _target.Add(new Region
        {
            Rect = r,
            Tag = tag,
            Tip = new TipSpec(dir < 0 ? "More commands to the left" : "More commands to the right"),
            Click = () =>
            {
                var vw = BodyWidth(Width / ChromeStyle.Scale(this));
                var max = Math.Max(0, _totalWidth - vw);
                _scrollX = Math.Clamp(_scrollX + dir * vw * 0.6f, 0, max);
                Invalidate();
                _flyout?.Invalidate();
            },
        });
    }

    // Layout -----------------------------------------------------------------

    private static string ItemLabel(RibbonBarItem item) =>
        item.LabelOf != null ? item.LabelOf() : item.Label ?? item.Id;

    private static float SmallWidth(UiGraphics g, RibbonBarItem item, bool compact)
    {
        if (compact || item.IconOnly) return 24;
        var w = 4 + 16 + 6 + ChromeStyle.Measure(g, ItemLabel(item), ChromeStyle.Ui(12)).Width + 6;
        if (item.Menu != null) w += 14;
        return w;
    }

    private static float LargeWidth(UiGraphics g, RibbonBarItem item)
    {
        var label = ItemLabel(item);
        var font = ChromeStyle.Ui(11);
        var widest = 0f;
        foreach (var line in WrapLines(g, label, font, 74)) widest = Math.Max(widest, ChromeStyle.Measure(g, line, font).Width);
        return Math.Clamp(widest + 10, 52, 84);
    }

    private static List<string> WrapLines(UiGraphics g, string text, Font font, float max)
    {
        text = Loc.T(text);
        if (Loc.IsZh)
        {
            // Chinese labels have no spaces: wrap between characters.
            var zh = new List<string>();
            var row = "";
            foreach (var ch in text)
            {
                var next = row + ch;
                if (row.Length > 0 && ChromeStyle.Measure(g, next, font).Width > max)
                {
                    zh.Add(row);
                    row = ch.ToString();
                }
                else
                {
                    row = next;
                }
            }
            if (row.Length > 0) zh.Add(row);
            if (zh.Count == 0) zh.Add(text);
            if (zh.Count > 2) zh = zh.Take(2).ToList();
            return zh;
        }
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var cur = "";
        foreach (var word in words)
        {
            var next = cur.Length == 0 ? word : cur + " " + word;
            if (ChromeStyle.Measure(g, next, font).Width <= max)
            {
                cur = next;
                continue;
            }
            if (cur.Length > 0) lines.Add(cur);
            cur = word;
        }
        if (cur.Length > 0) lines.Add(cur);
        if (lines.Count == 0) lines.Add(text);
        if (lines.Count > 2) lines = lines.Take(2).ToList();
        return lines;
    }

    private static List<GroupLayout> GroupItems(UiGraphics g, RibbonBarPanel panel, bool compact)
    {
        var groups = new List<GroupLayout>();
        GroupLayout? col = null;
        foreach (var it in panel.Items)
        {
            if (it == null) continue;
            if (it.Small)
            {
                if (col == null || col.Items.Count >= Column)
                {
                    col = new GroupLayout();
                    groups.Add(col);
                }
                col.Items.Add(it);
                continue;
            }
            col = null;
            groups.Add(new GroupLayout { Items = { it } });
        }
        foreach (var gr in groups)
        {
            if (gr.Items.Count == 1 && !gr.Items[0].Small)
            {
                gr.W = LargeWidth(g, gr.Items[0]);
            }
            else
            {
                var width = 0f;
                foreach (var s in gr.Items) width = Math.Max(width, SmallWidth(g, s, compact));
                gr.W = width;
            }
        }
        return groups;
    }

    private void Layout(UiGraphics g, RibbonBarTab tab, bool compact, out float total, out List<PanelLayout> panels)
    {
        panels = new List<PanelLayout>();
        var x = 0f;
        foreach (var p in tab.Panels)
        {
            var groups = GroupItems(g, p, compact);
            var contentW = 0f;
            for (var i = 0; i < groups.Count; i++) contentW += groups[i].W + (i > 0 ? 2 : 0);
            var titleW = ChromeStyle.Measure(g, p.Title, ChromeStyle.Ui(11)).Width + 12;
            var width = Math.Max(contentW, titleW) + 8 + 1;
            var laid = new PanelLayout { Panel = p, X = x, Width = width };
            var bx = 4f;
            foreach (var gr in groups)
            {
                if (gr.Items.Count == 1 && !gr.Items[0].Small)
                {
                    laid.Blocks.Add(new Block { X = bx, Y = ItemTop, W = gr.W, H = 70, Item = gr.Items[0] });
                }
                else
                {
                    var block = new Block { X = bx, Y = ItemTop, W = gr.W, Children = new List<Block>() };
                    var y = 1f;
                    foreach (var it in gr.Items)
                    {
                        var w = SmallWidth(g, it, compact);
                        block.Children.Add(new Block { X = 0, Y = y, W = w, H = 22, Item = it });
                        y += 22 + 1;
                    }
                    block.H = y - 1;
                    laid.Blocks.Add(block);
                }
                bx += gr.W + 2;
            }
            panels.Add(laid);
            x += width;
        }
        total = x;
        _totalWidth = total;
    }

    private void DrawPanel(UiGraphics g, UiTheme theme, PanelLayout p, float x, float y)
    {
        using (var brush = new SolidBrush(theme.BgChrome)) g.FillRectangle(brush, x, y, p.Width, BodyH);
        using (var pen = new Pen(theme.Border)) g.DrawLine(pen, x + p.Width - 0.5f, y, x + p.Width - 0.5f, y + BodyH);
        foreach (var b in p.Blocks) DrawBlock(g, theme, b, x, y);
        var label = p.Panel.Title;
        var font = ChromeStyle.Ui(11);
        var tw = ChromeStyle.Measure(g, label, font).Width;
        var tr = new RectangleF(x + 4, y + BodyH - TitleH, p.Width - 8, TitleH);
        ChromeStyle.Text(g, label, font, theme.FgFaint,
            new RectangleF(tr.X + (tr.Width - tw) / 2, tr.Y, tw, TitleH), StringAlignment.Center);
    }

    private void DrawBlock(UiGraphics g, UiTheme theme, Block b, float px, float py)
    {
        var x = px + b.X;
        var y = py + b.Y;
        if (b.Item != null)
        {
            DrawItem(g, theme, b.Item, b, x, y);
            return;
        }
        if (b.Children != null)
            foreach (var c in b.Children) DrawBlock(g, theme, c, x, y);
    }

    private static Color Dim(Color c, Color bg) => ChromeStyle.Mixed(c, bg, 0.58f);

    private void DrawItem(UiGraphics g, UiTheme theme, RibbonBarItem item, Block b, float x, float y)
    {
        var big = !item.Small;
        var compact = _compact;
        var label = Loc.T(ItemLabel(item));
        var disabled = item.Disabled?.Invoke() ?? false;
        var on = !disabled && (item.Checked?.Invoke() ?? false);
        var rect = new RectangleF(x, y, b.W, b.H);
        var hasMenu = item.Menu != null;
        var showLabel = big || (!compact && !item.IconOnly);
        var showArrow = hasMenu && showLabel;
        var body = rect;
        var arrow = RectangleF.Empty;
        if (showArrow)
        {
            if (big)
            {
                arrow = new RectangleF(x, y + b.H - 16, b.W, 16);
                body = new RectangleF(x, y, b.W, b.H - 16);
            }
            else
            {
                arrow = new RectangleF(x + b.W - 14, y, 14, 22);
            }
        }

        var tag = "item:" + item.Id + "@" + x + "," + y;
        var inFlyout = ReferenceEquals(_target, _flyoutRegions);
        var fg = disabled ? Dim(theme.Fg, theme.BgChrome)
            : on ? theme.AccentText
            : item.Danger ? theme.Danger
            : theme.Fg;

        Action openMenu = () =>
        {
            var items = item.Menu?.Invoke();
            if (items == null || items.Count == 0) return;
            var owner = FindForm();
            if (owner == null) return;
            Tooltips.Hide();
            var scale = ChromeStyle.Scale(this);
            var top = inFlyout ? y + Height / scale : y;
            var pt = PointToScreen(new Point((int)Math.Round(x * scale), (int)Math.Round((top + b.H) * scale)));
            MenuPopup.ShowMenu(owner, items, new Rectangle(pt.X, pt.Y, 0, 0), theme: Theme());
        };

        var tip = BuildTip(item, label);
        _target.Add(new Region
        {
            Rect = rect,
            Arrow = arrow,
            HasArrow = showArrow,
            Disabled = disabled,
            Tag = tag,
            Tip = tip,
            Click = disabled ? null : item.MenuOnClick || (hasMenu && !showArrow) ? openMenu : item.Click,
            ArrowClick = disabled ? null : openMenu,
        });

        var hot = !disabled && _hover != null && _hover.Tag == tag && _hover.Rect == rect;
        var arrowHot = hot && _hoverArrow;
        var icon = item.IconOf != null ? item.IconOf() : item.Icon;
        var swatch = item.Swatch?.Invoke();
        var tones = RibbonIconStyle.TonesFor(icon);
        var palette = icon != null ? RibbonIconStyle.PaletteFor(theme) : null;
        if (palette != null && disabled) palette = palette.Dim(theme.BgChrome, 0.58f);

        if (big)
        {
            if (on)
            {
                ChromeStyle.Fill(g, rect, 6, theme.AccentSoft);
                if (hot) ChromeStyle.Stroke(g, rect, 6, theme.Border);
            }
            else if (hot)
            {
                if (showArrow) ChromeStyle.Box(g, rect, 6, theme.BgHover, theme.Border);
                else ChromeStyle.Fill(g, body, 6, theme.BgHover);
            }
            if (swatch is { } sc)
            {
                var sw = new RectangleF(body.X + (body.Width - 26) / 2, body.Y + 7, 26, 26);
                ChromeStyle.Box(g, sw, 4, sc, theme.BorderStrong);
            }
            else if (icon != null)
            {
                ChromeStyle.Icon(g, icon, new RectangleF(body.X + (body.Width - 30) / 2, body.Y + 5, 30, 30), fg,
                    palette, tones, RibbonIconStyle.RibbonLargeStrokeScale);
            }
            var font = ChromeStyle.Ui(11);
            var lines = WrapLines(g, label, font, Math.Max(30, b.W - 10));
            var ly = body.Y + 5 + 30 + 3;
            foreach (var line in lines)
            {
                ChromeStyle.Text(g, line, font, fg, new RectangleF(x + 2, ly, b.W - 4, 14), StringAlignment.Center);
                ly += 13;
            }
            if (showArrow)
            {
                if (arrowHot) ChromeStyle.Fill(g, arrow, 6, on ? theme.AccentSoft : theme.BgHover);
                ChromeStyle.Icon(g, "chevron-down",
                    new RectangleF(arrow.X + (arrow.Width - 12) / 2, arrow.Y + 2, 12, 12),
                    disabled ? Dim(theme.FgMuted, theme.BgChrome) : on ? theme.AccentText : theme.FgMuted);
            }
            return;
        }

        if (on) ChromeStyle.Fill(g, rect, 4, theme.AccentSoft);
        if (hot) ChromeStyle.Box(g, rect, 4, on ? theme.AccentSoft : theme.BgHover, theme.Border);
        var ix = x + 4;
        if (swatch is { } sc2)
        {
            var sw = new RectangleF(ix + 1, y + 4, 14, 14);
            ChromeStyle.Box(g, sw, 2, sc2, theme.BorderStrong);
            if (on) ChromeStyle.Stroke(g, RectangleF.Inflate(sw, 2.5f, 2.5f), 4, theme.Accent, 1.5f);
        }
        else if (icon != null)
        {
            ChromeStyle.Icon(g, icon, new RectangleF(ix, y + 3, 16, 16), fg, palette, tones);
        }
        if (showLabel && !compact && !item.IconOnly)
        {
            ChromeStyle.Text(g, label, ChromeStyle.Ui(12), fg,
                new RectangleF(ix + 16 + 6, y, b.W - 26 - 6 - (showArrow ? 14 : 0), 22));
        }
        if (showArrow)
        {
            if (arrowHot) ChromeStyle.Fill(g, arrow, 4, on ? theme.AccentSoft : theme.BgHover);
            ChromeStyle.Icon(g, "chevron-down",
                new RectangleF(arrow.X + (arrow.Width - 12) / 2, arrow.Y + 5, 12, 12),
                arrowHot ? theme.Fg : on ? theme.AccentText : theme.FgMuted);
        }
    }

    private static TipSpec BuildTip(RibbonBarItem item, string label)
    {
        var title = Loc.T(item.Tip ?? label);
        var desc = item.DescOf != null ? item.DescOf() : item.Desc;
        var keys = item.KeysOf != null ? item.KeysOf() : item.Keys;
        return new TipSpec(title, string.IsNullOrEmpty(desc) ? null : Loc.T(desc),
            string.IsNullOrEmpty(keys) ? null : keys);
    }

    // Pointer and keyboard ---------------------------------------------------

    private Region? Hit(PointF p, out bool onArrow) => HitIn(_regions, p, out onArrow);

    private static Region? HitIn(List<Region> regions, PointF p, out bool onArrow)
    {
        onArrow = false;
        for (var i = regions.Count - 1; i >= 0; i--)
        {
            var r = regions[i];
            if (!r.Rect.Contains(p)) continue;
            if (r.Disabled) return null;
            if (r.HasArrow && r.Arrow.Contains(p))
            {
                onArrow = true;
                return r;
            }
            return r;
        }
        return null;
    }

    private static Region? HitAnyIn(List<Region> regions, PointF p)
    {
        for (var i = regions.Count - 1; i >= 0; i--)
            if (regions[i].Rect.Contains(p)) return regions[i];
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var hit = Hit(p, out var onArrow);
        var changed = !ReferenceEquals(hit, _hover) || (hit != null && onArrow != _hoverArrow);
        _hover = hit;
        _hoverArrow = onArrow;
        if (changed) Invalidate();
        var tip = hit != null ? hit.Tip : HitAnyIn(_regions, p) is { Disabled: true } any ? any.Tip : null;
        if (tip != null) Tooltips.Hover(this, tip, Cursor.Position);
        else Tooltips.Hide();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hover != null)
        {
            _hover = null;
            _hoverArrow = false;
            Invalidate();
        }
        Tooltips.Hide();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (_takesFocus && CanFocus) Focus();
            var s = ChromeStyle.Scale(this);
            var hit = Hit(new PointF(e.X / s, e.Y / s), out var onArrow);
            TabFocusMode = hit?.IsTab == true;
            _pressedTag = hit?.Tag;
            _pressedArrow = onArrow;
            _pressPoint = e.Location;
            if (hit != null) Tooltips.Hide();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var pressedTag = _pressedTag;
        var pressedArrow = _pressedArrow;
        _pressedTag = null;
        if (pressedTag == null) return;
        var s = ChromeStyle.Scale(this);
        var hit = Hit(new PointF(e.X / s, e.Y / s), out var arrow);
        var drag = Math.Abs(e.X - _pressPoint.X) + Math.Abs(e.Y - _pressPoint.Y) > 4;
        if (hit == null || drag || hit.Tag != pressedTag || arrow != pressedArrow) return;
        Tooltips.Hide();
        if (arrow && hit.ArrowClick != null) hit.ArrowClick();
        else hit.Click?.Invoke();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var w = BodyWidth(Width / ChromeStyle.Scale(this));
        if (!_collapsed && _totalWidth > w + 1)
        {
            _scrollX = Math.Clamp(_scrollX - e.Delta / 2f, 0, _totalWidth - w);
            Invalidate();
            return;
        }
        base.OnMouseWheel(e);
    }

    // Collapsed flyout -------------------------------------------------------

    private void ShowFlyout()
    {
        if (!_collapsed) return;
        var host = FindForm();
        if (host == null) return;
        CloseFlyout();
        _flyout = new RibbonBarFlyout(this);
        var screen = PointToScreen(Point.Empty);
        var s = ChromeStyle.Scale(this);
        _flyout.Bounds = new Rectangle(screen.X, screen.Y + Height, Width, (int)Math.Ceiling(BodyH * s));
        _flyout.Show(host);
    }

    internal void PaintFlyout(UiGraphics g, int width, int height)
    {
        var s = g.DpiX / 96f;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(s, s);
        var w = width / s;
        _flyoutRegions.Clear();
        _target = _flyoutRegions;
        try
        {
            DrawBody(g, Theme(), w, 0);
        }
        finally
        {
            _target = _regions;
        }
    }

    internal void FlyoutMouseUp(Point p)
    {
        var s = ChromeStyle.Scale(this);
        var hit = HitIn(_flyoutRegions, new PointF(p.X / s, p.Y / s), out var arrow);
        if (hit != null)
        {
            Tooltips.Hide();
            if (arrow && hit.ArrowClick != null) hit.ArrowClick();
            else hit.Click?.Invoke();
        }
        CloseFlyout();
    }

    internal void FlyoutMouseMove(Point p)
    {
        var s = ChromeStyle.Scale(this);
        var hit = HitIn(_flyoutRegions, new PointF(p.X / s, p.Y / s), out var onArrow);
        if (!ReferenceEquals(hit, _hover) || (hit != null && onArrow != _hoverArrow))
        {
            _hover = hit;
            _hoverArrow = onArrow;
            _flyout?.Invalidate();
        }
        var tip = hit != null ? hit.Tip : HitAnyIn(_flyoutRegions, new PointF(p.X / s, p.Y / s)) is { Disabled: true } any ? any.Tip : null;
        if (tip != null && _flyout != null) Tooltips.Hover(_flyout, tip, Cursor.Position);
        else Tooltips.Hide();
    }

    internal void FlyoutMouseLeave()
    {
        if (_hover != null && _flyout != null)
        {
            _hover = null;
            _hoverArrow = false;
            _flyout.Invalidate();
        }
        Tooltips.Hide();
    }

    internal void FlyoutWheel(int delta)
    {
        var w = BodyWidth(Width / ChromeStyle.Scale(this));
        if (_totalWidth > w + 1)
        {
            _scrollX = Math.Clamp(_scrollX - delta / 2f, 0, _totalWidth - w);
            _flyout?.Invalidate();
        }
    }

    internal void CloseFlyout()
    {
        var flyout = _flyout;
        _flyout = null;
        if (flyout == null || flyout.IsDisposed) return;
        flyout.Close();
    }

    internal void OnFlyoutDeactivated(RibbonBarFlyout flyout)
    {
        if (!ReferenceEquals(_flyout, flyout)) return;
        _flyout = null;
        _hover = null;
        _hoverArrow = false;
        if (!flyout.IsDisposed) flyout.Close();
    }
}

internal sealed class RibbonBarFlyout : Form
{
    private readonly RibbonBar _ribbon;

    public RibbonBarFlyout(RibbonBar ribbon)
    {
        _ribbon = ribbon;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = ribbon.Theme().BgChrome;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    protected override void OnPaint(PaintEventArgs e) => _ribbon.PaintFlyout(e.Graphics, Width, Height);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _ribbon.FlyoutMouseMove(e.Location);
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _ribbon.FlyoutMouseLeave();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) _ribbon.FlyoutMouseUp(e.Location);
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _ribbon.FlyoutWheel(e.Delta);
        base.OnMouseWheel(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        _ribbon.OnFlyoutDeactivated(this);
    }
}
