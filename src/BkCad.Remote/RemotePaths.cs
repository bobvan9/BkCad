using System.Security.Cryptography;
using System.Text;
using BkCad.Core;

namespace BkCad.Remote;

public static class RemoteDefaults
{
    public const int RendezvousPort = 21116;
    public const string TunnelManagerServiceName = "BKTunnelManager";
    public const string RegistryKeyPath = @"Software\BkCad";
    public const string RegistryVersionValue = "RemoteEngineVersion";
    public const string TunnelRegistryVersionValue = "TunnelEngineVersion";
}

public sealed class RemotePaths
{
    public const string DataEnvVar = "BKCad_REMOTE_DATA";
    public const string ConfigEnvVar = "BKCad_REMOTE_CONFIG";
    public const string UserConfigEnvVar = "BKCad_REMOTE_USER_CONFIG";
    public const string RuntimeEnvVar = "BKCad_REMOTE_RUNTIME";
    public const string ServiceName = "BKRemoteHost";
    public const string ServiceDisplayName = "BkCad Remote Host";
    public const string ServiceDescription = "BkCad built-in remote assistance host (BkRemote).";
    public const string RuntimeZipName = "BkRemoteRuntime.zip";
    public const string ViewerExeName = "BkRemote.exe";
    public const string RuntimeVersionFileName = ".bkcad-runtime";
    public const string ConfigFileName = "BkRemote.toml";
    public const string OptionsFileName = "BkRemote2.toml";
    public const string LocalConfigFileName = "BkRemote_local.toml";
    public const string DefaultConfigFileName = "BkRemote_default.toml";
    public const string PeersDirName = "peers";

    public string DataRoot { get; }
    public string RuntimeRoot { get; }
    public string LogsDir { get; }
    public string StateFile => Path.Combine(DataRoot, "state.json");
    public string SystemConfigDir { get; }

    public RemotePaths(string dataRoot, string systemConfigDir)
        : this(dataRoot, systemConfigDir, null)
    {
    }

    public RemotePaths(string dataRoot, string systemConfigDir, string? runtimeRoot)
        : this(dataRoot, systemConfigDir, runtimeRoot, Path.Combine(dataRoot, "logs"))
    {
    }

    private RemotePaths(string dataRoot, string systemConfigDir, string? runtimeRoot, string logsDir)
    {
        DataRoot = dataRoot;
        SystemConfigDir = systemConfigDir;
        RuntimeRoot = string.IsNullOrWhiteSpace(runtimeRoot) ? Path.Combine(dataRoot, "runtime") : runtimeRoot!;
        LogsDir = logsDir;
    }

    public static RemotePaths Default()
    {
        string root = Environment.GetEnvironmentVariable(DataEnvVar) is { Length: > 0 } overridden
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BkCad", "Remote");
        string systemRoot = Environment.GetEnvironmentVariable("SystemRoot") is { Length: > 0 } sys
            ? sys
            : @"C:\Windows";
        string configDir = Environment.GetEnvironmentVariable(ConfigEnvVar) is { Length: > 0 } overriddenConfig
            ? overriddenConfig
            : Path.Combine(systemRoot, "ServiceProfiles", "LocalService", "AppData", "Roaming",
                "BkRemote", "config");
        string runtimeRoot = Environment.GetEnvironmentVariable(RuntimeEnvVar) is { Length: > 0 } overriddenRuntime
            ? overriddenRuntime
            : DefaultRuntimeRoot();
        return new RemotePaths(root, configDir, runtimeRoot, BkCadLogPaths.Resolve(DataEnvVar));
    }

    // The extracted runtime lives next to the engine under the install folder
    // (<Install>\Remote\runtime) instead of under ProgramData, so upgrading or
    // uninstalling through the MSI covers it and it stays out of system data
    // folders. The engine runs from <Install>\Remote; the app runs from <Install>.
    private static string DefaultRuntimeRoot()
    {
        string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(Path.GetFileName(baseDir), "Remote", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(baseDir, "runtime");
        return Path.Combine(baseDir, "Remote", "runtime");
    }

    public string RuntimeDir(string archiveHash) => Path.Combine(RuntimeRoot, archiveHash[..16].ToLowerInvariant());
    public string SystemConfigFile => Path.Combine(SystemConfigDir, ConfigFileName);
    public string SystemOptionsFile => Path.Combine(SystemConfigDir, OptionsFileName);

    public static string UserConfigDir()
    {
        if (Environment.GetEnvironmentVariable(UserConfigEnvVar) is { Length: > 0 } overridden)
            return overridden;
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "BkRemote", "config");
    }
}

public static class RemoteSecrets
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
    public const int PasswordLength = 12;
    public const int SaltLength = 32;

    public static string GeneratePassword(int length = PasswordLength) => RandomString(length);
    public static string GenerateSalt(int length = SaltLength) => RandomString(length);

    private static string RandomString(int length)
    {
        var sb = new StringBuilder(length);
        Span<byte> buffer = stackalloc byte[1];
        for (int i = 0; i < length; i++)
        {
            int value;
            do
            {
                RandomNumberGenerator.Fill(buffer);
                value = buffer[0];
            } while (value >= 256 - (256 % Alphabet.Length));
            sb.Append(Alphabet[value % Alphabet.Length]);
        }
        return sb.ToString();
    }

    public static bool IsValidPassword(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length is < 6 or > 64) return false;
        foreach (char ch in value)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.' or '@' or '#' or '!')) return false;
        return true;
    }

    /// <summary>
    /// Short fingerprint of an applied host configuration, so a client can tell
    /// whether the running host already uses the values it would configure.
    /// </summary>
    public static string Stamp(string password, string server, string relay, string key)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(password + "\n" + server + "\n" + relay + "\n" + key));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    public static bool IsValidServer(string? value) => IsValidHost(value, allowPort: true);
    public static bool IsValidKey(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length is < 16 or > 128) return false;
        foreach (char ch in value)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('+' or '/' or '=' or '-' or '_')) return false;
        return true;
    }

    public const string HeartbeatProofDomain = "bkcad-remote-host-heartbeat-v1";

    public static string HeartbeatProof(string password, int hostId, string rustDeskId)
    {
        byte[] key = Encoding.UTF8.GetBytes(password ?? string.Empty);
        byte[] message = Encoding.UTF8.GetBytes(
            $"{HeartbeatProofDomain}\n{hostId}\n{(rustDeskId ?? string.Empty).Trim()}");
        return Convert.ToHexString(HMACSHA256.HashData(key, message)).ToLowerInvariant();
    }

    public static bool IsValidApiBaseUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        return (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.Host.Length > 0;
    }

    public static bool IsValidHost(string? value, bool allowPort)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 255) return false;
        string host = value;
        if (allowPort)
        {
            int colon = value.LastIndexOf(':');
            if (colon > 0 && int.TryParse(value[(colon + 1)..], out int port) && port is > 0 and <= 65535)
                host = value[..colon];
        }
        if (host.Length == 0 || host[0] == '.' || host[^1] == '.') return false;
        foreach (char ch in host)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-')) return false;
        return true;
    }
}
