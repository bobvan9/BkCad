using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.Imaging.Tests;

public class AnnotationAndPixelTests
{
    private static SKBitmap Flatten(PaintState state) => PaintRenderer.Flatten(state);

    [Fact]
    public void Annotations_Are_Non_Destructive_Until_Flattened()
    {
        using var baseBmp = ImageTestKit.Solid(40, 40, SKColors.White);
        var state = new PaintState(baseBmp);
        var withRect = PaintOps.AddAnnotation(state, new RectAnnotation(new SKRect(10, 10, 30, 30), SKColors.Red, 4));
        Assert.Equal(SKColors.White, withRect.Base.GetPixel(10, 20));
        Assert.Single(withRect.Annotations);
        using var flat = Flatten(withRect);
        var edge = flat.GetPixel(20, 10);
        Assert.True(edge.Red > 200 && edge.Green < 60, edge.ToString());
        Assert.Equal(SKColors.White, flat.GetPixel(20, 20));
    }

    [Fact]
    public void Transform_Bakes_Annotations_Into_Pixels()
    {
        using var baseBmp = ImageTestKit.Solid(40, 20, SKColors.White);
        var state = PaintOps.AddAnnotation(new PaintState(baseBmp), new RectAnnotation(new SKRect(2, 2, 10, 10), SKColors.Red, 3));
        var rotated = PaintOps.Transform(state, b => ImageTransforms.Rotate90(b, true));
        Assert.Empty(rotated.Annotations);
        Assert.Equal(20, rotated.Width);
        Assert.Equal(40, rotated.Height);
        // source (2, 2) -> rotated (20 - 1 - 2, 2) = (17, 2); the stroke crosses there
        var p = rotated.Base.GetPixel(17, 2);
        Assert.True(p.Red > 200 && p.Green < 80, p.ToString());
    }

    [Fact]
    public void Arrow_Has_Tip_And_Trimmed_Tail()
    {
        using var bmp = ImageTestKit.Solid(120, 40, SKColors.White);
        using var canvas = new SKCanvas(bmp);
        AnnotationPainter.DrawArrow(canvas, new SKPoint(10, 20), new SKPoint(100, 20), SKColors.Black, 4);
        // the head is a filled triangle: black just behind the tip, white off the axis
        Assert.True(bmp.GetPixel(96, 20).Red < 60);
        Assert.True(bmp.GetPixel(96, 15).Red > 240);
        // shaft near the start is black, above the shaft stays white
        Assert.True(bmp.GetPixel(20, 20).Red < 60);
        Assert.True(bmp.GetPixel(20, 10).Red > 240);
        // head length for width 4 is max(10, 4 * 3.5 + 4) = 18, so the shaft ends at x = 82
        var head = MathF.Max(10f, 4f * 3.5f + 4f);
        var tailX = (int)(100 - head);
        Assert.True(bmp.GetPixel(tailX + 4, 20).Red < 60);      // inside the triangle
        Assert.True(bmp.GetPixel(tailX - 3, 20).Red < 60);      // shaft just before the tail
        Assert.True(bmp.GetPixel(tailX + 4, 12).Red > 240);     // outside the narrow triangle, above the shaft
    }

    [Fact]
    public void Text_Renders_Inside_Measured_Bounds()
    {
        var text = new TextAnnotation(new SKPoint(10, 8), "Hello 你好", 24, SKColors.Black);
        var bounds = AnnotationPainter.MeasureText(text);
        Assert.True(bounds.Width > 40, bounds.ToString());
        Assert.True(bounds.Height > 20, bounds.ToString());
        using var bmp = ImageTestKit.Solid(240, 90, SKColors.White);
        using (var canvas = new SKCanvas(bmp))
            AnnotationPainter.Draw(canvas, text, bmp);
        var minX = int.MaxValue; var maxX = -1; var minY = int.MaxValue; var maxY = -1;
        for (var y = 0; y < bmp.Height; y++)
        for (var x = 0; x < bmp.Width; x++)
        {
            if (bmp.GetPixel(x, y).Red > 200) continue;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }
        Assert.True(maxX >= 0, "no text pixels drawn");
        Assert.InRange(minX, (int)bounds.Left - 2, (int)bounds.Left + 6);
        Assert.InRange(maxX, (int)bounds.Right - 8, (int)bounds.Right + 2);
        Assert.InRange(minY, (int)bounds.Top - 2, (int)bounds.Top + 10);
        Assert.InRange(maxY, (int)bounds.Bottom - 12, (int)bounds.Bottom + 2);
    }

