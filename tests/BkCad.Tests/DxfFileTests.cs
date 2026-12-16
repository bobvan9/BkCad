// DXF/DWG interchange via ACadSharp: export the sample, read it back, and
// check that layers, blocks and the entity mix survive the trip.

using BkCad.Core;
using BkCad.Io;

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

    private static int Count(IEnumerable<Entity> entities, Func<Entity, bool> match) => entities.Count(match);
}
