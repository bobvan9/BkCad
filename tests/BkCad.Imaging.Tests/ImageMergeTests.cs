using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.Imaging.Tests;

public class ImageMergeTests
{
    [Fact]
    public void Vertical_Stacks_With_Gap_And_Aligns_Center()
    {
        using var a = ImageTestKit.Solid(20, 10, SKColors.Red);
        using var b = ImageTestKit.Solid(10, 20, SKColors.Blue);
        var opts = new MergeOptions { Direction = MergeDirection.Vertical, Gap = 4, Align = MergeAlign.Center, Background = SKColors.White };
        using var dst = ImageMerge.Merge(new[] { a, b }, opts);
        Assert.Equal(20, dst.Width);
        Assert.Equal(34, dst.Height);
        Assert.Equal(SKColors.Red, dst.GetPixel(0, 0));
        Assert.Equal(SKColors.Red, dst.GetPixel(19, 9));
        Assert.Equal(SKColors.White, dst.GetPixel(10, 11)); // gap row
        Assert.Equal(SKColors.Blue, dst.GetPixel(5, 14)); // centered: x offset (20-10)/2 = 5
        Assert.Equal(SKColors.White, dst.GetPixel(4, 14));
        Assert.Equal(SKColors.Blue, dst.GetPixel(14, 33));
    }

    [Fact]
    public void Horizontal_Places_Side_By_Side_Aligned_To_End()
    {
        using var a = ImageTestKit.Solid(10, 20, SKColors.Red);
        using var b = ImageTestKit.Solid(20, 10, SKColors.Blue);
        var opts = new MergeOptions { Direction = MergeDirection.Horizontal, Gap = 2, Align = MergeAlign.End, Background = SKColors.Black };
        using var dst = ImageMerge.Merge(new[] { a, b }, opts);
        Assert.Equal(32, dst.Width);
        Assert.Equal(20, dst.Height);
        Assert.Equal(SKColors.Red, dst.GetPixel(0, 0));
        Assert.Equal(SKColors.Black, dst.GetPixel(19, 0));
        Assert.Equal(SKColors.Blue, dst.GetPixel(12, 10));
        Assert.Equal(SKColors.Blue, dst.GetPixel(31, 19));
        Assert.Equal(SKColors.Black, dst.GetPixel(10, 0)); // gap column
    }

    [Fact]
    public void Grid_Uses_Largest_Cell_And_Columns()
    {
        using var a = ImageTestKit.Solid(10, 10, SKColors.Red);
        using var b = ImageTestKit.Solid(20, 6, SKColors.Green);
        using var c = ImageTestKit.Solid(8, 12, SKColors.Blue);
        var opts = new MergeOptions { Direction = MergeDirection.Grid, Columns = 2, Gap = 2, Align = MergeAlign.Start, Background = SKColors.White };
        Assert.Equal(new SKSizeI(42, 26), ImageMerge.MergedSize(new[] { new SKSizeI(10, 10), new SKSizeI(20, 6), new SKSizeI(8, 12) }, opts));
        using var dst = ImageMerge.Merge(new[] { a, b, c }, opts);
        Assert.Equal(42, dst.Width);
        Assert.Equal(26, dst.Height);
        Assert.Equal(SKColors.Red, dst.GetPixel(0, 0));
        Assert.Equal(SKColors.Green, dst.GetPixel(22, 0));
        Assert.Equal(SKColors.Blue, dst.GetPixel(0, 14));
        Assert.Equal(SKColors.White, dst.GetPixel(21, 10)); // gap between cells
    }

    [Fact]
    public void Single_Image_Merge_Is_Copy()
    {
        using var a = ImageTestKit.Solid(5, 5, SKColors.Red);
        using var dst = ImageMerge.Merge(new[] { a }, new MergeOptions { Direction = MergeDirection.Vertical });
        Assert.Equal(5, dst.Width);
        Assert.Equal(5, dst.Height);
        Assert.Equal(SKColors.Red, dst.GetPixel(2, 2));
    }

    [Fact]
    public void Empty_Merge_Throws()
    {
        Assert.Throws<ArgumentException>(() => ImageMerge.Merge(Array.Empty<SKBitmap>(), new MergeOptions()));
        Assert.Throws<ArgumentException>(() => ImageMerge.MergedSize(Array.Empty<SKSizeI>(), new MergeOptions()));
    }
}
