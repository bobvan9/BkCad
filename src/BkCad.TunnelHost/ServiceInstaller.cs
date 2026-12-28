using System.IO.Pipes;
using System.Security;
using System.Security.AccessControl;
using System.Text;
using BkCad.Core;
using BkCad.Tunnel;

namespace BkCad.TunnelHost;

internal static class ServiceInstaller
{
    private const string DataRootSddl = "O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
    private const string LogsDirSddl = "O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FRFX;;;BU)";

    public static bool TryEnsureSecureDirectory(TunnelPaths paths, Action<string> log)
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

    public static bool TryEnsureLogsDirectory(TunnelPaths paths, Action<string> log)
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

    public static int Install(Action<string> log)
    {
        var paths = TunnelPaths.Default();
        try
        {
            TryEnsureSecureDirectory(paths, log);
            TryEnsureLogsDirectory(paths, log);
            Directory.CreateDirectory(paths.ConfigsDir);
            string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BkCad.TunnelHost.exe");
            using var scm = new WindowsScm();
            RemoveManagerServices(scm, log);
            if (RemoveLegacyOwnedTunnelServices(scm, paths, log) > 0)
            {
                log("Legacy BkCad tunnel services could not be removed.");
                return 1;
            }
            ConflictCleanupResult cleaned = TunnelConflictCleaner.Create(scm, paths, log).Clean();
            if (cleaned.Failures > 0)
            {
                log("Conflicting external WireGuard tunnel services could not be removed.");
                return 1;
            }
            BkCadLogPaths.DeleteLegacyLogs(Path.Combine(paths.DataRoot, "logs"), paths.LogsDir, log);
            BkCadLogPaths.PruneOldLogs(paths.LogsDir, DateTime.Today, log: log);
            scm.Create(new ServiceSpec(
                TunnelPaths.ManagerServiceName,
                TunnelPaths.ManagerDisplayName,
                TunnelPaths.ManagerDescription,
                CommandLine.Quote(exe) + " --manager-service",
                ServiceStates.AutoStart,
                Array.Empty<string>()));
            scm.Start(TunnelPaths.ManagerServiceName, TimeSpan.FromSeconds(20));
            if (!WaitForManager(log))
            {
                log("BkCad tunnel manager service started but did not answer on its pipe.");
                return 1;
            }
            TunnelEngineVersion.RecordInstalled(log);
            log($"BkCad tunnel manager service installed (engine {TunnelEngineVersion.Current}).");
            return 0;
        }
        catch (Exception ex)
        {
            log("Install failed: " + ex.Message);
            return 1;
        }
    }

