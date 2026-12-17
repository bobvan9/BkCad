// Paint workspace toolbar (two rows: file/undo/transform actions + zoom on top, tools,
// stroke width and colors below) and its status bar. Custom painted like the title bar.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;
using SkiaSharp;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.Paint;

internal enum PaintTool
{
    Pen,
    Eraser,
    Fill,
    Picker,
    Line,
    Arrow,
    Rect,
    Ellipse,
    Text,
    Highlight,
    Number,
    Mosaic,
    Blur,
    Crop,
}

internal sealed class PaintToolbar : Control
{
    public const float HeightCss = 78;
    private const float Row1Y = 5;
    private const float Row2Y = 43;
    private const float Cell = 28;
    private const float Step = 29;

    private static readonly (PaintTool Tool, string Icon, string Label, string Key)[] Tools =
    {
        (PaintTool.Pen, "pencil", "Brush", "B"),
        (PaintTool.Eraser, "erase", "Eraser", "E"),
        (PaintTool.Fill, "paint-bucket", "Fill", "G"),
        (PaintTool.Picker, "pipette", "Color picker", "I"),
        (PaintTool.Line, "diagonal", "Line", "L"),
        (PaintTool.Arrow, "arrow-up-right", "Arrow", "A"),
        (PaintTool.Rect, "square", "Rectangle", "R"),
        (PaintTool.Ellipse, "ring", "Ellipse", "O"),
        (PaintTool.Text, "type", "Text", "T"),
        (PaintTool.Highlight, "highlighter", "Highlight", "H"),
        (PaintTool.Number, "hash", "Number", "N"),
        (PaintTool.Mosaic, "grid-3x3", "Mosaic", "M"),
        (PaintTool.Blur, "droplet", "Blur", "U"),
        (PaintTool.Crop, "crop", "Crop", "C"),
    };

    private static readonly int[] Widths = { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32 };

    private readonly PaintWorkspace _ws;
    private readonly List<Region> _regions = new();
    private string? _hot;

    private sealed class Region
    {
        public RectangleF Rect;
        public string Tag = "";
        public Action? Click;
        public TipSpec? Tip;
        public bool Disabled;
    }

    public PaintToolbar(PaintWorkspace ws)
    {
        _ws = ws;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        AccessibleName = Loc.T("Paint tools");
    }

    public void RefreshState() => Invalidate();

    private static Color ToGdi(SKColor c) => Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        var theme = ThemeManager.Active;
        var w = Width / s;
        using (var bg = new SolidBrush(theme.BgChrome)) g.FillRectangle(bg, 0, 0, w, HeightCss);
        using (var pen = new Pen(theme.Border)) g.DrawLine(pen, 0, HeightCss - 0.5f, w, HeightCss - 0.5f);
        _regions.Clear();

        var x = 8f;
        var hasDoc = _ws.State != null;

        void RectButton(RectangleF r, string tag, string icon, string label, string? keys, Action click, bool disabled = false)
        {
            if (!disabled && _hot == tag) ChromeStyle.Fill(g, r, 4, theme.BgHover);
            ChromeStyle.Icon(g, icon, new RectangleF(r.X + (r.Width - 17) / 2, r.Y + (r.Height - 17) / 2, 17, 17),
                disabled ? theme.FgFaint : theme.FgMuted);
            _regions.Add(new Region { Rect = r, Tag = tag, Disabled = disabled, Tip = new TipSpec(label, null, keys), Click = click });
        }

        void Sep(float y)
        {
            using var p = new Pen(theme.Border);
            g.DrawLine(p, x + 4, y + 6, x + 4, y + 22);
            x += 9;
        }

        void Button(string tag, string icon, string label, string? keys, Action click, bool disabled = false)
        {
            RectButton(new RectangleF(x, Row1Y, Cell, Cell), tag, icon, label, keys, click, disabled);
            x += Step;
        }

