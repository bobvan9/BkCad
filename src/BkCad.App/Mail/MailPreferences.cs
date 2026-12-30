// Mail reading, writing and display preferences: the options that used to sit
// behind the gear button inside the bundled mail app. They are stored on the
// PC (mail/preferences.json), edited from the Options dialog's Email page and
// handed to the page in its boot script so the gear menu can go away.

using System.Text.Json;
using BkCad.App.Chrome;

namespace BkCad.App.Mail;

public sealed class MailPreferences
{
    public static readonly IReadOnlyList<string> Densities = new[] { "default", "compact" };
    public static readonly IReadOnlyList<int> UndoSendChoices = new[] { 0, 5, 10, 20, 30 };
    public const int DefaultUndoSendSeconds = 5;
    public const int DefaultRemindReadSeconds = 10;
    public const int MinRemindReadSeconds = 1;
    public const int MaxRemindReadSeconds = 600;
    public const int DefaultRemindWithinDays = 30;
    public static readonly IReadOnlyList<int> RemindWithinChoices = new[] { 30, 7, 3 };
    public const int MaxSignatureLogoBytes = 256 * 1024;

    public static readonly IReadOnlyList<string> SignatureFonts = new[]
    {
        "Arial, Helvetica, sans-serif",
        "Georgia, \"Times New Roman\", serif",
        "\"Courier New\", Courier, monospace",
        "Verdana, Geneva, sans-serif",
        "\"Arial Narrow\", Arial, sans-serif",
        "\"Microsoft YaHei\", \"微软雅黑\", sans-serif",
        "SimSun, \"宋体\", serif",
        "SimHei, \"黑体\", sans-serif",
        "KaiTi, \"楷体\", serif",
        "FangSong, \"仿宋\", serif",
        "DengXian, \"等线\", sans-serif",
        "Calibri, Candara, sans-serif",
    };
    public static readonly IReadOnlyList<int> SignatureFontSizes = new[] { 0, 12, 14, 16, 18, 24 };
    public static readonly IReadOnlyList<string> SignatureColors = new[]
    {
        "#1f2328", "#5f6368", "#c5221f", "#b06000", "#137333", "#1967d2", "#8430ce",
    };

    public string Density { get; set; } = "default";
    public int UndoSendSeconds { get; set; } = DefaultUndoSendSeconds;
    public bool TrayUnreadBadge { get; set; } = true;
    public string Signature { get; set; } = "";
    public string SignatureFontFamily { get; set; } = "";
    public int SignatureFontSize { get; set; }
    public string SignatureColor { get; set; } = "";
    public bool SignatureBold { get; set; }
    public string SignatureLogoName { get; set; } = "";
    public string SignatureLogoType { get; set; } = "";
    public string SignatureLogoData { get; set; } = "";

    /// <summary>Folder where downloaded attachments are saved first; empty uses the system Downloads folder.</summary>
    public string AttachmentFolder { get; set; } = "";

    /// <summary>Priority reminders: messages matching the rules stay in a banner above the mailbox.</summary>
    public bool RemindRecipientFirst { get; set; }
    public bool RemindRecipientSecond { get; set; }
    public bool RemindRecipientLater { get; set; }
    public bool? RemindSubjectKeywordsEnabled { get; set; }
    public string RemindSubjectKeywords { get; set; } = "";
    public bool? RemindBodyKeywordsEnabled { get; set; }
    public string RemindBodyKeywords { get; set; } = "";
    public bool? RemindSenderAddressKeywordsEnabled { get; set; }
    public string RemindSenderAddressKeywords { get; set; } = "";
    public bool? RemindRecipientAddressKeywordsEnabled { get; set; }
    public string RemindRecipientAddressKeywords { get; set; } = "";
    public bool RemindEndReply { get; set; } = true;
    public bool RemindEndRead { get; set; }
    public bool RemindEndDeleted { get; set; } = true;
    public int RemindReadSeconds { get; set; } = DefaultRemindReadSeconds;
    public int RemindWithinDays { get; set; } = DefaultRemindWithinDays;

