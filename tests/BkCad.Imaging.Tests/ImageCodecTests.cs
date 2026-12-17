using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.Imaging.Tests;

public class ImageCodecTests
{
    [Theory]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Webp)]
    public void Encode_Decode_RoundTrip_Keeps_Size_And_Solid_Color(ImageFormat format)
    {
        using var src = ImageTestKit.Solid(24, 16, new SKColor(200, 60, 30));
        var data = ImageTestKit.Encode(src, format, 95);
        using var back = ImageCodec.Decode(data);
        Assert.Equal(24, back.Width);
        Assert.Equal(16, back.Height);
        var p = back.GetPixel(12, 8);
        Assert.InRange(Math.Abs(p.Red - 200), 0, 12);
        Assert.InRange(Math.Abs(p.Green - 60), 0, 12);
        Assert.InRange(Math.Abs(p.Blue - 30), 0, 12);
        Assert.Equal(255, p.Alpha);
    }

    [Fact]
    public void Decode_Png_Preserves_Pixels_Exactly()
    {
        using var src = ImageTestKit.Pattern(9, 7);
        var data = ImageTestKit.Encode(src, ImageFormat.Png);
        using var back = ImageCodec.Decode(data);
        for (var y = 0; y < 7; y++)
        for (var x = 0; x < 9; x++)
            Assert.Equal(src.GetPixel(x, y), back.GetPixel(x, y));
    }

    [Fact]
    public void Lower_Quality_Makes_Smaller_Jpeg()
    {
        using var src = ImageTestKit.Pattern(120, 90);
        var low = ImageTestKit.Encode(src, ImageFormat.Jpeg, 20);
        var high = ImageTestKit.Encode(src, ImageFormat.Jpeg, 95);
        Assert.True(low.Length < high.Length, $"low={low.Length} high={high.Length}");
    }

    [Fact]
    public void Jpeg_Flattens_Transparent_Areas_To_White()
    {
        using var src = ImageTestKit.Solid(8, 8, SKColors.Transparent);
        var data = ImageTestKit.Encode(src, ImageFormat.Jpeg, 90);
        using var back = ImageCodec.Decode(data);
        var p = back.GetPixel(4, 4);
        Assert.True(p.Red > 245 && p.Green > 245 && p.Blue > 245, p.ToString());
    }

    [Fact]
    public void Png_Keeps_Transparency()
    {
        using var src = ImageTestKit.Solid(8, 8, SKColors.Transparent);
        using (var c = new SKCanvas(src))
            c.DrawRect(new SKRect(0, 0, 4, 8), new SKPaint { Color = new SKColor(10, 20, 30) });
        var data = ImageTestKit.Encode(src, ImageFormat.Png);
        using var back = ImageCodec.Decode(data);
        Assert.Equal(0, back.GetPixel(6, 4).Alpha);
        Assert.Equal(new SKColor(10, 20, 30), back.GetPixel(2, 4));
    }

    [Fact]
    public void Decode_Rejects_Garbage()
    {
        Assert.Throws<InvalidDataException>(() => ImageCodec.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    }

    [Fact]
    public void Decode_Applies_Exif_Orientation()
    {
        // 40x20 image with four solid vertical bands, stored as JPEG with EXIF orientation 6 (rotate 90 CW).
        using var src = ImageTestKit.Solid(40, 20, SKColors.Yellow);
        using (var c = new SKCanvas(src))
        {
            c.DrawRect(new SKRect(0, 0, 10, 20), new SKPaint { Color = SKColors.Red });
            c.DrawRect(new SKRect(10, 0, 20, 20), new SKPaint { Color = SKColors.Lime });
            c.DrawRect(new SKRect(20, 0, 30, 20), new SKPaint { Color = SKColors.Blue });
        }
        var jpeg = ImageTestKit.Encode(src, ImageFormat.Jpeg, 100);
        var tagged = InsertExifOrientation(jpeg, 6);
        using var back = ImageCodec.Decode(tagged);
        Assert.Equal(20, back.Width);
        Assert.Equal(40, back.Height);
        // after a 90 CW turn the bands (source x = 0..39) become rows 0..39 top to bottom
        Assert.True(IsNear(back.GetPixel(10, 5), new SKColor(255, 0, 0)), back.GetPixel(10, 5).ToString());
        Assert.True(IsNear(back.GetPixel(10, 15), new SKColor(0, 255, 0)), back.GetPixel(10, 15).ToString());
        Assert.True(IsNear(back.GetPixel(10, 25), new SKColor(0, 0, 255)), back.GetPixel(10, 25).ToString());
        Assert.True(IsNear(back.GetPixel(10, 35), SKColors.Yellow), back.GetPixel(10, 35).ToString());
    }

    private static bool IsNear(SKColor a, SKColor b) =>
        Math.Abs(a.Red - b.Red) <= 40 && Math.Abs(a.Green - b.Green) <= 40 && Math.Abs(a.Blue - b.Blue) <= 40;

    [Fact]
    public void Sniff_Detects_Formats()
    {
        using var src = ImageTestKit.Solid(4, 4, SKColors.Red);
        Assert.Equal("PNG", ImageFile.Sniff(ImageTestKit.Encode(src, ImageFormat.Png)));
        Assert.Equal("JPEG", ImageFile.Sniff(ImageTestKit.Encode(src, ImageFormat.Jpeg)));
        Assert.Equal("WebP", ImageFile.Sniff(ImageTestKit.Encode(src, ImageFormat.Webp)));
        Assert.Equal("", ImageFile.Sniff(new byte[] { 1, 2, 3 }));
    }

    [Fact]
    public void File_Type_Helpers()
    {
        Assert.True(ImageFile.IsSupported("C:\\pics\\a.PNG"));
        Assert.True(ImageFile.IsSupported("x.bmp"));
        Assert.True(ImageFile.IsSupported("x.webp"));
        Assert.False(ImageFile.IsSupported("x.step"));
        Assert.Equal(ImageFormat.Jpeg, ImageFile.FormatFromPath("a.JPEG"));
        Assert.Equal(ImageFormat.Webp, ImageFile.FormatFromPath("a.webp"));
        Assert.Null(ImageFile.FormatFromPath("a.bmp"));
        Assert.Equal(".jpg", ImageFile.Extension(ImageFormat.Jpeg));
    }

    /// <summary>Inserts an APP1 EXIF segment with the given orientation right after the JPEG SOI marker.</summary>
    private static byte[] InsertExifOrientation(byte[] jpeg, ushort orientation)
    {
        var tiff = new byte[]
        {
            (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
            0x01, 0x00,
            0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, (byte)orientation, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
        };
        var payload = new byte[6 + tiff.Length];
        payload[0] = (byte)'E';
        payload[1] = (byte)'x';
        payload[2] = (byte)'i';
        payload[3] = (byte)'f';
        Array.Copy(tiff, 0, payload, 6, tiff.Length);
        var length = payload.Length + 2;
        var app1 = new byte[4 + payload.Length];
        app1[0] = 0xFF;
        app1[1] = 0xE1;
        app1[2] = (byte)(length >> 8);
        app1[3] = (byte)(length & 0xFF);
        Array.Copy(payload, 0, app1, 4, payload.Length);
        var result = new byte[2 + app1.Length + jpeg.Length - 2];
        result[0] = jpeg[0];
        result[1] = jpeg[1];
        Array.Copy(app1, 0, result, 2, app1.Length);
        Array.Copy(jpeg, 2, result, 2 + app1.Length, jpeg.Length - 2);
        return result;
    }
}
