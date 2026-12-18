// Paint workspace modal dialogs: new picture, resize, rotate by angle, text,
// export/compress and merge. Styled like the parametric dialogs (ThreeDFormDialog).

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.App.Paint;

internal sealed record ExportOptions(ImageFormat Format, int Quality, int MaxLongEdge);

internal sealed record MergeRequest(List<string> Files, bool IncludeCurrent, MergeOptions Options);

internal abstract class PaintDialogBase : ThreeDFormDialog
{
    protected PaintDialogBase(string title, bool wide, params FootSpec[] foot) : base(title, wide, foot) { }

    protected static float LabelWidth(UiGraphics g, params string[] labels)
    {
        var font = ChromeStyle.Ui(12);
        var w = 0f;
        foreach (var l in labels) w = Math.Max(w, (float)Math.Ceiling(ChromeStyle.Measure(g, l, font).Width));
        return w;
    }

    protected void PaintLabel(UiGraphics g, string text, RectangleF contentRect) =>
        ChromeStyle.Text(g, text, ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"), ViewRect(contentRect), StringAlignment.Near);

    protected void PaintCheck(UiGraphics g, RectangleF contentRect, bool on)
    {
        var r = ViewRect(contentRect);
        var box = new RectangleF(r.X + 1, r.Y + (r.Height - 16) / 2, 16, 16);
        ChromeStyle.Box(g, box, 3, ThreeDTheme.Color(on ? "--accent" : "--panel"), ThreeDTheme.Color(on ? "--accent" : "--border-strong"));
        if (on) ChromeStyle.Icon(g, "check", new RectangleF(box.X + 2.5f, box.Y + 2.5f, 11, 11), ThreeDTheme.Color("--accent-text"));
    }

    protected static bool TryDimension(string wText, string hText, out int width, out int height)
    {
        width = height = 0;
        var w = ParseInt(wText, 1, 20000);
        var h = ParseInt(hText, 1, 20000);
        if (w < 0 || h < 0) return false;
        if ((long)w * h > ImageCodec.MaxPixels) return false;
        width = w;
        height = h;
        return true;
    }

    protected static int ParseInt(string text, int min, int max)
    {
        text = text.Trim();
        if (text.Length == 0) return -1;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return -1;
        if (!double.IsFinite(v) || Math.Floor(v) != v || v < min || v > max) return -1;
        return (int)v;
    }
}

internal sealed class PaintNewDialog : PaintDialogBase
{
    private static readonly string[] Labels = { "Width (px)", "Height (px)", "Background" };
    private static readonly SKColor[] Backgrounds = { SKColors.White, SKColors.Black, SKColors.Transparent };

    private readonly TextBox _wBox, _hBox;
    private int _bg;
    private string _errorText = "";
    private readonly RectangleF[] _labelRects = new RectangleF[3];
    private RectangleF _wRect, _hRect, _bgRect, _errRect;
    private float _errH;

    public (int Width, int Height, SKColor Background)? Result { get; private set; }

    public PaintNewDialog() : base("New picture", false,
        new FootSpec("Cancel", "cancel"), new FootSpec("Create", "ok", primary: true))
    {
        _wBox = AddInput("1024");
        _wBox.AccessibleName = Loc.T(Labels[0]);
        _hBox = AddInput("768");
        _hBox.AccessibleName = Loc.T(Labels[1]);
    }

    protected override void OnHit(string id)
    {
        if (id != "bg") return;
        var options = new[] { ("0", "White"), ("1", "Black"), ("2", "Transparent") };
        OpenSelect(_bgRect, options, _bg.ToString(CultureInfo.InvariantCulture), value =>
        {
            _bg = int.Parse(value, CultureInfo.InvariantCulture);
            Relayout();
        });
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        SetInputInvalid(_wBox, false);
        SetInputInvalid(_hBox, false);
        if (!TryDimension(_wBox.Text, _hBox.Text, out var w, out var h))
        {
            var wBad = ParseInt(_wBox.Text, 1, 20000) < 0;
            var hBad = ParseInt(_hBox.Text, 1, 20000) < 0;
            SetInputInvalid(_wBox, true);
            SetInputInvalid(_hBox, true);
            _errorText = wBad || hBad
                ? "Enter a width and height from 1 to 20000 pixels."
                : "The picture is too large.";
            Relayout();
            return false;
        }
        _errorText = "";
        Result = (w, h, Backgrounds[_bg]);
        return true;
    }

