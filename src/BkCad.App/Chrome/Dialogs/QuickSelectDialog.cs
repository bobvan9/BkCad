// Ported from reference/everything/src/cad/src/ui/dialogs.js quickSelectDialog
// (AGPL-3.0-only): build a selection from object type, one property, an
// operator and a value; locked layers stay untouched.

using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Panels;
using EditorSession = BkCad.Editor.Editor;

namespace BkCad.App.Chrome;

internal sealed class QuickSelectDialog : ShellDialog
{
    private readonly EditorSession _ed;
    private readonly Action<string> _log;
    private readonly ComboBox _type;
    private readonly ComboBox _prop;
    private readonly ComboBox _op;
    private readonly TableLayoutPanel _valueHost;
    private readonly CheckBox _add;
    private ComboBox? _value;

    private QuickSelectDialog(EditorSession ed, Action<string> log) : base("Quick select", 420)
    {
        _ed = ed;
        _log = log;
        var d = ed.Drawing!;

        var types = d.Entities.Select(e => e.Type).Distinct().OrderBy(t => t.ToString(), StringComparer.Ordinal).ToList();
        _type = Dlg.Combo(
            new[] { new ComboOption((object)"*", "All object types") }
                .Concat(types.Select(t => new ComboOption(t, PropertySpecs.TypeLabel(t)))),
            "*");
        _prop = Dlg.Combo(
        [
            new("layer", "Layer"),
            new("color", "Color"),
            new("linetype", "Linetype"),
            new("lineweight", "Lineweight"),
        ], "layer");
        _op = Dlg.Combo(
        [
            new("eq", "Equals"),
            new("ne", "Does not equal"),
            new("any", "Select all"),
        ], "eq");
        _valueHost = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
        _valueHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _add = Dlg.Check("Add to the current selection", false);

        Add(Dlg.Field("Object type", _type));
        Add(Dlg.Field("Property", _prop));
        Add(Dlg.Field("Operator", _op));
        Add(_valueHost);
        Add(_add);

        _type.SelectedIndexChanged += (_, _) => BuildValue();
        _prop.SelectedIndexChanged += (_, _) => BuildValue();
        BuildValue();

        Action("Cancel", primary: false);
        Action("Select", primary: true, Apply);
    }

    public static void Show(IWin32Window owner, EditorSession ed, Action<string> log)
    {
        if (ed.Drawing is not { } d) return;
        if (d.Entities.Count == 0)
        {
            log("The drawing has no objects to select.");
            return;
        }
        using var dlg = new QuickSelectDialog(ed, log);
        dlg.ShowDialog(owner);
    }

    private static object SelectedCombo(ComboBox cb) => ((ComboOption)cb.SelectedItem!).Value;

    private static object PropValue(Entity e, string prop) => prop switch
    {
        "color" => e.Color,
        "linetype" => e.Linetype,
        "lineweight" => e.Lineweight,
        _ => e.Layer,
    };

    private static string ValueLabel(string prop, object v) => prop switch
    {
        "color" => Colors.ColorLabel(Convert.ToInt32(v)),
        "lineweight" => PropertySpecs.LwLabel(v),
        _ => v.ToString() ?? "",
    };

    private void BuildValue()
    {
        var d = _ed.Drawing!;
        var typeVal = SelectedCombo(_type);
        var prop = (string)SelectedCombo(_prop);
        var vals = new List<object>();
        var seen = new HashSet<object>();
        foreach (var e in d.Entities)
        {
            if (typeVal is EntityType t && e.Type != t) continue;
            var v = PropValue(e, prop);
            if (seen.Add(v)) vals.Add(v);
        }
        _valueHost.Controls.Clear();
        var combo = Dlg.Combo(vals.Select(v => new ComboOption(v, ValueLabel(prop, v))), vals.Count > 0 ? vals[0] : null);
        _value = combo;
        _valueHost.RowCount = 1;
        _valueHost.RowStyles.Clear();
        _valueHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _valueHost.Controls.Add(Dlg.Field("Value", combo), 0, 0);
    }

    private bool Apply()
    {
        var d = _ed.Drawing!;
        var typeVal = SelectedCombo(_type);
        var prop = (string)SelectedCombo(_prop);
        var op = (string)SelectedCombo(_op);
        var target = _value?.SelectedItem is ComboOption o ? o.Value : null;

        var ids = _add.Checked ? new HashSet<int>(_ed.Selection) : new HashSet<int>();
        foreach (var e in d.Entities)
        {
            if (typeVal is EntityType t && e.Type != t) continue;
            if (!d.LayerEditable(e.Layer)) continue;
            var v = PropValue(e, prop);
            if (op == "any" || (op == "eq" && Equals(v, target)) || (op == "ne" && !Equals(v, target)))
                ids.Add(e.Id);
        }
        _ed.SetSelection(ids);
        _log(Loc.F("{0} object{1} selected", ids.Count, ids.Count == 1 ? "" : "s"));
        return true;
    }
}
