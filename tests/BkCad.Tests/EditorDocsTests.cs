// Ported from reference/everything/src/cad/tests/editor-docs.test.js (AGPL-3.0-only).
//
// Editor state that belongs to a drawing must not leak into another one when
// the user switches drawing tabs (ids restart at 1 in every drawing).

using BkCad.Core;
using BkCad.Editor;
using BkCad.Geometry;
using Xunit;

namespace BkCad.Tests;

public class EditorDocsTests
{
    private static EditorDoc MakeDoc(int lines)
    {
        var drawing = new Drawing();
        var index = new SpatialIndex(drawing);
        drawing.On(index.ApplyChange);
        drawing.Transaction("Add", () =>
        {
            for (var i = 0; i < lines; i++)
                drawing.Add(new LineEntity { X1 = 0, Y1 = i * 10, X2 = 5, Y2 = i * 10 });
        });
        return new EditorDoc { Drawing = drawing, Index = index };
    }

    [Fact]
    public async Task KeepsThePreviousSelectionWithItsDrawing()
    {
        var t = new EditorHarness();
        var a = MakeDoc(2);
        var b = MakeDoc(3);
        t.Editor.Attach(a);
        t.Editor.AddToSelection([1, 2]);
        await t.Type("MOVE", "0,0", "1,0");
        Assert.Equal(1, ((LineEntity)a.Drawing.Get(1)!).X1);
        t.Editor.Attach(b);
        await t.Type("ERASE", "P", "");
        Assert.Equal(3, b.Drawing.Entities.Count);
        // Back in A, Previous is still A's last selection.
        t.Editor.Attach(a);
        await t.Type("ERASE", "P", "");
        Assert.Equal(0, a.Drawing.Entities.Count);
    }

    [Fact]
    public async Task ContinuesDimensionsOnlyFromADimensionOfTheSameDrawing()
    {
        var t = new EditorHarness();
        var a = MakeDoc(0);
        var b = MakeDoc(0);
        b.Drawing.Transaction("Add", () => b.Drawing.Add(new DimensionEntity
        {
            DimType = "linear", X1 = 50, Y1 = 50, X2 = 60, Y2 = 50, Lx = 55, Ly = 55, Rot = 0,
            Style = "Standard", Text = "",
        }));
        t.Editor.Attach(a);
        await t.Type("DIMLINEAR", "0,0", "10,0", "5,5");
        Assert.IsType<DimensionEntity>(a.Drawing.Get(1));
        t.Editor.Attach(b);
        await t.Type("DIMCONTINUE");
        Assert.Equal("entity", t.Editor.PendingKind);
        t.Editor.Cancel();
        await t.Flush();
        // In A, it continues from A's dimension without asking.
        t.Editor.Attach(a);
        await t.Type("DIMCONTINUE");
        Assert.Equal("point", t.Editor.PendingKind);
        t.Editor.Cancel();
        await t.Flush();
    }

    [Fact]
    public async Task LeavesTheSelectionOfTheDrawingSwitchedToAloneWhenACommandIsCancelled()
    {
        var t = new EditorHarness();
        var a = MakeDoc(1);
        var b = MakeDoc(2);
        b.Selection = new HashSet<int> { 1, 2 };
        t.Editor.Attach(a);
        await t.Type("BREAKATPOINT");
        t.Editor.ResolveEntity(1, 2, 0);
        await t.Flush();
        Assert.Equal("Break point", t.Editor.PendingPrompt);
        Assert.Single(a.Selection);
        Assert.Contains(1, a.Selection);
        t.Editor.Attach(b);
        await t.Flush();
        Assert.Equal(2, b.Selection.Count);
        Assert.Contains(1, b.Selection);
        Assert.Contains(2, b.Selection);
        Assert.Empty(a.Selection);
    }
}
