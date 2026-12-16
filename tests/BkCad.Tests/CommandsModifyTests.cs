// Ported from reference/everything/src/cad/tests/commands-modify.test.js.
// Editing command regression tests (lengthen, fillet/chamfer, stretch, join,
// explode, extend, arrays, layers, undo grouping, ...), driven headlessly
// through the editor's command line and pick requests.

using System.Globalization;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Geometry;

namespace BkCad.Tests;

public class CommandsModifyTests
{
    private readonly EditorHarness _t = new();

    private static void Close(double a, double b, double eps = 0.005) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private void ErrorCount(int n) => Assert.Equal(n, _t.Logs.Count(l => l.Kind == "error"));

    private static string Strokes(IEnumerable<double[]> list) =>
        string.Join("|", list
            .Select(s => string.Join(",", s.Select(v => v.ToString("F6", CultureInfo.InvariantCulture))))
            .OrderBy(s => s, StringComparer.Ordinal));

    [Fact]
    public async Task LengthenRefusesAZeroLengthLineInsteadOfWritingNaNCoordinates()
    {
        _t.Add(new LineEntity { X1 = 5, Y1 = 5, X2 = 5, Y2 = 5 });
        await _t.Type("LENGTHEN", "D", "1");
        _t.Editor.ResolveEntity(1, 5, 5);
        await _t.Flush();
        await _t.Type("");
        var e = (LineEntity)_t.Drawing.Get(1)!;
        Assert.Equal((5.0, 5.0, 5.0, 5.0), (e.X1, e.Y1, e.X2, e.Y2));
        Assert.Contains(_t.Logs, l => l.Kind == "error");
    }

