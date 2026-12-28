// Shared drawing helpers for the custom chrome: DIP layout units, the bundled
// Noto Sans SC and Cascadia Mono text, rounded boxes, tooltips.

using System.Drawing.Drawing2D;
using System.Drawing.Text;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal static class ChromeStyle
{
    private static readonly Dictionary<(float, bool, bool), Font> Fonts = new();
    private static readonly Dictionary<(string, Font), SizeF> MeasureCache = new();

    /// <summary>Layout scale: WPF chrome already works in device-independent pixels.</summary>
    public static float Scale(object? c) => 1f;

    /// <summary>Begin a paint pass in layout units (WPF DIPs, already DPI-scaled by the compositor).</summary>
    public static float BeginScale(UiGraphics g, object? c)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        return 1f;
    }

    public static Font Ui(float px, bool bold = false, bool mono = false)
    {
        if (Fonts.TryGetValue((px, bold, mono), out var f)) return f;
        f = mono
            ? new Font(MonoFamily(), px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel)
            : UiFonts.Create(px, bold, GraphicsUnit.Pixel);
        Fonts[(px, bold, mono)] = f;
        return f;
    }

    /// <summary>The one UI font family for every text surface (native chrome, dialogs, panels, PDF web app).</summary>
    public static string UiFamily(bool mono = false) => mono ? MonoFamily() : UiFonts.FamilyName;

    public static string MonoFamily()
    {
        foreach (var name in new[] { "Cascadia Mono", "Consolas" })
        {
            try
            {
                using var f = new FontFamily(name);
                if (f.Name == name) return name;
            }
            catch
            {
                // try the next family
            }
        }
        return "Consolas";
    }

    public static SizeF Measure(UiGraphics? g, string text, Font font)
    {
        text = Loc.T(text);
        var key = (text, font);
        if (MeasureCache.TryGetValue(key, out var size)) return size;
        var ft = WpfText.Make(text, font, Color.Black, 1.0, false, false, 0);
        size = new SizeF((float)Math.Ceiling(ft.WidthIncludingTrailingWhitespace), (float)Math.Ceiling(ft.Height));
        if (MeasureCache.Count > 4000) MeasureCache.Clear();
        MeasureCache[key] = size;
        return size;
    }

    public static SizeF Measure(string text, Font font) => Measure(null, text, font);

    public static void Text(UiGraphics g, string text, Font font, Color color, RectangleF r,
        StringAlignment align = StringAlignment.Near, bool wrap = false, bool ellipsis = true)
    {
        text = Loc.T(text);
        if (string.IsNullOrEmpty(text) || r.Width <= 0) return;
        var maxW = wrap ? (double)r.Width : ellipsis ? (double)r.Width : 0;
        var ft = WpfText.Make(text, font, color, g.PixelsPerDip, wrap, ellipsis, maxW);
        double x = r.X;
        if (align == StringAlignment.Center) x = r.X + Math.Max(0, (r.Width - ft.Width) / 2);
        else if (align == StringAlignment.Far) x = r.X + Math.Max(0, r.Width - ft.Width);
        double y = wrap ? r.Y + Math.Max(0, (r.Height - ft.Height) / 2) : r.Y + (r.Height - ft.Height) / 2;
        g.DrawText(ft, x, y);
    }

    public static void Text(UiGraphics g, string text, Font font, Color color, RectangleF r,
        ContentAlignment align, bool wrap = false, bool ellipsis = true)
    {
        Text(g, text, font, color, r, ToAlignment(align), wrap, ellipsis);
    }

    private static StringAlignment ToAlignment(ContentAlignment align) => align switch
    {
        ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter => StringAlignment.Center,
        ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => StringAlignment.Far,
        _ => StringAlignment.Near,
    };

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0 || r.Width <= 0 || r.Height <= 0)
        {
            path.AddRectangle(r);
            return path;
        }
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Fill(UiGraphics g, RectangleF r, float radius, Color color)
    {
        using var path = Round(r, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void Fill(UiGraphics g, RectangleF r, float radius, System.Drawing.Brush brush)
    {
        using var path = Round(r, radius);
        g.FillPath(brush, path);
    }

    public static void Stroke(UiGraphics g, RectangleF r, float radius, Color color, float width = 1)
    {
        var inset = width / 2;
        var rr = RectangleF.Inflate(r, -inset, -inset);
        using var path = Round(rr, Math.Max(0, radius - inset));
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    public static void Box(UiGraphics g, RectangleF r, float radius, Color fill, Color border, float width = 1)
    {
        Fill(g, r, radius, fill);
        Stroke(g, r, radius, border, width);
    }

    public static void Icon(UiGraphics g, string name, RectangleF box, Color color,
        SvgIconPalette? palette = null, string? tones = null, float strokeScale = 1f) =>
        SvgIcons.Draw(g, name, box, color, palette, tones, strokeScale);

    /// <summary>The vector colour chip used by the layer and property panels.</summary>
    public static void Swatch(UiGraphics g, RectangleF r, Color fill)
    {
        Fill(g, r, 2.5f, fill);
        Stroke(g, r, 2.5f, ThemeManager.Active.BorderStrong);
    }

    public static RectangleF Center(RectangleF host, float w, float h) =>
        new(host.X + (host.Width - w) / 2, host.Y + (host.Height - h) / 2, w, h);

    public static Color Mixed(Color a, Color b, float t) =>
        Color.FromArgb(
            (int)(a.A + (b.A - a.A) * t),
            (int)(a.R + (b.R - a.R) * t),
            (int)(a.G + (b.G - a.G) * t),
            (int)(a.B + (b.B - a.B) * t));
}

internal sealed record TipSpec(string Title, string? Desc = null, string? Keys = null);

/// <summary>Themed system chrome for WPF windows (dark title bar via DWMWA_USE_IMMERSIVE_DARK_MODE).</summary>
internal static class NativeTheme
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>No-op: panel scrollbars are custom-drawn (AutoScrollBar).</summary>
    public static void Scrollbars(Control c, bool dark) { }

    /// <summary>Dark OS title bar for a native window frame.</summary>
    public static void TitleBar(IntPtr hwnd, bool dark)
    {
        var v = dark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref v, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Warn("DWM title bar colouring is unavailable on this Windows build.", ex);
        }
    }
}

