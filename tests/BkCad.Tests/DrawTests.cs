// Ported from reference/everything/src/cad/tests/draw.test.js (AGPL-3.0-only).
//
// Edge cases of the drawing commands and the editor's point input: typed
// input and picks against a real Editor, Drawing and spatial index, with
// rendering stubbed.

using System.Text.RegularExpressions;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Geometry;
using Xunit;

namespace BkCad.Tests;

public class DrawTests
{
    private readonly EditorHarness _t = new();

    private static void Close(double expected, double actual, double eps = 0.005) =>
        Assert.True(Math.Abs(expected - actual) <= eps, $"Expected {expected} +- {eps}, got {actual}");

    private List<int> AllIds() => _t.Drawing.Entities.Select(e => e.Id).ToList();

    private static double Sweep(ArcEntity a) => CmdUtil.Norm(a.End - a.Start);

    // Arcs -------------------------------------------------------------------

    [Fact]
    public async Task RejectsAStartEndRadiusArcWhoseEndsCoincideOrWhoseRadiusIsTooShort()
    {
        await _t.Type("ARC", "0,0", "E", "0,0");
        Assert.Equal("End point", _t.Editor.PendingPrompt);
        await _t.Type("10,0", "2");
        Assert.Equal("Radius", _t.Editor.PendingPrompt);
        await _t.Type("5");
        var a = (ArcEntity)_t.All(typeof(ArcEntity))[0];
        Close(5, a.R);
        Close(5, a.Cx);
        Close(0, a.Cy);
        Assert.Single(_t.All());
    }

    [Fact]
    public async Task DrawsTheMajorArcForANegativeStartEndRadiusRadius()
    {
        await _t.Type("ARC", "0,0", "E", "10,0", "-10");
        var a = (ArcEntity)_t.All(typeof(ArcEntity))[0];
        Close(10, a.R);
        Close(5, a.Cx);
        Close(-Math.Sqrt(75), a.Cy);
        Assert.True(Sweep(a) > Math.PI);
        await _t.Type("ARC", "0,0", "E", "10,0", "10");
        var b = (ArcEntity)_t.All(typeof(ArcEntity))[1];
        Close(Math.Sqrt(75), b.Cy);
        Assert.True(Sweep(b) < Math.PI);
    }

    // Centre arcs ------------------------------------------------------------

    [Fact]
    public async Task AsksAgainInsteadOfDrawingAZeroRadiusArc()
    {
        await _t.Type("ARC", "C", "0,0", "0,0");
        Assert.Equal("Start point", _t.Editor.PendingPrompt);
        await _t.Type("5,0", "0,5");
        Assert.Single(_t.All());
        Close(5, ((ArcEntity)_t.All(typeof(ArcEntity))[0]).R);
        await _t.Type("ARC", "5,5", "C", "5,5");
        Assert.Equal("Center point", _t.Editor.PendingPrompt);
        await _t.Type("0,5", "5,10");
        Assert.Equal(2, _t.All(typeof(ArcEntity)).Count);
        Close(5, ((ArcEntity)_t.All(typeof(ArcEntity))[1]).R);
    }

    // Rectangles -------------------------------------------------------------

    [Fact]
    public async Task AsksAgainForAZeroLengthOrWidthFromDimensions()
    {
        await _t.Type("RECTANG", "0,0", "D", "0");
        Assert.Matches("^Length", _t.Editor.PendingPrompt);
        await _t.Type("20", "-1");
        Assert.Matches("^Width", _t.Editor.PendingPrompt);
        await _t.Type("10", "5,5");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(new List<double> { 0, 0, 0, 20, 0, 0, 20, 10, 0, 0, 10, 0 }, p.Pts);
    }

    [Fact]
    public async Task KeepsTheFilletRadiusForTheNextRectanglesUntilItIsSetToZero()
    {
        await _t.Type("RECTANG", "F", "2", "0,0", "20,10");
        await _t.Type("RECTANG", "30,0", "50,10");
        var second = (PolylineEntity)_t.All(typeof(PolylineEntity))[1];
        Assert.Equal(24, second.Pts.Count);
        Assert.Contains(_t.Logs, l => Regex.IsMatch(l.Text, "fillet radius.*2", RegexOptions.IgnoreCase));
        await _t.Type("RECTANG", "F", "0", "60,0", "80,10");
        await _t.Type("RECTANG", "90,0", "110,10");
        Assert.Equal(12, ((PolylineEntity)_t.All(typeof(PolylineEntity))[^1]).Pts.Count);
    }

