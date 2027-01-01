using BkCad.Editor;

namespace BkCad.App.Roam;

/// <summary>Shared sign-in gate and hover guidance for ERP-backed features.</summary>
internal static class ErpSessionUi
{
    public const string SignInHintKey = "Sign in to the ERP workspace first.";
    public const string TranslationHintKey = "Sign in to the ERP workspace first to use translation.";
    public const string RoamHintKey = "Sign in to the ERP workspace first to upload or download the configuration.";

    public static bool Connected => RoamService.Shared.Connected;

    public static string SignInHint => Loc.T(SignInHintKey);
    public static string TranslationHint => Loc.T(TranslationHintKey);
    public static string RoamHint => Loc.T(RoamHintKey);
}
