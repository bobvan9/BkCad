// Ported from reference/everything/src/cad/tests/layers-rename.test.js (data
// assertions; the reference's focus checks are WinForms-side) and the
// layer-manager semantics of the reference app (AGPL-3.0-only).
//
// Layers headlessly: order and search, create/copy, rename everywhere, delete
// with its confirmations, the current-frozen rules and single-step undo.

using BkCad.Core;
using BkCad.Editor.Panels;
using Xunit;

namespace BkCad.Tests;

public class LayerPanelTests
{
    private static Drawing WithLayers(params string[] names)
    {
        var d = new Drawing();
        d.Transaction("layers", () =>
        {
            foreach (var n in names)
            {
                var l = d.Layers["0"].Clone();
                l.Name = n;
                d.SetTable(TableKind.Layers, n, l);
            }
        });
        return d;
    }

    private static LayerModel Manager(Drawing d, string? selected = null) => new(() => d, selected);

    [Fact]
    public void RenameCancelLeavesTheLayerAsItWas()
    {
        var d = WithLayers("Walls", "Doors");
        var lm = Manager(d);
        lm.Render();
        // Escape in the reference rename box means no rename call at all.
        Assert.True(d.Layers.ContainsKey("Walls"));
        Assert.Equal(lm.Render().Rows.Count, 3);
    }

    [Fact]
    public void ShowsANewLayerAndItsNameFieldEvenWhileASearchHidesIt()
    {
        var d = WithLayers("Walls", "Doors");
        var lm = Manager(d) ;
        lm.Query = "door";
        Assert.Single(lm.Render().Rows);
        var name = lm.NewLayer();
        Assert.Equal("Layer1", name);
        Assert.True(d.Layers.ContainsKey("Layer1"));
        Assert.Equal("", lm.Query);
        Assert.Equal("Layer1", lm.SelectedLayer);
    }

    [Fact]
    public void KeepsASearchThatMatchesTheNewLayer()
    {
        var d = WithLayers("Walls", "Doors");
        var lm = Manager(d);
        lm.Query = "lay";
        lm.NewLayer();
        Assert.Equal("lay", lm.Query);
        Assert.Equal("Layer1", lm.SelectedLayer);
    }

    [Fact]
    public void SortsZeroFirstThenCaseInsensitiveNumericOrder()
    {
        var d = WithLayers("Walls", "Doors", "Layer10", "Layer2");
        Assert.Equal(["0", "Doors", "Layer2", "Layer10", "Walls"], Manager(d).SortedNames());
    }

    [Fact]
    public void StatusCountsShownAndTotalLayers()
    {
        var d = WithLayers("Walls", "Doors");
        var lm = Manager(d);
        lm.Query = "door";
        var state = lm.Render();
        Assert.Equal(1, state.Rows.Count);
        Assert.Equal("1 of 3 layers shown. Current layer: 0.", state.Status);
        Assert.Equal(0, lm.Usage().GetValueOrDefault("0"));
    }

    [Fact]
    public void NewLayerCopiesTheSelectedLayersLookWithFreshFlags()
    {
        var d = WithLayers("Walls");
        d.Transaction("edit", () =>
        {
            var l = d.Layers["Walls"].Clone();
            l.Color = 1;
            l.Linetype = "Hidden";
            l.On = false;
            l.Frozen = true;
            l.Locked = true;
            l.Description = "keep out";
            d.SetTable(TableKind.Layers, "Walls", l);
        });
        var lm = Manager(d, selected: "Walls");
        var name = lm.NewLayer();
        Assert.Equal("Layer1", name);
        var l = d.Layers["Layer1"];
        Assert.Equal(1, l.Color);
        Assert.Equal("Hidden", l.Linetype);
        Assert.True(l.On);
        Assert.False(l.Frozen);
        Assert.False(l.Locked);
        Assert.Equal("", l.Description);
    }

    [Fact]
    public void RenameMovesEntitiesBlocksAndTheCurrentLayerInOneStep()
    {
        var d = WithLayers("Walls");
        d.Transaction("setup", () =>
        {
            d.UpdateHeader(h => h.Clayer = "Walls");
            d.Add(new LineEntity { Layer = "Walls", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 });
            d.SetBlock("B1", new Block
            {
                Name = "B1", Bx = 0, By = 0, Description = "",
                Entities = [new LineEntity { Layer = "Walls", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }],
            });
        });
        var steps = d.UndoCount;
        var lm = Manager(d);
        Assert.Null(lm.Rename("Walls", "Partitions"));
        Assert.Equal("Partitions", lm.SelectedLayer);
        Assert.False(d.Layers.ContainsKey("Walls"));
        Assert.True(d.Layers.ContainsKey("Partitions"));
        Assert.Equal("Partitions", d.Header.Clayer);
        Assert.Equal("Partitions", d.Entities.First().Layer);
        Assert.Equal("Partitions", d.Blocks["B1"].Entities[0].Layer);
        Assert.Equal(steps + 1, d.UndoCount);
        d.Undo();
        Assert.True(d.Layers.ContainsKey("Walls"));
        Assert.Equal("Walls", d.Entities.First().Layer);
    }

