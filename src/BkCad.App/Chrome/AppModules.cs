// Feature-module switches (Options > General > Modules): a turned-off module
// leaves the workspace switch, the start page, the tray menu, file opening and
// its shortcuts. The 2D workspace always stays on as the anchor every window
// can return to.

namespace BkCad.App.Chrome;

internal enum AppModule
{
    ThreeD,
    Pdf,
    Pic,
    Mail,
    Erp,
    Remote,
    Translate,
}

internal static class AppModules
{
    private static readonly AppModule[] Order =
    {
        AppModule.Pdf, AppModule.Pic, AppModule.Mail, AppModule.Erp, AppModule.Remote, AppModule.Translate,
    };

    private static HashSet<AppModule> _disabled = new();

    /// <summary>Raised after the switches change; listeners bring the UI in step.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<AppModule> All => Order;

    public static string Key(AppModule module) => module switch
    {
        AppModule.ThreeD => "3d",
        AppModule.Pdf => "pdf",
        AppModule.Pic => "pic",
        AppModule.Mail => "mail",
        AppModule.Erp => "erp",
        AppModule.Remote => "remote",
        _ => "translate",
    };

    public static string Label(AppModule module) => module switch
    {
        AppModule.ThreeD => "3D",
        AppModule.Pdf => "PDF",
        AppModule.Pic => "PIC",
        AppModule.Mail => "MAIL",
        AppModule.Erp => "ERP",
        AppModule.Remote => "REMOTE",
        _ => "Screen translate",
    };

    public static bool IsEnabled(AppModule module) => module != AppModule.ThreeD && !_disabled.Contains(module);

    public static bool TryParse(string key, out AppModule module)
    {
        foreach (var m in Order)
        {
            if (!string.Equals(Key(m), key, StringComparison.OrdinalIgnoreCase)) continue;
            module = m;
            return true;
        }
        module = default;
        return false;
    }

    /// <summary>The known module keys, de-duplicated, in display order.</summary>
    public static List<string> Normalize(IEnumerable<string> keys)
    {
        var set = new HashSet<AppModule>();
        foreach (var key in keys)
            if (TryParse(key, out var module)) set.Add(module);
        return Order.Where(set.Contains).Select(Key).ToList();
    }

    /// <summary>Reads the saved switches from the local profile.</summary>
    public static void Load() => SetDisabled(FromKeys(AppStore.LoadDisabledModules()));

    /// <summary>Saves the switches and tells everyone to bring its UI in step.</summary>
    public static void Save(IEnumerable<AppModule> disabled)
    {
        var next = new HashSet<AppModule>(disabled);
        AppStore.SaveDisabledModules(Order.Where(next.Contains).Select(Key).ToList());
        SetDisabled(next);
    }

    /// <summary>Adopts a list of keys from the cloud payload.</summary>
    public static void SetKeys(IEnumerable<string> keys) => SetDisabled(FromKeys(keys));

    private static HashSet<AppModule> FromKeys(IEnumerable<string> keys)
    {
        var set = new HashSet<AppModule>();
        foreach (var key in keys)
            if (TryParse(key, out var module)) set.Add(module);
        return set;
    }

    private static void SetDisabled(HashSet<AppModule> next)
    {
        if (next.SetEquals(_disabled)) return;
        _disabled = next;
        Changed?.Invoke();
    }
}
