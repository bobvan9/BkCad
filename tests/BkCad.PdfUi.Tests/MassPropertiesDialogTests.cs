using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BkCad.App.Chrome;
using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using Point = System.Drawing.Point;

namespace BkCad.PdfUi.Tests;

public sealed class MassPropertiesDialogTests
{
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(30);

    private static MassProperties SampleMass()
    {
        return new MassProperties
        {
            Solid = true,
            Volume = 1_000_000,
            Area = 60_000,
            Center = new Vec3(10, 20, 30),
            Inertia = new double[] { 1, 0, 0, 0, 2, 0, 0, 0, 3 },
            Principal = new PrincipalProps { Moments = new Vec3(1, 2, 3) },
        };
    }

    private static string Row(MassPropertiesDialog dialog, string key) =>
        dialog.Rows.First(r => r.Key == key).Value;

    [Fact]
    public void DensityInputConvertsGramsPerCubicCentimetreToModelUnits()
    {
        UiHost.Run(() =>
        {
            Assert.Equal(1250, MassPropertiesDialog.DensityFromInput("1.25"));
            Assert.Equal(2700, MassPropertiesDialog.DensityFromInput(" 2.7 "));
            Assert.Equal(0, MassPropertiesDialog.DensityFromInput(""));
            Assert.Equal(-1000, MassPropertiesDialog.DensityFromInput("-1"));
            Assert.True(double.IsNaN(MassPropertiesDialog.DensityFromInput("abc")));
            Assert.False(double.IsFinite(MassPropertiesDialog.DensityFromInput("1e308")));
        }, UiTimeout);
    }

    [Fact]
    public void ChoosingAPresetRecalculatesMassAndInertia()
    {
        UiHost.Run(() =>
        {
            var doc = new PartDocument { Name = "Block", Units = UnitSystem.MMGS, Decimals = 2 };
            var store = new DocStore(doc);
            using var dialog = new MassPropertiesDialog(doc, SampleMass(), store, () => { });

            Assert.Equal("", dialog.SelectKey());
            Assert.Equal(Loc.F("Not specified (using {0})", ThreeDText.Density(1000)), dialog.MaterialLabel);
            Assert.Equal("1000.00 g", Row(dialog, "Mass"));

            var copper = Materials.MATERIALS.First(m => m.Name == "Copper").Clone();
            dialog.ApplyMaterial(copper);

            Assert.Equal("Copper", dialog.SelectKey());
            Assert.Equal(ThreeDText.MaterialName("Copper") + " (8.9 g/cm³)", dialog.MaterialLabel);
            Assert.Equal("8900.00 g", Row(dialog, "Mass"));
            Assert.Equal(dialog.MaterialLabel, Row(dialog, "Material"));
            Assert.Contains(dialog.MaterialLabel, dialog.CopyText);
            Assert.Contains("8900.00 g", dialog.CopyText);
            Assert.Contains("Ixx 0.0089", dialog.CopyText);
            Assert.Null(store.Doc.Material);

            var aluminum = Materials.MATERIALS.First(m => m.Name == "Aluminum 6061").Clone();
            dialog.ApplyMaterial(aluminum);
            Assert.Equal("2700.00 g", Row(dialog, "Mass"));
            Assert.Equal("Aluminum 6061", dialog.SelectKey());
        }, UiTimeout);
    }

    [Fact]
    public void CustomDensitySelectsCustomMaterialAndRecalculatesMass()
    {
        UiHost.Run(() =>
        {
            var doc = new PartDocument { Name = "Block", Units = UnitSystem.MMGS, Decimals = 2 };
            var store = new DocStore(doc);
            using var dialog = new MassPropertiesDialog(doc, SampleMass(), store, () => { });

            var density = MassPropertiesDialog.DensityFromInput("1.25");
            dialog.ApplyMaterial(new MaterialRef { Name = Loc.T("Custom material"), Density = density });

            Assert.Equal(MassPropertiesDialog.CustomValue, dialog.SelectKey());
            Assert.Equal(Loc.T("Custom material") + " (1.25 g/cm³)", dialog.MaterialLabel);
            Assert.Equal("1250.00 g", Row(dialog, "Mass"));
            Assert.Contains(Loc.T("Custom material") + " (1.25 g/cm³)", dialog.CopyText);
        }, UiTimeout);
    }

    [Fact]
    public void ClosingCommitsTheChosenMaterialAsOneUndoableChange()
    {
        UiHost.Run(() =>
        {
            var doc = new PartDocument { Name = "Block", Units = UnitSystem.MMGS, Decimals = 2 };
            var store = new DocStore(doc);
            using var dialog = new MassPropertiesDialog(doc, SampleMass(), store, () => { });

            dialog.ApplyMaterial(Materials.MATERIALS.First(m => m.Name == "Copper").Clone());
            dialog.CommitMaterial();

            Assert.Equal("Copper", store.Doc.Material?.Name);
            Assert.Equal(8900, store.Doc.Material?.Density);
            Assert.True(store.CanUndo);
            Assert.Equal(1, store.UndoDepth);

            dialog.CommitMaterial();
            Assert.Equal(1, store.UndoDepth);

            store.Undo();
            Assert.Null(store.Doc.Material);
        }, UiTimeout);
    }

