// Modal dialogs of the parametric workspace, after ui/overlay.ts
// (showDialog / confirmDialog / promptDialog), drawn with the parametric tokens.

using System.Drawing.Drawing2D;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Parametric;

internal sealed class ParaDialogButton
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
    public bool Primary { get; init; }
    public bool Danger { get; init; }
    public bool Left { get; init; }
}

internal sealed class ParaDialog : Form
{
    private const float DialogW = 520;
    private const float BtnH = 30;
    private const float FootPadTop = 10;
    private const float FootPadBottom = 14;

    private readonly string _title;
    private readonly string _message;
    private readonly List<ParaDialogButton> _buttons;
    private readonly string? _promptLabel;
    private readonly Func<string, string?>? _validate;
    private TextBox? _input;
    private string? _error;
    private string? _result;

    private float _w = DialogW;
    private float _headH = 50;
    private float _bodyH = 60;
    private float _footH = FootPadTop + BtnH + FootPadBottom;
    private float _inputTop;
    private float _inputH = 28;
    private float _errTop;
    private float _errH;
    private RectangleF _closeRect;
    private readonly List<(RectangleF Rect, int Index)> _btnRects = new();
    private int _hoverBtn = -1;
    private bool _hoverClose;
    private bool _pressedClose;
    private int _pressedBtn = -1;
    private bool _inputFocused;
    private bool _placed;

    private ParaDialog(string title, string message, string? promptLabel, string promptValue,
        Func<string, string?>? validate, IEnumerable<ParaDialogButton> buttons)
    {
        _title = title;
        _message = message;
        _promptLabel = promptLabel;
        _validate = validate;
        _buttons = buttons.ToList();

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = ParametricTheme.Color("--panel");
        Font = ChromeStyle.Ui(13);

        if (_promptLabel != null)
        {
            _input = new TextBox
            {
                BorderStyle = BorderStyle.None,
                AutoSize = true,
                Text = promptValue,
                Font = ChromeStyle.Ui(13),
                BackColor = ParametricTheme.Color("--panel"),
                ForeColor = ParametricTheme.Color("--text"),
            };
            _input.Enter += (_, _) => { _inputFocused = true; _input.BackColor = InputBack(); Invalidate(); };
            _input.Leave += (_, _) => { _inputFocused = false; _input.BackColor = InputBack(); Invalidate(); };
            Controls.Add(_input);
        }
    }

    /// <summary>showDialog: returns the value of the pressed button, or null when dismissed.</summary>
    public static string? Show(Form? owner, string title, string message, params ParaDialogButton[] buttons)
    {
        using var dlg = new ParaDialog(title, message, null, "", null, buttons);
        dlg.ShowDialog(owner);
        return dlg._result;
    }

    public static bool Confirm(Form? owner, string title, string message, string okLabel, bool danger = false) =>
        Show(owner, title, message,
            new ParaDialogButton { Label = "Cancel", Value = "cancel" },
            new ParaDialogButton { Label = okLabel, Value = "ok", Primary = !danger, Danger = danger }) == "ok";

    public static string? Prompt(Form? owner, string title, string label, string value,
        Func<string, string?>? validate = null)
    {
        using var dlg = new ParaDialog(title, "", label, value, validate,
            new[]
            {
                new ParaDialogButton { Label = "Cancel", Value = "cancel" },
                new ParaDialogButton { Label = "OK", Value = "ok", Primary = true },
            });
        dlg.ShowDialog(owner);
        return dlg._result;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Relayout();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_input != null)
        {
            _input.Focus();
            _input.SelectAll();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Relayout();
    }

    private Color InputBack() =>
        ParametricTheme.Color(_error != null ? "--danger-weak" : "--panel");

