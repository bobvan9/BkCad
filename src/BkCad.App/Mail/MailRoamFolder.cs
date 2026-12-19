// A mail storage folder that arrived through configuration roaming and still
// has to be settled on this PC: the folder belongs to another PC's profile and
// is either different from the folder already in use here, or cannot be
// created here. The roaming payload only records it; the mail workspace asks
// the user (when needed) and switches the folder through the normal migration
// path on the UI thread.

using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed class MailRoamFolderRequest
{
    public string Folder { get; set; } = "";
}

internal static class MailRoamFolderStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static string FilePath => Path.Combine(AppStore.Dir, "mail", "roam-folder.json");

    public static bool Save(MailRoamFolderRequest request) => Save(request, FilePath);

    internal static bool Save(MailRoamFolderRequest request, string path)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(request, Json));
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppLog.Warn($"Mail: roamed storage folder could not be recorded: {path}", ex);
                return false;
            }
        }
    }

    public static MailRoamFolderRequest? Load() => Load(FilePath);

    internal static MailRoamFolderRequest? Load(string path)
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<MailRoamFolderRequest>(File.ReadAllText(path), Json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppLog.Warn($"Mail: roamed storage folder record could not be read: {path}", ex);
                return null;
            }
        }
    }

    /// <summary>Reads and removes the pending request in one step so it is handled only once.</summary>
    public static MailRoamFolderRequest? Take() => Take(FilePath);

    internal static MailRoamFolderRequest? Take(string path)
    {
        lock (Gate)
        {
            var request = Load(path);
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Mail: roamed storage folder record could not be cleared: {path}", ex);
            }
            return request;
        }
    }
}
