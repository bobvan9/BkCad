using BkCad.App.Pdf;

namespace BkCad.PdfUi.Tests;

public sealed class PdfDimensionUserTests
{
    [Fact]
    public void ResolveDimensionLogUser_UsesSignedInErpAccount()
    {
        Assert.Equal("alice", PdfWorkspace.ResolveDimensionLogUser(" alice ", "WIN-USER"));
    }

    [Fact]
    public void ResolveDimensionLogUser_FallsBackToWindowsAccount()
    {
        Assert.Equal("WIN-USER", PdfWorkspace.ResolveDimensionLogUser("  ", " WIN-USER "));
        Assert.Equal("", PdfWorkspace.ResolveDimensionLogUser(null, null));
    }

    [Fact]
    public void ResolveDimensionLogUser_LimitsLength()
    {
        Assert.Equal(128, PdfWorkspace.ResolveDimensionLogUser(new string('a', 200), "").Length);
    }
}
