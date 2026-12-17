// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Material dialog: density and elastic properties of the part.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.Model;

namespace BkCad.App.ThreeD;

internal sealed class MaterialDialog : ThreeDFormDialog
{
    private const string CustomValue = "__custom";
    private const string NotSpecified = "Not specified";
    private const string CustomLabel = "Custom...";
    private const string Intro = "The material sets the density used for mass properties, and the elastic properties used for stress analysis.";
    private const string Hint = "The elastic properties are needed for stress analysis; leave them all empty if the part will not be analyzed.";
    private const string DensityError = "Enter a finite, positive density.";
    private const string ElasticError = "Enter all four elastic properties as positive numbers, with a Poisson's ratio from 0 to below 0.5 (or leave them all empty).";
    private const string YieldError = "The yield strength cannot be above the tensile strength.";
    private static readonly string[] Labels =
    {
        "Name", "Density (g/cm³)", "Elastic modulus (GPa)", "Poisson's ratio", "Yield strength (MPa)", "Tensile strength (MPa)",
    };

    // The model keeps density in kg/m³; the dialog edits it in g/cm³.
    private static double DensityFromInput(string text)
    {
        var kgPerM3 = CssNumber(text) * 1000;
        return double.IsFinite(kgPerM3) ? Math.Round(kgPerM3, 6) : kgPerM3;
    }

    private readonly TextBox _customName;
    private readonly TextBox _customDensity;
    private readonly TextBox _customE;
    private readonly TextBox _customNu;
    private readonly TextBox _customYield;
    private readonly TextBox _customUts;
    private readonly TextBox[] _boxes;
    private readonly TextBox[] _elastic;

    private string _select = "";
    private string _errorText = "";
    private bool _customVisible;
    private bool _propsVisible;
    private string _propsText = "";

    private RectangleF _pRect, _selectRect, _propsRect, _hintRect, _errRect;
    private float _pH, _propsH, _hintH, _errH;
    private readonly RectangleF[] _labelRects = new RectangleF[6];
    private readonly RectangleF[] _inputRects = new RectangleF[6];

    public MaterialRef? MaterialResult { get; private set; }

    public MaterialDialog(PartDocument doc) : base(Loc.T("Material"), wide: false,
        new FootSpec("Cancel", "cancel"), new FootSpec("Apply", "ok", primary: true))
    {
        var cur = doc.Material;
        var preset = cur == null ? null : Materials.MATERIALS.FirstOrDefault(m => m.Name == cur.Name && m.Density == cur.Density &&
            (cur.E == null || (cur.E == m.E && cur.Nu == m.Nu && cur.Yield == m.Yield && cur.Uts == m.Uts)));
        var own = cur != null && preset == null ? Materials.ElasticOf(cur) : null;
        _select = cur == null ? "" : preset != null ? preset.Name : CustomValue;
        _customName = AddInput(cur != null && preset == null ? cur.Name : Loc.T("Custom material"));
        _customDensity = AddInput(Js.Num((cur?.Density ?? 1000) / 1000));
        _customE = AddInput(own != null ? Js.Num(own.E / 1000) : "");
        _customNu = AddInput(own != null ? Js.Num(own.Nu) : "");
        _customYield = AddInput(own != null ? Js.Num(own.Yield) : "");
        _customUts = AddInput(own != null ? Js.Num(own.Uts) : "");
        _boxes = new[] { _customName, _customDensity, _customE, _customNu, _customYield, _customUts };
        _elastic = new[] { _customE, _customNu, _customYield, _customUts };
        _customName.AccessibleName = Loc.T(Labels[0]);
        _customDensity.AccessibleName = Loc.T(Labels[1]);
        _customE.AccessibleName = Loc.T(Labels[2]);
        _customNu.AccessibleName = Loc.T(Labels[3]);
        _customYield.AccessibleName = Loc.T(Labels[4]);
        _customUts.AccessibleName = Loc.T(Labels[5]);
        foreach (var f in new[] { _customDensity, _customE, _customNu, _customYield, _customUts })
        {
            f.TextChanged += (_, _) =>
            {
                if (_errorText.Length == 0) return;
                ValidateMaterial();
                Relayout();
            };
        }
        SyncMaterial();
    }

