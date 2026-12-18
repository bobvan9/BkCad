// Modern colour picker: saturation/value field, hue strip, hex field and live RGB readout, in the
// shared AppDialog frame. Replaces the legacy Win32 ChooseColor dialog for true-colour pickers.

using System.Drawing.Drawing2D;
using System.Globalization;
using BkCad.Editor;
using WColor = System.Windows.Media.Color;
using WGradientStop = System.Windows.Media.GradientStop;
using WLinearGradientBrush = System.Windows.Media.LinearGradientBrush;
using WPen = System.Windows.Media.Pen;
using WPoint = System.Windows.Point;
using WRect = System.Windows.Rect;
using WRectangleGeometry = System.Windows.Media.RectangleGeometry;

namespace BkCad.App.Chrome;

internal sealed class ColorPickerDialog : AppDialog
{
    private const float DialogW = 420f;
    private const float SvH = 180f;
    private const float HueW = 20f;
    private const float HueGap = 10f;
    private const float RowGap = 14f;
    private const float RowH = 32f;

    private enum DragMode { None, Sv, Hue }

    private readonly TextBox _hex;
    private float _h, _s, _v;
    private bool _syncing;
    private DragMode _drag;
    private RectangleF _svRect, _hueRect, _previewRect, _hexRect, _rgbRect;

