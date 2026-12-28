using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Paint;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class PictureViewTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void OpeningPictureStartsInViewingMode_EditBringsTheToolsBack()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        var workDir = Path.Combine(root, "files");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(workDir);
        var samplePath = WriteSamplePng(workDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            RunOnSta(
                () => new MainForm(new Drawing(), "Drawing1")
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1280, 800),
                },
                form => RunScenario(form, samplePath));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void CapturedScreenshotOpensEditableInPicWorkspace()
    {
        RunOnSta(
            () => new MainForm(new Drawing(), "Drawing1")
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(20, 20),
                Size = new Size(1280, 800),
            },
            form =>
            {
                form.SetLanguage(Lang.Zh);
                using var capture = new Bitmap(3, 2, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                capture.SetPixel(0, 0, Color.FromArgb(0xE5, 0x39, 0x35));
                capture.SetPixel(2, 1, Color.FromArgb(0x1E, 0x88, 0xE5));
                var image = BkCad.App.Ui.BitmapConversion.ToSKBitmap(capture);

                Assert.True(form.OpenScreenshotImage(image));
                Pump();

                var paint = (PaintWorkspace)typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
                var paintType = paint.GetType();
                var ribbon = (Control)paintType.GetField("_ribbon", AnyInstance)!.GetValue(paint)!;
                var stateProp = paintType.GetProperty("State")!;
                var viewingProp = paintType.GetProperty("Viewing")!;
                var dirtyProp = paintType.GetProperty("Dirty")!;
                var titleProp = paintType.GetProperty("Title")!;

                Assert.True(form.PaintMode);
                Assert.False((bool)viewingProp.GetValue(paint)!);
                Assert.True((bool)dirtyProp.GetValue(paint)!);
                Assert.Equal("截图.png", titleProp.GetValue(paint));
                Assert.True(ribbon.Visible);
                var state = Assert.IsType<PaintState>(stateProp.GetValue(paint));
                Assert.Equal(3, state.Width);
                Assert.Equal(2, state.Height);
                Assert.Equal(new SKColor(0xE5, 0x39, 0x35), state.Base.GetPixel(0, 0));
                Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), state.Base.GetPixel(2, 1));
                Assert.Equal(1, WindowCount(paint));

                var second = new SKBitmap(new SKImageInfo(2, 2, SKColorType.Rgba8888, SKAlphaType.Premul));
                using (var canvas = new SKCanvas(second)) canvas.Clear(new SKColor(0x43, 0xA0, 0x47));
                Assert.True(form.OpenScreenshotImage(second));
                Pump();

                Assert.Equal(2, WindowCount(paint));
                Assert.False((bool)viewingProp.GetValue(paint)!);
                Assert.True((bool)dirtyProp.GetValue(paint)!);
                state = Assert.IsType<PaintState>(stateProp.GetValue(paint));
                Assert.Equal(2, state.Width);
                Assert.Equal(new SKColor(0x43, 0xA0, 0x47), state.Base.GetPixel(1, 1));
            });
    }

    [Fact]
    public void ViewingRotation_ChangesOnlyTheView_ThenAppliesWhenEditing()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        var workDir = Path.Combine(root, "files");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(workDir);
        var firstPath = WriteSamplePng(workDir);
        var secondPath = WriteSamplePng(workDir, "view-sample-2.png");
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            RunOnSta(
                () => new MainForm(new Drawing(), "Drawing1")
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1280, 800),
                },
                form => RunRotationScenario(form, firstPath, secondPath));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void RunRotationScenario(MainForm form, string firstPath, string secondPath)
    {
        form.SetLanguage(Lang.Zh);
        form.SetPaintMode(true);
        Pump();

        var paint = typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
        var paintType = paint.GetType();
        var canvas = (Control)paintType.GetField("_canvas", AnyInstance)!.GetValue(paint)!;
        var stateProp = paintType.GetProperty("State")!;
        var viewingProp = paintType.GetProperty("Viewing")!;
        var dirtyProp = paintType.GetProperty("Dirty")!;
        bool Viewing() => (bool)viewingProp.GetValue(paint)!;

        typeof(MainForm).GetMethod("OpenPath", AnyInstance)!.Invoke(form, new object[] { firstPath });
        Pump();
        Assert.True(Viewing());
        var original = Assert.IsType<PaintState>(stateProp.GetValue(paint));
        var editRect = (RectangleF)Field(canvas, "_editRect")!;
        var leftRect = (RectangleF)Field(canvas, "_rotateLeftRect")!;
        var rightRect = (RectangleF)Field(canvas, "_rotateRightRect")!;
        Assert.True(leftRect.Width > 20 && leftRect.Height > 20, $"Rotate left button was not painted: {leftRect}");
        Assert.True(rightRect.Width > 20 && rightRect.Height > 20, $"Rotate right button was not painted: {rightRect}");
        Assert.True(leftRect.Top >= editRect.Bottom && rightRect.Top >= editRect.Bottom,
            $"Rotate buttons are not below Edit: edit={editRect} left={leftRect} right={rightRect}");
        Assert.True(rightRect.Right <= editRect.Right + 0.5f && rightRect.Right > canvas.Width * 0.6f,
            $"Rotate buttons are not under the top-right Edit button: {rightRect}");

        var rightCenter = new Point((int)MathF.Round(rightRect.X + rightRect.Width / 2),
            (int)MathF.Round(rightRect.Y + rightRect.Height / 2));
        SendMouse(canvas, "OnMouseMove", MouseButtons.None, rightCenter);
        Assert.Equal(1, (int)Field(canvas, "_rotateHover")!);
        Assert.Same(Cursors.Hand, canvas.Cursor);
        SendMouse(canvas, "OnMouseDown", MouseButtons.Left, rightCenter);
        SendMouse(canvas, "OnMouseUp", MouseButtons.Left, rightCenter);
        Pump();

        // Looking at a rotated picture never changes the document or marks it dirty.
        Assert.True(Viewing());
        Assert.Equal(1, (int)Get(canvas, "ViewRotation")!);
        Assert.Same(original, stateProp.GetValue(paint));
        Assert.False((bool)dirtyProp.GetValue(paint)!);

        // The right-click menu offers both quarter turns while viewing.
        List<MenuItem> Menu() => (List<MenuItem>)typeof(PaintWorkspace).GetMethod("BuildCanvasContextMenu", AnyInstance)!
            .Invoke(paint, null)!;
        var viewingMenu = Menu();
        Assert.True(viewingMenu.Single(item => item.Label == "按角度旋转...").Disabled);
        Assert.False(viewingMenu.Single(item => item.Label == "向左旋转 90°").Disabled);
        Assert.False(viewingMenu.Single(item => item.Label == "向右旋转 90°").Disabled);
        viewingMenu.Single(item => item.Label == "向左旋转 90°").Action!();
        Pump();
        Assert.Equal(0, (int)Get(canvas, "ViewRotation")!);
        Menu().Single(item => item.Label == "向右旋转 90°").Action!();
        Pump();
        Assert.Equal(1, (int)Get(canvas, "ViewRotation")!);
        Assert.Same(original, stateProp.GetValue(paint));
        Assert.False((bool)dirtyProp.GetValue(paint)!);

        // Each picture window remembers its own viewing rotation.
        typeof(MainForm).GetMethod("OpenPath", AnyInstance)!.Invoke(form, new object[] { secondPath });
        Pump();
        Assert.True(Viewing());
        Assert.Equal(0, (int)Get(canvas, "ViewRotation")!);
        var activate = paintType.GetMethod("ActivatePath", AnyInstance)!;
        Assert.True((bool)activate.Invoke(paint, new object[] { firstPath })!);
        Pump();
        Assert.True(Viewing());
        Assert.Equal(1, (int)Get(canvas, "ViewRotation")!);
        Assert.Same(original, stateProp.GetValue(paint));

        // Clicking Edit commits the viewed rotation to the picture as one undoable step.
        var editCenter = new Point((int)MathF.Round(editRect.X + editRect.Width / 2),
            (int)MathF.Round(editRect.Y + editRect.Height / 2));
        SendMouse(canvas, "OnMouseDown", MouseButtons.Left, editCenter);
        SendMouse(canvas, "OnMouseUp", MouseButtons.Left, editCenter);
        Pump();
        Assert.False(Viewing());
        Assert.Equal(0, (int)Get(canvas, "ViewRotation")!);
        Assert.True((bool)Get(paint, "CanUndo")!);
        Assert.True((bool)dirtyProp.GetValue(paint)!);
        var rotated = Assert.IsType<PaintState>(stateProp.GetValue(paint));
        Assert.Equal(400, rotated.Width);
        Assert.Equal(640, rotated.Height);
        using (var flat = PaintRenderer.Flatten(rotated))
        {
            Assert.Equal(new SKColor(0x1E, 0x88, 0xE5), flat.GetPixel(215, 460));
            Assert.Equal(new SKColor(0x2E, 0x7D, 0x32), flat.GetPixel(185, 180));
        }
        Invoke(paint, "Undo");
        Pump();
        Assert.Same(original, stateProp.GetValue(paint));
        Assert.False((bool)dirtyProp.GetValue(paint)!);
        Assert.Equal(640, original.Width);
        Assert.Equal(400, original.Height);
    }

    private static void RunScenario(MainForm form, string picturePath)
    {
        form.SetLanguage(Lang.Zh);
        form.SetPaintMode(true);
        Pump();

        var paint = typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
        var paintType = paint.GetType();
        var canvas = (Control)paintType.GetField("_canvas", AnyInstance)!.GetValue(paint)!;
        var ribbon = (Control)paintType.GetField("_ribbon", AnyInstance)!.GetValue(paint)!;
        var status = (Control)paintType.GetField("_status", AnyInstance)!.GetValue(paint)!;
        var tabs = (Control)paintType.GetField("_tabs", AnyInstance)!.GetValue(paint)!;
        var titleProp = paintType.GetProperty("Title")!;
        var viewingProp = paintType.GetProperty("Viewing")!;
        bool Viewing() => (bool)viewingProp.GetValue(paint)!;
        var stateProp = paintType.GetProperty("State")!;
        var dirtyProp = paintType.GetProperty("Dirty")!;
        var toolProp = paintType.GetProperty("Tool")!;
        var colorProp = paintType.GetProperty("Color")!;
        var handleKey = paintType.GetMethod("HandleKey", AnyInstance)!;

        Assert.False(Viewing());

        typeof(MainForm).GetMethod("OpenPath", AnyInstance)!.Invoke(form, new object[] { picturePath });
        Pump();

        // A picture opened from disk starts as the pure viewing page: no ribbon, the canvas
        // fills the workspace, the status bar stays, and the Edit button floats top-right.
        Assert.True(Viewing(), "A picture opened from disk must start in viewing mode");
        Assert.False(ribbon.Visible);
        Assert.True(status.Visible);
        Assert.Equal(0, canvas.Top);
        Assert.Equal(((Control)paint).ClientSize.Height - status.Height, canvas.Bottom);
        var editRect = (RectangleF)canvas.GetType().GetField("_editRect", AnyInstance)!.GetValue(canvas)!;
        Assert.True(editRect.Width > 40 && editRect.Height > 20, $"Edit button was not painted: {editRect}");
        Assert.True(editRect.X > canvas.Width * 0.6f && editRect.Y < 40,
            $"Edit button is not in the top-right corner: {editRect}");

        // The host title bar drops the editing menus and quick tools while viewing.
        var menuText = ReadMenus(form);
        Assert.DoesNotContain("Edit:", menuText);
        Assert.DoesNotContain("Keyboard shortcuts", menuText);
        Assert.Contains("File:[Open picture... | Paste from clipboard | --- | Close picture]", menuText);
        Assert.Contains("View:[Zoom in | Zoom out | --- | Fit to window | Actual size | --- | View mode [x]]", menuText);
        Assert.Contains("Tools:[Upload local config to cloud | Download cloud config | Get WireGuard config for this PC | Reconnect BkCad WireGuard tunnel | Disconnect BkCad WireGuard tunnel | --- | Options...]", menuText);
        Assert.Equal(new[] { "NEW", "OPEN", "CLOSE" }, QuickIds(form));
        AssertPicShortcuts(form, editing: false);

        // Editing is locked: tools, colours, saving and editing keys do nothing.
        var toolType = toolProp.PropertyType;
        var initialTool = toolProp.GetValue(paint);
        var initialColor = colorProp.GetValue(paint);
        Invoke(paint, "SetTool", Enum.Parse(toolType, "Rect"));
        Assert.Equal(initialTool, toolProp.GetValue(paint));
        Invoke(paint, "SetColor", new SKColor(0xE5, 0x39, 0x35));
        Assert.Equal(initialColor, colorProp.GetValue(paint));
        Assert.Equal(false, Invoke(paint, "Save"));
        Assert.Equal(false, Invoke(paint, "SaveAs"));
        Assert.Equal(false, handleKey.Invoke(paint, new object[] { Keys.B }));
        Assert.Equal(initialTool, toolProp.GetValue(paint));
        Assert.Equal(false, handleKey.Invoke(paint, new object[] { Keys.Control | Keys.S }));

        // Dragging the picture pans it instead of painting on it.
        var stateBefore = stateProp.GetValue(paint);
        var offsetField = canvas.GetType().GetField("_offset", AnyInstance)!;
        var offsetBefore = (SKPoint)offsetField.GetValue(canvas)!;
        var down = new Point(200, 150);
        var up = new Point(320, 210);
        SendMouse(canvas, "OnMouseDown", MouseButtons.Left, down);
        SendMouse(canvas, "OnMouseMove", MouseButtons.Left, new Point(260, 180));
        SendMouse(canvas, "OnMouseMove", MouseButtons.Left, up);
        SendMouse(canvas, "OnMouseUp", MouseButtons.Left, up);
        var offsetAfter = (SKPoint)offsetField.GetValue(canvas)!;
        Assert.InRange(Math.Abs(offsetAfter.X - offsetBefore.X - (up.X - down.X)), 0f, 3f);
        Assert.InRange(Math.Abs(offsetAfter.Y - offsetBefore.Y - (up.Y - down.Y)), 0f, 3f);
        Assert.Same(stateBefore, stateProp.GetValue(paint));
        Assert.False((bool)dirtyProp.GetValue(paint)!);

        // Hovering the Edit button highlights it; clicking it brings the tools back.
        var editCenter = new Point(
            (int)MathF.Round(editRect.X + editRect.Width / 2),
            (int)MathF.Round(editRect.Y + editRect.Height / 2));
        SendMouse(canvas, "OnMouseMove", MouseButtons.None, editCenter);
        Assert.True((bool)canvas.GetType().GetField("_editHover", AnyInstance)!.GetValue(canvas)!);
        Assert.Same(Cursors.Hand, canvas.Cursor);
        SendMouse(canvas, "OnMouseMove", MouseButtons.None, new Point(60, 300));
        Assert.False((bool)canvas.GetType().GetField("_editHover", AnyInstance)!.GetValue(canvas)!);

        SendMouse(canvas, "OnMouseDown", MouseButtons.Left, editCenter);
        SendMouse(canvas, "OnMouseUp", MouseButtons.Left, editCenter);
        Pump();

        Assert.False(Viewing(), "Clicking Edit must leave viewing mode");
        Assert.True(ribbon.Visible);
        Assert.Equal(ribbon.Height, canvas.Top);
        var editingMenus = ReadMenus(form);
        Assert.Contains("Edit:", editingMenus);
        Assert.DoesNotContain("Keyboard shortcuts", editingMenus);
        Assert.Contains("New picture", editingMenus);
        Assert.Contains("Save picture as...", editingMenus);
        Assert.DoesNotContain("View mode [x]", editingMenus);
        Assert.Equal(new[] { "NEW", "OPEN", "CLOSE", "SAVE", "UNDO", "REDO" }, QuickIds(form));
        Assert.Same(stateBefore, stateProp.GetValue(paint));
        Assert.False((bool)dirtyProp.GetValue(paint)!);
        AssertPicShortcuts(form, editing: true);

        var rectTool = Enum.Parse(toolType, "Rect");
        Invoke(paint, "SetTool", rectTool);
        Assert.Equal("Rect", toolProp.GetValue(paint)!.ToString());
        foreach (var key in new[] { Keys.B, Keys.F, Keys.Oemplus })
            Assert.Equal(false, handleKey.Invoke(paint, new object[] { key }));
        Assert.Equal("Rect", toolProp.GetValue(paint)!.ToString());

        // Editing keeps the configured undo, redo, save and save-as shortcuts alive.
        Assert.Equal(true, handleKey.Invoke(paint, new object[] { Keys.Control | Keys.Z }));
        Assert.Equal(true, handleKey.Invoke(paint, new object[] { Keys.Control | Keys.Y }));
        Assert.Equal(true, handleKey.Invoke(paint, new object[] { Keys.Control | Keys.Shift | Keys.Z }));
        Assert.Equal(true, handleKey.Invoke(paint, new object[] { Keys.Control | Keys.S }));

        // The host View mode command re-enters the viewer, and Escape leaves it.
        Invoke(paint, "SetViewing", true);
        Pump();
        Assert.True(Viewing());
        Assert.False(ribbon.Visible);
        Assert.Equal(true, handleKey.Invoke(paint, new object[] { Keys.Escape }));
        Assert.False(Viewing());
        Assert.True(ribbon.Visible);

        // A new blank picture opens in a window of its own, leaving the picture window
        // untouched; the tab strip appears above the canvas.
        Assert.False(tabs.Visible);
        Invoke(paint, "NewBlank", 320, 200, SKColors.White);
        Pump();
        Assert.False(Viewing());
        Assert.True(ribbon.Visible);
        Assert.True(tabs.Visible);
        Assert.Equal(ribbon.Height + tabs.Height, canvas.Top);
        Assert.Equal("未命名.png", titleProp.GetValue(paint));
        Assert.Contains("Edit:", ReadMenus(form));

        // Closing the blank window brings the picture window back as it was left.
        Invoke(paint, "CloseDocument");
        Pump();
        Assert.False(tabs.Visible);
        Assert.False(Viewing());
        Assert.True(ribbon.Visible);
        Assert.Equal(ribbon.Height, canvas.Top);
        Assert.Equal("view-sample.png", titleProp.GetValue(paint));
        Assert.Contains("Edit:", ReadMenus(form));

        // Closing the last window returns to the start screen.
        Invoke(paint, "CloseDocument");
        Pump();
        Assert.False(Viewing());
        Assert.False(ribbon.Visible);
        Assert.False(status.Visible);
        Assert.False(tabs.Visible);
        Assert.DoesNotContain("View mode [x]", ReadMenus(form));
    }

    private static object? Invoke(object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, AnyInstance)!.Invoke(target, args);

    private static object? Get(object target, string property) =>
        target.GetType().GetProperty(property, AnyInstance)!.GetValue(target);

    private static object? Field(object target, string field) =>
        target.GetType().GetField(field, AnyInstance)!.GetValue(target);

    private static int WindowCount(PaintWorkspace paint) =>
        ((ICollection)typeof(PaintWorkspace).GetField("_windows", AnyInstance)!.GetValue(paint)!).Count;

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

    private static string ReadMenus(MainForm form)
    {
        var menus = (Array)typeof(MainForm).GetMethod("PicTitleMenus", AnyInstance)!.Invoke(form, null)!;
        var parts = new List<string>();
        foreach (var entry in menus)
        {
            var et = entry!.GetType();
            var menuLabel = (string)et.GetField("Item1")!.GetValue(entry)!;
            var factory = (Delegate)et.GetField("Item2")!.GetValue(entry)!;
            var items = (IEnumerable)factory.DynamicInvoke()!;
            var labels = new List<string>();
            foreach (var it in items)
            {
                var t = it!.GetType();
                if ((bool)t.GetField("Separator")!.GetValue(it)!) { labels.Add("---"); continue; }
                var label = (string?)t.GetField("Label")!.GetValue(it) ?? "?";
                if ((bool)t.GetField("Checked")!.GetValue(it)!) label += " [x]";
                labels.Add(label);
            }
            parts.Add(menuLabel + ":[" + string.Join(" | ", labels) + "]");
        }
        return string.Join(" ", parts);
    }

    private static List<string> QuickIds(MainForm form)
    {
        var list = (IEnumerable)typeof(MainForm).GetMethod("PicTitleQuick", AnyInstance)!.Invoke(form, new object[] { 1280f })!;
        var ids = new List<string>();
        foreach (var q in list)
        {
            var t = q!.GetType();
            if ((bool)t.GetProperty("Separator")!.GetValue(q)!) continue;
            ids.Add((string)t.GetProperty("Id")!.GetValue(q)!);
        }
        return ids;
    }

    private static void AssertPicShortcuts(MainForm form, bool editing)
    {
        var menus = (Array)typeof(MainForm).GetMethod("PicTitleMenus", AnyInstance)!.Invoke(form, null)!;
        var actual = new List<string>();
        foreach (var entry in menus)
        {
            var et = entry!.GetType();
            var menuLabel = (string)et.GetField("Item1")!.GetValue(entry)!;
            var factory = (Delegate)et.GetField("Item2")!.GetValue(entry)!;
            var items = (IEnumerable)factory.DynamicInvoke()!;
            CollectMenuShortcuts(menuLabel, items, actual);
        }
        actual.Sort(StringComparer.Ordinal);
        var expected = editing
            ? new[]
            {
                "Edit:Redo=Ctrl+Y", "Edit:Undo=Ctrl+Z",
                "File:Save picture as...=Ctrl+Shift+S", "File:Save picture=Ctrl+S",
            }
            : Array.Empty<string>();
        Assert.Equal(expected, actual);
        var quick = (IEnumerable)typeof(MainForm).GetMethod("PicTitleQuick", AnyInstance)!
            .Invoke(form, new object[] { 1280f })!;
        foreach (var q in quick)
        {
            var t = q!.GetType();
            if ((bool)t.GetProperty("Separator")!.GetValue(q)!) continue;
            Assert.True(string.IsNullOrEmpty((string?)t.GetProperty("Keys")!.GetValue(q)),
                $"{t.GetProperty("Id")!.GetValue(q)} quick button still has a shortcut");
        }
    }

    private static void CollectMenuShortcuts(string menu, IEnumerable items, List<string> actual)
    {
        foreach (var item in items)
        {
            var t = item!.GetType();
            if ((bool)t.GetField("Separator")!.GetValue(item)!) continue;
            var label = (string)t.GetField("Label")!.GetValue(item)!;
            var shortcut = (string?)t.GetField("Shortcut")!.GetValue(item);
            if (!string.IsNullOrEmpty(shortcut)) actual.Add($"{menu}:{label}={shortcut}");
            if (t.GetField("Submenu")!.GetValue(item) is IEnumerable submenu)
                CollectMenuShortcuts(menu, submenu, actual);
        }
    }

    private static string WriteSamplePng(string dir, string fileName = "view-sample.png")
    {
        var path = Path.Combine(dir, fileName);
        using var bmp = new SKBitmap(640, 400);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor(0xF2, 0xF5, 0xF8));
            using var p = new SKPaint { Color = new SKColor(0x2E, 0x7D, 0x32), IsAntialias = true };
            c.DrawCircle(200, 200, 100, p);
            p.Color = new SKColor(0x1E, 0x88, 0xE5);
            c.DrawRect(new SKRect(360, 90, 560, 280), p);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var enc = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        enc.SaveTo(fs);
        return path;
    }

    private static void SendMouse(Control target, string method, MouseButtons button, Point p)
    {
        var m = target.GetType().GetMethod(method, AnyInstance, null, new[] { typeof(MouseEventArgs) }, null)!;
        var clicks = method == "OnMouseMove" ? 0 : 1;
        m.Invoke(target, new object[] { new MouseEventArgs(button, clicks, p.X, p.Y, 0) });
    }

    private static void RunOnSta(Func<MainForm> createForm, Action<MainForm> scenario)
    {
        UiHost.Run(() =>
        {
            Exception? error = null;
            using var form = createForm();
            form.Shown += (_, _) =>
            {
                try
                {
                    scenario(form);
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

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }
}
