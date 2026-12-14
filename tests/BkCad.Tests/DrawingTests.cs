// Ported from reference/everything/src/cad/tests/drawing.test.js.
// Drawing model: transactions, undo/redo, draw order, change reports,
// saved state and layer visibility (core/drawing.js).

using BkCad.Core;
using BkCad.Io;

namespace BkCad.Tests;

public class DrawingTests
{
    private static LineEntity Line(double x1, double y1, double x2, double y2) =>
        new() { Layer = "0", Color = 256, Linetype = "ByLayer", Lineweight = -1, Ltscale = 1, X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };

    private static List<int> Keys(Drawing d) => d.Entities.Select(e => e.Id).ToList();

    [Fact]
    public void StartsWithTheStandardTables()
    {
        var d = new Drawing();
        Assert.True(d.Layers.ContainsKey("0"));
        Assert.True(d.Linetypes.ContainsKey("Continuous"));
        Assert.True(d.TextStyles.ContainsKey("Standard"));
        Assert.True(d.DimStyles.ContainsKey("Standard"));
        Assert.False(d.Modified);
    }

    [Fact]
    public void AssignsIdsAndRecordsUndoStepsPerTransaction()
    {
        var d = new Drawing();
        var a = d.Transaction("Add", () => d.Add(Line(0, 0, 1, 1)));
        var b = d.Transaction("Add", () => d.Add(Line(1, 1, 2, 2)));
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(2, d.Entities.Count);
        Assert.Equal(2, d.UndoCount);
        Assert.True(d.Modified);
    }

    [Fact]
    public void RefusesEditsOutsideATransaction()
    {
        var d = new Drawing();
        Assert.Throws<InvalidOperationException>(() => d.Add(Line(0, 0, 1, 1)));
    }

    [Fact]
    public void UndoesAndRedoesAddsUpdatesAndRemoves()
    {
        var d = new Drawing();
        var e = d.Transaction("Add", () => d.Add(Line(0, 0, 1, 0)));
        d.Transaction("Move", () =>
        {
            var moved = (LineEntity)d.Get(e.Id)!.Clone();
            moved.X2 = 5;
            d.Replace(e.Id, moved);
        });
        d.Transaction("Erase", () => d.Remove(e.Id));
        Assert.Equal(0, d.Entities.Count);
        Assert.Equal("Erase", d.Undo());
        Assert.Equal(5, ((LineEntity)d.Get(e.Id)!).X2);
        Assert.Equal("Move", d.Undo());
        Assert.Equal(1, ((LineEntity)d.Get(e.Id)!).X2);
        Assert.Equal("Move", d.Redo());
        Assert.Equal(5, ((LineEntity)d.Get(e.Id)!).X2);
        Assert.True(d.CanRedo);
        // A new edit clears the redo history.
        d.Transaction("Add", () => d.Add(Line(0, 0, 0, 1)));
        Assert.False(d.CanRedo);
    }

    [Fact]
    public void KeepsEntitiesImmutableUpdateCreatesANewObject()
    {
        var d = new Drawing();
        var e = d.Transaction("Add", () => d.Add(Line(0, 0, 1, 0)));
        var before = d.Get(e.Id)!;
        d.Transaction("Move", () =>
        {
            var moved = (LineEntity)before.Clone();
            moved.X1 = 3;
            d.Replace(e.Id, moved);
        });
        Assert.Equal(0, ((LineEntity)before).X1);
        Assert.NotSame(before, d.Get(e.Id));
    }

    [Fact]
    public void RollsBackATransactionThatThrows()
    {
        var d = new Drawing();
        Assert.Throws<Exception>(() => d.Transaction("Bad", () =>
        {
            d.Add(Line(0, 0, 1, 1));
            throw new Exception("boom");
        }));
        Assert.Equal(0, d.Entities.Count);
        Assert.Equal(0, d.UndoCount);
    }

