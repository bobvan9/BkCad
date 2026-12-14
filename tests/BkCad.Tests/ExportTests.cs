// Tests for the ported plot/export pipeline (plot.js, svg.js, pdf.js,
// raster.js and recordDrawing in dialogs.js). The upstream suite has no
// headless tests for these modules; these check the ported layout math and
// the shape of each output.

using System.IO.Compression;
using System.Text;
using BkCad.Core;
using BkCad.Geometry;
using BkCad.Io.Export;
using BkCad.Rendering;
using SkiaSharp;
using Xunit;

namespace BkCad.Tests;

public class ExportTests
{
    private static void Close(double expected, double actual, double eps = 1e-6) =>
        Assert.True(Math.Abs(expected - actual) <= eps, $"Expected {expected}, got {actual}");

    private static Drawing Square()
    {
        var d = new Drawing();
        d.Transaction("test", () =>
        {
            d.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
            d.Add(new LineEntity { X1 = 10, Y1 = 0, X2 = 10, Y2 = 10 });
        });
        return d;
    }

    // Plot math --------------------------------------------------------------

    [Fact]
    public void ComputesTheFitLayoutOfAnAreaOnALandscapeA4Page()
    {
        var s = new PlotSettings
        {
            Paper = "A4",
            Orientation = "landscape",
            Area = [0, 0, 100, 100],
            Margins = 10,
            Units = "mm",
        };
        var plot = Plot.ComputePlot(s);
        Close(297, plot.PageW);
        Close(210, plot.PageH);
        Close(10, plot.Printable.X);
        Close(277, plot.Printable.W);
        Close(190, plot.Printable.H);
        Close(1.9, plot.Scale);
        Assert.Equal("1.9:1", plot.ScaleText);
        // Centered: the 190 mm square sits between the 277 x 190 printable box edges.
        Close(53.5, plot.Transform[4]);
        Close(10, plot.Transform[5]);
        Close(200, plot.TransformDown[5]);
        Close(53.5, plot.Clip.X);
        Close(10, plot.ClipDown.Y);
    }

    [Fact]
    public void ResolvesAStandardScaleAndTrueScaleText()
    {
        var (paper, drawing) = Plot.StandardScale(0.25, "mm");
        Close(1, paper);
        Close(5, drawing);
        Assert.Equal("1:4", Plot.ScaleText(0.25));
        // 1 in on paper = 200 units at the fit scale of 0.25 mm per unit.
        var (p2, d2) = Plot.StandardScale(0.25, "in");
        Close(25.4, p2);
        Close(200, d2);
    }

    [Fact]
    public void HonorsPaperAliasesAndOrientation()
    {
        Assert.Equal("ANSI-A", Plot.FindPaper("letter")!.Id);
        Assert.Equal("TABLOID", Plot.FindPaper("Ledger")!.Id);
        var (w, h) = Plot.PageSize(new PlotSettings { Paper = "A4", Orientation = "portrait" });
        Close(210, w);
        Close(297, h);
        (w, h) = Plot.PageSize(new PlotSettings());
        Close(210, w);
        Close(297, h);
    }

    [Fact]
    public void MapsLineweightZeroToTheThinnestPrintableLine()
    {
        Close(Plot.ThinMm, Plot.LineweightMm(0));
        Close(0.25, Plot.LineweightMm(-1));
        Close(0.3, Plot.LineweightMm(30));
        Close(Plot.UniformMm, Plot.LineweightMm(30, ignore: true));
        Close(Plot.ThinMm, Plot.LineweightMm(1)); // never below THIN_MM
    }

    [Fact]
    public void BuildsDashArraysThatStartOnADash()
    {
        var dot = Plot.DashArray([5, -3, 0, -3])!;
        Assert.Equal(new[] { 5.0, 3.0, 0.0, 3.0 }, dot.Array);
        Assert.True(dot.HasDot);
        Assert.Equal(0, dot.Offset);
        // A gap-first pattern is rotated and phased so the array starts on a dash.
        var gap = Plot.DashArray([-2, 5, -3])!;
        Assert.Equal(new[] { 5.0, 5.0 }, gap.Array);
        Close(8, gap.Offset);
        Assert.False(gap.HasDot);
        Assert.Null(Plot.DashArray([]));
        Assert.Null(Plot.DashArray([5]));
    }

