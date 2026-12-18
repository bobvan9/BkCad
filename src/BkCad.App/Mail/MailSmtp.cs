// Outgoing mail: hands the built RFC 822 message to the account's SMTP server.

using BkCad.Editor;
using MailKit.Net.Smtp;
using MimeKit;

namespace BkCad.App.Mail;

internal static class MailSmtp
{
    public static async Task SendAsync(MailAccount account, byte[] raw, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(account.SmtpHost))
            throw new MailBackendException(Loc.T("No outgoing mail server (SMTP) is set up for this account."));
        MimeMessage mime;
        try
        {
            mime = MimeMessage.Load(new MemoryStream(raw));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new MailBackendException(Loc.T("The message could not be prepared for sending."), "invalid_message", ex);
        }
        using var smtp = new SmtpClient { Timeout = 60000 };
        await smtp.ConnectAsync(account.SmtpHost, account.SmtpPort, MailErrors.SocketOptions(account.SmtpSecurity), ct).ConfigureAwait(false);
        await smtp.AuthenticateAsync(account.EffectiveUsername, account.Password, ct).ConfigureAwait(false);
        await smtp.SendAsync(FormatOptions.Default, mime, ct).ConfigureAwait(false);
        await smtp.DisconnectAsync(true, ct).ConfigureAwait(false);
    }
}
