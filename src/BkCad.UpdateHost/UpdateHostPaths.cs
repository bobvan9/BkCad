using BkCad.Update;

namespace BkCad.UpdateHost;

internal sealed class UpdateHostPaths
{
    public const string DataEnvVar = UpdateServiceDefaults.DataEnvVar;
    public string DataRoot { get; }
    public string CacheDir => Path.Combine(DataRoot, "cache");
    public string LogsDir { get; }

    public UpdateHostPaths(string dataRoot)
        : this(dataRoot, Path.Combine(dataRoot, "logs"))
    {
    }

    private UpdateHostPaths(string dataRoot, string logsDir)
    {
        DataRoot = dataRoot;
        LogsDir = logsDir;
    }

    public static UpdateHostPaths Default() =>
        new(UpdateServiceDefaults.UpdateDataRoot(), UpdateServiceDefaults.UpdateLogsDir);
}
