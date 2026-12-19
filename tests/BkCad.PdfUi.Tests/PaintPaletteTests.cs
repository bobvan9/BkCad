using BkCad.App.Paint;
using SkiaSharp;

namespace BkCad.PdfUi.Tests;

public sealed class PaintPaletteTests
{
    [Fact]
    public void PicPaletteIsOpaqueAndDefaultsToRed()
    {
        var expected = new (string Name, SKColor Color)[]
        {
            ("Black", new SKColor(0x00, 0x00, 0x00)),
            ("White", new SKColor(0xFF, 0xFF, 0xFF)),
            ("Gray", new SKColor(0x80, 0x80, 0x80)),
            ("Red", new SKColor(0xE5, 0x39, 0x35)),
            ("Orange", new SKColor(0xFB, 0x8C, 0x00)),
            ("Yellow", new SKColor(0xFD, 0xD8, 0x35)),
            ("Green", new SKColor(0x43, 0xA0, 0x47)),
            ("Cyan", new SKColor(0x00, 0xAC, 0xC1)),
            ("Blue", new SKColor(0x1E, 0x88, 0xE5)),
            ("Purple", new SKColor(0x8E, 0x24, 0xAA)),
            ("Pink", new SKColor(0xD8, 0x1B, 0x60)),
            ("Brown", new SKColor(0x6D, 0x4C, 0x41)),
        };

        Assert.Equal(expected.Length, PaintWorkspace.Palette.Length);
        Assert.Equal(expected.Length, PaintWorkspace.PaletteNames.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Name, PaintWorkspace.PaletteNames[i]);
            Assert.Equal(expected[i].Color, PaintWorkspace.Palette[i]);
            Assert.Equal((byte)255, PaintWorkspace.Palette[i].Alpha);
        }
        Assert.Equal(expected[3].Color, PaintWorkspace.DefaultColor);
        Assert.Equal(255, PaintWorkspace.DefaultColor.Alpha);
    }
}
