// Local mail storage and reading rules: where the account index, cached
// messages and the WebView2 profile live, how often the background sync checks
// the server, how many of the newest messages a folder downloads on its first
// sync, and how the folder stays within its size limit. The window reads only
// this local store. When the limit is exceeded the oldest local copies are
// deleted together with their index entries; the server mailbox is never
// touched and those deleted messages are not downloaded again.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Mail;

public sealed class MailStorageSettings
{
    public const int DefaultLimitMb = 10 * 1024;
    public const int DefaultRecentCount = 100;
    public const int MinRecentCount = 1;
    public const int MaxRecentCount = 10000;
    public const int DefaultSyncMinutes = 15;
    public const int MinSyncMinutes = 1;
    public const int MaxSyncMinutes = 1440;

    public string Folder { get; set; } = "";
    public int LimitMb { get; set; } = DefaultLimitMb;
    public int RecentCount { get; set; } = DefaultRecentCount;
    public int SyncMinutes { get; set; } = DefaultSyncMinutes;

    /// <summary>This PC keeps its folder path to itself; the path is neither uploaded nor taken from the cloud.</summary>
    public bool KeepLocalFolder { get; set; }

    public MailStorageSettings Clone() => new()
    {
        Folder = Folder,
        LimitMb = LimitMb,
        RecentCount = RecentCount,
        SyncMinutes = SyncMinutes,
        KeepLocalFolder = KeepLocalFolder,
    };

    public MailStorageSettings Normalized() => new()
    {
        Folder = (Folder ?? "").Trim(),
        LimitMb = Math.Max(0, LimitMb),
        RecentCount = RecentCount < MinRecentCount ? DefaultRecentCount : Math.Min(RecentCount, MaxRecentCount),
        SyncMinutes = SyncMinutes < MinSyncMinutes ? DefaultSyncMinutes : Math.Min(SyncMinutes, MaxSyncMinutes),
        KeepLocalFolder = KeepLocalFolder,
    };

    public bool SameAs(MailStorageSettings other) =>
        LimitMb == other.LimitMb &&
        RecentCount == other.RecentCount &&
        SyncMinutes == other.SyncMinutes &&
        KeepLocalFolder == other.KeepLocalFolder &&
        string.Equals((Folder ?? "").Trim(), (other.Folder ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
}

internal static class MailStorageSettingsStore
{
    public static string FilePath => Path.Combine(AppStore.Dir, "mail", "storage.json");

    public static MailStorageSettings Load() => Load(FilePath);

    internal static MailStorageSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<MailStorageSettings>(File.ReadAllText(path));
                if (loaded != null) return loaded.Normalized();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing: defaults. Unreadable or damaged: defaults, recorded in the app log.
            AppLog.Warn($"Mail storage settings could not be read: {path}; defaults used.", ex);
        }
        return new MailStorageSettings();
    }

    public static void Save(MailStorageSettings settings)
    {
        Save(settings, FilePath);
        RoamService.Shared.NotifyLocalChanged();
    }

    internal static void Save(MailStorageSettings settings, string path)
    {
        var normalized = settings.Normalized();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(normalized));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Creates a custom storage folder if needed and checks that files can be written to it.</summary>
internal static class MailFolderPreparation
{
    /// <summary>Returns the normalized folder; an empty folder (the default location) always succeeds.</summary>
    public static bool TryPrepare(string folder, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        var trimmed = (folder ?? "").Trim();
        if (trimmed.Length == 0) return true;
        string path;
        try
        {
            path = MailStorageLayout.NormalizeFolder(trimmed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Warn($"Mail: storage folder path '{trimmed}' is not valid.", ex);
            error = Loc.T("The folder path is not valid.");
            return false;
        }
        var root = Path.GetPathRoot(path);
        if (root is { Length: >= 2 } && char.IsLetter(root[0]) && root[1] == ':' && !Directory.Exists(root))
        {
            error = Loc.T("The drive is not available on this PC.");
            return false;
        }
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, ".bkcad-write-test-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            normalized = path;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Warn($"Mail: storage folder '{path}' is not usable.", ex);
            error = ex is UnauthorizedAccessException or System.Security.SecurityException
                ? Loc.T("Access to the folder was denied.")
                : Loc.T("The folder cannot be created.");
            return false;
        }
    }