        Button("new", "file-plus", "New picture", "Ctrl+N", () => _ws.NewPicture());
        Button("open", "folder-open", "Open picture...", "Ctrl+O", () => _ws.OpenPicture());
        Button("save", "save", "Save picture", "Ctrl+S", () => _ws.Save(), disabled: !hasDoc);
        Button("save-as", "save-all", "Save picture as...", "Ctrl+Shift+S", () => _ws.SaveAs(), disabled: !hasDoc);
        Sep(Row1Y);
        Button("undo", "undo", "Undo", "Ctrl+Z", () => _ws.Undo(), disabled: !_ws.CanUndo);
        Button("redo", "redo", "Redo", "Ctrl+Y", () => _ws.Redo(), disabled: !_ws.CanRedo);
        Sep(Row1Y);
        Button("rot-ccw", "rotate-ccw", "Rotate left 90°", null, () => _ws.Rotate(-1), disabled: !hasDoc);
        Button("rot-cw", "rotate-cw", "Rotate right 90°", null, () => _ws.Rotate(1), disabled: !hasDoc);
        Button("rot-angle", "rotate", "Rotate by angle...", null, () => _ws.RotateByAngle(), disabled: !hasDoc);
        Button("flip-h", "flip-horizontal", "Flip horizontal", null, () => _ws.Flip(true), disabled: !hasDoc);
        Button("flip-v", "flip-vertical", "Flip vertical", null, () => _ws.Flip(false), disabled: !hasDoc);
        Sep(Row1Y);
        Button("resize", "scale", "Resize picture...", null, () => _ws.ResizePicture(), disabled: !hasDoc);
        Button("merge", "layers", "Merge pictures...", null, () => _ws.MergePictures());
        Button("export", "download", "Export picture...", null, () => _ws.ExportPicture(), disabled: !hasDoc);
        Button("batch", "images", "Batch compress...", null, () => _ws.BatchCompress());

        // Right side: fit, zoom out, percentage, zoom in.
        var pct = string.Format(CultureInfo.InvariantCulture, "{0:0}%", _ws.Canvas.Zoom * 100);
        var pctW = Math.Max(46f, (float)Math.Ceiling(ChromeStyle.Measure(g, pct, ChromeStyle.Ui(11.5f)).Width) + 14);
        var zx = w - 8 - Cell;
        RectButton(new RectangleF(zx, Row1Y, Cell, Cell), "zoom-in", "zoom-in", "Zoom in", "Ctrl++", () => _ws.ZoomIn());
        zx -= pctW;
        var pctRect = new RectangleF(zx, Row1Y, pctW, Cell);
        ChromeStyle.Box(g, pctRect, 4, _hot == "zoom-100" ? theme.BgHover : theme.BgInput, theme.Border);
        ChromeStyle.Text(g, pct, ChromeStyle.Ui(11.5f), theme.Fg, pctRect, StringAlignment.Center, ellipsis: false);
        _regions.Add(new Region { Rect = pctRect, Tag = "zoom-100", Tip = new TipSpec("Actual size", null, "Ctrl+1"), Click = () => _ws.ActualSize() });
        zx -= Step;
        RectButton(new RectangleF(zx, Row1Y, Cell, Cell), "zoom-out", "zoom-out", "Zoom out", "Ctrl+-", () => _ws.ZoomOut());
        zx -= Step;
        RectButton(new RectangleF(zx, Row1Y, Cell, Cell), "fit", "maximize", "Fit to window", "Ctrl+0", () => _ws.FitToWindow());

        // Row 2: tools, stroke options, colors.
        x = 8f;
        void ToolButton((PaintTool Tool, string Icon, string Label, string Key) t)
        {
            var r = new RectangleF(x, Row2Y, Cell, Cell);
            var tag = "tool:" + t.Tool;
            var active = _ws.Tool == t.Tool;
            if (active) ChromeStyle.Fill(g, r, 4, theme.AccentSoft);
            else if (_hot == tag) ChromeStyle.Fill(g, r, 4, theme.BgHover);
            ChromeStyle.Icon(g, t.Icon, new RectangleF(r.X + 5.5f, r.Y + 5.5f, 17, 17), active ? theme.AccentText : theme.FgMuted);
            var tool = t.Tool;
            _regions.Add(new Region { Rect = r, Tag = tag, Tip = new TipSpec(t.Label, null, t.Key), Click = () => _ws.SetTool(tool) });
            x += Step;
        }
        for (var i = 0; i < 4; i++) ToolButton(Tools[i]);
        Sep(Row2Y);
        for (var i = 4; i < Tools.Length; i++) ToolButton(Tools[i]);
        Sep(Row2Y);

