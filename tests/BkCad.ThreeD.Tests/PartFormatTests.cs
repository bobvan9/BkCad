// The .bk3d container: header JSON plus raw payload sections, gzipped.

using System.Text;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

public class PartFormatTests
{
    private static readonly char Break = (char)10;
    private static readonly char Cjk = (char)0x4E2D;

    private static string Stepish(int pad) =>
        "ISO-10303-21;" + Break + "FILE_DESCRIPTION((''),('2;1'));" + Break + new string('A', pad) + Break + "ENDSEC;" + Break;

    private static PartDocument DocWithBlobs(params (string Id, string Blob, string Data)[] imports)
    {
        var doc = Document.NewDocument("Bracket");
        foreach (var (id, blob, data) in imports)
        {
            doc.Features.Add(new ImportFeature { Id = id, Name = id, Format = "step", Blob = blob, FileName = id + ".step" });
            doc.Blobs[blob] = data;
        }
        return doc;
    }

    private static string Throws(Action a) => Assert.Throws<DocumentException>(a).Message;

    [Fact]
    public void BlobsComeBackByteForByteIncludingNewlinesAndNonAscii()
    {
        var step = Stepish(5000);
        var other = "left" + Cjk + "right" + Break + Break + " tail ";
        var back = Document.ParsePart(Document.SerializePart(DocWithBlobs(("i1", "b1", step), ("i2", "b2", other))));
        Assert.Equal(step, back.Blobs["b1"]);
        Assert.Equal(other, back.Blobs["b2"]);
        Assert.Equal(2, back.Features.Count);
        Assert.Equal("Bracket", back.Name);
    }

    [Fact]
    public void APartSavedByTheOlderTextFormatStillOpens()
    {
        var doc = DocWithBlobs(("i1", "b1", Stepish(200)));
        var back = Document.ParsePart(Encoding.UTF8.GetBytes(Document.SerializeDocument(doc)));
        Assert.Equal(doc.Blobs["b1"], back.Blobs["b1"]);
        Assert.Equal("i1", ((ImportFeature)back.Features[0]).Id);
    }

    [Fact]
    public void SavingUnderAnotherNameLeavesTheOpenDocumentAlone()
    {
        var doc = DocWithBlobs(("i1", "b1", Stepish(50)));
        var back = Document.ParsePart(Document.SerializePart(doc, "Renamed"));
        Assert.Equal("Renamed", back.Name);
        Assert.Equal("Bracket", doc.Name);
    }

    [Fact]
    public void AnImportNoFeatureUsesIsLeftOutOfTheFile()
    {
        var doc = DocWithBlobs(("i1", "b1", Stepish(400)));
        doc.Blobs["gone"] = "the deleted import's payload" + new string('Z', 400);
        var data = Document.SerializePart(doc);
        var back = Document.ParsePart(data);
        Assert.Equal(new[] { "b1" }, back.Blobs.Keys.ToArray());
    }

    [Fact]
    public void RawPayloadsCompressBetterThanEscapingThemIntoJson()
    {
        var doc = DocWithBlobs(("i1", "b1", Stepish(200000)));
        var json = Encoding.UTF8.GetByteCount(Document.SerializeDocument(doc));
        Assert.True(Document.SerializePart(doc).Length < json / 2, $"container {Document.SerializePart(doc).Length} vs json {json}");
    }

    [Fact]
    public void ATruncatedContainerAndANonPartBothReportReadably()
    {
        var data = Document.SerializePart(DocWithBlobs(("i1", "b1", Stepish(20000))));
        Assert.Matches("damaged", Throws(() => Document.ParsePart(data[..(data.Length * 3 / 5)])));
        Assert.Matches("not a valid part", Throws(() => Document.ParsePart(Encoding.UTF8.GetBytes("nope"))));
        Assert.Matches("not a part", Throws(() => Document.ParsePart(Encoding.UTF8.GetBytes("{}"))));
    }

    [Fact]
    public void ALengthClaimedBeyondTheEndOfTheFileIsRejected()
    {
        // "BKCADP1" then a header length far past the remaining bytes.
        var raw = Encoding.UTF8.GetBytes("BKCADP1");
        var forged = raw.Concat(BitConverter.GetBytes(400_000)).Concat(new byte[] { (byte)'{' }).ToArray();
        Assert.Matches("damaged", Throws(() => Document.ParsePart(forged)));
    }
}
