using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using BkCad.App.Chrome;

namespace BkCad.Mail.Tests;

public sealed class TrayBadgeTests
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [Fact]
    public void LabelCapsAt99Plus()
    {
        Assert.Equal("", TrayBadgeIcon.FormatLabel(0));
        Assert.Equal("", TrayBadgeIcon.FormatLabel(-4));
        Assert.Equal("1", TrayBadgeIcon.FormatLabel(1));
        Assert.Equal("42", TrayBadgeIcon.FormatLabel(42));
        Assert.Equal("99", TrayBadgeIcon.FormatLabel(99));
        Assert.Equal("99+", TrayBadgeIcon.FormatLabel(100));
        Assert.Equal("99+", TrayBadgeIcon.FormatLabel(4321));
    }

    [Fact]
    public void BadgeDrawsOrangePillWithWhiteDigitsOverGreenClover()
    {
        using var baseIcon = new Icon(AppIcon.Small!, 32, 32);
        using var plain = TrayBadgeIcon.Render(baseIcon, 32, 0);
        using var badged = TrayBadgeIcon.Render(baseIcon, 32, 5);
        Assert.Equal(32, badged.Width);
        Assert.Equal(32, badged.Height);
        Assert.Equal(PixelFormat.Format32bppArgb, badged.PixelFormat);

        var plainOrange = Count(plain, IsOrange);
        var plainWhite = Count(plain, IsWhite);
        var plainGreen = Count(plain, IsGreen);
        Assert.Equal(0, plainOrange);
        Assert.Equal(0, plainWhite);
        Assert.True(plainGreen > 100);

        var transparent = 0;
        var orange = 0;
        var white = 0;
        var green = 0;
        var orangeOutsideBottomRight = 0;
        for (var y = 0; y < badged.Height; y++)
        {
            for (var x = 0; x < badged.Width; x++)
            {
                var p = badged.GetPixel(x, y);
                if (p.A == 0) transparent++;
                if (IsOrange(p))
                {
                    orange++;
                    if (x < badged.Width / 3 || y < badged.Height / 3) orangeOutsideBottomRight++;
                }
                if (IsWhite(p)) white++;
                if (IsGreen(p)) green++;
            }
        }
        Assert.True(transparent > 0);
        Assert.True(orange > 30);
        Assert.True(white > 15);
        Assert.True(green > 50);
        Assert.Equal(0, orangeOutsideBottomRight);

        using var at99 = TrayBadgeIcon.Render(baseIcon, 32, 99);
        using var at100 = TrayBadgeIcon.Render(baseIcon, 32, 100);
        using var at150 = TrayBadgeIcon.Render(baseIcon, 32, 150);
        using var at3 = TrayBadgeIcon.Render(baseIcon, 32, 3);
        Assert.True(Differs(badged, at3));
        Assert.True(Differs(at99, at100));
        Assert.False(Differs(at100, at150));

        // The smallest tray size still draws a badge without throwing.
        using var small = TrayBadgeIcon.Render(baseIcon, 16, 12);
        Assert.Equal(16, small.Width);
        Assert.True(Count(small, p => IsOrange(p) || IsWhite(p)) > 5);
    }

    [Fact]
    public void HandlePreservesTransparencyAndBadgeColors()
    {
        using var baseIcon = new Icon(AppIcon.Small!, 32, 32);
        var hIcon = TrayBadgeIcon.CreateHandle(baseIcon, 32, 12);
        Assert.NotEqual(IntPtr.Zero, hIcon);
        try
        {
            using var icon = Icon.FromHandle(hIcon);
            Assert.Equal(32, icon.Width);
            Assert.Equal(32, icon.Height);
            using var bitmap = icon.ToBitmap();
            Assert.True(Count(bitmap, p => p.A == 0) > 0);
            Assert.True(Count(bitmap, IsOrange) > 20);
            Assert.True(Count(bitmap, IsWhite) > 10);
            Assert.True(Count(bitmap, IsGreen) > 30);
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static int Count(Bitmap bitmap, Func<Color, bool> predicate)
    {
        var count = 0;
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
                if (predicate(bitmap.GetPixel(x, y))) count++;
        return count;
    }

    private static bool Differs(Bitmap a, Bitmap b)
    {
        for (var y = 0; y < a.Height; y++)
            for (var x = 0; x < a.Width; x++)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) return true;
        return false;
    }

    private static bool IsOrange(Color p) =>
        p.A > 128 && p.R >= 225 && p.G is >= 70 and <= 190 && p.B <= 85;

    private static bool IsWhite(Color p) =>
        p.A >= 220 && p.R >= 225 && p.G >= 225 && p.B >= 225;

    private static bool IsGreen(Color p) =>
        p.A > 128 && p.G >= p.R + 25 && p.G >= p.B + 20;
}
