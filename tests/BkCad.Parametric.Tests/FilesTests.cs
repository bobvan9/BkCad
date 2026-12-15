// Ported from reference/everything/src/parametric/tests/files.test.ts (AGPL-3.0-only).
// Part storage: listing, storage error wording, local deletion, damaged index
// rows, safe file names and the recovery copies left by closing tabs.

using System.Text.Json.Nodes;
using BkCad.Parametric.Platform;

namespace BkCad.Parametric.Tests;

[Collection("Puter")]
public class FilesTests : IDisposable
{
    private sealed class MemStorage : ILocalStorage
    {
        private readonly List<(string K, string V)> items = new();
        public int? Quota { get; set; }
        public int Length => items.Count;

        public string? GetItem(string key)
        {
            foreach (var it in items)
                if (it.K == key) return it.V;
            return null;
        }

        public void SetItem(string key, string value)
        {
            var idx = items.FindIndex(it => it.K == key);
            (string K, string V)? before = idx >= 0 ? items[idx] : null;
            if (idx >= 0) items[idx] = (key, value);
            else items.Add((key, value));
            if (Quota is int quota && items.Sum(it => it.K.Length + it.V.Length) > quota)
            {
                if (before == null) items.RemoveAll(it => it.K == key);
                else items[idx] = before.Value;
                throw new PuterError("Quota exceeded") { Name = "QuotaExceededError" };
            }
        }

        public void RemoveItem(string key) => items.RemoveAll(it => it.K == key);
        public void Clear() => items.Clear();
        public string? Key(int index) => index >= 0 && index < items.Count ? items[index].K : null;
        public void Seed(string key, string value) => items.Add((key, value));
        public bool Has(string key) => items.Any(it => it.K == key);
        public IEnumerable<string> Keys => items.Select(it => it.K);
    }

    private sealed class FakeDir : IOpfsDirectory
    {
        private readonly Func<string, Task> remove;
        public FakeDir(Func<string, Task> remove) => this.remove = remove;
        public Task RemoveEntry(string name) => remove(name);
    }

    public void Dispose()
    {
        Puter.SetPuterForTests(null);
        Files.LocalStorage = null;
        Files.GetOpfsDir = null;
        Files.Locks = null;
        Files.SendSaveMessage = null;
        Files.UserAgent = "";
        Files.MaxTouchPoints = 0;
    }

    private static MemStorage UseStorage()
    {
        var ls = new MemStorage();
        Files.LocalStorage = ls;
        return ls;
    }

    // ---- listParts ----

