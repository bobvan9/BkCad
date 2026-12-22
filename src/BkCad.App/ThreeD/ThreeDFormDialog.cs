// Modal form dialogs of the parametric workspace: the shared frame of the dialogs of
// reference/everything/src/parametric/src/app/dialogs.ts (showDialog in ui/overlay.ts):
// title, close button, scrolling body, footer buttons, Escape and Enter.

using System.Drawing.Drawing2D;
using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.ThreeD;

internal abstract class ThreeDFormDialog : Form
{
    protected const float BodyPadX = 16;
    protected const float BodyPadTop = 14;
    protected const float BodyPadBottom = 14;
    protected const float BtnH = 30;
    protected const float BtnSmallH = 26;
    private const float FootPadTop = 10;
    private const float FootPadBottom = 14;
    private const float ScrollStep = 48;

    protected sealed class FootSpec
    {
        public string Label { get; }
        public string Value { get; }
        public bool Primary { get; }
        public FootSpec(string label, string value, bool primary = false)
        {
            Label = label;
            Value = value;
            Primary = primary;
        }
    }

    private sealed class InputSpec
    {
        public TextBox Box = null!;
        public RectangleF Rect;
        public float Inset = 8;
        public bool Hidden = true;
        public bool Placed;
        public bool Invalid;
        public bool Clipped;
        public Rectangle ClipRect;
    }

    private readonly struct Hit
    {
        public readonly string Id;
        public readonly RectangleF Rect;
        public Hit(string id, RectangleF rect) { Id = id; Rect = rect; }
    }

    private readonly string _title;
    private readonly float _maxW;
    private readonly FootSpec[] _foot;
    private readonly List<InputSpec> _inputs = new();
    private readonly Dictionary<TextBox, InputSpec> _inputByBox = new();
    private readonly List<Hit> _hits = new();
    private readonly List<(RectangleF Rect, int Index)> _footRects = new();

    private float _w = 520;
    private float _headH = 50;
    private float _bodyH = 60;
    private float _maxScroll;
    private float _scrollY;
    private RectangleF _closeRect;
    private bool _placed;
    private bool _finished;
    private string? _result;
    private string? _hoverHit;
    private string? _pressHit;
    private bool _hoverClose;
    private bool _pressClose;
    private int _hoverFoot = -1;
    private int _pressFoot = -1;

    protected ThreeDFormDialog(string title, bool wide, params FootSpec[] foot)
    {
        _title = title;
        _maxW = wide ? 760 : 520;
        _foot = foot;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = ThreeDTheme.Color("--panel");
        Font = ChromeStyle.Ui(13);
        EnableRoundedCorners();
    }

    protected float W => _w;
    protected float ContentW => _w - BodyPadX * 2;
    protected float ContentH { get; set; }
    public string? ResultValue => _result;
    protected bool HasFoot => _foot.Length > 0;
    protected virtual bool Dismissible => true;
    protected bool IsFinished => _finished;

