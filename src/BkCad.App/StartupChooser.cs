// Launch chooser: shown before the main window. The Open, Minimize, ERP,
// EMAIL and REMOTE buttons lead on the left; the three New buttons and the
// accessory tools (screenshot, screen translate, notepad, calculator) sit in
// two vertical columns on the right.

using System.Drawing.Drawing2D;
using System.Globalization;
using System.Security.Cryptography;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Remote;
using BkCad.App.Roam;
using BkCad.App.ThreeD;
using BkCad.App.Translate;
using BkCad.Editor;
using BkCad.Update;
using ThreeDSettings = BkCad.ThreeD.App.Settings;
using WColor = System.Windows.Media.Color;
using WGradientStop = System.Windows.Media.GradientStop;
using WPoint = System.Windows.Point;
using WRadialGradientBrush = System.Windows.Media.RadialGradientBrush;

namespace BkCad.App;

internal enum StartupKind
{
    New2D,
    Open2D,
    Open3D,
    NewPdf,
    OpenPdf,
    NewPaint,
    OpenPaint,
    Mail,
    Erp,
    Remote,
    Minimize,
}

internal sealed record StartupChoice(StartupKind Kind, string? Path = null);

internal sealed class StartupChooserForm : Form
{
    private const float CssW = 680f;
    private const float CssH = 586f;

    private const string OpenFilterAll =
        "Supported files (*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|" +
        "PDF documents (*.pdf)|*.pdf|" +
        "Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|" +
        "3D parts and models (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|" +
        "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|" +
        "All files (*.*)|*.*";

    private const string FilterPdf = "PDF documents (*.pdf)|*.pdf";
    private const string FilterDrawings = "Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad";
    private const string Filter3D = "3D parts and models (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl";
    private const string FilterPictures = "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp";