        // Fill-shapes toggle (only applies to rectangles and ellipses).
        var shapesTool = _ws.Tool is PaintTool.Rect or PaintTool.Ellipse;
        var fr = new RectangleF(x, Row2Y, Cell, Cell);
        if (shapesTool && _hot == "fill-shapes") ChromeStyle.Fill(g, fr, 4, theme.BgHover);
        var sq = new RectangleF(fr.X + 6, fr.Y + 6, 16, 16);
        if (_ws.FillShapes && shapesTool)
        {
            var solid = ToGdi(_ws.Color);
            using var b = new SolidBrush(Color.FromArgb(shapesTool ? 255 : 110, solid.R, solid.G, solid.B));
            g.FillRectangle(b, sq.X + 1, sq.Y + 1, sq.Width - 2, sq.Height - 2);
        }
        using (var sp = new Pen(shapesTool ? theme.Fg : theme.FgFaint, 1.5f))
            g.DrawRectangle(sp, sq.X, sq.Y, sq.Width, sq.Height);
        _regions.Add(new Region
        {
            Rect = fr, Tag = "fill-shapes", Disabled = !shapesTool,
            Tip = new TipSpec("Fill shapes", "Draw rectangles and ellipses filled with the current color"),
            Click = () => _ws.ToggleFillShapes(),
        });
        x += Step + 4;

        var widthRect = new RectangleF(x, Row2Y, 86, Cell);
        ChromeStyle.Box(g, widthRect, 4, _hot == "width" ? theme.BgHover : theme.BgInput, theme.Border);
        var sampleW = Math.Clamp(_ws.StrokeWidth, 1f, 6f);
        using (var lp = new Pen(theme.Fg, sampleW) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
            g.DrawLine(lp, widthRect.X + 9, widthRect.Y + Cell / 2, widthRect.X + 30, widthRect.Y + Cell / 2);
        ChromeStyle.Text(g, string.Format(CultureInfo.InvariantCulture, "{0:0} px", _ws.StrokeWidth), ChromeStyle.Ui(11.5f), theme.Fg,
            new RectangleF(widthRect.X + 35, widthRect.Y, widthRect.Width - 37, Cell), ellipsis: false);
        _regions.Add(new Region { Rect = widthRect, Tag = "width", Tip = new TipSpec("Stroke width"), Click = ShowWidthMenu });
        x += 86 + 4;
        Sep(Row2Y);

        // Current color and palette.
        var colorRect = new RectangleF(x, Row2Y, Cell, Cell);
        if (_hot == "color") ChromeStyle.Fill(g, colorRect, 4, theme.BgHover);
        var sw = new RectangleF(colorRect.X + 4, colorRect.Y + 4, 20, 20);
        ChromeStyle.Box(g, sw, 3, ToGdi(_ws.Color), theme.BorderStrong);
        _regions.Add(new Region { Rect = colorRect, Tag = "color", Tip = new TipSpec("Current color", "Pick a custom color"), Click = PickCustomColor });
        x += Step + 2;

        for (var i = 0; i < PaintWorkspace.Palette.Length; i++)
        {
            var c = PaintWorkspace.Palette[i];
            var cellR = new RectangleF(x, Row2Y, 20, Cell);
            var tag = "swatch:" + i;
            if (_hot == tag) ChromeStyle.Fill(g, cellR, 4, theme.BgHover);
            var swatch = new RectangleF(cellR.X + 3, Row2Y + 7, 14, 14);
            var active = c.Red == _ws.Color.Red && c.Green == _ws.Color.Green && c.Blue == _ws.Color.Blue && _ws.Color.Alpha == 255;
            ChromeStyle.Box(g, swatch, 2, ToGdi(c), theme.BorderStrong);
            if (active) ChromeStyle.Stroke(g, RectangleF.Inflate(swatch, 2.5f, 2.5f), 4, theme.Accent, 1.5f);
            var color = c;
            _regions.Add(new Region
            {
                Rect = cellR, Tag = tag, Tip = new TipSpec("Color: " + PaintWorkspace.PaletteNames[i]),
                Click = () => _ws.SetColor(color),
            });
            x += 20;
        }
        x += 4;
        RectButton(new RectangleF(x, Row2Y, Cell, Cell), "color-custom", "palette", "More colors...", null, PickCustomColor);
    }

