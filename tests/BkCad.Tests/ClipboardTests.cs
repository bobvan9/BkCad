// Ported from reference/everything/src/cad/tests/clipboard.test.js (AGPL-3.0-only).
//
// Copy and paste between drawings: pasted objects bring the definitions
// they depend on, so they look the same in the other drawing.

using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Geometry;
using Xunit;

namespace BkCad.Tests;

public class ClipboardTests
{
    private readonly EditorHarness _t = new();

    private static void Close(double expected, double actual, double eps = 0.005) =>
        Assert.True(Math.Abs(expected - actual) <= eps, $"Expected {expected}, got {actual}");

    private static EditorDoc MakeDoc(Drawing drawing)
    {
        var index = new SpatialIndex(drawing);
        drawing.On(index.ApplyChange);
        return new EditorDoc { Drawing = drawing, Index = index };
    }

    [Fact]
    public async Task PastesIntoAnotherDrawingWithTheLayersLinetypesAndStylesTheObjectsUse()
    {
        var a = new Drawing();
        var docA = MakeDoc(a);
        a.Transaction("Setup", () =>
        {
            a.SetTable(TableKind.Linetypes, "Fence", new Linetype { Name = "Fence", Description = "Fence", Pattern = [3, -1] });
            var holes = Layer.Default("Holes");
            holes.Color = 1;
            holes.Linetype = "Fence";
            a.SetTable(TableKind.Layers, "Holes", holes);
            var dims = Layer.Default("Dims");
            dims.Color = 4;
            a.SetTable(TableKind.Layers, "Dims", dims);
            var title = TextStyle.Default("Title");
            title.Height = 5;
            a.SetTable(TableKind.TextStyles, "Title", title);
            var big = DimStyle.Default("Big");
            big.TextHeight = 7;
            big.TextStyle = "Title";
            a.SetTable(TableKind.DimStyles, "Big", big);
            var hole = new CircleEntity { Id = 1, Layer = "Holes", Cx = 0, Cy = 0, R = 3 };
            a.SetBlock("Hole", new Block { Name = "Hole", Bx = 0, By = 0, Entities = [hole], Description = "" });
            a.Add(new InsertEntity { Layer = "0", Name = "Hole", X = 10, Y = 10, Sx = 1, Sy = 1, Rot = 0 });
            a.Add(new DimensionEntity
            {
                Layer = "Dims", DimType = "linear", X1 = 0, Y1 = 0, X2 = 20, Y2 = 0,
                Lx = 10, Ly = -8, Rot = 0, Style = "Big",
            });
        });
        _t.Editor.Attach(docA);
        _t.Editor.SetSelection(a.Entities.Select(e => e.Id));
        await _t.Type("COPYCLIP");

        var b = new Drawing();
        var docB = MakeDoc(b);
        _t.Editor.Attach(docB);
        await _t.Type("PASTECLIP", "100,100");
        Assert.Equal(2, b.Entities.Count);
        Assert.Equal(1, b.Layers["Holes"].Color);
        Assert.Equal(4, b.Layers["Dims"].Color);
        Assert.Equal(new double[] { 3, -1 }, b.Linetypes["Fence"].Pattern);
        Assert.Equal(7.0, b.DimStyles["Big"].TextHeight);
        Assert.Equal(5.0, b.TextStyles["Title"].Height);
        // One undo takes the whole paste back, definitions included.
        b.Undo();
        Assert.Empty(b.Entities);
        Assert.False(b.Layers.ContainsKey("Holes"));
        Assert.False(b.DimStyles.ContainsKey("Big"));
    }

    [Fact]
    public async Task KeepsTheTargetDrawingsOwnDefinitionsWithTheSameNames()
    {
        var a = new Drawing();
        var docA = MakeDoc(a);
        a.Transaction("Setup", () =>
        {
            var holes = Layer.Default("Holes");
            holes.Color = 1;
            a.SetTable(TableKind.Layers, "Holes", holes);
            a.Add(new LineEntity { Layer = "Holes", X1 = 0, Y1 = 0, X2 = 5, Y2 = 0 });
        });
        _t.Editor.Attach(docA);
        _t.Editor.SetSelection(a.Entities.Select(e => e.Id));
        await _t.Type("COPYCLIP");
        var b = new Drawing();
        var docB = MakeDoc(b);
        b.Transaction("Setup", () =>
        {
            var holes = Layer.Default("Holes");
            holes.Color = 3;
            b.SetTable(TableKind.Layers, "Holes", holes);
        });
        _t.Editor.Attach(docB);
        await _t.Type("PASTECLIP", "0,0");
        Assert.Equal(3, b.Layers["Holes"].Color);
    }

