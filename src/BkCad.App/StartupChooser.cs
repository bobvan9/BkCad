// Launch chooser: shown before the main window so the user picks the PDF
// editor, 2D drafting (new or existing drawing) or the 3D viewer (open a part
// or model file).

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
}

internal sealed record StartupChoice(StartupKind Kind, string? Path = null);

internal sealed class StartupChooserForm : Form
{
    private const float CssW = 1128f;
    private const float CssH = 432f;

    private const string DrawingFilter =
        "Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg|BkCad drawing (*.cad)|*.cad|All files (*.*)|*.*";

    private const string ModelFilter =
        "Parts and models|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|All files (*.*)|*.*";

    private const string PdfFilter =
        "PDF documents (*.pdf)|*.pdf|Pictures (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|All files (*.*)|*.*";

    private readonly record struct Layout(
        RectangleF CardPdf, RectangleF Card2D, RectangleF Card3D,
        RectangleF New2D, RectangleF Open2D, RectangleF NewPdf, RectangleF OpenPdf, RectangleF Open3D);

    private int _hover = -1;
    private int _pressed = -1;
    private int _focus = 2;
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
        AccessibleName = Loc.T("Choose a workspace");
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
        var s = DeviceDpi / 96f;
        var size = new Size((int)Math.Round(CssW * s), (int)Math.Round(CssH * s));
        if (ClientSize != size) ClientSize = size;
    }

    private static Layout BuildLayout(float w, float h)
    {
        var contentW = Math.Min(1080f, Math.Max(320f, w - 48f));
        var x = (w - contentW) / 2f;
        const float gap = 20f;
        var cardW = (contentW - gap * 2) / 3f;
        const float cardH = 252f;
        var top = Math.Max(146f, (h - cardH) / 2f + 16f);
        var cP = new RectangleF(x, top, cardW, cardH);
        var c2 = new RectangleF(x + cardW + gap, top, cardW, cardH);
        var c3 = new RectangleF(x + (cardW + gap) * 2, top, cardW, cardH);
        const float innerX = 22f;
        var innerW = cardW - innerX * 2;
        const float btnH = 38f;
        var btnY = top + cardH - 24f - btnH;
        var btn2W = (innerW - 10f) / 2f;
        var new2 = new RectangleF(c2.X + innerX, btnY, btn2W, btnH);
        var open2 = new RectangleF(c2.X + innerX + btn2W + 10f, btnY, btn2W, btnH);
        var newPdf = new RectangleF(cP.X + innerX, btnY, btn2W, btnH);
        var openPdf = new RectangleF(cP.X + innerX + btn2W + 10f, btnY, btn2W, btnH);
        var open3 = new RectangleF(c3.X + innerX, btnY, innerW, btnH);
        return new Layout(cP, c2, c3, new2, open2, newPdf, openPdf, open3);
    }

    private Layout LayoutNow()
    {
        var s = ChromeStyle.Scale(this);
        return BuildLayout(ClientSize.Width / s, ClientSize.Height / s);
    }

    private int HitIndex(PointF p)
    {
        var layout = LayoutNow();
        if (layout.NewPdf.Contains(p)) return 0;
        if (layout.OpenPdf.Contains(p)) return 1;
        if (layout.New2D.Contains(p)) return 2;
        if (layout.Open2D.Contains(p)) return 3;
        if (layout.Open3D.Contains(p)) return 4;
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
        var layout = BuildLayout(w, h);
        var contentX = layout.CardPdf.X;

        var logo = new RectangleF(contentX, 28, 30, 30);
        if (!AppIcon.Draw(g, logo))
        {
            ChromeStyle.Fill(g, logo, 7, theme.AccentStrong);
            ChromeStyle.Icon(g, "logo", new RectangleF(logo.X + 5, logo.Y + 5, 20, 20), Color.White);
        }
        ChromeStyle.Text(g, "BkCad", ChromeStyle.Ui(20, bold: true), theme.Fg, new RectangleF(logo.X + 40, 28, 240, 30));

        ChromeStyle.Text(g, "Choose a workspace", ChromeStyle.Ui(21, bold: true), theme.Fg,
            new RectangleF(contentX, 82, w - contentX * 2, 30));

        PaintCard(g, theme, layout.CardPdf, "file-text", "PDF Editor",
            "Open, annotate, fill and organize PDF files on this device.");
        PaintCard(g, theme, layout.Card2D, "ruler", "2D Drawing",
            "Create a new drawing or open an existing 2D drawing.");
        PaintCard(g, theme, layout.Card3D, "3d:part", "3D Viewer",
            "Open a 3D part or model file.");

        PaintButton(g, theme, layout.NewPdf, "New", "file-plus", true, 0);
        PaintButton(g, theme, layout.OpenPdf, "Open File", "folder-open", false, 1);
        PaintButton(g, theme, layout.New2D, "New", "file-plus", true, 2);
        PaintButton(g, theme, layout.Open2D, "Open File", "folder-open", false, 3);
        PaintButton(g, theme, layout.Open3D, "Open File", "folder-open", true, 4);

        ChromeStyle.Text(g, Loc.F("Version {0}", AppInfo.VersionText), ChromeStyle.Ui(11.5f), theme.FgMuted,
            new RectangleF(contentX, h - 30, w - contentX * 2, 16), StringAlignment.Far);
    }

    private static void PaintCard(Graphics g, UiTheme theme, RectangleF card, string icon, string title, string desc)
    {
        ChromeStyle.Box(g, card, 10, theme.BgPanel, theme.Border);
        var iconBox = new RectangleF(card.X + 22, card.Y + 20, 46, 46);
        ChromeStyle.Fill(g, iconBox, 10, theme.AccentSoft);
        ChromeStyle.Icon(g, icon, new RectangleF(iconBox.X + 11, iconBox.Y + 11, 24, 24), theme.AccentText);
        var innerW = card.Width - 44;
        ChromeStyle.Text(g, title, ChromeStyle.Ui(18, bold: true), theme.Fg,
            new RectangleF(card.X + 22, card.Y + 76, innerW, 28));
        ChromeStyle.Text(g, desc, ChromeStyle.Ui(12.5f), theme.FgMuted,
            new RectangleF(card.X + 22, card.Y + 110, innerW, 40), StringAlignment.Near, wrap: true, ellipsis: false);
        using var pen = new Pen(theme.Border);
        g.DrawLine(pen, card.X + 22, card.Y + 170, card.Right - 22, card.Y + 170);
    }

    private void PaintButton(Graphics g, UiTheme theme, RectangleF box, string label, string icon, bool primary, int idx)
    {
        var hot = _hover == idx;
        var down = _pressed == idx;
        Color fill, border, fg;
        if (primary)
        {
            fill = down ? theme.AccentStrong : hot ? theme.AccentStrong : theme.Accent;
            border = theme.Accent;
            fg = theme.AccentFg;
        }
        else
        {
            fill = down ? theme.BgActive : hot ? theme.BgHover : theme.BgInput;
            border = hot || down ? theme.BorderStrong : theme.Border;
            fg = theme.Fg;
        }
        ChromeStyle.Box(g, box, 6, fill, border);
        var font = ChromeStyle.Ui(13, bold: true);
        var tw = ChromeStyle.Measure(g, label, font).Width;
        const float iconW = 16f, gap = 7f;
        var total = iconW + gap + tw;
        var x = box.X + (box.Width - total) / 2f;
        ChromeStyle.Icon(g, icon, new RectangleF(x, box.Y + (box.Height - iconW) / 2f, iconW, iconW), fg);
        ChromeStyle.Text(g, label, font, fg, new RectangleF(x + iconW + gap, box.Y, tw + 2f, box.Height));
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
        if (key is Keys.Right or Keys.Down)
        {
            MoveFocus(1);
            return true;
        }
        if (key is Keys.Left or Keys.Up)
        {
            MoveFocus(-1);
            return true;
        }
        if (key is Keys.Enter or Keys.Space)
        {
            RunAction(_focus);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void MoveFocus(int dir)
    {
        _keyboardFocus = true;
        _focus = ((_focus + dir) % 5 + 5) % 5;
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
        if (idx == 2)
        {
            Finish(new StartupChoice(StartupKind.New2D));
            return;
        }
        _hover = -1;
        Cursor = Cursors.Default;
        if (idx == 1)
        {
            var path = PickFile("Open PDF", PdfFilter);
            if (path != null) Finish(new StartupChoice(StartupKind.OpenPdf, path));
            else Invalidate();
            return;
        }
        if (idx == 3)
        {
            var path = PickFile("Open drawing", DrawingFilter);
            if (path != null) Finish(new StartupChoice(StartupKind.Open2D, path));
            else Invalidate();
            return;
        }
        if (idx == 4)
        {
            var path = PickFile("Open 3D file", ModelFilter);
            if (path != null) Finish(new StartupChoice(StartupKind.Open3D, path));
            else Invalidate();
        }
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
