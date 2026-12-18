// Floating result panel for screenshot translate: the recognized text, the
// translation, copy buttons and loading/error states. Borderless, topmost;
// closes on Esc, the close button, Ctrl+C, or when it loses focus.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal sealed class TranslatePanel : Form
{
    private const float PanelW = 420f;
    private const float PadX = 16f;
    private const float PadTop = 12f;
    private const float PadBottom = 12f;
    private const float HeaderH = 26f;
    private const float LabelH = 16f;
    private const float OrigFontSize = 12.5f;
    private const float TransFontSize = 14f;
    private const float MaxOrigH = 92f;
    private const float MaxTransH = 340f;
    private const string IdClose = "close";
    private const string IdCopyOrig = "copy-orig";
    private const string IdCopyTrans = "copy-trans";
    private const string IdRetry = "retry";

    private readonly record struct Layout(
        RectangleF Close, RectangleF OrigLabel, RectangleF Original, RectangleF Status,
        RectangleF TransLabel, RectangleF Translation, RectangleF Error,
        RectangleF Retry, RectangleF CopyOriginal, RectangleF CopyTranslation,
        float Divider1Y, float Divider2Y, float Height);

    private readonly Rectangle _anchorPx;
    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 1400 };

    private Layout _layout;
    private string _original = "";
    private string _translation = "";
    private string _direction = "";
    private string _busy = "";
    private string _error = "";
    private string _hover = "";
    private string _pressed = "";
    private string _copied = "";

    public TranslatePanel(Rectangle selectionScreenPx)
    {
        _anchorPx = selectionScreenPx;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Topmost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        BackColor = ThemeManager.Active.BgPanel;
        Text = "BkCad";
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copied = "";
            if (!IsDisposed) Invalidate();
        };
        Relayout();
    }

    /// <summary>Invoked by the Retry button after a translation failure.</summary>
    public Action? RetryRequested { get; set; }

    private bool HasOriginal => _original.Length > 0;
    private bool HasTranslation => _translation.Length > 0;
    private bool ShowRetry => _error.Length > 0 && HasOriginal && _busy.Length == 0;

    public void SetBusy(string text)
    {
        if (IsDisposed) return;
        _busy = text;
        _error = "";
        Relayout();
    }

    public void SetOriginal(string text)
    {
        if (IsDisposed) return;
        _original = text;
        Relayout();
    }

    public void SetResult(string direction, string translation)
    {
        if (IsDisposed) return;
        _direction = direction;
        _translation = translation;
        _busy = "";
        _error = "";
        Relayout();
    }

    public void ShowError(string message)
    {
        if (IsDisposed) return;
        _busy = "";
        _error = message;
        Relayout();
    }

    // ---- layout ------------------------------------------------------------

    private static float WrappedH(string text, float px, float width) =>
        (float)Math.Ceiling(WpfText.WrappedHeight(text, ChromeStyle.Ui(px), Math.Max(1, width)));

    private static float ParaH(string text, float px, float width, float maxH) =>
        Math.Min(maxH, WrappedH(text, px, width));

    private static float BtnW(string label)
    {
        var font = ChromeStyle.Ui(12, bold: true);
        return (float)Math.Ceiling(ChromeStyle.Measure(null, label, font).Width) + 20f;
    }

    private void MeasureLayout()
    {
        const float contentW = PanelW - PadX * 2;
        var y = PadTop;
        var close = new RectangleF(PanelW - PadX - 24, y - 3, 24, 24);
        y += HeaderH + 6;
        var div1 = y;
        y += 1 + 10;

        var origLabel = RectangleF.Empty;
        var orig = RectangleF.Empty;
        var status = RectangleF.Empty;
        var transLabel = RectangleF.Empty;
        var trans = RectangleF.Empty;
        var error = RectangleF.Empty;
        if (_error.Length > 0 && !HasOriginal)
        {
            var eh = WrappedH(_error, 12.5f, contentW);
            error = new RectangleF(PadX, y, contentW, eh);
            y += eh + 12;
        }
        else
        {
            if (HasOriginal)
            {
                origLabel = new RectangleF(PadX, y, contentW, LabelH);
                y += LabelH + 2;
                var oh = ParaH(_original, OrigFontSize, contentW, MaxOrigH);
                orig = new RectangleF(PadX, y, contentW, oh);
                y += oh + 12;
            }
            if (_busy.Length > 0)
            {
                status = new RectangleF(PadX, y, contentW, 20);
                y += 20 + 12;
            }
            if (HasTranslation)
            {
                transLabel = new RectangleF(PadX, y, contentW, LabelH);
                y += LabelH + 2;
                var th = ParaH(_translation, TransFontSize, contentW, MaxTransH);
                trans = new RectangleF(PadX, y, contentW, th);
                y += th + 12;
            }
            if (_error.Length > 0)
            {
                var eh = WrappedH(_error, 12.5f, contentW);
                error = new RectangleF(PadX, y, contentW, eh);
                y += eh + 12;
            }
        }

        var retry = RectangleF.Empty;
        var copyOrig = RectangleF.Empty;
        var copyTrans = RectangleF.Empty;
        var div2 = -1f;
        if (HasOriginal || HasTranslation)
        {
            div2 = y;
            y += 1 + 10;
            var rowY = y;
            var x = PanelW - PadX;
            if (HasTranslation)
            {
                var w = BtnW("Copy translation");
                x -= w;
                copyTrans = new RectangleF(x, rowY, w, 30);
                x -= 8;
            }
            if (HasOriginal)
            {
                var w = BtnW("Copy original");
                x -= w;
                copyOrig = new RectangleF(x, rowY, w, 30);
                x -= 8;
            }
            if (ShowRetry)
            {
                var w = BtnW("Retry");
                x -= w;
                retry = new RectangleF(x, rowY, w, 30);
                x -= 8;
            }
            y += 30 + PadBottom;
        }
        _layout = new Layout(close, origLabel, orig, status, transLabel, trans, error,
            retry, copyOrig, copyTrans, div1, div2, y);
    }

    private void Relayout()
    {
        if (IsDisposed) return;
        MeasureLayout();
        var w = (int)Math.Ceiling(PanelW);
        var h = (int)Math.Ceiling(_layout.Height);
        Width = w;
        Height = h;
        Place(w, h);
        Invalidate();
    }

    private void Place(int w, int h)
    {
        var scale = Win32Screen.SystemScale();
        var sel = new Rectangle(
            (int)Math.Round(_anchorPx.Left / scale), (int)Math.Round(_anchorPx.Top / scale),
            (int)Math.Round(_anchorPx.Width / scale), (int)Math.Round(_anchorPx.Height / scale));
        var wa = Screen.FromRectangle(sel).WorkingArea;
        const int gap = 10, edge = 8;
        var x = sel.Right + gap;
        var y = sel.Top;
        if (x + w > wa.Right - edge)
        {
            x = Math.Clamp(sel.Left, wa.Left + edge, Math.Max(wa.Left + edge, wa.Right - edge - w));
            y = sel.Bottom + gap;
            if (y + h > wa.Bottom - edge) y = sel.Top - gap - h;
        }
        if (y + h > wa.Bottom - edge) y = wa.Bottom - edge - h;
        if (y < wa.Top + edge) y = wa.Top + edge;
        Bounds = new Rectangle(x, y, w, h);
    }

    // ---- painting ----------------------------------------------------------

    protected override void OnPaint(UiGraphics g)
    {
        var theme = ThemeManager.Active;
        var l = _layout;
        var w = PanelW;
        var h = Math.Max(l.Height, ClientSize.Height);
        using (var bg = new SolidBrush(theme.BgPanel)) g.FillRectangle(bg, 0, 0, w, h);
        ChromeStyle.Stroke(g, new RectangleF(0.5f, 0.5f, w - 1, h - 1), 0, theme.BorderStrong);

        ChromeStyle.Icon(g, "languages", new RectangleF(PadX, PadTop + 1, 18, 18), theme.Accent);
        ChromeStyle.Text(g, "Screen translate", ChromeStyle.Ui(13, bold: true), theme.Fg,
            new RectangleF(PadX + 24, PadTop - 2, 170, 24));
        if (_direction.Length > 0)
            ChromeStyle.Text(g, _direction, ChromeStyle.Ui(11.5f), theme.FgMuted,
                new RectangleF(l.Close.X - 124, PadTop - 2, 116, 24), StringAlignment.Far);
        if (_hover == IdClose || _pressed == IdClose)
            ChromeStyle.Fill(g, l.Close, 5, _pressed == IdClose ? theme.BgActive : theme.BgHover);
        ChromeStyle.Icon(g, "x", new RectangleF(l.Close.X + 5, l.Close.Y + 5, 14, 14),
            _hover == IdClose ? theme.Fg : theme.FgMuted);

        using (var line = new Pen(theme.Border))
        {
            g.DrawLine(line, PadX, l.Divider1Y + 0.5f, w - PadX, l.Divider1Y + 0.5f);
            if (l.Divider2Y >= 0)
                g.DrawLine(line, PadX, l.Divider2Y + 0.5f, w - PadX, l.Divider2Y + 0.5f);
        }

        if (!l.OrigLabel.IsEmpty)
            ChromeStyle.Text(g, "Original", ChromeStyle.Ui(11, bold: true), theme.FgFaint, l.OrigLabel);
        if (!l.Original.IsEmpty)
            DrawParagraph(g, _original, ChromeStyle.Ui(OrigFontSize), theme.FgMuted, l.Original);
        if (!l.Status.IsEmpty)
            ChromeStyle.Text(g, _busy, ChromeStyle.Ui(12.5f), theme.AccentText, l.Status);
        if (!l.TransLabel.IsEmpty)
            ChromeStyle.Text(g, "Translation", ChromeStyle.Ui(11, bold: true), theme.FgFaint, l.TransLabel);
        if (!l.Translation.IsEmpty)
            DrawParagraph(g, _translation, ChromeStyle.Ui(TransFontSize), theme.Fg, l.Translation);
        if (!l.Error.IsEmpty)
            DrawParagraph(g, _error, ChromeStyle.Ui(12.5f), theme.Danger, l.Error);

        if (!l.CopyTranslation.IsEmpty)
            PaintButton(g, theme, l.CopyTranslation, CopyLabel(IdCopyTrans, "Copy translation"), IdCopyTrans, true);
        if (!l.CopyOriginal.IsEmpty)
            PaintButton(g, theme, l.CopyOriginal, CopyLabel(IdCopyOrig, "Copy original"), IdCopyOrig, false);
        if (!l.Retry.IsEmpty)
            PaintButton(g, theme, l.Retry, "Retry", IdRetry, false);
        if (l.Divider2Y >= 0)
            ChromeStyle.Text(g, "Bing Translate", ChromeStyle.Ui(10.5f), theme.FgFaint,
                new RectangleF(PadX, l.Divider2Y + 11, 100, 30));
    }

    private string CopyLabel(string id, string label) => _copied == id ? "Copied" : label;

    private static void DrawParagraph(UiGraphics g, string text, Font font, Color color, RectangleF r)
    {
        var ft = WpfText.Make(text, font, color, g.PixelsPerDip, wrap: true, ellipsis: true, Math.Max(1, r.Width));
        if (ft.Height > r.Height + 0.5)
        {
            ft.MaxTextHeight = r.Height;
            ft.Trimming = System.Windows.TextTrimming.CharacterEllipsis;
        }
        g.DrawText(ft, r.X, r.Y);
    }

    private void PaintButton(UiGraphics g, UiTheme theme, RectangleF r, string label, string id, bool primary)
    {
        var hot = _hover == id;
        var down = _pressed == id;
        Color fill, border, fg;
        if (primary)
        {
            fill = hot || down ? theme.AccentStrong : theme.Accent;
            border = fill;
            fg = theme.AccentFg;
        }
        else
        {
            fill = down ? theme.BgActive : hot ? theme.BgHover : theme.BgInput;
            border = hot || down ? theme.BorderStrong : theme.Border;
            fg = theme.Fg;
        }
        if (_copied == id) fg = primary ? theme.AccentFg : theme.Success;
        ChromeStyle.Box(g, r, 6, fill, border);
        var font = ChromeStyle.Ui(12, bold: true);
        ChromeStyle.Text(g, label, font, fg, new RectangleF(r.X + 10, r.Y, r.Width - 20, r.Height), StringAlignment.Center);
    }

    // ---- input -------------------------------------------------------------

    private string? HitTest(PointF p)
    {
        var l = _layout;
        if (l.Close.Contains(p)) return IdClose;
        if (!l.CopyTranslation.IsEmpty && l.CopyTranslation.Contains(p)) return IdCopyTrans;
        if (!l.CopyOriginal.IsEmpty && l.CopyOriginal.Contains(p)) return IdCopyOrig;
        if (!l.Retry.IsEmpty && l.Retry.Contains(p)) return IdRetry;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var id = HitTest(new PointF(e.X, e.Y)) ?? "";
        if (id == _hover) return;
        _hover = id;
        Cursor = id.Length > 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover.Length == 0) return;
        _hover = "";
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var id = HitTest(new PointF(e.X, e.Y));
        if (id == null) return;
        _pressed = id;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _pressed.Length == 0) return;
        var id = _pressed;
        _pressed = "";
        Capture = false;
        Invalidate();
        if (HitTest(new PointF(e.X, e.Y)) == id) Click(id);
    }

    private void Click(string id)
    {
        if (id == IdClose)
        {
            Close();
            return;
        }
        if (id == IdCopyOrig)
        {
            Copy(_original, IdCopyOrig);
            return;
        }
        if (id == IdCopyTrans)
        {
            Copy(_translation, IdCopyTrans);
            return;
        }
        if (id == IdRetry) RetryRequested?.Invoke();
    }

    private void Copy(string text, string id)
    {
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            AppLog.Warn("Clipboard copy failed.", ex);
            return;
        }
        _copied = id;
        _copiedTimer.Stop();
        _copiedTimer.Start();
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape)
        {
            Close();
            return true;
        }
        if (key == Keys.C && (keyData & Keys.Control) != 0)
        {
            if (HasTranslation) Copy(_translation, IdCopyTrans);
            else Copy(_original, IdCopyOrig);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _copiedTimer.Dispose();
        base.OnFormClosed(e);
    }
}
