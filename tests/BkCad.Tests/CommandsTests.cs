// Ported from reference/everything/src/cad/tests/commands.test.js (AGPL-3.0-only).
//
// Command integration tests: commands run in a real Editor against a real
// Drawing and spatial index, driven by typed input and picks exactly as the
// command line and canvas would drive them. Rendering is a recording stub.

using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Geometry;
using Xunit;

namespace BkCad.Tests;

public class CommandsTests
{
    private readonly EditorHarness _t = new();

    private static void Close(double expected, double actual, double eps = 0.005) =>
        Assert.True(Math.Abs(expected - actual) <= eps, $"Expected {expected} +- {eps}, got {actual}");

    private static bool Filled(HatchEntity h, double x, double y) =>
        HatchFill.LoopsToRings(h.Loops).Count(r => HatchFill.PointInRing(x, y, r) == 1) % 2 == 1;

    private List<int> Ids() => _t.Drawing.Entities.Select(e => e.Id).ToList();

    private async Task Square() => await _t.Type("RECTANG", "0,0", "10,10");

    private async Task Plate()
    {
        await _t.Type("RECTANG", "0,0", "20,20");
        await _t.Type("CIRCLE", "10,10", "3");
        await _t.Type("HATCH");
    }

    // Drawing commands ------------------------------------------------------

    [Fact]
    public async Task DrawsClosedLinesFromTypedCoordinatesAndUndoesThemAsOneStep()
    {
        await _t.Type("LINE", "0,0", "@10,0", "@0,10", "@-10,0", "C");
        Assert.Equal(4, _t.All(typeof(LineEntity)).Count);
        Assert.False(_t.Editor.Busy);
        _t.Drawing.Undo();
        Assert.Empty(_t.All());
    }

    [Fact]
    public async Task LeavesNoUndoStepWhenEverySegmentWasTakenBackWithU()
    {
        _t.Drawing.MarkSaved();
        await _t.Type("LINE", "0,0", "10,0", "U", "");
        Assert.Empty(_t.All(typeof(LineEntity)));
        Assert.False(_t.Drawing.CanUndo);
        Assert.False(_t.Drawing.Modified);
        // With an earlier edit unsaved, the drawing stays edited.
        await _t.Type("CIRCLE", "0,0", "5");
        await _t.Type("LINE", "0,0", "10,0", "U", "");
        Assert.Equal("Circle", _t.Drawing.UndoLabel);
        Assert.True(_t.Drawing.Modified);
    }

    [Fact]
    public async Task RecordsNoStepWhenAMoveOrRotationChangesNothing()
    {
        await _t.Type("PLINE", "0,0", "10,0", "10,5", "");
        await _t.Type("CIRCLE", "3,3", "2");
        _t.Drawing.MarkSaved();
        var steps = _t.Drawing.UndoCount;
        var before = _t.All().Select(e => e.Clone()).ToList();
        _t.Editor.SetSelection(before.Select(e => e.Id));
        await _t.Type("MOVE", "5,5", "5,5");
        _t.Editor.SetSelection(before.Select(e => e.Id));
        await _t.Type("ROTATE", "0,0", "0");
        Assert.Equal(steps, _t.Drawing.UndoCount);
        Assert.False(_t.Drawing.Modified);
        var after = _t.All();
        Assert.Equal(before.Count, after.Count);
        for (var i = 0; i < before.Count; i++) Assert.True(before[i].ContentEquals(after[i]));
        _t.Editor.SetSelection(before.Select(e => e.Id));
        await _t.Type("MOVE", "5,5", "6,5");
        Assert.Equal(steps + 1, _t.Drawing.UndoCount);
    }

