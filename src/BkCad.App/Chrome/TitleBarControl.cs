// Title bar: the application icon and workspace name, the menubar (File, Edit,
// View, Tools, Help), quick access tools, the centered document name with its
// state, command search, theme, help and the PDF | 2D | 3D | PIC switch. Every
// workspace uses the parametric workspace's layout.
// Ported from reference/everything/src/cad/src/ui/shell.js and app.js
// (AGPL-3.0-only); the three-menu layout from the parametric app's shell.ts.

using BkCad.App.ThreeD;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal interface ITitleHost
{
    Form HostForm { get; }
    ThemeMode ThemePreference { get; }
    void SetThemeMode(ThemeMode mode);
    void RunAppCommand(string name);
    void OpenSearch();
    void ShowHelp();
    void Toast(string text);
    bool ThreeDMode { get; }
    void SetThreeDMode(bool threeD);
    ThreeDWorkspace ThreeD { get; }
    bool PdfMode { get; }
    void SetPdfMode(bool pdf);
    bool PaintMode { get; }
    void SetPaintMode(bool paint);
    bool MailMode { get; }
    void SetMailMode(bool mail);
    bool ErpMode { get; }
    void SetErpMode(bool erp);

    /// <summary>The title-bar menus of the active workspace (File, Edit, View, Tools, Help).</summary>
    (string Label, Func<List<MenuItem>> Items)[] TitleMenus();

    /// <summary>The quick access buttons of the active workspace, left to right.</summary>
    List<TitleQuick> TitleQuick(float width);

    /// <summary>"Edited", "Saved" or empty, shown beside the document name.</summary>
    string DocState { get; }
}

/// <summary>One quick access button on the title bar; a separator when Separator is set.</summary>
internal sealed record TitleQuick(string Id, string Icon, string Label, string? Keys, bool Enabled, Action Click,
    bool Pressed = false, string? Desc = null)
{
    public bool Separator { get; init; }

    public static TitleQuick Sep(string id = "sep") => new(id, "", "", null, false, () => { }) { Separator = true };
}

internal sealed partial class TitleBarControl : Control
{
    private const float H = 40;

    private readonly ITitleHost _host;
    private string _title = "Drawing1";
    private bool _edited;
    private readonly List<Region> _regions = new();
    private string? _hot;

    private sealed class Region
    {
        public RectangleF Rect;
        public string Tag = "";
        public Action? Click;
        public TipSpec? Tip;
    }

    public TitleBarControl(ITitleHost host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
    }

    public void SetTitle(string name, bool modified)
    {
        if (_title == name && _edited == modified) return;
        _title = name;
        _edited = modified;
        Invalidate();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
        if (_searchBox != null) PlaceSearchBox();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        PaintBar(e.Graphics, Width / s);
    }

    private static float ModeSwitchWidth(UiGraphics? g)
    {
        var font = ChromeStyle.Ui(11, bold: true);
        return ChromeStyle.Measure(g, "PDF", font).Width + ChromeStyle.Measure(g, "2D", font).Width +
               ChromeStyle.Measure(g, "3D", font).Width + ChromeStyle.Measure(g, "PIC", font).Width +
               ChromeStyle.Measure(g, "MAIL", font).Width + ChromeStyle.Measure(g, "ERP", font).Width + 112;
    }

    private static float ModeSwitchWidth() => ModeSwitchWidth(null);

