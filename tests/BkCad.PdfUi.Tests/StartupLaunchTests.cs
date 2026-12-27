using BkCad.App;

namespace BkCad.PdfUi.Tests;

public sealed class StartupLaunchTests
{
    [Theory]
    [InlineData("document.pdf", "OpenPdf")]
    [InlineData("dimension.bk2d", "OpenDimension")]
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
    [InlineData("image.png", "OpenPaint")]
    [InlineData("image.jpg", "OpenPaint")]
    [InlineData("image.jpeg", "OpenPaint")]
    [InlineData("image.bmp", "OpenPaint")]
    [InlineData("image.gif", "OpenPaint")]
    [InlineData("image.webp", "OpenPaint")]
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
    [InlineData("image.svg")]
    [InlineData("sheet.xlsx")]
    [InlineData("notes.txt")]
    public void UnsupportedExtensionsFallBackToTheLauncher(string name)
    {
        Assert.Null(Program.ResolveStartup([Path.Combine(@"C:\Work", name)]));
    }

    [Theory]
    [InlineData(1920, 1080, 1440, 945)]
    [InlineData(2560, 1440, 1920, 1260)]
    [InlineData(1680, 1050, 1260, 919)]
    public void StartupWindowUsesScreenWidthAndHeightProportions(int sw, int sh, int w, int h)
    {
        var (size, maximized) = MainForm.InitialWindowFor(new Rectangle(0, 0, sw, sh), new Size(900, 600));
        Assert.False(maximized);
        Assert.Equal(new Size(w, h), size);
    }

    [Theory]
    [InlineData(1024, 768, 900, 672)]
    [InlineData(1200, 650, 900, 600)]
    [InlineData(1366, 680, 1024, 600)]
    public void StartupWindowClampsToTheMinimumSizeInsteadOfMaximizing(int sw, int sh, int w, int h)
    {
        var (size, maximized) = MainForm.InitialWindowFor(new Rectangle(0, 0, sw, sh), new Size(900, 600));
        Assert.False(maximized);
        Assert.Equal(new Size(w, h), size);
    }

    [Fact]
    public void StartupWindowMaximizesWhenTheScreenCannotFitTheMinimumSize()
    {
        var (size, maximized) = MainForm.InitialWindowFor(new Rectangle(0, 0, 800, 720), new Size(900, 600));
        Assert.True(maximized);
        Assert.Equal(Size.Empty, size);
    }

    [Fact]
    public void MissingOrOptionOnlyArgumentsFallBackToTheLauncher()
    {
        Assert.Null(Program.ResolveStartup([]));
        Assert.Null(Program.ResolveStartup(["--unknown"]));
    }
}
