// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Mass Properties dialog: mass, volume, area, centre of mass and inertia of the built body.

using BkCad.App.Chrome;
using BkCad.Parametric;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.App.Parametric;

internal sealed class MassPropertiesDialog : ParaFormDialog
{
    private const float RowH = 29.8f;
    private const string CopyErrorText = "Could not copy to the clipboard. Try again, or select and copy the report text manually.";
    private const string NoneText = "Not applicable: the part has no closed solid";

    private readonly DocStore _store;
    private readonly Action _onCopied;
    private Action? _off;
    private readonly string? _rolledBack;
    private readonly List<(string Key, string Value)> _rows = new();
    private readonly string[][] _cells = new string[3][];
    private readonly bool _solid;
    private readonly string _inertiaLabel;
    private readonly string _principalLabel;
    private readonly string _copyText;
    private bool _copyError;

    private RectangleF _warnRect, _tableRect, _inertiaLabelRect, _tensorRect, _principalRect, _copyRect, _errRect;
    private float[] _rowColX = new float[2];
    private float[] _rowColW = new float[2];
    private float[] _tenColX = new float[3];
    private float[] _tenColW = new float[3];

    public MassPropertiesDialog(PartDocument doc, int builtCount, MassProperties mp, DocStore store, Action onCopied)
        : base("Mass Properties", wide: true, new FootSpec("Close", "ok", primary: true))
    {
        _store = store;
        _onCopied = onCopied;
        _solid = mp.Solid;
        var rolledTo = builtCount < doc.Features.Count ? doc.Features[builtCount] : null;
        _rolledBack = rolledTo != null
            ? "The part is rolled back to before " + rolledTo.Name + ": it and the features after it are not included."
            : null;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var density = doc.Material?.Density ?? 1000;
        var L = u.Length;
        var s = u.Scale;
        var dec = Math.Max(2, doc.Decimals);
        var ownDensity = density / u.MassScale * Math.Pow(u.Scale / 1000, 3);
        var densityText = doc.Units is UnitSystem.IPS or UnitSystem.CGS
            ? Js.Num(density) + " kg/m³ = " + ParametricWorkspace.FormatGroup(new[] { ownDensity }, 3)[0] + " " + u.Mass + "/" + L + "³"
            : Js.Num(density) + " kg/m³";
        var massKg = mp.Volume * 1e-9 * density;
        var mass = massKg / u.MassScale;
        string[] Group(double[] vs, int d = int.MinValue) => ParametricWorkspace.FormatGroup(vs, d == int.MinValue ? dec : d);
        string Fmt(double v) => Group(new[] { v })[0];
        var inertiaScale = density * 1e-9 / u.MassScale / (s * s);
        var tensor = mp.Inertia.Select(x => x * inertiaScale).ToArray();
        var principal = new[] { mp.Principal.Moments.X, mp.Principal.Moments.Y, mp.Principal.Moments.Z }.Select(x => x * inertiaScale).ToArray();
        _rows.Add(("Material", doc.Material != null
            ? doc.Material.Name + " (" + densityText + ")"
            : "Not specified (using " + densityText + ")"));
        _rows.Add(("Mass", mp.Solid ? Fmt(mass) + " " + u.Mass : NoneText));
        _rows.Add(("Volume", mp.Solid ? Fmt(mp.Volume / (s * s * s)) + " " + L + "³" : NoneText));
        _rows.Add(("Surface area", Fmt(mp.Area / (s * s)) + " " + L + "²"));
        if (mp.SurfaceArea is double surfaceArea)
            _rows.Add(("Surface bodies area", Fmt(surfaceArea / (s * s)) + " " + L + "² (not included above)"));
        _rows.Add(("Center of mass", mp.Solid
            ? string.Join(", ", Group(new[] { mp.Center.X / s, mp.Center.Y / s, mp.Center.Z / s })) + " " + L
            : NoneText));
        var tensorText = Group(tensor, 3);
        var principalText = string.Join(", ", Group(principal, 3));
        string T(int i) => tensorText[i];
        _inertiaLabel = "Moments of inertia about the center of mass, aligned with the part axes (" + u.Mass + "·" + L + "²)";
        _principalLabel = "Principal moments: " + principalText;
        for (var r = 0; r < 3; r++)
        {
            _cells[r] = new string[3];
            for (var c = 0; c < 3; c++)
                _cells[r][c] = "I" + "xyz"[r] + "xyz"[c] + " = " + T(r * 3 + c);
        }
        var lines = new List<string> { "Mass properties of " + doc.Name };
        if (_rolledBack != null) lines.Add(_rolledBack);
        foreach (var (k, v) in _rows) lines.Add(k + ": " + v);
        if (mp.Solid)
        {
            lines.Add("Moments of inertia about the center of mass (" + u.Mass + "·" + L + "²):");
            lines.Add("Ixx " + T(0) + "  Ixy " + T(1) + "  Ixz " + T(2));
            lines.Add("Iyx " + T(3) + "  Iyy " + T(4) + "  Iyz " + T(5));
            lines.Add("Izx " + T(6) + "  Izy " + T(7) + "  Izz " + T(8));
            lines.Add("Principal moments: " + principalText);
        }
        _copyText = string.Join("\n", lines);
    }

