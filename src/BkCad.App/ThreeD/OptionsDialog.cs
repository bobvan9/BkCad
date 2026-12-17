// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Options dialog: theme, default units, image quality and view options.

using System.Drawing.Drawing2D;
using System.Globalization;
using BkCad.App.Chrome;
using BkCad.App.Translate;
using BkCad.Editor;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Model;

namespace BkCad.App.ThreeD;

internal sealed class OptionsDialog : ThreeDFormDialog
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
    private readonly ThreeDCommandRegistry _commands;

    private string _theme = "system";
    private string _units = "MMGS";
    private int _quality = 1;
    private bool _zoom;
    private HotkeyGesture _hotkey;
    private bool _hotkeyCapture;
    private string? _hotkeyError;

    private RectangleF _themeLabelRect, _segRect, _unitsLabelRect, _unitsRect, _qualityLabelRect, _qualityRect;
    private RectangleF _zoomRowRect, _zoomBoxRect;
    private RectangleF _hotkeyLabelRect, _hotkeyRect, _hotkeyResetRect, _hotkeyHintRect;
    private readonly RectangleF[] _segRects = new RectangleF[3];

    public OptionsDialog(Func<Settings> getSettings, Action<Func<Settings, Settings>> changeSettings, Action saveSettings,
        Func<string> getTheme, Action<string> setTheme, ThreeDCommandRegistry commands)
        : base(Loc.T("Options"), wide: false, new FootSpec(Loc.T("Done"), "ok", primary: true))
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
        _zoom = s.InvertZoom;
        _theme = _getTheme();
        _hotkey = ScreenTranslateHotkey.Current;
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
        ScreenTranslateHotkey.BeginEdit();
        if (!ScreenTranslateHotkey.CurrentAvailable)
            _hotkeyError = Loc.T("This shortcut is already in use by another application.");
    }

    protected override void OnDialogClosed()
    {
        _commands.Changed -= OnCommandsChanged;
        _save();
        ScreenTranslateHotkey.EndEdit();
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
        if (_hotkeyCapture && id != "hotkey")
        {
            _hotkeyCapture = false;
            _hotkeyError = null;
            Invalidate();
        }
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
        else if (id == "chk:zoom")
        {
            _zoom = !_zoom;
            Change(s => s with { InvertZoom = _zoom });
            Invalidate();
        }
        else if (id == "hotkey")
        {
            _hotkeyCapture = true;
            _hotkeyError = null;
            Invalidate();
        }
        else if (id == "hotkeyReset")
        {
            if (TrySetHotkey(ScreenTranslateHotkey.Default)) _hotkeyCapture = false;
            Invalidate();
        }
    }

    private bool TrySetHotkey(HotkeyGesture gesture)
    {
        if (!ScreenTranslateHotkey.CommitEdit(gesture))
        {
            _hotkeyError = Loc.T("This shortcut is already in use by another application.");
            return false;
        }
        _hotkey = gesture;
        _hotkeyError = null;
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_hotkeyCapture) return base.ProcessCmdKey(ref msg, keyData);
        var vk = (uint)(keyData & Keys.KeyCode);
        if (!HotkeyGesture.IsModifierKey(vk))
        {
            var mods = HotkeyGesture.FromModifierKeys(System.Windows.Input.Keyboard.Modifiers);
            if (vk == 0x1B && mods == 0)
            {
                _hotkeyCapture = false;
                _hotkeyError = null;
                Invalidate();
            }
            else if (vk == 0x08 && mods == 0)
            {
                if (TrySetHotkey(ScreenTranslateHotkey.Default)) _hotkeyCapture = false;
                Invalidate();
            }
            else
            {
                var candidate = new HotkeyGesture(mods, vk);
                if (!candidate.IsValid)
                {
                    _hotkeyError = Loc.T("Include Ctrl, Alt or Win.");
                    Invalidate();
                }
                else
                {
                    if (TrySetHotkey(candidate)) _hotkeyCapture = false;
                    Invalidate();
                }
            }
        }
        return true;
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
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
        _zoomRowRect = new RectangleF(0, y, contentW, 18.2f);
        _zoomBoxRect = new RectangleF(0, y + (18.2f - 15) / 2, 15, 15);
        AddHit("chk:zoom", _zoomRowRect);
        y += 18.2f + 12f;
        _hotkeyLabelRect = new RectangleF(0, y, contentW, 18.2f);
        y += 18.2f;
        var resetW = (float)Math.Ceiling(ChromeStyle.Measure(g, "Reset", font).Width) + 22;
        _hotkeyResetRect = new RectangleF(contentW - resetW, y, resetW, 28);
        AddHit("hotkeyReset", _hotkeyResetRect);
        _hotkeyRect = new RectangleF(0, y, Math.Max(80, contentW - resetW - 6), 28);
        AddHit("hotkey", _hotkeyRect);
        y += 28 + 6;
        _hotkeyHintRect = new RectangleF(0, y, contentW, 16f);
        y += 16f;
        ContentH = y;
    }

    protected override void PaintBody(UiGraphics g)
    {
        var labelFont = ChromeStyle.Ui(12);
        var font = ChromeStyle.Ui(13);
        var boldFont = ChromeStyle.Ui(13, bold: true);
        ChromeStyle.Text(g, "Theme", labelFont, ThreeDTheme.Color("--text-2"), ViewRect(_themeLabelRect), StringAlignment.Near);

        var seg = ViewRect(_segRect);
        using (var clip = ChromeStyle.Round(seg, 5))
        {
            var saved = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            using (var brush = new SolidBrush(ThreeDTheme.Color("--accent-weak")))
            {
                for (var i = 0; i < Themes.Length; i++)
                    if (_theme == Themes[i].Value) g.FillRectangle(brush, ViewRect(_segRects[i]));
            }
            g.Restore(saved);
        }
        ChromeStyle.Stroke(g, seg, 5, ThreeDTheme.Color("--border-strong"));
        using (var pen = new Pen(ThreeDTheme.Color("--border-strong")))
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
            var color = ThreeDTheme.Color(pressed ? "--accent-on-weak" : "--text-2");
            ChromeStyle.Icon(g, ThreeDWorkspace.ThreeDIcon(Themes[i].Icon), new RectangleF(br.X + 10, br.Y + 6, 16, 16), color);
            ChromeStyle.Text(g, Themes[i].Label, pressed ? boldFont : font, color,
                new RectangleF(br.X + 31, br.Y, br.Width - 31, 28), StringAlignment.Near, ellipsis: false);
        }

        ChromeStyle.Text(g, "Default units", labelFont, ThreeDTheme.Color("--text-2"), ViewRect(_unitsLabelRect), StringAlignment.Near);
        var unitsLabel = Enum.TryParse<UnitSystem>(_units, out var u) ? Units.UNIT_SYSTEMS[u].Label : _units;
        PaintSelectBox(g, _unitsRect, unitsLabel);
        ChromeStyle.Text(g, "Image quality", labelFont, ThreeDTheme.Color("--text-2"), ViewRect(_qualityLabelRect), StringAlignment.Near);
        PaintSelectBox(g, _qualityRect, QualityText());
        PaintCheck(g, _zoomBoxRect, _zoomRowRect, "Reverse mouse wheel zoom direction", _zoom);

        ChromeStyle.Text(g, "Screen translate shortcut", labelFont, ThreeDTheme.Color("--text-2"), ViewRect(_hotkeyLabelRect), StringAlignment.Near);
        var hotkeyBox = ViewRect(_hotkeyRect);
        ChromeStyle.Box(g, hotkeyBox, 3, ThreeDTheme.Color("--panel"),
            ThreeDTheme.Color(_hotkeyCapture ? "--accent" : "--border-strong"));
        ChromeStyle.Text(g, _hotkeyCapture ? "Press a shortcut..." : _hotkey.Format(), font,
            ThreeDTheme.Color(_hotkeyCapture ? "--text-2" : "--text"),
            new RectangleF(hotkeyBox.X + 8, hotkeyBox.Y, Math.Max(0, hotkeyBox.Width - 16), hotkeyBox.Height), StringAlignment.Near);
        var resetBox = ViewRect(_hotkeyResetRect);
        ChromeStyle.Box(g, resetBox, 3, ThreeDTheme.Color(IsHover("hotkeyReset") ? "--hover" : "--panel"), ThreeDTheme.Color("--border-strong"));
        ChromeStyle.Text(g, "Reset", font, ThreeDTheme.Color("--text"), resetBox, StringAlignment.Center);
        var hint = _hotkeyError ?? "Click the box and press a new key combination.";
        ChromeStyle.Text(g, hint, ChromeStyle.Ui(11.5f), ThreeDTheme.Color(_hotkeyError != null ? "--danger" : "--text-2"),
            ViewRect(_hotkeyHintRect), StringAlignment.Near);
    }

    private void PaintCheck(UiGraphics g, RectangleF boxRect, RectangleF rowRect, string label, bool on)
    {
        var b = ViewRect(boxRect);
        if (on)
        {
            ChromeStyle.Box(g, b, 3, ThreeDTheme.Color("--accent"), ThreeDTheme.Color("--accent"));
            ChromeStyle.Icon(g, ThreeDWorkspace.ThreeDIcon("check"), new RectangleF(b.X + 2, b.Y + 2, 11, 11), ThreeDTheme.Color("--accent-text"));
        }
        else
        {
            ChromeStyle.Box(g, b, 3, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border-strong"));
        }
        var r = ViewRect(rowRect);
        ChromeStyle.Text(g, label, ChromeStyle.Ui(13), ThreeDTheme.Color("--text"), new RectangleF(r.X + 22, r.Y, r.Width - 22, r.Height), StringAlignment.Near);
    }
}
