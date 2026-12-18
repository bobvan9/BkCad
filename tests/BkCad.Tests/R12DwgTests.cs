// R12 (AC1009) DWG reader: imports a small hand-built drawing that exercises
// the fixed header, tables, block section and byte-aligned entity records.

using System.Buffers.Binary;
using System.Text;
using BkCad.Core;
using BkCad.Io;

namespace BkCad.Tests;

public class R12DwgTests
{
    [Fact]
    public void ImportsR12DwgFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"bk-r12-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "Sample.DWG");
            File.WriteAllBytes(path, BuildR12Dwg());
            var report = new ImportReport();
            var d = Dxf.ImportFile(path, report);
            // Shape fonts need no separate file; nothing else is referenced.
            Assert.Empty(report.MissingFonts);
            // The unsupported SOLID record is skipped but reported.
            Assert.Equal(1, report.SkippedEntities["SOLID"]);
            Assert.Equal(1, report.SkippedEntityCount);

            Assert.Equal("레이어", d.Header.Clayer);
            Assert.Equal(5, d.Header.Ccolor);
            Assert.Equal("DASHED", d.Header.Cltype);
            Assert.Equal("MONO", d.Header.TextStyle);
            Assert.Equal("ISO-25", d.Header.DimStyle);
            Assert.Equal(3.5, d.Header.TextHeight);
            Assert.Equal(2.5, d.Header.Ltscale);
            Assert.Equal("decimal", d.Header.LinearFormat);
            Assert.Equal(3, d.Header.LinearPrecision);
            Assert.Equal("deg", d.Header.AngularFormat);
            Assert.Equal(2, d.Header.AngularPrecision);
            Assert.Equal(3, d.Header.Pdmode);
            Assert.Equal(4.5, d.Header.Pdsize);

            var l0 = d.Layers["0"];
            Assert.Equal(7, l0.Color);
            Assert.True(l0.On);
            Assert.Equal("CONTINUOUS", l0.Linetype);
            var l1 = d.Layers["레이어"];
            Assert.Equal(1, l1.Color);
            Assert.True(l1.On);
            Assert.False(l1.Frozen);
            Assert.False(l1.Locked);
            Assert.Equal("DASHED", l1.Linetype);
            var l2 = d.Layers["HIDDEN"];
            Assert.Equal(5, l2.Color);
            Assert.False(l2.On);
            Assert.True(l2.Frozen);
            Assert.True(l2.Locked);

            var dashed = d.Linetypes["DASHED"];
            Assert.Equal("Dashed __ __", dashed.Description);
            Assert.Equal(new[] { 1.5, -0.75 }, dashed.Pattern);
            Assert.Empty(d.Linetypes["CONTINUOUS"].Pattern);

            var mono = d.TextStyles["MONO"];
            Assert.Equal("mono", mono.Font);
            Assert.Equal(2.5, mono.Height);
            Assert.Equal(0.8, mono.WidthFactor);
            Assert.Equal(0.2, mono.Oblique);
            var standard = d.TextStyles["STANDARD"];
            Assert.Equal("sans", standard.Font);
            Assert.Equal(1, standard.WidthFactor);

            var dimStyle = d.DimStyles["ISO-25"];
            Assert.Equal(2.0, dimStyle.Scale);
            Assert.Equal(3.0, dimStyle.ArrowSize);
            Assert.Equal(3.5, dimStyle.TextHeight);

            var box = d.Blocks["BOX"];
            Assert.Equal(5, box.Bx);
            Assert.Equal(7, box.By);
            var blockLine = Assert.IsType<LineEntity>(Assert.Single(box.Entities));
            Assert.Equal(0, blockLine.X1);
            Assert.Equal(2, blockLine.X2);
            Assert.Equal(3, blockLine.Y2);

            Assert.Equal(8, d.Entities.Count);

            var line = Assert.Single(d.Entities.OfType<LineEntity>());
            Assert.Equal(1, line.X1);
            Assert.Equal(2, line.Y1);
            Assert.Equal(4, line.X2);
            Assert.Equal(6, line.Y2);
            Assert.Equal("레이어", line.Layer);
            Assert.Equal(3, line.Color);
            Assert.Equal("ByLayer", line.Linetype);

            var arc = Assert.Single(d.Entities.OfType<ArcEntity>());
            Assert.Equal(100, arc.Cx);
            Assert.Equal(200, arc.Cy);
            Assert.Equal(25, arc.R);
            Assert.Equal(0.5, arc.Start);
            Assert.Equal(2.5, arc.End);
            Assert.Equal("0", arc.Layer);

