// Ported from reference/everything/src/cad/src/ui/layers.js and the layer
// methods of app.js (AGPL-3.0-only).
//
// Layer manager state and operations without a DOM: the sorted, searchable
// row list plus create, rename, delete, current-layer and property changes
// as single undo steps.

using BkCad.Core;

namespace BkCad.Editor.Panels;

public sealed class LayerRow
{
    public required string Name { get; init; }
    public bool Current { get; init; }
    public bool On { get; init; }
    public bool Frozen { get; init; }
    public bool Locked { get; init; }
    public bool Plot { get; init; }
    public int Color { get; init; }
    public required string Linetype { get; init; }
    public int Lineweight { get; init; }
    public int Transparency { get; init; }
    public required string Description { get; init; }
    public int Usage { get; init; }
    public bool Selected { get; init; }
}

public sealed class LayerPanelState
{
    public List<LayerRow> Rows { get; } = new();
    public string Status { get; set; } = "";
}

/// <summary>Result of asking to delete a layer: an error, a confirmation, or neither.</summary>
public sealed record DeleteRequest(string? Error, string? ConfirmMessage, string? ConfirmTitle);

public sealed class LayerModel
{
    private readonly Func<Drawing?> _drawing;

    public string Query = "";
    public string? SelectedLayer;

    public LayerModel(Func<Drawing?> drawing, string? selected = null)
    {
        _drawing = drawing;
        SelectedLayer = selected;
    }

    public Drawing? Drawing => _drawing?.Invoke();

    public Dictionary<string, int> Usage()
    {
        var counts = new Dictionary<string, int>();
        var d = Drawing;
        if (d == null) return counts;
        foreach (var e in d.Entities)
            counts[e.Layer] = counts.GetValueOrDefault(e.Layer) + 1;
        return counts;
    }

    /// <summary>Layer names: "0" first, then case-insensitive numeric-aware order.</summary>
    public List<string> SortedNames()
    {
        var d = Drawing;
        if (d == null) return [];
        var names = d.Layers.Keys.ToList();
        names.Sort(CompareNames);
        return names;
    }

