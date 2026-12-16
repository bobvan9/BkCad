using BkCad.App;

namespace BkCad.PdfUi.Tests;

public sealed class StartupLaunchTests
{
    [Theory]
    [InlineData("document.pdf", "OpenPdf")]
    [InlineData("drawing.dwg", "Open2D")]
    [InlineData("drawing.dxf", "Open2D")]
    [InlineData("drawing.cad", "Open2D")]
    [InlineData("model.step", "Open3D")]
    [InlineData("model.stp", "Open3D")]
    [InlineData("model.igs", "Open3D")]
    [InlineData("model.iges", "Open3D")]
    [InlineData("part.sldprt", "Open3D")]
    [InlineData("part.x_t", "Open3D")]
    [InlineData("part.stl", "Open3D")]
    [InlineData("part.bk3d", "Open3D")]
    public void ResolvesAssociatedFileExtensions(string name, string expected)
    {
        var path = Path.Combine(@"C:\Design Files", name);
        var choice = Program.ResolveStartup([path]);
        Assert.NotNull(choice);
        Assert.Equal(expected, choice.Kind.ToString());
        Assert.Equal(path, choice.Path);
    }

    [Fact]
    public void ExtensionMatchingIgnoresCaseAndSurroundingQuotes()
    {
        const string path = @"C:\Work\Drawing.DWG";
        var choice = Program.ResolveStartup([$"\"{path}\""]);
        Assert.NotNull(choice);
        Assert.Equal(StartupKind.Open2D, choice.Kind);
        Assert.Equal(path, choice.Path);
    }

    [Fact]
    public void ResolvesPartJsonAs3D()
    {
        var path = Path.Combine(@"C:\Design Files", "model.json");
        var choice = Program.ResolveStartup([path]);
        Assert.NotNull(choice);
        Assert.Equal(StartupKind.Open3D, choice.Kind);
        Assert.Equal(path, choice.Path);
    }

    [Theory]
    [InlineData("image.png")]
    [InlineData("image.bmp")]
    [InlineData("sheet.xlsx")]
    [InlineData("notes.txt")]
    public void UnsupportedExtensionsFallBackToTheLauncher(string name)
    {
        Assert.Null(Program.ResolveStartup([Path.Combine(@"C:\Work", name)]));
    }

    [Fact]
    public void MissingOrOptionOnlyArgumentsFallBackToTheLauncher()
    {
        Assert.Null(Program.ResolveStartup([]));
        Assert.Null(Program.ResolveStartup(["--unknown"]));
    }
}
