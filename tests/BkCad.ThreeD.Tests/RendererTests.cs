// Tests of the software renderer: shading, display styles, states, picking and capture.

using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Render;

namespace BkCad.ThreeD.Tests;

public class RendererTests
{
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

    /// <summary>A unit quad in the XY plane facing +Z, with one horizontal edge and four corner vertices.</summary>
    private static MeshData Quad()
    {
        return new MeshData
        {
            Positions = new float[] { -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0 },
            Normals = new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1 },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
            VertexFace = new float[] { 0, 0, 0, 0 },
            EdgePositions = new float[] { -1, 0, 0, 1, 0, 0 },
            EdgeIds = new float[] { 0, 0 },
            Vertices = new float[] { -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0 },
        };
    }

    private static Renderer FrontRenderer()
    {
        var r = new Renderer(TestTheme());
        r.Camera.SetState(new CameraState(Vec3.Zero, 10, Camera.Views[ViewNames.Front], true));
        r.Resize(200, 200, 1);
        return r;
    }

    /// <summary>A sphere dense enough that the pick index builds (it declines under 2048 triangles):
    /// meridians as analytic edges, a subset of the grid points as topological vertices.</summary>
    private static MeshData DenseSphere(int segU, int segV)
    {
        var cols = segU + 1;
        var verts = cols * (segV + 1);
        var pos = new float[verts * 3];
        var nrm = new float[verts * 3];
        var vf = new float[verts];
        for (var v = 0; v <= segV; v++)
            for (var u = 0; u <= segU; u++)
            {
                var i = v * cols + u;
                var phi = Math.PI * v / segV;
                var th = 2 * Math.PI * u / (double)segU;
                var x = (float)(Math.Sin(phi) * Math.Cos(th));
                var y = (float)Math.Cos(phi);
                var z = (float)(Math.Sin(phi) * Math.Sin(th));
                pos[i * 3] = x; pos[i * 3 + 1] = y; pos[i * 3 + 2] = z;
                nrm[i * 3] = x; nrm[i * 3 + 1] = y; nrm[i * 3 + 2] = z;
                vf[i] = Math.Min(7, v * 8 / segV);
            }
        var idx = new uint[segU * segV * 6];
        var k = 0;
        for (var v = 0; v < segV; v++)
            for (var u = 0; u < segU; u++)
            {
                var a = (uint)(v * cols + u);
                var b = a + 1;
                var d = a + (uint)cols;
                idx[k++] = a; idx[k++] = d; idx[k++] = b;
                idx[k++] = b; idx[k++] = d; idx[k++] = d + 1;
            }
        var seg = new List<float>();
        var ids = new List<float>();
        for (var m = 0; m < 24; m++)
        {
            var th = 2 * Math.PI * m / 24.0;
            for (var s = 0; s < 8; s++)
                for (var t = s; t <= s + 1; t++)
                {
                    var phi = Math.PI * t / 8.0;
                    seg.Add((float)(Math.Sin(phi) * Math.Cos(th)));
                    seg.Add((float)Math.Cos(phi));
                    seg.Add((float)(Math.Sin(phi) * Math.Sin(th)));
                }
            for (var s = 0; s < 8; s++) { ids.Add(m); ids.Add(m); }
        }
        var corners = new List<float>();
        for (var i = 0; i < verts; i += 97)
        {
            corners.Add(pos[i * 3]); corners.Add(pos[i * 3 + 1]); corners.Add(pos[i * 3 + 2]);
        }
        return new MeshData
        {
            Positions = pos,
            Normals = nrm,
            Indices = idx,
            VertexFace = vf,
            EdgePositions = seg.ToArray(),
            EdgeIds = ids.ToArray(),
            Vertices = corners.ToArray(),
        };
    }

    private static (double R, double G, double B) Pixel(Renderer r, int x, int y)
    {
        var p = r.Pixels[y * r.Width + x];
        return (((p >> 16) & 255) / 255.0, ((p >> 8) & 255) / 255.0, (p & 255) / 255.0);
    }

    [Fact]
    public void DrawShadesMeshOverBackground()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.Draw();
        var mid = Pixel(r, 100, 80);
        Assert.True(mid.R > 0.3, $"expected a lit red face, got {mid}");
        // The material's sheen lifts every channel a little; the face must still read
        // as the model colour rather than as a grey or as the white background.
        Assert.True(mid.R - mid.G > 0.5 && mid.R - mid.B > 0.5, $"expected red, not a washed out {mid}");
        var corner = Pixel(r, 2, 2);
        Assert.Equal((1.0, 1.0, 1.0), corner);
    }

    [Fact]
    public void DrawFillsVerticalGradientBackground()
    {
        var theme = TestTheme();
        theme.BackgroundTop = new[] { 0.2, 0.4, 0.8 };
        theme.BackgroundBottom = new[] { 0.8, 0.6, 0.2 };
        var r = new Renderer(theme);
        r.Camera.SetState(new CameraState(Vec3.Zero, 10, Camera.Views[ViewNames.Front], true));
        r.Resize(60, 100, 1);
        r.Draw();
        // Row y blends the top colour towards the bottom by y / (height - 1); the theme's flat
        // Background is not used while both gradient ends are set.
        Assert.Equal(0xFF3366CCu, r.Pixels[0]);
        Assert.Equal(0xFF3366CCu, r.Pixels[30]);
        Assert.Equal(0xFF3366CCu, r.Pixels[59]);
        Assert.Equal(0xFFCC9933u, r.Pixels[99 * 60]);
        Assert.Equal(0xFFCC9933u, r.Pixels[99 * 60 + 59]);
        var prevRed = -1u;
        for (var y = 0; y < 100; y++)
        {
            var p = r.Pixels[y * 60 + 30];
            Assert.Equal(p, r.Pixels[y * 60]);
            Assert.Equal(p, r.Pixels[y * 60 + 59]);
            var red = (p >> 16) & 255;
            var blue = p & 255;
            Assert.True(red >= prevRed, $"row {y} did not move towards the bottom colour");
            prevRed = red;
            Assert.True(blue <= 204, $"row {y} is blue beyond the top colour");
        }
        Assert.NotEqual(0xFF3366CCu, r.Pixels[50 * 60]);
        Assert.NotEqual(0xFFCC9933u, r.Pixels[50 * 60]);
    }

    [Fact]
    public void WireframeShowsNoFacesButEdges()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.DisplayStyle = DisplayStyles.Wireframe;
        r.Draw();
        var inner = Pixel(r, 100, 80);
        Assert.Equal((1.0, 1.0, 1.0), inner);
        var onEdge = Pixel(r, 100, 100);
        Assert.True(onEdge.R < 0.3 && onEdge.G < 0.3 && onEdge.B < 0.3, $"expected the wire colour on the edge, got {onEdge}");
    }

    [Fact]
    public void ShadedStyleHasNoEdgesWhileShadedEdgesDoes()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.DisplayStyle = DisplayStyles.Shaded;
        r.Draw();
        var shaded = Pixel(r, 100, 100);
        Assert.True(shaded.R > 0.3 && shaded.R - shaded.G > 0.5, $"shaded style should show the face, not edges, got {shaded}");
        r.DisplayStyle = DisplayStyles.ShadedEdges;
        r.Draw();
        var onEdge = Pixel(r, 100, 100);
        Assert.True(onEdge.R < 0.3 && onEdge.G < 0.3 && onEdge.B < 0.3, $"expected the edge colour over the face, got {onEdge}");
    }

    [Fact]
    public void ShowEdgesTurnsTheEdgeOverlayOff()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.DisplayStyle = DisplayStyles.ShadedEdges;
        r.Draw();
        Assert.True(IsDark(Pixel(r, 100, 100)), "the shaded-with-edges style overlays the edges");
        r.ShowEdges = false;
        r.Draw();
        var face = Pixel(r, 100, 100);
        Assert.True(face.R > 0.3 && face.R - face.G > 0.5, $"with the overlay off the face shows, got {face}");
    }

    /// <summary>A plate seen face-on with an edge hidden four units behind its face, and an edge of the
    /// plate itself. The overlay pulls its edges towards the viewer by the mesh's chord tolerance, a
    /// fixed world distance, so however far the view zooms out the pull stays far smaller than the gap
    /// behind the plate: the hidden edge stays hidden while the plate's own edge stays drawn.</summary>
    [Fact]
    public void HiddenEdgeStaysHiddenBehindAFaceHoweverFarTheViewIsZoomedOut()
    {
        var pos = new float[] { -8000, -8000, 12, 8000, -8000, 12, 8000, 8000, 12, -8000, 8000, 12 };
        var mesh = new MeshData
        {
            Positions = pos,
            Normals = Enumerable.Repeat(new float[] { 0, 0, 1 }, 4).SelectMany(n => n).ToArray(),
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
            VertexFace = new float[] { 0, 0, 0, 0 },
            EdgePositions = new float[]
            {
                -5000, 0, 8, 5000, 0, 8,
                -5000, 2000, 12, 5000, 2000, 12,
            },
            EdgeIds = new float[] { 0, 0, 1, 1 },
            Vertices = pos,
            ChordTolerance = 0.05,
        };
        var r = new Renderer(TestTheme());
        r.Camera.SetState(new CameraState(Vec3.Zero, 20000, Camera.Views[ViewNames.Front], true));
        r.Resize(200, 200, 1);
        r.SetModel(mesh, 1, 2);
        r.DisplayStyle = DisplayStyles.ShadedEdges;
        r.Draw();
        // The far clip is 20410 here, and a fixed share of it used to pull the hidden edge over six
        // units nearer, straight through the four-unit gap behind the plate.
        var through = Pixel(r, 100, 100);
        Assert.True(through.R > 0.3 && through.R - through.G > 0.5, $"the hidden edge bled through the face: {through}");
        var own = false;
        for (var y = 55; y <= 70; y++) if (IsDark(Pixel(r, 100, y))) own = true;
        Assert.True(own, "the plate's own edge should still be drawn over the face");
    }

    [Fact]
    public void ShadingGivesAGlintWhereLightReflectsAtTheViewer()
    {
        var r = FrontRenderer();
        r.SetModel(Strip(), 3, 0);
        r.DisplayStyle = DisplayStyles.Shaded;
        r.Draw();
        var straight = Pixel(r, 26, 80);
        var glint = Pixel(r, 100, 80);
        var away = Pixel(r, 174, 80);
        // The red model has no green in it, so whatever green a pixel carries is
        // white specular light on top of the diffuse colour.
        Assert.True(glint.G > straight.G + 0.2 && glint.B > straight.B + 0.2, $"a face that mirrors the key light should gleam: {straight} -> {glint}");
        Assert.True(away.R < straight.R - 0.08, $"a face turned from the lights should go dark: {straight} -> {away}");
    }

    /// <summary>Three front-facing quads of one colour with different normals: straight on, mirroring the key light, turned away.</summary>
    private static MeshData Strip()
    {
        var mirror = Norm(0.35, 0.55, 2.0);   // the half vector of the key light and a front view
        var turned = Norm(-0.7, -0.3, 0.65);
        var normals = new[] { new double[] { 0, 0, 1 }, mirror, turned };
        var pos = new List<float>();
        var nor = new List<float>();
        var idx = new List<uint>();
        var face = new List<float>();
        for (var f = 0; f < 3; f++)
        {
            var x0 = -3 + 2 * f;
            var v = (uint)(pos.Count / 3);
            pos.AddRange(new float[] { x0, -1, 0, x0 + 2, -1, 0, x0 + 2, 1, 0, x0, 1, 0 });
            for (var k = 0; k < 4; k++)
                nor.AddRange(new[] { (float)normals[f][0], (float)normals[f][1], (float)normals[f][2] });
            idx.AddRange(new uint[] { v, v + 1, v + 2, v, v + 2, v + 3 });
            face.AddRange(new[] { (float)f, f, f, f });
        }
        return new MeshData
        {
            Positions = pos.ToArray(),
            Normals = nor.ToArray(),
            Indices = idx.ToArray(),
            VertexFace = face.ToArray(),
            EdgePositions = Array.Empty<float>(),
            EdgeIds = Array.Empty<float>(),
            Vertices = pos.ToArray(),
        };
    }

    private static double[] Norm(double x, double y, double z)
    {
        var l = Math.Sqrt(x * x + y * y + z * z);
        return new[] { x / l, y / l, z / l };
    }

    private static bool IsDark((double R, double G, double B) c) => c.R < 0.3 && c.G < 0.3 && c.B < 0.3;

    [Fact]
    public void HiddenFaceStateRemovesFace()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.SetStates(new byte[] { Renderer.STATE_HIDDEN }, new byte[] { 0 });
        r.Draw();
        Assert.Equal((1.0, 1.0, 1.0), Pixel(r, 100, 80));
    }

    [Fact]
    public void HoveredFaceIsTinted()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.SetStates(new byte[] { 0 }, new byte[] { 0 });
        r.Draw();
        var plain = Pixel(r, 100, 80);
        r.SetStates(new byte[] { Renderer.STATE_HOVER }, new byte[] { 0 });
        r.Draw();
        var hovered = Pixel(r, 100, 80);
        Assert.True(hovered.G > plain.G + 0.15, $"hover should tint toward green: {plain} -> {hovered}");
    }

    /// <summary>Two unit quads stacked in Z: face 0 at z=+1, face 1 at z=-1, and one edge across the
    /// back quad at y=0.</summary>
    private static MeshData StackedQuads()
    {
        return new MeshData
        {
            Positions = new float[]
            {
                -1, -1, 1, 1, -1, 1, 1, 1, 1, -1, 1, 1,
                -1, -1, -1, 1, -1, -1, 1, 1, -1, -1, 1, -1,
            },
            Normals = new float[]
            {
                0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1,
                0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1,
            },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 },
            VertexFace = new float[] { 0, 0, 0, 0, 1, 1, 1, 1 },
            EdgePositions = new float[] { -1, 0, -1, 1, 0, -1 },
            EdgeIds = new float[] { 0, 0 },
        };
    }

    [Fact]
    public void DimmedFacesAndEdgesBlendOverTheBackground()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.SetStates(new byte[] { 0 }, new byte[] { 0 });
        r.Draw();
        var plain = Pixel(r, 100, 80);
        var plainEdge = Pixel(r, 100, 100);
        r.SetStates(new byte[] { Renderer.STATE_DIMMED }, new byte[] { Renderer.STATE_DIMMED });
        r.Draw();
        var dimmed = Pixel(r, 100, 80);
        var dimEdge = Pixel(r, 100, 100);
        Assert.True(dimmed.G > plain.G + 0.2 && dimmed.B > plain.B + 0.2, $"a ghost face should let the white background through: {plain} -> {dimmed}");
        Assert.True(dimmed.R > plain.R, $"a ghost face should stay red but paler: {plain} -> {dimmed}");
        Assert.True(dimEdge.R > plainEdge.R + 0.2 && dimEdge.G > plainEdge.G + 0.2, $"a ghost edge should let what is behind it through too: {plainEdge} -> {dimEdge}");

        // Selection and hover win over dimming.
        r.SetStates(new byte[] { Renderer.STATE_SELECTED }, new byte[] { 0 });
        r.Draw();
        var selected = Pixel(r, 100, 80);
        r.SetStates(new byte[] { Renderer.STATE_SELECTED | Renderer.STATE_DIMMED }, new byte[] { 0 });
        r.Draw();
        Assert.Equal(selected, Pixel(r, 100, 80));
        Assert.True(selected.B > selected.R, $"selection should stay blue: {selected}");
        r.SetStates(new byte[] { Renderer.STATE_HOVER }, new byte[] { 0 });
        r.Draw();
        var hovered = Pixel(r, 100, 80);
        r.SetStates(new byte[] { Renderer.STATE_HOVER | Renderer.STATE_DIMMED }, new byte[] { 0 });
        r.Draw();
        Assert.Equal(hovered, Pixel(r, 100, 80));
        Assert.True(hovered.G > plain.G + 0.15, $"hover should stay green: {hovered}");
    }

    [Fact]
    public void SelectedFaceInsideAGhostShowsThroughIt()
    {
        var r = FrontRenderer();
        r.SetModel(StackedQuads(), 2, 1);

        // The front quad is ghosted and the back one is hidden: the face pixel is the ghost alone
        // over the white background.
        r.SetStates(new byte[] { Renderer.STATE_DIMMED, Renderer.STATE_HIDDEN }, new byte[] { Renderer.STATE_HIDDEN });
        r.Draw();
        var ghostAlone = Pixel(r, 100, 80);
        Assert.True(ghostAlone.R > ghostAlone.B + 0.1, $"the ghost front face should read faint red over white: {ghostAlone}");

        // The selected back face sits behind the ghost: the ghost has to let its colour (and its
        // crisp selected edge) through instead of fading opaque over it.
        r.SetStates(new byte[] { Renderer.STATE_DIMMED, Renderer.STATE_SELECTED }, new byte[] { Renderer.STATE_SELECTED });
        r.Draw();
        var through = Pixel(r, 100, 80);
        Assert.True(ghostAlone.R - through.R > 0.25 && ghostAlone.G - through.G > 0.2,
            $"the selected face behind the ghost should show through: {ghostAlone} -> {through}");
        var edge = Pixel(r, 100, 100);
        Assert.True(edge.B > edge.R + 0.5, $"the selected edge behind the ghost should be crisp blue: {edge}");

        // The selected back face with nothing in front of it, for reference.
        r.SetStates(new byte[] { Renderer.STATE_HIDDEN, Renderer.STATE_SELECTED }, new byte[] { Renderer.STATE_SELECTED });
        r.Draw();
        var direct = Pixel(r, 100, 80);
        Assert.True(direct.B > direct.R, $"the selected back face should read blue: {direct}");

        // An opaque front quad hides the selected face and edge behind it completely.
        r.SetStates(new byte[] { 0, Renderer.STATE_SELECTED }, new byte[] { 0 });
        r.Draw();
        var opaque = Pixel(r, 100, 80);
        Assert.True(opaque.R > opaque.B + 0.5, $"an opaque front face should hide the selected one: {opaque}");
        var coveredEdge = Pixel(r, 100, 100);
        Assert.True(coveredEdge.R > coveredEdge.B + 0.5, $"an opaque front face should hide the selected back edge: {coveredEdge}");
    }

    /// <summary>Three unit quads stacked in Z: face 0 at z=+1, face 1 at z=0, face 2 at z=-1.</summary>
    private static MeshData ThreeStackedQuads()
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

    [Fact]
    public void GhostShellsBehindTheFrontOneDoNotDarkenTheSelectedPart()
    {
        var r = FrontRenderer();
        r.SetModel(ThreeStackedQuads(), 3, 0);
        // Front shell ghosted, middle shell ghosted, back face selected.
        r.SetStates(new byte[] { Renderer.STATE_DIMMED, Renderer.STATE_DIMMED, Renderer.STATE_SELECTED }, Array.Empty<byte>());
        r.Draw();
        var twoShells = Pixel(r, 100, 80);
        // Hiding the middle shell leaves the same front shell over the selected face: the frame has
        // to be identical, not darker. A shell does not add another layer of opacity for every
        // ghosted part behind the front one, or a stack of parts would turn opaque again.
        r.SetStates(new byte[] { Renderer.STATE_DIMMED, Renderer.STATE_HIDDEN, Renderer.STATE_SELECTED }, Array.Empty<byte>());
        r.Draw();
        var oneShell = Pixel(r, 100, 80);
        Assert.Equal(oneShell, twoShells);
        // And the selected face still shows through that one layer.
        r.SetStates(new byte[] { Renderer.STATE_HIDDEN, Renderer.STATE_HIDDEN, Renderer.STATE_SELECTED }, Array.Empty<byte>());
        r.Draw();
        var direct = Pixel(r, 100, 80);
        Assert.True(direct.B > twoShells.B + 0.1, $"the selected face behind the ghost should show through: {direct} -> {twoShells}");
    }

    [Fact]
    public void FaceColorOverridesModelColor()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.SetFaceColors(new byte[] { 0, 0, 255, 255 });
        r.Draw();
        var mid = Pixel(r, 100, 80);
        Assert.True(mid.B > 0.3 && mid.B - mid.R > 0.5, $"expected the blue face colour, got {mid}");
    }

    [Fact]
    public void PickFindsFaceEdgeAndVertex()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.Draw();
        var face = r.Pick(100, 80);
        Assert.NotNull(face);
        Assert.Equal("face", face!.Kind);
        Assert.Equal(0, face.Index);
        Assert.NotNull(face.Point);
        Assert.InRange(face.Point!.Value.Z, -1e-6, 1e-6);

        // The edge passes through the middle; it wins over the face behind it.
        var edge = r.Pick(100, 100);
        Assert.NotNull(edge);
        Assert.Equal("edge", edge!.Kind);
        Assert.Equal(0, edge.Index);

        // World corner (1, 1, 0): x = 100 + 100 / (10 tan 15°), y = 100 - same.
        var k = 100.0 / (10 * Math.Tan(15 * Math.PI / 180));
        var vertex = r.Pick(100 + k, 100 - k);
        Assert.NotNull(vertex);
        Assert.Equal("vertex", vertex!.Kind);
        Assert.Equal(2, vertex.Index);

        Assert.Null(r.Pick(5, 5));
    }

    [Fact]
    public void PickRespectsWantFilter()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.Draw();
        var noEdge = r.Pick(100, 80, new PickWant(Face: true, Edge: false, Vertex: false));
        Assert.Equal("face", noEdge?.Kind);
        var none = r.Pick(100, 100, new PickWant(Face: false, Edge: false, Vertex: false));
        Assert.Null(none);
    }

    [Theory]
    [InlineData(96, 48)]
    [InlineData(336, 168)]
    public void IndexedPickMatchesTheWalkItReplaces(int slices, int stacks)
    {
        var mesh = DenseSphere(slices, stacks);
        var tris = mesh.Indices.Length / 3;
        Renderer Mk(bool reject, SectionPlane? sec)
        {
            var r = new Renderer(TestTheme());
            r.Camera.SetState(new CameraState(Vec3.Zero, 12, Camera.Views[ViewNames.Isometric], false));
            r.Resize(320, 240, 1);
            r.SetModel(mesh, 8, 24);
            r.Section = sec;
            r.PickReject = reject;
            r.Draw();
            return r;
        }
        var indexed = Mk(true, null);
        var walked = Mk(false, null);
        var faces = new PickWant(true, false, false);
        var hits = 0;
        var misses = 0;
        for (var y = 4; y < 240; y += 9)
            for (var x = 6; x < 320; x += 11)
            {
                // Both the ranked answer and the face alone, so a triangle the index dropped but the
                // walk would have drawn cannot hide behind an edge.
                Assert.Equal(walked.Pick(x, y), indexed.Pick(x, y));
                Assert.Equal(walked.Pick(x, y, faces), indexed.Pick(x, y, faces));
                if (indexed.Pick(x, y) == null) misses++; else hits++;
            }
        Assert.True(hits > 20 && misses > 20, $"the scan should straddle the body: {hits} hits, {misses} misses");

        // The index has to be why they agree, not a detour neither pick took.
        indexed.Pick(160, 120);
        Assert.True(indexed.PickCandidates > 0, "the pick walked the body instead of looking up its triangles");
        Assert.True(indexed.PickCandidates * 4 < tris, $"the index reported {indexed.PickCandidates} of {tris} triangles");

        // A sectioned pick runs the cap depth pass over the same list, on both sides of the plane.
        var sec = new SectionPlane(new Vec3(0, 1, 0), 0);
        var si = Mk(true, sec);
        var sw = Mk(false, sec);
        for (var y = 84; y < 160; y += 7)
            for (var x = 120; x < 200; x += 9)
                Assert.Equal(sw.Pick(x, y), si.Pick(x, y));
        Assert.True(si.PickCandidates > 0, "the sectioned pick walked the body");
    }

    [Fact]
    public void OverlayLinesAndPointsAreBoundsChecked()
    {
        var r = FrontRenderer();
        r.SetLines("grid", new LineBatch
        {
            Positions = new float[] { 0, 0, 0, 10, 0, 0 },
            Colors = new byte[] { 255, 0, 0, 255 },
            Width = 2,
        });
        Assert.Null(r.BoundsOf(new[] { "model" }));
        var b = r.BoundsOf(new[] { "lines:grid" });
        Assert.NotNull(b);
        Assert.Equal(5, b!.Center.X, 6);
        Assert.Equal(5, b.Radius, 6);
        r.SetLines("grid", null);
        Assert.Null(r.BoundsOf(new[] { "lines:grid" }));
    }

    [Fact]
    public void SolidIsShadedWithVertexColors()
    {
        var r = FrontRenderer();
        var quad = Quad();
        r.SetSolid("s", new SolidBatch
        {
            Positions = quad.Positions,
            Normals = quad.Normals,
            Indices = quad.Indices,
            Colors = Enumerable.Repeat(new byte[] { 0, 0, 255, 255 }, 4).SelectMany(c => c).ToArray(),
        });
        r.Draw();
        var mid = Pixel(r, 100, 80);
        Assert.True(mid.B > 0.2 && mid.B - mid.R > 0.5, $"expected the solid's blue, got {mid}");
    }

    [Fact]
    public void CaptureReturnsJpeg()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        var jpeg = r.Capture(100);
        Assert.NotNull(jpeg);
        Assert.True(jpeg!.Length > 100);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
    }

    [Fact]
    public void PicksThroughAnActiveSectionWithoutCrashing()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.Section = new SectionPlane(new Vec3(1, 0, 0), 0);
        r.Draw();
        var face = r.Pick(70, 80, new PickWant(Face: true, Edge: false, Vertex: false), 2);
        Assert.NotNull(face);
        Assert.Equal("face", face!.Kind);
        Assert.Equal(0, face.Index);

        var r2 = FrontRenderer();
        r2.SetModel(Quad(), 1, 1);
        r2.Section = new SectionPlane(new Vec3(1, 0, 0), 0);
        r2.Draw();
        Assert.Null(r2.Pick(5, 5, new PickWant(Face: true, Edge: false, Vertex: false), 2));
    }

    [Fact]
    public void LargeEdgeMeshDrawsWithoutStackOverflow()
    {
        var r = FrontRenderer();
        var m = Quad();
        const int edgeCount = 5000;
        var edges = new float[edgeCount * 6];
        var ids = new float[edgeCount * 2];
        for (var i = 0; i < edgeCount; i++)
        {
            var y = -1 + 2.0 * i / (edgeCount - 1);
            edges[i * 6] = -1; edges[i * 6 + 1] = (float)y; edges[i * 6 + 2] = 0;
            edges[i * 6 + 3] = 1; edges[i * 6 + 4] = (float)y; edges[i * 6 + 5] = 0;
        }
        m.EdgePositions = edges;
        m.EdgeIds = ids;
        r.SetModel(m, 1, 1);
        r.DisplayStyle = DisplayStyles.HiddenVisible;
        r.Draw();
        Assert.NotNull(r.Pick(100, 100));
    }

    [Fact]
    public void SectionHorizontalEdgeOfCutIsDrawn()
    {
        // A larger quad cut by the plane z = 0 is not cut at all; a vertical quad crossed by x = 0 is.
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.Section = new SectionPlane(new Vec3(1, 0, 0), 0);
        r.Draw();
        // Clip removes the half the normal points to: the right half here.
        var right = Pixel(r, 130, 80);
        var left = Pixel(r, 70, 80);
        Assert.True(left.R > 0.3, $"left half should stay visible, got {left}");
        Assert.Equal((1.0, 1.0, 1.0), right);
    }

    [Fact]
    public void ParallelBandsMatchSequentialPixels()
    {
        if (!Renderer.ParallelDefault) return;
        var theme = TestTheme();
        // A gradient background as well, so every band has to clear its own rows with the frame's values.
        theme.BackgroundTop = new[] { 0.2, 0.4, 0.8 };
        theme.BackgroundBottom = new[] { 0.8, 0.6, 0.2 };
        var r = new Renderer(theme);
        r.Camera.SetState(new CameraState(new Vec3(0, 0, 0), 14, Camera.Views[ViewNames.Trimetric], true));
        r.Resize(520, 300, 1);
        r.SetModel(Quad(), 2, 1);
        r.SetStates(new byte[] { Renderer.STATE_SELECTED, Renderer.STATE_HOVER }, new byte[] { Renderer.STATE_HOVER });
        r.SetLines("grid", new LineBatch
        {
            Positions = new float[] { -2, -3, 0.5f, 2, 4, -0.5f, -3, 2, 0, 3, -2, 0 },
            Colors = new byte[] { 255, 80, 0, 255, 0, 120, 255, 160 },
            Width = 2,
        });
        r.SetPoints("pts", new PointBatch
        {
            Positions = new float[] { -1, -1, 0.2f, 1, 1, 0.2f, 0, 0, 0.3f },
            Colors = new byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255 },
            SizeStyle = new float[] { 12, 1, 10, 2, 8, 0 },
        });
        r.SetSolid("solid", new SolidBatch
        {
            Positions = new float[] { 2, -1, 0, 4, -1, 0, 4, 1, 0, 2, 1, 0 },
            Normals = new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1 },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
            Colors = Enumerable.Repeat(new byte[] { 0, 0, 255, 255 }, 4).SelectMany(c => c).ToArray(),
        });
        r.SetTris("tri", new TriBatch
        {
            Positions = new float[] { -3, 1, 0, -2, 3, 0, -1, 1, 0 },
            Colors = new byte[] { 255, 200, 0, 200, 0, 200, 255, 120, 200, 255, 0, 255 },
        });
        void CheckParity()
        {
            r.AllowParallel = false;
            r.Draw();
            var seq = r.Pixels.ToArray();
            r.AllowParallel = true;
            r.Draw();
            var par = r.Pixels.ToArray();
            Assert.Equal(seq.Length, par.Length);
            for (var i = 0; i < seq.Length; i++)
                if (seq[i] != par[i])
                    Assert.Fail($"style={r.DisplayStyle} section={r.Section != null}: pixel {i} differs {seq[i]:X8} vs {par[i]:X8}");
        }
        var styles = new[] { DisplayStyles.ShadedEdges, DisplayStyles.Shaded, DisplayStyles.HiddenRemoved, DisplayStyles.HiddenVisible, DisplayStyles.Wireframe };
        for (var pass = 0; pass < styles.Length * 2; pass++)
        {
            r.DisplayStyle = styles[pass % styles.Length];
            r.Section = pass >= styles.Length ? new SectionPlane(new Vec3(1, 1, 0), 0.2) : null;
            CheckParity();
        }
        r.DisplayStyle = DisplayStyles.HiddenRemoved;
        r.Section = null;
        r.SetPreview(Quad(), "body");
        CheckParity();
        r.SetPreview(Quad(), "tool");
        CheckParity();
    }

    /// <summary>
    /// Pixels of a column that are neither the face's own colour nor the background:
    /// the blend a supersampled silhouette produces. The face colour is read from the
    /// middle of the column so the material's sheen does not count as blending.
    /// </summary>
    private static int MixedPixelsAlongColumn(Renderer r, int x)
    {
        var face = Green(r, x, r.Height / 2);
        var mixed = 0;
        for (var y = 0; y < r.Height; y++)
        {
            var g = Green(r, x, y);
            if (Math.Abs(g - face) > 0.02 && g < 0.95) mixed++;
        }
        return mixed;
    }

    private static double Green(Renderer r, int x, int y) => ((r.Pixels[y * r.Width + x] >> 8) & 255) / 255.0;

    [Fact]
    public void SuperSampleSmoothsSilhouetteAtOutputSize()
    {
        var sharp = FrontRenderer();
        sharp.SetModel(Quad(), 1, 1);
        sharp.DisplayStyle = DisplayStyles.Shaded;
        sharp.Draw();
        Assert.Equal(200, sharp.Width);
        Assert.Equal(200, sharp.Height);
        Assert.Equal(200 * 200, sharp.Pixels.Length);
        Assert.Equal(0, MixedPixelsAlongColumn(sharp, 100));

        var smooth = FrontRenderer();
        smooth.SuperSample = 2;
        smooth.SetModel(Quad(), 1, 1);
        smooth.DisplayStyle = DisplayStyles.Shaded;
        smooth.Draw();
        Assert.Equal(200, smooth.Width);
        Assert.Equal(200, smooth.Height);
        Assert.Equal(200 * 200, smooth.Pixels.Length);
        Assert.True(MixedPixelsAlongColumn(smooth, 100) > 0, "supersampling should blend silhouette pixels");
    }

    [Fact]
    public void InteractiveFramesSkipSupersampling()
    {
        var r = FrontRenderer();
        r.SuperSample = 2;
        r.SetModel(Quad(), 1, 1);
        r.DisplayStyle = DisplayStyles.Shaded;
        r.SetInteractive(true);
        r.Draw();
        Assert.Equal(200, r.Width);
        Assert.Equal(200 * 200, r.Pixels.Length);
        Assert.Equal(0, MixedPixelsAlongColumn(r, 100));

        r.SetInteractive(false);
        r.Draw();
        Assert.Equal(200, r.Width);
        Assert.Equal(200 * 200, r.Pixels.Length);
        Assert.True(MixedPixelsAlongColumn(r, 100) > 0, "idle frames supersample again");
    }

    [Fact]
    public void RasterizerGestureDownscaleStartsAboveThePixelBudget()
    {
        var r = new Renderer(TestTheme()) { Backend = BackendMode.Cpu };
        r.SuperSample = 2;
        r.Camera.SetState(new CameraState(Vec3.Zero, 10, Camera.Views[ViewNames.Front], true));
        r.SetModel(Quad(), 1, 1);
        r.DisplayStyle = DisplayStyles.Shaded;

        // 1200 × 800 is under the 2 MP gesture budget: the rasterizer keeps every pixel.
        r.SetInteractive(true);
        r.Resize(1200, 800, 1);
        Assert.Equal(1200, r.Width);
        Assert.Equal(800, r.Height);

        // 2000 × 1000 CSS px at dpr 2 is 8 MP of output: scale 0.5, the full budget.
        r.Resize(2000, 1000, 2);
        Assert.Equal(2000, r.Width);
        Assert.Equal(1000, r.Height);

        // 12.8 MP would ask for scale 0.395; the floor keeps half size (still above the old cap).
        r.Resize(2000, 1600, 2);
        Assert.Equal(2000, r.Width);
        Assert.Equal(1600, r.Height);
    }

    [Fact]
    public void SuperSampleParallelBandsMatchSequentialPixels()
    {
        if (!Renderer.ParallelDefault) return;
        var r = new Renderer(TestTheme());
        r.SuperSample = 2;
        r.Camera.SetState(new CameraState(new Vec3(0, 0, 0), 14, Camera.Views[ViewNames.Trimetric], true));
        r.Resize(400, 220, 1);
        r.SetModel(Quad(), 2, 1);
        r.SetStates(new byte[] { Renderer.STATE_SELECTED, Renderer.STATE_HOVER }, new byte[] { Renderer.STATE_HOVER });
        r.SetLines("grid", new LineBatch
        {
            Positions = new float[] { -2, -3, 0.5f, 2, 4, -0.5f, -3, 2, 0, 3, -2, 0 },
            Colors = new byte[] { 255, 80, 0, 255, 0, 120, 255, 160 },
            Width = 2,
        });
        r.SetPoints("pts", new PointBatch
        {
            Positions = new float[] { -1, -1, 0.2f, 1, 1, 0.2f, 0, 0, 0.3f },
            Colors = new byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255 },
            SizeStyle = new float[] { 12, 1, 10, 2, 8, 0 },
        });
        r.AllowParallel = false;
        r.Draw();
        var seq = r.Pixels.ToArray();
        r.AllowParallel = true;
        r.Draw();
        var par = r.Pixels.ToArray();
        Assert.Equal(400 * 220, seq.Length);
        Assert.True(seq.AsSpan().SequenceEqual(par));
    }

    private static Renderer TrimetricRenderer()
    {
        var r = new Renderer(TestTheme());
        r.Camera.SetState(new CameraState(Vec3.Zero, 10, Camera.Views[ViewNames.Trimetric], true));
        r.Resize(200, 200, 1);
        return r;
    }

    private static int MixedPixels(Renderer r)
    {
        // The face is one flat colour (its green channel is the material's, whatever it happens to
        // be); a pixel between that and the white background is a silhouette blend.
        var face = Green(r, r.Width / 2, r.Height / 2);
        var mixed = 0;
        foreach (var p in r.Pixels)
        {
            var g = ((p >> 8) & 255) / 255.0;
            if (Math.Abs(g - face) > 0.02 && g < 0.95) mixed++;
        }
        return mixed;
    }

    [Fact]
    public void FxaaSmoothsInteractiveFramesOnly()
    {
        var r = TrimetricRenderer();
        r.FxaaInteractive = true;
        r.SetModel(Quad(), 1, 1);
        r.DisplayStyle = DisplayStyles.Shaded;
        r.Draw();
        Assert.Equal(0, MixedPixels(r));

        r.SuperSample = 2;
        r.SetInteractive(true);
        r.Draw();
        Assert.Equal(200, r.Width);
        Assert.Equal(200 * 200, r.Pixels.Length);
        Assert.True(MixedPixels(r) > 0, "interactive frames are smoothed by FXAA");
    }

    [Fact]
    public void FxaaInteractiveParallelBandsMatchSequentialPixels()
    {
        if (!Renderer.ParallelDefault) return;
        Renderer Make()
        {
            var r = new Renderer(TestTheme());
            r.FxaaInteractive = true;
            r.Camera.SetState(new CameraState(Vec3.Zero, 10, Camera.Views[ViewNames.Trimetric], true));
            r.Resize(600, 400, 1);
            r.SetModel(Quad(), 1, 1);
            r.DisplayStyle = DisplayStyles.ShadedEdges;
            r.SetInteractive(true);
            return r;
        }
        var seq = Make();
        seq.AllowParallel = false;
        seq.Draw();
        var par = Make();
        par.AllowParallel = true;
        par.Draw();
        Assert.Equal(600 * 400, seq.Pixels.Length);
        Assert.True(seq.Pixels.SequenceEqual(par.Pixels));
    }
}