    protected override void OnDialogShown() => FocusInput(_wBox);

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        var labelW = LabelWidth(g, Labels);
        var gridX = labelW + 12;
        var gridW = Math.Max(20, contentW - gridX);
        for (var i = 0; i < 3; i++) _labelRects[i] = new RectangleF(0, i * 36, labelW, 28);
        _wRect = new RectangleF(gridX, 0, gridW, 28);
        _hRect = new RectangleF(gridX, 36, gridW, 28);
        _bgRect = new RectangleF(gridX, 72, gridW, 28);
        PlaceInput(_wBox, _wRect);
        PlaceInput(_hBox, _hRect);
        AddHit("bg", _bgRect);
        var y = 112f;
        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, _errH);
        ContentH = y + _errH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        for (var i = 0; i < 3; i++) PaintLabel(g, Labels[i], _labelRects[i]);
        PaintInputBox(g, _wRect, _wBox);
        PaintInputBox(g, _hRect, _hBox);
        PaintSelectBox(g, _bgRect, _bg == 0 ? "White" : _bg == 1 ? "Black" : "Transparent");
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", _errRect);
    }
}

internal sealed class PaintResizeDialog : PaintDialogBase
{
    private const string Hint = "Pixels are resampled with a high-quality filter.";
    private const string AspectLabel = "Keep aspect ratio";
    private static readonly string[] Labels = { "Width (px)", "Height (px)" };

    private readonly int _srcW, _srcH;
    private readonly TextBox _wBox, _hBox;
    private bool _lockAspect = true;
    private bool _syncing;
    private string _errorText = "";
    private readonly RectangleF[] _labelRects = new RectangleF[2];
    private RectangleF _wRect, _hRect, _lockRect, _errRect, _hintRect;
    private float _errH, _hintH;

    public (int Width, int Height)? Result { get; private set; }

    public PaintResizeDialog(int srcW, int srcH) : base("Resize picture", false,
        new FootSpec("Cancel", "cancel"), new FootSpec("OK", "ok", primary: true))
    {
        _srcW = srcW;
        _srcH = srcH;
        _wBox = AddInput(srcW.ToString(CultureInfo.InvariantCulture));
        _wBox.AccessibleName = Loc.T(Labels[0]);
        _hBox = AddInput(srcH.ToString(CultureInfo.InvariantCulture));
        _hBox.AccessibleName = Loc.T(Labels[1]);
        _wBox.TextChanged += (_, _) => SyncAspect(_wBox, _hBox, horizontal: true);
        _hBox.TextChanged += (_, _) => SyncAspect(_hBox, _wBox, horizontal: false);
    }

    private void SyncAspect(TextBox changed, TextBox other, bool horizontal)
    {
        if (_syncing || !_lockAspect) return;
        var text = changed.Text.Trim();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v) || v <= 0) return;
        var derived = horizontal ? v * _srcH / _srcW : v * _srcW / _srcH;
        var n = (int)Math.Round(derived, MidpointRounding.AwayFromZero);
        if (n < 1) return;
        _syncing = true;
        other.Text = n.ToString(CultureInfo.InvariantCulture);
        _syncing = false;
    }

    protected override void OnHit(string id)
    {
        if (id != "lock") return;
        _lockAspect = !_lockAspect;
        if (_lockAspect) SyncAspect(_wBox, _hBox, horizontal: true);
        Relayout();
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        SetInputInvalid(_wBox, false);
        SetInputInvalid(_hBox, false);
        if (!TryDimension(_wBox.Text, _hBox.Text, out var w, out var h))
        {
            var wBad = ParseInt(_wBox.Text, 1, 20000) < 0;
            var hBad = ParseInt(_hBox.Text, 1, 20000) < 0;
            SetInputInvalid(_wBox, true);
            SetInputInvalid(_hBox, true);
            _errorText = wBad || hBad
                ? "Enter a width and height from 1 to 20000 pixels."
                : "The picture is too large.";
            Relayout();
            return false;
        }
        _errorText = "";
        Result = (w, h);
        return true;
    }

    protected override void OnDialogShown() => FocusInput(_wBox);

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        var labelW = LabelWidth(g, Labels);
        var gridX = labelW + 12;
        var gridW = Math.Max(20, contentW - gridX);
        _labelRects[0] = new RectangleF(0, 0, labelW, 28);
        _labelRects[1] = new RectangleF(0, 36, labelW, 28);
        _wRect = new RectangleF(gridX, 0, gridW, 28);
        _hRect = new RectangleF(gridX, 36, gridW, 28);
        PlaceInput(_wBox, _wRect);
        PlaceInput(_hBox, _hRect);
        _lockRect = new RectangleF(0, 76, contentW, 28);
        AddHit("lock", _lockRect);
        var y = 120f;
        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, _errH);
        y += _errH + (_errH > 0 ? 8 : 0);
        _hintH = WrappedTextH(g, Hint, 12, contentW);
        _hintRect = new RectangleF(0, y, contentW, _hintH);
        ContentH = y + _hintH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        for (var i = 0; i < 2; i++) PaintLabel(g, Labels[i], _labelRects[i]);
        PaintInputBox(g, _wRect, _wBox);
        PaintInputBox(g, _hRect, _hBox);
        PaintCheck(g, new RectangleF(0, 76, 28, 28), _lockAspect);
        ChromeStyle.Text(g, AspectLabel, ChromeStyle.Ui(12.5f), ThreeDTheme.Color("--text"), ViewRect(new RectangleF(28, 76, ContentW - 28, 28)));
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", _errRect);
        PaintWrapped(g, Hint, 12, "--text-2", _hintRect);
    }
}

