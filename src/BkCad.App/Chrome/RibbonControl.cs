// Ribbon: tabbed command panels, ported from
// reference/everything/src/cad/src/ui/ribbon.js, combos.js and hatchtab.js
// (AGPL-3.0-only). Large and small buttons, split variants with a remembered
// choice, property combos, toggles, panel overflow menus, compact mode,
// horizontal scrolling, the collapsed flyout, and the Hatch Creation tab.

using System.Drawing.Drawing2D;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Editor.Panels;
using CadEditor = BkCad.Editor.Editor;

namespace BkCad.App.Chrome;

internal interface IRibbonHost
{
    Form HostForm { get; }
    CadEditor Ed { get; }
    Drawing? ActiveDrawing { get; }
    bool GetToggle(string key);
    void ToggleSetting(string key);
    ThemeMode ThemePreference { get; }
    void SetThemeMode(ThemeMode mode);
    void RunCommand(string name, object? args);
    CommandDef? FindCommand(string name);
    string? ShortcutFor(string name);
    void ApplyProperty(string key, object? value);
    void ApplyStyle(string key, object? value);
    void SetCurrentLayer(string name);
    void SetLayerProp(string name, string prop, bool value);
    Task<int?> PickColor(int? current);
    void PromptTextHeight();
    void FocusCanvas();
    void RibbonHeightChanged();
    void SubmitLine(string text);
}

internal sealed class RibbonControl : Control
{
    private const float TabbarH = 30;
    private const float BodyH = 94;
    private const float ItemTop = 5;
    private const float TitleH = 20;

    private readonly IRibbonHost _host;
    private readonly Dictionary<string, int> _choices = new();
    private string _active = "home";
    private bool _collapsed;
    private float _scrollX;
    private bool _compact;
    private readonly List<Region> _regions = new();
    private Region? _hover;
    private Region? _pressed;

    private (string Id, string Label)? _contextual;
    private HatchSettings? _hatch;
    private Action? _hatchRefresh;
    private string _activeBeforeHatch = "home";
    private float _hatchScroll;
    private float _hatchMaxScroll = 400;
    private TextBox? _scaleBox;
    private TextBox? _angleBox;
    private RectangleF _scaleRect;
    private RectangleF _angleRect;

    private sealed class Region
    {
        public RectangleF Rect;
        public RectangleF Arrow;
        public bool HasArrow;
        public Action? Click;
        public Action? ArrowClick;
        public TipSpec? Tip;
        public bool On;
        public bool IsTab;
        public object? Tag;
    }

    public RibbonControl(IRibbonHost host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Height = (int)Math.Ceiling((TabbarH + BodyH) * ChromeStyle.Scale(this));
    }

    public bool Collapsed => _collapsed;

    public void SetCollapsed(bool collapsed)
    {
        if (_collapsed == collapsed) return;
        _collapsed = collapsed;
        CloseHatchEditors(save: true);
        Height = (int)Math.Ceiling((TabbarH + (collapsed ? 0 : BodyH)) * ChromeStyle.Scale(this));
        _host.RibbonHeightChanged();
        Invalidate();
    }

    public void ToggleCollapsed() => SetCollapsed(!_collapsed);

    public void SelectTab(string id)
    {
        if (_active == id && !_collapsed) return;
        _active = id;
        _scrollX = 0;
        CloseHatchEditors(save: true);
        Invalidate();
    }

    /// <summary>Show the contextual Hatch Creation tab (null removes it).</summary>
    public void ShowHatchPanel(HatchSettings? settings, Action? refresh)
    {
        if (settings == null)
        {
            CloseHatchEditors(save: false);
            _hatch = null;
            _hatchRefresh = null;
            if (_contextual != null)
            {
                _contextual = null;
                if (_active == RibbonDef.HatchTabId) _active = _activeBeforeHatch;
            }
            Invalidate();
            return;
        }
        if (_hatch == null)
        {
            _activeBeforeHatch = _active;
            _contextual = (RibbonDef.HatchTabId, "Hatch Creation");
        }
        _hatch = settings;
        _hatchRefresh = refresh;
        _active = RibbonDef.HatchTabId;
        Invalidate();
    }

    public void RefreshState()
    {
        Invalidate();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = (int)Math.Ceiling((TabbarH + (_collapsed ? 0 : BodyH)) * ChromeStyle.Scale(this));
        if (_scaleBox != null) PositionHatchEditors();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    // Tabs ------------------------------------------------------------------

    private IEnumerable<(string Id, string Label, bool Contextual)> Tabs()
    {
        foreach (var t in RibbonDef.Tabs) yield return (t.Id, t.Label, false);
        if (_contextual is { } c) yield return (c.Id, c.Label, true);
    }

    private RibbonTab? ActiveTab()
    {
        if (_active == RibbonDef.HatchTabId && _contextual != null) return null;
        return RibbonDef.Tabs.FirstOrDefault(t => t.Id == _active) ?? RibbonDef.Tabs[0];
    }

    // Paint -----------------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var theme = ModuleTheme.Ui(ModuleKind.TwoD);
        var w = Width / s;
        e.Graphics.Clear(theme.BgApp);
        _regions.Clear();

        DrawTabs(e.Graphics, theme, w);

        if (!_collapsed)
        {
            e.Graphics.SetClip(new RectangleF(0, TabbarH, w, BodyH));
            DrawBody(e.Graphics, theme, w, y: TabbarH);
            e.Graphics.ResetClip();
        }
    }

    private void DrawTabs(UiGraphics g, UiTheme theme, float w)
    {
        g.FillRectangle(new SolidBrush(theme.BgApp), 0, 0, w, TabbarH);
        using var borderPen = new Pen(theme.Border);
        g.DrawLine(borderPen, 0, TabbarH - 0.5f, w, TabbarH - 0.5f);

        var x = 6f;
        var font = ChromeStyle.Ui(12);
        foreach (var (id, label, contextual) in Tabs())
        {
            var tw = ChromeStyle.Measure(g, label, font).Width + 24;
            var r = new RectangleF(x, 4, tw, 26);
            var selected = id == _active;
            if (selected)
                FillTab(g, r, theme.BgChrome, theme.Border, contextual);
            else if (_hover?.Tag as string == "tab:" + id)
                FillTab(g, r, theme.BgHover, null, contextual);
            var color = contextual ? theme.AccentText : selected ? theme.Fg : theme.FgMuted;
            ChromeStyle.Text(g, label, font, color, new RectangleF(r.X, r.Y, r.Width, r.Height), StringAlignment.Center);
            _regions.Add(new Region
            {
                Rect = r,
                IsTab = true,
                Tag = "tab:" + id,
                Tip = new TipSpec(label),
                Click = () =>
                {
                    if (_collapsed) _host.FocusCanvas();
                    SelectTab(id);
                    if (_collapsed) ShowFlyout();
                },
            });
            x += tw + 2;
        }

        var cr = new RectangleF(w - 6 - 24, 4, 24, 24);
        ChromeStyle.Icon(g, _collapsed ? "chevron-down" : "chevron-up",
            new RectangleF(cr.X + 4, cr.Y + 4, 16, 16), theme.FgMuted);
        if (_hover?.Tag as string == "collapse") ChromeStyle.Fill(g, cr, 4, theme.BgHover);
        _regions.Add(new Region
        {
            Rect = cr,
            Tag = "collapse",
            Tip = new TipSpec(_collapsed ? "Expand the ribbon" : "Minimize the ribbon"),
            Click = ToggleCollapsed,
        });
    }

    private static void FillTab(UiGraphics g, RectangleF r, Color fill, Color? border, bool contextual)
    {
        var path = new GraphicsPath();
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
        if (contextual)
        {
            using var accent = new Pen(ThemeManager.Active.Accent, 2);
            g.DrawLine(accent, r.Left + 2, r.Top + 1, r.Right - 2, r.Top + 1);
        }
    }

    private void DrawBody(UiGraphics g, UiTheme theme, float w, float y)
    {
        g.FillRectangle(new SolidBrush(theme.BgChrome), 0, y, w, BodyH);
        var tab = ActiveTab();
        if (tab == null && _hatch != null)
        {
            DrawHatch(g, theme, w, y);
        }
        else if (tab != null)
        {
            Layout(g, tab, compact: false, out var total, out var panels);
            _compact = false;
            if (total > w + 1)
            {
                Layout(g, tab, compact: true, out total, out panels);
                _compact = true;
            }
            _scrollX = Math.Clamp(_scrollX, 0, Math.Max(0, total - w));
            var state = g.Save();
            g.SetClip(new RectangleF(0, y, w, BodyH));
            foreach (var p in panels)
            {
                var px = p.X - _scrollX;
                if (px > w || px + p.Width < 0) continue;
                DrawPanel(g, theme, p, px, y);
            }
            g.Restore(state);
            if (total > w + 1)
            {
                if (_scrollX > 1) ScrollArrow(g, theme, y, -1);
                if (_scrollX < total - w - 1) ScrollArrow(g, theme, y, 1);
            }
        }
        else
        {
            _scrollX = 0;
        }
        using var border = new Pen(theme.Border);
        g.DrawLine(border, 0, y + BodyH - 0.5f, w, y + BodyH - 0.5f);
    }