    public static bool TryLayout(MailStorageSettings settings, out MailStorageLayout layout)
    {
        try
        {
            layout = MailStorageLayout.For(settings);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            layout = default;
            return false;
        }
    }
}

/// <summary>
/// Folder layout for mail data. The default keeps the original locations
/// (mail\&lt;account&gt; and mail-webview under the app data folder); a custom
/// folder holds accounts\&lt;account&gt; and webview, so settings files stay
/// small and only mail data moves.
/// </summary>
internal readonly record struct MailStorageLayout(string Root, bool IsCustom)
{
    public static MailStorageLayout For(MailStorageSettings settings)
    {
        var folder = (settings.Folder ?? "").Trim();
        if (folder.Length == 0)
            return new MailStorageLayout(Path.GetFullPath(AppStore.Dir), false);
        return new MailStorageLayout(NormalizeFolder(folder), true);
    }

    public static string NormalizeFolder(string folder) =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables((folder ?? "").Trim()));

    public string AccountsRoot => IsCustom ? Path.Combine(Root, "accounts") : Path.Combine(Root, "mail");

    public string WebViewDir => IsCustom ? Path.Combine(Root, "webview") : Path.Combine(Root, "mail-webview");

    public string AccountDir(string email) => Path.Combine(AccountsRoot, AccountDirName(email));

    public bool SameAs(MailStorageLayout other) =>
        string.Equals(AccountsRoot, other.AccountsRoot, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(WebViewDir, other.WebViewDir, StringComparison.OrdinalIgnoreCase);

    public static string AccountDirName(string email)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant()));
        return Convert.ToHexStringLower(hash)[..16];
    }
}

internal sealed record MailMigrationResult(int CopiedFiles, int FailedFiles);

internal static class MailStorageMigration
{
    private static readonly string[] SkippedWebViewDirs =
    {
        "Cache", "Code Cache", "GPUCache", "ShaderCache", "DawnCache", "GrShaderCache", "GraphiteDawnCache",
    };

    public static bool Validate(MailStorageLayout from, MailStorageLayout to, out string? error)
    {
        error = null;
        if (SamePath(from.AccountsRoot, to.AccountsRoot) && SamePath(from.WebViewDir, to.WebViewDir)) return true;
        foreach (var source in new[] { from.AccountsRoot, from.WebViewDir })
        foreach (var dest in new[] { to.AccountsRoot, to.WebViewDir })
        {
            if (IsSameOrInside(dest, source))
            {
                error = Loc.T("The mail storage folder cannot be inside the folder already in use.");
                return false;
            }
        }
        return true;
    }