internal sealed class PaintRotateDialog : PaintDialogBase
{
    private const string AngleLabel = "Angle (degrees)";
    private const string Hint = "Positive angles turn clockwise. The canvas grows to fit the rotated picture; new corners stay transparent.";
    private readonly TextBox _angle;
    private string _errorText = "";
    private RectangleF _labelRect, _angleRect, _errRect, _hintRect;
    private float _errH, _hintH;

    public float? Result { get; private set; }

    public PaintRotateDialog() : base("Rotate by angle", false,
        new FootSpec("Cancel", "cancel"), new FootSpec("OK", "ok", primary: true))
    {
        _angle = AddInput("15");
        _angle.AccessibleName = Loc.T(AngleLabel);
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        SetInputInvalid(_angle, false);
        var text = _angle.Text.Trim();
        var v = text.Length == 0 ? double.NaN : CssNumber(text);
        if (!double.IsFinite(v) || Math.Abs(v) > 36000)
        {
            SetInputInvalid(_angle, true);
            _errorText = "Enter an angle in degrees.";
            Relayout();
            return false;
        }
        _errorText = "";
        Result = (float)v;
        return true;
    }

    protected override void OnDialogShown() => FocusInput(_angle);

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        var labelW = LabelWidth(g, AngleLabel);
        var gridX = labelW + 12;
        _labelRect = new RectangleF(0, 0, labelW, 28);
        _angleRect = new RectangleF(gridX, 0, Math.Max(20, contentW - gridX), 28);
        PlaceInput(_angle, _angleRect);
        var y = 40f;
        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, _errH);
        y += _errH + (_errH > 0 ? 8 : 0);
        _hintH = WrappedTextH(g, Hint, 12, contentW);
        _hintRect = new RectangleF(0, y, contentW, _hintH);
        ContentH = y + _hintH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        PaintLabel(g, AngleLabel, _labelRect);
        PaintInputBox(g, _angleRect, _angle);
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", _errRect);
        PaintWrapped(g, Hint, 12, "--text-2", _hintRect);
    }
}

internal sealed class PaintTextDialog : PaintDialogBase
{
    private const string TextLabel = "Text";
    private const string SizeLabel = "Font size (px)";
    private const string BoldLabel = "Bold";
    private readonly TextBox _text, _size;
    private bool _bold;
    private string _errorText = "";
    private RectangleF _textLabelRect, _textRect, _sizeLabelRect, _sizeRect, _boldRect, _errRect;
    private float _errH;

    public (string Text, float FontSize, bool Bold)? Result { get; private set; }

