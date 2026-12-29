using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.Imaging.Tests;

public class AnnotationGeometryAndClipboardTests
{
    private static SKBitmap Solid(int width, int height, SKColor color) => ImageTestKit.Solid(width, height, color);

    [Fact]
    public void Geometry_Finds_Bounds_HitTests_Topmost_And_Translates_Records()
    {
        using var baseBmp = Solid(120, 100, SKColors.White);
        var text = new TextAnnotation(new SKPoint(10, 12), "Note 你好", 18, SKColors.Red, Bold: true,
            Background: new SKColor(255, 255, 255, 200));
        var rect = new RectAnnotation(new SKRect(55, 50, 100, 90), SKColors.Blue, 4, SKColors.Yellow);
        var line = new LineAnnotation(new SKPoint(5, 80), new SKPoint(45, 95), SKColors.Green, 3);
        var state = new PaintState(baseBmp, new Annotation[] { text, rect, line });

        var textBounds = AnnotationGeometry.Bounds(text);
        Assert.True(textBounds.Width > 40 && textBounds.Height > 20, textBounds.ToString());
        Assert.True(textBounds.Left < text.Position.X); // background padding
        var textCenter = new SKPoint(textBounds.MidX, textBounds.MidY);
        Assert.Same(text, AnnotationGeometry.HitTest(state, textCenter));
        Assert.Same(rect, AnnotationGeometry.HitTest(state, new SKPoint(77, 70)));
        Assert.Same(line, AnnotationGeometry.HitTest(state, new SKPoint(25, 87)));
        Assert.Null(AnnotationGeometry.HitTest(state, new SKPoint(115, 5)));

        var moved = (TextAnnotation)AnnotationGeometry.Translate(text, 15, -7);
        Assert.Equal(new SKPoint(25, 5), moved.Position);
        Assert.Equal(text.Text, moved.Text);
        Assert.Equal(text.FontSize, moved.FontSize);
        Assert.Equal(text.Color, moved.Color);
        Assert.Equal(text.Bold, moved.Bold);
        Assert.Equal(text.Background, moved.Background);

        var movedRect = (RectAnnotation)AnnotationGeometry.Translate(rect, -10, 5);
        Assert.Equal(new SKRect(45, 55, 90, 95), movedRect.Rect);
        Assert.Equal(rect.Stroke, movedRect.Stroke);
        Assert.Equal(rect.Fill, movedRect.Fill);

        var withoutRect = PaintOps.RemoveAnnotation(state, rect);
        Assert.Equal(2, withoutRect.Annotations.Count);
        Assert.DoesNotContain(rect, withoutRect.Annotations);
        Assert.Same(baseBmp, withoutRect.Base);
        Assert.Same(state, PaintOps.RemoveAnnotation(state, new RectAnnotation(new SKRect(0, 0, 1, 1), SKColors.Black, 1)));
    }

    [Fact]
    public void Placement_Keeps_Fitting_Coordinates_And_Clamps_To_Nearest_Edge()
    {
        var exact = new SKRect(20, 30, 80, 70);
        Assert.Equal(new SKPoint(0, 0), AnnotationGeometry.PlacementDelta(exact, 100, 100));

        var edge = new SKRect(70, 30, 90, 50);
        Assert.Equal(new SKPoint(-10, 0), AnnotationGeometry.PlacementDelta(edge, 80, 100));
        var bottom = new SKRect(20, 75, 80, 95);
        Assert.Equal(new SKPoint(0, -15), AnnotationGeometry.PlacementDelta(bottom, 100, 80));

        var oversized = new SKRect(10, 20, 110, 130);
        Assert.Equal(new SKPoint(-10, -20), AnnotationGeometry.PlacementDelta(oversized, 80, 90));
    }

    [Fact]
    public void Region_Payload_RoundTrips_Pixels_And_Source_Rect()
    {
        using var source = ImageTestKit.Pattern(10, 8);
        var rect = new SKRectI(7, 6, 10, 8);
        using var piece = PaintOps.CopyRegion(new PaintState(source), rect);
        var payload = PaintClipboardContent.SerializeRegion(piece, 10, 8, rect);
        Assert.Contains("\"kind\":\"paint\"", payload);
        Assert.Contains("\"type\":\"region\"", payload);

        var parsed = PaintClipboardContent.Parse(payload);
        Assert.NotNull(parsed);
        Assert.Equal(PaintClipboardContentType.Region, parsed!.Type);
        Assert.Equal(10, parsed.SourceWidth);
        Assert.Equal(8, parsed.SourceHeight);
        Assert.Equal(rect, parsed.Region);
        Assert.NotNull(parsed.Bitmap);
        using (var bitmap = parsed.Bitmap!)
        {
            Assert.Equal(3, bitmap.Width);
            Assert.Equal(2, bitmap.Height);
            for (var y = 0; y < 2; y++)
            for (var x = 0; x < 3; x++)
                Assert.Equal(source.GetPixel(7 + x, 6 + y), bitmap.GetPixel(x, y));
        }

        var bounds = new SKRect(parsed.Region.Left, parsed.Region.Top, parsed.Region.Right, parsed.Region.Bottom);
        var delta = AnnotationGeometry.PlacementDelta(bounds, 6, 5);
        Assert.Equal(new SKPoint(-4, -3), delta);
        Assert.Equal(new SKPoint(0, 0), AnnotationGeometry.PlacementDelta(bounds, 10, 8));
    }

