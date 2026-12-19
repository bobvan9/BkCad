using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BkCad.App.Paint;
using BkCad.App.ThreeD;
using SkiaSharp;
using Point = System.Windows.Point;

namespace BkCad.PdfUi.Tests;

public sealed class PaintNewDialogTests
{
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(30);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int WmChar = 0x0102;

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        while (node != null)
        {
            if (ReferenceEquals(node, ancestor)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private static void TypeText(IntPtr hwnd, string text)
    {
        foreach (var ch in text)
        {
            Assert.True(PostMessage(hwnd, WmChar, new IntPtr(ch), IntPtr.Zero));
        }
    }

    private static void ShowAtDefaultPosition(Form dialog)
    {
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = new System.Drawing.Point(40, 40);
        dialog.Show();
        PumpIdle();
    }

    [Fact]
    public void NewPictureDialogShowsEditableDefaultDimensions()
    {
        UiHost.Run(() =>
        {
            using var dialog = new PaintNewDialog();
            ShowAtDefaultPosition(dialog);
            try
            {
                var wBox = Field<TextBox>(dialog, "_wBox");
                var hBox = Field<TextBox>(dialog, "_hBox");
                var wEdit = Field<System.Windows.Controls.TextBox>(wBox, "_edit");
                var hEdit = Field<System.Windows.Controls.TextBox>(hBox, "_edit");

                Assert.Equal("1024", wBox.Text);
                Assert.Equal("768", hBox.Text);
                Assert.True(wBox.Visible && hBox.Visible);
                Assert.True(wBox.Height > 0 && hBox.Height > 0, $"input heights: {wBox.Height} x {hBox.Height}");
                Assert.True(wEdit.IsKeyboardFocused);
                Assert.Same(wEdit, Keyboard.FocusedElement);

                var surface = (UIElement)dialog.Content;
                var wHit = VisualTreeHelper.HitTest(surface,
                    wBox.TranslatePoint(new Point(wBox.ActualWidth / 2, wBox.ActualHeight / 2), surface));
                Assert.True(IsDescendantOf(wHit?.VisualHit, wEdit));
                var hHit = VisualTreeHelper.HitTest(surface,
                    hBox.TranslatePoint(new Point(hBox.ActualWidth / 2, hBox.ActualHeight / 2), surface));
                Assert.True(IsDescendantOf(hHit?.VisualHit, hEdit));

                var hwnd = new WindowInteropHelper(dialog).Handle;
                wEdit.SelectAll();
                TypeText(hwnd, "800");
                PumpIdle();
                Assert.Equal("800", wBox.Text);

                Assert.True(hBox.Focus());
                PumpIdle();
                Assert.True(hEdit.IsKeyboardFocused);
                hEdit.SelectAll();
                TypeText(hwnd, "600");
                PumpIdle();
                Assert.Equal("600", hBox.Text);

                var onAction = typeof(ThreeDFormDialog).GetMethod("OnAction", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.Equal(true, onAction.Invoke(dialog, new object[] { "ok" }));
                Assert.NotNull(dialog.Result);
                Assert.Equal(800, dialog.Result!.Value.Width);
                Assert.Equal(600, dialog.Result!.Value.Height);
                Assert.Equal(SKColors.White, dialog.Result!.Value.Background);
            }
            finally
            {
                dialog.Close();
            }
        }, UiTimeout);
    }

    [Fact]
    public void NewPictureDialogInputsShowTheirTopAndBottomBorders()
    {
        UiHost.Run(() =>
        {
            using var dialog = new PaintNewDialog();
            ShowAtDefaultPosition(dialog);
            try
            {
                var surface = (FrameworkElement)dialog.Content;
                var w = (int)Math.Ceiling(surface.ActualWidth);
                var h = (int)Math.Ceiling(surface.ActualHeight);
                var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(surface);
                var px = new byte[w * h * 4];
                bmp.CopyPixels(px, w * 4, 0);
                (byte R, byte G, byte B) At(int x, int y)
                {
                    var i = (y * w + x) * 4;
                    return (px[i + 2], px[i + 1], px[i]);
                }
                var headH = (float)typeof(ThreeDFormDialog)
                    .GetField("_headH", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
                foreach (var name in new[] { "_wRect", "_hRect" })
                {
                    var rect = Field<System.Drawing.RectangleF>(dialog, name);
                    var x = 16 + (int)(rect.Right - 12);
                    var top = (int)(headH + 14 + rect.Y);
                    var fill = At(x, top + 14);
                    Assert.NotEqual(fill, At(x, top));
                    Assert.NotEqual(fill, At(x, top + 27));
                }
            }
            finally
            {
                dialog.Close();
            }
        }, UiTimeout);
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
