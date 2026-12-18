// The seam half of the GPU backend: the D3D11 face batches and the edge overlay that sits on them
// have to leave behind the pixel array and the depth array the software rasteriser would have
// produced, because the lines, the points, the tool solids and the pick pass keep running on the CPU
// against them. So these tests compare whole composited frames against a fully software frame and
// they check the depth buffer directly, since a depth convention that is off by the 0.5..1 remap
// still shades a convincing picture.
//
// These use the default theme on purpose. Its background is 0.906, 0.918, 0.933 rather than white,
// and a clear that linearised the colour would be invisible against 1,1,1: the target is UNORM, so
// it must be handed the sRGB value Renderer.Pack stores after encoding.

using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Render;

namespace BkCad.ThreeD.Tests;

public class GpuBackendTests
{
    private const int Size = 150;

    /// <summary>The shaded cube from the shading tests, with the twelve topological edges added so
    /// the CPU overlay has something to draw over the faces.</summary>
    internal static MeshData CubeWithEdges()
    {
        var mesh = GpuShadingTests.Cube();
        var seg = new List<float>();
        for (var axis = 0; axis < 3; axis++)
            foreach (var u in new[] { -1f, 1f })
                foreach (var v in new[] { -1f, 1f })
                {
                    // The four edges parallel to this axis, spanning -1..1 along it.
                    var p = new float[3];
                    p[(axis + 1) % 3] = u;
                    p[(axis + 2) % 3] = v;
                    p[axis] = -1;
                    seg.Add(p[0]); seg.Add(p[1]); seg.Add(p[2]);
                    p[axis] = 1;
                    seg.Add(p[0]); seg.Add(p[1]); seg.Add(p[2]);
                }
        mesh.EdgePositions = seg.ToArray();
        mesh.EdgeIds = Enumerable.Repeat(0f, 24).ToArray();
        for (var e = 0; e < 12; e++) { mesh.EdgeIds[e * 2] = e; mesh.EdgeIds[e * 2 + 1] = e; }
        return mesh;
    }

    /// <summary>A sphere whose latitude bands are separate faces: enough of them to stand in for an
    /// assembly, and the only mesh here big enough for the auto selection's cost floor.</summary>
    private static MeshData BandSphere(int segU, int segV, int bands)
    {
        var verts = (segU + 1) * (segV + 1);
        var pos = new float[verts * 3];
        var nrm = new float[verts * 3];
        var face = new float[verts];
        var idx = new uint[segU * segV * 6];
        var vi = 0;
        for (var v = 0; v <= segV; v++)
            for (var u = 0; u <= segU; u++)
            {
                var phi = Math.PI * v / segV;
                var th = 2 * Math.PI * u / segU;
                var nx = (float)(Math.Sin(phi) * Math.Cos(th));
                var ny = (float)(Math.Cos(phi));
                var nz = (float)(Math.Sin(phi) * Math.Sin(th));
                pos[vi * 3] = nx; pos[vi * 3 + 1] = ny; pos[vi * 3 + 2] = nz;
                nrm[vi * 3] = nx; nrm[vi * 3 + 1] = ny; nrm[vi * 3 + 2] = nz;
                face[vi] = Math.Min(bands - 1, v * bands / segV);
                vi++;
            }
        var ii = 0;
        for (var v = 0; v < segV; v++)
            for (var u = 0; u < segU; u++)
            {
                var a = (uint)(v * (segU + 1) + u);
                var b = a + 1;
                var d = a + (uint)(segU + 1);
                idx[ii++] = a; idx[ii++] = d; idx[ii++] = b;
                idx[ii++] = b; idx[ii++] = d; idx[ii++] = d + 1;
            }
        return new MeshData { Positions = pos, Normals = nrm, Indices = idx, VertexFace = face };
    }

    private static Renderer NewRenderer(BackendMode mode, string view, bool ortho, double dist, MeshData mesh,
        int faces, byte[]? faceState = null, GpuTier? tier = null, string? style = null,
        byte[]? edgeState = null)
    {
        var r = new Renderer(new RenderTheme()) { Backend = mode };
        r.Camera.SetState(new CameraState(Vec3.Zero, dist, Camera.Views[view], ortho));
        r.Resize(Size, Size, 1);
        r.DisplayStyle = style ?? DisplayStyles.ShadedEdges;
        r.SetModel(mesh, faces, mesh.EdgeIds.Length / 2);
        if (faceState != null || edgeState != null)
            r.SetStates(faceState ?? new byte[faces], edgeState ?? new byte[mesh.EdgeIds.Length / 2]);
        if (tier != null) r.GpuTierOverride = tier;
        return r;
    }

    private static uint[] Frame(Renderer r) { r.Draw(); return r.Pixels.ToArray(); }

    /// <summary>Channel distance per pixel, ignoring the outer ring where the two fill rules differ.</summary>
    private static (int worst, int bad, int checkedPixels, string at) Compare(uint[] a, uint[] b)
    {
        static int Ch(uint p, int shift) => (int)((p >> shift) & 255);
        var worst = 0; var bad = 0; var n = 0; var at = "";
        for (var y = 2; y < Size - 2; y++)
            for (var x = 2; x < Size - 2; x++)
            {
                var i = y * Size + x;
                var d = Math.Max(Math.Abs(Ch(a[i], 16) - Ch(b[i], 16)),
                    Math.Max(Math.Abs(Ch(a[i], 8) - Ch(b[i], 8)), Math.Abs(Ch(a[i], 0) - Ch(b[i], 0))));
                n++;
                if (d > 16) bad++;
                if (d > worst) { worst = d; at = $"{x},{y}: {a[i]:X8} vs {b[i]:X8}"; }
            }
        return (worst, bad, n, at);
    }