    public PaintTextDialog(float defaultSize) : base("Add text", false,
        new FootSpec("Cancel", "cancel"), new FootSpec("Add", "ok", primary: true))
    {
        _text = AddInput();
        _text.Multiline = true;
        _text.AcceptsReturn = true;
        _text.AutoSize = false;
        _text.ScrollBars = ScrollBars.Vertical;
        _text.AccessibleName = Loc.T(TextLabel);
        _size = AddInput(((int)MathF.Round(defaultSize)).ToString(CultureInfo.InvariantCulture));
        _size.AccessibleName = Loc.T(SizeLabel);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Enter && _text.Focused) return false;
        if (keyData == (Keys.Control | Keys.Enter))
        {
            if (OnAction("ok")) Finish("ok");
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnHit(string id)
    {
        if (id != "bold") return;
        _bold = !_bold;
        Relayout();
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        SetInputInvalid(_size, false);
        var hasText = _text.Text.Trim().Length > 0;
        var size = CssNumber(_size.Text);
        var sizeOk = double.IsFinite(size) && size >= 4 && size <= 500;
        if (!hasText || !sizeOk)
        {
            SetInputInvalid(_size, !sizeOk);
            _errorText = !hasText ? "Enter some text." : "Enter a font size from 4 to 500 pixels.";
            Relayout();
            return false;
        }
        _errorText = "";
        Result = (_text.Text.Replace("\r\n", "\n"), (float)size, _bold);
        return true;
    }

    protected override void OnDialogShown() => FocusInput(_text);

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        _textLabelRect = new RectangleF(0, 0, contentW, 18);
        _textRect = new RectangleF(0, 22, contentW, 116);
        _text.Height = (int)Math.Round(82 * ChromeStyle.Scale(this));
        PlaceInput(_text, _textRect);
        var labelW = LabelWidth(g, SizeLabel);
        _sizeLabelRect = new RectangleF(0, 150, labelW, 28);
        _sizeRect = new RectangleF(labelW + 12, 150, 90, 28);
        PlaceInput(_size, _sizeRect);
        _boldRect = new RectangleF(labelW + 12 + 90 + 14, 150, 90, 28);
        AddHit("bold", _boldRect);
        var y = 190f;
        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, _errH);
        ContentH = y + _errH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        PaintLabel(g, TextLabel, _textLabelRect);
        PaintInputBox(g, _textRect, _text);
        PaintLabel(g, SizeLabel, _sizeLabelRect);
        PaintInputBox(g, _sizeRect, _size);
        PaintCheck(g, new RectangleF(_boldRect.X, _boldRect.Y, 28, 28), _bold);
        ChromeStyle.Text(g, BoldLabel, ChromeStyle.Ui(12.5f), ThreeDTheme.Color("--text"),
            ViewRect(new RectangleF(_boldRect.X + 28, _boldRect.Y, _boldRect.Width - 28, 28)));
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", _errRect);
    }
}

internal sealed class PaintExportDialog : PaintDialogBase
{
    private const string FmtHint = "PNG is lossless and ignores the quality value; JPEG and WebP use quality 1–100.";
    private const string EdgeHint = "0 or empty keeps the original size. Smaller pictures are never scaled up.";
    private static readonly string[] Labels = { "Format", "Quality", "Max long edge (px)" };

    private ImageFormat _format;
    private readonly int _srcW, _srcH;
    private readonly int _batchCount;
    private readonly Func<ExportOptions, (int W, int H, long Bytes)>? _measure;
    private readonly TextBox _quality, _edge;
    private string _errorText = "";
    private string _info = "";
    private float _infoH;
    private System.Windows.Forms.Timer? _timer;
    private readonly RectangleF[] _labelRects = new RectangleF[3];
    private RectangleF _formatRect, _qualityRect, _edgeRect, _fmtHintRect, _edgeHintRect, _errRect, _infoRect;
    private float _errH, _fmtHintH, _edgeHintH;

    public ExportOptions? Options { get; private set; }

    public PaintExportDialog(int srcW, int srcH, ImageFormat format, int batchCount = 0,
        Func<ExportOptions, (int W, int H, long Bytes)>? measure = null)
        : base(batchCount > 0 ? "Batch compress" : "Export picture", false,
            new FootSpec("Cancel", "cancel"), new FootSpec(batchCount > 0 ? "Compress" : "Export", "ok", primary: true))
    {
        _srcW = srcW;
        _srcH = srcH;
        _format = format;
        _batchCount = batchCount;
        _measure = measure;
        _quality = AddInput("85");
        _quality.AccessibleName = Loc.T(Labels[1]);
        _edge = AddInput("");
        _edge.AccessibleName = Loc.T(Labels[2]);
        if (batchCount > 0) _info = Loc.F("Applies to {0} selected pictures.", batchCount);
        _quality.TextChanged += (_, _) => { ScheduleMeasure(); Invalidate(); };
        _edge.TextChanged += (_, _) => { ScheduleMeasure(); Invalidate(); };
    }

