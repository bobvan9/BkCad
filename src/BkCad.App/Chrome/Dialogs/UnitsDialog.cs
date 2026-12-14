// Ported from reference/everything/src/cad/src/ui/dialogs.js unitsDialog
// (AGPL-3.0-only): length and angle formats, precision, insertion units and a
// live sample line, applied as one "Units" transaction.

using BkCad.Core;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class UnitsDialog : ShellDialog
{
    private readonly Drawing _drawing;
    private readonly ComboBox _lin;
    private readonly ComboBox _linP;
    private readonly ComboBox _ang;
    private readonly ComboBox _angP;
    private readonly ComboBox _units;
    private readonly Label _sample;

    private UnitsDialog(Drawing drawing) : base("Drawing units", 440)
    {
        _drawing = drawing;
        var h = drawing.Header;

        _lin = Dlg.Combo(
        [
            new("decimal", "Decimal"),
            new("architectural", "Architectural"),
            new("engineering", "Engineering"),
            new("fractional", "Fractional"),
            new("scientific", "Scientific"),
        ], h.LinearFormat);
        _linP = Dlg.Combo(Enumerable.Range(0, 9).Select(p => new ComboOption(p, p.ToString())), h.LinearPrecision, 90);
        _ang = Dlg.Combo(
        [
            new("deg", "Decimal degrees"),
            new("dms", "Degrees, minutes, seconds"),
            new("rad", "Radians"),
            new("grad", "Gradians"),
        ], h.AngularFormat);
        _angP = Dlg.Combo(Enumerable.Range(0, 9).Select(p => new ComboOption(p, p.ToString())), h.AngularPrecision, 90);
        _units = Dlg.Combo(
        [
            new("unitless", "Unitless"),
            new("in", "Inches"),
            new("ft", "Feet"),
            new("mm", "Millimeters"),
            new("cm", "Centimeters"),
            new("m", "Meters"),
        ], h.Units);

        var length = Dlg.Section("Length",
            Dlg.Field("Type", _lin),
            Dlg.Field("Precision", _linP));
        var angle = Dlg.Section("Angle",
            Dlg.Field("Type", _ang),
            Dlg.Field("Precision", _angP));
        Add(length);
        Add(angle);
        Add(Dlg.Field("Insertion scale (units of this drawing)", _units,
            "Used when plotting to scale and when other drawings are inserted."));
        _sample = Add(Dlg.Label("", muted: true));

        EventHandler update = (_, _) => UpdateSample();
        _lin.SelectedIndexChanged += update;
        _linP.SelectedIndexChanged += update;
        _ang.SelectedIndexChanged += update;
        _angP.SelectedIndexChanged += update;
        UpdateSample();

        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
        AcceptButton = null;
        CancelButton = null;
    }

    public static void Show(IWin32Window owner, Drawing drawing)
    {
        using var dlg = new UnitsDialog(drawing);
        dlg.ShowDialog(owner);
    }

    private Header Preview()
    {
        var h = _drawing.Header.Clone();
        h.LinearFormat = Dlg.SelectedValue<string>(_lin) ?? h.LinearFormat;
        h.LinearPrecision = Dlg.SelectedValue<int>(_linP);
        h.AngularFormat = Dlg.SelectedValue<string>(_ang) ?? h.AngularFormat;
        h.AngularPrecision = Dlg.SelectedValue<int>(_angP);
        return h;
    }

    private void UpdateSample()
    {
        var h = Preview();
        _sample.Text = Loc.T("Sample: ") + Units.FormatLinear(1.5, h) + ", " + Units.FormatLinear(2.0039, h)
            + ", " + Units.FormatLinear(0, h) + Loc.T("   Angle: ")
            + Units.FormatAngle(Math.PI / 4, h, symbol: true);
    }

    private bool Apply()
    {
        var lin = Dlg.SelectedValue<string>(_lin) ?? "decimal";
        var linP = Dlg.SelectedValue<int>(_linP);
        var ang = Dlg.SelectedValue<string>(_ang) ?? "deg";
        var angP = Dlg.SelectedValue<int>(_angP);
        var units = Dlg.SelectedValue<string>(_units) ?? "mm";
        _drawing.Transaction("Units", () => _drawing.UpdateHeader(h =>
        {
            h.LinearFormat = lin;
            h.LinearPrecision = linP;
            h.AngularFormat = ang;
            h.AngularPrecision = angP;
            h.Units = units;
        }));
        return true;
    }
}