    private void ScrollArrow(UiGraphics g, UiTheme theme, float y, int dir)
    {
        var w = Width / ChromeStyle.Scale(this);
        var r = new RectangleF(dir < 0 ? 0 : w - 22, y, 22, BodyH);
        g.FillRectangle(new SolidBrush(theme.BgChrome), r);
        using var pen = new Pen(theme.Border);
        if (dir < 0) g.DrawLine(pen, r.Right - 0.5f, y, r.Right - 0.5f, y + BodyH);
        else g.DrawLine(pen, r.Left + 0.5f, y, r.Left + 0.5f, y + BodyH);
        var hot = _hover?.Tag as string == "scroll:" + dir;
        if (hot) g.FillRectangle(new SolidBrush(theme.BgHover), r);
        ChromeStyle.Icon(g, dir < 0 ? "chevron-left" : "chevron-right",
            new RectangleF(r.X + 3, r.Y + (BodyH - 16) / 2, 16, 16), hot ? theme.Fg : theme.FgMuted);
        _regions.Add(new Region
        {
            Rect = r,
            Tag = "scroll:" + dir,
            Click = () =>
            {
                var total = LastTotalWidth;
                var max = Math.Max(0, total - w);
                _scrollX = Math.Clamp(_scrollX + dir * w * 0.6f, 0, max);
                Invalidate();
            },
        });
    }

    private float LastTotalWidth;

    // Layout ----------------------------------------------------------------

    private sealed class Block
    {
        public float X, Y, Width, Height;
        public RibbonCmd? Cmd;
        public RibbonToggle? Toggle;
        public RibbonCombo? Combo;
        public RibbonRow? Row;
        public RibbonTheme? Theme;
        public List<Block>? Children;
        public RibbonTheme? ThemeGroup;
    }

    private sealed class PanelLayout
    {
        public required RibbonPanel Panel;
        public float X, Width;
        public List<Block> Blocks = new();
    }

    private static float SmallWidth(UiGraphics g, RibbonCmd cmd, bool compact, CommandDef? def)
    {
        if (compact || cmd.IconOnly) return 24;
        var label = cmd.Label ?? def?.Label ?? cmd.Cmd;
        var arrow = cmd.Variants != null ? 14 : 0;
        return 4 + 16 + 6 + ChromeStyle.Measure(g, label, ChromeStyle.Ui(12)).Width + 6 + arrow;
    }

    private static float ToggleWidth(UiGraphics g, RibbonToggle t, bool compact)
    {
        if (compact) return 24;
        return 4 + 16 + 6 + ChromeStyle.Measure(g, t.Label, ChromeStyle.Ui(12)).Width + 6;
    }