    private float ModeSwitch(UiGraphics g, UiTheme theme, float x)
    {
        var font = ChromeStyle.Ui(11, bold: true);
        float SegW(string label) => ChromeStyle.Measure(g, label, font).Width + 18;
        var erpW = SegW("ERP");
        var pdfW = SegW("PDF");
        var picW = SegW("PIC");
        var twoDW = SegW("2D");
        var threeDW = SegW("3D");
        var mailW = SegW("MAIL");
        var box = new RectangleF(x, 6, erpW + pdfW + picW + twoDW + threeDW + mailW + 4, 28);
        ChromeStyle.Box(g, box, 6, theme.BgInput, theme.Border);

        void Seg(string label, float sx, float sw, bool active, string tag, string tip, Action click)
        {
            var r = new RectangleF(sx, 8, sw, 24);
            if (active) ChromeStyle.Fill(g, r, 4, theme.AccentSoft);
            else if (_hot == tag) ChromeStyle.Fill(g, r, 4, theme.BgHover);
            ChromeStyle.Text(g, label, font, active ? theme.AccentText : theme.FgMuted, r, StringAlignment.Center);
            _regions.Add(new Region { Rect = r, Tag = tag, Tip = new TipSpec(tip), Click = click });
        }

        var pdfMode = _host.PdfMode;
        var threeD = _host.ThreeDMode;
        var pic = _host.PaintMode;
        var mail = _host.MailMode;
        var erp = _host.ErpMode;
        var sx = x + 2;
        Seg("ERP", sx, erpW, erp, "mode:erp", "Switch to ERP", () => _host.SetErpMode(true));
        sx += erpW;
        Seg("PDF", sx, pdfW, pdfMode, "mode:pdf", "Switch to PDF", () => _host.SetPdfMode(true));
        sx += pdfW;
        Seg("PIC", sx, picW, pic, "mode:pic", "Switch to PIC", () => _host.SetPaintMode(true));
        sx += picW;
        Seg("2D", sx, twoDW, !pdfMode && !threeD && !pic && !mail && !erp, "mode:2d", "Switch to 2D",
            () =>
            {
                if (pdfMode) _host.SetPdfMode(false);
                else if (pic) _host.SetPaintMode(false);
                else if (threeD) _host.SetThreeDMode(false);
                else if (mail) _host.SetMailMode(false);
                else if (erp) _host.SetErpMode(false);
            });
        sx += twoDW;
        Seg("3D", sx, threeDW, threeD, "mode:3d", "Switch to 3D",
            () => _host.SetThreeDMode(true));
        sx += threeDW;
        Seg("MAIL", sx, mailW, mail, "mode:mail", "Switch to MAIL",
            () => _host.SetMailMode(true));
        return box.Right;
    }

    private void ShowThemeMenu()
    {
        Tooltips.Hide();
        var pref = _host.ThemePreference;
        var items = new List<MenuItem>
        {
            new() { Label = "System", Icon = MenuIcon.FromName("monitor"), Checked = pref == ThemeMode.System, Radio = true, Action = () => _host.SetThemeMode(ThemeMode.System) },
            new() { Label = "Light", Icon = MenuIcon.FromName("sun"), Checked = pref == ThemeMode.Light, Radio = true, Action = () => _host.SetThemeMode(ThemeMode.Light) },
            new() { Label = "Dark", Icon = MenuIcon.FromName("moon"), Checked = pref == ThemeMode.Dark, Radio = true, Action = () => _host.SetThemeMode(ThemeMode.Dark) },
        };
        var s = ChromeStyle.Scale(this);
        var reg = _regions.FirstOrDefault(r => r.Tag == "theme");
        var x = reg != null ? (int)(reg.Rect.Right * s) : Width - 40;
        var p = PointToScreen(new Point(x, (int)(36 * s)));
        MenuPopup.ShowMenu(_host.HostForm, items, new Rectangle(p.X, p.Y, 0, 0), alignRight: true,
            theme: ThreeDTheme.Ui());
    }

    // Input -----------------------------------------------------------------

    private string? Hit(PointF p)
    {
        for (var i = _regions.Count - 1; i >= 0; i--)
            if (_regions[i].Rect.Contains(p)) return _regions[i].Tag;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var tag = Hit(p);
        if (tag != _hot)
        {
            _hot = tag;
            Invalidate();
        }
        var region = _regions.FirstOrDefault(r => r.Tag == tag);
        if (region?.Tip != null) Tooltips.Hover(this, region.Tip, Cursor.Position);
        else Tooltips.Hide();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = null;
        Tooltips.Hide();
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var region = _regions.LastOrDefault(r => r.Rect.Contains(new PointF(e.X / s, e.Y / s)));
        if (region == null) return;
        Tooltips.Hide();
        region.Click?.Invoke();
    }
}
