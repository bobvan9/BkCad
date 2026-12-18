// Turning mail exceptions into text a user can act on, and the one place
// that maps an account's encryption choice onto MailKit's socket options.

using System.Net.Sockets;
using BkCad.Editor;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace BkCad.App.Mail;

internal static class MailErrors
{
    public static string Describe(Exception ex)
    {
        if (ex is AggregateException agg && agg.InnerExceptions.Count == 1) ex = agg.InnerExceptions[0];
        return ex switch
        {
            MailBackendException backend => backend.Message,
            AuthenticationException or SaslException =>
                Loc.T("The mail server did not accept the user name or password."),
            FolderNotFoundException => Loc.T("The folder does not exist on the mail server."),
            SocketException or IOException or TimeoutException or ServiceNotConnectedException
                or ImapProtocolException or SmtpProtocolException or OperationCanceledException
                => Loc.T("The mail server could not be reached. Check the server address and your network connection."),
            _ => string.IsNullOrWhiteSpace(ex.Message) ? Loc.T("The mail server refused the request.") : ex.Message,
        };
    }

    public static bool IsAuthFailure(Exception ex) => ex is AuthenticationException or SaslException;

    public static SecureSocketOptions SocketOptions(string? security) => security switch
    {
        "none" => SecureSocketOptions.None,
        "starttls" => SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.SslOnConnect,
    };

    public static bool IsTransient(Exception ex, CancellationToken ct)
    {
        if (ex is MailBackendException) return false;
        if (ex is OperationCanceledException) return !ct.IsCancellationRequested;
        return ex is SocketException or IOException or TimeoutException or ServiceNotConnectedException
            or ImapProtocolException or SmtpProtocolException;
    }
}
