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
    public void PicPasteStaysPending_ArrangesLeftToRight_SelectMoveResizeAndConfirm()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            using var firstBmp = MakeBitmap(60, 40, new SKColor(0x1E, 0x88, 0xE5));
            PaintClipboard.SetImage(firstBmp);
            Invoke(paint, "PasteFromClipboard");
            Pump();
            Assert.Equal(1, WindowCount(paint));
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            Assert.True((bool)Get(paint, "Dirty"));
            Assert.False((bool)Get(paint, "CanUndo"));
            Assert.Equal(Loc.T("Pasted picture"), Get(paint, "Title"));
            var placeholder = (PaintState)Get(paint, "State")!;
            Assert.Equal(1, placeholder.Width);
            Assert.Equal(1, placeholder.Height);
            Assert.Empty(placeholder.Annotations);
            Assert.Null(Get(paint, "ActiveBlock"));
            var blocks = PendingBlocks(paint);
            var first = Assert.Single(blocks);
            Assert.Equal(new SKRect(0, 0, 60, 40), first.Rect);
            Assert.Same(first, Get(paint, "SelectedPendingBlock"));

            using var secondBmp = MakeBitmap(40, 30, new SKColor(0x43, 0xA0, 0x47));
            PaintClipboard.SetImage(secondBmp);
            Invoke(paint, "PasteFromClipboard");
            Pump();
            Assert.Equal(1, WindowCount(paint));
            blocks = PendingBlocks(paint);
            Assert.Equal(2, blocks.Length);
            Assert.Equal(new SKRect(0, 0, 60, 40), blocks[0].Rect);
            Assert.Equal(new SKRect(60, 0, 100, 30), blocks[1].Rect);
            Assert.Same(blocks[1], Get(paint, "SelectedPendingBlock"));
            Assert.Same(placeholder, Get(paint, "State"));
            Assert.False((bool)Get(paint, "CanUndo"));
            Assert.Equal(new SKRectI(0, 0, 100, 40), (SKRectI)Get(paint, "PastePreviewBounds"));
            Assert.Equal(1f, CanvasZoom(canvas));

            // Clicking another pending picture selects it, then dragging moves just that picture.
            SendMouse(canvas, "OnMouseMove", MouseButtons.None, CssPoint(canvas, 30, 20));
            Assert.Same(Cursors.SizeAll, canvas.Cursor);
            DragPixels(canvas, CssPoint(canvas, 30, 20), 4, 6);
            blocks = PendingBlocks(paint);
            Assert.Same(blocks[0], Get(paint, "SelectedPendingBlock"));
            Assert.Equal(new SKRect(4, 6, 64, 46), blocks[0].Rect);
            Assert.Equal(new SKRect(60, 0, 100, 30), blocks[1].Rect);

            DragPixels(canvas, CssPoint(canvas, 80, 15), 10, 20);
            blocks = PendingBlocks(paint);
            Assert.Same(blocks[1], Get(paint, "SelectedPendingBlock"));
            Assert.Equal(new SKRect(70, 20, 110, 50), blocks[1].Rect);
            Assert.Equal(new SKRect(4, 6, 64, 46), blocks[0].Rect);
            Assert.Same(placeholder, Get(paint, "State"));

            // Drag edges and stretch corners of the selected picture freely.
            SendMouse(canvas, "OnMouseMove", MouseButtons.None, CssPoint(canvas, 110, 35));
            Assert.Same(Cursors.SizeWE, canvas.Cursor);
            DragPixels(canvas, CssPoint(canvas, 110, 35), 20, 0);
            Assert.Equal(new SKRect(70, 20, 130, 50), SelectedPendingRect(paint));
            SendMouse(canvas, "OnMouseMove", MouseButtons.None, CssPoint(canvas, 100, 50));
            Assert.Same(Cursors.SizeNS, canvas.Cursor);
            DragPixels(canvas, CssPoint(canvas, 100, 50), 0, 15);
            Assert.Equal(new SKRect(70, 20, 130, 65), SelectedPendingRect(paint));
            SendMouse(canvas, "OnMouseMove", MouseButtons.None, CssPoint(canvas, 70, 20));
            Assert.Same(Cursors.SizeNWSE, canvas.Cursor);
            DragPixels(canvas, CssPoint(canvas, 70, 20), -10, -10);
            Assert.Equal(new SKRect(60, 10, 130, 65), SelectedPendingRect(paint));
            Assert.Equal(new SKRect(4, 6, 64, 46), PendingBlocks(paint)[0].Rect);
            Assert.Equal(new SKRectI(0, 0, 130, 65), (SKRectI)Get(paint, "PastePreviewBounds"));
            Assert.Same(placeholder, Get(paint, "State"));
            Assert.False((bool)Get(paint, "CanUndo"));

            // Nothing reaches the canvas until OK is clicked.
            canvas.Refresh();
            Pump();
            var okRect = (RectangleF)canvas.GetType().GetField("_pasteConfirmRect", AnyInstance)!.GetValue(canvas)!;
            Assert.False(okRect.IsEmpty);
            ClickCss(canvas, okRect);
            Pump();
            Assert.False((bool)Get(paint, "HasPendingPaste"));
            Assert.Empty(PendingBlocks(paint));
            Assert.False((bool)Get(paint, "CanUndo"));
            Assert.True((bool)Get(paint, "Dirty"));
            Assert.Null(Get(paint, "ActiveBlock"));
            var state = (PaintState)Get(paint, "State")!;
            Assert.Equal(130, state.Width);
            Assert.Equal(65, state.Height);
            Assert.Empty(state.Annotations);
            Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), state.Base.GetPixel(10, 10));
            Assert.Equal(0, state.Base.GetPixel(0, 0).Alpha);
            Assert.Equal(0, state.Base.GetPixel(60, 5).Alpha);
            Assert.Equal(new SKColor(0x43, 0xA0, 0x47), state.Base.GetPixel(62, 12));
            Assert.Equal(new SKColor(0x43, 0xA0, 0x47), state.Base.GetPixel(65, 15));
            Assert.Equal(new SKColor(0x43, 0xA0, 0x47), state.Base.GetPixel(125, 60));
        });
    }

    [Fact]
    public void PicPasteIntoExistingPicture_IsPending_ConfirmIsSingleUndoStep_AndCancelDiscards()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            Invoke(paint, "NewBlank", 40, 30, SKColors.White);
            Pump();
            var original = (PaintState)Get(paint, "State")!;
            var red = new SKColor(0xE5, 0x39, 0x35);
            var green = new SKColor(0x43, 0xA0, 0x47);
            using var redBmp = MakeBitmap(20, 15, red);
            PaintClipboard.SetImage(redBmp);
            Invoke(paint, "PasteFromClipboard");
            Pump();
            using var greenBmp = MakeBitmap(10, 10, green);
            PaintClipboard.SetImage(greenBmp);
            Invoke(paint, "PasteFromClipboard");
            Pump();
            Assert.Same(original, Get(paint, "State"));
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            Assert.False((bool)Get(paint, "CanUndo"));
            var blocks = PendingBlocks(paint);
            Assert.Equal(new[] { new SKRect(40, 0, 60, 15), new SKRect(60, 0, 70, 10) },
                blocks.Select(b => b.Rect).ToArray());
            Assert.Equal(new SKRectI(0, 0, 70, 30), (SKRectI)Get(paint, "PastePreviewBounds"));

            // Enter confirms all pending pictures as one canvas state.
            var handleKey = typeof(PaintWorkspace).GetMethod("HandleKey", AnyInstance)!;
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Enter })!);
            Pump();
            Assert.False((bool)Get(paint, "HasPendingPaste"));
            var composed = (PaintState)Get(paint, "State")!;
            Assert.NotSame(original, composed);
            Assert.Equal(70, composed.Width);
            Assert.Equal(30, composed.Height);
            Assert.Empty(composed.Annotations);
            Assert.Equal(SKColors.White, composed.Base.GetPixel(0, 0));
            Assert.Equal(red, composed.Base.GetPixel(45, 5));
            Assert.Equal(green, composed.Base.GetPixel(65, 5));
            Assert.True((bool)Get(paint, "CanUndo"));

            Invoke(paint, "Undo");
            Pump();
            Assert.Same(original, Get(paint, "State"));
            Assert.Null(Get(paint, "ActiveBlock"));
            Invoke(paint, "Redo");
            Pump();
            Assert.Same(composed, Get(paint, "State"));

            // Cancel discards the pending pictures, including preview moves, and leaves the picture alone.
            using var blueBmp = MakeBitmap(12, 8, new SKColor(0x1E, 0x88, 0xE5));
            PaintClipboard.SetImage(blueBmp);
            Invoke(paint, "PasteFromClipboard");
            Pump();
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            Assert.Equal(new SKRect(70, 0, 82, 8), PendingBlocks(paint)[0].Rect);
            DragPixels(canvas, CssPoint(canvas, 76, 4), 5, 7);
            Assert.Equal(new SKRect(75, 7, 87, 15), PendingBlocks(paint)[0].Rect);
            canvas.Refresh();
            Pump();
            var cancelRect = (RectangleF)canvas.GetType().GetField("_pasteCancelRect", AnyInstance)!.GetValue(canvas)!;
            Assert.False(cancelRect.IsEmpty);
            ClickCss(canvas, cancelRect);
            Pump();
            Assert.False((bool)Get(paint, "HasPendingPaste"));
            Assert.Same(composed, Get(paint, "State"));
            Assert.True((bool)Get(paint, "Dirty"));

            // Esc also cancels without touching history.
            PaintClipboard.SetImage(blueBmp);
            Invoke(paint, "PasteFromClipboard");
            Pump();
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            Assert.True((bool)handleKey.Invoke(paint, new object[] { Keys.Escape })!);
            Pump();
            Assert.False((bool)Get(paint, "HasPendingPaste"));
            Assert.Same(composed, Get(paint, "State"));
            Assert.True((bool)Get(paint, "CanUndo"));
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
    public void PicTextStaysAnObjectUntilBaked_AndCapturesGetUniqueNames()
    {
        RunWithPaint((form, paint, canvas, _) =>
        {
            // Two captures must not share a name, or saving the second overwrites the first.
            Invoke(paint, "OpenCapturedImage", MakeBitmap(6, 4, SKColors.White));
            Pump();
            Assert.Equal("截图.png", (string)Get(paint, "Title")!);
            Invoke(paint, "OpenCapturedImage", MakeBitmap(6, 4, SKColors.White));
            Pump();
            Assert.Equal("截图2.png", (string)Get(paint, "Title")!);
            Assert.Equal(2, WindowCount(paint));

            paint.NewPicture();
            Pump();
            paint.ActualSize();
            Pump();
            paint.SetTool(PaintTool.Text);
            var id = Guid.NewGuid();
            paint.CommitAnnotation(new TextAnnotation(new SKPoint(20, 30), "尺寸备注", 24, SKColors.Black, Id: id));
            Pump();
            var state = (PaintState)Get(paint, "State")!;
            var placed = Assert.IsType<TextAnnotation>(Assert.Single(state.Annotations));
            Assert.Equal(id, placed.Id);
            var frame = AnnotationGeometry.Bounds(placed);

            // Clicking the words with the text tool selects the block instead of drawing new text.
            var body = CssPoint(canvas, frame.Left + 10, frame.Top + 10);
            SendMouse(canvas, "OnMouseDown", MouseButtons.Left, body);
            SendMouse(canvas, "OnMouseUp", MouseButtons.Left, body);
            Pump();
            Assert.Same(placed, Get(paint, "ActiveText"));

            // Dragging the block moves it, and it keeps its identity and stays an annotation.
            DragPixels(canvas, body, 10, 8);
            state = (PaintState)Get(paint, "State")!;
            var moved = Assert.IsType<TextAnnotation>(Assert.Single(state.Annotations));
            Assert.Equal(id, moved.Id);
            Assert.Equal(new SKPoint(30, 38), moved.Position);
            Assert.Same(moved, Get(paint, "ActiveText"));

            paint.SetActiveTextColor(SKColors.Red);
            state = (PaintState)Get(paint, "State")!;
            var recoloured = Assert.IsType<TextAnnotation>(Assert.Single(state.Annotations));
            Assert.Equal(SKColors.Red, recoloured.Color);
            Assert.Equal(new SKPoint(30, 38), recoloured.Position);

            // Only the bake button turns the block into pixels; the annotation is gone afterwards.
            canvas.Invalidate();
            Pump();
            var bakeRect = (RectangleF)typeof(PaintCanvas).GetField("_textFlattenRect", AnyInstance)!
                .GetValue(canvas)!;
            Assert.NotEqual(RectangleF.Empty, bakeRect);
            var bakedArea = SKRectI.Round(AnnotationGeometry.Bounds(recoloured));
            Assert.Equal(0, PaintedPixels(state.Base, bakedArea));
            ClickCss(canvas, bakeRect);
            Pump();
            state = (PaintState)Get(paint, "State")!;
            Assert.Empty(state.Annotations);
            Assert.Null(Get(paint, "ActiveText"));
            Assert.True(PaintedPixels(state.Base, bakedArea) > 0);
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
            Assert.True((bool)Get(paint, "HasPendingPaste"));
            var pending = Assert.IsType<ImageAnnotation>(Get(paint, "SelectedPendingBlock"));
            Assert.Equal(new SKRect(3, 0, 5, 2), pending.Rect);
            Assert.Equal(3, ((PaintState)Get(paint, "State")!).Width);
            Invoke(paint, "ConfirmPaste");
            Pump();
            state = (PaintState)Get(paint, "State")!;
            Assert.Equal(5, state.Width);
            Assert.Equal(4, state.Height);
            Assert.Empty(state.Annotations);
            Assert.Null(Get(paint, "ActiveBlock"));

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
    {        var path = Path.Combine(dir, "sample.png");
        using var bmp = MakeBitmap(5, 4, new SKColor(0xFB, 0x8C, 0x00));
        File.WriteAllBytes(path, ImageCodec.Encode(bmp, BkCad.Imaging.ImageFormat.Png, 100));
        return path;
    }

    private static int PaintedPixels(SKBitmap bmp, SKRectI area)
    {
        var count = 0;
        for (var y = area.Top; y < area.Bottom; y++)
        for (var x = area.Left; x < area.Right; x++)
            if (bmp.GetPixel(x, y) != SKColors.White) count++;
        return count;
    }

    private static object? Invoke(object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, AnyInstance)!.Invoke(target, args);

    private static object Get(object target, string property) =>
        target.GetType().GetProperty(property, AnyInstance)!.GetValue(target)!;

    private static int WindowCount(PaintWorkspace paint) =>
        ((ICollection)typeof(PaintWorkspace).GetField("_windows", AnyInstance)!.GetValue(paint)!).Count;

    private static ImageAnnotation[] PendingBlocks(PaintWorkspace paint) =>
        ((IEnumerable)Get(paint, "PendingPasteBlocks")).Cast<ImageAnnotation>().ToArray();

    private static SKRect SelectedPendingRect(PaintWorkspace paint) =>
        Assert.IsType<ImageAnnotation>(Get(paint, "SelectedPendingBlock")).Rect;

    private static SKPoint CanvasOffset(Control canvas) =>
        (SKPoint)canvas.GetType().GetField("_offset", AnyInstance)!.GetValue(canvas)!;

    private static float CanvasZoom(Control canvas) =>
        (float)canvas.GetType().GetField("_zoom", AnyInstance)!.GetValue(canvas)!;

    private static Point CssPoint(Control canvas, float ix, float iy)
    {
        var offset = CanvasOffset(canvas);
        var zoom = CanvasZoom(canvas);
        return new Point((int)MathF.Round(offset.X + ix * zoom), (int)MathF.Round(offset.Y + iy * zoom));
    }

    private static void DragPixels(Control canvas, Point start, int dx, int dy)
    {
        var end = new Point(start.X + dx, start.Y + dy);
        SendMouse(canvas, "OnMouseDown", MouseButtons.Left, start);
        SendMouse(canvas, "OnMouseMove", MouseButtons.Left, new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2));
        SendMouse(canvas, "OnMouseMove", MouseButtons.Left, end);
        SendMouse(canvas, "OnMouseUp", MouseButtons.Left, end);
        Pump();
    }

    private static void ClickCss(Control canvas, RectangleF rect)
    {
        var p = new Point((int)MathF.Round(rect.X + rect.Width / 2f), (int)MathF.Round(rect.Y + rect.Height / 2f));
        SendMouse(canvas, "OnMouseDown", MouseButtons.Left, p);
        SendMouse(canvas, "OnMouseUp", MouseButtons.Left, p);
    }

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
