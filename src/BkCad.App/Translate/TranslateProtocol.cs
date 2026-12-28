using System.Globalization;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal sealed record TranslateLanguage(string Code, string Name);

/// <summary>Target languages and target selection rules shared by the translation window and settings.</summary>
internal static class TranslateProtocol
{
    public const string AutoTarget = "auto";
    public const string AutoTargetKey = "Auto (Chinese → English, otherwise → Chinese)";

    public static IReadOnlyList<TranslateLanguage> Languages { get; } =
    [
        new("zh", "Chinese (Simplified)"),
        new("en", "English"),
        new("ja", "Japanese"),
        new("ko", "Korean"),
        new("fr", "French"),
        new("de", "German"),
        new("es", "Spanish"),
        new("pt", "Portuguese"),
        new("ru", "Russian"),
        new("ar", "Arabic"),
        new("it", "Italian"),
        new("nl", "Dutch"),
        new("pl", "Polish"),
        new("ro", "Romanian"),
        new("sv", "Swedish"),
        new("da", "Danish"),
        new("nb", "Norwegian"),
        new("fi", "Finnish"),
        new("hu", "Hungarian"),
        new("cs", "Czech"),
        new("hr", "Croatian"),
        new("el", "Greek"),
        new("he", "Hebrew"),
        new("tr", "Turkish"),
        new("uk", "Ukrainian"),
        new("th", "Thai"),
        new("vi", "Vietnamese"),
        new("id", "Indonesian"),
        new("ms", "Malay"),
        new("tl", "Filipino"),
        new("hi", "Hindi"),
        new("zh-Hant", "Chinese (Traditional)"),
    ];

    public static bool IsKnownLanguage(string? code) => FindLanguage(code) is not null;

    public static string DisplayName(string? code, string serverName = "")
    {
        if (string.IsNullOrWhiteSpace(code)) return "";
        var trimmed = code.Trim();
        if (trimmed.Equals(AutoTarget, StringComparison.OrdinalIgnoreCase)) return Loc.T(AutoTargetKey);
        var language = FindLanguage(trimmed);
        if (language != null) return Loc.T(language.Name);
        return serverName.Length > 0 ? serverName : trimmed;
    }

    public static string NormalizeTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return AutoTarget;
        var trimmed = target.Trim();
        if (trimmed.Equals(AutoTarget, StringComparison.OrdinalIgnoreCase)) return AutoTarget;
        return FindLanguage(trimmed)?.Code ?? AutoTarget;
    }

    /// <summary>Automatic target for text: Chinese text goes to English, everything else to Simplified Chinese.</summary>
    public static string ResolveTextTarget(string? target, string text)
    {
        var normalized = NormalizeTarget(target);
        return normalized != AutoTarget ? normalized : LooksChinese(text) ? "en" : "zh";
    }

    public static bool LooksChinese(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(IsHan) && !text.Any(IsKana) && !text.Any(IsHangul);

    public static TranslateLanguage? FindLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var trimmed = code.Trim();
        foreach (var language in Languages)
            if (string.Equals(language.Code, trimmed, StringComparison.OrdinalIgnoreCase))
                return language;
        return null;
    }

    private static bool IsHan(char c) =>
        c is (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF');

    private static bool IsKana(char c) => c is (>= '\u3040' and <= '\u30FF') or (>= '\u31F0' and <= '\u31FF');

    private static bool IsHangul(char c) =>
        c is (>= '\uAC00' and <= '\uD7AF') or (>= '\u1100' and <= '\u11FF') or (>= '\u3130' and <= '\u318F');
}

internal sealed record TranslateSettings(string Engine, string Target, int MinFontPt)
{
    public const int DefaultMinFontPt = 10;
    public const int MinFontPtLimit = 6;
    public const int MaxFontPtLimit = 72;

    public const string DefaultEngine = "xfyun";

    /// <summary>Unset engines fall back to Xfyun until the server catalog resolves a usable engine.</summary>
    public static TranslateSettings Default { get; } =
        new(DefaultEngine, TranslateProtocol.AutoTarget, DefaultMinFontPt);

    public TranslateSettings Normalized() => new(
        string.IsNullOrWhiteSpace(Engine) ? DefaultEngine : Engine.Trim().ToLowerInvariant(),
        TranslateProtocol.NormalizeTarget(Target),
        Math.Clamp(MinFontPt <= 0 ? DefaultMinFontPt : MinFontPt, MinFontPtLimit, MaxFontPtLimit));

    public bool SameAs(TranslateSettings other) =>
        string.Equals(Engine, other.Engine, StringComparison.Ordinal) &&
        string.Equals(Target, other.Target, StringComparison.Ordinal) &&
        MinFontPt == other.MinFontPt;
}