            var circle = Assert.Single(d.Entities.OfType<CircleEntity>());
            Assert.Equal(10, circle.Cx);
            Assert.Equal(20, circle.Cy);
            Assert.Equal(5, circle.R);
            Assert.Equal("레이어", circle.Layer);
            Assert.Equal("DASHED", circle.Linetype);

            var text = Assert.Single(d.Entities.OfType<TextEntity>());
            Assert.Equal("도면 A", text.Value);
            Assert.Equal(11, text.X);
            Assert.Equal(22, text.Y);
            Assert.Equal(4, text.H);
            Assert.Equal(0.5, text.Rot);
            Assert.Equal("MONO", text.Style);
            Assert.Equal("center", text.Halign);
            Assert.Equal("top", text.Valign);
            Assert.Equal(0.8, text.WidthFactor);
            Assert.Equal(0.1, text.Oblique);
            Assert.Equal("레이어", text.Layer);
            Assert.Equal(2, text.Color);

            var insert = Assert.Single(d.Entities.OfType<InsertEntity>());
            Assert.Equal("BOX", insert.Name);
            Assert.Equal(50, insert.X);
            Assert.Equal(60, insert.Y);
            Assert.Equal(2, insert.Sx);
            Assert.Equal(3, insert.Sy);
            Assert.Equal(1.5, insert.Rot);
            Assert.Equal("0", insert.Layer);

            var poly = Assert.Single(d.Entities.OfType<PolylineEntity>());
            Assert.True(poly.Closed);
            Assert.Equal(0.4, poly.Width);
            Assert.Equal(new[] { 0.0, 0.0, 0.5, 10.0, 0.0, 0.0 }, poly.Pts);
            Assert.Equal("0", poly.Layer);

            var dims = d.Entities.OfType<DimensionEntity>().ToList();
            Assert.Equal(2, dims.Count);
            var dim = dims.Single(x => x.DimType == "linear");
            Assert.Equal("linear", dim.DimType);
            Assert.Equal(2, dim.X1);
            Assert.Equal(3, dim.Y1);
            Assert.Equal(8, dim.X2);
            Assert.Equal(3, dim.Y2);
            Assert.Equal(5, dim.Lx);
            Assert.Equal(6, dim.Ly);
            Assert.Equal(0.25, dim.Rot);
            Assert.Equal("4 - <>", dim.Text);
            Assert.Equal("ISO-25", dim.Style);
            Assert.Equal("레이어", dim.Layer);