    public static int Uninstall(bool keepConfig, bool forgetVersion, Action<string> log)
    {
        var paths = TunnelPaths.Default();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int failures = 0;
        try
        {
            using var scm = new WindowsScm();
            try
            {
                RemoveManagerServices(scm, log);
            }
            catch (Exception ex)
            {
                log("Manager service removal failed: " + ex.Message);
                failures++;
            }

            CollectTunnelNames(paths, names);
            foreach (string tunnelName in names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                foreach (string serviceName in ServiceNames(tunnelName, paths))
                {
                    try
                    {
                        ServiceRecord? record = scm.Query(serviceName);
                        if (record == null) continue;
                        if (!TunnelOwnership.IsOwned(tunnelName, record.ImagePath, paths))
                        {
                            log($"Leaving external tunnel service {serviceName} in place.");
                            continue;
                        }
                        if (record.State != TunnelStates.Stopped)
                            scm.Stop(serviceName, TimeSpan.FromSeconds(20));
                        scm.Delete(serviceName);
                        log($"Removed tunnel service {serviceName}.");
                    }
                    catch (Exception ex) when (ex is ScmException or IOException or UnauthorizedAccessException)
                    {
                        log($"Could not remove {serviceName}: {ex.Message}");
                        failures++;
                    }
                }
            }

            if (!keepConfig)
            {
                try
                {
                    if (Directory.Exists(paths.DataRoot))
                    {
                        Directory.Delete(paths.DataRoot, recursive: true);
                        log("Removed BkCad tunnel data and configurations.");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log("Could not remove tunnel data: " + ex.Message);
                    failures++;
                }
            }
            else
            {
                log("Kept BkCad tunnel configurations for the next installation.");
            }
            if (!keepConfig || forgetVersion)
                TunnelEngineVersion.ClearInstalled(log);
            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            log("Uninstall failed: " + ex.Message);
            return 1;
        }
    }

    private static IEnumerable<string> ServiceNames(string tunnelName, TunnelPaths paths)
    {
        yield return paths.ServiceName(tunnelName);
        yield return TunnelPaths.LegacyTunnelServicePrefix + tunnelName;
    }

    private static int RemoveLegacyOwnedTunnelServices(WindowsScm scm, TunnelPaths paths, Action<string> log)
    {
        IReadOnlyList<ServiceRecord> records;
        try
        {
            records = scm.Enumerate(TunnelPaths.LegacyTunnelServicePrefix);
        }
        catch (Exception ex) when (ex is ScmException or IOException or UnauthorizedAccessException)
        {
            log("Legacy tunnel service check failed: " + ex.Message);
            return 1;
        }
        int failures = 0;
        foreach (ServiceRecord record in records.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            string serviceName = record.Name;
            if (!serviceName.StartsWith(TunnelPaths.LegacyTunnelServicePrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            string tunnelName = serviceName[TunnelPaths.LegacyTunnelServicePrefix.Length..];
            if (!TunnelName.IsValid(tunnelName))
                continue;
            if (!TunnelOwnership.IsOwned(tunnelName, record.ImagePath, paths))
                continue;
            try
            {
                if (record.State != TunnelStates.Stopped)
                    scm.Stop(serviceName, TimeSpan.FromSeconds(20));
                scm.Delete(serviceName);
                log($"Removed legacy tunnel service {serviceName}.");
            }
            catch (Exception ex) when (ex is ScmException or IOException or UnauthorizedAccessException)
            {
                failures++;
                log($"Could not remove legacy tunnel service {serviceName}: {ex.Message}");
            }
        }
        return failures;
    }

    private static void RemoveManagerServices(WindowsScm scm, Action<string> log)
    {
        RemoveManagerService(scm, TunnelPaths.ManagerServiceName, log);
        RemoveManagerService(scm, TunnelPaths.LegacyManagerServiceName, log);
    }

    private static void RemoveManagerService(WindowsScm scm, string name, Action<string> log)
    {
        var record = scm.Query(name);
        if (record == null) return;
        if (record.State != TunnelStates.Stopped)
        {
            try { scm.Stop(name, TimeSpan.FromSeconds(15)); }
            catch (ScmException ex) { log($"Stopping manager service {name}: {ex.Message}"); }
        }
        scm.Delete(name);
        for (int i = 0; i < 50 && scm.Query(name) != null; i++)
            Thread.Sleep(100);
    }

    private static void CollectTunnelNames(TunnelPaths paths, HashSet<string> names)
    {
        string[] prefixes = { TunnelPaths.TunnelServicePrefix, TunnelPaths.LegacyTunnelServicePrefix };
        try
        {
            using var services = Microsoft.Win32.RegistryKey
                .OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                .OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services != null)
            {
                foreach (string sub in services.GetSubKeyNames())
                {
                    foreach (string prefix in prefixes)
                    {
                        if (!sub.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        string name = sub[prefix.Length..];
                        if (TunnelName.IsValid(name)) names.Add(name);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        try
        {
            if (Directory.Exists(paths.ConfigsDir))
            {
                foreach (string file in Directory.EnumerateFiles(paths.ConfigsDir, "*.conf"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (TunnelName.IsValid(name)) names.Add(name);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool WaitForManager(Action<string> log)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", TunnelProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                pipe.Connect(500);
                byte[] request = Encoding.UTF8.GetBytes(
                    TunnelProtocol.Serialize(new TunnelRequest { Command = TunnelCommands.Ping }) + "\n");
                pipe.Write(request, 0, request.Length);
                pipe.Flush();
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                string? line = reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                TunnelResponse? response = line == null ? null : TunnelProtocol.Deserialize<TunnelResponse>(line);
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