    private float LargeWidth(UiGraphics g, RibbonCmd cmd, CommandDef? def)
    {
        var label = cmd.Label ?? def?.Label ?? cmd.Cmd;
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

    private float ThemeWidth(UiGraphics g)
    {
        var font = ChromeStyle.Ui(12);
        var w = 0f;
        foreach (var (label, _) in new[] { ("System", "contrast"), ("Light", "sun"), ("Dark", "moon") })
            w += 10 + 16 + 6 + ChromeStyle.Measure(g, label, font).Width + 10 + 1;
        return w + 1;
    }

    private sealed class GroupSpec
    {
        public string Kind = "col"; // col | stack | large | theme
        public List<RibbonItem> Items = new();
        public float Width;
        public float Height;
    }

    private List<GroupSpec> GroupItems(UiGraphics g, RibbonPanel p, bool compact)
    {
        var groups = new List<GroupSpec>();
        List<RibbonItem>? col = null;
        GroupSpec? stack = null;
        foreach (var it in p.Items)
        {
            if (it is RibbonCombo or RibbonRow)
            {
                col = null;
                if (stack == null || stack.Items.Count >= 3)
                {
                    stack = new GroupSpec { Kind = "stack" };
                    groups.Add(stack);
                }
                stack.Items.Add(it);
                continue;
            }
            stack = null;
            if (it is RibbonTheme)
            {
                col = null;
                groups.Add(new GroupSpec { Kind = "theme", Items = [it], Width = ThemeWidth(g), Height = 30 });
                continue;
            }
            if (it is RibbonCmd c && c.Size == "lg")
            {
                col = null;
                var w = LargeWidth(g, c, _host.FindCommand(c.Cmd));
                groups.Add(new GroupSpec { Kind = "large", Items = [it], Width = w, Height = 70 });
                continue;
            }
            if (col == null || col.Count >= 3)
            {
                col = new List<RibbonItem>();
                groups.Add(new GroupSpec { Kind = "col", Items = col });
            }
            col.Add(it);
        }

        foreach (var gr in groups)
        {
            switch (gr.Kind)
            {
                case "col":
                {
                    var width = 0f;
                    foreach (var it in gr.Items)
                    {
                        if (it is RibbonCmd c) width = Math.Max(width, SmallWidth(g, c, compact, _host.FindCommand(c.Cmd)));
                        else if (it is RibbonToggle t) width = Math.Max(width, ToggleWidth(g, t, compact));
                    }
                    gr.Width = width;
                    gr.Height = gr.Items.Count * 22 + Math.Max(0, gr.Items.Count - 1);
                    break;
                }
                case "stack":
                {
                    var width = 0f;
                    var height = 1f;
                    foreach (var it in gr.Items)
                    {
                        if (it is RibbonCombo)
                        {
                            width = Math.Max(width, 196);
                            height += 22 + 2;
                        }
                        else if (it is RibbonRow row)
                        {
                            var rw = 0f;
                            foreach (var sub in row.Items)
                                rw += (sub.IconOnly ? 24 : SmallWidth(g, sub, compact, _host.FindCommand(sub.Cmd))) + (row.Items.IndexOf(sub) > 0 ? 1 : 0);
                            width = Math.Max(width, rw);
                            height += 22 + 1;
                        }
                    }
                    gr.Width = width;
                    gr.Height = height;
                    break;
                }
                case "large":
                    gr.Height = 70;
                    break;
            }
        }
        return groups;
    }

    private void Layout(UiGraphics g, RibbonTab tab, bool compact, out float total, out List<PanelLayout> panels)
    {
        panels = new List<PanelLayout>();
        var x = 0f;
        foreach (var p in tab.Panels)
        {
            var groups = GroupItems(g, p, compact);
            var contentW = 0f;
            for (var i = 0; i < groups.Count; i++) contentW += groups[i].Width + (i > 0 ? 2 : 0);
            var titleW = ChromeStyle.Measure(g, p.Title, ChromeStyle.Ui(11)).Width + 12 + (p.More != null ? 15 : 0);
            var width = Math.Max(contentW, titleW) + 8 + 1;
            var laid = new PanelLayout { Panel = p, X = x, Width = width };
            var bx = 4f;
            foreach (var gr in groups)
            {
                var block = new Block
                {
                    X = bx,
                    Y = ItemTop,
                    Width = gr.Width,
                    Height = gr.Height,
                    Cmd = gr.Kind == "large" ? (RibbonCmd)gr.Items[0] : null,
                    ThemeGroup = gr.Kind == "theme" ? new RibbonTheme() : null,
                };
                if (gr.Kind is "col" or "stack")
                {
                    block.Children = new List<Block>();
                    var y = 1f;
                    foreach (var it in gr.Items)
                    {
                        if (it is RibbonCmd c)
                        {
                            var w = SmallWidth(g, c, compact, _host.FindCommand(c.Cmd));
                            block.Children.Add(new Block { X = 0, Y = y, Width = w, Height = 22, Cmd = c });
                            y += 22 + 1;
                        }
                        else if (it is RibbonToggle t)
                        {
                            var w = ToggleWidth(g, t, compact);
                            block.Children.Add(new Block { X = 0, Y = y, Width = w, Height = 22, Toggle = t });
                            y += 22 + 1;
                        }
                        else if (it is RibbonCombo cb)
                        {
                            block.Children.Add(new Block { X = 0, Y = y, Width = 196, Height = 22, Combo = cb });
                            y += 22 + 2;
                        }
                        else if (it is RibbonRow row)
                        {
                            var rx = 0f;
                            var parts = new List<Block>();
                            foreach (var sub in row.Items)
                            {
                                var w = sub.IconOnly ? 24 : SmallWidth(g, sub, compact, _host.FindCommand(sub.Cmd));
                                parts.Add(new Block { X = rx, Y = 0, Width = w, Height = 22, Cmd = sub });
                                rx += w + 1;
                            }
                            var rowBlock = new Block { X = 0, Y = y, Width = rx - 1, Height = 22, Row = row, Children = parts };
                            block.Children.Add(rowBlock);
                            y += 22 + 1;
                        }
                    }
                    block.Height = y - 1;
                }
                laid.Blocks.Add(block);
                bx += gr.Width + 2;
            }
            panels.Add(laid);
            x += width;
        }
        total = x;
        LastTotalWidth = total;
    }

    private void DrawPanel(UiGraphics g, UiTheme theme, PanelLayout p, float x, float y)
    {
        using (var brush = new SolidBrush(theme.BgChrome)) g.FillRectangle(brush, x, y, p.Width, BodyH);
        using (var pen = new Pen(theme.Border)) g.DrawLine(pen, x + p.Width - 0.5f, y, x + p.Width - 0.5f, y + BodyH);
        foreach (var b in p.Blocks) DrawBlock(g, theme, p.Panel, b, x, y);
        // Panel title (a button when the panel has a more-menu).
        var label = p.Panel.Title;
        var font = ChromeStyle.Ui(11);
        var tw = ChromeStyle.Measure(g, label, font).Width + (p.Panel.More != null ? 15 : 0);
        var tr = new RectangleF(x + 4, y + BodyH - TitleH, p.Width - 8, TitleH);
        var titleRect = new RectangleF(tr.X + (tr.Width - tw) / 2 - 6, tr.Y, tw + 12, TitleH);
        if (p.Panel.More != null && _hover?.Tag as string == "more:" + p.Panel.Title)
            ChromeStyle.Fill(g, titleRect, 4, theme.BgHover);
        ChromeStyle.Text(g, label, font, theme.FgFaint,
            new RectangleF(titleRect.X, titleRect.Y, tw, TitleH), StringAlignment.Near);
        if (p.Panel.More != null)
        {
            ChromeStyle.Icon(g, "chevron-down", new RectangleF(titleRect.X + tw - 4, titleRect.Y + 5, 12, 12), theme.FgFaint);
            var more = p.Panel.More;
            _regions.Add(new Region
            {
                Rect = titleRect,
                Tag = "more:" + p.Panel.Title,
                Tip = null,
                Click = () => ShowMoreMenu(more, titleRect),
            });
        }
    }

    private void DrawBlock(UiGraphics g, UiTheme theme, RibbonPanel panel, Block b, float px, float py)
    {
        var x = px + b.X;
        var y = py + b.Y;
        if (b.Cmd != null)
        {
            DrawCmd(g, theme, b, x, y);
            return;
        }
        if (b.Toggle != null)
        {
            DrawToggle(g, theme, b.Toggle, x, y);
            return;
        }
        if (b.Combo != null)
        {
            DrawCombo(g, theme, b.Combo, new RectangleF(x, y, 196, 22));
            return;
        }
        if (b.Children != null)
        {
            foreach (var c in b.Children) DrawBlock(g, theme, panel, c, x, y);
            return;
        }
        if (b.Row != null)
        {
            foreach (var c in b.Children!) DrawBlock(g, theme, panel, c, x, y);
            return;
        }
        if (b.ThemeGroup != null) DrawThemeSwitch(g, theme, x, y);
    }

    private Region CmdRegion(RibbonCmd cmd, RectangleF rect, bool isLarge)
    {
        var cur = Current(cmd);
        var def = _host.FindCommand(cur.Cmd);
        var label = cur.Label ?? def?.Label ?? cur.Cmd;
        var variantLabel = cur.VariantLabel;
        var tipLabel = variantLabel != null ? Loc.F("{0}: {1}", Loc.T(label), Loc.T(variantLabel)) : Loc.T(label);
        var keys = _host.ShortcutFor(cur.Cmd);
        var tip = new TipSpec(tipLabel, def != null ? Loc.F("Command: {0}{1}", def.Name, AliasSuffix(def)) : null, keys);
        var r = new Region { Rect = rect, Tag = "cmd:" + cur.Cmd, Tip = tip, Click = () => Run(cur.Cmd, cur.Args) };
        if (cmd.Variants != null)
        {
            r.HasArrow = true;
            var arrowH = isLarge ? 16f : 22f;
            r.Arrow = isLarge
                ? new RectangleF(rect.X, rect.Bottom - 16, rect.Width, 16)
                : new RectangleF(rect.Right - 14, rect.Y, 14, rect.Height);
            r.ArrowClick = () => ShowVariants(cmd, isLarge ? r.Arrow : r.Arrow);
        }
        return r;
    }

    private (string Cmd, object? Args, string? Label, string? Icon, string? VariantLabel) Current(RibbonCmd cmd)
    {
        if (cmd.Variants == null || cmd.Variants.Count == 0)
            return (cmd.Cmd, cmd.Args, cmd.Label, cmd.Icon, null);
        var idx = _choices.TryGetValue(cmd.Cmd, out var saved) ? Math.Clamp(saved, 0, cmd.Variants.Count - 1) : 0;
        var v = cmd.Variants[idx];
        return (v.Cmd ?? cmd.Cmd, v.Args, cmd.Label, v.Icon, v.Label);
    }

    private void DrawCmd(UiGraphics g, UiTheme theme, Block b, float x, float y)
    {
        var cmd = b.Cmd!;
        var cur = Current(cmd);
        var def = _host.FindCommand(cur.Cmd);
        var label = cur.Label ?? def?.Label ?? cur.Cmd;
        var icon = cur.Icon ?? def?.Icon;
        var tones = RibbonIconStyle.TonesFor(icon);
        var palette = icon != null ? RibbonIconStyle.PaletteFor(theme) : null;
        var region = CmdRegion(cmd, new RectangleF(x, y, b.Width, b.Height), cmd.Size == "lg");
        var hot = _hover != null && Equals(_hover.Tag, region.Tag) && _hover.Rect == region.Rect;
        if (cmd.Size == "lg")
        {
            var body = region.HasArrow ? new RectangleF(x, y, b.Width, b.Height - 16) : new RectangleF(x, y, b.Width, b.Height);
            if (hot && !region.HasArrow) ChromeStyle.Fill(g, body, 6, theme.BgHover);
            else if (hot) ChromeStyle.Box(g, new RectangleF(x, y, b.Width, b.Height), 6, theme.BgHover, theme.Border);
            if (icon != null) ChromeStyle.Icon(g, icon, new RectangleF(body.X + (body.Width - 30) / 2, body.Y + 5, 30, 30), theme.Fg,
                palette, tones, RibbonIconStyle.RibbonLargeStrokeScale);
            var font = ChromeStyle.Ui(11);
            var lines = WrapLines(g, label, font, Math.Max(30, b.Width - 10));
            var ly = body.Y + 5 + 30 + 3;
            foreach (var line in lines)
            {
                ChromeStyle.Text(g, line, font, theme.Fg, new RectangleF(x + 2, ly, b.Width - 4, 14), StringAlignment.Center);
                ly += 13;
            }
            if (region.HasArrow)
            {
                var arrowHot = hot && _hoverArrow;
                if (arrowHot) ChromeStyle.Fill(g, region.Arrow, 6, theme.BgHover);
                ChromeStyle.Icon(g, "chevron-down", new RectangleF(region.Arrow.X + (region.Arrow.Width - 12) / 2, region.Arrow.Y + 2, 12, 12), theme.FgMuted);
            }
        }
        else
        {
            if (hot) ChromeStyle.Box(g, new RectangleF(x, y, b.Width, b.Height), 4, theme.BgHover, theme.Border);
            var ix = x + 4;
            if (icon != null) ChromeStyle.Icon(g, icon, new RectangleF(ix, y + 3, 16, 16), theme.Fg, palette, tones);
            if (_compact || cmd.IconOnly)
            {
                // compact: icon only
            }
            else
            {
                ChromeStyle.Text(g, label, ChromeStyle.Ui(12), theme.Fg, new RectangleF(ix + 16 + 6, y, b.Width - (ix - x) - 22, 22));
            }
        }
        _regions.Add(region);
    }

    private void DrawToggle(UiGraphics g, UiTheme theme, RibbonToggle t, float x, float y)
    {
        var on = _host.GetToggle(t.Setting);
        var w = _compact ? 24f : ToggleWidth(g, t, false);
        if (_compact) w = 24;
        var rect = new RectangleF(x, y, w, 22);
        var tip = new TipSpec(t.Label);
        if (on) ChromeStyle.Fill(g, rect, 4, theme.AccentSoft);
        if (_hover?.Tag as string == "toggle:" + t.Setting + "@" + x + "," + y) ChromeStyle.Box(g, rect, 4, on ? theme.AccentSoft : theme.BgHover, theme.Border);
        var tones = RibbonIconStyle.TonesFor(t.Icon);
        var palette = t.Icon != null ? RibbonIconStyle.PaletteFor(theme) : null;
        ChromeStyle.Icon(g, t.Icon, new RectangleF(x + 4, y + 3, 16, 16), on ? theme.AccentText : theme.Fg, palette, tones);
        if (!_compact)
            ChromeStyle.Text(g, t.Label, ChromeStyle.Ui(12), on ? theme.AccentText : theme.Fg, new RectangleF(x + 26, y, w - 32, 22));
        _regions.Add(new Region
        {
            Rect = rect,
            Tag = "toggle:" + t.Setting + "@" + x + "," + y,
            Tip = tip,
            Click = () => { _host.ToggleSetting(t.Setting); Invalidate(); },
        });
    }

    private void DrawThemeSwitch(UiGraphics g, UiTheme theme, float x, float y)
    {
        var font = ChromeStyle.Ui(12);
        var options = new[] { ("System", "contrast", ThemeMode.System), ("Light", "sun", ThemeMode.Light), ("Dark", "moon", ThemeMode.Dark) };
        var total = ThemeWidth(g) - 1;
        var r = new RectangleF(x + 6, y + 20, total, 30);
        ChromeStyle.Box(g, r, 6, theme.BgChrome, theme.BorderStrong);
        var cx = r.X + 1;
        var pref = _host.ThemePreference;
        for (var i = 0; i < options.Length; i++)
        {
            var (label, icon, mode) = options[i];
            var w = 10 + 16 + 6 + ChromeStyle.Measure(g, label, font).Width + 10;
            var seg = new RectangleF(cx, r.Y + 1, w, 28);
            var on = pref == mode;
            if (on)
            {
                var clip = seg;
                var rr = (i == 0 || i == options.Length - 1) ? 5f : 0f;
                ChromeStyle.Fill(g, clip, rr, theme.AccentSoft);
            }
            if (i > 0)
            {
                using var pen = new Pen(theme.BorderStrong);
                g.DrawLine(pen, cx, r.Y + 1, cx, r.Bottom - 1);
            }
            var tones = RibbonIconStyle.TonesFor(icon);
            var palette = RibbonIconStyle.PaletteFor(theme);
            ChromeStyle.Icon(g, icon, new RectangleF(seg.X + 10, seg.Y + 6, 16, 16), on ? theme.AccentText : theme.FgMuted, palette, tones);
            ChromeStyle.Text(g, label, font, on ? theme.AccentText : theme.FgMuted, new RectangleF(seg.X + 32, seg.Y, seg.Width - 34, 28));
            var mode1 = mode;
            _regions.Add(new Region
            {
                Rect = seg,
                Tag = "theme:" + label,
                Tip = new TipSpec(Loc.F("{0} theme", Loc.T(label))),
                Click = () => { _host.SetThemeMode(mode1); Invalidate(); },
            });
            cx += w + 1;
        }
    }

    // Combos ----------------------------------------------------------------

    private (bool Has, bool Varies, object? Value) SelectionValue(string key)
    {
        var d = _host.ActiveDrawing;
        var ed = _host.Ed;
        if (d == null || ed.Selection.Count == 0) return (false, false, null);
        object? v = null;
        var first = true;
        foreach (var id in ed.Selection)
        {
            var e = d.Get(id);
            if (e == null) continue;
            object cur = key switch
            {
                "layer" => e.Layer,
                "color" => e.Color,
                "linetype" => e.Linetype,
                "lineweight" => e.Lineweight,
                _ => 0,
            };
            if (first)
            {
                v = cur;
                first = false;
            }
            else if (!Equals(cur, v)) return (true, true, null);
        }
        return (true, false, v);
    }

    private void DrawCombo(UiGraphics g, UiTheme theme, RibbonCombo combo, RectangleF r)
    {
        var d = _host.ActiveDrawing;
        if (d == null) return;
        ChromeStyle.Box(g, r, 4, theme.BgInput, theme.BorderStrong);
        var hd = d.Header;
        var font = ChromeStyle.Ui(12);
        var x = r.X + 6;
        string text;
        Color? swatch = null;
        var ltPattern = Array.Empty<double>();
        var lw = 0;
        var prefix = (string?)null;
        string? leadingIcon = null;
        var layerFlags = new List<string>();
        switch (combo.Combo)
        {
            case "layer":
            {
                var s = SelectionValue("layer");
                var name = s.Has ? (s.Varies ? "" : (string)s.Value!) : hd.Clayer;
                var l = d.Layers.GetValueOrDefault(name);
                if (l != null)
                {
                    layerFlags.Add(l.On ? "eye" : "eye-off");
                    layerFlags.Add(l.Frozen ? "freeze" : "thaw");
                    layerFlags.Add(l.Locked ? "lock" : "unlock");
                    swatch = AciColor(l.Color);
                }
                text = name.Length > 0 ? name : "Varies";
                break;
            }
            case "color":
            {
                var s = SelectionValue("color");
                int? c = s.Has ? (s.Varies ? null : (int?)s.Value) : hd.Ccolor;
                var layerColor = d.Layers.GetValueOrDefault(hd.Clayer)?.Color ?? 7;
                swatch = c is null ? null : AciColor(c.Value == Schema.ColorByLayer ? layerColor : c.Value, c.Value == Schema.ColorByBlock);
                text = c is null ? "Varies" : Colors.ColorLabel(c.Value);
                break;
            }
            case "linetype":
            {
                var s = SelectionValue("linetype");
                string? v = s.Has ? (s.Varies ? null : (string?)s.Value) : hd.Cltype;
                if (v != null) ltPattern = d.Linetypes.GetValueOrDefault(v)?.Pattern ?? [];
                text = v ?? "Varies";
                break;
            }
            case "lineweight":
            {
                var s = SelectionValue("lineweight");
                int? v = s.Has ? (s.Varies ? null : (int?)s.Value) : hd.Clweight;
                lw = v ?? 0;
                text = v is null ? "Varies" : PropertySpecs.LwLabel(v.Value);
                break;
            }
            case "textStyle":
                leadingIcon = "text-style";
                text = hd.TextStyle;
                break;
            case "dimStyle":
                leadingIcon = "dim-style";
                text = hd.DimStyle;
                break;
            case "textHeight":
                prefix = "Height";
                text = hd.TextHeight.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                break;
            default:
                text = "";
                break;
        }

        foreach (var flag in layerFlags)
        {
            ChromeStyle.Icon(g, flag, new RectangleF(x, r.Y + 4, 14, 14), theme.FgMuted);
            x += 16;
        }
        if (swatch is { } sc)
        {
            ChromeStyle.Box(g, new RectangleF(x, r.Y + 4, 14, 14), 2, sc, Color.FromArgb(120, theme.Fg));
            x += 14 + 6;
        }
        if (leadingIcon != null)
        {
            ChromeStyle.Icon(g, leadingIcon, new RectangleF(x, r.Y + 4, 14, 14), theme.FgMuted);
            x += 20;
        }
        if (combo.Combo == "linetype")
        {
            DrawLtSample(g, theme, new RectangleF(x, r.Y + 10, 56, 4), ltPattern);
            x += 56 + 6;
        }
        if (combo.Combo == "lineweight")
        {
            var px = lw >= 0 ? Math.Clamp((int)Math.Round(lw / 100f * 4), 1, 6) : 1;
            using var brush = new SolidBrush(theme.FgMuted);
            g.FillRectangle(brush, x, r.Y + 11 - px / 2f, 28, px);
            x += 28 + 6;
        }
        if (prefix != null)
        {
            ChromeStyle.Text(g, prefix, font, theme.FgMuted, new RectangleF(x, r.Y, 44, 22));
            x += 44 + 6;
        }
        ChromeStyle.Icon(g, "chevron-down", new RectangleF(r.Right - 18, r.Y + 5, 12, 12), theme.FgMuted);
        ChromeStyle.Text(g, text, font, theme.Fg, new RectangleF(x, r.Y, Math.Max(10, r.Right - 20 - x), 22));

        var label = combo.Combo switch
        {
            "layer" => "Layer",
            "color" => "Color",
            "linetype" => "Linetype",
            "lineweight" => "Lineweight",
            "textStyle" => "Text style",
            "dimStyle" => "Dimension style",
            _ => "Text height",
        };
        var tag = "combo:" + combo.Combo;
        if (_hover?.Tag as string == tag) ChromeStyle.Stroke(g, r, 4, theme.FgMuted);
        _regions.Add(new Region
        {
            Rect = r,
            Tag = tag,
            Tip = new TipSpec(label),
            Click = () => OpenCombo(combo.Combo, r),
        });
    }

    private Color AciColor(int c, bool byBlock = false)
    {
        if (byBlock) return ThemeManager.Active.Fg;
        if (c == Schema.ColorByLayer)
        {
            var d = _host.ActiveDrawing;
            var lc = d?.Layers.GetValueOrDefault(d.Header.Clayer)?.Color ?? 7;
            var rgb0 = Colors.Palette[lc is >= 1 and <= 255 ? lc : 7];
            return Color.FromArgb(rgb0.R, rgb0.G, rgb0.B);
        }
        var rgb = Colors.Palette[c is >= 1 and <= 255 ? c : 7];
        return Color.FromArgb(rgb.R, rgb.G, rgb.B);
    }

    private static void DrawLtSample(UiGraphics g, UiTheme theme, RectangleF r, IReadOnlyList<double> pattern)
    {
        using var pen = new Pen(theme.FgMuted, 1.5f);
        if (pattern.Count == 0)
        {
            g.DrawLine(pen, r.X, r.Y, r.X + r.Width, r.Y);
            return;
        }
        var total = Linetype.PatternLength(pattern);
        if (total <= 0) return;
        var scale = r.Width / total;
        var cx = r.X;
        foreach (var v in pattern)
        {
            var w = v == 0 ? 1.5f : (float)(Math.Abs(v) * scale);
            if (v > 0)
            {
                g.DrawLine(pen, cx, r.Y, cx + Math.Max(1.5f, w), r.Y);
            }
            cx += w;
            if (cx > r.Right) break;
        }
    }

    private void OpenCombo(string kind, RectangleF rect)
    {
        var d = _host.ActiveDrawing;
        if (d == null) return;
        Tooltips.Hide();
        var anchor = ScreenRect(rect);
        var hd = d.Header;
        var hasSel = _host.Ed.Selection.Count > 0;
        if (kind == "layer")
        {
            LayerMenuPopup.Show(_host, anchor, () => Invalidate());
            return;
        }
        var items = new List<MenuItem>();
        switch (kind)
        {
            case "color":
            {
                var cur = hasSel ? SelectionValue("color").Value : hd.Ccolor;
                var layerColor = d.Layers.GetValueOrDefault(hd.Clayer)?.Color ?? 7;
                var layerC = AciColor(Schema.ColorByLayer);
                items.Add(new MenuItem { Label = "ByLayer", Icon = MenuIcon.Swatch(layerC), Checked = cur is int c0 && c0 == Schema.ColorByLayer, Radio = true, Action = () => _host.ApplyProperty("color", Schema.ColorByLayer) });
                items.Add(new MenuItem { Label = "ByBlock", Icon = MenuIcon.Swatch(ThemeManager.Active.Fg), Checked = cur is int c1 && c1 == Schema.ColorByBlock, Radio = true, Action = () => _host.ApplyProperty("color", Schema.ColorByBlock) });
                items.Add(new MenuItem { Separator = true });
                for (var i = 1; i <= 7; i++)
                {
                    var ii = i;
                    items.Add(new MenuItem { Label = Colors.ColorLabel(i), Icon = MenuIcon.Swatch(AciColor(i)), Checked = cur is int c2 && c2 == i, Radio = true, Action = () => _host.ApplyProperty("color", ii) });
                }
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem
                {
                    Label = "More colors...",
                    Icon = MenuIcon.FromName("palette"),
                    Action = async () =>
                    {
                        var picked = await _host.PickColor(cur is int c3 ? c3 : null);
                        if (picked != null) _host.ApplyProperty("color", picked.Value);
                    },
                });
                break;
            }
            case "linetype":
            {
                var cur = hasSel ? SelectionValue("linetype").Value : hd.Cltype;
                items.Add(new MenuItem { Label = "ByLayer", Checked = Equals(cur, "ByLayer"), Radio = true, Action = () => _host.ApplyProperty("linetype", "ByLayer") });
                items.Add(new MenuItem { Label = "ByBlock", Checked = Equals(cur, "ByBlock"), Radio = true, Action = () => _host.ApplyProperty("linetype", "ByBlock") });
                items.Add(new MenuItem { Separator = true });
                foreach (var lt in d.Linetypes.Values)
                {
                    var n = lt.Name;
                    items.Add(new MenuItem
                    {
                        Label = n,
                        Icon = MenuIcon.Lt(lt.Pattern.Select(v => (float)v).ToArray()),
                        Checked = Equals(cur, n),
                        Radio = true,
                        Action = () => _host.ApplyProperty("linetype", n),
                    });
                }
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem { Label = "Load linetypes...", Icon = MenuIcon.FromName("lineweight"), Action = () => _host.RunCommand("LINETYPE", null) });
                break;
            }
            case "lineweight":
            {
                var cur = hasSel ? SelectionValue("lineweight").Value : hd.Clweight;
                var all = new List<int> { Schema.LwByLayer, Schema.LwByBlock, Schema.LwDefault };
                all.AddRange(Schema.Lineweights);
                foreach (var w in all)
                {
                    var ww = w;
                    items.Add(new MenuItem
                    {
                        Label = PropertySpecs.LwLabel(w),
                        Icon = MenuIcon.Lw(w),
                        Checked = cur is int cv && cv == w,
                        Radio = true,
                        Action = () => _host.ApplyProperty("lineweight", ww),
                    });
                }
                break;
            }
            case "textStyle":
                foreach (var name in d.TextStyles.Keys)
                {
                    var n = name;
                    items.Add(new MenuItem { Label = n, Checked = hd.TextStyle == n, Radio = true, Action = () => _host.ApplyStyle("textStyle", n) });
                }
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem { Label = "Manage text styles...", Icon = MenuIcon.FromName("text-style"), Action = () => _host.RunCommand("STYLE", null) });
                break;
            case "dimStyle":
                foreach (var name in d.DimStyles.Keys)
                {
                    var n = name;
                    items.Add(new MenuItem { Label = n, Checked = hd.DimStyle == n, Radio = true, Action = () => _host.ApplyStyle("dimStyle", n) });
                }
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem { Label = "Manage dimension styles...", Icon = MenuIcon.FromName("dim-style"), Action = () => _host.RunCommand("DIMSTYLE", null) });
                break;
            case "textHeight":
                foreach (var v in new double[] { 1, 1.8, 2.5, 3.5, 5, 7, 10, 14, 20 })
                {
                    var vv = v;
                    items.Add(new MenuItem { Label = v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture), Checked = Math.Abs(hd.TextHeight - v) < 1e-9, Radio = true, Action = () => _host.ApplyStyle("textHeight", vv) });
                }
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem { Label = "Other...", Action = () => _host.PromptTextHeight() });
                break;
        }
        MenuPopup.ShowMenu(_host.HostForm, items, new Rectangle(anchor.X, anchor.Y, anchor.Width, anchor.Height));
    }

    // Menus -----------------------------------------------------------------

    private void ShowMoreMenu(List<RibbonMore> more, RectangleF rect)
    {
        Tooltips.Hide();
        var items = new List<MenuItem>();
        foreach (var m in more)
        {
            var def = _host.FindCommand(m.Cmd!);
            items.Add(new MenuItem
            {
                Label = m.Label ?? def?.Label ?? m.Cmd,
                Icon = MenuIcon.FromName(m.Icon ?? def?.Icon),
                Action = () => Run(m.Cmd!, m.Args),
            });
        }
        var anchor = ScreenRect(rect);
        MenuPopup.ShowMenu(_host.HostForm, items, anchor);
    }

    private void ShowVariants(RibbonCmd cmd, RectangleF arrow)
    {
        Tooltips.Hide();
        var items = new List<MenuItem>();
        var list = cmd.Variants!;
        for (var i = 0; i < list.Count; i++)
        {
            var v = list[i];
            var idx = i;
            var def = _host.FindCommand(v.Cmd ?? cmd.Cmd);
            items.Add(new MenuItem
            {
                Label = v.Label ?? "",
                Icon = MenuIcon.FromName(v.Icon ?? def?.Icon),
                Action = () =>
                {
                    _choices[cmd.Cmd] = idx;
                    Invalidate();
                    Run(v.Cmd ?? cmd.Cmd, v.Args);
                },
            });
        }
        MenuPopup.ShowMenu(_host.HostForm, items, ScreenRect(arrow));
    }

    private Rectangle ScreenRect(RectangleF css)
    {
        var s = ChromeStyle.Scale(this);
        var p = PointToScreen(new Point((int)Math.Round(css.X * s), (int)Math.Round(css.Bottom * s)));
        return new Rectangle(p.X, p.Y, (int)Math.Round(css.Width * s), (int)Math.Round(css.Height * s));
    }

    private void Run(string cmd, object? args) => _host.RunCommand(cmd, args);

    internal static string? Shortcut(string cmd) => cmd switch
    {
        "UNDO" => "Ctrl+Z",
        "REDO" => "Ctrl+Y",
        "COPYCLIP" => "Ctrl+C",
        "CUTCLIP" => "Ctrl+X",
        "PASTECLIP" => "Ctrl+V",
        "SELECTALL" => "Ctrl+A",
        "PROPERTIES" => "Ctrl+1",
        "SAVE" => "Ctrl+S",
        "OPEN" => "Ctrl+O",
        "NEW" => "Ctrl+N",
        "PLOT" => "Ctrl+P",
        "COPYBASE" => "Ctrl+Shift+C",
        _ => null,
    };

    private static string AliasSuffix(CommandDef d)
    {
        var alias = d.Aliases?.FirstOrDefault(a => a.Length <= 4);
        return alias != null ? $" ({alias})" : "";
    }

    // Hatch tab -------------------------------------------------------------

    private void DrawHatch(UiGraphics g, UiTheme theme, float w, float y)
    {
        var st = _hatch!;
        var x = 0f;
        // Boundaries panel
        x = HatchBoundaries(g, theme, x, y);
        // Pattern gallery panel
        x = HatchPatternPanel(g, theme, x, y);
        // Properties panel
        x = HatchProperties(g, theme, x, y);
        // Close panel
        HatchClose(g, theme, x, y);
        PositionHatchEditors();
    }

    private float HatchPanelBase(UiGraphics g, UiTheme theme, float x, float y, string title, float width, Action<UiGraphics, float, float> draw)
    {
        using (var brush = new SolidBrush(theme.BgChrome)) g.FillRectangle(brush, x, y, width, BodyH);
        using (var pen = new Pen(theme.Border)) g.DrawLine(pen, x + width - 0.5f, y, x + width - 0.5f, y + BodyH);
        draw(g, x, y);
        var font = ChromeStyle.Ui(11);
        var tw = ChromeStyle.Measure(g, title, font).Width;
        ChromeStyle.Text(g, title, font, theme.FgFaint,
            new RectangleF(x, y + BodyH - TitleH, width, TitleH), StringAlignment.Center);
        return x + width;
    }

    private float HatchBoundaries(UiGraphics g, UiTheme theme, float x, float y)
    {
        var buttons = new (string Label, string Icon, Action Act)[]
        {
            ("Pick Points", "hatch", () => _host.FocusCanvas()),
            ("Select", "select-all", () => _host.SubmitLine("S")),
            ("Undo Last", "undo", () => _host.SubmitLine("U")),
        };
        var width = 3 * 66 + 2 * 2 + 9;
        return HatchPanelBase(g, theme, x, y, "Boundaries", width, (gg, px, py) =>
        {
            var bx = px + 4;
            foreach (var (label, icon, act) in buttons)
            {
                var r = new RectangleF(bx, py + 4, 66, 70);
                var tag = "hatch:" + label;
                if (_hover?.Tag as string == tag) ChromeStyle.Fill(g, r, 6, theme.BgHover);
                var tones = RibbonIconStyle.TonesFor(icon);
                var palette = RibbonIconStyle.PaletteFor(theme);
                ChromeStyle.Icon(g, icon, new RectangleF(r.X + (r.Width - 30) / 2, r.Y + 5, 30, 30), theme.Fg,
                    palette, tones, RibbonIconStyle.RibbonLargeStrokeScale);
                ChromeStyle.Text(g, label, ChromeStyle.Ui(11), theme.Fg, new RectangleF(r.X + 2, r.Y + 38, r.Width - 4, 14), StringAlignment.Center);
                _regions.Add(new Region { Rect = r, Tag = tag, Tip = new TipSpec(label), Click = act });
                bx += 68;
            }
        });
    }

    private float HatchPatternPanel(UiGraphics g, UiTheme theme, float x, float y)
    {
        var patterns = HatchPattern.Patterns;
        var cols = (patterns.Length + 1) / 2;
        var gridW = Math.Min(420, cols * 49 + 4);
        var width = gridW + 9;
        return HatchPanelBase(g, theme, x, y, "Pattern", width, (gg, px, py) =>
        {
            var clip = new RectangleF(px + 4, py + 2, gridW, 70);
            var state = gg.Save();
            gg.SetClip(clip);
            _hatchMaxScroll = Math.Max(0, cols * 49 - gridW + 4);
            _hatchScroll = Math.Clamp(_hatchScroll, 0, _hatchMaxScroll);
            for (var i = 0; i < patterns.Length; i++)
            {
                var col = i / 2;
                var row = i % 2;
                var r = new RectangleF(px + 4 + col * 49 - _hatchScroll, py + 2 + row * 35, 46, 34);
                var p = patterns[i];
                var tag = "hatchpat:" + p.Name;
                var hot = _hover?.Tag as string == tag;
                ChromeStyle.Box(g, r, 4, theme.BgInput, hot ? theme.BorderStrong : theme.Border);
                DrawHatchSwatch(g, theme, new RectangleF(r.X + 1, r.Y + 1, 44, 32), p);
                if (_hatch!.Pattern == p.Name)
                {
                    using var pen = new Pen(theme.Accent, 2);
                    g.DrawRectangle(pen, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                }
                _regions.Add(new Region
                {
                    Rect = r,
                    Tag = tag,
                    Tip = new TipSpec(p.Name, p.Description),
                    Click = () =>
                    {
                        _hatch!.Pattern = p.Name;
                        _hatchRefresh?.Invoke();
                        Invalidate();
                    },
                });
            }
            gg.Restore(state);
        });
    }

    private static void DrawHatchSwatch(UiGraphics g, UiTheme theme, RectangleF r, HatchPattern p)
    {
        if (p.Name == "SOLID")
        {
            using var brush = new SolidBrush(ChromeStyle.Mixed(theme.Fg, theme.BgInput, 0.35f));
            g.FillRectangle(brush, r);
            return;
        }
        var state = g.Save();
        g.SetClip(r);
        using var pen = new Pen(ChromeStyle.Mixed(theme.Fg, theme.BgInput, 0.35f), 1);
        var spacing = 0.0;
        foreach (var f in p.Families) spacing = Math.Max(spacing, Math.Abs(f.Dy));
        var k = spacing > 0 ? Math.Min(4, 4 / spacing) : 1;
        var center = new PointF(r.X + r.Width / 2, r.Y + r.Height / 2);
        var reach = r.Width + r.Height;
        foreach (var f in p.Families)
        {
            var a = f.Angle * Math.PI / 180.0;
            double dx, dy;
            if (Math.Abs(f.Dy) < 1e-9)
            {
                // Horizontal family: lines run along the family angle.
                dx = Math.Cos(a);
                dy = Math.Sin(a);
                var nx = -dy;
                var ny = dx;
                var gap = (float)(Math.Abs(f.Dx) * k);
                if (gap < 2) gap = 4;
                for (var t = -reach; t <= reach; t += gap)
                {
                    var ox = center.X + nx * t;
                    var oy = center.Y + ny * t;
                    g.DrawLine(pen, (float)(ox - dx * reach), (float)(oy - dy * reach), (float)(ox + dx * reach), (float)(oy + dy * reach));
                }
            }
            else
            {
                var gap = (float)(Math.Abs(f.Dy) * k);
                var px = -Math.Sin(a);
                var py = Math.Cos(a);
                for (var t = -reach; t <= reach; t += gap)
                {
                    var ox = center.X + px * t;
                    var oy = center.Y + py * t;
                    g.DrawLine(pen, (float)(ox - Math.Cos(a) * reach), (float)(oy - Math.Sin(a) * reach),
                        (float)(ox + Math.Cos(a) * reach), (float)(oy + Math.Sin(a) * reach));
                }
            }
        }
        g.Restore(state);
    }

    private float HatchProperties(UiGraphics g, UiTheme theme, float x, float y)
    {
        var width = 158f;
        return HatchPanelBase(g, theme, x, y, "Properties", width, (gg, px, py) =>
        {
            _scaleRect = new RectangleF(px + 12, py + 14, 84, 22);
            _angleRect = new RectangleF(px + 12, py + 44, 84, 22);
            ChromeStyle.Text(gg, "Scale", ChromeStyle.Ui(12), theme.FgMuted, new RectangleF(px + 8, py + 14, 46, 22));
            ChromeStyle.Text(gg, "Angle", ChromeStyle.Ui(12), theme.FgMuted, new RectangleF(px + 8, py + 44, 46, 22));
        });
    }

    private float HatchClose(UiGraphics g, UiTheme theme, float x, float y)
    {
        var width = 82f;
        return HatchPanelBase(g, theme, x, y, "Close", width, (gg, px, py) =>
        {
            var r = new RectangleF(px + 4, py + 4, 74, 70);
            var tag = "hatch:Close Hatch";
            if (_hover?.Tag as string == tag) ChromeStyle.Fill(gg, r, 6, theme.BgHover);
            ChromeStyle.Icon(gg, "check", new RectangleF(r.X + (r.Width - 30) / 2, r.Y + 5, 30, 30), theme.Fg,
                RibbonIconStyle.PaletteFor(theme), RibbonIconStyle.TonesFor("check"), RibbonIconStyle.RibbonLargeStrokeScale);
            ChromeStyle.Text(gg, "Close Hatch", ChromeStyle.Ui(11), theme.Fg, new RectangleF(r.X + 2, r.Y + 38, r.Width - 4, 14), StringAlignment.Center);
            _regions.Add(new Region { Rect = r, Tag = tag, Tip = new TipSpec("Close Hatch"), Click = () => _host.SubmitLine("") });
        });
    }

    private void PositionHatchEditors()
    {
        if (_hatch == null || _collapsed) return;
        var s = ChromeStyle.Scale(this);
        _scaleBox ??= MakeHatchBox(() => _hatch?.Scale.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "1",
            v =>
            {
                if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0)
                {
                    _hatch!.Scale = d;
                    _hatchRefresh?.Invoke();
                    return true;
                }
                return false;
            });
        _angleBox ??= MakeHatchBox(() => (_hatch == null ? 0 : _hatch.Angle).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
            v =>
            {
                if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
                {
                    _hatch!.Angle = d;
                    _hatchRefresh?.Invoke();
                    return true;
                }
                return false;
            });
        PlaceBox(_scaleBox, _scaleRect, s);
        PlaceBox(_angleBox, _angleRect, s);
        if (!_scaleBox.Focused)
            _scaleBox.Text = _hatch.Scale.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        if (!_angleBox.Focused)
            _angleBox.Text = _hatch.Angle.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
    }

    private TextBox MakeHatchBox(Func<string> get, Func<string, bool> set)
    {
        var box = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = ThemeManager.Active.BgInput,
            ForeColor = ThemeManager.Active.Fg,
            Text = get(),
        };
        box.KeyDown += (_, e) =>
        {
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Enter)
            {
                if (!set(box.Text)) box.Text = get();
                _host.FocusCanvas();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                if (box.Text != get()) box.Text = get();
                else
                {
                    _host.Ed.CancelAll();
                    _host.FocusCanvas();
                }
            }
            else
            {
                e.SuppressKeyPress = false;
            }
        };
        box.Leave += (_, _) =>
        {
            if (!set(box.Text)) box.Text = get();
        };
        Controls.Add(box);
        return box;
    }

    private void PlaceBox(TextBox box, RectangleF css, float s)
    {
        box.Visible = true;
        box.Font = ChromeStyle.Ui(12);
        box.Bounds = new Rectangle((int)(css.X * s), (int)(css.Y * s), (int)(css.Width * s), (int)(css.Height * s));
        box.BringToFront();
    }

    private void CloseHatchEditors(bool save)
    {
        foreach (var box in new[] { _scaleBox, _angleBox })
        {
            if (box == null) continue;
            box.Visible = false;
        }
        if (!save) return;
        if (_scaleBox is { Visible: false } && _hatch != null) { /* value already applied on events */ }
    }

    // Input -----------------------------------------------------------------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var hit = Hit(p, out var onArrow);
        var changed = !ReferenceEquals(hit, _hover) || (hit != null && onArrow != _hoverArrow);
        _hover = hit;
        _hoverArrow = onArrow;
        if (changed) Invalidate();
        if (hit?.Tip != null) Tooltips.Hover(this, hit.Tip, Cursor.Position);
        else Tooltips.Hide();
        base.OnMouseMove(e);
    }

    private bool _hoverArrow;

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = null;
        _hoverArrow = false;
        Tooltips.Hide();
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            var s = ChromeStyle.Scale(this);
            _pressed = Hit(new PointF(e.X / s, e.Y / s), out _pressedArrow);
            _pressPoint = e.Location;
        }
        base.OnMouseDown(e);
    }

    private bool _pressedArrow;
    private Point _pressPoint;

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var hit = Hit(new PointF(e.X / s, e.Y / s), out var arrow);
        var drag = Math.Abs(e.X - _pressPoint.X) + Math.Abs(e.Y - _pressPoint.Y) > 4;
        _pressed = null;
        if (hit != null && !drag)
        {
            Tooltips.Hide();
            if (arrow && hit.ArrowClick != null) hit.ArrowClick();
            else hit.Click?.Invoke();
        }
    }

    private Region? Hit(PointF p, out bool onArrow)
    {
        onArrow = false;
        for (var i = _regions.Count - 1; i >= 0; i--)
        {
            var r = _regions[i];
            if (!r.Rect.Contains(p)) continue;
            if (r.HasArrow && r.Arrow.Contains(p))
            {
                onArrow = true;
                return r;
            }
            return r;
        }
        return null;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_active == RibbonDef.HatchTabId && _hatch != null)
        {
            _hatchScroll = Math.Clamp(_hatchScroll - e.Delta / 2f, 0, _hatchMaxScroll);
            Invalidate();
            return;
        }
        var total = LastTotalWidth;
        var w = Width / ChromeStyle.Scale(this);
        if (total > w + 1)
        {
            _scrollX = Math.Clamp(_scrollX - e.Delta / 2f, 0, total - w);
            Invalidate();
            return;
        }
        base.OnMouseWheel(e);
    }

    // Collapsed flyout ------------------------------------------------------

    private RibbonFlyout? _flyout;

    private void ShowFlyout()
    {
        if (!_collapsed) return;
        _flyout?.Close();
        _flyout = new RibbonFlyout(this);
        var screen = PointToScreen(Point.Empty);
        var s = ChromeStyle.Scale(this);
        _flyout.Bounds = new Rectangle(screen.X, screen.Y + Height, Width, (int)(BodyH * s));
        _flyout.Show(_host.HostForm);
    }

    internal void PaintFlyout(UiGraphics g, int width, int height)
    {
        var s = g.DpiX / 96f;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        g.ScaleTransform(s, s);
        var w = width / s;
        var saved = _regions.ToList();
        _regions.Clear();
        DrawBody(g, ModuleTheme.Ui(ModuleKind.TwoD), w, 0);
        _regions.Clear();
        _regions.AddRange(saved);
    }

    internal void FlyoutMouseUp(Point p)
    {
        var s = ChromeStyle.Scale(this);
        var hit = Hit(new PointF(p.X / s, p.Y / s), out var arrow);
        if (hit == null) return;
        if (arrow && hit.ArrowClick != null) hit.ArrowClick();
        else hit.Click?.Invoke();
        if (hit.Tag is string tag && tag.StartsWith("tab:", StringComparison.Ordinal))
            _flyout?.Close();
    }

    internal bool CloseFlyout()
    {
        var flyout = _flyout;
        _flyout = null;
        if (flyout == null || flyout.IsDisposed) return false;
        var open = flyout.Visible;
        flyout.Close();
        return open;
    }
}

