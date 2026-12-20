// Tray-menu tool switches (Options > General): a turned-off tool is hidden
// from the tray context menu only; the start page keeps its buttons and they
// still launch the tool.

namespace BkCad.App.Chrome;

internal enum TrayTool
{
    Screenshot,
    OnlineTranslate,
    Notepad,
    Calculator,
}

internal static class TrayTools
{
    private static readonly TrayTool[] Order =
    {
        TrayTool.Screenshot, TrayTool.OnlineTranslate, TrayTool.Notepad, TrayTool.Calculator,
    };

    private static HashSet<TrayTool> _disabled = new();

    public static IReadOnlyList<TrayTool> All => Order;

    public static string Key(TrayTool tool) => tool switch
    {
        TrayTool.Screenshot => "screenshot",
        TrayTool.OnlineTranslate => "online-translate",
        TrayTool.Notepad => "notepad",
        _ => "calculator",
    };

    public static string Label(TrayTool tool) => tool switch
    {
        TrayTool.Screenshot => "Screenshot",
        TrayTool.OnlineTranslate => "Online translation",
        TrayTool.Notepad => "Notepad",
        _ => "Calculator",
    };

    public static bool IsEnabled(TrayTool tool) => !_disabled.Contains(tool);

    public static bool TryParse(string key, out TrayTool tool)
    {
        foreach (var t in Order)
        {
            if (!string.Equals(Key(t), key, StringComparison.OrdinalIgnoreCase)) continue;
            tool = t;
            return true;
        }
        tool = default;
        return false;
    }

    /// <summary>The known tool keys, de-duplicated, in display order.</summary>
    public static List<string> Normalize(IEnumerable<string> keys)
    {
        var set = new HashSet<TrayTool>();
        foreach (var key in keys)
            if (TryParse(key, out var tool)) set.Add(tool);
        return Order.Where(set.Contains).Select(Key).ToList();
    }

    /// <summary>Reads the saved switches from the local profile.</summary>
    public static void Load() => _disabled = FromKeys(AppStore.LoadDisabledTrayTools());

    /// <summary>Saves the switches; the tray menu is rebuilt on every open.</summary>
    public static void Save(IEnumerable<TrayTool> disabled)
    {
        var next = new HashSet<TrayTool>(disabled);
        AppStore.SaveDisabledTrayTools(Order.Where(next.Contains).Select(Key).ToList());
        _disabled = next;
    }

    /// <summary>Flips one tool's switch and persists the list; returns false when nothing changed.</summary>
    public static bool SetEnabled(TrayTool tool, bool enabled)
    {
        var changed = enabled ? _disabled.Remove(tool) : _disabled.Add(tool);
        if (!changed) return false;
        AppStore.SaveDisabledTrayTools(Order.Where(_disabled.Contains).Select(Key).ToList());
        return true;
    }

    /// <summary>Adopts a list of keys from the cloud payload.</summary>
    public static void SetKeys(IEnumerable<string> keys) => _disabled = FromKeys(keys);

    private static HashSet<TrayTool> FromKeys(IEnumerable<string> keys)
    {
        var set = new HashSet<TrayTool>();
        foreach (var key in keys)
            if (TryParse(key, out var tool)) set.Add(tool);
        return set;
    }
}
