using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Paint;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;
using Drawing = BkCad.Core.Drawing;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class PaintRichClipboardTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void PicRegionCopyAndCut_PasteIntoAnotherPicture_PreservesOrClampsSourceCoordinates()
    {
        RunWithPaint((form, paint, canvas, fileDir) =>
        {
            var red = new SKColor(0xE5, 0x39, 0x35);
            var blue = new SKColor(0x1E, 0x88, 0xE5);
            var green = new SKColor(0x43, 0xA0, 0x47);

            Invoke(paint, "NewBlank", 40, 30, SKColors.White);
            Pump();
            var aState = (PaintState)Get(paint, "State")!;
            aState.Base.SetPixel(12, 7, red);
            aState.Base.SetPixel(19, 14, blue);
            aState.Base.SetPixel(35, 25, green);

            Invoke(paint, "CommitCut", new SKRectI(10, 5, 20, 15));
            Pump();
            var cutState = (PaintState)Get(paint, "State")!;
            Assert.NotSame(aState, cutState);
            Assert.Equal(0, cutState.Base.GetPixel(10, 5).Alpha);
            Assert.Equal(0, cutState.Base.GetPixel(19, 14).Alpha);

            var cutContent = PaintClipboardContent.Parse(PaintClipboard.ReadPayload());
            Assert.NotNull(cutContent);
            Assert.Equal(PaintClipboardContentType.Region, cutContent!.Type);
            Assert.Equal(40, cutContent.SourceWidth);
            Assert.Equal(30, cutContent.SourceHeight);
            Assert.Equal(new SKRectI(10, 5, 20, 15), cutContent.Region);
            Assert.NotNull(cutContent.Bitmap);
            Assert.Equal(red, cutContent.Bitmap!.GetPixel(2, 2));
            Assert.Equal(blue, cutContent.Bitmap.GetPixel(9, 9));
            cutContent.Bitmap.Dispose();

            // Same-size target keeps the source rectangle coordinates as a movable image block.
            Invoke(paint, "NewBlank", 40, 30, SKColors.White);
            Pump();
            Assert.Equal(2, WindowCount(paint));
            Invoke(paint, "PasteFromClipboard");
            Pump();
            var bState = (PaintState)Get(paint, "State")!;
            var block = Assert.IsType<ImageAnnotation>(Assert.Single(bState.Annotations));
            Assert.Equal(new SKRect(10, 5, 20, 15), block.Rect);
            Assert.Same(block, Get(paint, "ActiveBlock"));
            Assert.True((bool)Get(paint, "Dirty"));
            Assert.Equal(SKColors.White, bState.Base.GetPixel(12, 7));
            using (var flat = PaintRenderer.Flatten(bState))
            {
                Assert.Equal(red, flat.GetPixel(12, 7));
                Assert.Equal(blue, flat.GetPixel(19, 14));
                Assert.Equal(SKColors.White, flat.GetPixel(35, 25));
            }

            Invoke(paint, "Undo");
            Pump();
            Assert.Empty(((PaintState)Get(paint, "State")!).Annotations);
            Assert.Null(Get(paint, "ActiveBlock"));
            Invoke(paint, "Redo");
            Pump();
            Assert.Single(((PaintState)Get(paint, "State")!).Annotations);
            Assert.NotNull(Get(paint, "ActiveBlock"));

            // Copy near the edge, then paste into a smaller picture: the nearest valid spot is clamped.
            var handleKey = typeof(PaintWorkspace).GetMethod("HandleKey", AnyInstance)!;
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Control | Keys.Tab })!);
            Pump();
            Invoke(paint, "CommitCopy", new SKRectI(30, 20, 40, 30));
            Pump();
            Invoke(paint, "NewBlank", 16, 12, SKColors.White);
            Pump();
            Invoke(paint, "PasteFromClipboard");
            Pump();
            var cState = (PaintState)Get(paint, "State")!;
            var clamped = Assert.IsType<ImageAnnotation>(Assert.Single(cState.Annotations));
            Assert.Equal(new SKRect(6, 2, 16, 12), clamped.Rect);
            using (var flat = PaintRenderer.Flatten(cState))
                Assert.Equal(green, flat.GetPixel(11, 7));

            // Pasting a rich region while viewing opens a new editable picture with the region bitmap.
            var samplePath = WriteSamplePng(fileDir);
            Invoke(paint, "OpenPath", samplePath);
            Pump();
            Assert.True((bool)Get(paint, "Viewing"));
            var before = WindowCount(paint);
            Invoke(paint, "PasteFromClipboard");
            Pump();
            Assert.Equal(before + 1, WindowCount(paint));
            Assert.False((bool)Get(paint, "Viewing"));
            Assert.Equal(Loc.T("Pasted picture"), Get(paint, "Title"));
            var pastedState = (PaintState)Get(paint, "State")!;
            Assert.Equal(10, pastedState.Width);
            Assert.Equal(10, pastedState.Height);
            Assert.Empty(pastedState.Annotations);
            Assert.Equal(green, pastedState.Base.GetPixel(5, 5));
            Assert.Equal(SKColors.White, pastedState.Base.GetPixel(0, 0));
        });
    }

    [Fact]
    public void PicCopyAndCutToolClicks_PasteUserTextAsEditableRecordWithCoordinateClamp()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            var color = new SKColor(0xCC, 0x00, 0x00);
            var background = new SKColor(255, 242, 204);
            var text = new TextAnnotation(new SKPoint(28, 24), "备注A", 16, color, Bold: true, Background: background);
            Invoke(paint, "NewBlank", 80, 60, SKColors.White);
            Pump();
            Invoke(paint, "CommitAnnotation", text);
            Pump();
            var aState = (PaintState)Get(paint, "State")!;

            var bounds = AnnotationGeometry.Bounds(text);
            Assert.True(bounds.Left > 0 && bounds.Top >= 0 && bounds.Right < 80 && bounds.Bottom < 60,
                bounds.ToString());

            Invoke(paint, "SetTool", PaintTool.Copy);
            Pump();
            ClickAt(paint, canvas, bounds.MidX, bounds.MidY);
            Pump();
            Assert.Same(aState, Get(paint, "State"));
            var copiedContent = PaintClipboardContent.Parse(PaintClipboard.ReadPayload());
            Assert.NotNull(copiedContent);
            Assert.Equal(PaintClipboardContentType.Annotations, copiedContent!.Type);
            var copied = Assert.IsType<TextAnnotation>(Assert.Single(copiedContent.Annotations));
            Assert.Equal(text.Position, copied.Position);
            Assert.Equal(text.Text, copied.Text);
            Assert.Equal(text.FontSize, copied.FontSize);
            Assert.Equal(text.Color, copied.Color);
            Assert.True(copied.Bold);
            Assert.Equal(text.Background, copied.Background);

            // Clicking empty canvas with the Copy tool leaves the clipboard payload untouched.
            var payloadBeforeEmptyClick = PaintClipboard.ReadPayload();
            ClickAt(paint, canvas, 2, 55);
            Pump();
            Assert.Equal(payloadBeforeEmptyClick, PaintClipboard.ReadPayload());

            // Pasting into a same-size picture keeps the text position and editable record.
            Invoke(paint, "NewBlank", 80, 60, SKColors.White);
            Pump();
            Invoke(paint, "PasteFromClipboard");
            Pump();
            var bState = (PaintState)Get(paint, "State")!;
            var pasted = Assert.IsType<TextAnnotation>(Assert.Single(bState.Annotations));
            Assert.Equal(text.Position, pasted.Position);
            Assert.Equal(text.Text, pasted.Text);
            Assert.Equal(text.FontSize, pasted.FontSize);
            Assert.Equal(text.Color, pasted.Color);
            Assert.True(pasted.Bold);
            Assert.Equal(text.Background, pasted.Background);
            Assert.True((bool)Get(paint, "Dirty"));

            // Return to the source picture and cut the text by clicking it with the Cut tool.
            var handleKey = typeof(PaintWorkspace).GetMethod("HandleKey", AnyInstance)!;
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Control | Keys.Tab })!);
            Pump();
            Assert.Single(((PaintState)Get(paint, "State")!).Annotations);
            Invoke(paint, "SetTool", PaintTool.Cut);
            Pump();
            ClickAt(paint, canvas, bounds.MidX, bounds.MidY);
            Pump();
            Assert.Empty(((PaintState)Get(paint, "State")!).Annotations);
            Assert.True((bool)Get(paint, "CanUndo"));
            var cutContent = PaintClipboardContent.Parse(PaintClipboard.ReadPayload());
            Assert.NotNull(cutContent);
            var cutText = Assert.IsType<TextAnnotation>(Assert.Single(cutContent!.Annotations));
            Assert.Equal(text.Position, cutText.Position);

            Invoke(paint, "Undo");
            Pump();
            var restored = Assert.IsType<TextAnnotation>(Assert.Single(((PaintState)Get(paint, "State")!).Annotations));
            Assert.Equal(text.Position, restored.Position);

            // Pasting into a smaller picture moves the annotation to the nearest valid position.
            Invoke(paint, "NewBlank", 24, 16, SKColors.White);
            Pump();
            Invoke(paint, "PasteFromClipboard");
            Pump();
            var clamped = Assert.IsType<TextAnnotation>(
                Assert.Single(((PaintState)Get(paint, "State")!).Annotations));
            var delta = AnnotationGeometry.PlacementDelta(AnnotationGeometry.Bounds(cutText), 24, 16);
            Assert.True(delta.X < 0 && delta.Y < 0, delta.ToString());
            Assert.Equal(new SKPoint(cutText.Position.X + delta.X, cutText.Position.Y + delta.Y), clamped.Position);
            Assert.Equal(cutText.Text, clamped.Text);
            Assert.Equal(cutText.FontSize, clamped.FontSize);
            Assert.Equal(cutText.Color, clamped.Color);
            Assert.True(clamped.Bold);
            Assert.Equal(cutText.Background, clamped.Background);
        });
    }

    [Fact]
    public void PicCtrlX_CutsActiveBlock_OrSelectsCutTool_AndMalformedPayloadFallsBackToBitmap()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            var red = new SKColor(0xE5, 0x39, 0x35);
            var blue = new SKColor(0x1E, 0x88, 0xE5);
            var green = new SKColor(0x43, 0xA0, 0x47);
            Invoke(paint, "NewBlank", 40, 30, SKColors.White);
            Pump();
            var state = (PaintState)Get(paint, "State")!;
            state.Base.SetPixel(12, 7, red);
            state.Base.SetPixel(19, 14, blue);

            Invoke(paint, "CommitCopy", new SKRectI(10, 5, 20, 15));
            Pump();
            Invoke(paint, "PasteFromClipboard");
            Pump();
            var pasted = Assert.IsType<ImageAnnotation>(
                Assert.Single(((PaintState)Get(paint, "State")!).Annotations));
            Assert.Equal(new SKRect(10, 5, 20, 15), pasted.Rect);
            Assert.Same(pasted, Get(paint, "ActiveBlock"));

            var handleKey = typeof(PaintWorkspace).GetMethod("HandleKey", AnyInstance)!;
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Control | Keys.X })!);
            Pump();
            Assert.Empty(((PaintState)Get(paint, "State")!).Annotations);
            Assert.Null(Get(paint, "ActiveBlock"));
            var blockContent = PaintClipboardContent.Parse(PaintClipboard.ReadPayload());
            Assert.NotNull(blockContent);
            Assert.Equal(PaintClipboardContentType.Region, blockContent!.Type);
            Assert.Equal(40, blockContent.SourceWidth);
            Assert.Equal(30, blockContent.SourceHeight);
            Assert.Equal(new SKRectI(10, 5, 20, 15), blockContent.Region);
            Assert.NotNull(blockContent.Bitmap);
            Assert.Equal(red, blockContent.Bitmap!.GetPixel(2, 2));
            Assert.Equal(blue, blockContent.Bitmap.GetPixel(9, 9));
            blockContent.Bitmap.Dispose();

            Invoke(paint, "Undo");
            Pump();
            Assert.Single(((PaintState)Get(paint, "State")!).Annotations);
            Assert.Null(Get(paint, "ActiveBlock"));

            Invoke(paint, "SetTool", PaintTool.Pen);
            Pump();
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Control | Keys.X })!);
            Pump();
            Assert.Equal(PaintTool.Cut, (PaintTool)Get(paint, "Tool")!);

            // A malformed rich payload falls back to the plain bitmap on the clipboard.
            using var fallback = MakeBitmap(3, 2, green);
            PaintClipboard.SetImage(fallback, "{not-valid-json");
            Invoke(paint, "PasteFromClipboard");
            Pump();
            state = (PaintState)Get(paint, "State")!;
            Assert.Equal(43, state.Width);
            Assert.Equal(30, state.Height);
            var appended = Assert.IsType<ImageAnnotation>(Get(paint, "ActiveBlock"));
            Assert.Equal(new SKRect(40, 0, 43, 2), appended.Rect);
            using (var flat = PaintRenderer.Flatten(state))
                Assert.Equal(green, flat.GetPixel(41, 1));
        });
    }

    private static void ClickAt(PaintWorkspace paint, Control canvas, float imageX, float imageY)
    {
        var offset = (SKPoint)canvas.GetType().GetField("_offset", AnyInstance)!.GetValue(canvas)!;
        var zoom = (float)canvas.GetType().GetField("_zoom", AnyInstance)!.GetValue(canvas)!;
        var point = new Point(
            (int)MathF.Round(offset.X + imageX * zoom),
            (int)MathF.Round(offset.Y + imageY * zoom));
        SendMouse(canvas, "OnMouseDown", MouseButtons.Left, point);
        SendMouse(canvas, "OnMouseUp", MouseButtons.Left, point);
    }

    private static SKBitmap MakeBitmap(int width, int height, SKColor color)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp)) canvas.Clear(color);
        return bmp;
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

    private static void SendMouse(Control target, string method, MouseButtons button, Point p)
    {
        var m = target.GetType().GetMethod(method, AnyInstance, null, new[] { typeof(MouseEventArgs) }, null)!;
        var clicks = method == "OnMouseMove" ? 0 : 1;
        m.Invoke(target, new object[] { new MouseEventArgs(button, clicks, p.X, p.Y, 0) });
    }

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
