// Ported from reference/everything/src/cad/src/ui/dialogs.js draftingDialog
// (AGPL-3.0-only): object snaps, snap and grid, polar tracking and dynamic
// input, applied through the shell's setting keys.

using System.Globalization;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class DraftingDialog : ShellDialog
{
    private readonly EditorSettings _s;
    private readonly Action<string, object> _set;
    private readonly List<(CheckBox Box, string Id)> _osnapBoxes = new();
    private readonly CheckBox _osOn, _otOn, _snapOn, _gridOn, _polarOn, _orthoOn, _dynOn;
    private readonly TextBox _snapSp, _gridSp, _pickbox, _aperture;
    private readonly ComboBox _inc;

    private DraftingDialog(EditorSettings s, Action<string, object> set) : base("Drafting settings", 480)
    {
        _s = s;
        _set = set;

        // Object snap
        _osOn = Dlg.Check("Object snap on (F3)", s.Osnap);
        _otOn = Dlg.Check("Object snap tracking on (F11)", s.Otrack);
        var onRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top };
        onRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        onRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        onRow.Controls.Add(_osOn, 0, 0);
        onRow.Controls.Add(_otOn, 1, 0);
        var grid = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top };
        for (var i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        var r = 0;
        foreach (var m in ObjectSnap.Modes)
        {
            var c = Dlg.Check(m.Label, s.OsnapModes.Contains(m.Id));
            _osnapBoxes.Add((c, m.Id));
            grid.Controls.Add(c, r % 3, r / 3);
            r++;
        }
        grid.RowCount = (r + 2) / 3;
        var allRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0, 6, 0, 0) };
        var selectAll = Dlg.SmallButton("Select all");
        selectAll.Click += (_, _) => _osnapBoxes.ForEach(x => x.Box.Checked = true);
        var clearAll = Dlg.SmallButton("Clear all");
        clearAll.Click += (_, _) => _osnapBoxes.ForEach(x => x.Box.Checked = false);
        allRow.Controls.Add(selectAll);
        allRow.Controls.Add(clearAll);
        var pageSnap = Dlg.Section("", onRow, grid, allRow);
        pageSnap.Margin = new Padding(0);

        // Snap and grid
        _snapOn = Dlg.Check("Snap on (F9)", s.Snap);
        _snapSp = Dlg.Input(Num(s.SnapSpacing), 110);
        _gridOn = Dlg.Check("Grid on (F7)", s.Grid);
        _gridSp = Dlg.Input(Num(s.GridSpacing), 110);
        var snapBox = Dlg.Section("Snap", _snapOn, Dlg.Field("Spacing", _snapSp));
        var gridBox = Dlg.Section("Grid", _gridOn, Dlg.Field("Spacing", _gridSp));
        var pairRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top };
        pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        snapBox.Dock = DockStyle.Top;
        gridBox.Dock = DockStyle.Top;
        pairRow.Controls.Add(snapBox, 0, 0);
        pairRow.Controls.Add(gridBox, 1, 0);
        var pageGrid = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
        pageGrid.Controls.Add(pairRow, 0, 0);

        // Polar tracking
        _polarOn = Dlg.Check("Polar tracking on (F10)", s.Polar);
        _inc = Dlg.Combo(new double[] { 90, 45, 30, 22.5, 18, 15, 10, 5 }
            .Select(a => new ComboOption(a, a.ToString(CultureInfo.InvariantCulture))), s.PolarInc, 110);
        _orthoOn = Dlg.Check("Ortho mode (F8)", s.Ortho);
        var pagePolar = Dlg.Section("",
            _polarOn,
            Dlg.Field("Increment angle (degrees)", _inc),
            _orthoOn);
        pagePolar.Margin = new Padding(0);

        // Dynamic input
        _dynOn = Dlg.Check("Dynamic input (F12)", s.Dyn);
        _pickbox = Dlg.Input(Num(s.Pickbox), 90);
        _aperture = Dlg.Input(Num(s.Aperture), 90);
        var dynRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top };
        dynRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        dynRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        dynRow.Controls.Add(Dlg.Field("Pickbox size (px)", _pickbox), 0, 0);
        dynRow.Controls.Add(Dlg.Field("Snap aperture (px)", _aperture), 1, 0);
        var pageDyn = Dlg.Section("", _dynOn, dynRow);
        pageDyn.Margin = new Padding(0);

        var tabs = new TabStrip();
        tabs.AddTab("Object snap", pageSnap);
        tabs.AddTab("Snap and grid", pageGrid);
        tabs.AddTab("Polar tracking", pagePolar);
        tabs.AddTab("Dynamic input", pageDyn);
        Add(tabs);

        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
    }

    public static void Show(IWin32Window owner, EditorSettings settings, Action<string, object> setSetting)
    {
        using var dlg = new DraftingDialog(settings, setSetting);
        dlg.ShowDialog(owner);
    }

    private static string Num(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    private static double Spacing(TextBox box, double current) =>
        double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && double.IsFinite(v)
            ? v
            : current;

    private bool Apply()
    {
        _set("osnapModes", _osnapBoxes.Where(x => x.Box.Checked).Select(x => x.Id).ToList());
        _set("osnap", _osOn.Checked);
        _set("otrack", _otOn.Checked);
        _set("snap", _snapOn.Checked);
        _set("snapSpacing", Spacing(_snapSp, _s.SnapSpacing));
        _set("grid", _gridOn.Checked);
        _set("gridSpacing", Spacing(_gridSp, _s.GridSpacing));
        _set("polar", _polarOn.Checked);
        _set("polarInc", Dlg.SelectedValue<double>(_inc));
        // Ortho and polar cannot both be on; polar wins.
        _set("ortho", _orthoOn.Checked && !_polarOn.Checked);
        _set("dyn", _dynOn.Checked);
        _set("pickbox", Math.Max(2, Math.Min(20, Number(_pickbox.Text, 5))));
        _set("aperture", Math.Max(4, Math.Min(40, Number(_aperture.Text, 10))));
        return true;
    }

    private static double Number(string text, double fallback) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v != 0
            ? v
            : fallback;
}
