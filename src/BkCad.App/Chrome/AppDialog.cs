// Shared frame for the app-wide dialogs (message box and colour picker): a rounded borderless
// window with a header (title and close button), a body hook and a right-aligned footer button
// row. Painted with ThemeManager.Active so they match every workspace in light and dark themes.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal abstract class AppDialog : Form
{
    protected const float PadX = 16f;
    protected const float BodyPadTop = 14f;
    protected const float BodyPadBottom = 14f;
    protected const float BtnH = 30f;
    private const float FootPadTop = 10f;
    private const float FootPadBottom = 14f;

    protected sealed class DialogButton
    {
        public string Label { get; }
        public DialogResult Result { get; }
        public bool Primary { get; }

        public DialogButton(string label, DialogResult result, bool primary = false)
        {
            Label = label;
            Result = result;
            Primary = primary;
        }
    }

    private readonly string _title;
    private readonly float _w;
    private readonly List<DialogButton> _buttons = new();
    private readonly List<(RectangleF Rect, int Index)> _btnRects = new();
    private RectangleF _closeRect;
    private float _headH = 50;
    private float _bodyH = 40;
    private bool _placed;
    private bool _finished;
    private int _hoverBtn = -1, _pressBtn = -1;
    private bool _hoverClose, _pressClose;

    /// <summary>The button that dismissed the dialog, or None while it is open.</summary>
    public DialogResult Result { get; private set; } = DialogResult.None;

    protected UiTheme T => ThemeManager.Active;
    protected float W => _w;
    protected float ContentW => _w - PadX * 2;
    protected float HeadH => _headH;
    protected float BodyTop => _headH + BodyPadTop;
    protected IReadOnlyList<DialogButton> ButtonList => _buttons;
    protected int DefaultButtonIndex { get; set; } = -1;
    protected virtual DialogResult CloseResult => DialogResult.Cancel;
    protected virtual DialogResult EscapeResult => CloseResult;

    protected AppDialog(string title, float width)
    {
        _title = title;
        _w = width;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = ThemeManager.Active.BgPanel;
        Font = ChromeStyle.Ui(13);
    }

    protected void SetButtons(params DialogButton[] buttons)
    {
        _buttons.Clear();
        _buttons.AddRange(buttons);
        if (DefaultButtonIndex < 0 || DefaultButtonIndex >= _buttons.Count) DefaultButtonIndex = _buttons.Count - 1;
    }

    /// <summary>Body height below the header padding, in CSS pixels.</summary>
    protected virtual float MeasureBody(UiGraphics? g, float contentWidth) => 0;

    /// <summary>Paints the body; the origin is the content's top-left (inset by PadX / BodyPadTop).</summary>
    protected virtual void PaintBody(UiGraphics g) { }

    /// <summary>Called after every layout pass, to place child controls or cache body rects.</summary>
    protected virtual void OnLayout() { }

    /// <summary>Returns false to keep the dialog open (for example to reject invalid input).</summary>
    protected virtual bool OnButton(int index) => true;

    protected virtual void OnShown() { }

    protected void Relayout()
    {
        if (!IsHandleCreated) return;
        var s = ChromeStyle.Scale(this);
        UiGraphics? g = null;
        var titleH = ChromeStyle.Measure(g, _title, ChromeStyle.Ui(16, bold: true)).Height;
        _headH = 12 + Math.Max(28, (float)Math.Ceiling(titleH)) + 10;
        _bodyH = BodyPadTop + (float)Math.Ceiling(MeasureBody(g, ContentW)) + BodyPadBottom;
        _btnRects.Clear();
        var font = ChromeStyle.Ui(13);
        float right = _w - PadX;
        var top = _headH + _bodyH + FootPadTop;
        for (var i = _buttons.Count - 1; i >= 0; i--)
        {
            var bw = Math.Max(76f, (float)Math.Ceiling(ChromeStyle.Measure(g, _buttons[i].Label, font).Width) + 26);
            right -= bw;
            _btnRects.Add((new RectangleF(right, top, bw, BtnH), i));
            right -= 8;
        }
        _closeRect = new RectangleF(_w - 12 - 28, (_headH - 28) / 2, 28, 28);
        var wPx = (int)Math.Round(_w * s);
        var hPx = (int)Math.Round((_headH + _bodyH + FootPadTop + BtnH + FootPadBottom) * s);
        if (_placed)
        {
            var center = new Point(Location.X + Width / 2, Location.Y + Height / 2);
            ClientSize = new Size(wPx, hPx);
            Location = new Point(center.X - Width / 2, center.Y - Height / 2);
        }
        else
        {
            ClientSize = new Size(wPx, hPx);
            Place();
            _placed = true;
        }
        using (var path = ChromeStyle.Round(new RectangleF(0, 0, Width, Height), 8 * s))
            Region = new Region(path);
        OnLayout();
        Invalidate();
    }

    private void Place()
    {
        var anchor = Owner != null ? Owner.Bounds : Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var screen = Screen.FromPoint(new Point(anchor.X + anchor.Width / 2, anchor.Y + anchor.Height / 2)).WorkingArea;
        var x = anchor.X + (anchor.Width - Width) / 2;
        var y = anchor.Y + (anchor.Height - Height) / 2;
        x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - Width));
        y = Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - Height));
        Location = new Point(x, y);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Relayout();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Relayout();
        OnShown();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Relayout();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        if (Result == DialogResult.None)
        {
            _finished = true;
            Result = CloseResult;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.Alt) == 0)
        {
            if (keyData == Keys.Escape)
            {
                Finish(EscapeResult);
                return true;
            }
            if (keyData == Keys.Enter && DefaultButtonIndex >= 0)
            {
                ClickButton(DefaultButtonIndex);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected void Finish(DialogResult result)
    {
        if (_finished) return;
        _finished = true;
        Result = result;
        DialogResult = result;
        Close();
    }

    private void ClickButton(int i)
    {
        if (_finished || i < 0 || i >= _buttons.Count) return;
        if (!OnButton(i))
        {
            if (!IsDisposed) Invalidate();
            return;
        }
        Finish(_buttons[i].Result);
    }

    // ---- paint ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = Width / s;
        var h = Height / s;
        var t = T;
        using (var bg = new SolidBrush(t.BgPanel)) g.FillRectangle(bg, 0, 0, w, h);
        using (var pen = new Pen(t.BorderStrong))
            g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);

        // Head: title, close button and bottom rule.
        ChromeStyle.Text(g, _title, ChromeStyle.Ui(16, bold: true), t.Fg,
            new RectangleF(PadX, 0, w - PadX - 12 - 28 - 8 - PadX, _headH));
        if (_hoverClose) ChromeStyle.Fill(g, _closeRect, 3, t.BgHover);
        ChromeStyle.Icon(g, "3d:close", new RectangleF(_closeRect.X + 5, _closeRect.Y + 5, 18, 18),
            _hoverClose ? t.Fg : t.FgMuted);
        using (var pen = new Pen(t.Border))
            g.DrawLine(pen, 0, _headH - 0.5f, w, _headH - 0.5f);

        // Body, clipped to its band so a drag-painted control cannot bleed into the header or footer.
        var state = g.Save();
        g.SetClip(new RectangleF(0, _headH, w, _bodyH));
        g.TranslateTransform(PadX, BodyTop);
        PaintBody(g);
        g.Restore(state);

        // Footer: rule and buttons.
        var footTop = _headH + _bodyH;
        using (var pen = new Pen(t.Border))
            g.DrawLine(pen, 0, footTop - 0.5f, w, footTop - 0.5f);
        foreach (var (rect, index) in _btnRects)
            PaintButton(g, rect, _buttons[index], index == _hoverBtn);
    }

    private void PaintButton(UiGraphics g, RectangleF r, DialogButton b, bool hover)
    {
        var t = T;
        Color fill, border, fg;
        if (b.Primary)
        {
            fill = hover ? ChromeStyle.Mixed(t.Accent, t.Fg, 0.14f) : t.Accent;
            border = fill;
            fg = t.AccentFg;
        }
        else
        {
            fill = hover ? t.BgHover : t.BgPanel;
            border = t.BorderStrong;
            fg = t.Fg;
        }
        ChromeStyle.Box(g, r, 5, fill, border);
        ChromeStyle.Text(g, b.Label, ChromeStyle.Ui(13), fg, r, StringAlignment.Center);
    }

    // ---- mouse ----

    protected PointF PointOf(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        return new PointF(e.X / s, e.Y / s);
    }

    protected RectangleF ToClient(RectangleF content) =>
        new(PadX + content.X, BodyTop + content.Y, content.Width, content.Height);

    /// <summary>True when p is over the close button or one of the footer buttons.</summary>
    protected bool OverControl(PointF p) => _closeRect.Contains(p) || HitButton(p) >= 0;

    private int HitButton(PointF p)
    {
        foreach (var (rect, index) in _btnRects)
            if (rect.Contains(p)) return index;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = PointOf(e);
        var close = _closeRect.Contains(p);
        var btn = HitButton(p);
        if (close != _hoverClose || btn != _hoverBtn)
        {
            _hoverClose = close;
            _hoverBtn = btn;
            Cursor = close || btn >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_hoverClose && _hoverBtn < 0) return;
        _hoverClose = false;
        _hoverBtn = -1;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var p = PointOf(e);
        _pressClose = _closeRect.Contains(p);
        _pressBtn = HitButton(p);
        // Clicking the frame moves focus off any text field, committing its edit.
        Focus();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var p = PointOf(e);
        if (_pressClose && _closeRect.Contains(p))
        {
            _pressClose = false;
            _pressBtn = -1;
            Finish(CloseResult);
            return;
        }
        var btn = HitButton(p);
        var pressed = _pressBtn;
        _pressBtn = -1;
        if (btn >= 0 && btn == pressed) ClickButton(btn);
        else if (!IsDisposed) Invalidate();
    }
}
