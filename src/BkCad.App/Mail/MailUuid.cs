// Message file names and the uuid v7 identity inside them. The web app names
// each message `<uuidv7>--<base64url(subject)>` under a UTC `yyyy-MM-dd` day
// folder, and keys read/star flags on the uuid. Messages synced from IMAP get
// a uuid synthesised from the message's Message-ID, date and UID so the same
// index always yields the same name.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BkCad.App.Mail;

internal static class MailUuid
{
    public static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;
    private const long MaxMs = 0xFFFF_FFFF_FFFFL;

    public static long ClampMs(long ms) => ms < 0 ? 0 : ms > MaxMs ? MaxMs : ms;

    /// <summary>A uuid v7 from a millisecond timestamp and ten random bytes, laid out as mailbox.js writes it.</summary>
    public static string Format(long ms, ReadOnlySpan<byte> random10)
    {
        ms = ClampMs(ms);
        var ts = ms.ToString("x12", CultureInfo.InvariantCulture);
        Span<byte> r = stackalloc byte[10];
        random10[..10].CopyTo(r);
        r[0] = (byte)((r[0] & 0x0f) | 0x70);
        r[2] = (byte)((r[2] & 0x3f) | 0x80);
        var rest = Convert.ToHexStringLower(r);
        return $"{ts[..8]}-{ts[8..12]}-{rest[..4]}-{rest[4..8]}-{rest[8..]}";
    }

    /// <summary>A uuid v7 for a message listed from the server; stable for a given (key, ms, uid).</summary>
    public static string Synth(long ms, string key, uint uid)
    {
        var seed = Encoding.UTF8.GetBytes($"{key}\n{ClampMs(ms)}\n{uid}");
        var hash = SHA256.HashData(seed);
        return Format(ms, hash);
    }

    /// <summary>The millisecond timestamp coded in the first 48 bits of a uuid v7.</summary>
    public static long MsFromUuid(string uuid)
    {
        var hex = new StringBuilder(12);
        foreach (var c in uuid)
        {
            if (c == '-') continue;
            hex.Append(c);
            if (hex.Length == 12) break;
        }
        return long.TryParse(hex.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ms) ? ms : 0;
    }

    /// <summary>The uuid part (before `--`) of a message file name.</summary>
    public static string UuidFromName(string name)
    {
        var sep = name.IndexOf("--", StringComparison.Ordinal);
        return sep < 0 ? name : name[..sep];
    }

    public static string Base64Url(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? "");
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static string MailFilename(string uuid, string subject) => $"{uuid}--{Base64Url(subject)}";

    /// <summary>The subject carried after `--` in a message file name, or null when it has none.</summary>
    public static string? SubjectFromName(string name)
    {
        var sep = name.IndexOf("--", StringComparison.Ordinal);
        if (sep < 0) return null;
        var encoded = name[(sep + 2)..].Replace('-', '+').Replace('_', '/');
        encoded = encoded.PadRight(encoded.Length + (4 - encoded.Length % 4) % 4, '=');
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The UTC day folder (`yyyy-MM-dd`) for a timestamp, as the web app derives it from the uuid.</summary>
    public static string DayFolder(long ms)
    {
        var clamped = Math.Clamp(ms, 0, DateTimeOffset.MaxValue.ToUnixTimeMilliseconds());
        return DateTimeOffset.FromUnixTimeMilliseconds(clamped).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>Trimmed Message-ID used to recognise the same message across syncs.</summary>
    public static string MessageKey(string? messageId) => (messageId ?? "").Trim();
}