    [Fact]
    public void ChoosesInkForMonochromeAndDarkBackgrounds()
    {
        var red = new DisplayStyle { Rgb = new Rgb(255, 0, 0), Aci7 = false };
        Assert.Equal(new Rgb(255, 0, 0), Plot.PlotColor(red, new PlotSettings()));
        Assert.Equal(new Rgb(0, 0, 0), Plot.PlotColor(red, new PlotSettings { Monochrome = true }));
        Assert.Equal(new Rgb(255, 255, 255),
            Plot.PlotColor(red, new PlotSettings { Monochrome = true, Background = "#1f242c" }));
        Assert.Equal(new Rgb(255, 0, 0), Plot.PlotColor(red, new PlotSettings { Background = "#ffffff" }));
        Assert.Null(Plot.ParseBackground("transparent"));
        Assert.Equal(new Rgb(31, 36, 44), Plot.ParseBackground("#1f242c"));
    }

    [Fact]
    public void ScalesExportToleranceWithTheOutputKind()
    {
        double[] area = [0, 0, 200, 100];
        Close(0.01, Plot.ExportTolerance("pdf", area, 2400));
        Close(200.0 / 4800, Plot.ExportTolerance("png", area, 2400));
        Close(0.05, Plot.ExportTolerance("png", area, 100)); // max(4000, 2w) floor
    }

    [Fact]
    public void RecordsTheDrawingInDrawOrderWithPlotSettings()
    {
        var d = Square();
        var index = new SpatialIndex(d);
        var items = PlotRecord.RecordDrawing(d, index);
        Assert.Equal(2, items.Count);
        var first = Assert.IsType<LineItem>(items[0]);
        Assert.Equal(new[] { 0.0, 0.0, 10.0, 0.0 }, first.Pts);
        Assert.Equal(new Rgb(0, 0, 0), first.Style.Rgb);
        Assert.True(first.Style.Aci7);
        // An area limits the search.
        var inner = PlotRecord.RecordDrawing(d, index, area: [9.5, 2, 11, 3]);
        Assert.Single(inner);
    }

    [Fact]
    public void AreaForFollowsTheMode()
    {
        var d = Square();
        var index = new SpatialIndex(d);
        double[] Camera() => [-5, -5, 5, 5];
        Assert.Equal([-5.0, -5.0, 5.0, 5.0], PlotRecord.AreaFor("display", null, Camera, index));
        Assert.Equal([1.0, 2.0, 3.0, 4.0], PlotRecord.AreaFor("window", [1, 2, 3, 4], Camera, index));
        Assert.Equal(index.Extents()!, PlotRecord.AreaFor("extents", null, Camera, index));
    }

    // SVG --------------------------------------------------------------------

    [Fact]
    public void ExportsSvgInDrawingModeWithQuantizedRelativePaths()
    {
        var d = Square();
        var items = PlotRecord.RecordDrawing(d, new SpatialIndex(d));
        var svg = SvgExport.ExportSvg(items, new PlotSettings { Area = [0, 0, 10, 10], Width = 1600 });
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", svg);
        Assert.Contains("width=\"1600\" height=\"1600\" viewBox=\"0 0 10.4 10.4\"", svg);
        // The lower-left corner (0,0) maps to the 0.2 mm margin and y is flipped;
        // both lines share one path (same style), one subpath each.
        Assert.Contains("d=\"M0.2 10.2l10 0M10.2 10.2l0 -10", svg);
        Assert.Contains("stroke=\"#000000\"", svg);
        Assert.Contains("stroke-width=\"0.00614", svg);
        Assert.EndsWith("</svg>\n", svg);
    }

    [Fact]
    public void ExportsSvgPaperModeInWholeMillimetresWithAClip()
    {
        var d = Square();
        var items = PlotRecord.RecordDrawing(d, new SpatialIndex(d));
        var svg = SvgExport.ExportSvg(items, new PlotSettings { Paper = "A4", Area = [0, 0, 10, 10] });
        Assert.Contains("width=\"210mm\" height=\"297mm\" viewBox=\"0 0 210 297\"", svg);
        Assert.Contains("<clipPath id=\"plot-clip\">", svg);
        Assert.Contains("clip-path=\"url(#plot-clip)\"", svg);
        Assert.Contains("stroke-width=\"", svg); // millimetres, unitsPerMm = 1
    }

    [Fact]
    public void ExportsSvgBackgroundsAndMonochrome()
    {
        var d = Square();
        var items = PlotRecord.RecordDrawing(d, new SpatialIndex(d));
        var svg = SvgExport.ExportSvg(items, new PlotSettings
        {
            Area = [0, 0, 10, 10],
            Background = "#1f242c",
            Monochrome = true,
        });
        Assert.Contains("<rect x=\"0\" y=\"0\" width=\"10.4\" height=\"10.4\" fill=\"#1f242c\"/>", svg);
        Assert.Contains("stroke=\"#ffffff\"", svg);
    }