            var rad = dims.Single(x => x.DimType == "radius");
            Assert.Equal(100, rad.X1);
            Assert.Equal(100, rad.Y1);
            Assert.Equal(104, rad.X2);
            Assert.Equal(103, rad.Y2);
            Assert.Equal(70, rad.Lx);
            Assert.Equal(112, rad.Ly);
            Assert.Equal("R<>", rad.Text);
            Assert.Equal("레이어", rad.Layer);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TruncatedR12FileIsRejectedAsDamaged()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bk-r12-{Guid.NewGuid():N}.dwg");
        try
        {
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes("AC1009"));
            var ex = Assert.Throws<InvalidDataException>(() => Dxf.ImportFile(path));
            Assert.Contains("damaged", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private const int LTypeOffset = 0x1000;
    private const int LayerOffset = 0x1200;
    private const int StyleOffset = 0x1300;
    private const int DimStyleOffset = 0x1500;
    private const int BlockRecordOffset = 0x1700;
    private const int EntitiesOffset = 0x2000;
    private const int BlocksOffset = 0x3000;
    private const int ExtrasOffset = 0x3F00;
    private const int FileSize = 0x4000;

    private static byte[] BuildR12Dwg()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc = Encoding.GetEncoding(949);
        var data = new byte[FileSize];

        var block = new Buf(data, BlocksOffset);
        WriteBlockSection(block);
        var blockSize = block.Pos - BlocksOffset;

        var entities = new Buf(data, EntitiesOffset);
        WriteModelSpace(entities, enc);
        var entitiesEnd = entities.Pos;

        var ltypes = new Buf(data, LTypeOffset);
        WriteLinetype(ltypes, "CONTINUOUS", "Solid line", 0, [], enc);
        WriteLinetype(ltypes, "DASHED", "Dashed __ __", 2, [1.5, -0.75], enc);

        var layers = new Buf(data, LayerOffset);
        WriteEntryHeader(layers, 0, "0", enc);
        layers.Short(7);
        layers.Short(0);
        WriteEntryHeader(layers, 0, "레이어", enc);
        layers.Short(1);
        layers.Short(1);
        WriteEntryHeader(layers, 5, "HIDDEN", enc);
        layers.Short(-5);
        layers.Short(0);

        var styles = new Buf(data, StyleOffset);
        WriteStyle(styles, "STANDARD", 0, 0, 0, "txt.shx", enc);
        WriteStyle(styles, "MONO", 2.5, 0.8, 0.2, "consola.ttf", enc);

        var dimStyles = new Buf(data, DimStyleOffset);
        WriteEntryHeader(dimStyles, 0, "ISO-25", enc);
        dimStyles.Double(2.0);
        dimStyles.Double(3.0);
        for (var i = 0; i < 7; i++) dimStyles.Double(0);
        dimStyles.Double(3.5);
        dimStyles.Pos += 207;

        var blockRecords = new Buf(data, BlockRecordOffset);
        WriteEntryHeader(blockRecords, 0, "BOX", enc);
        blockRecords.UInt(BlocksOffset);

        var header = new Buf(data, 0);
        Encoding.ASCII.GetBytes("AC1009").CopyTo(data, 0);
        header.Pos = 0x0C;
        header.Byte(0);
        header.Short(0);
        header.Short(0);
        header.Short(200);
        header.Byte(0);
        header.Int(EntitiesOffset);
        header.Int(entitiesEnd);
        header.Int(BlocksOffset);
        header.Int(blockSize);
        header.Int(ExtrasOffset);
        header.Int(0);
        header.Descriptor(39, 1, BlockRecordOffset);
        header.Descriptor(39, 3, LayerOffset);
        header.Descriptor(196, 2, StyleOffset);
        header.Descriptor(189, 2, LTypeOffset);
        header.Descriptor(0, 0, 0);

        header.Pos = 0x5E;
        header.Skip(24); // INSBASE
        header.Short(0); // PLINEGEN
        header.Skip(48); // EXTMIN, EXTMAX
        header.Skip(32); // LIM
        header.Skip(24); // VIEWCTR
        header.Double(1000); // VIEWSIZE
        header.Short(0); // SNAPMODE
        header.Skip(16); // SNAPUNIT
        header.Skip(16); // SNAPBASE
        header.Double(0); // SNAPANG
        header.Skip(6);
        header.Skip(16); // GRIDUNIT
        header.Skip(10);
        header.Double(2.5); // LTSCALE
        header.Double(3.5); // TEXTSIZE
        header.Double(0); // TRACEWID
        header.Short(1); // CLAYER
        header.Skip(8);
        header.Skip(6);
        header.Short(0);
        header.Double(1); // aspect
        header.Short(0); // LUNITS decimal
        header.Short(3); // LUPREC
        header.Short(0); // AXISMODE
        header.Skip(16); // AXISUNIT
        header.Skip(16); // SKETCHINC, FILLETRAD
        header.Short(0); // AUNITS deg
        header.Short(2); // AUPREC
        header.Short(1); // TEXTSTYLE
        header.Skip(4);
        header.Skip(15);
        header.Skip(80);
        header.Skip(7);
        header.Short(0); // LIMCHECK
        header.Skip(45);
        header.Skip(16);
        header.Skip(24);
        header.Skip(144);
        header.Short(0);
        header.Short(0);
        header.Byte(0);
        header.Skip(16);
        header.Skip(33);
        header.Short(0); // CIRCLEZOOM
        header.Short(0); // COORDS
        header.Short(5); // CECOLOR
        header.Short(1); // CELTYPE
        header.Skip(32);
        header.Skip(6);
        header.Skip(14);
        header.Skip(8);
        header.Short(0); // ANGDIR
        header.Short(3); // PDMODE
        header.Double(4.5); // PDSIZE
        header.Double(0); // PLINEWID
        header.Skip(10);
        header.Skip(40);
        header.Skip(4);
        header.Skip(32);
        header.Skip(16);
        header.Skip(8);
        header.Skip(16);
        header.Short(0); // MIRRTEXT
        header.Descriptor(0, 0, 0); // UCS
        header.Short(40); // DWGCODEPAGE: 949
        header.Skip(96);
        header.Skip(32);
        header.Short(0); // VIEWMODE
        header.Byte(0); // DIMTOFL
        header.Skip(66);
        header.Skip(3);
        header.Skip(8);
        header.Skip(33);
        header.Short(0); // HANDLING
        header.Skip(8);
        header.Skip(10);
        header.Descriptor(0, 0, 0); // VPORT
        header.Skip(8);
        header.Descriptor(0, 0, 0); // APPID (header variable count >= 160)
        header.Short(0); // WORLDVIEW
        header.Short(0);
        header.Short(0);
        header.Descriptor(322, 1, DimStyleOffset);
        header.Short(0); // current dimstyle
        header.Skip(3);
        header.Skip(6);
        header.Skip(8);
        header.Skip(32);
        header.Skip(128);
        header.Skip(8);
        header.Skip(72);
        header.Short(0); // PUCSNAME
        header.Skip(6);
        header.Skip(48);
        header.Skip(32);
        header.Skip(24);
        header.Descriptor(0, 0, 0); // VX
        header.Short(1); // MAXACTVP
        header.Double(0.5); // DIMGAP
        header.Double(0); // PELEVATION
        return data;
    }

