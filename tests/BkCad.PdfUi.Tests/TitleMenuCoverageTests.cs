using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Paint;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using SkiaSharp;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class TitleMenuCoverageTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void CadTitleMenusCoverEveryRibbonCommand()
    {
        RunWithForm(form =>
        {
            var labels = AllLabels(Menus(form, "CadTitleMenus"));
            var defs = CommandRegistry.BuildRegistry();
            string Def(string cmd) => (defs.TryGetValue(cmd, out var d) ? d.Label : null) ?? cmd;
            var alias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Window"] = "Zoom window",
                ["Previous"] = "Previous view",
                ["Grid"] = "Grid display",
                ["Lineweight"] = "Lineweight display",
            };
            var missing = new List<string>();
            bool Has(string name) => labels.Contains(name) || (alias.TryGetValue(name, out var mapped) && labels.Contains(mapped));
            void Require(string what, params string?[] candidates)
            {
                if (candidates.Any(c => !string.IsNullOrEmpty(c) && Has(c!))) return;
                missing.Add(what + " (" + string.Join(" / ", candidates.Where(c => !string.IsNullOrEmpty(c))) + ")");
            }
            void Cmd(string cmd, string? label, List<RibbonVariant>? variants)
            {
                Require(cmd + " button", label ?? Def(cmd), Def(cmd));
                if (variants == null) return;
                foreach (var v in variants)
                    Require((v.Cmd ?? cmd) + " variant", v.Label);
            }
            foreach (var tab in RibbonDef.Tabs)
            {
                foreach (var panel in tab.Panels)
                {
                    foreach (var item in panel.Items)
                    {
                        switch (item)
                        {
                            case RibbonCmd cmd:
                                Cmd(cmd.Cmd, cmd.Label, cmd.Variants);
                                break;
                            case RibbonRow row:
                                foreach (var child in row.Items) Cmd(child.Cmd, child.Label, child.Variants);
                                break;
                            case RibbonToggle toggle:
                                Require("toggle " + toggle.Setting, toggle.Label);
                                break;
                        }
                    }
                    foreach (var more in panel.More ?? [])
                        Require(more.Cmd + " more", more.Label, more.Cmd == null ? null : Def(more.Cmd));
                }
            }
            Assert.Empty(missing);
        });
    }

    [Fact]
    public void SettingsGearSitsRightOfThemeInTitleBar()
    {
        RunWithForm(form =>
        {
            var title = (TitleBarControl)typeof(MainForm).GetField("_title", AnyInstance)!.GetValue(form)!;
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen())
            using (var graphics = new UiGraphics(dc, 1280, 40, 1))
            {
                typeof(TitleBarControl).GetMethod("PaintBar", AnyInstance)!.Invoke(title, new object[] { graphics, 1280f });
            }
            var raw = (IEnumerable)typeof(TitleBarControl).GetField("_regions", AnyInstance)!.GetValue(title)!;
            var regions = raw.Cast<object>()
                .Select(r => (
                    Tag: (string)r.GetType().GetField("Tag")!.GetValue(r)!,
                    Rect: (RectangleF)r.GetType().GetField("Rect")!.GetValue(r)!,
                    Click: (Action?)r.GetType().GetField("Click")!.GetValue(r)))
                .ToList();

            Assert.DoesNotContain(regions, r => r.Tag.Equals("qc:OPTIONS", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(regions, r => r.Tag.Equals("qc:options", StringComparison.OrdinalIgnoreCase));
            var theme = regions.Single(r => r.Tag == "theme");
            var settings = regions.Single(r => r.Tag == "settings");
            var account = regions.Single(r => r.Tag == "account");
            var search = regions.Single(r => r.Tag == "search");
            // Chrome order: search, workspace switch, theme, settings, then the avatar last.
            Assert.True(settings.Rect.Left >= theme.Rect.Right, $"Settings {settings.Rect} must sit right of theme {theme.Rect}");
            Assert.True(account.Rect.Left >= settings.Rect.Right, $"The account avatar {account.Rect} must sit right of settings {settings.Rect}");
            Assert.True(search.Rect.Right < theme.Rect.X, $"Search {search.Rect} must stay left of theme {theme.Rect}");
            var modeRegions = regions.Where(r => r.Tag.StartsWith("mode:", StringComparison.Ordinal)).ToList();
            if (modeRegions.Count > 0)
            {
                var modeLeft = modeRegions.Min(r => r.Rect.X);
                var modeRight = modeRegions.Max(r => r.Rect.Right);
                Assert.True(modeRight <= theme.Rect.Left, $"The mode switch ending at {modeRight} must sit left of theme {theme.Rect}");
                Assert.True(search.Rect.Right <= modeLeft, $"Search {search.Rect} must sit left of the mode switch at {modeLeft}");
            }
            Assert.NotNull(settings.Click);
            Assert.Same(form, settings.Click!.Target);
            Assert.Contains("ShowOptions", settings.Click.Method.Name, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void PicMenusShowConfiguredEditingShortcutsAndHideThemWhileViewing()
    {
        RunWithForm(form =>
        {
            form.SetPaintMode(true);
            Pump();
            var ws = (PaintWorkspace)typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
            ws.NewBlank(64, 48, SKColors.White);
            Pump();
            var editingShortcuts = new[]
            {
                "Edit:Redo=Ctrl+Y", "Edit:Undo=Ctrl+Z",
                "File:Save picture as...=Ctrl+Shift+S", "File:Save picture=Ctrl+S",
            };
            Assert.Equal(editingShortcuts, PicMenuShortcuts(form));
            Assert.DoesNotContain("Keyboard shortcuts", AllLabels(Menus(form, "PicTitleMenus")));
            AssertPicQuickHasNoKeys(form);
            foreach (var tab in PaintRibbon.Build(ws))
                foreach (var panel in tab.Panels)
                    foreach (var item in panel.Items)
                    {
                        Assert.True(string.IsNullOrEmpty(item.Keys), $"{item.Id} ribbon button still shows {item.Keys}");
                        Assert.Null(item.KeysOf);
                    }

            ws.SetViewing(true);
            Pump();
            foreach (var (name, items) in Menus(form, "PicTitleMenus"))
                AssertNoShortcuts(name, items);
            AssertPicQuickHasNoKeys(form);
            ws.SetViewing(false);
            ws.CloseDocument();
            Pump();
        });
    }

    private static string[] PicMenuShortcuts(MainForm form)
    {
        var actual = new List<string>();
        void Collect(string menu, IEnumerable<MenuItem> items)
        {
            foreach (var item in items)
            {
                if (item.Separator) continue;
                if (!string.IsNullOrEmpty(item.Shortcut))
                    actual.Add($"{menu}:{item.Label}={item.Shortcut}");
                if (item.Submenu != null) Collect(menu, item.Submenu);
            }
        }
        foreach (var (name, items) in Menus(form, "PicTitleMenus")) Collect(name, items);
        actual.Sort(StringComparer.Ordinal);
        return actual.ToArray();
    }

    private static void AssertPicQuickHasNoKeys(MainForm form)
    {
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

    [Fact]
    public void PicTitleMenusCoverColorsWidthsAndFillShapes()
    {
        RunWithForm(form =>
        {
            form.SetPaintMode(true);
            Pump();
            var ws = (PaintWorkspace)typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
            var labels = AllLabels(Menus(form, "PicTitleMenus"));
            foreach (var label in new[]
            {
                "New picture", "Save picture as...", "Export picture...", "Merge pictures...", "Batch compress...",
                "Rotate left 90\u00b0", "Rotate right 90\u00b0", "Rotate by angle...", "Flip horizontal", "Flip vertical",
                "Resize picture...", "Fit to window", "Actual size", "Zoom in", "Zoom out",
                "Brush", "Eraser", "Fill", "Color picker", "Line", "Arrow", "Rectangle", "Ellipse", "Text",
                "Highlight", "Number", "Mosaic", "Blur", "Copy", "Cut", "Crop", "Current color", "More colors...", "Colors",
                "Stroke width", "Fill shapes",
            })
                Assert.Contains(label, labels);

            var copyTool = ToolsItems(form).Single(i => i.Label == "Copy");
            Assert.True(copyTool.Radio);
            copyTool.Action!();
            Assert.Equal(PaintTool.Copy, ws.Tool);

            var cutTool = ToolsItems(form).Single(i => i.Label == "Cut");
            Assert.True(cutTool.Radio);
            cutTool.Action!();
            Assert.Equal(PaintTool.Cut, ws.Tool);

            var colors = ToolsItems(form).Single(i => i.Label == "Colors").Submenu!;
            var swatches = colors.Where(i => i.Label != null && i.Label.StartsWith("Color: ", StringComparison.Ordinal)).ToList();
            Assert.Equal(PaintWorkspace.Palette.Length, swatches.Count);
            var swatch = swatches.Single(i => i.Label == "Color: " + PaintWorkspace.PaletteNames[2]);
            Assert.True(swatch.Radio);
            swatch.Action!();
            var picked = PaintWorkspace.Palette[2];
            Assert.Equal(new SKColor(picked.Red, picked.Green, picked.Blue, 255), ws.Color);
            colors = ToolsItems(form).Single(i => i.Label == "Colors").Submenu!;
            Assert.True(colors.Single(i => i.Label == "Color: " + PaintWorkspace.PaletteNames[2]).Checked);
            Assert.False(colors.Single(i => i.Label == "Color: " + PaintWorkspace.PaletteNames[0]).Checked);

            var widths = ToolsItems(form).Single(i => i.Label == "Stroke width").Submenu!;
            Assert.Equal(10, widths.Count);
            var width8 = widths.Single(i => i.Label == "8 px");
            Assert.True(width8.Radio);
            width8.Action!();
            Assert.Equal(8f, ws.StrokeWidth);
            widths = ToolsItems(form).Single(i => i.Label == "Stroke width").Submenu!;
            Assert.True(widths.Single(i => i.Label == "8 px").Checked);
            Assert.False(widths.Single(i => i.Label == "1 px").Checked);

            var fill = ToolsItems(form).Single(i => i.Label == "Fill shapes");
            Assert.True(fill.Disabled);
            ws.SetTool(PaintTool.Rect);
            fill = ToolsItems(form).Single(i => i.Label == "Fill shapes");
            Assert.False(fill.Disabled);
            Assert.False(fill.Checked);
            fill.Action!();
            Assert.True(ws.FillShapes);
            Assert.True(ToolsItems(form).Single(i => i.Label == "Fill shapes").Checked);
        });
    }

    [Fact]
    public void PdfTitleMenusCoverEveryRibbonLabelAndHideEditingInViewingMode()
    {
        RunWithForm(form =>
        {
            form.SetPdfMode(true);
            Pump();
            var menus = Menus(form, "PdfTitleMenus").ToList();
            Assert.Equal(new[] { "File", "Edit", "Comment", "Insert", "Page", "View", "Forms", "Protect", "Tools", "Help" },
                menus.Select(m => m.Label));
            var labels = new HashSet<string>(StringComparer.Ordinal);
            foreach (var menu in menus) CollectLabels(menu.Items, labels);
            Assert.All(PdfRibbonLabels, label => Assert.Contains(label, labels));

            var pdf = typeof(MainForm).GetProperty("_pdf", AnyInstance)!.GetValue(form)!;
            var viewing = pdf.GetType().GetField("<Viewing>k__BackingField", AnyInstance)!;
            viewing.SetValue(pdf, true);
            try
            {
                var viewingMenus = Menus(form, "PdfTitleMenus").ToList();
                Assert.Equal(new[] { "File", "View", "Tools", "Help" }, viewingMenus.Select(m => m.Label));
                var viewItems = viewingMenus.Single(m => m.Label == "View").Items;
                var viewLabels = new HashSet<string>(StringComparer.Ordinal);
                CollectLabels(viewItems, viewLabels);
                Assert.Contains("Read mode", viewLabels);
                Assert.Contains("Rotate clockwise", viewLabels);
                Assert.Contains("Rotate counterclockwise", viewLabels);
                var fileLabels = new HashSet<string>(StringComparer.Ordinal);
                CollectLabels(viewingMenus.Single(m => m.Label == "File").Items, fileLabels);
                Assert.Contains("Open", fileLabels);
                Assert.Contains("Save as…", fileLabels);
                Assert.Contains("Print", fileLabels);
                Assert.DoesNotContain("Save", fileLabels);
            }
            finally
            {
                viewing.SetValue(pdf, false);
            }

            // Host title menus and the PDF SPA share these simplified Chinese labels.
            Assert.Equal("\u4f7f\u7528\u5bc6\u7801\u4fdd\u62a4\u2026", TranslationsZh.Map["Protect with password\u2026"]);
            Assert.Equal("\u6279\u6ce8", TranslationsZh.Map["Comment"]);
            Assert.Equal("\u9875\u9762\u9762\u677f", TranslationsZh.Map["Pages panel"]);
        });
    }

    [Fact]
    public void PdfTitleMenusAndQuickBarShowNoKeyboardShortcuts()
    {
        RunWithForm(form =>
        {
            form.SetPdfMode(true);
            Pump();
            foreach (var (name, items) in Menus(form, "PdfTitleMenus"))
                AssertNoShortcuts(name, items);
            var quick = (IEnumerable)typeof(MainForm).GetMethod("PdfTitleQuick", AnyInstance)!
                .Invoke(form, new object[] { 1280f })!;
            foreach (var q in quick)
            {
                var t = q!.GetType();
                if ((bool)t.GetProperty("Separator")!.GetValue(q)!) continue;
                Assert.True(string.IsNullOrEmpty((string?)t.GetProperty("Keys")!.GetValue(q)),
                    $"{t.GetProperty("Id")!.GetValue(q)} quick button still has a shortcut");
            }

            var pdf = typeof(MainForm).GetProperty("_pdf", AnyInstance)!.GetValue(form)!;
            var viewing = pdf.GetType().GetField("<Viewing>k__BackingField", AnyInstance)!;
            viewing.SetValue(pdf, true);
            try
            {
                foreach (var (name, items) in Menus(form, "PdfTitleMenus"))
                    AssertNoShortcuts(name, items);
                quick = (IEnumerable)typeof(MainForm).GetMethod("PdfTitleQuick", AnyInstance)!
                    .Invoke(form, new object[] { 1280f })!;
                foreach (var q in quick)
                {
                    var t = q!.GetType();
                    if ((bool)t.GetProperty("Separator")!.GetValue(q)!) continue;
                    Assert.True(string.IsNullOrEmpty((string?)t.GetProperty("Keys")!.GetValue(q)),
                        $"{t.GetProperty("Id")!.GetValue(q)} quick button still has a shortcut");
                }
            }
            finally
            {
                viewing.SetValue(pdf, false);
            }
        });
    }

    private static void AssertNoShortcuts(string menu, IEnumerable<MenuItem> items)
    {
        foreach (var item in items)
        {
            if (item.Separator) continue;
            Assert.True(string.IsNullOrEmpty(item.Shortcut),
                $"{menu} > {item.Label} still shows shortcut {item.Shortcut}");
            if (item.Submenu != null) AssertNoShortcuts(menu, item.Submenu);
        }
    }

    private static void CollectLabels(IEnumerable<MenuItem> items, HashSet<string> labels)
    {
        foreach (var item in items)
        {
            if (item.Separator) continue;
            if (item.Label != null) labels.Add(item.Label);
            if (item.Submenu != null) CollectLabels(item.Submenu, labels);
            if (item.Title != null) labels.Add(item.Title);
        }
    }

    private static HashSet<string> AllLabels(IEnumerable<(string Label, List<MenuItem> Items)> menus)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var menu in menus) CollectLabels(menu.Items, set);
        return set;
    }

    private static List<MenuItem> ToolsItems(MainForm form) =>
        Menus(form, "PicTitleMenus").Single(m => m.Label == "Tools").Items;

    private static IEnumerable<(string Label, List<MenuItem> Items)> Menus(MainForm form, string method)
    {
        var raw = (Array)typeof(MainForm).GetMethod(method, AnyInstance)!.Invoke(form, null)!;
        foreach (var entry in raw)
        {
            var t = entry!.GetType();
            var label = (string)t.GetField("Item1")!.GetValue(entry)!;
            var factory = (Delegate)t.GetField("Item2")!.GetValue(entry)!;
            yield return (label, (List<MenuItem>)factory.DynamicInvoke()!);
        }
    }

    private static void RunWithForm(Action<MainForm> scenario)
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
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
                        scenario(form);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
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

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

        private static readonly string[] PdfRibbonLabels =
        [
            "Save", "Open\u2026",
            "New blank PDF", "Save as\u2026",
            "Save a copy\u2026", "Print\u2026",
            "Export a PDF", "Add text",
            "Edit text and images", "Add image",
            "Crop pages", "Add link",
            "Highlight", "Drawing",
            "Shape", "Note",
            "Hand", "Select",
            "Add text comment", "Undo",
            "Redo", "Select all text",
            "Go to page\u2026", "Sticky note",
            "Highlight text", "Pencil",
            "Underline text", "Strike through text",
            "Callout", "Shapes",
            "Add stamp\u2026", "Export comments (XFDF)",
            "Comment summary", "Import comments\u2026",
            "Distance", "Perimeter",
            "Area", "Redact text and images",
            "Apply redactions\u2026", "Find text and redact\u2026",
            "Redact pages\u2026", "Redaction properties\u2026",
            "Remove hidden information\u2026", "Add signature\u2026",
            "Header and footer\u2026", "Watermark\u2026",
            "Page numbers\u2026", "Bates numbering\u2026",
            "Remove headers and footers", "Remove watermarks",
            "Insert blank page after", "Insert pages from PDF\u2026",
            "Duplicate page", "Insert pictures as pages\u2026",
            "Extract pages\u2026", "Combine files",
            "Insert", "Duplicate pages",
            "Extract pages", "Rotate clockwise",
            "Rotate counterclockwise", "Delete pages",
            "Move pages earlier", "Move pages later",
            "Rotate all pages clockwise", "Rotate all pages counterclockwise",
            "Remove crop", "Add bookmark for this page\u2026",
            "Download page as image", "Compress a PDF",
            "Compare files", "Split a PDF",
            "Batch process", "Document details\u2026",
            "Zoom in", "Zoom out",
            "Fit width", "Fit page",
            "Actual size", "Scrolling",
            "Single page", "Two-page scrolling",
            "Two-page", "Show cover page",
            "Read mode", "Full screen mode",
            "Dark page colors", "Pages panel",
            "Outline panel", "Comments panel",
            "Read out loud", "Appearance and account\u2026",
            "Fill in form fields\u2026", "Check mark or cross", "Text field",
            "Check box", "Radio button",
            "Dropdown", "List box",
            "Date field", "Button",
            "Signature field", "Detect form fields\u2026",
            "Tab order: by rows", "Tab order: by columns",
            "Remove password", "Flatten\u2026",
            "Check compliance\u2026", "Save as PDF/A\u2026",
            "Accessibility check", "Autotag document",
            "Set the document title\u2026", "Set the document language\u2026",
            "Add alternate text\u2026", "Describe form fields\u2026",
            "Set tab order", "Add bookmarks from headings",
            "Protect with password\u2026",
        ];
}