    [Fact]
    public void JoinsNestedTransactionsIntoTheOuterStep()
    {
        var d = new Drawing();
        d.Transaction("Outer", () =>
        {
            d.Add(Line(0, 0, 1, 1));
            d.Transaction("Inner", () => d.Add(Line(1, 1, 2, 2)));
        });
        Assert.Equal(1, d.UndoCount);
        d.Undo();
        Assert.Equal(0, d.Entities.Count);
    }

    [Fact]
    public void MergesCommandStepsWithMergeSince()
    {
        var d = new Drawing();
        var mark = d.UndoCount;
        for (var i = 0; i < 3; i++) d.Transaction("Line", () => d.Add(Line(i, 0, i + 1, 0)));
        d.MergeSince(mark, "Line");
        Assert.Equal(1, d.UndoCount);
        d.Undo();
        Assert.Equal(0, d.Entities.Count);
        d.Redo();
        Assert.Equal(3, d.Entities.Count);
    }

    [Fact]
    public void ReportsWhichIdsTablesAndHeaderKeysChanged()
    {
        var d = new Drawing();
        var changes = new List<ChangeInfo>();
        using var sub = d.On(changes.Add);
        var e = d.Transaction("Add", () => d.Add(Line(0, 0, 1, 1)));
        d.Transaction("Layer", () => d.SetTable(TableKind.Layers, "A", new Layer { Name = "A", Color = 1 }));
        d.Transaction("Header", () => d.UpdateHeader(h => h.Ltscale = 2));
        Assert.Equal([e.Id], changes[0].Ids);
        Assert.True(changes[1].Tables);
        Assert.Equal(["layers"], changes[1].TableNames);
        // Change keys use the C# header property names (the reference uses JSON keys).
        Assert.Equal([nameof(Header.Ltscale)], changes[2].HeaderKeys);
    }

    [Fact]
    public void DoesNotRecordAHeaderChangeToTheCurrentValues()
    {
        var d = new Drawing();
        var changes = new List<ChangeInfo>();
        using var sub = d.On(changes.Add);
        d.Transaction("Same", () => d.UpdateHeader(h =>
        {
            h.Ltscale = d.Header.Ltscale;
            h.Clayer = d.Header.Clayer;
        }));
        Assert.Empty(changes);
        Assert.False(d.CanUndo);
        Assert.False(d.Modified);
        d.Transaction("Partly new", () => d.UpdateHeader(h =>
        {
            h.Ltscale = d.Header.Ltscale;
            h.TextHeight = 7;
        }));
        Assert.Equal(7, d.Header.TextHeight);
        Assert.Single(changes);
    }

    [Fact]
    public void ReordersDrawOrderAndUndoesIt()
    {
        var d = new Drawing();
        var ids = d.Transaction("Add", () =>
            new[] { d.Add(Line(0, 0, 1, 1)).Id, d.Add(Line(0, 0, 2, 2)).Id, d.Add(Line(0, 0, 3, 3)).Id });
        d.Transaction("Order", () => d.Reorder([ids[0]], true));
        Assert.Equal([ids[1], ids[2], ids[0]], Keys(d));
        d.Undo();
        Assert.Equal(ids, Keys(d));
    }

    [Fact]
    public void PutsAnErasedObjectBackInItsDrawOrderPlaceOnUndo()
    {
        var d = new Drawing();
        var ids = d.Transaction("Add", () =>
            new[] { d.Add(Line(0, 0, 1, 1)).Id, d.Add(Line(0, 0, 2, 2)).Id, d.Add(Line(0, 0, 3, 3)).Id });
        d.Transaction("Erase", () => d.Remove(ids[0]));
        var changes = new List<ChangeInfo>();
        using var sub = d.On(changes.Add);
        d.Undo();
        Assert.Equal(ids, Keys(d));
        Assert.True(changes[0].Resort);
    }