    public static int CompareNames(string a, string b)
    {
        if (a == "0" && b != "0") return -1;
        if (b == "0" && a != "0") return 1;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                var si = i; var sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                var c = na.Length != nb.Length ? na.Length - nb.Length : string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                var c = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i) - (b.Length - j);
    }

    public LayerPanelState Render()
    {
        var state = new LayerPanelState();
        var d = Drawing;
        if (d == null) return state;
        var counts = Usage();
        var names = SortedNames();
        var query = Query.Trim().ToLowerInvariant();
        var shown = 0;
        foreach (var name in names)
        {
            if (query.Length > 0 && !name.ToLowerInvariant().Contains(query)) continue;
            shown++;
            var l = d.Layers[name];
            state.Rows.Add(new LayerRow
            {
                Name = name,
                Current = name == d.Header.Clayer,
                On = l.On,
                Frozen = l.Frozen,
                Locked = l.Locked,
                Plot = l.Plot,
                Color = l.Color,
                Linetype = l.Linetype,
                Lineweight = l.Lineweight,
                Transparency = l.Transparency,
                Description = l.Description,
                Usage = counts.GetValueOrDefault(name),
                Selected = SelectedLayer == name,
            });
        }
        state.Status = Loc.F("{0} of {1} layers shown. Current layer: {2}.", shown, names.Count, d.Header.Clayer);
        return state;
    }

    public string UniqueName(Drawing? d = null)
    {
        var names = (d ?? Drawing)?.Layers.Keys;
        return Schema.FreeTableName(names ?? Enumerable.Empty<string>(), "Layer");
    }

    /// <summary>Create the next free "Layer" name; returns the new name to rename.</summary>
    public string? NewLayer()
    {
        var d = Drawing;
        if (d == null) return null;
        var name = UniqueName(d);
        var src = SelectedLayer != null && d.Layers.TryGetValue(SelectedLayer, out var s) ? s : null;
        var l = src != null ? src.Clone() : Layer.Default(name);
        l.Name = name;
        l.On = true;
        l.Frozen = false;
        l.Locked = false;
        l.Description = "";
        d.Transaction("New layer", () => d.SetTable(TableKind.Layers, name, l));
        SelectedLayer = name;
        // A search that does not match the new layer would hide it and its name field.
        if (Query.Trim().Length > 0 && !name.ToLowerInvariant().Contains(Query.Trim().ToLowerInvariant()))
            Query = "";
        return name;
    }

    /// <summary>Rename a layer everywhere. Returns an error message or null.</summary>
    public string? Rename(string from, string to)
    {
        var d = Drawing;
        if (d == null) return null;
        if (from == "0") return "Layer 0 cannot be renamed.";
        if (!ValidLayerName(to)) return "Layer names cannot contain < > / \\ \" : ; ? * | = or `.";
        // Names ignore letter case in DWG and DXF; changing only the case is a rename.
        var same = BkCad.Core.Drawing.TableKey(d.Layers, to);
        if (same != null && same != from) return Loc.F("A layer named \"{0}\" already exists.", same);
        if (!d.Layers.TryGetValue(from, out var l)) return null;
        var ids = d.Entities.Where(e => e.Layer == from).Select(e => e.Id).ToList();
        d.Transaction("Rename layer", () =>
        {
            var next = l.Clone();
            next.Name = to;
            d.SetTable(TableKind.Layers, to, next);
            foreach (var id in ids)
            {
                var cur = d.Get(id);
                if (cur == null) continue;
                var c = cur.Clone();
                c.Layer = to;
                d.Replace(id, c);
            }
            foreach (var b in d.Blocks.Values.ToList())
            {
                if (!b.Entities.Any(e => e.Layer == from)) continue;
                var nb = b.Clone();
                foreach (var e in nb.Entities)
                    if (e.Layer == from) e.Layer = to;
                d.SetBlock(b.Name, nb);
            }
            if (d.Header.Clayer == from) d.UpdateHeader(h => h.Clayer = to);
            d.SetTable<Layer>(TableKind.Layers, from, null);
        });
        SelectedLayer = to;
        return null;
    }

    private static bool ValidLayerName(string to)
    {
        if (to.Length is 0 or > 255) return false;
        foreach (var ch in "<>/\\\":;?*|=`")
            if (to.Contains(ch)) return false;
        return true;
    }

    /// <summary>Check whether a layer can be deleted; ask for confirmation when it holds objects.</summary>
    public DeleteRequest RequestDelete(string? name)
    {
        var d = Drawing;
        if (d == null) return new(null, null, null);
        if (name == null) return new("Select a layer to delete first.", null, null);
        if (name == "0") return new("Layer 0 cannot be deleted.", null, null);
        if (name == d.Header.Clayer) return new("The current layer cannot be deleted.", null, null);
        var used = Usage().GetValueOrDefault(name);
        var inBlocks = d.Blocks.Values.Any(b => b.Entities.Any(e => e.Layer == name));
        if (used > 0 || inBlocks)
            return new(null,
                Loc.F("\"{0}\" holds {1} object{2}{3}. Deleting it also deletes those objects.",
                    name, used, used == 1 ? "" : "s", inBlocks ? Loc.T(" and is used in blocks") : ""),
                "Delete layer?");
        return new(null, null, null);
    }

    /// <summary>Delete the layer, the objects on it and its uses inside blocks.</summary>
    public void DeleteConfirmed(string name)
    {
        var d = Drawing;
        if (d == null) return;
        var ids = d.Entities.Where(e => e.Layer == name).Select(e => e.Id).ToList();
        d.Transaction("Delete layer", () =>
        {
            foreach (var id in ids) d.Remove(id);
            foreach (var b in d.Blocks.Values.ToList())
            {
                if (!b.Entities.Any(e => e.Layer == name)) continue;
                var nb = b.Clone();
                foreach (var e in nb.Entities)
                    if (e.Layer == name) e.Layer = "0";
                d.SetBlock(b.Name, nb);
            }
            d.SetTable<Layer>(TableKind.Layers, name, null);
        });
        SelectedLayer = null;
    }

    /// <summary>Toggle one boolean property; returns a toast message when refused.</summary>
    public string? Toggle(string name, string prop)
    {
        var d = Drawing;
        var l = d?.Layers.GetValueOrDefault(name);
        if (d == null || l == null) return null;
        if (prop == "frozen" && name == d.Header.Clayer && !l.Frozen)
            return "The current layer cannot be frozen.";
        var next = l.Clone();
        switch (prop)
        {
            case "on": next.On = !next.On; break;
            case "frozen": next.Frozen = !next.Frozen; break;
            case "locked": next.Locked = !next.Locked; break;
            case "plot": next.Plot = !next.Plot; break;
            default: return null;
        }
        d.Transaction("Layer properties", () => d.SetTable(TableKind.Layers, name, next));
        return null;
    }

    /// <summary>Change properties in one step; frozen stays refused for the current layer.</summary>
    public string? SetProp(string name, Action<Layer> patch)
    {
        var d = Drawing;
        var l = d?.Layers.GetValueOrDefault(name);
        if (d == null || l == null) return null;
        var next = l.Clone();
        patch(next);
        if (next.Frozen && name == d.Header.Clayer && !l.Frozen)
            return "The current layer cannot be frozen.";
        d.Transaction("Layer properties", () => d.SetTable(TableKind.Layers, name, next));
        return null;
    }

    public void SetCurrentLayer(string name)
    {
        var d = Drawing;
        var l = d?.Layers.GetValueOrDefault(name);
        if (d == null || l == null) return;
        d.Transaction("Set current layer", () =>
        {
            if (l.Frozen)
            {
                var next = l.Clone();
                next.Frozen = false;
                d.SetTable(TableKind.Layers, name, next);
            }
            d.UpdateHeader(h => h.Clayer = name);
        });
    }
}