    public MailPreferences Clone() => new()
    {
        Density = Density,
        UndoSendSeconds = UndoSendSeconds,
        TrayUnreadBadge = TrayUnreadBadge,
        Signature = Signature,
        SignatureFontFamily = SignatureFontFamily,
        SignatureFontSize = SignatureFontSize,
        SignatureColor = SignatureColor,
        SignatureBold = SignatureBold,
        SignatureLogoName = SignatureLogoName,
        SignatureLogoType = SignatureLogoType,
        SignatureLogoData = SignatureLogoData,
        AttachmentFolder = AttachmentFolder,
        RemindRecipientFirst = RemindRecipientFirst,
        RemindRecipientSecond = RemindRecipientSecond,
        RemindRecipientLater = RemindRecipientLater,
        RemindSubjectKeywordsEnabled = RemindSubjectKeywordsEnabled,
        RemindSubjectKeywords = RemindSubjectKeywords,
        RemindBodyKeywordsEnabled = RemindBodyKeywordsEnabled,
        RemindBodyKeywords = RemindBodyKeywords,
        RemindSenderAddressKeywordsEnabled = RemindSenderAddressKeywordsEnabled,
        RemindSenderAddressKeywords = RemindSenderAddressKeywords,
        RemindRecipientAddressKeywordsEnabled = RemindRecipientAddressKeywordsEnabled,
        RemindRecipientAddressKeywords = RemindRecipientAddressKeywords,
        RemindEndReply = RemindEndReply,
        RemindEndRead = RemindEndRead,
        RemindEndDeleted = RemindEndDeleted,
        RemindReadSeconds = RemindReadSeconds,
        RemindWithinDays = RemindWithinDays,
    };

    public MailPreferences Normalized()
    {
        var font = (SignatureFontFamily ?? "").Trim();
        var color = (SignatureColor ?? "").Trim().ToLowerInvariant();
        var (logoName, logoType, logoData) = NormalizeLogo(SignatureLogoName, SignatureLogoData);
        var subjectKeywords = NormalizeReminderList(RemindSubjectKeywords);
        var bodyKeywords = NormalizeReminderList(RemindBodyKeywords);
        var senderAddressKeywords = NormalizeReminderList(RemindSenderAddressKeywords);
        var recipientAddressKeywords = NormalizeReminderList(RemindRecipientAddressKeywords);
        var endReply = RemindEndReply;
        var endRead = RemindEndRead;
        var endDeleted = RemindEndDeleted;
        if (!endReply && !endRead && !endDeleted)
        {
            endReply = true;
            endDeleted = true;
        }
        return new()
        {
            Density = Densities.Contains(Density) ? Density : "default",
            UndoSendSeconds = UndoSendChoices.Contains(UndoSendSeconds) ? UndoSendSeconds : DefaultUndoSendSeconds,
            TrayUnreadBadge = TrayUnreadBadge,
            Signature = NormalizeSignature(Signature),
            SignatureFontFamily = SignatureFonts.Contains(font) ? font : "",
            SignatureFontSize = SignatureFontSizes.Contains(SignatureFontSize) ? SignatureFontSize : 0,
            SignatureColor = SignatureColors.Contains(color) ? color : "",
            SignatureBold = SignatureBold,
            SignatureLogoName = logoName,
            SignatureLogoType = logoType,
            SignatureLogoData = logoData,
            AttachmentFolder = (AttachmentFolder ?? "").Trim(),
            RemindRecipientFirst = RemindRecipientFirst,
            RemindRecipientSecond = RemindRecipientSecond,
            RemindRecipientLater = RemindRecipientLater,
            RemindSubjectKeywordsEnabled = RemindSubjectKeywordsEnabled ?? (subjectKeywords.Length > 0),
            RemindSubjectKeywords = subjectKeywords,
            RemindBodyKeywordsEnabled = RemindBodyKeywordsEnabled ?? (bodyKeywords.Length > 0),
            RemindBodyKeywords = bodyKeywords,
            RemindSenderAddressKeywordsEnabled = RemindSenderAddressKeywordsEnabled ?? (senderAddressKeywords.Length > 0),
            RemindSenderAddressKeywords = senderAddressKeywords,
            RemindRecipientAddressKeywordsEnabled = RemindRecipientAddressKeywordsEnabled ?? (recipientAddressKeywords.Length > 0),
            RemindRecipientAddressKeywords = recipientAddressKeywords,
            RemindEndReply = endReply,
            RemindEndRead = endRead,
            RemindEndDeleted = endDeleted,
            RemindReadSeconds = RemindReadSeconds is >= MinRemindReadSeconds and <= MaxRemindReadSeconds
                ? RemindReadSeconds
                : DefaultRemindReadSeconds,
            RemindWithinDays = RemindWithinChoices.Contains(RemindWithinDays)
                ? RemindWithinDays
                : DefaultRemindWithinDays,
        };
    }