    [Theory]
    [InlineData("warp", ViewNames.Front, true, 6)]
    [InlineData("hardware", ViewNames.Front, true, 6)]
    [InlineData("warp", ViewNames.Isometric, false, 6)]
    [InlineData("hardware", ViewNames.Trimetric, false, 7)]
    public void GpuFacesAndEdgesMatchTheSoftwareFrame(string tier, string view, bool ortho, double dist)
    {
        var cpu = NewRenderer(BackendMode.Cpu, view, ortho, dist, CubeWithEdges(), 6);
        var gpu = NewRenderer(BackendMode.Gpu, view, ortho, dist, CubeWithEdges(), 6, tier: Tier(tier));
        var a = Frame(cpu);
        var b = Frame(gpu);
        Assert.Equal("gpu", gpu.ActiveBackend);
        Assert.True(gpu.EdgesOnGpu, "the overlay stayed on the rasteriser");
        var (worst, bad, n, at) = Compare(a, b);
        // Measured: the composited frames are identical in the ortho and warp cases, and differ on 2
        // of 21316 pixels in the hardware perspective one, both on the cube's silhouette. There the
        // two fill rules hand the pixel to a different face, and the edge overlay's depth test follows,
        // so one line pixel appears or disappears — a full line-to-face step, but only ever on the
        // ring. The count is what constrains that; the corner check is the background byte, which a
        // linearised clear would shift.
        Assert.True(b[0] == a[0], $"the clear colour differs: {a[0]:X8} against {b[0]:X8}");
        Assert.True(bad <= 6, $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
    }

    /// <summary>The gradient background on the GPU is the pixel shader the software path's per-row
    /// clear stands in for: the frame has to start at the top colour's byte on row 0, end at the
    /// bottom colour's on the last row and land on the rasteriser's bytes in between.</summary>
    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void GradientBackgroundMatchesTheSoftwareFrame(string tier)
    {
        static RenderTheme GradientTheme()
        {
            var t = new RenderTheme
            {
                BackgroundTop = new[] { 0.2, 0.4, 0.8 },
                BackgroundBottom = new[] { 0.8, 0.6, 0.2 },
            };
            return t;
        }
        var cpu = NewRenderer(BackendMode.Cpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6);
        cpu.Theme = GradientTheme();
        var gpu = NewRenderer(BackendMode.Gpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6, tier: Tier(tier));
        gpu.Theme = GradientTheme();
        var a = Frame(cpu);
        var b = Frame(gpu);
        Assert.Equal("gpu", gpu.ActiveBackend);
        Assert.Equal(0xFF3366CCu, a[0]);
        Assert.Equal(0xFF3366CCu, b[0]);
        Assert.Equal(0xFFCC9933u, a[Size * Size - 1]);
        Assert.Equal(0xFFCC9933u, b[Size * Size - 1]);
        Assert.NotEqual(a[2 * Size], a[(Size - 3) * Size]);
        var (worst, bad, n, at) = Compare(a, b);
        Assert.True(bad <= 6, $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
    }

    /// <summary>The overlay's world-space pull moves the segment ends towards the viewer on both
    /// backends: the CPU along the view axis or the end's own view ray in double, the GPU with the
    /// same vectors as float constants and a per-vertex rsqrt in the shader. A mesh with a chord
    /// tolerance to pull by must land on the rasteriser's pixels, in ortho and in perspective, and
    /// when the mesh carries a per-edge pull table each segment has to move by its own amount rather
    /// than by the uniform fallback.</summary>
    [Theory]
    [InlineData("warp", ViewNames.Front, true, false)]
    [InlineData("hardware", ViewNames.Front, true, false)]
    [InlineData("warp", ViewNames.Isometric, false, false)]
    [InlineData("hardware", ViewNames.Isometric, false, false)]
    [InlineData("warp", ViewNames.Front, true, true)]
    [InlineData("hardware", ViewNames.Front, true, true)]
    [InlineData("warp", ViewNames.Isometric, false, true)]
    [InlineData("hardware", ViewNames.Isometric, false, true)]
    public void GpuEdgePullMatchesTheSoftwareOverlay(string tier, string view, bool ortho, bool perEdge)
    {
        static MeshData Pulled(bool perEdge)
        {
            var m = CubeWithEdges();
            m.ChordTolerance = 0.3;
            if (perEdge)
            {
                // Even edges are drawn exactly (no pull), odd ones take the chord tolerance. The
                // front face's left edge (6) is even, so the table changes visible depth on both views.
                m.EdgePull = Enumerable.Range(0, 12).Select(e => e % 2 == 0 ? 0f : 0.3f).ToArray();
            }
            return m;
        }
        var cpu = NewRenderer(BackendMode.Cpu, view, ortho, 6, Pulled(perEdge), 6);
        var gpu = NewRenderer(BackendMode.Gpu, view, ortho, 6, Pulled(perEdge), 6, tier: Tier(tier));
        gpu.GpuReadbackForced = true;
        var a = Frame(cpu);
        var b = Frame(gpu);
        Assert.True(gpu.EdgesOnGpu, "the overlay stayed on the rasteriser");
        var (worst, bad, n, at) = Compare(a, b);
        // Measured: identical outside the boundary ring in ortho on both tiers, and 2 of 21316 pixels
        // differ in perspective, both on the cube's silhouette where an edge sample on one side faces
        // the face on the other: the shifted corner crosses a sample boundary on float rounding.
        Assert.True(bad <= 6, $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
        if (!perEdge) return;
        // The fixture has to split the two paths: the table must move the depth away from the uniform
        // pull somewhere, and the GPU has to land on the table's depth, not the uniform one.
        var uniform = NewRenderer(BackendMode.Cpu, view, ortho, 6, Pulled(false), 6);
        Frame(uniform);
        var split = 0; var splitWorst = 0f; var gpuWorst = 0f;
        for (var i = 0; i < a.Length; i++)
        {
            var vsUniform = Math.Abs(cpu.DepthBuffer[i] - uniform.DepthBuffer[i]);
            if (vsUniform <= 1e-5) continue;
            split++;
            splitWorst = Math.Max(splitWorst, vsUniform);
            // Boundary samples belong to a different primitive on the GPU; the colour filter drops them.
            if (a[i] != b[i]) continue;
            gpuWorst = Math.Max(gpuWorst, Math.Abs(cpu.DepthBuffer[i] - gpu.DepthBuffer[i]));
        }
        // Measured: 92 samples split in the front view (the one front-face edge the table leaves
        // unpulled) and many more in the isometric one.
        Assert.True(split > 50, $"the per-edge table only moved {split} depth samples off the uniform pull");
        Assert.True(gpuWorst <= 2e-4, $"the GPU depth is {gpuWorst:E2} off the per-edge pull (uniform differs by {splitWorst:E2})");
    }

    [Theory]
    [InlineData("warp", ViewNames.Isometric, false, 6)]
    [InlineData("hardware", ViewNames.Front, true, 6)]
    [InlineData("warp", ViewNames.Trimetric, false, 7)]
    public void GpuDepthIsTheRasterisersDepth(string tier, string view, bool ortho, double dist)
    {
        var cpu = NewRenderer(BackendMode.Cpu, view, ortho, dist, CubeWithEdges(), 6);
        var gpu = NewRenderer(BackendMode.Gpu, view, ortho, dist, CubeWithEdges(), 6, tier: Tier(tier));
        cpu.ShowEdges = false; gpu.ShowEdges = false;
        // The contract under test is the readback, and a frame the device can finish on its own does
        // not ask for one: the composited tail is GpuResolveTests' business instead.
        gpu.GpuReadbackForced = true;
        cpu.Draw(); gpu.Draw();
        var a = cpu.DepthBuffer;
        var b = gpu.DepthBuffer;
        Assert.Equal(a.Length, b.Length);
        var far = 0; var diff = 0; var worst = 0f; var interior = 0;
        for (var y = 1; y < Size - 1; y++)
            for (var x = 1; x < Size - 1; x++)
            {
                var i = y * Size + x;
                if (a[i] >= 1f && b[i] >= 1f) { far++; continue; }
                // A pixel counts only when it sits on one face in both buffers: the silhouette is
                // where the two fill rules disagree, and there the difference is which face won, not
                // the number the winner stored. On the front ortho case that jump is the cube's whole
                // depth, because the far side is the fallback the moment the near side stops covering.
                if (!Flat(a, i) || !Flat(b, i)) continue;
                interior++;
                var d = Math.Abs(a[i] - b[i]);
                if (d > worst) worst = d;
                if (d > 2e-4) diff++;
            }
        Assert.True(far > 0, "nothing was left uncovered, so the clear cannot be seen");
        Assert.True(interior > 1000, $"only {interior} comparable pixels");
        // The two rasterisers agree to float rounding; 2e-4 depth units is the slack allowed for it
        // and still small enough that a wrong bias or depth convention cannot pass.
        Assert.True(diff == 0, $"{diff} of {interior} interior depth values differ, worst {worst:E2}");
        Assert.True(worst <= 2e-4, $"worst depth difference {worst:E2}");
    }

    /// <summary>True for a covered pixel whose four neighbours hold nearly the same depth, i.e. a
    /// pixel in the middle of one face rather than on a silhouette or a shared edge.</summary>
    private static bool Flat(float[] d, int i) =>
        d[i] < 1f
        && Math.Abs(d[i - 1] - d[i]) < 8e-4 && Math.Abs(d[i + 1] - d[i]) < 8e-4
        && Math.Abs(d[i - Size] - d[i]) < 8e-4 && Math.Abs(d[i + Size] - d[i]) < 8e-4;

    /// <summary>The edge overlay's state rules: a hidden edge neither shades nor occludes, selected and
    /// hovered edges take their theme colours, and in the plain shaded style an unselected edge still
    /// writes depth while leaving the picture alone. All of that is per segment, from the edge id.
    ///
    /// Each side is compared against its own frame with the overlay switched off, which leaves only the
    /// overlay's pixels: the face rim, where the two fill rules hand a boundary sample to a different
    /// face, is a difference the framed comparison counts and this one deliberately does not.</summary>
    [Theory]
    [InlineData("warp", DisplayStyles.ShadedEdges)]
    [InlineData("hardware", DisplayStyles.ShadedEdges)]
    [InlineData("warp", DisplayStyles.Shaded)]
    [InlineData("hardware", DisplayStyles.Shaded)]
    public void GpuEdgeStatesMatchTheRasterisers(string tier, string style)
    {
        var states = new byte[12];
        for (var e = 2; e < states.Length; e++) states[e] = Renderer.STATE_HOVER;
        states[0] = Renderer.STATE_HIDDEN;
        // Selected is read before hovered, so this edge has to come out in the selection colour.
        states[1] = Renderer.STATE_SELECTED | Renderer.STATE_HOVER;
        var face = new byte[6];
        face[0] = Renderer.STATE_SELECTED;
        var cpu = NewRenderer(BackendMode.Cpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6,
            faceState: face, style: style, edgeState: states);
        var gpu = NewRenderer(BackendMode.Gpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6,
            faceState: face, style: style, edgeState: states, tier: Tier(tier));
        // The overlay-off reference differs by style: the plain shaded style has no edge switch at all,
        // its overlay being exactly the selected and hovered segments, while the shaded-with-edges style
        // draws a base trace whatever the states say and switches that off with ShowEdges.
        var offStates = style == DisplayStyles.Shaded ? new byte[12] : states;
        var refOff = NewRenderer(BackendMode.Cpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6,
            faceState: face, style: style, edgeState: offStates);
        var gpuOff = NewRenderer(BackendMode.Gpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6,
            faceState: face, style: style, edgeState: offStates, tier: Tier(tier));
        if (style != DisplayStyles.Shaded)
        {
            refOff.ShowEdges = false;
            gpuOff.ShowEdges = false;
        }
        var bare = Frame(refOff);
        var bareGpu = Frame(gpuOff);
        var a = Frame(cpu);
        var b = Frame(gpu);
        Assert.True(gpu.EdgesOnGpu, "the overlay stayed on the rasteriser");
        var (both, onlyCpu, onlyGpu, wrong) = OverlayStats(bare, a, bareGpu, b);
        var framed = Compare(a, b);
        // Measured on this fixture: the 720 overlay pixels the rasteriser lights on the adapter are
        // the same 720 the GPU lights, in the same colours (frame worst 1 LSB); the hidden edge
        // contributes nothing on either side. The cube's three back edges are hovered too, but they
        // sit behind its faces and stay occluded on both backends. WARP lights 719 of the 720 and
        // misses the one boundary sample at 87,67 where its fill rule hands the pixel to the face
        // instead of the line quad — the same rasteriser tie that shows up in the depth test below.
        var rimSlack = tier == "warp" ? 1 : 0;
        Assert.True(both > 700, $"the states only lit {both} shared overlay pixels");
        Assert.True(onlyCpu <= rimSlack, $"{onlyCpu} overlay pixels are missing from the GPU frame");
        Assert.True(onlyGpu == 0, $"{onlyGpu} overlay pixels are lit by the GPU and not the rasteriser");
        Assert.True(wrong == 0, $"{wrong} overlay pixels differ in colour, framed worst {framed.worst}");
        Assert.True(framed.bad <= rimSlack, $"{framed.bad} framed pixels differ, worst {framed.worst} at {framed.at}");
    }

    [Theory]
    [InlineData("warp", DisplayStyles.ShadedEdges)]
    [InlineData("hardware", DisplayStyles.ShadedEdges)]
    [InlineData("warp", DisplayStyles.Shaded)]
    [InlineData("hardware", DisplayStyles.Shaded)]
    public void GpuDimmedStatesMatchTheSoftwareFrame(string tier, string style)
    {
        var faces = new byte[6];
        for (var f = 0; f < faces.Length; f++) faces[f] = Renderer.STATE_DIMMED;
        faces[4] = 0;
        var edges = new byte[12];
        for (var e = 0; e < edges.Length; e++) edges[e] = Renderer.STATE_DIMMED;
        edges[3] = Renderer.STATE_SELECTED;
        var cpu = NewRenderer(BackendMode.Cpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6,
            faceState: faces, style: style, edgeState: edges);
        var gpu = NewRenderer(BackendMode.Gpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6,
            faceState: faces, style: style, edgeState: edges, tier: Tier(tier));
        var a = Frame(cpu);
        var b = Frame(gpu);
        Assert.True(gpu.EdgesOnGpu, "the overlay stayed on the rasteriser");
        var (worst, bad, n, at) = Compare(a, b);
        Assert.True(bad <= 6, $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
        Assert.True(b.All(p => p >> 24 == 0xFF), "the ghost blend changed the frame's alpha byte");
    }

    /// <summary>Three unit quads stacked in Z: face 0 at z=+1, face 1 at z=0, face 2 at z=-1.</summary>
    private static MeshData ThreeQuads()
    {
        return new MeshData
        {
            Positions = new float[]
            {
                -1, -1, 1, 1, -1, 1, 1, 1, 1, -1, 1, 1,
                -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0,
                -1, -1, -1, 1, -1, -1, 1, 1, -1, -1, 1, -1,
            },
            Normals = Enumerable.Repeat(new float[] { 0, 0, 1 }, 12).SelectMany(n => n).ToArray(),
            Indices = new uint[]
            {
                0, 1, 2, 0, 2, 3,
                4, 5, 6, 4, 6, 7,
                8, 9, 10, 8, 10, 11,
            },
            VertexFace = new float[] { 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2 },
            EdgeIds = Array.Empty<float>(),
        };
    }

    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void StackedGhostShellsBlendOnceOnBothBackends(string tier)
    {
        var mesh = ThreeQuads();
        var stacked = new byte[] { Renderer.STATE_DIMMED, Renderer.STATE_DIMMED, Renderer.STATE_SELECTED };
        var oneShell = new byte[] { Renderer.STATE_DIMMED, Renderer.STATE_HIDDEN, Renderer.STATE_SELECTED };
        Renderer Mk(BackendMode mode, byte[] faces) => NewRenderer(mode, ViewNames.Front, true, 6, mesh, 3,
            faceState: faces, edgeState: Array.Empty<byte>(), tier: mode == BackendMode.Gpu ? Tier(tier) : null);
        var cpu = Mk(BackendMode.Cpu, stacked);
        var gpu = Mk(BackendMode.Gpu, stacked);
        var a = Frame(cpu);
        var b = Frame(gpu);
        Assert.Equal("gpu", gpu.ActiveBackend);
        var (worst, bad, n, at) = Compare(a, b);
        Assert.True(bad <= 6, $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
        // The hidden middle shell changes nothing on either backend: the front shell is the only
        // ghost surface that blends, so a stack of nested shells stays one layer thick.
        var single = Frame(Mk(BackendMode.Cpu, oneShell));
        var extra = Compare(single, a);
        Assert.True(extra.worst <= 2, $"the shell behind the front one darkened the frame, worst {extra.worst} at {extra.at}");
        var gpuSingle = Frame(Mk(BackendMode.Gpu, oneShell));
        var gpuExtra = Compare(gpuSingle, b);
        Assert.True(gpuExtra.worst <= 2, $"the GPU blended the shell behind the front one, worst {gpuExtra.worst} at {gpuExtra.at}");
        Assert.True(b.All(p => p >> 24 == 0xFF), "the ghost blend changed the frame's alpha byte");
    }

    /// <summary>Ghost faces are translucent on both backends: a selected face hidden inside the
    /// ghosted shell is drawn opaque first and then seen through the ghosts in front of it, and the
    /// two backends have to agree on the blended bytes, not just on the opaque pass.</summary>
    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void SelectedFaceBehindGhostShellsShowsThroughOnBothBackends(string tier)
    {
        var allGhost = new byte[6];
        Array.Fill(allGhost, Renderer.STATE_DIMMED);
        var withSelected = (byte[])allGhost.Clone();
        withSelected[5] = Renderer.STATE_SELECTED;
        var edges = new byte[12];
        Array.Fill(edges, Renderer.STATE_DIMMED);
        Renderer Mk(BackendMode mode, byte[] faces) => NewRenderer(mode, ViewNames.Isometric, false, 6,
            CubeWithEdges(), 6, faceState: faces, edgeState: edges, tier: mode == BackendMode.Gpu ? Tier(tier) : null);
        var plain = Frame(Mk(BackendMode.Cpu, allGhost));
        var cpuGhost = Mk(BackendMode.Cpu, withSelected);
        var gpuGhost = Mk(BackendMode.Gpu, withSelected);
        var a = Frame(cpuGhost);
        var b = Frame(gpuGhost);
        Assert.Equal("gpu", gpuGhost.ActiveBackend);
        Assert.True(gpuGhost.EdgesOnGpu, "the overlay stayed on the rasteriser");
        // The selected back face is only ever painted through the ghost faces in front of it.
        var hidden = Compare(plain, a);
        Assert.True(hidden.bad > 100, $"the selected face behind the ghosts only changed {hidden.bad} pixels");
        var (worst, bad, n, at) = Compare(a, b);
        Assert.True(bad <= 6, $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
        Assert.True(b.All(p => p >> 24 == 0xFF), "the ghost blend changed the frame's alpha byte");
    }

    /// <summary>Per-pixel classification of what an overlay pass changed, in the interior ring:
    /// shared, missing from the GPU, added by it, and shared but differently coloured.</summary>
    private static (int both, int onlyCpu, int onlyGpu, int wrong) OverlayStats(
        uint[] bareCpu, uint[] cpuFrame, uint[] bareGpu, uint[] gpuFrame)
    {
        var both = 0; var onlyCpu = 0; var onlyGpu = 0; var wrong = 0;
        for (var y = 2; y < Size - 2; y++)
            for (var x = 2; x < Size - 2; x++)
            {
                var i = y * Size + x;
                var litA = cpuFrame[i] != bareCpu[i];
                var litB = gpuFrame[i] != bareGpu[i];
                if (litA && litB)
                {
                    both++;
                    if (cpuFrame[i] != gpuFrame[i]) wrong++;
                }
                else if (litA) onlyCpu++;
                else if (litB) onlyGpu++;
            }
        return (both, onlyCpu, onlyGpu, wrong);
    }

    /// <summary>A hidden edge has to be missing rather than merely uncoloured: the rasteriser returns
    /// before it writes colour or depth, so the GPU pass discards it. Comparing each backend's frame
    /// with and without the state isolates exactly the pixels that edge would have painted, which is the
    /// one place the rule can be seen, and both the set and its colour have to agree.</summary>
    [Theory]
    [InlineData("warp", DisplayStyles.ShadedEdges)]
    [InlineData("hardware", DisplayStyles.ShadedEdges)]
    [InlineData("warp", DisplayStyles.Shaded)]
    [InlineData("hardware", DisplayStyles.Shaded)]
    public void HiddenEdgesPaintNothingOnEitherBackend(string tier, string style)
    {
        // Edge 3 runs along x at y=+1, z=+1: the crease between the two front faces of the cube seen
        // from the isometric view, so hiding it has to change the picture. (The back edges 0, 4 and 8
        // stay behind the faces whether or not they are hidden, which would make them useless here.)
        var on = new byte[12];
        for (var e = 0; e < on.Length; e++) on[e] = e == 3 ? Renderer.STATE_HIDDEN : Renderer.STATE_HOVER;
        var off = new byte[12];
        for (var e = 0; e < off.Length; e++) off[e] = Renderer.STATE_HOVER;

        uint[] F(BackendMode mode, byte[] states, bool showEdges = true)
        {
            var r = NewRenderer(mode, ViewNames.Isometric, false, 6, CubeWithEdges(), 6,
                style: style, edgeState: states, tier: mode == BackendMode.Gpu ? Tier(tier) : null);
            r.ShowEdges = showEdges;
            return Frame(r);
        }

        var hidden = F(BackendMode.Cpu, on);
        var shown = F(BackendMode.Cpu, off);
        var gpuHidden = F(BackendMode.Gpu, on);
        var gpuShown = F(BackendMode.Gpu, off);
        // A hidden edge lets the face underneath show, and the two backends disagree about which face
        // owns a boundary sample, which is the mesh pass's own rim difference rather than this rule. The
        // plain frames, with no overlay anywhere, say which pixels those are: the shaded-with-edges
        // style switches its trace off with ShowEdges, the plain shaded one has nothing to switch off.
        var plain = F(BackendMode.Cpu, style == DisplayStyles.Shaded ? new byte[12] : off,
            style == DisplayStyles.Shaded);
        var gpuPlain = F(BackendMode.Gpu, style == DisplayStyles.Shaded ? new byte[12] : off,
            style == DisplayStyles.Shaded);
        var both = 0; var onlyCpu = 0; var onlyGpu = 0; var wrong = 0; var rim = 0;
        for (var y = 2; y < Size - 2; y++)
            for (var x = 2; x < Size - 2; x++)
            {
                var i = y * Size + x;
                var a = hidden[i] != shown[i];
                var b = gpuHidden[i] != gpuShown[i];
                if (!a && !b) continue;
                if (a && b) both++;
                else if (a) onlyCpu++;
                else onlyGpu++;
                if (plain[i] != gpuPlain[i]) { rim++; continue; }
                if (a && b && gpuHidden[i] != hidden[i]) wrong++;
            }
        Assert.True(both > 60, $"unhiding the edge only moved {both} pixels, so it is not visible");
        Assert.True(onlyCpu == 0, $"{onlyCpu} pixels of the trace are missing from the GPU frame");
        Assert.True(onlyGpu == 0, $"{onlyGpu} pixels are lit by the GPU discard and not by the skip");
        Assert.True(rim < both, $"the whole trace is face rim: {rim} of {both} pixels");
        // Measured: 110 pixels on the trace, the same set on both sides, and identical on every one of
        // them. The rim count differs between the tiers, 17 for the adapter and 1 for WARP, which is
        // the two rasterisers handing a boundary sample to different faces rather than anything this
        // pass decides.
        Assert.True(wrong == 0, $"{wrong} pixels of the hidden edge's trace differ in colour, of " +
            $"{both} in the trace and {rim} on the face rim");
    }

    /// <summary>The frame the overlay leaves behind, seen through the depth buffer: the CPU pass pulls
    /// each segment's ends towards the viewer by the edge's pull distance — the per-edge amount when
    /// the mesh carries one, the mesh's chord tolerance otherwise — and writes that depth, so the
    /// D3D equivalent must move them the same way or the lines, points and tool solids that depth-test
    /// afterwards would be occluded differently. Compared only where both backends put the same colour too.</summary>
    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void GpuEdgesLeaveTheRasterisersDepth(string tier)
    {
        var on = NewRenderer(BackendMode.Gpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6, tier: Tier(tier));
        var off = NewRenderer(BackendMode.Gpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6, tier: Tier(tier));
        var refOn = NewRenderer(BackendMode.Cpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6);
        var refOff = NewRenderer(BackendMode.Cpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6);
        off.ShowEdges = false;
        refOff.ShowEdges = false;
        // Both sides of this comparison read the device's depth back, which a composited frame keeps
        // to itself.
        on.GpuReadbackForced = true;
        off.GpuReadbackForced = true;
        var lit = Frame(on);
        off.Draw();
        var refLit = Frame(refOn);
        var refPlain = Frame(refOff);
        Assert.True(on.EdgesOnGpu && !off.EdgesOnGpu, "the overlay gate does not follow ShowEdges");
        // Where the rasteriser painted a line, the GPU painted the same colour and stores the same
        // depth. A pixel the two fill rules hand over differently is a coverage difference, not depth.
        var lines = 0; var covered = 0; var diff = 0; var worst = 0f; var at = "";
        var moved = 0; var worstMove = 0f;
        for (var y = 1; y < Size - 1; y++)
            for (var x = 1; x < Size - 1; x++)
            {
                var i = y * Size + x;
                if (refLit[i] == refPlain[i]) continue;
                lines++;
                if (lit[i] != refLit[i]) continue;
                covered++;
                var d = Math.Abs(on.DepthBuffer[i] - refOn.DepthBuffer[i]);
                if (d > worst) { worst = d; at = $"{x},{y}"; }
                if (d > 2e-4) diff++;
                // The overlay's pull toward the viewer, measured against the frame without it, which is
                // how the pull reaches the passes that depth-test afterwards. Occluded segments, on the
                // cube's outline, leave the number alone, so this only grows where the line is lit.
                var push = off.DepthBuffer[i] - on.DepthBuffer[i];
                var refPush = refOff.DepthBuffer[i] - refOn.DepthBuffer[i];
                if (refPush > 1e-6)
                {
                    moved++;
                    worstMove = Math.Max(worstMove, Math.Abs(push - refPush));
                }
            }
        Assert.True(lines > 100, $"only {lines} edge pixels in the reference frame");
        // Measured: the reference lights 728 line pixels; the adapter matches all 728 in colour and
        // WARP 727, missing one boundary sample where its fill rule hands the pixel to the face
        // instead of the line quad (the same tie GpuEdgeStatesMatchTheRasterisers sees at 87,67).
        // 724 of the pixels sit in front of a face, diff 0, worst depth 1.2e-7 and worst pull 1.8e-7.
        Assert.True(covered >= lines - (tier == "warp" ? 1 : 0), $"only {covered} of {lines} line pixels agree in colour");
        Assert.True(moved > 100, $"only {moved} line pixels were in front of a face");
        Assert.True(diff == 0, $"{diff} of {covered} line depths differ, worst {worst:E2} at {at}");
        Assert.True(worst <= 2e-4, $"worst line depth difference {worst:E2}");
        Assert.True(worstMove <= 2e-4, $"worst difference in the depth the overlay pushed is {worstMove:E2}");
    }

    /// <summary>The plain shaded style with no edge selected, and the same style with the overlay switched
    /// off, are frames with nothing for the overlay to draw: the gate has to agree with the rasteriser
    /// block's own conditions, or a frame gets the segments twice and the gate reports a handover that
    /// changed nothing.</summary>
    [Theory]
    [InlineData(DisplayStyles.ShadedEdges, false)]
    [InlineData(DisplayStyles.Shaded, true)]
    [InlineData(DisplayStyles.Shaded, false)]
    public void TheOverlayIsOnlyTakenOverWhenThereIsOne(string style, bool showEdges)
    {
        var mk = (BackendMode mode) =>
        {
            var r = NewRenderer(mode, ViewNames.Isometric, false, 6, CubeWithEdges(), 6, style: style);
            r.ShowEdges = showEdges;
            return r;
        };
        var gpu = mk(BackendMode.Gpu);
        var cpu = mk(BackendMode.Cpu);
        var b = Frame(gpu);
        var a = Frame(cpu);
        Assert.False(gpu.EdgesOnGpu, "an empty overlay was still handed to the GPU");
        var (worst, bad, n) = CompareInterior(a, b, cpu.DepthBuffer);
        Assert.True(n > 8000, $"only {n} interior pixels");
        // Measured: not one of the 14676 interior pixels moves by more than a step, and the step is the
        // rasteriser shading in double where the hardware shades in float. The 98 pixels the framed
        // comparison finds instead of these are all on the rim, where the two fill rules hand the pixel
        // to a different face.
        Assert.True(bad == 0 && worst <= 1,
            $"{bad} of {n} interior pixels differ by more than 16 steps, worst {worst}: " +
            $"{a[973]:X8} against {b[973]:X8}");
    }

    /// <summary>Channel distance per pixel, over the pixels that sit in the middle of one face in the
    /// reference depth buffer. On a cube that is everything but a one pixel rim along each face boundary,
    /// and the rim is where the two fill rules disagree about which face owns the pixel; the overlay
    /// usually paints over it, which is why the framed comparison is counted instead of excluded.</summary>
    private static (int worst, int bad, int checkedPixels) CompareInterior(uint[] a, uint[] b, float[] depth)
    {
        static int Ch(uint p, int shift) => (int)((p >> shift) & 255);
        var worst = 0; var bad = 0; var n = 0;
        for (var y = 2; y < Size - 2; y++)
            for (var x = 2; x < Size - 2; x++)
            {
                var i = y * Size + x;
                if (!Flat(depth, i)) continue;
                var d = Math.Max(Math.Abs(Ch(a[i], 16) - Ch(b[i], 16)),
                    Math.Max(Math.Abs(Ch(a[i], 8) - Ch(b[i], 8)), Math.Abs(Ch(a[i], 0) - Ch(b[i], 0))));
                n++;
                if (d > 16) bad++;
                if (d > worst) worst = d;
            }
        return (worst, bad, n);
    }

    /// <summary>A section plane no longer keeps the whole frame on the rasteriser: the face pass discards
    /// the same world side, the overlay carries the cut outline, and the cap fill runs on the CPU against
    /// the read-back depth. The order of the last two flips between the backends — the software frame has
    /// the cap under the lines, the GPU frame over them — which is invisible as long as the nearer of the
    /// two wins on depth, as it does either way. An uncut frame of the same setup is the reference for
    /// which pixels the section was supposed to change, so a cap or outline pass that quietly did not run
    /// cannot pass.</summary>
    [Theory]
    [InlineData("warp", DisplayStyles.ShadedEdges)]
    [InlineData("hardware", DisplayStyles.ShadedEdges)]
    [InlineData("warp", DisplayStyles.Shaded)]
    [InlineData("hardware", DisplayStyles.Shaded)]
    public void ASectionedFrameMatchesTheSoftwareFrame(string tier, string style)
    {
        // The plane x = 0 through the cube's middle: from the iso corner the cut face is a quadrilateral
        // with area, and four of the twelve edges cross it.
        var sec = new SectionPlane(new Vec3(1, 0, 0), 0);
        Renderer Mk(BackendMode mode, SectionPlane? s)
        {
            var r = NewRenderer(mode, ViewNames.Isometric, false, 6, CubeWithEdges(), 6,
                style: style, tier: Tier(tier));
            r.Section = s;
            return r;
        }
        var plain = Frame(Mk(BackendMode.Cpu, null));
        var cpu = Mk(BackendMode.Cpu, sec);
        var gpu = Mk(BackendMode.Gpu, sec);
        var a = Frame(cpu);
        var b = Frame(gpu);
        Assert.Equal("gpu", gpu.ActiveBackend);
        if (style == DisplayStyles.ShadedEdges) Assert.True(gpu.EdgesOnGpu, "the overlay stayed on the rasteriser");

        // The byte-exact comparison the other cases use is the wrong question here: a section moves the
        // silhouette, and a silhouette is exactly where the two fill rules part by one step. So this is
        // measured as "the same cut face in the same place, and no colour that the other side never
        // shows", with the step histogram kept so the thresholds below are the measured ones.
        var capCpu = 0; var capGpu = 0; var capBoth = 0; var capPlain = 0;
        var worst = 0; var over16 = 0; var at = "";
        for (var y = 2; y < Size - 2; y++)
            for (var x = 2; x < Size - 2; x++)
            {
                var i = y * Size + x;
                var c1 = IsCap(a[i]); var c2 = IsCap(b[i]);
                if (c1) capCpu++;
                if (c2) capGpu++;
                if (c1 && c2) capBoth++;
                if (IsCap(plain[i])) capPlain++;
                var d = Step(a[i], b[i]);
                if (d > worst) { worst = d; at = $"{x},{y}: {a[i]:X8} vs {b[i]:X8}"; }
                if (d > 16) over16++;
            }
        var depth = DepthDiff(cpu, gpu);
        // Measured on this fixture, warp and hardware alike: the cut face covers 4988 pixels on the
        // rasteriser and 4987 on the GPU in the shaded-with-edges style, and 5178 against 5157 in the
        // plain shaded one, where nothing hides the boundary. Every one of the 65 pixels that differ by
        // more than a step in that style is on the cut face's own edge: the cap is depth-tested, and the
        // two backends hand a boundary sample to a different face, which is the rim difference the face
        // cases count too. The depth of a sectioned frame agrees as exactly as an uncut one does.
        Assert.True(capPlain == 0, $"the uncut frame already shows {capPlain} cap pixels");
        Assert.True(capCpu > 4000, $"the section only filled {capCpu} cap pixels");
        Assert.True(capBoth * 50 >= Math.Max(capCpu, capGpu) * 49,
            $"the cut faces are {capCpu} and {capGpu} pixels, only {capBoth} shared");
        Assert.True(over16 <= 70, $"{over16} pixels differ by more than 16 steps, worst {worst} at {at}");
        Assert.True(depth.bad == 0, $"{depth.bad} interior depth values differ, worst {depth.worst:E2}");
    }

    /// <summary>Channel step distance, i.e. the largest of the three byte differences.</summary>
    private static int Ch(uint p, int shift) => (int)((p >> shift) & 255);

    private static int Step(uint u, uint v) => Math.Max(Math.Abs(Ch(u, 16) - Ch(v, 16)),
        Math.Max(Math.Abs(Ch(u, 8) - Ch(v, 8)), Math.Abs(Ch(u, 0) - Ch(v, 0))));

    /// <summary>The default theme's Cap (0.851, 0.486, 0.416) as Renderer.Pack stores it, and a test of
    /// whether a pixel is that fill rather than a shaded face or the background.</summary>
    private const uint CapPixel = 0xFFD97C6A;

    private static bool IsCap(uint p) => Step(p, CapPixel) <= 2;

    /// <summary>Depth difference over the pixels that sit in the middle of one covered face in both
    /// buffers, so a silhouette where the two fill rules disagree is not counted as a wrong number.</summary>
    private static (int bad, double worst) DepthDiff(Renderer cpu, Renderer gpu)
    {
        var a = cpu.DepthBuffer.ToArray();
        var b = gpu.DepthBuffer.ToArray();
        var bad = 0; double worst = 0;
        for (var y = 2; y < Size - 2; y++)
            for (var x = 2; x < Size - 2; x++)
            {
                var i = y * Size + x;
                if (!Flat(a, i) || !Flat(b, i)) continue;
                var d = Math.Abs(a[i] - b[i]);
                if (d > 2e-4) bad++;
                if (d > worst) worst = d;
            }
        return (bad, worst);
    }


    /// <summary>A hidden face must neither shade nor occlude: the CPU skips it, so the GPU has to
    /// discard it, or the window it used to open onto a neighbour shows a colour instead.</summary>
    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void HiddenFacesAreDiscardedTheWayTheCpuSkipsThem(string tier)
    {
        var states = new byte[] { Renderer.STATE_HIDDEN, Renderer.STATE_HIDDEN, 0, 0, 0, 0 };
        var cpu = NewRenderer(BackendMode.Cpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6, states);
        var gpu = NewRenderer(BackendMode.Gpu, ViewNames.Isometric, false, 6, CubeWithEdges(), 6, states, Tier(tier));
        cpu.ShowEdges = false; gpu.ShowEdges = false;
        var a = Frame(cpu);
        var b = Frame(gpu);
        var (worst, bad, n, at) = Compare(a, b);
        // A corner is background in both, and it is the one place a linearised clear shows up.
        Assert.True(b[0] == a[0], $"the clear colour differs: {a[0]:X8} against {b[0]:X8}");
        Assert.True(a.Count(p => p == a[0]) > 400, "the cube filled the frame, so nothing was discarded");
        Assert.True(b.Count(p => p == a[0]) > 400, "the hidden faces are still drawn on the GPU");
        Assert.True(bad <= Math.Max(2, n / 200),
            $"{bad} of {n} pixels differ by more than 16 steps, worst {worst} at {at}");
    }

    [Fact]
    public void AutoSelectionSettlesAndTheFrameStaysCorrect()
    {
        if (GpuDevice.TryCreate(8, 8) is null) return;
        var mesh = BandSphere(120, 60, 6);
        Assert.True(mesh.Indices.Length / 3 > 8_000, "the fixture is below the cost floor");
        var auto = new Renderer(new RenderTheme()) { Backend = BackendMode.Auto };
        auto.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Isometric], false));
        auto.Resize(700, 500, 1);
        auto.DisplayStyle = DisplayStyles.ShadedEdges;
        auto.SetModel(mesh, 6, 0);
        var cpu = new Renderer(new RenderTheme()) { Backend = BackendMode.Cpu };
        cpu.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Isometric], false));
        cpu.Resize(700, 500, 1);
        cpu.DisplayStyle = DisplayStyles.ShadedEdges;
        cpu.SetModel(mesh, 6, 0);

        for (var i = 0; i < 10; i++) auto.Draw();
        Assert.NotNull(auto.GpuFaster);
        Assert.Equal(auto.GpuFaster == true ? "gpu" : "cpu", auto.ActiveBackend);

        cpu.Draw();
        var a = cpu.Pixels.ToArray();
        var b = auto.Pixels.ToArray();
        var (worst, bad, n) = CompareAt(a, b, 700, 500);
        Assert.True(bad <= Math.Max(2, n / 200), $"{bad} of {n} pixels differ by more than 16, worst {worst}");
    }