    [Fact]
    public async Task RecordsNoStepWhenMatchPropertiesChangesNothing()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        await _t.Type("LINE", "0,5", "10,5", "");
        _t.Drawing.Transaction("Color", () =>
        {
            var e = _t.Drawing.Get(_t.All(typeof(LineEntity))[0].Id)!.Clone();
            e.Color = 1;
            _t.Drawing.Replace(e.Id, e);
        });
        var steps = _t.Drawing.UndoCount;
        await _t.Type("MATCHPROP");
        await _t.Pick(5, 0);
        await _t.Pick(5, 5);
        await _t.Pick(5, 5);
        await _t.Type("");
        Assert.Equal(1, _t.All(typeof(LineEntity))[1].Color);
        Assert.Equal(steps + 1, _t.Drawing.UndoCount);
        await _t.Type("MATCHPROP");
        await _t.Pick(5, 0);
        await _t.Pick(5, 5);
        await _t.Type("");
        Assert.Equal(steps + 1, _t.Drawing.UndoCount);
    }

    [Fact]
    public async Task AcceptsAliasesAndPolarInput()
    {
        await _t.Type("L", "5,5", "@10<90", "");
        var l = (LineEntity)_t.All(typeof(LineEntity))[0];
        Close(5, l.X2);
        Close(15, l.Y2);
    }

    [Fact]
    public async Task UndoesTheLastSegmentInsideTheLineCommand()
    {
        await _t.Type("LINE", "0,0", "10,0", "10,10", "U", "");
        Assert.Single(_t.All(typeof(LineEntity)));
    }

    [Fact]
    public async Task DrawsCirclesByRadiusAndByDiameter()
    {
        await _t.Type("CIRCLE", "0,0", "5");
        await _t.Type("C", "20,0", "D", "10");
        var circles = _t.All(typeof(CircleEntity)).Cast<CircleEntity>().ToList();
        Assert.Equal(5, circles[0].R);
        Assert.Equal(5, circles[1].R);
    }

    [Fact]
    public async Task DrawsThreePointCircles()
    {
        await _t.Type("CIRCLE", "3P", "10,0", "0,10", "-10,0");
        Close(10, ((CircleEntity)_t.All(typeof(CircleEntity))[0]).R);
    }

    [Fact]
    public async Task DrawsRectanglesAsClosedPolylines()
    {
        await _t.Type("RECTANG", "0,0", "20,10");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.True(p.Closed);
        Close(200, Measure.AreaOf(p));
    }

    [Fact]
    public async Task DrawsRectanglesFromDimensions()
    {
        await _t.Type("REC", "0,0", "D", "30", "5");
        await _t.Pick(-1, -1);
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Close(150, Measure.AreaOf(p));
        Close(-30, p.Pts.Where((_, i) => i % 3 == 0).Min());
    }

    [Fact]
    public async Task DrawsRegularPolygons()
    {
        await _t.Type("POLYGON", "6", "0,0", "I", "10,0");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(18, p.Pts.Count);
        Close(3 * Math.Sqrt(3) / 2 * 100, Measure.AreaOf(p));
    }

    [Fact]
    public async Task DrawsAPolygonWithATypedRadiusWithItsBottomEdgeHorizontal()
    {
        foreach (var (mode, r) in new[] { ("I", "10"), ("C", "10") })
        {
            await _t.Type("POLYGON", "4", "50,50", mode, r);
            var p = _t.All(typeof(PolylineEntity)).Cast<PolylineEntity>().Last();
            var ys = new List<double>();
            for (var i = 1; i < p.Pts.Count; i += 3) ys.Add(p.Pts[i]);
            var minY = ys.Min();
            // Two vertices on the bottom edge, at the same height.
            Assert.Equal(2, ys.Count(y => Math.Abs(y - minY) < 1e-9));
            // Inscribed: vertices on the circle; circumscribed: edges touch it.
            var radius = double.Parse(r, System.Globalization.CultureInfo.InvariantCulture);
            Close(mode == "I" ? 50 - radius * Math.Sqrt(0.5) : 50 - radius, minY, 5e-10);
        }
        await _t.Type("POLYGON", "5", "0,0", "I", "0");
        Assert.Equal("Radius of circle", _t.Editor.PendingPrompt);
        await _t.Type("-3");
        Assert.Equal("Radius of circle", _t.Editor.PendingPrompt);
        await _t.Type("@0,5");
        Assert.Equal(3, _t.All(typeof(PolylineEntity)).Count);
    }

    [Fact]
    public async Task DrawsThreePointCirclesAndArcsPreciselyFarFromTheOrigin()
    {
        const double X = 512345.678, Y = 4512345.678;
        string P(double dx, double dy) => FormattableString.Invariant($"{X + dx},{Y + dy}");
        await _t.Type("CIRCLE", "3P", P(0, 0), P(1, 1), P(2, 0));
        var c = (CircleEntity)_t.All(typeof(CircleEntity))[0];
        Close(1, c.R, 5e-10);
        Close(1, c.Cx - X, 5e-10);
        await _t.Type("ARC", P(0, 0), P(1, 1), P(2, 0));
        var a = (ArcEntity)_t.All(typeof(ArcEntity))[0];
        Close(1, a.R, 5e-10);
        (double X, double Y) End(double ang) => (a.Cx + a.R * Math.Cos(ang) - X, a.Cy + a.R * Math.Sin(ang) - Y);
        var ends = new[] { End(a.Start), End(a.End) }.OrderBy(q => q.X).ToArray();
        Close(0, ends[0].X, 5e-9);
        Close(2, ends[1].X, 5e-9);
        Close(0, ends[0].Y, 5e-9);
    }

    [Fact]
    public async Task DrawsThreePointArcs()
    {
        await _t.Type("ARC", "10,0", "0,10", "-10,0");
        var a = (ArcEntity)_t.All(typeof(ArcEntity))[0];
        Close(10, a.R);
        Close(0, a.Start);
        Close(Math.PI, a.End);
    }

    [Fact]
    public async Task DrawsPolylinesWithArcSegments()
    {
        await _t.Type("PLINE", "0,0", "10,0", "A", "10,10", "");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(9, p.Pts.Count);
        Close(1, p.Pts[5]);
    }

    [Fact]
    public async Task DrawsSplinesThroughFitPoints()
    {
        await _t.Type("SPLINE", "0,0", "10,10", "20,0", "");
        var s = (SplineEntity)_t.All(typeof(SplineEntity))[0];
        Assert.Equal(new List<double> { 0, 0, 10, 10, 20, 0 }, s.Fit);
    }

    [Fact]
    public async Task PlacesSingleLineText()
    {
        await _t.Type("TEXT", "0,0", "5", "0");
        await _t.Flush();
        var txt = (TextEntity)_t.All(typeof(TextEntity))[0];
        Assert.Equal("Note", txt.Value);
        Assert.Equal(5, txt.H);
    }

    [Fact]
    public async Task GivesNewTextTheWidthFactorAndObliquingOfItsStyle()
    {
        _t.Drawing.Transaction("Style", () =>
        {
            _t.Drawing.SetTable(TableKind.TextStyles, "Narrow",
                new TextStyle { Name = "Narrow", Font = "sans", Height = 0, WidthFactor = 0.7, Oblique = 0.2 });
            _t.Drawing.UpdateHeader(h => h.TextStyle = "Narrow");
        });
        await _t.Type("TEXT", "0,0", "5", "0");
        await _t.Flush();
        var txt = (TextEntity)_t.All(typeof(TextEntity))[0];
        Assert.Equal("Narrow", txt.Style);
        Assert.Equal(0.7, txt.WidthFactor);
        Assert.Equal(0.2, txt.Oblique);
    }

    // Editing commands ------------------------------------------------------

    [Fact]
    public async Task MovesTheCurrentSelection()
    {
        await Square();
        _t.Editor.SetSelection([_t.All()[0].Id]);
        await _t.Type("MOVE", "0,0", "100,50");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.Equal(100, p.Pts[0]);
        Assert.Equal(50, p.Pts[1]);
        Assert.Empty(_t.Editor.Selection);
    }

    [Fact]
    public async Task SelectsObjectsWhenAskedAndCopiesThemRepeatedly()
    {
        await Square();
        await _t.Type("COPY");
        await _t.Pick(5, 0);
        await _t.Type("", "0,0", "20,0", "40,0", "");
        Assert.Equal(3, _t.All(typeof(PolylineEntity)).Count);
    }

    [Fact]
    public async Task RotatesScalesAndMirrors()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        var id = _t.All()[0].Id;
        _t.Editor.SetSelection([id]);
        await _t.Type("ROTATE", "0,0", "90");
        Close(10, ((LineEntity)_t.Drawing.Get(id)!).Y2);
        _t.Editor.SetSelection([id]);
        await _t.Type("SCALE", "0,0", "2");
        Close(20, ((LineEntity)_t.Drawing.Get(id)!).Y2);
        _t.Editor.SetSelection([id]);
        await _t.Type("MIRROR", "-5,0", "-5,10", "N");
        var lines = _t.All(typeof(LineEntity)).Cast<LineEntity>().ToList();
        Assert.Equal(2, lines.Count);
        Close(-10, lines[1].X1);
    }

    [Fact]
    public async Task ErasesEverythingWithTheAllSelectionOption()
    {
        await Square();
        await _t.Type("LINE", "0,0", "5,5", "");
        await _t.Type("ERASE", "ALL", "");
        Assert.Empty(_t.All());
    }

    [Fact]
    public async Task OffsetsALineToThePickedSide()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        await _t.Type("OFFSET", "3");
        await _t.Pick(5, 0);
        await _t.Pick(5, 10);
        await _t.Type("");
        var lines = _t.All(typeof(LineEntity)).Cast<LineEntity>().ToList();
        Assert.Equal(2, lines.Count);
        Close(3, lines[1].Y1);
    }

    [Fact]
    public async Task TrimsALineBetweenTwoCuttingEdges()
    {
        await _t.Type("LINE", "0,0", "30,0", "");
        await _t.Type("LINE", "10,-5", "10,5", "");
        await _t.Type("LINE", "20,-5", "20,5", "");
        await _t.Type("TRIM");
        await _t.Pick(15, 0);
        await _t.Type("");
        var horiz = _t.All(typeof(LineEntity)).Cast<LineEntity>()
            .Where(l => Math.Abs(l.Y1) < 1e-9 && Math.Abs(l.Y2) < 1e-9).ToList();
        Assert.Equal(2, horiz.Count);
        var xs = horiz.SelectMany(l => new[] { l.X1, l.X2 }).OrderBy(v => v).ToList();
        Close(10, xs[1]);
        Close(20, xs[2]);
    }

    [Fact]
    public async Task FilletsTwoLinesWithARadius()
    {
        await _t.Type("LINE", "0,0", "20,0", "");
        await _t.Type("LINE", "0,0", "0,20", "");
        await _t.Type("FILLET", "R", "4");
        await _t.Pick(10, 0);
        await _t.Pick(0, 10);
        var arc = (ArcEntity)_t.All(typeof(ArcEntity))[0];
        Close(4, arc.R);
        Close(4, arc.Cx);
        Close(4, arc.Cy);
    }

    [Fact]
    public async Task CreatesRectangularArrays()
    {
        await _t.Type("CIRCLE", "0,0", "1");
        _t.Editor.SetSelection([_t.All()[0].Id]);
        await _t.Type("ARRAYRECT", "3", "2", "5", "5");
        Assert.Equal(6, _t.All(typeof(CircleEntity)).Count);
    }

    [Fact]
    public async Task JoinsTouchingLinesIntoOne()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        await _t.Type("LINE", "10,0", "20,0", "");
        _t.Editor.SetSelection(_t.All().Select(e => e.Id));
        await _t.Type("JOIN");
        var lines = _t.All(typeof(LineEntity)).Cast<LineEntity>().ToList();
        Assert.Single(lines);
        Close(20, Math.Abs(lines[0].X2 - lines[0].X1));
    }

    [Fact]
    public async Task ExplodesPolylinesIntoLines()
    {
        await Square();
        _t.Editor.SetSelection([_t.All()[0].Id]);
        await _t.Type("EXPLODE");
        Assert.Equal(4, _t.All(typeof(LineEntity)).Count);
        Assert.Empty(_t.All(typeof(PolylineEntity)));
    }

    [Fact]
    public async Task CreatesABlockFromObjectsAndInsertsItAgain()
    {
        await Square();
        _t.Editor.SetSelection([_t.All()[0].Id]);
        await _t.Type("BLOCK", "Box", "0,0");
        Assert.Single(_t.Drawing.Blocks["Box"].Entities);
        Assert.Single(_t.All(typeof(InsertEntity)));
        await _t.Type("INSERT", "Box", "50,50");
        Assert.Equal(2, _t.All(typeof(InsertEntity)).Count);
    }

    [Fact]
    public async Task TreatsBlockNamesThatDifferOnlyInLetterCaseAsOneName()
    {
        await Square();
        _t.Editor.SetSelection([_t.All()[0].Id]);
        await _t.Type("BLOCK", "Box", "0,0");
        await _t.Type("CIRCLE", "50,0", "3");
        _t.Editor.SetSelection([_t.All(typeof(CircleEntity))[0].Id]);
        // DWG and DXF would merge BOX into Box, so it redefines Box instead.
        await _t.Type("BLOCK", "BOX", "Y", "50,0");
        Assert.Equal(new[] { "Box" }, _t.Drawing.Blocks.Keys.ToArray());
        Assert.IsType<CircleEntity>(_t.Drawing.Blocks["Box"].Entities[0]);
        await _t.Type("INSERT", "box", "80,80");
        var names = _t.All(typeof(InsertEntity)).Cast<InsertEntity>().Select(e => e.Name).ToList();
        Assert.Equal(new[] { "Box", "Box", "Box" }, names);
    }

    [Fact]
    public async Task PlacesLinearDimensionsHorizontallyOrVerticallyFromTheCursor()
    {
        await _t.Type("DIMLINEAR", "0,0", "30,10", "15,-10");
        await _t.Type("DIMLINEAR", "0,0", "30,10", "40,5");
        var dims = _t.All(typeof(DimensionEntity)).Cast<DimensionEntity>().ToList();
        Assert.Equal(0, dims[0].Rot);
        Close(Math.PI / 2, dims[1].Rot);
    }

    [Fact]
    public async Task DimensionsASelectedCircleAcrossTheDiameterInTheChosenDirection()
    {
        await _t.Type("CIRCLE", "0,0", "10");
        async Task<DimensionEntity> Dim(params string[] after)
        {
            await _t.Type("DIMLINEAR", "");
            await _t.Pick(10, 0);
            await _t.Type(after);
            return _t.All(typeof(DimensionEntity)).Cast<DimensionEntity>().Last();
        }
        var v = await Dim("V", "30,0");
        var vals = new[] { v.X1, v.Y1, v.X2, v.Y2 }.Select(n => Math.Round(n * 1e9) / 1e9).ToArray();
        Assert.Equal(new double[] { 0, -10, 0, 10 }, vals);
        Close(Math.PI / 2, v.Rot);
        // Beside the circle without an option: vertical; above it: horizontal.
        var side = await Dim("30,2");
        Close(Math.PI / 2, side.Rot);
        Close(20, Math.Sqrt((side.X2 - side.X1) * (side.X2 - side.X1) + (side.Y2 - side.Y1) * (side.Y2 - side.Y1)));
        var top = await Dim("2,30");
        Assert.Equal(0, top.Rot);
        Assert.Equal(new[] { -10.0, 10.0 }, new[] { top.X1, top.X2 });
    }

    [Fact]
    public async Task DimensionsTheAngleBetweenTwoLinesInTheQuadrantOfTheLocation()
    {
        await _t.Type("LINE", "0,0", "20,0", "");
        await _t.Type("LINE", "-10,-10", "10,10", "");
        async Task<double> Angle(string at)
        {
            await _t.Type("DIMANGULAR");
            await _t.Pick(15, 0);
            await _t.Pick(5, 5);
            await _t.Type(at);
            return Dims.MeasureDimension((DimensionEntity)_t.All(typeof(DimensionEntity)).Last()) * 180 / Math.PI;
        }
        Close(45, await Angle("10,3"));
        Close(135, await Angle("0,10"));
        Close(45, await Angle("-10,-3"));
        Close(135, await Angle("3,-10"));
    }

    [Fact]
    public async Task AsksAgainWhenTheFirstLineIsPickedAsTheSecond()
    {
        await _t.Type("LINE", "0,0", "20,0", "");
        await _t.Type("LINE", "-10,-10", "10,10", "");
        await _t.Type("DIMANGULAR");
        await _t.Pick(15, 0);
        await _t.Pick(10, 0);
        Assert.DoesNotContain(_t.Logs, l => l.Text.Contains("parallel"));
        Assert.Equal(("error", "That line is already picked. Select a different line."), _t.Logs[^1]);
        await _t.Pick(5, 5);
        await _t.Type("10,3");
        Close(45, Dims.MeasureDimension((DimensionEntity)_t.All(typeof(DimensionEntity))[0]) * 180 / Math.PI);
    }

    [Fact]
    public async Task DimensionsTheRadiusOfAPolylineArcSegment()
    {
        await _t.Type("PLINE", "0,0", "10,0", "A", "10,10", "");
        await _t.Type("DIMRADIUS");
        await _t.Pick(15, 5);
        await _t.Type("20,5");
        var d = (DimensionEntity)_t.All(typeof(DimensionEntity))[0];
        Assert.Equal("radius", d.DimType);
        Close(10, d.X1);
        Close(5, d.Y1);
        Close(5, Math.Sqrt((d.X2 - d.X1) * (d.X2 - d.X1) + (d.Y2 - d.Y1) * (d.Y2 - d.Y1)));
    }

    // Hatch picks -----------------------------------------------------------

    [Fact]
    public async Task IgnoresASecondPickInAnAreaAlreadyPicked()
    {
        await Plate();
        await _t.Pick(2, 2);
        await _t.Pick(3, 3);
        await _t.Type("");
        var h = (HatchEntity)_t.All(typeof(HatchEntity))[0];
        Assert.Equal(2, h.Loops.Count);
        Assert.True(Filled(h, 2, 2));
        Assert.False(Filled(h, 10, 10));
    }

    [Fact]
    public async Task MergesAnIslandPickedAfterTheAreaAroundIt()
    {
        await Plate();
        await _t.Pick(2, 2);
        await _t.Pick(10, 10);
        await _t.Type("");
        var h = (HatchEntity)_t.All(typeof(HatchEntity))[0];
        Assert.Single(h.Loops);
        Assert.True(Filled(h, 2, 2));
        Assert.True(Filled(h, 10, 10));
    }

    [Fact]
    public async Task FindsABoundaryWhoseLinesAndArcsEndOnACircleFromOutside()
    {
        // The ends lie exactly on the curve, outside the chords it is drawn with.
        var found = 0;
        var angles = new[] { 0.11, 0.37, 0.52, 0.83, 1.02, 1.21, 1.4 };
        foreach (var a in angles)
        {
            _t.Drawing.Transaction("Clear", () =>
            {
                foreach (var e in _t.All()) _t.Drawing.Remove(e.Id);
            });
            _t.Add(new CircleEntity { Cx = 0, Cy = 0, R = 5 });
            _t.Add(new LineEntity { X1 = 20, Y1 = 0, X2 = 5 * Math.Cos(a), Y2 = 5 * Math.Sin(a) });
            // the other side is an arc from (20, 0) that ends on the circle
            var qx = 5 * Math.Cos(-a * 0.9);
            var qy = 5 * Math.Sin(-a * 0.9);
            var l = Math.Sqrt((20 - qx) * (20 - qx) + qy * qy);
            var cx = (20 + qx) / 2 + qy / l * 30;
            var cy = qy / 2 + (20 - qx) / l * 30;
            var a0 = Math.Atan2(-cy, 20 - cx);
            var a1 = Math.Atan2(qy - cy, qx - cx);
            _t.Add(new ArcEntity
            {
                Cx = cx,
                Cy = cy,
                R = Math.Sqrt((qx - cx) * (qx - cx) + (qy - cy) * (qy - cy)),
                Start = Math.Min(a0, a1),
                End = Math.Max(a0, a1),
            });
            await _t.Type("HATCH");
            await _t.Pick(8, 0);
            await _t.Type("");
            var h = _t.All(typeof(HatchEntity)).Cast<HatchEntity>().FirstOrDefault();
            if (h != null && Filled(h, 8, 0) && !Filled(h, 0, 0) && !Filled(h, 21, 0)) found++;
        }
        Assert.Equal(angles.Length, found);
    }

    [Fact]
    public async Task DoesNotCloseARealGapBetweenALineAndACurve()
    {
        _t.Add(new CircleEntity { Cx = 0, Cy = 0, R = 5 });
        _t.Add(new LineEntity { X1 = 20, Y1 = 0, X2 = 5.02 * Math.Cos(0.37), Y2 = 5.02 * Math.Sin(0.37) });
        _t.Add(new LineEntity { X1 = 20, Y1 = 0, X2 = 5 * Math.Cos(-0.33), Y2 = 5 * Math.Sin(-0.33) });
        await _t.Type("HATCH");
        await _t.Pick(8, 0);
        await _t.Type("");
        Assert.Empty(_t.All(typeof(HatchEntity)));
    }

    [Fact]
    public async Task FindsBoundariesInBlockReferencesAndConstructionLines()
    {
        await _t.Type("RECTANG", "0,0", "20,20");
        _t.Editor.SetSelection([_t.All()[0].Id]);
        await _t.Type("BLOCK", "Box", "0,0");
        var ins = (InsertEntity)_t.All(typeof(InsertEntity))[0];
        _t.Drawing.Transaction("Turn", () =>
        {
            var c = (InsertEntity)_t.Drawing.Get(ins.Id)!.Clone();
            c.X = 100;
            c.Rot = Math.PI / 2;
            c.Sx = 2;
            c.Sy = 2;
            _t.Drawing.Replace(ins.Id, c);
        });
        await _t.Type("HATCH");
        await _t.Pick(90, 10);
        await _t.Type("");
        Close(1600, Measure.AreaOf(_t.All(typeof(HatchEntity))[0]));
        await _t.Type("XLINE", "0,-50", "10,-50", "");
        await _t.Type("LINE", "0,-60", "0,-40", "");
        await _t.Type("LINE", "30,-60", "30,-40", "");
        await _t.Type("RAY", "0,-45", "10,-45", "");
        await _t.Type("HATCH");
        await _t.Pick(10, -47);
        await _t.Type("");
        Close(150, Measure.AreaOf(_t.All(typeof(HatchEntity))[1]));
    }

    [Fact]
    public async Task KeepsThePatternWhenTheTypedNameIsUnknown()
    {
        await Plate();
        await _t.Type("T", "cross", "2", "0", "T", "nosuch", "", "");
        Assert.Equal("CROSS", _t.Editor.CmdState.Hatch!.Pattern);
        Assert.Equal(2, _t.Editor.CmdState.Hatch!.Scale);
        Assert.Contains(_t.Logs, l => l.Kind == "error" && l.Text.Contains("nosuch"));
    }

    [Fact]
    public async Task ShowsSettingsTypedAtTheCommandLineInTheHatchCreationTab()
    {
        await Plate();
        await _t.Type("T", "cross", "2", "30");
        var shown = _t.Ui.HatchPanels[^1];
        Assert.NotNull(shown);
        Assert.Equal("CROSS", shown!.Value.Pattern);
        Assert.Equal(2, shown!.Value.Scale);
        Close(Math.PI / 6, shown!.Value.Angle, 5e-13);
        await _t.Type("");
        Assert.Null(_t.Ui.HatchPanels[^1]);
    }

    [Fact]
    public async Task UndoesAWholePickIslandsIncluded()
    {
        await Plate();
        await _t.Pick(10, 10);
        await _t.Pick(2, 2);
        await _t.Type("U", "");
        var h = (HatchEntity)_t.All(typeof(HatchEntity))[0];
        Assert.Single(h.Loops);
        Assert.True(Filled(h, 10, 10));
        Assert.False(Filled(h, 2, 2));
    }

    // Draw order --------------------------------------------------------------

    [Fact]
    public async Task MarksReorderedObjectsAsOneGroupAndUndoTakesItBack()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        await _t.Type("LINE", "0,5", "10,5", "");
        var lines = _t.All(typeof(LineEntity)).Cast<LineEntity>().ToList();
        var a = lines[0];
        var b = lines[1];
        _t.Editor.SetSelection([a.Id]);
        await _t.Type("DRAWORDER", "F");
        Assert.Equal(new[] { b.Id, a.Id }, Ids());
        Assert.True(_t.Drawing.Get(a.Id)!.OrderGroup > 0);
        Assert.Null(_t.Drawing.Get(b.Id)!.OrderGroup);
        _t.Drawing.Undo();
        Assert.Equal(new[] { a.Id, b.Id }, Ids());
        Assert.Null(_t.Drawing.Get(a.Id)!.OrderGroup);
    }

    [Fact]
    public async Task LeavesANewHatchLastWhileTheDrawingHasNoDrawOrderSet()
    {
        await _t.Type("RECTANG", "0,0", "20,20");
        await _t.Type("HATCH");
        await _t.Pick(5, 5);
        await _t.Type("");
        Assert.IsType<HatchEntity>(_t.Drawing.Get(Ids()[^1]));
    }

    [Fact]
    public async Task PutsANewHatchBehindItsBoundaryWhenALaterBandWouldLiftItOver()
    {
        await _t.Type("RECTANG", "0,0", "20,20");
        await _t.Type("LINE", "50,0", "60,0", "");
        await _t.Type("RECTANG", "100,0", "120,20");
        var rects = _t.All(typeof(PolylineEntity)).Cast<PolylineEntity>().ToList();
        var rect = rects[0];
        var rect2 = rects[1];
        var line = (LineEntity)_t.All(typeof(LineEntity))[0];
        _t.Editor.SetSelection([line.Id]);
        await _t.Type("DRAWORDER", "F");
        await _t.Type("HATCH");
        await _t.Pick(5, 5);
        await _t.Type("");
        var h = (HatchEntity)_t.All(typeof(HatchEntity))[0];
        Assert.Equal(new[] { h.Id, rect.Id, rect2.Id, line.Id }, Ids());
        // Select objects mode, and one undo takes back hatch and move together.
        await _t.Type("HATCH", "S");
        await _t.Pick(100, 10);
        await _t.Type("");
        var h2 = (HatchEntity)_t.All(typeof(HatchEntity))[1];
        Assert.Equal(new[] { h.Id, rect.Id, h2.Id, rect2.Id, line.Id }, Ids());
        _t.Drawing.Undo();
        Assert.Equal(new[] { h.Id, rect.Id, rect2.Id, line.Id }, Ids());
    }

    // Command flow ------------------------------------------------------------

    [Fact]
    public async Task RepeatsTheLastCommandOnAnEmptyEnter()
    {
        await _t.Type("CIRCLE", "0,0", "1");
        await _t.Type("", "5,5", "2");
        Assert.Equal(2, _t.All(typeof(CircleEntity)).Count);
    }

    [Fact]
    public async Task CancelsARunningCommandAndKeepsWhatWasAlreadyDrawn()
    {
        await _t.Type("LINE", "0,0", "10,0", "10,10");
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.False(_t.Editor.Busy);
        Assert.Equal(2, _t.All(typeof(LineEntity)).Count);
    }

    [Fact]
    public async Task ReportsUnknownCommandsAndInvalidInput()
    {
        await _t.Type("NOTACOMMAND");
        Assert.Contains(_t.Logs, l => l.Kind == "error");
        await _t.Type("LINE", "x,y");
        Assert.True(_t.Editor.Busy);
        Assert.Equal("error", _t.Logs[^1].Kind);
        _t.Editor.Cancel();
    }

    [Fact]
    public async Task TakesTypedSnapOverridesForTheNextPointOnly()
    {
        await _t.Type("LINE", "0,0", "END");
        Assert.True(_t.Editor.Busy);
        Assert.Equal("end", _t.Editor.SnapOverride);
        await _t.Type("5,5");
        Assert.Null(_t.Editor.SnapOverride);
        Assert.Single(_t.All(typeof(LineEntity)));
        _t.Editor.Cancel();
    }

    [Fact]
    public async Task RunsAZoomInTheMiddleOfACommandWithoutCancellingIt()
    {
        await _t.Type("LINE", "0,0");
        await _t.Editor.RunAsync("ZOOM", new CmdMisc.ZoomArgs { Mode = "in" });
        await _t.Type("10,0", "");
        Assert.Single(_t.All(typeof(LineEntity)));
        Assert.False(_t.Editor.Busy);
    }

    [Fact]
    public async Task LetsAWindowZoomAskItsOwnQuestionsMidCommand()
    {
        await _t.Type("LINE", "0,0");
        var z = _t.Editor.RunAsync("ZOOM", new CmdMisc.ZoomArgs { Mode = "window" });
        await _t.Flush();
        await _t.Type("-10,-10", "10,10");
        await z;
        await _t.Type("5,0", "");
        Assert.Single(_t.All(typeof(LineEntity)));
        Assert.Null(_t.Editor.Window);
    }

    [Fact]
    public async Task ClearsThePreviousCommandStateWhenAnotherCommandStarts()
    {
        await _t.Type("LINE", "0,0");
        var running = _t.Editor.RunAsync("CIRCLE");
        await _t.WaitActive("CIRCLE");
        Assert.Equal(0, _t.Renderer.Previews[^1]);
        Assert.Equal("CIRCLE", _t.Editor.Active!.Def.Name);
        _t.Editor.Cancel();
        await running;
    }

    [Fact]
    public async Task KeepsTrimUndoInsideTheCommand()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        await _t.Type("TRIM", "U", "");
        Assert.Single(_t.All(typeof(LineEntity)));
    }

    [Fact]
    public async Task GivesDigitOptionsTheirOwnKeys()
    {
        await _t.Type("CIRCLE", "2P", "0,0", "10,0");
        Close(5, ((CircleEntity)_t.All(typeof(CircleEntity))[0]).R);
    }

    [Fact]
    public async Task DrawsRevisionCloudScallopsOutward()
    {
        await _t.Type("REVCLOUD", "5", "0,0", "20,20");
        var p = (PolylineEntity)_t.All(typeof(PolylineEntity))[0];
        Assert.True(p.Pts.Where((_, i) => i % 3 == 2).All(b => b > 0));
    }

    [Fact]
    public async Task PicksALineDrawnOverASolidFill()
    {
        _t.Drawing.Transaction("Add", () => _t.Drawing.Add(new HatchEntity
        {
            Loops = [new List<double> { 0, 0, 0, 20, 0, 0, 20, 20, 0, 0, 20, 0 }],
            Pattern = "SOLID",
            Scale = 1,
            Angle = 0,
        }));
        await _t.Type("LINE", "0,10", "20,10", "");
        var line = (LineEntity)_t.All(typeof(LineEntity))[0];
        Assert.Equal(line.Id, _t.Editor.PickAt(10, 10.1)!.Id);
        Assert.IsType<HatchEntity>(_t.Drawing.Get(_t.Editor.PickAt(5, 5)!.Id));
    }

    [Fact]
    public async Task DoesNotEditObjectsOnLockedLayers()
    {
        await _t.Type("CIRCLE", "0,0", "5");
        var id = _t.All()[0].Id;
        _t.SetLayer("0", l => l.Locked = true);
        await _t.Type("ERASE", "ALL", "");
        Assert.NotNull(_t.Drawing.Get(id));
    }

    // Transparent commands ----------------------------------------------------

    [Fact]
    public async Task ResumesTheOuterCommandWhenAPanIsCancelled()
    {
        await _t.Type("LINE", "0,0", "10,0");
        _ = _t.Editor.RunAsync("PAN");
        await _t.Flush();
        Assert.Matches("(?i)pan", _t.Editor.PendingPrompt ?? "");
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.Equal("LINE", _t.Editor.Active!.Def.Name);
        await _t.Type("10,10", "");
        Assert.Equal(2, _t.All(typeof(LineEntity)).Count);
        Assert.Equal(1, _t.Drawing.UndoCount);
    }

    [Fact]
    public async Task KeepsATypedSnapOverrideAndAngleLockAcrossZoomAndPan()
    {
        await _t.Type("LINE", "0,0", "END", "<90");
        await _t.Type("'Z", "W", "0,0", "10,10");
        Assert.Equal("LINE", _t.Editor.Active!.Def.Name);
        Assert.Equal("end", _t.Editor.SnapOverride);
        Close(Math.PI / 2, _t.Editor.AngleLock!.Value);
        _ = _t.Editor.RunAsync("PAN");
        await _t.Flush();
        Assert.Null(_t.Editor.SnapOverride);
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.Equal("end", _t.Editor.SnapOverride);
        Close(Math.PI / 2, _t.Editor.AngleLock!.Value);
        await _t.Type("5");
        var l = (LineEntity)_t.All(typeof(LineEntity))[0];
        Close(0, l.X2);
        Close(5, l.Y2);
    }

    [Fact]
    public async Task EndsTheOuterCommandWhenAnotherCommandStartsDuringAPan()
    {
        await _t.Type("LINE", "0,0", "10,0", "10,10");
        _ = _t.Editor.RunAsync("PAN");
        await _t.Flush();
        var circle = _t.Editor.RunAsync("CIRCLE");
        await _t.WaitActive("CIRCLE");
        Assert.Equal("CIRCLE", _t.Editor.Active!.Def.Name);
        Assert.Equal(1, _t.Drawing.UndoCount);
        await _t.Type("0,0", "5");
        await circle;
        Assert.Single(_t.All(typeof(CircleEntity)));
        Assert.False(_t.Editor.Busy);
    }

    [Fact]
    public async Task StopsEveryCommandLevelOnDetach()
    {
        _ = _t.Editor.RunAsync("LINE");
        await _t.Flush();
        await _t.Type("0,0", "10,0");
        _ = _t.Editor.RunAsync("PAN");
        await _t.Flush();
        _t.Editor.Detach();
        await _t.Flush();
        Assert.Null(_t.Editor.Active);
        Assert.Null(_t.Editor.PendingKind);
        Assert.Null(_t.Ui.CommandChanges[^1]);
    }

    [Fact]
    public async Task ReportsCommandsThatNeedADrawingWhenNoneIsOpen()
    {
        _t.Editor.Detach();
        await _t.Editor.RunAsync("PURGE");
        Assert.Matches("open or create a drawing", _t.Logs[^1].Text);
    }
}
