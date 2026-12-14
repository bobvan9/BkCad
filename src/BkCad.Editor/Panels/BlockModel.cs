// Ported from reference/everything/src/cad/src/ui/blocks.js (AGPL-3.0-only):
// block library state and operations without a DOM: the sorted, searchable
// list, insert usage counts, and rename/delete as single undo steps.

using System.Text.RegularExpressions;
using BkCad.Core;

namespace BkCad.Editor.Panels;

public sealed class BlockRow
{
    public required string Name { get; init; }
    public required Block Block { get; init; }
}

public sealed class BlockPanelState
{
    public List<BlockRow> Rows { get; } = new();
    /// <summary>True when the drawing has any (non-anonymous) blocks at all.</summary>
    public bool HasBlocks { get; set; }
}

public sealed partial class BlockModel
{
    private readonly Func<Drawing?> _drawing;

    public string Query = "";

    public BlockModel(Func<Drawing?> drawing) => _drawing = drawing;

    public Drawing? Drawing => _drawing?.Invoke();

    [GeneratedRegex("[<>/\\\\\":;?*|=`]")]
    private static partial Regex InvalidBlockChars();

    /// <summary>Block names without anonymous "*" entries, in numeric-aware order.</summary>
    public List<string> Names()
    {
        var d = Drawing;
        if (d == null) return [];
        var names = d.Blocks.Keys.Where(n => !n.StartsWith('*')).ToList();
        names.Sort(LayerModel.CompareNames);
        return names;
    }

    public BlockPanelState Render()
    {
        var state = new BlockPanelState();
        var d = Drawing;
        if (d == null) return state;
        var names = Names();
        state.HasBlocks = names.Count > 0;
        var query = Query.Trim().ToLowerInvariant();
        foreach (var name in names)
        {
            if (query.Length > 0 && !name.ToLowerInvariant().Contains(query)) continue;
            state.Rows.Add(new BlockRow { Name = name, Block = d.Blocks[name] });
        }
        return state;
    }

    /// <summary>Insert references to the block, at top level and inside other blocks.</summary>
    public int Usage(string name)
    {
        var d = Drawing;
        if (d == null) return 0;
        var n = 0;
        foreach (var e in d.Entities)
            if (e is InsertEntity ins && ins.Name == name) n++;
        foreach (var b in d.Blocks.Values)
            foreach (var e in b.Entities)
                if (e is InsertEntity ins && ins.Name == name) n++;
        return n;
    }

    /// <summary>A validation message for renaming `from` to `name`, or null when usable.</summary>
    public string? RenameError(string from, string name)
    {
        var d = Drawing;
        if (d == null) return null;
        if (name.Length == 0) return "Enter a name.";
        if (InvalidBlockChars().IsMatch(name)) return "That name has characters that are not allowed.";
        var same = Drawing.TableKey(d.Blocks, name);
        return same != null && same != from ? "A block with that name exists." : null;
    }

    /// <summary>Rename a block and every insert reference to it.</summary>
    public void Rename(string from, string to)
    {
        var d = Drawing;
        if (d == null || !d.Blocks.TryGetValue(from, out var b)) return;
        d.Transaction("Rename block", () =>
        {
            var next = b.Clone();
            next.Name = to;
            d.SetBlock(to, next);
            d.SetBlock(from, null);
            foreach (var e in d.Entities.ToList())
            {
                if (e is not InsertEntity ins || ins.Name != from) continue;
                var c = (InsertEntity)ins.Clone();
                c.Name = to;
                d.Replace(e.Id, c);
            }
            foreach (var bl in d.Blocks.Values.ToList())
            {
                if (!bl.Entities.Any(e => e is InsertEntity ins && ins.Name == from)) continue;
                var copy = bl.Clone();
                foreach (var e in copy.Entities)
                    if (e is InsertEntity ins && ins.Name == from) ins.Name = to;
                d.SetBlock(bl.Name, copy);
            }
        });
    }

    public void Delete(string name)
    {
        var d = Drawing;
        if (d == null) return;
        d.Transaction("Delete block", () => d.SetBlock(name, null));
    }
}
