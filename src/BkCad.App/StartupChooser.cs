// Launch chooser: shown before the main window. The Open, ERP and EMAIL
// buttons lead on the left; the three New buttons and the accessory tools
// (screenshot, screen translate, notepad, calculator) sit in two vertical
// columns on the right.

using System.Drawing.Drawing2D;
using BkCad.App.Chrome;
using BkCad.Editor;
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
}

internal sealed record StartupChoice(StartupKind Kind, string? Path = null);

internal sealed class StartupChooserForm : Form
{
    private const float CssW = 680f;
    private const float CssH = 536f;

    private const string OpenFilter =
        "Supported files (*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|" +
        "PDF documents (*.pdf)|*.pdf|" +
        "Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|" +
        "3D parts and models (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|" +
        "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|" +
        "All files (*.*)|*.*";

    private static readonly Color EmailColor = UiTheme.Hex("#5b5bd6");
    private static readonly Color ErpColor = UiTheme.Hex("#0ea5e9");
    private static readonly Color PdfColor = UiTheme.Hex("#e5484d");
    private static readonly Color DwgColor = UiTheme.Hex("#0b8fd6");
    private static readonly Color PaintColor = UiTheme.Hex("#1ea66b");
    private static readonly Color ShotColor = UiTheme.Hex("#0d9488");
    private static readonly Color TranslateColor = UiTheme.Hex("#8b5cf6");
    private static readonly Color NotepadColor = UiTheme.Hex("#c9780a");
    private static readonly Color CalculatorColor = UiTheme.Hex("#d6467f");

    private readonly record struct Layout(RectangleF NewPdf, RectangleF New2D, RectangleF NewPaint, RectangleF Open,
        RectangleF Erp, RectangleF Email, RectangleF Screenshot, RectangleF ScreenTranslate, RectangleF Notepad, RectangleF Calculator);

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

    private void ApplySize()
    {
        var s = ChromeStyle.Scale(this);
        var size = new Size((int)Math.Round(CssW * s), (int)Math.Round(CssH * s));
        if (ClientSize != size) ClientSize = size;
    }

    private static Layout BuildLayout(float w)
    {
        var contentW = Math.Min(600f, Math.Max(360f, w - 80f));
        var x = (w - contentW) / 2f;
        const float colGap = 22f;
        const float top = 186f;

        // Far right: the accessory tools, stacked vertically.
        const float toolW = 136f, toolH = 32f, toolGap = 8f;
        var toolsX = x + contentW - toolW;
        // Middle: the three New buttons, stacked vertically.
        const float newW = 152f, newH = 44f, newGap = 10f;
        var newX = toolsX - colGap - newW;
        var stackH = newH * 3 + newGap * 2;
        // Left: Open, ERP and EMAIL, the same size, stacked vertically. The
        // right columns stay centred on this taller stack.
        const float mainH = 96f, mainGap = 10f;
        var mainStackH = mainH * 3 + mainGap * 2;
        var columnsTop = top + (mainStackH - stackH) / 2f;
        var newPdf = new RectangleF(newX, columnsTop, newW, newH);
        var new2D = new RectangleF(newX, columnsTop + newH + newGap, newW, newH);
        var newPaint = new RectangleF(newX, columnsTop + (newH + newGap) * 2, newW, newH);
        var toolsY = columnsTop + (stackH - (toolH * 4 + toolGap * 3)) / 2f;
        var shot = new RectangleF(toolsX, toolsY, toolW, toolH);
        var translate = new RectangleF(toolsX, toolsY + toolH + toolGap, toolW, toolH);
        var notepad = new RectangleF(toolsX, toolsY + (toolH + toolGap) * 2, toolW, toolH);
        var calculator = new RectangleF(toolsX, toolsY + (toolH + toolGap) * 3, toolW, toolH);
        var mainW = newX - colGap - x;
        var open = new RectangleF(x, top, mainW, mainH);
        var erp = new RectangleF(x, top + mainH + mainGap, mainW, mainH);
        var email = new RectangleF(x, top + (mainH + mainGap) * 2, mainW, mainH);
        return new Layout(newPdf, new2D, newPaint, open, erp, email, shot, translate, notepad, calculator);
    }

    private Layout LayoutNow()
    {
        var s = ChromeStyle.Scale(this);
        return BuildLayout(ClientSize.Width / s);
    }

