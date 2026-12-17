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
}
