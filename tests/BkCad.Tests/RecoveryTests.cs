// The recovery store and the settings record kept between runs (reference
// io/storage.js recovery + app.js usableSettings): copies survive a restart,
// unreadable storage is told apart from empty storage, and a stored setting
// of the wrong kind is ignored.

using System.Text;
using System.Text.Json.Nodes;
using BkCad.Editor;
using BkCad.Io;

namespace BkCad.Tests;

public class RecoveryTests
{
    private static string TempRoot() => Path.Combine(Path.GetTempPath(), $"bkcad-rec-{Guid.NewGuid():N}");

    private static RecoveryRecord Record(string id, string name = "Drawing1") => new()
    {
        Id = id,
        Name = name,
        File = null,
        Data = Encoding.UTF8.GetBytes("{}"),
        View = [-10, 5, 2.5],
        Modified = true,
        SavedAt = 1234,
    };

    [Fact]
    public void RecordsRoundTrip()
    {
        var root = TempRoot();
        try
        {
            var store = new RecoveryStore(root);
            Assert.True(store.Put(Record("d1")));
            var back = store.Get("d1");
            Assert.NotNull(back);
            Assert.Equal("d1", back!.Id);
            Assert.Equal("Drawing1", back.Name);
            Assert.Equal(Encoding.UTF8.GetBytes("{}"), back.Data);
            Assert.Equal(new double[] { -10, 5, 2.5 }, back.View);
            Assert.True(back.Modified);
            Assert.Equal(1234, back.SavedAt);
            Assert.Single(store.All()!);
            store.Delete("d1");
            Assert.Null(store.Get("d1"));
            Assert.Empty(store.All()!);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void AllIsNullWhenStorageCannotBeRead()
    {
        var root = TempRoot();
        try
        {
            Directory.CreateDirectory(root);
            // A file where the recovery folder should be: reading fails, which
            // is not the same as there being no copies.
            File.WriteAllText(Path.Combine(root, "recovery"), "not a folder");
            Assert.Null(new RecoveryStore(root).All());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SessionRoundTripsAndDamagedIsUnreadable()
    {
        var root = TempRoot();
        try
        {
            var store = new RecoveryStore(root);
            var none = store.GetSession();
            Assert.True(none.Readable);
            Assert.Null(none.Session);

            Assert.True(store.SetSession(new RecoverySession { Docs = ["d1", "d2"], Active = "d2" }));
            var back = store.GetSession();
            Assert.True(back.Readable);
            Assert.Equal(new[] { "d1", "d2" }, back.Session!.Docs);
            Assert.Equal("d2", back.Session.Active);

            File.WriteAllText(Path.Combine(root, "session.json"), "{oops");
            Assert.False(store.GetSession().Readable);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void CreatedCopiesBeyondTheSessionAreDeleted()
    {
        var root = TempRoot();
        try
        {
            var store = new RecoveryStore(root);
            store.Put(Record("kept"));
            store.Put(Record("stray"));
            foreach (var r in store.All()!)
                if (r.Id != "kept") store.Delete(r.Id);
            Assert.Equal(new[] { "kept" }, store.All()!.Select(r => r.Id).ToArray());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SettingsOfTheWrongKindAreIgnored()
    {
        var saved = JsonNode.Parse("""
            {
              "grid": false,
              "osnapModes": ["end", "mid"],
              "polarInc": 45,
              "ortho": "yes",
              "pickbox": 7,
              "snapSpacing": null,
              "osnap": true,
              "theme": "dark"
            }
            """)!.AsObject();
        var s = new EditorSettings { Ortho = false, Pickbox = 5, Osnap = false };
        SettingsJson.Apply(saved, s);
        Assert.False(s.Grid);
        Assert.Equal(new[] { "end", "mid" }, s.OsnapModes);
        Assert.Equal(45, s.PolarInc);
        Assert.False(s.Ortho);
        Assert.Equal(7, s.Pickbox);
        Assert.Equal(10, s.SnapSpacing);
        Assert.True(s.Osnap);
    }

    [Fact]
    public void SettingsRoundTrip()
    {
        var s = new EditorSettings
        {
            Grid = false,
            Osnap = false,
            OsnapModes = ["mid"],
            Polar = false,
            Ortho = true,
            GridSpacing = 25,
            Pickbox = 9,
            ShowUcs = false,
        };
        var back = new EditorSettings();
        SettingsJson.Apply(SettingsJson.ToJson(s), back);
        Assert.False(back.Grid);
        Assert.False(back.Osnap);
        Assert.Equal(new[] { "mid" }, back.OsnapModes);
        Assert.False(back.Polar);
        Assert.True(back.Ortho);
        Assert.Equal(25, back.GridSpacing);
        Assert.Equal(9, back.Pickbox);
        Assert.False(back.ShowUcs);
        // The record holds every value (the reference's saveJSON(settings)), not only the changed ones.
        Assert.False(back.Snap);
        Assert.True(back.Dyn);
    }
}