    protected override void OnDialogClosed()
    {
        _timer?.Stop();
        _timer?.Dispose();
        _timer = null;
    }

    private void ScheduleMeasure()
    {
        if (_measure == null) return;
        if (_timer == null)
        {
            _timer = new System.Windows.Forms.Timer { Interval = 350 };
            _timer.Tick += (_, _) =>
            {
                _timer!.Stop();
                if (!IsDisposed) RefreshInfo();
            };
        }
        _timer.Stop();
        _timer.Start();
    }

    private ExportOptions LooseOptions()
    {
        var edge = 0;
        var edgeText = _edge.Text.Trim();
        if (edgeText.Length > 0)
        {
            var ev = CssNumber(edgeText);
            if (double.IsFinite(ev) && ev >= 0 && ev <= 20000) edge = (int)ev;
        }
        var quality = 85;
        var qualityText = _quality.Text.Trim();
        if (qualityText.Length > 0)
        {
            var qv = CssNumber(qualityText);
            if (double.IsFinite(qv) && qv >= 1 && qv <= 100) quality = (int)qv;
        }
        return new ExportOptions(_format, quality, edge);
    }

    private void RefreshInfo()
    {
        if (_measure == null) return;
        try
        {
            var r = _measure(LooseOptions());
            _info = Loc.F("Result: {0} × {1} px, {2}", r.W, r.H, PaintWorkspace.FormatBytes(r.Bytes));
        }
        catch (Exception ex)
        {
            AppLog.Warn("PIC: export size preview could not be calculated.", ex);
            _info = "";
        }
        Relayout();
    }

    protected override void OnHit(string id)
    {
        if (id != "format") return;
        var options = new[] { ("Png", "PNG"), ("Jpeg", "JPEG"), ("Webp", "WebP") };
        OpenSelect(_formatRect, options, _format.ToString(), value =>
        {
            _format = Enum.Parse<ImageFormat>(value);
            ScheduleMeasure();
            Relayout();
        });
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        var maxEdge = 0;
        var edgeOk = true;
        var edgeText = _edge.Text.Trim();
        if (edgeText.Length > 0)
        {
            var ev = CssNumber(edgeText);
            if (double.IsFinite(ev) && Math.Floor(ev) == ev && ev >= 0 && ev <= 20000) maxEdge = (int)ev;
            else edgeOk = false;
        }
        var quality = 85;
        var qualityOk = true;
        if (_format != ImageFormat.Png)
        {
            var qv = CssNumber(_quality.Text);
            if (double.IsFinite(qv) && Math.Floor(qv) == qv && qv >= 1 && qv <= 100) quality = (int)qv;
            else qualityOk = false;
        }
        SetInputInvalid(_quality, !qualityOk);
        SetInputInvalid(_edge, !edgeOk);
        if (!qualityOk || !edgeOk)
        {
            _errorText = !qualityOk ? "Enter a quality from 1 to 100." : "Enter a maximum long edge from 0 to 20000 pixels.";
            Relayout();
            return false;
        }
        _errorText = "";
        Options = new ExportOptions(_format, quality, maxEdge);
        return true;
    }

