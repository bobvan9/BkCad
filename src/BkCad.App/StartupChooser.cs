// Launch chooser: shown before the main window. The Open button leads on the
// left; the three New buttons and the accessory tools (screenshot, screen
// translate, notepad, calculator) sit in two vertical columns on the right.

using BkCad.App.Chrome;
using BkCad.Editor;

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
}

internal sealed record StartupChoice(StartupKind Kind, string? Path = null);

internal sealed class StartupChooserForm : Form
{
    private const float CssW = 680f;
    private const float CssH = 380f;

    private const string OpenFilter =
        "Supported files (*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|" +
        "PDF documents (*.pdf)|*.pdf|" +
        "Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|" +
        "3D parts and models (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|" +
        "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|" +
        "All files (*.*)|*.*";

    private readonly record struct Layout(RectangleF NewPdf, RectangleF New2D, RectangleF NewPaint, RectangleF Open,
        RectangleF Screenshot, RectangleF ScreenTranslate, RectangleF Notepad, RectangleF Calculator);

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
        var newPdf = new RectangleF(newX, top, newW, newH);
        var new2D = new RectangleF(newX, top + newH + newGap, newW, newH);
        var newPaint = new RectangleF(newX, top + (newH + newGap) * 2, newW, newH);
        var stackH = newH * 3 + newGap * 2;
        var toolsY = top + (stackH - (toolH * 4 + toolGap * 3)) / 2f;
        var shot = new RectangleF(toolsX, toolsY, toolW, toolH);
        var translate = new RectangleF(toolsX, toolsY + toolH + toolGap, toolW, toolH);
        var notepad = new RectangleF(toolsX, toolsY + (toolH + toolGap) * 2, toolW, toolH);
        var calculator = new RectangleF(toolsX, toolsY + (toolH + toolGap) * 3, toolW, toolH);
        // Left: the main Open action, larger and centred on the stacked columns.
        const float openH = 96f;
        var open = new RectangleF(x, top + (stackH - openH) / 2f, newX - colGap - x, openH);
        return new Layout(newPdf, new2D, newPaint, open, shot, translate, notepad, calculator);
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
        using (var bg = new SolidBrush(theme.BgApp)) g.FillRectangle(bg, 0, 0, w, h);
        var layout = BuildLayout(w);
        var contentX = layout.Open.X;
        var contentW = layout.Calculator.Right - contentX;

        var logo = new RectangleF(contentX, 24, 30, 30);
        if (!AppIcon.Draw(g, logo))
        {
            ChromeStyle.Fill(g, logo, 7, theme.AccentStrong);
            ChromeStyle.Icon(g, "logo", new RectangleF(logo.X + 5, logo.Y + 5, 20, 20), Color.White);
        }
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
        PaintButton(g, theme, layout.NewPdf, "New PDF", "file-plus", false, 0);
        PaintButton(g, theme, layout.New2D, "New DWG", "file-plus", false, 1);
        PaintButton(g, theme, layout.NewPaint, "New picture", "images", false, 2);
        PaintToolButton(g, theme, layout.Screenshot, "Screenshot", "screenshot", 4);
        PaintToolButton(g, theme, layout.ScreenTranslate, "Screen translate", "languages", 5);
        PaintToolButton(g, theme, layout.Notepad, "Notepad", "file-text", 6);
        PaintToolButton(g, theme, layout.Calculator, "Calculator", "calculator", 7);

        ChromeStyle.Text(g, Loc.F("Version {0}", AppInfo.VersionText), ChromeStyle.Ui(11.5f), theme.FgMuted,
            new RectangleF(contentX, h - 30, contentW, 16), StringAlignment.Far);
    }

    private void PaintButton(UiGraphics g, UiTheme theme, RectangleF box, string label, string icon, bool primary, int idx)
    {
        var hot = _hover == idx;
        var down = _pressed == idx;
        var large = box.Height >= 80f;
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
        ChromeStyle.Box(g, box, large ? 8 : 6, fill, border);
        var font = ChromeStyle.Ui(large ? 17f : 13f, bold: true);
        var tw = ChromeStyle.Measure(g, label, font).Width;
        var iconW = large ? 24f : 16f;
        var gap = large ? 10f : 7f;
        var total = iconW + gap + tw;
        var x = box.X + (box.Width - total) / 2f;
        ChromeStyle.Icon(g, icon, new RectangleF(x, box.Y + (box.Height - iconW) / 2f, iconW, iconW), fg);
        ChromeStyle.Text(g, label, font, fg, new RectangleF(x + iconW + gap, box.Y, tw + 2f, box.Height));
        if (_keyboardFocus && _focus == idx)
            ChromeStyle.Stroke(g, RectangleF.Inflate(box, 2, 2), large ? 10 : 8, theme.Focus, 2);
    }

    private void PaintToolButton(UiGraphics g, UiTheme theme, RectangleF box, string label, string icon, int idx)
    {
        var hot = _hover == idx;
        var down = _pressed == idx;
        var fill = down ? theme.BgActive : hot ? theme.BgHover : theme.BgInput;
        var border = hot || down ? theme.BorderStrong : theme.Border;
        ChromeStyle.Box(g, box, 6, fill, border);
        var font = ChromeStyle.Ui(12, bold: true);
        var tw = ChromeStyle.Measure(g, label, font).Width;
        const float iconW = 14f, gap = 6f;
        var total = iconW + gap + tw;
        var x = box.X + (box.Width - total) / 2f;
        ChromeStyle.Icon(g, icon, new RectangleF(x, box.Y + (box.Height - iconW) / 2f, iconW, iconW), theme.Fg);
        ChromeStyle.Text(g, label, font, theme.Fg, new RectangleF(x + iconW + gap, box.Y, tw + 2f, box.Height));
        if (_keyboardFocus && _focus == idx)
            ChromeStyle.Stroke(g, RectangleF.Inflate(box, 2, 2), 8, theme.Focus, 2);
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

    // Visual order for Tab: Open first, then the New column, then the tools.
    private static readonly int[] VisualOrder = { 3, 0, 1, 2, 4, 5, 6, 7 };

    private static int ColumnOf(int idx) => idx switch { 3 => 0, <= 2 => 1, _ => 2 };
    private static int RowOf(int idx) => idx switch { 3 => 1, <= 2 => idx, _ => idx - 4 };
    private static int At(int col, int row) => col switch { 0 => 3, 1 => row, _ => 4 + row };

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
        }
        else
        {
            var next = (col + (key == Keys.Right ? 1 : -1) + 3) % 3;
            // The Open button on the left lines up with the middle row of the stacks.
            var nextRow = next switch { 0 => 1, 1 => Math.Min(row, 2), _ => col == 0 ? 1 : row };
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
