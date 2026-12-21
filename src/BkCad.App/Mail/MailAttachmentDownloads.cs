// Places downloads made from the mail page (attachments, .eml files, invites)
// into the configured attachment download folder instead of the system
// Downloads folder, adding " (1)" style suffixes rather than overwriting.

using System.Security;
using System.Text;
using BkCad.App.Chrome;

namespace BkCad.App.Mail;

internal static class MailAttachmentDownloads
{
    private const int MaxFileNameLength = 180;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Resolves the file path for a download inside <paramref name="folder"/>.
    /// Returns false (keeping the browser's default location) when no folder is
    /// configured or it cannot be created.
    /// </summary>
    public static bool TryResolve(string? folder, string? suggestedPath, out string target,
        Func<string, bool>? pathExists = null)
    {
        target = "";
        var configured = (folder ?? "").Trim();
        if (configured.Length == 0) return false;
        string dir;
        try
        {
            dir = MailStorageLayout.NormalizeFolder(configured);
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or SecurityException)
        {
            AppLog.Warn($"Mail: attachment download folder '{configured}' is not usable; the default download location is used.", ex);
            return false;
        }
        var sourceName = "";
        try { sourceName = Path.GetFileName(suggestedPath ?? ""); }
        catch (ArgumentException) { }
        var name = SanitizeFileName(sourceName);
        var (stem, extension) = SplitName(name);
        var exists = pathExists ?? (path => File.Exists(path) || Directory.Exists(path));
        var candidate = Path.Combine(dir, name);
        for (var n = 1; exists(candidate); n++)
            candidate = Path.Combine(dir, $"{stem} ({n}){extension}");
        target = candidate;
        return true;
    }

    /// <summary>
    /// Save dialog filter for an attachment: its own extension first, all files
    /// after. A name without a plain extension offers the all-files entry only.
    /// </summary>
    public static string DialogFilter(string? fileName, string allFiles)
    {
        var extension = Path.GetExtension(fileName ?? "").TrimStart('.');
        if (extension.Length is 0 or > 16) return allFiles;
        foreach (var ch in extension)
            if (!char.IsAsciiLetterOrDigit(ch)) return allFiles;
        var lower = extension.ToLowerInvariant();
        return $"{extension.ToUpperInvariant()} (*.{lower})|*.{lower}|{allFiles}";
    }

    internal static string SanitizeFileName(string? name)
    {
        var raw = (name ?? "").Trim();
        try { raw = Path.GetFileName(raw).Trim(); }
        catch (ArgumentException) { raw = ""; }
        if (raw.Length == 0) return "attachment";
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(raw.Length);
        foreach (var ch in raw)
            builder.Append(ch < 32 || Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        var clean = builder.ToString().Trim().TrimEnd('.');
        if (clean.Length == 0 || clean == "." || clean == "..") return "attachment";
        var (stem, _) = SplitName(clean);
        if (ReservedNames.Contains(stem)) clean = "_" + clean;
        if (clean.Length > MaxFileNameLength)
        {
            var (longStem, longExtension) = SplitName(clean);
            if (longExtension.Length > 20)
            {
                longStem = clean;
                longExtension = "";
            }
            var keep = Math.Max(1, MaxFileNameLength - longExtension.Length);
            clean = longStem[..Math.Min(longStem.Length, keep)] + longExtension;
        }
        return clean;
    }

    private static (string Stem, string Extension) SplitName(string name)
    {
        var extension = Path.GetExtension(name);
        if (extension.Length == 0 || extension.Length == name.Length) return (name, "");
        return (name[..^extension.Length], extension);
    }
}
