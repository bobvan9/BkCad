using BkCad.Core;

namespace BkCad.TunnelHost;

internal sealed class TunnelPaths
{
    public const string DataEnvVar = "BKCad_TUNNEL_DATA";
    public const string ManagerServiceName = "BKTunnelManager";
    public const string ManagerDisplayName = "BkCad WireGuard Tunnel Manager";
    public const string ManagerDescription = "Manages BkCad's built-in WireGuard tunnels for ERP devices.";
    public const string TunnelServicePrefix = "BKTunnel$";
    public const string LegacyManagerServiceName = "BkCadTunnelManager";
    public const string LegacyTunnelServicePrefix = "WireGuardTunnel$";

    public string DataRoot { get; }
    public string LogsDir { get; }

    public TunnelPaths(string dataRoot)
        : this(dataRoot, Path.Combine(dataRoot, "logs"))
    {
    }

    private TunnelPaths(string dataRoot, string logsDir)
    {
        DataRoot = dataRoot;
        LogsDir = logsDir;
    }

    public string ConfigsDir => Path.Combine(DataRoot, "configs");

    public static TunnelPaths Default()
    {
        string? overridden = Environment.GetEnvironmentVariable(DataEnvVar);
        string root = !string.IsNullOrWhiteSpace(overridden)
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BkCad", "WireGuard");
        return new TunnelPaths(root, BkCadLogPaths.Resolve(DataEnvVar));
    }

    public string ConfigPath(string tunnelName) => Path.Combine(ConfigsDir, tunnelName + ".conf");
    public string ServiceName(string tunnelName) => TunnelServicePrefix + tunnelName;
}
