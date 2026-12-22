using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using BkCad.ThreeD.Formats.Stl;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

public class StlTests
{
    private readonly record struct P(double X, double Y, double Z);

    /// <summary>Outward-wound triangles of a 10 mm cube at the origin.</summary>
    private static List<(P A, P B, P C)> CubeTriangles()
    {
        var facets = new List<(P, P, P)>();
        void Quad(P a, P b, P c, P d)
        {
            facets.Add((a, b, c));
            facets.Add((a, c, d));
        }
        Quad(new(0, 0, 0), new(0, 10, 0), new(10, 10, 0), new(10, 0, 0));
        Quad(new(0, 0, 10), new(10, 0, 10), new(10, 10, 10), new(0, 10, 10));
        Quad(new(0, 0, 0), new(10, 0, 0), new(10, 0, 10), new(0, 0, 10));
        Quad(new(0, 10, 0), new(0, 10, 10), new(10, 10, 10), new(10, 10, 0));
        Quad(new(0, 0, 0), new(0, 0, 10), new(0, 10, 10), new(0, 10, 0));
        Quad(new(10, 0, 0), new(10, 10, 0), new(10, 10, 10), new(10, 0, 10));
        return facets;
    }

    private static byte[] BinaryStl(IEnumerable<(P A, P B, P C)> tris, string header = "BkCad test STL")
    {
        var list = tris.ToList();
        var buf = new byte[84 + 50 * list.Count];
        var h = Encoding.ASCII.GetBytes(header);
        Array.Copy(h, 0, buf, 0, Math.Min(h.Length, 80));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(80), (uint)list.Count);
        var o = 84;
        foreach (var (a, b, c) in list)
        {
            o += 12;
            foreach (var p in new[] { a, b, c })
            {
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o), (float)p.X);
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 4), (float)p.Y);
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 8), (float)p.Z);
                o += 12;
            }
            o += 2;
        }
        return buf;
    }

    private static byte[] TextStl(IEnumerable<(P A, P B, P C)> tris, string name = "test")
    {
        var sb = new StringBuilder();
        static string F(double v) => v.ToString("G9", CultureInfo.InvariantCulture);
        sb.Append("solid ").Append(name).Append("\r\n");
        foreach (var (a, b, c) in tris)
        {
            sb.Append("  facet normal 0 0 1\r\n    outer loop\r\n");
            foreach (var p in new[] { a, b, c })
                sb.Append("      vertex ").Append(F(p.X)).Append(' ').Append(F(p.Y)).Append(' ').Append(F(p.Z)).Append("\r\n");
            sb.Append("    endloop\r\n  endfacet\r\n");
        }
        sb.Append("endsolid ").Append(name).Append("\r\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static (ModelBuilder Builder, BuildResult Result, StlImport Import) Build(byte[] data)
    {
        var import = Stl.Import(data);
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { new ImportFeature { Id = "i", Name = "i", Format = "stl", Blob = "b", FileName = "x.stl" } },
            Blobs = new() { ["b"] = import.Mesh },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok, res.Status[0].Error);
        return (b, res, import);
    }

    [Fact]
    public void OpensABinaryCubeAsASolidBody()
    {
        var (b, res, import) = Build(BinaryStl(CubeTriangles()));
        Assert.Equal(12, import.Triangles);
        Assert.Equal(1, import.Solids);
        Assert.Equal(0, import.Sheets);
        Assert.Equal(0, import.Skipped);
        Assert.Equal(6, import.Faces);
        Assert.Equal(6, res.Faces.Count);
        Assert.Equal(12, res.Edges.Count);
        Assert.All(res.Edges, e => H.CloseTo(10, e.Length, 6));

        var mp = b.MassProperties()!;
        Assert.True(mp.Solid);
        H.CloseTo(1000, mp.Volume, 6);
        H.CloseTo(600, mp.Area, 6);
        H.CloseTo(5, mp.Center.X, 6); H.CloseTo(5, mp.Center.Y, 6); H.CloseTo(5, mp.Center.Z, 6);
        Assert.NotNull(res.Bbox);
        H.CloseTo(0, res.Bbox!.Min.X, 6); H.CloseTo(10, res.Bbox.Max.X, 6);
        H.CloseTo(0, res.Bbox.Min.Z, 6); H.CloseTo(10, res.Bbox.Max.Z, 6);

        var top = res.Faces.FindIndex(f => f.Normal is { Z: > 0.99 });
        var bottom = res.Faces.FindIndex(f => f.Normal is { Z: < -0.99 });
        Assert.True(top >= 0 && bottom >= 0);
        Assert.All(res.Faces, f => H.CloseTo(100, f.Area, 6));
        var m = b.Measure(MeasureTarget.Face(top), MeasureTarget.Face(bottom));
        H.CloseTo(10, m.Distance, 6);
        // A face and a corner away from it.
        var m2 = b.Measure(MeasureTarget.Face(top), MeasureTarget.Vertex(new Vec3(10, 10, 0)));
        H.CloseTo(10, m2.Distance, 6);
    }

    [Fact]
    public void OpensATextCubeTheSameWay()
    {
        var (b, res, import) = Build(TextStl(CubeTriangles()));
        Assert.Equal(12, import.Triangles);
        Assert.Equal(1, import.Solids);
        Assert.Equal(6, res.Faces.Count);
        var mp = b.MassProperties()!;
        Assert.True(mp.Solid);
        H.CloseTo(1000, mp.Volume, 6);
    }

    [Fact]
    public void TreatsBinaryDataWhoseHeaderStartsWithSolidAsBinary()
    {
        // Binary headers often begin with "solid"; the size must win over the word.
        var data = BinaryStl(CubeTriangles(), "solid exported by a CAD system");
        Assert.StartsWith("solid ", Encoding.ASCII.GetString(data, 0, 6));
        var import = Stl.Import(data);
        Assert.Equal(12, import.Triangles);
        Assert.Equal(1, import.Solids);

        // Some writers pad binary files after the triangles: the size no longer
        // matches exactly, so the header contents tell binary from text.
        var padded = data.Concat(new byte[7]).ToArray();
        var paddedImport = Stl.Import(padded);
        Assert.Equal(12, paddedImport.Triangles);
        Assert.Equal(1, paddedImport.Solids);
    }

    [Fact]
    public void HandlesMultipleTextSolidsInOneFile()
    {
        var a = CubeTriangles();
        var b = CubeTriangles().Select(t => (new P(t.A.X + 20, t.A.Y, t.A.Z), new P(t.B.X + 20, t.B.Y, t.B.Z), new P(t.C.X + 20, t.C.Y, t.C.Z))).ToList();
        var text = Encoding.UTF8.GetString(TextStl(a, "one")) + "\n" + Encoding.UTF8.GetString(TextStl(b, "two"));
        var import = Stl.Import(Encoding.UTF8.GetBytes(text));
        Assert.Equal(24, import.Triangles);
        Assert.Equal(2, import.Solids);
        Assert.Equal(12, import.Faces);
        var (builder, _, _) = Build(Encoding.UTF8.GetBytes(text));
        var mp = builder.MassProperties()!;
        Assert.True(mp.Solid);
        H.CloseTo(2000, mp.Volume, 5);
    }

    [Fact]
    public void OpensAnOpenMeshAsASurface()
    {
        var quad = new List<(P, P, P)>
        {
            (new(0, 0, 0), new(10, 0, 0), new(10, 10, 0)),
            (new(0, 0, 0), new(10, 10, 0), new(0, 10, 0)),
        };
        var (b, res, import) = Build(BinaryStl(quad));
        Assert.Equal(0, import.Solids);
        Assert.Equal(1, import.Sheets);
        Assert.Equal(1, import.Faces);
        Assert.Single(res.Faces);
        H.CloseTo(100, res.Faces[0].Area, 6);
        Assert.NotNull(res.Faces[0].Normal);
        var mp = b.MassProperties()!;
        Assert.False(mp.Solid);
        H.CloseTo(100, mp.Area, 6);
        var m = b.Measure(MeasureTarget.Face(0), MeasureTarget.Vertex(new Vec3(5, 5, 7)));
        H.CloseTo(7, m.Distance, 6);
    }

    [Fact]
    public void ClosesAMissingPlanarFaceAutomatically()
    {
        // Drop the two top facets; the four side faces leave one planar boundary loop.
        var tris = CubeTriangles();
        var open = tris.Where((_, i) => i != 2 && i != 3).ToList();
        var (b, res, import) = Build(BinaryStl(open));
        Assert.Equal(10, import.Triangles);
        Assert.Equal(1, import.Solids);
        Assert.Equal(0, import.Sheets);
        Assert.Equal(6, import.Faces);
        var mp = b.MassProperties()!;
        Assert.True(mp.Solid);
        H.CloseTo(1000, mp.Volume, 5);
        H.CloseTo(600, mp.Area, 5);
        Assert.All(res.Faces, f => H.CloseTo(100, f.Area, 5));
    }

    [Fact]
    public void TurnsAnInsideOutClosedMeshIntoASolid()
    {
        var inverted = CubeTriangles().Select(t => (t.A, t.C, t.B)).ToList();
        var (b, _, import) = Build(BinaryStl(inverted));
        Assert.Equal(1, import.Solids);
        Assert.Equal(0, import.Sheets);
        var mp = b.MassProperties()!;
        Assert.True(mp.Solid);
        H.CloseTo(1000, mp.Volume, 5);
        H.CloseTo(600, mp.Area, 5);
    }

    [Fact]
    public void SkipsDegenerateFacets()
    {
        var tris = CubeTriangles();
        tris.Add((new(1, 1, 1), new(2, 2, 2), new(3, 3, 3)));
        tris.Add((new(1, 1, 1), new(1, 1, 1), new(1, 1, 1)));
        var (b, _, import) = Build(BinaryStl(tris));
        Assert.Equal(14, import.Triangles);
        Assert.Equal(2, import.Skipped);
        Assert.Equal(1, import.Solids);
        H.CloseTo(1000, b.MassProperties()!.Volume, 6);
    }

    [Fact]
    public void ReadsSingleFacetTextMesh()
    {
        var text = "solid tri\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 10 0 0\nvertex 0 10 0\nendloop\nendfacet\nendsolid tri\n";
        var import = Stl.Import(Encoding.UTF8.GetBytes(text));
        Assert.Equal(1, import.Triangles);
        Assert.Equal(0, import.Solids);
        Assert.Equal(1, import.Sheets);
        Assert.Equal(1, import.Faces);
    }

    [Fact]
    public void RejectsEmptyAndUnreadableFiles()
    {
        Assert.Contains("empty", Assert.Throws<FeatureError>(() => Stl.Import(Array.Empty<byte>())).Message);
        Assert.Contains("no triangles", Assert.Throws<FeatureError>(() => Stl.Import(Encoding.ASCII.GetBytes("solid x\nendsolid x\n"))).Message);
        Assert.Contains("only degenerate", Assert.Throws<FeatureError>(() =>
            Stl.Import(BinaryStl(new[] { (new P(0, 0, 0), new P(1, 1, 1), new P(2, 2, 2)) }))).Message);

        var truncated = BinaryStl(CubeTriangles());
        var cut = truncated.AsSpan(0, truncated.Length - 10).ToArray();
        Assert.Contains("damaged", Assert.Throws<FeatureError>(() => Stl.Import(cut)).Message);

        Assert.Contains("damaged", Assert.Throws<FeatureError>(() => Stl.Import(Encoding.ASCII.GetBytes("solid x\nfacet normal 0 0 1\n"))).Message);
        Assert.Contains("damaged", Assert.Throws<FeatureError>(() => Stl.Import(Encoding.ASCII.GetBytes("not an stl file"))).Message);
    }

    [Fact]
    public void ReadsAndBuildsTheStoredMesh()
    {
        var import = Stl.Import(BinaryStl(CubeTriangles()));
        Assert.Null(Stl.CheckMesh(import.Mesh));
        Assert.NotNull(Stl.CheckMesh("BkCad mesh is not this"));
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { new ImportFeature { Id = "i", Name = "i", Format = "stl", Blob = "b", FileName = "cube.stl" } },
            Blobs = new() { ["b"] = import.Mesh },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok);
        Assert.True(res.MeshOnly);
        Assert.True(b.HasBody);
        var mp = b.MassProperties()!;
        H.CloseTo(1000, mp.Volume, 6);
        H.CloseTo(100000.0 / 6, mp.Inertia[0], 6);
        H.CloseTo(0, mp.Inertia[1], 6);
    }
}
