using BkCad.Remote;
using BkCad.RemoteHost;

internal static class RemoteHostProgram
{
    internal static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }
        switch (args[0].ToLowerInvariant())
        {
            case "--service":
                return RemoteServiceHost.RunAsService();
            case "--console":
                return RunConsole();
            case "--install-service":
                return ServiceInstaller.Install(WriteConsole);
            case "--uninstall-service":
                return ServiceInstaller.Uninstall(
                    args.Any(a => string.Equals(a, "--keep-config", StringComparison.OrdinalIgnoreCase)),
                    args.Any(a => string.Equals(a, "--forget-version", StringComparison.OrdinalIgnoreCase)),
                    WriteConsole);
            case "--version":
                Console.WriteLine(RemoteEngineVersion.Current);
                return 0;
            case "--cm-guard":
                return CmGuard.Run(args);
            default:
                return UsageError($"unknown option '{args[0]}'");
        }
    }

    private static int RunConsole()
    {
        var paths = RemotePaths.Default();
        var log = HostLog.ConsoleOnly;
        ServiceInstaller.TryEnsureSecureDirectory(paths, log.Write);
        ServiceInstaller.TryEnsureRuntimeDirectory(paths, log.Write);
        try { Directory.CreateDirectory(paths.LogsDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write("could not create log directory: " + ex.Message);
            return 1;
        }
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BkCad.RemoteHost.exe");
        string zip = RuntimeArchive.LocateZip(Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory);
        var supervisor = new RemoteHostSupervisor(paths, zip, log.Write);
        var server = new RemoteHostServer(supervisor, log.Write);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            server.Stop();
            cts.Cancel();
        };
        server.RunAsync(cts.Token).GetAwaiter().GetResult();
        return 0;
    }

    private static int UsageError(string message)
    {
        Console.Error.WriteLine(message);
        PrintUsage();
        return 2;
    }

    private static void WriteConsole(string message) => Console.WriteLine(message);

    private static void PrintUsage()
    {
        Console.WriteLine("BkCad.RemoteHost - built-in remote assistance host service");
        Console.WriteLine("  --service                   run the remote host service");
        Console.WriteLine("  --console                   run the remote host in the console");
        Console.WriteLine("  --install-service           install and start the remote host service (requires the tunnel engine)");
        Console.WriteLine("  --uninstall-service [--keep-config] [--forget-version]  stop and remove the remote host service");
        Console.WriteLine("  --version                   print the remote engine version");
    }
}