    [Fact]
    public void Number_Badge_Has_Filled_Circle_And_White_Label()
    {
        using var bmp = ImageTestKit.Solid(60, 60, SKColors.White);
        using (var canvas = new SKCanvas(bmp))
            AnnotationPainter.Draw(canvas, new NumberAnnotation(new SKPoint(30, 30), 1, 16, SKColors.Red), bmp);
        var ring = bmp.GetPixel(30, 16);
        Assert.True(ring.Red > 200 && ring.Green < 60, ring.ToString());
        var white = 0;
        for (var y = 20; y < 40; y++)
        for (var x = 20; x < 40; x++)
        {
            var p = bmp.GetPixel(x, y);
            if (p.Red > 230 && p.Green > 230 && p.Blue > 230) white++;
        }
        Assert.True(white > 4, "no white number pixels");
    }

    [Fact]
    public void Highlight_Uses_Translucent_Fill()
    {
        using var bmp = ImageTestKit.Solid(30, 30, SKColors.White);
        using (var canvas = new SKCanvas(bmp))
            AnnotationPainter.Draw(canvas, new HighlightAnnotation(new SKRect(5, 5, 25, 15), new SKColor(255, 235, 59, 96)), bmp);
        var inside = bmp.GetPixel(15, 10);
        Assert.True(inside.Red > 240);
        Assert.True(inside.Blue < 200 && inside.Blue > 140, inside.ToString());
        Assert.Equal(SKColors.White, bmp.GetPixel(2, 2));
    }

    [Fact]
    public void Mosaic_Flattens_Blocks_To_Their_Average()
    {
        using var bmp = ImageTestKit.Pattern(32, 32);
        var before = bmp.GetPixel(0, 0);
        var state = PaintOps.AddAnnotation(new PaintState(bmp), new MosaicAnnotation(new SKRect(0, 0, 32, 32), 16));
        using var flat = Flatten(state);
        var p0 = flat.GetPixel(0, 0);
        var p1 = flat.GetPixel(15, 15);
        var p2 = flat.GetPixel(16, 16);
        Assert.Equal(p0, p1); // same block
        Assert.NotEqual(p0, p2);
        Assert.Equal(p0, flat.GetPixel(2, 9));
        Assert.NotEqual(p0, before);
        long r = 0, g = 0, b = 0;
        for (var y = 0; y < 16; y++)
        for (var x = 0; x < 16; x++)
        {
            var c = bmp.GetPixel(x, y);
            r += c.Red; g += c.Green; b += c.Blue;
        }
        Assert.Equal(new SKColor((byte)(r / 256), (byte)(g / 256), (byte)(b / 256)), p0);
    }

    [Fact]
    public void Blur_Softens_A_Hard_Edge()
    {
        using var bmp = ImageTestKit.Solid(64, 64, SKColors.Black);
        using (var c = new SKCanvas(bmp))
            c.DrawRect(new SKRect(32, 0, 64, 64), new SKPaint { Color = SKColors.White });
        var state = PaintOps.AddAnnotation(new PaintState(bmp), new BlurAnnotation(new SKRect(20, 20, 44, 44), 4f));
        using var flat = Flatten(state);
        var near = flat.GetPixel(31, 32);
        Assert.InRange(near.Red, 40, 215);
        Assert.True(flat.GetPixel(28, 32).Red < near.Red);
        Assert.True(flat.GetPixel(36, 32).Red > near.Red);
        // outside the rect nothing changed
        Assert.Equal(0, flat.GetPixel(5, 32).Red);
        Assert.Equal(255, flat.GetPixel(55, 32).Red);
    }

