using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using BkCad.Remote;

namespace BkCad.RemoteHost;

internal sealed class RemoteHostState
{
    public string Password { get; set; } = "";
    public string Salt { get; set; } = "";
    public string Server { get; set; } = "";
    public string Relay { get; set; } = "";
    public string Key { get; set; } = "";
    public int HostId { get; set; }
    public string ApiBaseUrl { get; set; } = "";

    public bool HasPassword => Password.Length > 0;

    public bool HasServerConfig =>
        RemoteSecrets.IsValidServer(Server) &&
        RemoteSecrets.IsValidServer(Relay) &&
        RemoteSecrets.IsValidKey(Key);
}

internal static class RemoteHostStateStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private const string FileSddl = "D:PAI(A;;FA;;;SY)(A;;FA;;;BA)";

    public static RemoteHostState Load(string path, Action<string> log)
    {
        try
        {
            if (!File.Exists(path)) return new RemoteHostState();
            RemoteHostState? state = JsonSerializer.Deserialize<RemoteHostState>(
                File.ReadAllText(path, Encoding.UTF8), RemoteProtocol.Json);
            if (state == null) return new RemoteHostState();
            if (!RemoteSecrets.IsValidServer(state.Server)) state.Server = "";
            if (!RemoteSecrets.IsValidServer(state.Relay)) state.Relay = state.Server;
            if (!RemoteSecrets.IsValidKey(state.Key)) state.Key = "";
            if (!RemoteSecrets.IsValidPassword(state.Password)) state.Password = "";
            if (state.HostId < 0) state.HostId = 0;
            if (!RemoteSecrets.IsValidApiBaseUrl(state.ApiBaseUrl)) state.ApiBaseUrl = "";
            else state.ApiBaseUrl = state.ApiBaseUrl.Trim().TrimEnd('/');
            return state;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log("could not read remote host state: " + ex.Message);
            return new RemoteHostState();
        }
    }

    public static bool Save(string path, RemoteHostState state, Action<string> log)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, RemoteProtocol.Json), Utf8NoBom);
            RestrictFile(temp);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log("could not save remote host state: " + ex.Message);
            return false;
        }
    }

    public static void RestrictFile(string path)
    {
        try
        {
            var security = new FileSecurity();
            security.SetSecurityDescriptorSddlForm(FileSddl);
            new FileInfo(path).SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PrivilegeNotHeldException or IOException or PlatformNotSupportedException)
        {
        }
    }

    public static void RestrictDirectory(string path)
    {
        try
        {
            const string dirSddl = "O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
            var security = new DirectorySecurity();
            security.SetSecurityDescriptorSddlForm(dirSddl);
            new DirectoryInfo(path).SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PrivilegeNotHeldException or IOException or PlatformNotSupportedException)
        {
        }
    }
}