    public ColorPickerDialog(Color initial) : base("Select color", DialogW)
    {
        (_h, _s, _v) = ToHsv(initial);
        SetButtons(
            new DialogButton("Cancel", DialogResult.Cancel),
            new DialogButton("OK", DialogResult.OK, primary: true));
        DefaultButtonIndex = 1;
        _hex = new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = true,
            MaxLength = 7,
            Font = ChromeStyle.Ui(13),
            BackColor = ThemeManager.Active.BgInput,
            ForeColor = ThemeManager.Active.Fg,
            Text = HexText(),
        };
        _hex.TextChanged += (_, _) =>
        {
            if (_syncing) return;
            if (!TryParseHex(_hex.Text, out var c)) return;
            var (h, s, v) = ToHsv(c);
            if (s > 0 && v > 0) _h = h;
            _s = s;
            _v = v;
            Invalidate();
        };
        _hex.Enter += (_, _) => Invalidate();
        _hex.Leave += (_, _) =>
        {
            SyncHexText();
            Invalidate();
        };
        Controls.Add(_hex);
    }

    /// <summary>Shows the picker modal over owner; returns the chosen colour, or null when cancelled.</summary>
    public static Color? Pick(object? owner, Color initial)
    {
        using var dlg = new ColorPickerDialog(initial);
        dlg.ShowDialog(owner);
        return dlg.Result == DialogResult.OK ? dlg.SelectedColor : null;
    }

    public Color SelectedColor => FromHsv(_h, _s, _v);

    private string HexText()
    {
        var c = SelectedColor;
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    private void SyncHexText()
    {
        var text = HexText();
        if (_hex.Text == text) return;
        _syncing = true;
        _hex.Text = text;
        _syncing = false;
    }

    private static bool TryParseHex(string text, out Color color)
    {
        color = Color.Black;
        var s = text.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        color = Color.FromArgb(255, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
        return true;
    }

    private static (float H, float S, float V) ToHsv(Color c)
    {
        float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        float h;
        if (d <= 1e-6f) h = 0;
        else if (max == r) h = 60f * (((g - b) / d) % 6f);
        else if (max == g) h = 60f * ((b - r) / d + 2f);
        else h = 60f * ((r - g) / d + 4f);
        if (h < 0) h += 360f;
        return (h, max <= 1e-6f ? 0 : d / max, max);
    }

    private static Color FromHsv(float h, float s, float v)
    {
        h = (h % 360f + 360f) % 360f;
        var c = v * s;
        var x = c * (1f - Math.Abs(h / 60f % 2f - 1f));
        var m = v - c;
        float r, g, b;
        if (h < 60f) { r = c; g = x; b = 0; }
        else if (h < 120f) { r = x; g = c; b = 0; }
        else if (h < 180f) { r = 0; g = c; b = x; }
        else if (h < 240f) { r = 0; g = x; b = c; }
        else if (h < 300f) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return Color.FromArgb(255, ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    private static int ToByte(float f) => (int)Math.Round(Math.Clamp(f, 0f, 1f) * 255f);

    // ---- layout ----

    protected override float MeasureBody(UiGraphics? g, float contentWidth)
    {
        _svRect = new RectangleF(0, 0, Math.Max(40, contentWidth - HueW - HueGap), SvH);
        _hueRect = new RectangleF(_svRect.Right + HueGap, 0, HueW, SvH);
        var rowY = SvH + RowGap;
        _previewRect = new RectangleF(0, rowY, 48, RowH);
        _hexRect = new RectangleF(60, rowY, 116, RowH);
        _rgbRect = new RectangleF(188, rowY, Math.Max(0, contentWidth - 188), RowH);
        return rowY + RowH;
    }

    protected override void OnLayout()
    {
        var s = ChromeStyle.Scale(this);
        if (_hex == null) return;
        var x = (int)Math.Round((PadX + _hexRect.X + 9) * s);
        var w = Math.Max(8, (int)Math.Round((_hexRect.Width - 18) * s));
        var top = (float)Math.Round(BodyTop + _hexRect.Y) * s;
        var boxH = (float)Math.Round(_hexRect.Height * s);
        _hex.Location = new Point(x, (int)Math.Round(top + Math.Max(0, (boxH - _hex.Height) / 2)));
        _hex.Width = w;
    }

    // ---- paint ----

    private static WColor WpfColor(Color c) => WColor.FromArgb(c.A, c.R, c.G, c.B);

    private static WLinearGradientBrush TwoStop(WPoint from, WPoint to, WColor a, WColor b)
    {
        var br = new WLinearGradientBrush { StartPoint = from, EndPoint = to };
        br.GradientStops.Add(new WGradientStop(a, 0));
        br.GradientStops.Add(new WGradientStop(b, 1));
        br.Freeze();
        return br;
    }

    private static WLinearGradientBrush HueStripBrush()
    {
        var br = new WLinearGradientBrush { StartPoint = new WPoint(0, 0), EndPoint = new WPoint(0, 1) };
        for (var i = 0; i <= 6; i++)
            br.GradientStops.Add(new WGradientStop(WpfColor(FromHsv(i * 60f, 1f, 1f)), i / 6.0));
        br.Freeze();
        return br;
    }

    protected override void PaintBody(UiGraphics g)
    {
        var t = T;
        var dc = g.Context;

        // Saturation/value field: pure hue, washed to white on the left and to black at the bottom.
        var sv = new WRect(_svRect.X, _svRect.Y, _svRect.Width, _svRect.Height);
        dc.DrawRoundedRectangle(UiGraphics.ToBrush(FromHsv(_h, 1f, 1f)), null, sv, 4, 4);
        var clip = new WRectangleGeometry(sv, 4, 4);
        dc.PushClip(clip);
        dc.DrawRectangle(TwoStop(new WPoint(0, 0), new WPoint(1, 0), WColor.FromArgb(255, 255, 255, 255), WColor.FromArgb(0, 255, 255, 255)), null, sv);
        dc.DrawRectangle(TwoStop(new WPoint(0, 0), new WPoint(0, 1), WColor.FromArgb(0, 0, 0, 0), WColor.FromArgb(255, 0, 0, 0)), null, sv);
        dc.Pop();
        dc.DrawRoundedRectangle(null, new WPen(UiGraphics.ToBrush(t.Border), 1), sv, 4, 4);

        // Hue strip.
        var hr = new WRect(_hueRect.X, _hueRect.Y, _hueRect.Width, _hueRect.Height);
        dc.DrawRoundedRectangle(HueStripBrush(), null, hr, 4, 4);
        dc.DrawRoundedRectangle(null, new WPen(UiGraphics.ToBrush(t.Border), 1), hr, 4, 4);

        // Field marker: white ring over a dark outline so it reads on any colour.
        var mx = _svRect.X + _s * _svRect.Width;
        var my = _svRect.Y + (1f - _v) * _svRect.Height;
        using (var outline = new Pen(Color.FromArgb(150, 0, 0, 0), 3.4f))
            g.DrawEllipse(outline, mx - 6, my - 6, 12, 12);
        using (var ring = new Pen(Color.White, 2f))
            g.DrawEllipse(ring, mx - 6, my - 6, 12, 12);

        // Hue marker: a white pill spanning the strip.
        var hy = _hueRect.Y + _h / 360f * _hueRect.Height;
        var pill = new RectangleF(_hueRect.X - 3, Math.Clamp(hy, _hueRect.Y, _hueRect.Bottom) - 4.5f, _hueRect.Width + 6, 9);
        ChromeStyle.Box(g, pill, 4.5f, Color.White, t.BorderStrong, 1.2f);

        // Preview chip, hex field and RGB readout.
        ChromeStyle.Box(g, _previewRect, 4, SelectedColor, t.BorderStrong);
        var focused = _hex.Focused;
        ChromeStyle.Box(g, _hexRect, 4, t.BgInput, focused ? t.Accent : t.BorderStrong, focused ? 1.5f : 1f);
        var c = SelectedColor;
        ChromeStyle.Text(g, $"RGB  {c.R}, {c.G}, {c.B}", ChromeStyle.Ui(12), t.FgMuted, _rgbRect, StringAlignment.Near, wrap: false, ellipsis: false);
    }

    // ---- mouse ----

    private bool OverSv(PointF p) => ToClient(_svRect).Contains(p);

    private bool OverHue(PointF p) => ToClient(_hueRect).Contains(p);

    private void UpdateSv(PointF p)
    {
        var r = ToClient(_svRect);
        _s = Math.Clamp((p.X - r.X) / r.Width, 0f, 1f);
        _v = Math.Clamp(1f - (p.Y - r.Y) / r.Height, 0f, 1f);
        SyncHexText();
        Invalidate();
    }

    private void UpdateHue(PointF p)
    {
        var r = ToClient(_hueRect);
        _h = Math.Clamp((p.Y - r.Y) / r.Height, 0f, 1f) * 360f;
        SyncHexText();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var p = PointOf(e);
        if (OverSv(p))
        {
            _drag = DragMode.Sv;
            UpdateSv(p);
        }
        else if (OverHue(p))
        {
            _drag = DragMode.Hue;
            UpdateHue(p);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag != DragMode.None && (e.Button & MouseButtons.Left) == 0) _drag = DragMode.None;
        var p = PointOf(e);
        if (_drag == DragMode.Sv)
        {
            UpdateSv(p);
            return;
        }
        if (_drag == DragMode.Hue)
        {
            UpdateHue(p);
            return;
        }
        Cursor = OverControl(p) || OverSv(p) || OverHue(p) ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left) _drag = DragMode.None;
    }
}