    private static void WriteLinetype(Buf b, string name, string description, int dashCount,
        double[] pattern, Encoding enc)
    {
        WriteEntryHeader(b, 0, name, enc);
        b.Fixed(description, enc, 48);
        b.Byte(0); // alignment
        b.Byte((byte)dashCount);
        b.Double(0); // total pattern length
        for (var i = 0; i < 12; i++) b.Double(i < pattern.Length ? pattern[i] : 0);
    }

    private static void WriteStyle(Buf b, string name, double height, double width, double oblique,
        string filename, Encoding enc)
    {
        WriteEntryHeader(b, 0, name, enc);
        b.Double(height);
        b.Double(width);
        b.Double(oblique);
        b.Byte(0); // mirror flag
        b.Double(0); // last height
        b.Fixed(filename, enc, 64);
        b.Fixed("", enc, 64);
    }

    private static void WriteEntryHeader(Buf b, byte flags, string name, Encoding enc)
    {
        b.Byte(flags);
        b.Fixed(name, enc, 32);
        b.Short(0); // used count
    }

    private static void WriteBlockSection(Buf b)
    {
        var start = b.Pos;
        b.Byte(12); // BLOCK
        b.Byte(0);
        var sizePos = b.Pos;
        b.Short(0);
        b.Short(0); // layer
        b.Short(0); // options
        b.Double(5); // base point
        b.Double(7);
        PatchSize(b, start, sizePos);

        start = b.Pos;
        b.Byte(1); // LINE
        b.Byte(0);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(0); // layer
        b.Short(0); // options
        b.Double(0);
        b.Double(0);
        b.Double(0);
        b.Double(2);
        b.Double(3);
        b.Double(0);
        PatchSize(b, start, sizePos);

        b.Byte(13); // ENDBLK
        b.Byte(0);
        b.Short(4);
    }