    protected override void OnDialogShown()
    {
        if (_measure != null) RefreshInfo();
        FocusInput(_format == ImageFormat.Png ? _edge : _quality);
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        var labelW = LabelWidth(g, Labels);
        var gridX = labelW + 12;
        var gridW = Math.Max(20, contentW - gridX);
        var showQuality = _format != ImageFormat.Png;
        _labelRects[0] = new RectangleF(0, 0, labelW, 28);
        _formatRect = new RectangleF(gridX, 0, gridW, 28);
        _labelRects[1] = showQuality ? new RectangleF(0, 36, labelW, 28) : RectangleF.Empty;
        _qualityRect = showQuality ? new RectangleF(gridX, 36, gridW, 28) : RectangleF.Empty;
        var edgeY = showQuality ? 72f : 36f;
        _labelRects[2] = new RectangleF(0, edgeY, labelW, 28);
        _edgeRect = new RectangleF(gridX, edgeY, gridW, 28);
        PlaceInput(_quality, _qualityRect, hidden: !showQuality);
        PlaceInput(_edge, _edgeRect);
        AddHit("format", _formatRect);
        var y = edgeY + 34f;
        _fmtHintH = WrappedTextH(g, FmtHint, 12, contentW);
        _fmtHintRect = new RectangleF(0, y, contentW, _fmtHintH);
        y += _fmtHintH + 8;
        _edgeHintH = WrappedTextH(g, EdgeHint, 12, contentW);
        _edgeHintRect = new RectangleF(0, y, contentW, _edgeHintH);
        y += _edgeHintH + 8;
        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, _errH);
        y += _errH + (_errH > 0 ? 8 : 0);
        _infoH = _info.Length > 0 ? WrappedTextH(g, _info, 12.5f, contentW, bold: true) : 0;
        _infoRect = new RectangleF(0, y, contentW, _infoH);
        ContentH = y + _infoH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        PaintLabel(g, Labels[0], _labelRects[0]);
        if (_labelRects[1].Height > 0) PaintLabel(g, Labels[1], _labelRects[1]);
        PaintLabel(g, Labels[2], _labelRects[2]);
        PaintSelectBox(g, _formatRect, ImageFile.DisplayName(_format));
        if (_qualityRect.Height > 0) PaintInputBox(g, _qualityRect, _quality);
        PaintInputBox(g, _edgeRect, _edge);
        PaintWrapped(g, FmtHint, 12, "--text-2", _fmtHintRect);
        PaintWrapped(g, EdgeHint, 12, "--text-2", _edgeHintRect);
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", _errRect);
        if (_infoH > 0) PaintWrapped(g, _info, 12.5f, "--text", _infoRect, bold: true);
    }
}

internal sealed class PaintMergeDialog : PaintDialogBase
{
    private const string Hint = "The merged picture opens as a new picture. The current picture can be included as the first source.";
    private const string AddLabel = "Add pictures...";
    private const string ClearLabel = "Clear list";

    private readonly bool _hasCurrent;
    private readonly int _curW, _curH;
    private readonly List<string> _files = new();
    private readonly TextBox _gapInput;
    private bool _includeCurrent = true;
    private MergeDirection _direction = MergeDirection.Vertical;
    private int _columns = 2;
    private int _align;
    private int _bg;
    private string _errorText = "";
    private RectangleF _curRect, _listLabelRect, _listRect, _addRect, _clearRect;
    private RectangleF _dirLabel, _dirRect, _colLabel, _colRect, _gapLabel, _gapRect, _alignLabel, _alignRect, _bgLabel, _bgRect;
    private RectangleF _errRect, _hintRect;
    private float _errH, _hintH;

    public MergeRequest? Result { get; private set; }

    private bool ShowColumns => _direction == MergeDirection.Grid;

    private (string Value, string Label)[] AlignOptions() => _direction == MergeDirection.Horizontal
        ? new[] { ("0", "Top"), ("1", "Centered"), ("2", "Bottom") }
        : new[] { ("0", "Left"), ("1", "Centered"), ("2", "Right") };

    private string AlignLabel() => _align switch
    {
        0 => _direction == MergeDirection.Horizontal ? "Top" : "Left",
        1 => "Centered",
        _ => _direction == MergeDirection.Horizontal ? "Bottom" : "Right",
    };

    public PaintMergeDialog(string currentTitle, int curW, int curH, bool hasCurrent) : base("Merge pictures", false,
        new FootSpec("Cancel", "cancel"), new FootSpec("Merge", "ok", primary: true))
    {
        _hasCurrent = hasCurrent;
        _curW = curW;
        _curH = curH;
        _includeCurrent = hasCurrent;
        _gapInput = AddInput("8");
        _gapInput.AccessibleName = Loc.T("Spacing (px)");
    }

