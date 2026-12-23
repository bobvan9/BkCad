using BkCad.Update;
using BkCad.UpdateHost;

internal static class UpdateHostProgram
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
                return UpdateServiceHost.RunAsService();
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
                Console.WriteLine(UpdateEngineVersion.Current);
                return 0;
            case "--relaunch-app":
                return RelaunchApp();
            default:
                return UsageError($"unknown option '{args[0]}'");
        }
    }

    private static int RelaunchApp()
    {
        string? exe = InstalledAppVersion.LocateAppExe();
        if (exe == null) return 1;
        Action<string> log = SafeHostLog();
        try
        {
            log($"relaunching BkCad from {exe}.");
            using var launched = InteractiveLauncher.Launch(exe, "", Path.GetDirectoryName(exe) ?? "", log);
            return launched != null ? 0 : 1;
        }
        catch (Exception ex)
        {
            log("could not relaunch BkCad: " + ex.Message);
            return 1;
        }
    }

    private static Action<string> SafeHostLog()
    {
        try
        {
            var paths = UpdateHostPaths.Default();
            return HostLog.ForFile(Path.Combine(paths.LogsDir, "update.log")).Write;
        }
        catch (Exception)
        {
            return _ => { };
        }
    }

    private static int RunConsole()
    {
        var paths = UpdateHostPaths.Default();
        var log = HostLog.ConsoleOnly;
        ServiceInstaller.TryEnsureSecureDirectory(paths, log.Write);
        ServiceInstaller.TryEnsureLogsDirectory(paths, log.Write);
        try
        {
            Directory.CreateDirectory(paths.CacheDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write("could not create data directories: " + ex.Message);
            return 1;
        }
        using var http = UpdateFeed.CreateClient(UpdateEngineVersion.Current);
        using var downloadHttp = UpdateFeed.CreateDownloadClient(UpdateEngineVersion.Current);
        var engine = new UpdateEngine(http, downloadHttp, paths.CacheDir, paths.LogsDir,
            (message, error) => log.Write(error == null ? message : message + ": " + error.Message));
        var server = new UpdateHostServer(paths, engine, log.Write);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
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
        Console.WriteLine("BkCad.UpdateHost - BkCad background update service host");
        Console.WriteLine("  --service                   run the update service");
        Console.WriteLine("  --console                   run the update service in the console");
        Console.WriteLine("  --install-service           install and start the update service (requires administrator)");
        Console.WriteLine("  --uninstall-service [--keep-config] [--forget-version]  stop and remove the update service");
        Console.WriteLine("  --version                   print the update engine version");
        Console.WriteLine("  --relaunch-app              start BkCad in the signed-in user session");
    }
}
