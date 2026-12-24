using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Paint;
using BkCad.App.Translate;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Imaging;
using BkCad.ThreeD.App;
using SkiaSharp;
using ImageFormat = BkCad.Imaging.ImageFormat;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class ModuleShortcutSettingsTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void OptionsDialogEditsResetsAndPersistsPerModuleShortcuts()
    {
        UiHost.Run(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
            var dataDir = Path.Combine(root, "data");
            Directory.CreateDirectory(dataDir);
            var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
            var previousLang = Loc.Current;
            Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
            try
            {
                Loc.Set(Lang.En);
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var boxesField = typeof(SettingsDialog).GetField("_shortcutBoxes", AnyInstance)!;
                Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>? saved = null;
                SettingsDialogActions MakeActions(bool writeStore) => new(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { },
                    SaveModuleShortcuts: map =>
                    {
                        saved = Snapshot(map);
                        return !writeStore || AppStore.SaveModuleShortcuts(map);
                    });

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, MakeActions(true) }))
                {
                    var boxes = (Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyBox>>)boxesField.GetValue(dialog)!;
                    Assert.Equal(ModuleShortcuts.ConfigurableModules, boxes.Keys);
                    var totalBoxes = 0;
                    foreach (var module in ModuleShortcuts.ConfigurableModules)
                    {
                        var expectedActions = ModuleShortcuts.ActionsFor(module);
                        Assert.Equal(expectedActions, boxes[module].Keys);
                        totalBoxes += boxes[module].Count;
                        foreach (var action in expectedActions)
                        {
                            var box = boxes[module][action];
                            Assert.Equal(ModuleShortcuts.Default(module, action), box.Gesture);
                            var reset = box.Parent!.Controls.OfType<Button>().Single();
                            Assert.Equal("Reset", reset.Text);
                        }
                    }
                    Assert.Equal(22, totalBoxes);

                    SetBox(boxes, ModuleKind.TwoD, ModuleShortcutAction.Undo, "Ctrl+U");
                    SetBox(boxes, ModuleKind.TwoD, ModuleShortcutAction.Save, "Ctrl+Alt+S");
                    SetBox(boxes, ModuleKind.ThreeD, ModuleShortcutAction.Redo, "Ctrl+Shift+Y");
                    SetBox(boxes, ModuleKind.Pdf, ModuleShortcutAction.SaveAs, "Ctrl+Alt+Shift+S");
                    SetBox(boxes, ModuleKind.Pic, ModuleShortcutAction.Undo, "Ctrl+Alt+U");
                    SetBox(boxes, ModuleKind.Pic, ModuleShortcutAction.Save, "Ctrl+Alt+S");
                    SetBox(boxes, ModuleKind.Mail, ModuleShortcutAction.Save, "Ctrl+Alt+S");
                    SetBox(boxes, ModuleKind.Erp, ModuleShortcutAction.Undo, "Ctrl+Alt+U");
                    SetBox(boxes, ModuleKind.Erp, ModuleShortcutAction.Redo, "Ctrl+Alt+R");
                    boxes[ModuleKind.Erp][ModuleShortcutAction.Redo].Parent!.Controls.OfType<Button>().Single().PerformClick();
                    Assert.Equal(ModuleShortcuts.Default(ModuleKind.Erp, ModuleShortcutAction.Redo),
                        boxes[ModuleKind.Erp][ModuleShortcutAction.Redo].Gesture);

                    ClickOk(dialog);

                    Assert.NotNull(saved);
                    Assert.Equal("Ctrl+U", saved![ModuleKind.TwoD][ModuleShortcutAction.Undo].Format());
                    Assert.Equal("Ctrl+Alt+S", saved[ModuleKind.TwoD][ModuleShortcutAction.Save].Format());
                    Assert.Equal("Ctrl+Y", saved[ModuleKind.TwoD][ModuleShortcutAction.Redo].Format());
                    Assert.Equal("Ctrl+Shift+S", saved[ModuleKind.TwoD][ModuleShortcutAction.SaveAs].Format());
                    Assert.Equal("Ctrl+Shift+Y", saved[ModuleKind.ThreeD][ModuleShortcutAction.Redo].Format());
                    Assert.Equal("Ctrl+Alt+Shift+S", saved[ModuleKind.Pdf][ModuleShortcutAction.SaveAs].Format());
                    Assert.Equal("Ctrl+Alt+U", saved[ModuleKind.Pic][ModuleShortcutAction.Undo].Format());
                    Assert.Equal("Ctrl+Alt+S", saved[ModuleKind.Pic][ModuleShortcutAction.Save].Format());
                    Assert.Equal("Ctrl+Alt+S", saved[ModuleKind.Mail][ModuleShortcutAction.Save].Format());
                    Assert.Equal("Ctrl+Alt+U", saved[ModuleKind.Erp][ModuleShortcutAction.Undo].Format());
                    Assert.Equal("Ctrl+Y", saved[ModuleKind.Erp][ModuleShortcutAction.Redo].Format());
                    Assert.False(saved[ModuleKind.Mail].ContainsKey(ModuleShortcutAction.SaveAs));
                    Assert.False(saved[ModuleKind.Erp].ContainsKey(ModuleShortcutAction.SaveAs));

                    var stored = AppStore.LoadModuleShortcuts();
                    Assert.Equal("Ctrl+U", stored[ModuleKind.TwoD][ModuleShortcutAction.Undo].Format());
                    Assert.Equal("Ctrl+Alt+S", stored[ModuleKind.Mail][ModuleShortcutAction.Save].Format());
                    Assert.Equal("Ctrl+Alt+U", stored[ModuleKind.Erp][ModuleShortcutAction.Undo].Format());
                }

                saved = null;
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, MakeActions(false) }))
                {
                    var boxes = (Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyBox>>)boxesField.GetValue(dialog)!;
                    Assert.Equal("Ctrl+U", boxes[ModuleKind.TwoD][ModuleShortcutAction.Undo].Gesture.Format());
                    Assert.Equal("Ctrl+Alt+S", boxes[ModuleKind.TwoD][ModuleShortcutAction.Save].Gesture.Format());
                    Assert.Equal("Ctrl+Shift+Y", boxes[ModuleKind.ThreeD][ModuleShortcutAction.Redo].Gesture.Format());
                    Assert.Equal("Ctrl+Alt+U", boxes[ModuleKind.Erp][ModuleShortcutAction.Undo].Gesture.Format());

                    foreach (var (module, action, label) in new[]
                             {
                                 (ModuleKind.TwoD, ModuleShortcutAction.Undo, "Ctrl+U"),
                                 (ModuleKind.TwoD, ModuleShortcutAction.Save, "Ctrl+Alt+S"),
                                 (ModuleKind.ThreeD, ModuleShortcutAction.Redo, "Ctrl+Shift+Y"),
                                 (ModuleKind.Pdf, ModuleShortcutAction.SaveAs, "Ctrl+Alt+Shift+S"),
                                 (ModuleKind.Pic, ModuleShortcutAction.Undo, "Ctrl+Alt+U"),
                                 (ModuleKind.Pic, ModuleShortcutAction.Save, "Ctrl+Alt+S"),
                                 (ModuleKind.Mail, ModuleShortcutAction.Save, "Ctrl+Alt+S"),
                                 (ModuleKind.Erp, ModuleShortcutAction.Undo, "Ctrl+Alt+U"),
                             })
                    {
                        Assert.Equal(label, boxes[module][action].Gesture.Format());
                        boxes[module][action].Parent!.Controls.OfType<Button>().Single().PerformClick();
                        Assert.Equal(ModuleShortcuts.Default(module, action), boxes[module][action].Gesture);
                    }

                    ClickOk(dialog);
                }
                Assert.NotNull(saved);
                foreach (var module in ModuleShortcuts.ConfigurableModules)
                {
                    foreach (var action in ModuleShortcuts.ActionsFor(module))
                    {
                        Assert.Equal(ModuleShortcuts.Default(module, action), saved![module][action]);
                    }
                }

                Assert.Equal("快捷键", TranslationsZh.Map["Shortcuts"]);
                Assert.Equal("放弃", TranslationsZh.Map["Undo"]);
                Assert.Equal("重做", TranslationsZh.Map["Redo"]);
                Assert.Equal("保存", TranslationsZh.Map["Save"]);
                Assert.Equal("另存为", TranslationsZh.Map["Save as"]);
                Assert.Equal("恢复默认", TranslationsZh.Map["Reset"]);
                Assert.Equal("快捷键需包含 Ctrl、Alt 或 Win 加另一个按键。",
                    TranslationsZh.Map["A shortcut needs Ctrl, Alt or Win plus another key."]);
                Assert.Equal("同一模块内的快捷键不能相同。",
                    TranslationsZh.Map["Shortcuts in the same module must be different."]);
                Assert.Equal("无法保存快捷键设置。",
                    TranslationsZh.Map["Could not save the shortcut settings."]);
            }
            finally
            {
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void PicWorkspaceUsesConfiguredUndoRedoAndSaveShortcuts()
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
                        form.SetPaintMode(true);
                        Pump();
                        var paint = (PaintWorkspace)typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
                        paint.NewBlank(40, 30, SKColors.White);
                        paint.CommitAnnotation(new RectAnnotation(new SKRect(4, 4, 20, 20), new SKColor(0xE5, 0x39, 0x35), 2f));
                        var pic = ModuleShortcuts.CreateDefaults()[ModuleKind.Pic];
                        pic[ModuleShortcutAction.Undo] = Parse("Ctrl+U");
                        pic[ModuleShortcutAction.Redo] = Parse("Ctrl+Alt+Y");
                        pic[ModuleShortcutAction.Save] = Parse("Ctrl+Alt+S");
                        pic[ModuleShortcutAction.SaveAs] = Parse("Ctrl+Alt+Shift+S");
                        paint.ApplyShortcuts(pic);

                        Assert.True(paint.CanUndo);
                        Assert.False(paint.CanRedo);
                        var annotated = paint.State;
                        Assert.Single(annotated!.Annotations);

                        // The old defaults no longer act, and the legacy redo stops with a custom redo.
                        Assert.False(paint.HandleKey(Keys.Control | Keys.Z));
                        Assert.Same(annotated, paint.State);
                        Assert.True(paint.HandleKey(Keys.Control | Keys.U));
                        Assert.False(paint.CanUndo);
                        Assert.True(paint.CanRedo);
                        var undone = paint.State;
                        Assert.NotSame(annotated, undone);
                        Assert.Empty(undone!.Annotations);
                        Assert.False(paint.HandleKey(Keys.Control | Keys.Y));
                        Assert.False(paint.HandleKey(Keys.Control | Keys.Shift | Keys.Z));
                        Assert.Same(undone, paint.State);
                        Assert.True(paint.HandleKey(Keys.Control | Keys.Alt | Keys.Y));
                        Assert.True(paint.CanUndo);
                        Assert.False(paint.CanRedo);
                        Assert.Single(paint.State!.Annotations);

                        // Ctrl+Alt+S saves; the old Ctrl+S leaves the file alone.
                        var path = Path.Combine(fileDir, "configured-save.png");
                        Assert.True(paint.SaveTo(path, ImageFormat.Png, 85));
                        Assert.True(File.Exists(path));
                        Assert.False(paint.HandleKey(Keys.Control | Keys.S));
                        File.Delete(path);
                        paint.CommitAnnotation(new RectAnnotation(new SKRect(22, 4, 36, 18), new SKColor(0x1E, 0x88, 0xE5), 2f));
                        Assert.True(paint.Dirty);
                        Assert.True(paint.HandleKey(Keys.Control | Keys.Alt | Keys.S));
                        Assert.True(File.Exists(path));
                        Assert.False(paint.Dirty);

                        // Viewing mode keeps every configured editing shortcut off.
                        paint.SetViewing(true);
                        Assert.True(paint.Viewing);
                        Assert.False(paint.HandleKey(Keys.Control | Keys.U));
                        Assert.False(paint.HandleKey(Keys.Control | Keys.Alt | Keys.Y));
                        Assert.False(paint.HandleKey(Keys.Control | Keys.Alt | Keys.S));
                        Assert.False(paint.HandleKey(Keys.Control | Keys.Alt | Keys.Shift | Keys.S));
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

    [Fact]
    public void MainFormAppliesConfiguredShortcutsAndThreeDCommandsFollowThem()
    {
        RunMainForm(form =>
        {
            var custom = ModuleShortcuts.CreateDefaults();
            custom[ModuleKind.TwoD][ModuleShortcutAction.Undo] = Parse("Ctrl+Alt+U");
            custom[ModuleKind.TwoD][ModuleShortcutAction.Redo] = Parse("Ctrl+Shift+Y");
            custom[ModuleKind.TwoD][ModuleShortcutAction.Save] = Parse("Ctrl+Alt+S");
            custom[ModuleKind.TwoD][ModuleShortcutAction.SaveAs] = Parse("Ctrl+Alt+Shift+S");
            custom[ModuleKind.Pic][ModuleShortcutAction.Undo] = Parse("Ctrl+Alt+U");
            custom[ModuleKind.ThreeD][ModuleShortcutAction.Undo] = Parse("Ctrl+Alt+U");
            custom[ModuleKind.ThreeD][ModuleShortcutAction.Redo] = Parse("Ctrl+Shift+Y");
            custom[ModuleKind.ThreeD][ModuleShortcutAction.Save] = Parse("Ctrl+Alt+S");
            custom[ModuleKind.ThreeD][ModuleShortcutAction.SaveAs] = Parse("Ctrl+Alt+Shift+S");

            typeof(MainForm).GetMethod("ApplyModuleShortcuts", AnyInstance)!
                .Invoke(form, new object[] { custom });
            Pump();

            var current = (Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>)typeof(MainForm)
                .GetField("_shortcuts", AnyInstance)!.GetValue(form)!;
            Assert.Equal("Ctrl+Alt+U", current[ModuleKind.TwoD][ModuleShortcutAction.Undo].Format());
            Assert.Equal("Ctrl+Alt+S", current[ModuleKind.TwoD][ModuleShortcutAction.Save].Format());

            // 2D menus and key routing use the configured gestures.
            var menuShortcuts = CollectCadMenuShortcuts(form);
            Assert.Contains("File:Save=Ctrl+Alt+S", menuShortcuts);
            Assert.Contains("File:Save as=Ctrl+Alt+Shift+S", menuShortcuts);
            Assert.Contains(menuShortcuts, entry => entry.StartsWith("Edit:", StringComparison.Ordinal) && entry.EndsWith("=Ctrl+Alt+U", StringComparison.Ordinal));
            Assert.Contains(menuShortcuts, entry => entry.StartsWith("Edit:", StringComparison.Ordinal) && entry.EndsWith("=Ctrl+Shift+Y", StringComparison.Ordinal));
            var quickKeys = CadQuickKeys(form);
            Assert.Equal("Ctrl+Alt+S", quickKeys["SAVE"]);
            Assert.Equal("Ctrl+Alt+U", quickKeys["UNDO"]);
            Assert.Equal("Ctrl+Shift+Y", quickKeys["REDO"]);
            Assert.Equal("Ctrl+Alt+S", form.ShortcutFor("SAVE"));
            Assert.Equal("Ctrl+Alt+Shift+S", form.ShortcutFor("SAVEAS"));
            Assert.Equal("Ctrl+Alt+U", form.ShortcutFor("UNDO"));
            Assert.Equal("Ctrl+Shift+Y", form.ShortcutFor("REDO"));
            Assert.Equal("Ctrl+O", form.ShortcutFor("OPEN"));
            Assert.True(ProcessCmdKey(form, Keys.Control | Keys.Alt | Keys.U));
            Assert.False(ProcessCmdKey(form, Keys.Control | Keys.Z));
            Assert.False(ProcessCmdKey(form, Keys.Control | Keys.Shift | Keys.Z));

            // The PIC workspace already received the same map.
            var paint = (PaintWorkspace)typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
            paint.NewBlank(32, 32, SKColors.White);
            paint.CommitAnnotation(new RectAnnotation(new SKRect(2, 2, 16, 16), SKColors.Red, 1f));
            Assert.True(paint.HandleKey(Keys.Control | Keys.Alt | Keys.U));
            Assert.False(paint.CanUndo);
            Assert.True(paint.CanRedo);

            // 3D commands follow the configured gestures, including the legacy redo rule.
            form.SetThreeDMode(true);
            var threeD = (BkCad.App.ThreeD.ThreeDWorkspace)typeof(MainForm).GetField("_threeD", AnyInstance)!.GetValue(form)!;
            WaitUntil(() => threeD.Ready, "3D workspace did not activate", 15);
            typeof(MainForm).GetMethod("ApplyModuleShortcuts", AnyInstance)!
                .Invoke(form, new object[] { custom });
            var commands = threeD.Commands;
            Assert.Equal("Ctrl+Alt+U", commands.Get("undo")!.Shortcut);
            Assert.Equal("Ctrl+Shift+Y", commands.Get("redo")!.Shortcut);
            Assert.Equal("Ctrl+Alt+S", commands.Get("save")!.Shortcut);
            Assert.Equal("Ctrl+Alt+Shift+S", commands.Get("saveAs")!.Shortcut);
            Assert.Null(commands.Get("redo2")!.Shortcut);
            Assert.Equal("undo", commands.Match(Keys.Control | Keys.Alt | Keys.U)?.Id);
            Assert.Null(commands.Match(Keys.Control | Keys.Z));
            Assert.Equal("redo", commands.Match(Keys.Control | Keys.Shift | Keys.Y)?.Id);
            Assert.Equal("saveAs", commands.Match(Keys.Control | Keys.Alt | Keys.Shift | Keys.S)?.Id);

            // A configured shortcut that collides with the legacy redo retires that alias.
            var conflict = ModuleShortcuts.CreateDefaults()[ModuleKind.ThreeD];
            conflict[ModuleShortcutAction.Save] = Parse("Ctrl+Shift+Z");
            threeD.ApplyShortcuts(conflict);
            Assert.Null(commands.Get("redo2")!.Shortcut);
            Assert.Equal("save", commands.Match(Keys.Control | Keys.Shift | Keys.Z)?.Id);

            // Restoring the defaults brings back Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z.
            threeD.ApplyShortcuts(ModuleShortcuts.CreateDefaults()[ModuleKind.ThreeD]);
            Assert.Equal("Ctrl+Z", commands.Get("undo")!.Shortcut);
            Assert.Equal("Ctrl+Y", commands.Get("redo")!.Shortcut);
            Assert.Equal("Ctrl+S", commands.Get("save")!.Shortcut);
            Assert.Equal("Ctrl+Shift+S", commands.Get("saveAs")!.Shortcut);
            Assert.Equal("Ctrl+Shift+Z", commands.Get("redo2")!.Shortcut);
            Assert.Equal("undo", commands.Match(Keys.Control | Keys.Z)?.Id);
            Assert.Equal("redo", commands.Match(Keys.Control | Keys.Y)?.Id);
            Assert.Equal("redo2", commands.Match(Keys.Control | Keys.Shift | Keys.Z)?.Id);

            // Saving from the Options callback updates the running shell too.
            var toSave = ModuleShortcuts.CreateDefaults();
            toSave[ModuleKind.ThreeD][ModuleShortcutAction.Undo] = Parse("Ctrl+Alt+Z");
            Assert.True((bool)typeof(MainForm).GetMethod("SaveModuleShortcutSettings", AnyInstance)!
                .Invoke(form, new object[] { toSave })!);
            Assert.Equal("Ctrl+Alt+Z", commands.Get("undo")!.Shortcut);
            Assert.Equal("undo", commands.Match(Keys.Control | Keys.Alt | Keys.Z)?.Id);
        });
    }

    private static HotkeyGesture Parse(string text)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture), $"Could not parse {text}");
        return gesture;
    }

    private static void SetBox(
        Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyBox>> boxes,
        ModuleKind module,
        ModuleShortcutAction action,
        string shortcut)
    {
        boxes[module][action].Gesture = Parse(shortcut);
    }

    private static void ClickOk(SettingsDialog dialog)
    {
        var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
        ok.PerformClick();
    }

    private static Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> Snapshot(
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> source) =>
        source.ToDictionary(
            pair => pair.Key,
            pair => new Dictionary<ModuleShortcutAction, HotkeyGesture>(pair.Value));

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static List<string> CollectCadMenuShortcuts(MainForm form)
    {
        var menus = (Array)typeof(MainForm).GetMethod("CadTitleMenus", AnyInstance)!.Invoke(form, null)!;
        var shortcuts = new List<string>();
        foreach (var entry in menus)
        {
            var et = entry!.GetType();
            var menu = (string)et.GetField("Item1")!.GetValue(entry)!;
            var factory = (Delegate)et.GetField("Item2")!.GetValue(entry)!;
            var items = (IEnumerable)factory.DynamicInvoke()!;
            CollectShortcuts(menu, items, shortcuts);
        }
        return shortcuts;
    }

    private static Dictionary<string, string?> CadQuickKeys(MainForm form)
    {
        var quick = (IEnumerable)typeof(MainForm).GetMethod("CadTitleQuick", AnyInstance)!
            .Invoke(form, new object[] { 1280f })!;
        var keys = new Dictionary<string, string?>();
        foreach (var item in quick)
        {
            var type = item!.GetType();
            if ((bool)type.GetProperty("Separator")!.GetValue(item)!) continue;
            keys[(string)type.GetProperty("Id")!.GetValue(item)!] = (string?)type.GetProperty("Keys")!.GetValue(item);
        }
        return keys;
    }

    private static void CollectShortcuts(string menu, IEnumerable items, List<string> shortcuts)
    {
        foreach (var item in items)
        {
            var t = item!.GetType();
            if ((bool)t.GetField("Separator")!.GetValue(item)!) continue;
            var label = (string)t.GetField("Label")!.GetValue(item)!;
            var shortcut = (string?)t.GetField("Shortcut")!.GetValue(item);
            if (!string.IsNullOrEmpty(shortcut)) shortcuts.Add($"{menu}:{label}={shortcut}");
            if (t.GetField("Submenu")!.GetValue(item) is IEnumerable submenu)
                CollectShortcuts(menu, submenu, shortcuts);
        }
    }

    private static bool ProcessCmdKey(MainForm form, Keys keyData) =>
        (bool)typeof(MainForm).GetMethod("ProcessCmdKey", AnyInstance)!
            .Invoke(form, new object[] { new Message(), keyData })!;

    private static void MarkPaintClean(MainForm form)
    {
        var paint = typeof(MainForm).GetField("_paint", AnyInstance)?.GetValue(form);
        if (paint == null) return;
        var windows = (IEnumerable)typeof(PaintWorkspace).GetField("_windows", AnyInstance)!.GetValue(paint)!;
        foreach (var window in windows)
        {
            var type = window!.GetType();
            var history = type.GetField("History", AnyInstance)!.GetValue(window);
            if (history == null) continue;
            var current = history.GetType().GetProperty("Current", AnyInstance)!.GetValue(history);
            type.GetField("SavedState", AnyInstance)!.SetValue(window, current);
        }
    }

    private static void RunMainForm(Action<MainForm> scenario)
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
            }, TimeSpan.FromSeconds(90));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void WaitUntil(Func<bool> condition, string message, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow >= end) throw new TimeoutException(message);
            Application.DoEvents();
            Thread.Sleep(15);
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