    // Three-point curves -----------------------------------------------------

    [Fact]
    public async Task AsksAgainWhenTheThirdPointIsInLineWithTheFirstTwo()
    {
        await _t.Type("CIRCLE", "3P", "0,0", "5,0", "10,0");
        Assert.Equal("Third point on circle", _t.Editor.PendingPrompt);
        Assert.Equal("error", _t.Logs[^1].Kind);
        await _t.Type("2.5,2.5");
        Close(2.5, ((CircleEntity)_t.All(typeof(CircleEntity))[0]).R);
        await _t.Type("ARC", "0,0", "5,0", "0,0");
        Assert.Equal("End point", _t.Editor.PendingPrompt);
        await _t.Type("10,0");
        Assert.Equal("End point", _t.Editor.PendingPrompt);
        await _t.Type("5,5");
        Assert.Single(_t.All(typeof(ArcEntity)));
    }

    // Donuts -----------------------------------------------------------------

    [Fact]
    public async Task AsksAgainForANegativeInsideOrATooSmallOutsideDiameter()
    {
        await _t.Type("DONUT", "-5");
        Assert.Matches("^Inside diameter", _t.Editor.PendingPrompt);
        await _t.Type("10", "5");
        Assert.Matches("^Outside diameter", _t.Editor.PendingPrompt);
        Assert.Equal("error", _t.Logs[^1].Kind);
        await _t.Type("20", "0,0", "");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Close(5, p.Width);
        Close(15, p.Pts[3] - p.Pts[0]);
    }

    // Elliptical arcs --------------------------------------------------------

    [Fact]
    public async Task TakesTypedStartAndEndAnglesFromTheFirstAxisEndPoint()
    {
        _t.Editor.Cursor.Fx = 100;
        _t.Editor.Cursor.Fy = 0;
        await _t.Type("ELLIPSE", "A", "10,0", "-10,0", "5", "90", "180");
        var e = (EllipseEntity)_t.All(typeof(EllipseEntity))[0];
        // Angle 0 is at (10, 0), the first axis end point.
        (double X, double Y) At(double u)
        {
            var l = Math.Sqrt(e.Mx * e.Mx + e.My * e.My);
            var vx = (-e.My / l) * l * e.Ratio;
            var vy = (e.Mx / l) * l * e.Ratio;
            return (e.Cx + e.Mx * Math.Cos(u) + vx * Math.Sin(u), e.Cy + e.My * Math.Cos(u) + vy * Math.Sin(u));
        }
        var (sx, sy) = At(e.Start);
        var (ex, ey) = At(e.End);
        Close(0, sx);
        Close(5, sy);
        Close(-10, ex);
        Close(0, ey);
    }

    [Fact]
    public async Task AcceptsATypedAngleOf0()
    {
        await _t.Type("ELLIPSE", "A", "C", "0,0", "10,0", "5", "0", "90");
        var e = (EllipseEntity)_t.All(typeof(EllipseEntity))[0];
        Close(0, e.Start);
        Close(Math.PI / 2, e.End);
    }

    [Fact]
    public async Task StillTakesPickedStartAndEndPointsByDirection()
    {
        await _t.Type("ELLIPSE", "A", "C", "0,0", "10,0", "5", "0,20", "-30,0");
        var e = (EllipseEntity)_t.All(typeof(EllipseEntity))[0];
        Close(Math.PI / 2, e.Start);
        Close(Math.PI, e.End);
    }

    // Revision clouds --------------------------------------------------------

    [Fact]
    public async Task KeepsTheNumberOfArcsBoundedForATinyArcLength()
    {
        await _t.Type("REVCLOUD", "0.001", "0,0", "1000,1000");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.True(p.Pts.Count / 3 <= 2004);
        Assert.Contains(_t.Logs, l => l.Kind == "muted" && Regex.IsMatch(l.Text, "Arc length increased"));
    }

    [Fact]
    public async Task UsesTheGivenArcLengthWhenItIsReasonable()
    {
        await _t.Type("REVCLOUD", "5", "0,0", "100,50");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(60, p.Pts.Count / 3);
    }

    // Angle lock -------------------------------------------------------------

