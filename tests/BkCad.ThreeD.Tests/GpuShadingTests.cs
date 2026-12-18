// The A/B proof for the D3D11 shaded pass: the same mesh, the same camera, the same theme, drawn
// by the software rasteriser and by the GPU, then compared pixel by pixel. Measured, the frames are
// identical on every ortho case and within one least-significant step on the perspective ones, so
// the float shader and the CPU's 14-bit linear-light table agree once quantised to bytes; the slack
// in the thresholds below is for the silhouette ring and for depth ties, not for the shading.
//
// The cases are chosen so each part of the pass has a test that fails without it: the angled and
// perspective views carry the view and projection matrices (an axis-aligned ortho view cannot tell
// a matrix from its transpose), and the cube's six distinct face colours carry the face id, because
// a vertex buffer attribute that reads as zero still shades one uniform colour convincingly.

using System.Numerics;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Render;

namespace BkCad.ThreeD.Tests;

public class GpuShadingTests
{
    private const int Size = 120;

    private static RenderTheme TestTheme() => new()
    {
        Background = new[] { 1.0, 1.0, 1.0 },
        Model = new[] { 1.0, 0.0, 0.0 },
        Edge = new[] { 0.0, 0.0, 0.0 },
        Wire = new[] { 0.0, 0.0, 0.0 },
        HiddenEdge = new[] { 0.5, 0.5, 0.5 },
        Selection = new[] { 0.0, 0.0, 1.0 },
        Hover = new[] { 0.0, 1.0, 0.0 },
        Preview = new[] { 1.0, 1.0, 0.0 },
        PreviewCut = new[] { 1.0, 0.5, 0.0 },
        Cap = new[] { 0.5, 0.0, 0.0 },
    };