    [Fact]
    public async Task StillListsThePartsInThisBrowserWhenTheCloudCannotBeListed()
    {
        var ls = UseStorage();
        ls.SetItem("parametric:local-parts", """[{"id":"part-1","name":"Offline bracket","modified":1,"size":10}]""");
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "web",
            Auth = new PuterAuth { IsSignedIn = () => true },
            Fs = new PuterFS { Readdir = (_, _) => throw new PuterNetworkError("Failed to fetch") },
        });
        var errors = new List<Exception>();
        var parts = await Files.ListParts(e => errors.Add(e));
        Assert.Equal(new[] { "Offline bracket" }, parts.Select(p => p.Name).ToArray());
        Assert.Single(errors);
    }

    [Fact]
    public async Task ListsCloudPartsWhoseExtensionIsInCapitals()
    {
        UseStorage();
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "web",
            Auth = new PuterAuth { IsSignedIn = () => true },
            Fs = new PuterFS
            {
                Readdir = (_, _) => Task.FromResult(new List<PuterFSItem>
                {
                    new() { Name = "Gear.PARAMETRIC", Path = "/u/AppData/x/Parts/Gear.PARAMETRIC", Modified = 2 },
                    new() { Name = "notes.txt", Path = "/u/AppData/x/Parts/notes.txt", Modified = 1 },
                }),
            },
        });
        var parts = await Files.ListParts();
        Assert.Equal(new[] { "Gear" }, parts.Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task TreatsAMissingCloudFolderAsNoCloudPartsNotAsAnError()
    {
        UseStorage();
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "web",
            Auth = new PuterAuth { IsSignedIn = () => true },
            Fs = new PuterFS { Readdir = (_, _) => throw new PuterError { Code = "subject_does_not_exist" } },
        });
        var errors = new List<Exception>();
        Assert.Empty(await Files.ListParts(e => errors.Add(e)));
        Assert.Empty(errors);
    }

    // ---- storageError ----

    [Fact]
    public void StorageErrorExplainsNetworkFailuresAndAFullBrowserStorageInPlainWords()
    {
        foreach (var m in new[] { "Failed to fetch", "NetworkError when attempting to fetch resource.", "Load failed" })
            Assert.Matches("could not be reached", Puter.StorageError(new PuterNetworkError(m)));
        Assert.Matches("run out of storage space",
            Puter.StorageError(new PuterError("The operation failed because it would cause the application to exceed its storage quota.") { Name = "QuotaExceededError" }));
        Assert.Matches("Puter storage is full", Puter.StorageError(new PuterError { Code = "storage_limit_reached" }));
        Assert.Equal("Permission denied", Puter.StorageError(new Exception("Permission denied")));
        foreach (var e in new[] { new PuterError("Forbidden") { Status = 403 }, new PuterError { Code = "forbidden" }, new PuterError("Access denied") { Code = "access_denied" } })
            Assert.Matches("do not have permission.*Save As", Puter.StorageError(e));
    }

    // ---- local deletion ----

    private static void SetupLocalDeletion(Func<Task> removeEntry)
    {
        var ls = UseStorage();
        ls.SetItem("parametric:local-parts", """[{"id":"part-1","name":"Bracket","modified":1,"size":10}]""");
        Files.RememberRecent(PartLocation.Local("part-1"), "Bracket");
        Files.GetOpfsDir = () => Task.FromResult<IOpfsDirectory?>(new FakeDir(_ => removeEntry()));
    }

    [Fact]
    public async Task KeepsTheFileListedAndReportsADeletionFailure()
    {
        var failure = new PuterError("The file is in use") { Name = "NoModificationAllowedError" };
        SetupLocalDeletion(() => Task.FromException(failure));
        var thrown = await Assert.ThrowsAsync<PuterError>(() => Files.DeletePart(PartLocation.Local("part-1")));
        Assert.Same(failure, thrown);
        Assert.Single(await Files.ListParts());
        Assert.Single(Files.RecentParts());
    }

    [Fact]
    public async Task DoesNotReportSuccessWhenBrowserStorageIsUnavailable()
    {
        SetupLocalDeletion(() => Task.CompletedTask);
        Files.GetOpfsDir = null;
        var err = await Assert.ThrowsAsync<Exception>(() => Files.DeletePart(PartLocation.Local("part-1")));
        Assert.Matches("storage.*available", err.Message);
        Assert.Single(await Files.ListParts());
        Assert.Single(Files.RecentParts());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovesTheIndexAndRecentEntryAfterDeletionOrAnAlreadyMissingFile(bool missing)
    {
        SetupLocalDeletion(() =>
        {
            if (missing) throw new PuterError("Gone") { Name = "NotFoundError" };
            return Task.CompletedTask;
        });
        await Files.DeletePart(PartLocation.Local("part-1"));
        Assert.Empty(await Files.ListParts());
        Assert.Empty(Files.RecentParts());
    }

    // ---- damaged browser file lists ----

    [Fact]
    public async Task KeepsValidLocalEntriesWhenOtherIndexRowsAreMalformed()
    {
        var ls = UseStorage();
        ls.SetItem("parametric:local-parts",
            """[null,5,{},{"id":"bad","name":5},{"id":"","name":"Empty id"},{"id":"p1","name":"Bracket","modified":10,"size":20},{"id":"p2","name":"Plate","modified":"invalid","size":null}]""");
        var parts = await Files.ListParts();
        Assert.Equal(
            new (string, string, string, double, double?)[]
            {
                ("Bracket", "local", "p1", 10, 20),
                ("Plate", "local", "p2", 0, 0),
            },
            parts.Select(p => (p.Name, p.Location.Type, p.Location.Id, p.Modified, p.Size)).ToArray());
    }

    [Fact]
    public void DropsMalformedRecentLocationsAndStillRemembersNewParts()
    {
        var ls = UseStorage();
        ls.SetItem("parametric:recent",
            """[null,{},{"name":"Broken","location":{"type":"cloud"}},{"name":"Broken","location":{"type":"local","id":5}},{"name":"Broken","location":{"type":"other","id":"x"}},{"name":"Kept","location":{"type":"cloud","path":"Parts/kept.parametric"},"opened":1},{"name":"Also kept","location":{"type":"local","id":"p1"},"opened":null}]""");
        Assert.Equal(
            new (string, string, string, double)[]
            {
                ("Kept", "cloud", "Parts/kept.parametric", 1),
                ("Also kept", "local", "p1", 0),
            },
            Files.RecentParts().Select(r => (r.Name, r.Location.Type, r.Location.Type == "cloud" ? r.Location.Path : r.Location.Id, r.Opened)).ToArray());
        Files.RememberRecent(PartLocation.Local("new"), "New");
        Assert.Equal(new[] { "New", "Kept", "Also kept" }, Files.RecentParts().Select(p => p.Name).ToArray());
    }

    // ---- safeName ----

    [Fact]
    public void ShortensLongNamesWithoutSplittingACharacterInTwo()
    {
        var emoji = char.ConvertFromUtf32(0x1F600);
        var a119 = new string('a', 119);
        Assert.Equal(a119 + emoji, Files.SafeName(a119 + emoji + "tail"));
        Assert.Equal(a119, Files.SafeName(a119 + " b"));
        Assert.Equal("a-b-c", Files.SafeName(" a/b:c "));
        // Control characters cannot be in a file name; line breaks and tabs become spaces.
        Assert.Equal("Gear v2 plate B", Files.SafeName("Gear" + (char)0 + (char)7 + " v2" + (char)0x7f + (char)10 + "plate" + (char)9 + "B"));
        Assert.Equal("Untitled", Files.SafeName("" + (char)1 + (char)2));
    }

    // ---- recovery copies of closing tabs ----

    private static string Copy(int savedAt, int size) =>
        new JsonObject { ["savedAt"] = savedAt, ["doc"] = new JsonObject { ["name"] = "x" }, ["pad"] = new string('p', size) }.ToJsonString();

    [Fact]
    public void KeepsAllCopiesTogetherWithinTheirLimitDroppingTheOldestOfOtherTabs()
    {
        var m = new MemStorage { Quota = 10_000_000 };
        Files.LocalStorage = m;
        m.Seed("parametric:recovery-unload:old", Copy(1, 450_000));
        m.Seed("parametric:recovery-unload:newer", Copy(2, 450_000));
        Assert.True(Files.WriteRecoveryOnUnload(Copy(3, 300_000)));
        Assert.Equal(2, m.Keys.Count(k => k.StartsWith("parametric:recovery-unload:")));
        Assert.False(m.Has("parametric:recovery-unload:old"));
        // One copy larger than the limit is not written at all.
        Assert.False(Files.WriteRecoveryOnUnload(Copy(4, 1_100_000)));
    }

    [Fact]
    public void GivesWayWhenTheListOfPartsWouldNotFitBesideThem()
    {
        var m = new MemStorage { Quota = 1_000_000 };
        Files.LocalStorage = m;
        m.Seed("parametric:recovery-unload:other", Copy(1, 999_900));
        Files.RememberRecent(PartLocation.Local("part-1"), "Kept");
        Assert.Equal(new[] { "Kept" }, Files.RecentParts().Select(r => r.Name).ToArray());
        Assert.False(m.Has("parametric:recovery-unload:other"));
    }

    [Fact]
    public async Task RemovesTheUnloadCopyWithTheRecoveryCopyItBelongsTo()
    {
        var m = new MemStorage { Quota = 10_000_000 };
        Files.LocalStorage = m;
        m.Seed("parametric:recovery-unload:abc", Copy(1, 10));
        await Files.RemoveRecovery("recovery-abc.json");
        Assert.False(m.Has("parametric:recovery-unload:abc"));
    }
}
