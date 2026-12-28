using System.Text;
using BkCad.TunnelHost;

internal static class TunnelHostProgram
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
            case "--manager-service":
                return ManagerServiceHost.RunAsService();
            case "--tunnel-service":
                return args.Length >= 2 ? TunnelServiceEntry.Run(args[1]) : UsageError("missing configuration path");
            case "--install-service":
                return ServiceInstaller.Install(WriteConsole);
            case "--uninstall-service":
                return ServiceInstaller.Uninstall(
                    args.Any(a => string.Equals(a, "--keep-config", StringComparison.OrdinalIgnoreCase)),
                    args.Any(a => string.Equals(a, "--forget-version", StringComparison.OrdinalIgnoreCase)),
                    WriteConsole);
            case "--manager-console":
                return RunManagerConsole();
            default:
                return UsageError($"unknown option '{args[0]}'");
        }
    }

    private static int RunManagerConsole()
    {
        var paths = TunnelPaths.Default();
        var log = HostLog.ConsoleOnly;
        ServiceInstaller.TryEnsureSecureDirectory(paths, log.Write);
        ServiceInstaller.TryEnsureLogsDirectory(paths, log.Write);
        try
        {
            Directory.CreateDirectory(paths.ConfigsDir);
        }
        catch (Exception ex)
        {
            log.Write("could not create data directories: " + ex.Message);
            return 1;
        }
        using var scm = new WindowsScm();
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BkCad.TunnelHost.exe");
        var server = new ManagerServer(scm, paths, exe, log.Write);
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
        Console.WriteLine("BkCad.TunnelHost - built-in WireGuard tunnel service host");
        Console.WriteLine("  --manager-service           run the tunnel manager service");
        Console.WriteLine("  --manager-console           run the tunnel manager in the console");
        Console.WriteLine("  --tunnel-service <conf>     run a WireGuard tunnel service");
        Console.WriteLine("  --install-service           remove conflicting external tunnel services, then install and start the manager service");
        Console.WriteLine("  --uninstall-service [--keep-config] [--forget-version]  stop and remove BkCad tunnel services");
    }
}