    [Fact]
    public void PromptReturnsEnteredTextAfterValidationPasses()
    {
        UiHost.Run(() =>
        {
            string? answer = null;
            Exception? error = null;
            var validations = 0;
            var step = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += (_, _) =>
            {
                if (error != null) return;
                try
                {
                    var dlg = FindOpenThreeDDialog();
                    if (dlg == null) return;
                    var input = (TextBox)typeof(ThreeDDialog).GetField("_input", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dlg)!;
                    var click = typeof(ThreeDDialog).GetMethod("ClickButton", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    if (step == 0)
                    {
                        step = 1;
                        input.Text = "-2";
                        click.Invoke(dlg, new object[] { 1 });
                        if (!dlg.IsVisible) throw new InvalidOperationException("Prompt closed on an invalid density.");
                        if (validations != 1) throw new InvalidOperationException("Prompt did not validate the entered density.");
                    }
                    else if (step == 1)
                    {
                        step = 2;
                        input.Text = " 1.25 ";
                        click.Invoke(dlg, new object[] { 1 });
                    }
                }
                catch (Exception ex)
                {
                    error = ex;
                    timer.Stop();
                    try
                    {
                        var dlg = FindOpenThreeDDialog();
                        if (dlg != null)
                            typeof(ThreeDDialog).GetMethod("ClickButton", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(dlg, new object[] { 0 });
                    }
                    catch
                    {
                        // Best effort: close the modal so the failure surfaces instead of hanging.
                    }
                }
            };
            timer.Start();
            try
            {
                answer = ThreeDDialog.Prompt(null, Loc.T("Custom density"), Loc.T("Density (g/cm³)"), "1.00", v =>
                {
                    validations++;
                    var d = MassPropertiesDialog.DensityFromInput(v);
                    return double.IsFinite(d) && d > 0 ? null : Loc.T("Enter a finite, positive density.");
                });
            }
            finally
            {
                timer.Stop();
            }
            if (error != null) throw error;
            Assert.Equal(2, step);
            Assert.Equal("1.25", answer);
        }, UiTimeout);
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private static ThreeDDialog? FindOpenThreeDDialog()
    {
        ThreeDDialog? found = null;
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
        {
            var root = HwndSource.FromHwnd(hwnd)?.RootVisual;
            var window = root as Window ?? (root != null ? Window.GetWindow(root) : null);
            if (window is ThreeDDialog dialog)
            {
                found = dialog;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [Fact]
    public void RoundedDialogsRenderTransparentCornersWithARoundedBorder()
    {
        UiHost.Run(() =>
        {
            using var dialog = new MessageDialog("Rounded corners", "Test",
                MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1);
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = new Point(40, 40);
            dialog.Show();
            try
            {
                Assert.True(dialog.HasRoundedCorners);
                Assert.True(dialog.AllowsTransparency);
                Assert.Null(dialog.Background);
                var surface = Assert.IsAssignableFrom<UIElement>(dialog.Content);
                var clip = Assert.IsType<RectangleGeometry>(surface.Clip);
                Assert.Equal(8, clip.RadiusX);
                Assert.Equal(8, clip.RadiusY);
                Assert.Equal(surface.RenderSize.Width, clip.Rect.Width, 3);
                Assert.Equal(surface.RenderSize.Height, clip.Rect.Height, 3);

                var w = (int)Math.Round(surface.RenderSize.Width);
                var h = (int)Math.Round(surface.RenderSize.Height);
                Assert.True(w > 100 && h > 60);
                var pixels = Render(surface, w, h);
                Assert.Equal(0, Alpha(pixels, w, 0, 0));
                Assert.Equal(0, Alpha(pixels, w, w - 1, 0));
                Assert.Equal(0, Alpha(pixels, w, 0, h - 1));
                Assert.Equal(0, Alpha(pixels, w, w - 1, h - 1));
                Assert.Equal(255, Alpha(pixels, w, w / 2, 0));
                Assert.Equal(255, Alpha(pixels, w, w / 2, h / 2));
                Assert.Equal(255, Alpha(pixels, w, w - 1, h / 2));
                Assert.Equal(255, Alpha(pixels, w, w / 2, h - 1));
            }
            finally
            {
                dialog.Close();
            }
        }, UiTimeout);
    }

    [Fact]
    public void MassPropertiesDialogRendersWithRoundedCorners()
    {
        UiHost.Run(() =>
        {
            var doc = new PartDocument { Name = "Block", Units = UnitSystem.MMGS, Decimals = 2 };
            var store = new DocStore(doc);
            using var dialog = new MassPropertiesDialog(doc, SampleMass(), store, () => { });
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = new Point(40, 40);
            dialog.Show();
            try
            {
                Assert.True(dialog.HasRoundedCorners);
                Assert.True(dialog.AllowsTransparency);
                Assert.Null(dialog.Background);
                var surface = Assert.IsAssignableFrom<UIElement>(dialog.Content);
                var clip = Assert.IsType<RectangleGeometry>(surface.Clip);
                Assert.Equal(8, clip.RadiusX);
                var w = (int)Math.Round(surface.RenderSize.Width);
                var h = (int)Math.Round(surface.RenderSize.Height);
                var pixels = Render(surface, w, h);
                Assert.Equal(0, Alpha(pixels, w, 0, 0));
                Assert.Equal(0, Alpha(pixels, w, w - 1, 0));
                Assert.Equal(0, Alpha(pixels, w, 0, h - 1));
                Assert.Equal(0, Alpha(pixels, w, w - 1, h - 1));
                Assert.Equal(255, Alpha(pixels, w, w / 2, 0));
                Assert.Equal(255, Alpha(pixels, w, w / 2, h / 2));
                Assert.Equal(255, Alpha(pixels, w, w / 2, h - 1));
            }
            finally
            {
                dialog.Close();
            }
        }, UiTimeout);
    }

    private static byte[] Render(Visual visual, int w, int h)
    {
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[w * h * 4];
        bitmap.CopyPixels(pixels, w * 4, 0);
        return pixels;
    }

    private static byte Alpha(byte[] pixels, int w, int x, int y) => pixels[(y * w + x) * 4 + 3];
}
