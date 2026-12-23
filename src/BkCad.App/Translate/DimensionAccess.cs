// Account-level entitlement for PDF dimension recognition. The server checks
// the independent dimension recognition list (db_dimension_users); this is
// separate from the translation service entitlement.

using System.Net.Http;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal static class DimensionAccess
{
    private const string DisabledMessageKey =
        "This account has not enabled the dimension recognition service. Contact your administrator to enable it in Dimension recognition management.";

    private const string VerifyFailedKey =
        "Could not verify dimension recognition access. Check the network connection and try again.";

    public static TimeSpan RequestTimeout { get; } = TimeSpan.FromSeconds(8);

    /// <summary>Overridable client for tests; production uses the shared ERP client.</summary>
    internal static Func<ErpTranslateClient> ClientFactory { get; set; } = () => ErpTranslateClient.Shared;

    public static string DisabledMessage => Loc.T(DisabledMessageKey);

    /// <summary>Empty when the signed-in account may use dimension recognition, otherwise the refusal message.</summary>
    public static async Task<string> RefusalMessageAsync(
        ErpTranslateClient? client = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout ?? RequestTimeout);
        try
        {
            await (client ?? ClientFactory()).CheckDimensionAccessAsync(linked.Token).ConfigureAwait(false);
            return "";
        }
        catch (TranslateApiException ex) when (string.Equals(ex.Code, "dimension_disabled", StringComparison.OrdinalIgnoreCase))
        {
            return ex.Message.Length > 0 ? ex.Message : DisabledMessage;
        }
        catch (TranslateApiException ex) when (string.Equals(ex.Code, "timeout", StringComparison.OrdinalIgnoreCase))
        {
            return Loc.T(VerifyFailedKey);
        }
        catch (TranslateApiException ex)
        {
            return ex.Message.Length > 0 ? ex.Message : Loc.T(VerifyFailedKey);
        }
        catch (OperationCanceledException)
        {
            return Loc.T(VerifyFailedKey);
        }
        catch (HttpRequestException)
        {
            return Loc.T(VerifyFailedKey);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Dimension recognition: access check failed.", ex);
            return Loc.T(VerifyFailedKey);
        }
    }
}