    private void SyncMaterial()
    {
        _customVisible = _select == CustomValue;
        var m = Materials.MATERIALS.FirstOrDefault(x => x.Name == _select);
        var e = m != null ? Materials.ElasticOf(m) : null;
        _propsVisible = m != null;
        if (m == null)
        {
            _propsText = "";
        }
        else
        {
            var text = e != null
                ? Loc.F("Elastic modulus {0} GPa, Poisson's ratio {1}, yield strength {2} MPa, tensile strength {3} MPa. ",
                    ThreeDWorkspace.FormatGroup(new[] { e.E / 1000 }, 1)[0], Js.Num(e.Nu), Js.Num(e.Yield), Js.Num(e.Uts))
                : "";
            text += Materials.MATERIAL_NOTES.TryGetValue(m.Name, out var note) ? Loc.T(note) : e != null ? Loc.T("Typical values.") : "";
            _propsText = text;
        }
        if (!_customVisible) ValidateMaterial();
    }

    private bool YieldAboveUts() => CssNumber(_customYield.Text) > CssNumber(_customUts.Text);

    private List<TextBox> BadElastic()
    {
        if (_elastic.All(f => f.Text.Trim().Length == 0)) return new List<TextBox>();
        var bad = _elastic.Where(f =>
        {
            var v = CssNumber(f.Text);
            return f.Text.Trim().Length == 0 || !double.IsFinite(v) || (f == _customNu ? v < 0 || v >= 0.5 : v <= 0);
        }).ToList();
        if (bad.Count > 0) return bad;
        return YieldAboveUts() ? new List<TextBox> { _customYield, _customUts } : new List<TextBox>();
    }

    private (bool Invalid, ElasticProps? Props) CustomElastic()
    {
        if (_elastic.All(f => f.Text.Trim().Length == 0)) return (false, null);
        var e = new ElasticProps(CssNumber(_customE.Text) * 1000, CssNumber(_customNu.Text), CssNumber(_customYield.Text), CssNumber(_customUts.Text));
        var check = new MaterialRef { Name = "", Density = 1, E = e.E, Nu = e.Nu, Yield = e.Yield, Uts = e.Uts };
        if (_elastic.Any(f => f.Text.Trim().Length == 0) || !Materials.ValidElastic(check) || YieldAboveUts())
            return (true, null);
        return (false, e);
    }

    private bool ValidateMaterial()
    {
        var density = DensityFromInput(_customDensity.Text);
        var densityOk = _select != CustomValue || (double.IsFinite(density) && density > 0);
        var elasticInvalid = false;
        if (_select == CustomValue) (elasticInvalid, _) = CustomElastic();
        var elasticOk = !elasticInvalid;
        var bad = elasticOk ? new List<TextBox>() : BadElastic();
        if (!densityOk)
            _errorText = DensityError;
        else if (!elasticOk)
            _errorText = bad.Count == 2 && bad[0] == _customYield && YieldAboveUts() ? YieldError : ElasticError;
        else
            _errorText = "";
        SetInputInvalid(_customDensity, !densityOk);
        foreach (var f in _elastic) SetInputInvalid(f, bad.Contains(f));
        return densityOk && elasticOk;
    }

    private string SelectLabel()
    {
        if (_select.Length == 0) return Loc.T(NotSpecified);
        if (_select == CustomValue) return Loc.T(CustomLabel);
        var m = Materials.MATERIALS.FirstOrDefault(x => x.Name == _select);
        return m == null ? Loc.T(NotSpecified) : ThreeDText.MaterialName(m.Name) + "  (" + ThreeDText.Density(m.Density) + ")";
    }