internal sealed class RibbonFlyout : Form
{
    private readonly RibbonControl _ribbon;

    public RibbonFlyout(RibbonControl ribbon)
    {
        _ribbon = ribbon;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = ModuleTheme.Ui(ModuleKind.TwoD).BgChrome;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        _ribbon.PaintFlyout(e.Graphics, Width, Height);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _ribbon.FlyoutMouseUp(e.Location);
        base.OnMouseUp(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }
}

/// <summary>The layer combo's menu: flag toggles, swatches, current mark.</summary>
internal sealed class LayerMenuPopup : Form
{
    private readonly IRibbonHost _host;
    private readonly Action _refresh;
    private readonly List<(string Name, Layer Layer)> _layers;
    private readonly UiTheme _theme = ThemeManager.Active;
    private int _hot = -1;
    private float _scroll;
    private float _maxScroll;
    private readonly bool _hasSel;
    private readonly int _width;
    private readonly int _listTop = 4;
    private readonly int _visibleList = 340;
    private string? _focusKey;

    private LayerMenuPopup(IRibbonHost host, Action refresh, string? focusKey)
    {
        _host = host;
        _refresh = refresh;
        _focusKey = focusKey;
        var d = host.ActiveDrawing!;
        _layers = d.Layers.Values
            .OrderBy(l => l.Name == "0" ? "" : l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(l => (l.Name, l))
            .ToList();
        _hasSel = host.Ed.Selection.Count > 0;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = _theme.BgElev;
        _width = Math.Max(300, 300);
        EnableRoundedCorners(6f);
    }

    public static void Show(IRibbonHost host, Rectangle anchor, Action refresh)
    {
        var menu = Build(host, refresh, null);
        menu.Height = menu.TotalHeight();
        menu.Place(anchor);
        menu.Show(host.HostForm);
        menu.Focus();
    }

    private static LayerMenuPopup Build(IRibbonHost host, Action refresh, string? focusKey)
    {
        var m = new LayerMenuPopup(host, refresh, focusKey);
        m.ComputeSize();
        return m;
    }

    private void ComputeSize()
    {
        var s = ChromeStyle.Scale(this);
        var listH = Math.Min(_visibleList, _layers.Count * 30 + 8);
        var total = _listTop + listH + 9 + 30 + 4;
        Size = new Size((int)(_width * s), (int)(total * s));
        _maxScroll = Math.Max(0, _layers.Count * 30 + 8 - listH + 8);
        MinimumSize = Size;
    }

    private int TotalHeight() => Height;

    private void Place(Rectangle anchor)
    {
        var screen = Screen.FromPoint(anchor.Location).WorkingArea;
        var x = anchor.Left;
        var y = anchor.Bottom + 2;
        if (y + Height > screen.Bottom - 8 && anchor.Top - Height - 2 > screen.Top + 8)
            y = anchor.Top - Height - 2;
        x = Math.Max(screen.Left + 8, Math.Min(x, screen.Right - Width - 8));
        y = Math.Max(screen.Top + 8, Math.Min(y, screen.Bottom - Height - 8));
        Location = new Point(x, y);
    }

    private int RowAt(PointF p)
    {
        if (p.Y < _listTop || p.Y > _listTop + _listVisibleHeight) return -1;
        var idx = (int)((p.Y - _listTop + _scroll) / 30);
        return idx >= 0 && idx < _layers.Count ? idx : -1;
    }

    private float _listVisibleHeight => Math.Min(_visibleList, _layers.Count * 30 + 8);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        g.Clear(_theme.BgElev);
        ChromeStyle.Stroke(g, new RectangleF(0, 0, Width / s, Height / s), 6, _theme.BorderStrong);
        var font = ChromeStyle.Ui(12);
        var listH = _listVisibleHeight;
        var clip = g.Save();
        g.SetClip(new RectangleF(4, _listTop, Width / s - 8, listH));
        for (var i = 0; i < _layers.Count; i++)
        {
            var (name, layer) = _layers[i];
            var y = _listTop + i * 30 - _scroll;
            if (y + 30 < _listTop || y > _listTop + listH) continue;
            var row = new RectangleF(4, y, Width / s - 8, 30);
            if (i == _hot) ChromeStyle.Fill(g, row, 4, _theme.AccentSoft);
            var x = row.X + 2;
            ToggleIcon(g, "eye", !layer.On, x, row.Y, name, "on", layer.On);
            x += 24;
            ToggleIcon(g, "freeze", layer.Frozen, x, row.Y, name, "frozen", layer.Frozen);
            x += 24;
            ToggleIcon(g, "lock", layer.Locked, x, row.Y, name, "locked", layer.Locked);
            x += 24 + 2;
            var c = Colors.Palette[layer.Color is >= 1 and <= 255 ? layer.Color : 7];
            ChromeStyle.Box(g, new RectangleF(x, row.Y + 8, 14, 14), 2, Color.FromArgb(c.R, c.G, c.B), Color.FromArgb(120, _theme.Fg));
            x += 14 + 8;
            var current = name == _host.ActiveDrawing!.Header.Clayer;
            var isCurrent = current && !_hasSel;
            var badgeW = isCurrent ? ChromeStyle.Measure(g, "Current", ChromeStyle.Ui(11)).Width + 12 : 0;
            ChromeStyle.Text(g, name, font, _theme.Fg, new RectangleF(x, row.Y, row.Width - (x - row.X) - badgeW - 8, 30));
            if (isCurrent)
            {
                var br = new RectangleF(row.Right - 8 - badgeW, row.Y + 7, badgeW, 16);
                ChromeStyle.Fill(g, br, 8, _theme.AccentSoft);
                ChromeStyle.Text(g, "Current", ChromeStyle.Ui(11), _theme.AccentText, br, StringAlignment.Center);
            }
            var tag = "row:" + i;
            if (_focusKey == tag) ChromeStyle.Stroke(g, row, 4, _theme.Focus, 2);
        }
        g.Restore(clip);
        var by = Height / s - 4 - 30;
        ChromeStyle.Text(g, "Layer properties...", font, _theme.Fg,
            new RectangleF(10, by, Width / s - 20, 30));
        if (_hot == -2) ChromeStyle.Fill(g, new RectangleF(4, by, Width / s - 8, 30), 4, _theme.AccentSoft);
        ChromeStyle.Icon(g, "layer-props", new RectangleF(4 + 4, by + 7, 16, 16), _theme.FgMuted);
        using var sep = new Pen(_theme.Border);
        g.DrawLine(sep, 6, by - 5, Width / s - 6, by - 5);
    }

