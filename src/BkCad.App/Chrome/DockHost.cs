// Right-hand palette dock, restyled after
// reference/everything/src/cad/src/styles/panels.css (AGPL-3.0-only):
// 34px head with palette tabs and a close button, a resize grip on the left
// edge, and the existing Properties and Layers palette controls inside.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal interface IDockHost
{
    /// <summary>The control for a palette id, created once and reused.</summary>
    Control? PaletteControl(string id);
    string PaletteTitle(string id);
    bool PaletteWide(string id);
    void DockPanelsChanged();
    /// <summary>A drag of the resize grip ended (the width is kept between runs).</summary>
    void DockResized();
}

internal sealed class DockHost : Control
{
    private const float HeadH = 34;

    private readonly IDockHost _host;
    private readonly List<string> _open = new();
    private string? _active;
    private Control? _body;
    private int _hotTab = -1;
    private int _hotClose = -1;
    private bool _resizing;
    private int _resizeStartX;
    private int _resizeStartWidth;

    public DockHost(IDockHost host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = ThemeManager.Active.BgPanel;
        Visible = false;
    }

    public bool IsOpen(string id) => _open.Contains(id);
    public bool AnyOpen => _open.Count > 0;
    public string? ActiveId => _active;
    public IReadOnlyList<string> OpenIds => _open;

    public void Open(string id)
    {
        if (!_open.Contains(id)) _open.Add(id);
        _active = id;
        SyncBody();
        Visible = true;
        WidenIfNeeded();
        _host.DockPanelsChanged();
        Invalidate();
    }

    // The reference's .wide min-width: min(600px, 60vw) for the layer manager.
    private void WidenIfNeeded()
    {
        var s = ChromeStyle.Scale(this);
        if (Width == 0) Width = (int)(320 * s);
        if (_active == null || !_host.PaletteWide(_active)) return;
        var parentW = Parent?.ClientSize.Width ?? (int)(1600 * s);
        var min = Math.Min((int)(600 * s), (int)(parentW * 0.6f));
        if (Width < min) Width = min;
    }

    public void Close(string id)
    {
        _open.Remove(id);
        if (_active == id) _active = _open.LastOrDefault();
        SyncBody();
        WidenIfNeeded();
        Visible = _open.Count > 0;
        _host.DockPanelsChanged();
        Invalidate();
    }

    public void SetActive(string id)
    {
        if (!_open.Contains(id)) return;
        _active = id;
        SyncBody();
        WidenIfNeeded();
        _host.DockPanelsChanged();
        Invalidate();
    }

    /// <summary>Remember palettes that were open last time without showing the dock.</summary>
    public void SeedOpen(IEnumerable<string> ids)
    {
        foreach (var id in ids)
            if (!_open.Contains(id)) _open.Add(id);
    }

    private void SyncBody()
    {
        if (_active == null)
        {
            if (_body != null)
            {
                Controls.Remove(_body);
                _body = null;
            }
            return;
        }
        var control = _host.PaletteControl(_active);
        if (control == null) return;
        if (!ReferenceEquals(control, _body))
        {
            if (_body != null) Controls.Remove(_body);
            _body = control;
            // The palettes fill their parent by default; inside the dock the
            // body is placed by LayoutBody instead.
            control.Dock = DockStyle.None;
            Controls.Add(control);
            control.BackColor = ThemeManager.Active.BgPanel;
        }
        LayoutBody();
        control.BringToFront();
    }

