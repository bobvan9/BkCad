using System.Windows.Media;
using BkCad.App.Chrome;

namespace BkCad.PdfUi.Tests;

public sealed class DialogRegionTests
{
    [Fact]
    public void RoundedDialogRegionClipsToTheWholeShapeNotTheFirstScanBand()
    {
        using var path = ChromeStyle.Round(new RectangleF(0, 0, 520, 300), 8f);
        using var region = new Region(path);
        Assert.True(region.GetRegionScans(new System.Drawing.Drawing2D.Matrix()).Length > 1);

        var clip = RegionClip.GeometryOf(region);

        Assert.Equal(new System.Windows.Rect(0, 0, 520, 300), clip.Bounds);
        Assert.True(clip.FillContains(new System.Windows.Point(260, 150)));
        Assert.True(clip.FillContains(new System.Windows.Point(100, 280)));
    }

    [Fact]
    public void RectangularRegionStaysASingleRectangle()
    {
        using var region = new Region(new Rectangle(0, 5, 100, 20));

        var rect = Assert.IsType<RectangleGeometry>(RegionClip.GeometryOf(region));

        Assert.Equal(new System.Windows.Rect(0, 5, 100, 20), rect.Rect);
    }

    [Fact]
    public void RoundedStrokeGeometryIsClosedSoTheLeftEdgeIsDrawn()
    {
        using var path = ChromeStyle.Round(new RectangleF(0, 0, 120, 40), 6f);

        var toGeometry = typeof(UiGraphics).GetMethod("ToGeometry",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var geometry = (System.Windows.Media.Geometry)toGeometry.Invoke(null, new object[] { path })!;
        var figure = Assert.Single(System.Windows.Media.PathGeometry.CreateFromGeometry(geometry).Figures);

        Assert.True(figure.IsClosed);
    }

    [Fact]
    public void RoundedBoxRendersAllFourBordersIncludingLeftAndTop()
    {
        const int W = 100, H = 60;
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            using var g = new UiGraphics(dc, W, H, 1);
            ChromeStyle.Box(g, new RectangleF(10, 10, 80, 40), 6,
                System.Drawing.Color.White, System.Drawing.Color.FromArgb(255, 200, 30, 30), 2);
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(W, H, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(visual);
        var px = new byte[W * H * 4];
        bmp.CopyPixels(px, W * 4, 0);
        byte Alpha(int x, int y) => px[(y * W + x) * 4 + 3];
        byte Red(int x, int y) => px[(y * W + x) * 4 + 2];

        Assert.True(Alpha(10, 30) > 128 && Red(10, 30) > 150, "left border missing");
        Assert.True(Alpha(89, 30) > 128 && Red(89, 30) > 150, "right border missing");
        Assert.True(Alpha(50, 10) > 128 && Red(50, 10) > 150, "top border missing");
        Assert.True(Alpha(50, 49) > 128 && Red(50, 49) > 150, "bottom border missing");
        Assert.True(Alpha(50, 30) > 128 && Red(50, 30) > 200, "fill missing");
    }
}