    private static float WrappedHeight(Graphics g, string text, Font font, float width)
    {
        text = Loc.T(text);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };
        sf.FormatFlags = 0;
        return g.MeasureString(text, font, (int)Math.Max(1, Math.Floor(width)), sf).Height;
    }

    private void Relayout()
    {
        var s = ChromeStyle.Scale(this);
        using var g = CreateGraphics();
        _w = DialogW;
        var titleH = ChromeStyle.Measure(g, _title, ChromeStyle.Ui(16, bold: true)).Height;
        _headH = 12 + Math.Max(28, (float)Math.Ceiling(titleH)) + 10;
        var wrapW = _w - 32;
        _errH = 0;
        if (_promptLabel != null)
        {
            var labelH = (float)Math.Ceiling(ChromeStyle.Measure(g, _promptLabel, ChromeStyle.Ui(12)).Height);
            _inputH = 28;
            _inputTop = _headH + 14 + labelH + 12;
            _errTop = _inputTop + _inputH + 12;
            if (_error != null) _errH = (float)Math.Ceiling(WrappedHeight(g, _error, ChromeStyle.Ui(12), wrapW));
            _bodyH = 14 + labelH + 12 + _inputH + 12 + _errH + 14;
        }
        else
        {
            _bodyH = 14 + (float)Math.Ceiling(WrappedHeight(g, _message, ChromeStyle.Ui(13), wrapW)) + 14;
        }
        _footH = FootPadTop + BtnH + FootPadBottom;
        var wPx = (int)Math.Round(_w * s);
        var hPx = (int)Math.Round((_headH + _bodyH + _footH) * s);
        var keep = _placed ? Location : Point.Empty;
        var moved = false;
        if (keep != Point.Empty)
        {
            var center = new Point(keep.X + Width / 2, keep.Y + Height / 2);
            ClientSize = new Size(wPx, hPx);
            Location = new Point(center.X - Width / 2, center.Y - Height / 2);
            moved = true;
        }
        else
        {
            ClientSize = new Size(wPx, hPx);
        }
        if (!moved) Place();
        _placed = true;
        using (var path = ChromeStyle.Round(new RectangleF(0, 0, Width, Height), 8 * s))
            Region = new Region(path);
        if (_input != null)
        {
            var inputLeft = 16 + 8;
            var inputW = _w - 32 - 16;
            var topPx = (int)Math.Round(_inputTop * s);
            var boxH = (int)Math.Round(_inputH * s);
            _input.Location = new Point((int)Math.Round(inputLeft * s), topPx + Math.Max(0, (boxH - _input.Height) / 2));
            _input.Width = (int)Math.Round(inputW * s);
            _input.BackColor = InputBack();
        }
        Invalidate();
    }

    private void Place()
    {
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        var b = Owner != null ? Owner.Bounds : screen;
        var x = b.X + (b.Width - Width) / 2;
        var y = b.Y + (b.Height - Height) / 2;
        x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - Width));
        y = Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - Height));
        Location = new Point(x, y);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.Alt) == 0)
        {
            if (keyData == Keys.Escape)
            {
                Finish(null);
                return true;
            }
            if (keyData == Keys.Enter)
            {
                var i = _buttons.FindIndex(b => b.Primary);
                if (i >= 0) ClickButton(i);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Finish(string? value)
    {
        _result = value;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void ClickButton(int i)
    {
        if (i < 0 || i >= _buttons.Count) return;
        var b = _buttons[i];
        if (b.Value == "ok" && _input != null && _validate != null)
        {
            var msg = _validate(_input.Text);
            if (!string.IsNullOrEmpty(msg))
            {
                _error = msg;
                Relayout();
                _input.Focus();
                _input.SelectAll();
                return;
            }
        }
        Finish(b.Value);
    }

    private void ComputeButtonRects(Graphics g, float h)
    {
        _btnRects.Clear();
        var font = ChromeStyle.Ui(13);
        float[] widths = new float[_buttons.Count];
        for (var i = 0; i < _buttons.Count; i++)
            widths[i] = (float)Math.Ceiling(ChromeStyle.Measure(g, _buttons[i].Label, font).Width) + 26;
        var top = h - _footH + FootPadTop;
        var leftX = 16f;
        var rightX = _w - 16f;
        // Left buttons keep their order from the left edge; the rest sit against the right edge.
        var firstNonLeft = 0;
        while (firstNonLeft < _buttons.Count && _buttons[firstNonLeft].Left) firstNonLeft++;
        for (var i = 0; i < firstNonLeft; i++)
        {
            _btnRects.Add((new RectangleF(leftX, top, widths[i], BtnH), i));
            leftX += widths[i] + 8;
        }
        var right = new List<int>();
        for (var i = firstNonLeft; i < _buttons.Count; i++) right.Add(i);
        for (var k = right.Count - 1; k >= 0; k--)
        {
            var i = right[k];
            rightX -= widths[i];
            _btnRects.Add((new RectangleF(rightX, top, widths[i], BtnH), i));
            rightX -= 8;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = Width / s;
        var h = Height / s;
        using (var bg = new SolidBrush(ParametricTheme.Color("--panel"))) g.FillRectangle(bg, 0, 0, w, h);
        using (var pen = new Pen(ParametricTheme.Color("--border-strong")))
            g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);

        // Head: title, close button and bottom rule.
        ChromeStyle.Text(g, _title, ChromeStyle.Ui(16, bold: true), ParametricTheme.Color("--text"),
            new RectangleF(16, 0, w - 16 - 12 - 28 - 8 - 16, _headH));
        _closeRect = new RectangleF(w - 12 - 28, (_headH - 28) / 2, 28, 28);
        if (_hoverClose) ChromeStyle.Fill(g, _closeRect, 3, ParametricTheme.Color("--hover"));
        ChromeStyle.Icon(g, "para:close", new RectangleF(_closeRect.X + 5, _closeRect.Y + 5, 18, 18),
            ParametricTheme.Color(_hoverClose ? "--text" : "--text-2"));
        using (var pen = new Pen(ParametricTheme.Color("--border")))
            g.DrawLine(pen, 0, _headH - 0.5f, w, _headH - 0.5f);

        // Body.
        if (_promptLabel != null)
        {
            var labelH = _inputTop - 12 - (_headH + 14);
            ChromeStyle.Text(g, _promptLabel, ChromeStyle.Ui(12), ParametricTheme.Color("--text-2"),
                new RectangleF(16, _headH + 14, w - 32, labelH), StringAlignment.Near, wrap: false, ellipsis: false);
            var ir = new RectangleF(16, _inputTop, w - 32, _inputH);
            var border = _error != null ? "--danger" : _inputFocused ? "--accent" : "--border-strong";
            ChromeStyle.Box(g, ir, 3, ParametricTheme.Color(_error != null ? "--danger-weak" : "--panel"),
                ParametricTheme.Color(border));
            if (_error != null)
            {
                ChromeStyle.Text(g, _error, ChromeStyle.Ui(12), ParametricTheme.Color("--danger"),
                    new RectangleF(16, _errTop, w - 32, Math.Max(_errH, 16)), StringAlignment.Near, wrap: true, ellipsis: false);
            }
        }
        else
        {
            ChromeStyle.Text(g, _message, ChromeStyle.Ui(13), ParametricTheme.Color("--text-2"),
                new RectangleF(16, _headH + 14, w - 32, _bodyH - 28), StringAlignment.Near, wrap: true, ellipsis: false);
        }

        // Footer.
        var footTop = _headH + _bodyH;
        using (var pen = new Pen(ParametricTheme.Color("--border")))
            g.DrawLine(pen, 0, footTop - 0.5f, w, footTop - 0.5f);
        ComputeButtonRects(g, h);
        foreach (var (rect, index) in _btnRects)
            PaintButton(g, rect, _buttons[index], index == _hoverBtn);
    }

    private static void PaintButton(Graphics g, RectangleF r, ParaDialogButton b, bool hover)
    {
        Color fill, border, fg;
        if (b.Primary)
        {
            fill = ParametricTheme.Color(hover ? "--accent-hover" : "--accent");
            border = fill;
            fg = ParametricTheme.Color("--accent-text");
        }
        else
        {
            fill = ParametricTheme.Color(hover ? "--hover" : "--panel");
            border = ParametricTheme.Color("--border-strong");
            fg = ParametricTheme.Color(b.Danger ? "--danger" : "--text");
        }
        ChromeStyle.Box(g, r, 5, fill, border);
        ChromeStyle.Text(g, b.Label, ChromeStyle.Ui(13), fg, r, StringAlignment.Center);
    }

    private int HitButton(PointF p)
    {
        foreach (var (rect, index) in _btnRects)
            if (rect.Contains(p)) return index;
        return -1;
    }

    private static PointF Css(Control c, MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(c);
        return new PointF(e.X / s, e.Y / s);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = Css(this, e);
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
        if (_hoverClose || _hoverBtn >= 0)
        {
            _hoverClose = false;
            _hoverBtn = -1;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var p = Css(this, e);
        _pressedClose = _closeRect.Contains(p);
        _pressedBtn = HitButton(p);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var p = Css(this, e);
        if (_pressedClose && _closeRect.Contains(p))
        {
            _pressedClose = false;
            Finish(null);
            return;
        }
        var btn = HitButton(p);
        var pressed = _pressedBtn;
        _pressedBtn = -1;
        if (btn >= 0 && btn == pressed) ClickButton(btn);
    }
}
