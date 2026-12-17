// Ported from reference/everything/src/cad/src/ui/dialogs.js exportDialog
// (AGPL-3.0-only): format choice (PDF/SVG/PNG/DWG/DXF) with only the options
// the chosen format uses; DWG and DXF hand off to the drawing exporters.

using BkCad.Editor;

namespace BkCad.App.Chrome;

/// <summary>The export dialog's result.</summary>
internal sealed record ExportChoice(string Kind, string AreaMode, double PngWidth, bool Monochrome,
    bool Lineweights, string? Background);

internal sealed class ExportDialog : ShellDialog
{
    private readonly RadioList _fmt;
    private readonly ComboBox _areaSel;
    private readonly TextBox _width;
    private readonly ComboBox _bg;
    private readonly TableLayoutPanel _areaField;
    private readonly TableLayoutPanel _widthField;
    private readonly TableLayoutPanel _bgField;
    private readonly TableLayoutPanel _row;
    private readonly CheckBox _mono;
    private readonly CheckBox _lw;
    private ExportChoice? _choice;

    private static readonly (string Value, string Label, string? Desc)[] Formats =
    [
        ("pdf", "PDF", "Vector document at a paper size"),
        ("svg", "SVG", "Vector image for the web and illustration tools"),
        ("png", "PNG", "Raster image"),
        ("dwg", "DWG", "AutoCAD drawing for other CAD programs"),
        ("dxf", "DXF", "Drawing exchange file for other CAD programs"),
    ];

    private ExportDialog() : base("Export", 480)
    {
        var s = ChromeStyle.Scale(this);
        _fmt = new RadioList("pdf", Formats);
        Add(Dlg.Section("Format", _fmt));

        _areaSel = Dlg.Combo([new("extents", "Drawing extents"), new("display", "Current view")], "extents");
        _width = Dlg.Input("2400");
        _bg = Dlg.Combo([new("white", "White"), new("transparent", "Transparent"), new("dark", "Dark")], "white");
        _mono = Dlg.Check("Black and white", false);
        _lw = Dlg.Check("Plot lineweights", true);

        _areaField = Dlg.Field("Area", _areaSel);
        _widthField = Dlg.Field("PNG width (pixels)", _width);
        _bgField = Dlg.Field("Background", _bg);
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.Controls.Add(_widthField, 0, 0);
        row.Controls.Add(_bgField, 1, 0);
        _row = row;

        Add(_areaField);
        Add(row);
        Add(_mono);
        Add(_lw);

        // Show only the options the chosen format uses.
        _fmt.Changed += Sync;
        _bg.SelectedIndexChanged += (_, _) => Sync();
        _areaSel.SelectedIndexChanged += (_, _) => Sync();
        Sync();

        Action("Cancel", primary: false);
        Action("Export", primary: true, () =>
        {
            _choice = new ExportChoice(_fmt.Value,
                Dlg.SelectedValue<string>(_areaSel) ?? "extents",
                double.TryParse(_width.Text.Trim(), out var w) ? w : 2400,
                _mono.Checked, _lw.Checked,
                Dlg.SelectedValue<string>(_bg) switch
                {
                    "white" => "#ffffff",
                    "dark" => "#1f242c",
                    _ => "transparent",
                });
            return true;
        });
    }

    private void Sync()
    {
        var k = _fmt.Value;
        var image = k is "pdf" or "svg" or "png";
        _areaField.Visible = _mono.Visible = _lw.Visible = image;
        _widthField.Visible = k == "png";
        _bgField.Visible = k is "svg" or "png";
        _row.Visible = _widthField.Visible || _bgField.Visible;
    }

    public static ExportChoice? Show(IWin32Window owner)
    {
        using var dlg = new ExportDialog();
        dlg.ShowDialog(owner);
        return dlg._choice;
    }
}

/// <summary>A vertical group of radios with a bold label and a muted description each.</summary>
internal sealed class RadioList : TableLayoutPanel
{
    private readonly List<RadioButton> _radios = new();

    public event Action? Changed;

    public string Value => _radios.FirstOrDefault(r => r.Checked)?.Tag as string ?? "";

    public RadioList(string selected, IEnumerable<(string Value, string Label, string? Desc)> options)
    {
        ColumnCount = 1;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Margin = new Padding(0);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var row = 0;
        foreach (var (value, label, desc) in options)
        {
            var radio = Dlg.Radio("", value == selected);
            radio.Tag = value;
            radio.Margin = new Padding(0, 4, 4, 0);
            var text = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Margin = new Padding(0),
            };
            text.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var strong = Dlg.Label(label, bold: true);
            strong.Margin = new Padding(0, 0, 0, 0);
            text.RowCount = 1;
            text.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            text.Controls.Add(strong, 0, 0);
            if (desc != null)
            {
                var small = Dlg.Label(desc, muted: true);
                small.Margin = new Padding(0, 0, 0, 0);
                text.RowCount++;
                text.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                text.Controls.Add(small, 0, 1);
            }
            var line = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 2),
            };
            line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            line.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            line.Controls.Add(radio, 0, 0);
            line.Controls.Add(text, 1, 0);
            line.Cursor = Cursors.Hand;
            line.Click += (_, _) => radio.Checked = true;
            text.Click += (_, _) => radio.Checked = true;
            foreach (Control c in text.Controls) c.Click += (_, _) => radio.Checked = true;
            RowCount = ++row;
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(line, 0, row - 1);
            _radios.Add(radio);
            radio.CheckedChanged += (_, _) =>
            {
                if (radio.Checked) Changed?.Invoke();
            };
        }
    }
}
