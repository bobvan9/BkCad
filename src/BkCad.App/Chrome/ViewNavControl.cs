// Floating navigation rail over the drawing area, from
// reference/everything/src/cad/src/ui/shell.js (AGPL-3.0-only).

namespace BkCad.App.Chrome;

internal interface IViewNavHost
{
    void Pan();
    void ZoomExtents();
    void ZoomWindow();
    void ZoomIn();
    void ZoomOut();
}

internal sealed class ViewNavControl : Control
{
    private readonly IViewNavHost _host;
    private readonly (string Icon, string Label, Action Run)[] _buttons;
    private int _hot = -1;
    private readonly List<RectangleF> _rects = new();

    public ViewNavControl(IViewNavHost host)
    {
        _host = host;
        _buttons =
        [
            ("pan", "Pan", host.Pan),
            ("zoom-extents", "Zoom extents", host.ZoomExtents),
            ("zoom-window", "Zoom window", host.ZoomWindow),
            ("zoom-in", "Zoom in", host.ZoomIn),
            ("zoom-out", "Zoom out", host.ZoomOut),
        ];
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Size = new Size((int)(38 * ChromeStyle.Scale(this)), (int)(170 * ChromeStyle.Scale(this)));
    }

    private static Color BackColorFor(UiTheme t) => ChromeStyle.Mixed(t.BgCanvas, t.BgElev, 0.92f);

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Size = new Size((int)(38 * ChromeStyle.Scale(this)), (int)(170 * ChromeStyle.Scale(this)));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var theme = ThemeManager.Active;
        var w = Width / s;
        var h = Height / s;
        BackColor = BackColorFor(theme);
        ChromeStyle.Box(e.Graphics, new RectangleF(0.5f, 0.5f, w - 1, h - 1), 10, BackColorFor(theme), theme.Border);
        _rects.Clear();
        for (var i = 0; i < _buttons.Length; i++)
        {
            var r = new RectangleF(4, 4 + i * 32, 30, 30);
            if (i == _hot) ChromeStyle.Fill(e.Graphics, r, 6, theme.BgHover);
            ChromeStyle.Icon(e.Graphics, _buttons[i].Icon, new RectangleF(r.X + 6.5f, r.Y + 6.5f, 17, 17),
                i == _hot ? theme.Fg : theme.FgMuted);
            _rects.Add(r);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var idx = _rects.FindIndex(r => r.Contains(p));
        if (idx != _hot)
        {
            _hot = idx;
            Invalidate();
        }
        if (idx >= 0) Tooltips.Hover(this, new TipSpec(_buttons[idx].Label), Cursor.Position);
        else Tooltips.Hide();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = -1;
        Tooltips.Hide();
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var idx = _rects.FindIndex(r => r.Contains(p));
        if (idx < 0) return;
        Tooltips.Hide();
        _buttons[idx].Run();
    }
}