    public static bool IsSameOrInside(string path, string root)
    {
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase)) return true;
        return fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies account data and the WebView2 profile, then removes the old copies if every file made it.</summary>
    public static MailMigrationResult Migrate(MailStorageLayout from, MailStorageLayout to)
    {
        var sameAccounts = SamePath(from.AccountsRoot, to.AccountsRoot);
        var sameWebView = SamePath(from.WebViewDir, to.WebViewDir);
        if (sameAccounts && sameWebView) return new MailMigrationResult(0, 0);
        var copied = 0;
        var failed = 0;
        if (!sameAccounts && Directory.Exists(from.AccountsRoot))
        {
            foreach (var dir in Directory.EnumerateDirectories(from.AccountsRoot))
            {
                var dest = Path.Combine(to.AccountsRoot, Path.GetFileName(dir));
                if (IsSameOrInside(dest, dir) || IsSameOrInside(dir, dest)) continue;
                CopyTree(dir, dest, skipCaches: false, ref copied, ref failed);
            }
        }
        if (!sameWebView && Directory.Exists(from.WebViewDir))
            CopyTree(from.WebViewDir, to.WebViewDir, skipCaches: true, ref copied, ref failed);
        if (failed == 0)
        {
            if (!sameAccounts && Directory.Exists(from.AccountsRoot))
                foreach (var dir in Directory.EnumerateDirectories(from.AccountsRoot))
                    TryDeleteTree(dir);
            if (!sameWebView && Directory.Exists(from.WebViewDir))
                TryDeleteTree(from.WebViewDir);
        }
        return new MailMigrationResult(copied, failed);
    }

    private static void TryDeleteTree(string dir)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 4)
                {
                    AppLog.Warn($"Mail: temporary folder could not be deleted: {dir}", ex);
                    return;
                }
                Thread.Sleep(150 * (attempt + 1));
            }
        }
    }

    private static void CopyTree(string source, string dest, bool skipCaches, ref int copied, ref int failed)
    {
        try
        {
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.EnumerateFiles(source))
            {
                try
                {
                    CopyFile(file, Path.Combine(dest, Path.GetFileName(file)));
                    copied++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"Mail: file could not be copied during storage migration: {file}", ex);
                    failed++;
                }
            }
            foreach (var dir in Directory.EnumerateDirectories(source))
            {
                var name = Path.GetFileName(dir);
                if (skipCaches && SkippedWebViewDirs.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                CopyTree(dir, Path.Combine(dest, name), skipCaches, ref copied, ref failed);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Mail: folder could not be copied during storage migration: {source}", ex);
            failed++;
        }
    }

    private static void CopyFile(string source, string target)
    {
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Copy(source, target, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(150 * (attempt + 1));
            }
        }
    }
}

internal sealed record MailQuotaResult(long LimitBytes, long BeforeBytes, long AfterBytes, int RemovedCount, long RemovedBytes)
{
    public bool Trimmed => RemovedCount > 0;
    public bool StillOver => LimitBytes > 0 && AfterBytes > LimitBytes;
}

internal static class MailStorageQuota
{
    private sealed class AccountState
    {
        public string AccountDir { get; init; } = "";
        public string IndexPath { get; init; } = "";
        public MailIndexData Data { get; init; } = new();
        public HashSet<string> Pending { get; } = new(StringComparer.Ordinal);
        public HashSet<string> DeletedIds { get; } = new(StringComparer.Ordinal);
    }

    private sealed class Candidate
    {
        public long At { get; init; }
        public string Id { get; init; } = "";
        public FileInfo File { get; init; } = null!;
        public AccountState? Account { get; init; }
        public bool IsEml { get; init; }
    }

    public static long Measure(MailStorageLayout layout) =>
        MeasureTree(layout.AccountsRoot) + MeasureTree(layout.WebViewDir);

    public static MailQuotaResult Enforce(MailStorageSettings settings) =>
        Enforce(MailStorageLayout.For(settings), settings.LimitMb);

