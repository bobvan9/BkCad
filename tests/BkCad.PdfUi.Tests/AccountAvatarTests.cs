// A title-bar avatar has to keep its pixels after the download stream is gone: GDI+
// holds on to the source stream under JPEG data, and decoding straight from a
// MemoryStream that was then disposed left an image that could not be painted or
// saved ("A generic error occurred in GDI+"), so the disc stayed blank for good.

using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using BkCad.App.Account;

namespace BkCad.PdfUi.Tests;

public sealed class AccountAvatarTests
{
    [Fact]
    public void DecodedAvatarStillSavesAfterTheSourceStreamIsGone()
    {
        var image = AccountAvatar.Decode(Jpeg(64, 48));

        Assert.NotNull(image);
        Assert.IsType<Bitmap>(image);
        Assert.InRange(image!.Width, 1, 128);
        Assert.InRange(image.Height, 1, 128);

        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        Assert.True(png.Length > 0);
    }

    [Fact]
    public void UndecodableBytesAreRejected()
    {
        Assert.Null(AccountAvatar.Decode([1, 2, 3, 4]));
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap)) graphics.Clear(Color.CornflowerBlue);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Jpeg);
        return stream.ToArray();
    }
}
