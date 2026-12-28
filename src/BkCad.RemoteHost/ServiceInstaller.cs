using System.IO.Pipes;
using System.Security;
using System.Security.AccessControl;
using System.Text;
using BkCad.Core;
using BkCad.Remote;

namespace BkCad.RemoteHost;

internal static class ServiceInstaller
{
    private const string DataRootSddl = "O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
    private const string LogsDirSddl = "O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FRFX;;;BU)";

    public static bool TryEnsureSecureDirectory(RemotePaths paths, Action<string> log)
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

    public static bool TryEnsureLogsDirectory(RemotePaths paths, Action<string> log)
    {
        try
        {
            Directory.CreateDirectory(paths.LogsDir);
            var security = new DirectorySecurity();
            security.SetSecurityDescriptorSddlForm(LogsDirSddl);
            new DirectoryInfo(paths.LogsDir).SetAccessControl(security);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or PrivilegeNotHeldException or IOException)
        {
            log($"could not secure {paths.LogsDir}: {ex.Message}");
            return false;
        }
    }

    public static bool TryEnsureRuntimeDirectory(RemotePaths paths, Action<string> log)
    {
        // The runtime root is <Install>\Remote\runtime and inherits the Program Files ACL
        // (Users read/execute, SYSTEM and Administrators full control) from the MSI-installed folder.
        try
        {
            Directory.CreateDirectory(paths.RuntimeRoot);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            log($"could not create runtime directory {paths.RuntimeRoot}: {ex.Message}");
            return false;
        }
    }

    public static int Install(Action<string> log)
    {
        var paths = RemotePaths.Default();
        try
        {
            TryEnsureSecureDirectory(paths, log);
            TryEnsureRuntimeDirectory(paths, log);
            TryEnsureLogsDirectory(paths, log);
            string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BkCad.RemoteHost.exe");
            string zip = RuntimeArchive.LocateZip(Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory);
            using var scm = new WindowsScm();
            ServiceRecord? tunnel = scm.Query(RemoteDefaults.TunnelManagerServiceName);
            if (tunnel == null || !tunnel.ImagePath.Contains("BkCad.TunnelHost", StringComparison.OrdinalIgnoreCase))
            {
                log($"The BkCad remote engine requires the tunnel engine service {RemoteDefaults.TunnelManagerServiceName}. Install the tunnel component first.");
                return 1;
            }
            RuntimeArchive.EnsureExtracted(paths, zip, log);
            RemoveLegacyRuntime(paths, log);
            RemoveExisting(scm, log);
            BkCadLogPaths.DeleteLegacyLogs(Path.Combine(paths.DataRoot, "logs"), paths.LogsDir, log);
            BkCadLogPaths.PruneOldLogs(paths.LogsDir, DateTime.Today, log: log);
            bool created = false;
            try
            {
                scm.Create(new ServiceSpec(
                    RemotePaths.ServiceName,
                    RemotePaths.ServiceDisplayName,
                    RemotePaths.ServiceDescription,
                    CommandLine.Quote(exe) + " --service",
                    ServiceStates.AutoStart,
                    new[] { "TcpIp", RemoteDefaults.TunnelManagerServiceName }));
                created = true;
                scm.Start(RemotePaths.ServiceName, TimeSpan.FromSeconds(30));
                if (!WaitForHost(log))
                {
                    log("BkCad remote host service started but did not answer on its pipe.");
                    TryRemoveFailed(scm, log);
                    return 1;
                }
                RemoteEngineVersion.RecordInstalled(log);
                log($"BkCad remote host service installed (engine {RemoteEngineVersion.Current}).");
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
        var paths = RemotePaths.Default();
        try
        {
            using var scm = new WindowsScm();
            ServiceRecord? record = scm.Query(RemotePaths.ServiceName);
            if (record != null)
            {
                if (record.State != "stopped")
                {
                    try { scm.Stop(RemotePaths.ServiceName, TimeSpan.FromSeconds(20)); }
                    catch (ScmException ex) { log($"Stopping remote host service: {ex.Message}"); }
                }
                scm.Delete(RemotePaths.ServiceName);
                for (int i = 0; i < 50 && scm.Query(RemotePaths.ServiceName) != null; i++)
                    Thread.Sleep(100);
                log($"Removed remote host service {RemotePaths.ServiceName}.");
            }
            if (!keepConfig)
            {
                DeleteDirectory(paths.DataRoot, "remote host data", log);
                string? profileDir = Path.GetDirectoryName(paths.SystemConfigDir);
                if (!string.IsNullOrEmpty(profileDir) &&
                    string.Equals(Path.GetFileName(profileDir), "BkRemote", StringComparison.OrdinalIgnoreCase))
                    DeleteDirectory(profileDir, "BkRemote host configuration", log);
            }
            else
            {
                RemoveLegacyRuntime(paths, log);
                log("Kept BkCad remote host configuration for the next installation.");
            }
            if (!keepConfig || forgetVersion)
                RemoteEngineVersion.ClearInstalled(log);
            return 0;
        }
        catch (Exception ex)
        {
            log("Uninstall failed: " + ex.Message);
            return 1;
        }
    }

    // Older engine versions extracted the runtime to %ProgramData%\BkCad\Remote\runtime;
    // delete it after the runtime has moved next to the engine in the install folder.
    private static void RemoveLegacyRuntime(RemotePaths paths, Action<string> log)
    {
        string legacy = Path.Combine(paths.DataRoot, "runtime");
        if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacy)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.RuntimeRoot)),
                StringComparison.OrdinalIgnoreCase))
            return;
        DeleteDirectory(legacy, "legacy remote host runtime", log);
    }

    private static void RemoveExisting(WindowsScm scm, Action<string> log)
    {
        ServiceRecord? record = scm.Query(RemotePaths.ServiceName);
        if (record == null) return;
        if (record.State != "stopped")
        {
            try { scm.Stop(RemotePaths.ServiceName, TimeSpan.FromSeconds(15)); }
            catch (ScmException ex) { log($"Stopping existing remote host service: {ex.Message}"); }
        }
        scm.Delete(RemotePaths.ServiceName);
        for (int i = 0; i < 50 && scm.Query(RemotePaths.ServiceName) != null; i++)
            Thread.Sleep(100);
    }

    private static void TryRemoveFailed(WindowsScm scm, Action<string> log)
    {
        try
        {
            ServiceRecord? record = scm.Query(RemotePaths.ServiceName);
            if (record == null) return;
            if (record.State != "stopped") scm.Stop(RemotePaths.ServiceName, TimeSpan.FromSeconds(10));
            scm.Delete(RemotePaths.ServiceName);
        }
        catch (Exception ex) when (ex is ScmException or IOException or UnauthorizedAccessException)
        {
            log("Could not remove failed remote host service: " + ex.Message);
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

    private static bool WaitForHost(Action<string> log)
    {
        for (int attempt = 0; attempt < 80; attempt++)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", RemoteProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                pipe.Connect(500);
                byte[] request = Encoding.UTF8.GetBytes(
                    RemoteProtocol.Serialize(new RemoteRequest { Command = RemoteCommands.Ping }) + "\n");
                pipe.Write(request, 0, request.Length);
                pipe.Flush();
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                string? line = reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                RemoteResponse? response = line == null ? null : RemoteProtocol.Deserialize<RemoteResponse>(line);
                if (response is { Ok: true }) return true;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
            {
            }
            Thread.Sleep(100);
        }
        return false;
    }
}