    public static MailQuotaResult Enforce(MailStorageLayout layout, int limitMb)
    {
        var limitBytes = limitMb <= 0 ? 0 : (long)limitMb * 1024 * 1024;
        var before = Measure(layout);
        if (limitBytes <= 0 || before <= limitBytes)
            return new MailQuotaResult(limitBytes, before, before, 0, 0);
        var accounts = LoadAccounts(layout);
        var estimated = before;
        var removed = 0;
        long removedBytes = 0;
        foreach (var candidate in Candidates(layout, accounts))
        {
            if (estimated <= limitBytes) break;
            try
            {
                var length = candidate.File.Length;
                candidate.File.Delete();
                removed++;
                removedBytes += length;
                estimated -= length;
                if (candidate.IsEml && candidate.Account != null) candidate.Account.DeletedIds.Add(candidate.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or already gone; try the next oldest.
                AppLog.Warn($"Mail quota: cached message could not be removed: {candidate.File.FullName}", ex);
            }
        }
        foreach (var account in accounts)
        {
            if (account.DeletedIds.Count == 0) continue;
            var removedEntries = 0;
            foreach (var box in account.Data.Boxes.Values)
                removedEntries += box.Entries.RemoveAll(e => account.DeletedIds.Contains(e.Id));
            if (removedEntries > 0)
                MailIndexStore.TrySaveFile(account.IndexPath, account.Data);
        }
        var after = Measure(layout);
        return new MailQuotaResult(limitBytes, before, after, removed, removedBytes);
    }

    private static long MeasureTree(string dir)
    {
        long total = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists) total += info.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"Mail quota: file size could not be read: {file}", ex);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Mail quota: folder could not be measured: {dir}", ex);
        }
        return total;
    }

    private static List<AccountState> LoadAccounts(MailStorageLayout layout)
    {
        var accounts = new List<AccountState>();
        try
        {
            if (!Directory.Exists(layout.AccountsRoot)) return accounts;
            foreach (var accountDir in Directory.EnumerateDirectories(layout.AccountsRoot))
            {
                var indexPath = Path.Combine(accountDir, "index.json");
                if (!MailIndexStore.TryLoadFile(indexPath, out var data))
                {
                    // Never delete cached files whose ownership we cannot read;
                    // otherwise a damaged index would leave the mailbox inconsistent.
                    continue;
                }
                var state = new AccountState { AccountDir = accountDir, IndexPath = indexPath, Data = data };
                foreach (var box in data.Boxes.Values)
                foreach (var entry in box.Entries)
                {
                    if (entry.Uid == 0 && !string.IsNullOrEmpty(entry.Id)) state.Pending.Add(entry.Id);
                }
                accounts.Add(state);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Mail quota: account folders could not be enumerated: {layout.AccountsRoot}", ex);
        }
        return accounts;
    }

    private static List<Candidate> Candidates(MailStorageLayout layout, List<AccountState> accounts)
    {
        var ranked = new List<Candidate>();
        foreach (var account in accounts)
        {
            var cacheDir = Path.Combine(account.AccountDir, "cache");
            var stagingDir = Path.Combine(account.AccountDir, "staging");
            if (!Directory.Exists(cacheDir) && !Directory.Exists(stagingDir)) continue;
            try
            {
                if (Directory.Exists(cacheDir))
                {
                    foreach (var path in Directory.EnumerateFiles(cacheDir, "*", SearchOption.TopDirectoryOnly))
                    {
                        var name = Path.GetFileName(path);
                        var isTemp = name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
                        var isEml = name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase);
                        if (!isTemp && !isEml) continue;
                        var id = isTemp ? name : Path.GetFileNameWithoutExtension(path);
                        if (isEml && account.Pending.Contains(id)) continue;
                        try
                        {
                            var file = new FileInfo(path);
                            var mtime = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeMilliseconds();
                            var at = isEml ? MailUuid.MsFromUuid(id) : mtime;
                            if (at <= 0) at = mtime;
                            ranked.Add(new Candidate { At = at, Id = id, File = file, Account = account, IsEml = isEml });
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            AppLog.Warn($"Mail quota: cached file could not be inspected: {path}", ex);
                        }
                    }
                }
                if (Directory.Exists(stagingDir))
                {
                    foreach (var path in Directory.EnumerateFiles(stagingDir, "*.tmp", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            var file = new FileInfo(path);
                            var mtime = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeMilliseconds();
                            ranked.Add(new Candidate { At = mtime, Id = Path.GetFileName(path), File = file });
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            AppLog.Warn($"Mail quota: staged file could not be inspected: {path}", ex);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Mail quota: cache folder could not be enumerated: {cacheDir}", ex);
            }
        }
        ranked.Sort((a, b) =>
        {
            var byTime = a.At.CompareTo(b.At);
            if (byTime != 0) return byTime;
            var byId = string.Compare(a.Id, b.Id, StringComparison.Ordinal);
            if (byId != 0) return byId;
            return string.Compare(a.File.FullName, b.File.FullName, StringComparison.OrdinalIgnoreCase);
        });
        return ranked;
    }
}
