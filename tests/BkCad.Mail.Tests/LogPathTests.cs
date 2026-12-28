using BkCad.App;
using BkCad.Core;
using BkCad.Remote;
using BkCad.TunnelHost;
using BkCad.Update;
using BkCad.UpdateHost;

namespace BkCad.Mail.Tests;

public sealed class LogPathTests
{
    private static string[] EnvNames =>
    [
        BkCadLogPaths.EnvVar,
        TunnelPaths.DataEnvVar,
        RemotePaths.DataEnvVar,
        UpdateServiceDefaults.DataEnvVar,
    ];

    [Fact]
    public void ServiceLogDirs_DefaultToSingleProgramDataLogsFolder()
    {
        string?[] old = EnvNames.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            foreach (string name in EnvNames) Environment.SetEnvironmentVariable(name, null);
            string expected = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BkCad", "logs");

            Assert.Equal(expected, TunnelPaths.Default().LogsDir);
            Assert.Equal(expected, RemotePaths.Default().LogsDir);
            Assert.Equal(expected, UpdateHostPaths.Default().LogsDir);
            Assert.Equal(expected, UpdateServiceDefaults.UpdateLogsDir);
            Assert.Equal(expected, AppInfo.ServiceLogFolder);
        }
        finally
        {
            Restore(old);
        }
    }

    [Fact]
    public void LogDirOverride_AppliesToAllServices()
    {
        string?[] old = EnvNames.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            string shared = Path.Combine(Path.GetTempPath(), "bkcad_shared_logs_override");
            Environment.SetEnvironmentVariable(BkCadLogPaths.EnvVar, shared);
            Environment.SetEnvironmentVariable(TunnelPaths.DataEnvVar, Path.Combine(shared, "tunnel-data"));
            Environment.SetEnvironmentVariable(RemotePaths.DataEnvVar, Path.Combine(shared, "remote-data"));
            Environment.SetEnvironmentVariable(UpdateServiceDefaults.DataEnvVar, Path.Combine(shared, "update-data"));

            Assert.Equal(shared, TunnelPaths.Default().LogsDir);
            Assert.Equal(shared, RemotePaths.Default().LogsDir);
            Assert.Equal(shared, UpdateHostPaths.Default().LogsDir);
            Assert.Equal(shared, UpdateServiceDefaults.UpdateLogsDir);
        }
        finally
        {
            Restore(old);
        }
    }

    [Fact]
    public void ComponentDataOverride_KeepsLogsUnderComponentData()
    {
        string?[] old = EnvNames.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            string root = Path.Combine(Path.GetTempPath(), "bkcad_component_data_override");
            string tunnelData = Path.Combine(root, "tunnel");
            string remoteData = Path.Combine(root, "remote");
            string updateData = Path.Combine(root, "update");
            Environment.SetEnvironmentVariable(BkCadLogPaths.EnvVar, null);
            Environment.SetEnvironmentVariable(TunnelPaths.DataEnvVar, tunnelData);
            Environment.SetEnvironmentVariable(RemotePaths.DataEnvVar, remoteData);
            Environment.SetEnvironmentVariable(UpdateServiceDefaults.DataEnvVar, updateData);

            Assert.Equal(Path.Combine(tunnelData, "logs"), TunnelPaths.Default().LogsDir);
            Assert.Equal(Path.Combine(remoteData, "logs"), RemotePaths.Default().LogsDir);
            Assert.Equal(Path.Combine(updateData, "logs"), UpdateHostPaths.Default().LogsDir);
            Assert.Equal(Path.Combine(updateData, "logs"), UpdateServiceDefaults.UpdateLogsDir);
        }
        finally
        {
            Restore(old);
        }
    }

    [Fact]
    public void DailyFile_AppendsDateBeforeExtension()
    {
        string dir = Path.Combine(Path.GetTempPath(), "logs");
        string path = BkCadLogPaths.DailyFile(dir, "tunnel-office", new DateTime(2026, 12, 28));

        Assert.Equal(Path.Combine(dir, "tunnel-office-20261228.log"), path);
        Assert.True(BkCadLogPaths.TryParseDailyLogDate("tunnel-office-20261228.log", "tunnel-office", out DateTime date));
        Assert.Equal(new DateTime(2026, 12, 28), date);
        Assert.False(BkCadLogPaths.TryParseDailyLogDate("tunnel-office.log", "tunnel-office", out _));
        Assert.False(BkCadLogPaths.TryParseDailyLogDate("manager-20261340.log", "manager", out _));
        Assert.False(BkCadLogPaths.TryParseDailyLogDate("update-20261228.log.old", "update", out _));
    }

    [Fact]
    public void DeleteLegacyLogs_RemovesOldFolderDirectlyAndSkipsSamePath()
    {
        string root = Path.Combine(Path.GetTempPath(), "bkcad_legacy_log_tests", Guid.NewGuid().ToString("N"));
        string legacy = Path.Combine(root, "legacy-logs");
        string shared = Path.Combine(root, "shared", "logs");
        string same = Path.Combine(root, "same-logs");
        try
        {
            Directory.CreateDirectory(legacy);
            Directory.CreateDirectory(shared);
            Directory.CreateDirectory(same);
            File.WriteAllText(Path.Combine(legacy, "manager.log"), "old manager\n");
            File.WriteAllText(Path.Combine(legacy, "update.log.old"), "old update\n");
            File.WriteAllText(Path.Combine(shared, "manager-20261228.log"), "current manager\n");
            File.WriteAllText(Path.Combine(same, "manager-20261228.log"), "same path\n");
            var messages = new List<string>();

            BkCadLogPaths.DeleteLegacyLogs(legacy, shared, messages.Add);
            BkCadLogPaths.DeleteLegacyLogs(same, same, messages.Add);

            Assert.False(Directory.Exists(legacy));
            Assert.Equal("current manager\n", File.ReadAllText(Path.Combine(shared, "manager-20261228.log")));
            Assert.True(File.Exists(Path.Combine(same, "manager-20261228.log")));
            Assert.Single(messages);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void PruneOldLogs_DeletesExpiredAndLegacyLogs_KeepsCurrentAndUnrelated()
    {
        string root = Path.Combine(Path.GetTempPath(), "bkcad_log_prune_tests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            string[] keep =
            [
                "manager-20261129.log",
                "tunnel-office-20261228.log",
                "update-20261228.log",
                "remote-host-20261129.log",
                "install-20261228-120000.log",
                "app.log",
                "notes.txt",
            ];
            string[] remove =
            [
                "manager-20261128.log",
                "remote-host-20261128.log",
                "install-20261128-120000.log",
                "manager.log",
                "manager.log.old",
                "tunnel-office.log",
                "update.log.old",
                "remote-host.log",
            ];
            foreach (string name in keep.Concat(remove))
                File.WriteAllText(Path.Combine(root, name), name + "\n");
            var messages = new List<string>();

            int removed = BkCadLogPaths.PruneOldLogs(root, new DateTime(2026, 12, 28), 30, messages.Add);

            Assert.Equal(remove.Length, removed);
            foreach (string name in keep) Assert.True(File.Exists(Path.Combine(root, name)), name);
            foreach (string name in remove) Assert.False(File.Exists(Path.Combine(root, name)), name);
            Assert.Contains(messages, m => m.Contains("removed legacy log manager.log", StringComparison.Ordinal));
            Assert.Contains(messages, m => m.Contains("removed expired log manager-20261128.log", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void RecentDailyLogs_ReturnsNewestDatedFilesAndIgnoresLegacyNames()
    {
        string root = Path.Combine(Path.GetTempPath(), "bkcad_recent_logs_tests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "update-20261226.log"), "old\n");
            File.WriteAllText(Path.Combine(root, "update-20261228.log"), "newest\n");
            File.WriteAllText(Path.Combine(root, "update-20261227.log"), "middle\n");
            File.WriteAllText(Path.Combine(root, "update.log"), "legacy\n");
            File.WriteAllText(Path.Combine(root, "manager-20261228.log"), "other stem\n");

            IReadOnlyList<string> recent = BkCadLogPaths.RecentDailyLogs(root, "update", 2);

            string[] expected =
            [
                Path.Combine(root, "update-20261228.log"),
                Path.Combine(root, "update-20261227.log"),
            ];
            Assert.Equal(expected, recent);
            Assert.Equal(3, BkCadLogPaths.RecentDailyLogs(root, "update", 10).Count);
            Assert.Empty(BkCadLogPaths.RecentDailyLogs(Path.Combine(root, "missing"), "update", 2));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void HostLogs_WriteDatedFilesAndRemoveLegacyLogs()
    {
        string root = Path.Combine(Path.GetTempPath(), "bkcad_host_log_tests", Guid.NewGuid().ToString("N"));
        try
        {
            string tunnelDir = Path.Combine(root, "tunnel");
            string remoteDir = Path.Combine(root, "remote");
            string updateDir = Path.Combine(root, "update");
            Directory.CreateDirectory(tunnelDir);
            Directory.CreateDirectory(remoteDir);
            Directory.CreateDirectory(updateDir);
            File.WriteAllText(Path.Combine(tunnelDir, "manager.log"), "legacy\n");
            File.WriteAllText(Path.Combine(tunnelDir, "manager.log.old"), "legacy old\n");
            File.WriteAllText(Path.Combine(remoteDir, "remote-host.log"), "legacy\n");
            File.WriteAllText(Path.Combine(updateDir, "update.log"), "legacy\n");
            File.WriteAllText(Path.Combine(updateDir, "update.log.old"), "legacy old\n");

            BkCad.TunnelHost.HostLog.ForDailyFile(tunnelDir, "manager").Write("tunnel line");
            BkCad.RemoteHost.HostLog.ForDailyFile(remoteDir, "remote-host").Write("remote line");
            BkCad.UpdateHost.HostLog.ForDailyFile(updateDir, "update").Write("update line");

            DateTime today = DateTime.Now;
            string managerFile = BkCadLogPaths.DailyFile(tunnelDir, "manager", today);
            string remoteFile = BkCadLogPaths.DailyFile(remoteDir, "remote-host", today);
            string updateFile = BkCadLogPaths.DailyFile(updateDir, "update", today);
            Assert.Contains("tunnel line", File.ReadAllText(managerFile));
            Assert.Contains("remote line", File.ReadAllText(remoteFile));
            Assert.Contains("update line", File.ReadAllText(updateFile));
            Assert.False(File.Exists(Path.Combine(tunnelDir, "manager.log")));
            Assert.False(File.Exists(Path.Combine(tunnelDir, "manager.log.old")));
            Assert.False(File.Exists(Path.Combine(remoteDir, "remote-host.log")));
            Assert.False(File.Exists(Path.Combine(updateDir, "update.log")));
            Assert.False(File.Exists(Path.Combine(updateDir, "update.log.old")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void Restore(string?[] old)
    {
        string[] names = EnvNames;
        for (int i = 0; i < names.Length; i++) Environment.SetEnvironmentVariable(names[i], old[i]);
    }
}