    [Fact]
    public void AutoGestureKeepsFullSizeOnlyWhenTheGpuWon()
    {
        if (GpuDevice.TryCreate(8, 8) is null) return;
        var mesh = BandSphere(120, 60, 6);
        var auto = new Renderer(new RenderTheme()) { Backend = BackendMode.Auto };
        auto.Camera.SetState(new CameraState(Vec3.Zero, 6, Camera.Views[ViewNames.Isometric], false));
        auto.Resize(700, 500, 1);
        auto.DisplayStyle = DisplayStyles.ShadedEdges;
        auto.SetModel(mesh, 6, 0);
        for (var i = 0; i < 10; i++) auto.Draw();
        Assert.NotNull(auto.GpuFaster);

        auto.SetInteractive(true);
        auto.Resize(1000, 800, 2); // 3.2 MP of output, above the rasterizer's gesture budget
        if (auto.GpuFaster == true)
        {
            Assert.Equal(2000, auto.Width);
            Assert.Equal(1600, auto.Height);
            auto.Draw();
            Assert.Equal(2000 * 1600, auto.Pixels.Length);
        }
        else
        {
            Assert.True(auto.Width < 2000, "the rasterizer gesture budget did not shrink the frame");
            Assert.True((long)auto.Width * auto.Height <= 2_005_000, "the gesture frame exceeded the pixel budget");
        }
        auto.Dispose();
    }

    private static (int worst, int bad, int n) CompareAt(uint[] a, uint[] b, int w, int h)
    {
        static int Ch(uint p, int shift) => (int)((p >> shift) & 255);
        var worst = 0; var bad = 0; var n = 0;
        for (var y = 2; y < h - 2; y++)
            for (var x = 2; x < w - 2; x++)
            {
                var i = y * w + x;
                var d = Math.Max(Math.Abs(Ch(a[i], 16) - Ch(b[i], 16)),
                    Math.Max(Math.Abs(Ch(a[i], 8) - Ch(b[i], 8)), Math.Abs(Ch(a[i], 0) - Ch(b[i], 0))));
                n++;
                if (d > 16) bad++;
                if (d > worst) worst = d;
            }
        return (worst, bad, n);
    }

    private static GpuTier Tier(string s) => s == "hardware" ? GpuTier.Hardware : GpuTier.Warp;
}
