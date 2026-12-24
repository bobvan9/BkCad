using System.Text;
using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailWorkspaceImageTests
{
    [Theory]
    [InlineData("logo.png", "image/png", "logo.png")]
    [InlineData("hero.PNG", "image/jpeg", "hero.PNG")]
    [InlineData("hero", "image/png", "hero.png")]
    [InlineData("hero", "image/jpeg", "hero.jpg")]
    [InlineData("hero", "image/svg+xml", "hero.svg")]
    [InlineData("hero", "image/webp", "hero.webp")]
    [InlineData("hero", "application/octet-stream", "hero")]
    [InlineData("", "image/gif", "image.gif")]
    [InlineData(null, "image/bmp", "image.bmp")]
    public void EnsureImageExtensionNamesTheSavedFile(string? name, string type, string expected)
        => Assert.Equal(expected, MailWorkspace.EnsureImageExtension(name, type));

    [Fact]
    public void ImageMediaTypeKeepsAnImageTypeTheServerDeclared()
        => Assert.Equal("image/webp", MailWorkspace.ImageMediaType("image/webp", new byte[] { 1, 2, 3 }));

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 }, "image/png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, "image/gif")]
    [InlineData(new byte[] { 0x42, 0x4D, 0x00, 0x00 }, "image/bmp")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, "image/webp")]
    public void ImageMediaTypeSniffsAByteStreamTheServerDidNotLabel(byte[] bytes, string expected)
        => Assert.Equal(expected, MailWorkspace.ImageMediaType("application/octet-stream", bytes));

    [Fact]
    public void ImageMediaTypeSniffsAvifAndSvg()
    {
        var avif = Encoding.ASCII.GetBytes("\0\0\0\u001Cftypavif\0\0\0\0");
        Assert.Equal("image/avif", MailWorkspace.ImageMediaType(null, avif));
        var svg = Encoding.UTF8.GetBytes("\uFEFF <?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");
        Assert.Equal("image/svg+xml", MailWorkspace.ImageMediaType(null, svg));
    }

    [Fact]
    public void ImageMediaTypeLeavesANonImageResponseAlone()
        => Assert.Equal("text/html", MailWorkspace.ImageMediaType("text/html", Encoding.UTF8.GetBytes("<html></html>")));
}