    protected override void OnHit(string id)
    {
        switch (id)
        {
            case "current":
                _includeCurrent = !_includeCurrent;
                Relayout();
                break;
            case "add":
                PickFiles();
                break;
            case "clear":
                _files.Clear();
                _errorText = "";
                Relayout();
                break;
            case "dir":
                OpenSelect(_dirRect, new[] { ("Vertical", "Vertical"), ("Horizontal", "Horizontal"), ("Grid", "Grid layout") },
                    _direction.ToString(), value =>
                    {
                        _direction = Enum.Parse<MergeDirection>(value);
                        Relayout();
                    });
                break;
            case "cols":
                OpenSelect(_colRect, Enumerable.Range(2, 7).Select(i =>
                        (i.ToString(CultureInfo.InvariantCulture), i.ToString(CultureInfo.InvariantCulture))),
                    _columns.ToString(CultureInfo.InvariantCulture), value =>
                    {
                        _columns = int.Parse(value, CultureInfo.InvariantCulture);
                        Relayout();
                    });
                break;
            case "align":
                OpenSelect(_alignRect, AlignOptions(),
                    _align.ToString(CultureInfo.InvariantCulture), value =>
                    {
                        _align = int.Parse(value, CultureInfo.InvariantCulture);
                        Relayout();
                    });
                break;
            case "bg":
                OpenSelect(_bgRect, new[] { ("0", "White"), ("1", "Black"), ("2", "Transparent") },
                    _bg.ToString(CultureInfo.InvariantCulture), value =>
                    {
                        _bg = int.Parse(value, CultureInfo.InvariantCulture);
                        Relayout();
                    });
                break;
        }
    }