    public bool SameAs(MailPreferences other)
    {
        var a = Normalized();
        var b = other.Normalized();
        return a.Density == b.Density &&
               a.UndoSendSeconds == b.UndoSendSeconds &&
               a.TrayUnreadBadge == b.TrayUnreadBadge &&
               a.Signature == b.Signature &&
               a.SignatureFontFamily == b.SignatureFontFamily &&
               a.SignatureFontSize == b.SignatureFontSize &&
               a.SignatureColor == b.SignatureColor &&
               a.SignatureBold == b.SignatureBold &&
               a.SignatureLogoName == b.SignatureLogoName &&
               a.SignatureLogoType == b.SignatureLogoType &&
               a.SignatureLogoData == b.SignatureLogoData &&
               string.Equals(a.AttachmentFolder, b.AttachmentFolder, StringComparison.OrdinalIgnoreCase) &&
               a.RemindRecipientFirst == b.RemindRecipientFirst &&
               a.RemindRecipientSecond == b.RemindRecipientSecond &&
               a.RemindRecipientLater == b.RemindRecipientLater &&
               a.RemindSubjectKeywordsEnabled == b.RemindSubjectKeywordsEnabled &&
               string.Equals(a.RemindSubjectKeywords, b.RemindSubjectKeywords, StringComparison.OrdinalIgnoreCase) &&
               a.RemindBodyKeywordsEnabled == b.RemindBodyKeywordsEnabled &&
               string.Equals(a.RemindBodyKeywords, b.RemindBodyKeywords, StringComparison.OrdinalIgnoreCase) &&
               a.RemindSenderAddressKeywordsEnabled == b.RemindSenderAddressKeywordsEnabled &&
               string.Equals(a.RemindSenderAddressKeywords, b.RemindSenderAddressKeywords, StringComparison.OrdinalIgnoreCase) &&
               a.RemindRecipientAddressKeywordsEnabled == b.RemindRecipientAddressKeywordsEnabled &&
               string.Equals(a.RemindRecipientAddressKeywords, b.RemindRecipientAddressKeywords, StringComparison.OrdinalIgnoreCase) &&
               a.RemindEndReply == b.RemindEndReply &&
               a.RemindEndRead == b.RemindEndRead &&
               a.RemindEndDeleted == b.RemindEndDeleted &&
               a.RemindReadSeconds == b.RemindReadSeconds &&
               a.RemindWithinDays == b.RemindWithinDays;
    }

    /// <summary>Maps pre-split reminder keys onto the split rules when their replacements are absent.</summary>
    internal static void ApplyLegacyReminderFields(MailPreferences target, JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return;
        var hasEndHandling = HasProperty(json, "remindEndReply")
            || HasProperty(json, "remindEndRead")
            || HasProperty(json, "remindEndDeleted");
        if (!hasEndHandling && ReadLegacyString(json, "remindEndMode") is { } endMode)
        {
            target.RemindEndReply = endMode != "read";
            target.RemindEndRead = endMode == "read";
        }
        if (!HasProperty(json, "remindRecipientFirst") &&
            !HasProperty(json, "remindRecipientSecond") &&
            !HasProperty(json, "remindRecipientLater") &&
            ReadLegacyBool(json, "remindRecipient") is { } recipient)
        {
            target.RemindRecipientFirst = recipient;
            target.RemindRecipientSecond = recipient;
            target.RemindRecipientLater = recipient;
        }
        if (!HasProperty(json, "remindSenderAddressKeywords"))
        {
            if (ReadLegacyString(json, "remindSenders") is { } senders)
                target.RemindSenderAddressKeywords = senders;
            if (!HasProperty(json, "remindSenderAddressKeywordsEnabled") &&
                ReadLegacyBool(json, "remindSendersEnabled") is { } sendersEnabled)
                target.RemindSenderAddressKeywordsEnabled = sendersEnabled;
        }
        var hasSubject = HasProperty(json, "remindSubjectKeywords");
        var hasBody = HasProperty(json, "remindBodyKeywords");
        var hasSubjectEnabled = HasProperty(json, "remindSubjectKeywordsEnabled");
        var hasBodyEnabled = HasProperty(json, "remindBodyKeywordsEnabled");
        if (ReadLegacyString(json, "remindKeywords") is { } keywords)
        {
            if (!hasSubject) target.RemindSubjectKeywords = keywords;
            if (!hasBody) target.RemindBodyKeywords = keywords;
        }
        if (ReadLegacyBool(json, "remindKeywordsEnabled") is { } keywordsEnabled)
        {
            if (!hasSubject && !hasSubjectEnabled) target.RemindSubjectKeywordsEnabled = keywordsEnabled;
            if (!hasBody && !hasBodyEnabled) target.RemindBodyKeywordsEnabled = keywordsEnabled;
        }
    }

