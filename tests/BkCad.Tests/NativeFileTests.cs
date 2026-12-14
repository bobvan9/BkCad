// The .cad native format (reference io/native.js): encode, decode, validate.

using BkCad.Core;
using BkCad.Io;

namespace BkCad.Tests;

public class NativeFileTests
{
    [Fact]
    public void SampleRoundTrips()
    {
        var d = Sample.SampleDrawing();
        var bytes = NativeFile.Encode(d);
        Assert.Equal(0x1f, bytes[0]);
        Assert.Equal(0x8b, bytes[1]);

        var r = NativeFile.Decode(bytes);
        Assert.Equal(d.Header.Clayer, r.Header.Clayer);
        Assert.Equal(d.Header.Ltscale, r.Header.Ltscale);
        Assert.Equal(d.Header.TextHeight, r.Header.TextHeight);
        Assert.Equal(d.Header.NextId, r.Header.NextId);
        Assert.Equal(d.Entities.Count, r.Entities.Count);
        Assert.Equal(d.Layers.Count, r.Layers.Count);
        Assert.Equal(d.Linetypes.Count, r.Linetypes.Count);
        Assert.Equal(d.TextStyles.Count, r.TextStyles.Count);
        Assert.Equal(d.DimStyles.Count, r.DimStyles.Count);
        Assert.Equal(d.Blocks.Count, r.Blocks.Count);

        foreach (var e in d.Entities)
        {
            var back = r.Entities.Get(e.Id);
            Assert.NotNull(back);
            Assert.True(e.ContentEquals(back!), $"{e.Type} {e.Id} should round-trip");
        }
        foreach (var b in d.Blocks.Values)
        {
            Assert.True(r.Blocks.TryGetValue(b.Name, out var rb));
            Assert.Equal(b.Entities.Count, rb!.Entities.Count);
            for (var i = 0; i < b.Entities.Count; i++)
                Assert.True(b.Entities[i].ContentEquals(rb.Entities[i]));
        }
        foreach (var l in d.Layers.Values)
        {
            var back = r.Layers[l.Name];
            Assert.Equal(l.Color, back.Color);
            Assert.Equal(l.Linetype, back.Linetype);
            Assert.Equal(l.Lineweight, back.Lineweight);
            Assert.Equal(l.On, back.On);
        }
        Assert.Equal(0, r.UndoCount);
        Assert.False(r.Modified);
    }

    [Fact]
    public void DecodeAcceptsPlainJson()
    {
        using var ms = new MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.NoCompression, leaveOpen: true))
        using (var writer = new StreamWriter(gz))
            writer.Write("""
                {"format":"cad-drawing","version":1,
                 "header":{"clayer":"A"},
                 "layers":[{"name":"0"},{"name":"A","color":"#ff8040"}],
                 "entities":[{"id":7,"type":"line","x1":0,"y1":0,"x2":10,"y2":5},
                             {"id":8,"type":"nonsense"},
                             {"type":"line"},
                             {"id":9,"type":"circle","cx":3,"cy":4,"r":2}],
                 "blocks":[{"name":"B","entities":[{"type":"circle","r":1}]}],
                 "textStyles":[{"name":"S","font":"mono","height":3}]}
                """);
        var bytes = ms.ToArray();
        var d = NativeFile.Decode(bytes);
        Assert.Equal("A", d.Header.Clayer);
        Assert.Equal(2, d.Entities.Count);
        Assert.NotNull(d.Entities.Get(7));
        Assert.NotNull(d.Entities.Get(9));
        Assert.Equal(10, d.Header.NextId);
        Assert.Equal(Schema.ColorByLayer, d.Layers["A"].Color);
        Assert.Equal(0xff8040u, d.Layers["A"].TrueColor);
        Assert.Single(d.Blocks);
        Assert.Single(d.Blocks["B"].Entities);
        Assert.Equal("mono", d.TextStyles["S"].Font);
    }

    [Fact]
    public void DecodeRejectsForeignAndDamagedData()
    {
        Assert.Throws<InvalidDataException>(() =>
            NativeFile.Decode(System.Text.Encoding.UTF8.GetBytes("{\"foo\":1}")));
        Assert.Throws<InvalidDataException>(() =>
            NativeFile.Decode(System.Text.Encoding.UTF8.GetBytes("{\"format\":\"other\",\"entities\":[]}")));
        Assert.Throws<InvalidDataException>(() =>
            NativeFile.Decode(System.Text.Encoding.UTF8.GetBytes("not json")));
        var junkGzip = new byte[] { 0x1f, 0x8b, 0x08, 0x00, 0x01, 0x02, 0x03 };
        Assert.Throws<InvalidDataException>(() => NativeFile.Decode(junkGzip));
    }

    [Theory]
    [InlineData("a.cad", "native")]
    [InlineData("A.DXF", "dxf")]
    [InlineData("plan-1.dwg", "dwg")]
    [InlineData("plan.txt", null)]
    public void FileKindFromName(string name, string? kind) => Assert.Equal(kind, NativeFile.FileKind(name));

    [Theory]
    [InlineData("C:\\x\\plan.cad", "plan")]
    [InlineData("plan.DXF", "plan")]
    [InlineData("/tmp/a.b.dwg", "a.b")]
    public void BaseNameStripsFolderAndExtension(string name, string expected) =>
        Assert.Equal(expected, NativeFile.BaseName(name));
}
