using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.Imaging.Tests;

public class ImageTransformTests
{
    [Fact]
    public void Rotate90_Clockwise_Maps_Pixels_And_Swaps_Dimensions()
    {
        using var src = ImageTestKit.Pattern(4, 2);
        using var dst = ImageTransforms.Rotate90(src, clockwise: true);
        Assert.Equal(2, dst.Width);
        Assert.Equal(4, dst.Height);
        for (var y = 0; y < 2; y++)
        for (var x = 0; x < 4; x++)
            Assert.Equal(src.GetPixel(x, y), dst.GetPixel(2 - 1 - y, x));
    }

    [Fact]
    public void Rotate90_CounterClockwise_Maps_Pixels()
    {
        using var src = ImageTestKit.Pattern(4, 2);
        using var dst = ImageTransforms.Rotate90(src, clockwise: false);
        Assert.Equal(2, dst.Width);
        Assert.Equal(4, dst.Height);
        for (var y = 0; y < 2; y++)
        for (var x = 0; x < 4; x++)
            Assert.Equal(src.GetPixel(x, y), dst.GetPixel(y, 4 - 1 - x));
    }

    [Fact]
    public void Four_Quarter_Turns_Are_Identity()
    {
        using var src = ImageTestKit.Pattern(5, 3);
        var a = ImageTransforms.Rotate90(src, true);
        var b = ImageTransforms.Rotate90(a, true);
        var c = ImageTransforms.Rotate90(b, true);
        var d = ImageTransforms.Rotate90(c, true);
        Assert.Equal(5, d.Width);
        Assert.Equal(3, d.Height);
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 5; x++)
            Assert.Equal(src.GetPixel(x, y), d.GetPixel(x, y));
        using var half = ImageTransforms.Rotate180(src);
        Assert.Equal(half.GetPixel(0, 0), b.GetPixel(0, 0));
        Assert.Equal(half.GetPixel(4, 2), b.GetPixel(4, 2));
    }

    [Fact]
    public void Flip_Maps_Pixels()
    {
        using var src = ImageTestKit.Pattern(4, 3);
        using var h = ImageTransforms.Flip(src, horizontal: true);
        using var v = ImageTransforms.Flip(src, horizontal: false);
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 4; x++)
        {
            Assert.Equal(src.GetPixel(x, y), h.GetPixel(3 - x, y));
            Assert.Equal(src.GetPixel(x, y), v.GetPixel(x, 2 - y));
        }
    }

    [Fact]
    public void Crop_Returns_Subset_And_Clamps()
    {
        using var src = ImageTestKit.Pattern(10, 8);
        using var crop = ImageTransforms.Crop(src, new SKRectI(2, 1, 5, 4));
        Assert.Equal(3, crop.Width);
        Assert.Equal(3, crop.Height);
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 3; x++)
            Assert.Equal(src.GetPixel(2 + x, 1 + y), crop.GetPixel(x, y));
        using var clamped = ImageTransforms.Crop(src, new SKRectI(-5, -5, 100, 100));
        Assert.Equal(10, clamped.Width);
        Assert.Equal(8, clamped.Height);
    }

    [Fact]
    public void Crop_Outside_Bounds_Throws()
    {
        using var src = ImageTestKit.Pattern(4, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageTransforms.Crop(src, new SKRectI(10, 10, 20, 20)));
    }

    [Fact]
    public void Resize_To_Exact_Size()
    {
        using var src = ImageTestKit.Solid(40, 20, new SKColor(0, 120, 240));
        using var dst = ImageTransforms.Resize(src, 100, 50);
        Assert.Equal(100, dst.Width);
        Assert.Equal(50, dst.Height);
        var p = dst.GetPixel(50, 25);
        Assert.InRange(Math.Abs(p.Blue - 240), 0, 3);
        Assert.Equal(255, p.Alpha);
    }

    [Theory]
    [InlineData(400, 200, 100, 100, 50)]
    [InlineData(200, 400, 100, 50, 100)]
    [InlineData(400, 400, 100, 100, 100)]
    [InlineData(400, 300, 1000, 400, 300)]
    public void ResizeToFit_Scales_Down_Only_And_Keeps_Aspect(int w, int h, int max, int ew, int eh)
    {
        using var src = ImageTestKit.Solid(w, h, SKColors.Red);
        using var dst = ImageTransforms.ResizeToFit(src, max);
        Assert.Equal(ew, dst.Width);
        Assert.Equal(eh, dst.Height);
    }

    [Fact]
    public void RotateArbitrary_90_Matches_Quarter_Turn()
    {
        using var src = ImageTestKit.Pattern(4, 2);
        using var rot = ImageTransforms.RotateArbitrary(src, 90f, SKColors.White);
        using var exact = ImageTransforms.Rotate90(src, true);
        Assert.Equal(2, rot.Width);
        Assert.Equal(4, rot.Height);
        Assert.Equal(exact.GetPixel(1, 2), rot.GetPixel(1, 2));
    }

    [Fact]
    public void RotateArbitrary_45_Grows_Canvas_And_Fills_Background()
    {
        using var src = ImageTestKit.Solid(100, 100, SKColors.Red);
        using var rot = ImageTransforms.RotateArbitrary(src, 45f, SKColors.Blue);
        Assert.InRange(rot.Width, 141, 143);
        Assert.InRange(rot.Height, 141, 143);
        Assert.Equal(SKColors.Blue, rot.GetPixel(0, 0));
        Assert.Equal(SKColors.Blue, rot.GetPixel(rot.Width - 1, rot.Height - 1));
        var center = rot.GetPixel(rot.Width / 2, rot.Height / 2);
        Assert.True(center.Red > 240 && center.Blue < 15, center.ToString());
    }

    [Fact]
    public void RotateArbitrary_Negative_Angle_Normalizes()
    {
        using var src = ImageTestKit.Pattern(4, 2);
        using var rot = ImageTransforms.RotateArbitrary(src, -90f, SKColors.White);
        using var exact = ImageTransforms.Rotate90(src, false);
        Assert.Equal(2, rot.Width);
        Assert.Equal(4, rot.Height);
        Assert.Equal(exact.GetPixel(0, 0), rot.GetPixel(0, 0));
    }
}
