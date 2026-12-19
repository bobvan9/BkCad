using BkCad.App.Chrome;

namespace BkCad.Mail.Tests;

public sealed class WindowColorsTests
{
    private static double Contrast(Color a, Color b)
    {
        static double Lin(int v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        static double Lum(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        var la = Lum(a);
        var lb = Lum(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    [Fact]
    public void PaletteHasDistinctAccentsReadableWithTheLabelText()
    {
        var colors = Enumerable.Range(0, WindowColors.Count).Select(WindowColors.At).ToList();
        Assert.True(WindowColors.Count >= 8);
        Assert.Equal(WindowColors.Count, colors.Select(c => c.ToArgb()).Distinct().Count());
        Assert.All(colors, c => Assert.True(Contrast(c, WindowColors.LabelText) >= 4.5));
    }

    [Fact]
    public void PaletteIndexesCycleInBothDirections()
    {
        Assert.Equal(WindowColors.At(0), WindowColors.At(WindowColors.Count));
        Assert.Equal(WindowColors.At(0), WindowColors.At(WindowColors.Count * 3));
        Assert.Equal(WindowColors.At(WindowColors.Count - 1), WindowColors.At(-1));
        Assert.Equal(WindowColors.At(1), WindowColors.At(-(WindowColors.Count - 1)));
    }
}
