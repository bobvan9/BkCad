// Display-time localization for the shell. The ported code keeps the
// reference's English strings as the canonical text (the headless tests
// assert them verbatim); Loc.T maps them to the current language when the
// UI draws or logs them.

using System.Globalization;

namespace BkCad.Editor;

public enum Lang
{
    En,
    Zh,
}

public static class Loc
{
    public static Lang Current { get; private set; } = Lang.En;

    public static bool IsZh => Current == Lang.Zh;

    /// <summary>Raised after the language changed; the shell retranslates its controls.</summary>
    public static event Action? Changed;

    public static void Set(Lang lang)
    {
        if (lang == Current) return;
        Current = lang;
        Changed?.Invoke();
    }

    public static string Code(Lang lang) => lang == Lang.Zh ? "zh" : "en";

    public static Lang FromCode(string? code) => code == "zh" ? Lang.Zh : Lang.En;

    /// <summary>Translate a whole UI string; unknown strings pass through.</summary>
    public static string T(string text) =>
        text.Length > 0 && Current == Lang.Zh && TranslationsZh.Map.TryGetValue(text, out var zh) ? zh : text;

    /// <summary>Translate a format template, then fill in the arguments.</summary>
    public static string F(string template, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, T(template), args);
}
