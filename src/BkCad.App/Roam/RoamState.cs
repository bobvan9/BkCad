// Account session: which ERP account this PC is signed in as, the access token it
// uses for the ERP-backed features (roaming, translation, remote assistance,
// WireGuard) and what the title bar shows for that account. The token is
// protected with DPAPI (current user) like the mail passwords; the last uploaded
// or downloaded server revision and payload hash are recorded alongside it.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;

namespace BkCad.App.Roam;

internal sealed class RoamState
{
    public string Username { get; set; } = "";
    public string Token { get; set; } = "";
    /// <summary>The name the ERP shows for the account (empty when it did not send one).</summary>
    public string DisplayName { get; set; } = "";
    /// <summary>The account avatar image URL (empty when the ERP did not send one).</summary>
    public string AvatarUrl { get; set; } = "";
    public string ServerUpdatedAt { get; set; } = "";
    public string LastHash { get; set; } = "";
}

internal static class RoamStateStore
{
    private sealed class StateFile
    {
        public string Username { get; set; } = "";
        public string Token { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string AvatarUrl { get; set; } = "";
        public string ServerUpdatedAt { get; set; } = "";
        public string LastHash { get; set; } = "";
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static string FilePath => Path.Combine(AppStore.Dir, "roam.json");

    public static RoamState Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new RoamState();
            var file = JsonSerializer.Deserialize<StateFile>(File.ReadAllText(FilePath), Json);
            if (file == null) return new RoamState();
            return new RoamState
            {
                Username = (file.Username ?? "").Trim(),
                Token = Unprotect(file.Token),
                DisplayName = (file.DisplayName ?? "").Trim(),
                AvatarUrl = (file.AvatarUrl ?? "").Trim(),
                ServerUpdatedAt = file.ServerUpdatedAt ?? "",
                LastHash = file.LastHash ?? "",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            AppLog.Warn("Roam: saved state could not be read; defaults used.", ex);
            return new RoamState();
        }
    }

    public static void Save(RoamState state)
    {
        try
        {
            Directory.CreateDirectory(AppStore.Dir);
            var file = new StateFile
            {
                Username = state.Username,
                Token = Protect(state.Token),
                DisplayName = state.DisplayName,
                AvatarUrl = state.AvatarUrl,
                ServerUpdatedAt = state.ServerUpdatedAt,
                LastHash = state.LastHash,
            };
            var path = FilePath;
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(file, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            AppLog.Error("Roam: state could not be saved.", ex);
        }
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Roam: saved state could not be cleared.", ex);
        }
    }

    private static string Protect(string text)
    {
        if (text.Length == 0) return "";
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    private static string Unprotect(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            AppLog.Warn("Roam: saved session token could not be decrypted on this PC.", ex);
            return "";
        }
    }
}