    /// <summary>A unit square facing the front camera, one face, smooth normals.</summary>
    private static MeshData Quad() => new()
    {
        Positions = new float[] { -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0 },
        Normals = new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1 },
        Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        VertexFace = new float[] { 0, 0, 0, 0 },
    };

    private static readonly float[][] CubeVerts =
    {
        new[] { 1f, -1, -1, 1, 1, -1, 1, 1, 1, 1, -1, 1 },
        new[] { -1f, -1, 1, -1, 1, 1, -1, 1, -1, -1, -1, -1 },
        new[] { -1f, 1, 1, 1, 1, 1, 1, 1, -1, -1, 1, -1 },
        new[] { -1f, -1, -1, 1, -1, -1, 1, -1, 1, -1, -1, 1 },
        new[] { -1f, -1, 1, 1, -1, 1, 1, 1, 1, -1, 1, 1 },
        new[] { 1f, -1, -1, -1, -1, -1, -1, 1, -1, 1, 1, -1 },
    };

    private static readonly float[][] CubeNormals =
    {
        new[] { 1f, 0, 0 }, new[] { -1f, 0, 0 }, new[] { 0, 1f, 0 },
        new[] { 0, -1f, 0 }, new[] { 0, 0, 1f }, new[] { 0, 0, -1f },
    };

    /// <summary>A 2x2x2 cube: four vertices and one face id per side, normals straight out.</summary>
    internal static MeshData Cube()
    {
        var pos = new List<float>();
        var nrm = new List<float>();
        var face = new List<float>();
        var idx = new List<uint>();
        for (var f = 0; f < 6; f++)
        {
            var first = (uint)(pos.Count / 3);
            var v = CubeVerts[f];
            for (var k = 0; k < 4; k++)
            {
                pos.Add(v[k * 3]); pos.Add(v[k * 3 + 1]); pos.Add(v[k * 3 + 2]);
                nrm.Add(CubeNormals[f][0]); nrm.Add(CubeNormals[f][1]); nrm.Add(CubeNormals[f][2]);
                face.Add(f);
            }
            idx.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
        }
        return new MeshData
        {
            Positions = pos.ToArray(), Normals = nrm.ToArray(),
            Indices = idx.ToArray(), VertexFace = face.ToArray(),
        };
    }

    // One linear-light colour per cube face, with the selected and hovered states the CPU
    // resolves into the same base and tint the shader is handed.
    private static readonly byte[] FaceColors =
    {
        255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255,
        255, 255, 0, 255, 255, 128, 0, 255, 128, 0, 255, 255,
    };

    // Selected, hovered and dimmed states, including overlaps: selection and hover take
    // precedence over dimming, as they do on the CPU.
    private static readonly byte[] FaceStates =
    {
        Renderer.STATE_SELECTED | Renderer.STATE_DIMMED, Renderer.STATE_HOVER, Renderer.STATE_DIMMED,
        0, Renderer.STATE_DIMMED, Renderer.STATE_HOVER | Renderer.STATE_DIMMED,
    };

    private static Renderer NewRenderer(string view, bool ortho, double dist)
    {
        var r = new Renderer(TestTheme());
        r.Camera.SetState(new CameraState(Vec3.Zero, dist, Camera.Views[view], ortho));
        r.Resize(Size, Size, 1);
        r.DisplayStyle = DisplayStyles.Shaded;
        r.ShowEdges = false;
        return r;
    }

    private static Vector4 Linear(byte r, byte g, byte b) =>
        new((float)Srgb.ToLinear(r), (float)Srgb.ToLinear(g), (float)Srgb.ToLinear(b), 1f);

    private static GpuFace[] PlainFaces(MeshData mesh)
    {
        var m = Srgb.ToLinear(TestTheme().Model);
        return GpuMeshPass.MakeFaces(mesh, new Vector4((float)m[0], (float)m[1], (float)m[2], 1f));
    }

    private static GpuFace[] TintedFaces(MeshData mesh)
    {
        var theme = TestTheme();
        var sel = Srgb.ToLinear(theme.Selection);
        var hover = Srgb.ToLinear(theme.Hover);
        var bg = Srgb.ToLinear(theme.Background);
        var count = mesh.VertexFace.Length == 0 ? 1 : (int)mesh.VertexFace.Max() + 1;
        var faces = new GpuFace[count];
        for (var f = 0; f < count; f++)
        {
            var state = f < FaceStates.Length ? FaceStates[f] : (byte)0;
            var tint = (state & Renderer.STATE_SELECTED) != 0
                ? new Vector4((float)sel[0], (float)sel[1], (float)sel[2], 0.62f)
                : (state & Renderer.STATE_HOVER) != 0
                    ? new Vector4((float)hover[0], (float)hover[1], (float)hover[2], 0.45f)
                    : Vector4.Zero;
            var dim = (state & Renderer.STATE_DIMMED) != 0 && tint.W == 0f
                ? new Vector4((float)bg[0], (float)bg[1], (float)bg[2], (float)Renderer.DimMix)
                : Vector4.Zero;
            faces[f] = new GpuFace
            {
                Base = Linear(FaceColors[f * 4], FaceColors[f * 4 + 1], FaceColors[f * 4 + 2]),
                Tint = tint,
                Dim = dim,
            };
        }
        return faces;
    }

    private static bool IsModel(uint p) => (p & 0x00FFFFFFu) != 0x00FFFFFFu;

    [Theory]
    [InlineData("warp", ViewNames.Front, true, 10)]
    [InlineData("hardware", ViewNames.Front, true, 10)]
    [InlineData("warp", ViewNames.Back, true, 10)]
    [InlineData("warp", ViewNames.Dimetric, true, 12)]
    [InlineData("warp", ViewNames.Trimetric, true, 14)]
    [InlineData("warp", ViewNames.Isometric, false, 12)]
    [InlineData("hardware", ViewNames.Isometric, false, 12)]
    public void ShadedPassMatchesTheSoftwareRasteriser(string tier, string view, bool ortho, double dist)
    {
        var mesh = Quad();
        var r = NewRenderer(view, ortho, dist);
        r.SetModel(mesh, 1, 1);
        AssertMatches(r, mesh, PlainFaces(mesh), null, tier);
    }

    [Theory]
    [InlineData("warp", ViewNames.Isometric, false, 6)]
    [InlineData("warp", ViewNames.Front, true, 6)]
    [InlineData("hardware", ViewNames.Trimetric, false, 7)]
    public void PerFaceColoursAndStatesMatchTheSoftwareRasteriser(string tier, string view, bool ortho, double dist)
    {
        var mesh = Cube();
        var r = NewRenderer(view, ortho, dist);
        r.SetModel(mesh, 6, 0);
        r.SetStates(FaceStates, Array.Empty<byte>());
        r.SetFaceColors(FaceColors);
        AssertMatches(r, mesh, TintedFaces(mesh), null, tier);
    }

    /// <summary>
    /// The section discard, checked on its own: the cut face is drawn by the rasteriser in both
    /// paths, so at this pass level a clipped frame is not comparable pixel for pixel. The plane
    /// x <= 0 through the cube is checkable exactly, because in a front ortho view world x maps
    /// straight to the screen column, so the kept half has to be the left half of an otherwise
    /// identical frame. (GpuBackendTests compares a whole sectioned frame, cap included.)
    /// </summary>
    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void SectionDiscardsTheWorldSideTheCpuDiscards(string tier)
    {
        var mesh = Cube();
        var r = NewRenderer(ViewNames.Front, true, 6);
        r.SetModel(mesh, 6, 0);
        r.SetStates(FaceStates, Array.Empty<byte>());
        r.SetFaceColors(FaceColors);
        r.Draw();

        var want = tier == "hardware" ? GpuTier.Hardware : GpuTier.Warp;
        var gpu = GpuDevice.TryCreate(Size, Size, want);
        if (gpu is null) return;
        using (gpu)
        using (var pass = new GpuMeshPass(gpu))
        {
            var theme = TestTheme();
            var faces = TintedFaces(mesh);
            // Renderer.ClipVec for SectionPlane(Normal = (1,0,0), Offset = 0): the shader and the
            // CPU's Frag both discard where dot(world, plane.xyz) + plane.w > 0.
            var clip = new[] { 1.0, 0.0, 0.0, 0.0 };

            uint At(uint[] p, int x, int y) => p[y * Size + x] & 0xFFFFFFu;
            var uncut = new uint[Size * Size];
            gpu.Clear(theme.Background[0], theme.Background[1], theme.Background[2]);
            pass.Render(gpu, mesh, faces, GpuFrame.From(r.Camera, null));
            gpu.Readback(uncut);
            var cut = new uint[Size * Size];
            gpu.Clear(theme.Background[0], theme.Background[1], theme.Background[2]);
            pass.Render(gpu, mesh, faces, GpuFrame.From(r.Camera, clip));
            gpu.Readback(cut);

            Assert.True(IsModel(uncut[60 * Size + 80]), "the unclipped frame does not cover the right half");
            Assert.True(IsModel(uncut[60 * Size + 40]), "the unclipped frame does not cover the left half");
            Assert.Equal(0xFFFFFFu, At(cut, 80, 60));
            Assert.Equal(At(uncut, 40, 60), At(cut, 40, 60));
            Assert.True(At(cut, 59, 60) != 0xFFFFFFu || At(cut, 58, 60) != 0xFFFFFFu,
                "nothing on the kept side survived");
            // Nothing beyond the plane may remain anywhere.
            for (var x = 62; x < Size - 2; x++)
                for (var y = 30; y < Size - 30; y++)
                    Assert.Equal(0xFFFFFFu, At(cut, x, y));
        }
    }

    private static void AssertMatches(Renderer r, MeshData mesh, GpuFace[] faces, double[]? clip, string tier)
    {
        r.Draw();
        var cpu = r.Pixels.ToArray();
        var cpuCoverage = cpu.Count(IsModel);
        Assert.True(cpuCoverage > 400, $"the CPU frame has no model to compare against ({cpuCoverage} px)");

        var want = tier == "hardware" ? GpuTier.Hardware : GpuTier.Warp;
        var gpu = GpuDevice.TryCreate(Size, Size, want);
        if (gpu is null) return;
        using (gpu)
        using (var pass = new GpuMeshPass(gpu))
        {
            var theme = TestTheme();
            gpu.Clear(theme.Background[0], theme.Background[1], theme.Background[2]);
            pass.Render(gpu, mesh, faces, GpuFrame.From(r.Camera, clip));

            var got = new uint[Size * Size];
            gpu.Readback(got);

            Assert.Equal(Bounds(cpu), Bounds(got));

            var total = 0L;
            var worst = 0;
            var worstAt = "";
            var bad = 0;
            var checkedPixels = 0;
            var coverage = got.Count(IsModel);
            for (var y = 2; y < Size - 2; y++)
            {
                for (var x = 2; x < Size - 2; x++)
                {
                    var i = y * Size + x;
                    // Only the interior: the outermost ring is where the two fill rules may differ.
                    if (!IsModel(cpu[i]) || !Inside(cpu, x, y) || !Inside(got, x, y)) continue;
                    var d = Diff(cpu[i], got[i]);
                    checkedPixels++;
                    total += d;
                    if (d > 16) bad++;
                    if (d > worst) { worst = d; worstAt = $"{x},{y}={cpu[i]:X8} vs {got[i]:X8}"; }
                }
            }
            Assert.True(checkedPixels > 200, $"only {checkedPixels} interior pixels to compare");
            // Measured on these cases: coverage differs by at most 17 px (the silhouette ring, where
            // the two fill rules disagree), mean channel error at most 0.173 steps, and exactly one
            // pixel per frame ever disagrees by more than 16 steps — a cube's shared edge, where the
            // CPU's polygon offset (Renderer.DrawSoftware enables it) can resolve the tie the other
            // way. The thresholds leave room for that single tie and catch anything broader.
            Assert.True(Math.Abs(coverage - cpuCoverage) <= Math.Max(12, cpuCoverage / 50),
                $"coverage differs: cpu {cpuCoverage}, gpu {coverage}");
            var mean = (double)total / checkedPixels;
            Assert.True(mean <= 2.0, $"mean channel error {mean:F3} steps over {checkedPixels} interior pixels, " +
                $"{bad} beyond 16, max {worst} at {worstAt}");
            Assert.True(bad <= Math.Max(2, checkedPixels / 100),
                $"{bad} of {checkedPixels} interior pixels beyond 16 steps, max {worst} at {worstAt}");
        }
    }

    /// <summary>True when the four neighbours are model pixels, i.e. the pixel is away from the silhouette.</summary>
    private static bool Inside(uint[] p, int x, int y) =>
        IsModel(p[(y - 1) * Size + x]) && IsModel(p[(y + 1) * Size + x]) &&
        IsModel(p[y * Size + x - 1]) && IsModel(p[y * Size + x + 1]);

    private static int Diff(uint a, uint b)
    {
        static int Ch(uint p, int shift) => (int)((p >> shift) & 255);
        return Math.Max(Math.Abs(Ch(a, 16) - Ch(b, 16)),
            Math.Max(Math.Abs(Ch(a, 8) - Ch(b, 8)), Math.Abs(Ch(a, 0) - Ch(b, 0))));
    }

    private static string Bounds(uint[] p)
    {
        var x0 = int.MaxValue; var x1 = -1; var y0 = int.MaxValue; var y1 = -1;
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                if (!IsModel(p[y * Size + x])) continue;
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        return x1 < 0 ? "empty" : $"{x0},{y0}-{x1},{y1}";
    }
}
