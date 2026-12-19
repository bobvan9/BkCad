using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailStorageTests
{
    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bkcad_mail_tests", Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (Exception) { }
        }
    }

    [Fact]
    public void SettingsDefaultAndRoundTrip()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "storage.json");
        var missing = MailStorageSettingsStore.Load(path);
        Assert.Equal("", missing.Folder);
        Assert.Equal(10 * 1024, missing.LimitMb);
        Assert.Equal(100, missing.RecentCount);
        Assert.Equal(15, missing.SyncMinutes);

        MailStorageSettingsStore.Save(new MailStorageSettings
        {
            Folder = "  D:\\MailData  ",
            LimitMb = 512,
            RecentCount = 250,
            SyncMinutes = 30,
            KeepLocalFolder = true,
        }, path);
        Assert.Contains("\"SyncMinutes\":30", File.ReadAllText(path));
        var loaded = MailStorageSettingsStore.Load(path);
        Assert.Equal("D:\\MailData", loaded.Folder);
        Assert.Equal(512, loaded.LimitMb);
        Assert.Equal(250, loaded.RecentCount);
        Assert.Equal(30, loaded.SyncMinutes);
        Assert.True(loaded.KeepLocalFolder);
        Assert.True(loaded.SameAs(new MailStorageSettings { Folder = "d:\\maildata", LimitMb = 512, RecentCount = 250, SyncMinutes = 30, KeepLocalFolder = true }));
        Assert.False(loaded.SameAs(new MailStorageSettings { Folder = "D:\\MailData", LimitMb = 512, RecentCount = 250, SyncMinutes = 30 }));
        Assert.False(loaded.SameAs(new MailStorageSettings { Folder = "D:\\MailData", LimitMb = 0, RecentCount = 250, SyncMinutes = 30, KeepLocalFolder = true }));
        Assert.False(loaded.SameAs(new MailStorageSettings { Folder = "D:\\MailData", LimitMb = 512, RecentCount = 100, SyncMinutes = 30, KeepLocalFolder = true }));
        Assert.False(loaded.SameAs(new MailStorageSettings { Folder = "D:\\MailData", LimitMb = 512, RecentCount = 250, SyncMinutes = 15, KeepLocalFolder = true }));

        var clone = loaded.Clone();
        clone.Folder = "F:\\Other";
        clone.SyncMinutes = 5;
        Assert.True(clone.KeepLocalFolder);
        Assert.Equal("D:\\MailData", loaded.Folder);
        Assert.Equal(30, loaded.SyncMinutes);
        Assert.True(loaded.Normalized().KeepLocalFolder);

        var clamped = new MailStorageSettings { Folder = "", LimitMb = -3, RecentCount = 0, SyncMinutes = 0 }.Normalized();
        Assert.Equal(0, clamped.LimitMb);
        Assert.Equal("", clamped.Folder);
        Assert.Equal(100, clamped.RecentCount);
        Assert.Equal(15, clamped.SyncMinutes);
        Assert.Equal(50, new MailStorageSettings { RecentCount = 50 }.Normalized().RecentCount);
        Assert.Equal(10000, new MailStorageSettings { RecentCount = 999999 }.Normalized().RecentCount);
        Assert.Equal(1, new MailStorageSettings { SyncMinutes = 1 }.Normalized().SyncMinutes);
        Assert.Equal(15, new MailStorageSettings { SyncMinutes = -5 }.Normalized().SyncMinutes);
        Assert.Equal(1440, new MailStorageSettings { SyncMinutes = 1500 }.Normalized().SyncMinutes);

        // The sync interval is persisted with the other mail storage settings.

        // A profile saved before the sync interval and reading limit existed opens on the defaults.
        File.WriteAllText(path, "{\"Folder\":\"\",\"LimitMb\":1024}");
        var older = MailStorageSettingsStore.Load(path);
        Assert.Equal(1024, older.LimitMb);
        Assert.Equal(100, older.RecentCount);
        Assert.Equal(15, older.SyncMinutes);
    }

    [Fact]
    public void LayoutKeepsDefaultAndUsesSubfoldersForCustom()
    {
        var appData = Path.GetFullPath(AppStore.Dir);
        var fallback = MailStorageLayout.For(new MailStorageSettings());
        Assert.False(fallback.IsCustom);
        Assert.Equal(Path.Combine(appData, "mail"), fallback.AccountsRoot);
        Assert.Equal(Path.Combine(appData, "mail-webview"), fallback.WebViewDir);

        using var tmp = new TempDir();
        var custom = MailStorageLayout.For(new MailStorageSettings { Folder = tmp.Path });
        Assert.True(custom.IsCustom);
        Assert.Equal(Path.Combine(Path.GetFullPath(tmp.Path), "accounts"), custom.AccountsRoot);
        Assert.Equal(Path.Combine(Path.GetFullPath(tmp.Path), "webview"), custom.WebViewDir);
        Assert.True(custom.SameAs(MailStorageLayout.For(new MailStorageSettings { Folder = tmp.Path + Path.DirectorySeparatorChar })));
        Assert.False(custom.SameAs(fallback));

        var name = MailStorageLayout.AccountDirName(" User@Example.com ");
        Assert.Equal(16, name.Length);
        Assert.Equal(name, MailStorageLayout.AccountDirName("user@example.com"));
        Assert.Equal(name.ToLowerInvariant(), name);
        Assert.Equal(Path.Combine(custom.AccountsRoot, name), custom.AccountDir("user@example.com"));
    }

    [Fact]
    public void QuotaDeletesOldestLocalCopiesAndKeepsPendingAndUnrelatedFiles()
    {
        using var tmp = new TempDir();
        var layout = new MailStorageLayout(tmp.Path, true);
        var account = layout.AccountDir("a@example.com");
        var cache = Path.Combine(account, "cache");
        Directory.CreateDirectory(cache);

        static string Id(long ms) => MailUuid.Format(ms, new byte[10]);
        var pendingId = Id(1_000);
        var oldId = Id(2_000);
        var midId = Id(3_000);
        var newId = Id(4_000);
        foreach (var id in new[] { pendingId, oldId, midId, newId })
            File.WriteAllBytes(Path.Combine(cache, id + ".eml"), new byte[500_000]);

        var index = JsonSerializer.Serialize(new
        {
            Boxes = new Dictionary<string, object>
            {
                ["inbox"] = new
                {
                    Folder = "INBOX",
                    UidValidity = 7u,
                    Initialized = true,
                    HighWaterUid = 99u,
                    Entries = new[]
                    {
                        new { Id = pendingId, Name = "pending", Day = "2026-12-17", Ts = 1_000L, Key = "<p@x>", Uid = 0u, Size = 500_000L, Modified = 1L },
                        new { Id = oldId, Name = "old", Day = "2026-12-17", Ts = 2_000L, Key = "<o@x>", Uid = 5u, Size = 500_000L, Modified = 2L },
                        new { Id = midId, Name = "mid", Day = "2026-12-17", Ts = 3_000L, Key = "<m@x>", Uid = 6u, Size = 500_000L, Modified = 3L },
                        new { Id = newId, Name = "new", Day = "2026-12-17", Ts = 4_000L, Key = "<n@x>", Uid = 7u, Size = 500_000L, Modified = 4L },
                    },
                },
            },
            CustomFolders = new[]
            {
                new { Box = "f-V29yaw", Name = "Work", Path = "Work", Depth = 0 },
            },
        });
        var indexPath = Path.Combine(account, "index.json");
        File.WriteAllText(indexPath, index);

        var unrelated = Path.Combine(layout.Root, "unrelated.bin");
        File.WriteAllBytes(unrelated, new byte[3_000_000]);

        var before = MailStorageQuota.Measure(layout);
        var result = MailStorageQuota.Enforce(layout, 1);
        Assert.Equal(1L * 1024 * 1024, result.LimitBytes);
        Assert.Equal(before, result.BeforeBytes);
        Assert.Equal(2, result.RemovedCount);
        Assert.Equal(1_000_000, result.RemovedBytes);
        Assert.False(result.StillOver);
        Assert.True(result.AfterBytes <= result.LimitBytes);
        Assert.False(File.Exists(Path.Combine(cache, oldId + ".eml")));
        Assert.False(File.Exists(Path.Combine(cache, midId + ".eml")));
        Assert.True(File.Exists(Path.Combine(cache, pendingId + ".eml")));
        Assert.True(File.Exists(Path.Combine(cache, newId + ".eml")));
        Assert.True(File.Exists(unrelated));

        // Removing the local copies also removes their index entries; the folder's
        // watermark and custom folder list survive so the deleted mail is not pulled again.
        Assert.True(MailIndexStore.TryLoadFile(indexPath, out var data));
        var box = Assert.Single(data!.Boxes).Value;
        Assert.Equal("INBOX", box.Folder);
        Assert.Equal(7u, box.UidValidity);
        Assert.True(box.Initialized);
        Assert.Equal(99u, box.HighWaterUid);
        Assert.Equal(new[] { pendingId, newId }, box.Entries.Select(e => e.Id).ToArray());
        var folder = Assert.Single(data.CustomFolders);
        Assert.Equal("f-V29yaw", folder.Box);
        Assert.Equal("Work", folder.Name);
        Assert.Equal("Work", folder.Path);
        Assert.Equal(0, folder.Depth);

        var second = MailStorageQuota.Enforce(layout, 1);
        Assert.Equal(0, second.RemovedCount);
        Assert.True(File.Exists(Path.Combine(cache, pendingId + ".eml")));
        Assert.True(File.Exists(Path.Combine(cache, newId + ".eml")));
    }

    [Fact]
    public void QuotaSkipsAccountsWhoseIndexCannotBeRead()
    {
        using var tmp = new TempDir();
        var layout = new MailStorageLayout(tmp.Path, true);
        var account = layout.AccountDir("a@example.com");
        var cache = Path.Combine(account, "cache");
        Directory.CreateDirectory(cache);
        var id = MailUuid.Format(2_000, new byte[10]);
        var file = Path.Combine(cache, id + ".eml");
        File.WriteAllBytes(file, new byte[2_000_000]);
        var indexPath = Path.Combine(account, "index.json");
        File.WriteAllText(indexPath, "{not json");

        var result = MailStorageQuota.Enforce(layout, 1);
        Assert.Equal(0, result.RemovedCount);
        Assert.True(result.StillOver);
        Assert.True(File.Exists(file));
        Assert.Equal("{not json", File.ReadAllText(indexPath));
    }

    [Fact]
    public void QuotaDeletesStagingAndTempFilesByAgeAndKeepsOrphanCleanupOutOfOtherAccounts()
    {
        using var tmp = new TempDir();
        var layout = new MailStorageLayout(tmp.Path, true);
        var account = layout.AccountDir("a@example.com");
        var cache = Path.Combine(account, "cache");
        var staging = Path.Combine(account, "staging");
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(staging);

        var pendingId = MailUuid.Format(1_000, new byte[10]);
        var oldId = MailUuid.Format(DateTimeOffset.Parse("2026-01-03T00:00:00Z").ToUnixTimeMilliseconds(), new byte[10]);
        var orphanId = MailUuid.Format(DateTimeOffset.Parse("2026-01-04T00:00:00Z").ToUnixTimeMilliseconds(), new byte[10]);
        var pendingFile = Path.Combine(cache, pendingId + ".eml");
        var oldFile = Path.Combine(cache, oldId + ".eml");
        var orphanFile = Path.Combine(cache, orphanId + ".eml");
        var tempFile = Path.Combine(cache, "partial.tmp");
        var stagedFile = Path.Combine(staging, "download.tmp");
        File.WriteAllBytes(pendingFile, new byte[600_000]);
        File.WriteAllBytes(oldFile, new byte[500_000]);
        File.WriteAllBytes(orphanFile, new byte[600_000]);
        File.WriteAllBytes(tempFile, new byte[100_000]);
        File.WriteAllBytes(stagedFile, new byte[100_000]);
        File.SetLastWriteTimeUtc(tempFile, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(stagedFile, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        var data = new MailIndexData();
        var box = data.Box("inbox");
        box.Folder = "INBOX";
        box.UidValidity = 1;
        box.Initialized = true;
        box.HighWaterUid = 10;
        box.Entries.Add(new MailEntry { Id = pendingId, Name = "pending", Day = "2026-12-17", Ts = 1_000, Key = "<p@x>", Uid = 0, Size = 600_000 });
        box.Entries.Add(new MailEntry { Id = oldId, Name = "old", Day = "2026-12-17", Ts = 2_000, Key = "<o@x>", Uid = 5, Size = 500_000 });
        var indexPath = Path.Combine(account, "index.json");
        Assert.True(MailIndexStore.TrySaveFile(indexPath, data));

        // Limit: old .eml + orphan .eml + the two temp files must go, pending stays.
        var result = MailStorageQuota.Enforce(layout, 1);
        Assert.Equal(4, result.RemovedCount);
        Assert.True(result.AfterBytes <= result.LimitBytes);
        Assert.True(File.Exists(pendingFile));
        Assert.False(File.Exists(oldFile));
        Assert.False(File.Exists(orphanFile));
        Assert.False(File.Exists(tempFile));
        Assert.False(File.Exists(stagedFile));
        Assert.True(MailIndexStore.TryLoadFile(indexPath, out var after));
        Assert.Equal(pendingId, Assert.Single(after!.Boxes["inbox"].Entries).Id);
        Assert.Equal(10u, after.Boxes["inbox"].HighWaterUid);
    }

    [Fact]
    public void QuotaUnlimitedDoesNotDelete()
    {
        using var tmp = new TempDir();
        var layout = new MailStorageLayout(tmp.Path, true);
        var cache = Path.Combine(layout.AccountDir("a@example.com"), "cache");
        Directory.CreateDirectory(cache);
        var file = Path.Combine(cache, MailUuid.Format(1_000, new byte[10]) + ".eml");
        File.WriteAllBytes(file, new byte[2_000_000]);

        var result = MailStorageQuota.Enforce(layout, 0);
        Assert.Equal(0, result.LimitBytes);
        Assert.Equal(0, result.RemovedCount);
        Assert.False(result.StillOver);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void QuotaCountsWebViewProfileAndReportsStillOver()
    {
        using var tmp = new TempDir();
        var layout = new MailStorageLayout(tmp.Path, true);
        var profile = Path.Combine(layout.WebViewDir, "Default", "Local Storage");
        Directory.CreateDirectory(profile);
        File.WriteAllBytes(Path.Combine(profile, "data.ldb"), new byte[2_000_000]);

        var result = MailStorageQuota.Enforce(layout, 1);
        Assert.Equal(0, result.RemovedCount);
        Assert.True(result.StillOver);
        Assert.True(result.BeforeBytes >= 2_000_000);
        Assert.Equal(result.BeforeBytes, result.AfterBytes);
    }

    [Fact]
    public void MigrationCopiesDataAndProfileThenRemovesOld()
    {
        using var fromTmp = new TempDir();
        using var toTmp = new TempDir();
        var from = new MailStorageLayout(fromTmp.Path, true);
        var to = new MailStorageLayout(toTmp.Path, true);

        var oldAccount = from.AccountDir("a@example.com");
        Directory.CreateDirectory(Path.Combine(oldAccount, "cache"));
        File.WriteAllText(Path.Combine(oldAccount, "index.json"), "{\"Boxes\":{}}");
        File.WriteAllBytes(Path.Combine(oldAccount, "cache", "one.eml"), new byte[10]);

        var storage = Path.Combine(from.WebViewDir, "Default", "Local Storage", "leveldb");
        Directory.CreateDirectory(storage);
        File.WriteAllText(Path.Combine(storage, "data.ldb"), "draft");
        var cache = Path.Combine(from.WebViewDir, "Default", "Cache");
        Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, "http-cache.bin"), new byte[1000]);

        Assert.True(MailStorageMigration.Validate(from, to, out var error));
        Assert.Null(error);
        var result = MailStorageMigration.Migrate(from, to);
        Assert.Equal(0, result.FailedFiles);
        Assert.Equal(3, result.CopiedFiles);

        var newAccount = to.AccountDir("a@example.com");
        Assert.True(File.Exists(Path.Combine(newAccount, "index.json")));
        Assert.True(File.Exists(Path.Combine(newAccount, "cache", "one.eml")));
        Assert.Equal("draft", File.ReadAllText(Path.Combine(to.WebViewDir, "Default", "Local Storage", "leveldb", "data.ldb")));
        Assert.False(Directory.Exists(to.WebViewDir + Path.DirectorySeparatorChar + "Default" + Path.DirectorySeparatorChar + "Cache"));
        Assert.False(Directory.Exists(oldAccount));
        Assert.False(Directory.Exists(from.WebViewDir));

        var same = MailStorageMigration.Migrate(from, from);
        Assert.Equal(0, same.CopiedFiles);
        Assert.Equal(0, same.FailedFiles);
    }

    [Fact]
    public void FolderPreparationCreatesAndChecksTheFolder()
    {
        using var tmp = new TempDir();
        var nested = Path.Combine(tmp.Path, "mail", "store");
        Assert.True(MailFolderPreparation.TryPrepare("  " + nested + "  ", out var normalized, out var error));
        Assert.Equal(Path.GetFullPath(nested), normalized);
        Assert.Equal("", error);
        Assert.True(Directory.Exists(nested));
        Assert.Empty(Directory.GetFiles(nested));

        Assert.True(MailFolderPreparation.TryPrepare("", out var empty, out _));
        Assert.Equal("", empty);

        var invalid = Path.Combine(tmp.Path, "bad|name");
        Assert.False(MailFolderPreparation.TryPrepare(invalid, out _, out var badError));
        Assert.NotEqual("", badError);

        // An existing file in the way makes the folder unusable (like a missing drive).
        var blocker = Path.Combine(tmp.Path, "blocker");
        File.WriteAllText(blocker, "x");
        Assert.False(MailFolderPreparation.TryPrepare(blocker, out _, out var blockerError));
        Assert.Equal(BkCad.Editor.Loc.T("The folder cannot be created."), blockerError);
        Assert.False(MailFolderPreparation.TryPrepare(Path.Combine(blocker, "sub"), out _, out _));

        Assert.True(MailFolderPreparation.TryLayout(new MailStorageSettings { Folder = nested }, out var layout));
        Assert.True(layout.IsCustom);
    }

    [Fact]
    public void RoamFolderRequestIsTakenOnlyOnce()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "mail", "roam-folder.json");
        Assert.Null(MailRoamFolderStore.Load(path));
        Assert.Null(MailRoamFolderStore.Take(path));

        Assert.True(MailRoamFolderStore.Save(new MailRoamFolderRequest { Folder = "E:\\MailStore" }, path));
        Assert.Equal("E:\\MailStore", MailRoamFolderStore.Load(path)?.Folder);
        Assert.Equal("E:\\MailStore", MailRoamFolderStore.Take(path)?.Folder);
        Assert.False(File.Exists(path));
        Assert.Null(MailRoamFolderStore.Take(path));
    }

    [Fact]
    public void MigrationValidationRejectsNestedFolder()
    {
        using var tmp = new TempDir();
        var from = new MailStorageLayout(tmp.Path, true);
        var nestedInAccounts = new MailStorageLayout(Path.Combine(from.AccountsRoot, "nested"), true);
        var nestedInProfile = new MailStorageLayout(Path.Combine(from.WebViewDir, "nested"), true);
        using var other = new TempDir();
        var valid = new MailStorageLayout(other.Path, true);

        Assert.False(MailStorageMigration.Validate(from, nestedInAccounts, out var error));
        Assert.NotNull(error);
        Assert.False(MailStorageMigration.Validate(from, nestedInProfile, out _));
        Assert.True(MailStorageMigration.Validate(from, valid, out _));
        Assert.True(MailStorageMigration.Validate(from, from, out _));
    }
}
