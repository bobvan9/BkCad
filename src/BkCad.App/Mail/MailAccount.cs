// Mailbox account settings: the user's own mail addresses and the IMAP/SMTP
// servers they sign in to. Passwords are stored per user with DPAPI; the
// account list lives next to the other app settings under AppStore.Dir.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.App.Roam;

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

internal sealed class MailAccountBook
{
    public List<MailAccount> Accounts { get; set; } = new();
    public string ActiveEmail { get; set; } = "";

    public MailAccount? Find(string? email) =>
        string.IsNullOrWhiteSpace(email)
            ? null
            : Accounts.FirstOrDefault(a => string.Equals(a.Email, email.Trim(), StringComparison.OrdinalIgnoreCase));

    public MailAccount? Active => Find(ActiveEmail) ?? Accounts.FirstOrDefault();

    public string ActiveKey => Active?.Email ?? "";

    /// <summary>Trims fields, drops blank and duplicate emails, and fixes the active choice.</summary>
    public void Normalize()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<MailAccount>();
        foreach (var a in Accounts)
        {
            if (a == null) continue;
            a.Email = (a.Email ?? "").Trim();
            a.Name = (a.Name ?? "").Trim();
            a.Username = (a.Username ?? "").Trim();
            a.Password ??= "";
            a.ImapHost = (a.ImapHost ?? "").Trim();
            a.ImapPort = a.ImapPort is >= 1 and <= 65535 ? a.ImapPort : 993;
            a.ImapSecurity = MailAccountStore.NormalizeSecurity(a.ImapSecurity);
            a.SmtpHost = (a.SmtpHost ?? "").Trim();
            a.SmtpPort = a.SmtpPort is >= 1 and <= 65535 ? a.SmtpPort : 465;
            a.SmtpSecurity = MailAccountStore.NormalizeSecurity(a.SmtpSecurity);
            if (a.Email.Length == 0 || !seen.Add(a.Email)) continue;
            kept.Add(a);
        }
        Accounts = kept;
        ActiveEmail = Find(ActiveEmail)?.Email ?? (kept.Count > 0 ? kept[0].Email : "");
    }

    public MailAccountBook Clone() => new()
    {
        Accounts = Accounts.Select(a => a.Clone()).ToList(),
        ActiveEmail = ActiveEmail,
    };
}

internal static class MailAccountStore
{
    public static string Dir => Path.Combine(AppStore.Dir, "mail");
    public static string FilePath => Path.Combine(Dir, "accounts.json");
    public static string LegacyFilePath => Path.Combine(Dir, "account.json");

    private sealed class AccountsFile
    {
        public string Active { get; set; } = "";
        public List<MailAccountFile> Accounts { get; set; } = new();
    }

    /// <summary>The saved accounts and the active one; an empty book when none is set up (or unreadable).</summary>
    public static MailAccountBook Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return FromFile(JsonSerializer.Deserialize<AccountsFile>(File.ReadAllText(FilePath))) ?? new MailAccountBook();
            if (File.Exists(LegacyFilePath))
            {
                var account = ToAccount(JsonSerializer.Deserialize<MailAccountFile>(File.ReadAllText(LegacyFilePath)));
                var book = new MailAccountBook();
                if (account != null)
                {
                    book.Accounts.Add(account);
                    book.ActiveEmail = account.Email;
                }
                book.Normalize();
                if (book.Accounts.Count > 0)
                {
                    try
                    {
                        Save(book);
                        File.Delete(LegacyFilePath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                return book;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            return new MailAccountBook();
        }
        return new MailAccountBook();
    }

    private static MailAccountBook? FromFile(AccountsFile? file)
    {
        if (file == null) return null;
        var book = new MailAccountBook { ActiveEmail = file.Active ?? "" };
        foreach (var entry in file.Accounts ?? new List<MailAccountFile>())
        {
            var account = ToAccount(entry);
            if (account != null) book.Accounts.Add(account);
        }
        book.Normalize();
        return book;
    }

    private static MailAccount? ToAccount(MailAccountFile? file)
    {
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

    public static void Save(MailAccountBook book)
    {
        var copy = book.Clone();
        copy.Normalize();
        var file = new AccountsFile
        {
            Active = copy.ActiveEmail,
            Accounts = copy.Accounts.Select(a => new MailAccountFile
            {
                Email = a.Email,
                Name = a.Name,
                Username = a.Username,
                Password = Protect(a.Password),
                ImapHost = a.ImapHost,
                ImapPort = a.ImapPort,
                ImapSecurity = NormalizeSecurity(a.ImapSecurity),
                SmtpHost = a.SmtpHost,
                SmtpPort = a.SmtpPort,
                SmtpSecurity = NormalizeSecurity(a.SmtpSecurity),
            }).ToList(),
        };
        Directory.CreateDirectory(Dir);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FilePath, overwrite: true);
        RoamService.Shared.NotifyLocalChanged();
    }

    public static string NormalizeSecurity(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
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