    [Fact]
    public async Task PastesOntoDefinitionsThatDifferOnlyInLetterCase()
    {
        var a = new Drawing();
        var docA = MakeDoc(a);
        a.Transaction("Setup", () =>
        {
            var holes = Layer.Default("holes");
            holes.Color = 1;
            a.SetTable(TableKind.Layers, "holes", holes);
            var hole = new CircleEntity { Id = 1, Layer = "holes", Cx = 0, Cy = 0, R = 3 };
            a.SetBlock("bolt", new Block { Name = "bolt", Bx = 0, By = 0, Entities = [hole], Description = "" });
            a.Add(new InsertEntity { Layer = "holes", Name = "bolt", X = 0, Y = 0, Sx = 1, Sy = 1, Rot = 0 });
        });
        _t.Editor.Attach(docA);
        _t.Editor.SetSelection(a.Entities.Select(e => e.Id));
        await _t.Type("COPYCLIP");
        var b = new Drawing();
        var docB = MakeDoc(b);
        b.Transaction("Setup", () =>
        {
            var holes = Layer.Default("Holes");
            holes.Color = 3;
            b.SetTable(TableKind.Layers, "Holes", holes);
            var nut = new LineEntity { Id = 1, Layer = "0", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 };
            b.SetBlock("Bolt", new Block { Name = "Bolt", Bx = 0, By = 0, Entities = [nut], Description = "" });
        });
        _t.Editor.Attach(docB);
        await _t.Type("PASTECLIP", "0,0");
        // DWG and DXF would merge the names anyway: no second layer or block.
        Assert.Equal(new[] { "0", "Holes" }, b.Layers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "Bolt" }, b.Blocks.Keys);
        var ins = Assert.IsType<InsertEntity>(b.Entities.First());
        Assert.Equal("Holes", ins.Layer);
        Assert.Equal("Bolt", ins.Name);
    }

    [Fact]
    public async Task PreviewsAPasteAsTheCopiedObjectsDrawnMovedNotAsNewCopiesPerMouseMove()
    {
        var a = new Drawing();
        var docA = MakeDoc(a);
        a.Transaction("Setup", () =>
        {
            a.Add(new LineEntity { Layer = "0", X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
            a.Add(new CircleEntity { Layer = "0", Cx = 5, Cy = 5, R = 2 });
        });
        _t.Editor.Attach(docA);
        _t.Editor.SetSelection(a.Entities.Select(e => e.Id));
        await _t.Type("COPYCLIP");
        _t.Renderer.PreviewCalls.Clear();
        await _t.Type("PASTECLIP");
        foreach (var (x, y) in new[] { (10.0, 20.0), (30.0, -5.0) })
        {
            var s = _t.Camera.ToScreen(x, y);
            _t.Editor.UpdateCursor(s.X, s.Y);
        }
        var moves = _t.Renderer.PreviewCalls.Where(c => c.Matrix != null).ToList();
        Assert.Equal(2, moves.Count);
        Assert.Same(moves[0].Entities, moves[1].Entities);
        Assert.Equal(2, moves[0].Entities!.Count);
        var basePt = new Pt(_t.App.Clipboard!.BaseX, _t.App.Clipboard!.BaseY);
        Assert.Equal(new Matrix2D(1, 0, 0, 1, 30 - basePt.X, -5 - basePt.Y), moves[1].Matrix!.Value);
        // The paste itself lands where the preview showed it.
        var line = moves[0].Entities!.OfType<LineEntity>().First();
        await _t.Type("30,-5");
        var pasted = a.Entities.OfType<LineEntity>().Last();
        Close(line.X1 + moves[1].Matrix!.Value.E, pasted.X1);
        Close(line.Y1 + moves[1].Matrix!.Value.F, pasted.Y1);
        // And the prompt's end clears the preview and its matrix.
        var last = _t.Renderer.PreviewCalls[^1];
        Assert.Null(last.Entities);
        Assert.Null(last.Matrix);
    }
}
