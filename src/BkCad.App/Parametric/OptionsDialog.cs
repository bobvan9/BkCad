// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Options dialog: theme, default units, image quality and sketch editing aids.

using System.Drawing.Drawing2D;
using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Parametric.App;
using BkCad.Parametric.Model;

namespace BkCad.App.Parametric;

internal sealed class OptionsDialog : ParaFormDialog
{
    private static readonly (string Value, string Label, string Icon)[] Themes =
    {
        ("system", "System", "system"), ("light", "Light", "light"), ("dark", "Dark", "dark"),
    };
    private static readonly (string Value, string Label)[] Qualities =
    {
        ("0", "Fast (coarse tessellation)"), ("1", "Normal"), ("2", "Fine (smooth curves)"),
    };

    private readonly Func<Settings> _get;
    private readonly Action<Func<Settings, Settings>> _change;
    private readonly Action _save;
    private readonly Func<string> _getTheme;
    private readonly Action<string> _setTheme;
    private readonly ParaCommandRegistry _commands;

    private string _theme = "system";
    private string _units = "MMGS";
    private int _quality = 1;
    private bool _normal;
    private bool _zoom;

    private RectangleF _themeLabelRect, _segRect, _unitsLabelRect, _unitsRect, _qualityLabelRect, _qualityRect;
    private RectangleF _normalRowRect, _normalBoxRect, _zoomRowRect, _zoomBoxRect;
    private readonly RectangleF[] _segRects = new RectangleF[3];

    public OptionsDialog(Func<Settings> getSettings, Action<Func<Settings, Settings>> changeSettings, Action saveSettings,
        Func<string> getTheme, Action<string> setTheme, ParaCommandRegistry commands)
        : base("Options", wide: false, new FootSpec("Done", "ok", primary: true))
    {
        _get = getSettings;
        _change = changeSettings;
        _save = saveSettings;
        _getTheme = getTheme;
        _setTheme = setTheme;
        _commands = commands;
        SyncFromSettings();
    }

    private void SyncFromSettings()
    {
        var s = _get();
        _units = s.DefaultUnits;
        _quality = s.Quality;
        _normal = s.AutoNormalTo;
        _zoom = s.InvertZoom;
        _theme = _getTheme();
    }

    private void Change(Func<Settings, Settings> patch)
    {
        _change(patch);
        _save();
    }

    protected override void OnDialogShown()
    {
        base.OnDialogShown();
        _commands.Changed += OnCommandsChanged;
    }

    protected override void OnDialogClosed()
    {
        _commands.Changed -= OnCommandsChanged;
        _save();
    }

    private void OnCommandsChanged()
    {
        SyncFromSettings();
        if (!IsDisposed) Invalidate();
    }

    private string QualityText()
    {
        var q = _quality.ToString(CultureInfo.InvariantCulture);
        foreach (var (value, label) in Qualities)
            if (value == q) return label;
        return "Normal";
    }

    protected override void OnHit(string id)
    {
        if (id.StartsWith("theme:", StringComparison.Ordinal))
        {
            var v = id[6..];
            if (_theme == v) return;
            _theme = v;
            _setTheme(v);
            RefreshTheme();
            Relayout();
        }
        else if (id == "units")
        {
            var options = Units.UNIT_SYSTEMS.Values.Select(u => (u.Id.ToString(), u.Label)).ToList();
            OpenSelect(_unitsRect, options, _units, value =>
            {
                _units = value;
                Change(s => s with { DefaultUnits = value });
                Invalidate();
            });
        }
        else if (id == "quality")
        {
            OpenSelect(_qualityRect, Qualities.Select(q => (q.Value, q.Label)), _quality.ToString(CultureInfo.InvariantCulture), value =>
            {
                _quality = int.Parse(value, CultureInfo.InvariantCulture);
                Change(s => s with { Quality = _quality });
                Invalidate();
            });
        }
        else if (id == "chk:normal")
        {
            _normal = !_normal;
            Change(s => s with { AutoNormalTo = _normal });
            Invalidate();
        }
        else if (id == "chk:zoom")
        {
            _zoom = !_zoom;
            Change(s => s with { InvertZoom = _zoom });
            Invalidate();
        }
    }

