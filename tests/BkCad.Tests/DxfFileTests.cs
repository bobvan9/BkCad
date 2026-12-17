// DXF/DWG interchange via ACadSharp: export the sample, read it back, and
// check that layers, blocks and the entity mix survive the trip.

using BkCad.Core;
using BkCad.Io;
using CadDocument = ACadSharp.CadDocument;
using CadLine = ACadSharp.Entities.Line;
using CadSpline = ACadSharp.Entities.Spline;
using CadText = ACadSharp.Entities.TextEntity;
using CadTextStyle = ACadSharp.Tables.TextStyle;
using Insert = ACadSharp.Entities.Insert;
using BlockRecord = ACadSharp.Tables.BlockRecord;
using XYZ = CSMath.XYZ;

namespace BkCad.Tests;

public class DxfFileTests
{
    [Fact]
    public void SampleRoundTripsThroughDxf()
    {
        var d = Sample.SampleDrawing();
        var path = Path.Combine(Path.GetTempPath(), $"bk-{Guid.NewGuid():N}.dxf");
        try
        {
            Dxf.ExportFile(d, path);
            Assert.True(new FileInfo(path).Length > 0);

            var r = Dxf.ImportFile(path);
            foreach (var l in d.Layers.Values)
            {
                Assert.True(r.Layers.TryGetValue(l.Name, out var back), $"layer {l.Name}");
                Assert.Equal(l.Color, back!.Color);
                Assert.Equal(l.On, back.On);
            }
            foreach (var b in d.Blocks.Values)
                Assert.True(r.Blocks.ContainsKey(b.Name), $"block {b.Name}");

            Assert.Equal(Count(d.Entities, e => e is not InsertEntity), Count(r.Entities, e => e is not InsertEntity));
            Assert.Equal(Count(d.Entities, e => e is InsertEntity), Count(r.Entities, e => e is InsertEntity));
            Assert.Equal(Count(d.Entities, e => e is CircleEntity), Count(r.Entities, e => e is CircleEntity));
            Assert.Equal(Count(d.Entities, e => e is DimensionEntity), Count(r.Entities, e => e is DimensionEntity));
            Assert.Equal(Count(d.Entities, e => e is HatchEntity), Count(r.Entities, e => e is HatchEntity));

            var line = r.Entities.OfType<LineEntity>().First();
            var src = d.Entities.OfType<LineEntity>().First();
            Assert.Equal(src.X1, line.X1, 9);
            Assert.Equal(src.Y1, line.Y1, 9);
            Assert.Equal(src.X2, line.X2, 9);
            Assert.Equal(src.Y2, line.Y2, 9);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(".dxf")]
    [InlineData(".DXF")]
    [InlineData(".dwg")]
    [InlineData(".DWG")]
    public void ImportsDrawingsRegardlessOfExtensionCase(string ext)
    {
        var d = Sample.SampleDrawing();
        var dir = Path.Combine(Path.GetTempPath(), $"bk-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "Sample" + ext);
            Dxf.ExportFile(d, path);
            Assert.True(new FileInfo(path).Length > 0);

            var r = Dxf.ImportFile(path);
            Assert.Equal(Count(d.Entities, e => e is LineEntity), Count(r.Entities, e => e is LineEntity));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ReportsUnsupportedOldDwgVersion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bk-r12-{Guid.NewGuid():N}.dwg");
        try
        {
            File.WriteAllBytes(path, System.Text.Encoding.ASCII.GetBytes("AC1006"));
            var ex = Assert.ThrowsAny<NotSupportedException>(() => Dxf.ImportFile(path));
            Assert.Contains("AC1006", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportsFitPointOnlySplinesByInterpolation()
    {
        // Several exporters leave the control points empty and define the curve
        // only by fit points; the importer has to interpolate them.
        var doc = new CadDocument();
        var sp = new CadSpline { Degree = 3 };
        double[,] fits = { { 0, 0 }, { 10, 5 }, { 20, 0 }, { 30, 5 } };
        for (var i = 0; i < fits.GetLength(0); i++)
            sp.FitPoints.Add(new XYZ(fits[i, 0], fits[i, 1], 0));
        sp.StartTangent = new XYZ(1, 0, 0);
        sp.EndTangent = new XYZ(1, 0, 0);
        doc.Entities.Add(sp);

        var r = ImportThroughDxfFile(doc);
        var got = Assert.Single(r.Entities.OfType<SplineEntity>());
        Assert.Equal(8, got.Fit.Count);
        Assert.True(got.Ctrl.Count >= 12, "fit points must become control points");
        var pts = BkCad.Geometry.Spline.Sample(got, 0.01).Pts;
        Assert.True(pts.Count / 2 > 4);
        for (var i = 0; i < fits.GetLength(0); i++)
        {
            var fx = fits[i, 0];
            var fy = fits[i, 1];
            var best = double.MaxValue;
            for (var k = 0; k + 1 < pts.Count; k += 2)
                best = Math.Min(best, Math.Sqrt((pts[k] - fx) * (pts[k] - fx) + (pts[k + 1] - fy) * (pts[k + 1] - fy)));
            Assert.True(best < 0.05, $"curve must pass near fit point {fx},{fy} (nearest {best})");
        }
    }

    [Fact]
    public void ImportsAnonymousBlocksButNotLayoutBlocks()
    {
        // ACAD_TABLE (and dynamic blocks) keep their geometry in anonymous
        // blocks like *T0; layout blocks hold model/paper space itself.
        var doc = new CadDocument();
        var blkRec = new BlockRecord("*T0");
        blkRec.Entities.Add(new CadLine(new XYZ(0, 0, 0), new XYZ(5, 0, 0)));
        blkRec.Entities.Add(new CadText { InsertPoint = new XYZ(1, 1, 0), Height = 2.5, Value = "TITLE", Layer = doc.Layers["0"] });
        doc.BlockRecords.Add(blkRec);
        doc.Entities.Add(new Insert(blkRec) { InsertPoint = new XYZ(10, 20, 0), XScale = 1, YScale = 1, ZScale = 1 });

        var r = ImportThroughDxfFile(doc);
        Assert.True(r.Blocks.TryGetValue("*T0", out var block), "anonymous block missing");
        Assert.Equal(2, block!.Entities.Count);
        Assert.Equal("TITLE", Assert.Single(block.Entities.OfType<TextEntity>()).Value);
        Assert.False(r.Blocks.ContainsKey("*Model_Space"));
        Assert.False(r.Blocks.ContainsKey("*Paper_Space"));
        var ins = Assert.Single(r.Entities.OfType<InsertEntity>());
        Assert.Equal("*T0", ins.Name);
    }

    private static Drawing ImportThroughDxfFile(CadDocument doc)
    {
        var path = Path.Combine(Path.GetTempPath(), $"bk-{Guid.NewGuid():N}.dxf");
        try
        {
            using (var writer = new ACadSharp.IO.DxfWriter(path, doc)) writer.Write();
            return Dxf.ImportFile(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReportsMissingFontsOfUsedTextStyles()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"bk-fonts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "LocalTestFont.ttf"), "test font");
            File.WriteAllText(Path.Combine(dir, "LocalShape.shx"), "shape font");
            var doc = new CadDocument();
            var missing = new CadTextStyle("Title")
            {
                Filename = "BkCadMissingFont.ttf",
                BigFontFilename = "BkCadMissingBig.shx",
            };
            var local = new CadTextStyle("Local") { Filename = "LocalTestFont.ttf" };
            var shape = new CadTextStyle("Shape") { Filename = "LocalShape.shx" };
            var unused = new CadTextStyle("Unused") { Filename = "BkCadUnusedFont.ttf" };
            doc.TextStyles.Add(missing);
            doc.TextStyles.Add(local);
            doc.TextStyles.Add(shape);
            doc.TextStyles.Add(unused);
            doc.Entities.Add(new CadText
            {
                InsertPoint = new XYZ(0, 0, 0), Height = 2.5, Value = "A", Style = missing, Layer = doc.Layers["0"],
            });
            doc.Entities.Add(new CadText
            {
                InsertPoint = new XYZ(0, 10, 0), Height = 2.5, Value = "B", Style = local, Layer = doc.Layers["0"],
            });
            doc.Entities.Add(new CadText
            {
                InsertPoint = new XYZ(0, 20, 0), Height = 2.5, Value = "C", Style = shape, Layer = doc.Layers["0"],
            });

            var path = Path.Combine(dir, "Fonts.dxf");
            using (var writer = new ACadSharp.IO.DxfWriter(path, doc)) writer.Write();
            var report = new ImportReport();
            var r = Dxf.ImportFile(path, report);

            Assert.Equal(3, r.Entities.OfType<TextEntity>().Count());
            Assert.Equal(3, report.MissingFonts.Count);
            Assert.Contains("BkCadMissingFont.ttf", report.MissingFonts);
            Assert.Contains("BkCadMissingBig.shx", report.MissingFonts);
            Assert.Contains("LocalShape.shx", report.MissingFonts);
            Assert.DoesNotContain("LocalTestFont.ttf", report.MissingFonts);
            Assert.DoesNotContain("BkCadUnusedFont.ttf", report.MissingFonts);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static int Count(IEnumerable<Entity> entities, Func<Entity, bool> match) => entities.Count(match);
}
