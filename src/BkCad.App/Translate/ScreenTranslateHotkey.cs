// User-configurable global shortcuts for the translators (screenshot capture
// and the translation window). Each gesture is stored as text under the app
// data directory and registered on the tray window, which receives WM_HOTKEY.

using System.Globalization;
using System.Runtime.InteropServices;
using BkCad.App.Chrome;

namespace BkCad.App.Translate;

/// <summary>Modifier flags (RegisterHotKey MOD_*) plus a virtual-key code.</summary>
internal readonly record struct HotkeyGesture(uint Modifiers, uint Key)
{
    public const uint ModAlt = 0x1;
    public const uint ModControl = 0x2;
    public const uint ModShift = 0x4;
    public const uint ModWin = 0x8;

    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Backspace"] = 0x08,
        ["Insert"] = 0x2D, ["Delete"] = 0x2E, ["Home"] = 0x24, ["End"] = 0x23,
        ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["PrintScreen"] = 0x2C, ["Pause"] = 0x13, ["ScrollLock"] = 0x91,
        ["Num0"] = 0x60, ["Num1"] = 0x61, ["Num2"] = 0x62, ["Num3"] = 0x63, ["Num4"] = 0x64,
        ["Num5"] = 0x65, ["Num6"] = 0x66, ["Num7"] = 0x67, ["Num8"] = 0x68, ["Num9"] = 0x69,
        [";"] = 0xBA, ["="] = 0xBB, [","] = 0xBC, ["-"] = 0xBD, ["."] = 0xBE, ["/"] = 0xBF,
        ["`"] = 0xC0, ["["] = 0xDB, ["\\"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE,
    };

    private static readonly Dictionary<uint, string> KeyNames =
        NamedKeys.ToDictionary(p => p.Value, p => char.IsLetter(p.Key[0]) ? char.ToUpperInvariant(p.Key[0]) + p.Key[1..] : p.Key);

    public bool IsEmpty => Key == 0;

    /// <summary>
    /// RegisterHotKey accepts it: a known non-modifier key plus Ctrl, Alt or Win.
    /// Shift alone is rejected because Shift+letter would swallow normal typing.
    /// </summary>
    public bool IsValid => Key != 0 && (Modifiers & (ModAlt | ModControl | ModWin)) != 0 && !IsModifierKey(Key) && KeyName(Key) != null;

    public string Format()
    {
        var parts = new List<string>(5);
        if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((Modifiers & ModShift) != 0) parts.Add("Shift");
        if ((Modifiers & ModWin) != 0) parts.Add("Win");
        parts.Add(KeyName(Key) ?? Key.ToString("X2", CultureInfo.InvariantCulture));
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        uint mods = 0;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    mods |= ModControl;
                    break;
                case "ALT":
                    mods |= ModAlt;
                    break;
                case "SHIFT":
                    mods |= ModShift;
                    break;
                case "WIN":
                case "WINDOWS":
                    mods |= ModWin;
                    break;
                default:
                    return false;
            }
        }
        var key = ParseKey(parts[^1]);
        if (key == 0) return false;
        var g = new HotkeyGesture(mods, key);
        if (!g.IsValid) return false;
        gesture = g;
        return true;
    }

    public static uint FromModifierKeys(System.Windows.Input.ModifierKeys mods)
    {
        uint bits = 0;
        if ((mods & System.Windows.Input.ModifierKeys.Control) != 0) bits |= ModControl;
        if ((mods & System.Windows.Input.ModifierKeys.Alt) != 0) bits |= ModAlt;
        if ((mods & System.Windows.Input.ModifierKeys.Shift) != 0) bits |= ModShift;
        if ((mods & System.Windows.Input.ModifierKeys.Windows) != 0) bits |= ModWin;
        return bits;
    }

    public static bool IsModifierKey(uint vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C || vk is >= 0xA0 and <= 0xA5;

    internal static string? KeyName(uint key)
    {
        if (key is >= 0x41 and <= 0x5A) return ((char)key).ToString();
        if (key is >= 0x30 and <= 0x39) return ((char)key).ToString();
        if (key is >= 0x70 and <= 0x87) return "F" + (key - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
        return KeyNames.TryGetValue(key, out var name) ? name : null;
    }

    private static uint ParseKey(string token)
    {
        if (token.Length == 1)
        {
            var c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z') return c;
            if (c is >= '0' and <= '9') return c;
        }
        if (token.Length is 2 or 3 && (token[0] is 'F' or 'f') &&
            int.TryParse(token[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 24)
            return (uint)(0x70 + n - 1);
        return NamedKeys.TryGetValue(token, out var vk) ? vk : 0;
    }
}

/// <summary>One global shortcut slot: persistence, registration and the edit session used by Options.</summary>
internal sealed class HotkeySlot
{
    private const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private readonly int _id;
    private readonly HotkeyGesture _default;
    private readonly Func<string?> _load;
    private readonly Action<string> _save;
    private readonly string _logName;
    private IntPtr _hwnd;
    private bool _registered;
    private bool _loaded;
    private bool _enabled = true;
    private int _editing;

    public HotkeySlot(int id, HotkeyGesture defaultGesture, Func<string?> load, Action<string> save, string logName)
    {
        _id = id;
        _default = defaultGesture;
        _load = load;
        _save = save;
        _logName = logName;
        Current = defaultGesture;
    }

    public int HotkeyId => _id;

    public HotkeyGesture Default => _default;

    public HotkeyGesture Current { get; private set; }

    /// <summary>False when registering the current shortcut was refused (another application owns it).</summary>
    public bool CurrentAvailable { get; private set; } = true;

    /// <summary>Reads the saved shortcut (the default when missing or damaged).</summary>
    public void Load()
    {
        _loaded = true;
        Current = HotkeyGesture.TryParse(_load(), out var g) ? g : _default;
    }

    /// <summary>Re-reads the saved shortcut and switch state after a roamed configuration arrived.</summary>
    public void Reload()
    {
        if (_registered) Unregister();
        Load();
        if (_editing > 0)
        {
            if (_hwnd != IntPtr.Zero) CurrentAvailable = _enabled ? Probe(Current) : true;
            return;
        }
        CurrentAvailable = _hwnd != IntPtr.Zero && _enabled ? TryRegister(Current) : true;
    }

    /// <summary>Starts global registration on the tray window's handle.</summary>
    public void Attach(IntPtr hwnd)
    {
        if (!_loaded) Load();
        _hwnd = hwnd;
        if (_editing == 0 && !_registered) CurrentAvailable = _enabled ? TryRegister(Current) : true;
    }

    public void Detach()
    {
        Unregister();
        _hwnd = IntPtr.Zero;
    }

    /// <summary>Releases or restores the global registration when the translate switch is flipped.</summary>
    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (!enabled)
        {
            Unregister();
            CurrentAvailable = true;
            return;
        }
        if (_hwnd == IntPtr.Zero) return;
        if (_editing > 0) CurrentAvailable = Probe(Current);
        else if (!_registered) CurrentAvailable = TryRegister(Current);
    }

    /// <summary>
    /// Suspends the shortcut while an Options dialog is open so it neither fires
    /// over the dialog nor swallows the combination the user is trying to record.
    /// </summary>
    public void BeginEdit()
    {
        _editing++;
        if (_editing != 1) return;
        Unregister();
        if (_hwnd != IntPtr.Zero) CurrentAvailable = _enabled ? Probe(Current) : true;
    }

    /// <summary>
    /// Proposes a new shortcut from an editing session (or directly when none is
    /// open). Checks the global registration, then saves and adopts the gesture.
    /// The shortcut stays suspended until <see cref="EndEdit"/> if a dialog is open.
    /// Returns false when another application already owns the combination.
    /// </summary>
    public bool CommitEdit(HotkeyGesture gesture)
    {
        if (!gesture.IsValid) return false;
        var same = gesture == Current;
        if (_enabled && _hwnd != IntPtr.Zero && (_editing > 0 || !same))
        {
            if (_editing > 0)
            {
                // No hotkey is held right now: probe the slot and hand it back.
                if (!Probe(gesture)) return false;
            }
            else
            {
                var old = Current;
                Unregister();
                if (!TryRegister(gesture))
                {
                    TryRegister(old);
                    return false;
                }
            }
        }
        CurrentAvailable = true;
        if (!same)
        {
            Current = gesture;
            _save(gesture.Format());
        }
        return true;
    }

    /// <summary>Ends an editing session and restores global registration of the current shortcut.</summary>
    public void EndEdit()
    {
        if (_editing == 0) return;
        _editing--;
        if (_editing == 0 && _hwnd != IntPtr.Zero && !_registered)
            CurrentAvailable = _enabled ? TryRegister(Current) : true;
    }

    private bool Probe(HotkeyGesture g)
    {
        if (_hwnd == IntPtr.Zero) return true;
        if (!g.IsValid) return false;
        if (!RegisterHotKey(_hwnd, _id, g.Modifiers | MOD_NOREPEAT, g.Key)) return false;
        try { UnregisterHotKey(_hwnd, _id); }
        catch (Exception ex)
        {
            AppLog.Warn($"{_logName}: test registration could not be unregistered.", ex);
        }
        return true;
    }

    private bool TryRegister(HotkeyGesture g)
    {
        if (_hwnd == IntPtr.Zero) return true;
        if (!g.IsValid) return false;
        try
        {
            if (!RegisterHotKey(_hwnd, _id, g.Modifiers | MOD_NOREPEAT, g.Key)) return false;
            _registered = true;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{_logName}: {g.Modifiers}+{g.Key} could not be registered.", ex);
            return false;
        }
    }

    private void Unregister()
    {
        if (!_registered) return;
        _registered = false;
        try { UnregisterHotKey(_hwnd, _id); }
        catch (Exception ex)
        {
            AppLog.Warn($"{_logName}: unregister failed.", ex);
        }
    }
}

/// <summary>Process-wide screenshot translate shortcut: persistence and global registration.</summary>
internal static class ScreenTranslateHotkey
{
    internal const int HotkeyId = 0x7A54;

    internal static readonly HotkeySlot Slot = new(
        HotkeyId,
        new HotkeyGesture(HotkeyGesture.ModAlt, 0x44), // Alt+D
        AppStore.LoadHotkey,
        text => AppStore.SaveHotkey(text),
        "Translate hotkey");

    public static HotkeyGesture Default => Slot.Default;

    public static HotkeyGesture Current => Slot.Current;

    /// <summary>False when registering the current shortcut was refused (another application owns it).</summary>
    public static bool CurrentAvailable => Slot.CurrentAvailable;

    /// <summary>Reads the saved shortcut (default Alt+D when missing or damaged).</summary>
    public static void Load() => Slot.Load();

    /// <summary>Re-reads the saved shortcut and switch state after a roamed configuration arrived.</summary>
    public static void Reload() => Slot.Reload();

    /// <summary>Starts global registration on the tray window's handle.</summary>
    public static void Attach(IntPtr hwnd) => Slot.Attach(hwnd);

    public static void Detach() => Slot.Detach();

    /// <summary>Releases or restores the global registration when the screen translate switch is flipped.</summary>
    public static void SetEnabled(bool enabled) => Slot.SetEnabled(enabled);

    /// <summary>
    /// Suspends the shortcut while an Options dialog is open so it neither fires
    /// over the dialog nor swallows the combination the user is trying to record.
    /// </summary>
    public static void BeginEdit() => Slot.BeginEdit();

    /// <summary>
    /// Proposes a new shortcut from an editing session (or directly when none is
    /// open). Checks the global registration, then saves and adopts the gesture.
    /// The shortcut stays suspended until <see cref="EndEdit"/> if a dialog is open.
    /// Returns false when another application already owns the combination.
    /// </summary>
    public static bool CommitEdit(HotkeyGesture gesture) => Slot.CommitEdit(gesture);

    /// <summary>Ends an editing session and restores global registration of the current shortcut.</summary>
    public static void EndEdit() => Slot.EndEdit();
}

/// <summary>Process-wide translation window shortcut: persistence and global registration.</summary>
internal static class TranslateWindowHotkey
{
    internal const int HotkeyId = 0x7A55;

    internal static readonly HotkeySlot Slot = new(
        HotkeyId,
        new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, 0x54), // Ctrl+Alt+T
        AppStore.LoadWindowHotkey,
        text => AppStore.SaveWindowHotkey(text),
        "Translate window hotkey");

    public static HotkeyGesture Default => Slot.Default;

    public static HotkeyGesture Current => Slot.Current;

    /// <summary>False when registering the current shortcut was refused (another application owns it).</summary>
    public static bool CurrentAvailable => Slot.CurrentAvailable;

    /// <summary>Reads the saved shortcut (default Ctrl+Alt+T when missing or damaged).</summary>
    public static void Load() => Slot.Load();

    /// <summary>Re-reads the saved shortcut and switch state after a roamed configuration arrived.</summary>
    public static void Reload() => Slot.Reload();

    /// <summary>Starts global registration on the tray window's handle.</summary>
    public static void Attach(IntPtr hwnd) => Slot.Attach(hwnd);

    public static void Detach() => Slot.Detach();

    /// <summary>Releases or restores the global registration when the translate switch is flipped.</summary>
    public static void SetEnabled(bool enabled) => Slot.SetEnabled(enabled);

    /// <summary>
    /// Suspends the shortcut while an Options dialog is open so it neither fires
    /// over the dialog nor swallows the combination the user is trying to record.
    /// </summary>
    public static void BeginEdit() => Slot.BeginEdit();

    /// <summary>
    /// Proposes a new shortcut from an editing session (or directly when none is
    /// open). Checks the global registration, then saves and adopts the gesture.
    /// The shortcut stays suspended until <see cref="EndEdit"/> if a dialog is open.
    /// Returns false when another application already owns the combination.
    /// </summary>
    public static bool CommitEdit(HotkeyGesture gesture) => Slot.CommitEdit(gesture);

    /// <summary>Ends an editing session and restores global registration of the current shortcut.</summary>
    public static void EndEdit() => Slot.EndEdit();
}
