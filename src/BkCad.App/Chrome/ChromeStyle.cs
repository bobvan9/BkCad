// Shared drawing helpers for the custom chrome: CSS-pixel layout, Segoe UI
// and Cascadia Mono text, rounded boxes, tooltips.

using System.Drawing.Drawing2D;
using System.Drawing.Text;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal static class ChromeStyle
{
    private static readonly Dictionary<(float, bool, bool, bool), Font> Fonts = new();
    private static readonly Dictionary<(string, Font), SizeF> MeasureCache = new();

    public static float Scale(Control c) => c.DeviceDpi / 96f;

    /// <summary>Begin a paint pass in CSS pixels (the reference layout unit).</summary>
    public static float BeginScale(Graphics g, Control c)
    {
        var s = Scale(c);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(s, s);
        return s;
    }

    public static Font Ui(float px, bool bold = false, bool mono = false)
    {
        var zh = Loc.IsZh;
        if (Fonts.TryGetValue((px, bold, mono, zh), out var f)) return f;
        var family = mono ? MonoFamily() : zh ? "Microsoft YaHei UI" : "Segoe UI";
        f = new Font(family, px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        Fonts[(px, bold, mono, zh)] = f;
        return f;
    }

    private static string MonoFamily()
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

    public static SizeF Measure(Graphics g, string text, Font font)
    {
        text = Loc.T(text);
        var key = (text, font);
        if (MeasureCache.TryGetValue(key, out var size)) return size;
        using var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
        size = g.MeasureString(text, font, int.MaxValue, sf);
        if (MeasureCache.Count > 4000) MeasureCache.Clear();
        MeasureCache[key] = size;
        return size;
    }

    public static void Text(Graphics g, string text, Font font, Color color, RectangleF r,
        StringAlignment align = StringAlignment.Near, bool wrap = false, bool ellipsis = true)
    {
        text = Loc.T(text);
        if (string.IsNullOrEmpty(text) || r.Width <= 0) return;
        // Match Measure's GenericTypographic metrics so rects sized from a
        // measurement never ellipsize.
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = align,
            LineAlignment = StringAlignment.Center,
            Trimming = ellipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None,
        };
        if (wrap) sf.FormatFlags = 0;
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, r, sf);
    }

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

    public static void Fill(Graphics g, RectangleF r, float radius, Color color)
    {
        using var path = Round(r, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void Stroke(Graphics g, RectangleF r, float radius, Color color, float width = 1)
    {
        var inset = width / 2;
        var rr = RectangleF.Inflate(r, -inset, -inset);
        using var path = Round(rr, Math.Max(0, radius - inset));
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    public static void Box(Graphics g, RectangleF r, float radius, Color fill, Color border, float width = 1)
    {
        Fill(g, r, radius, fill);
        Stroke(g, r, radius, border, width);
    }

    public static void Icon(Graphics g, string name, RectangleF box, Color color) =>
        SvgIcons.Draw(g, name, box, color);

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

/// <summary>Themed scrollbars for autoscroll panels (uxtheme dark-mode subclass).</summary>
internal static class NativeTheme
{
    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subApp, string? subId);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Scrollbars(Control c, bool dark)
    {
        if (!c.IsHandleCreated) return;
        try
        {
            SetWindowTheme(c.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
        }
        catch
        {
            // Styling is cosmetic only.
        }
    }

    /// <summary>Dark OS title bar for a native window frame (DWMWA_USE_IMMERSIVE_DARK_MODE).</summary>
    public static void TitleBar(IntPtr hwnd, bool dark)
    {
        var v = dark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref v, sizeof(int));
        }
        catch
        {
            // Older Windows builds keep the light title bar.
        }
    }
}

internal static class Tooltips
{
    private static TooltipForm? _form;
    private static Control? _host;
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
    public static void Hover(Control host, TipSpec? tip, Point screenPoint)
    {
        if (tip == null)
        {
            Hide();
            return;
        }
        _anchor = screenPoint;
        if (_host == host && _tip != null && _tip.Title == tip.Title && _tip.Desc == tip.Desc && _tip.Keys == tip.Keys && _form != null)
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

    private static void ShowNow()
    {
        if (_tip == null || _host == null || _host.IsDisposed) return;
        var theme = ThemeManager.Active;
        if (_form == null)
        {
            _form = new TooltipForm();
            _form.Show(_host.FindForm());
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
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            return cp;
        }
    }

    public void SetContent(TipSpec tip, UiTheme theme)
    {
        _tip = tip;
        _theme = theme;
        using var g = CreateGraphics();
        var s = DeviceDpi / 96f;
        g.ScaleTransform(s, s);
        var titleFont = ChromeStyle.Ui(12, bold: true);
        var descFont = ChromeStyle.Ui(12);
        var titleW = ChromeStyle.Measure(g, tip.Title, titleFont).Width;
        var keyW = tip.Keys == null ? 0 : ChromeStyle.Measure(g, tip.Keys, ChromeStyle.Ui(11, mono: true)).Width + 14;
        var descW = tip.Desc == null ? 0 : ChromeStyle.Measure(g, tip.Desc, descFont).Width;
        var content = Math.Max(titleW + (tip.Keys == null ? 0 : keyW + 8), descW);
        var width = Math.Clamp((int)Math.Ceiling(content) + 18, 60, 280);
        var height = 12 + 17 + (tip.Desc == null ? 0 : 17);
        Size = new Size((int)(width * s), (int)(height * s));
        BackColor = theme.TooltipBg;
        Invalidate();
    }

    public void Place(Point anchor)
    {
        var s = DeviceDpi / 96f;
        var x = anchor.X - (int)(10 * s);
        var y = anchor.Y + (int)(18 * s);
        var screen = Screen.FromPoint(anchor).WorkingArea;
        if (x + Width > screen.Right - 4) x = screen.Right - 4 - Width;
        if (x < screen.Left + 4) x = screen.Left + 4;
        if (y + Height > screen.Bottom - 4) y = anchor.Y - Height - (int)(10 * s);
        Location = new Point(x, y);
        if (!Visible) Show();
        BringToFront();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_tip == null) return;
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var r = new RectangleF(0, 0, Width / s, Height / s);
        ChromeStyle.Fill(e.Graphics, r, 6, _theme.TooltipBg);
        var titleFont = ChromeStyle.Ui(12, bold: true);
        var titleW = ChromeStyle.Measure(e.Graphics, _tip.Title, titleFont).Width;
        ChromeStyle.Text(e.Graphics, _tip.Title, titleFont, _theme.TooltipFg, new RectangleF(9, 6, titleW + 2, 17));
        if (_tip.Keys != null)
        {
            var kf = ChromeStyle.Ui(11, mono: true);
            var kw = ChromeStyle.Measure(e.Graphics, _tip.Keys, kf).Width + 10;
            var kr = new RectangleF(9 + titleW + 8, 7, kw, 15);
            ChromeStyle.Stroke(e.Graphics, kr, 4, Color.FromArgb(140, _theme.TooltipFg.R, _theme.TooltipFg.G, _theme.TooltipFg.B));
            ChromeStyle.Text(e.Graphics, _tip.Keys, kf,
                Color.FromArgb(200, _theme.TooltipFg.R, _theme.TooltipFg.G, _theme.TooltipFg.B),
                new RectangleF(kr.X + 5, kr.Y, kw, kr.Height));
        }
        if (_tip.Desc != null)
            ChromeStyle.Text(e.Graphics, _tip.Desc, ChromeStyle.Ui(12),
                Color.FromArgb(205, _theme.TooltipFg.R, _theme.TooltipFg.G, _theme.TooltipFg.B),
                new RectangleF(9, 23, Width / s - 18, 17));
    }
}
