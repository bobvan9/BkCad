// ERP web theme mirror: BkCad can follow its own light/dark appearance with an
// ERP theme. The enum values match ThemeType in the ERP system (BkErp.Shared).

using BkCad.App.Chrome;

namespace BkCad.App.Erp;

internal enum ErpTheme
{
    Default = 0,
    Skyblue = 1,
    Darkblue = 2,
    Teal = 3,
    Warm = 4,
    Grey = 5,
    Purple = 6,
    Indigo = 7,
    Pink = 8,
    Cyan = 9,
    Green = 10,
    Darkpurple = 11,
    Amber = 12,
    Dark = 13,
}

internal static class ErpThemes
{
    public static readonly ErpTheme[] All = Enum.GetValues<ErpTheme>();

    public static string Label(ErpTheme theme) => theme switch
    {
        ErpTheme.Default => "Classic white",
        ErpTheme.Skyblue => "Sky blue",
        ErpTheme.Darkblue => "Night blue",
        ErpTheme.Teal => "Clear teal",
        ErpTheme.Warm => "Warm orange",
        ErpTheme.Grey => "Minimal grey",
        ErpTheme.Purple => "Royal purple",
        ErpTheme.Indigo => "Deep indigo",
        ErpTheme.Pink => "Rose pink",
        ErpTheme.Cyan => "Wave cyan",
        ErpTheme.Green => "Forest green",
        ErpTheme.Darkpurple => "Night purple",
        ErpTheme.Amber => "Amber yellow",
        _ => "Starry black",
    };

    /// <summary>The body class the ERP page uses for the theme (empty for the default).</summary>
    public static string CssClass(ErpTheme theme) =>
        theme == ErpTheme.Default ? "" : theme.ToString().ToLowerInvariant();
}

internal readonly record struct ErpThemeSettings(bool FollowAppTheme, ErpTheme LightTheme, ErpTheme DarkTheme)
{
    public static readonly ErpThemeSettings Default = new(true, ErpTheme.Grey, ErpTheme.Dark);

    public ErpTheme Resolve(bool dark) => dark ? DarkTheme : LightTheme;

    public ErpThemeSettings Normalized() => new(
        FollowAppTheme,
        Enum.IsDefined(LightTheme) ? LightTheme : Default.LightTheme,
        Enum.IsDefined(DarkTheme) ? DarkTheme : Default.DarkTheme);
}

internal static class ErpThemeStore
{
    public static event Action<ErpThemeSettings>? Changed;

    public static ErpThemeSettings Load() => AppStore.LoadErpTheme();

    public static bool Save(ErpThemeSettings settings)
    {
        var next = settings.Normalized();
        var saved = AppStore.SaveErpTheme(next);
        if (saved) Changed?.Invoke(next);
        return saved;
    }
}