    [Fact]
    public void FloodFill_Stops_At_Border()
    {
        using var bmp = ImageTestKit.Solid(20, 20, SKColors.White);
        using (var c = new SKCanvas(bmp))
            c.DrawRect(new SKRect(4, 4, 16, 16), new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 2 });
        var changed = PixelTools.FloodFill(bmp, 10, 10, SKColors.Red);
        Assert.True(changed > 50, changed.ToString());
        Assert.Equal(SKColors.Red, bmp.GetPixel(10, 10));
        Assert.Equal(SKColors.Red, bmp.GetPixel(6, 6));
        Assert.Equal(SKColors.White, bmp.GetPixel(1, 1));
        Assert.Equal(0, PixelTools.FloodFill(bmp, 10, 10, SKColors.Red)); // already filled
    }

    [Fact]
    public void FloodFill_Tolerance_Crosses_Near_Colors()
    {
        using var bmp = ImageTestKit.Solid(10, 10, new SKColor(100, 100, 100));
        using (var c = new SKCanvas(bmp))
            c.DrawRect(new SKRect(5, 0, 10, 10), new SKPaint { Color = new SKColor(110, 100, 100) });
        Assert.Equal(0, PixelTools.FloodFill(ImageTestKit.Solid(1, 1, SKColors.Black), 0, 0, SKColors.Black));
        var strict = PixelTools.FloodFill(bmp, 0, 0, SKColors.Red, tolerance: 0);
        Assert.Equal(50, strict);
        Assert.Equal(new SKColor(110, 100, 100), bmp.GetPixel(7, 7));
        using var bmp2 = ImageTestKit.Solid(10, 10, new SKColor(100, 100, 100));
        using (var c = new SKCanvas(bmp2))
            c.DrawRect(new SKRect(5, 0, 10, 10), new SKPaint { Color = new SKColor(110, 100, 100) });
        var loose = PixelTools.FloodFill(bmp2, 0, 0, SKColors.Red, tolerance: 20);
        Assert.Equal(100, loose);
        Assert.Equal(SKColors.Red, bmp2.GetPixel(7, 7));
    }

    [Fact]
    public void Stroke_And_Erase_Modify_Pixels()
    {
        using var bmp = ImageTestKit.Solid(30, 30, SKColors.White);
        PixelTools.StrokeLine(bmp, new SKPoint(5, 15), new SKPoint(25, 15), SKColors.Red, 4);
        var mid = bmp.GetPixel(15, 15);
        Assert.True(mid.Red > 200 && mid.Green < 80, mid.ToString());
        Assert.Equal(SKColors.White, bmp.GetPixel(15, 25));
        PixelTools.StrokeLine(bmp, new SKPoint(5, 15), new SKPoint(25, 15), SKColors.Red, 6, erase: true);
        Assert.Equal(0, bmp.GetPixel(15, 15).Alpha);
        Assert.Equal(255, bmp.GetPixel(15, 25).Alpha);
    }

    [Fact]
    public void CutRegion_Clears_Rectangle_And_Returns_Removed_Pixels()
    {
        using var src = ImageTestKit.Pattern(10, 8);
        var state = new PaintState(src);
        var rect = new SKRectI(2, 1, 5, 4);
        var next = PaintOps.CutRegion(state, rect, out var cut);
        using var nextBase = next.Base;
        using var piece = cut;
        Assert.Empty(next.Annotations);
        Assert.Equal(10, next.Width);
        Assert.Equal(8, next.Height);
        Assert.Equal(3, cut.Width);
        Assert.Equal(3, cut.Height);
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 10; x++)
        {
            var inside = x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
            var pixel = next.Base.GetPixel(x, y);
            if (inside) Assert.Equal(0, pixel.Alpha);
            else Assert.Equal(src.GetPixel(x, y), pixel);
        }
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 3; x++)
            Assert.Equal(src.GetPixel(rect.Left + x, rect.Top + y), cut.GetPixel(x, y));
    }

    [Fact]
    public void CutRegion_Clamps_And_Rejects_Empty_Rects()
    {
        using var src = ImageTestKit.Solid(6, 5, SKColors.Blue);
        var state = new PaintState(src);
        var next = PaintOps.CutRegion(state, new SKRectI(-4, -3, 2, 2), out var cut);
        using var nextBase = next.Base;
        using var piece = cut;
        Assert.Equal(2, cut.Width);
        Assert.Equal(2, cut.Height);
        Assert.Equal(SKColors.Blue, cut.GetPixel(1, 1));
        Assert.Equal(0, next.Base.GetPixel(1, 1).Alpha);
        Assert.Equal(SKColors.Blue, next.Base.GetPixel(2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PaintOps.CutRegion(state, new SKRectI(10, 10, 20, 20), out _));
    }

    [Fact]
    public void CutRegion_Bakes_Annotations_Before_Cutting()
    {
        using var baseBmp = ImageTestKit.Solid(40, 40, SKColors.White);
        var state = PaintOps.AddAnnotation(new PaintState(baseBmp), new RectAnnotation(new SKRect(10, 10, 30, 30), SKColors.Red, 4));
        var next = PaintOps.CutRegion(state, new SKRectI(5, 5, 35, 35), out var cut);
        using var nextBase = next.Base;
        using var piece = cut;
        Assert.Empty(next.Annotations);
        var edge = cut.GetPixel(15, 5);
        Assert.True(edge.Red > 200 && edge.Green < 60, edge.ToString());
        Assert.Equal(0, next.Base.GetPixel(20, 20).Alpha);
        Assert.Equal(SKColors.White, next.Base.GetPixel(2, 2));
    }

    [Fact]
    public void CopyRegion_Copies_Flattened_Rectangle_Without_Changing_State()
    {
        using var baseBmp = ImageTestKit.Solid(40, 40, SKColors.White);
        var state = PaintOps.AddAnnotation(new PaintState(baseBmp), new RectAnnotation(new SKRect(10, 10, 30, 30), SKColors.Red, 4));
        using var copy = PaintOps.CopyRegion(state, new SKRectI(5, 5, 35, 35));
        Assert.Equal(30, copy.Width);
        Assert.Equal(30, copy.Height);
        var edge = copy.GetPixel(15, 5);
        Assert.True(edge.Red > 200 && edge.Green < 60, edge.ToString());
        Assert.Equal(SKColors.White, copy.GetPixel(15, 15));
        Assert.Single(state.Annotations);
        Assert.Equal(SKColors.White, state.Base.GetPixel(20, 10));
    }

    [Fact]
    public void CopyRegion_Clamps_And_Rejects_Empty_Rects()
    {
        using var src = ImageTestKit.Solid(6, 5, SKColors.Blue);
        var state = new PaintState(src);
        using var piece = PaintOps.CopyRegion(state, new SKRectI(-4, -3, 2, 2));
        Assert.Equal(2, piece.Width);
        Assert.Equal(2, piece.Height);
        Assert.Equal(SKColors.Blue, piece.GetPixel(1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PaintOps.CopyRegion(state, new SKRectI(10, 10, 20, 20)));
    }

    [Fact]
    public void StrokePath_And_Pick()
    {
        using var bmp = ImageTestKit.Solid(30, 30, SKColors.White);
        var pts = new[] { new SKPoint(4, 4), new SKPoint(24, 4), new SKPoint(24, 24) };
        PixelTools.StrokePath(bmp, pts, new SKColor(0, 0, 255), 3);
        Assert.Equal(new SKColor(0, 0, 255), PixelTools.Pick(bmp, 14, 4));
        Assert.Equal(new SKColor(0, 0, 255), PixelTools.Pick(bmp, 24, 14));
        Assert.Equal(SKColors.White, PixelTools.Pick(bmp, 4, 20));
        Assert.Equal(SKColors.Transparent, PixelTools.Pick(bmp, 99, 99));
    }
}