    /// <summary>The Open dialog filter, leaving out the file types whose module is off.</summary>
    private static string OpenFilter()
    {
        var pdf = AppModules.IsEnabled(AppModule.Pdf);
        var threeD = AppModules.IsEnabled(AppModule.ThreeD);
        var pic = AppModules.IsEnabled(AppModule.Pic);
        if (pdf && threeD && pic) return OpenFilterAll;
        var all = new List<string>();
        if (pdf) all.Add("*.pdf");
        all.AddRange(new[] { "*.dwg", "*.dxf", "*.cad" });
        if (threeD) all.AddRange(new[] { "*.step", "*.stp", "*.igs", "*.iges", "*.sldprt", "*.x_t", "*.stl", "*.bk3d", "*.json" });
        if (pic) all.AddRange(new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp" });
        var parts = new List<string> { Loc.F("Supported files ({0})|{0}", string.Join(";", all)) };
        if (pdf) parts.Add(Loc.T(FilterPdf));
        parts.Add(Loc.T(FilterDrawings));
        if (threeD) parts.Add(Loc.T(Filter3D));
        if (pic) parts.Add(Loc.T(FilterPictures));
        parts.Add(Loc.T("All files (*.*)|*.*"));
        return string.Join("|", parts);
    }

    private static readonly Color EmailColor = UiTheme.Hex("#5b5bd6");
    private static readonly Color ErpColor = UiTheme.Hex("#0ea5e9");
    private static readonly Color RemoteColor = UiTheme.Hex("#ea580c");
    private static readonly Color MinimizeColor = UiTheme.Hex("#64748b");
    private static readonly Color PdfColor = UiTheme.Hex("#e5484d");
    private static readonly Color DwgColor = UiTheme.Hex("#0b8fd6");
    private static readonly Color PaintColor = UiTheme.Hex("#1ea66b");
    private static readonly Color ShotColor = UiTheme.Hex("#0d9488");
    private static readonly Color TranslateColor = UiTheme.Hex("#8b5cf6");
    private static readonly Color NotepadColor = UiTheme.Hex("#c9780a");
    private static readonly Color CalculatorColor = UiTheme.Hex("#d6467f");

    private readonly record struct Slot(int Idx, RectangleF Rect);

    // The update status pill sits apart from the three button columns (top right).
    private const int RemoteIdx = 11;
    private const int MinimizeIdx = 12;
    private const int SettingsIdx = 13;

    private const float OpenHeight = 80f;
    private const float MinimizeHeight = OpenHeight;
    private const float ModuleHeight = 50f;

    private enum UpdateStage
    {
        None,
        Downloading,
        Installing,
    }

    private UpdateStage _updateStage;
    private ReleaseInfo? _updateRelease;
    private long _updateReceived;
    private long _updateTotal;
    private int _hover = -1;
    private int _pressed = -1;
    private int _focus = 3;
    private bool _keyboardFocus;

    public StartupChoice? Choice { get; private set; }

    public StartupChooserForm()
    {
        Loc.Set(AppStore.LoadLanguage());
        ThemeManager.Set(AppStore.LoadTheme());

        Text = "BkCad";
        Icon = AppIcon.Small;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        BackColor = ThemeManager.Active.BgApp;
        ForeColor = ThemeManager.Active.Fg;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleName = "BkCad";
        DpiChanged += (_, _) =>
        {
            ApplySize();
            Invalidate();
        };
        TranslateAccess.Changed += OnTranslateAccessChanged;
        RoamService.Shared.SessionChanged += OnRoamSessionChanged;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    protected override void OnLoad(EventArgs e)
    {
        ApplySize();
        CenterToScreen();
        base.OnLoad(e);
        Invalidate();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateService.AutoStatusChanged += OnAutoStatusChanged;
        ApplyAutoStatus();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        UpdateService.AutoStatusChanged -= OnAutoStatusChanged;
        TranslateAccess.Changed -= OnTranslateAccessChanged;
        RoamService.Shared.SessionChanged -= OnRoamSessionChanged;
        base.OnFormClosed(e);
    }

    private void OnAutoStatusChanged()
    {
        if (IsDisposed) return;
        try
        {
            if (InvokeRequired) BeginInvoke((Action)ApplyAutoStatus);
            else ApplyAutoStatus();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The chooser closed while the status was being dispatched.
        }
    }

    private void ApplyAutoStatus()
    {
        if (IsDisposed) return;
        var status = UpdateService.AutoStatus;
        var stage = status.Phase switch
        {
            AutoUpdatePhase.Downloading => UpdateStage.Downloading,
            AutoUpdatePhase.Ready => UpdateStage.Installing,
            AutoUpdatePhase.Installing => UpdateStage.Installing,
            _ => UpdateStage.None,
        };
        var changed = stage != _updateStage
            || status.Received != _updateReceived
            || status.Total != _updateTotal
            || !string.Equals(status.Release?.Version, _updateRelease?.Version, StringComparison.Ordinal);
        _updateStage = stage;
        _updateRelease = status.Release;
        _updateReceived = status.Received;
        _updateTotal = status.Total;
        if (changed) Invalidate();
    }

    private void OnTranslateAccessChanged()
    {
        if (IsDisposed) return;
        try
        {
            if (InvokeRequired)
            {
                BeginInvoke((Action)ApplyAccessChange);
                return;
            }
        }
        catch (InvalidOperationException)
        {
            return;
        }
        ApplyAccessChange();
    }

    private void OnRoamSessionChanged(bool _1, string _2) => OnTranslateAccessChanged();

    private void ApplyAccessChange()
    {
        if (IsDisposed) return;
        Tooltips.Hide();
        var order = FocusOrder();
        if (!order.Contains(_focus))
        {
            _focus = 3;
            _keyboardFocus = false;
        }
        if (_hover >= 0 && (!order.Contains(_hover) || !Available(_hover)))
        {
            _hover = -1;
            Cursor = Cursors.Default;
        }
        Invalidate();
    }

    // Tab order: the buttons of the three columns, then the settings gear.
    private static List<int> FocusOrder() =>
        Columns().SelectMany(column => column).Append(SettingsIdx).ToList();

    private void ApplySize()
    {
        var s = ChromeStyle.Scale(this);
        var size = new Size((int)Math.Round(CssW * s), (int)Math.Round(CssH * s));
        if (ClientSize != size) ClientSize = size;
    }

    // The buttons of the three columns, top to bottom: actions (Open,
    // Minimize, ERP, EMAIL, REMOTE), New buttons and accessory tools. Buttons
    // whose module is off (or whose component is missing) are left out.
    private static int[][] Columns()
    {
        var left = new List<int> { 3, MinimizeIdx };
        if (AppModules.IsEnabled(AppModule.Erp)) left.Add(9);
        if (AppModules.IsEnabled(AppModule.Mail)) left.Add(8);
        if (AppModules.IsEnabled(AppModule.Remote) && RemoteComponent.IsInstalled) left.Add(RemoteIdx);
        var mid = new List<int>();
        if (AppModules.IsEnabled(AppModule.Pdf)) mid.Add(0);
        mid.Add(1);
        if (AppModules.IsEnabled(AppModule.Pic)) mid.Add(2);
        var right = new List<int> { 4 };
        if (AppModules.IsEnabled(AppModule.Translate) && !TranslateAccess.IsBlocked) right.Add(5);
        right.Add(6);
        right.Add(7);
        return new[] { left.ToArray(), mid.ToArray(), right.ToArray() };
    }

    private static float StackHeight(int[] ids, float h, float gap) =>
        ids.Length * h + Math.Max(0, ids.Length - 1) * gap;

    private static float LeftHeight(int idx) => idx switch
    {
        3 => OpenHeight,
        MinimizeIdx => MinimizeHeight,
        _ => ModuleHeight,
    };

    private static float LeftStackHeight(int[] ids, float gap)
    {
        var height = 0f;
        for (var i = 0; i < ids.Length; i++)
        {
            height += LeftHeight(ids[i]);
            if (i > 0) height += gap;
        }
        return height;
    }

    private static List<Slot> BuildLayout(float w)
    {
        var cols = Columns();
        var contentW = Math.Min(600f, Math.Max(360f, w - 80f));
        var x = (w - contentW) / 2f;
        const float colGap = 22f;
        // The 3D formats line under the supported line takes one more row.
        var top = AppModules.IsEnabled(AppModule.ThreeD) ? 208f : 186f;

        // Far right: the accessory tools, stacked vertically.
        const float toolW = 136f, toolH = 32f, toolGap = 8f;
        var toolsX = x + contentW - toolW;
        // Middle: the New buttons, stacked vertically.
        const float newW = 152f, newH = 44f, newGap = 10f;
        var newX = toolsX - colGap - newW;
        // Left: Open, Minimize and the workspace buttons, stacked vertically.
        // The right columns stay centred on this stack.
        const float mainGap = 8f;
        var mainW = newX - colGap - x;
        var leftH = LeftStackHeight(cols[0], mainGap);
        var center = top + leftH / 2f;

        var slots = new List<Slot>();
        var leftY = center - leftH / 2f;
        foreach (var idx in cols[0])
        {
            var bh = LeftHeight(idx);
            slots.Add(new Slot(idx, new RectangleF(x, leftY, mainW, bh)));
            leftY += bh + mainGap;
        }
        void Stack(int[] ids, float bx, float bw, float bh, float gap)
        {
            var y = center - StackHeight(ids, bh, gap) / 2f;
            foreach (var idx in ids)
            {
                slots.Add(new Slot(idx, new RectangleF(bx, y, bw, bh)));
                y += bh + gap;
            }
        }
        Stack(cols[1], newX, newW, newH, newGap);
        Stack(cols[2], toolsX, toolW, toolH, toolGap);
        return slots;
    }

    private List<Slot> LayoutNow() => BuildLayout(ClientSize.Width / ChromeStyle.Scale(this));

    // Bottom-right gear: aligned with the right edge of the content and centered
    // on the version line, with a 16px corner margin.
    private static RectangleF SettingsRect(float w, float h)
    {
        var contentW = Math.Min(600f, Math.Max(360f, w - 80f));
        var contentX = (w - contentW) / 2f;
        return new RectangleF(contentX + contentW - 32f, h - 48f, 32f, 32f);
    }

    private int HitIndex(PointF p)
    {
        foreach (var slot in LayoutNow())
            if (slot.Rect.Contains(p)) return slot.Idx;
        var s = ChromeStyle.Scale(this);
        if (SettingsRect(ClientSize.Width / s, ClientSize.Height / s).Contains(p)) return SettingsIdx;
        return -1;
    }

    private bool UpdateVisible => _updateRelease != null && _updateStage != UpdateStage.None;

    private string UpdateLabel()
    {
        switch (_updateStage)
        {
            case UpdateStage.Downloading:
                if (_updateTotal > 0)
                {
                    var pct = (int)Math.Clamp(_updateReceived * 100 / _updateTotal, 0L, 100L);
                    return Loc.F("Downloading... {0}%", pct);
                }
                return Loc.T("Downloading...");
            case UpdateStage.Installing:
                return Loc.T("Installing...");
            default:
                return "";
        }
    }

    // Right-aligned in the logo row; a fixed width across the states keeps the
    // pill from jumping while the label changes.
    private RectangleF UpdateRect(float w)
    {
        var contentW = Math.Min(600f, Math.Max(360f, w - 80f));
        var contentX = (w - contentW) / 2f;
        var font = ChromeStyle.Ui(12.5f, bold: true);
        var textW = 0f;
        foreach (var text in new[]
                 {
                     Loc.F("Downloading... {0}%", 100),
                     Loc.T("Downloading..."),
                     Loc.T("Installing..."),
                 })
            textW = Math.Max(textW, ChromeStyle.Measure(text, font).Width);
        const float icon = 15f, gap = 7f, padX = 14f, h = 32f;
        var bw = MathF.Ceiling(Math.Max(112f, padX * 2 + icon + gap + textW));
        return new RectangleF(contentX + contentW - bw, 23f, bw, h);
    }

    private void PaintUpdateButton(UiGraphics g, UiTheme theme, RectangleF box)
    {
        var label = UpdateLabel();
        if (label.Length == 0) return;
        const float radius = 10f, iconW = 15f, gap = 7f;
        var font = ChromeStyle.Ui(12.5f, bold: true);
        Color fg;
        if (_updateStage == UpdateStage.Downloading)
        {
            var accent = theme.Accent;
            ChromeStyle.Fill(g, box, radius, Tint(accent, theme, theme.IsDark ? 0.12f : 0.10f));
            var frac = _updateTotal > 0 ? Math.Clamp((float)_updateReceived / _updateTotal, 0f, 1f) : 0f;
            if (frac > 0)
            {
                var state = g.Save();
                using var clip = ChromeStyle.Round(box, radius);
                g.SetClip(clip);
                ChromeStyle.Fill(g, new RectangleF(box.X, box.Y, box.Width * frac, box.Height), 0f,
                    Color.FromArgb(theme.IsDark ? 96 : 54, accent.R, accent.G, accent.B));
                g.Restore(state);
            }
            ChromeStyle.Stroke(g, box, radius, Tint(accent, theme, 0.55f), 1f);
            fg = theme.AccentText;
        }
        else
        {
            var (from, to) = PrimaryGradient(theme, 0);
            ChromeStyle.Fill(g, new RectangleF(box.X + 2, box.Y + 3, box.Width - 4, box.Height - 2), radius,
                Color.FromArgb(theme.IsDark ? 46 : 30, 31, 111, 235));
            using var fill = new LinearGradientBrush(box, from, to, 45f);
            ChromeStyle.Fill(g, box, radius, fill);
            ChromeStyle.Stroke(g, box, radius, theme.IsDark ? UiTheme.Hex("#7fb3ff") : UiTheme.Hex("#1b63d6"), 1f);
            fg = theme.AccentFg;
        }
        var tw = ChromeStyle.Measure(label, font).Width;
        var total = iconW + gap + tw;
        var x = box.X + (box.Width - total) / 2f;
        ChromeStyle.Icon(g, "download", new RectangleF(x, box.Y + (box.Height - iconW) / 2f, iconW, iconW), fg);
        ChromeStyle.Text(g, label, font, fg, new RectangleF(x + iconW + gap, box.Y, tw + 4f, box.Height));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        var w = ClientSize.Width / s;
        var h = ClientSize.Height / s;
        var theme = ThemeManager.Active;
        PaintBackdrop(g, theme, w, h);
        var slots = BuildLayout(w);
        var contentW = Math.Min(600f, Math.Max(360f, w - 80f));
        var contentX = (w - contentW) / 2f;

        var logo = new RectangleF(contentX, 24, 30, 30);
        AppIcon.Draw(g, logo);
        ChromeStyle.Text(g, "BkCad", ChromeStyle.Ui(20, bold: true), theme.Fg, new RectangleF(logo.X + 40, 24, 240, 30));

        ChromeStyle.Text(g, "Get started", ChromeStyle.Ui(21, bold: true), theme.Fg,
            new RectangleF(contentX, 70, contentW, 30));
        ChromeStyle.Text(g, SubtitleLine(), ChromeStyle.Ui(12.5f), theme.FgMuted,
            new RectangleF(contentX, 104, contentW, 20));
        ChromeStyle.Text(g, "Opened files switch to the matching workspace automatically.", ChromeStyle.Ui(12.5f), theme.FgMuted,
            new RectangleF(contentX, 126, contentW, 20));
        ChromeStyle.Text(g, SupportedLine(), ChromeStyle.Ui(12.5f), theme.FgMuted,
            new RectangleF(contentX, 148, contentW, 20));
        var models = ModelFormatsLine();
        if (models.Length > 0)
            ChromeStyle.Text(g, models, ChromeStyle.Ui(12.5f), theme.FgMuted,
                new RectangleF(contentX, 170, contentW, 20));

        foreach (var slot in slots)
        {
            switch (slot.Idx)
            {
                case 3: PaintButton(g, theme, slot.Rect, "Open", "folder-open", true, 3); break;
                case MinimizeIdx: PaintButton(g, theme, slot.Rect, "Minimize", "arrow-down-to-line", false, MinimizeIdx, MinimizeColor); break;
                case 9: PaintButton(g, theme, slot.Rect, "ERP", "monitor", false, 9, ErpColor); break;
                case 8: PaintButton(g, theme, slot.Rect, "EMAIL", "mail", false, 8, EmailColor); break;
                case RemoteIdx: PaintButton(g, theme, slot.Rect, "REMOTE", "app-window", false, RemoteIdx, RemoteColor); break;
                case 0: PaintButton(g, theme, slot.Rect, "New PDF", "file-plus", false, 0, PdfColor); break;
                case 1: PaintButton(g, theme, slot.Rect, "New DWG", "file-plus", false, 1, DwgColor); break;
                case 2: PaintButton(g, theme, slot.Rect, "New picture", "images", false, 2, PaintColor); break;
                case 4: PaintToolButton(g, theme, slot.Rect, "Screenshot", "screenshot", 4, ShotColor); break;
                case 5: PaintToolButton(g, theme, slot.Rect, "Screen translate", "languages", 5, TranslateColor, Available(5)); break;
                case 6: PaintToolButton(g, theme, slot.Rect, "Notepad", "file-text", 6, NotepadColor); break;
                case 7: PaintToolButton(g, theme, slot.Rect, "Calculator", "calculator", 7, CalculatorColor); break;
            }
        }

        if (UpdateVisible)
            PaintUpdateButton(g, theme, UpdateRect(w));

        PaintSettingsButton(g, theme, SettingsRect(w, h));

        ChromeStyle.Text(g, Loc.F("Version {0}", AppInfo.VersionText), ChromeStyle.Ui(11.5f), theme.FgMuted,
            new RectangleF(contentX, h - 40, contentW - 40, 16), StringAlignment.Far);
    }

    private void PaintSettingsButton(UiGraphics g, UiTheme theme, RectangleF box)
    {
        var hot = _hover == SettingsIdx;
        var down = _pressed == SettingsIdx;
        if (down)
            ChromeStyle.Fill(g, box, 8f, Color.FromArgb(theme.IsDark ? 72 : 44, theme.Fg.R, theme.Fg.G, theme.Fg.B));
        else if (hot)
            ChromeStyle.Fill(g, box, 8f, Color.FromArgb(theme.IsDark ? 44 : 24, theme.Fg.R, theme.Fg.G, theme.Fg.B));
        var fg = hot || down ? theme.Fg : theme.FgMuted;
        ChromeStyle.Icon(g, "settings", ChromeStyle.Center(box, 18f, 18f), fg);
        if (_keyboardFocus && _focus == SettingsIdx)
            ChromeStyle.Stroke(g, RectangleF.Inflate(box, 2f, 2f), 10f, theme.Focus, 2f);
    }

    // The two description lines name only the kinds whose module is on; with
    // every module on they read exactly as before.
    private static string SubtitleLine()
    {
        var pdf = AppModules.IsEnabled(AppModule.Pdf);
        var pic = AppModules.IsEnabled(AppModule.Pic);
        return Loc.T((pdf, pic) switch
        {
            (true, true) => "Create PDF, a drawing or a picture, or open an existing file.",
            (true, false) => "Create PDF or a drawing, or open an existing file.",
            (false, true) => "Create a drawing or a picture, or open an existing file.",
            _ => "Create a drawing, or open an existing file.",
        });
    }

    private static string SupportedLine()
    {
        var items = new List<string>();
        if (AppModules.IsEnabled(AppModule.Pdf)) items.Add("PDF");
        items.Add("DWG/DXF/CAD");
        if (AppModules.IsEnabled(AppModule.Pic)) items.Add("PNG/JPG/BMP/GIF/WebP");
        return Loc.F("Supported: {0}.", string.Join(Loc.IsZh ? "、" : ", ", items));
    }

    // The 3D formats named instead of a generic "3D models" entry, shown while
    // the 3D module is on.
    private static string ModelFormatsLine() =>
        AppModules.IsEnabled(AppModule.ThreeD)
            ? Loc.T("3D models: STEP/STP, IGES/IGS, STL, SLDPRT, X_T, BK3D, JSON.")
            : "";

    private static void PaintBackdrop(UiGraphics g, UiTheme theme, float w, float h)
    {
        var top = theme.IsDark ? UiTheme.Hex("#1f2635") : UiTheme.Hex("#f8faff");
        var bottom = theme.IsDark ? UiTheme.Hex("#151920") : UiTheme.Hex("#e8edf5");
        using (var bg = new LinearGradientBrush(new RectangleF(0, 0, w, h), top, bottom, 90f))
            g.FillRectangle(bg, 0, 0, w, h);
        Blob(g, w * 0.9f, 14f, 370f, 300f,
            theme.IsDark ? Color.FromArgb(86, 47, 107, 235) : Color.FromArgb(46, 47, 120, 255));
        Blob(g, w * 0.04f, h * 0.96f, 330f, 260f,
            theme.IsDark ? Color.FromArgb(62, 124, 92, 230) : Color.FromArgb(32, 124, 92, 230));
        Blob(g, w * 0.58f, h * 0.98f, 250f, 170f,
            theme.IsDark ? Color.FromArgb(40, 30, 160, 130) : Color.FromArgb(22, 30, 160, 130));
    }

    private static void Blob(UiGraphics g, float cx, float cy, float rx, float ry, Color c)
    {
        var brush = new WRadialGradientBrush
        {
            Center = new WPoint(0.5, 0.5),
            GradientOrigin = new WPoint(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5,
        };
        brush.GradientStops.Add(new WGradientStop(WColor.FromArgb(c.A, c.R, c.G, c.B), 0));
        brush.GradientStops.Add(new WGradientStop(WColor.FromArgb((byte)(c.A * 0.4), c.R, c.G, c.B), 0.55));
        brush.GradientStops.Add(new WGradientStop(WColor.FromArgb(0, c.R, c.G, c.B), 1));
        brush.Freeze();
        g.Context.DrawEllipse(brush, null, new WPoint(cx, cy), rx, ry);
    }

    private static Color Tint(Color color, UiTheme theme, float strength)
    {
        var baseColor = theme.IsDark ? theme.BgElev : Color.White;
        return ChromeStyle.Mixed(baseColor, color, strength);
    }

    private static Color Ink(Color color, UiTheme theme) => theme.IsDark
        ? ChromeStyle.Mixed(color, Color.White, 0.38f)
        : ChromeStyle.Mixed(color, Color.Black, 0.32f);

    private static Color BadgeFill(Color color, UiTheme theme, bool strong) => theme.IsDark
        ? ChromeStyle.Mixed(color, Color.White, strong ? 0.16f : 0.08f)
        : ChromeStyle.Mixed(color, Color.Black, strong ? 0.10f : 0f);

    private static (Color From, Color To) PrimaryGradient(UiTheme theme, int state)
    {
        if (theme.IsDark)
        {
            return state switch
            {
                1 => (UiTheme.Hex("#5296ff"), UiTheme.Hex("#2e6de0")),
                2 => (UiTheme.Hex("#3d7deb"), UiTheme.Hex("#275fc9")),
                _ => (UiTheme.Hex("#5ea0ff"), UiTheme.Hex("#3574e6")),
            };
        }
        return state switch
        {
            1 => (UiTheme.Hex("#3080f5"), UiTheme.Hex("#1962d8")),
            2 => (UiTheme.Hex("#1d67de"), UiTheme.Hex("#1453bd")),
            _ => (UiTheme.Hex("#3f8cff"), UiTheme.Hex("#1f6feb")),
        };
    }

    private void PaintButton(UiGraphics g, UiTheme theme, RectangleF box, string label, string icon, bool primary, int idx, Color color = default)
    {
        var hot = _hover == idx;
        var down = _pressed == idx;
        var large = box.Height >= 80f;
        var radius = large ? 12f : 10f;
        Color fg, badgeFill, badgeFg;
        if (primary)
        {
            var (from, to) = PrimaryGradient(theme, down ? 2 : hot ? 1 : 0);
            ChromeStyle.Fill(g, new RectangleF(box.X + 3, box.Y + 5, box.Width - 6, box.Height - 3), radius,
                Color.FromArgb(theme.IsDark ? 58 : 40, 31, 111, 235));
            using var fill = new LinearGradientBrush(box, from, to, 45f);
            ChromeStyle.Fill(g, box, radius, fill);
            ChromeStyle.Stroke(g, box, radius, theme.IsDark ? UiTheme.Hex("#7fb3ff") : UiTheme.Hex("#1b63d6"), 1f);
            fg = theme.AccentFg;
            badgeFill = Color.FromArgb(hot || down ? 68 : 46, 255, 255, 255);
            badgeFg = Color.White;
        }
        else
        {
            var baseK = large ? 0.14f : 0.15f;
            var hoverK = large ? 0.23f : 0.25f;
            var downK = large ? 0.31f : 0.33f;
            var borderK = large ? 0.42f : 0.46f;
            if (theme.IsDark)
            {
                baseK += 0.07f;
                hoverK += 0.08f;
                downK += 0.08f;
                borderK += 0.08f;
            }
            var fillK = down ? downK : hot ? hoverK : baseK;
            ChromeStyle.Fill(g, new RectangleF(box.X + 2, box.Y + 4, box.Width - 4, box.Height - 1), radius,
                Color.FromArgb(theme.IsDark ? 38 : 20, color.R, color.G, color.B));
            ChromeStyle.Fill(g, box, radius, Tint(color, theme, fillK));
            ChromeStyle.Stroke(g, box, radius, Tint(color, theme, hot || down ? Math.Min(1f, borderK + 0.24f) : borderK), 1f);
            fg = Ink(color, theme);
            badgeFill = BadgeFill(color, theme, hot || down);
            badgeFg = Color.White;
        }
        var font = ChromeStyle.Ui(large ? 17f : 13f, bold: true);
        var tw = ChromeStyle.Measure(g, label, font).Width;
        var badge = large ? 48f : 26f;
        var iconW = large ? 24f : 15f;
        var gap = large ? 14f : 9f;
        var total = badge + gap + tw;
        var x = box.X + (box.Width - total) / 2f;
        var badgeBox = new RectangleF(x, box.Y + (box.Height - badge) / 2f, badge, badge);
        ChromeStyle.Fill(g, badgeBox, large ? 14f : 8f, badgeFill);
        ChromeStyle.Icon(g, icon, new RectangleF(badgeBox.X + (badge - iconW) / 2f, badgeBox.Y + (badge - iconW) / 2f, iconW, iconW), badgeFg);
        ChromeStyle.Text(g, label, font, fg, new RectangleF(x + badge + gap, box.Y, tw + 4f, box.Height));
        if (_keyboardFocus && _focus == idx)
            ChromeStyle.Stroke(g, RectangleF.Inflate(box, 2, 2), radius + 2f, theme.Focus, 2);
    }

    private void PaintToolButton(UiGraphics g, UiTheme theme, RectangleF box, string label, string icon, int idx, Color color, bool enabled = true)
    {
        var hot = enabled && _hover == idx;
        var down = enabled && _pressed == idx;
        const float radius = 8f;
        if (!enabled)
        {
            ChromeStyle.Fill(g, box, radius, Tint(color, theme, theme.IsDark ? 0.07f : 0.04f));
            ChromeStyle.Stroke(g, box, radius, theme.Border, 1f);
            var disabledFont = ChromeStyle.Ui(12, bold: true);
            var disabledTextW = ChromeStyle.Measure(g, label, disabledFont).Width;
            const float disabledBadge = 20f, disabledIcon = 12f, disabledGap = 7f;
            var disabledTotal = disabledBadge + disabledGap + disabledTextW;
            var disabledX = box.X + (box.Width - disabledTotal) / 2f;
            var disabledBadgeBox = new RectangleF(disabledX, box.Y + (box.Height - disabledBadge) / 2f, disabledBadge, disabledBadge);
            var faint = ChromeStyle.Mixed(theme.BgApp, theme.FgMuted, 0.30f);
            ChromeStyle.Fill(g, disabledBadgeBox, 6f, ChromeStyle.Mixed(theme.BgApp, color, 0.14f));
            ChromeStyle.Icon(g, icon, new RectangleF(disabledBadgeBox.X + (disabledBadge - disabledIcon) / 2f, disabledBadgeBox.Y + (disabledBadge - disabledIcon) / 2f, disabledIcon, disabledIcon), faint);
            ChromeStyle.Text(g, label, disabledFont, faint, new RectangleF(disabledX + disabledBadge + disabledGap, box.Y, disabledTextW + 4f, box.Height));
            if (_keyboardFocus && _focus == idx)
                ChromeStyle.Stroke(g, RectangleF.Inflate(box, 2, 2), radius + 2f, theme.Focus, 2);
            return;
        }
        var baseK = theme.IsDark ? 0.16f : 0.07f;
        var hoverK = theme.IsDark ? 0.28f : 0.16f;
        var downK = theme.IsDark ? 0.36f : 0.23f;
        var borderK = theme.IsDark ? 0.46f : 0.34f;
        var fillK = down ? downK : hot ? hoverK : baseK;
        ChromeStyle.Fill(g, box, radius, Tint(color, theme, fillK));
        ChromeStyle.Stroke(g, box, radius, Tint(color, theme, hot || down ? Math.Min(1f, borderK + 0.24f) : borderK), 1f);
        var font = ChromeStyle.Ui(12, bold: true);
        var tw = ChromeStyle.Measure(g, label, font).Width;
        const float badge = 20f, iconW = 12f, gap = 7f;
        var total = badge + gap + tw;
        var x = box.X + (box.Width - total) / 2f;
        var badgeBox = new RectangleF(x, box.Y + (box.Height - badge) / 2f, badge, badge);
        ChromeStyle.Fill(g, badgeBox, 6f, BadgeFill(color, theme, hot || down));
        ChromeStyle.Icon(g, icon, new RectangleF(badgeBox.X + (badge - iconW) / 2f, badgeBox.Y + (badge - iconW) / 2f, iconW, iconW), Color.White);
        ChromeStyle.Text(g, label, font, Ink(color, theme), new RectangleF(x + badge + gap, box.Y, tw + 4f, box.Height));
        if (_keyboardFocus && _focus == idx)
            ChromeStyle.Stroke(g, RectangleF.Inflate(box, 2, 2), radius + 2f, theme.Focus, 2);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var s = ChromeStyle.Scale(this);
        var idx = HitIndex(new PointF(e.X / s, e.Y / s));
        if (idx != _hover)
        {
            _hover = idx;
            Cursor = idx >= 0 && (idx != 5 || Available(5)) ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        if (idx == 5 && !Available(5))
            Tooltips.Hover(this, new TipSpec(Loc.T("Screen translate"), ErpSessionUi.TranslationHint), PointToScreen(e.Location));
        else
            Tooltips.Hide();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        Tooltips.Hide();
        if (_hover == -1 && _pressed == -1) return;
        _hover = -1;
        _pressed = -1;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _keyboardFocus = false;
        var s = ChromeStyle.Scale(this);
        var idx = HitIndex(new PointF(e.X / s, e.Y / s));
        if (idx == 5 && !Available(5)) idx = -1;
        _pressed = idx;
        if (idx >= 0)
        {
            _focus = idx;
            Capture = true;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var idx = _pressed;
        _pressed = -1;
        Capture = false;
        Invalidate();
        if (idx < 0) return;
        var s = ChromeStyle.Scale(this);
        if (HitIndex(new PointF(e.X / s, e.Y / s)) == idx) RunAction(idx);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        var shift = (keyData & Keys.Shift) != 0;
        if (key == Keys.Escape)
        {
            Choice = null;
            DialogResult = DialogResult.Cancel;
            Close();
            return true;
        }
        if (key == Keys.Tab)
        {
            MoveFocus(shift ? -1 : 1);
            return true;
        }
        if (key is Keys.Right or Keys.Left or Keys.Up or Keys.Down)
        {
            MoveArrow(key);
            return true;
        }
        if (key is Keys.Enter or Keys.Space)
        {
            RunAction(_focus);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>A second launch named a file while the chooser was up: take that choice.</summary>
    internal void Accept(StartupChoice choice)
    {
        if (IsDisposed) return;
        Finish(choice);
    }

    /// <summary>A second launch without a file brings the chooser back to the front.</summary>
    internal void BringUp()
    {
        if (IsDisposed) return;
        Activate();
    }

    /// <summary>Closes the chooser without a choice (a tray workspace action takes over).</summary>
    internal void Dismiss()
    {
        if (IsDisposed) return;
        Choice = null;
        DialogResult = DialogResult.Cancel;
        Close();
    }

    // Visual order for Tab: the left column, then the New column, the tools,
    // and the settings gear at the end.
    private void MoveFocus(int dir)
    {
        _keyboardFocus = true;
        var order = FocusOrder();
        var pos = order.IndexOf(_focus);
        if (pos < 0) pos = 0;
        _focus = order[(pos + dir + order.Count) % order.Count];
        Invalidate();
    }

    private void MoveArrow(Keys key)
    {
        _keyboardFocus = true;
        var cols = Columns();
        if (_focus == SettingsIdx)
        {
            if (key is Keys.Left or Keys.Up)
            {
                var right = cols[^1];
                _focus = right[^1];
                Invalidate();
            }
            return;
        }
        var col = 0;
        var row = 0;
        var found = false;
        for (var c = 0; c < cols.Length && !found; c++)
            for (var r = 0; r < cols[c].Length; r++)
                if (cols[c][r] == _focus)
                {
                    col = c;
                    row = r;
                    found = true;
                }
        if (!found) return;
        if (key is Keys.Up or Keys.Down)
        {
            var step = key == Keys.Down ? 1 : -1;
            var n = cols[col].Length;
            row = ((row + step) % n + n) % n;
        }
        else
        {
            col = (col + (key == Keys.Right ? 1 : -1) + cols.Length) % cols.Length;
            row = Math.Min(row, cols[col].Length - 1);
        }
        _focus = cols[col][row];
        Invalidate();
    }

    private static bool Available(int idx) => idx switch
    {
        0 => AppModules.IsEnabled(AppModule.Pdf),
        2 => AppModules.IsEnabled(AppModule.Pic),
        5 => AppModules.IsEnabled(AppModule.Translate) && TranslateAccess.IsAllowed && ErpSessionUi.Connected,
        8 => AppModules.IsEnabled(AppModule.Mail),
        9 => AppModules.IsEnabled(AppModule.Erp),
        RemoteIdx => AppModules.IsEnabled(AppModule.Remote) && RemoteComponent.IsInstalled,
        _ => true,
    };

    internal static StartupChoice? ButtonChoice(int idx) => idx switch
    {
        0 => new StartupChoice(StartupKind.NewPdf),
        1 => new StartupChoice(StartupKind.New2D),
        2 => new StartupChoice(StartupKind.NewPaint),
        8 => new StartupChoice(StartupKind.Mail),
        9 => new StartupChoice(StartupKind.Erp),
        RemoteIdx => new StartupChoice(StartupKind.Remote),
        MinimizeIdx => new StartupChoice(StartupKind.Minimize),
        _ => null,
    };

    private void RunAction(int idx)
    {
        if (IsDisposed) return;
        if (!Available(idx)) return;
        if (ButtonChoice(idx) is { } picked)
        {
            Finish(picked);
            return;
        }
        if (idx == SettingsIdx)
        {
            _hover = -1;
            _pressed = -1;
            Cursor = Cursors.Default;
            Invalidate();
            OpenOptions();
            if (!IsDisposed) RefreshAppearance();
            return;
        }
        if (idx is >= 4 and <= 7)
        {
            _hover = -1;
            Cursor = Cursors.Default;
            if (idx == 4) QuickTools.Screenshot();
            else if (idx == 5) QuickTools.ScreenTranslate();
            else if (idx == 6) QuickTools.Notepad();
            else QuickTools.Calculator();
            Invalidate();
            return;
        }
        if (idx != 3) return;
        _hover = -1;
        Cursor = Cursors.Default;
        var path = PickFile("Open File", OpenFilter());
        if (path == null)
        {
            Invalidate();
            return;
        }
        if (Program.ClassifyPath(path) is { } kind)
        {
            if (Program.ModuleOf(kind) is { } module && !AppModules.IsEnabled(module))
            {
                Invalidate();
                MessageBox.Show(this, Loc.F("The {0} module is turned off in Options > General.", Loc.T(AppModules.Label(module))),
                    "BkCad", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Finish(new StartupChoice(kind, path));
            return;
        }
        Invalidate();
        MessageBox.Show(this, Loc.T("This file type is not supported by BkCad."), "BkCad",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // The gear opens the full Options dialog straight from the start page, before
    // any workspace (and its settings owner) exists. Settings are edited through
    // the same stores the workspaces use, so the chosen workspace picks them up.
    private void OpenOptions()
    {
        var settings = AppStore.LoadSettings();
        var theme = AppStore.LoadTheme();
        MailAccountBook book;
        try
        {
            book = MailAccountStore.Load();
        }
        catch (MailAccountStoreException ex)
        {
            AppLog.Warn("Options: mailbox accounts could not be read; the list starts empty.", ex);
            book = new MailAccountBook();
        }
        var storage = MailStorageSettingsStore.Load();
        var prefs = MailPreferencesStore.Load();

        void ApplySetting(string key, object value)
        {
            switch (key)
            {
                case "polarInc":
                    settings.PolarInc = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "snapSpacing":
                    settings.SnapSpacing = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "gridSpacing":
                    settings.GridSpacing = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "pickbox":
                    settings.Pickbox = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "aperture":
                    settings.Aperture = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "gripSize":
                    settings.GripSize = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "osnapModes":
                    settings.OsnapModes = ((IEnumerable<string>)value).ToList();
                    break;
                default:
                {
                    var b = Convert.ToBoolean(value);
                    if (b && key == "ortho") settings.Polar = false;
                    else if (b && key == "polar") settings.Ortho = false;
                    switch (key)
                    {
                        case "grid": settings.Grid = b; break;
                        case "snap": settings.Snap = b; break;
                        case "ortho": settings.Ortho = b; break;
                        case "polar": settings.Polar = b; break;
                        case "osnap": settings.Osnap = b; break;
                        case "otrack": settings.Otrack = b; break;
                        case "dyn": settings.Dyn = b; break;
                        case "lwDisplay": settings.LwDisplay = b; break;
                        case "selPreview": settings.SelPreview = b; break;
                        case "showUcs": settings.ShowUcs = b; break;
                        case "showCmdLine": settings.ShowCmdLine = b; break;
                        case "trackpadPan": settings.TrackpadPan = b; break;
                    }
                    break;
                }
            }
            AppStore.SaveSettings(settings);
        }

        void SetTheme(ThemeMode mode)
        {
            AppStore.SaveTheme(mode);
            ThemeManager.Set(mode);
            RefreshAppearance();
        }

        void SetLanguage(Lang lang)
        {
            if (AppWindows.Current is { } windows)
            {
                windows.SetLanguage(lang);
            }
            else
            {
                AppStore.SaveLanguage(lang);
                Loc.Set(lang);
            }
            RefreshAppearance();
        }

        ThreeDSettings GetThreeD()
        {
            ThreeDDesktop.Install();
            return ThreeDWorkspace.LoadStoredSettings();
        }

        void SetThreeD(ThreeDSettings next)
        {
            ThreeDDesktop.Install();
            ThreeDWorkspace.SaveStoredSettings(next);
        }

        void OpenDrafting(IWin32Window owner) => DraftingDialog.Show(owner, settings, ApplySetting);

        async void ApplyMailAccounts(MailAccountsDialogResult result)
        {
            try
            {
                await ApplyMailSettingsAsync(result);
            }
            catch (Exception ex) when (ex is MailBackendException or IOException or UnauthorizedAccessException or CryptographicException)
            {
                AppLog.Error("Options: could not save the mailbox settings.", ex);
                if (IsDisposed) return;
                MessageBox.Show(this,
                    ex is MailBackendException ? ex.Message : Loc.F("Could not save the mailbox settings: {0}", ex.Message),
                    Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void ApplyMailPreferences(MailPreferences next)
        {
            try
            {
                MailPreferencesStore.Save(next.Clone().Normalized());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("Options: could not save the mail preferences.", ex);
                if (IsDisposed) return;
                MessageBox.Show(this, Loc.F("Could not save the mail settings: {0}", ex.Message),
                    Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        var actions = new SettingsDialogActions(
            ApplySetting, SetTheme, SetLanguage,
            GetThreeD, SetThreeD, OpenDrafting,
            book, storage, prefs, ApplyMailAccounts, ApplyMailPreferences,
            AutoStart.IsEnabled, AutoStart.SetEnabled);
        var outcome = SettingsDialog.Show(this, settings, theme, actions);
        if (outcome is SettingsDialogOutcome.DownloadCloud or SettingsDialogOutcome.UploadCloud)
            _ = RunRoamFromOptionsAsync(outcome == SettingsDialogOutcome.UploadCloud);
    }

    private void RefreshAppearance()
    {
        var t = ThemeManager.Active;
        BackColor = t.BgApp;
        ForeColor = t.Fg;
        if (IsHandleCreated) NativeTheme.TitleBar(Handle, t.IsDark);
        ApplyAccessChange();
    }

    private static async Task ApplyMailSettingsAsync(MailAccountsDialogResult result)
    {
        var nextStorage = result.Storage.Normalized();
        var oldStorage = MailStorageSettingsStore.Load();
        var storageChanged = !oldStorage.SameAs(nextStorage);
        var layoutChanged = storageChanged && !MailStorageLayout.For(oldStorage).SameAs(MailStorageLayout.For(nextStorage));
        var nextBook = result.Book.Clone();
        nextBook.Normalize();
        try
        {
            MailAccountStore.Save(nextBook);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new MailBackendException(Loc.F("Could not save the mailbox settings: {0}", ex.Message));
        }
        if (layoutChanged)
        {
            var from = MailStorageLayout.For(oldStorage);
            var to = MailStorageLayout.For(nextStorage);
            var migration = new MailMigrationResult(0, 0);
            for (var attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    migration = await Task.Run(() => MailStorageMigration.Migrate(from, to)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("Mail: storage migration attempt failed while saving Options.", ex);
                    migration = new MailMigrationResult(0, 1);
                }
                if (migration.FailedFiles == 0) break;
                if (attempt < 5) await Task.Delay(300 * (attempt + 1)).ConfigureAwait(false);
            }
            if (migration.FailedFiles > 0)
            {
                AppLog.Error($"Mail: storage migration failed; {migration.FailedFiles} file(s) could not be copied from {from.Root} to {to.Root}. The old folder stays in use.");
                throw new MailBackendException(Loc.F("Could not move the mail data to the new folder: {0} file(s) could not be copied. The old folder is still in use.", migration.FailedFiles));
            }
        }
        if (storageChanged)
        {
            try
            {
                MailStorageSettingsStore.Save(nextStorage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new MailBackendException(Loc.F("Could not save the mail storage settings: {0}", ex.Message));
            }
        }
    }

    private async Task RunRoamFromOptionsAsync(bool upload)
    {
        RoamManualResult result;
        try
        {
            result = upload ? await RoamService.Shared.UploadNowAsync() : await RoamService.Shared.DownloadNowAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Manual configuration sync from the start page failed.", ex);
            result = RoamManualResult.Failed;
        }
        if (IsDisposed) return;
        RefreshAppearance();
        var text = result switch
        {
            RoamManualResult.Ok => Loc.T(upload ? "Configuration uploaded to the cloud." : "Configuration downloaded from the cloud."),
            RoamManualResult.NotConnected => Loc.T("Sign in to the ERP workspace first to upload or download the configuration."),
            RoamManualResult.NoCloudConfig => Loc.T("No configuration is saved in the cloud yet."),
            _ => Loc.T("Could not upload or download the configuration. Check the network and try again."),
        };
        MessageBox.Show(this, text, "BkCad", MessageBoxButtons.OK,
            result == RoamManualResult.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private string? PickFile(string title, string filter)
    {
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T(title),
            Filter = Loc.T(filter),
            CheckFileExists = true,
        };
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null;
    }

    private void Finish(StartupChoice choice)
    {
        Choice = choice;
        DialogResult = DialogResult.OK;
        Close();
    }
}