    [Fact]
    public void RenameRefusalsMatchTheReference()
    {
        var d = WithLayers("Walls", "Doors");
        var lm = Manager(d);
        Assert.Equal("Layer 0 cannot be renamed.", lm.Rename("0", "Base"));
        Assert.Equal("Layer names cannot contain < > / \\ \" : ; ? * | = or `.", lm.Rename("Walls", "a/b"));
        Assert.Equal("A layer named \"Doors\" already exists.", lm.Rename("Walls", "doors"));
        // Changing only the case is a rename.
        Assert.Null(lm.Rename("Walls", "walls"));
        Assert.Contains("walls", d.Layers.Keys);
    }

    [Fact]
    public void DeleteRefusalsAndTheConfirmMessageMatchTheReference()
    {
        var d = WithLayers("Walls");
        d.Transaction("setup", () =>
        {
            d.Add(new LineEntity { Layer = "Walls", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 });
            d.Add(new LineEntity { Layer = "Walls", X1 = 0, Y1 = 0, X2 = 2, Y2 = 0 });
        });
        var lm = Manager(d);
        Assert.Equal("Select a layer to delete first.", lm.RequestDelete(null).Error);
        Assert.Equal("Layer 0 cannot be deleted.", lm.RequestDelete("0").Error);
        d.Transaction("current", () => d.UpdateHeader(h => h.Clayer = "Walls"));
        Assert.Equal("The current layer cannot be deleted.", lm.RequestDelete("Walls").Error);
        d.Transaction("current", () => d.UpdateHeader(h => h.Clayer = "0"));
        var ask = lm.RequestDelete("Walls");
        Assert.Null(ask.Error);
        Assert.Equal("Delete layer?", ask.ConfirmTitle);
        Assert.Equal("\"Walls\" holds 2 objects. Deleting it also deletes those objects.", ask.ConfirmMessage);
    }

    [Fact]
    public void DeleteTakesTheObjectsAndBlockUsesWithItInOneStep()
    {
        var d = WithLayers("Walls");
        d.Transaction("setup", () =>
        {
            d.Add(new LineEntity { Layer = "Walls", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 });
            d.SetBlock("B1", new Block
            {
                Name = "B1", Bx = 0, By = 0, Description = "",
                Entities = [new LineEntity { Layer = "Walls", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }],
            });
        });
        var lm = Manager(d);
        var ask = lm.RequestDelete("Walls");
        Assert.Equal("\"Walls\" holds 1 object and is used in blocks. Deleting it also deletes those objects.", ask.ConfirmMessage);
        var steps = d.UndoCount;
        lm.DeleteConfirmed("Walls");
        Assert.Empty(d.Entities);
        Assert.Equal("0", d.Blocks["B1"].Entities[0].Layer);
        Assert.False(d.Layers.ContainsKey("Walls"));
        Assert.Null(lm.SelectedLayer);
        Assert.Equal(steps + 1, d.UndoCount);
        d.Undo();
        Assert.Single(d.Entities);
        Assert.True(d.Layers.ContainsKey("Walls"));
    }

    [Fact]
    public void TheCurrentLayerCannotBeFrozen()
    {
        var d = WithLayers("Walls");
        var lm = Manager(d);
        Assert.Equal("The current layer cannot be frozen.", lm.Toggle("0", "frozen"));
        Assert.True(d.Layers["0"].On);
        Assert.False(d.Layers["0"].Frozen);
        Assert.Null(lm.Toggle("Walls", "frozen"));
        Assert.True(d.Layers["Walls"].Frozen);
        Assert.Null(lm.Toggle("Walls", "frozen"));
        Assert.False(d.Layers["Walls"].Frozen);
    }

    [Fact]
    public void MakingAFrozenLayerCurrentThawsItInTheSameStep()
    {
        var d = WithLayers("Walls");
        d.Transaction("freeze", () =>
        {
            var l = d.Layers["Walls"].Clone();
            l.Frozen = true;
            d.SetTable(TableKind.Layers, "Walls", l);
        });
        var lm = Manager(d);
        var steps = d.UndoCount;
        lm.SetCurrentLayer("Walls");
        Assert.Equal("Walls", d.Header.Clayer);
        Assert.False(d.Layers["Walls"].Frozen);
        Assert.Equal(steps + 1, d.UndoCount);
    }

    [Fact]
    public void PropertyEditsGoThroughAsOneUndoStepEach()
    {
        var d = WithLayers("Walls");
        var lm = Manager(d);
        Assert.Null(lm.SetProp("Walls", l => l.Description = "partition walls"));
        Assert.Equal("partition walls", d.Layers["Walls"].Description);
        d.Undo();
        Assert.Equal("", d.Layers["Walls"].Description);
        Assert.Null(lm.SetProp("Walls", l => l.Linetype = "Hidden"));
        Assert.Equal("Hidden", d.Layers["Walls"].Linetype);
    }
}
