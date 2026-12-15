// Ported from reference/everything/src/parametric/tests/dimgfx.test.ts (AGPL-3.0-only).
// Dimension annotation graphics: the dimension line reaches the arrow on the edge
// even when its label sits inside the circle.

using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Tests;

public class DimGfxTests
{
    [Theory]
    [InlineData("diameter")]
    [InlineData("radius")]
    public void DrawsADimensionLineOutToTheArrowOnTheEdgeWhenItsLabelSitsInsideTheCircle(string type)
    {
        var sk = H.Sketch("S", new List<SkEntity>
        {
            new SkPoint { Id = "o", X = 0, Y = 0 },
            new SkCircle { Id = "C", C = "o", R = 10 },
        });
        var d = new SkConstraint { Id = "d", Type = type, Refs = new() { "C" }, At = new Vec2(4, 0) };
        var g = SketchDims.DimGraphics(sk, d, 0.1)!;
        // The line stopped at the label, leaving the arrow at (10, 0) unconnected.
        Assert.Equal(new[] { type == "diameter" ? new Vec2(-10, 0) : new Vec2(0, 0), new Vec2(10, 0) }, g.Lines[0]);
        // Outside the circle it still runs to the label.
        var g2 = SketchDims.DimGraphics(sk, new SkConstraint { Id = "d", Type = type, Refs = new() { "C" }, At = new Vec2(15, 0) }, 0.1)!;
        Assert.Equal(new Vec2(15, 0), g2.Lines[0][1]);
    }
}
