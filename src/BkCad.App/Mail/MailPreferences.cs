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
    public static readonly IReadOnlyList<string> RemindEndModes = new[] { "reply", "read" };
    public const int DefaultUndoSendSeconds = 5;
    public const int DefaultRemindReadSeconds = 10;
    public const int MinRemindReadSeconds = 1;
    public const int MaxRemindReadSeconds = 600;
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
    public bool RemindRecipient { get; set; }
    public bool? RemindSendersEnabled { get; set; }
    public string RemindSenders { get; set; } = "";
    public bool? RemindKeywordsEnabled { get; set; }
    public string RemindKeywords { get; set; } = "";
    public string RemindEndMode { get; set; } = "reply";
    public int RemindReadSeconds { get; set; } = DefaultRemindReadSeconds;

    public MailPreferences Clone() => new()
    {
        Density = Density,
        UndoSendSeconds = UndoSendSeconds,
        Signature = Signature,
        SignatureFontFamily = SignatureFontFamily,
        SignatureFontSize = SignatureFontSize,
        SignatureColor = SignatureColor,
        SignatureBold = SignatureBold,
        SignatureLogoName = SignatureLogoName,
        SignatureLogoType = SignatureLogoType,
        SignatureLogoData = SignatureLogoData,
        AttachmentFolder = AttachmentFolder,
        RemindRecipient = RemindRecipient,
        RemindSendersEnabled = RemindSendersEnabled,
        RemindSenders = RemindSenders,
        RemindKeywordsEnabled = RemindKeywordsEnabled,
        RemindKeywords = RemindKeywords,
        RemindEndMode = RemindEndMode,
        RemindReadSeconds = RemindReadSeconds,
    };

    public MailPreferences Normalized()
    {
        var font = (SignatureFontFamily ?? "").Trim();
        var color = (SignatureColor ?? "").Trim().ToLowerInvariant();
        var (logoName, logoType, logoData) = NormalizeLogo(SignatureLogoName, SignatureLogoData);
        var remindSenders = NormalizeReminderList(RemindSenders);
        var remindKeywords = NormalizeReminderList(RemindKeywords);
        return new()
        {
            Density = Densities.Contains(Density) ? Density : "default",
            UndoSendSeconds = UndoSendChoices.Contains(UndoSendSeconds) ? UndoSendSeconds : DefaultUndoSendSeconds,
            Signature = NormalizeSignature(Signature),
            SignatureFontFamily = SignatureFonts.Contains(font) ? font : "",
            SignatureFontSize = SignatureFontSizes.Contains(SignatureFontSize) ? SignatureFontSize : 0,
            SignatureColor = SignatureColors.Contains(color) ? color : "",
            SignatureBold = SignatureBold,
            SignatureLogoName = logoName,
            SignatureLogoType = logoType,
            SignatureLogoData = logoData,
            AttachmentFolder = (AttachmentFolder ?? "").Trim(),
            RemindRecipient = RemindRecipient,
            RemindSendersEnabled = RemindSendersEnabled ?? (remindSenders.Length > 0),
            RemindSenders = remindSenders,
            RemindKeywordsEnabled = RemindKeywordsEnabled ?? (remindKeywords.Length > 0),
            RemindKeywords = remindKeywords,
            RemindEndMode = RemindEndModes.Contains(RemindEndMode) ? RemindEndMode : "reply",
            RemindReadSeconds = RemindReadSeconds is >= MinRemindReadSeconds and <= MaxRemindReadSeconds
                ? RemindReadSeconds
                : DefaultRemindReadSeconds,
        };
    }

    public bool SameAs(MailPreferences other)
    {
        var a = Normalized();
        var b = other.Normalized();
        return a.Density == b.Density &&
               a.UndoSendSeconds == b.UndoSendSeconds &&
               a.Signature == b.Signature &&
               a.SignatureFontFamily == b.SignatureFontFamily &&
               a.SignatureFontSize == b.SignatureFontSize &&
               a.SignatureColor == b.SignatureColor &&
               a.SignatureBold == b.SignatureBold &&
               a.SignatureLogoName == b.SignatureLogoName &&
               a.SignatureLogoType == b.SignatureLogoType &&
               a.SignatureLogoData == b.SignatureLogoData &&
               string.Equals(a.AttachmentFolder, b.AttachmentFolder, StringComparison.OrdinalIgnoreCase) &&
               a.RemindRecipient == b.RemindRecipient &&
               a.RemindSendersEnabled == b.RemindSendersEnabled &&
               string.Equals(a.RemindSenders, b.RemindSenders, StringComparison.OrdinalIgnoreCase) &&
               a.RemindKeywordsEnabled == b.RemindKeywordsEnabled &&
               string.Equals(a.RemindKeywords, b.RemindKeywords, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(a.RemindEndMode, b.RemindEndMode, StringComparison.Ordinal) &&
               a.RemindReadSeconds == b.RemindReadSeconds;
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
                var loaded = JsonSerializer.Deserialize<MailPreferences>(File.ReadAllText(path));
                if (loaded != null) return loaded.Normalized();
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
