using BkCad.Core;

namespace BkCad.Update;

public sealed record ReleaseInfo(
    string Version, string Tag, string Name, string Notes, string Url,
    string AssetName = "", string AssetUrl = "", long AssetSize = 0, string AssetDigest = "",
    string IntranetShare = "");

public enum UpdateSource
{
    Intranet,
    Server,
    GitHub,
}

public sealed record UpdateSourceCandidate(UpdateSource Source, string Location);

public sealed record UpdateProgress(long Received, long Total);

public static class UpdateFeedDefaults
{
    public const string RepoUrl = "https://github.com/bobvan9/BkCad";
    public const string ReleasesUrl = RepoUrl + "/releases";
    public const string LatestReleaseApi = "https://api.github.com/repos/bobvan9/BkCad/releases/latest";
    // Company-reachable mirror of the GitHub release feed (same JSON shape); tried first.
    public const string MirrorBase = "https://app.bkerp.cn/bkcad/";
    public const string MirrorReleaseApi = MirrorBase + "latest.json";
    public const string ApiOverrideEnv = "BKCad_UPDATE_API";
}

/// <summary>
/// Naming of the BkCad update service. Every Windows service BkCad installs
/// starts with "BK" so they can be found together (BKTunnelManager,
/// BKTunnel$..., BKRemoteHost, BKUpdateService).
/// </summary>
public static class UpdateServiceDefaults
{
    public const string ServiceName = "BKUpdateService";
    public const string ServiceDisplayName = "BkCad Update Service";
    public const string ServiceDescription = "BkCad background update service that checks for and installs newer BkCad releases silently.";
    public const string PipeName = "BkCad.UpdateService";
    public const string RegistryKeyPath = @"Software\BkCad";
    public const string RegistryVersionValue = "UpdateEngineVersion";
    public const string DataEnvVar = "BKCad_UPDATE_DATA";

    /// <summary>%ProgramData%\BkCad\Update, overridable with BKCad_UPDATE_DATA.</summary>
    public static string UpdateDataRoot()
    {
        string? overridden = Environment.GetEnvironmentVariable(DataEnvVar);
        return overridden is { Length: > 0 }
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BkCad", "Update");
    }

    public static string UpdateLogsDir => BkCadLogPaths.Resolve(DataEnvVar);
}
