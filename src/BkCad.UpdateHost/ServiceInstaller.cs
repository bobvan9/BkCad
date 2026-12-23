using System.Security;
using System.Security.AccessControl;
using BkCad.Update;

namespace BkCad.UpdateHost;

internal static class ServiceInstaller
{
    // Only SYSTEM and Administrators may touch the cache: the service starts
    // msiexec on files it downloaded there, so local users must not be able to
    // modify them between verification and installation.
    private const string DataRootSddl = "O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
    // Logs are read-only for local users so the log upload running in the user
    // session can include the service's update.log without weakening the cache.
    private const string LogsDirSddl = "O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FR;;;BU)";

    public static bool TryEnsureSecureDirectory(UpdateHostPaths paths, Action<string> log)
    {
        try
        {
            Directory.CreateDirectory(paths.DataRoot);
            var security = new DirectorySecurity();
            security.SetSecurityDescriptorSddlForm(DataRootSddl);
            new DirectoryInfo(paths.DataRoot).SetAccessControl(security);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or PrivilegeNotHeldException or IOException)
        {
            log($"could not secure {paths.DataRoot}: {ex.Message}");
            return false;
        }
    }

    public static bool TryEnsureLogsDirectory(UpdateHostPaths paths, Action<string> log)
    {
        try
        {
            Directory.CreateDirectory(paths.LogsDir);
            var directorySecurity = new DirectorySecurity();
            directorySecurity.SetSecurityDescriptorSddlForm(LogsDirSddl);
            new DirectoryInfo(paths.LogsDir).SetAccessControl(directorySecurity);
            foreach (string name in new[] { "update.log", "update.log.old" })
            {
                var file = new FileInfo(Path.Combine(paths.LogsDir, name));
                if (!file.Exists) continue;
                var fileSecurity = new FileSecurity();
                fileSecurity.SetSecurityDescriptorSddlForm(LogsDirSddl);
                file.SetAccessControl(fileSecurity);
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or PrivilegeNotHeldException or IOException)
        {
            log($"could not secure {paths.LogsDir}: {ex.Message}");
            return false;
        }
    }

    public static int Install(Action<string> log)
    {
        var paths = UpdateHostPaths.Default();
        try
        {
            if (!TryEnsureSecureDirectory(paths, log))
            {
                log("Refusing to install the update service without a secured data directory.");
                return 1;
            }
            Directory.CreateDirectory(paths.CacheDir);
            TryEnsureLogsDirectory(paths, log);
            string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BkCad.UpdateHost.exe");
            using var scm = new WindowsScm();
            RemoveExisting(scm, log);
            bool created = false;
            try
            {
                scm.Create(new ServiceSpec(
                    UpdateServiceDefaults.ServiceName,
                    UpdateServiceDefaults.ServiceDisplayName,
                    UpdateServiceDefaults.ServiceDescription,
                    CommandLine.Quote(exe) + " --service",
                    ServiceStates.AutoStart,
                    new[] { "TcpIp" }));
                created = true;
                scm.Start(UpdateServiceDefaults.ServiceName, TimeSpan.FromSeconds(30));
                if (!WaitForService())
                {
                    log("BkCad update service started but did not answer on its pipe.");
                    TryRemoveFailed(scm, log);
                    return 1;
                }
                UpdateEngineVersion.RecordInstalled(log);
                log($"BkCad update service installed (engine {UpdateEngineVersion.Current}).");
                return 0;
            }
            catch
            {
                if (created) TryRemoveFailed(scm, log);
                throw;
            }
        }
        catch (Exception ex)
        {
            log("Install failed: " + ex.Message);
            return 1;
        }
    }

    public static int Uninstall(bool keepConfig, bool forgetVersion, Action<string> log)
    {
        var paths = UpdateHostPaths.Default();
        try
        {
            using var scm = new WindowsScm();
            ServiceRecord? record = scm.Query(UpdateServiceDefaults.ServiceName);
            if (record != null)
            {
                if (record.State != "stopped")
                {
                    try { scm.Stop(UpdateServiceDefaults.ServiceName, TimeSpan.FromSeconds(20)); }
                    catch (ScmException ex) { log($"Stopping update service: {ex.Message}"); }
                }
                scm.Delete(UpdateServiceDefaults.ServiceName);
                for (int i = 0; i < 50 && scm.Query(UpdateServiceDefaults.ServiceName) != null; i++)
                    Thread.Sleep(100);
                log($"Removed update service {UpdateServiceDefaults.ServiceName}.");
            }
            if (!keepConfig)
            {
                DeleteDirectory(paths.DataRoot, "update service data", log);
            }
            else
            {
                log("Kept BkCad update service data for the next installation.");
            }
            if (!keepConfig || forgetVersion)
                UpdateEngineVersion.ClearInstalled(log);
            return 0;
        }
        catch (Exception ex)
        {
            log("Uninstall failed: " + ex.Message);
            return 1;
        }
    }

    private static void RemoveExisting(WindowsScm scm, Action<string> log)
    {
        ServiceRecord? record = scm.Query(UpdateServiceDefaults.ServiceName);
        if (record == null) return;
        if (record.State != "stopped")
        {
            try { scm.Stop(UpdateServiceDefaults.ServiceName, TimeSpan.FromSeconds(15)); }
            catch (ScmException ex) { log($"Stopping existing update service: {ex.Message}"); }
        }
        scm.Delete(UpdateServiceDefaults.ServiceName);
        for (int i = 0; i < 50 && scm.Query(UpdateServiceDefaults.ServiceName) != null; i++)
            Thread.Sleep(100);
    }

    private static void TryRemoveFailed(WindowsScm scm, Action<string> log)
    {
        try
        {
            ServiceRecord? record = scm.Query(UpdateServiceDefaults.ServiceName);
            if (record == null) return;
            if (record.State != "stopped") scm.Stop(UpdateServiceDefaults.ServiceName, TimeSpan.FromSeconds(10));
            scm.Delete(UpdateServiceDefaults.ServiceName);
        }
        catch (Exception ex) when (ex is ScmException or IOException or UnauthorizedAccessException)
        {
            log("Could not remove failed update service: " + ex.Message);
        }
    }

    private static void DeleteDirectory(string path, string label, Action<string> log)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
                log($"Removed {label}.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Could not remove {label}: {ex.Message}");
        }
    }

    private static bool WaitForService()
    {
        var client = new UpdateServiceClient();
        for (int attempt = 0; attempt < 80; attempt++)
        {
            if (client.PingAsync(500).GetAwaiter().GetResult()) return true;
            Thread.Sleep(100);
        }
        return false;
    }
}
