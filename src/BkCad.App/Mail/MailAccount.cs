// Mailbox account settings: the user's own mail address and the IMAP/SMTP
// servers it signs in to. The password is stored per user with DPAPI; the
// account file lives next to the other app settings under AppStore.Dir.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;

namespace BkCad.App.Mail;

internal sealed class MailAccount
{
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string ImapHost { get; set; } = "";
    public int ImapPort { get; set; } = 993;
    public string ImapSecurity { get; set; } = "ssl";
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 465;
    public string SmtpSecurity { get; set; } = "ssl";

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveUsername => string.IsNullOrWhiteSpace(Username) ? Email : Username;

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Email : Name;

    public MailAccount Clone() => (MailAccount)MemberwiseClone();
}

internal sealed class MailAccountFile
{
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string ImapHost { get; set; } = "";
    public int ImapPort { get; set; } = 993;
    public string ImapSecurity { get; set; } = "ssl";
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 465;
    public string SmtpSecurity { get; set; } = "ssl";
}

internal static class MailAccountStore
{
    public static string Dir => Path.Combine(AppStore.Dir, "mail");
    public static string FilePath => Path.Combine(Dir, "account.json");

    /// <summary>The saved mailbox account, or null when none is set up (or it cannot be read).</summary>
    public static MailAccount? Load()
    {
        try
        {
            var file = JsonSerializer.Deserialize<MailAccountFile>(File.ReadAllText(FilePath));
            if (file == null || string.IsNullOrWhiteSpace(file.Email)) return null;
            var password = Unprotect(file.Password);
            if (password == null) return null;
            return new MailAccount
            {
                Email = file.Email.Trim(),
                Name = file.Name ?? "",
                Username = file.Username ?? "",
                Password = password,
                ImapHost = file.ImapHost ?? "",
                ImapPort = file.ImapPort,
                ImapSecurity = NormalizeSecurity(file.ImapSecurity),
                SmtpHost = file.SmtpHost ?? "",
                SmtpPort = file.SmtpPort,
                SmtpSecurity = NormalizeSecurity(file.SmtpSecurity),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            return null;
        }
    }

    public static void Save(MailAccount account)
    {
        Directory.CreateDirectory(Dir);
        var file = new MailAccountFile
        {
            Email = account.Email.Trim(),
            Name = account.Name,
            Username = account.Username,
            Password = Protect(account.Password),
            ImapHost = account.ImapHost.Trim(),
            ImapPort = account.ImapPort,
            ImapSecurity = NormalizeSecurity(account.ImapSecurity),
            SmtpHost = account.SmtpHost.Trim(),
            SmtpPort = account.SmtpPort,
            SmtpSecurity = NormalizeSecurity(account.SmtpSecurity),
        };
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FilePath, overwrite: true);
    }

    public static string NormalizeSecurity(string? value) => value switch
    {
        "starttls" => "starttls",
        "none" => "none",
        _ => "ssl",
    };

    private static string Protect(string text)
    {
        if (text.Length == 0) return "";
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    private static string? Unprotect(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }
}

internal sealed record MailServerSpec(string Host, int Port, string Security);

internal static class MailServerGuess
{
    // Server settings commonly used by the large mail providers; any other
    // domain is guessed as imap.<domain> / smtp.<domain>.
    private static readonly Dictionary<string, (MailServerSpec Imap, MailServerSpec Smtp)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["qq.com"] = (new("imap.qq.com", 993, "ssl"), new("smtp.qq.com", 465, "ssl")),
        ["foxmail.com"] = (new("imap.qq.com", 993, "ssl"), new("smtp.qq.com", 465, "ssl")),
        ["vip.qq.com"] = (new("imap.qq.com", 993, "ssl"), new("smtp.qq.com", 465, "ssl")),
        ["163.com"] = (new("imap.163.com", 993, "ssl"), new("smtp.163.com", 465, "ssl")),
        ["126.com"] = (new("imap.126.com", 993, "ssl"), new("smtp.126.com", 465, "ssl")),
        ["yeah.net"] = (new("imap.yeah.net", 993, "ssl"), new("smtp.yeah.net", 465, "ssl")),
        ["188.com"] = (new("imap.188.com", 993, "ssl"), new("smtp.188.com", 465, "ssl")),
        ["gmail.com"] = (new("imap.gmail.com", 993, "ssl"), new("smtp.gmail.com", 465, "ssl")),
        ["googlemail.com"] = (new("imap.gmail.com", 993, "ssl"), new("smtp.gmail.com", 465, "ssl")),
        ["outlook.com"] = (new("outlook.office365.com", 993, "ssl"), new("smtp.office365.com", 587, "starttls")),
        ["hotmail.com"] = (new("outlook.office365.com", 993, "ssl"), new("smtp.office365.com", 587, "starttls")),
        ["live.com"] = (new("outlook.office365.com", 993, "ssl"), new("smtp.office365.com", 587, "starttls")),
        ["msn.com"] = (new("outlook.office365.com", 993, "ssl"), new("smtp.office365.com", 587, "starttls")),
        ["icloud.com"] = (new("imap.mail.me.com", 993, "ssl"), new("smtp.mail.me.com", 587, "starttls")),
        ["me.com"] = (new("imap.mail.me.com", 993, "ssl"), new("smtp.mail.me.com", 587, "starttls")),
        ["mac.com"] = (new("imap.mail.me.com", 993, "ssl"), new("smtp.mail.me.com", 587, "starttls")),
        ["yahoo.com"] = (new("imap.mail.yahoo.com", 993, "ssl"), new("smtp.mail.yahoo.com", 465, "ssl")),
        ["ymail.com"] = (new("imap.mail.yahoo.com", 993, "ssl"), new("smtp.mail.yahoo.com", 465, "ssl")),
        ["139.com"] = (new("imap.139.com", 993, "ssl"), new("smtp.139.com", 465, "ssl")),
        ["189.cn"] = (new("imap.189.cn", 993, "ssl"), new("smtp.189.cn", 465, "ssl")),
    };

    public static string Domain(string? email)
    {
        var text = (email ?? "").Trim();
        var at = text.LastIndexOf('@');
        return at >= 0 && at < text.Length - 1 ? text[(at + 1)..].Trim().TrimEnd('.') : "";
    }

    public static MailServerSpec GuessImap(string? email) => Guess(email).Imap;

    public static MailServerSpec GuessSmtp(string? email) => Guess(email).Smtp;

    private static (MailServerSpec Imap, MailServerSpec Smtp) Guess(string? email)
    {
        var domain = Domain(email);
        if (domain.Length == 0) return (new("imap.example.com", 993, "ssl"), new("smtp.example.com", 465, "ssl"));
        if (Known.TryGetValue(domain, out var known)) return known;
        return (new($"imap.{domain}", 993, "ssl"), new($"smtp.{domain}", 465, "ssl"));
    }

    public static int DefaultImapPort(string security) => security == "ssl" ? 993 : 143;

    public static int DefaultSmtpPort(string security) => security switch
    {
        "ssl" => 465,
        "starttls" => 587,
        _ => 25,
    };
}
