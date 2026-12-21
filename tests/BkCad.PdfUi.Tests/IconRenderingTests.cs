using System.Windows.Media;
using System.Windows.Media.Imaging;
using BkCad.App.Chrome;

namespace BkCad.PdfUi.Tests;

public sealed class IconRenderingTests
{
    private static byte[] Render(string name, int size, System.Drawing.Color color)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        using (var g = new UiGraphics(dc, size, size, 1))
        {
            SvgIcons.Draw(g, name, new System.Drawing.RectangleF(0, 0, size, size), color);
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var px = new byte[size * size * 4];
        bmp.CopyPixels(px, size * 4, 0);
        return px;
    }

    [Fact]
    public void NumberIconDrawsAllFourHashStrokes()
    {
        const int size = 24;
        var px = Render("hash", size, System.Drawing.Color.Black);
        byte Alpha(int x, int y) => px[(y * size + x) * 4 + 3];

        Assert.True(Alpha(12, 9) > 128, "top horizontal stroke missing");
        Assert.True(Alpha(12, 15) > 128, "bottom horizontal stroke missing");
        Assert.True(Alpha(9, 12) > 128, "left vertical stroke missing");
        Assert.True(Alpha(15, 12) > 128, "right vertical stroke missing");
        Assert.True(Alpha(12, 12) < 16, "hash interior should stay open");
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("globe")]
    [InlineData("share")]
    [InlineData("calculator")]
    [InlineData("monitor")]
    public void LineAttributeIconsRenderVisibleInk(string name)
    {
        const int size = 24;
        var px = Render(name, size, System.Drawing.Color.Black);
        var inked = 0;
        for (var i = 3; i < px.Length; i += 4)
            if (px[i] > 128) inked++;
        Assert.True(inked > 40, $"{name} rendered only {inked} inked pixels");
    }
}