    // PDF --------------------------------------------------------------------

    [Fact]
    public void WritesAValidOnePagePdfWithAnExactXref()
    {
        var d = Square();
        var items = PlotRecord.RecordDrawing(d, new SpatialIndex(d));
        var pdf = PdfExport.ExportPdfPages([(items, new PlotSettings { Paper = "A4", Area = [0, 0, 10, 10] })],
            compress: false, title: "Plot", creationDate: new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var text = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-1.4\n", text);
        Assert.Contains("/Type /Catalog /Pages 2 0 R", text);
        Assert.Contains("/MediaBox [0 0 595.276 841.89]", text);
        Assert.Contains("/Title (Plot)", text);
        Assert.Contains("/CreationDate (D:20240102030405Z)", text);
        Assert.Contains(" m\n", text);
        Assert.Contains(" l\n", text);
        Assert.Contains("\nS\n", text);
        Assert.Contains("\nQ\n", text);
        var xref = text.IndexOf("xref\n0 6\n", StringComparison.Ordinal);
        Assert.True(xref > 0);
        Assert.Contains("startxref\n" + xref + "\n%%EOF\n", text);
        // Every xref entry points at the object it names.
        var lines = text[(xref + "xref\n0 6\n".Length)..].Split("\r\n");
        for (var i = 1; i <= 5; i++)
        {
            var offset = int.Parse(lines[i][..10]);
            Assert.StartsWith($"{i} 0 obj", text[offset..]);
        }
    }

    [Fact]
    public void CompressesPdfContentWithZlibDeflate()
    {
        var d = Square();
        var items = PlotRecord.RecordDrawing(d, new SpatialIndex(d));
        var pdf = PdfExport.ExportPdf(items, new PlotSettings { Paper = "A3", Area = [0, 0, 10, 10] });
        var text = Encoding.Latin1.GetString(pdf);
        Assert.Contains("/Filter /FlateDecode", text);
        var start = text.IndexOf(">>\nstream\n", StringComparison.Ordinal) + ">>\nstream\n".Length;
        var end = text.IndexOf("\nendstream", start, StringComparison.Ordinal);
        using var z = new ZLibStream(new MemoryStream(pdf[start..end]), CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        z.CopyTo(outMs);
        var content = Encoding.ASCII.GetString(outMs.ToArray());
        Assert.StartsWith("q\n", content);
        Assert.EndsWith("Q\n", content);
        Assert.Contains(" re W n\n", content);
    }

    // PNG --------------------------------------------------------------------

    [Fact]
    public void ExportsPngAtTheRequestedPixelSize()
    {
        var d = Square();
        var items = PlotRecord.RecordDrawing(d, new SpatialIndex(d));
        var png = PlotRaster.ExportPng(items, new PlotSettings
        {
            Width = 100,
            Height = 100,
            Area = [0, 0, 10, 10],
            Background = "#ffffff",
            Margin = 10,
        });
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }, png[..8]);
        using var bmp = SKBitmap.Decode(png);
        Assert.Equal(100, bmp.Width);
        Assert.Equal(100, bmp.Height);
        // The drawing sits on white paper with a black line at x = 10.
        Assert.Equal(new SKColor(255, 255, 255), bmp.GetPixel(50, 50));
        var dark = false;
        for (var y = 0; y < 100 && !dark; y++)
            dark = bmp.GetPixel(10, y).Red < 200;
        Assert.True(dark);
    }

    [Fact]
    public void CapsThePngSideKeepingTheAspectRatio()
    {
        var s = PlotRaster.PngSettings(new PlotSettings { Width = 40000, Height = 10000 });
        Assert.Equal((double)PlotRaster.MaxPngSide, s.Width!.Value);
        Assert.Equal(4096.0, s.Height!.Value);
        // Paper mode lowers the dpi instead of cropping the page.
        var p = PlotRaster.PngSettings(new PlotSettings { Paper = "A0", Dpi = 600 });
        Assert.True(p.Dpi < 600);
    }

    [Fact]
    public void SizesPaperPngFromThePageAndDpi()
    {
        var d = Square();
        var items = PlotRecord.RecordDrawing(d, new SpatialIndex(d));
        var png = PlotRaster.ExportPng(items, new PlotSettings
        {
            Paper = "A4",
            Orientation = "landscape",
            Area = [0, 0, 10, 10],
            Dpi = 72,
        });
        using var bmp = SKBitmap.Decode(png);
        Assert.Equal((int)Math.Round(297 * 72 / 25.4), bmp.Width);
        Assert.Equal((int)Math.Round(210 * 72 / 25.4), bmp.Height);
    }
}
