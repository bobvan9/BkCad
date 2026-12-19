// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Mass Properties dialog: mass, volume, area, centre of mass and inertia of the built body,
// recalculated for whichever material (or custom density) is chosen in the dialog.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.App.ThreeD;

internal sealed class MassPropertiesDialog : ThreeDFormDialog
{
    private const float RowH = 29.8f;
    private const float SelectH = 26f;
    internal const string CustomValue = "__custom";
    private const string DensityError = "Enter a finite, positive density.";
    private const string CopyErrorText = "Could not copy to the clipboard. Try again, or select and copy the report text manually.";
    private const string NoneText = "Not applicable: the part has no closed solid";

    private readonly DocStore _store;
    private readonly Action _onCopied;
    private readonly PartDocument _doc;
    private readonly MassProperties _mp;
    private readonly bool _solid;
    private Action? _off;
    private MaterialRef? _material;
    private bool _discardOnClose;
    private List<(string Key, string Value)> _rows = new();
    private string[][] _cells = new string[3][];
    private string _materialLabel = "";
    private string _inertiaLabel = "";
    private string _principalLabel = "";
    private string _copyText = "";
    private bool _copyError;

    private RectangleF _tableRect, _selectRect, _customRect, _inertiaLabelRect, _tensorRect, _principalRect, _copyRect, _errRect;
    private float[] _rowColX = new float[2];
    private float[] _rowColW = new float[2];
    private float[] _tenColX = new float[3];
    private float[] _tenColW = new float[3];

