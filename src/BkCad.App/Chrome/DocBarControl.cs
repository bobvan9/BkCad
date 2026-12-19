// Drawing tabs under the ribbon, ported from
// reference/everything/src/cad/src/ui/shell.js (AGPL-3.0-only): active tab
// underline, unsaved dot, close button, new-drawing plus, tab context menu.

using BkCad.Core;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed record DocTabInfo(string Name, bool Dirty, bool Active, Drawing Drawing);

internal interface IDocBarHost
{
    Form HostForm { get; }
    IReadOnlyList<DocTabInfo> DocTabs { get; }
    void ActivateDoc(int index);
    void CloseDoc(int index);
    void SaveDoc(int index);
    void SaveDocAs(int index);
    void CloseOtherDocs(int index);
    void NewDoc();
}

internal sealed class DocBarControl : Control
{
    private const float H = 32;
    private const float TabMax = 220;

    private readonly IDocBarHost _host;
    private readonly List<(RectangleF Rect, int Index)> _tabs = new();
    private int _hot = -1;
    private int _hotClose = -1;
    private RectangleF _newRect;
    private float _scrollX;

    public DocBarControl(IDocBarHost host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var theme = ModuleTheme.Ui(ModuleKind.TwoD);
        var w = Width / s;
        using (var bg = new SolidBrush(theme.BgApp)) e.Graphics.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(theme.Border)) e.Graphics.DrawLine(pen, 0, H - 0.5f, w, H - 0.5f);
        _tabs.Clear();
        var font = ChromeStyle.Ui(12);
        var fontActive = ChromeStyle.Ui(12, bold: false);
        var docs = _host.DocTabs;
        var x = 6f - _scrollX;
        var totalW = 0f;
        for (var i = 0; i < docs.Count; i++)
        {
            var doc = docs[i];
            var nameW = Math.Min(TabMax - 10 - 6 - (doc.Dirty ? 13 : 0) - 22 - 4,
                ChromeStyle.Measure(e.Graphics, doc.Name, font).Width);
            var tw = 10 + nameW + 6 + (doc.Dirty ? 13 : 0) + 22 + 4;
            var tab = new RectangleF(x, 0, tw, H);
            totalW = tab.Right + _scrollX;
            if (i == _hot)
                using (var hover = new SolidBrush(theme.BgHover)) e.Graphics.FillRectangle(hover, tab);
            if (doc.Active)
                ChromeStyle.Fill(e.Graphics, new RectangleF(tab.X, H - 2, tab.Width, 2), 0, theme.Accent);
            var tx = tab.X + 10;
            ChromeStyle.Text(e.Graphics, doc.Name, doc.Active ? fontActive : font,
                doc.Active ? theme.Fg : theme.FgMuted, new RectangleF(tx, 0, nameW + 1, H - 2));
            tx += nameW + 6;
            if (doc.Dirty)
            {
                using var dot = new SolidBrush(theme.FgMuted);
                e.Graphics.FillEllipse(dot, tx, (H - 7) / 2f, 7, 7);
                tx += 13;
            }
            var close = new RectangleF(tab.Right - 26, 5, 22, 22);
            if (i == _hotClose) ChromeStyle.Fill(e.Graphics, close, 4, theme.BgActive);
            ChromeStyle.Icon(e.Graphics, "x", new RectangleF(close.X + 4, close.Y + 4, 14, 14),
                i == _hotClose ? theme.Fg : theme.FgMuted);
            _tabs.Add((tab, i));
            x = tab.Right + 2;
        }
        _newRect = new RectangleF(x, (H - 26) / 2f, 26, 26);
        if (_hot == -2) ChromeStyle.Fill(e.Graphics, _newRect, 4, theme.BgHover);
        ChromeStyle.Icon(e.Graphics, "plus", new RectangleF(_newRect.X + 5, _newRect.Y + 5, 16, 16), theme.FgMuted);
        _contentWidth = totalW + 6;
    }

    private float _contentWidth;

    private int Hit(PointF p, out bool onClose)
    {
        onClose = false;
        foreach (var (rect, index) in _tabs)
        {
            if (!rect.Contains(p)) continue;
            if (p.X >= rect.Right - 26) onClose = true;
            return index;
        }
        if (_newRect.Contains(p)) return -2;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var index = Hit(p, out var onClose);
        var hover = index >= 0 && !onClose ? index : -1;
        var hoverClose = onClose ? index : -1;
        if (hover != _hot || hoverClose != _hotClose)
        {
            _hot = hover;
            _hotClose = hoverClose;
            Invalidate();
        }
        if (index == -2) Tooltips.Hover(this, new TipSpec("New drawing"), Cursor.Position);
        else if (onClose) Tooltips.Hover(this, new TipSpec(Loc.F("Close {0}", _host.DocTabs[index].Name)), Cursor.Position);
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

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var index = Hit(p, out var onClose);
        if (e.Button == MouseButtons.Middle)
        {
            if (index >= 0) _host.CloseDoc(index);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (index == -2)
        {
            _host.NewDoc();
            return;
        }
        if (index < 0) return;
        if (onClose) _host.CloseDoc(index);
        else _host.ActivateDoc(index);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            var s = ChromeStyle.Scale(this);
            var p = new PointF(e.X / s, e.Y / s);
            var index = Hit(p, out _);
            if (index < 0) return;
            ShowTabMenu(index);
        }
    }

    private void ShowTabMenu(int index)
    {
        Tooltips.Hide();
        var tab = _tabs.FirstOrDefault(t => t.Index == index).Rect;
        var s = ChromeStyle.Scale(this);
        var p = PointToScreen(new Point((int)(tab.X * s), (int)(tab.Bottom * s)));
        var items = new List<MenuItem>
        {
            new() { Label = "Save", Icon = MenuIcon.FromName("save"), Action = () => _host.SaveDoc(index) },
            new() { Label = "Save as...", Icon = MenuIcon.FromName("save-all"), Action = () => _host.SaveDocAs(index) },
            new() { Separator = true },
            new() { Label = "Close", Icon = MenuIcon.FromName("x"), Action = () => _host.CloseDoc(index) },
            new() { Label = "Close all others", Action = () => _host.CloseOtherDocs(index) },
        };
        MenuPopup.ShowMenu(_host.HostForm, items, new Rectangle(p.X, p.Y, (int)(tab.Width * s), (int)(tab.Height * s)));
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.Left or Keys.Right)
        {
            var docs = _host.DocTabs;
            if (docs.Count < 2) return base.ProcessCmdKey(ref msg, keyData);
            var active = 0;
            for (var i = 0; i < docs.Count; i++) if (docs[i].Active) active = i;
            var next = (active + (keyData == Keys.Right ? 1 : -1) + docs.Count) % docs.Count;
            _host.ActivateDoc(next);
            return true;
        }
        if (keyData == Keys.Delete)
        {
            var docs = _host.DocTabs;
            for (var i = 0; i < docs.Count; i++)
            {
                if (!docs[i].Active) continue;
                _host.CloseDoc(i);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var w = Width / ChromeStyle.Scale(this);
        var max = Math.Max(0, _contentWidth - w);
        _scrollX = Math.Clamp(_scrollX - e.Delta / 2f, 0, max);
        Invalidate();
    }
}
