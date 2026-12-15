// Ported from reference/everything/src/parametric/tests/drawing-views.test.ts (AGPL-3.0-only).
// Drawing views, annotations and exports beyond the standard views: view directions and
// alignment, hatching and clipping, dimension measuring and formatting, the full title block,
// DXF, and validation of old and new drawings.

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Drawing;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class DrawingViewsTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string QT = ((char)34).ToString();

    private static string C(params int[] cps) => string.Concat(cps.Select(c => ((char)c).ToString()));

    private static AnnoFormat Fmt() => new()
    {
        Length = (mm, d) => mm.ToString("F" + (d ?? 2), Inv),
        Angle = (deg, d) => deg.ToString("F" + (d ?? 1), Inv) + C(0xB0),
    };

    private static DrawingDoc Base(List<DrawingView> views, Action<DrawingDoc>? extra = null)
    {
        var d = new DrawingDoc { Sheet = "A3", Landscape = true, Scale = 1, Title = "T", DrawnBy = "", Notes = "", Views = views };
        extra?.Invoke(d);
        return d;
    }

    private static ProjectionResult Box(string id, double w, double h) => new()
    {
        Id = id,
        Visible = new() { $"M {Js.Num(-w / 2)} {Js.Num(-h / 2)} H {Js.Num(w / 2)} V {Js.Num(h / 2)} H {Js.Num(-w / 2)} Z" },
        Hidden = new(),
        Bounds = new[] { -w / 2, -h / 2, w / 2, h / 2 },
    };

    private static SheetInfo Info(
        string partName = "P", string material = "Steel", string units = "mm", string date = "2026-01-01",
        Func<double, string>? formatLength = null, Func<string, List<EdgeInfo>>? edges = null, AnnoFormat? format = null,
        Func<string, HoleSpec?>? holeOf = null, Func<DrawingAnnotation, TableSpec?>? table = null, Func<string, string, int?>? itemOf = null)
        => new()
        {
            PartName = partName, Material = material, Units = units, Date = date,
            FormatLength = formatLength ?? (v => v.ToString("F2", Inv)),
            Edges = edges, Format = format, HoleOf = holeOf, Table = table, ItemOf = itemOf,
        };

    private static bool Near(Vec3 a, double x, double y, double z)
        => Math.Abs(a.X - x) < 1e-12 && Math.Abs(a.Y - y) < 1e-12 && Math.Abs(a.Z - z) < 1e-12;

    private static bool Near(Vec3 a, Vec3 b) => Near(a, b.X, b.Y, b.Z);

    // ---------- view directions ----------

    [Fact]
    public void ProjectsToEachSideInThirdAndFirstAngleLikeTheStandardViews()
    {
        var front = Views.StandardOrient("front");
        // Third angle: the view on a side is seen from that side.
        Assert.True(Near(Views.BesideOrient(front, new Vec2(1, 0), false).Dir, 1, 0, 0));
        Assert.True(Near(Views.BesideOrient(front, new Vec2(1, 0), false).X, Views.StandardOrient("right").X));
        Assert.True(Near(Views.BesideOrient(front, new Vec2(0, -1), false).Dir, 0, 1, 0));
        Assert.True(Near(Views.BesideOrient(front, new Vec2(0, -1), false).X, Views.StandardOrient("top").X));
        Assert.True(Near(Views.BesideOrient(front, new Vec2(0, 1), false).Dir, 0, -1, 0));
        // First angle: right of the front is the view from the left, below it the view from above.
        Assert.True(Near(Views.BesideOrient(front, new Vec2(1, 0), true).Dir, -1, 0, 0));
        Assert.True(Near(Views.BesideOrient(front, new Vec2(0, 1), true).Dir, 0, 1, 0));
        Assert.True(Near(Views.BesideOrient(front, new Vec2(0, 1), true).X, Views.StandardOrient("top").X));
    }

    [Fact]
    public void ResolvesProjectedSectionAndDetailViewsFromTheirParentsAndDropsOrphans()
    {
        var d = Base(new List<DrawingView>
        {
            new() { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = true, Dims = true },
            new() { Id = "v2", Kind = "right", Type = "projected", Parent = "v1", Side = "right", X = 200, Y = 50, Hidden = true, Dims = false },
            new() { Id = "v3", Kind = "front", Type = "detail", Parent = "v2", Circle = new double[] { 1, 2, 5 }, X = 300, Y = 200, Hidden = false, Dims = false },
            new() { Id = "v4", Kind = "front", Type = "projected", Parent = "gone", Side = "left", Hidden = false, Dims = false },
        }, e => e.Scale = 0.5);
        var rs = Views.ResolveViews(d);
        Assert.Equal("projected", rs["v2"].Type);
        Assert.Equal("y", rs["v2"].Align);
        Assert.Equal(0.5, rs["v2"].Scale);
        // A detail is twice its parent's scale unless given its own, and looks the same way.
        Assert.Equal("detail", rs["v3"].Type);
        Assert.Equal(1.0, rs["v3"].Scale);
        Assert.NotNull(rs["v3"].Clip);
        H.CloseTo(1, rs["v3"].Clip!.C.X, 9);
        H.CloseTo(2, rs["v3"].Clip.C.Y, 9);
        H.CloseTo(5, rs["v3"].Clip.R, 9);
        Assert.Equal(rs["v2"].Key, rs["v3"].Key);
        Assert.False(rs.ContainsKey("v4"));
        Assert.Equal("RIGHT", Sheet.ViewCaption(d, rs["v2"]));
        Assert.Equal("DETAIL A  SCALE 1:1", Sheet.ViewCaption(d, rs["v3"]));
        Assert.Equal(new[] { "v2", "v3" }, Views.Dependents(d, "v1").ToArray());
    }

    [Fact]
    public void KeepsAProjectedViewAlignedWithItsParentOnTheSheet()
    {
        var d = Base(new List<DrawingView>
        {
            new() { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = false, Dims = false },
            new() { Id = "v2", Kind = "right", Type = "projected", Parent = "v1", Side = "right", X = 200, Y = 37, Hidden = false, Dims = false },
            new() { Id = "v3", Kind = "top", Type = "projected", Parent = "v1", Side = "above", X = 13, Y = 40, Hidden = false, Dims = false },
        });
        // Bounds offset differently in each view: alignment is by model coordinates, not view centres.
        var proj = new Dictionary<string, ProjectionResult>
        {
            ["v1"] = new() { Id = "v1", Visible = new() { "M0 0L40 0L40 -20L0 -20Z" }, Hidden = new(), Bounds = new double[] { 0, -20, 40, 0 } },
            ["v2"] = new() { Id = "v2", Visible = new() { "M-10 0L0 0L0 -20L-10 -20Z" }, Hidden = new(), Bounds = new double[] { -10, -20, 0, 0 } },
            ["v3"] = new() { Id = "v3", Visible = new() { "M0 0L40 0L40 10L0 10Z" }, Hidden = new(), Bounds = new double[] { 0, 0, 40, 10 } },
        };
        var s = Sheet.BuildSheet(d, proj, Info());
        var p1 = s.Placements["v1"];
        var p2 = s.Placements["v2"];
        var p3 = s.Placements["v3"];
        Assert.Equal(p1.Ty, p2.Ty);
        Assert.Equal(p1.Tx, p3.Tx);
        // The free axis is where the view was put.
        H.CloseTo(200, (p2.Frame.X0 + p2.Frame.X1) / 2, 9);
        H.CloseTo(40, (p3.Frame.Y0 + p3.Frame.Y1) / 2, 9);
    }

    [Fact]
    public void SwitchingTheProjectionAngleMovesTheViewsBesideTheFrontViewToItsOtherSideEachStillShowingWhatItShowed()
    {
        var d = Base(new List<DrawingView>
        {
            new() { Id = "v1", Kind = "front", X = 120, Y = 150, Hidden = false, Dims = true },
            new() { Id = "v2", Kind = "top", X = 120, Y = 80, Hidden = false, Dims = true },
            new() { Id = "v3", Kind = "right", X = 200, Y = 150, Hidden = false, Dims = true },
            new() { Id = "v4", Kind = "isometric", X = 200, Y = 80, Hidden = false, Dims = false },
            new() { Id = "v5", Kind = "back", Type = "projected", Parent = "v3", Side = "right", X = 260, Y = 150, Hidden = false, Dims = false },
            new() { Id = "v6", Kind = "front", Type = "section", Parent = "v1", Line = new double[] { -30, 0, 30, 0 }, Label = "A", X = 120, Y = 230, Hidden = false, Dims = false },
            new() { Id = "v7", Kind = "front", Type = "detail", Parent = "v1", Circle = new double[] { 0, 0, 5 }, Scale = 2, Label = "B", X = 330, Y = 60, Hidden = false, Dims = false },
        });
        var sizes = new Dictionary<string, double> { ["v1"] = 20, ["v2"] = 20, ["v3"] = 20, ["v4"] = 30, ["v5"] = 20, ["v6"] = 10, ["v7"] = 10 };
        ViewFrame FrameOf(DrawingView v) => new() { Id = v.Id, X0 = v.X - sizes[v.Id], Y0 = v.Y - sizes[v.Id], X1 = v.X + sizes[v.Id], Y1 = v.Y + sizes[v.Id] };
        // (A section's plane is the same; the point it is given by is the line's other end.)
        static string DirsKey(DrawingDoc x)
        {
            var parts = new List<string>();
            foreach (var r in Views.ResolveViews(x).Values.OrderBy(r => r.V.Id, StringComparer.Ordinal))
            {
                var nums = new List<double> { r.O.Dir.X, r.O.Dir.Y, r.O.Dir.Z, r.O.X.X, r.O.X.Y, r.O.X.Z };
                var sec = "null";
                if (r.Section != null)
                {
                    nums.AddRange(new[] { r.Section.N.X, r.Section.N.Y, r.Section.N.Z, r.Section.P.Y });
                    sec = "sec";
                }
                parts.Add(r.V.Id + "=" + string.Join(",", nums.Select(v => v.ToString("R", Inv))) + "|" + sec);
            }
            return string.Join(";", parts);
        }
        static Dictionary<string, (double X, double Y)> At(DrawingDoc x) => x.Views.ToDictionary(v => v.Id, v => (v.X, v.Y));
        var before = DirsKey(d);
        var was = At(d);
        Sheet.SwitchProjection(d, "first", FrameOf);
        Assert.Equal("first", d.Projection);
        var now = At(d);
        var (fx, fy) = now["v1"];
        // Top below the front, right left of it, at the distances they had; the isometric view in the top view's row.
        H.CloseTo(fx, now["v2"].X, 9);
        H.CloseTo(was["v1"].Y - was["v2"].Y, now["v2"].Y - fy, 9);
        H.CloseTo(was["v3"].X - was["v1"].X, fx - now["v3"].X, 9);
        H.CloseTo(fy, now["v3"].Y, 9);
        H.CloseTo(now["v2"].Y, now["v4"].Y, 9);
        // The projected view goes to the other side of the right view.
        Assert.Equal("left", d.Views[4].Side);
        H.CloseTo(was["v5"].X - was["v3"].X, now["v3"].X - now["v5"].X, 9);
        // The section keeps its place relative to the front (it is aligned with it); the detail stays put.
        H.CloseTo(was["v6"].X - was["v1"].X, now["v6"].X - fx, 9);
        Assert.Equal(was["v7"], now["v7"]);
        // Every view looks the way it did.
        Assert.Equal(before, DirsKey(d));
        // On the sheet (420 x 297) and clear of the title block.
        foreach (var v in d.Views) { var f = FrameOf(v); Assert.True(f.X0 >= 10); Assert.True(f.Y1 <= 287); }
        // And back.
        Sheet.SwitchProjection(d, "third", FrameOf);
        Assert.Equal(before, DirsKey(d));
        Assert.Equal("right", d.Views[4].Side);
        Assert.True(At(d)["v2"].Y < At(d)["v1"].Y);
        Assert.True(At(d)["v3"].X > At(d)["v1"].X);
    }

    [Fact]
    public void PicksTheNextFreeViewLetterSkippingIOAndQ()
    {
        var labels = new[] { "A", "B", "C", "D", "E", "F", "G", "H" };
        var d = Base(labels.Select((label, i) => new DrawingView
        {
            Id = $"s{i}", Kind = "front", Type = "section", Parent = "v0", Line = new double[] { 0, 0, 1, 0 }, Label = label, X = 0, Y = 0, Hidden = false, Dims = false,
        }).ToList());
        Assert.Equal("J", AppDrawing.NextLetter(d));
        Assert.Equal(2.0, AppDrawing.DetailScale(1));
        Assert.Equal(1.0, AppDrawing.DetailScale(0.5));
        Assert.Equal(1.0, AppDrawing.DetailScale(0.3));
    }

    // ---------- hatching and clipping ----------

    [Fact]
    public void HatchesASquareWithASquareHoleEvenOddAt45Degrees()
    {
        var outer = new double[] { 0, 0, 10, 0, 10, 10, 0, 10, 0, 0 };
        var inner = new double[] { 3, 3, 7, 3, 7, 7, 3, 7, 3, 3 };
        var lines = Views.Hatch(new List<double[]> { outer, inner }, 45, 0.25);
        var area = lines.Sum(l => double.Hypot(l[2] - l[0], l[3] - l[1])) * 0.25;
        H.CloseTo(100 - 16, area, 0);
        foreach (var l in lines)
        {
            double x1 = l[0], y1 = l[1], x2 = l[2], y2 = l[3];
            // Every line is at 45 degrees and none crosses the hole.
            Assert.True(Math.Abs(Math.Abs(x2 - x1) - Math.Abs(y2 - y1)) < 1e-9);
            var mx = (x1 + x2) / 2;
            var my = (y1 + y2) / 2;
            Assert.False(mx > 3 + 1e-9 && mx < 7 - 1e-9 && my > 3 + 1e-9 && my < 7 - 1e-9);
        }
        Assert.Empty(Views.Hatch(new List<double[]>(), 45, 1));
    }

    [Fact]
    public void ClipsPolylinesToACircle()
    {
        var parts = Views.ClipToCircle(new List<Vec2> { new(-10, 0), new(10, 0) }, new Vec2(0, 0), 5);
        Assert.Single(parts);
        H.CloseTo(-5, parts[0][0].X, 9);
        H.CloseTo(5, parts[0][1].X, 9);
        Assert.Empty(Views.ClipToCircle(new List<Vec2> { new(-10, 9), new(10, 9) }, new Vec2(0, 0), 5));
        // In and out again: two pieces.
        Assert.Equal(2, Views.ClipToCircle(new List<Vec2> { new(0, 0), new(10, 0), new(10, 1), new(0, 1) }, new Vec2(0, 0), 3).Count);
    }

    // ---------- model edges in a view ----------

    private static EdgeInfo Hole(string name, double z) => new()
    {
        Name = name, Type = "circle", A = new Vec3(13, 5, z), B = new Vec3(13, 5, z), Mid = new Vec3(7, 5, z),
        Center = new Vec3(10, 5, z), Axis = new Vec3(0, 0, 1), Radius = 3, Length = 6 * Math.PI, Faces = new List<int> { 0, 1 },
    };

    private static List<EdgeInfo> SampleEdges() => new()
    {
        new() { Name = "top", Type = "line", A = new Vec3(0, 10, 0), B = new Vec3(40, 10, 0), Mid = new Vec3(20, 10, 0), Length = 40, Faces = new List<int> { 0, 1 } },
        new() { Name = "seam", Type = "line", A = new Vec3(7, 5, 0), B = new Vec3(7, 5, 6), Mid = new Vec3(0, 0, 0), Length = 1, Faces = new List<int> { 3 } },
        Hole("h0", 0),
        Hole("h6", 6),
    };

    [Fact]
    public void SeesLinesAndHolesEndOnFromTheFrontAndHolesEdgeOnFromAbove()
    {
        var edges = SampleEdges();
        var d = Base(new List<DrawingView>
        {
            new() { Id = "v1", Kind = "front", X = 0, Y = 0, Hidden = false, Dims = false },
            new() { Id = "v2", Kind = "top", X = 0, Y = 0, Hidden = false, Dims = false },
        });
        var rs = Views.ResolveViews(d);
        var front = Views.ViewPrims(rs["v1"], edges);
        var topLine = front.Find(p => p.Edge == "top")!;
        Assert.Equal("line", topLine.Kind);
        H.CloseTo(0, topLine.A.X, 9);
        H.CloseTo(-10, topLine.A.Y, 9);
        H.CloseTo(40, topLine.B.X, 9);
        H.CloseTo(-10, topLine.B.Y, 9);
        Assert.False(front.Any(p => p.Edge == "seam"));
        var h0 = front.Find(p => p.Edge == "h0")!;
        Assert.Equal("arc", h0.Kind);
        H.CloseTo(10, h0.C.X, 9);
        H.CloseTo(-5, h0.C.Y, 9);
        H.CloseTo(3, h0.R, 9);
        Assert.True(h0.Full);
        // One centre mark for the two circles of the hole.
        var marks = Views.CenterMarks(front);
        Assert.Single(marks);
        H.CloseTo(10, marks[0].C.X, 9);
        H.CloseTo(-5, marks[0].C.Y, 9);
        Assert.Equal(3, marks[0].R);
        Assert.Equal("h0", marks[0].Edge);
        var top = Views.ViewPrims(rs["v2"], edges);
        var across = top.Find(p => p.Edge == "h6")!;
        Assert.Equal("line", across.Kind);
        // The hole's axis, from the top: a centerline through both circles' centres.
        var axes = Views.HoleAxes(rs["v2"], edges);
        Assert.Single(axes);
        H.CloseTo(6, Math.Abs(axes[0].A.Y - axes[0].B.Y), 9);
        Assert.False(Views.ArcOverHalf(new Prim { A = new Vec2(1, 0), B = new Vec2(-1, 0), M = new Vec2(0, 1), C = new Vec2(0, 0) }));
        Assert.True(Views.ArcOverHalf(new Prim { A = new Vec2(1, 0.1), B = new Vec2(-1, 0.1), M = new Vec2(0, -1), C = new Vec2(0, 0) }));
    }

    // ---------- dimensions ----------

    private static Geo L(double ax, double ay, double bx, double by) => new() { Kind = "line", A = new Vec2(ax, ay), B = new Vec2(bx, by) };
    private static Geo P(double x, double y) => new() { Kind = "point", P = new Vec2(x, y) };
    private static readonly Geo Circle = new() { Kind = "circle", C = new Vec2(5, 5), R = 2.5, Full = true, A = new Vec2(7.5, 5), B = new Vec2(7.5, 5), M = new Vec2(2.5, 5) };

    [Fact]
    public void ChoosesTheKindFromTheGeometryAndWhereTheValueIsPlaced()
    {
        Assert.Equal("diameter", Annotate.GuessKind(new() { Circle }, new Vec2(20, 0)));
        Assert.Equal("radius", Annotate.GuessKind(new() { new Geo { Kind = "circle", C = Circle.C, R = Circle.R, Full = false, A = new Vec2(7.5, 5), B = new Vec2(5, 2.5), M = new Vec2(6.77, 3.23) } }, new Vec2(20, 0)));
        Assert.Equal("horizontal", Annotate.GuessKind(new() { L(0, 0, 10, 0) }, new Vec2(5, -5)));
        Assert.Equal("horizontal", Annotate.GuessKind(new() { L(0, 0, 10, 10) }, new Vec2(5, -20)));
        Assert.Equal("vertical", Annotate.GuessKind(new() { L(0, 0, 10, 10) }, new Vec2(-20, 5)));
        Assert.Equal("aligned", Annotate.GuessKind(new() { L(0, 0, 10, 10) }, new Vec2(0, 10)));
        Assert.Equal("angle", Annotate.GuessKind(new() { L(0, 0, 10, 0), L(0, 0, 10, 10) }, new Vec2(9, 3)));
        Assert.Equal("vertical", Annotate.GuessKind(new() { L(0, 0, 10, 0), L(0, 4, 10, 4) }, new Vec2(5, 2)));
        Assert.Equal("horizontal", Annotate.GuessKind(new() { P(0, 0), L(5, -5, 5, 5) }, new Vec2(2, -8)));
    }

    [Fact]
    public void MeasuresLengthsDistancesDiametersRadiiAndAngles()
    {
        H.CloseTo(30, Annotate.Measure("horizontal", new() { L(0, 0, 30, 40) })!.Value, 12);
        H.CloseTo(40, Annotate.Measure("vertical", new() { L(0, 0, 30, 40) })!.Value, 12);
        H.CloseTo(50, Annotate.Measure("aligned", new() { L(0, 0, 30, 40) })!.Value, 12);
        H.CloseTo(7, Annotate.Measure("vertical", new() { L(0, 0, 10, 0), L(3, 7, 9, 7) })!.Value, 12);
        H.CloseTo(5, Annotate.Measure("aligned", new() { P(0, 0), L(5, -5, 5, 5) })!.Value, 12);
        Assert.Equal(5.0, Annotate.Measure("diameter", new() { Circle })!.Value);
        Assert.Equal(2.5, Annotate.Measure("radius", new() { Circle })!.Value);
        H.CloseTo(45, Annotate.Measure("angle", new() { L(0, 0, 10, 0), L(0, 0, 10, 10) })!.Value, 9);
        Assert.Null(Annotate.Measure("angle", new() { L(0, 0, 10, 0), L(0, 1, 10, 1) }));
    }

    [Fact]
    public void FormatsValuesInTheDocumentUnitsWithTheirDecimalsAndSymbols()
    {
        var fmt = Fmt();
        var items = new List<Item>();
        var pl = new BkCad.Parametric.Drawing.Placement { T = q => new Vec2(100 + q.X * 2, 100 + q.Y * 2), S = 2 };
        List<string> Texts() => items.Where(i => i.T == "text").Select(i => i.Text).ToList();
        Annotate.DrawDimension(items, new DrawingDimension { Id = "d", View = "v", Kind = "diameter", Refs = new(), At = new double[] { 15, -5 } }, Annotate.Measure("diameter", new() { Circle }), pl, fmt);
        Annotate.DrawDimension(items, new DrawingDimension { Id = "d", View = "v", Kind = "radius", Refs = new(), At = new double[] { 6, 5 }, Decimals = 1 }, Annotate.Measure("radius", new() { Circle }), pl, fmt);
        Annotate.DrawDimension(items, new DrawingDimension { Id = "d", View = "v", Kind = "vertical", Refs = new(), At = new double[] { -10, 20 }, Prefix = "2X " }, Annotate.Measure("vertical", new() { L(0, 0, 30, 40) }), pl, fmt);
        Annotate.DrawDimension(items, new DrawingDimension { Id = "d", View = "v", Kind = "angle", Refs = new(), At = new double[] { 9, 3 } }, Annotate.Measure("angle", new() { L(0, 0, 10, 0), L(0, 0, 10, 10) }), pl, fmt);
        Assert.Equal(new[] { C(0xD8) + "5.00", "R2.5", "2X 40.00", "45.0" + C(0xB0) }, Texts());
        // A vertical value reads upward.
        Assert.Equal(-90.0, items.Find(i => i.T == "text" && i.Text == "2X 40.00")!.Rotate!.Value);
        // Missing geometry: drawn where it was, in red, marked.
        var gone = new List<Item>();
        Annotate.DrawDimension(gone, new DrawingDimension { Id = "d", View = "v", Kind = "diameter", Refs = new(), At = new double[] { 0, 0 } }, null, pl, fmt);
        Assert.Single(gone);
        Assert.Equal("text", gone[0].T);
        Assert.Equal(C(0xD8) + "? (missing)", gone[0].Text);
        Assert.Equal("#d32f2f", gone[0].Color);
        Assert.Equal("4X " + C(0xD8) + "6.60 THRU" + (char)10 + "CBORE " + C(0xD8) + "11.00 DEEP 6.40",
            Annotate.HoleCalloutText(new HoleSpec { Kind = "counterbore", Diameter = 6.6, CbDiameter = 11, CbDepth = 6.4, Count = 4 }, fmt));
        Assert.Equal(C(0xD8) + "5.00 DEEP 10.00" + (char)10 + "CSK " + C(0xD8) + "10.00 X 90" + C(0xB0),
            Annotate.HoleCalloutText(new HoleSpec { Kind = "countersink", Diameter = 5, Depth = 10, CsDiameter = 10, CsAngle = 90, Count = 1 }, fmt));
    }

    [Fact]
    public void CountsTheHolesAHoleFeatureMakesFromItsFacesPatternAndMirrorCopiesIncluded()
    {
        var fmt = Fmt();
        var hole = new HoleFeature
        {
            Id = "h", Name = "Hole1", Sketch = "s", Kind = "simple", Diameter = 6, End = "throughAll", Depth = 10,
            CbDiameter = 11, CbDepth = 3, CsDiameter = 12, CsAngle = 90, Flip = false,
        };
        var hi = Annotate.HoleInstance("f2:p1:1@f5.3")!;
        Assert.Equal("f2", hi.Feature);
        Assert.Equal("p1@f5.3", hi.Key);
        hi = Annotate.HoleInstance("f2:p1:2#1")!;
        Assert.Equal("f2", hi.Feature);
        Assert.Equal("p1", hi.Key);
        Assert.Null(Annotate.HoleInstance("f1:cap0"));
        // Two holes, two faces each (a counterbore), a copy of each, and a copy of one mirrored; faces of other features.
        var names = new List<string> { "f2:p1:1", "f2:p1:2", "f2:p2:1", "f2:p2:2", "f2:p1:1@f5.1", "f2:p1:2@f5.1", "f2:p2:1@f5.1", "f2:p1:1@f5.1@f6.1", "f1:cap0", "f1:side:bl2", "f7:p1:1" };
        Assert.Equal(5, Annotate.HoleCount(names, "f2"));
        Assert.Equal("5X " + C(0xD8) + "6.00 THRU", Annotate.HoleCalloutText(Annotate.HoleSpecOf(hole, Annotate.HoleCount(names, "f2")), fmt));
        var blind = new HoleFeature
        {
            Id = hole.Id, Name = hole.Name, Sketch = hole.Sketch, Kind = hole.Kind, Diameter = hole.Diameter, End = "blind", Depth = hole.Depth,
            CbDiameter = hole.CbDiameter, CbDepth = hole.CbDepth, CsDiameter = hole.CsDiameter, CsAngle = hole.CsAngle, Flip = hole.Flip,
        };
        var hs = Annotate.HoleSpecOf(blind, 1);
        Assert.Equal(1, hs.Count);
        Assert.Equal(10.0, hs.Depth!.Value);
    }

    // ---------- sheet ----------

    [Fact]
    public void DrawsTheFullTitleBlockWithTheProjectionSymbolOnlyWhenAsked()
    {
        var basic = Sheet.ToSvg(Sheet.BuildSheet(Base(new List<DrawingView>()), new Dictionary<string, ProjectionResult>(), Info()).Items, 420, 297);
        Assert.DoesNotContain("THIRD ANGLE", basic);
        Assert.DoesNotContain("<circle", basic);
        var full = Sheet.BuildSheet(Base(new List<DrawingView>(), e => { e.TitleBlock = "full"; e.Revision = "B"; e.Projection = "first"; }), new Dictionary<string, ProjectionResult>(), Info());
        var svg = Sheet.ToSvg(full.Items, full.W, full.H);
        Assert.Contains(">FIRST ANGLE<", svg);
        Assert.Contains(">1 OF 1<", svg);
        Assert.Contains(">B<", svg);
        Assert.Equal(2, Regex.Matches(svg, "<circle").Count);
        // The symbol: first angle puts the end view (circles) left of the side view.
        var circles = full.Items.Where(i => i.T == "circle").ToList();
        var trapezoid = full.Items.Where(i => i.T == "line" && i.W == 0.25 && Math.Abs(i.Y1 - i.Y2) > 0.5 && Math.Abs(i.X1 - i.X2) > 0.5).ToList();
        Assert.True(trapezoid.Count > 0);
        Assert.True(circles[0].Cx < trapezoid.Min(l => Math.Min(l.X1, l.X2)));
        var third = Sheet.BuildSheet(Base(new List<DrawingView>(), e => e.TitleBlock = "full"), new Dictionary<string, ProjectionResult>(), Info());
        var c3 = third.Items.First(i => i.T == "circle");
        Assert.True(c3.Cx > circles[0].Cx);
        // PDF draws circles and colours.
        var pdf = Encoding.UTF8.GetString(Sheet.ToPdf(full.Items, full.W, full.H, "T"));
        Assert.Contains("(FIRST ANGLE) Tj", pdf);
    }

    [Fact]
    public void DrawsSectionHatchingInsideTheViewGroupTheCuttingLineAndTheCaption()
    {
        var d = Base(new List<DrawingView>
        {
            new() { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = false, Dims = false },
            new() { Id = "v2", Kind = "front", Type = "section", Parent = "v1", Line = new double[] { -30, 0, 30, 0 }, Label = "C", X = 100, Y = 200, Hidden = false, Dims = false },
        });
        var sec = Box("v2", 40, 6);
        sec.Cut = new List<double[]> { new double[] { -20, -3, 20, -3, 20, 3, -20, 3, -20, -3 } };
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = Box("v1", 40, 20), ["v2"] = sec }, Info());
        var svg = Sheet.ToSvg(s.Items, s.W, s.H);
        Assert.Contains(">SECTION C-C<", svg);
        Assert.Equal(2, Regex.Matches(svg, ">C<").Count);
        Assert.Equal(1, Regex.Matches(svg, "data-view=" + QT + "v2" + QT).Count);
        // The cutting line's thick ends.
        Assert.Equal(2, s.Items.Count(i => i.T == "line" && i.W == 0.6));
    }

    [Fact]
    public void MarksAnAuxiliaryViewOnItsParentWithAnArrowSquareToTheEdgeAndTheViewLetter()
    {
        foreach (var projection in new[] { "third", "first" })
        {
            // The edge from (-20, 10) to (20, -10) on the parent at (100, 100); the view lies on its left normal's side (down and to the right).
            var d = Base(new List<DrawingView>
            {
                new() { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = false, Dims = false },
                new() { Id = "v2", Kind = "front", Type = "auxiliary", Parent = "v1", Line = new double[] { -20, 10, 20, -10 }, Label = "D", X = 50, Y = 40, Hidden = false, Dims = false },
            }, e => e.Projection = projection);
            var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = Box("v1", 40, 20), ["v2"] = Box("v2", 30, 20) }, Info());
            Assert.True(s.Items.Any(i => i.T == "text" && i.Text == "VIEW D"));
            var letter = s.Items.First(i => i.T == "text" && i.Text == "D" && i.Bold == true);
            Assert.NotNull(letter);
            var tri = s.Items.First(i => i.T == "tri");
            // The arrow points at the middle of the edge, from the side the view is seen from:
            // third angle the view's side, first angle the other.
            H.CloseTo(2, double.Hypot(tri.A![0] - 100, tri.A[1] - 100), 6);
            var n = new[] { 20 / double.Hypot(20, 40), 40 / double.Hypot(20, 40) };
            var side = (letter.X - 100) * n[0] + (letter.Y - 1.75 - 100) * n[1];
            Assert.True(projection == "third" ? side > 10 : side < -10);
        }
    }

    [Fact]
    public void SaysWhereASectionViewIsWhenItsCuttingLineMissesThePartAndKeepsItSelectable()
    {
        var d = Base(new List<DrawingView>
        {
            new() { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = false, Dims = false },
            new() { Id = "v2", Kind = "front", Type = "section", Parent = "v1", Line = new double[] { 30, 500, -30, 500 }, Label = "B", X = 150, Y = 200, Hidden = false, Dims = false },
        });
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult>
        {
            ["v1"] = Box("v1", 40, 20),
            ["v2"] = new() { Id = "v2", Visible = new(), Hidden = new(), Bounds = null, Cut = new() },
        }, Info());
        var note = s.Items.First(i => i.T == "text" && i.Text.StartsWith("SECTION B-B:"));
        Assert.Equal("SECTION B-B: THE CUTTING LINE MISSES THE PART", note.Text);
        Assert.Equal("#d32f2f", note.Color);
        var f = s.Frames.First(q => q.Id == "v2");
        Assert.True(f.X0 < 150);
        Assert.True(f.X1 > 150);
        Assert.True(f.Y0 < 200);
        // Still projecting: nothing yet.
        Assert.Equal(new[] { "v1" }, Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = Box("v1", 40, 20) }, Info()).Frames.Select(q => q.Id).ToArray());
    }

    // ---------- DXF ----------

    [Fact]
    public void WritesLinesTrueArcsCirclesTextAndArrowheadsInMillimetresWithYUp()
    {
        var items = new List<Item>
        {
            new() { T = "line", X1 = 0, Y1 = 10, X2 = 20, Y2 = 10, W = 0.35 },
            new() { T = "path", D = "M10 0A5 5 0 0 1 0 0", Tx = 100, Ty = 50, S = 2, W = 0.35 },
            new() { T = "circle", Cx = 50, Cy = 50, R = 4, W = 0.18 },
            new() { T = "text", Text = C(0xD8) + "10 " + C(0xB1) + " 0.1 45" + C(0xB0), X = 5, Y = 5, Size = 3, Anchor = "middle" },
            new() { T = "tri", A = new double[] { 0, 0 }, B = new double[] { 1, 1 }, C = new double[] { 1, -1 } },
            new() { T = "path", D = "M0 0L5 0", Tx = 0, Ty = 0, S = 1, W = 0.18, Dash = new double[] { 1.6, 0.8 } },
        };
        var dxf = Dxf.ToDxf(items, 100, 100);
        var lines = dxf.Split((char)10).ToList();
        Assert.Equal(new[] { "0", "SECTION" }, lines.Take(2).ToArray());
        Assert.True(dxf.TrimEnd().EndsWith("0" + (char)10 + "EOF"));
        // The line is at y = 100 - 10.
        var li = lines.IndexOf("LINE");
        Assert.Equal(new[] { "LINE", "8", "VISIBLE", "10", "0", "20", "90", "30", "0", "11", "20", "21", "90", "31" }, lines.Skip(li).Take(14).ToArray());
        // The half circle: centre (5, 0) scaled by 2 and moved: (110, 50) on the sheet, y up 50; radius 10.
        // It bulges down the sheet (sweep flag 1 turns clockwise with y down): with y up, 180 to 360 degrees.
        var ai = lines.IndexOf("ARC");
        Assert.Equal(new[] { "ARC", "8", "VISIBLE", "10", "110", "20", "50", "30", "0", "40", "10", "50", "180", "51", "0" }, lines.Skip(ai).Take(15).ToArray());
        Assert.Contains("CIRCLE", lines);
        Assert.Contains("SOLID", lines);
        Assert.Contains("%%c10 %%p 0.1 45%%d", dxf);
        Assert.Equal("HIDDEN", lines[lines.IndexOf("HIDDEN", lines.IndexOf("ENTITIES"))]);
        Assert.Equal("Gr??e", Dxf.DxfText("Gr" + C(0xF6, 0xDF) + "e"));
    }

    [Fact]
    public void FindsTheCentreOfSvgArcsBothWaysRound()
    {
        var a = Dxf.CircleArc(new Vec2(10, 0), new Vec2(0, 0), 5, false, true)!;
        H.CloseTo(5, a.C.X, 12);
        H.CloseTo(0, a.C.Y, 12);
        H.CloseTo(Math.PI, a.Sweep, 12);
        // Without the sweep flag the arc turns toward negative angles: around (10, 10), a quarter turn back.
        var b = Dxf.CircleArc(new Vec2(10, 0), new Vec2(0, 10), 10, false, false)!;
        H.CloseTo(10, b.C.X, 12);
        H.CloseTo(10, b.C.Y, 12);
        H.CloseTo(-Math.PI / 2, b.Sweep, 12);
        var c = Dxf.CircleArc(new Vec2(10, 0), new Vec2(0, 10), 10, false, true)!;
        H.CloseTo(0, c.C.X, 12);
        H.CloseTo(Math.PI / 2, c.Sweep, 12);
    }

    // ---------- validation ----------

    private const string OldDrawingJson = """{"sheet":"A4","landscape":true,"scale":0.5,"title":"","drawnBy":"","notes":"","views":[{"id":"v1","kind":"front","x":100,"y":100,"hidden":true,"dims":true}]}""";

    private const string SectionBaseJson = """{"sheet":"A4","landscape":true,"scale":0.5,"title":"","drawnBy":"","notes":"","views":[{"id":"v1","kind":"front","x":100,"y":100,"hidden":true,"dims":true},{"id":"v2","kind":"front","type":"section","parent":"v1","line":[0,0,10,0],"x":0,"y":0,"hidden":false,"dims":false}]}""";

    private static bool Valid(string json) => ValidateDrawing.Valid(JsonNode.Parse(json));

    [Fact]
    public void AcceptsDrawingsSavedBeforeViewsAndAnnotationsWereAdded()
    {
        Assert.True(Valid(OldDrawingJson));
        Assert.True(ValidateDrawing.Valid(JsonNode.Parse(JsonNode.Parse(OldDrawingJson)!.ToJsonString())));
    }

    [Fact]
    public void AcceptsNewViewsAnnotationsAndSheetSettings()
    {
        Assert.True(Valid("""
        {
          "sheet": "ANSI D", "landscape": true, "scale": 0.5, "title": "", "drawnBy": "", "notes": "",
          "projection": "first", "titleBlock": "full", "revision": "C",
          "views": [
            {"id": "v1", "kind": "front", "x": 100, "y": 100, "hidden": true, "dims": true},
            {"id": "v2", "kind": "front", "type": "section", "parent": "v1", "line": [0, 0, 10, 0], "label": "A", "x": 1, "y": 2, "hidden": false, "dims": false, "centerMarks": true, "tangent": false},
            {"id": "v3", "kind": "front", "type": "detail", "parent": "v2", "circle": [0, 0, 5], "scale": 2, "label": "B", "x": 1, "y": 2, "hidden": false, "dims": false},
            {"id": "v4", "kind": "right", "type": "projected", "parent": "v1", "side": "right", "x": 1, "y": 2, "hidden": true, "dims": false, "source": "part"}
          ],
          "annotations": [
            {"id": "a1", "type": "dimension", "view": "v1", "kind": "horizontal", "refs": [{"edge": "E1:side:1|E1:cap1", "at": "edge"}], "at": [0, -10], "decimals": 1, "prefix": "2X "},
            {"id": "a2", "type": "note", "text": "NOTE", "at": [20, 20], "leader": [10, 10], "size": 3.5},
            {"id": "a3", "type": "centerMark", "view": "v1", "ref": {"edge": "h", "at": "edge"}},
            {"id": "a4", "type": "centerline", "view": "v1", "refs": [{"edge": "a", "at": "edge"}, {"edge": "b", "at": "edge"}]},
            {"id": "a5", "type": "holeCallout", "view": "v1", "ref": {"edge": "h", "at": "edge"}, "at": [5, 5]},
            {"id": "a6", "type": "balloon", "view": "v1", "ref": {"edge": "part1/e", "at": "edge"}, "at": [5, 5], "item": 3},
            {"id": "a7", "type": "bom", "at": [300, 20]}
          ]
        }
        """));
    }

    [Fact]
    public void RejectsDamagedNewFields()
    {
        static JsonObject ViewAt(JsonObject d, int i) => (JsonObject)((JsonArray)d["views"]!)[i]!;
        bool Bad(Action<JsonObject> patch)
        {
            var d = (JsonObject)JsonNode.Parse(SectionBaseJson)!;
            patch(d);
            return ValidateDrawing.Valid(d);
        }
        Assert.True(Bad(_ => { }));
        Assert.False(Bad(d => ViewAt(d, 1)["parent"] = "nope"));
        Assert.False(Bad(d => ViewAt(d, 1).Remove("line")));
        Assert.False(Bad(d => ViewAt(d, 1)["line"] = JsonNode.Parse("[0,0,0,0]")));
        Assert.False(Bad(d => ViewAt(d, 1)["type"] = "cutaway"));
        Assert.False(Bad(d => ViewAt(d, 1)["scale"] = 0));
        Assert.False(Bad(d => d["projection"] = "second"));
        Assert.False(Bad(d => d["sheet"] = "B5"));
        Assert.False(Bad(d => d["annotations"] = JsonNode.Parse("""[{"id":"a","type":"dimension","view":"v1","kind":"diameter","refs":[],"at":[0,0]}]""")));
        Assert.False(Bad(d => d["annotations"] = JsonNode.Parse("""[{"id":"a","type":"note","text":"x","at":[0,0],"view":"nope"}]""")));
        Assert.False(Bad(d => d["annotations"] = JsonNode.Parse("""[{"id":"a","type":"sticker","at":[0,0]}]""")));
        Assert.False(Bad(d => d["annotations"] = JsonNode.Parse("""[{"id":"a","type":"note","text":"x","at":[0]}]""")));
        // Views made from each other in a loop could never be drawn.
        Assert.False(Bad(d => { ViewAt(d, 0)["type"] = "projected"; ViewAt(d, 0)["parent"] = "v2"; ViewAt(d, 0)["side"] = "left"; }));
        Assert.False(Bad(d => ((JsonArray)d["views"]!).Add(JsonNode.Parse("""{"id":"v3","kind":"front","type":"detail","parent":"v3","circle":[0,0,5],"x":0,"y":0,"hidden":false,"dims":false}"""))));
    }
}
