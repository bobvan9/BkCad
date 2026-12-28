using System.Globalization;
using System.Security;

namespace BkCad.Core;

public static class BkCadLogPaths
{
    public const string EnvVar = "BKCad_LOG_DIR";
    public const int RetentionDays = 30;

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BkCad", "logs");

    public static string Resolve(string componentDataEnvVar)
    {
        string? overridden = Environment.GetEnvironmentVariable(EnvVar);
        if (!string.IsNullOrWhiteSpace(overridden)) return overridden!;
        string? componentData = Environment.GetEnvironmentVariable(componentDataEnvVar);
        if (!string.IsNullOrWhiteSpace(componentData)) return Path.Combine(componentData!, "logs");
        return DefaultRoot;
    }

    public static string DailyFile(string logsDir, string stem, DateTime localDate) =>
        Path.Combine(logsDir, stem + "-" + localDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");

    public static bool TryParseDailyLogDate(string fileName, string stem, out DateTime date)
    {
        date = default;
        string prefix = stem + "-";
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
            return false;
        int length = fileName.Length - prefix.Length - 4;
        if (length != 8) return false;
        return DateTime.TryParseExact(fileName.Substring(prefix.Length, 8), "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    public static IReadOnlyList<string> RecentDailyLogs(string logsDir, string stem, int count)
    {
        if (string.IsNullOrWhiteSpace(logsDir) || count <= 0 || !Directory.Exists(logsDir))
            return Array.Empty<string>();
        try
        {
            var dated = new List<KeyValuePair<DateTime, string>>();
            foreach (string path in Directory.EnumerateFiles(logsDir, stem + "-*.log"))
            {
                if (TryParseDailyLogDate(Path.GetFileName(path), stem, out DateTime date))
                    dated.Add(new KeyValuePair<DateTime, string>(date, path));
            }
            dated.Sort((a, b) => b.Key.CompareTo(a.Key));
            var result = new List<string>();
            for (int i = 0; i < dated.Count && i < count; i++)
                result.Add(dated[i].Value);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return Array.Empty<string>();
        }
    }

    public static void DeleteLegacyLogs(string legacyLogsDir, string sharedLogsDir, Action<string> log)
    {
        try
        {
            string source = Path.GetFullPath(legacyLogsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string target = Path.GetFullPath(sharedLogsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return;
            if (!Directory.Exists(legacyLogsDir)) return;
            Directory.Delete(legacyLogsDir, recursive: true);
            log($"removed old log folder {legacyLogsDir}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            log($"could not remove old log folder {legacyLogsDir}: {ex.Message}");
        }
    }

    public static int PruneOldLogs(string logsDir, DateTime today, int retentionDays = RetentionDays, Action<string>? log = null)
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(logsDir)) return 0;
            int days = Math.Max(1, retentionDays);
            DateTime cutoff = today.Date.AddDays(-(days - 1));
            foreach (string path in Directory.EnumerateFiles(logsDir))
            {
                string name = Path.GetFileName(path);
                string? reason = null;
                if (TryGetServiceLogDate(name, out DateTime fileDate))
                {
                    if (fileDate < cutoff) reason = "expired";
                }
                else if (IsLegacyServiceLog(name))
                {
                    reason = "legacy";
                }
                if (reason == null) continue;
                try
                {
                    File.Delete(path);
                    removed++;
                    log?.Invoke($"removed {reason} log {name}.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                    log?.Invoke($"could not remove {reason} log {name}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            log?.Invoke($"could not clean old logs in {logsDir}: {ex.Message}");
        }
        return removed;
    }

    private static bool TryGetServiceLogDate(string name, out DateTime date)
    {
        date = default;
        if (!name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.StartsWith("install-", StringComparison.OrdinalIgnoreCase))
        {
            string stem = name.Substring(0, name.Length - 4);
            if (stem.Length != 23 || stem[16] != '-') return false;
            return DateTime.TryParseExact(stem.Substring(8, 8), "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }
        bool known = name.StartsWith("manager-", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("remote-host-", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("update-", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("tunnel-", StringComparison.OrdinalIgnoreCase);
        if (!known) return false;
        string logStem = name.Substring(0, name.Length - 4);
        int dash = logStem.LastIndexOf('-');
        if (dash < 0 || logStem.Length - dash - 1 != 8) return false;
        return DateTime.TryParseExact(logStem.Substring(dash + 1), "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static bool IsLegacyServiceLog(string name)
    {
        bool logLike = name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                       name.EndsWith(".log.old", StringComparison.OrdinalIgnoreCase);
        if (!logLike) return false;
        return name.StartsWith("manager.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("remote-host.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("update.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("tunnel-", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("install-", StringComparison.OrdinalIgnoreCase);
    }
}
