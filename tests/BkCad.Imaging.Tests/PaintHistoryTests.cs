using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.Imaging.Tests;

public class PaintHistoryTests
{
    [Fact]
    public void Undo_And_Redo_Walk_States()
    {
        using var b0 = ImageTestKit.Solid(8, 8, SKColors.White);
        var h = new PaintHistory(new PaintState(b0));
        Assert.False(h.CanUndo);
        Assert.False(h.CanRedo);
        var s1 = PaintOps.AddAnnotation(h.Current, new RectAnnotation(new SKRect(0, 0, 4, 4), SKColors.Red, 1));
        h.Push(s1);
        var s2 = PaintOps.EditPixels(h.Current, b => PixelTools.StrokeLine(b, new SKPoint(0, 0), new SKPoint(7, 7), SKColors.Blue, 2));
        h.Push(s2);
        Assert.Same(s2, h.Current);
        Assert.Equal(2, h.UndoCount);
        Assert.True(h.Undo());
        Assert.Same(s1, h.Current);
        Assert.Single(h.Current.Annotations);
        Assert.True(h.Undo());
        Assert.Same(b0, h.Current.Base);
        Assert.Empty(h.Current.Annotations);
        Assert.False(h.Undo());
        Assert.True(h.Redo());
        Assert.Same(s1, h.Current);
        var s3 = PaintOps.AddAnnotation(h.Current, new HighlightAnnotation(new SKRect(1, 1, 5, 5), new SKColor(255, 255, 0, 100)));
        h.Push(s3);
        Assert.False(h.CanRedo); // new edit drops the redo branch
        Assert.Same(s3, h.Current);
    }

    [Fact]
    public void History_Drops_Oldest_Entries_Over_Byte_Budget()
    {
        using var b0 = ImageTestKit.Solid(10, 10, SKColors.White); // 400 bytes
        var h = new PaintHistory(new PaintState(b0)) { MaxBytes = 1000 };
        for (var i = 0; i < 6; i++)
        {
            var s = PaintOps.AddAnnotation(h.Current, new HighlightAnnotation(new SKRect(0, 0, i + 1, i + 1), SKColors.Yellow));
            h.Push(s);
        }
        // every push shares the same base bitmap, so the byte total stays at 400 and nothing is dropped
        Assert.Equal(6, h.UndoCount);
        for (var i = 0; i < 6; i++)
        {
            var s = PaintOps.EditPixels(h.Current, b => PixelTools.StrokeLine(b, new SKPoint(0, 0), new SKPoint(i, i), SKColors.Black, 1));
            h.Push(s);
        }
        Assert.True(h.UndoCount < 12, $"undo={h.UndoCount}");
        Assert.True(h.UndoCount >= 1, $"undo={h.UndoCount}");
        Assert.True(h.TotalBytesForTest() <= 1000, h.TotalBytesForTest().ToString());
    }

    [Fact]
    public void Reset_Clears_Stacks()
    {
        using var b0 = ImageTestKit.Solid(4, 4, SKColors.White);
        var h = new PaintHistory(new PaintState(b0));
        h.Push(PaintOps.AddAnnotation(h.Current, new HighlightAnnotation(new SKRect(0, 0, 2, 2), SKColors.Yellow)));
        using var b1 = ImageTestKit.Solid(4, 4, SKColors.Black);
        h.Reset(new PaintState(b1));
        Assert.False(h.CanUndo);
        Assert.False(h.CanRedo);
        Assert.Same(b1, h.Current.Base);
    }
}
