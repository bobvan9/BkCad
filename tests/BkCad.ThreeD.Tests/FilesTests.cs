// Ported from reference/everything/src/parametric/tests/files.test.ts (AGPL-3.0-only).
// Part storage: listing, local deletion, damaged index rows, safe file names and
// the recovery copies left by closing tabs.

using System.Text;
using System.Text.Json.Nodes;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Platform;

namespace BkCad.ThreeD.Tests;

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
                throw new InvalidOperationException("Quota exceeded");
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

    private sealed class MemDir : IOpfsDirectory
    {
        private readonly Dictionary<string, byte[]> files = new();

        public Task<IOpfsFileHandle> GetFileHandle(string name, bool create = false)
        {
            if (!create && !files.ContainsKey(name)) return Task.FromException<IOpfsFileHandle>(new FileNotFoundException(name));
            return Task.FromResult<IOpfsFileHandle>(new Handle(this, name));
        }

        public Task RemoveEntry(string name)
        {
            files.Remove(name);
            return Task.CompletedTask;
        }

        public bool Holds(string name) => files.ContainsKey(name);

        private sealed class Handle : IOpfsFileHandle
        {
            private readonly MemDir dir;
            private readonly string name;
            public Handle(MemDir dir, string name)
            {
                this.dir = dir;
                this.name = name;
            }
            public Task<IOpfsFile> GetFile() => Task.FromResult<IOpfsFile>(new Entry(dir.files[name]));
            public Task WriteText(string text)
            {
                dir.files[name] = Encoding.UTF8.GetBytes(text);
                return Task.CompletedTask;
            }
            public Task WriteBytes(byte[] data)
            {
                dir.files[name] = data;
                return Task.CompletedTask;
            }
        }

        private sealed class Entry : IOpfsFile
        {
            private readonly byte[] data;
            public Entry(byte[] data) => this.data = data;
            public long Size => data.Length;
            public double LastModified => 1700000000000;
            public Task<string> Text() => Task.FromResult(Encoding.UTF8.GetString(data));
            public Task<byte[]> Bytes() => Task.FromResult(data);
        }
    }

    public void Dispose()
    {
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
    public async Task ListsLocalPartsOrderedByMostRecentlyModified()
    {
        var ls = UseStorage();
        ls.SetItem("parametric:local-parts", """[{"id":"part-1","name":"Offline bracket","modified":1,"size":10},{"id":"part-2","name":"Plate","modified":5,"size":20}]""");
        var parts = await Files.ListParts();
        Assert.Equal(new[] { "Plate", "Offline bracket" }, parts.Select(p => p.Name).ToArray());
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
        var failure = new IOException("The file is in use");
        SetupLocalDeletion(() => Task.FromException(failure));
        var thrown = await Assert.ThrowsAsync<IOException>(() => Files.DeletePart(PartLocation.Local("part-1")));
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
            if (missing) throw new FileNotFoundException("Gone");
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
            new (string, string, double, double?)[]
            {
                ("Bracket", "p1", 10, 20),
                ("Plate", "p2", 0, 0),
            },
            parts.Select(p => (p.Name, p.Location.Id, p.Modified, p.Size)).ToArray());
    }

    [Fact]
    public void DropsMalformedRecentLocationsAndStillRemembersNewParts()
    {
        var ls = UseStorage();
        ls.SetItem("parametric:recent",
            """[null,{},{"name":"Broken","location":{"type":"local"}},{"name":"Broken","location":{"type":"local","id":5}},{"name":"Broken","location":{"type":"other","id":"x"}},{"name":"Dropped","location":{"type":"cloud","path":"Parts/kept.bk3d"},"opened":1},{"name":"Also kept","location":{"type":"local","id":"p1"},"opened":null}]""");
        Assert.Equal(
            new (string, string, double)[]
            {
                ("Also kept", "p1", 0),
            },
            Files.RecentParts().Select(r => (r.Name, r.Location.Id, r.Opened)).ToArray());
        Files.RememberRecent(PartLocation.Local("new"), "New");
        Assert.Equal(new[] { "New", "Also kept" }, Files.RecentParts().Select(p => p.Name).ToArray());
    }

    // ---- part files the user chose on this computer ----

    [Fact]
    public async Task SavesAndLoadsAPartFileAtTheChosenPath()
    {
        var ls = UseStorage();
        var dir = Path.Combine(Path.GetTempPath(), "bk3d-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "Bracket.bk3d");
            const string text = """{"format":"3d","version":1,"name":"Bracket"}""";
            var payload = Encoding.UTF8.GetBytes(text);
            var saved = await Files.SavePart(PartLocation.File(path), "Bracket", payload);
            Assert.Equal(path, saved.Location.Path);
            var bytes = File.ReadAllBytes(path);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.Equal(text, Encoding.UTF8.GetString(bytes));
            Assert.Equal(payload, (await Files.LoadPart(PartLocation.File(path))).Data);
            var recent = Assert.Single(Files.RecentParts());
            Assert.True(recent.Location.IsFile);
            Assert.Equal(path, recent.Location.Path);
            Assert.Equal("Bracket", recent.Name);
            Assert.Equal(dir, Files.LocationLabel(recent.Location));
            Assert.True(Files.SameLocation(PartLocation.File(path), PartLocation.File(path.ToUpperInvariant())));
            Assert.False(Files.SameLocation(PartLocation.File(path), PartLocation.Local("part-1")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task SavesAndListsAPartInTheLocalLibrary()
    {
        var ls = UseStorage();
        var dir = new MemDir();
        Files.GetOpfsDir = () => Task.FromResult<IOpfsDirectory?>(dir);
        var doc = Document.NewDocument("Library bracket");
        doc.Features.Add(new ImportFeature { Id = "i1", Name = "body", Format = "step", Blob = "b1", FileName = "x.step" });
        doc.Blobs["b1"] = "ISO-10303-21;" + new string('S', 8000);
        var data = Document.SerializePart(doc);
        var loc = PartLocation.Local("part-7");
        await Files.SavePart(loc, "Library bracket", data);
        var back = Document.ParsePart((await Files.LoadPart(loc)).Data);
        Assert.Equal(doc.Blobs["b1"], back.Blobs["b1"]);
        Assert.True(dir.Holds("part-7.bk3d"));
        var row = Assert.Single(await Files.ListParts());
        Assert.Equal("Library bracket", row.Name);
        Assert.Equal(data.Length, (long)row.Size);
    }

    [Fact]
    public async Task ListsAndDeletesPartsAtChosenPaths()
    {
        var ls = UseStorage();
        var dir = Path.Combine(Path.GetTempPath(), "bk3d-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "Plate.bk3d");
            await Files.SavePart(PartLocation.File(path), "Plate", Encoding.UTF8.GetBytes("{}"));
            var entry = Assert.Single(await Files.ListParts());
            Assert.Equal("Plate", entry.Name);
            Assert.True(entry.Location.IsFile);
            Assert.Equal(path, entry.Location.Path);
            Assert.True(entry.Modified > 0);
            Assert.Equal(2d, entry.Size);
            Assert.Equal("Plate", Assert.Single(Files.RecentParts()).Name);
            await Files.DeletePart(PartLocation.File(path));
            Assert.False(File.Exists(path));
            Assert.Empty(await Files.ListParts());
            Assert.Empty(Files.RecentParts());
            Files.RememberRecent(PartLocation.File(Path.Combine(dir, "gone.bk3d")), "Gone");
            Assert.Empty(await Files.ListParts());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void KeepsRecentFilesAtChosenPathsAndDropsEmptyOnes()
    {
        var ls = UseStorage();
        ls.SetItem("parametric:recent",
            """[{"name":"Empty","location":{"type":"file","path":""},"opened":1},{"name":"On disk","location":{"type":"file","path":"C:\\Work\\Gear.bk3d"},"opened":2}]""");
        var recent = Assert.Single(Files.RecentParts());
        Assert.Equal("On disk", recent.Name);
        Assert.True(recent.Location.IsFile);
        Assert.Equal(@"C:\Work\Gear.bk3d", recent.Location.Path);
        Assert.Equal(@"C:\Work", Files.LocationLabel(recent.Location));
    }

    // ---- part file names ----

    [Fact]
    public void AcceptsNewAndLegacyPartExtensions()
    {
        Assert.True(Files.IsPartFile("Gear.bk3d"));
        Assert.True(Files.IsPartFile("Gear.BK3D"));
        Assert.True(Files.IsPartFile("Gear.parametric"));
        Assert.False(Files.IsPartFile("Gear.txt"));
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