    protected override void OnHit(string id)
    {
        if (id != "select") return;
        var options = new List<(string Value, string Label)> { ("", Loc.T(NotSpecified)) };
        foreach (var m in Materials.MATERIALS) options.Add((m.Name, ThreeDText.MaterialName(m.Name) + "  (" + ThreeDText.Density(m.Density) + ")"));
        options.Add((CustomValue, Loc.T(CustomLabel)));
        OpenSelect(_selectRect, options, _select, value =>
        {
            _select = value;
            SyncMaterial();
            Relayout();
        });
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        if (!ValidateMaterial())
        {
            Relayout();
            var bad = BadElastic();
            var target = IsInputInvalid(_customDensity) ? _customDensity : bad.Count > 0 ? bad[0] : _customE;
            FocusInput(target);
            return false;
        }
        MaterialRef? m = null;
        if (_select == CustomValue)
        {
            var name = _customName.Text.Trim();
            m = new MaterialRef { Name = name.Length > 0 ? name : Loc.T("Custom material"), Density = DensityFromInput(_customDensity.Text) };
            var (invalid, e) = CustomElastic();
            if (!invalid && e != null)
            {
                m.E = e.E;
                m.Nu = e.Nu;
                m.Yield = e.Yield;
                m.Uts = e.Uts;
            }
        }
        else if (_select.Length > 0)
        {
            m = Materials.MATERIALS.FirstOrDefault(x => x.Name == _select)?.Clone();
        }
        MaterialResult = m;
        return true;
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        _pH = WrappedTextH(g, Intro, 13, contentW);
        _pRect = new RectangleF(0, 0, contentW, _pH);
        var y = _pH + 12;
        _selectRect = new RectangleF(0, y, contentW, 28);
        AddHit("select", _selectRect);
        y += 28;
        if (_propsVisible && _propsText.Length > 0)
        {
            y += 12 + 6;
            _propsH = WrappedTextH(g, _propsText, 12, contentW);
            _propsRect = new RectangleF(0, y, contentW, _propsH);
            y += _propsH;
        }
        if (_customVisible)
        {
            y += 12;
            var labelFont = ChromeStyle.Ui(12);
            var labelW = 0f;
            foreach (var l in Labels) labelW = Math.Max(labelW, (float)Math.Ceiling(ChromeStyle.Measure(g, l, labelFont).Width));
            var gridX = labelW + 12;
            var gridW = Math.Max(20, contentW - gridX);
            var rowY = y;
            for (var i = 0; i < 6; i++)
            {
                _labelRects[i] = new RectangleF(0, rowY, labelW, 28);
                _inputRects[i] = new RectangleF(gridX, rowY, gridW, 28);
                PlaceInput(_boxes[i], _inputRects[i]);
                rowY += 36;
            }
            y = rowY - 8;
            y += 12;
            _hintH = WrappedTextH(g, Hint, 12, contentW);
            _hintRect = new RectangleF(0, y, contentW, _hintH);
            y += _hintH;
        }
        else
        {
            foreach (var b in _boxes) PlaceInput(b, RectangleF.Empty, hidden: true);
            _hintH = 0;
        }
        y += 12;
        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, _errH);
        ContentH = y + _errH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        PaintWrapped(g, Intro, 13, "--text-2", _pRect);
        PaintSelectBox(g, _selectRect, SelectLabel());
        if (_propsVisible && _propsText.Length > 0) PaintWrapped(g, _propsText, 12, "--text-2", _propsRect);
        if (_customVisible)
        {
            var labelFont = ChromeStyle.Ui(12);
            for (var i = 0; i < 6; i++)
            {
                ChromeStyle.Text(g, Labels[i], labelFont, ThreeDTheme.Color("--text-2"), ViewRect(_labelRects[i]), StringAlignment.Near);
                PaintInputBox(g, _inputRects[i], _boxes[i]);
            }
            PaintWrapped(g, Hint, 12, "--text-2", _hintRect);
        }
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", _errRect);
    }
}
