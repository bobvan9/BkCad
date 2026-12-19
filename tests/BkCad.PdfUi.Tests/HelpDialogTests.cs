using System.Reflection;
using System.Windows.Input;
using System.Windows.Threading;
using BkCad.App.Chrome;
using WinForms = System.Windows.Forms;

namespace BkCad.PdfUi.Tests;

public sealed class HelpDialogTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void ShortcutsDialogScrollsItsFullContentAndKeepsTheCloseButtonClear()
    {
        UiHost.Run(() =>
        {
            using var dialog = (WinForms.Form)Activator.CreateInstance(typeof(ShortcutsDialog), nonPublic: true)!;
            dialog.StartPosition = WinForms.FormStartPosition.Manual;
            dialog.Location = new System.Drawing.Point(40, 40);
            dialog.Show();
            PumpIdle();
            try
            {
                var body = (WinForms.TableLayoutPanel)typeof(ShellDialog).GetField("Body", AnyInstance)!.GetValue(dialog)!;
                var scroll = body.Controls.OfType<WinForms.Panel>().Single(p => p.AutoScroll);
                var inner = scroll.Controls[0];
                var maxScroll = Field<double>(scroll, "_maxScroll");
                var vbar = typeof(WinForms.Panel).GetField("_vbar", AnyInstance)!.GetValue(scroll);

                Assert.True(inner.ActualHeight > scroll.ActualHeight,
                    $"content {inner.ActualHeight} should be taller than the viewport {scroll.ActualHeight}");
                Assert.True(maxScroll > 0.5, $"AutoScroll panel with docked content must scroll; max={maxScroll}");
                Assert.True(scroll.ClipToBounds, "AutoScroll content must be clipped to the viewport");
                Assert.NotNull(vbar);
                var bar = (WinForms.Control)vbar!;
                Assert.Equal(System.Windows.Visibility.Visible, bar.Visibility);
                Assert.InRange(bar.ActualWidth, 10, 14);

                var footer = (WinForms.FlowLayoutPanel)typeof(ShellDialog).GetField("_footer", AnyInstance)!.GetValue(dialog)!;
                var close = footer.Controls.OfType<WinForms.Button>().Single();
                var closeTop = close.TranslatePoint(new System.Windows.Point(0, 0), scroll).Y;
                Assert.True(closeTop >= scroll.ActualHeight - 0.5,
                    $"Close button top {closeTop} must sit below the scrolling viewport {scroll.ActualHeight}");

                var innerTop = inner.TranslatePoint(new System.Windows.Point(0, 0), scroll).Y;
                Assert.InRange(innerTop, 0, 1);
                scroll.ScrollTo((int)Math.Round(maxScroll));
                PumpIdle();
                Assert.Equal(maxScroll, -scroll.AutoScrollPosition.Y, 1);
                var scrolledTop = inner.TranslatePoint(new System.Windows.Point(0, 0), scroll).Y;
                Assert.Equal(innerTop - maxScroll, scrolledTop, 1);
                var innerBottom = inner.TranslatePoint(new System.Windows.Point(0, inner.ActualHeight), scroll).Y;
                Assert.True(innerBottom <= scroll.ActualHeight + 1,
                    $"scrolled content bottom {innerBottom} should stay inside the viewport {scroll.ActualHeight}");

                scroll.ScrollTo(0);
                PumpIdle();
                var label = Descendants(inner).OfType<WinForms.Label>().First(l => l.ActualHeight > 0);
                var before = scroll.AutoScrollPosition.Y;
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                {
                    RoutedEvent = Mouse.MouseWheelEvent,
                };
                label.RaiseEvent(wheel);
                PumpIdle();
                Assert.True(wheel.Handled, "The scroll panel should handle the wheel event it consumes");
                Assert.True(scroll.AutoScrollPosition.Y < before,
                    "Wheel over a label should scroll the surrounding AutoScroll panel");
            }
            finally
            {
                dialog.Close();
            }
        }, TimeSpan.FromSeconds(30));
    }

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, AnyInstance)!.GetValue(target)!;

    private static IEnumerable<WinForms.Control> Descendants(WinForms.Control root)
    {
        foreach (WinForms.Control child in root.Controls)
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
