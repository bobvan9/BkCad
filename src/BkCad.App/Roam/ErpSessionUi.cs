using BkCad.App.Account;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Roam;

/// <summary>Shared sign-in gate and hover guidance for ERP-backed features.</summary>
internal static class ErpSessionUi
{
    public const string SignInHintKey = "Sign in to BkCad first.";
    public const string TranslationHintKey = "Sign in to BkCad first to use translation.";
    public const string RoamHintKey = "Sign in to BkCad first to upload or download the configuration.";

    public static bool Connected => RoamService.Shared.Connected;

    public static string SignInHint => Loc.T(SignInHintKey);
    public static string TranslationHint => Loc.T(TranslationHintKey);
    public static string RoamHint => Loc.T(RoamHintKey);

    /// <summary>
    /// Gate for the entry points that need the account: when nobody is signed in,
    /// explain the requirement, sign in on the spot and let the caller continue.
    /// Returns true when a session exists afterwards. A second shortcut press while
    /// the prompt is open does not stack another one.
    /// </summary>
    public static bool RequireSignIn(IWin32Window? owner = null, string hintKey = SignInHintKey)
    {
        if (Connected) return true;
        if (_prompting) return false;
        _prompting = true;
        try
        {
            if (!SignInPromptDialog.Show(owner, Loc.T(hintKey))) return false;
            LoginDialog.EnsureSignedIn(owner);
            return Connected;
        }
        finally
        {
            _prompting = false;
        }
    }

    private static bool _prompting;
}
