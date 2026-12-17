// Ported from reference/everything/src/cad/src/ui/dialogs.js linetypesDialog
// (AGPL-3.0-only): load or unload the standard linetypes; a linetype still
// used by a layer, the current setting or an object cannot be unloaded.

using System.Globalization;
using BkCad.Core;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class LinetypesDialog : ShellDialog
{
    private readonly Drawing _d;
    private readonly List<(CheckBox Box, Linetype Lt)> _rows = new();
    private readonly TextBox _lts;

    private LinetypesDialog(Drawing drawing) : base("Linetypes", 460)
    {
        _d = drawing;
        Add(Dlg.Label("Checked linetypes are available in this drawing.", muted: true));

        var s = ChromeStyle.Scale(this);
        var list = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 0) };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var r = 0;
        foreach (var lt in Linetype.Standard)
        {
            var loaded = Drawing.TableKey(_d.Linetypes, lt.Name) != null;
            var c = Dlg.Check(Loc.F("{0}   {1}", lt.Name, Loc.T(lt.Description)), loaded);
            _rows.Add((c, lt));
            list.RowCount = ++r;
            list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            list.Controls.Add(c, 0, r - 1);
        }
        Add(list);

        _lts = Dlg.Input(Num(drawing.Header.Ltscale), 110);
        Add(Dlg.Field("Global linetype scale", _lts, "Applies to the whole drawing; each object can scale its pattern too."));

        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
    }

    public static void Show(IWin32Window owner, Drawing drawing)
    {
        using var dlg = new LinetypesDialog(drawing);
        dlg.ShowDialog(owner);
    }

    private static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    private bool Apply()
    {
        var used = new HashSet<string>(_d.Layers.Values.Select(l => l.Linetype), StringComparer.OrdinalIgnoreCase);
        used.Add(_d.Header.Cltype);
        void Scan(IEnumerable<Entity> list)
        {
            foreach (var e in list) used.Add(e.Linetype);
        }
        Scan(_d.Entities);
        foreach (var b in _d.Blocks.Values) Scan(b.Entities);

        _d.Transaction("Linetypes", () =>
        {
            foreach (var (box, lt) in _rows)
            {
                var key = Drawing.TableKey(_d.Linetypes, lt.Name);
                if (box.Checked && key == null) _d.SetTable(TableKind.Linetypes, lt.Name, lt.Clone());
                if (!box.Checked && key != null && !string.Equals(key, "Continuous", StringComparison.OrdinalIgnoreCase) && !used.Contains(key))
                    _d.SetTable<Linetype>(TableKind.Linetypes, key, null);
            }
            if (double.TryParse(_lts.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                && v > 0 && v != _d.Header.Ltscale)
                _d.UpdateHeader(h => h.Ltscale = v);
        });
        return true;
    }
}
