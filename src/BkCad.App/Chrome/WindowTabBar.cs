// The tab strip a workspace module puts above its documents when more than one
// window is open: one tab per window (icon, name, modified dot, close button)
// and a "+" button for an empty window.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal readonly record struct WindowTabInfo(string Title, string Icon, bool Dirty, bool Active);

/// <summary>What a WindowTabBar shows and what its clicks do; implemented by each multi-window module.</summary>
internal interface IWindowTabSource
{
    IReadOnlyList<WindowTabInfo> WindowTabs { get; }
    void ActivateWindowTab(int index);
    void CloseWindowTab(int index);
    void NewWindowTab();
    void CloseOtherWindowTabs(int index);
    void CloseAllWindowTabs();
    void DetachWindowTab(int index, Point? screenPoint);
}

internal sealed class WindowTabBar : Control
{
    public const float HeightCss = 30f;
    private const float H = HeightCss;
    private const float TabMax = 220;
    private readonly IWindowTabSource _source;

    /// <summary>Which module's accent tints the strip.</summary>
    public ModuleKind Module { get; set; } = ModuleKind.TwoD;
    private readonly List<(RectangleF Rect, int Index, string Title)> _tabs = new();
    private readonly TabDragGesture _drag;
    private int _hot = -1;
    private int _hotClose = -1;
    private RectangleF _newRect;
    private TabBarCloseAllButton _closeAll;
    private float _scrollX;
    private float _contentWidth;

