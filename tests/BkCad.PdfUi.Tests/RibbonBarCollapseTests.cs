using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BkCad.App.Chrome;

namespace BkCad.PdfUi.Tests;

public sealed class RibbonBarCollapseTests
{
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(30);
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private sealed record RegionInfo(string Tag, RectangleF Rect, TipSpec? Tip);

    private static List<RegionInfo> Regions(RibbonBar ribbon)
    {
        var raw = (IEnumerable)typeof(RibbonBar).GetField("_regions", AnyInstance)!.GetValue(ribbon)!;
        var list = new List<RegionInfo>();
        foreach (var r in raw)
        {
            var t = r!.GetType();
            list.Add(new RegionInfo(
                (string)t.GetField("Tag", AnyInstance)!.GetValue(r)!,
                (RectangleF)t.GetField("Rect", AnyInstance)!.GetValue(r)!,
                (TipSpec?)t.GetField("Tip", AnyInstance)!.GetValue(r)));
        }
        return list;
    }

    private static void Click(RibbonBar ribbon, string tag)
    {
        var raw = (IEnumerable)typeof(RibbonBar).GetField("_regions", AnyInstance)!.GetValue(ribbon)!;
        foreach (var r in raw)
        {
            var t = r!.GetType();
            if ((string)t.GetField("Tag", AnyInstance)!.GetValue(r)! != tag) continue;
            var click = (Action?)t.GetField("Click", AnyInstance)!.GetValue(r);
            Assert.NotNull(click);
            click!.Invoke();
            return;
        }
        Assert.Fail($"No region tagged '{tag}'");
    }

    private static void Paint(RibbonBar ribbon, int width)
    {
        var height = (int)Math.Ceiling(ribbon.HeightCss);
        ribbon.SetBounds(0, 0, width, height);
        ribbon.Measure(new System.Windows.Size(width, height));
        ribbon.Arrange(new Rect(0, 0, width, height));
        ribbon.UpdateLayout();
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(ribbon);
    }

    private static RibbonBarTab HomeTab(int panels)
    {
        var tab = new RibbonBarTab { Id = "home", Label = "Home" };
        for (var i = 0; i < panels; i++)
        {
            var panel = new RibbonBarPanel { Title = "Panel " + i };
            panel.Items.Add(new RibbonBarItem
            {
                Id = "cmd" + i,
                Label = "Command " + i,
                Icon = "maximize",
                Click = () => { },
            });
            tab.Panels.Add(panel);
        }
        return tab;
    }

    [Fact]
    public void SingleTabRibbonCollapseArrowSitsOnTheToolbarAndTogglesBody()
    {
        UiHost.Run(() =>
        {
            using var ribbon = new RibbonBar();
            var changes = 0;
            ribbon.HeightChanged += () => changes++;
            ribbon.SetTabs(new List<RibbonBarTab> { HomeTab(12) });

            Assert.Equal(94f, ribbon.HeightCss);
            Assert.False(ribbon.Collapsed);

            const int width = 500;
            Paint(ribbon, width);
            PumpIdle();

            var regions = Regions(ribbon);
            var collapse = regions.Single(r => r.Tag == "collapse");
            Assert.True(collapse.Rect.Y < 94);
            Assert.Equal(width - 6, collapse.Rect.Right);
            Assert.Equal("Minimize the ribbon", collapse.Tip?.Title);

            var scroll = regions.Single(r => r.Tag == "scroll:1");
            Assert.True(scroll.Rect.Right <= width - 30, $"scroll arrow overlaps collapse gutter: {scroll.Rect.Right}");

            Click(ribbon, "collapse");
            Assert.True(ribbon.Collapsed);
            Assert.Equal(30f, ribbon.HeightCss);
            Assert.Equal(1, changes);

            Paint(ribbon, width);
            PumpIdle();
            regions = Regions(ribbon);
            var expand = regions.Single(r => r.Tag == "collapse");
            Assert.Equal("Expand the ribbon", expand.Tip?.Title);
            Assert.True(expand.Rect.Bottom <= 30);
            Assert.Contains(regions, r => r.Tag == "collapse-bar");

            Click(ribbon, "collapse");
            Assert.False(ribbon.Collapsed);
            Assert.Equal(94f, ribbon.HeightCss);
            Assert.Equal(2, changes);
        }, UiTimeout);
    }
}