    private static void WriteModelSpace(Buf b, Encoding enc)
    {
        // LINE, colour override.
        var start = b.Pos;
        b.Byte(1);
        b.Byte(0x01);
        var sizePos = b.Pos;
        b.Short(0);
        b.Short(1); // layer
        b.UShort(0); // options
        b.Byte(3); // colour
        b.Double(1);
        b.Double(2);
        b.Double(0);
        b.Double(4);
        b.Double(6);
        b.Double(0);
        PatchSize(b, start, sizePos);

        // ARC.
        start = b.Pos;
        b.Byte(8);
        b.Byte(0);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(0); // layer
        b.UShort(0); // options
        b.Double(100);
        b.Double(200);
        b.Double(25);
        b.Double(0.5);
        b.Double(2.5);
        PatchSize(b, start, sizePos);

        // CIRCLE, linetype override.
        start = b.Pos;
        b.Byte(3);
        b.Byte(0x02);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(1); // layer
        b.UShort(0); // options
        b.Short(1); // linetype
        b.Double(10);
        b.Double(20);
        b.Double(5);
        PatchSize(b, start, sizePos);

        // TEXT with rotation, width factor, oblique, style, alignment and codepage text.
        start = b.Pos;
        b.Byte(7);
        b.Byte(0x01);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(1); // layer
        b.UShort(0x016F); // rotation | width | oblique | style | halign | align point | valign
        b.Byte(2); // colour
        b.Double(11);
        b.Double(22);
        b.Double(4);
        b.VariableText("도면 A", enc);
        b.Double(0.5); // rotation
        b.Double(0.8); // width factor
        b.Double(0.1); // oblique
        b.Byte(1); // style index
        b.Byte(1); // horizontal alignment: center
        b.Double(33); // alignment point
        b.Double(44);
        b.Byte(3); // vertical alignment: top
        PatchSize(b, start, sizePos);

        // INSERT.
        start = b.Pos;
        b.Byte(14);
        b.Byte(0);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(0); // layer
        b.UShort(0x0007); // sx | sy | rotation
        b.Short(0); // block index
        b.Double(50);
        b.Double(60);
        b.Double(2);
        b.Double(3);
        b.Double(1.5);
        PatchSize(b, start, sizePos);

        // Closed POLYLINE with two vertices and a bulge on the first.
        start = b.Pos;
        b.Byte(19);
        b.Byte(0);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(0); // layer
        b.UShort(0x0007); // flags | start width | end width
        b.Byte(1); // closed
        b.Double(0); // start width
        b.Double(0.4); // end width
        PatchSize(b, start, sizePos);

        start = b.Pos;
        b.Byte(20); // VERTEX
        b.Byte(0);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(0); // layer
        b.UShort(0x0004); // bulge
        b.Double(0);
        b.Double(0);
        b.Double(0.5);
        PatchSize(b, start, sizePos);

        start = b.Pos;
        b.Byte(20); // VERTEX
        b.Byte(0);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(0); // layer
        b.UShort(0x0004); // bulge
        b.Double(10);
        b.Double(0);
        b.Double(0);
        PatchSize(b, start, sizePos);

        b.Byte(17); // SEQEND
        b.Byte(0);
        b.Short(4);

        // Linear DIMENSION with text, rotation and style.
        start = b.Pos;
        b.Byte(23);
        b.Byte(0);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(1); // layer
        b.UShort(0x811E); // flags | text | point13 | point14 | rotation | style
        b.Short(0); // block index
        b.Double(5); // definition point
        b.Double(6);
        b.Double(0);
        b.Double(7); // text middle point
        b.Double(8);
        b.Byte(0); // linear
        b.VariableText("4 - <>", enc);
        b.Double(2); // point13
        b.Double(3);
        b.Double(0);
        b.Double(8); // point14
        b.Double(3);
        b.Double(0);
        b.Double(0.25); // rotation
        b.Short(0); // dimstyle index
        PatchSize(b, start, sizePos);

        // Radius DIMENSION: group 10 is the centre, 15 a point on the curve.
        start = b.Pos;
        b.Byte(23);
        b.Byte(0);
        sizePos = b.Pos;
        b.Short(0);
        b.Short(1); // layer
        b.UShort(0x8026); // flags | text | point15 | style
        b.Short(0); // block index
        b.Double(100); // definition point: centre
        b.Double(100);
        b.Double(0);
        b.Double(70); // text middle point
        b.Double(112);
        b.Byte(4); // radius
        b.VariableText("R<>", enc);
        b.Double(104); // point15: point on the curve
        b.Double(103);
        b.Double(0);
        b.Short(0); // dimstyle index
        PatchSize(b, start, sizePos);

        // SOLID has no BkCad equivalent and is skipped, but must be reported.
        b.Byte(11);
        b.Byte(0);
        b.Short(4);
    }

    private static void PatchSize(Buf b, int start, int sizePos) =>
        BinaryPrimitives.WriteInt16LittleEndian(b.Data.AsSpan(sizePos), (short)(b.Pos - start));

    private sealed class Buf(byte[] data, int pos)
    {
        public readonly byte[] Data = data;
        public int Pos = pos;

        public void Byte(byte v) => Data[Pos++] = v;

        public void Short(short v)
        {
            BinaryPrimitives.WriteInt16LittleEndian(Data.AsSpan(Pos), v);
            Pos += 2;
        }

        public void UShort(ushort v)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(Data.AsSpan(Pos), v);
            Pos += 2;
        }

        public void Int(int v)
        {
            BinaryPrimitives.WriteInt32LittleEndian(Data.AsSpan(Pos), v);
            Pos += 4;
        }

        public void UInt(uint v)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(Pos), v);
            Pos += 4;
        }

        public void Double(double v)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(Data.AsSpan(Pos), v);
            Pos += 8;
        }

        public void Skip(int bytes) => Pos += bytes;

        public void Fixed(string text, Encoding enc, int length)
        {
            var bytes = enc.GetBytes(text);
            if (bytes.Length >= length)
                bytes.AsSpan(0, length - 1).CopyTo(Data.AsSpan(Pos));
            else
                bytes.CopyTo(Data.AsSpan(Pos));
            Pos += length;
        }

        public void VariableText(string text, Encoding enc)
        {
            var bytes = enc.GetBytes(text);
            Short((short)bytes.Length);
            bytes.CopyTo(Data.AsSpan(Pos));
            Pos += bytes.Length;
        }

        public void Descriptor(int itemSize, int count, int seeker)
        {
            UShort((ushort)itemSize);
            UShort((ushort)count);
            Short(0);
            Int(seeker);
        }
    }
}