internal static class Tooltips
{
    private static TooltipForm? _form;
    private static object? _host;
    private static TipSpec? _tip;
    private static Point _anchor;
    private static readonly System.Windows.Forms.Timer Delay = new() { Interval = 550 };

    static Tooltips()
    {
        Delay.Tick += (_, _) =>
        {
            Delay.Stop();
            ShowNow();
        };
    }

    /// <summary>Called on mouse move over a chrome hotspot.</summary>
    public static void Hover(Control host, TipSpec? tip, Point screenPoint) => HoverCore(host, tip, screenPoint);

    /// <summary>Called on mouse move over a chrome hotspot hosted by a dialog.</summary>
    public static void Hover(Form host, TipSpec? tip, Point screenPoint) => HoverCore(host, tip, screenPoint);

    private static void HoverCore(object host, TipSpec? tip, Point screenPoint)
    {
        if (tip == null)
        {
            Hide();
            return;
        }
        _anchor = screenPoint;
        if (ReferenceEquals(_host, host) && _tip != null && _tip.Title == tip.Title && _tip.Desc == tip.Desc && _tip.Keys == tip.Keys && _form != null)
        {
            _form.Place(_anchor);
            return;
        }
        var quick = _form != null;
        _host = host;
        _tip = tip;
        Delay.Stop();
        Delay.Interval = quick ? 80 : 550;
        if (!quick) HideForm();
        Delay.Start();
    }

    private static bool HostDisposed(object host) => host switch
    {
        Form f => f.IsDisposed,
        Control c => c.IsDisposed,
        _ => true,
    };

    private static System.Windows.Window? HostWindow(object host) => host switch
    {
        Form f => f,
        Control c => System.Windows.Window.GetWindow(c),
        _ => null,
    };

