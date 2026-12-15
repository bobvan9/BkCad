// Ported from reference/everything/src/parametric/tests/drawing-tables.test.ts (AGPL-3.0-only).
// Bill of materials and cut list tables, balloons and their numbering, automatic balloon
// placement, and the drawing data they add (validated on open). The assistant tool spec test
// awaits the port of the assistant module.

using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using BkCad.Parametric.Drawing;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BomRow = BkCad.Parametric.Drawing.BomRow;

namespace BkCad.Parametric.Tests;

public class DrawingTablesTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static string C(params int[] cps) => string.Concat(cps.Select(c => ((char)c).ToString()));

    private static string F1(double v) => v.ToString("F1", Inv);

    private static List<BomRow> Rows() => new()
    {
        new() { Item = 1, Name = "Base plate", Material = "Steel", Qty = 1, Prefixes = new() { "c1#" } },
        new() { Item = 2, Name = "Pin", Material = "", Qty = 3, Prefixes = new() { "c2#", "c3#", "c4#" } },
    };

    private static EdgeInfo Edge() => new()
    {
        Name = "c2#e1", Type = "line", A = new Vec3(0, 0, 0), B = new Vec3(20, 0, 0), Mid = new Vec3(10, 0, 0),
        Length = 20, Faces = new List<int> { 0, 1 }, Dir = new Vec3(1, 0, 0),
    };

    // ---------- tables ----------

    [Fact]
    public void LaysOutABillOfMaterialsWithFixedColumnWidthsTheHeaderFirst()
    {
        var rows = Rows();
        var t = Tables.BomTable(rows);
        Assert.Equal(new[] { "ITEM NO.", "PART NUMBER", "MATERIAL", "QTY." }, t.Header.ToArray());
        Assert.Equal(new[] { new[] { "1", "Base plate", "Steel", "1" }, new[] { "2", "Pin", "", "3" } }, t.Rows.ToArray());
        var (w, h) = Tables.TableSize(t);
        Assert.Equal(126.0, w);
        Assert.Equal(3 * Tables.TABLE_ROW_H, h);
        // The same width whatever the rows hold (a table on the title block keeps its place).
        var longRow = new BomRow { Item = rows[0].Item, Name = "A much longer part number than the column holds", Material = rows[0].Material, Qty = rows[0].Qty, Prefixes = rows[0].Prefixes };
        Assert.Equal(126.0, Tables.TableSize(Tables.BomTable(new List<BomRow> { longRow })).W);
        var L = Tables.LayoutTable(t, new Vec2(100, 50));
        Assert.Equal(new double[] { 100, 50, 226, 50 + 3 * Tables.TABLE_ROW_H }, L.Box);
        Assert.Equal(new double[] { 100, 116, 168, 212, 226 }, L.Cols.ToArray());
        Assert.Equal(new double[] { 50, 56, 62, 68 }, L.Rows.ToArray());
        TableCell Cell(string s) => L.Texts.Find(x => x.S == s)!;
        // Header centred and bold; item numbers and quantities centred, names from the left.
        var head = Cell("PART NUMBER");
        Assert.Equal(142.0, head.X);
        Assert.Equal("middle", head.Anchor);
        Assert.True(head.Bold);
        var name = Cell("Base plate");
        Assert.Equal("start", name.Anchor);
        Assert.False(name.Bold);
        H.CloseTo(117.2, name.X, 6);
        Assert.True(name.Y > 56);
        Assert.True(name.Y < 62);
        var qty = Cell("3");
        Assert.Equal(219.0, qty.X);
        Assert.Equal("middle", qty.Anchor);
    }

    [Fact]
    public void PlacesATableOnTheTitleBlockByItsBottomRightCornerGrowingUpward()
    {
        var t = Tables.BomTable(Rows());
        Assert.Equal(new Vec2(400 - 126, 255 - 18), Tables.TableOrigin(t, new Vec2(400, 255), "bottomRight"));
        Assert.Equal(new double[] { 274, 237, 400, 255 }, Tables.LayoutTable(t, new Vec2(400, 255), "bottomRight").Box);
        Assert.Equal(new Vec2(10, 10), Tables.TableOrigin(t, new Vec2(10, 10)));
    }

    [Fact]
    public void ShrinksLongValuesToFitTheirCellThenCutsThemShort()
    {
        Assert.Equal(("Pin", 2.5), Tables.FitCell("Pin", 40, 2.5));
        var f = Tables.FitCell("A rather long name", 20, 2.5);
        Assert.True(f.Size < 2.5);
        Assert.True(Pdf.TextWidth(f.S, f.Size) <= 20 + 1e-9);
        var g = Tables.FitCell("An extremely long part name that cannot fit in the cell at all", 20, 2.5);
        Assert.True(g.S.EndsWith(C(0x2026)));
        Assert.True(Pdf.TextWidth(g.S, g.Size) <= 20 + 1e-9);
    }

    [Fact]
    public void WritesAValueCutShortWithAnEllipsisThatDxfCanShow()
    {
        var items = new List<Item>();
        Tables.DrawTable(items, Tables.BomTable(new List<BomRow>
        {
            new() { Item = 1, Name = "A very long part number that cannot fit in its cell at all, not even in the smallest legible text", Material = "Steel", Qty = 1, Prefixes = new() },
        }), new Vec2(10, 10));
        var text = Dxf.ToDxf(items, 297, 210);
        Assert.Matches((char)10 + "A very long part.*[.][.][.]" + (char)10, text);
        Assert.DoesNotMatch((char)10 + "A very long part.*[?]" + (char)10, text);
    }

    [Fact]
    public void MakesTheCutListTableFromTheCutListRows()
    {
        static WeldMemberInfo M(string feature, string member, double length, double a1, double a2) => new()
        {
            Feature = feature, Member = member, Group = 0, Standard = "iso", Profile = "squareTube", Size = "40x40x3",
            Desc = "SQ TUBE 40 x 40 x 3", Length = length, Angle1 = a1, Angle2 = a2, Volume = length * 444, Area = 444,
        };
        var list = Weldments.WeldmentCutList(new PartDocument(), new[]
        {
            M("M1", "s/a", 440, 45, 45), M("M1", "s/b", 240, 45, 45), M("M1", "s/c", 440, 45, 45), M("M1", "s/d", 240, 45, 45),
        });
        var r = Weldments.CutListRows(list, UnitSystem.MMGS, 1);
        var t = Tables.CutListTable(r.Rows.Select(x => x.ToArray()).ToList(), "mm");
        Assert.Equal(new[] { "ITEM NO.", "QTY.", "DESCRIPTION", "LENGTH (mm)", "ANGLE1", "ANGLE2" }, t.Header.ToArray());
        var deg = C(0xB0);
        Assert.Equal(new[]
        {
            new[] { "1", "2", "SQ TUBE 40 x 40 x 3", "440.0", "45.00" + deg, "45.00" + deg },
            new[] { "2", "2", "SQ TUBE 40 x 40 x 3", "240.0", "45.00" + deg, "45.00" + deg },
        }, t.Rows.ToArray());
        Assert.Equal(6, t.Widths.Length);
        Assert.True(Tables.TableSize(t).W <= 170);
    }

    [Fact]
    public void DrawsTheTableAValueMissingFromTheSourceAsANoteAndBothAreBoxesToPick()
    {
        var d = new DrawingDoc
        {
            Sheet = "A3", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "", Views = new(),
            Annotations = new List<DrawingAnnotation>
            {
                new DrawingBom { Id = "a1", At = new double[] { 410, 255 }, Anchor = "bottomRight" },
                new DrawingCutList { Id = "a2", At = new double[] { 20, 20 } },
            },
        };
        var rows = Rows();
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult>(), new SheetInfo
        {
            PartName = "A", Material = "", Units = "mm", Date = "", FormatLength = F1,
            Table = a => a is DrawingBom ? Tables.BomTable(rows) : null,
        });
        var svg = Sheet.ToSvg(s.Items, s.W, s.H);
        Assert.Contains(">PART NUMBER<", svg);
        Assert.Contains(">Base plate<", svg);
        Assert.Contains("CUT LIST? (no structural members)", svg);
        Assert.Equal(new double[] { 284, 237, 410, 255 }, s.Annos.Find(a => a.Id == "a1")!.Box);
        Assert.NotNull(s.Annos.Find(a => a.Id == "a2"));
        Assert.Empty(s.Warnings);
    }

    [Fact]
    public void ContinuesATableTooTallForTheSheetInColumnsToItsLeftEachWithTheHeaderAllOnTheSheet()
    {
        var many = Enumerable.Range(0, 60).Select(i => new BomRow { Item = i + 1, Name = $"Part {i + 1}", Material = "", Qty = 1, Prefixes = new() { $"c{i}#" } }).ToList();
        var d = new DrawingDoc
        {
            Sheet = "A3", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "", Views = new(),
            Annotations = new List<DrawingAnnotation> { new DrawingBom { Id = "a1", At = new double[] { 410, 255 }, Anchor = "bottomRight" } },
        };
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult>(), new SheetInfo
        {
            PartName = "A", Material = "", Units = "mm", Date = "", FormatLength = F1,
            Table = _ => Tables.BomTable(many),
        });
        var texts = s.Items.Where(it => it.T == "text").ToList();
        // Every row once, the header in each column, everything inside the border.
        for (var i = 1; i <= 60; i++) Assert.Single(texts.Where(x => x.Text == $"Part {i}"));
        Assert.Equal(2, texts.Count(x => x.Text == "PART NUMBER"));
        foreach (var x in texts) Assert.True(x.Y > 10);
        var box = s.Annos.Find(a => a.Id == "a1")!.Box;
        Assert.True(box[1] >= 10);
        Assert.True(box[0] >= 10);
        Assert.Equal(410.0, box[2]);
        Assert.Equal(255.0, box[3]);
        // Item 1 is in the first column (on the right), the last item in the one left of it, both standing on the title block.
        var first = texts.Find(x => x.Text == "Part 1")!;
        var last = texts.Find(x => x.Text == "Part 60")!;
        Assert.True(last.X < first.X - Tables.TableSize(Tables.BomTable(many)).W);
        Assert.Empty(s.Warnings);
        var parts = Tables.SplitTable(Tables.BomTable(many), new Vec2(410, 255), "bottomRight", new SheetRoom { Top = 10, Bottom = 287, Left = 10, Right = 410 });
        Assert.Equal(2, parts.Parts.Count);
        Assert.Equal("Part 1", parts.Parts[0].T.Rows[0][1]);
        Assert.True(parts.Parts.All(p => Tables.TableSize(p.T).H <= 245));
        Assert.True(parts.Fits);
    }

    [Fact]
    public void SaysInRedAndAsAWarningWhenATableDoesNotFitOnTheSheetEvenSplit()
    {
        var many = Enumerable.Range(0, 400).Select(i => new BomRow { Item = i + 1, Name = $"Part {i + 1}", Material = "", Qty = 1, Prefixes = new() }).ToList();
        var d = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "", Views = new(),
            Annotations = new List<DrawingAnnotation> { new DrawingBom { Id = "a1", At = new double[] { 287, 168 }, Anchor = "bottomRight" } },
        };
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult>(), new SheetInfo
        {
            PartName = "A", Material = "", Units = "mm", Date = "", FormatLength = F1,
            Table = _ => Tables.BomTable(many),
        });
        Assert.Equal(new[] { "The bill of materials does not fit on this sheet: use a larger sheet." }, s.Warnings.ToArray());
        var note = s.Items.First(it => it.T == "text" && it.Text.Contains("DOES NOT FIT"));
        Assert.NotNull(note.Color);
        Assert.True(note.X >= 10);
        Assert.True(note.X + Pdf.TextWidth(note.Text, note.Size) <= 287 + 1e-9);
        Assert.True(note.Y > 10);
    }

    // ---------- balloons ----------

    [Fact]
    public void NumbersABalloonFromTheBillOfMaterialsRowOfTheComponentItsEdgeBelongsTo()
    {
        var rows = Rows();
        Assert.Equal(1, Tables.ItemOfEdge("c1#E1:cap0|E1:side:1", rows)!.Value);
        Assert.Equal(2, Tables.ItemOfEdge("c3#E1:cap1", rows)!.Value);
        Assert.Null(Tables.ItemOfEdge("c9#E1:cap1", rows));
        // A component id that starts like another's is not taken for it.
        Assert.Null(Tables.ItemOfEdge("c11#E1:cap1", rows));
    }

    [Fact]
    public void EndsItsLeaderOnTheMiddleOfALineOnACircleTowardTheBalloonOrOnAnArcsMiddle()
    {
        Assert.Equal(new Vec2(5, 0), Tables.BalloonTip(new Geo { Kind = "line", A = new Vec2(0, 0), B = new Vec2(10, 0) }, new Vec2(50, 50)));
        var tip = Tables.BalloonTip(new Geo { Kind = "circle", C = new Vec2(0, 0), R = 5, Full = true, A = new Vec2(5, 0), B = new Vec2(5, 0), M = new Vec2(-5, 0) }, new Vec2(0, 20));
        H.CloseTo(0, tip.X, 9);
        H.CloseTo(5, tip.Y, 9);
        Assert.Equal(new Vec2(0, -5), Tables.BalloonTip(new Geo { Kind = "circle", C = new Vec2(0, 0), R = 5, Full = false, A = new Vec2(5, 0), B = new Vec2(-5, 0), M = new Vec2(0, -5) }, new Vec2(0, 20)));
    }

    [Fact]
    public void EndsALeaderAttachedToALineWhereItWasAttached()
    {
        Assert.Equal(new Vec2(8, 0), Tables.BalloonTip(new Geo { Kind = "line", A = new Vec2(0, 0), B = new Vec2(10, 0) }, new Vec2(50, 50), 0.8));
        Assert.Equal(new Vec2(0, 0), Tables.BalloonTip(new Geo { Kind = "line", A = new Vec2(0, 0), B = new Vec2(10, 4) }, new Vec2(50, 50), 0));
        // On the sheet: the view's 20 long edge runs from x 90 to 110.
        var d = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "",
            Views = new() { new DrawingView { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = false, Dims = false, Source = "assembly" } },
            Annotations = new List<DrawingAnnotation>
            {
                new DrawingBalloon { Id = "a1", View = "v1", Ref = new DrawingRef { Edge = "c2#e1", At = "edge" }, At = new double[] { 30, -30 }, T = 0.8 },
            },
        };
        var pr = new ProjectionResult { Id = "k", Visible = new() { "M0 0L20 0" }, Hidden = new(), Bounds = new double[] { 0, -10, 20, 0 } };
        var edges = new List<EdgeInfo> { Edge() };
        var rows = Rows();
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = pr }, new SheetInfo
        {
            PartName = "A", Material = "", Units = "mm", Date = "", FormatLength = F1,
            Edges = _ => edges, ItemOf = (_, edge) => Tables.ItemOfEdge(edge, rows),
        });
        var dot = s.Items.Find(i => i.T == "circle" && i.R == 0.3)!;
        H.CloseTo(106, dot.Cx, 9);
    }

    [Fact]
    public void DrawsTheNumberInACircleWithALeaderToADotOnTheEdge()
    {
        var items = new List<Item>();
        var box = Tables.DrawBalloon(items, "12", new Vec2(50, 50), new Vec2(70, 50));
        var R = Tables.BALLOON_R;
        Assert.Equal(new double[] { 50 - R, 50 - R, 50 + R, 50 + R }, box);
        Assert.Equal(2, items.Count(it => it.T == "circle"));
        var text = items.Find(it => it.T == "text")!;
        Assert.Equal("12", text.Text);
        Assert.Equal(50.0, text.X);
        Assert.Equal("middle", text.Anchor);
        // The leader starts on the circle.
        var leader = items.Find(it => it.T == "line")!;
        H.CloseTo(50 + R, leader.X1, 9);
        Assert.Equal(70.0, leader.X2);
        // A long number shrinks to stay inside the circle.
        var more = new List<Item>();
        Tables.DrawBalloon(more, "1234", new Vec2(0, 0), null);
        var t2 = more.Find(it => it.T == "text")!;
        Assert.True(Pdf.TextWidth("1234", t2.Size) < 2 * R);
        Assert.False(more.Any(it => it.T == "line"));
    }

    [Fact]
    public void DrawsBalloonsOnTheSheetWithTheItemNumberOfTheirEdgeOrARedQuestionMark()
    {
        var d = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "",
            Views = new() { new DrawingView { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = false, Dims = false, Source = "assembly" } },
            Annotations = new List<DrawingAnnotation>
            {
                new DrawingBalloon { Id = "a1", View = "v1", Ref = new DrawingRef { Edge = "c2#e1", At = "edge" }, At = new double[] { 30, -30 } },
                new DrawingBalloon { Id = "a2", View = "v1", Ref = new DrawingRef { Edge = "gone#e1", At = "edge" }, At = new double[] { -30, -30 } },
                new DrawingBalloon { Id = "a3", View = "v1", Ref = new DrawingRef { Edge = "c2#e1", At = "edge" }, At = new double[] { 30, 30 }, Item = 7 },
            },
        };
        var pr = new ProjectionResult { Id = "k", Visible = new() { "M0 0L20 0" }, Hidden = new(), Bounds = new double[] { 0, -10, 20, 0 } };
        var edges = new List<EdgeInfo> { Edge() };
        var rows = Rows();
        var s = Sheet.BuildSheet(d, new Dictionary<string, ProjectionResult> { ["v1"] = pr }, new SheetInfo
        {
            PartName = "A", Material = "", Units = "mm", Date = "", FormatLength = F1,
            Edges = _ => edges, ItemOf = (_, edge) => Tables.ItemOfEdge(edge, rows),
        });
        var texts = s.Items.Where(it => it.T == "text" && it.Anchor == "middle" && it.Size <= 3.5).ToList();
        Assert.Null(texts.Find(t => t.Text == "2")!.Color);
        Assert.Equal("#d32f2f", texts.Find(t => t.Text == "?")!.Color);
        Assert.NotNull(texts.Find(t => t.Text == "7"));
        Assert.Equal(new[] { "a1", "a2", "a3" }, s.Annos.Select(a => a.Id).ToArray());
    }

    private static Prim Line(string edge, double ax, double ay, double bx, double by)
        => new() { Edge = edge, Kind = "line", A = new Vec2(ax, ay), B = new Vec2(bx, by) };

    [Fact]
    public void PlacesAutomaticBalloonsOutsideTheViewApartOnePerRowItShows()
    {
        var prims = new List<Prim>
        {
            Line("c1#a", 0, 0, 100, 0), Line("c1#b", 100, 0, 100, 50), Line("c1#c", 100, 50, 0, 50), Line("c1#d", 0, 50, 0, 0),
            Line("c2#a", 40, 20, 60, 20), Line("c2#b", 60, 20, 60, 30),
            Line("c3#a", 45, 22, 55, 22),
        };
        var rows = Rows();
        var bounds = new double[] { 0, 0, 100, 50 };
        var plan = Tables.AutoBalloons(prims, rows, bounds, 1);
        Assert.Equal(new[] { 1, 2 }, plan.Select(p => p.Item).OrderBy(x => x).ToArray());
        foreach (var p in plan)
        {
            var inside = p.At.X > -10 && p.At.X < 110 && p.At.Y > -10 && p.At.Y < 60;
            Assert.False(inside);
            Assert.True(rows.Find(r => r.Item == p.Item)!.Prefixes.Any(x => p.Ref.Edge.StartsWith(x, StringComparison.Ordinal)));
            Assert.Equal("edge", p.Ref.At);
        }
        Assert.True(double.Hypot(plan[0].At.X - plan[1].At.X, plan[0].At.Y - plan[1].At.Y) >= 2 * Tables.BALLOON_R);
        // Items already ballooned are skipped; rows the view does not show get none.
        Assert.Equal(new[] { 2 }, Tables.AutoBalloons(prims, rows, bounds, 1, new HashSet<int> { 1 }).Select(p => p.Item).ToArray());
        Assert.Equal(new[] { 1 }, Tables.AutoBalloons(prims.GetRange(0, 4), rows, bounds, 1).Select(p => p.Item).ToArray());
        // Many components close together are spread around the view.
        var many = Enumerable.Range(0, 8).Select(i => new BomRow { Item = i + 1, Name = $"P{i}", Qty = 1, Prefixes = new() { $"k{i}#" } }).ToList();
        var crowded = many.Select((_, i) => Line($"k{i}#e", 50 + i * 0.1, 0, 50 + i * 0.1, 1)).ToList();
        var spread = Tables.AutoBalloons(crowded, many, bounds, 1);
        Assert.Equal(8, spread.Count);
        for (var i = 0; i < spread.Count; i++)
            for (var j = i + 1; j < spread.Count; j++)
                Assert.True(double.Hypot(spread[i].At.X - spread[j].At.X, spread[i].At.Y - spread[j].At.Y) > 2 * Tables.BALLOON_R);
    }

    // ---------- drawing data ----------

    private const string BaseDrawingJson = """{"sheet":"A4","landscape":true,"scale":1,"title":"","drawnBy":"","notes":"","views":[{"id":"v1","kind":"front","x":100,"y":100,"hidden":true,"dims":true}]}""";

    [Fact]
    public void AcceptsFlatPatternViewsCutListsAnchoredTablesAndExplodedAssemblyViews()
    {
        Assert.True(ValidateDrawing.Valid(JsonNode.Parse("""
        {
          "sheet": "A4", "landscape": true, "scale": 1, "title": "", "drawnBy": "", "notes": "",
          "views": [
            {"id": "v1", "kind": "front", "x": 100, "y": 100, "hidden": true, "dims": true},
            {"id": "v2", "kind": "front", "type": "flat", "x": 1, "y": 2, "hidden": false, "dims": true, "scale": 0.5},
            {"id": "v3", "kind": "front", "type": "detail", "parent": "v2", "circle": [0, 0, 5], "x": 1, "y": 2, "hidden": false, "dims": false},
            {"id": "v4", "kind": "isometric", "x": 1, "y": 2, "hidden": false, "dims": false, "source": "assembly:exploded"}
          ],
          "annotations": [
            {"id": "a1", "type": "bom", "at": [400, 255], "anchor": "bottomRight"},
            {"id": "a2", "type": "cutList", "at": [10, 10]},
            {"id": "a3", "type": "cutList", "at": [10, 10], "anchor": "bottomRight"},
            {"id": "a4", "type": "balloon", "view": "v1", "ref": {"edge": "c1#E1:cap0", "at": "edge"}, "at": [0, 0]}
          ]
        }
        """)));
    }

    [Fact]
    public void RejectsDamagedDrawingData()
    {
        bool Bad(Action<JsonObject> patch)
        {
            var d = (JsonObject)JsonNode.Parse(BaseDrawingJson)!;
            patch(d);
            return ValidateDrawing.Valid(d);
        }
        void Views(JsonObject d, string json) => d["views"] = JsonNode.Parse(json);
        void Annos(JsonObject d, string json) => d["annotations"] = JsonNode.Parse(json);
        // A flat view made from another view, or a projected view made from a flat one.
        Assert.False(Bad(d => Views(d, """[{"id":"v1","kind":"front","x":100,"y":100,"hidden":true,"dims":true},{"id":"v2","kind":"front","type":"flat","parent":"v1","x":0,"y":0,"hidden":false,"dims":true}]""")));
        Assert.False(Bad(d => Views(d, """[{"id":"v1","kind":"front","x":100,"y":100,"hidden":true,"dims":true},{"id":"v2","kind":"front","type":"flat","x":0,"y":0,"hidden":false,"dims":true},{"id":"v3","kind":"right","type":"projected","parent":"v2","side":"right","x":0,"y":0,"hidden":false,"dims":false}]""")));
        Assert.False(Bad(d => Annos(d, """[{"id":"a","type":"cutList","at":[0]}]""")));
        Assert.False(Bad(d => Annos(d, """[{"id":"a","type":"cutList","at":[0,0],"anchor":"middle"}]""")));
        Assert.False(Bad(d => Annos(d, """[{"id":"a","type":"bom","at":[0,0],"anchor":"topRight"}]""")));
        Assert.False(Bad(d => Annos(d, """[{"id":"a","type":"balloon","view":"v1","ref":{"edge":"e","at":"edge"},"at":[0,0],"item":0}]""")));
        Assert.False(Bad(d => Annos(d, """[{"id":"a","type":"balloon","ref":{"edge":"e","at":"edge"},"at":[0,0]}]""")));
        Assert.False(Bad(d => Annos(d, """[{"id":"a","type":"balloon","view":"v1","ref":{"edge":"e","at":"edge"},"at":[0,0],"t":1.5}]""")));
        Assert.False(Bad(d => Annos(d, """[{"id":"a","type":"balloon","view":"v1","ref":{"edge":"e","at":"edge"},"at":[0,0],"t":"0.5"}]""")));
        Assert.True(Bad(d => Annos(d, """[{"id":"a","type":"balloon","view":"v1","ref":{"edge":"e","at":"edge"},"at":[0,0],"t":0.25}]""")));
    }

    [Fact]
    public void KeepsAnAssemblysDrawingWhenTheAssemblyIsOpenedAndRejectsADamagedOne()
    {
        var doc = AssemblyModel.NewAssembly("Asm");
        doc.Drawing = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "",
            Views = new() { new DrawingView { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = true, Dims = true, Source = "assembly" } },
            Annotations = new List<DrawingAnnotation> { new DrawingBom { Id = "a1", At = new double[] { 10, 10 } } },
        };
        var raw = JsonNode.Parse(Document.SerializeDocument(doc))!;
        var back = AssemblyModel.ValidateAssembly(JsonNode.Parse(raw.ToJsonString()));
        Assert.Equal(ParametricJson.Serialize(doc.Drawing), ParametricJson.Serialize(back.Drawing));
        var plain = AssemblyModel.ValidateAssembly(JsonNode.Parse(Document.SerializeDocument(AssemblyModel.NewAssembly("Asm"))));
        Assert.Null(plain.Drawing);
        var damaged = JsonNode.Parse(raw.ToJsonString())!.AsObject();
        damaged["drawing"]!["sheet"] = "B7";
        var ex = Assert.ThrowsAny<Exception>(() => AssemblyModel.ValidateAssembly(damaged));
        Assert.Contains("The assembly file is damaged (invalid drawing).", ex.Message);
    }

    [Fact]
    public void KeepsRoomAboveTheTitleBlockForATableWhenLayingOutTheStandardViews()
    {
        var sheet = (W: 420.0, H: 297.0);
        var plain = Sheet.StandardLayout(sheet, new Vec3(0, 0, 0), new Vec3(200, 100, 80));
        var kept = Sheet.StandardLayout(sheet, new Vec3(0, 0, 0), new Vec3(200, 100, 80), 32 + 40);
        Assert.True(kept.Scale <= plain.Scale);
        // Default: as before.
        var withDefault = Sheet.StandardLayout(sheet, new Vec3(0, 0, 0), new Vec3(200, 100, 80), 32);
        Assert.Equal(plain.Scale, withDefault.Scale);
        Assert.Equal(ParametricJson.Serialize(plain.Views), ParametricJson.Serialize(withDefault.Views));
    }
}
