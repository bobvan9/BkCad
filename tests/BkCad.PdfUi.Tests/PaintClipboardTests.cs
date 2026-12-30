using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BkCad.App;
using BkCad.App.Paint;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;
using Drawing = BkCad.Core.Drawing;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class PaintClipboardTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void SetImage_ExposesBitmapAndPng_AndReadBitmapRoundTripsPixels()
    {
        RunClipboard(() =>
        {
            using var src = MakeSampleBitmap();
            PaintClipboard.SetImage(src);

            var formats = RetryClipboard(() => System.Windows.Clipboard.GetDataObject()?.GetFormats(false));
            Assert.NotNull(formats);
            Assert.Contains(System.Windows.DataFormats.Bitmap, formats!);
            Assert.Contains("PNG", formats!);
            var wpfImage = RetryClipboard(() => System.Windows.Clipboard.GetImage());
            Assert.NotNull(wpfImage);
            Assert.Equal(src.Width, wpfImage!.PixelWidth);
            Assert.Equal(src.Height, wpfImage.PixelHeight);

            using var read = PaintClipboard.ReadBitmap();
            Assert.NotNull(read);
            AssertSameSample(src, read!);
        });
    }

    [Fact]
    public void ReadBitmap_DecodesPngOnlyClipboard()
    {
        RunClipboard(() =>
        {
            using var src = MakeSampleBitmap();
            var png = ImageCodec.Encode(src, BkCad.Imaging.ImageFormat.Png, 100);
            var data = new System.Windows.DataObject();
            data.SetData("PNG", new MemoryStream(png), false);
            SetClipboard(data);

            using var read = PaintClipboard.ReadBitmap();
            Assert.NotNull(read);
            AssertSameSample(src, read!);
        });
    }

    [Fact]
    public void ReadBitmap_ConvertsBgr32BitmapSource()
    {
        RunClipboard(() =>
        {
            var pixels = new byte[] { 0, 0, 255, 0, 0, 255, 0, 0 };
            var source = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgr32, null, pixels, 8);
            source.Freeze();
            var data = new System.Windows.DataObject();
            data.SetData(System.Windows.DataFormats.Bitmap, source, true);
            SetClipboard(data);

            using var read = PaintClipboard.ReadBitmap();
            Assert.NotNull(read);
            Assert.Equal(new SKColor(255, 0, 0), read!.GetPixel(0, 0));
            Assert.Equal(new SKColor(0, 255, 0), read.GetPixel(1, 0));
        });
    }

    [Fact]
    public void ImageFiles_KeepsOnlySupportedImageFiles()
    {
        RunClipboard(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var png = Path.Combine(root, "sample.png");
                var txt = Path.Combine(root, "note.txt");
                using (var bmp = MakeBitmap(2, 2, SKColors.Red))
                    File.WriteAllBytes(png, ImageCodec.Encode(bmp, BkCad.Imaging.ImageFormat.Png, 100));
                File.WriteAllText(txt, "not an image");
                var data = new System.Windows.DataObject();
                data.SetData(System.Windows.DataFormats.FileDrop, new[] { png, txt }, true);
                SetClipboard(data);

                Assert.Equal(new[] { png }, PaintClipboard.ImageFiles());
            }
            finally
            {
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        });
    }

    [Fact]
    public void PicPasteFromClipboard_WorksOnStartScreenInViewingModeAndWithShortcuts()
    {
        RunWithPaint((form, paint, canvas, fileDir) =>
        {
            // The start screen offers New, Open and Paste.
            var rects = StartRects(canvas);
            Assert.Equal(new[] { 0, 1, 2 }, rects.Select(r => r.Action));
            var pasteRect = rects.Single(r => r.Action == 2).Rect;
            Assert.True(pasteRect.Width > 100 && pasteRect.Height >= 30, pasteRect.ToString());

            using var first = MakeBitmap(4, 3, new SKColor(0x1E, 0x88, 0xE5));
            PaintClipboard.SetImage(first);
            var center = new Point(
                (int)MathF.Round(pasteRect.X + pasteRect.Width / 2),
                (int)MathF.Round(pasteRect.Y + pasteRect.Height / 2));
            SendMouse(canvas, "OnMouseDown", MouseButtons.Left, center);
            SendMouse(canvas, "OnMouseUp", MouseButtons.Left, center);
            Pump();

            Assert.True((bool)Get(paint, "HasDocument"));
            Assert.False((bool)Get(paint, "Viewing"));
            Assert.True((bool)Get(paint, "Dirty"));
            Assert.Equal(Loc.T("Pasted picture"), Get(paint, "Title"));
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            var state = (PaintState)Get(paint, "State")!;
            Assert.Equal(1, state.Width);
            Assert.Equal(1, state.Height);
            Assert.Empty(state.Annotations);
            var pending = Assert.Single(PendingBlocks(paint));
            Assert.Equal(new SKRect(0, 0, 4, 3), pending.Rect);

            // Esc cancels a picture that only exists because of the pending paste and returns to the start screen.
            var handleKey = typeof(PaintWorkspace).GetMethod("HandleKey", AnyInstance)!;
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Escape })!);
            Pump();
            Assert.False((bool)Get(paint, "HasDocument"));
            Assert.False((bool)Get(paint, "HasPendingPaste"));
            Assert.False((bool)Get(paint, "Dirty"));
            Assert.Null(Get(paint, "State"));
            Assert.Equal(1, WindowCount(paint));

            // Paste again from the start screen and confirm it.
            SendMouse(canvas, "OnMouseDown", MouseButtons.Left, center);
            SendMouse(canvas, "OnMouseUp", MouseButtons.Left, center);
            Pump();
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            Invoke(paint, "ConfirmPaste");
            Pump();
            Assert.False((bool)Get(paint, "HasPendingPaste"));
            Assert.True((bool)Get(paint, "HasDocument"));
            Assert.False((bool)Get(paint, "Viewing"));
            Assert.True((bool)Get(paint, "Dirty"));
            Assert.False((bool)Get(paint, "CanUndo"));
            Assert.Equal(Loc.T("Pasted picture"), Get(paint, "Title"));
            state = (PaintState)Get(paint, "State")!;
            Assert.Equal(4, state.Width);
            Assert.Equal(3, state.Height);
            Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), state.Base.GetPixel(1, 1));

            // Opening a picture from disk starts a separate window in viewing mode.
            var samplePath = WriteSamplePng(fileDir);
            Invoke(paint, "OpenPath", samplePath);
            Pump();
            Assert.True((bool)Get(paint, "Viewing"));
            Assert.Equal(Path.GetFileName(samplePath), Get(paint, "Title"));
            Assert.Equal(2, WindowCount(paint));

            // The viewing File menu offers "Paste from clipboard"; it opens a new editable window.
            var pasteItem = PicFileItems(form).Single(i => i.Label == "Paste from clipboard");
            Assert.False(pasteItem.Disabled);
            using var second = MakeBitmap(3, 2, new SKColor(0x43, 0xA0, 0x47));
            PaintClipboard.SetImage(second);
            pasteItem.Action!();
            Pump();
            Assert.Equal(3, WindowCount(paint));
            Assert.False((bool)Get(paint, "Viewing"));
            Assert.Equal(Loc.T("Pasted picture"), Get(paint, "Title"));
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            state = (PaintState)Get(paint, "State")!;
            Assert.Equal(1, state.Width);
            var secondPending = Assert.Single(PendingBlocks(paint));
            Assert.Equal(new SKRect(0, 0, 3, 2), secondPending.Rect);

            // Cancelling that pending paste removes its own window and returns to the viewing window.
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Escape })!);
            Pump();
            Assert.Equal(2, WindowCount(paint));
            Assert.True((bool)Get(paint, "Viewing"));
            Assert.Equal(Path.GetFileName(samplePath), Get(paint, "Title"));
            Assert.False((bool)Get(paint, "HasPendingPaste"));

            pasteItem.Action!();
            Pump();
            Assert.Equal(3, WindowCount(paint));
            Assert.False((bool)Get(paint, "Viewing"));
            Assert.Equal(Loc.T("Pasted picture"), Get(paint, "Title"));
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            Invoke(paint, "ConfirmPaste");
            Pump();
            Assert.False((bool)Get(paint, "HasPendingPaste"));
            Assert.False((bool)Get(paint, "CanUndo"));
            state = (PaintState)Get(paint, "State")!;
            Assert.Equal(3, state.Width);
            Assert.Equal(2, state.Height);
            Assert.Equal(new SKColor(0x43, 0xA0, 0x47), state.Base.GetPixel(1, 1));

            // Ctrl+Shift+Tab returns to the viewing window; Ctrl+C copies it, Ctrl+V pastes it.
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Control | Keys.Tab | Keys.Shift })!);
            Assert.True((bool)Get(paint, "Viewing"));
            Assert.Equal(Path.GetFileName(samplePath), Get(paint, "Title"));

            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Control | Keys.C })!);
            using (var copied = PaintClipboard.ReadBitmap())
            {
                Assert.NotNull(copied);
                Assert.Equal(5, copied!.Width);
                Assert.Equal(4, copied.Height);
                Assert.Equal(new SKColor(0xFB, 0x8C, 0x00), copied.GetPixel(2, 2));
            }

            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Control | Keys.V })!);
            Pump();
            Assert.Equal(4, WindowCount(paint));
            Assert.False((bool)Get(paint, "Viewing"));
            Assert.Equal(Loc.T("Pasted picture"), Get(paint, "Title"));
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            var pastedPending = Assert.Single(PendingBlocks(paint));
            Assert.Equal(new SKRect(0, 0, 5, 4), pastedPending.Rect);
            Assert.Equal(1, ((PaintState)Get(paint, "State")!).Width);
            Invoke(paint, "ConfirmPaste");
            Pump();
            state = (PaintState)Get(paint, "State")!;
            Assert.Equal(5, state.Width);
            Assert.Equal(4, state.Height);
            Assert.Equal(new SKColor(0xFB, 0x8C, 0x00), state.Base.GetPixel(2, 2));
        });
    }

    [Fact]
    public void PicCutTool_CutsRegionToClipboardAndUndoRestores_AndViewingBlocksCut()
    {
        RunWithPaint((form, paint, canvas, fileDir) =>
        {
            Invoke(paint, "NewBlank", 40, 30, SKColors.White);
            Pump();
            Invoke(paint, "SetTool", PaintTool.Cut);
            Assert.Equal(PaintTool.Cut, (PaintTool)Get(paint, "Tool")!);
            var original = (PaintState)Get(paint, "State")!;

            var offset = (SKPoint)canvas.GetType().GetField("_offset", AnyInstance)!.GetValue(canvas)!;
            var zoom = (float)canvas.GetType().GetField("_zoom", AnyInstance)!.GetValue(canvas)!;
            Point Css(float ix, float iy) => new(
                (int)MathF.Round(offset.X + ix * zoom),
                (int)MathF.Round(offset.Y + iy * zoom));
            var down = Css(10.2f, 5.2f);
            var up = Css(24.8f, 14.8f);
            var p0 = new SKPoint((down.X - offset.X) / zoom, (down.Y - offset.Y) / zoom);
            var p1 = new SKPoint((up.X - offset.X) / zoom, (up.Y - offset.Y) / zoom);
            var left = (int)MathF.Floor(Math.Max(0, MathF.Min(p0.X, p1.X)));
            var top = (int)MathF.Floor(Math.Max(0, MathF.Min(p0.Y, p1.Y)));
            var right = (int)MathF.Ceiling(Math.Min(40, MathF.Max(p0.X, p1.X)));
            var bottom = (int)MathF.Ceiling(Math.Min(30, MathF.Max(p0.Y, p1.Y)));
            Assert.True(right - left >= 10 && bottom - top >= 5, $"{left},{top},{right},{bottom}");

            SendMouse(canvas, "OnMouseDown", MouseButtons.Left, down);
            SendMouse(canvas, "OnMouseMove", MouseButtons.Left, up);
            SendMouse(canvas, "OnMouseUp", MouseButtons.Left, up);
            Pump();

            var after = (PaintState)Get(paint, "State")!;
            Assert.NotSame(original, after);
            Assert.True((bool)Get(paint, "Dirty"));
            Assert.True((bool)Get(paint, "CanUndo"));
            Assert.Equal(0, after.Base.GetPixel(left, top).Alpha);
            Assert.Equal(0, after.Base.GetPixel(right - 1, bottom - 1).Alpha);
            Assert.Equal(SKColors.White, after.Base.GetPixel(left - 1, top));
            Assert.Equal(SKColors.White, after.Base.GetPixel(38, 28));

            using (var cut = PaintClipboard.ReadBitmap())
            {
                Assert.NotNull(cut);
                Assert.Equal(right - left, cut!.Width);
                Assert.Equal(bottom - top, cut.Height);
                Assert.Equal(SKColors.White, cut.GetPixel(0, 0));
                Assert.Equal(SKColors.White, cut.GetPixel(cut.Width - 1, cut.Height - 1));
            }

            Invoke(paint, "Undo");
            Pump();
            Assert.Same(original, Get(paint, "State"));
            Assert.False((bool)Get(paint, "Dirty"));

            Invoke(paint, "Redo");
            Pump();
            var redone = (PaintState)Get(paint, "State")!;
            Assert.Equal(0, redone.Base.GetPixel(left, top).Alpha);

            // Viewing mode rejects cuts and keeps the clipboard untouched.
            var samplePath = WriteSamplePng(fileDir);
            Invoke(paint, "OpenPath", samplePath);
            Pump();
            Assert.True((bool)Get(paint, "Viewing"));
            var viewingState = (PaintState)Get(paint, "State")!;
            Invoke(paint, "CommitCut", new SKRectI(1, 1, 3, 3));
            Assert.Same(viewingState, Get(paint, "State"));
            Assert.False((bool)Get(paint, "CanUndo"));
        });
    }

    [Fact]
    public void PicCopyTool_CopiesRegionToClipboardWithoutChangingPicture_AndViewingBlocksCopy()
    {
        RunWithPaint((form, paint, canvas, fileDir) =>
        {
            Invoke(paint, "NewBlank", 40, 30, SKColors.White);
            Pump();
            Invoke(paint, "SetTool", PaintTool.Copy);
            Assert.Equal(PaintTool.Copy, (PaintTool)Get(paint, "Tool")!);
            var original = (PaintState)Get(paint, "State")!;
            original.Base.SetPixel(11, 6, new SKColor(0xE5, 0x39, 0x35));
            original.Base.SetPixel(23, 13, new SKColor(0x1E, 0x88, 0xE5));

            var offset = (SKPoint)canvas.GetType().GetField("_offset", AnyInstance)!.GetValue(canvas)!;
            var zoom = (float)canvas.GetType().GetField("_zoom", AnyInstance)!.GetValue(canvas)!;
            Point Css(float ix, float iy) => new(
                (int)MathF.Round(offset.X + ix * zoom),
                (int)MathF.Round(offset.Y + iy * zoom));
            var down = Css(10.2f, 5.2f);
            var up = Css(24.8f, 14.8f);
            var p0 = new SKPoint((down.X - offset.X) / zoom, (down.Y - offset.Y) / zoom);
            var p1 = new SKPoint((up.X - offset.X) / zoom, (up.Y - offset.Y) / zoom);
            var left = (int)MathF.Floor(Math.Max(0, MathF.Min(p0.X, p1.X)));
            var top = (int)MathF.Floor(Math.Max(0, MathF.Min(p0.Y, p1.Y)));
            var right = (int)MathF.Ceiling(Math.Min(40, MathF.Max(p0.X, p1.X)));
            var bottom = (int)MathF.Ceiling(Math.Min(30, MathF.Max(p0.Y, p1.Y)));
            Assert.True(right - left >= 10 && bottom - top >= 5, $"{left},{top},{right},{bottom}");

            SendMouse(canvas, "OnMouseDown", MouseButtons.Left, down);
            SendMouse(canvas, "OnMouseMove", MouseButtons.Left, up);
            SendMouse(canvas, "OnMouseUp", MouseButtons.Left, up);
            Pump();

            Assert.Same(original, Get(paint, "State"));
            Assert.False((bool)Get(paint, "Dirty"));
            Assert.False((bool)Get(paint, "CanUndo"));
            Assert.Equal(SKColors.White, original.Base.GetPixel(left, top));
            Assert.Equal(SKColors.White, original.Base.GetPixel(right - 1, bottom - 1));

            using (var copied = PaintClipboard.ReadBitmap())
            {
                Assert.NotNull(copied);
                Assert.Equal(right - left, copied!.Width);
                Assert.Equal(bottom - top, copied.Height);
                Assert.Equal(SKColors.White, copied.GetPixel(0, 0));
                Assert.Equal(new SKColor(0xE5, 0x39, 0x35), copied.GetPixel(11 - left, 6 - top));
                Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), copied.GetPixel(23 - left, 13 - top));
            }

            // Viewing mode rejects region copies and keeps the clipboard untouched.
            using var marker = MakeBitmap(2, 2, new SKColor(0x43, 0xA0, 0x47));
            PaintClipboard.SetImage(marker);
            var samplePath = WriteSamplePng(fileDir);
            Invoke(paint, "OpenPath", samplePath);
            Pump();
            Assert.True((bool)Get(paint, "Viewing"));
            var viewingState = (PaintState)Get(paint, "State")!;
            Invoke(paint, "CommitCopy", new SKRectI(1, 1, 3, 3));
            Assert.Same(viewingState, Get(paint, "State"));
            using (var kept = PaintClipboard.ReadBitmap())
            {
                Assert.NotNull(kept);
                Assert.Equal(2, kept!.Width);
                Assert.Equal(new SKColor(0x43, 0xA0, 0x47), kept.GetPixel(1, 1));
            }
        });
    }

    private static SKBitmap MakeBitmap(int width, int height, SKColor color)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp)) canvas.Clear(color);
        return bmp;
    }

    private static SKBitmap MakeSampleBitmap()
    {
        var bmp = MakeBitmap(4, 2, SKColors.White);
        bmp.SetPixel(0, 0, new SKColor(255, 0, 0));
        bmp.SetPixel(1, 0, new SKColor(0, 255, 0));
        bmp.SetPixel(2, 0, new SKColor(0, 0, 255));
        bmp.SetPixel(3, 0, new SKColor(0, 0, 0, 0));
        bmp.SetPixel(0, 1, new SKColor(0, 0, 0));
        bmp.SetPixel(1, 1, new SKColor(128, 64, 32));
        bmp.SetPixel(2, 1, new SKColor(128, 0, 0, 128));
        return bmp;
    }

    private static void AssertSameSample(SKBitmap expected, SKBitmap actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        for (var y = 0; y < expected.Height; y++)
        for (var x = 0; x < expected.Width; x++)
        {
            var e = expected.GetPixel(x, y);
            var a = actual.GetPixel(x, y);
            if (e.Alpha == 255 || e.Alpha == 0)
            {
                Assert.Equal(e, a);
            }
            else
            {
                Assert.InRange(Math.Abs(a.Alpha - e.Alpha), 0, 2);
                Assert.InRange(Math.Abs(a.Red - e.Red), 0, 3);
                Assert.InRange(Math.Abs(a.Green - e.Green), 0, 3);
                Assert.InRange(Math.Abs(a.Blue - e.Blue), 0, 3);
            }
        }
    }

    private static string WriteSamplePng(string dir)
    {
        var path = Path.Combine(dir, "sample.png");
        using var bmp = MakeBitmap(5, 4, new SKColor(0xFB, 0x8C, 0x00));
        File.WriteAllBytes(path, ImageCodec.Encode(bmp, BkCad.Imaging.ImageFormat.Png, 100));
        return path;
    }

    private static object? Invoke(object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, AnyInstance)!.Invoke(target, args);

    private static object Get(object target, string property) =>
        target.GetType().GetProperty(property, AnyInstance)!.GetValue(target)!;

    private static int WindowCount(PaintWorkspace paint) =>
        ((ICollection)typeof(PaintWorkspace).GetField("_windows", AnyInstance)!.GetValue(paint)!).Count;

    private static List<ImageAnnotation> PendingBlocks(PaintWorkspace paint) =>
        ((IEnumerable)Get(paint, "PendingPasteBlocks")).Cast<ImageAnnotation>().ToList();

    private static List<MenuItem> PicFileItems(MainForm form)
    {
        var menus = (Array)typeof(MainForm).GetMethod("PicTitleMenus", AnyInstance)!.Invoke(form, null)!;
        foreach (var entry in menus)
        {
            var t = entry!.GetType();
            if ((string)t.GetField("Item1")!.GetValue(entry)! != "File") continue;
            return (List<MenuItem>)((Delegate)t.GetField("Item2")!.GetValue(entry)!).DynamicInvoke()!;
        }
        throw new InvalidOperationException("The PIC title menus have no File menu.");
    }

    private static List<(RectangleF Rect, int Action)> StartRects(Control canvas)
    {
        var raw = (IEnumerable)canvas.GetType().GetField("_startRects", AnyInstance)!.GetValue(canvas)!;
        var list = new List<(RectangleF Rect, int Action)>();
        foreach (var entry in raw)
        {
            var t = entry!.GetType();
            list.Add(((RectangleF)t.GetField("Item1")!.GetValue(entry)!,
                (int)t.GetField("Item2")!.GetValue(entry)!));
        }
        return list;
    }

    private static void SendMouse(Control target, string method, MouseButtons button, Point p)
    {
        var m = target.GetType().GetMethod(method, AnyInstance, null, new[] { typeof(MouseEventArgs) }, null)!;
        var clicks = method == "OnMouseMove" ? 0 : 1;
        m.Invoke(target, new object[] { new MouseEventArgs(button, clicks, p.X, p.Y, 0) });
    }

    private static T? RetryClipboard<T>(Func<T?> read) where T : class
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (read() is { } value) return value;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
            {
                if (attempt >= 40) throw;
            }
            if (attempt >= 40) return null;
            Thread.Sleep(20);
        }
    }

    private static void RunClipboard(Action scenario) =>
        UiHost.Run(scenario, TimeSpan.FromSeconds(60));

    private static void SetClipboard(System.Windows.IDataObject data) =>
        RetryClipboard(() =>
        {
            System.Windows.Clipboard.SetDataObject(data, true);
            return (object?)"ok";
        });

    private static void RunWithPaint(Action<MainForm, PaintWorkspace, Control, string> scenario)
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        var fileDir = Path.Combine(root, "files");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(fileDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            UiHost.Run(() =>
            {
                Exception? error = null;
                using var form = new MainForm(new Drawing(), "Drawing1")
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1280, 800),
                };
                form.Shown += (_, _) =>
                {
                    try
                    {
                        form.SetLanguage(Lang.Zh);
                        form.SetPaintMode(true);
                        Pump();
                        var paint = (PaintWorkspace)typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
                        var canvas = (Control)typeof(PaintWorkspace).GetField("_canvas", AnyInstance)!.GetValue(paint)!;
                        scenario(form, paint, canvas, fileDir);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        try { MarkPaintClean(form); } catch { }
                        try { if (!form.IsDisposed) form.Close(); } catch { }
                    }
                };
                Application.Run(form);
                if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            }, TimeSpan.FromSeconds(60));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void MarkPaintClean(MainForm form)
    {
        var paint = typeof(MainForm).GetField("_paint", AnyInstance)?.GetValue(form);
        if (paint == null) return;
        var windows = (IEnumerable)typeof(PaintWorkspace).GetField("_windows", AnyInstance)!.GetValue(paint)!;
        foreach (var w in windows)
        {
            var t = w!.GetType();
            var pasteField = t.GetField("Paste", AnyInstance);
            var paste = pasteField?.GetValue(w);
            if (paste != null)
            {
                paste.GetType().GetMethod("DisposeImages", AnyInstance)?.Invoke(paste, null);
                pasteField!.SetValue(w, null);
            }
            var history = t.GetField("History", AnyInstance)!.GetValue(w);
            if (history == null) continue;
            var current = history.GetType().GetProperty("Current", AnyInstance)!.GetValue(history);
            t.GetField("SavedState", AnyInstance)!.SetValue(w, current);
        }
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }
}
