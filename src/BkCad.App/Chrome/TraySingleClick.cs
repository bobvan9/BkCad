// Tray-icon single-click target (Options > General): the most recent window
// (default), the main window, or one workspace. The double-click setting stays
// independent, so a single click and a double-click can open two different
// places.

namespace BkCad.App.Chrome;

internal enum TraySingleClickTarget
{
    RecentWindow,
    MainWindow,
    Erp,
    Pdf,
    Pic,
    TwoD,
    ThreeD,
    Mail,
    Remote,
}

internal static class TraySingleClick
{
    private static readonly TraySingleClickTarget[] Order =
    {
        TraySingleClickTarget.RecentWindow, TraySingleClickTarget.MainWindow,
        TraySingleClickTarget.Erp, TraySingleClickTarget.Mail, TraySingleClickTarget.Pdf,
        TraySingleClickTarget.Pic, TraySingleClickTarget.TwoD,
        TraySingleClickTarget.Remote,
    };

    private static TraySingleClickTarget _target = TraySingleClickTarget.RecentWindow;

    public static IReadOnlyList<TraySingleClickTarget> All => Order;

    public static TraySingleClickTarget Target => _target;

    public static ModuleKind? WorkspaceOf(TraySingleClickTarget target) => target switch
    {
        TraySingleClickTarget.Erp => ModuleKind.Erp,
        TraySingleClickTarget.Pdf => ModuleKind.Pdf,
        TraySingleClickTarget.Pic => ModuleKind.Pic,
        TraySingleClickTarget.TwoD => ModuleKind.TwoD,
        TraySingleClickTarget.ThreeD => ModuleKind.ThreeD,
        TraySingleClickTarget.Mail => ModuleKind.Mail,
        TraySingleClickTarget.Remote => ModuleKind.Remote,
        _ => null,
    };

    public static AppModule? ModuleOf(TraySingleClickTarget target) =>
        WorkspaceOf(target) is { } kind ? TrayDoubleClick.ModuleOf(kind) : null;

    public static string Key(TraySingleClickTarget target)
    {
        if (target == TraySingleClickTarget.RecentWindow) return "recent";
        if (target == TraySingleClickTarget.MainWindow) return "main";
        return WorkspaceOf(target) is { } kind ? TrayDoubleClick.Key(kind) : "recent";
    }

    public static string Label(TraySingleClickTarget target) => target switch
    {
        TraySingleClickTarget.RecentWindow => "Recent window",
        TraySingleClickTarget.MainWindow => "Main window",
        _ => WorkspaceOf(target) is { } kind ? TrayDoubleClick.Label(kind) : "Recent window",
    };

    public static bool IsAvailable(TraySingleClickTarget target) =>
        WorkspaceOf(target) is not { } kind || TrayDoubleClick.IsAvailable(kind);

    /// <summary>The configured target when it can currently be opened; an unavailable workspace falls back to the recent window.</summary>
    public static TraySingleClickTarget ResolveTarget() =>
        IsAvailable(_target) ? _target : TraySingleClickTarget.RecentWindow;

    public static bool TryParse(string? key, out TraySingleClickTarget target)
    {
        if (string.Equals(key, "3d", StringComparison.OrdinalIgnoreCase))
        {
            target = TraySingleClickTarget.ThreeD;
            return true;
        }
        foreach (var candidate in Order)
        {
            if (!string.Equals(Key(candidate), key, StringComparison.OrdinalIgnoreCase)) continue;
            target = candidate;
            return true;
        }
        target = TraySingleClickTarget.RecentWindow;
        return false;
    }

    public static string NormalizeKey(string? key) =>
        TryParse(key, out var target) ? Key(target) : Key(TraySingleClickTarget.RecentWindow);

    public static void Load() =>
        _target = TryParse(AppStore.LoadTraySingleClick(), out var target)
            ? target
            : TraySingleClickTarget.RecentWindow;

    public static void Save(TraySingleClickTarget target)
    {
        _target = Array.IndexOf(Order, target) >= 0 ? target : TraySingleClickTarget.RecentWindow;
        AppStore.SaveTraySingleClick(Key(_target));
    }

    public static void SetForTests(TraySingleClickTarget target) =>
        _target = Array.IndexOf(Order, target) >= 0 ? target : TraySingleClickTarget.RecentWindow;

    /// <summary>
    /// Whether a single click has to wait for the double-click time before acting,
    /// so the shell can tell the two gestures apart. The wait is only needed when
    /// the single-click and double-click actions can differ.
    /// </summary>
    public static bool NeedsDelay(TraySingleClickTarget single, ModuleKind? doubleWorkspace, bool mainDiffersFromRecent)
    {
        if (doubleWorkspace is { } workspace) return WorkspaceOf(single) != workspace;
        return single switch
        {
            TraySingleClickTarget.MainWindow => false,
            TraySingleClickTarget.RecentWindow => mainDiffersFromRecent,
            _ => true,
        };
    }
}
