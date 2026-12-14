// Ported from reference/everything/src/cad/tests/commands-util.test.js.
// Construction helpers of the drawing commands: circle through three points,
// three-point arcs, tangent bulges, end tangents, polygons, TTR circles,
// hatch loops and the affine matrix helpers (src/editor/commands/util.js).

using BkCad.Core;
using BkCad.Editor.Commands;
using BkCad.Geometry;

namespace BkCad.Tests;

public class CommandsUtilTests
{
    private static void Close(double a, double b, double eps) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    [Fact]
    public void FindsTheCircleThroughThreePoints()
    {
        var c = CmdUtil.Circle3(new Pt(10, 0), new Pt(0, 10), new Pt(-10, 0))!.Value;
        Close(c.Cx, 0, 0.005);
        Close(c.Cy, 0, 0.005);
        Close(c.R, 10, 0.005);
        Assert.Null(CmdUtil.Circle3(new Pt(0, 0), new Pt(1, 1), new Pt(2, 2)));
    }

    [Fact]
    public void OrientsAThreePointArcThroughItsMiddlePoint()
    {
        var ccw = CmdUtil.Arc3(new Pt(10, 0), new Pt(0, 10), new Pt(-10, 0))!;
        Close(ccw.Start, 0, 0.005);
        Close(ccw.End, Math.PI, 0.005);
        var cw = CmdUtil.Arc3(new Pt(10, 0), new Pt(0, -10), new Pt(-10, 0))!;
        // Counter-clockwise from (-10,0) round through the bottom to (10,0).
        Close(cw.Start, Math.PI, 0.005);
        Close(cw.End, 0, 5e-7);
    }

    [Fact]
    public void ComputesTheBulgeOfATangentArc()
    {
        // Leaving east, ending straight north of the start at distance 2r: a half circle to the left.
        Close(CmdUtil.TangentBulge(new Pt(0, 0), 1, 0, new Pt(0, 10)), 1, 0.005);
        Close(CmdUtil.TangentBulge(new Pt(0, 0), 1, 0, new Pt(0, -10)), -1, 0.005);
        Close(CmdUtil.TangentBulge(new Pt(0, 0), 1, 0, new Pt(10, 0)), 0, 0.005);
    }

    [Fact]
    public void ContinuesTangentAfterAnArcSegment()
    {
        var t = CmdUtil.EndTangent([(new Pt(0, 0), 1.0), (new Pt(0, 10), 0.0)])!.Value;
        // A CCW half circle from (0,0) to (0,10) ends heading west.
        Close(t.X, -1, 0.005);
        Close(t.Y, 0, 0.005);
    }

    [Fact]
    public void BuildsInscribedAndCircumscribedPolygons()
    {
        var ins = CmdUtil.PolygonPoints(new Pt(0, 0), 4, 10, 0, false);
        Close(Math.Sqrt(ins[0] * ins[0] + ins[1] * ins[1]), 10, 0.005);
        var circ = CmdUtil.PolygonPoints(new Pt(0, 0), 4, 10, 0, true);
        // Edge midpoints of a circumscribed square touch the circle.
        var mx = (circ[0] + circ[3]) / 2;
        var my = (circ[1] + circ[4]) / 2;
        Close(Math.Sqrt(mx * mx + my * my), 10, 0.005);
    }

    [Fact]
    public void PlacesATangentTangentRadiusCircleBetweenTwoLines()
    {
        var a = new LineEntity { X1 = -20, Y1 = 0, X2 = 20, Y2 = 0 };
        var b = new LineEntity { X1 = 0, Y1 = -20, X2 = 0, Y2 = 20 };
        var c = CmdUtil.CircleTTR(a, new Pt(10, 0), b, new Pt(0, 10), 3)!.Value;
        Close(c.Cx, 3, 0.005);
        Close(c.Cy, 3, 0.005);
    }

    [Fact]
    public void PlacesACircleTangentToALineAndACircle()
    {
        var line = new LineEntity { X1 = -50, Y1 = 0, X2 = 50, Y2 = 0 };
        var circ = new CircleEntity { Cx = 0, Cy = 20, R = 5 };
        // The gap below the circle is 15, so a radius 8 circle can touch both.
        var c = CmdUtil.CircleTTR(line, new Pt(10, 0), circ, new Pt(3, 16), 8)!.Value;
        Close(c.Cy, 8, 0.005);
        Close(Math.Sqrt(c.Cx * c.Cx + (c.Cy - 20) * (c.Cy - 20)), 13, 0.005);
        Assert.True(c.Cx > 0);
        // Too small to bridge the gap.
        Assert.Null(CmdUtil.CircleTTR(line, new Pt(10, 0), circ, new Pt(3, 16), 4));
    }

    [Fact]
    public void MakesHatchLoopsFromClosedObjects()
    {
        Assert.Equal<double>([2, 0, 1, -2, 0, 1], CmdUtil.LoopFromEntity(new CircleEntity { Cx = 0, Cy = 0, R = 2 })!);
        Assert.Equal(9, CmdUtil.LoopFromEntity(new PolylineEntity
        {
            Pts = [0, 0, 0, 1, 0, 0, 1, 1, 0], Closed = true, Width = 0,
        })!.Count);
        Assert.Null(CmdUtil.LoopFromEntity(new PolylineEntity
        {
            Pts = [0, 0, 0, 1, 0, 0, 1, 1, 0], Closed = false, Width = 0,
        }));
        Assert.Null(CmdUtil.LoopFromEntity(new LineEntity { X1 = 0, Y1 = 0, X2 = 1, Y2 = 1 }));
        // Open curves are not boundaries either, as open polylines are not.
        var full = new EllipseEntity { Cx = 0, Cy = 0, Mx = 4, My = 0, Ratio = 0.5, Start = 0, End = Math.PI * 2 };
        Assert.True(CmdUtil.LoopFromEntity(full)!.Count > 9);
        var half = new EllipseEntity { Cx = 0, Cy = 0, Mx = 4, My = 0, Ratio = 0.5, Start = 0, End = Math.PI };
        Assert.Null(CmdUtil.LoopFromEntity(half));
        var open = new SplineEntity { Degree = 3, Ctrl = [0, 0, 2, 4, 6, 4, 8, 0], Closed = false };
        Assert.Null(CmdUtil.LoopFromEntity(open));
        var closed = new SplineEntity { Degree = 3, Ctrl = [0, 0, 2, 4, 6, 4, 8, 0, 4, -3, 0, 0], Closed = true };
        Assert.True(CmdUtil.LoopFromEntity(closed)!.Count > 9);
    }

    [Fact]
    public void BuildsAffineMatrices()
    {
        var p = new Pt(2, 0);
        var r = Matrix2D.Rotate(Math.PI / 2, 1, 0).Apply(p);
        Close(r.X, 1, 0.005);
        Close(r.Y, 1, 0.005);
        var s = Matrix2D.Scale(3, 1, 1).Apply(p);
        Assert.Equal(4, s.X);
        Assert.Equal(-2, s.Y);
        var m = Matrix2D.Mirror(0, 0, 1, 1).Apply(p);
        Close(m.X, 0, 0.005);
        Close(m.Y, 2, 0.005);
    }
}