    private int HitIndex(PointF p)
    {
        var layout = LayoutNow();
        if (layout.NewPdf.Contains(p)) return 0;
        if (layout.New2D.Contains(p)) return 1;
        if (layout.NewPaint.Contains(p)) return 2;
        if (layout.Open.Contains(p)) return 3;
        if (layout.Erp.Contains(p)) return 9;
        if (layout.Email.Contains(p)) return 8;
        if (layout.Screenshot.Contains(p)) return 4;
        if (layout.ScreenTranslate.Contains(p)) return 5;
        if (layout.Notepad.Contains(p)) return 6;
        if (layout.Calculator.Contains(p)) return 7;
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        var w = ClientSize.Width / s;
        var h = ClientSize.Height / s;
        var theme = ThemeManager.Active;
        PaintBackdrop(g, theme, w, h);
        var layout = BuildLayout(w);
        var contentX = layout.Open.X;
        var contentW = layout.Calculator.Right - contentX;

        var logo = new RectangleF(contentX, 24, 30, 30);
        AppIcon.Draw(g, logo);
        ChromeStyle.Text(g, "BkCad", ChromeStyle.Ui(20, bold: true), theme.Fg, new RectangleF(logo.X + 40, 24, 240, 30));

        ChromeStyle.Text(g, "Get started", ChromeStyle.Ui(21, bold: true), theme.Fg,
            new RectangleF(contentX, 70, contentW, 30));
        ChromeStyle.Text(g, "Create a PDF, a drawing or a picture, or open an existing file.", ChromeStyle.Ui(12.5f), theme.FgMuted,
            new RectangleF(contentX, 104, contentW, 20));
        ChromeStyle.Text(g, "Opened files switch to the matching workspace automatically.", ChromeStyle.Ui(12.5f), theme.FgMuted,
            new RectangleF(contentX, 126, contentW, 20));
        ChromeStyle.Text(g, "Supported: PDF, DWG/DXF/CAD, 3D formats, PNG/JPG/BMP/GIF/WebP.", ChromeStyle.Ui(12.5f), theme.FgMuted,
            new RectangleF(contentX, 148, contentW, 20));

        PaintButton(g, theme, layout.Open, "Open", "folder-open", true, 3);
        PaintButton(g, theme, layout.Erp, "ERP", "monitor", false, 9, ErpColor);
        PaintButton(g, theme, layout.Email, "EMAIL", "mail", false, 8, EmailColor);
        PaintButton(g, theme, layout.NewPdf, "New PDF", "file-plus", false, 0, PdfColor);
        PaintButton(g, theme, layout.New2D, "New DWG", "file-plus", false, 1, DwgColor);
        PaintButton(g, theme, layout.NewPaint, "New picture", "images", false, 2, PaintColor);
        PaintToolButton(g, theme, layout.Screenshot, "Screenshot", "screenshot", 4, ShotColor);
        PaintToolButton(g, theme, layout.ScreenTranslate, "Screen translate", "languages", 5, TranslateColor);
        PaintToolButton(g, theme, layout.Notepad, "Notepad", "file-text", 6, NotepadColor);
        PaintToolButton(g, theme, layout.Calculator, "Calculator", "calculator", 7, CalculatorColor);

        ChromeStyle.Text(g, Loc.F("Version {0}", AppInfo.VersionText), ChromeStyle.Ui(11.5f), theme.FgMuted,
            new RectangleF(contentX, h - 30, contentW, 16), StringAlignment.Far);
    }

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

    private void PaintToolButton(UiGraphics g, UiTheme theme, RectangleF box, string label, string icon, int idx, Color color)
    {
        var hot = _hover == idx;
        var down = _pressed == idx;
        const float radius = 8f;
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
        if (idx == _hover) return;
        _hover = idx;
        Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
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

    // Visual order for Tab: Open, ERP, EMAIL, then the New column, then the tools.
    private static readonly int[] VisualOrder = { 3, 9, 8, 0, 1, 2, 4, 5, 6, 7 };

    private static int ColumnOf(int idx) => idx switch { 3 or 9 or 8 => 0, <= 2 => 1, _ => 2 };
    private static int RowOf(int idx) => idx switch { 3 => 0, 9 => 1, 8 => 2, <= 2 => idx, _ => idx - 4 };
    private static int At(int col, int row) => col switch { 0 => row == 0 ? 3 : row == 1 ? 9 : 8, 1 => row, _ => 4 + row };

    private void MoveFocus(int dir)
    {
        _keyboardFocus = true;
        var pos = Array.IndexOf(VisualOrder, _focus);
        _focus = VisualOrder[(pos + dir + VisualOrder.Length) % VisualOrder.Length];
        Invalidate();
    }

    private void MoveArrow(Keys key)
    {
        _keyboardFocus = true;
        var col = ColumnOf(_focus);
        var row = RowOf(_focus);
        if (key is Keys.Up or Keys.Down)
        {
            var step = key == Keys.Down ? 1 : -1;
            if (col == 2) _focus = At(2, (row + step + 4) % 4);
            else if (col == 1) _focus = At(1, (row + step + 3) % 3);
            else _focus = At(0, (row + step + 3) % 3);
        }
        else
        {
            var next = (col + (key == Keys.Right ? 1 : -1) + 3) % 3;
            // The three left actions sit level with the three buttons of the middle column.
            var nextRow = col switch
            {
                2 => next == 0 ? (row >= 2 ? 1 : 0) : Math.Min(row, 2),
                _ => row,
            };
            _focus = At(next, nextRow);
        }
        Invalidate();
    }

    private void RunAction(int idx)
    {
        if (IsDisposed) return;
        if (idx == 0)
        {
            Finish(new StartupChoice(StartupKind.NewPdf));
            return;
        }
        if (idx == 8)
        {
            Finish(new StartupChoice(StartupKind.Mail));
            return;
        }
        if (idx == 9)
        {
            Finish(new StartupChoice(StartupKind.Erp));
            return;
        }
        if (idx == 1)
        {
            Finish(new StartupChoice(StartupKind.New2D));
            return;
        }
        if (idx == 2)
        {
            Finish(new StartupChoice(StartupKind.NewPaint));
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
        var path = PickFile("Open File", OpenFilter);
        if (path == null)
        {
            Invalidate();
            return;
        }
        if (Program.ClassifyPath(path) is { } kind)
        {
            Finish(new StartupChoice(kind, path));
            return;
        }
        Invalidate();
        MessageBox.Show(this, Loc.T("This file type is not supported by BkCad."), "BkCad",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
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