    [Fact]
    public async Task RejectsNegativeChamferDistancesAndFilletRadii()
    {
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 20, Y2 = 0 });
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 0, Y2 = 20 });
        await _t.Type("CHAMFER", "D", "-3");
        Assert.Null(_t.Editor.CmdState.ChamferD);
        await _t.Type("D", "2", "-3");
        Assert.Null(_t.Editor.CmdState.ChamferD);
        _t.Editor.Cancel();
        await _t.Flush();
        await _t.Type("FILLET", "R", "-2");
        Assert.Null(_t.Editor.CmdState.FilletR);
        ErrorCount(3);
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.Equal(2, _t.All().Count);
    }

    [Fact]
    public async Task JoinDoesNotBridgeVisibleGapsFarFromTheOrigin()
    {
        _t.Add(new LineEntity { X1 = 4e6, Y1 = 5e5, X2 = 4e6 + 10, Y2 = 5e5 });
        _t.Add(new LineEntity { X1 = 4e6 + 10.5, Y1 = 5e5, X2 = 4e6 + 20, Y2 = 5e5 });
        _t.Editor.SetSelection([1, 2]);
        await _t.Type("JOIN");
        Assert.Equal(2, _t.All(typeof(LineEntity)).Count);
    }

    [Fact]
    public async Task JoinJoinsTouchingLinesFarFromTheOrigin()
    {
        _t.Add(new LineEntity { X1 = 4e6, Y1 = 5e5, X2 = 4e6 + 10, Y2 = 5e5 });
        _t.Add(new LineEntity { X1 = 4e6 + 10, Y1 = 5e5, X2 = 4e6 + 10, Y2 = 5e5 + 10 });
        _t.Editor.SetSelection([1, 2]);
        await _t.Type("JOIN");
        Assert.Single(_t.All(typeof(PolylineEntity)));
    }

    [Fact]
    public async Task WholePolylineFilletAndChamferSaySoWhenNoCornerCanTakeIt()
    {
        _t.Add(new PolylineEntity { Pts = [0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0], Closed = true, Width = 0 });
        var before = _t.All()[0];
        var steps = _t.Drawing.UndoCount;
        await _t.Type("FILLET", "R", "50", "P");
        await _t.Pick(5, 0);
        Assert.Same(before, _t.All()[0]);
        ErrorCount(1);
        Assert.Contains("too large", _t.Logs[^1].Text, StringComparison.OrdinalIgnoreCase);
        await _t.Type("CHAMFER", "D", "30", "30", "P");
        await _t.Pick(5, 0);
        Assert.Same(before, _t.All()[0]);
        ErrorCount(2);
        Assert.Equal(steps, _t.Drawing.UndoCount);
        // One that fits is applied without a message.
        await _t.Type("FILLET", "R", "2", "P");
        await _t.Pick(5, 0);
        Assert.Equal(24, ((PolylineEntity)_t.All()[0]).Pts.Count);
        ErrorCount(2);
    }

    [Fact]
    public async Task StretchMovesTheVertexOfAnAngularDimensionWithItsRays()
    {
        _t.Add(new DimensionEntity
        {
            DimType = "angular", X1 = 10, Y1 = 0, X2 = 0, Y2 = 10, X3 = 0, Y3 = 0, X4 = 0, Y4 = 0,
            Lx = 5, Ly = 5, Style = "Standard", Text = "",
        });
        await _t.Type("STRETCH", "-1,-1", "11,11", "0,0", "100,0");
        var d = (DimensionEntity)_t.Drawing.Get(1)!;
        Assert.Equal(110.0, d.X1);
        Assert.Equal(0.0, d.Y1);
        Assert.Equal(100.0, d.X2);
        Assert.Equal(10.0, d.Y2);
        Assert.Equal(100.0, d.X3);
        Assert.Equal(0.0, d.Y3);
        Assert.Equal(105.0, d.Lx);
        Assert.Equal(5.0, d.Ly);
    }

    [Fact]
    public async Task StretchMovesOnlyTheAngularVertexWhenOnlyItIsInside()
    {
        _t.Add(new DimensionEntity
        {
            DimType = "angular", X1 = 10, Y1 = 0, X2 = 0, Y2 = 10, X3 = 0, Y3 = 0, X4 = 0, Y4 = 0,
            Lx = 5, Ly = 5, Style = "Standard", Text = "",
        });
        await _t.Type("STRETCH", "-1,-1", "6,6", "0,0", "-2,-2");
        var d = (DimensionEntity)_t.Drawing.Get(1)!;
        Assert.Equal(10.0, d.X1);
        Assert.Equal(0.0, d.Y1);
        Assert.Equal(0.0, d.X2);
        Assert.Equal(10.0, d.Y2);
        Assert.Equal(-2.0, d.X3);
        Assert.Equal(-2.0, d.Y3);
        Assert.Equal(5.0, d.Lx);
    }

    [Fact]
    public async Task StretchMovesTheArcEndInsideKeepingItsHeightOverTheChord()
    {
        // Quarter arc from (5, 0) to (0, 5) with a line continuing from its start.
        _t.Add(new ArcEntity { Cx = 0, Cy = 0, R = 5, Start = 0, End = Math.PI / 2 });
        _t.Add(new LineEntity { X1 = 5, Y1 = 0, X2 = 5, Y2 = -10 });
        await _t.Type("STRETCH", "4,-1", "6,1", "5,0", "7,1");
        var a = (ArcEntity)_t.All(typeof(ArcEntity))[0];
        var line = (LineEntity)_t.All(typeof(LineEntity))[0];
        // Still joined to the line, which stretched with it; the other end stayed.
        Assert.Equal((7.0, 1.0), (line.X1, line.Y1));
        double AtX(double ang) => a.Cx + a.R * Math.Cos(ang);
        double AtY(double ang) => a.Cy + a.R * Math.Sin(ang);
        Close(AtX(a.Start), 7);
        Close(AtY(a.Start), 1);
        Close(AtX(a.End), 0);
        Close(AtY(a.End), 5);
        // Same height over the new chord, bulging to the same side.
        var sweep = a.End - a.Start;
        Assert.True(sweep > 0);
        Assert.True(sweep < Math.PI);
        Close(a.R * (1 - Math.Cos(sweep / 2)), 5 * (1 - Math.Cos(Math.PI / 4)));
        // The end point alone, on an arc of more than half a turn.
        _t.Drawing.Transaction("Clear", () =>
        {
            foreach (var e in _t.All()) _t.Drawing.Remove(e.Id);
        });
        _t.Add(new ArcEntity { Cx = 0, Cy = 0, R = 5, Start = 0, End = 3 * Math.PI / 2 });
        await _t.Type("STRETCH", "-1,-6", "1,-4", "0,-5", "0,-7");
        var b = (ArcEntity)_t.All(typeof(ArcEntity))[0];
        Close(b.Cx + b.R * Math.Cos(b.Start), 5);
        Close(b.Cy + b.R * Math.Sin(b.Start), 0);
        Close(b.Cx + b.R * Math.Cos(b.End), 0);
        Close(b.Cy + b.R * Math.Sin(b.End), -7);
        var sw = (b.End - b.Start) % (2 * Math.PI);
        if (sw < 0) sw += 2 * Math.PI;
        Assert.True(sw > Math.PI);
        Close(b.R * (1 - Math.Cos(sw / 2)), 5 * (1 - Math.Cos(3 * Math.PI / 4)));
        // With neither end inside it stays as it is.
        var before = _t.All(typeof(ArcEntity))[0];
        await _t.Type("STRETCH", "-6,2", "-4,4", "0,0", "3,3");
        Assert.Same(before, _t.All(typeof(ArcEntity))[0]);
    }

    [Fact]
    public async Task StretchMovesAWholeLinearDimensionAwayFromTheOriginWhenAllInside()
    {
        await _t.Type("DIMLINEAR", "100,100", "120,100", "110,110");
        await _t.Type("STRETCH", "90,90", "130,130", "0,0", "0,50");
        var d = (DimensionEntity)_t.Drawing.Get(1)!;
        Assert.Equal((100.0, 150.0, 120.0, 150.0, 160.0), (d.X1, d.Y1, d.X2, d.Y2, d.Ly));
    }

    [Fact]
    public async Task StretchesHatchBoundaryVerticesInsideTheWindowOnly()
    {
        _t.Add(new HatchEntity
        {
            Pattern = "SOLID", Scale = 1, Angle = 0,
            Loops = [new List<double> { 0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0 }],
        });
        // The window holds only the first vertex.
        await _t.Type("STRETCH", "-1,-1", "1,1", "0,0", "-5,0");
        var h = (HatchEntity)_t.Drawing.Get(1)!;
        Assert.Equal<double>([-5, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0], h.Loops[0]);
    }

    [Fact]
    public async Task ExplodesMTextIntoTextsDrawnExactlyWhereItsLinesWere()
    {
        var mt = new MTextEntity
        {
            X = 3, Y = 4, H = 2, Rot = 0.3, Value = "Hello wide world\nbar\n\nlast line",
            Style = "Standard", Width = 14, Attach = "mc", LineSpacing = 1.2,
        };
        _t.Add(mt);
        var before = Strokes(TextLayout.LayoutMText(mt, null).Strokes);
        _t.Editor.SetSelection([1]);
        await _t.Type("EXPLODE");
        var texts = _t.All(typeof(TextEntity)).Cast<TextEntity>().ToList();
        Assert.Empty(_t.All(typeof(MTextEntity)));
        Assert.Equal(["Hello wide", "world", "bar", "last line"], texts.Select(e => e.Value));
        Assert.All(texts, e => Assert.Equal("center", e.Halign));
        Assert.Equal(before, Strokes(texts.SelectMany(e => TextLayout.LayoutText(e, null).Strokes)));
    }

    [Fact]
    public async Task SelectSimilarMatchesBlockNamesStylesAndPatternsToo()
    {
        Block Box(string name) => new()
        {
            Name = name, Bx = 0, By = 0,
            Entities = [new CircleEntity { Id = 1, Cx = 0, Cy = 0, R = 1 }],
        };
        _t.Drawing.Transaction("Blocks", () =>
        {
            _t.Drawing.SetBlock("A", Box("A"));
            _t.Drawing.SetBlock("B", Box("B"));
        });
        _t.Add(new InsertEntity { Name = "A", X = 0, Y = 0 });
        _t.Add(new InsertEntity { Name = "B", X = 10, Y = 0 });
        _t.Add(new InsertEntity { Name = "A", X = 20, Y = 0 });
        _t.Add(new HatchEntity { Pattern = "SOLID", Scale = 1, Angle = 0, Loops = [[0, 50, 0, 5, 50, 0, 5, 55, 0]] });
        _t.Add(new HatchEntity { Pattern = "ANSI31", Scale = 1, Angle = 0, Loops = [[10, 50, 0, 15, 50, 0, 15, 55, 0]] });
        _t.Editor.SetSelection([1, 4]);
        await _t.Type("SELECTSIMILAR");
        Assert.Equal([1, 3, 4], _t.Editor.Selection.OrderBy(i => i).ToList());
    }

    [Fact]
    public async Task MatchPropGivesHatchesTheWholePatternOfTheSource()
    {
        var fam = new HatchPatternLine(45, 0, 0, 0, 3.175, []);
        static List<List<double>> Sq(double x) => [[x, 0, 0, x + 10, 0, 0, x + 10, 10, 0, x, 10, 0]];
        _t.Add(new HatchEntity
        {
            Pattern = "ANSI31", Scale = 2, Angle = 0.5, Loops = Sq(0), Families = [fam], Mirror = true,
        });
        _t.Add(new HatchEntity { Pattern = "LINES", Scale = 1, Angle = 0, Loops = Sq(20) });
        await _t.Type("MATCHPROP");
        await _t.Pick(5, 5);
        await _t.Pick(25, 5);
        await _t.Type("");
        var h = (HatchEntity)_t.Drawing.Get(2)!;
        Assert.Equal("ANSI31", h.Pattern);
        Assert.Equal(2.0, h.Scale);
        Assert.Equal(0.5, h.Angle);
        Assert.True(h.Mirror);
        var f = Assert.Single(h.Families!);
        Assert.Equal((45.0, 0.0, 0.0, 0.0, 3.175), (f.Angle, f.X0, f.Y0, f.Dx, f.Dy));
        Assert.Empty(f.Dashes ?? []);
    }

    [Fact]
    public async Task CancellingLeavesNoPickedObjectSelectedAfterEscape()
    {
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 20, Y2 = 0 });
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 0, Y2 = 20 });
        foreach (var cmd in new[]
                 {
                     new[] { "FILLET" }, ["OFFSET", "2"], ["BREAK"], ["BREAKATPOINT"], ["MATCHPROP"],
                 })
        {
            await _t.Type(cmd);
            await _t.Pick(10, 0);
            Assert.Single(_t.Editor.Selection);
            _t.Editor.Cancel();
            await _t.Flush();
            Assert.False(_t.Editor.Busy);
            Assert.Empty(_t.Editor.Selection);
        }
        await _t.Type("STRETCH", "-1,-1", "1,1");
        Assert.Equal(2, _t.Editor.Selection.Count);
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.Empty(_t.Editor.Selection);
        Assert.Equal(2, _t.Drawing.UndoCount);
    }

    [Fact]
    public async Task UndoGroupingKeepsAChangeMadeOutsideARunningCommandOutOfItsStep()
    {
        await _t.Type("LINE", "0,0", "10,0", "10,10");
        // The layer palette edits the drawing while LINE is still running.
        var layer = _t.Drawing.Layers["0"];
        _t.Drawing.Transaction("Layer color", () =>
        {
            var l = layer.Clone();
            l.Color = 1;
            _t.Drawing.SetTable(TableKind.Layers, "0", l);
        });
        await _t.Type("0,10", "");
        Assert.Equal(3, _t.All(typeof(LineEntity)).Count);
        _t.Drawing.Undo();
        Assert.Equal(2, _t.All(typeof(LineEntity)).Count);
        Assert.Equal(1, _t.Drawing.Layers["0"].Color);
        _t.Drawing.Undo();
        Assert.Equal(layer.Color, _t.Drawing.Layers["0"].Color);
        _t.Drawing.Undo();
        Assert.Empty(_t.All(typeof(LineEntity)));
    }

    [Fact]
    public async Task UndoGroupingDoesNotAbsorbARedoMadeBeforeTheCommandChangedAnything()
    {
        await _t.Type("CIRCLE", "0,0", "5");
        _t.Drawing.Undo();
        await _t.Type("LINE", "0,0");
        _t.Drawing.Redo();
        await _t.Type("10,0", "");
        _t.Drawing.Undo();
        Assert.Empty(_t.All(typeof(LineEntity)));
        Assert.Single(_t.All(typeof(CircleEntity)));
    }

    [Fact]
    public async Task ExplodeBreaksAPatternHatchIntoItsPatternLines()
    {
        var loop = new List<double> { 0, 0, 0, 20, 0, 0, 20, 20, 0, 0, 20, 0 };
        _t.Add(new HatchEntity { Pattern = "LINES", Scale = 1, Angle = 0, Loops = [loop], Color = 3 });
        _t.Editor.SetSelection([1]);
        await _t.Type("EXPLODE");
        var lines = _t.All(typeof(LineEntity)).Cast<LineEntity>().ToList();
        Assert.Empty(_t.All(typeof(HatchEntity)));
        Assert.Empty(_t.All(typeof(PolylineEntity)));
        Assert.True(lines.Count > 5);
        foreach (var l in lines)
        {
            Assert.Equal(3, l.Color);
            Assert.Equal("Continuous", l.Linetype);
            Assert.Equal("0", l.Layer);
            // 45 degree lines inside the square.
            Assert.True(Math.Abs(Math.Abs(l.X2 - l.X1) - Math.Abs(l.Y2 - l.Y1)) < 1e-9);
            foreach (var v in new[] { l.X1, l.Y1, l.X2, l.Y2 })
            {
                Assert.True(v >= -1e-9);
                Assert.True(v <= 20 + 1e-9);
            }
        }
        _t.Drawing.Undo();
        var only = Assert.Single(_t.All());
        Assert.IsType<HatchEntity>(only);
        Assert.Equal(1, only.Id);
    }

    [Fact]
    public async Task ExplodeBreaksMirroredAndImportedPatternHatchesIntoTheirOwnLines()
    {
        var loop = new List<double> { 0, 0, 0, 20, 0, 0, 20, 20, 0, 0, 20, 0 };
        _t.Add(new HatchEntity { Pattern = "LINES", Scale = 1, Angle = 0, Loops = [loop], Mirror = true });
        var fam = new HatchPatternLine(0, 0, 0, 0, 3, []);
        _t.Add(new HatchEntity
        {
            Pattern = "ANSI31", Scale = 1, Angle = Math.PI / 2, Loops = [loop], Families = [fam],
        });
        _t.Editor.SetSelection([1, 2]);
        await _t.Type("EXPLODE");
        Assert.Empty(_t.All(typeof(PolylineEntity)));
        var lines = _t.All(typeof(LineEntity)).Cast<LineEntity>().ToList();
        // The mirrored LINES run at -45 degrees, the imported family vertically.
        var diag = lines.Where(l => Math.Abs(l.X2 - l.X1 + (l.Y2 - l.Y1)) < 1e-9 && l.X1 != l.X2).ToList();
        var vert = lines.Where(l => Math.Abs(l.X2 - l.X1) < 1e-9).ToList();
        Assert.True(diag.Count > 5);
        Assert.True(vert.Count > 5);
        Assert.Equal(lines.Count, diag.Count + vert.Count);
    }

    [Fact]
    public async Task ExplodeBreaksASolidFillIntoItsBoundary()
    {
        _t.Add(new HatchEntity
        {
            Pattern = "SOLID", Scale = 1, Angle = 0,
            Loops = [[0, 0, 0, 5, 0, 0, 5, 5, 0]],
        });
        _t.Editor.SetSelection([1]);
        await _t.Type("EXPLODE");
        var pl = Assert.IsType<PolylineEntity>(Assert.Single(_t.All()));
        Assert.True(pl.Closed);
    }

    [Fact]
    public async Task ExplodeGivesBlockContentTheColorItsReferenceDrawsItIn()
    {
        _t.Drawing.Blocks["B"] = new Block
        {
            Name = "B",
            Entities =
            [
                new LineEntity { Id = 1, Color = 2, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 },
                new LineEntity { Id = 2, Color = 0, X1 = 0, Y1 = 0, X2 = 0, Y2 = 1 },
                new LineEntity { Id = 3, X1 = 0, Y1 = 0, X2 = 1, Y2 = 1 },
            ],
        };
        _t.Add(new InsertEntity { Name = "B", Color = 3, X = 0, Y = 0, Sx = 1, Sy = 1, Rot = 0 });
        _t.Editor.SetSelection([1]);
        await _t.Type("EXPLODE");
        var lines = _t.All(typeof(LineEntity)).Cast<LineEntity>().ToList();
        Assert.Equal(3, lines.Single(l => l.X2 == 1 && l.Y2 == 0).Color);
        Assert.Equal(3, lines.Single(l => l.X2 == 0 && l.Y2 == 1).Color);
        Assert.Equal(Schema.ColorByLayer, lines.Single(l => l.X2 == 1 && l.Y2 == 1).Color);
    }

    [Fact]
    public async Task ExplodeCarriesTheReferenceTrueColorOntoRecoloredContent()
    {
        _t.Drawing.Blocks["B"] = new Block
        {
            Name = "B",
            Entities = [new LineEntity { Id = 1, Color = 2, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }],
        };
        _t.Add(new InsertEntity { Name = "B", TrueColor = 0x336699, X = 0, Y = 0, Sx = 1, Sy = 1, Rot = 0 });
        _t.Editor.SetSelection([1]);
        await _t.Type("EXPLODE");
        var line = Assert.IsType<LineEntity>(Assert.Single(_t.All()));
        Assert.Equal(0x336699u, line.TrueColor);
    }

    [Fact]
    public async Task ExtendReachesABoundaryOutsideTheView()
    {
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        _t.Add(new LineEntity { X1 = 1000, Y1 = -5, X2 = 1000, Y2 = 5 });
        await _t.Type("EXTEND");
        await _t.Pick(8, 0);
        await _t.Type("");
        Close(((LineEntity)_t.Drawing.Get(1)!).X2, 1000);
    }

    [Fact]
    public async Task ExtendPrefersTheNearestBoundaryWhenOneIsInView()
    {
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        _t.Add(new LineEntity { X1 = 50, Y1 = -5, X2 = 50, Y2 = 5 });
        _t.Add(new LineEntity { X1 = 1000, Y1 = -5, X2 = 1000, Y2 = 5 });
        await _t.Type("EXTEND");
        await _t.Pick(8, 0);
        await _t.Type("");
        Close(((LineEntity)_t.Drawing.Get(1)!).X2, 50);
    }

    [Fact]
    public async Task ArrayPolarAsksAgainInsteadOfStackingCopiesForAZeroFillAngle()
    {
        _t.Add(new CircleEntity { Cx = 10, Cy = 0, R = 1 });
        _t.Editor.SetSelection([1]);
        await _t.Type("ARRAYPOLAR", "0,0", "4", "0");
        Assert.Single(_t.All(typeof(CircleEntity)));
        Assert.True(_t.Editor.Busy);
        await _t.Type("-180", "Y");
        var ys = _t.All(typeof(CircleEntity)).Cast<CircleEntity>()
            .Select(c => Math.Round(c.Cy * 1000) / 1000).ToList();
        Assert.Equal([0.0, -8.66, -8.66, 0.0], ys);
    }

    [Fact]
    public async Task LengthenPercentAsksForAPlainPercentageNotALengthInArchitecturalUnits()
    {
        _t.SetHeader(h =>
        {
            h.Units = "in";
            h.LinearFormat = "architectural";
        });
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        await _t.Type("LENGTHEN", "P");
        Assert.Equal("Percent of current length <100>", _t.Ui.Prompts[^1]);
        await _t.Type("150");
        await _t.Pick(9, 0);
        await _t.Type("");
        Close(((LineEntity)_t.Drawing.Get(1)!).X2, 15);
    }

    [Fact]
    public async Task ScaleShowsTheDefaultFactorAsANumberInArchitecturalUnits()
    {
        _t.SetHeader(h =>
        {
            h.Units = "in";
            h.LinearFormat = "architectural";
        });
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        _t.Editor.SetSelection([1]);
        await _t.Type("SCALE", "0,0", "0.5");
        _t.Editor.SetSelection([1]);
        await _t.Type("SCALE", "0,0");
        Assert.Equal("Scale factor <0.5>", _t.Ui.Prompts[^1]);
        await _t.Type("");
        Close(((LineEntity)_t.Drawing.Get(1)!).X2, 2.5);
    }

    private List<string> Readout()
    {
        OverlayState? state = null;
        _t.Overlay.OnDraw = s => state = s;
        _t.Editor.Settings.Dyn = true;
        _t.Editor.Cursor = new CursorState { Sx = 540, Sy = 400, Fx = 10, Fy = 0, Inside = true };
        _t.Editor.DrawOverlay(true);
        return state!.Readouts.Select(r => r.Text).ToList();
    }

    [Fact]
    public async Task ScaleShowsTheDraggedFactorAsANumberNotALength()
    {
        _t.SetHeader(h =>
        {
            h.Units = "in";
            h.LinearFormat = "architectural";
        });
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        _t.Editor.SetSelection([1]);
        await _t.Type("SCALE", "0,0");
        Assert.Equal("10", Readout()[0]);
    }

    [Fact]
    public async Task GripScaleShowsTheDraggedFactorAsANumber()
    {
        _t.SetHeader(h =>
        {
            h.Units = "in";
            h.LinearFormat = "architectural";
        });
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        _t.Editor.SetSelection([1]);
        _t.Editor.RefreshGrips();
        _t.Editor.StartGripEditAt(0);
        await _t.Type("", "", "");
        Assert.Matches("^Scale factor", _t.Editor.PendingPrompt ?? "");
        Assert.Equal("10", Readout()[0]);
    }

    [Fact]
    public async Task TextStyleAcceptsAStyleNameInAnotherCase()
    {
        var name = _t.Drawing.TextStyles.Keys.First();
        await _t.Type("TEXT", "S", name.ToLowerInvariant());
        Assert.Equal(name, _t.Drawing.Header.TextStyle);
        Assert.DoesNotContain(_t.Logs, l => l.Kind == "error");
        _t.Editor.Cancel();
        await _t.Flush();
    }

    [Fact]
    public async Task LayulkUnlocksALayerNamedInAnotherCaseAndReportsUnknownNames()
    {
        var l = _t.Drawing.Layers["0"];
        _t.Drawing.Transaction("Add", () =>
        {
            var walls = l.Clone();
            walls.Name = "Walls";
            walls.Locked = true;
            _t.Drawing.SetTable(TableKind.Layers, "Walls", walls);
            var doors = l.Clone();
            doors.Name = "Doors";
            doors.Locked = true;
            _t.Drawing.SetTable(TableKind.Layers, "Doors", doors);
        });
        await _t.Type("LAYULK", "walls");
        Assert.False(_t.Drawing.Layers["Walls"].Locked);
        await _t.Type("LAYULK", "Windows");
        Assert.True(_t.Drawing.Layers["Doors"].Locked);
        Assert.Equal(("error", "There is no layer named \"Windows\"."), _t.Logs[^1]);
    }

    [Fact]
    public async Task LastSelectsTheNewestObjectNotTheTopmostOne()
    {
        _t.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        _t.Add(new CircleEntity { Cx = 0, Cy = 0, R = 5 });
        _t.Drawing.Transaction("Draw order", () => _t.Drawing.Reorder([2], false));
        Assert.Equal([2, 1], _t.Drawing.Entities.Select(e => e.Id).ToList());
        await _t.Type("ERASE", "L", "");
        Assert.IsType<LineEntity>(Assert.Single(_t.All()));
    }

    [Fact]
    public async Task AreaMeasuresByPointsPreciselyFarFromTheOrigin()
    {
        const double X = 512345.678, Y = 4512345.678;
        await _t.Type("AREA",
            FormattableString.Invariant($"{X},{Y}"),
            FormattableString.Invariant($"{X + 1},{Y}"),
            FormattableString.Invariant($"{X + 1},{Y + 1}"),
            FormattableString.Invariant($"{X},{Y + 1}"),
            "");
        var last = _t.Logs.Last(l => l.Kind == "result");
        Assert.StartsWith("Area = 1.0000 ", last.Text);
    }

    private void Layer(string name, bool on = true) =>
        _t.Drawing.Transaction("Layer", () => _t.Drawing.SetTable(TableKind.Layers, name, new Layer
        {
            Name = name, Color = 7, Linetype = "Continuous", Lineweight = -1,
            On = on, Frozen = false, Locked = false, Plot = true,
        }));

    private bool On(string name) => _t.Drawing.Layers[name].On;

    private void SetOn(string name, bool v) =>
        _t.Drawing.Transaction("Layer", () =>
        {
            var l = _t.Drawing.Layers[name].Clone();
            l.On = v;
            _t.Drawing.SetTable(TableKind.Layers, name, l);
        });

    private void SetupIsolationLayers()
    {
        foreach (var n in new[] { "A", "B" }) Layer(n);
        Layer("C", false);
        _t.Add(new LineEntity { Layer = "A", X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
    }

    [Fact]
    public async Task LayunisoTurnsBackOnOnlyTheLayersItTurnedOff()
    {
        SetupIsolationLayers();
        _t.Editor.SetSelection([1]);
        await _t.Type("LAYISO");
        Assert.Equal([true, false, false, false], new[] { On("A"), On("B"), On("C"), On("0") });
        SetOn("C", true); // changed after isolating: kept
        await _t.Type("LAYUNISO");
        Assert.Equal([true, true, true, true], new[] { On("A"), On("B"), On("C"), On("0") });
        SetOn("C", false);
        SetOn("B", false);
        await _t.Type("LAYUNISO"); // nothing is isolated any more
        Assert.Equal([false, false], new[] { On("B"), On("C") });
    }

    [Fact]
    public async Task LayisoForgetsTheIsolationWhenItIsUndone()
    {
        SetupIsolationLayers();
        _t.Editor.SetSelection([1]);
        await _t.Type("LAYISO");
        _t.Drawing.Undo();
        Assert.True(On("B"));
        SetOn("B", false);
        await _t.Type("LAYUNISO");
        Assert.False(On("B"));
        Assert.Equal("No layers are isolated.", _t.Logs[^1].Text);
    }
}