    [Fact]
    public async Task KeepsATypedAngleWhenTheCursorSnapsToAnObject()
    {
        await _t.Type("LINE", "50,50", "@10,0", "");
        await _t.Type("LINE", "0,0", "<45");
        var s = _t.Camera.ToScreen(60, 50.5);
        _t.Editor.UpdateCursor(s.X, s.Y);
        Assert.Equal("end", _t.Editor.Snap?.Mode);
        _t.Editor.PressAt();
        await _t.Flush();
        var l = (LineEntity)_t.All(typeof(LineEntity))[^1];
        Close(55, l.X2);
        Close(55, l.Y2);
    }

    [Fact]
    public async Task ReleasesTheLockOnEnterAndTheNextEnterEndsTheCommand()
    {
        await _t.Type("LINE", "0,0", "<45", "");
        Assert.Null(_t.Editor.AngleLock);
        Assert.Equal(("muted", "Angle lock released"), _t.Logs[^1]);
        Assert.Matches("^Next point", _t.Editor.PendingPrompt);
        await _t.Type("");
        Assert.Null(_t.Editor.PendingKind);
    }

    // Number prompts ---------------------------------------------------------

    [Fact]
    public async Task NamesTheAllowedRangeWhenANumberIsOutOfIt()
    {
        await _t.Type("POLYGON", "2000");
        Assert.Equal(("error", "Enter a number from 3 to 1024."), _t.Logs[^1]);
        await _t.Type("2");
        Assert.Equal(("error", "Enter a number from 3 to 1024."), _t.Logs[^1]);
    }

    // Grip editing -----------------------------------------------------------