    private void ToggleIcon(UiGraphics g, string name, bool off, float x, float y, string layer, string prop, bool value)
    {
        var icon = name switch
        {
            "eye" => value ? "eye" : "eye-off",
            "freeze" => value ? "freeze" : "thaw",
            _ => value ? "lock" : "unlock",
        };
        var r = new RectangleF(x, y + 3, 22, 24);
        var tag = "t:" + layer + ":" + prop;
        if (_hoverTag == tag) ChromeStyle.Fill(g, r, 4, _theme.BgHover);
        if (_focusKey == tag) ChromeStyle.Stroke(g, r, 4, _theme.Focus, 2);
        ChromeStyle.Icon(g, icon, new RectangleF(r.X + 4, r.Y + 4, 15, 15), value ? _theme.FgMuted : _theme.FgFaint);
    }

    private string? _hoverTag;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var row = RowAt(p);
        var newTag = row >= 0 ? "row:" + row : null;
        if (row >= 0)
        {
            var x = 4 + 2;
            if (p.X >= x && p.X < x + 22) newTag = "t:" + _layers[row].Name + ":on";
            else if (p.X >= x + 24 && p.X < x + 46) newTag = "t:" + _layers[row].Name + ":frozen";
            else if (p.X >= x + 48 && p.X < x + 70) newTag = "t:" + _layers[row].Name + ":locked";
            else newTag = "row:" + row;
        }
        var by = Height / s - 4 - 30;
        if (p.Y >= by && p.Y <= by + 30) newTag = "props";
        if (newTag != _hoverTag || row != _hot)
        {
            _hoverTag = newTag;
            _hot = row;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverTag = null;
        _hot = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var by = Height / s - 4 - 30;
        if (p.Y >= by && p.Y <= by + 30)
        {
            Close();
            _host.RunCommand("LAYER", null);
            return;
        }
        var row = RowAt(p);
        if (row < 0) return;
        var (name, layer) = _layers[row];
        if (_hoverTag?.StartsWith("t:", StringComparison.Ordinal) == true)
        {
            var prop = _hoverTag.Split(':').Last();
            var next = prop switch
            {
                "on" => !layer.On,
                "frozen" => !layer.Frozen,
                _ => !layer.Locked,
            };
            _host.SetLayerProp(name, prop, next);
            _focusKey = "t:" + name + ":" + prop;
            BuildAgain();
            return;
        }
        Close();
        if (_hasSel) _host.ApplyProperty("layer", name);
        else _host.SetCurrentLayer(name);
    }

    private void BuildAgain()
    {
        // Same size and position; just repaint with the new layer state.
        Invalidate();
        _refresh();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _scroll = Math.Clamp(_scroll - e.Delta / 2f, 0, _maxScroll);
        Invalidate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }
}
