// Ported from reference/everything/src/parametric/tests/share.test.ts (AGPL-3.0-only).
// Listing parts other people shared with the current Puter user.

using BkCad.Parametric.App;
using BkCad.Parametric.Platform;

namespace BkCad.Parametric.Tests;

[Collection("Puter")]
public class ShareTests : IDisposable
{
    public void Dispose() => Puter.SetPuterForTests(null);

    [Fact]
    public async Task FollowsTheCursorThroughShortPagesAndKeepsOnlyPartFiles()
    {
        var pages = new Dictionary<string, SharedListPage>
        {
            ["start"] = new()
            {
                Items =
                {
                    new SharedItem { Name = "Bracket.parametric", Path = "/alice/Parts/Bracket.parametric", Modified = 1700000000, Owner = new ShareHolder { Username = "alice" }, Mode = "write" },
                },
                Cursor = "p2",
            },
            ["p2"] = new() { Cursor = "p3" },
            ["p3"] = new()
            {
                Items =
                {
                    new SharedItem { Name = "notes.txt", Path = "/bob/notes.txt" },
                    new SharedItem { Name = "Parts", Path = "/bob/Parts", IsDir = true },
                    new SharedItem { Name = "Flange.Parametric", Path = "/bob/Flange.Parametric", Owner = "bob" },
                },
                Cursor = null,
            },
        };
        var calls = new List<string?>();
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "app",
            Fs = new PuterFS
            {
                ListShared = opts =>
                {
                    calls.Add(opts?.Cursor);
                    return Task.FromResult(pages[opts?.Cursor ?? "start"]);
                },
            },
        });
        var items = await Share.SharedWithMe();
        Assert.Equal(new string?[] { null, "p2", "p3" }, calls.ToArray());
        Assert.Equal(
            new (string, string, string)[] { ("Bracket", "alice", "write"), ("Flange", "bob", "read") },
            items.Select(i => (i.Name, i.Owner, i.Mode)).ToArray());
        Assert.Equal(1700000000000, items[0].Modified);
    }

    [Fact]
    public async Task ReportsAFailureToListRatherThanAnEmptyListButKeepsPagesAlreadyRead()
    {
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "app",
            Fs = new PuterFS { ListShared = _ => throw new PuterNetworkError("Failed to fetch") },
        });
        await Assert.ThrowsAsync<PuterNetworkError>(() => Share.SharedWithMe());
        var n = 0;
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "app",
            Fs = new PuterFS
            {
                ListShared = _ =>
                {
                    if (n++ > 0) throw new PuterNetworkError("Failed to fetch");
                    return Task.FromResult(new SharedListPage
                    {
                        Items = { new SharedItem { Name = "A.parametric", Path = "/a/A.parametric" } },
                        Cursor = "p2",
                    });
                },
            },
        });
        Assert.Equal(new[] { "A" }, (await Share.SharedWithMe()).Select(i => i.Name).ToArray());
    }

    [Fact]
    public async Task NamesAPartTheListingLeavesUnnamedAfterItsPathAndSkipsRowsWithoutOne()
    {
        Puter.SetPuterForTests(new PuterSDK
        {
            Env = "app",
            Fs = new PuterFS
            {
                ListShared = _ => Task.FromResult(new SharedListPage
                {
                    Items =
                    {
                        new SharedItem { Name = null, Path = "/alice/Parts/Hinge.parametric", Size = 42 },
                        new SharedItem { Name = "Lost.parametric", Path = null },
                        new SharedItem { Name = "Clip.parametric", Path = "/bob/Clip.parametric" },
                    },
                }),
            },
        });
        var items = await Share.SharedWithMe();
        Assert.Equal(
            new (string, double?)[] { ("Hinge", 42), ("Clip", null) },
            items.Select(i => (i.Name, i.Size)).ToArray());
    }

    [Fact]
    public async Task ReturnsNothingWithoutCloudStorage()
    {
        Assert.Empty(await Share.SharedWithMe());
    }
}