    protected float ViewX(float x) => BodyPadX + x;
    protected float ViewY(float y) => _headH + BodyPadTop + y - _scrollY;
    protected RectangleF ViewRect(RectangleF c) => new(BodyPadX + c.X, _headH + BodyPadTop + c.Y - _scrollY, c.Width, c.Height);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Relayout();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Relayout();
        OnDialogShown();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        OnDialogClosed();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Relayout();
    }

    protected virtual void LayoutBody(UiGraphics g, float contentWidth) { }
    protected virtual void PaintBody(UiGraphics g) { }
    protected virtual bool OnAction(string value) => true;
    protected virtual void OnHit(string id) { }
    protected virtual void OnDialogShown() { }
    protected virtual void OnDialogClosed() { }

    protected void Relayout()
    {
        if (!IsHandleCreated) return;
        var s = ChromeStyle.Scale(this);
        UiGraphics? g = null;
        var titleH = ChromeStyle.Measure(g, _title, ChromeStyle.Ui(16, bold: true)).Height;
        _headH = 12 + Math.Max(28, (float)Math.Ceiling(titleH)) + 10;
        var screen = Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        _w = Math.Min(_maxW, Math.Max(200f, screen.Width / s - 32f));
        _hits.Clear();
        foreach (var spec in _inputs) spec.Placed = false;
        ContentH = 0;
        LayoutBody(g, ContentW);
        foreach (var spec in _inputs)
        {
            if (spec.Placed) continue;
            spec.Hidden = true;
            spec.Rect = RectangleF.Empty;
        }
        var footH = HasFoot ? FootPadTop + BtnH + FootPadBottom : 0f;
        var maxBody = Math.Max(40f, screen.Height / s - 32f - _headH - footH);
        var natural = ContentH + BodyPadTop + BodyPadBottom;
        _bodyH = Math.Min(natural, maxBody);
        _maxScroll = Math.Max(0, natural - _bodyH);
        _scrollY = Math.Clamp(_scrollY, 0, _maxScroll);

        _footRects.Clear();
        var font = ChromeStyle.Ui(13);
        var widths = new float[_foot.Length];
        for (var i = 0; i < _foot.Length; i++)
            widths[i] = (float)Math.Ceiling(ChromeStyle.Measure(g, _foot[i].Label, font).Width) + 26;
        var footTop = _headH + _bodyH + FootPadTop;
        var rightX = _w - 16;
        for (var i = _foot.Length - 1; i >= 0; i--)
        {
            rightX -= widths[i];
            _footRects.Add((new RectangleF(rightX, footTop, widths[i], BtnH), i));
            rightX -= 8;
        }
        _closeRect = new RectangleF(_w - 12 - 28, (_headH - 28) / 2, 28, 28);

        var wPx = (int)Math.Round(_w * s);
        var hPx = (int)Math.Round((_headH + _bodyH + footH) * s);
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
        SyncInputs();
        Invalidate();
    }

    private void Place()
    {
        var s = ChromeStyle.Scale(this);
        var anchor = Owner?.Bounds ?? Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var footH = HasFoot ? FootPadTop + BtnH + FootPadBottom : 0f;
        var x = anchor.X + (int)Math.Round((anchor.Width / s - _w) / 2 * s);
        var y = anchor.Y + (int)Math.Round((anchor.Height / s - (_headH + _bodyH + footH)) / 2 * s);
        var wa = Screen.FromPoint(new Point(anchor.X + anchor.Width / 2, anchor.Y + anchor.Height / 2)).WorkingArea;
        x = Math.Max(wa.Left, Math.Min(wa.Right - Width, x));
        y = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, y));
        Location = new Point(x, y);
    }

    protected static float WrappedTextH(UiGraphics? g, string text, float fontPx, float width, bool bold = false)
    {
        text = Loc.T(text);
        if (string.IsNullOrEmpty(text)) return 0;
        var font = ChromeStyle.Ui(fontPx, bold);
        var measuredH = WpfText.WrappedHeight(text, font, Math.Max(1, Math.Floor(width)));
        var lineH = WpfText.PxSize(font) * 1.33;
        var lines = Math.Max(1, (int)Math.Round(measuredH / Math.Max(1, lineH)));
        return lines * fontPx * 1.4f;
    }

    protected static float[] ProportionalColumns(float totalW, float[] mxw)
    {
        var sum = 0f;
        foreach (var m in mxw) sum += m;
        if (sum <= 0) sum = 1;
        var cols = new float[mxw.Length];
        for (var i = 0; i < mxw.Length; i++) cols[i] = totalW * mxw[i] / sum;
        return cols;
    }

    /// <summary>JavaScript Number(value): empty text is 0, unparsable text is NaN.</summary>
    protected static double CssNumber(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return 0;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
    }

    protected static float MaxMeasure(UiGraphics g, IEnumerable<string> texts, Font font)
    {
        var max = 0f;
        foreach (var t in texts)
            if (!string.IsNullOrEmpty(t)) max = Math.Max(max, ChromeStyle.Measure(g, t, font).Width);
        return max;
    }

    protected TextBox AddInput(string text = "")
    {
        var box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = true,
            Font = ChromeStyle.Ui(13),
            Text = text,
            // Transparent: the dialog paints the rounded box and its fill behind the child.
            BackColor = Color.Transparent,
            ForeColor = ThreeDTheme.Color("--text"),
            Visible = false,
            TabIndex = _inputs.Count,
        };
        var spec = new InputSpec { Box = box };
        _inputs.Add(spec);
        _inputByBox[box] = spec;
        box.Enter += (_, _) =>
        {
            if (!_inputByBox.TryGetValue(box, out var sp)) return;
            EnsureVisible(sp);
            SyncInputs();
            Invalidate();
        };
        box.Leave += (_, _) =>
        {
            if (IsDisposed) return;
            SyncInputs();
            Invalidate();
        };
        box.MouseWheel += (_, e) => ScrollBy(-Math.Sign(e.Delta) * ScrollStep);
        Controls.Add(box);
        return box;
    }

    protected void RemoveInput(TextBox box)
    {
        if (_inputByBox.Remove(box, out var spec)) _inputs.Remove(spec);
        Controls.Remove(box);
        box.Dispose();
    }

    protected bool IsInputInvalid(TextBox box) => _inputByBox.TryGetValue(box, out var spec) && spec.Invalid;

    protected void SetInputInvalid(TextBox box, bool invalid)
    {
        if (!_inputByBox.TryGetValue(box, out var spec) || spec.Invalid == invalid) return;
        spec.Invalid = invalid;
        SyncInputs();
    }

    protected void PlaceInput(TextBox box, RectangleF contentRect, float inset = 8, bool hidden = false)
    {
        if (!_inputByBox.TryGetValue(box, out var spec)) return;
        spec.Rect = contentRect;
        spec.Inset = inset;
        spec.Hidden = hidden || contentRect.Width <= 0 || contentRect.Height <= 0;
        spec.Placed = true;
    }

    protected void FocusInput(TextBox box)
    {
        if (!_inputByBox.TryGetValue(box, out var spec))
        {
            box.Focus();
            return;
        }
        EnsureVisible(spec);
        SyncInputs();
        box.Focus();
        Invalidate();
    }

    private void EnsureVisible(InputSpec spec)
    {
        if (spec.Hidden || !spec.Placed || _maxScroll <= 0) return;
        var top = spec.Rect.Y;
        var bottom = spec.Rect.Y + spec.Rect.Height;
        var min = bottom + BodyPadTop - _bodyH;
        var max = top + BodyPadTop;
        if (min > max)
        {
            _scrollY = Math.Clamp(min, 0, _maxScroll);
            return;
        }
        if (_scrollY < min) _scrollY = Math.Min(min, _maxScroll);
        if (_scrollY > max) _scrollY = Math.Max(max, 0);
        _scrollY = Math.Clamp(_scrollY, 0, _maxScroll);
    }

    private void SyncInputs()
    {
        if (!IsHandleCreated) return;
        var s = ChromeStyle.Scale(this);
        var fore = ThreeDTheme.Color("--text");
        foreach (var spec in _inputs)
        {
            var box = spec.Box;
            if (spec.Hidden || !spec.Placed)
            {
                if (box.Visible) box.Visible = false;
                continue;
            }
            var vx = BodyPadX + spec.Rect.X;
            var vy = _headH + BodyPadTop + spec.Rect.Y - _scrollY;
            if (!box.Visible) box.Visible = true;
            var tbH = box.Height;
            // The WPF shim reports ActualHeight (0) before its first layout pass.
            if (tbH <= 0) tbH = box.PreferredAutoHeight;
            var boxTop = (float)Math.Round(vy * s);
            var boxH = (float)Math.Round(spec.Rect.Height * s);
            var x = (int)Math.Round((vx + spec.Inset) * s);
            var w = Math.Max(8, (int)Math.Round((spec.Rect.Width - 2 * spec.Inset) * s));
            var y = (int)Math.Round(boxTop + Math.Max(0, (boxH - tbH) / 2));
            var bounds = new Rectangle(x, y, w, tbH);
            if (box.Bounds != bounds) box.Bounds = bounds;
            if (box.ForeColor != fore) box.ForeColor = fore;
            // A field scrolled outside the body viewport must not paint over the head or footer.
            var viewTop = _headH;
            var viewBottom = _headH + _bodyH;
            var visTop = Math.Max(vy, viewTop);
            var visBottom = Math.Min(vy + spec.Rect.Height, viewBottom);
            if (visBottom <= visTop + 0.01f)
            {
                SetClip(spec, new Rectangle(0, 0, 0, 0), true);
            }
            else if (vy < viewTop || vy + spec.Rect.Height > viewBottom)
            {
                var clipY = (int)Math.Max(0, Math.Round((visTop - vy) * s));
                var clipH = Math.Max(1, (int)Math.Round((visBottom - visTop) * s));
                SetClip(spec, new Rectangle(0, clipY, w, clipH), true);
            }
            else
            {
                SetClip(spec, Rectangle.Empty, false);
            }
        }
    }

    private static void SetClip(InputSpec spec, Rectangle rect, bool clip)
    {
        var box = spec.Box;
        if (!clip)
        {
            if (!spec.Clipped) return;
            spec.Clipped = false;
            var old = box.Region;
            box.Region = null;
            old?.Dispose();
            return;
        }
        if (spec.Clipped && spec.ClipRect == rect) return;
        spec.Clipped = true;
        spec.ClipRect = rect;
        var oldRegion = box.Region;
        box.Region = new Region(rect);
        oldRegion?.Dispose();
    }

    protected void AddHit(string id, RectangleF contentRect) => _hits.Add(new Hit(id, contentRect));

    protected bool IsHover(string id) => _hoverHit == id;

    private string? HitId(PointF p)
    {
        if (p.Y < _headH || p.Y > _headH + _bodyH) return null;
        var cx = p.X - BodyPadX;
        var cy = p.Y - _headH - BodyPadTop + _scrollY;
        for (var i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].Rect.Contains(cx, cy)) return _hits[i].Id;
        return null;
    }

    private int HitFoot(PointF p)
    {
        foreach (var (rect, index) in _footRects)
            if (rect.Contains(p)) return index;
        return -1;
    }

    protected void OpenSelect(RectangleF contentRect, IEnumerable<(string Value, string Label)> options, string current, Action<string> pick)
    {
        var items = new List<MenuItem>();
        foreach (var o in options)
        {
            var value = o.Value;
            items.Add(new MenuItem { Label = o.Label, Radio = true, Checked = value == current, Action = () => pick(value) });
        }
        var s = ChromeStyle.Scale(this);
        var r = ViewRect(contentRect);
        var pt = PointToScreen(new Point((int)Math.Round(r.Left * s), (int)Math.Round(r.Bottom * s)));
        MenuPopup.ShowMenu(this, items, new Rectangle(pt.X, pt.Y, (int)Math.Round(r.Width * s), 0), theme: ThreeDTheme.Ui());
    }

    protected void PaintWrapped(UiGraphics g, string text, float fontPx, string color, RectangleF contentRect, bool bold = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        ChromeStyle.Text(g, text, ChromeStyle.Ui(fontPx, bold), ThreeDTheme.Color(color), ViewRect(contentRect), StringAlignment.Near, wrap: true, ellipsis: false);
    }

    protected void Rule(UiGraphics g, float contentY)
    {
        using var pen = new Pen(ThreeDTheme.Color("--border"));
        var y = ViewY(contentY) - 0.5f;
        g.DrawLine(pen, ViewX(0), y, ViewX(ContentW), y);
    }

    protected void PaintInputBox(UiGraphics g, RectangleF contentRect, TextBox box)
    {
        if (!_inputByBox.TryGetValue(box, out var spec) || spec.Hidden || !spec.Placed) return;
        var invalid = spec.Invalid;
        var border = ThreeDTheme.Color(invalid ? "--danger" : box.Focused ? "--accent" : "--border-strong");
        var fill = ThreeDTheme.Color(invalid ? "--danger-weak" : "--panel");
        ChromeStyle.Box(g, ViewRect(contentRect), 3, fill, border);
    }

    protected void PaintSelectBox(UiGraphics g, RectangleF contentRect, string label)
    {
        var r = ViewRect(contentRect);
        ChromeStyle.Box(g, r, 3, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border-strong"));
        ChromeStyle.Text(g, label, ChromeStyle.Ui(13), ThreeDTheme.Color("--text"),
            new RectangleF(r.X + 8, r.Y, Math.Max(0, r.Width - 8 - 24), r.Height), StringAlignment.Near);
        ChromeStyle.Icon(g, ThreeDWorkspace.ThreeDIcon("chevronDown"), new RectangleF(r.Right - 22, r.Y + (r.Height - 16) / 2, 16, 16), ThreeDTheme.Color("--text-2"));
    }

    protected void PaintSmallButton(UiGraphics g, RectangleF contentRect, string iconName, string label, bool hot)
    {
        var r = ViewRect(contentRect);
        ChromeStyle.Box(g, r, 5, ThreeDTheme.Color(hot ? "--hover" : "--panel"), ThreeDTheme.Color("--border-strong"));
        var font = ChromeStyle.Ui(12);
        var tw = (float)Math.Ceiling(ChromeStyle.Measure(g, label, font).Width);
        const float iconSz = 14, gap = 6;
        var x = r.X + (r.Width - (iconSz + gap + tw)) / 2;
        ChromeStyle.Icon(g, ThreeDWorkspace.ThreeDIcon(iconName), new RectangleF(x, r.Y + (r.Height - iconSz) / 2, iconSz, iconSz), ThreeDTheme.Color("--text"));
        ChromeStyle.Text(g, label, font, ThreeDTheme.Color("--text"), new RectangleF(x + iconSz + gap, r.Y, tw + 2, r.Height), StringAlignment.Near, ellipsis: false);
    }

    private static void PaintFootButton(UiGraphics g, RectangleF r, FootSpec b, bool hot)
    {
        Color fill, border, fg;
        if (b.Primary)
        {
            fill = ThreeDTheme.Color(hot ? "--accent-hover" : "--accent");
            border = fill;
            fg = ThreeDTheme.Color("--accent-text");
        }
        else
        {
            fill = ThreeDTheme.Color(hot ? "--hover" : "--panel");
            border = ThreeDTheme.Color("--border-strong");
            fg = ThreeDTheme.Color("--text");
        }
        ChromeStyle.Box(g, r, 5, fill, border);
        ChromeStyle.Text(g, b.Label, ChromeStyle.Ui(13), fg, r, StringAlignment.Center);
    }

    protected void RefreshTheme()
    {
        SyncInputs();
        Invalidate();
    }

    protected void ScrollBy(float dy)
    {
        if (_maxScroll <= 0) return;
        var next = Math.Clamp(_scrollY + dy, 0, _maxScroll);
        if (Math.Abs(next - _scrollY) < 0.01f) return;
        _scrollY = next;
        SyncInputs();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = Width / s;
        var h = Height / s;
        using (var bg = new SolidBrush(ThreeDTheme.Color("--panel"))) g.FillRectangle(bg, 0, 0, w, h);
        ChromeStyle.Stroke(g, new RectangleF(0, 0, w, h), RoundedCornerRadius, ThreeDTheme.Color("--border-strong"));

        var titleRight = Dismissible ? w - 16 - 12 - 28 - 8 - 16 : w - 32;
        ChromeStyle.Text(g, _title, ChromeStyle.Ui(16, bold: true), ThreeDTheme.Color("--text"),
            new RectangleF(16, 0, titleRight, _headH));
        if (Dismissible)
        {
            if (_hoverClose) ChromeStyle.Fill(g, _closeRect, 3, ThreeDTheme.Color("--hover"));
            ChromeStyle.Icon(g, "3d:close", new RectangleF(_closeRect.X + 5, _closeRect.Y + 5, 18, 18),
                ThreeDTheme.Color(_hoverClose ? "--text" : "--text-2"));
        }
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
            g.DrawLine(pen, 0, _headH - 0.5f, w, _headH - 0.5f);

        var state = g.Save();
        g.SetClip(new RectangleF(0, _headH, w, _bodyH), CombineMode.Intersect);
        PaintBody(g);
        g.Restore(state);

        if (_maxScroll > 0)
        {
            var track = _bodyH - 8;
            var thumbH = Math.Max(24, _bodyH * _bodyH / (_bodyH + _maxScroll));
            var thumbY = _headH + 4 + (track - thumbH) * Math.Clamp(_scrollY / _maxScroll, 0, 1);
            ChromeStyle.Fill(g, new RectangleF(w - 10, thumbY, 6, thumbH), 3, ThreeDTheme.Color("--border-strong"));
        }

        if (HasFoot)
        {
            var footTop = _headH + _bodyH;
            using (var pen = new Pen(ThreeDTheme.Color("--border")))
                g.DrawLine(pen, 0, footTop - 0.5f, w, footTop - 0.5f);
            foreach (var (rect, index) in _footRects)
                PaintFootButton(g, rect, _foot[index], index == _hoverFoot || index == _pressFoot);
        }
    }

    private static PointF Css(object c, MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(c);
        return new PointF(e.X / s, e.Y / s);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = Css(this, e);
        var close = Dismissible && _closeRect.Contains(p);
        var foot = HitFoot(p);
        var hit = close || foot >= 0 ? null : HitId(p);
        if (close == _hoverClose && foot == _hoverFoot && hit == _hoverHit) return;
        _hoverClose = close;
        _hoverFoot = foot;
        _hoverHit = hit;
        Cursor = close || foot >= 0 || hit != null ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_hoverClose && _hoverFoot < 0 && _hoverHit == null) return;
        _hoverClose = false;
        _hoverFoot = -1;
        _hoverHit = null;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var p = Css(this, e);
        _pressClose = Dismissible && _closeRect.Contains(p);
        _pressFoot = HitFoot(p);
        _pressHit = _pressClose || _pressFoot >= 0 ? null : HitId(p);
        // Like a browser mousedown on a control, this takes focus off a text field (committing its change).
        Focus();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var p = Css(this, e);
        var pressClose = _pressClose;
        var pressFoot = _pressFoot;
        var pressHit = _pressHit;
        _pressClose = false;
        _pressFoot = -1;
        _pressHit = null;
        if (pressClose && _closeRect.Contains(p))
        {
            Finish(null);
            return;
        }
        var foot = HitFoot(p);
        if (pressFoot >= 0 && foot == pressFoot)
        {
            ClickFoot(foot);
            return;
        }
        if (pressHit != null)
        {
            var hit = HitId(p);
            if (hit == pressHit) OnHit(hit);
        }
        if (!IsDisposed) Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollBy(-Math.Sign(e.Delta) * ScrollStep);
    }

    private void ClickFoot(int i)
    {
        if (_finished || i < 0 || i >= _foot.Length) return;
        if (OnAction(_foot[i].Value))
        {
            Finish(_foot[i].Value);
            return;
        }
        if (!IsDisposed) Invalidate();
    }

    protected void Finish(string? value)
    {
        if (_finished) return;
        _finished = true;
        _result = value;
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.Alt) == 0)
        {
            if (keyData == Keys.Escape)
            {
                if (Dismissible) Finish(null);
                return true;
            }
            if (keyData == Keys.Enter)
            {
                if (!HasFoot && !Dismissible) return true;
                for (var i = 0; i < _foot.Length; i++)
                {
                    if (!_foot[i].Primary) continue;
                    ClickFoot(i);
                    return true;
                }
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
