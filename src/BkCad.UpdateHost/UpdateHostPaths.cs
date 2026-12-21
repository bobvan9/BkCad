namespace BkCad.UpdateHost;

internal sealed class UpdateHostPaths
{
    public const string DataEnvVar = "BKCad_UPDATE_DATA";
    public string DataRoot { get; }
    public string CacheDir => Path.Combine(DataRoot, "cache");
    public string LogsDir => Path.Combine(DataRoot, "logs");
    public string LogFile => Path.Combine(LogsDir, "update.log");

    public UpdateHostPaths(string dataRoot)
    {
        DataRoot = dataRoot;
    }

    public static UpdateHostPaths Default()
    {
        string root = Environment.GetEnvironmentVariable(DataEnvVar) is { Length: > 0 } overridden
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BkCad", "Update");
        return new UpdateHostPaths(root);
    }
}
