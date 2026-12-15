// Ported from reference/everything/src/parametric/tests/sldprt.test.ts (AGPL-3.0-only).
// SolidWorks part import: the Parasolid solid inside .sldprt files is
// converted to STEP and read back by the real kernel. The fixtures are
// controlled parts from the sldprt-format-research corpus (MIT); the expected
// volumes are those of SolidWorks' own STEP export of the same parts.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BkCad.Parametric.Formats.Sldprt;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class SldprtTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "sldprt", name));

    private static (double Volume, int Faces) ImportStep(string step)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { new ImportFeature { Id = "i", Name = "i", Format = "step", Blob = "b", FileName = "" } },
            UpTo = 1,
            Blobs = new() { ["b"] = step },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok);
        return (b.MassProperties()!.Volume, res.Faces.Count);
    }

    [Fact]
    public void OpensSolidWorksParts()
    {
        var cases = new (string File, string Container, int Faces, double Volume)[]
        {
            // file, container, faces, volume (mm^3)
            ("cube-hole-sw2022.sldprt", "modern", 7, 1000 - Math.PI * 2.5 * 2.5 * 10),
            ("cube-shell-sw2011.sldprt", "ole2", 11, 424),
            ("cylinders-crossed-sw2022.sldprt", "modern", 8, 2474.926),
            ("loft-spline-sw2022.sldprt", "modern", 6, 739.805),
        };
        foreach (var (file, container, faces, volume) in cases)
        {
            var data = Fixture(file);
            Assert.Equal(container, Container.ReadStreams(data).Kind);
            var r = Sldprt.SolidWorksToStep(data, file);
            Assert.Equal(1, r.Solids);
            Assert.Equal(0, r.Sheets);
            Assert.Equal(faces, r.Faces);
            Assert.Equal(0, r.Skipped);
            Assert.Matches("^ISO-10303-21;", r.Step);
            var got = ImportStep(r.Step);
            Assert.Equal(faces, got.Faces);
            H.CloseTo(volume, got.Volume, 2);
        }
    }

    [Fact]
    public void KeepsExactGeometryWhereStepHasTheType()
    {
        var hole = Sldprt.SolidWorksToStep(Fixture("cube-hole-sw2022.sldprt"), "hole.sldprt").Step;
        Assert.Contains("CIRCLE(", hole);
        Assert.DoesNotContain("B_SPLINE", hole);
        // Parasolid metres become millimetres: the hole is 2.5 mm in radius.
        var m = Regex.Match(hole, "CYLINDRICAL_SURFACE[(]'',#[0-9]+,([0-9.E-]+)[)]");
        Assert.True(m.Success);
        H.CloseTo(2.5, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 9);
        // Crossed cylinders meet along exact ellipses.
        var crossed = Sldprt.SolidWorksToStep(Fixture("cylinders-crossed-sw2022.sldprt"), "x.sldprt").Step;
        Assert.Equal(4, Regex.Matches(crossed, "ELLIPSE[(]'',#[0-9]+,7[.]07106781186547[0-9]*,5[.][)]").Count);
    }

    [Fact]
    public void LeavesOutAFaceWhoseLoopRunsIntoACycle()
    {
        // Two damaged bytes (found by fuzzing) send a loop's chain of half-edges into a cycle.
        var ts = Container.FindTransmits(Container.ReadStreams(Fixture("cube-shell-sw2011.sldprt")).Streams)
            .Where(t => t.Kind != "deltas").ToList();
        var data = (byte[])ts.First(t => t.Stream == "Config-0-Partition").Data.Clone();
        Assert.Equal(new byte[] { 20, 168 }, new[] { data[3380], data[4980] });
        data[3380] = 31;
        data[4980] = 53;
        var x = Xt.ParseTransmit(data);
        var r = SldprtStep.WriteStep(new[]
        {
            new StepPart
            {
                Graph = new Graph(x.Nodes),
                Bodies = x.Nodes.Values.Where(n => n.Name == "BODY").ToList(),
            },
        }, "x");
        // It was 4.5 MB, with one loop of 100000 edges the geometry worker could not build for minutes.
        Assert.True(r.Text.Length < 100_000);
        Assert.True(r.Problems.Any(p => p.Contains("does not close")));
    }

    [Fact]
    public void ExplainsWhatItCannotOpen()
    {
        var part = Fixture("cube-hole-sw2022.sldprt");
        Assert.Contains("assemblies", Assert.Throws<SolidWorksError>(() => Sldprt.SolidWorksToStep(part, "a.SLDASM")).Message);
        Assert.Contains("drawings", Assert.Throws<SolidWorksError>(() => Sldprt.SolidWorksToStep(part, "a.slddrw")).Message);
        var text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("not a part file at all, just text", 40)));
        Assert.Throws<SolidWorksError>(() => Sldprt.SolidWorksToStep(text, "a.sldprt"));
        // A part whose streams were cut short has no readable solid.
        Assert.Throws<SolidWorksError>(() => Sldprt.SolidWorksToStep(part.Take(4000).ToArray(), "a.sldprt"));
    }

    [Fact]
    public void DoesNotAllocateWhatADamagedFileOnlyClaims()
    {
        // Every stream of an OLE2 part claims to be 256 MB long; the chains are short.
        var d = Fixture("cube-shell-sw2011.sldprt");
        var ss = 1 << BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(30));
        var fat = (BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(76)) + 1) * ss;
        var patched = 0;
        uint sec = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(48));
        for (var guard = 0; sec < 0xfffffff0 && guard < 100; sec = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)(fat + sec * 4))), guard++)
        {
            for (var o = (int)((sec + 1) * ss); o < (int)((sec + 2) * ss); o += 128)
                if (d[o + 66] == 2) { BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(o + 120), 0x0fffffff); patched++; }
        }
        Assert.True(patched > 10);
        var (_, streams) = Container.ReadStreams(d);
        var total = streams.Values.Sum(s => (long)s.Length);
        Assert.True(total < 4L * d.Length);
    }

    private static XtNode MakeNode(int id, string name, Dictionary<string, object?> f)
        => new() { Type = 0, Name = name, Id = id, F = f };

    [Fact]
    public void ChecksKnotMultiplicitiesBeforeExpandingThem()
    {
        // A damaged file's multiplicities can ask for billions of knots; this curve needs 6.
        var nodes = new Dictionary<int, XtNode>
        {
            [1] = MakeNode(1, "BSPLINE_CURVE", new() { ["nurbs"] = 2.0 }),
            [2] = MakeNode(2, "NURBS_CURVE", new() { ["degree"] = 2.0, ["n_vertices"] = 3.0, ["vertex_dim"] = 3.0, ["bspline_vertices"] = 3.0, ["knots"] = 4.0, ["knot_mult"] = 5.0, ["rational"] = false }),
            [3] = MakeNode(3, "BSPLINE_VERTICES", new() { ["vertices"] = new double[] { 0, 0, 0, 1, 0, 0, 2, 1, 0 } }),
            [4] = MakeNode(4, "KNOT_SET", new() { ["knots"] = Enumerable.Range(0, 100).Select(i => (double)i).ToArray() }),
            [5] = MakeNode(5, "KNOT_MULT", new() { ["mult"] = Enumerable.Repeat(32767.0, 100).ToArray() }),
        };
        var ex = Assert.Throws<GeomError>(() => Geom.NurbsCurve(new Graph(nodes), nodes[1]));
        Assert.Equal("Bad B-spline knot count", ex.Message);
        nodes[4] = MakeNode(4, "KNOT_SET", new() { ["knots"] = new double[] { 0, 1 } });
        nodes[5] = MakeNode(5, "KNOT_MULT", new() { ["mult"] = new double[] { 3, 3 } });
        Assert.Equal(new double[] { 0, 0, 0, 1, 1, 1 }, Geom.NurbsCurve(new Graph(nodes), nodes[1]).Knots);
    }

    [Fact]
    public void StopsAtANegativeLengthInsteadOfReadingTheSameRecordsAgain()
    {
        var b = new List<byte>();
        void Str(string s) => b.AddRange(s.Select(c => (byte)c));
        void I16(int v) => b.AddRange(new[] { (byte)((v >> 8) & 0xff), (byte)(v & 0xff) });
        void I32(int v) { var u = unchecked((uint)v); b.AddRange(new[] { (byte)((u >> 24) & 0xff), (byte)((u >> 16) & 0xff), (byte)((u >> 8) & 0xff), (byte)(u & 0xff) }); }
        Str("PS"); b.AddRange(new byte[] { 0, 0, 0, 1 }); Str("v"); b.AddRange(new byte[] { 0, 0, 0, 9 }); Str("SCH_13006");
        I16(9000); I16(0); b.AddRange(new byte[] { 0, 0 });
        // A type of its own with one variable-length text field, then a node of it
        // whose length steps back to the start of its own record.
        I16(8000); b.Add(1); b.Add(1); Str("X"); b.Add(1); Str("x"); b.Add(1); Str("s"); I16(0); I16(2); b.Add(1); Str("c"); b.Add(1);
        I32(0); I16(5);
        I16(8000); I32(-8); I16(6);
        I16(1);
        Assert.Throws<XtError>(() => Xt.ParseTransmit(b.ToArray()));
    }
}
