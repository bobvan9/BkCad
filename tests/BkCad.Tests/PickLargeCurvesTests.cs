// Ported from reference/everything/src/cad/tests/pick-large-curves.test.js.
// The screen draws a very large circle on its true curve when zoomed in
// (chords are refined inside the view); picking has to follow the same curve,
// not the 4096-chord polygon that is up to r * 3e-7 inside it
// (src/editor/pick.js with the clip passed into core/tessellate.js).

using BkCad.Core;
using BkCad.Editor;
using BkCad.Geometry;

namespace BkCad.Tests;

public class PickLargeCurvesTests
{
    // Half way between two of the 4096 chord ends, where the polygon is furthest inside.
    private static readonly double A = 2 * Math.PI * 1000.5 / 4096;
    private const double Scale = 8000; // Pixels per unit.
    private static readonly double Radius = 5 / Scale;

    private static (Drawing D, int Id) Setup(Entity ent)
    {
        var d = new Drawing();
        var id = d.Transaction("t", () => d.Add(ent).Id);
        return (d, id);
    }

    [Fact]
    public void PicksACircleOfRadius1e5OnTheCurve()
    {
        var (d, id) = Setup(new CircleEntity { Cx = 500000, Cy = 350000, R = 100000 });
        var px = 500000 + 100000 * Math.Cos(A);
        var py = 350000 + 100000 * Math.Sin(A);
        Assert.Equal(id, Pick.PickEntity(d, [id], px, py, Radius)!.Id);
        // 20 px inside the curve nothing is drawn, so nothing is picked.
        var qx = 500000 + (100000 - 20 / Scale) * Math.Cos(A);
        var qy = 350000 + (100000 - 20 / Scale) * Math.Sin(A);
        Assert.Null(Pick.PickEntity(d, [id], qx, qy, Radius));
    }

    [Fact]
    public void PicksALargeArcAndPolylineArcOnTheCurve()
    {
        var (arcD, arcId) = Setup(new ArcEntity { Cx = 0, Cy = 0, R = 100000, Start = 0, End = 2 * Math.PI - 1e-9 });
        Assert.Equal(arcId, Pick.PickEntity(arcD, [arcId], 100000 * Math.Cos(A), 100000 * Math.Sin(A), Radius)!.Id);
        var (plD, plId) = Setup(new PolylineEntity { Pts = [-100000, 0, 1, 100000, 0, 1], Closed = true, Width = 0 });
        var hit = Pick.PickEntity(plD, [plId], 100000 * Math.Cos(0.7), 100000 * Math.Sin(0.7), Radius);
        Assert.Equal(plId, hit!.Id);
    }

    [Fact]
    public void ACrossingWindowOverTheCurveFindsTheCircle()
    {
        var (d, id) = Setup(new CircleEntity { Cx = 500000, Cy = 350000, R = 100000 });
        var px = 500000 + 100000 * Math.Cos(A);
        var py = 350000 + 100000 * Math.Sin(A);
        var h = 3 / Scale;
        Assert.True(Pick.EntityCrossesRect(d, d.Get(id)!, [px - h, py - h, px + h, py + h], 0.5 / Scale));
    }
}
