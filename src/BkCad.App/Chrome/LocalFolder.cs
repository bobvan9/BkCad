// Normalizes a folder typed or picked in Options, creating it when missing and
// checking that a file can be written there. Shared by mail storage and PDFs.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal static class LocalFolder
{
    public static string NormalizePath(string? folder) =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables((folder ?? "").Trim()));

    /// <summary>Returns the normalized folder; an empty folder (the default location) always succeeds.</summary>
    public static bool TryPrepare(string? folder, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        var trimmed = (folder ?? "").Trim();
        if (trimmed.Length == 0) return true;
        string path;
        try
        {
            path = NormalizePath(trimmed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Warn($"Folder path '{trimmed}' is not valid.", ex);
            error = Loc.T("The folder path is not valid.");
            return false;
        }
        var root = Path.GetPathRoot(path);
        if (root is { Length: >= 2 } && char.IsLetter(root[0]) && root[1] == ':' && !Directory.Exists(root))
        {
            error = Loc.T("The drive is not available on this PC.");
            return false;
        }
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, ".bkcad-write-test-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            normalized = path;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Warn($"Folder '{path}' is not usable.", ex);
            error = ex is UnauthorizedAccessException or System.Security.SecurityException
                ? Loc.T("Access to the folder was denied.")
                : Loc.T("The folder cannot be created.");
            return false;
        }
    }
}
