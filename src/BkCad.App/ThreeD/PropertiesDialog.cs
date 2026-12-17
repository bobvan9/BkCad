// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Part Properties dialog: name, unit system and decimal places.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD.Model;

namespace BkCad.App.ThreeD;

internal sealed class PropertiesDialog : ThreeDFormDialog
{
    private const string Hint = "Changing units only changes how values are shown. The geometry keeps its size.";
    private static readonly string[] Labels = { "Name", "Unit system", "Decimal places" };

    private readonly TextBox _name;
    private readonly TextBox _decimals;
    private UnitSystem _units;
    private string _errorText = "";
    private readonly RectangleF[] _labelRects = new RectangleF[3];
    private RectangleF _nameRect, _unitsRect, _decimalsRect, _errRect, _hintRect;
    private float _errH, _hintH;

    public string PartName { get; private set; }
    public UnitSystem PartUnits { get; private set; }
    public int Decimals { get; private set; }

    public PropertiesDialog(PartDocument doc) : base(Loc.T("Part Properties"), wide: false,
        new FootSpec("Cancel", "cancel"), new FootSpec("OK", "ok", primary: true))
    {
        PartName = doc.Name;
        PartUnits = _units = doc.Units;
        Decimals = doc.Decimals;
        _name = AddInput(doc.Name);
        _name.AccessibleName = Loc.T(Labels[0]);
        _decimals = AddInput(doc.Decimals.ToString(CultureInfo.InvariantCulture));
        _decimals.AccessibleName = Loc.T(Labels[2]);
    }

    protected override void OnHit(string id)
    {
        if (id != "units") return;
        var options = Units.UNIT_SYSTEMS.Values.Select(u => (u.Id.ToString(), u.Label)).ToList();
        OpenSelect(_unitsRect, options, _units.ToString(), value =>
        {
            _units = Enum.Parse<UnitSystem>(value);
            Relayout();
        });
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        SetInputInvalid(_name, false);
        SetInputInvalid(_decimals, false);
        var newName = _name.Text.Trim();
        var decimalsText = _decimals.Text.Trim();
        var places = decimalsText.Length == 0 ? double.NaN : CssNumber(decimalsText);
        TextBox? bad;
        if (newName.Length == 0) bad = _name;
        else if (!(double.IsFinite(places) && Math.Floor(places) == places && places >= 0 && places <= 6)) bad = _decimals;
        else bad = null;
        _errorText = bad == _name ? "Enter a name." : bad != null ? "Enter a whole number of decimal places from 0 to 6." : "";
        if (bad != null)
        {
            SetInputInvalid(bad, true);
            Relayout();
            FocusInput(bad);
            return false;
        }
        PartName = newName;
        PartUnits = _units;
        Decimals = (int)places;
        return true;
    }

    protected override void OnDialogShown() => FocusInput(_name);

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        var labelFont = ChromeStyle.Ui(12);
        var labelW = 0f;
        foreach (var l in Labels) labelW = Math.Max(labelW, (float)Math.Ceiling(ChromeStyle.Measure(g, l, labelFont).Width));
        var gridX = labelW + 12;
        var gridW = Math.Max(20, contentW - gridX);
        for (var i = 0; i < 3; i++) _labelRects[i] = new RectangleF(0, i * 36, labelW, 28);
        _nameRect = new RectangleF(gridX, 0, gridW, 28);
        _unitsRect = new RectangleF(gridX, 36, gridW, 28);
        _decimalsRect = new RectangleF(gridX, 72, gridW, 28);
        PlaceInput(_name, _nameRect);
        PlaceInput(_decimals, _decimalsRect);
        AddHit("units", _unitsRect);
        var y = 100f + 12;
        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, _errH);
        y += _errH + 12;
        _hintH = WrappedTextH(g, Hint, 12, contentW);
        _hintRect = new RectangleF(0, y, contentW, _hintH);
        ContentH = y + _hintH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        var labelFont = ChromeStyle.Ui(12);
        for (var i = 0; i < 3; i++)
            ChromeStyle.Text(g, Labels[i], labelFont, ThreeDTheme.Color("--text-2"), ViewRect(_labelRects[i]), StringAlignment.Near);
        PaintInputBox(g, _nameRect, _name);
        PaintSelectBox(g, _unitsRect, Units.UNIT_SYSTEMS[_units].Label);
        PaintInputBox(g, _decimalsRect, _decimals);
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", _errRect);
        PaintWrapped(g, Hint, 12, "--text-2", _hintRect);
    }
}