    private static bool HasProperty(JsonElement obj, string name)
    {
        foreach (var property in obj.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static string? ReadLegacyString(JsonElement obj, string name)
    {
        foreach (var property in obj.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        return null;
    }

    private static bool? ReadLegacyBool(JsonElement obj, string name)
    {
        foreach (var property in obj.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return property.Value.GetBoolean();
        return null;
    }

    public static string NormalizeSignature(string? signature) =>
        (signature ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    public static string NormalizeReminderList(string? text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<string>();
        foreach (var part in (text ?? "").Split(new[] { ',', '，', ';', '；', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0 || !seen.Add(part)) continue;
            items.Add(part);
        }
        return string.Join(", ", items);
    }

    /// <summary>Validates a picked logo file and returns its canonical name, MIME type and base64 bytes.</summary>
    public static bool TryCreateSignatureLogo(
        string? fileName, byte[]? bytes, out string name, out string type, out string data, out string error)
    {
        name = "";
        type = "";
        data = "";
        error = "";
        if (bytes == null || bytes.Length == 0)
        {
            error = "The logo file is empty.";
            return false;
        }
        if (bytes.Length > MaxSignatureLogoBytes)
        {
            error = "The logo image is too large. Choose an image up to 256 KB.";
            return false;
        }
        type = SniffLogoType(bytes);
        if (type.Length == 0)
        {
            error = "The logo must be a PNG, JPEG or GIF image.";
            return false;
        }
        name = CleanLogoName(fileName, type);
        data = Convert.ToBase64String(bytes);
        return true;
    }

    private static (string Name, string Type, string Data) NormalizeLogo(string? name, string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return ("", "", "");
        var cleaned = new string(data.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (cleaned.Length > (MaxSignatureLogoBytes + 2) / 3 * 4 + 4) return ("", "", "");
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(cleaned);
        }
        catch (FormatException)
        {
            return ("", "", "");
        }
        return TryCreateSignatureLogo(name, bytes, out var logoName, out var logoType, out var logoData, out _)
            ? (logoName, logoType, logoData)
            : ("", "", "");
    }

    private static string SniffLogoType(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 &&
            b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
            return "image/png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
            return "image/jpeg";
        if (b.Length >= 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' &&
            b[3] == (byte)'8' && (b[4] == (byte)'7' || b[4] == (byte)'9') && b[5] == (byte)'a')
            return "image/gif";
        return "";
    }

    private static string CleanLogoName(string? fileName, string mime)
    {
        var leaf = "";
        try { leaf = Path.GetFileName(fileName ?? "") ?? ""; }
        catch (ArgumentException) { leaf = ""; }
        var name = new string(leaf.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length > 120) name = name[^120..];
        if (name.Length > 0) return name;
        return mime switch
        {
            "image/jpeg" => "logo.jpg",
            "image/gif" => "logo.gif",
            _ => "logo.png",
        };
    }
}

internal static class MailPreferencesStore
{
    public static string FilePath => Path.Combine(AppStore.Dir, "mail", "preferences.json");

    public static MailPreferences Load() => Load(FilePath);

    internal static MailPreferences Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<MailPreferences>(json);
                if (loaded != null)
                {
                    using var document = JsonDocument.Parse(json);
                    MailPreferences.ApplyLegacyReminderFields(loaded, document.RootElement);
                    return loaded.Normalized();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn($"Mail preferences could not be read: {path}; defaults used.", ex);
        }
        return new MailPreferences();
    }

    public static void Save(MailPreferences preferences) => Save(preferences, FilePath);

    internal static void Save(MailPreferences preferences, string path)
    {
        var normalized = preferences.Normalized();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(normalized));
        File.Move(temp, path, overwrite: true);
    }
}
