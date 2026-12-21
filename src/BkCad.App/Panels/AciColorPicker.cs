// Ported from reference/everything/src/cad/src/ui/dialogs.js colorDialog
// (AGPL-3.0-only).
//
// The indexed-color picker: the 24-hue main grid, the nine base colors, the
// six grays, and (when allowed) ByLayer/ByBlock. True-color entry is not
// ported yet; the palette returns an ACI index or one of the "by" codes.

using BkCad.App.Chrome;
using BkCad.Core;
using BkCad.Editor;

namespace BkCad.App.Panels;

public sealed class AciColorPicker : Form
{
    private readonly bool _allowBy;
    private readonly List<(Button Btn, int Index)> _swatches = new();
    private readonly Label _preview = new();
    private readonly List<Button> _byButtons = new();
    private int? _selected;
    private Button? _ok;

    /// <summary>ByLayer; also the "no selection yet" opening state is separate.</summary>
    public const int ColorByLayer = 256;
    public const int ColorByBlock = 0;

    private AciColorPicker(int? initial, bool allowBy)
    {
        _allowBy = allowBy;
        _selected = initial is >= 1 and <= 255 ? initial : null;
        Text = Loc.T("Select color");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(560, 452);
        AutoScaleMode = AutoScaleMode.Dpi;

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(12, 10, 12, 4),
        };
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        body.Controls.Add(new Label { Text = Loc.T("Index colors"), AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 0, 0);

        var grid = new TableLayoutPanel
        {
            ColumnCount = 24,
            RowCount = 10,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 6, 0, 2),
        };
        for (var hue = 0; hue < 24; hue++)
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22));
        for (var row = 0; row < 10; row++)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            for (var hue = 0; hue < 24; hue++)
                grid.Controls.Add(Swatch(10 + hue * 10 + row), hue, row);
        }
        body.Controls.Add(grid, 0, 1);

        var extras = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 4, 0, 0) };
        foreach (var i in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 })
            extras.Controls.Add(Swatch(i));
        extras.Controls.Add(new Label { Width = 12, Height = 22, Text = "" });
        foreach (var i in new[] { 250, 251, 252, 253, 254, 255 })
            extras.Controls.Add(Swatch(i));
        if (allowBy)
        {
            extras.Controls.Add(new Label { Width = 12, Height = 22, Text = "" });
            _byButtons.Add(ByButton("ByLayer", ColorByLayer));
            _byButtons.Add(ByButton("ByBlock", ColorByBlock));
        }
        body.Controls.Add(extras, 0, 2);

        var foot = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var swatch = new Panel { Size = new Size(30, 22), BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 4, 6, 0) };
        _preview.AutoSize = true;
        _preview.Margin = new Padding(0, 6, 8, 0);
        foot.Controls.Add(swatch, 0, 0);
        foot.Controls.Add(_preview, 1, 0);
        body.Controls.Add(foot, 0, 4);
        swatch.Paint += (_, e) => PaintPreview(swatch, e.Graphics);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(12, 6, 12, 10),
        };
        var cancel = new Button { Text = Loc.T("Cancel"), DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(84, 28) };
        _ok = new Button { Text = Loc.T("OK"), AutoSize = true, MinimumSize = new Size(84, 28), DialogResult = DialogResult.OK };
        _ok.Click += (_, _) => { if (_selected is null) DialogResult = DialogResult.None; };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_ok);
        Controls.Add(body);
        Controls.Add(buttons);
        AcceptButton = _ok;
        CancelButton = cancel;
        UpdatePreview();
    }

    public int? Result => _selected;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    public static int? Pick(IWin32Window? owner, int? initial, bool allowBy = true)
    {
        using var dlg = new AciColorPicker(initial, allowBy);
        return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.Result : null;
    }

    private Button Swatch(int index)
    {
        var rgb = Colors.Palette[index];
        var b = new Button
        {
            BackColor = Color.FromArgb(rgb.R, rgb.G, rgb.B),
            FlatStyle = FlatStyle.Flat,
            Size = new Size(22, 22),
            Margin = new Padding(0),
            TabStop = true,
        };
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
        b.Click += (_, _) => { _selected = index; UpdatePreview(); };
        b.DoubleClick += (_, _) => { _selected = index; DialogResult = DialogResult.OK; };
        b.Paint += (_, e) =>
        {
            if (_selected != index) return;
            using var pen = new Pen(Color.Black, 2);
            e.Graphics.DrawRectangle(pen, 1, 1, b.Width - 3, b.Height - 3);
            using var inner = new Pen(Color.White, 1);
            e.Graphics.DrawRectangle(inner, 3, 3, b.Width - 7, b.Height - 7);
        };
        _swatches.Add((b, index));
        return b;
    }

    private Button ByButton(string label, int index)
    {
        var b = new Button { Text = Loc.T(label), Tag = index, AutoSize = true, MinimumSize = new Size(72, 22), Margin = new Padding(0, 0, 6, 0) };
        b.Click += (_, _) => { _selected = index; UpdatePreview(); };
        return b;
    }

    private void UpdatePreview()
    {
        foreach (var (btn, index) in _swatches) btn.Invalidate();
        foreach (var b in _byButtons)
            b.FlatAppearance.BorderSize = (int?)b.Tag == _selected ? 2 : 1;
        _preview.Text = _selected is { } v
            ? v is ColorByLayer or ColorByBlock ? Loc.T(v == ColorByLayer ? "ByLayer" : "ByBlock") : Loc.T(Colors.ColorLabel(v))
            : Loc.T("No change");
        _preview.Invalidate();
        if (_ok != null) _ok.Enabled = _selected != null;
    }

    private void PaintPreview(Control box, UiGraphics g)
    {
        var rect = box.ClientRectangle;
        var bg = _selected switch
        {
            ColorByLayer => Color.FromArgb(70, 70, 70),
            ColorByBlock => Color.FromArgb(140, 140, 140),
            { } i => Color.FromArgb(Colors.Palette[i].R, Colors.Palette[i].G, Colors.Palette[i].B),
            null => SystemColors.Window,
        };
        using var brush = new SolidBrush(bg);
        g.FillRectangle(brush, rect);
    }
}
