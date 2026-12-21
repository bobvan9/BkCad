// Shortcut capture box for the Options dialog: click (or focus and press
// Enter/Space), then press the new key combination. Esc cancels; Backspace
// restores the default shortcut.

using BkCad.App.Translate;
using BkCad.Editor;
using WpfKey = System.Windows.Input.Key;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfKeyboard = System.Windows.Input.Keyboard;
using WpfModifierKeys = System.Windows.Input.ModifierKeys;
using WpfSize = System.Windows.Size;

namespace BkCad.App.Chrome;

internal sealed class HotkeyBox : Control
{
    private readonly HotkeyGesture _defaultGesture;
    private HotkeyGesture _gesture;
    private bool _recording;
    private bool _warn;
    private bool _hot;

    public HotkeyBox(HotkeyGesture gesture, HotkeyGesture? defaultGesture = null)
    {
        _gesture = gesture;
        _defaultGesture = defaultGesture ?? ScreenTranslateHotkey.Default;
        TabStop = true;
        AccessibleName = Loc.T("Shortcut");
        IsEnabledChanged += (_, _) =>
        {
            if (!Enabled)
            {
                _recording = false;
                _warn = false;
                _hot = false;
            }
            InvalidateVisual();
        };
    }

    public event EventHandler? GestureChanged;

    public HotkeyGesture Gesture
    {
        get => _gesture;
        set => SetGesture(value);
    }

    private void SetGesture(HotkeyGesture gesture)
    {
        if (_gesture == gesture) return;
        _gesture = gesture;
        InvalidateVisual();
        GestureChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BeginRecording()
    {
        if (_recording) return;
        _recording = true;
        _warn = false;
        InvalidateVisual();
    }

    private void CancelRecording()
    {
        if (!_recording && !_warn) return;
        _recording = false;
        _warn = false;
        InvalidateVisual();
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize) =>
        ClampDesired(_wSet ? _w : 160, _hSet ? _h : 24);

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        var disabled = !Enabled;
        var fill = disabled ? t.BgApp : BackColor;
        if (fill.A == 0) fill = _recording ? t.BgActive : t.BgInput;
        using (var b = new SolidBrush(fill)) g.FillRectangle(b, 0, 0, w, h);
        var border = disabled ? t.Border : _warn ? t.Danger : _recording ? t.Accent : _hot || Focused ? t.BorderStrong : t.Border;
        using (var pen = new Pen(border, 1f)) g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);
        var text = !disabled && _recording ? (_warn ? "Include Ctrl, Alt or Win." : "Press a shortcut...") : _gesture.Format();
        var color = disabled ? t.FgMuted : _warn ? t.Danger : _recording ? t.FgMuted : ForeColor;
        ChromeStyle.Text(g, text, Font, color, new RectangleF(8, 0, Math.Max(0, w - 14), h), ContentAlignment.MiddleLeft, false, true);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!Enabled)
        {
            _hot = false;
            Cursor = Cursors.Default;
            return;
        }
        _hot = true;
        Cursor = Cursors.Hand;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hot = false;
        Cursor = Cursors.Default;
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && Enabled) BeginRecording();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        CancelRecording();
    }

    protected override void OnKeyDown(WpfKeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled || e.Handled) return;
        if (!_recording)
        {
            if (e.Key is WpfKey.Enter or WpfKey.Space)
            {
                BeginRecording();
                e.Handled = true;
            }
            return;
        }
        var key = e.Key == WpfKey.System ? e.SystemKey : e.Key;
        var vk = (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
        if (HotkeyGesture.IsModifierKey(vk))
        {
            e.Handled = true;
            return;
        }
        var mods = WpfKeyboard.Modifiers;
        if (key == WpfKey.Escape && mods == WpfModifierKeys.None)
        {
            CancelRecording();
            e.Handled = true;
            return;
        }
        var bits = HotkeyGesture.FromModifierKeys(mods);
        if (key == WpfKey.Back && bits == 0)
        {
            CancelRecording();
            SetGesture(_defaultGesture);
            e.Handled = true;
            return;
        }
        // A bare Tab keeps its focus-navigation meaning; losing focus cancels recording.
        if (key == WpfKey.Tab && bits == 0) return;
        var candidate = new HotkeyGesture(bits, vk);
        if (!candidate.IsValid)
        {
            _warn = true;
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        _recording = false;
        _warn = false;
        SetGesture(candidate);
        e.Handled = true;
    }
}
