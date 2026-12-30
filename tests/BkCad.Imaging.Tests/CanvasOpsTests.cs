using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.Imaging.Tests;

public class CanvasOpsTests
{
    [Fact]
    public void ResizeCanvas_Extends_Right_With_Transparent_New_Area()
    {
        using var src = ImageTestKit.Pattern(4, 3);
        var state = new PaintState(src);
        var next = PaintOps.ResizeCanvas(state, new SKRectI(0, 0, 6, 5));
        using var _ = next.Base;
        Assert.Equal(6, next.Width);
        Assert.Equal(5, next.Height);
        Assert.Empty(next.Annotations);
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 4; x++)
            Assert.Equal(src.GetPixel(x, y), next.Base.GetPixel(x, y));
        Assert.Equal(0, next.Base.GetPixel(5, 2).Alpha);
        Assert.Equal(0, next.Base.GetPixel(2, 4).Alpha);
    }

    [Fact]
    public void ResizeCanvas_Expands_Left_And_Top_With_Negative_Origin()
    {
        using var src = ImageTestKit.Pattern(4, 3);
        var next = PaintOps.ResizeCanvas(new PaintState(src), new SKRectI(-2, -1, 4, 3));
        using var _ = next.Base;
        Assert.Equal(6, next.Width);
        Assert.Equal(4, next.Height);
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 4; x++)
            Assert.Equal(src.GetPixel(x, y), next.Base.GetPixel(x + 2, y + 1));
        Assert.Equal(0, next.Base.GetPixel(0, 0).Alpha);
        Assert.Equal(0, next.Base.GetPixel(1, 0).Alpha);
        Assert.Equal(0, next.Base.GetPixel(3, 0).Alpha);
    }

    [Fact]
    public void ResizeCanvas_Shrinks_And_Bakes_Annotations()
    {
        using var baseBmp = ImageTestKit.Solid(8, 6, SKColors.White);
        using var block = ImageTestKit.Solid(2, 2, SKColors.Red);
        var state = PaintOps.AddAnnotation(new PaintState(baseBmp),
            new ImageAnnotation(new SKRect(1, 1, 3, 3), block, Guid.NewGuid()));
        var next = PaintOps.ResizeCanvas(state, new SKRectI(1, 1, 5, 4));
        using var _ = next.Base;
        Assert.Equal(4, next.Width);
        Assert.Equal(3, next.Height);
        Assert.Empty(next.Annotations);
        Assert.Equal(SKColors.Red, next.Base.GetPixel(0, 0));
        Assert.Equal(SKColors.Red, next.Base.GetPixel(1, 1));
        Assert.Equal(SKColors.White, next.Base.GetPixel(3, 2));
    }

    [Fact]
    public void ResizeCanvas_Rejects_Empty_Or_Oversized_Bounds()
    {
        using var src = ImageTestKit.Solid(4, 3, SKColors.Red);
        var state = new PaintState(src);
        Assert.Throws<ArgumentOutOfRangeException>(() => PaintOps.ResizeCanvas(state, new SKRectI(0, 0, 0, 3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PaintOps.ResizeCanvas(state, new SKRectI(0, 0, 4, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PaintOps.ResizeCanvas(state,
            new SKRectI(0, 0, PaintOps.MaxCanvasSide + 1, 1)));
    }

    [Fact]
    public void AppendRight_Extends_Canvas_And_Adds_Movable_Annotation()
    {
        using var src = ImageTestKit.Pattern(4, 3);
        using var block = ImageTestKit.Solid(3, 2, new SKColor(0x1E, 0x88, 0xE5));
        var next = PaintOps.AppendRight(new PaintState(src), block, out var placed);
        using var nextBase = next.Base;
        Assert.Equal(7, next.Width);
        Assert.Equal(3, next.Height);
        var annotation = Assert.IsType<ImageAnnotation>(Assert.Single(next.Annotations));
        Assert.Same(placed, annotation);
        Assert.NotEqual(Guid.Empty, annotation.Id);
        Assert.Equal(new SKRect(4, 0, 7, 2), annotation.Rect);
        Assert.Same(block, annotation.Image);
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 4; x++)
            Assert.Equal(src.GetPixel(x, y), next.Base.GetPixel(x, y));
        Assert.Equal(0, next.Base.GetPixel(4, 0).Alpha);

        using var flat = PaintRenderer.Flatten(next);
        Assert.Equal(src.GetPixel(2, 1), flat.GetPixel(2, 1));
        Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), flat.GetPixel(4, 0));
        Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), flat.GetPixel(6, 1));
        Assert.Equal(0, flat.GetPixel(4, 2).Alpha);
    }

    [Fact]
    public void AppendRight_Grows_Height_For_Taller_Block_And_Bakes_Previous_Annotations()
    {
        using var src = ImageTestKit.Solid(4, 3, SKColors.Red);
        using var previous = ImageTestKit.Solid(1, 1, SKColors.Green);
        var state = new PaintState(src, new Annotation[]
        {
            new ImageAnnotation(new SKRect(1, 1, 2, 2), previous, Guid.NewGuid()),
        });
        using var block = ImageTestKit.Solid(3, 5, SKColors.Blue);
        var next = PaintOps.AppendRight(state, block, out var placed);
        using var nextBase = next.Base;
        Assert.Equal(7, next.Width);
        Assert.Equal(5, next.Height);
        Assert.Equal(new SKRect(4, 0, 7, 5), placed.Rect);
        Assert.Equal(SKColors.Red, next.Base.GetPixel(0, 0));
        Assert.Equal(SKColors.Green, next.Base.GetPixel(1, 1));
        Assert.Equal(0, next.Base.GetPixel(2, 4).Alpha);
        using var flat = PaintRenderer.Flatten(next);
        Assert.Equal(SKColors.Blue, flat.GetPixel(4, 4));
        Assert.Equal(SKColors.Green, flat.GetPixel(1, 1));
    }

    [Fact]
    public void ReplaceAnnotation_Moves_Block_And_Preserves_Identity()
    {
        using var src = ImageTestKit.Solid(4, 3, SKColors.White);
        using var block = ImageTestKit.Solid(3, 2, SKColors.Blue);
        var state = PaintOps.AppendRight(new PaintState(src), block, out var placed);
        using var _ = state.Base;
        var moved = placed.WithRect(new SKRect(1, 1, 4, 3));
        var next = state.ReplaceAnnotation(placed, moved);
        using var flat = PaintRenderer.Flatten(next);
        Assert.Equal(placed.Id, moved.Id);
        Assert.Equal(SKColors.Blue, flat.GetPixel(1, 1));
        Assert.Equal(SKColors.Blue, flat.GetPixel(3, 2));
        Assert.Equal(SKColors.White, flat.GetPixel(0, 0));
        Assert.Equal(0, flat.GetPixel(5, 0).Alpha);
    }

    [Fact]
    public void ComposeBlocks_Stretches_Blocks_Bakes_Annotations_And_Unions_Bounds()
    {
        using var src = ImageTestKit.Solid(3, 2, SKColors.White);
        using var previous = ImageTestKit.Solid(1, 1, SKColors.Yellow);
        var state = new PaintState(src, new Annotation[]
        {
            new ImageAnnotation(new SKRect(1, 0, 2, 1), previous, Guid.NewGuid()),
        });
        using var sprite = new SKBitmap(new SKImageInfo(2, 1, SKColorType.Rgba8888, SKAlphaType.Premul));
        sprite.SetPixel(0, 0, SKColors.Red);
        sprite.SetPixel(1, 0, SKColors.Green);
        using var tall = ImageTestKit.Solid(1, 1, SKColors.Blue);
        var next = PaintOps.ComposeBlocks(state, new[]
        {
            new ImageAnnotation(new SKRect(4, 0, 8, 1), sprite, Guid.NewGuid()),
            new ImageAnnotation(new SKRect(1, 3, 3, 5), tall, Guid.NewGuid()),
        });
        using var nextBase = next.Base;
        Assert.Equal(8, next.Width);
        Assert.Equal(5, next.Height);
        Assert.Empty(next.Annotations);
        Assert.Equal(SKColors.White, next.Base.GetPixel(0, 0));
        Assert.Equal(SKColors.Yellow, next.Base.GetPixel(1, 0));
        Assert.Equal(SKColors.Red, next.Base.GetPixel(4, 0));
        Assert.Equal(SKColors.Red, next.Base.GetPixel(5, 0));
        Assert.Equal(SKColors.Green, next.Base.GetPixel(6, 0));
        Assert.Equal(SKColors.Green, next.Base.GetPixel(7, 0));
        Assert.Equal(0, next.Base.GetPixel(0, 3).Alpha);
        Assert.Equal(SKColors.Blue, next.Base.GetPixel(1, 3));
        Assert.Equal(SKColors.Blue, next.Base.GetPixel(2, 4));
        Assert.Equal(0, next.Base.GetPixel(3, 3).Alpha);
        Assert.Equal(0, next.Base.GetPixel(4, 1).Alpha);
    }

    [Fact]
    public void ComposeBlocks_With_No_Blocks_Flattens_And_Rejects_Oversized_Blocks()
    {
        using var src = ImageTestKit.Solid(3, 2, SKColors.White);
        using var marker = ImageTestKit.Solid(1, 1, SKColors.Red);
        var state = new PaintState(src, new Annotation[]
        {
            new ImageAnnotation(new SKRect(1, 0, 2, 1), marker, Guid.NewGuid()),
        });
        var copy = PaintOps.ComposeBlocks(state, Array.Empty<ImageAnnotation>());
        using var copyBase = copy.Base;
        Assert.Equal(3, copy.Width);
        Assert.Equal(2, copy.Height);
        Assert.Empty(copy.Annotations);
        Assert.Equal(SKColors.Red, copy.Base.GetPixel(1, 0));

        using var block = ImageTestKit.Solid(2, 2, SKColors.Blue);
        var oversized = new[]
        {
            new ImageAnnotation(new SKRect(0, 0, PaintOps.MaxCanvasSide + 1, 1), block, Guid.NewGuid()),
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => PaintOps.ComposeBlocks(state, oversized));
    }

    [Fact]
    public void ClampImageRect_Keeps_Block_Inside_Canvas()
    {
        Assert.Equal(new SKRect(0, 1, 3, 3), PaintOps.ClampImageRect(new SKRect(-5, 10, -2, 12), 7, 3));
        Assert.Equal(new SKRect(4, 0, 7, 2), PaintOps.ClampImageRect(new SKRect(6, -3, 9, -1), 7, 3));
        Assert.Equal(new SKRect(0, 0, 9, 4), PaintOps.ClampImageRect(new SKRect(2, 2, 11, 6), 7, 3));
    }
}
