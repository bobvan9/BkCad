// Title bar: the application icon and workspace name, the menubar (File, Edit,
// View, Tools, Help), quick access tools, the centered document name with its
// state, command search, theme, help and the PDF | 2D | 3D | PIC switch. Every
// workspace uses the parametric workspace's layout.
// Ported from reference/everything/src/cad/src/ui/shell.js and app.js
// (AGPL-3.0-only); the three-menu layout from the parametric app's shell.ts.

using BkCad.App.Remote;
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
    void ShowOptions();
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
    bool RemoteMode { get; }
    void SetRemoteMode(bool remote);

    /// <summary>Opens a workspace module in a window of its own at the drop point, or beside this window.</summary>
    void OpenModuleInNewWindow(ModuleKind kind, Point? screenPoint);

    /// <summary>The title-bar menus of the active workspace (File, Edit, View, Tools, Help).</summary>
    (string Label, Func<List<MenuItem>> Items)[] TitleMenus();

    /// <summary>The quick access buttons of the active workspace, left to right.</summary>
    List<TitleQuick> TitleQuick(float width);

    /// <summary>"Edited", "Saved" or empty, shown beside the document name.</summary>
    string DocState { get; }

    /// <summary>Which per-window palette colour this window uses.</summary>
    int WindowColorIndex { get; }

    /// <summary>Whether the document label is coloured (more than one main window is open).</summary>
    bool ShowWindowColor { get; }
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
    private readonly bool _standalone;
    private readonly string? _modeName;
    private readonly ModuleKind? _module;
    private string _title = "Drawing1";
    private bool _edited;
    private readonly List<Region> _regions = new();
    private string? _hot;
    private readonly TabDragGesture _drag;
    private ModuleKind? _dragKind;

    private sealed class Region
    {
        public RectangleF Rect;
        public string Tag = "";
        public Action? Click;
        public TipSpec? Tip;
        /// <summary>The workspace a mode-switch segment stands for, when it is one.</summary>
        public ModuleKind? Kind;
    }

    public TitleBarControl(ITitleHost host, bool standalone = false, string? modeName = null, ModuleKind? module = null)
    {
        _host = host;
        _standalone = standalone;
        _modeName = modeName;
        _module = module;
        _drag = new TabDragGesture(this);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
    }

    // Only the modules that keep no per-window documents detach as a whole; PDF,
    // PIC, 3D and 2D keep their document tabs in the current window.
    private static bool CanDetachModule(ModuleKind kind) =>
        kind is ModuleKind.Erp or ModuleKind.Mail or ModuleKind.Remote;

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

    // The mode switch lists the workspaces whose module is on; 2D is always
    // there and the box hides when it is the only one left.
    private static List<string> VisibleModeLabels()
    {
        var labels = new List<string>();
        if (AppModules.IsEnabled(AppModule.Erp)) labels.Add("ERP");
        if (AppModules.IsEnabled(AppModule.Mail)) labels.Add("MAIL");
        if (AppModules.IsEnabled(AppModule.Pdf)) labels.Add("PDF");
        if (AppModules.IsEnabled(AppModule.Pic)) labels.Add("PIC");
        labels.Add("2D");
        if (AppModules.IsEnabled(AppModule.ThreeD)) labels.Add("3D");
        if (AppModules.IsEnabled(AppModule.Remote) && RemoteComponent.IsInstalled) labels.Add("REMOTE");
        return labels;
    }

    private static float ModeSwitchWidth(UiGraphics? g)
    {
        var labels = VisibleModeLabels();
        if (labels.Count <= 1) return 0f;
        var font = ChromeStyle.Ui(11, bold: true);
        var width = 4f;
        foreach (var label in labels) width += ChromeStyle.Measure(g, label, font).Width + 18;
        return width;
    }

    private static float ModeSwitchWidth() => ModeSwitchWidth(null);

    private ModuleKind ActiveModule() =>
        _module ?? (_host.PdfMode ? ModuleKind.Pdf
        : _host.PaintMode ? ModuleKind.Pic
        : _host.MailMode ? ModuleKind.Mail
        : _host.ErpMode ? ModuleKind.Erp
        : _host.RemoteMode ? ModuleKind.Remote
        : _host.ThreeDMode ? ModuleKind.ThreeD
        : ModuleKind.TwoD);

    private float ModeSwitchWidthForPaint(UiGraphics? g) => _standalone ? 0f : ModeSwitchWidth(g);

    private float ModeSwitch(UiGraphics g, UiTheme theme, float x)
    {
        var font = ChromeStyle.Ui(11, bold: true);
        float SegW(string label) => ChromeStyle.Measure(g, label, font).Width + 18;
        var pdfMode = _host.PdfMode;
        var threeD = _host.ThreeDMode;
        var pic = _host.PaintMode;
        var mail = _host.MailMode;
        var erp = _host.ErpMode;
        var remote = _host.RemoteMode;
        var segs = new List<(string Label, bool Active, string Tag, string Tip, Action Click, ModuleKind Kind)>();
        if (AppModules.IsEnabled(AppModule.Erp))
            segs.Add(("ERP", erp, "mode:erp", "Switch to ERP", () => _host.SetErpMode(true), ModuleKind.Erp));
        if (AppModules.IsEnabled(AppModule.Mail))
            segs.Add(("MAIL", mail, "mode:mail", "Switch to MAIL", () => _host.SetMailMode(true), ModuleKind.Mail));
        if (AppModules.IsEnabled(AppModule.Pdf))
            segs.Add(("PDF", pdfMode, "mode:pdf", "Switch to PDF", () => _host.SetPdfMode(true), ModuleKind.Pdf));
        if (AppModules.IsEnabled(AppModule.Pic))
            segs.Add(("PIC", pic, "mode:pic", "Switch to PIC", () => _host.SetPaintMode(true), ModuleKind.Pic));
        segs.Add(("2D", !pdfMode && !threeD && !pic && !mail && !erp && !remote, "mode:2d", "Switch to 2D",
            () =>
            {
                if (pdfMode) _host.SetPdfMode(false);
                else if (pic) _host.SetPaintMode(false);
                else if (threeD) _host.SetThreeDMode(false);
                else if (mail) _host.SetMailMode(false);
                else if (erp) _host.SetErpMode(false);
                else if (remote) _host.SetRemoteMode(false);
            }, ModuleKind.TwoD));
        if (AppModules.IsEnabled(AppModule.ThreeD))
            segs.Add(("3D", threeD, "mode:3d", "Switch to 3D", () => _host.SetThreeDMode(true), ModuleKind.ThreeD));
        if (AppModules.IsEnabled(AppModule.Remote) && RemoteComponent.IsInstalled)
            segs.Add(("REMOTE", remote, "mode:remote", "Switch to REMOTE", () => _host.SetRemoteMode(true), ModuleKind.Remote));
        var widths = segs.Select(s => SegW(s.Label)).ToArray();
        var box = new RectangleF(x, 6, widths.Sum() + 4, 28);
        ChromeStyle.Box(g, box, 6, theme.BgInput, theme.Border);

        void Seg(string label, float sx, float sw, bool active, string tag, string tip, Action click, ModuleKind kind)
        {
            var r = new RectangleF(sx, 8, sw, 24);
            var dark = theme.IsDark;
            var soft = ModuleTheme.Soft(kind, dark);
            var ink = ModuleTheme.Ink(kind, dark);
            var hot = _hot == tag;
            if (active)
            {
                ChromeStyle.Fill(g, r, 4, soft);
                ChromeStyle.Stroke(g, r, 4, ModuleTheme.Mix(soft, ink, 0.36f));
            }
            else if (hot)
            {
                ChromeStyle.Fill(g, r, 4, ModuleTheme.Mix(theme.BgInput, soft, dark ? 0.80f : 0.74f));
            }
            else
            {
                ChromeStyle.Fill(g, r, 4, ModuleTheme.Mix(theme.BgInput, soft, dark ? 0.34f : 0.36f));
            }
            var text = active || hot ? ink : ModuleTheme.Mix(theme.FgMuted, ink, 0.35f);
            ChromeStyle.Text(g, label, font, text, r, StringAlignment.Center);
            _regions.Add(new Region { Rect = r, Tag = tag, Tip = new TipSpec(tip), Click = click, Kind = kind });
        }

        var sx = x + 2;
        for (var i = 0; i < segs.Count; i++)
        {
            Seg(segs[i].Label, sx, widths[i], segs[i].Active, segs[i].Tag, segs[i].Tip, segs[i].Click, segs[i].Kind);
            sx += widths[i];
        }
        return box.Right;
    }

    private void ShowThemeMenu()
    {
        Tooltips.Hide();
        var pref = _host.ThemePreference;
        var items = new List<MenuItem>
        {
            new() { Label = "System", Icon = MenuIcon.FromName("contrast"), Checked = pref == ThemeMode.System, Radio = true, Action = () => _host.SetThemeMode(ThemeMode.System) },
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
        if (_drag.Armed && (e.LeftButton & MouseButtons.Left) != 0)
        {
            if (_drag.Move(PointToScreen(e.Location)))
            {
                _hot = null;
                Tooltips.Hide();
                return;
            }
        }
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

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        _drag.Cancel();
        _dragKind = null;
        base.OnMouseCaptureChanged(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var region = _regions.LastOrDefault(r => r.Rect.Contains(p));
        if (region?.Kind is not { } kind || !CanDetachModule(kind)) return;
        if (e.Button == MouseButtons.Right)
        {
            ShowModuleMenu(region, kind);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        _dragKind = kind;
        _drag.Press(0, PointToScreen(e.Location));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _drag.Armed)
        {
            var screen = PointToScreen(e.Location);
            var kind = _dragKind;
            var dragged = _drag.End(out _);
            _dragKind = null;
            if (dragged)
            {
                var ds = ChromeStyle.Scale(this);
                var dp = new PointF(e.X / ds, e.Y / ds);
                var inside = dp.X >= 0 && dp.Y >= 0 && dp.X <= Width / ds && dp.Y <= H;
                if (!inside && kind is { } k) _host.OpenModuleInNewWindow(k, screen);
                return;
            }
        }
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var region = _regions.LastOrDefault(r => r.Rect.Contains(new PointF(e.X / s, e.Y / s)));
        if (region == null) return;
        Tooltips.Hide();
        region.Click?.Invoke();
    }

    private void ShowModuleMenu(Region region, ModuleKind kind)
    {
        Tooltips.Hide();
        var s = ChromeStyle.Scale(this);
        var p = PointToScreen(new Point((int)(region.Rect.X * s), (int)(region.Rect.Bottom * s)));
        var items = new List<MenuItem>
        {
            new()
            {
                Label = Loc.T("Open in new window"),
                Icon = MenuIcon.FromName("app-window"),
                Action = () => _host.OpenModuleInNewWindow(kind, null),
            },
        };
        MenuPopup.ShowMenu(_host.HostForm, items,
            new Rectangle(p.X, p.Y, (int)(region.Rect.Width * s), (int)(region.Rect.Height * s)),
            theme: ThreeDTheme.Ui());
    }
}
