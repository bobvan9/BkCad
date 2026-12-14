// The block library palette's data rules (reference ui/blocks.js): sorted and
// searchable names, insert usage counts, rename everywhere, and delete.

using BkCad.Core;
using BkCad.Editor.Panels;
using Xunit;

namespace BkCad.Tests;

public class BlockPanelTests
{
    private static Drawing WithBlocks()
    {
        var d = new Drawing();
        d.Transaction("blocks", () =>
        {
            d.SetBlock("Door", new Block
            {
                Name = "Door",
                Entities = [new LineEntity { X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }],
            });
            d.SetBlock("Window", new Block
            {
                Name = "Window",
                Entities = [new LineEntity { X1 = 0, Y1 = 0, X2 = 0, Y2 = 1 }],
            });
            d.SetBlock("*Model", new Block { Name = "*Model" });
            d.Add(new InsertEntity { Name = "Door", X = 0, Y = 0, Sx = 1, Sy = 1 });
            d.Add(new InsertEntity { Name = "Door", X = 5, Y = 0, Sx = 1, Sy = 1 });
        });
        return d;
    }

    private static BlockModel Library(Drawing d) => new(() => d);

    [Fact]
    public void ListsBlocksWithoutAnonymousStarEntries()
    {
        var lm = Library(WithBlocks());
        Assert.Equal(new[] { "Door", "Window" }, lm.Names());
        var st = lm.Render();
        Assert.True(st.HasBlocks);
        Assert.Equal(new[] { "Door", "Window" }, st.Rows.Select(r => r.Name).ToArray());
        Assert.False(Library(new Drawing()).Render().HasBlocks);
    }

    [Fact]
    public void FiltersByTheSearchQuery()
    {
        var lm = Library(WithBlocks());
        lm.Query = "dow";
        Assert.Equal(new[] { "Window" }, lm.Render().Rows.Select(r => r.Name).ToArray());
        // The empty hint hides while any blocks exist, even when the search hides them all.
        lm.Query = "zzz";
        Assert.Empty(lm.Render().Rows);
        Assert.True(lm.Render().HasBlocks);
    }

    [Fact]
    public void CountsInsertUsageAtTopLevelAndInsideBlocks()
    {
        var d = WithBlocks();
        var lm = Library(d);
        Assert.Equal(2, lm.Usage("Door"));
        Assert.Equal(0, lm.Usage("Window"));
        d.Transaction("nested", () =>
        {
            d.SetBlock("Group", new Block
            {
                Name = "Group",
                Entities = [new InsertEntity { Name = "Door", X = 0, Y = 0, Sx = 1, Sy = 1 }],
            });
        });
        Assert.Equal(3, lm.Usage("Door"));
    }

    [Fact]
    public void RenameValidationMatchesTheReference()
    {
        var lm = Library(WithBlocks());
        Assert.Equal("Enter a name.", lm.RenameError("Door", ""));
        Assert.Equal("That name has characters that are not allowed.", lm.RenameError("Door", "a/b"));
        Assert.Equal("A block with that name exists.", lm.RenameError("Door", "window"));
        // Changing only the letter case of the same block is allowed.
        Assert.Null(lm.RenameError("Door", "DOOR"));
        Assert.Null(lm.RenameError("Door", "Entry"));
    }

    [Fact]
    public void RenameMovesTheInsertsAndNestedReferences()
    {
        var d = WithBlocks();
        var lm = Library(d);
        d.Transaction("nested", () =>
        {
            d.SetBlock("Group", new Block
            {
                Name = "Group",
                Entities = [new InsertEntity { Name = "Door", X = 0, Y = 0, Sx = 1, Sy = 1 }],
            });
        });
        lm.Rename("Door", "Entry");
        Assert.False(d.Blocks.ContainsKey("Door"));
        Assert.True(d.Blocks.ContainsKey("Entry"));
        Assert.Equal(2, d.Entities.OfType<InsertEntity>().Count(e => e.Name == "Entry"));
        Assert.Equal(0, d.Entities.OfType<InsertEntity>().Count(e => e.Name == "Door"));
        var group = d.Blocks["Group"];
        Assert.All(group.Entities.OfType<InsertEntity>(), e => Assert.Equal("Entry", e.Name));
        Assert.Equal(0, lm.Usage("Door"));
        Assert.Equal(3, lm.Usage("Entry"));
    }

    [Fact]
    public void DeleteRemovesTheDefinition()
    {
        var d = WithBlocks();
        var lm = Library(d);
        lm.Delete("Window");
        Assert.False(d.Blocks.ContainsKey("Window"));
        Assert.Equal(new[] { "Door" }, lm.Names());
    }

    [Fact]
    public void RenameIsASingleUndoStep()
    {
        var d = WithBlocks();
        var lm = Library(d);
        var before = d.UndoCount;
        lm.Rename("Door", "Entry");
        Assert.Equal(before + 1, d.UndoCount);
    }
}
