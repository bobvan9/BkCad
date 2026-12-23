using BkCad.Update;

namespace BkCad.UpdateHost;

internal sealed class UpdateHostPaths
{
    public const string DataEnvVar = UpdateServiceDefaults.DataEnvVar;
    public string DataRoot { get; }
    public string CacheDir => Path.Combine(DataRoot, "cache");
    public string LogsDir => Path.Combine(DataRoot, "logs");
    public string LogFile => Path.Combine(LogsDir, "update.log");

    public UpdateHostPaths(string dataRoot)
    {
        DataRoot = dataRoot;
    }

    public static UpdateHostPaths Default() => new(UpdateServiceDefaults.UpdateDataRoot());
}