    protected override void OnDialogShown()
    {
        _off = _store.On(reason =>
        {
            if (reason != "saved") Finish(null);
        });
    }

    protected override void OnDialogClosed()
    {
        _off?.Invoke();
        _off = null;
    }

    protected override void OnHit(string id)
    {
        if (id != "copy") return;
        _copyError = false;
        try
        {
            Clipboard.SetText(_copyText);
            _onCopied();
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine(e);
            _copyError = true;
        }
        Relayout();
    }

    protected override void LayoutBody(Graphics g, float contentW)
    {
        var y = 0f;
        if (_rolledBack != null)
        {
            var warnH = WrappedTextH(g, _rolledBack, 12, contentW - 22) + 16 + 2;
            _warnRect = new RectangleF(0, y, contentW, warnH);
            y += warnH + 12;
        }
        var bold = ChromeStyle.Ui(12, bold: true);
        var mono = ChromeStyle.Ui(12, mono: true);
        float m0 = 0, m1 = 0;
        foreach (var (k, v) in _rows)
        {
            m0 = Math.Max(m0, ChromeStyle.Measure(g, k, bold).Width);
            m1 = Math.Max(m1, ChromeStyle.Measure(g, v, mono).Width);
        }
        var cols = ProportionalColumns(contentW, new[] { 16 + (float)Math.Ceiling(m0), 16 + (float)Math.Ceiling(m1) });
        _rowColX = new[] { 0f, cols[0] };
        _rowColW = cols;
        _tableRect = new RectangleF(0, y, contentW, _rows.Count * RowH);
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

    protected override void PaintBody(Graphics g)
    {
        if (_rolledBack != null)
        {
            ChromeStyle.Box(g, ViewRect(_warnRect), 5, ParametricTheme.Color("--warning-weak"),
                ChromeStyle.Mixed(ParametricTheme.Color("--panel"), ParametricTheme.Color("--warning"), 0.35f));
            PaintWrapped(g, _rolledBack, 12, "--warning", new RectangleF(11, _warnRect.Y + 9, _warnRect.Width - 22, _warnRect.Height - 18));
        }
        var bold = ChromeStyle.Ui(12, bold: true);
        var mono = ChromeStyle.Ui(12, mono: true);
        for (var i = 0; i < _rows.Count; i++)
        {
            var top = _tableRect.Y + i * RowH;
            ChromeStyle.Text(g, _rows[i].Key, bold, ParametricTheme.Color("--text-2"),
                new RectangleF(ViewX(_rowColX[0] + 8), ViewY(top), _rowColW[0] - 16, RowH - 1), StringAlignment.Near);
            ChromeStyle.Text(g, _rows[i].Value, mono, ParametricTheme.Color("--text"),
                new RectangleF(ViewX(_rowColX[1] + 8), ViewY(top), _rowColW[1] - 16, RowH - 1), StringAlignment.Near);
            Rule(g, top + RowH);
        }
        if (_solid)
        {
            PaintWrapped(g, _inertiaLabel, 12, "--text-2", _inertiaLabelRect);
            for (var r = 0; r < 3; r++)
            {
                var top = _tensorRect.Y + r * RowH;
                for (var c = 0; c < 3; c++)
                    ChromeStyle.Text(g, _cells[r][c], mono, ParametricTheme.Color("--text"),
                        new RectangleF(ViewX(_tenColX[c] + 8), ViewY(top), _tenColW[c] - 16, RowH - 1), StringAlignment.Near);
                Rule(g, top + RowH);
            }
            PaintWrapped(g, _principalLabel, 12, "--text-2", _principalRect);
        }
        PaintSmallButton(g, _copyRect, "copy", "Copy", IsHover("copy"));
        if (_copyError) PaintWrapped(g, CopyErrorText, 12, "--danger", _errRect);
    }
}
