// Tray-icon double-click target (Options > General): at most one workspace
// opens on a double-click; leaving none selected keeps the single-click
// behaviour of showing the most recent window.

using BkCad.App.Remote;

namespace BkCad.App.Chrome;

internal static class TrayDoubleClick
{
    private static readonly ModuleKind[] Order =
    {
        ModuleKind.Erp, ModuleKind.Mail, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.TwoD,
        ModuleKind.Remote,
    };

    private static ModuleKind? _target;

    public static IReadOnlyList<ModuleKind> All => Order;

    public static ModuleKind? Target => _target;

    public static string Key(ModuleKind kind) => kind switch
    {
        ModuleKind.Erp => "erp",
        ModuleKind.Pdf => "pdf",
        ModuleKind.Pic => "pic",
        ModuleKind.TwoD => "2d",
        ModuleKind.ThreeD => "3d",
        ModuleKind.Mail => "mail",
        _ => "remote",
    };

    public static string Label(ModuleKind kind) => kind switch
    {
        ModuleKind.Erp => "ERP",
        ModuleKind.Pdf => "PDF",
        ModuleKind.Pic => "PIC",
        ModuleKind.TwoD => "2D",
        ModuleKind.ThreeD => "3D",
        ModuleKind.Mail => "EMAIL",
        _ => "REMOTE",
    };

    public static AppModule? ModuleOf(ModuleKind kind) => kind switch
    {
        ModuleKind.Erp => AppModule.Erp,
        ModuleKind.Pdf => AppModule.Pdf,
        ModuleKind.Pic => AppModule.Pic,
        ModuleKind.ThreeD => AppModule.ThreeD,
        ModuleKind.Mail => AppModule.Mail,
        ModuleKind.Remote => AppModule.Remote,
        _ => null,
    };

    public static bool IsAvailable(ModuleKind kind)
    {
        if (Array.IndexOf(Order, kind) < 0) return false;
        if (kind == ModuleKind.Remote && !RemoteComponent.IsInstalled) return false;
        return ModuleOf(kind) is not { } module || AppModules.IsEnabled(module);
    }

    /// <summary>The configured target when it can currently be opened.</summary>
    public static ModuleKind? ResolveTarget() =>
        _target is { } target && IsAvailable(target) ? target : null;

    public static bool TryParse(string? key, out ModuleKind kind)
    {
        foreach (var candidate in Order)
        {
            if (!string.Equals(Key(candidate), key, StringComparison.OrdinalIgnoreCase)) continue;
            kind = candidate;
            return true;
        }
        if (string.Equals(key, "3d", StringComparison.OrdinalIgnoreCase))
        {
            kind = ModuleKind.ThreeD;
            return true;
        }
        kind = default;
        return false;
    }

    public static string? NormalizeKey(string? key) =>
        TryParse(key, out var kind) ? Key(kind) : null;

    public static string? KeyOf(ModuleKind? kind) => kind is { } target ? Key(target) : null;

    public static void Load() => _target = TryParse(AppStore.LoadTrayDoubleClick(), out var kind) ? kind : null;

    public static void Save(ModuleKind? target)
    {
        _target = target is { } kind && Array.IndexOf(Order, kind) >= 0 ? kind : null;
        AppStore.SaveTrayDoubleClick(KeyOf(_target));
    }

    public static void SetForTests(ModuleKind? target) =>
        _target = target is { } kind && Array.IndexOf(Order, kind) >= 0 ? kind : null;
}
