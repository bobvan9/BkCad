using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Paint;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;
using Drawing = BkCad.Core.Drawing;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class PaintCanvasToolsTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void PicSecondPaste_ExtendsCanvasToRight_AndMoveIconMovesBlock()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            using var first = MakeBitmap(4, 3, new SKColor(0x1E, 0x88, 0xE5));
            PaintClipboard.SetImage(first);
            Invoke(paint, "PasteFromClipboard");
            Pump();
            Assert.Equal(1, WindowCount(paint));
            var state = (PaintState)Get(paint, "State")!;
            Assert.Equal(4, state.Width);
            Assert.Equal(3, state.Height);
            Assert.Null(Get(paint, "ActiveBlock"));

            using var second = MakeBitmap(3, 2, new SKColor(0x43, 0xA0, 0x47));
            PaintClipboard.SetImage(second);
            Invoke(paint, "PasteFromClipboard");
            Pump();

            Assert.Equal(1, WindowCount(paint));
            Assert.True((bool)Get(paint, "Dirty"));
            state = (PaintState)Get(paint, "State")!;
            Assert.Equal(7, state.Width);
            Assert.Equal(3, state.Height);
            var block = Assert.IsType<ImageAnnotation>(Get(paint, "ActiveBlock"));
            Assert.Equal(new SKRect(4, 0, 7, 2), block.Rect);
            using (var flat = PaintRenderer.Flatten(state))
            {
                Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), flat.GetPixel(1, 1));
                Assert.Equal(new SKColor(0x43, 0xA0, 0x47), flat.GetPixel(4, 0));
                Assert.Equal(new SKColor(0x43, 0xA0, 0x47), flat.GetPixel(6, 1));
                Assert.Equal(0, flat.GetPixel(4, 2).Alpha);
            }

            var offset = (SKPoint)canvas.GetType().GetField("_offset", AnyInstance)!.GetValue(canvas)!;
            var zoom = (float)canvas.GetType().GetField("_zoom", AnyInstance)!.GetValue(canvas)!;
            var blockCss = new RectangleF(offset.X + 4 * zoom, offset.Y, 3 * zoom, 2 * zoom);
            var iconX = MathF.Max(blockCss.Left + 5, blockCss.Right - 24 - 5);
            var iconY = blockCss.Top + 5;
            var start = new Point((int)MathF.Round(iconX + 12), (int)MathF.Round(iconY + 12));
            var mid = new Point((int)MathF.Round(start.X - 1.5f * zoom), (int)MathF.Round(start.Y + 0.5f * zoom));
            var end = new Point((int)MathF.Round(start.X - 3 * zoom), (int)MathF.Round(start.Y + 1 * zoom));

            SendMouse(canvas, "OnMouseMove", MouseButtons.None, start);
            Assert.Same(Cursors.SizeAll, canvas.Cursor);
            SendMouse(canvas, "OnMouseDown", MouseButtons.Left, start);
            SendMouse(canvas, "OnMouseMove", MouseButtons.Left, mid);
            SendMouse(canvas, "OnMouseMove", MouseButtons.Left, end);
            SendMouse(canvas, "OnMouseUp", MouseButtons.Left, end);
            Pump();

            block = Assert.IsType<ImageAnnotation>(Get(paint, "ActiveBlock"));
            Assert.Equal(new SKRect(1, 1, 4, 3), block.Rect);
            state = (PaintState)Get(paint, "State")!;
            using (var moved = PaintRenderer.Flatten(state))
            {
                Assert.Equal(new SKColor(0x43, 0xA0, 0x47), moved.GetPixel(1, 1));
                Assert.Equal(new SKColor(0x43, 0xA0, 0x47), moved.GetPixel(3, 2));
                Assert.Equal(0, moved.GetPixel(4, 0).Alpha);
            }

            Invoke(paint, "Undo");
            Pump();
            block = Assert.IsType<ImageAnnotation>(Get(paint, "ActiveBlock"));
            Assert.Equal(new SKRect(4, 0, 7, 2), block.Rect);

            Invoke(paint, "Redo");
            Pump();
            block = Assert.IsType<ImageAnnotation>(Get(paint, "ActiveBlock"));
            Assert.Equal(new SKRect(1, 1, 4, 3), block.Rect);
        });
    }

    [Fact]
    public void PicCanvasResizeHandles_ResizeFromEveryEdgeAndCorner_WithUndo()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            Invoke(paint, "NewBlank", 10, 8, SKColors.White);
            Pump();
            var initial = (PaintState)Get(paint, "State")!;
            var marker = new SKColor(0xE5, 0x39, 0x35);
            initial.Base.SetPixel(2, 2, marker);

            var offset = (SKPoint)canvas.GetType().GetField("_offset", AnyInstance)!.GetValue(canvas)!;
            var zoom = (float)canvas.GetType().GetField("_zoom", AnyInstance)!.GetValue(canvas)!;
            Point Css(float x, float y) => new(
                (int)MathF.Round(offset.X + x * zoom), (int)MathF.Round(offset.Y + y * zoom));

            void Drag(float hx, float hy, int dxPx, int dyPx, int width, int height, int markerX, int markerY)
            {
                var start = Css(hx, hy);
                var end = new Point(start.X + (int)MathF.Round(dxPx * zoom), start.Y + (int)MathF.Round(dyPx * zoom));
                SendMouse(canvas, "OnMouseDown", MouseButtons.Left, start);
                SendMouse(canvas, "OnMouseMove", MouseButtons.Left,
                    new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2));
                SendMouse(canvas, "OnMouseMove", MouseButtons.Left, end);
                SendMouse(canvas, "OnMouseUp", MouseButtons.Left, end);
                Pump();
                var state = (PaintState)Get(paint, "State")!;
                Assert.Equal(width, state.Width);
                Assert.Equal(height, state.Height);
                Assert.Equal(marker, state.Base.GetPixel(markerX, markerY));
                Assert.True((bool)Get(paint, "CanUndo"));
                Invoke(paint, "Undo");
                Pump();
                Assert.Same(initial, Get(paint, "State"));
            }

            SendMouse(canvas, "OnMouseMove", MouseButtons.None, Css(10, 4));
            Assert.Same(Cursors.SizeWE, canvas.Cursor);
            SendMouse(canvas, "OnMouseMove", MouseButtons.None, Css(0, 0));
            Assert.Same(Cursors.SizeNWSE, canvas.Cursor);
            SendMouse(canvas, "OnMouseMove", MouseButtons.None, Css(10, 0));
            Assert.Same(Cursors.SizeNESW, canvas.Cursor);

            Drag(10, 4, 2, 0, 12, 8, 2, 2);
            Drag(0, 4, -2, 0, 12, 8, 4, 2);
            Drag(5, 8, 0, 2, 10, 10, 2, 2);
            Drag(5, 0, 0, -2, 10, 10, 2, 4);
            Drag(0, 0, -2, -2, 12, 10, 4, 4);
            Drag(10, 0, 2, -2, 12, 10, 2, 4);
            Drag(0, 8, -2, 2, 12, 10, 4, 2);
            Drag(10, 8, 2, 2, 12, 10, 2, 2);

            Drag(10, 4, -4, 0, 6, 8, 2, 2);
            Drag(0, 4, 2, 0, 8, 8, 0, 2);
        });
    }

    [Fact]
    public void PicNewPicture_CreatesDefault1200x800WithoutDialog()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            paint.NewPicture();
            Pump();

            var state = (PaintState)Get(paint, "State")!;
            Assert.Equal(1200, state.Width);
            Assert.Equal(800, state.Height);
            Assert.Equal(SKColors.White, state.Base.GetPixel(0, 0));
            Assert.Equal(1, WindowCount(paint));
            Assert.False((bool)Get(paint, "Viewing")!);
            Assert.Equal("未命名.png", (string)Get(paint, "Title")!);
        });
    }

    [Fact]
    public void PicContextMenu_OffersCommands_AndRightClickOpensIt()
    {
        RunWithPaint((form, paint, canvas, fileDir) =>
        {
            var build = typeof(PaintWorkspace).GetMethod("BuildCanvasContextMenu", AnyInstance)!;
            List<MenuItem> Items() => (List<MenuItem>)build.Invoke(paint, null)!;
            string[] Labels() => Items().Where(item => !item.Separator).Select(item => item.Label!).ToArray();

            Assert.Equal(new[] { "粘贴", "打开图片...", "新建图片" }, Labels());

            var point = new Point(300, 220);
            SendMouse(canvas, "OnMouseDown", MouseButtons.Right, point);
            SendMouse(canvas, "OnMouseMove", MouseButtons.Right, point);
            SendMouse(canvas, "OnMouseUp", MouseButtons.Right, point);
            Pump();
            try
            {
                var open = (IList)typeof(MenuPopup).GetField("Open", BindingFlags.Static | BindingFlags.NonPublic)!
                    .GetValue(null)!;
                Assert.NotEmpty(open);
                var popup = open[open.Count - 1]!;
                var popupItems = (List<MenuItem>)popup.GetType().GetField("_items", AnyInstance)!
                    .GetValue(popup)!;
                Assert.Equal(new[] { "粘贴", "打开图片...", "新建图片" },
                    popupItems.Where(item => !item.Separator).Select(item => item.Label!).ToArray());
            }
            finally
            {
                MenuPopup.CloseAllMenus();
            }

            Invoke(paint, "NewBlank", 4, 3, SKColors.White);
            Pump();
            Assert.Equal(new[]
            {
                "粘贴", "复制", "剪切", "保存", "另存为...",
                "向左旋转 90°", "向右旋转 90°", "按角度旋转...", "水平翻转", "垂直翻转",
                "调整图片大小...", "放大", "缩小", "适应窗口", "实际大小",
            }, Labels());
            var items = Items();
            var save = items.Single(item => item.Label == "保存");
            var saveAs = items.Single(item => item.Label == "另存为...");
            Assert.Equal("Ctrl+S", save.Shortcut);
            Assert.Equal("Ctrl+Shift+S", saveAs.Shortcut);

            var cut = items.Single(item => item.Label == "剪切");
            Assert.False(cut.Disabled);
            cut.Action!();
            Assert.Equal(PaintTool.Cut, (PaintTool)Get(paint, "Tool")!);

            items.Single(item => item.Label == "向右旋转 90°").Action!();
            Pump();
            var state = (PaintState)Get(paint, "State")!;
            Assert.Equal(3, state.Width);
            Assert.Equal(4, state.Height);

            items.Single(item => item.Label == "复制").Action!();
            using (var copied = PaintClipboard.ReadBitmap())
            {
                Assert.NotNull(copied);
                Assert.Equal(3, copied!.Width);
                Assert.Equal(4, copied.Height);
            }

            using var block = MakeBitmap(2, 2, new SKColor(0x43, 0xA0, 0x47));
            PaintClipboard.SetImage(block);
            items.Single(item => item.Label == "粘贴").Action!();
            Pump();
            state = (PaintState)Get(paint, "State")!;
            Assert.Equal(5, state.Width);
            Assert.Equal(4, state.Height);
            Assert.IsType<ImageAnnotation>(Get(paint, "ActiveBlock"));

            // Opened files are view-only: editing entries stay visible but disabled, while quarter turns rotate the view.
            var samplePath = WriteSamplePng(fileDir);
            Invoke(paint, "OpenPath", samplePath);
            Pump();
            Assert.True((bool)Get(paint, "Viewing"));
            var sampleState = Get(paint, "State");
            var viewing = Items();
            Assert.True(viewing.Single(item => item.Label == "保存").Disabled);
            Assert.True(viewing.Single(item => item.Label == "另存为...").Disabled);
            Assert.True(viewing.Single(item => item.Label == "按角度旋转...").Disabled);
            Assert.True(viewing.Single(item => item.Label == "剪切").Disabled);
            Assert.False(viewing.Single(item => item.Label == "向左旋转 90°").Disabled);
            Assert.False(viewing.Single(item => item.Label == "向右旋转 90°").Disabled);
            Assert.False(viewing.Single(item => item.Label == "复制").Disabled);
            Assert.False(viewing.Single(item => item.Label == "粘贴").Disabled);
            viewing.Single(item => item.Label == "向右旋转 90°").Action!();
            Pump();
            Assert.Equal(1, (int)Get(canvas, "ViewRotation"));
            Assert.Same(sampleState, Get(paint, "State"));
            Assert.False((bool)Get(paint, "Dirty"));
            viewing.Single(item => item.Label == "向左旋转 90°").Action!();
            Pump();
            Assert.Equal(0, (int)Get(canvas, "ViewRotation"));
        });
    }

    [Fact]
    public void PicRibbon_CopyAndCutToolsUseLargeButtons()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            var tools = PaintRibbon.Build(paint).Single().Panels.Single(p => p.Title == "Tools");
            Assert.False(tools.Items.Single(i => i.Id == "tool:Copy").Small);
            Assert.False(tools.Items.Single(i => i.Id == "tool:Cut").Small);
            foreach (var tool in new[] { PaintTool.Highlight, PaintTool.Number, PaintTool.Mosaic, PaintTool.Blur, PaintTool.Crop })
                Assert.True(tools.Items.Single(i => i.Id == "tool:" + tool).Small, tool.ToString());

            var firstSmall = tools.Items.FindIndex(i => i.Small);
            Assert.True(firstSmall > 0);
            Assert.All(tools.Items.Take(firstSmall), i => Assert.False(i.Small));
            Assert.All(tools.Items.Skip(firstSmall), i => Assert.True(i.Small));
        });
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
