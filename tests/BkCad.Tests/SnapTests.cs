// Ported from reference/everything/src/cad/tests/snap.test.js.
// Object snaps: intersection results must come from the segments near the
// cursor and stay exact far from the origin (editor/snap.js).

using BkCad.Core;
using BkCad.Editor;
using BkCad.Geometry;

namespace BkCad.Tests;

public class SnapTests
{
    private static readonly HashSet<string> Int = ["int"];

    private static (Drawing D, List<int> Ids) DrawingOf(params Entity[] ents)
    {
        var d = new Drawing();
        var ids = d.Transaction("Add", () => ents.Select(e => d.Add(e).Id).ToList());
        return (d, ids);
    }

    private static PolylineEntity Zig(int n, double off, double flip)
    {
        var pts = new List<double>();
        for (var i = 0; i <= n; i++)
        {
            pts.Add(i * 0.5);
            pts.Add(off + (i % 2 == 1 ? 3 : -3) * flip);
            pts.Add(i % 5 == 0 ? 0.3 : 0);
        }
        return new PolylineEntity { Pts = pts, Closed = false };
    }

    [Fact]
    public void FindsCrossingsOfLongPolylinesOnlyFromTheSegmentsUnderTheCursor()
    {
        // Two zigzags of 3000 segments with arcs; the crossing near the cursor is
        // the same one the few segments around it give.
        var a = Zig(3000, 0, 1);
        var b = Zig(3000, 0.7, -1);
        var (d, ids) = DrawingOf(a, b);
        var s = ObjectSnap.FindSnap(d, ids, 24.4, 1.0, 0.4, Int, null)!;
        Assert.Equal("int", s.Mode);

        static PolylineEntity Cut(PolylineEntity p)
        {
            var copy = (PolylineEntity)p.Clone();
            copy.Pts = p.Pts.GetRange(40 * 3, (61 - 40) * 3);
            return copy;
        }
        var (d2, ids2) = DrawingOf(Cut(a), Cut(b));
        var t = ObjectSnap.FindSnap(d2, ids2, 24.4, 1.0, 0.4, Int, null)!;
        Assert.Equal("int", t.Mode);
        Assert.Equal(s.X, t.X);
        Assert.Equal(s.Y, t.Y);
    }

    [Fact]
    public void SnapsToExactCrossingsOfLinesArcsAndConstructionLines()
    {
        var (d, ids) = DrawingOf(
            new LineEntity { X1 = 0, Y1 = 10, X2 = 20, Y2 = 10 },
            new XLineEntity { X = 7, Y = 0, Dx = 0, Dy = 1 },
            new CircleEntity { Cx = 7, Cy = 10, R = 5 });
        var p1 = ObjectSnap.FindSnap(d, ids, 7.1, 10.1, 0.5, Int, null)!;
        Assert.Equal(7, p1.X);
        Assert.Equal(10, p1.Y);
        var p2 = ObjectSnap.FindSnap(d, ids, 12.1, 10.1, 0.5, Int, null)!;
        Assert.Equal(12, p2.X);
        Assert.Equal(10, p2.Y);
        var p3 = ObjectSnap.FindSnap(d, ids, 7.1, 15.1, 0.5, Int, null)!;
        Assert.Equal(7, p3.X);
        Assert.Equal(15, p3.Y);
        // an arc passing near the cursor on the far side of its circle does not count
        Assert.Null(ObjectSnap.FindSnap(d, [ids[0], ids[2]], 4, 12, 0.5, Int, null));
    }

    [Fact]
    public void KeepsCloseCrossingsApartFarFromTheOrigin()
    {
        const double O = 1e7;
        var g = Spline.FromControlPoints([O - 0.5, O - 0.25, O - 0.3, O + 0.5, O - 0.1, O - 0.5, O + 0.2, O + 0.25], 3)!;
        var (d, ids) = DrawingOf(
            new CircleEntity { Cx = O, Cy = O, R = 0.004 },
            new LineEntity { X1 = O - 1, Y1 = O, X2 = O + 1, Y2 = O },
            new SplineEntity { Degree = g.Degree, Ctrl = g.Ctrl, Knots = g.Knots, Closed = false });
        var left = ObjectSnap.FindSnap(d, [ids[0], ids[1]], O - 0.004, O + 0.0005, 0.001, Int, null)!;
        var right = ObjectSnap.FindSnap(d, [ids[0], ids[1]], O + 0.004, O + 0.0005, 0.001, Int, null)!;
        Assert.True(Math.Abs(left.X - (O - 0.004)) < 5e-9);
        Assert.True(Math.Abs(right.X - (O + 0.004)) < 5e-9);
        Assert.Equal(O, right.Y);
        // curves are moved to local coordinates too
        var s = ObjectSnap.FindSnap(d, [ids[1], ids[2]], O - 0.4, O + 0.01, 0.2, Int, null)!;
        Assert.Equal("int", s.Mode);
        Assert.Equal(O, s.Y);
        Assert.True(Math.Abs(s.X - (O - 0.4)) < 0.2);
    }
}
