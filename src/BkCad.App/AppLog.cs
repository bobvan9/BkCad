// File logging under <app data>\logs. app.log is a rolling session log of
// startup, window changes, file opens/saves and handled errors; crash-*.log
// is a self-contained report of an unhandled exception (with the tail of
// app.log for context). Logging is best effort: it never throws into the
// caller and never blocks on a broken profile folder.

using System.Runtime.InteropServices;
using System.Text;
using BkCad.App.Chrome;
using BkCad.Core;

namespace BkCad.App;

internal static class AppLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8 = new(false);
    private static int _installed;
    private static Exception? _lastCrash;
    private static long _lastCrashTick;

    /// <summary>The log folder; follows BkCad_DATA like every other profile file.</summary>
    public static string Dir => Path.Combine(AppStore.Dir, "logs");

    public static string LogPath => Path.Combine(Dir, "app.log");

    /// <summary>Hooks the process-wide exception sources; call once before any window exists.</summary>
    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Crash(e.IsTerminating ? "AppDomain (terminating)" : "AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Warn("Unobserved task exception", e.Exception);
        Diagnostics.Error = (context, error) => Error(context, error);
    }

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message, Exception? error = null) => Write("WARN", message, error);

    public static void Error(string message, Exception? error = null) => Write("ERROR", message, error);

    /// <summary>Command-line arguments as one readable line, quoted only where needed.</summary>
    public static string FormatArgs(IEnumerable<string> args) =>
        string.Join(" ", args.Select(a => a.IndexOfAny([' ', '\t', '"']) >= 0 ? $"\"{a}\"" : a));

    /// <summary>Writes a crash report file and records a one-line summary in app.log.</summary>
    public static void Crash(string source, Exception? error)
    {
        try
        {
            lock (Gate)
            {
                var now = DateTime.Now;
                var tick = Environment.TickCount64;
                if (error != null)
                {
                    // WPF reports a UI-thread exception to the dispatcher first and to the
                    // AppDomain handler as it unwinds: one exception, one report.
                    if (ReferenceEquals(error, _lastCrash) || DuplicateRecent(error, tick)) return;
                    _lastCrash = error;
                    _lastCrashTick = tick;
                }
                var dir = Dir;
                Directory.CreateDirectory(dir);
                var stem = "crash-" + now.ToString("yyyyMMdd-HHmmss");
                var path = Path.Combine(dir, stem + ".log");
                for (var n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"{stem}-{n}.log");
                var text = new StringBuilder();
                text.AppendLine($"BkCad {AppInfo.VersionText} crash report");
                text.AppendLine($"Time: {now:yyyy-MM-dd HH:mm:ss.fff zzz}");
                text.AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture} process)");
                text.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
                text.AppendLine($"Process: {Environment.ProcessId} {Environment.ProcessPath}");
                text.AppendLine($"Args: {FormatArgs(Environment.GetCommandLineArgs().Skip(1))}");
                text.AppendLine($"Source: {source}");
                text.AppendLine();
                text.AppendLine(error != null ? error.ToString() : "(no exception object)");
                var tail = TailLocked(Path.Combine(dir, "app.log"), 80, 16 * 1024);
                if (tail.Length > 0)
                {
                    text.AppendLine();
                    text.AppendLine("--- recent app.log ---");
                    text.AppendLine(tail);
                }
                File.WriteAllText(path, text.ToString(), Utf8);
                var summary = error != null ? $"{error.GetType().Name}: {error.Message}" : "(no exception object)";
                AppendLocked("ERROR", $"Unhandled exception on {source}: {summary} (report: {path})", null);
            }
        }
        catch
        {
            // The crash path must never throw.
        }
    }

    private static bool DuplicateRecent(Exception error, long tick)
    {
        var since = tick - _lastCrashTick;
        return _lastCrash != null && since >= 0 && since < 5000 &&
               error.GetType() == _lastCrash.GetType() && error.Message == _lastCrash.Message;
    }

    private static void Write(string level, string message, Exception? error)
    {
        try
        {
            lock (Gate)
            {
                AppendLocked(level, message, error);
            }
        }
        catch
        {
            // A log failure must never disturb the app.
        }
    }

    private static void AppendLocked(string level, string message, Exception? error)
    {
        var dir = Dir;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "app.log");
        var info = new FileInfo(path);
        if (info.Exists && info.Length >= MaxBytes)
        {
            var backup = Path.Combine(dir, "app.1.log");
            if (File.Exists(backup)) File.Delete(backup);
            File.Move(path, backup);
        }
        var text = new StringBuilder();
        text.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(" [").Append(level).Append("] ").Append(message);
        if (error != null) text.Append(Environment.NewLine).Append(error);
        text.Append(Environment.NewLine);
        File.AppendAllText(path, text.ToString(), Utf8);
    }

    private static string TailLocked(string path, int maxLines, int maxBytes)
    {
        try
        {
            if (!File.Exists(path)) return "";
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = Math.Max(0, fs.Length - maxBytes);
            fs.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[fs.Length - start];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = fs.Read(buffer, read, buffer.Length - read);
                if (n == 0) break;
                read += n;
            }
            var text = Utf8.GetString(buffer, 0, read);
            if (start > 0)
            {
                var firstBreak = text.IndexOf('\n');
                if (firstBreak >= 0) text = text[(firstBreak + 1)..];
            }
            var lines = text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length > maxLines) lines = lines[^maxLines..];
            return string.Join(Environment.NewLine, lines);
        }
        catch
        {
            return "";
        }
    }
}
