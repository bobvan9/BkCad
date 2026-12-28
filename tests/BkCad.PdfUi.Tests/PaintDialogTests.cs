using System.Reflection;
using System.Windows.Threading;
using BkCad.App.Chrome;
using BkCad.App.Paint;

namespace BkCad.PdfUi.Tests;

public sealed class PaintDialogTests
{
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(30);

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void ShowAtDefaultPosition(Form dialog)
    {
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = new System.Drawing.Point(40, 40);
        dialog.Show();
        PumpIdle();
    }

    [Fact]
    public void SharedFormDialogInputsArePlacedAtReadableHeight()
    {
        UiHost.Run(() =>
        {
            using var resize = new PaintResizeDialog(1280, 720);
            ShowAtDefaultPosition(resize);
            try
            {
                var wBox = Field<TextBox>(resize, "_wBox");
                var hBox = Field<TextBox>(resize, "_hBox");
                Assert.Equal("1280", wBox.Text);
                Assert.Equal("720", hBox.Text);
                Assert.True(wBox.Height > 0 && hBox.Height > 0);
                Assert.True(Field<System.Windows.Controls.TextBox>(wBox, "_edit").IsKeyboardFocused);
            }
            finally
            {
                resize.Close();
            }

            using var text = new PaintTextDialog(32);
            ShowAtDefaultPosition(text);
            try
            {
                var body = Field<TextBox>(text, "_text");
                var size = Field<TextBox>(text, "_size");
                Assert.Equal("32", size.Text);
                Assert.Equal(82, body.Height);
                Assert.True(size.Height > 0);
            }
            finally
            {
                text.Close();
            }
        }, UiTimeout);
    }
}