    [Fact]
    public void Region_Payload_Rejects_Malformed_And_Mismatched_Copies()
    {
        Assert.Null(PaintClipboardContent.Parse(null));
        Assert.Null(PaintClipboardContent.Parse(""));
        Assert.Null(PaintClipboardContent.Parse("plain text"));
        Assert.Null(PaintClipboardContent.Parse("{"));
        Assert.Null(PaintClipboardContent.Parse(
            "{\"app\":\"other\",\"v\":1,\"kind\":\"paint\",\"data\":{\"type\":\"region\"}}"));
        Assert.Null(PaintClipboardContent.Parse(
            "{\"app\":\"bkcad\",\"v\":2,\"kind\":\"paint\",\"data\":{\"type\":\"region\"}}"));
        Assert.Null(PaintClipboardContent.Parse(
            "{\"app\":\"bkcad\",\"v\":1,\"kind\":\"pdf\",\"data\":{\"type\":\"text\",\"page\":{\"x\":0,\"y\":0,\"width\":1,\"height\":1},\"items\":[]}}"));

        using var source = Solid(4, 3, SKColors.White);
        var payload = PaintClipboardContent.SerializeRegion(source, 4, 3, new SKRectI(0, 0, 4, 3));
        var wrongRect = payload.Replace("\"width\":4,\"height\":3", "\"width\":3,\"height\":3");
        Assert.NotEqual(payload, wrongRect);
        Assert.Null(PaintClipboardContent.Parse(wrongRect));
    }

    [Fact]
    public void Annotation_Payload_RoundTrips_Editable_Records_And_Styles()
    {
        using var blockBitmap = Solid(5, 4, new SKColor(0x43, 0xA0, 0x47));
        var items = new Annotation[]
        {
            new LineAnnotation(new SKPoint(1, 2), new SKPoint(11, 12), new SKColor(0x12, 0x34, 0x56), 2.5f),
            new ArrowAnnotation(new SKPoint(3, 4), new SKPoint(20, 30), SKColors.Red, 3),
            new PenAnnotation(new[] { new SKPoint(1, 1), new SKPoint(5, 6), new SKPoint(9, 4) }, SKColors.Blue, 2),
            new RectAnnotation(new SKRect(4, 5, 24, 25), SKColors.Black, 3, new SKColor(255, 255, 0, 128)),
            new EllipseAnnotation(new SKRect(6, 7, 26, 27), SKColors.Green, 1.5f),
            new TextAnnotation(new SKPoint(12, 18), "尺寸备注\n第二行", 16, new SKColor(0xCC, 0x00, 0x00), Bold: true,
                Background: new SKColor(255, 242, 204)),
            new HighlightAnnotation(new SKRect(8, 9, 30, 20), new SKColor(255, 226, 0, 120)),
            new NumberAnnotation(new SKPoint(40, 40), 7, 12, SKColors.Purple),
            new MosaicAnnotation(new SKRect(50, 50, 70, 70), 8),
            new BlurAnnotation(new SKRect(72, 72, 90, 90), 3.5f),
            new ImageAnnotation(new SKRect(60, 10, 65, 14), blockBitmap, Guid.NewGuid()),
        };
        var payload = PaintClipboardContent.SerializeAnnotations(items, 100, 80);
        var parsed = PaintClipboardContent.Parse(payload);
        Assert.NotNull(parsed);
        Assert.Equal(PaintClipboardContentType.Annotations, parsed!.Type);
        Assert.Equal(100, parsed.SourceWidth);
        Assert.Equal(80, parsed.SourceHeight);
        Assert.Equal(items.Length, parsed.Annotations.Count);

        var line = Assert.IsType<LineAnnotation>(parsed.Annotations[0]);
        Assert.Equal(new SKPoint(1, 2), line.Start);
        Assert.Equal(new SKPoint(11, 12), line.End);
        Assert.Equal(new SKColor(0x12, 0x34, 0x56), line.Color);
        Assert.Equal(2.5f, line.Width);

        var arrow = Assert.IsType<ArrowAnnotation>(parsed.Annotations[1]);
        Assert.Equal(new SKPoint(20, 30), arrow.End);

        var pen = Assert.IsType<PenAnnotation>(parsed.Annotations[2]);
        Assert.Equal(new[] { new SKPoint(1, 1), new SKPoint(5, 6), new SKPoint(9, 4) }, pen.Points);

        var rect = Assert.IsType<RectAnnotation>(parsed.Annotations[3]);
        Assert.Equal(new SKRect(4, 5, 24, 25), rect.Rect);
        Assert.Equal(new SKColor(255, 255, 0, 128), rect.Fill);

        var ellipse = Assert.IsType<EllipseAnnotation>(parsed.Annotations[4]);
        Assert.Null(ellipse.Fill);
        Assert.Equal(new SKRect(6, 7, 26, 27), ellipse.Rect);

        var text = Assert.IsType<TextAnnotation>(parsed.Annotations[5]);
        Assert.Equal(new SKPoint(12, 18), text.Position);
        Assert.Equal("尺寸备注\n第二行", text.Text);
        Assert.Equal(16, text.FontSize);
        Assert.Equal(new SKColor(0xCC, 0x00, 0x00), text.Color);
        Assert.True(text.Bold);
        Assert.Equal(new SKColor(255, 242, 204), text.Background);
        Assert.Equal("尺寸备注\n第二行", PaintClipboardContent.PlainText(text));

        var highlight = Assert.IsType<HighlightAnnotation>(parsed.Annotations[6]);
        Assert.Equal(new SKColor(255, 226, 0, 120), highlight.Color);

        var number = Assert.IsType<NumberAnnotation>(parsed.Annotations[7]);
        Assert.Equal(new SKPoint(40, 40), number.Center);
        Assert.Equal(7, number.Number);

        var mosaic = Assert.IsType<MosaicAnnotation>(parsed.Annotations[8]);
        Assert.Equal(8, mosaic.Block);

        var blur = Assert.IsType<BlurAnnotation>(parsed.Annotations[9]);
        Assert.Equal(3.5f, blur.Sigma);

        var image = Assert.IsType<ImageAnnotation>(parsed.Annotations[10]);
        Assert.Equal(new SKRect(60, 10, 65, 14), image.Rect);
        Assert.Equal(5, image.Image.Width);
        Assert.Equal(new SKColor(0x43, 0xA0, 0x47), image.Image.GetPixel(2, 2));
        Assert.NotEqual(Guid.Empty, image.Id);
    }

