// Title bar: the application menu, quick access tools, the centered drawing
// name with its Edited pill, search, theme, help and the PDF | 2D | 3D switch.
// Ported from reference/everything/src/cad/src/ui/shell.js and app.js
// (AGPL-3.0-only).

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
    void Toast(string text);
    bool ThreeDMode { get; }
    void SetThreeDMode(bool threeD);
    ThreeDWorkspace ThreeD { get; }
    bool PdfMode { get; }
    void SetPdfMode(bool pdf);
    bool PaintMode { get; }
    void SetPaintMode(bool paint);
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
        var theme = ThemeManager.Active;
        var w = Width / s;
        if (_host.PdfMode)
        {
            PaintPdf(e.Graphics, w);
            return;
        }
        if (_host.PaintMode)
        {
            PaintPaint(e.Graphics, w);
            return;
        }
        if (_host.ThreeDMode && _host.ThreeD.Ready)
        {
            PaintThreeD(e.Graphics, w);
            return;
        }
        using (var bg = new SolidBrush(theme.BgApp)) e.Graphics.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(theme.Border)) e.Graphics.DrawLine(pen, 0, H - 0.5f, w, H - 0.5f);
        _regions.Clear();

        // Application menu button.
        var app = new RectangleF(4, 4, 44, 32);
        if (_hot == "app") ChromeStyle.Fill(e.Graphics, app, 6, theme.BgHover);
        if (!AppIcon.Draw(e.Graphics, new RectangleF(8, 7, 26, 26)))
        {
            ChromeStyle.Fill(e.Graphics, new RectangleF(8, 7, 26, 26), 4, theme.AccentStrong);
            ChromeStyle.Icon(e.Graphics, "logo", new RectangleF(12, 11, 18, 18), Color.White);
        }
        ChromeStyle.Icon(e.Graphics, "chevron-down", new RectangleF(35, 14, 12, 12), theme.FgMuted);
        _regions.Add(new Region { Rect = app, Tag = "app", Tip = new TipSpec("Application menu"), Click = ShowAppMenu });

        var threeD = _host.ThreeDMode;
        float nameMinX = 54 + 8;
        if (!threeD)
        {
            // Quick access tools.
            var x = 54f;
            x = Qat(e.Graphics, theme, x, "NEW", "file-plus", "New drawing", "Ctrl+N");
            x = Qat(e.Graphics, theme, x, "OPEN", "folder-open", "Open", "Ctrl+O");
            x = Qat(e.Graphics, theme, x, "CLOSE", "x", "Close drawing", "");
            x = Qat(e.Graphics, theme, x, "SAVE", "save", "Save", "Ctrl+S");
            x = QatSep(e.Graphics, theme, x);
            x = Qat(e.Graphics, theme, x, "UNDO", "undo", "Undo", "Ctrl+Z");
            x = Qat(e.Graphics, theme, x, "REDO", "redo", "Redo", "Ctrl+Y");
            x = QatSep(e.Graphics, theme, x);
            x = Qat(e.Graphics, theme, x, "PLOT", "printer", "Plot", "Ctrl+P");
            nameMinX = x + 8;
        }

        // Right side: search, theme, help, then the 2D | 3D switch at the far right.
        var right = w - 6;
        var switchW = ModeSwitchWidth(e.Graphics);
        ModeSwitch(e.Graphics, theme, right - switchW);
        right -= switchW + 6;
        var help = new RectangleF(right - 30, 5, 30, 30);
        if (_hot == "help") ChromeStyle.Fill(e.Graphics, help, 4, theme.BgHover);
        ChromeStyle.Icon(e.Graphics, "help", new RectangleF(help.X + 6, 11, 18, 18), theme.FgMuted);
        _regions.Add(new Region
        {
            Rect = help, Tag = "help", Tip = new TipSpec("Help", null, "F1"),
            Click = () => _host.RunAppCommand("HELP"),
        });
        right -= 30;
        var themeIcon = _host.ThemePreference switch
        {
            ThemeMode.Light => "sun",
            ThemeMode.Dark => "moon",
            _ => "monitor",
        };
        var themeRect = new RectangleF(right - 30, 5, 30, 30);
        if (_hot == "theme") ChromeStyle.Fill(e.Graphics, themeRect, 4, theme.BgHover);
        ChromeStyle.Icon(e.Graphics, themeIcon, new RectangleF(themeRect.X + 6, 11, 18, 18), theme.FgMuted);
        _regions.Add(new Region
        {
            Rect = themeRect, Tag = "theme",
            Tip = new TipSpec(Loc.F("Theme: {0}", Loc.T(_host.ThemePreference.ToString()))),
            Click = ShowThemeMenu,
        });
        right -= 30;
        if (!threeD)
        {
            right -= 6 + 220;
            var search = new RectangleF(right, 6, 220, 28);
            ChromeStyle.Box(e.Graphics, search, 6, theme.BgInput, theme.Border);
            if (_hot == "search") ChromeStyle.Stroke(e.Graphics, search, 6, theme.BorderStrong);
            ChromeStyle.Icon(e.Graphics, "search", new RectangleF(right + 9, 12, 15, 15), theme.FgFaint);
            ChromeStyle.Text(e.Graphics, "Search commands", ChromeStyle.Ui(12), theme.FgFaint,
                new RectangleF(right + 32, 6, 150, 28));
            var kbd = "Ctrl K";
            var kw = ChromeStyle.Measure(e.Graphics, kbd, ChromeStyle.Ui(11, mono: true)).Width + 12;
            var kr = new RectangleF(search.Right - 6 - kw, 11, kw, 18);
            ChromeStyle.Box(e.Graphics, kr, 4, theme.BgChrome, theme.Border);
            ChromeStyle.Text(e.Graphics, kbd, ChromeStyle.Ui(11, mono: true), theme.FgMuted, kr, StringAlignment.Center);
            _regions.Add(new Region
            {
                Rect = search, Tag = "search", Tip = new TipSpec("Search commands", null, "Ctrl+K"),
                Click = () => _host.OpenSearch(),
            });
        }

        // Centered drawing name.
        var nameFont = ChromeStyle.Ui(12, bold: true);
        var nameW = ChromeStyle.Measure(e.Graphics, _title, nameFont).Width;
        var pillW = _edited ? 11 + ChromeStyle.Measure(e.Graphics, "Edited", ChromeStyle.Ui(11)).Width + 12 + 8 : 0;
        var total = nameW + pillW;
        var cx = Math.Max(nameMinX, (w - total) / 2);
        if (cx + total > right - 8) cx = Math.Max(nameMinX, right - 8 - total);
        ChromeStyle.Text(e.Graphics, _title, nameFont, theme.Fg, new RectangleF(cx, 0, nameW + 1, H));
        if (_edited)
        {
            var pr = new RectangleF(cx + nameW + 8, (H - 19) / 2, pillW - 8, 19);
            ChromeStyle.Stroke(e.Graphics, pr, 9.5f, theme.Border);
            ChromeStyle.Text(e.Graphics, "Edited", ChromeStyle.Ui(11), theme.FgMuted, pr, StringAlignment.Center);
        }
    }

    private void PaintPdf(Graphics g, float w)
    {
        var theme = ThemeManager.Active;
        using (var bg = new SolidBrush(theme.BgApp)) g.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(theme.Border)) g.DrawLine(pen, 0, H - 0.5f, w, H - 0.5f);
        _regions.Clear();

        // Left brand: the PDF workspace badge and name.
        var brand = new RectangleF(12, 8, 34, 24);
        ChromeStyle.Fill(g, brand, 5, theme.AccentStrong);
        ChromeStyle.Text(g, "PDF", ChromeStyle.Ui(10, bold: true), Color.White, brand, StringAlignment.Center);
        var brandFont = ChromeStyle.Ui(13, bold: true);
        var brandW = ChromeStyle.Measure(g, "PDF Editor", brandFont).Width;
        var brandText = new RectangleF(brand.Right + 8, 0, brandW + 2, H);
        ChromeStyle.Text(g, "PDF Editor", brandFont, theme.Fg, brandText);

        // Quick access tools: open, close and save the document.
        var x = brandText.Right + 10;
        x = Qat(g, theme, x, "OPEN", "folder-open", Loc.T("Open"), "Ctrl+O");
        x = Qat(g, theme, x, "CLOSE", "x", Loc.T("Close PDF"), "");
        x = Qat(g, theme, x, "SAVE", "save", Loc.T("Save"), "Ctrl+S");

        // Right side: theme, then the PDF | 2D | 3D switch at the far right.
        var right = w - 6;
        var switchW = ModeSwitchWidth(g);
        ModeSwitch(g, theme, right - switchW);
        right -= switchW + 6;
        var themeIcon = _host.ThemePreference switch
        {
            ThemeMode.Light => "sun",
            ThemeMode.Dark => "moon",
            _ => "monitor",
        };
        var themeRect = new RectangleF(right - 30, 5, 30, 30);
        if (_hot == "theme") ChromeStyle.Fill(g, themeRect, 4, theme.BgHover);
        ChromeStyle.Icon(g, themeIcon, new RectangleF(themeRect.X + 6, 11, 18, 18), theme.FgMuted);
        _regions.Add(new Region
        {
            Rect = themeRect, Tag = "theme",
            Tip = new TipSpec(Loc.F("Theme: {0}", Loc.T(_host.ThemePreference.ToString()))),
            Click = ShowThemeMenu,
        });

        // Centered document name with its Edited pill.
        var nameFont = ChromeStyle.Ui(12, bold: true);
        var nameW = ChromeStyle.Measure(g, _title, nameFont).Width;
        var pillW = _edited ? 11 + ChromeStyle.Measure(g, "Edited", ChromeStyle.Ui(11)).Width + 12 + 8 : 0;
        var total = nameW + pillW;
        var minX = x + 8;
        var maxRight = themeRect.X - 8;
        var cx = Math.Max(minX, (w - total) / 2);
        if (cx + total > maxRight) cx = Math.Max(minX, maxRight - total);
        ChromeStyle.Text(g, _title, nameFont, theme.Fg, new RectangleF(cx, 0, nameW + 1, H));
        if (_edited)
        {
            var pr = new RectangleF(cx + nameW + 8, (H - 19) / 2, pillW - 8, 19);
            ChromeStyle.Stroke(g, pr, 9.5f, theme.Border);
            ChromeStyle.Text(g, "Edited", ChromeStyle.Ui(11), theme.FgMuted, pr, StringAlignment.Center);
        }
    }

    private void PaintPaint(Graphics g, float w)
    {
        var theme = ThemeManager.Active;
        using (var bg = new SolidBrush(theme.BgApp)) g.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(theme.Border)) g.DrawLine(pen, 0, H - 0.5f, w, H - 0.5f);
        _regions.Clear();

        // Left brand: the Paint workspace badge and name.
        var brand = new RectangleF(12, 8, 40, 24);
        ChromeStyle.Fill(g, brand, 5, theme.AccentStrong);
        ChromeStyle.Text(g, "Paint", ChromeStyle.Ui(10, bold: true), Color.White, brand, StringAlignment.Center, ellipsis: false);
        var brandFont = ChromeStyle.Ui(13, bold: true);
        var brandW = ChromeStyle.Measure(g, "Paint Editor", brandFont).Width;
        var brandText = new RectangleF(brand.Right + 8, 0, brandW + 2, H);
        ChromeStyle.Text(g, "Paint Editor", brandFont, theme.Fg, brandText);

        // Quick access tools: open, close and save the picture.
        var x = brandText.Right + 10;
        x = Qat(g, theme, x, "OPEN", "folder-open", Loc.T("Open picture..."), "Ctrl+O");
        x = Qat(g, theme, x, "CLOSE", "x", Loc.T("Close picture"), "");
        x = Qat(g, theme, x, "SAVE", "save", Loc.T("Save picture"), "Ctrl+S");

        // Right side: theme, then the PDF | 2D | 3D | Paint switch at the far right.
        var right = w - 6;
        var switchW = ModeSwitchWidth(g);
        ModeSwitch(g, theme, right - switchW);
        right -= switchW + 6;
        var themeIcon = _host.ThemePreference switch
        {
            ThemeMode.Light => "sun",
            ThemeMode.Dark => "moon",
            _ => "monitor",
        };
        var themeRect = new RectangleF(right - 30, 5, 30, 30);
        if (_hot == "theme") ChromeStyle.Fill(g, themeRect, 4, theme.BgHover);
        ChromeStyle.Icon(g, themeIcon, new RectangleF(themeRect.X + 6, 11, 18, 18), theme.FgMuted);
        _regions.Add(new Region
        {
            Rect = themeRect, Tag = "theme",
            Tip = new TipSpec(Loc.F("Theme: {0}", Loc.T(_host.ThemePreference.ToString()))),
            Click = ShowThemeMenu,
        });

        // Centered document name with its Edited pill.
        var nameFont = ChromeStyle.Ui(12, bold: true);
        var nameW = ChromeStyle.Measure(g, _title, nameFont).Width;
        var pillW = _edited ? 11 + ChromeStyle.Measure(g, "Edited", ChromeStyle.Ui(11)).Width + 12 + 8 : 0;
        var total = nameW + pillW;
        var minX = x + 8;
        var maxRight = themeRect.X - 8;
        var cx = Math.Max(minX, (w - total) / 2);
        if (cx + total > maxRight) cx = Math.Max(minX, maxRight - total);
        ChromeStyle.Text(g, _title, nameFont, theme.Fg, new RectangleF(cx, 0, nameW + 1, H));
        if (_edited)
        {
            var pr = new RectangleF(cx + nameW + 8, (H - 19) / 2, pillW - 8, 19);
            ChromeStyle.Stroke(g, pr, 9.5f, theme.Border);
            ChromeStyle.Text(g, "Edited", ChromeStyle.Ui(11), theme.FgMuted, pr, StringAlignment.Center);
        }
    }

    private static float ModeSwitchWidth(Graphics g)
    {
        var font = ChromeStyle.Ui(11, bold: true);
        return ChromeStyle.Measure(g, "PDF", font).Width + ChromeStyle.Measure(g, "2D", font).Width +
               ChromeStyle.Measure(g, "3D", font).Width + ChromeStyle.Measure(g, "Paint", font).Width + 76;
    }

    private static float ModeSwitchWidth()
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        return ModeSwitchWidth(g);
    }

    private float ModeSwitch(Graphics g, UiTheme theme, float x)
    {
        var font = ChromeStyle.Ui(11, bold: true);
        var pdfW = ChromeStyle.Measure(g, "PDF", font).Width + 18;
        var twoDW = ChromeStyle.Measure(g, "2D", font).Width + 18;
        var threeDW = ChromeStyle.Measure(g, "3D", font).Width + 18;
        var paintW = ChromeStyle.Measure(g, "Paint", font).Width + 18;
        var box = new RectangleF(x, 6, pdfW + twoDW + threeDW + paintW + 4, 28);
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
        var paint = _host.PaintMode;
        Seg("PDF", x + 2, pdfW, pdfMode, "mode:pdf", "Switch to PDF", () => _host.SetPdfMode(true));
        Seg("2D", x + 2 + pdfW, twoDW, !pdfMode && !threeD && !paint, "mode:2d", "Switch to 2D",
            () => { if (pdfMode) _host.SetPdfMode(false); else if (paint) _host.SetPaintMode(false); else _host.SetThreeDMode(false); });
        Seg("3D", x + 2 + pdfW + twoDW, threeDW, threeD, "mode:3d", "Switch to 3D",
            () => _host.SetThreeDMode(true));
        Seg("Paint", x + 2 + pdfW + twoDW + threeDW, paintW, paint, "mode:paint", "Switch to Paint",
            () => _host.SetPaintMode(true));
        return box.Right;
    }

    private float Qat(Graphics g, UiTheme theme, float x, string cmd, string icon, string label, string keys)
    {
        var r = new RectangleF(x, 6, 28, 28);
        if (_hot == "qat:" + cmd) ChromeStyle.Fill(g, r, 4, theme.BgHover);
        ChromeStyle.Icon(g, icon, new RectangleF(x + 5.5f, 11.5f, 17, 17), theme.FgMuted);
        _regions.Add(new Region
        {
            Rect = r, Tag = "qat:" + cmd, Tip = new TipSpec(label, null, keys),
            Click = () => _host.RunAppCommand(cmd),
        });
        return x + 28 + 1;
    }

    private static float QatSep(Graphics g, UiTheme theme, float x)
    {
        using var pen = new Pen(theme.Border);
        g.DrawLine(pen, x + 4, 11, x + 4, 29);
        return x + 1 + 8;
    }

    private void ShowAppMenu()
    {
        Tooltips.Hide();
        var items = new List<MenuItem>
        {
            new() { Label = "New", Icon = MenuIcon.FromName("file-plus"), Shortcut = "Ctrl+N", Action = () => _host.RunAppCommand("NEW") },
            new() { Label = "Open...", Icon = MenuIcon.FromName("folder-open"), Shortcut = "Ctrl+O", Action = () => _host.RunAppCommand("OPEN") },
            new() { Label = "Open sample drawing", Icon = MenuIcon.FromName("file-text"), Action = () => _host.RunAppCommand("OPEN_SAMPLE") },
            new() { Label = "New window", Icon = MenuIcon.FromName("app-window"), Action = () => _host.RunAppCommand("NEW_WINDOW") },
            new() { Label = "Save", Icon = MenuIcon.FromName("save"), Shortcut = "Ctrl+S", Action = () => _host.RunAppCommand("SAVE") },
            new() { Label = "Save as...", Icon = MenuIcon.FromName("save-all"), Shortcut = "Ctrl+Shift+S", Action = () => _host.RunAppCommand("SAVEAS") },
            new() { Separator = true },
            new() { Label = "Import DXF or DWG...", Icon = MenuIcon.FromName("upload"), Action = () => _host.RunAppCommand("IMPORT") },
            new() { Label = "Export...", Icon = MenuIcon.FromName("download"), Action = () => _host.RunAppCommand("EXPORT") },
            new() { Label = "Plot...", Icon = MenuIcon.FromName("printer"), Shortcut = "Ctrl+P", Action = () => _host.RunAppCommand("PLOT") },
            new() { Separator = true },
            new() { Label = "Drawing units...", Icon = MenuIcon.FromName("units"), Action = () => _host.RunAppCommand("UNITS") },
            new() { Label = "Purge unused...", Icon = MenuIcon.FromName("trash"), Action = () => _host.RunAppCommand("PURGE") },
            new() { Label = "Settings...", Icon = MenuIcon.FromName("settings"), Action = () => _host.RunAppCommand("OPTIONS") },
            new() { Separator = true },
            new() { Label = "Keyboard shortcuts", Icon = MenuIcon.FromName("keyboard"), Action = () => _host.RunAppCommand("SHORTCUTS") },
            new() { Label = "Help", Icon = MenuIcon.FromName("help"), Shortcut = "F1", Action = () => _host.RunAppCommand("HELP") },
            new() { Label = "Check for updates...", Icon = MenuIcon.FromName("refresh"), Action = () => _host.RunAppCommand("CHECK_UPDATES") },
            new() { Label = "About BkCad", Icon = MenuIcon.FromName("info"), Action = () => _host.RunAppCommand("ABOUT") },
            new()
            {
                Label = "Source code on GitHub", Icon = MenuIcon.FromName("github"),
                Action = () => AppInfo.OpenUrl(AppInfo.RepoUrl),
            },
            new() { Separator = true },
            new() { Label = "Close drawing", Icon = MenuIcon.FromName("x"), Action = () => _host.RunAppCommand("CLOSE") },
        };
        var s = ChromeStyle.Scale(this);
        var p = PointToScreen(new Point((int)(4 * s), (int)(36 * s)));
        var appRect = new Rectangle(p.X, p.Y, (int)(44 * s), (int)(32 * s));
        MenuPopup.ShowMenu(_host.HostForm, items, appRect);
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
            theme: _host.ThreeDMode && !_host.PdfMode && _host.ThreeD.Ready ? ThreeDTheme.Ui() : null);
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
