// DXF/DWG interchange via ACadSharp: export the sample, read it back, and
// check that layers, blocks and the entity mix survive the trip.

using BkCad.Core;
using BkCad.Geometry;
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
    public void RadialDimensionsKeepCentreCurvePointAndTextLocation()
    {
        // AutoCAD writes a diameter as the two opposite curve points in groups
        // 10/15 and a radius as centre (10) plus curve point (15); group 11 is
        // the text middle point the leader aims at.
        var doc = new CadDocument();
        doc.Entities.Add(new ACadSharp.Entities.DimensionDiameter
        {
            DefinitionPoint = new XYZ(96, 97, 0),
            AngleVertex = new XYZ(104, 103, 0),
            TextMiddlePoint = new XYZ(70, 112, 0),
            Text = "M12",
        });
        doc.Entities.Add(new ACadSharp.Entities.DimensionRadius
        {
            DefinitionPoint = new XYZ(200, 200, 0),
            AngleVertex = new XYZ(203, 204, 0),
            TextMiddlePoint = new XYZ(220, 230, 0),
        });

        var r = ImportThroughDxfFile(doc);
        var dims = r.Entities.OfType<DimensionEntity>().ToList();
        var dia = dims.Single(d => d.DimType == "diameter");
        Assert.Equal(100, dia.X1, 9);
        Assert.Equal(100, dia.Y1, 9);
        Assert.Equal(104, dia.X2, 9);
        Assert.Equal(103, dia.Y2, 9);
        Assert.Equal(70, dia.Lx, 9);
        Assert.Equal(112, dia.Ly, 9);
        Assert.Equal("M12", dia.Text);
        Assert.Equal(10, Dims.MeasureDimension(dia), 9);

        var rad = dims.Single(d => d.DimType == "radius");
        Assert.Equal(200, rad.X1, 9);
        Assert.Equal(200, rad.Y1, 9);
        Assert.Equal(203, rad.X2, 9);
        Assert.Equal(204, rad.Y2, 9);
        Assert.Equal(220, rad.Lx, 9);
        Assert.Equal(230, rad.Ly, 9);
        Assert.Equal(5, Dims.MeasureDimension(rad), 9);

        // The dimensions stay around the circles instead of stretching through
        // a zero curve point (which collapsed zoom-extents on real drawings).
        var ext = new SpatialIndex(r).Extents()!;
        Assert.True(ext[0] > 0 && ext[2] < 300 && ext[3] < 400, $"extents {string.Join(", ", ext)}");

        // BkCad's export writes the same layout, so both survive a round trip.
        var path = Path.Combine(Path.GetTempPath(), $"bk-{Guid.NewGuid():N}.dxf");
        try
        {
            Dxf.ExportFile(r, path);
            var back = Dxf.ImportFile(path);
            var dia2 = back.Entities.OfType<DimensionEntity>().Single(d => d.DimType == "diameter");
            Assert.Equal(dia.X1, dia2.X1, 9);
            Assert.Equal(dia.Y1, dia2.Y1, 9);
            Assert.Equal(dia.X2, dia2.X2, 9);
            Assert.Equal(dia.Y2, dia2.Y2, 9);
            Assert.Equal(dia.Lx, dia2.Lx, 9);
            Assert.Equal(dia.Ly, dia2.Ly, 9);
            var rad2 = back.Entities.OfType<DimensionEntity>().Single(d => d.DimType == "radius");
            Assert.Equal(rad.X1, rad2.X1, 9);
            Assert.Equal(rad.Y1, rad2.Y1, 9);
            Assert.Equal(rad.X2, rad2.X2, 9);
            Assert.Equal(rad.Y2, rad2.Y2, 9);
            Assert.Equal(rad.Lx, rad2.Lx, 9);
            Assert.Equal(rad.Ly, rad2.Ly, 9);
        }
        finally
        {
            File.Delete(path);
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
            var bare = new CadTextStyle("Bare") { Filename = "txt" };
            var unused = new CadTextStyle("Unused") { Filename = "BkCadUnusedFont.ttf" };
            doc.TextStyles.Add(missing);
            doc.TextStyles.Add(local);
            doc.TextStyles.Add(shape);
            doc.TextStyles.Add(bare);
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
            doc.Entities.Add(new CadText
            {
                InsertPoint = new XYZ(0, 30, 0), Height = 2.5, Value = "D", Style = bare, Layer = doc.Layers["0"],
            });

            var path = Path.Combine(dir, "Fonts.dxf");
            using (var writer = new ACadSharp.IO.DxfWriter(path, doc)) writer.Write();
            var report = new ImportReport();
            var r = Dxf.ImportFile(path, report);

            Assert.Equal(4, r.Entities.OfType<TextEntity>().Count());
            // Shape fonts (txt.shx, gbcbig.shx and bare names like "txt") are drawn
            // with the built-in stroke font and system glyphs, so they are not
            // reported as missing; only a genuinely absent TrueType file is.
            Assert.Equal("BkCadMissingFont.ttf", Assert.Single(report.MissingFonts));
            Assert.DoesNotContain("BkCadMissingBig.shx", report.MissingFonts);
            Assert.DoesNotContain("LocalShape.shx", report.MissingFonts);
            Assert.DoesNotContain("txt", report.MissingFonts);
            Assert.DoesNotContain("LocalTestFont.ttf", report.MissingFonts);
            Assert.DoesNotContain("BkCadUnusedFont.ttf", report.MissingFonts);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ExportResolvesBlocksDefinedAfterTheInsertingBlock()
    {
        var d = new Drawing();
        d.Transaction("Test", () =>
        {
            var outer = new BkCad.Core.Block { Name = "OUTER" };
            outer.Entities.Add(new InsertEntity { Name = "INNER", X = 2, Y = 3 });
            d.SetBlock("OUTER", outer);
            var inner = new BkCad.Core.Block { Name = "INNER" };
            inner.Entities.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 4, Y2 = 0 });
            d.SetBlock("INNER", inner);
            d.Add(new InsertEntity { Name = "OUTER", X = 10, Y = 20 });
        });
        var path = Path.Combine(Path.GetTempPath(), $"bk-{Guid.NewGuid():N}.dxf");
        try
        {
            Dxf.ExportFile(d, path);
            var r = Dxf.ImportFile(path);
            var nested = Assert.Single(r.Blocks["OUTER"].Entities.OfType<InsertEntity>());
            Assert.Equal("INNER", nested.Name);
            Assert.Equal(2, nested.X, 9);
            Assert.Equal(3, nested.Y, 9);
            Assert.IsType<LineEntity>(Assert.Single(r.Blocks["INNER"].Entities));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReportsUnsupportedEntitiesAndKeepsInsertAttributes()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new ACadSharp.Entities.Solid
        {
            FirstCorner = new XYZ(0, 0, 0),
            SecondCorner = new XYZ(1, 0, 0),
            ThirdCorner = new XYZ(1, 1, 0),
            FourthCorner = new XYZ(0, 1, 0),
            Layer = doc.Layers["0"],
        });
        var block = new BlockRecord("TITLE");
        block.Entities.Add(new CadLine(new XYZ(0, 0, 0), new XYZ(5, 0, 0)));
        doc.BlockRecords.Add(block);
        var insert = new Insert(block)
        {
            InsertPoint = new XYZ(10, 20, 0),
            XScale = 1,
            YScale = 1,
            ZScale = 1,
        };
        insert.Attributes.Add(new ACadSharp.Entities.AttributeEntity
        {
            InsertPoint = new XYZ(11, 22, 0),
            Height = 2.5,
            Value = "A-01",
            Tag = "SHEET",
            Layer = doc.Layers["0"],
        });
        doc.Entities.Add(insert);

        var path = Path.Combine(Path.GetTempPath(), $"bk-{Guid.NewGuid():N}.dxf");
        try
        {
            using (var writer = new ACadSharp.IO.DxfWriter(path, doc)) writer.Write();
            var report = new ImportReport();
            var r = Dxf.ImportFile(path, report);

            Assert.Equal(1, report.SkippedEntities["SOLID"]);
            Assert.True(report.SkippedEntityCount == 1, report.SkippedSummary);
            Assert.Contains("SOLID", report.SkippedSummary);
            Assert.Single(r.Entities.OfType<InsertEntity>());
            var attribute = Assert.Single(r.Entities.OfType<TextEntity>());
            Assert.Equal("A-01", attribute.Value);
            Assert.Equal(11, attribute.X, 9);
            Assert.Equal(22, attribute.Y, 9);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportsLegacyR12ArcsWithTheirCentres()
    {
        // R12-style export (no $ACADVER, no subclass markers): ACadSharp 3.8.67
        // only looks codes up in the entity's own subclass map, so the ARC
        // centre (parent map AcDbCircle) came back as (0,0) and every fillet
        // collapsed onto the origin.
        var dxf = string.Join("\r\n",
            "0", "SECTION", "2", "HEADER", "9", "$INSUNITS", "70", "4", "0", "ENDSEC",
            "0", "SECTION", "2", "ENTITIES",
            "0", "ARC", "8", "0", "10", "-147.0", "20", "-150.0", "40", "3.0", "50", "180.0", "51", "270.0",
            "0", "LINE", "8", "0", "10", "-147.0", "20", "-153.0", "11", "-48.0", "21", "-153.0",
            "0", "CIRCLE", "8", "0", "10", "146.0", "20", "-75.0", "40", "2.25",
            "0", "ENDSEC", "0", "EOF", "");
        var path = Path.Combine(Path.GetTempPath(), $"bk-r12-{Guid.NewGuid():N}.dxf");
        try
        {
            File.WriteAllText(path, dxf);
            var r = Dxf.ImportFile(path);
            var arc = Assert.Single(r.Entities.OfType<ArcEntity>());
            Assert.Equal(-147, arc.Cx, 9);
            Assert.Equal(-150, arc.Cy, 9);
            Assert.Equal(3, arc.R, 9);
            Assert.Equal(Math.PI, arc.Start, 9);
            Assert.Equal(3 * Math.PI / 2, arc.End, 9);
            Assert.Equal(-147, Assert.Single(r.Entities.OfType<LineEntity>()).X1, 9);
            Assert.Equal(146, Assert.Single(r.Entities.OfType<CircleEntity>()).Cx, 9);

            // A second legacy import re-applies the map fold after the cache reset.
            var again = Dxf.ImportFile(path);
            Assert.Equal(-147, Assert.Single(again.Entities.OfType<ArcEntity>()).Cx, 9);

            Dxf.ExportFile(r, path);
            var back = Dxf.ImportFile(path);
            var arc2 = Assert.Single(back.Entities.OfType<ArcEntity>());
            Assert.Equal(-147, arc2.Cx, 9);
            Assert.Equal(-150, arc2.Cy, 9);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static int Count(IEnumerable<Entity> entities, Func<Entity, bool> match) => entities.Count(match);
}
