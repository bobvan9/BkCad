// Command search results dropdown for the parametric title bar: the
// .cmd-results list of app/shell.ts (AGPL-3.0-only). A non-activating window
// so the search box keeps keyboard focus while the list is open.

using System.Drawing.Drawing2D;
using BkCad.App.Chrome;

namespace BkCad.App.Parametric;

internal sealed class ParaSearchPopup : Form
{
    private const float Pad = 4f;
    private const float OptionH = 30f;
    private const float MaxH = 360f;
    private const float WidthCss = 300f;

    private List<ParaCommand> _items = new();
    private Func<string, bool> _enabled = _ => true;
    private Action<int>? _chosen;
    private int _active;
    private int _hover = -1;
    private float _scroll;
    private float _scale = 1f;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            cp.ClassStyle |= 0x20000;        // CS_DROPSHADOW
            return cp;
        }
    }

    public ParaSearchPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        BackColor = ParametricTheme.Color("--panel");
        Padding = new Padding(0);
    }

    public void SetItems(Form owner, List<ParaCommand> items, Func<string, bool> enabled, int active, Action<int> chosen,
        Rectangle inputScreenPx, float scale)
    {
        _items = items;
        _enabled = enabled;
        _chosen = chosen;
        _active = active;
        _hover = -1;
        _scroll = 0f;
        _scale = scale > 0 ? scale : 1f;
        EnsureVisible();
        var hCss = Math.Min(MaxH, Pad * 2 + items.Count * OptionH);
        var wPx = (int)Math.Round(WidthCss * _scale);
        var hPx = (int)Math.Ceiling(hCss * _scale);
        var screen = Screen.FromRectangle(inputScreenPx).WorkingArea;
        var x = inputScreenPx.Right - wPx;
        var y = inputScreenPx.Bottom + (int)Math.Round(4 * _scale);
        x = Math.Max(screen.Left + 8, Math.Min(x, screen.Right - wPx - 8));
        if (y + hPx > screen.Bottom - 8)
            y = Math.Max(screen.Top + 8, inputScreenPx.Top - hPx - (int)Math.Round(4 * _scale));
        Bounds = new Rectangle(x, y, wPx, hPx);
        if (!Visible) Show(owner);
        Invalidate();
    }

    public void UpdateActive(int active)
    {
        _active = active;
        EnsureVisible();
        Invalidate();
    }

    public void HidePopup()
    {
        if (Visible) Hide();
    }

    private float ViewH => ClientSize.Height / _scale - Pad * 2;

    private void EnsureVisible()
    {
        var max = Math.Max(0f, _items.Count * OptionH - ViewH);
        if (_items.Count > 0)
        {
            var top = _active * OptionH;
            var bottom = top + OptionH;
            if (top < _scroll) _scroll = top;
            else if (bottom > _scroll + ViewH) _scroll = bottom - ViewH;
        }
        _scroll = Math.Clamp(_scroll, 0f, max);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        var w = Width / s;
        var h = Height / s;
        using (var bg = new SolidBrush(ParametricTheme.Color("--panel"))) g.FillRectangle(bg, 0, 0, w, h);
        ChromeStyle.Stroke(g, new RectangleF(0, 0, w, h), 5, ParametricTheme.Color("--border-strong"));
        var labelFont = ChromeStyle.Ui(13);
        var kbdFont = ChromeStyle.Ui(11, mono: true);
        var accent = ParametricTheme.Color("--accent-weak");
        var panel = ParametricTheme.Color("--panel");
        var saved = g.Save();
        g.SetClip(new RectangleF(1, 1, w - 2, h - 2));
        for (var i = 0; i < _items.Count; i++)
        {
            var c = _items[i];
            var r = new RectangleF(Pad, Pad + i * OptionH - _scroll, w - Pad * 2, OptionH);
            if (r.Bottom < 0 || r.Top > h) continue;
            var enabled = _enabled(c.Id);
            var sel = i == _active || i == _hover;
            if (sel) ChromeStyle.Fill(g, r, 3, accent);
            var back = sel ? accent : panel;
            var fg = enabled ? ParametricTheme.Color("--text") : ChromeStyle.Mixed(ParametricTheme.Color("--text"), back, 0.58f);
            var icon = c.Icon ?? ParametricWorkspace.ParaIcon("settings");
            ChromeStyle.Icon(g, icon, new RectangleF(r.X + 8, r.Y + 7, 16, 16), fg);
            var right = r.Right - 8;
            if (!string.IsNullOrEmpty(c.Shortcut))
            {
                var kbd = ParaCommandRegistry.FormatShortcut(c.Shortcut);
                var kw = ChromeStyle.Measure(g, kbd, kbdFont).Width;
                var kc = sel ? ParametricTheme.Color("--text-2") : ParametricTheme.Color("--text-3");
                if (!enabled) kc = ChromeStyle.Mixed(kc, back, 0.58f);
                ChromeStyle.Text(g, kbd, kbdFont, kc, new RectangleF(right - kw - 2, r.Y, kw + 2, OptionH), StringAlignment.Far);
                right -= kw + 8;
            }
            ChromeStyle.Text(g, c.Label, labelFont, fg,
                new RectangleF(r.X + 32, r.Y, Math.Max(0, right - (r.X + 32)), OptionH));
        }
        g.Restore(saved);
        var contentH = _items.Count * OptionH;
        var viewH = h - Pad * 2;
        if (contentH > viewH + 0.5f)
        {
            var thumbH = Math.Max(24f, viewH * viewH / contentH);
            var t = Math.Clamp(_scroll / Math.Max(1f, contentH - viewH), 0f, 1f);
            using var br = new SolidBrush(Color.FromArgb(90, ParametricTheme.Color("--text-3")));
            g.FillRectangle(br, w - 6, Pad + t * (viewH - thumbH), 4, thumbH);
        }
    }

    private int HitIndex(PointF p)
    {
        if (p.X < Pad || p.X > ClientSize.Width / _scale - Pad) return -1;
        var idx = (int)Math.Floor((p.Y - Pad + _scroll) / OptionH);
        return idx >= 0 && idx < _items.Count ? idx : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var idx = HitIndex(new PointF(e.X / _scale, e.Y / _scale));
        if (idx != _hover)
        {
            _hover = idx;
            Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hover != -1)
        {
            _hover = -1;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var idx = HitIndex(new PointF(e.X / _scale, e.Y / _scale));
        if (idx >= 0) _chosen?.Invoke(idx);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var max = Math.Max(0f, _items.Count * OptionH - ViewH);
        if (max <= 0) return;
        _scroll = Math.Clamp(_scroll - e.Delta / 120f * 50f, 0f, max);
        Invalidate();
    }
}