    [Fact]
    public void Annotation_Payload_Skips_Malformed_Items_And_Rejects_Empty_Item_Lists()
    {
        const string baseStart = "{\"app\":\"bkcad\",\"v\":1,\"kind\":\"paint\",\"data\":{\"type\":\"annotations\",\"source\":{\"width\":80,\"height\":60},\"items\":[";
        const string validText = "{\"kind\":\"text\",\"x\":10,\"y\":20,\"text\":\"Keep\",\"fontSize\":14,\"color\":\"#112233\"}";
        var payload = baseStart + validText + ",{\"kind\":\"line\",\"x1\":1,\"x2\":2},{\"kind\":\"unknown\"},{}]}}";
        var parsed = PaintClipboardContent.Parse(payload);
        Assert.NotNull(parsed);
        var text = Assert.IsType<TextAnnotation>(Assert.Single(parsed!.Annotations));
        Assert.Equal("Keep", text.Text);

        Assert.Null(PaintClipboardContent.Parse(baseStart + "]}}"));
        Assert.Null(PaintClipboardContent.Parse(baseStart + "{\"kind\":\"unknown\"}]}}"));
        Assert.Null(PaintClipboardContent.Parse(
            "{\"app\":\"bkcad\",\"v\":1,\"kind\":\"paint\",\"data\":{\"type\":\"annotations\",\"source\":{\"width\":0,\"height\":60},\"items\":[" + validText + "]}}"));
        Assert.Null(PaintClipboardContent.Parse(
            "{\"app\":\"bkcad\",\"v\":1,\"kind\":\"paint\",\"data\":{\"type\":\"annotations\",\"source\":{\"width\":80,\"height\":60},\"items\":[{\"kind\":\"text\",\"x\":10,\"y\":20,\"text\":\"   \",\"fontSize\":14,\"color\":\"#112233\"}]}}"));
        Assert.Null(PaintClipboardContent.Parse(
            "{\"app\":\"bkcad\",\"v\":1,\"kind\":\"paint\",\"data\":{\"type\":\"annotations\",\"source\":{\"width\":80,\"height\":60},\"items\":[{\"kind\":\"text\",\"x\":10,\"y\":20,\"text\":\"Bad\",\"fontSize\":14,\"color\":\"nope\"}]}}"));
    }
}