    [Fact]
    public void MergesSeveralRestoredObjectsBackIntoPlaceWithLaterAdditionsKeptLast()
    {
        var d = new Drawing();
        var ids = d.Transaction("Add", () =>
            new[] { 1, 2, 3, 4, 5, 6 }.Select(i => d.Add(Line(0, 0, i, i)).Id).ToArray());
        d.Transaction("Erase", () =>
        {
            foreach (var id in new[] { ids[4], ids[0], ids[2] }) d.Remove(id);
        });
        d.Transaction("Erase", () => d.Remove(ids[5]));
        d.Undo();
        d.Undo();
        Assert.Equal(ids, Keys(d));
        d.Redo();
        var extra = d.Transaction("Add", () => d.Add(Line(0, 0, 9, 9)).Id);
        d.Transaction("Erase", () => d.Remove(ids[3]));
        d.Undo();
        Assert.Equal([ids[1], ids[3], ids[5], extra], Keys(d));
    }

    [Fact]
    public void KeepsAnErasedObjectInPlaceAcrossALaterReorder()
    {
        var d = new Drawing();
        var ids = d.Transaction("Add", () =>
            new[] { d.Add(Line(0, 0, 1, 1)).Id, d.Add(Line(0, 0, 2, 2)).Id, d.Add(Line(0, 0, 3, 3)).Id });
        d.Transaction("Erase", () => d.Remove(ids[2]));
        d.Transaction("Order", () => d.Reorder([ids[0]], true));
        Assert.Equal([ids[1], ids[0]], Keys(d));
        d.Undo();
        d.Undo();
        Assert.Equal(ids, Keys(d));
        d.Redo();
        d.Redo();
        Assert.Equal([ids[1], ids[0]], Keys(d));
        d.Transaction("Add", () => d.Add(Line(0, 0, 4, 4)));
        Assert.Equal([ids[1], ids[0]], Keys(d).Take(2));
    }

    [Fact]
    public void RecordsWhichLayerTableEntriesChanged()
    {
        var d = new Drawing();
        var changes = new List<ChangeInfo>();
        using var sub = d.On(changes.Add);
        d.Transaction("L", () => d.SetTable(TableKind.Layers, "A", new Layer { Name = "A" }));
        Assert.Equal(["layers:A"], changes[0].TableKeys);
    }

    [Fact]
    public void RoundTripsThroughToJsonAndLoad()
    {
        var d = new Drawing();
        d.Transaction("Add", () =>
        {
            d.Add(Line(0, 0, 1, 1));
            d.SetTable(TableKind.Layers, "Walls", new Layer { Name = "Walls", Color = 1 });
            d.SetBlock("B", new Block
            {
                Name = "B", Bx = 0, By = 0,
                Entities = [new LineEntity { Id = 1, Layer = "0", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }],
            });
        });
        var copy = DrawingJson.FromJson(DrawingJson.ToJson(d));
        Assert.Equal(1, copy.Entities.Count);
        Assert.Equal(1, copy.Layers["Walls"].Color);
        Assert.True(copy.Layers["Walls"].On);
        Assert.Single(copy.Blocks["B"].Entities);
        Assert.True(copy.Header.NextId > copy.Entities.First().Id);
        Assert.False(copy.Modified);
    }

    [Fact]
    public void TracksSavedState()
    {
        var d = new Drawing();
        d.Transaction("Add", () => d.Add(Line(0, 0, 1, 1)));
        d.MarkSaved();
        Assert.False(d.Modified);
        d.Undo();
        Assert.True(d.Modified);
    }

    [Fact]
    public void AnswersLayerVisibilityAndEditability()
    {
        var d = new Drawing();
        d.Transaction("L", () =>
        {
            d.SetTable(TableKind.Layers, "Off", new Layer { Name = "Off", On = false, Frozen = false, Locked = false });
            d.SetTable(TableKind.Layers, "Locked", new Layer { Name = "Locked", On = true, Frozen = false, Locked = true });
        });
        Assert.False(d.LayerVisible("Off"));
        Assert.True(d.LayerVisible("Locked"));
        Assert.False(d.LayerEditable("Locked"));
        Assert.True(d.LayerEditable("0"));
    }