    [Fact]
    public async Task AsksAgainForAZeroOrNegativeGripScaleFactor()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        _t.Editor.SetSelection(AllIds());
        _t.Editor.StartGripEditAt(0);
        await _t.Flush();
        // Space cycles stretch -> move -> rotate -> scale.
        await _t.Type("", "", "");
        Assert.Matches("^Scale factor", _t.Editor.PendingPrompt);
        await _t.Type("0");
        Assert.Matches("^Scale factor", _t.Editor.PendingPrompt);
        await _t.Type("-2");
        Assert.Matches("^Scale factor", _t.Editor.PendingPrompt);
        await _t.Type("2");
        var l = (LineEntity)_t.All(typeof(LineEntity))[0];
        Assert.Equal(new[] { 0.0, 0.0, 20.0, 0.0 }, new[] { l.X1, l.Y1, l.X2, l.Y2 });
    }

    // Shared grips -----------------------------------------------------------

    [Fact]
    public async Task StretchesEverySelectedObjectThatMeetsAtThePickedGrip()
    {
        await _t.Type("LINE", "0,0", "10,0", "10,10", "");
        await _t.Type("CIRCLE", "30,30", "5");
        _t.Editor.SetSelection(AllIds());
        var i = _t.Editor.Grips.FindIndex(g => g.X == 10 && g.Y == 0);
        _t.Editor.StartGripEditAt(i);
        await _t.Flush();
        await _t.Type("12,3");
        var lines = _t.All(typeof(LineEntity)).Cast<LineEntity>().ToList();
        Assert.Equal(new[] { 12.0, 3.0 }, new[] { lines[0].X2, lines[0].Y2 });
        Assert.Equal(new[] { 12.0, 3.0 }, new[] { lines[1].X1, lines[1].Y1 });
        Assert.Equal(new[] { 0.0, 0.0, 10.0, 10.0 }, new[] { lines[0].X1, lines[0].Y1, lines[1].X2, lines[1].Y2 });
        var c = (CircleEntity)_t.All(typeof(CircleEntity))[0];
        Assert.Equal(new[] { 30.0, 30.0, 5.0 }, new[] { c.Cx, c.Cy, c.R });
        _t.Drawing.Undo();
        Assert.Equal(new[] { 10.0, 0.0 }, new[] { ((LineEntity)_t.All(typeof(LineEntity))[1]).X1, ((LineEntity)_t.All(typeof(LineEntity))[1]).Y1 });
    }

    // Coincident grips of one object -----------------------------------------

    [Fact]
    public async Task MovesOnlyThePickedEndOfAZeroLengthLine()
    {
        _t.Add(new LineEntity { X1 = 5, Y1 = 5, X2 = 5, Y2 = 5 });
        _t.Editor.SetSelection(AllIds());
        _t.Editor.StartGripEditAt(0);
        await _t.Flush();
        await _t.Type("10,10");
        var l = (LineEntity)_t.All(typeof(LineEntity))[0];
        Assert.Equal(new[] { 10.0, 10.0, 5.0, 5.0 }, new[] { l.X1, l.Y1, l.X2, l.Y2 });
    }

    [Fact]
    public async Task MovesTheRepeatedFirstAndLastVertexOfAPolylineTogether()
    {
        _t.Add(new PolylineEntity { Pts = [0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 0, 0], Closed = false, Width = 0 });
        _t.Editor.SetSelection(AllIds());
        _t.Editor.StartGripEditAt(0);
        await _t.Flush();
        await _t.Type("-2,-3");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(new List<double> { -2, -3, 0, 10, 0, 0, 10, 10, 0, -2, -3, 0 }, p.Pts);
    }

    // Grip base point --------------------------------------------------------

    [Fact]
    public async Task StretchesByTheDisplacementFromANewBasePoint()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        _t.Editor.SetSelection(AllIds());
        _t.Editor.StartGripEditAt(2);
        await _t.Flush();
        await _t.Type("B", "5,5", "6,7");
        var l = (LineEntity)_t.All(typeof(LineEntity))[0];
        Assert.Equal(new[] { 0.0, 0.0, 11.0, 2.0 }, new[] { l.X1, l.Y1, l.X2, l.Y2 });
    }

    // Invalid sizes ----------------------------------------------------------

    [Fact]
    public async Task AsksAgainForANegativeRectangleFilletOrAZeroTangentCircleRadius()
    {
        await _t.Type("RECTANG", "F", "-5");
        Assert.Matches("^Fillet radius for rectangles", _t.Editor.PendingPrompt);
        Assert.Equal(("error", "The fillet radius cannot be negative."), _t.Logs[^1]);
        await _t.Type("2", "0,0", "10,10");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Contains(p.Pts.Where((v, i) => i % 3 == 2).ToList(), v => v != 0);
        await _t.Type("LINE", "0,-20", "50,-20", "");
        await _t.Type("LINE", "20,-40", "20,0", "");
        await _t.Type("CIRCLE", "T");
        await _t.Pick(40, -20);
        await _t.Pick(20, -35);
        await _t.Type("0");
        Assert.Matches("^Radius of circle", _t.Editor.PendingPrompt);
        Assert.Equal(("error", "The radius must be greater than zero."), _t.Logs[^1]);
        await _t.Type("3");
        Assert.Equal(3, ((CircleEntity)_t.All(typeof(CircleEntity))[0]).R);
    }

    // Polyline arcs ----------------------------------------------------------

    [Fact]
    public async Task AsksAgainForAnArcEndPointStraightBehindTheStartDirection()
    {
        await _t.Type("PLINE", "0,0", "10,0", "A", "5,0");
        Assert.Equal("Arc end point", _t.Editor.PendingPrompt);
        await _t.Type("C");
        Assert.Equal("Arc end point", _t.Editor.PendingPrompt);
        await _t.Type("10,10", "");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(3, p.Pts.Count / 3);
        Assert.All(p.Pts, v => Assert.True(Math.Abs(v) < 100));
        Close(Math.Tan(Math.PI / 4), p.Pts[5], 5e-13);
    }

    // Polyline cancel --------------------------------------------------------

    [Fact]
    public async Task KeepsTheSegmentsDrawnSoFarWhenEscapeEndsThePolyline()
    {
        await _t.Type("PLINE", "0,0", "10,0", "A", "20,0");
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.False(_t.Editor.Busy);
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(3, p.Pts.Count / 3);
        Assert.False(p.Closed);
        _t.Drawing.Undo();
        Assert.Empty(_t.All());
    }

    [Fact]
    public async Task KeepsTheSegmentsDrawnSoFarWhenEscapeEndsTheWidthPrompt()
    {
        await _t.Type("PLINE", "0,0", "10,0", "10,10", "W");
        Assert.Matches("^Width", _t.Editor.PendingPrompt);
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.False(_t.Editor.Busy);
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(new List<double> { 0, 0, 0, 10, 0, 0, 10, 10, 0 }, p.Pts);
    }

    [Fact]
    public async Task DrawsNothingWhenEscapeComesBeforeASecondPoint()
    {
        await _t.Type("PLINE", "0,0");
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.Empty(_t.All());
    }

    // Transparent commands ---------------------------------------------------

    [Fact]
    public async Task RunsATypedZoomInTheMiddleOfACommandAndResumesIt()
    {
        await _t.Type("LINE", "0,0");
        var scale = _t.Camera.Scale;
        await _t.Type("'Z", "I");
        Close(scale * 2, _t.Camera.Scale);
        Assert.Equal("Next point", _t.Editor.PendingPrompt);
        await _t.Type("10,0", "");
        Assert.Single(_t.All(typeof(LineEntity)));
    }

    [Fact]
    public async Task RefusesATypedNonViewCommandInsideAnotherCommand()
    {
        await _t.Type("LINE", "0,0", "'CIRCLE");
        Assert.Equal("error", _t.Logs[^1].Kind);
        Assert.Equal("Next point", _t.Editor.PendingPrompt);
    }

    // Per-drawing last point ------------------------------------------------

    [Fact]
    public async Task DoesNotContinueALineOrResolveAtFromAnotherDrawing()
    {
        var first = _t.Editor.Doc!;
        await _t.Type("LINE", "0,0", "10,0", "");
        var drawing = new Drawing();
        var index = new SpatialIndex(drawing);
        drawing.On(index.ApplyChange);
        _t.Editor.Attach(new EditorDoc { Drawing = drawing, Index = index });
        await _t.Type("LINE", "");
        Assert.False(_t.Editor.Busy);
        Assert.Equal(0, drawing.Entities.Count);
        await _t.Type("LINE", "@5,5", "@1,0", "");
        var e = (LineEntity)drawing.Entities.First();
        Assert.Equal(new[] { 5.0, 5.0, 6.0, 5.0 }, new[] { e.X1, e.Y1, e.X2, e.Y2 });
        // Back in the first drawing, Enter continues from its own last line.
        _t.Editor.Attach(first);
        await _t.Type("LINE", "", "@0,10", "");
        var l = (LineEntity)_t.All(typeof(LineEntity))[^1];
        Assert.Equal(new[] { 10.0, 0.0, 10.0, 10.0 }, new[] { l.X1, l.Y1, l.X2, l.Y2 });
    }

    // Grip editing and locked layers ----------------------------------------

    [Fact]
    public async Task LeavesSelectedObjectsOnALayerLockedAfterwardsInPlace()
    {
        _t.SetLayer("L1");
        await _t.Type("LINE", "0,0", "10,0", "");
        await _t.Type("LINE", "0,5", "10,5", "");
        var ids = AllIds();
        var (a, b) = (ids[0], ids[1]);
        _t.Drawing.Transaction("layer", () =>
        {
            var c = _t.Drawing.Get(a)!.Clone();
            c.Layer = "L1";
            _t.Drawing.Replace(a, c);
        });
        _t.Editor.SetSelection([a, b]);
        _t.SetLayer("L1", l => l.Locked = true);
        _t.Editor.RefreshGrips();
        var i = _t.Editor.Grips.FindIndex(g => g.Id == b);
        _t.Editor.StartGripEditAt(i);
        await _t.Flush();
        await _t.Type("", "@0,3");
        var ea = (LineEntity)_t.Drawing.Get(a)!;
        var eb = (LineEntity)_t.Drawing.Get(b)!;
        Assert.Equal(new[] { 0.0, 0.0 }, new[] { ea.Y1, ea.Y2 });
        Assert.Equal(new[] { 8.0, 8.0 }, new[] { eb.Y1, eb.Y2 });
    }

    // Zero-size shapes -------------------------------------------------------

    [Fact]
    public async Task AsksAgainInsteadOfDrawingZeroSizePolygonsCirclesCloudsAndEllipses()
    {
        await _t.Type("POLYGON", "5", "E", "3,3", "3,3");
        Assert.Equal("Second endpoint of edge", _t.Editor.PendingPrompt);
        await _t.Type("8,3");
        await _t.Type("POLYGON", "5", "3,3", "I", "3,3");
        Assert.Equal("Radius of circle", _t.Editor.PendingPrompt);
        await _t.Type("8,3");
        await _t.Type("CIRCLE", "2P", "3,3", "3,3");
        Assert.Equal("Second end point of diameter", _t.Editor.PendingPrompt);
        await _t.Type("5,3");
        await _t.Type("REVCLOUD", "5", "0,0", "10,0");
        Assert.Equal("Opposite corner", _t.Editor.PendingPrompt);
        await _t.Type("10,10");
        await _t.Type("ELLIPSE", "0,0", "0,0");
        Assert.Equal("Other end point of axis", _t.Editor.PendingPrompt);
        await _t.Type("10,0", "0");
        Assert.Equal("Distance to other axis", _t.Editor.PendingPrompt);
        await _t.Type("2");
        Assert.Equal(
            new[] { "polyline", "polyline", "circle", "polyline", "ellipse" },
            _t.All().Select(e => e.Type.ToString().ToLowerInvariant()));
        Close(1, ((CircleEntity)_t.All(typeof(CircleEntity))[0]).R);
        Close(0.4, ((EllipseEntity)_t.All(typeof(EllipseEntity))[0]).Ratio);
    }

    // Invalid sizes are reported ---------------------------------------------

    [Fact]
    public async Task ReportsANegativePolylineWidthAndAZeroCloudArcLength()
    {
        await _t.Type("PLINE", "0,0", "W", "-1");
        Assert.Equal(("error", "The width cannot be negative."), _t.Logs[^1]);
        await _t.Type("10,0", "");
        await _t.Type("REVCLOUD", "0");
        Assert.Equal(("error", "The arc length must be greater than zero."), _t.Logs[^1]);
        Assert.Matches("^Arc length", _t.Editor.PendingPrompt);
    }

    // Extension snap override ------------------------------------------------

    [Fact]
    public async Task TracksAlongTheExtensionOfALineAfterATypedExt()
    {
        _t.Editor.Settings.Otrack = false;
        await _t.Type("LINE", "0,0", "10,3", "");
        await _t.Type("LINE", "EXT");
        void Move(double x, double y)
        {
            var s = _t.Camera.ToScreen(x, y);
            _t.Editor.UpdateCursor(s.X, s.Y);
        }
        Move(10, 3);
        await Task.Delay(500);
        Assert.Single(_t.Editor.Acquired);
        Move(20.1, 6.3);
        // Projected onto the line through (0,0) and (10,3).
        Close(0.3, _t.Editor.Cursor.Fy / _t.Editor.Cursor.Fx, 5e-7);
        _t.Editor.PressAt();
        await _t.Flush();
        Assert.Null(_t.Editor.SnapOverride);
        Assert.Equal("Next point", _t.Editor.PendingPrompt);
    }

    // Splines ----------------------------------------------------------------

    [Fact]
    public async Task DrawsNoSplineAndPreviewsNoneWhenEveryFitPointIsTheSame()
    {
        await _t.Type("SPLINE", "3,3");
        Assert.Empty(_t.Editor.PreviewAt(3, 3)!);
        await _t.Type("3,3", "");
        Assert.Empty(_t.All());
        await _t.Type("SPLINE", "0,0", "5,5", "10,0", "");
        var s = (SplineEntity)_t.All(typeof(SplineEntity))[0];
        Assert.True(s.Ctrl.Count >= 6);
        Assert.True(s.Knots.Count > 0);
    }

    // Selection mode ---------------------------------------------------------

    [Fact]
    public async Task DoesNotStayInRemoveModeAfterACommandIsCancelled()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        await _t.Type("MOVE", "R");
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.False(_t.Editor.Busy);
        // An idle pick now adds to the selection again.
        var s = _t.Camera.ToScreen(5, 0);
        _t.Editor.UpdateCursor(s.X, s.Y);
        _t.Editor.SelectPressAt(s.X, s.Y);
        Assert.Single(_t.Editor.Selection);
    }

    // Touch hit areas --------------------------------------------------------

    [Fact]
    public async Task PicksObjectsAndGripsAFingertipAwayButNotWithAMouse()
    {
        await _t.Type("LINE", "0,0", "20,0", "");
        var s = _t.Camera.ToScreen(10, 0);
        int Tap(string type)
        {
            _t.Editor.LastPointerType = type;
            _t.Editor.ClearSelection();
            _t.Editor.UpdateCursor(s.X, s.Y + 10);
            _t.Editor.SelectPressAt(s.X, s.Y + 10);
            _t.Editor.Window = null;
            return _t.Editor.Selection.Count;
        }
        Assert.Equal(0, Tap("mouse"));
        Assert.Equal(1, Tap("touch"));
        // The nearest grip wins: 10px below the midpoint grip.
        _t.Editor.UpdateCursor(s.X, s.Y + 10);
        Assert.Equal(10, _t.Editor.Grips[_t.Editor.HoverGrip].X);
        Assert.Equal(0, _t.Editor.Grips[_t.Editor.HoverGrip].Y);
        _t.Editor.LastPointerType = "mouse";
        _t.Editor.UpdateCursor(s.X, s.Y + 10);
        Assert.Equal(-1, _t.Editor.HoverGrip);
    }

    // Grip painting ----------------------------------------------------------

    [Fact]
    public async Task PaintsOneGripPerSpotForDensePolylinesAndKeepsTheHoveredOne()
    {
        var pts = new List<double>();
        for (var k = 0; k < 5000; k++) { pts.Add(k * 0.001); pts.Add(0); pts.Add(0); }
        var id = 0;
        _t.Drawing.Transaction("pl", () => id = _t.Drawing.Add(_t.Editor.Make(new PolylineEntity { Pts = pts, Closed = false, Width = 0 })).Id);
        _t.Editor.SetSelection([id]);
        Assert.Equal(9999, _t.Editor.Grips.Count);
        OverlayState? painted = null;
        _t.Overlay.OnDraw = st => painted = st;
        _t.Editor.Cursor.Inside = true;
        var g = _t.Editor.Grips[2500];
        var s = _t.Camera.ToScreen(g.X, g.Y);
        _t.Editor.UpdateCursor(s.X, s.Y);
        _t.Editor.DrawOverlay(true);
        // 5 world units at 4 px per unit: about 10 distinct 2 px spots.
        Assert.NotNull(painted);
        Assert.True(painted!.Grips.Count < 40);
        Assert.Single(painted.Grips, p => p.State == "hover");
    }

    // Undo in the middle of a command ----------------------------------------

    [Fact]
    public async Task TakesBackThePolylineBeingDrawnOnceTheCommandHasUnwound()
    {
        await _t.Type("CIRCLE", "0,0", "5");
        await _t.Type("PLINE", "10,0", "20,0", "20,10");
        // What app.undo() does: stop the command, then undo.
        await _t.Editor.StopActiveForTest();
        _t.Drawing.Undo();
        Assert.Equal(new[] { "circle" }, _t.All().Select(e => e.Type.ToString().ToLowerInvariant()));
    }

    // Mouse wheel ------------------------------------------------------------

    private string Wheel(double deltaY, double deltaX = 0, int deltaMode = 0, bool ctrl = false)
    {
        var before = (_t.Camera.Cx, _t.Camera.Cy, _t.Camera.Scale);
        _t.Editor.Wheel(new PointerInfo
        {
            Sx = 500, Sy = 400, DeltaX = deltaX, DeltaY = deltaY, DeltaMode = deltaMode, CtrlKey = ctrl,
        });
        if (_t.Camera.Scale != before.Scale) return "zoom";
        return _t.Camera.Cx != before.Cx || _t.Camera.Cy != before.Cy ? "pan" : "none";
    }

    private double WheelRatio(double deltaY, double deltaX = 0, int deltaMode = 0, bool ctrl = false)
    {
        var s0 = _t.Camera.Scale;
        Wheel(deltaY, deltaX, deltaMode, ctrl);
        return _t.Camera.Scale / s0;
    }

    [Fact]
    public void ZoomsForWheelNotchesAsBrowsersReportThem()
    {
        Assert.Equal("zoom", Wheel(100)); // Chrome, Windows
        Assert.Equal("zoom", Wheel(3, deltaMode: 1)); // Firefox, lines
        // Chrome and Firefox on macOS: multiples of 4.000244140625 px.
        Assert.Equal("zoom", Wheel(4.000244140625));
        Assert.Equal("zoom", Wheel(-12.000732421875));
    }

    [Fact]
    public void ZoomsAMacOSWheelStepLikeALineModeNotchCappedPerEvent()
    {
        var notch = WheelRatio(1, deltaMode: 1);
        Close(Math.Pow(notch, 3), WheelRatio(4.000244140625), 5e-7);
        var fast = WheelRatio(4.000244140625 * 40);
        Close(WheelRatio(4.000244140625 * 4), fast, 5e-7);
        Assert.True(fast > 0.4);
    }

    [Fact]
    public void PansForTrackpadScrollsAndZoomsForPinches()
    {
        Assert.Equal("pan", Wheel(2.5));
        Assert.Equal("pan", Wheel(1, deltaX: 3));
        Assert.Equal("zoom", Wheel(2.5, ctrl: true));
    }
}
