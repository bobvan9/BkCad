// Bar above the embedded remote desktop: back to the host list (the session
// stays open in the background), the session title and disconnect.

using System.Drawing.Drawing2D;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Remote;

internal sealed class RemoteSessionBar : Control
{
    public const float BarH = 36f;
    private const float SidePad = 8f;
    private const float ButtonPad = 10f;
    private const float ButtonGap = 6f;

    private string _title = "";
    private RectangleF _backRect;
    private RectangleF _disconnectRect;
    private bool _backHot;
    private bool _disconnectHot;

    public event Action? BackClicked;
    public event Action? DisconnectClicked;

    public RemoteSessionBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        AccessibleName = Loc.T("Remote session");
    }

    public void SetTitle(string title)
    {
        if (_title == title) return;
        _title = title;
        Invalidate();
    }

    private void LayoutButtons(UiGraphics? g)
    {
        float w = Width / ChromeStyle.Scale(this);
        float h = Height / ChromeStyle.Scale(this);
        var font = ChromeStyle.Ui(12.5f);
        float backW = ButtonPad * 2 + 14 + 6 + ChromeStyle.Measure(g, "Back to hosts", font).Width;
        float discW = ButtonPad * 2 + ChromeStyle.Measure(g, "Disconnect", font).Width;
        float btnH = Math.Min(26f, Math.Max(18f, h - 8));
        float y = (h - btnH) / 2;
        _backRect = new RectangleF(SidePad, y, backW, btnH);
        _disconnectRect = new RectangleF(w - SidePad - discW, y, discW, btnH);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        var t = ModuleTheme.Ui(ModuleKind.Remote);
        float w = Width / s;
        float h = Height / s;
        using (var bg = new SolidBrush(t.BgChrome)) g.FillRectangle(bg, 0, 0, w, h);
        LayoutButtons(g);

        var font = ChromeStyle.Ui(12.5f);
        if (_backHot) ChromeStyle.Fill(g, _backRect, 6, t.BgHover);
        var chevron = ChromeStyle.Center(new RectangleF(_backRect.X + ButtonPad, _backRect.Y, 14, _backRect.Height), 14, 14);
        ChromeStyle.Icon(g, "chevron-left", chevron, t.Fg);
        ChromeStyle.Text(g, "Back to hosts", font, t.Fg,
            new RectangleF(_backRect.X + ButtonPad + 14 + 6, _backRect.Y, _backRect.Width, _backRect.Height));

        if (_disconnectHot) ChromeStyle.Fill(g, _disconnectRect, 6, t.BgHover);
        ChromeStyle.Text(g, "Disconnect", font, t.Danger,
            new RectangleF(_disconnectRect.X + ButtonPad, _disconnectRect.Y, _disconnectRect.Width, _disconnectRect.Height));

        float titleLeft = _backRect.Right + ButtonGap + 12;
        float titleRight = _disconnectRect.Left - ButtonGap - 12;
        if (titleRight > titleLeft && _title.Length > 0)
            ChromeStyle.Text(g, _title, ChromeStyle.Ui(13f, bold: true), t.Fg,
                new RectangleF(titleLeft, 0, titleRight - titleLeft, h), StringAlignment.Center);

        using var pen = new Pen(t.Border);
        g.DrawLine(pen, 0, h - 0.5f, w, h - 0.5f);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = new PointF(e.X / ChromeStyle.Scale(this), e.Y / ChromeStyle.Scale(this));
        LayoutButtons(null);
        bool back = _backRect.Contains(p);
        bool disconnect = _disconnectRect.Contains(p);
        if (back != _backHot || disconnect != _disconnectHot)
        {
            _backHot = back;
            _disconnectHot = disconnect;
            Cursor = back || disconnect ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        if (back)
            Tooltips.Hover(this, new TipSpec(Loc.T("Back to hosts"),
                Loc.T("Return to the host list. The remote session stays open.")), PointToScreen(e.Location));
        else if (disconnect)
            Tooltips.Hover(this, new TipSpec(Loc.T("Disconnect"),
                Loc.T("Close the remote session and disconnect.")), PointToScreen(e.Location));
        else
            Tooltips.Hide();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_backHot || _disconnectHot)
        {
            _backHot = false;
            _disconnectHot = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
        Tooltips.Hide();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var p = new PointF(e.X / ChromeStyle.Scale(this), e.Y / ChromeStyle.Scale(this));
        LayoutButtons(null);
        if (_backRect.Contains(p)) BackClicked?.Invoke();
        else if (_disconnectRect.Contains(p)) DisconnectClicked?.Invoke();
    }
}
