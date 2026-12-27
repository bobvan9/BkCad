// User-configurable global shortcut for the built-in screenshot-to-clipboard
// tool: persistence and global registration on the tray window.

using BkCad.App.Translate;

namespace BkCad.App.Chrome;

internal static class ScreenshotHotkey
{
    internal const int HotkeyId = 0x7A56;

    internal static readonly HotkeySlot Slot = new(
        HotkeyId,
        new HotkeyGesture(HotkeyGesture.ModAlt, 0x58), // Alt+X
        AppStore.LoadScreenshotHotkey,
        text => AppStore.SaveScreenshotHotkey(text),
        "Screenshot hotkey");

    public static HotkeyGesture Default => Slot.Default;

    public static HotkeyGesture Current => Slot.Current;

    /// <summary>False when registering the current shortcut was refused (another application owns it).</summary>
    public static bool CurrentAvailable => Slot.CurrentAvailable;

    /// <summary>Reads the saved shortcut (default Alt+X when missing or damaged).</summary>
    public static void Load() => Slot.Load();

    /// <summary>Re-reads the saved shortcut after a roamed configuration arrived.</summary>
    public static void Reload() => Slot.Reload();

    /// <summary>Starts global registration on the tray window's handle.</summary>
    public static void Attach(IntPtr hwnd) => Slot.Attach(hwnd);

    public static void Detach() => Slot.Detach();

    /// <summary>
    /// Suspends the shortcut while an Options dialog is open so it neither fires
    /// over the dialog nor swallows the combination the user is trying to record.
    /// </summary>
    public static void BeginEdit() => Slot.BeginEdit();

    /// <summary>
    /// Proposes a new shortcut from an editing session (or directly when none is
    /// open). Checks the global registration, then saves and adopts the gesture.
    /// Returns false when another application already owns the combination.
    /// </summary>
    public static bool CommitEdit(HotkeyGesture gesture) => Slot.CommitEdit(gesture);

    /// <summary>Ends an editing session and restores global registration of the current shortcut.</summary>
    public static void EndEdit() => Slot.EndEdit();
}