    private void ShowWidthMenu()
    {
        Tooltips.Hide();
        var reg = _regions.FirstOrDefault(r => r.Tag == "width");
        if (reg == null) return;
        var s = ChromeStyle.Scale(this);
        var p = PointToScreen(new Point((int)Math.Round(reg.Rect.Left * s), (int)Math.Round(reg.Rect.Bottom * s)));
        var items = new List<MenuItem>();
        foreach (var width in Widths)
        {
            var w = width;
            items.Add(new MenuItem
            {
                Label = string.Format(CultureInfo.InvariantCulture, "{0} px", w),
                Radio = true,
                Checked = Math.Abs(_ws.StrokeWidth - w) < 0.01f,
                Action = () => _ws.SetStrokeWidth(w),
            });
        }
        MenuPopup.ShowMenu(FindForm()!, items, new Rectangle(p.X, p.Y, (int)Math.Round(reg.Rect.Width * s), 0));
    }

    private void PickCustomColor()
    {
        Tooltips.Hide();
        var c = _ws.Color;
        using var dlg = new ColorDialog { Color = Color.FromArgb(255, c.Red, c.Green, c.Blue), FullOpen = true };
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
            _ws.SetColor(new SKColor(dlg.Color.R, dlg.Color.G, dlg.Color.B, 255));
    }

    private string? Hit(PointF p)
    {
        for (var i = _regions.Count - 1; i >= 0; i--)
            if (!_regions[i].Disabled && _regions[i].Rect.Contains(p)) return _regions[i].Tag;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var tag = Hit(new PointF(e.X / s, e.Y / s));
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
        if (_hot != null)
        {
            _hot = null;
            Invalidate();
        }
        Tooltips.Hide();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var region = _regions.LastOrDefault(r => !r.Disabled && r.Rect.Contains(p));
        if (region == null) return;
        Tooltips.Hide();
        region.Click?.Invoke();
    }
}

internal sealed class PaintStatusBar : Control
{
    public const float HeightCss = 26;
    private readonly PaintWorkspace _ws;

    public PaintStatusBar(PaintWorkspace ws)
    {
        _ws = ws;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
    }

    public void RefreshState() => Invalidate();

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        var theme = ThemeManager.Active;
        var w = Width / s;
        using (var bg = new SolidBrush(theme.BgChrome)) g.FillRectangle(bg, 0, 0, w, HeightCss);
        using (var pen = new Pen(theme.Border)) g.DrawLine(pen, 0, 0.5f, w, 0.5f);
        var state = _ws.State;
        if (state == null) return;
        var font = ChromeStyle.Ui(11.5f);
        var sizeText = Loc.F("{0} × {1} px", state.Width, state.Height);
        var zoomText = Loc.F("Zoom {0}", string.Format(CultureInfo.InvariantCulture, "{0:0}%", _ws.Canvas.Zoom * 100));
        var x = 10f;
        var w1 = ChromeStyle.Measure(g, sizeText, font).Width;
        ChromeStyle.Text(g, sizeText, font, theme.FgMuted, new RectangleF(x, 0, w1 + 2, HeightCss), StringAlignment.Near, ellipsis: false);
        x += w1 + 18;
        var w2 = ChromeStyle.Measure(g, zoomText, font).Width;
        ChromeStyle.Text(g, zoomText, font, theme.FgMuted, new RectangleF(x, 0, w2 + 2, HeightCss), StringAlignment.Near, ellipsis: false);
        var pointer = _ws.PointerText;
        if (pointer.Length > 0)
            ChromeStyle.Text(g, pointer, font, theme.FgMuted, new RectangleF(w - 240, 0, 230, HeightCss), StringAlignment.Far, ellipsis: false);
    }
}
