// Ported from reference/everything/src/cad/tests/spatial.test.js and the
// band parts of draworder.test.js. The reference Batch float-layout tests
// target the WebGL renderer; the SkiaSharp painter records through
// DisplayItems, so only the band ordering is ported.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class SpatialIndexTests
{
    private static (Drawing D, SpatialIndex Idx, IDisposable Sub) Setup()
    {
        var d = new Drawing();
        var idx = new SpatialIndex(d);
        var sub = d.On(c => idx.ApplyChange(c));
        return (d, idx, sub);
    }

    private static void Close(double a, double b, double eps = 1e-9) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b}");

    [Fact]
    public void BoundsWidePolylinesByTheBandTheyDraw()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        var (w, arc) = d.Transaction("Add", () => (
            d.Add(new PolylineEntity { Pts = [0, 0, 0, 100, 0, 0], Closed = false, Width = 20 }),
            d.Add(new PolylineEntity { Pts = [200, 0, 1, 220, 0, 0], Closed = false, Width = 2 })));
        var b = idx.Bounds(w.Id)!;
        Close(b[0], 0);
        Close(b[1], -10);
        Close(b[2], 100);
        Close(b[3], 10);
        // Picking on the band finds it; a window around the centre line only does not enclose it.
        Assert.Contains(w.Id, idx.Search(49, 7, 51, 9));
        Assert.DoesNotContain(w.Id, idx.SearchInside(-1, -5, 101, 5));
        Assert.Contains(w.Id, idx.SearchInside(-1, -11, 101, 11));
        // A half-circle arc segment: the band reaches 1 beyond the arc (radius 10),
        // within the tessellation tolerance.
        var a = idx.Bounds(arc.Id)!;
        Assert.True(a[1] < -10.99);
        Assert.True(a[1] >= -11 - 1e-9);
    }

    [Fact]
    public void IndexesLinesCirclesAndText()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        var (l, c, t) = d.Transaction("Add", () => (
            d.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }),
            d.Add(new CircleEntity { Cx = 50, Cy = 50, R = 5 }),
            d.Add(new TextEntity
            {
                X = 100, Y = 0, H = 2, Rot = 0, Value = "Hi", Style = "Standard",
                Halign = "left", Valign = "baseline", WidthFactor = 1, Oblique = 0,
            })));
        Assert.Contains(l.Id, idx.Search(-1, -1, 11, 1));
        Assert.Contains(c.Id, idx.Search(44, 44, 46, 46));
        var tb = idx.Bounds(t.Id)!;
        // Bounds follow the ink, so the glyph side bearing shows on the left.
        Assert.True(tb[0] >= 100);
        Assert.True(tb[0] < 100.5);
        Assert.True(tb[2] > 101);
        Assert.True(tb[3] > 1.5);
    }

    [Fact]
    public void DistinguishesInsideFromOverlapSearches()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        var l = d.Transaction("Add", () => d.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }));
        Assert.DoesNotContain(l.Id, idx.SearchInside(-1, -1, 5, 1));
        Assert.Contains(l.Id, idx.SearchInside(-1, -1, 11, 1));
    }

    [Fact]
    public void FollowsEditsUndoAndRemoval()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        var l = d.Transaction("Add", () => d.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }));
        d.Transaction("Move", () =>
        {
            var moved = (LineEntity)d.Get(l.Id)!.Clone();
            moved.X1 = 100;
            moved.X2 = 110;
            d.Replace(l.Id, moved);
        });
        Assert.DoesNotContain(l.Id, idx.Search(-1, -1, 11, 1, false));
        Assert.Contains(l.Id, idx.Search(99, -1, 111, 1, false));
        d.Undo();
        Assert.Contains(l.Id, idx.Search(-1, -1, 11, 1, false));
        d.Transaction("Erase", () => d.Remove(l.Id));
        Assert.Empty(idx.Search(-1000, -1000, 1000, 1000));
    }

    [Fact]
    public void KeepsConstructionLinesOutOfTheTreeButReturnsThemFromSearches()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        var x = d.Transaction("Add", () => d.Add(new XLineEntity { X = 0, Y = 0, Dx = 1, Dy = 0 }));
        Assert.Contains(x.Id, idx.Search(500, 500, 501, 501));
        Assert.DoesNotContain(x.Id, idx.Search(500, 500, 501, 501, false));
        Assert.Null(idx.Extents());
    }

    [Fact]
    public void ComputesExtentsWithAnOptionalFilter()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        d.Transaction("Add", () =>
        {
            d.Add(new LineEntity { X1 = -5, Y1 = 0, X2 = 5, Y2 = 0 });
            d.Add(new CircleEntity { Cx = 100, Cy = 100, R = 10, Layer = "Hidden" });
        });
        var all = idx.Extents();
        Assert.NotNull(all);
        Assert.Equal([-5.0, 0, 110, 110], all);
        var visible = idx.Extents(id => d.Get(id)!.Layer == "0");
        Assert.NotNull(visible);
        Assert.Equal([-5.0, 0, 5, 0], visible);
    }

    [Fact]
    public void MeasuresBlockReferencesThroughTheirDefinition()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        var ins = d.Transaction("Add", () =>
        {
            d.SetBlock("Box", new Block
            {
                Name = "Box", Bx = 0, By = 0,
                Entities = [new LineEntity { Id = 1, X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }],
            });
            return d.Add(new InsertEntity { Name = "Box", X = 100, Y = 50, Sx = 2, Sy = 2, Rot = 0 });
        });
        var b = idx.Bounds(ins.Id)!;
        Close(b[0], 100);
        Close(b[2], 120);
        Close(b[1], 50);
    }

    [Fact]
    public void RebuildsAfterVeryLargeEdits()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        d.Transaction("Add", () =>
        {
            for (var i = 0; i < 6000; i++)
                d.Add(new LineEntity { X1 = i, Y1 = 0, X2 = i + 1, Y2 = 0 });
        });
        Assert.Single(idx.Search(10.2, -1, 10.4, 1, false));
    }

    [Fact]
    public void UpdatesDimensionExtentsWhenTheUnitFormatChanges()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        var dim = d.Transaction("Add", () => d.Add(new DimensionEntity
        {
            DimType = "aligned", Style = "Standard",
            X1 = 0, Y1 = 0, X2 = 3, Y2 = 0, Lx = 1.5, Ly = 10,
        }));
        var before = idx.Bounds(dim.Id)!;
        d.Transaction("Units", () => d.UpdateHeader(h =>
        {
            h.LinearFormat = "scientific";
            h.LinearPrecision = 8;
        }));
        Assert.True(idx.Bounds(dim.Id)![2] > before[2]);
        Assert.Equal(idx.Bounds(dim.Id), new SpatialIndex(d).Bounds(dim.Id));
    }

    [Fact]
    public void MovesReferencesToABlockThatNestsARedefinedBlock()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        static LineEntity Line(double x2) => new() { X1 = 0, Y1 = 0, X2 = x2, Y2 = 0 };
        static InsertEntity Insert(string name) => new() { Name = name, X = 0, Y = 0, Sx = 1, Sy = 1, Rot = 0 };
        int y = 0, other = 0;
        d.Transaction("Add", () =>
        {
            d.SetBlock("X", new Block { Name = "X", Bx = 0, By = 0, Entities = [Line(10)] });
            d.SetBlock("Y", new Block { Name = "Y", Bx = 0, By = 0, Entities = [Insert("X")] });
            d.SetBlock("Z", new Block { Name = "Z", Bx = 0, By = 0, Entities = [Line(5)] });
            y = d.Add(Insert("Y")).Id;
            other = d.Add(Insert("Z")).Id;
        });
        Close(idx.Bounds(y)![2], 10);
        d.Transaction("Redefine", () =>
            d.SetBlock("X", new Block { Name = "X", Bx = 0, By = 0, Entities = [Line(50)] }));
        Close(idx.Bounds(y)![2], 50);
        Close(idx.Bounds(other)![2], 5);
    }

    [Fact]
    public void MovesTextDimensionsAndBlocksHoldingTextWhenAStyleChanges()
    {
        var (d, idx, sub) = Setup();
        using var _ = sub;
        // No width factor of its own (0 here): the style's applies.
        TextEntity Text() => new()
        {
            X = 0, Y = 0, H = 2, Rot = 0, Value = "Hello", Style = "Standard",
            Halign = "left", Valign = "baseline", WidthFactor = 0,
        };
        int t = 0, ins = 0, l = 0, dim = 0;
        d.Transaction("Add", () =>
        {
            d.SetBlock("T", new Block { Name = "T", Bx = 0, By = 0, Entities = [Text()] });
            t = d.Add(Text()).Id;
            ins = d.Add(new InsertEntity { Name = "T", X = 0, Y = 50, Sx = 1, Sy = 1, Rot = 0 }).Id;
            l = d.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }).Id;
            dim = d.Add(new DimensionEntity
            {
                DimType = "linear", X1 = 0, Y1 = 0, X2 = 100, Y2 = 0, X3 = 0, Y3 = 0, X4 = 0, Y4 = 0,
                Lx = 50, Ly = -10, Rot = 0, Text = "", Style = "Standard",
            }).Id;
        });
        var w0 = idx.Bounds(t)![2];
        var wi0 = idx.Bounds(ins)![2];
        var lb = idx.Bounds(l)!.ToArray();
        d.Transaction("Style", () =>
        {
            var style = d.TextStyles["Standard"].Clone();
            style.WidthFactor = 3;
            d.SetTable(TableKind.TextStyles, "Standard", style);
        });
        Assert.True(Math.Abs(idx.Bounds(t)![2] - w0 * 3) < 1e-6);
        Assert.True(Math.Abs(idx.Bounds(ins)![2] - wi0 * 3) < 1e-6);
        Assert.Equal(lb, idx.Bounds(l));
        var db0 = idx.Bounds(dim)!.ToArray();
        d.Transaction("Dim style", () =>
        {
            var style = d.DimStyles["Standard"].Clone();
            style.TextHeight = 20;
            d.SetTable(TableKind.DimStyles, "Standard", style);
        });
        Assert.NotEqual(db0, idx.Bounds(dim));
        // Same as an index built from scratch.
        var fresh = new SpatialIndex(d);
        foreach (var id in new[] { t, ins, l, dim })
            Assert.Equal(fresh.Bounds(id), idx.Bounds(id));
    }
}

