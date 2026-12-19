// Custom folders on the mail server are addressed by an opaque box id derived
// from the folder's full IMAP path. The id is safe to use as a single path
// segment in the web app's virtual file system.

using System.Text;

namespace BkCad.App.Mail;

internal static class MailFolderIds
{
    public const string Prefix = "f-";

    public static string ForPath(string path)
    {
        var bytes = Encoding.UTF8.GetBytes(path);
        return Prefix + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>The folder path behind a custom box id, or null when the id is not one.</summary>
    public static string? PathOf(string? box)
    {
        if (string.IsNullOrEmpty(box) || !box.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var body = box[Prefix.Length..];
        if (body.Length == 0) return null;
        var padded = body.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        try
        {
            var path = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            return ForPath(path) == box ? path : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static bool IsCustom(string? box) => PathOf(box) != null;
}
