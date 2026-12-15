// Ported from reference/everything/src/parametric/tests/drawing.test.ts (AGPL-3.0-only).
// Sheet layout, SVG/PDF rendering, the PDF writer, SVG path parsing and Helvetica text widths.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BkCad.Parametric.Drawing;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class DrawingSheetTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string BS = ((char)92).ToString();
    private static readonly string QT = ((char)34).ToString();

    private static string C(params int[] cps) => string.Concat(cps.Select(c => ((char)c).ToString()));

    private static SheetInfo Info(
        string partName = "Plate", string material = "Steel", string units = "mm", string date = "2026-10-12",
        Func<double, string>? formatLength = null, Func<string, List<EdgeInfo>>? edges = null, AnnoFormat? format = null,
        Func<string, HoleSpec?>? holeOf = null, Func<DrawingAnnotation, TableSpec?>? table = null, Func<string, string, int?>? itemOf = null)
        => new()
        {
            PartName = partName, Material = material, Units = units, Date = date,
            FormatLength = formatLength ?? (v => v.ToString("F1", Inv)),
            Edges = edges, Format = format, HoleOf = holeOf, Table = table, ItemOf = itemOf,
        };

    [Fact]
    public void ParsesSvgPathsWithAbsoluteAndRelativeCommandsAndImplicitRepeats()
    {
        var segs = SvgPath.ParseSvgPath("M 0 0 L 10 0 10 10 l -10 0 z");
        Assert.Equal(new[] { "M", "L", "L", "L", "Z" }, segs.Select(s => s.Op).ToArray());
        Assert.Equal("L", segs[3].Op);
        Assert.Equal(new double[] { 0, 10 }, segs[3].P);
        var hv = SvgPath.ParseSvgPath("M1 1H5V7h-2v-1");
        Assert.Equal(new double[] { 3, 6 }, hv[hv.Count - 1].P);
    }

    [Fact]
    public void TurnsArcsIntoCubicBeziersThatEndExactlyAtTheTarget()
    {
        var segs = SvgPath.ArcToCubics(10, 0, 10, 10, 0, false, true, -10, 0);
        Assert.Equal(2, segs.Count);
        var last = segs[segs.Count - 1];
        Assert.Equal(new double[] { -10, 0 }, last.P);
        // The midpoint of a half circle from (10,0) to (-10,0) sweeping positively is (0,10).
        var first = segs[0];
        H.CloseTo(0, first.P![0], 9);
        H.CloseTo(10, Math.Abs(first.P[1]), 9);
        Assert.True(SvgPath.ParseSvgPath("M 10 0 A 10 10 0 1 1 -10 0").Count(s => s.Op == "C") > 0);
    }

    [Fact]
    public void WritesAValidSinglePagePdfWithACrossReferenceTable()
    {
        var p = new PdfPage(297, 210);
        p.Rect(10, 10, 277, 190, new StrokeStyle { Width = 0.5 });
        p.Path("M 0 0 L 10 10", 50, 50, 2, new StrokeStyle { Width = 0.35, Dash = new double[] { 1, 1 } });
        p.Text("Hello (world)", 20, 20, 4, new TextOpts { Bold = true });
        var bytes = p.Build("Test");
        var text = Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.Contains("/MediaBox [0 0 841.89 595.28]", text);
        Assert.Contains("""(Hello \(world\)) Tj""", text);
        var m = Regex.Match(text, "startxref" + (char)10 + "([0-9]+)");
        var xref = int.Parse(m.Groups[1].Value, Inv);
        Assert.Equal("xref", text.Substring(xref, 4));
        // Every object offset in the table points at "n 0 obj".
        var offsets = Regex.Matches(text, "^([0-9]{10}) 00000 n $", RegexOptions.Multiline).Select(mm => int.Parse(mm.Groups[1].Value, Inv)).ToList();
        for (var i = 0; i < offsets.Count; i++) Assert.StartsWith($"{i + 1} 0 obj", text.Substring(offsets[i]));
    }

    [Fact]
    public void KeepsAccentedLettersAndDrawingSymbolsInTextAndTheTitle()
    {
        // WinAnsiEncoding bytes as octal escapes; characters it lacks become '?'.
        var input = "Gr" + C(0xF6, 0xDF) + "e " + C(0xD8) + "10 " + C(0xB1) + "0.5" + C(0xB0) + " " + C(0x2013) + " 5" + C(0x20AC) + " (a" + BS + "b) " + C(0x4E2D) + (char)10;
        Assert.Equal("""Gr\366\337e \33010 \2610.5\260 \226 5\200 \(a\\b\) ??""", Pdf.PdfString(input));
        var p = new PdfPage(100, 100);
        p.Text("Zo" + C(0xEB), 10, 10, 3);
        var text = Encoding.UTF8.GetString(p.Build("Gr" + C(0xF6, 0xDF) + "e"));
        Assert.Contains("""(Zo\353) Tj""", text);
        Assert.Contains("/Title <FEFF0047007200F600DF0065>", text);
        // Still pure ASCII, so the byte offsets in the cross-reference table hold.
        Assert.True(text.All(ch => ch <= 0x7f));
    }

    [Fact]
    public void ChoosesAStandardScaleThatFitsTheViews()
    {
        var sheet = Sheet.SheetDims("A4", true);
        Assert.Equal(297.0, sheet.W);
        Assert.Equal(210.0, sheet.H);
        var small = Sheet.StandardLayout(sheet, new Vec3(0, 0, 0), new Vec3(40, 20, 10));
        Assert.True(small.Scale >= 1);
        var big = Sheet.StandardLayout(sheet, new Vec3(0, 0, 0), new Vec3(800, 300, 200));
        Assert.True(big.Scale < 1);
        Assert.Equal("1:2", Sheet.ScaleLabel(0.5));
        Assert.Equal("2:1", Sheet.ScaleLabel(2));
        Assert.Equal(new double[] { 40, 10 }, Sheet.ProjectedSize("top", new Vec3(0, 0, 0), new Vec3(40, 20, 10)));
        Assert.Equal(new double[] { 10, 20 }, Sheet.ProjectedSize("right", new Vec3(0, 0, 0), new Vec3(40, 20, 10)));
    }

    [Fact]
    public void BuildsAnSvgAndPdfSheetWithViewsDimensionsAndATitleBlock()
    {
        var doc = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 1, Title = "Plate", DrawnBy = "Tester", Notes = "",
            Views = new() { new DrawingView { Id = "v1", Kind = "front", X = 100, Y = 100, Hidden = true, Dims = true } },
        };
        var proj = new Dictionary<string, ProjectionResult>
        {
            ["v1"] = new ProjectionResult
            {
                Id = "v1", Visible = new() { "M 0 0 L 40 0 L 40 -20 L 0 -20 Z" }, Hidden = new() { "M 10 0 L 10 -20" },
                Bounds = new double[] { 0, -20, 40, 0 },
            },
        };
        var sheet = Sheet.BuildSheet(doc, proj, Info());
        Assert.Equal(80.0, sheet.Frames[0].X0);
        Assert.Equal(120.0, sheet.Frames[0].X1);
        Assert.Equal(90.0, sheet.Frames[0].Y0);
        Assert.Equal(110.0, sheet.Frames[0].Y1);
        var svg = Sheet.ToSvg(sheet.Items, sheet.W, sheet.H);
        Assert.Contains("data-view=" + QT + "v1" + QT, svg);
        Assert.Contains(">40.0<", svg);
        Assert.Contains(">20.0<", svg);
        Assert.Contains("stroke-dasharray", svg);
        Assert.Contains(">Plate<", svg);
        Assert.Contains(">FRONT<", svg);
        var pdf = Encoding.UTF8.GetString(Sheet.ToPdf(sheet.Items, sheet.W, sheet.H, "Plate"));
        Assert.Contains("(Plate) Tj", pdf);
    }

    [Fact]
    public void MovesTheArrowsAndValueOfADimensionTooShortToHoldThemOutsideItsLines()
    {
        var doc = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 1, Title = "", DrawnBy = "", Notes = "",
            Views = new() { new DrawingView { Id = "v1", Kind = "front", X = 120, Y = 80, Hidden = false, Dims = true } },
        };
        // A 150 x 3 bar: the height dimension is 3 mm long on the sheet.
        var proj = new Dictionary<string, ProjectionResult>
        {
            ["v1"] = new ProjectionResult
            {
                Id = "v1", Visible = new() { "M 0 0 H 150 V -3 H 0 Z" }, Hidden = new(),
                Bounds = new double[] { 0, -3, 150, 0 },
            },
        };
        var sheet = Sheet.BuildSheet(doc, proj, Info(partName: "Bar", formatLength: v => v.ToString("F2", Inv)));
        var f = sheet.Frames[0];
        var texts = sheet.Items.Where(i => i.T == "text").ToList();
        var height = texts.First(t => t.Text == "3.00");
        var width = texts.First(t => t.Text == "150.00");
        // The long one keeps its value centred between its lines.
        Assert.Equal("middle", width.Anchor);
        H.CloseTo((f.X0 + f.X1) / 2, width.X, 9);
        // The short one's value reads upward below the lower end, clear of the span between the lines.
        var tw = Pdf.TextWidth("3.00", height.Size);
        Assert.Equal(-90.0, height.Rotate!.Value);
        Assert.Equal("end", height.Anchor);
        Assert.True(height.Y > f.Y1 + 2.4);
        Assert.True(height.Y + tw < f.Y1 + 16);
        // Its arrowheads sit outside the lines, pointing in, and do not overlap.
        var tris = sheet.Items.Where(i => i.T == "tri" && i.A![0] == f.X0 - 8).ToList();
        Assert.Equal(2, tris.Count);
        var spans = tris.Select(t => (Lo: new[] { t.A![1], t.B![1], t.C![1] }.Min(), Hi: new[] { t.A[1], t.B[1], t.C[1] }.Max()))
            .OrderBy(p => p.Lo).ToList();
        var (s1, s2) = (spans[0], spans[1]);
        Assert.True(s1.Hi <= f.Y0 + 1e-9);
        Assert.True(s2.Lo >= f.Y1 - 1e-9);
    }

    [Fact]
    public void PlacesAnAddedViewInFreeRoomClearOfTheOtherViewsTheirDimensionsAndTheTitleBlock()
    {
        var sheet = (W: 297.0, H: 210.0);
        static (ViewFrame Frame, bool Dims) Frame(string id, double x0, double y0, double x1, double y1) =>
            (new ViewFrame { Id = id, X0 = x0, Y0 = y0, X1 = x1, Y1 = y1 }, true);
        // An empty sheet: top left, with room for the height dimension left of it.
        var p = Sheet.PlaceView(sheet, 60, 40, true, Array.Empty<(ViewFrame Frame, bool Dims)>());
        double x = p.X, y = p.Y;
        Assert.True(x - 30 - 12 >= 10);
        Assert.True(y - 20 >= 10);
        Assert.True(x - 30 - 12 < 20);
        // Next to views across the top and left, not on them or on their dimensions and labels.
        var others = new[] { Frame("a", 25, 15, 125, 75), Frame("b", 25, 110, 85, 150), Frame("c", 150, 15, 200, 60) };
        var p2 = Sheet.PlaceView(sheet, 60, 40, true, others);
        double x2 = p2.X, y2 = p2.Y;
        var box = new[] { x2 - 30 - 12, y2 - 22, x2 + 32, y2 + 20 + 18 };
        foreach (var o in others)
        {
            var f = o.Frame;
            var ob = new[] { f.X0 - 12, f.Y0 - 2, f.X1 + 2, f.Y1 + 18 };
            Assert.False(box[0] < ob[2] && box[2] > ob[0] && box[1] < ob[3] && box[3] > ob[1], f.Id);
        }
        // Clear of the title block and inside the border.
        Assert.True(box[3] <= 210 - 10 - 32 || box[2] <= 297 - 10 - 170);
        Assert.True(box[2] <= 287);
        Assert.True(box[3] <= 200);
        // No room anywhere: the middle of the sheet.
        var mid = Sheet.PlaceView(sheet, 60, 40, true, new[] { Frame("all", 10, 10, 287, 200) });
        Assert.Equal(148.5, mid.X);
        Assert.Equal(105.0, mid.Y);
    }

    private static bool HasBadXml(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c)) return true;
            if (c <= 0x08 || c == 0x0b || c == 0x0c || (c >= 0x0e && c <= 0x1f)) return true;
        }
        return false;
    }

    [Fact]
    public void KeepsTheSvgWellFormedWhenATitleHoldsControlCharacters()
    {
        var doc = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = 1,
            Title = "Bra" + (char)7 + "cket " + char.ConvertFromUtf32(0x1F527) + " <A&B>" + (char)0 + ((char)0xD800),
            DrawnBy = "Tab" + (char)9 + "bed", Notes = "x" + (char)0x1b + "y", Views = new(),
        };
        var sheet = Sheet.BuildSheet(doc, new Dictionary<string, ProjectionResult>(), Info(partName: "P", formatLength: v => Js.Num(v)));
        var svg = Sheet.ToSvg(sheet.Items, sheet.W, sheet.H);
        Assert.False(HasBadXml(svg));
        Assert.Contains(">Bracket " + char.ConvertFromUtf32(0x1F527) + " &lt;A&amp;B&gt;<", svg);
        Assert.Contains(">xy<", svg);
        Assert.Contains("(Bra?cket ? <A&B>??) Tj", Encoding.UTF8.GetString(Sheet.ToPdf(sheet.Items, sheet.W, sheet.H, doc.Title)));
    }

    [Fact]
    public void FitsLongTitleBlockEntriesInsideTheirCells()
    {
        var notes = "Break all sharp edges 0.5 x 45" + C(0xB0) + ". Anodize clear after machining. Tolerances ISO 2768-mK.";
        var doc = new DrawingDoc { Sheet = "A4", Landscape = true, Scale = 1, Title = new string('T', 120), DrawnBy = "Short", Notes = notes, Views = new() };
        var sheet = Sheet.BuildSheet(doc, new Dictionary<string, ProjectionResult>(), Info(partName: "P", formatLength: v => Js.Num(v)));
        var texts = sheet.Items.Where(i => i.T == "text").ToList();
        var title = texts.First(t => t.Text.StartsWith("TTT"));
        var note = texts.First(t => t.Text.StartsWith("Break"));
        // Title cell 110 mm, notes cell 60 mm (less 3 mm padding), in Helvetica's widths.
        Assert.True(Pdf.TextWidth(title.Text, title.Size, true) <= 107);
        Assert.True(Pdf.TextWidth(note.Text, note.Size) <= 57);
        Assert.True(note.Size >= 1.8);
        Assert.True(note.Text.EndsWith(C(0x2026)));
        // Short values keep their size.
        Assert.Equal(2.8, texts.First(t => t.Text == "Short").Size);
    }

    [Fact]
    public void FitsCapitalsWhichAreWiderThanAverageInsideTheirCells()
    {
        var title = "MOUNTING BRACKET ASSEMBLY FOR LEFT WING MK2 REV";
        var notes = "BREAK ALL SHARP EDGES. DEBURR. ANODIZE BLACK";
        var doc = new DrawingDoc { Sheet = "A4", Landscape = true, Scale = 1, Title = title, DrawnBy = "", Notes = notes, Views = new() };
        var sheet = Sheet.BuildSheet(doc, new Dictionary<string, ProjectionResult>(), Info(partName: "P", formatLength: v => Js.Num(v)));
        var texts = sheet.Items.Where(i => i.T == "text").ToList();
        var t = texts.First(x => x.Text == title);
        var n = texts.First(x => x.Text == notes);
        Assert.True(Pdf.TextWidth(t.Text, t.Size, true) <= 107);
        Assert.True(Pdf.TextWidth(n.Text, n.Size) <= 57);
        // Shrunk, not cut short, while that keeps them legible.
        Assert.True(n.Size >= 1.8);
    }

    [Fact]
    public void MeasuresHelveticaText()
    {
        H.CloseTo(3.444, Pdf.TextWidth("FRONT", 1), 3);
        H.CloseTo(2.502, Pdf.TextWidth("60.00", 1), 3);
        H.CloseTo(0.944, Pdf.TextWidth("W", 1, true), 3);
    }

    [Fact]
    public void MeasuresAccentedLettersAndSymbolsAsThePdfDrawsThem()
    {
        // Helvetica's widths for the WinAnsiEncoding characters beyond ASCII.
        H.CloseTo(0.667, Pdf.TextWidth(C(0xC9), 1), 3);
        H.CloseTo(0.556, Pdf.TextWidth(C(0xE9), 1), 3);
        H.CloseTo(0.778 + 0.4 + 0.584, Pdf.TextWidth(C(0xD8, 0xB0, 0xB1), 1), 3);
        H.CloseTo(1 + 0.556 + 1, Pdf.TextWidth(C(0x2014, 0x20AC, 0x2026), 1), 3);
        H.CloseTo(0.722 + 1, Pdf.TextWidth(C(0xDC, 0xC6), 1, true), 3);
        H.CloseTo(0.611, Pdf.TextWidth(C(0xFC), 1, true), 3);
        // A character the encoding lacks is drawn, and measured, as '?'.
        H.CloseTo(Pdf.TextWidth("?", 1), Pdf.TextWidth(C(0x4E2D), 1), 6);
        H.CloseTo(Pdf.TextWidth("?", 1, true), Pdf.TextWidth(C(0x4E2D), 1, true), 6);
    }

    // Rectangle outlines the size of each view's box projection, centred on 0.
    private static Dictionary<string, ProjectionResult> BoxProjections(DrawingDoc doc, Vec3 min, Vec3 max)
    {
        var output = new Dictionary<string, ProjectionResult>();
        foreach (var v in doc.Views)
        {
            var size = Sheet.ProjectedSize(v.Kind, min, max);
            double pw = size[0], ph = size[1];
            output[v.Id] = new ProjectionResult
            {
                Id = v.Id,
                Visible = new() { $"M {Js.Num(-pw / 2)} {Js.Num(-ph / 2)} H {Js.Num(pw / 2)} V {Js.Num(ph / 2)} H {Js.Num(-pw / 2)} Z" },
                Hidden = new(),
                Bounds = new[] { -pw / 2, -ph / 2, pw / 2, ph / 2 },
            };
        }
        return output;
    }

    private static List<string> LabelsOverlappingViews(DrawingDoc doc, Dictionary<string, ProjectionResult> proj, SheetInfo info)
    {
        var sheet = Sheet.BuildSheet(doc, proj, info);
        var labels = sheet.Items.Where(i => i.T == "text" && Regex.IsMatch(i.Text, "^[A-Z]+$") && i.Size == 2.6).ToList();
        Assert.Equal(doc.Views.Count, labels.Count);
        var hits = new List<string>();
        foreach (var l in labels)
        {
            var half = Pdf.TextWidth(l.Text, l.Size) / 2;
            var x0 = l.Anchor == "start" ? l.X : l.X - half;
            var x1 = x0 + 2 * half;
            var y0 = l.Y - l.Size * 0.75;
            var y1 = l.Y;
            foreach (var f in sheet.Frames)
            {
                var v = doc.Views.Find(x => x.Id == f.Id)!;
                // A view with dimensions also owns the room they take left of and below it.
                var dims = v.Dims && v.Kind != "isometric";
                var fx0 = dims ? f.X0 - 11.5 : f.X0;
                var fy1 = dims ? f.Y1 + 10 : f.Y1;
                if (x0 < f.X1 && x1 > fx0 && y0 < fy1 && y1 > f.Y0) hits.Add($"{l.Text} over {v.Kind}");
            }
        }
        return hits;
    }

    [Fact]
    public void KeepsViewLabelsOffTheOtherViews()
    {
        var info = Info(partName: "P", formatLength: v => v.ToString("F2", Inv));
        // The Pipe Flange: a 90 x 26 disc on A4 at 1:2.
        var min = new Vec3(-45, 0, -45);
        var max = new Vec3(45, 26, 45);
        var layout = Sheet.StandardLayout(Sheet.SheetDims("A4", true), min, max);
        Assert.Equal(0.5, layout.Scale);
        var doc = new DrawingDoc
        {
            Sheet = "A4", Landscape = true, Scale = layout.Scale, Title = "", DrawnBy = "", Notes = "",
            Views = layout.Views.Select((v, i) => { var c = v.Clone(); c.Id = $"v{i + 1}"; return c; }).ToList(),
        };
        var proj = BoxProjections(doc, min, max);
        Assert.Empty(LabelsOverlappingViews(doc, proj, info));
        // Dragged right under the top view's label: the label moves above the top view.
        var top = doc.Views.First(v => v.Kind == "top");
        var front = doc.Views.First(v => v.Kind == "front");
        front.Y = top.Y + 22.5 + 12;
        front.X = top.X;
        Assert.Empty(LabelsOverlappingViews(doc, proj, info));
        var svg = Sheet.ToSvg(Sheet.BuildSheet(doc, proj, info).Items, 297, 210);
        var m = Regex.Match(svg, "<text x=" + QT + "[0-9.]+" + QT + " y=" + QT + "([0-9.]+)" + QT + "[^>]*>TOP</text>");
        var y = double.Parse(m.Groups[1].Value, Inv);
        Assert.True(y < top.Y - 22.5);
    }

    [Fact]
    public void LaysOutStandardViewsWithTheirLabelsClearOfEachOtherOnEverySheet()
    {
        var info = Info(partName: "P", formatLength: v => v.ToString("F2", Inv));
        var parts = new (Vec3 Min, Vec3 Max)[]
        {
            (new(0, 0, 0), new(40, 20, 10)), (new(-45, 0, -45), new(45, 26, 45)), (new(0, 0, 0), new(800, 300, 200)),
            (new(0, 0, 0), new(10, 120, 10)), (new(0, 0, 0), new(200, 5, 200)),
        };
        foreach (var sheet in Sheet.Sheets.Keys)
        {
            foreach (var landscape in new[] { true, false })
            {
                foreach (var (min, max) in parts)
                {
                    var layout = Sheet.StandardLayout(Sheet.SheetDims(sheet, landscape), min, max);
                    Assert.Contains(layout.Scale, Sheet.StandardScales);
                    var doc = new DrawingDoc
                    {
                        Sheet = sheet, Landscape = landscape, Scale = layout.Scale, Title = "", DrawnBy = "", Notes = "",
                        Views = layout.Views.Select((v, i) => { var c = v.Clone(); c.Id = $"v{i + 1}"; return c; }).ToList(),
                    };
                    Assert.Empty(LabelsOverlappingViews(doc, BoxProjections(doc, min, max), info));
                }
            }
        }
    }
}