    public MassPropertiesDialog(PartDocument doc, MassProperties mp, DocStore store, Action onCopied)
        : base(Loc.T("Mass Properties"), wide: true, new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true))
    {
        _store = store;
        _onCopied = onCopied;
        _doc = doc;
        _mp = mp;
        _solid = mp.Solid;
        _material = doc.Material?.Clone();
        Recompute();
    }

    // The model keeps density in kg/m³; the dialog edits it in g/cm³.
    internal static double DensityFromInput(string text)
    {
        var kgPerM3 = CssNumber(text) * 1000;
        return double.IsFinite(kgPerM3) ? Math.Round(kgPerM3, 6) : kgPerM3;
    }

    internal static bool SameMaterial(MaterialRef? a, MaterialRef? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return a.Name == b.Name && a.Density == b.Density && a.E == b.E && a.Nu == b.Nu && a.Yield == b.Yield && a.Uts == b.Uts;
    }

    internal MaterialRef? Material => _material;
    internal string MaterialLabel => _materialLabel;
    internal IReadOnlyList<(string Key, string Value)> Rows => _rows;
    internal string CopyText => _copyText;

    private static MaterialRef? PresetOf(MaterialRef? cur) => cur == null ? null : Materials.MATERIALS.FirstOrDefault(m =>
        m.Name == cur.Name && m.Density == cur.Density &&
        (cur.E == null || (cur.E == m.E && cur.Nu == m.Nu && cur.Yield == m.Yield && cur.Uts == m.Uts)));

    internal string SelectKey()
    {
        if (_material == null) return "";
        return PresetOf(_material) != null ? _material.Name : CustomValue;
    }

    private void Recompute()
    {
        var u = Units.UNIT_SYSTEMS[_doc.Units];
        var density = _material?.Density ?? 1000;
        var L = u.Length;
        var s = u.Scale;
        var dec = Math.Max(2, _doc.Decimals);
        var ownDensity = density / u.MassScale * Math.Pow(u.Scale / 1000, 3);
        var densityText = _doc.Units == UnitSystem.IPS
            ? ThreeDText.Density(density) + " = " + ThreeDWorkspace.FormatGroup(new[] { ownDensity }, 3)[0] + " " + u.Mass + "/" + L + "³"
            : ThreeDText.Density(density);
        _materialLabel = _material != null
            ? ThreeDText.MaterialName(_material.Name) + " (" + densityText + ")"
            : Loc.F("Not specified (using {0})", densityText);
        var massKg = _mp.Volume * 1e-9 * density;
        var mass = massKg / u.MassScale;
        string[] Group(double[] vs, int d = int.MinValue) => ThreeDWorkspace.FormatGroup(vs, d == int.MinValue ? dec : d);
        string Fmt(double v) => Group(new[] { v })[0];
        var inertiaScale = density * 1e-9 / u.MassScale / (s * s);
        var tensor = _mp.Inertia.Select(x => x * inertiaScale).ToArray();
        var principal = new[] { _mp.Principal.Moments.X, _mp.Principal.Moments.Y, _mp.Principal.Moments.Z }.Select(x => x * inertiaScale).ToArray();
        var none = Loc.T(NoneText);
        _rows = new List<(string Key, string Value)>
        {
            ("Material", _materialLabel),
            ("Mass", _mp.Solid ? Fmt(mass) + " " + u.Mass : none),
            ("Volume", _mp.Solid ? Fmt(_mp.Volume / (s * s * s)) + " " + L + "³" : none),
            ("Surface area", Fmt(_mp.Area / (s * s)) + " " + L + "²"),
            ("Center of mass", _mp.Solid
                ? string.Join(", ", Group(new[] { _mp.Center.X / s, _mp.Center.Y / s, _mp.Center.Z / s })) + " " + L
                : none),
        };
        var tensorText = Group(tensor, 3);
        var principalText = string.Join(", ", Group(principal, 3));
        string T(int i) => tensorText[i];
        _inertiaLabel = Loc.F("Moments of inertia about the center of mass, aligned with the part axes ({0}·{1}²)", u.Mass, L);
        _principalLabel = Loc.F("Principal moments: {0}", principalText);
        _cells = new string[3][];
        for (var r = 0; r < 3; r++)
        {
            _cells[r] = new string[3];
            for (var c = 0; c < 3; c++)
                _cells[r][c] = "I" + "xyz"[r] + "xyz"[c] + " = " + T(r * 3 + c);
        }
        var colon = Loc.IsZh ? "：" : ": ";
        var lines = new List<string> { Loc.F("Mass properties of {0}", _doc.Name) };
        foreach (var (k, v) in _rows) lines.Add(Loc.T(k) + colon + v);
        if (_mp.Solid)
        {
            lines.Add(Loc.F("Moments of inertia about the center of mass ({0}·{1}²):", u.Mass, L));
            lines.Add("Ixx " + T(0) + "  Ixy " + T(1) + "  Ixz " + T(2));
            lines.Add("Iyx " + T(3) + "  Iyy " + T(4) + "  Iyz " + T(5));
            lines.Add("Izx " + T(6) + "  Izy " + T(7) + "  Izz " + T(8));
            lines.Add(Loc.F("Principal moments: {0}", principalText));
        }
        _copyText = string.Join("\n", lines);
    }

    protected override void OnDialogShown()
    {
        _off = _store.On(reason =>
        {
            if (reason == "saved") return;
            _discardOnClose = true;
            Finish(null);
        });
    }

    protected override void OnDialogClosed()
    {
        _off?.Invoke();
        _off = null;
        CommitMaterial();
    }

    internal void CommitMaterial()
    {
        if (_discardOnClose || SameMaterial(_store.Doc.Material, _material)) return;
        var next = _material;
        _store.Change(Loc.T("Edit material"), d => d.Material = next);
    }

    internal void ApplyMaterial(MaterialRef? material)
    {
        if (SameMaterial(_material, material)) return;
        _material = material;
        Recompute();
        Relayout();
    }

    protected override void OnHit(string id)
    {
        if (id == "material")
        {
            OpenMaterialSelect();
            return;
        }
        if (id == "customDensity")
        {
            PromptCustomDensity();
            return;
        }
        if (id != "copy") return;
        _copyError = false;
        try
        {
            Clipboard.SetText(_copyText);
            _onCopied();
        }
        catch (Exception e)
        {
            AppLog.Warn("Mass properties could not be copied to the clipboard.", e);
            _copyError = true;
        }
        Relayout();
    }

    private void OpenMaterialSelect()
    {
        var options = new List<(string Value, string Label)> { ("", Loc.T("Not specified")) };
        foreach (var m in Materials.MATERIALS)
            options.Add((m.Name, ThreeDText.MaterialName(m.Name) + "  (" + ThreeDText.Density(m.Density) + ")"));
        options.Add((CustomValue, Loc.T("Custom material")));
        OpenSelect(_selectRect, options, SelectKey(), value =>
        {
            if (value == CustomValue)
            {
                PromptCustomDensity();
                return;
            }
            ApplyMaterial(value.Length == 0 ? null : Materials.MATERIALS.FirstOrDefault(m => m.Name == value)?.Clone());
        });
    }

    private void PromptCustomDensity()
    {
        var text = ThreeDDialog.Prompt(this, Loc.T("Custom density"), Loc.T("Density (g/cm³)"),
            Js.Num((_material?.Density ?? 1000) / 1000), v =>
            {
                var d = DensityFromInput(v);
                return double.IsFinite(d) && d > 0 ? null : Loc.T(DensityError);
            });
        if (text == null) return;
        ApplyMaterial(new MaterialRef { Name = Loc.T("Custom material"), Density = DensityFromInput(text) });
    }

    private float CustomButtonWidth(UiGraphics? g)
    {
        var tw = (float)Math.Ceiling(ChromeStyle.Measure(g, Loc.T("Custom density"), ChromeStyle.Ui(12)).Width);
        return Math.Max(72, tw + 20);
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        var y = 0f;
        var bold = ChromeStyle.Ui(12, bold: true);
        var mono = ChromeStyle.Ui(12, mono: true);
        float m0 = 0, m1 = 0;
        for (var i = 0; i < _rows.Count; i++)
        {
            m0 = Math.Max(m0, ChromeStyle.Measure(g, _rows[i].Key, bold).Width);
            if (i > 0) m1 = Math.Max(m1, ChromeStyle.Measure(g, _rows[i].Value, mono).Width);
        }
        var cols = ProportionalColumns(contentW, new[] { 16 + (float)Math.Ceiling(m0), 16 + (float)Math.Ceiling(m1) });
        _rowColX = new[] { 0f, cols[0] };
        _rowColW = cols;
        _tableRect = new RectangleF(0, y, contentW, _rows.Count * RowH);
        var btnW = CustomButtonWidth(g);
        var selectX = cols[0] + 8;
        var btnX = contentW - btnW;
        var selectW = Math.Max(40, btnX - 8 - selectX);
        var selectY = _tableRect.Y + (RowH - SelectH) / 2;
        _selectRect = new RectangleF(selectX, selectY, selectW, SelectH);
        _customRect = new RectangleF(btnX, selectY, btnW, SelectH);
        AddHit("material", _selectRect);
        AddHit("customDensity", _customRect);
        y += _rows.Count * RowH;
        if (_solid)
        {
            y += 12;
            _inertiaLabelRect = new RectangleF(0, y, contentW, WrappedTextH(g, _inertiaLabel, 12, contentW));
            y += _inertiaLabelRect.Height + 12;
            var mxw = new float[3];
            for (var c = 0; c < 3; c++)
            {
                var mw = 0f;
                for (var r = 0; r < 3; r++) mw = Math.Max(mw, ChromeStyle.Measure(g, _cells[r][c], mono).Width);
                mxw[c] = 16 + (float)Math.Ceiling(mw);
            }
            var tcols = ProportionalColumns(contentW, mxw);
            _tenColX = new[] { 0f, tcols[0], tcols[0] + tcols[1] };
            _tenColW = tcols;
            _tensorRect = new RectangleF(0, y, contentW, 3 * RowH);
            y += 3 * RowH + 12;
            _principalRect = new RectangleF(0, y, contentW, WrappedTextH(g, _principalLabel, 12, contentW));
            y += _principalRect.Height;
        }
        y += 12;
        _copyRect = new RectangleF(0, y, contentW, BtnSmallH);
        AddHit("copy", _copyRect);
        y += BtnSmallH + 12;
        var errH = _copyError ? WrappedTextH(g, CopyErrorText, 12, contentW) : 0;
        _errRect = new RectangleF(0, y, contentW, errH);
        ContentH = y + errH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        var bold = ChromeStyle.Ui(12, bold: true);
        var mono = ChromeStyle.Ui(12, mono: true);
        for (var i = 0; i < _rows.Count; i++)
        {
            var top = _tableRect.Y + i * RowH;
            ChromeStyle.Text(g, _rows[i].Key, bold, ThreeDTheme.Color("--text-2"),
                new RectangleF(ViewX(_rowColX[0] + 8), ViewY(top), _rowColW[0] - 16, RowH - 1), StringAlignment.Near);
            if (i == 0)
            {
                PaintSelectBox(g, _selectRect, _materialLabel);
                var r = ViewRect(_customRect);
                ChromeStyle.Box(g, r, 5, ThreeDTheme.Color(IsHover("customDensity") ? "--hover" : "--panel"), ThreeDTheme.Color("--border-strong"));
                ChromeStyle.Text(g, Loc.T("Custom density"), ChromeStyle.Ui(12), ThreeDTheme.Color("--text"), r, StringAlignment.Center);
            }
            else
            {
                ChromeStyle.Text(g, _rows[i].Value, mono, ThreeDTheme.Color("--text"),
                    new RectangleF(ViewX(_rowColX[1] + 8), ViewY(top), _rowColW[1] - 16, RowH - 1), StringAlignment.Near);
            }
            Rule(g, top + RowH);
        }
        if (_solid)
        {
            PaintWrapped(g, _inertiaLabel, 12, "--text-2", _inertiaLabelRect);
            for (var r = 0; r < 3; r++)
            {
                var top = _tensorRect.Y + r * RowH;
                for (var c = 0; c < 3; c++)
                    ChromeStyle.Text(g, _cells[r][c], mono, ThreeDTheme.Color("--text"),
                        new RectangleF(ViewX(_tenColX[c] + 8), ViewY(top), _tenColW[c] - 16, RowH - 1), StringAlignment.Near);
                Rule(g, top + RowH);
            }
            PaintWrapped(g, _principalLabel, 12, "--text-2", _principalRect);
        }
        PaintSmallButton(g, _copyRect, "copy", "Copy", IsHover("copy"));
        if (_copyError) PaintWrapped(g, CopyErrorText, 12, "--danger", _errRect);
    }
}
