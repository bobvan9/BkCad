using System.Text.RegularExpressions;
using BkCad.App;

namespace BkCad.Mail.Tests;

public sealed class AppLogTests : IDisposable
{
    private readonly string? _oldDir;
    private readonly string _dir;

    public AppLogTests()
    {
        _oldDir = Environment.GetEnvironmentVariable("BKCad_DATA");
        _dir = Path.Combine(Path.GetTempPath(), "bkcad_log_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("BKCad_DATA", _dir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("BKCad_DATA", _oldDir);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string LogDir => Path.Combine(_dir, "logs");

    private static Exception Thrown(Action action) => Record.Exception(action)!;

    [Fact]
    public void Info_WritesTimestampedLine()
    {
        AppLog.Info("Opened drawing: C:\\work\\part.dwg (12 objects)");
        var text = File.ReadAllText(Path.Combine(LogDir, "app.log"));
        Assert.Matches(
            new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[INFO\] Opened drawing: C:\\work\\part\.dwg \(12 objects\)\r?\n$"),
            text);
    }

    [Fact]
    public void Error_WithException_AppendsMessageAndStack()
    {
        var thrown = Thrown(() => throw new InvalidOperationException("save failed: log-err"));
        AppLog.Error("Could not save drawing: C:\\work\\a.dwg", thrown);
        AppLog.Warn("Recovered with defaults.");
        var text = File.ReadAllText(Path.Combine(LogDir, "app.log"));
        Assert.Contains("[ERROR] Could not save drawing: C:\\work\\a.dwg", text);
        Assert.Contains("System.InvalidOperationException: save failed: log-err", text);
        Assert.Contains("[WARN] Recovered with defaults.", text);
    }

    [Fact]
    public void Crash_WritesReportWithContextAndRecentLog()
    {
        AppLog.Info("marker line before crash");
        var thrown = Thrown(() => throw new InvalidOperationException("boom-log-1"));

        AppLog.Crash("UI thread", thrown);

        var files = Directory.GetFiles(LogDir, "crash-*.log");
        var file = Assert.Single(files);
        Assert.Matches(new Regex(@"crash-\d{8}-\d{6}\.log$"), file);
        var report = File.ReadAllText(file);
        Assert.Contains("crash report", report);
        Assert.Contains("Source: UI thread", report);
        Assert.Contains("Process: ", report);
        Assert.Contains("System.InvalidOperationException: boom-log-1", report);
        Assert.Contains("--- recent app.log ---", report);
        Assert.Contains("marker line before crash", report);
        var log = File.ReadAllText(Path.Combine(LogDir, "app.log"));
        Assert.Contains("[ERROR] Unhandled exception on UI thread: InvalidOperationException: boom-log-1", log);
    }

    [Fact]
    public void Crash_SameExceptionReportedTwice_WritesOneReport()
    {
        var thrown = Thrown(() => throw new InvalidOperationException("boom-log-2"));

        AppLog.Crash("UI thread", thrown);
        AppLog.Crash("AppDomain (terminating)", thrown);
        AppLog.Crash("AppDomain (terminating)", new InvalidOperationException("boom-log-2"));

        Assert.Single(Directory.GetFiles(LogDir, "crash-*.log"));
    }

    [Fact]
    public void Log_RotatesToBackupWhenLarge()
    {
        Assert.Equal(Path.Combine(LogDir, "app.log"), AppLog.LogPath, ignoreCase: true);
        var chunk = new string('x', 1000);
        for (var i = 0; i < 1100; i++) AppLog.Info($"{i:D4} {chunk}");
        Assert.True(File.Exists(Path.Combine(LogDir, "app.1.log")));
        var current = File.ReadAllText(Path.Combine(LogDir, "app.log"));
        Assert.Contains("1099 ", current);
        Assert.True(new FileInfo(Path.Combine(LogDir, "app.log")).Length < 1024 * 1024);
    }

    [Fact]
    public void WritingToABrokenProfileNeverThrows()
    {
        var file = Path.Combine(_dir, "not-a-folder");
        File.WriteAllText(file, "x");
        Environment.SetEnvironmentVariable("BKCad_DATA", file);

        AppLog.Info("must not throw");
        AppLog.Warn("also fine", new InvalidOperationException("boom-log-3"));
        AppLog.Crash("probe", new InvalidOperationException("boom-log-4"));
    }

    [Fact]
    public void Install_IsIdempotent()
    {
        AppLog.Install();
        AppLog.Install();
    }
}