    private void PickFiles()
    {
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T("Add pictures"),
            Multiselect = true,
            Filter = Loc.T(PaintWorkspace.OpenPictureFilter),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        foreach (var f in dlg.FileNames)
            if (!_files.Contains(f, StringComparer.OrdinalIgnoreCase)) _files.Add(f);
        _errorText = "";
        Relayout();
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        SetInputInvalid(_gapInput, false);
        var gap = ParseInt(_gapInput.Text, 0, 500);
        var total = _files.Count + (_hasCurrent && _includeCurrent ? 1 : 0);
        if (gap < 0)
        {
            SetInputInvalid(_gapInput, true);
            _errorText = "Enter a spacing from 0 to 500 pixels.";
            Relayout();
            return false;
        }
        if (total < 2)
        {
            _errorText = "Add at least two pictures to merge.";
            Relayout();
            return false;
        }
        _errorText = "";
        Result = new MergeRequest(new List<string>(_files), _hasCurrent && _includeCurrent, new MergeOptions
        {
            Direction = _direction,
            Columns = _columns,
            Gap = gap,
            Align = _align switch { 0 => MergeAlign.Start, 1 => MergeAlign.Center, _ => MergeAlign.End },
            Background = _bg switch { 0 => SKColors.White, 1 => SKColors.Black, _ => SKColors.Transparent },
        });
        return true;
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        var y = 0f;
        _curRect = RectangleF.Empty;
        if (_hasCurrent)
        {
            _curRect = new RectangleF(0, y, contentW, 28);
            AddHit("current", _curRect);
            y += 36;
        }
        _listLabelRect = new RectangleF(0, y, contentW, 18);
        y += 22;
        var names = string.Join(", ", _files.Select(Path.GetFileName));
        var textH = _files.Count == 0 ? 0 : WrappedTextH(g, names, 12, contentW - 20);
        var listH = Math.Clamp(textH + 16, 36, 140);
        _listRect = new RectangleF(0, y, contentW, listH);
        y += listH + 8;
        var buttonFont = ChromeStyle.Ui(12);
        var addW = (float)Math.Ceiling(ChromeStyle.Measure(g, AddLabel, buttonFont).Width) + 14 + 6 + 22;
        var clearW = (float)Math.Ceiling(ChromeStyle.Measure(g, ClearLabel, buttonFont).Width) + 14 + 6 + 22;
        _addRect = new RectangleF(0, y, addW, 28);
        _clearRect = new RectangleF(addW + 8, y, clearW, 28);
        AddHit("add", _addRect);
        AddHit("clear", _clearRect);
        y += 36;

        var labelW = LabelWidth(g, "Direction", "Columns", "Spacing (px)", "Align", "Background");
        var gridX = labelW + 12;
        var gridW = Math.Max(20, contentW - gridX);
        _dirLabel = new RectangleF(0, y, labelW, 28);
        _dirRect = new RectangleF(gridX, y, gridW, 28);
        AddHit("dir", _dirRect);
        y += 36;
        _colLabel = RectangleF.Empty;
        _colRect = RectangleF.Empty;
        if (ShowColumns)
        {
            _colLabel = new RectangleF(0, y, labelW, 28);
            _colRect = new RectangleF(gridX, y, gridW, 28);
            AddHit("cols", _colRect);
            y += 36;
        }
        _gapLabel = new RectangleF(0, y, labelW, 28);
        _gapRect = new RectangleF(gridX, y, gridW, 28);
        PlaceInput(_gapInput, _gapRect);
        y += 36;
        _alignLabel = new RectangleF(0, y, labelW, 28);
        _alignRect = new RectangleF(gridX, y, gridW, 28);
        AddHit("align", _alignRect);
        y += 36;
        _bgLabel = new RectangleF(0, y, labelW, 28);
        _bgRect = new RectangleF(gridX, y, gridW, 28);
        AddHit("bg", _bgRect);
        y += 44;

        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, _errH);
        y += _errH + (_errH > 0 ? 8 : 0);
        _hintH = WrappedTextH(g, Hint, 12, contentW);
        _hintRect = new RectangleF(0, y, contentW, _hintH);
        ContentH = y + _hintH;
    }

    private void PaintListButton(UiGraphics g, RectangleF contentRect, string iconName, string label)
    {
        var r = ViewRect(contentRect);
        ChromeStyle.Box(g, r, 5, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border-strong"));
        var font = ChromeStyle.Ui(12);
        var tw = (float)Math.Ceiling(ChromeStyle.Measure(g, label, font).Width);
        const float iconSz = 14, gap = 6;
        var x = r.X + (r.Width - (iconSz + gap + tw)) / 2;
        ChromeStyle.Icon(g, iconName, new RectangleF(x, r.Y + (r.Height - iconSz) / 2, iconSz, iconSz), ThreeDTheme.Color("--text"));
        ChromeStyle.Text(g, label, font, ThreeDTheme.Color("--text"), new RectangleF(x + iconSz + gap, r.Y, tw + 2, r.Height), StringAlignment.Near, ellipsis: false);
    }

    protected override void PaintBody(UiGraphics g)
    {
        if (_hasCurrent)
        {
            PaintCheck(g, new RectangleF(0, 0, 28, 28), _includeCurrent);
            ChromeStyle.Text(g, Loc.F("Include the current picture ({0} × {1} px)", _curW, _curH), ChromeStyle.Ui(12.5f),
                ThreeDTheme.Color("--text"), ViewRect(new RectangleF(28, 0, ContentW - 28, 28)));
        }
        PaintLabel(g, "Pictures to merge", _listLabelRect);
        var listR = ViewRect(_listRect);
        ChromeStyle.Box(g, listR, 3, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border-strong"));
        var inner = new RectangleF(_listRect.X + 10, _listRect.Y + 8, _listRect.Width - 20, _listRect.Height - 16);
        if (_files.Count == 0)
            PaintWrapped(g, "No pictures added yet.", 12, "--text-2", inner);
        else
            PaintWrapped(g, string.Join(", ", _files.Select(Path.GetFileName)), 12, "--text", inner);
        PaintListButton(g, _addRect, "plus", AddLabel);
        PaintListButton(g, _clearRect, "trash", ClearLabel);

        PaintLabel(g, "Direction", _dirLabel);
        PaintSelectBox(g, _dirRect, _direction == MergeDirection.Vertical ? "Vertical" : _direction == MergeDirection.Horizontal ? "Horizontal" : "Grid layout");
        if (ShowColumns)
        {
            PaintLabel(g, "Columns", _colLabel);
            PaintSelectBox(g, _colRect, _columns.ToString(CultureInfo.InvariantCulture));
        }
        PaintLabel(g, "Spacing (px)", _gapLabel);
        PaintInputBox(g, _gapRect, _gapInput);
        PaintLabel(g, "Align", _alignLabel);
        PaintSelectBox(g, _alignRect, AlignLabel());
        PaintLabel(g, "Background", _bgLabel);
        PaintSelectBox(g, _bgRect, _bg == 0 ? "White" : _bg == 1 ? "Black" : "Transparent");
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", _errRect);
        PaintWrapped(g, Hint, 12, "--text-2", _hintRect);
    }
}