    [Fact]
    public void PicksAFreeTableNameInAnyLetterCase()
    {
        Assert.Equal("Layer3", Schema.FreeTableName(["LAYER1", "layer2"], "Layer"));
        Assert.Equal("Style1", Schema.FreeTableName([], "Style"));
    }

    [Fact]
    public void RecordsNothingForAnEditThatLeavesAnEntityAsItWas()
    {
        var d = new Drawing();
        int id = 0, pid = 0;
        d.Transaction("Add", () =>
        {
            id = d.Add(Line(0, 0, 1, 1)).Id;
            pid = d.Add(new HatchEntity
            {
                Layer = "0",
                Loops = [new List<double> { 0, 0, 0, 4, 0, 0.5, 4, 4, 0 }],
                Pattern = "SOLID",
            }).Id;
        });
        d.MarkSaved();
        var seen = 0;
        using var sub = d.On(_ => seen++);
        var before = d.Get(id)!;
        var hatch = d.Get(pid)!;
        d.Transaction("Move by nothing", () =>
        {
            // equal copies, as a transform by zero makes them
            d.Replace(id, before.Clone());
            d.Replace(pid, hatch.Clone());
        });
        Assert.Equal(0, seen);
        Assert.Equal(1, d.UndoCount);
        Assert.False(d.Modified);
        Assert.Same(before, d.Get(id));
        Assert.Same(hatch, d.Get(pid));
        // any difference still counts: a value, a length or an extra loop
        var h = (HatchEntity)hatch;
        var edits = new Entity[]
        {
            new HatchEntity { Loops = [new List<double> { 0, 0, 0, 4, 0, 0.5, 4, 5, 0 }], Pattern = "SOLID" },
            new HatchEntity { Loops = [new List<double> { 0, 0, 0, 4, 0, 0.5 }], Pattern = "SOLID" },
            new HatchEntity { Loops = [new List<double>(h.Loops[0]), new List<double>(h.Loops[0])], Pattern = "SOLID" },
        };
        foreach (var next in edits)
        {
            var replacement = (HatchEntity)next.Clone();
            replacement.Id = pid;
            d.Transaction("Edit", () => d.Replace(pid, replacement));
            Assert.Equal(2, d.UndoCount);
            d.Undo();
            Assert.Same(hatch, d.Get(pid));
        }
    }

    [Fact]
    public void IsSavedAgainAfterUndoOrRedoReturnsToTheSavedState()
    {
        var d = new Drawing();
        d.Transaction("A", () => d.Add(Line(0, 0, 1, 1)));
        d.MarkSaved();
        d.Transaction("B", () => d.Add(Line(1, 1, 2, 2)));
        Assert.True(d.Modified);
        d.Undo();
        Assert.False(d.Modified);
        d.Undo();
        Assert.True(d.Modified);
        d.Redo();
        Assert.False(d.Modified);
        d.Redo();
        Assert.True(d.Modified);
        // a different edit from the saved state is not the saved state, even after its undo/redo
        d.Undo();
        d.Transaction("C", () => d.Add(Line(5, 5, 6, 6)));
        Assert.True(d.Modified);
        d.Undo();
        Assert.False(d.Modified);
        d.Redo();
        Assert.True(d.Modified);
    }

    [Fact]
    public void KeepsASaveTakenMidWayApartFromLaterStates()
    {
        var d = new Drawing();
        d.Transaction("A", () => d.Add(Line(0, 0, 1, 1)));
        var rev = d.Revision; // what a slow save captured
        d.Transaction("B", () => d.Add(Line(1, 1, 2, 2)));
        d.MarkSaved(rev);
        Assert.True(d.Modified);
        d.Undo();
        Assert.False(d.Modified);
        // steps merged into one no longer know their revisions: never falsely "saved"
        var at = d.UndoCount;
        d.Transaction("C", () => d.Add(Line(2, 2, 3, 3)));
        d.Transaction("D", () => d.Add(Line(3, 3, 4, 4)));
        d.MergeSince(at, "CD");
        d.Undo();
        Assert.True(d.Modified);
        d.Redo();
        Assert.True(d.Modified);
    }
}