    private void LayoutBody()
    {
        if (_body == null) return;
        var s = ChromeStyle.Scale(this);
        var top = (int)(HeadH * s);
        _body.Bounds = new Rectangle(1, top, Math.Max(10, Width - 1), Math.Max(10, Height - top));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutBody();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var theme = ThemeManager.Active;
        var w = Width / s;
        using (var bg = new SolidBrush(theme.BgChrome)) e.Graphics.FillRectangle(bg, 0, 0, w, HeadH);
        using (var bg = new SolidBrush(theme.BgPanel)) e.Graphics.FillRectangle(bg, 0, HeadH, w, Height / s - HeadH);
        using (var pen = new Pen(theme.Border))
        {
            e.Graphics.DrawLine(pen, 0, 0, 0, Height / s);
            e.Graphics.DrawLine(pen, 0, HeadH - 0.5f, w, HeadH - 0.5f);
        }
        var font = ChromeStyle.Ui(12, bold: true);
        var x = 6f;
        var tabs = new List<(RectangleF Tab, RectangleF Close, string Id)>();
        foreach (var id in _open)
        {
            var label = _host.PaletteTitle(id);
            var tw = 10 + ChromeStyle.Measure(e.Graphics, label, font).Width + 4 + 22 + 4;
            var tab = new RectangleF(x, 4, tw, 26);
            tabs.Add((tab, new RectangleF(tab.Right - 26, tab.Y + 2, 22, 22), id));
            x += tw + 2;
        }
        for (var i = 0; i < tabs.Count; i++)
        {
            var (tab, close, id) = tabs[i];
            var selected = id == _active;
            if (selected)
            {
                ChromeStyle.Fill(e.Graphics, tab, 4, theme.BgPanel);
                ChromeStyle.Stroke(e.Graphics, tab, 4, theme.Border);
            }
            ChromeStyle.Text(e.Graphics, _host.PaletteTitle(id), font, selected ? theme.Fg : theme.FgMuted,
                new RectangleF(tab.X + 10, tab.Y, tab.Width - 36, tab.Height));
            if (i == _hotClose) ChromeStyle.Fill(e.Graphics, close, 4, theme.BgHover);
            ChromeStyle.Icon(e.Graphics, "x", new RectangleF(close.X + 4, close.Y + 4, 14, 14), theme.FgMuted);
        }
        var closeAll = new RectangleF(w - 4 - 24, 5, 24, 24);
        if (_hotTab == -2) ChromeStyle.Fill(e.Graphics, closeAll, 4, theme.BgHover);
        ChromeStyle.Icon(e.Graphics, "x", new RectangleF(closeAll.X + 5, closeAll.Y + 5, 14, 14), theme.FgMuted);
        _tabRects = tabs;
        _closeAllRect = closeAll;
    }

    private List<(RectangleF Tab, RectangleF Close, string Id)> _tabRects = new();
    private RectangleF _closeAllRect;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        if (_resizing)
        {
            var dx = PointToScreen(e.Location).X - _resizeStartX;
            var want = _resizeStartWidth - dx;
            SetUserWidth(want);
            return;
        }
        if (e.X <= 6)
        {
            Cursor = Cursors.SizeWE;
            return;
        }
        Cursor = Cursors.Default;
        var hotTab = -1;
        var hotClose = -1;
        for (var i = 0; i < _tabRects.Count; i++)
        {
            if (_tabRects[i].Close.Contains(p)) hotClose = i;
            else if (_tabRects[i].Tab.Contains(p)) hotTab = i;
        }
        if (_closeAllRect.Contains(p)) hotTab = -2;
        if (hotTab != _hotTab || hotClose != _hotClose)
        {
            _hotTab = hotTab;
            _hotClose = hotClose;
            Invalidate();
        }
        if (hotClose >= 0) Tooltips.Hover(this, new TipSpec(Loc.F("Close {0}", _host.PaletteTitle(_tabRects[hotClose].Id))), Cursor.Position);
        else if (hotTab == -2) Tooltips.Hover(this, new TipSpec("Close palette"), Cursor.Position);
        else Tooltips.Hide();
        base.OnMouseMove(e);
    }

    private void SetUserWidth(int widthPx)
    {
        var parentW = Parent?.ClientSize.Width ?? widthPx * 2;
        var s = ChromeStyle.Scale(this);
        var min = (int)(260 * s);
        var max = (int)(parentW * 0.7f);
        var active = _active;
        if (active != null && _host.PaletteWide(active))
            min = Math.Max(min, Math.Min((int)(600 * s), (int)(parentW * 0.6f)));
        Width = Math.Clamp(widthPx, min, Math.Max(min, max));
        LayoutBody();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (e.X <= 6)
        {
            _resizing = true;
            _resizeStartX = PointToScreen(e.Location).X;
            _resizeStartWidth = Width;
            Capture = true;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (_resizing)
        {
            _resizing = false;
            Capture = false;
            _host.DockResized();
            return;
        }
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        for (var i = 0; i < _tabRects.Count; i++)
        {
            if (_tabRects[i].Close.Contains(p))
            {
                Close(_tabRects[i].Id);
                return;
            }
            if (_tabRects[i].Tab.Contains(p))
            {
                SetActive(_tabRects[i].Id);
                return;
            }
        }
        if (_closeAllRect.Contains(p) && _active != null)
        {
            Close(_active);
        }
    }
}
