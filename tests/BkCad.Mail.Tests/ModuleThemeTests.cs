using BkCad.App.Chrome;

namespace BkCad.Mail.Tests;

public sealed class ModuleThemeTests
{
    private static double Lin(int v)
    {
        var s = v / 255.0;
        return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static double Lum(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);

    private static double Contrast(Color a, Color b)
    {
        var la = Lum(a);
        var lb = Lum(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static int MaxDelta(Color a, Color b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    private static IEnumerable<ModuleKind> Kinds() => Enumerable.Range(0, ModuleTheme.Count).Cast<ModuleKind>();

    [Fact]
    public void EachModuleHasItsOwnReadablePastelPairInBothThemes()
    {
        Assert.Equal(ModuleTheme.Count, Kinds().Distinct().Count());
        foreach (var dark in new[] { false, true })
        {
            var softs = new List<Color>();
            var inks = new List<Color>();
            foreach (var kind in Kinds())
            {
                var soft = ModuleTheme.Soft(kind, dark);
                var ink = ModuleTheme.Ink(kind, dark);
                softs.Add(soft);
                inks.Add(ink);
                Assert.True(Contrast(soft, ink) >= 4.5,
                    $"{kind} {(dark ? "dark" : "light")} ink on soft contrast {Contrast(soft, ink):0.00}");
                if (dark)
                {
                    Assert.True(Math.Max(soft.R, Math.Max(soft.G, soft.B)) <= 0x60,
                        $"{kind} dark soft should stay muted: {soft}");
                    Assert.True(Lum(ink) > Lum(soft), $"{kind} dark ink should be lighter than soft");
                }
                else
                {
                    Assert.True(Math.Min(soft.R, Math.Min(soft.G, soft.B)) >= 0xC0,
                        $"{kind} light soft should be a pale pastel: {soft}");
                    Assert.True(Lum(ink) < Lum(soft), $"{kind} light ink should be darker than soft");
                }
            }
            Assert.Equal(ModuleTheme.Count, softs.Select(c => c.ToArgb()).Distinct().Count());
            Assert.Equal(ModuleTheme.Count, inks.Select(c => c.ToArgb()).Distinct().Count());
        }
    }

    [Fact]
    public void SurfaceWashIsSubtleYetDistinctPerModule()
    {
        var lightBase = Color.FromArgb(247, 248, 250);
        var darkBase = Color.FromArgb(31, 34, 38);
        foreach (var chrome in new[] { false, true })
        {
            var light = Kinds().Select(k => ModuleTheme.Surface(lightBase, k, false, chrome)).ToList();
            var dark = Kinds().Select(k => ModuleTheme.Surface(darkBase, k, true, chrome)).ToList();
            foreach (var c in light)
                Assert.InRange(MaxDelta(lightBase, c), 1, 24);
            foreach (var c in dark)
                Assert.InRange(MaxDelta(darkBase, c), 1, 14);
            Assert.Equal(ModuleTheme.Count, light.Select(c => c.ToArgb()).Distinct().Count());
            Assert.Equal(ModuleTheme.Count, dark.Select(c => c.ToArgb()).Distinct().Count());
        }
    }

    [Fact]
    public void TintedPalettesAreCachedCopiesAndNeverTouchTheSharedThemes()
    {
        var lightBgApp = UiTheme.Light.BgApp;
        var lightBgChrome = UiTheme.Light.BgChrome;
        var lightFg = UiTheme.Light.Fg;
        var lightAccent = UiTheme.Light.Accent;

        var pdf = ModuleTheme.Ui(ModuleKind.Pdf, UiTheme.Light);
        Assert.NotSame(UiTheme.Light, pdf);
        Assert.Equal(ModuleTheme.Surface(lightBgApp, ModuleKind.Pdf, false), pdf.BgApp);
        Assert.Equal(ModuleTheme.Surface(lightBgChrome, ModuleKind.Pdf, false, chrome: true), pdf.BgChrome);
        Assert.Equal(lightFg, pdf.Fg);
        Assert.Equal(lightAccent, pdf.Accent);
        Assert.False(pdf.IsDark);

        // The shared palettes must remain untouched.
        Assert.Equal(lightBgApp, UiTheme.Light.BgApp);
        Assert.Equal(lightBgChrome, UiTheme.Light.BgChrome);

        var darkPdf = ModuleTheme.Ui(ModuleKind.Pdf, UiTheme.DarkTheme);
        Assert.True(darkPdf.IsDark);
        Assert.Equal(ModuleTheme.Surface(UiTheme.DarkTheme.BgApp, ModuleKind.Pdf, true), darkPdf.BgApp);
        Assert.Equal(ModuleTheme.Surface(UiTheme.DarkTheme.BgChrome, ModuleKind.Pdf, true, chrome: true), darkPdf.BgChrome);
        Assert.NotSame(UiTheme.DarkTheme, darkPdf);

        Assert.Same(pdf, ModuleTheme.Ui(ModuleKind.Pdf, UiTheme.Light));
        Assert.NotEqual(pdf.BgApp, ModuleTheme.Ui(ModuleKind.Erp, UiTheme.Light).BgApp);
        Assert.NotEqual(pdf.BgChrome, ModuleTheme.Ui(ModuleKind.Erp, UiTheme.Light).BgChrome);

        // The active-theme overload resolves to the same cached copy as passing the active palette.
        Assert.Same(ModuleTheme.Ui(ModuleKind.Mail, ThemeManager.Active), ModuleTheme.Ui(ModuleKind.Mail));
    }

    [Fact]
    public void MixInterpolatesBetweenItsEndpoints()
    {
        var a = Color.FromArgb(10, 20, 30);
        var b = Color.FromArgb(110, 220, 130);
        Assert.Equal(a.ToArgb(), ModuleTheme.Mix(a, b, 0f).ToArgb());
        Assert.Equal(b.ToArgb(), ModuleTheme.Mix(a, b, 1f).ToArgb());
        Assert.Equal(Color.FromArgb(60, 120, 80).ToArgb(), ModuleTheme.Mix(a, b, 0.5f).ToArgb());
        Assert.Equal(b.ToArgb(), ModuleTheme.Mix(a, b, 2f).ToArgb());
    }
}