    public WindowTabBar(IWindowTabSource source)
    {
        _source = source;
        _drag = new TabDragGesture(this);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = Width / s;
        var dark = ThemeManager.Active.IsDark;
        var soft = ModuleTheme.Soft(Module, dark);
        var hoverCol = ModuleTheme.Mix(ThreeD.ThreeDTheme.Color("--hover"), soft, 0.28f);
        var borderCol = ModuleTheme.Mix(ThreeD.ThreeDTheme.Color("--border"), soft, 0.30f);
        var chromeCol = ModuleTheme.Surface(ThreeD.ThreeDTheme.Color("--chrome"), Module, dark, chrome: true);
        using (var bg = new SolidBrush(chromeCol)) g.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(borderCol)) g.DrawLine(pen, 0, H - 0.5f, w, H - 0.5f);
        _tabs.Clear();
        var font = ChromeStyle.Ui(12);
        _closeAll.Layout(font, w, H);
        var contentRight = Math.Max(0, _closeAll.Rect.X - 4);
        var state = g.Save();
        g.SetClip(new RectangleF(0, 0, contentRight, H));
        var x = 6f - _scrollX;
        var tabs = _source.WindowTabs;
        for (var i = 0; i < tabs.Count; i++)
        {
            var info = tabs[i];
            var name = info.Title;
            var dirty = info.Dirty;
            var isActive = info.Active;
            const float fixedW = 8 + 14 + 6 + 6 + 22 + 4;
            var nameW = Math.Min(TabMax - fixedW - (dirty ? 13 : 0), ChromeStyle.Measure(g, name, font).Width);
            var tw = fixedW + nameW + (dirty ? 13 : 0);
            var tab = new RectangleF(x, 0, tw, H);
            if (i == _hot || i == _drag.DragTab)
                using (var hover = new SolidBrush(hoverCol)) g.FillRectangle(hover, tab);
            if (isActive && i != _drag.DragTab)
                ChromeStyle.Fill(g, new RectangleF(tab.X, H - 2, tab.Width, 2), 0, ModuleTheme.Ink(Module, dark));
            var tx = tab.X + 8;
            ChromeStyle.Icon(g, info.Icon, new RectangleF(tx, (H - 14) / 2f, 14, 14),
                ThreeD.ThreeDTheme.Color(isActive ? "--text-2" : "--text-3"));
            tx += 14 + 6;
            ChromeStyle.Text(g, name, font, ThreeD.ThreeDTheme.Color(isActive ? "--text" : "--text-2"),
                new RectangleF(tx, 0, nameW + 1, H - 2));
            tx += nameW + 6;
            if (dirty)
            {
                using var dot = new SolidBrush(ThreeD.ThreeDTheme.Color("--text-2"));
                g.FillEllipse(dot, tx, (H - 7) / 2f, 7, 7);
            }
            var close = new RectangleF(tab.Right - 26, (H - 22) / 2f, 22, 22);
            if (i == _hotClose) ChromeStyle.Fill(g, close, 4, hoverCol);
            ChromeStyle.Icon(g, "x", new RectangleF(close.X + 4, close.Y + 4, 14, 14),
                ThreeD.ThreeDTheme.Color(i == _hotClose ? "--text" : "--text-2"));
            _tabs.Add((tab, i, name));
            x = tab.Right + 2;
        }
        _newRect = new RectangleF(x, (H - 26) / 2f, 26, 26);
        if (_hot == -2) ChromeStyle.Fill(g, _newRect, 4, hoverCol);
        ChromeStyle.Icon(g, "plus", new RectangleF(_newRect.X + 5, _newRect.Y + 5, 16, 16),
            ThreeD.ThreeDTheme.Color("--text-2"));
        _contentWidth = _newRect.Right + 6 + _scrollX;
        g.Restore(state);
        _closeAll.Paint(g, font, _hot == -3,
            ModuleTheme.Mix(chromeCol, hoverCol, 0.45f), hoverCol, borderCol,
            ThreeD.ThreeDTheme.Color("--text-2"), ThreeD.ThreeDTheme.Color("--text"));
    }

    private int Hit(PointF p, out bool onClose)
    {
        onClose = false;
        _closeAll.Layout(ChromeStyle.Ui(12), Width / ChromeStyle.Scale(this), Height / ChromeStyle.Scale(this));
        if (_closeAll.Contains(p)) return -3;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var rect = _tabs[i].Rect;
            if (!rect.Contains(p)) continue;
            if (p.X >= rect.Right - 26) onClose = true;
            return i;
        }
        if (_newRect.Contains(p)) return -2;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag.Armed && (e.LeftButton & MouseButtons.Left) != 0)
        {
            if (_drag.Move(PointToScreen(e.Location)))
            {
                _hot = -1;
                _hotClose = -1;
                Tooltips.Hide();
                return;
            }
        }
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var index = Hit(p, out var onClose);
        var hover = index >= 0 && !onClose ? index : index < 0 ? index : -1;
        var hoverClose = onClose ? index : -1;
        if (hover != _hot || hoverClose != _hotClose)
        {
            _hot = hover;
            _hotClose = hoverClose;
            Invalidate();
        }
        if (index == -2) Tooltips.Hover(this, new TipSpec(Loc.T("New window")), PointToScreen(e.Location));
        else if (index == -3) Tooltips.Hover(this, new TipSpec(Loc.T(TabBarCloseAllButton.Label)), PointToScreen(e.Location));
        else if (onClose && index >= 0)
            Tooltips.Hover(this, new TipSpec(Loc.F("Close {0}", _tabs[index].Title)), PointToScreen(e.Location));
        else Tooltips.Hide();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = -1;
        _hotClose = -1;
        Tooltips.Hide();
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        _drag.Cancel();
        base.OnMouseCaptureChanged(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _drag.Armed)
        {
            var screen = PointToScreen(e.Location);
            var dragged = _drag.End(out var draggedIndex);
            if (dragged)
            {
                var ds = ChromeStyle.Scale(this);
                var dp = new PointF(e.X / ds, e.Y / ds);
                var inside = dp.X >= 0 && dp.Y >= 0 && dp.X <= Width / ds && dp.Y <= H;
                if (!inside) _source.DetachWindowTab(draggedIndex, screen);
                return;
            }
        }
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var index = Hit(p, out var onClose);
        if (e.Button == MouseButtons.Middle)
        {
            if (index >= 0) _source.CloseWindowTab(_tabs[index].Index);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (index == -3)
        {
            _source.CloseAllWindowTabs();
            return;
        }
        if (index == -2)
        {
            _source.NewWindowTab();
            return;
        }
        if (index < 0) return;
        if (onClose) _source.CloseWindowTab(_tabs[index].Index);
        else _source.ActivateWindowTab(_tabs[index].Index);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        if (e.Button == MouseButtons.Right)
        {
            var index = Hit(p, out _);
            if (index >= 0) ShowTabMenu(_tabs[index]);
            return;
        }
        if (e.Button == MouseButtons.Left)
        {
            var index = Hit(p, out var onClose);
            if (index >= 0 && !onClose) _drag.Press(index, PointToScreen(e.Location));
        }
    }

    private void ShowTabMenu((RectangleF Rect, int Index, string Title) tab)
    {
        Tooltips.Hide();
        var owner = FindForm();
        if (owner == null) return;
        var s = ChromeStyle.Scale(this);
        var p = PointToScreen(new Point((int)(tab.Rect.X * s), (int)(tab.Rect.Bottom * s)));
        var items = new List<MenuItem>
        {
            new() { Label = Loc.T("Open in new window"), Icon = MenuIcon.FromName("app-window"), Action = () => _source.DetachWindowTab(tab.Index, null) },
            new() { Separator = true },
            new() { Label = Loc.T("Close"), Icon = MenuIcon.FromName("x"), Action = () => _source.CloseWindowTab(tab.Index) },
            new() { Label = Loc.T("Close Others"), Action = () => _source.CloseOtherWindowTabs(tab.Index) },
        };
        MenuPopup.ShowMenu(owner, items, new Rectangle(p.X, p.Y, (int)(tab.Rect.Width * s), (int)(tab.Rect.Height * s)),
            theme: ThreeD.ThreeDTheme.Ui());
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var w = Width / s;
        _closeAll.Layout(ChromeStyle.Ui(12), w, Height / s);
        var usable = Math.Max(0, _closeAll.Rect.X - 4);
        var max = Math.Max(0, _contentWidth - usable);
        _scrollX = Math.Clamp(_scrollX - e.Delta / 2f, 0, max);
        Invalidate();
    }
}
