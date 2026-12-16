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
        Assert.True(mid.G < 0.05 && mid.B < 0.05);
        var corner = Pixel(r, 2, 2);
        Assert.Equal((1.0, 1.0, 1.0), corner);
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
        Assert.True(shaded.R > 0.3 && shaded.G < 0.05, $"shaded style should show the face, not edges, got {shaded}");
        r.DisplayStyle = DisplayStyles.ShadedEdges;
        r.Draw();
        var onEdge = Pixel(r, 100, 100);
        Assert.True(onEdge.R < 0.3 && onEdge.G < 0.3 && onEdge.B < 0.3, $"expected the edge colour over the face, got {onEdge}");
    }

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

    [Fact]
    public void FaceColorOverridesModelColor()
    {
        var r = FrontRenderer();
        r.SetModel(Quad(), 1, 1);
        r.SetFaceColors(new byte[] { 0, 0, 255, 255 });
        r.Draw();
        var mid = Pixel(r, 100, 80);
        Assert.True(mid.B > 0.3 && mid.R < 0.05, $"expected the blue face colour, got {mid}");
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
        Assert.True(mid.B > 0.2 && mid.R < 0.05, $"expected the solid's blue, got {mid}");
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
        var ids = new float[edgeCount];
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
        var r = new Renderer(TestTheme());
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
}
