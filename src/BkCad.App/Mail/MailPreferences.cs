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

    public string Density { get; set; } = "default";
    public int UndoSendSeconds { get; set; } = DefaultUndoSendSeconds;
    public string Signature { get; set; } = "";

    /// <summary>Folder where downloaded attachments are saved first; empty uses the system Downloads folder.</summary>
    public string AttachmentFolder { get; set; } = "";

    public MailPreferences Clone() => new()
    {
        Density = Density,
        UndoSendSeconds = UndoSendSeconds,
        Signature = Signature,
        AttachmentFolder = AttachmentFolder,
    };

    public MailPreferences Normalized() => new()
    {
        Density = Densities.Contains(Density) ? Density : "default",
        UndoSendSeconds = UndoSendChoices.Contains(UndoSendSeconds) ? UndoSendSeconds : DefaultUndoSendSeconds,
        Signature = NormalizeSignature(Signature),
        AttachmentFolder = (AttachmentFolder ?? "").Trim(),
    };

    public bool SameAs(MailPreferences other)
    {
        var a = Normalized();
        var b = other.Normalized();
        return a.Density == b.Density &&
               a.UndoSendSeconds == b.UndoSendSeconds &&
               a.Signature == b.Signature &&
               string.Equals(a.AttachmentFolder, b.AttachmentFolder, StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeSignature(string? signature) =>
        (signature ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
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