    private static void ShowNow()
    {
        if (_tip == null || _host == null || HostDisposed(_host)) return;
        var theme = ThemeManager.Active;
        if (_form == null)
        {
            _form = new TooltipForm();
            var owner = HostWindow(_host);
            if (owner != null) _form.Show(owner);
            else _form.Show();
        }
        _form.SetContent(_tip, theme);
        _form.Place(_anchor);
    }

    public static void Hide()
    {
        Delay.Stop();
        _host = null;
        _tip = null;
        HideForm();
    }

    private static void HideForm()
    {
        _form?.Hide();
        _form = null;
    }
}

internal sealed class TooltipForm : Form
{
    private TipSpec? _tip;
    private UiTheme _theme = ThemeManager.Active;

    public TooltipForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = ThemeManager.Active.TooltipBg;
        DoubleBuffered = true;
        EnableRoundedCorners(6f);
    }

    protected override bool ShowWithoutActivation => true;

    public void SetContent(TipSpec tip, UiTheme theme)
    {
        _tip = tip;
        _theme = theme;
        var titleFont = ChromeStyle.Ui(12, bold: true);
        var descFont = ChromeStyle.Ui(12);
        var titleW = ChromeStyle.Measure(null, tip.Title, titleFont).Width;
        var keyW = tip.Keys == null ? 0 : ChromeStyle.Measure(null, tip.Keys, ChromeStyle.Ui(11, mono: true)).Width + 14;
        var descW = tip.Desc == null ? 0 : ChromeStyle.Measure(null, tip.Desc, descFont).Width;
        var content = Math.Max(titleW + (tip.Keys == null ? 0 : keyW + 8), descW);
        var width = Math.Clamp((int)Math.Ceiling(content) + 18, 60, 280);
        var height = 12 + 17 + (tip.Desc == null ? 0 : 17);
        Size = new Size(width, height);
        BackColor = theme.TooltipBg;
        Invalidate();
    }

    public void Place(Point anchor)
    {
        var w = Width;
        var h = Height;
        var x = anchor.X - 10;
        var y = anchor.Y + 18;
        var screen = Screen.FromPoint(anchor).WorkingArea;
        if (x + w > screen.Right - 4) x = screen.Right - 4 - w;
        if (x < screen.Left + 4) x = screen.Left + 4;
        if (y + h > screen.Bottom - 4) y = anchor.Y - h - 10;
        Location = new Point(x, y);
        if (!Visible) Show();
    }

    protected override void OnPaint(UiGraphics e)
    {
        if (_tip == null) return;
        var s = ChromeStyle.BeginScale(e, this);
        var r = new RectangleF(0, 0, (float)(Width / s), (float)(Height / s));
        ChromeStyle.Fill(e, r, 6, _theme.TooltipBg);
        var titleFont = ChromeStyle.Ui(12, bold: true);
        var titleW = ChromeStyle.Measure(e, _tip.Title, titleFont).Width;
        ChromeStyle.Text(e, _tip.Title, titleFont, _theme.TooltipFg, new RectangleF(9, 6, titleW + 2, 17));
        if (_tip.Keys != null)
        {
            var kf = ChromeStyle.Ui(11, mono: true);
            var kw = ChromeStyle.Measure(e, _tip.Keys, kf).Width + 10;
            var kr = new RectangleF(9 + titleW + 8, 7, kw, 15);
            ChromeStyle.Stroke(e, kr, 4, Color.FromArgb(140, _theme.TooltipFg.R, _theme.TooltipFg.G, _theme.TooltipFg.B));
            ChromeStyle.Text(e, _tip.Keys, kf,
                Color.FromArgb(200, _theme.TooltipFg.R, _theme.TooltipFg.G, _theme.TooltipFg.B),
                new RectangleF(kr.X + 5, kr.Y, kw, kr.Height));
        }
        if (_tip.Desc != null)
            ChromeStyle.Text(e, _tip.Desc, ChromeStyle.Ui(12),
                Color.FromArgb(205, _theme.TooltipFg.R, _theme.TooltipFg.G, _theme.TooltipFg.B),
                new RectangleF(9, 23, (float)(Width / s) - 18, 17));
    }
}