    protected override void LayoutBody(Graphics g, float contentW)
    {
        var y = 0f;
        _themeLabelRect = new RectangleF(0, y, contentW, 16.8f);
        y += 16.8f;
        var segTop = y;
        var font = ChromeStyle.Ui(13);
        var boldFont = ChromeStyle.Ui(13, bold: true);
        var bx = 1f;
        for (var i = 0; i < Themes.Length; i++)
        {
            var pressed = _theme == Themes[i].Value;
            var tw = (float)Math.Ceiling(ChromeStyle.Measure(g, Themes[i].Label, pressed ? boldFont : font).Width);
            var bw = 10 + 16 + 5 + tw + 10;
            _segRects[i] = new RectangleF(bx, segTop + 1, bw, 28);
            AddHit("theme:" + Themes[i].Value, _segRects[i]);
            bx += bw + (i < Themes.Length - 1 ? 1 : 0);
        }
        _segRect = new RectangleF(0, segTop, bx + 1, 30);
        y += 30 + 12;
        _unitsLabelRect = new RectangleF(0, y, contentW, 18.2f);
        y += 18.2f;
        _unitsRect = new RectangleF(0, y, contentW, 28);
        AddHit("units", _unitsRect);
        y += 28 + 12;
        _qualityLabelRect = new RectangleF(0, y, contentW, 18.2f);
        y += 18.2f;
        _qualityRect = new RectangleF(0, y, contentW, 28);
        AddHit("quality", _qualityRect);
        y += 28 + 12;
        _normalRowRect = new RectangleF(0, y, contentW, 18.2f);
        _normalBoxRect = new RectangleF(0, y + (18.2f - 15) / 2, 15, 15);
        AddHit("chk:normal", _normalRowRect);
        y += 18.2f + 12;
        _zoomRowRect = new RectangleF(0, y, contentW, 18.2f);
        _zoomBoxRect = new RectangleF(0, y + (18.2f - 15) / 2, 15, 15);
        AddHit("chk:zoom", _zoomRowRect);
        y += 18.2f;
        ContentH = y;
    }

    protected override void PaintBody(Graphics g)
    {
        var labelFont = ChromeStyle.Ui(12);
        var font = ChromeStyle.Ui(13);
        var boldFont = ChromeStyle.Ui(13, bold: true);
        ChromeStyle.Text(g, "Theme", labelFont, ParametricTheme.Color("--text-2"), ViewRect(_themeLabelRect), StringAlignment.Near);

        var seg = ViewRect(_segRect);
        using (var clip = ChromeStyle.Round(seg, 5))
        {
            var saved = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            using (var brush = new SolidBrush(ParametricTheme.Color("--accent-weak")))
            {
                for (var i = 0; i < Themes.Length; i++)
                    if (_theme == Themes[i].Value) g.FillRectangle(brush, ViewRect(_segRects[i]));
            }
            g.Restore(saved);
        }
        ChromeStyle.Stroke(g, seg, 5, ParametricTheme.Color("--border-strong"));
        using (var pen = new Pen(ParametricTheme.Color("--border-strong")))
        {
            for (var i = 1; i < Themes.Length; i++)
            {
                var cur = ViewRect(_segRects[i]);
                g.DrawLine(pen, cur.Left - 0.5f, cur.Top, cur.Left - 0.5f, cur.Bottom);
            }
        }
        for (var i = 0; i < Themes.Length; i++)
        {
            var pressed = _theme == Themes[i].Value;
            var br = ViewRect(_segRects[i]);
            var color = ParametricTheme.Color(pressed ? "--accent-on-weak" : "--text-2");
            ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon(Themes[i].Icon), new RectangleF(br.X + 10, br.Y + 6, 16, 16), color);
            ChromeStyle.Text(g, Themes[i].Label, pressed ? boldFont : font, color,
                new RectangleF(br.X + 31, br.Y, br.Width - 31, 28), StringAlignment.Near, ellipsis: false);
        }

        ChromeStyle.Text(g, "Default units for new parts", labelFont, ParametricTheme.Color("--text-2"), ViewRect(_unitsLabelRect), StringAlignment.Near);
        var unitsLabel = Enum.TryParse<UnitSystem>(_units, out var u) ? Units.UNIT_SYSTEMS[u].Label : _units;
        PaintSelectBox(g, _unitsRect, unitsLabel);
        ChromeStyle.Text(g, "Image quality", labelFont, ParametricTheme.Color("--text-2"), ViewRect(_qualityLabelRect), StringAlignment.Near);
        PaintSelectBox(g, _qualityRect, QualityText());
        PaintCheck(g, _normalBoxRect, _normalRowRect, "Rotate view normal to the sketch plane when editing a sketch", _normal);
        PaintCheck(g, _zoomBoxRect, _zoomRowRect, "Reverse mouse wheel zoom direction", _zoom);
    }

    private void PaintCheck(Graphics g, RectangleF boxRect, RectangleF rowRect, string label, bool on)
    {
        var b = ViewRect(boxRect);
        if (on)
        {
            ChromeStyle.Box(g, b, 3, ParametricTheme.Color("--accent"), ParametricTheme.Color("--accent"));
            ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon("check"), new RectangleF(b.X + 2, b.Y + 2, 11, 11), ParametricTheme.Color("--accent-text"));
        }
        else
        {
            ChromeStyle.Box(g, b, 3, ParametricTheme.Color("--panel"), ParametricTheme.Color("--border-strong"));
        }
        var r = ViewRect(rowRect);
        ChromeStyle.Text(g, label, ChromeStyle.Ui(13), ParametricTheme.Color("--text"), new RectangleF(r.X + 22, r.Y, r.Width - 22, r.Height), StringAlignment.Near);
    }
}