public class DrawOrderBandsTests
{
    private static List<Entity> Ents(params int?[] groups)
    {
        var list = new List<Entity>();
        for (var i = 0; i < groups.Length; i++)
            list.Add(new LineEntity { Id = i + 1, OrderGroup = groups[i] == 0 ? null : groups[i] });
        return list;
    }

    [Fact]
    public void KeepsADrawingThatNeverUsedDrawOrderInOneBand()
    {
        var b = Display.DrawBands(Ents(null, null, null));
        Assert.Empty(b.Of);
        Assert.Equal(0, b.Band);
        Assert.Equal(0, Display.NextBand(b, new LineEntity { }));
    }

    [Fact]
    public void StartsABandAtEveryChangeOfOrderGroup()
    {
        var b = Display.DrawBands(Ents(null, 7, 7, null, 9));
        Assert.Equal([0, 1, 1, 2, 3], Enumerable.Range(1, 5).Select(id => b.Of.GetValueOrDefault(id)));
        // Objects drawn after a group get a band of their own above it.
        Assert.Equal(4, Display.NextBand(b, new LineEntity()));
        Assert.Equal(4, Display.NextBand(b, new LineEntity()));
        Assert.Equal(5, Display.NextBand(b, new LineEntity { OrderGroup = 11 }));
    }

    [Fact]
    public void OrdersRecordedItemsBandByBandFillsBeneathLines()
    {
        var style = new DisplayStyle();
        LineItem L(int n) => new() { Style = style, Pts = [0, 0, n, 0] };
        FillItem F(int n) => new() { Style = style, Rings = [[0, 0, n, 0, n, 1]] };
        var l1 = L(1); var f2 = F(2); var f3 = F(3); var l4 = L(4); var l5 = L(5);
        var output = Display.BandOrder(new (int, List<DisplayItem>)[]
        {
            (0, [l1]), (0, [f2]), (1, [f3, l4]), (2, [l5]),
        });
        Assert.Equal(5, output.Count);
        Assert.Same(f2, output[0]);
        Assert.Same(l1, output[1]);
        Assert.Same(f3, output[2]);
        Assert.Same(l4, output[3]);
        Assert.Same(l5, output[4]);
    }
}
