using System.Collections;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.Core;
using BkCad.Editor;
using SkiaSharp;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class IdleTabAutoCloseTests
{
    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void IdleTabCloserClosesInactiveCleanTabsOnly()
    {
        UiHost.Run(() =>
        {
            var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var timeout = 30;
            object? active = null;
            var pinned = new HashSet<object>();
            var closed = new List<object>();
            using var closer = new IdleTabCloser<object>(
                () => timeout,
                tab => ReferenceEquals(tab, active),
                tab => !pinned.Contains(tab),
                tab => closed.Add(tab),
                () => now);

            object a = new(), b = new(), c = new(), d = new(), e = new(), f = new(), g = new(), h = new();
            foreach (var tab in new[] { a, b, c, d, e }) closer.Track(tab);
            active = b;
            pinned.Add(d);

            now += TimeSpan.FromMinutes(29);
            closer.Check(now);
            Assert.Empty(closed);

            now += TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1);
            closer.Check(now);
            Assert.Equal(new[] { a, c, e }, closed);

            // A protected tab starts its idle time once it can close; the active tab never closes.
            pinned.Remove(d);
            now += TimeSpan.FromMinutes(29);
            closer.Check(now);
            Assert.Equal(new[] { a, c, e }, closed);
            now += TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1);
            closer.Check(now);
            Assert.Equal(new[] { a, c, e, d }, closed);
            Assert.DoesNotContain(b, closed);

            // 0 disables closing; changing the timeout restarts the idle clocks.
            closer.Track(f);
            timeout = 0;
            now += TimeSpan.FromHours(1);
            closer.Check(now);
            Assert.DoesNotContain(f, closed);
            timeout = 15;
            now += TimeSpan.FromMinutes(1);
            closer.Check(now);
            Assert.DoesNotContain(f, closed);
            now += TimeSpan.FromMinutes(14);
            closer.Check(now);
            Assert.DoesNotContain(f, closed);
            now += TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1);
            closer.Check(now);
            Assert.Contains(f, closed);
            Assert.DoesNotContain(b, closed);

            // Touch restarts one tab's clock; Forget removes a tab from tracking.
            timeout = 30;
            closer.Check(now);
            now += TimeSpan.FromMinutes(1);
            closer.Track(g);
            closer.Track(h);
            closer.Forget(h);
            now += TimeSpan.FromMinutes(20);
            closer.Touch(g);
            now += TimeSpan.FromMinutes(20);
            closer.Check(now);
            Assert.DoesNotContain(g, closed);
            Assert.DoesNotContain(h, closed);
            now += TimeSpan.FromMinutes(11);
            closer.Check(now);
            Assert.Contains(g, closed);
            Assert.DoesNotContain(h, closed);
            Assert.DoesNotContain(b, closed);
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void SettingsDialogProvidesAndPersistsIdleTabMinutes()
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
                Dictionary<ModuleKind, int>? saved = null;
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { },
                    SaveIdleTabMinutes: minutes =>
                    {
                        saved = minutes.ToDictionary(kv => kv.Key, kv => kv.Value);
                        return AppStore.SaveIdleTabMinutes(minutes);
                    });

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var boxes = IdleBoxes(dialog);
                    Assert.Equal(new[] { ModuleKind.TwoD, ModuleKind.ThreeD, ModuleKind.Pdf, ModuleKind.Pic }, boxes.Keys);
                    Assert.All(boxes.Values, box => Assert.Equal("30", box.Text));
                    Assert.Equal(4, dialog.Controls.SelectMany(Descendants).OfType<Label>()
                        .Count(label => label.Text == "Auto-close inactive tabs (minutes)"));

                    boxes[ModuleKind.TwoD].Text = "15";
                    boxes[ModuleKind.ThreeD].Text = "0";
                    boxes[ModuleKind.Pdf].Text = "45";
                    boxes[ModuleKind.Pic].Text = "999999";
                    ClickOk(dialog);
                }

                Assert.NotNull(saved);
                Assert.Equal(15, saved![ModuleKind.TwoD]);
                Assert.Equal(0, saved[ModuleKind.ThreeD]);
                Assert.Equal(45, saved[ModuleKind.Pdf]);
                Assert.Equal(AppStore.MaxIdleTabMinutes, saved[ModuleKind.Pic]);
                Assert.Equal(15, AppStore.LoadIdleTabMinutes(ModuleKind.TwoD));
                Assert.Equal(0, AppStore.LoadIdleTabMinutes(ModuleKind.ThreeD));
                Assert.Equal(45, AppStore.LoadIdleTabMinutes(ModuleKind.Pdf));
                Assert.Equal(AppStore.MaxIdleTabMinutes, AppStore.LoadIdleTabMinutes(ModuleKind.Pic));

                var defaults = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, defaults }))
                {
                    var boxes = IdleBoxes(dialog);
                    Assert.Equal("15", boxes[ModuleKind.TwoD].Text);
                    Assert.Equal("0", boxes[ModuleKind.ThreeD].Text);
                    Assert.Equal("45", boxes[ModuleKind.Pdf].Text);
                    Assert.Equal(AppStore.MaxIdleTabMinutes.ToString(CultureInfo.InvariantCulture), boxes[ModuleKind.Pic].Text);

                    boxes[ModuleKind.TwoD].Text = "abc";
                    boxes[ModuleKind.ThreeD].Text = "777777";
                    boxes[ModuleKind.Pdf].Text = "-5";
                    boxes[ModuleKind.Pic].Text = "60";
                    ClickOk(dialog);
                }

                Assert.Equal(30, AppStore.LoadIdleTabMinutes(ModuleKind.TwoD));
                Assert.Equal(AppStore.MaxIdleTabMinutes, AppStore.LoadIdleTabMinutes(ModuleKind.ThreeD));
                Assert.Equal(0, AppStore.LoadIdleTabMinutes(ModuleKind.Pdf));
                Assert.Equal(60, AppStore.LoadIdleTabMinutes(ModuleKind.Pic));
                Assert.Equal("自动关闭未激活标签页（分钟）", TranslationsZh.Map["Auto-close inactive tabs (minutes)"]);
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
    public void IdleTabStoreDefaultsTo30AndNormalizesValues()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            foreach (var module in new[] { ModuleKind.TwoD, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.ThreeD })
                Assert.Equal(AppStore.DefaultIdleTabMinutes, AppStore.LoadIdleTabMinutes(module));

            var saved = new Dictionary<ModuleKind, int>
            {
                [ModuleKind.TwoD] = 15,
                [ModuleKind.Pdf] = 0,
                [ModuleKind.Pic] = AppStore.MaxIdleTabMinutes + 50,
                [ModuleKind.ThreeD] = -7,
            };
            Assert.True(AppStore.SaveIdleTabMinutes(saved));
            Assert.Equal(15, AppStore.LoadIdleTabMinutes(ModuleKind.TwoD));
            Assert.Equal(0, AppStore.LoadIdleTabMinutes(ModuleKind.Pdf));
            Assert.Equal(AppStore.MaxIdleTabMinutes, AppStore.LoadIdleTabMinutes(ModuleKind.Pic));
            Assert.Equal(0, AppStore.LoadIdleTabMinutes(ModuleKind.ThreeD));

            var file = Path.Combine(dataDir, "idle-tabs.json");
            File.WriteAllText(file, "{ broken");
            foreach (var module in new[] { ModuleKind.TwoD, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.ThreeD })
                Assert.Equal(AppStore.DefaultIdleTabMinutes, AppStore.LoadIdleTabMinutes(module));

            File.WriteAllText(file, "{\"2d\":\"bad\",\"pdf\":12.6,\"pic\":null,\"3d\":-2}");
            Assert.Equal(AppStore.DefaultIdleTabMinutes, AppStore.LoadIdleTabMinutes(ModuleKind.TwoD));
            Assert.Equal(13, AppStore.LoadIdleTabMinutes(ModuleKind.Pdf));
            Assert.Equal(AppStore.DefaultIdleTabMinutes, AppStore.LoadIdleTabMinutes(ModuleKind.Pic));
            Assert.Equal(0, AppStore.LoadIdleTabMinutes(ModuleKind.ThreeD));

            File.WriteAllText(file, "{\"pdf\":5}");
            Assert.Equal(AppStore.DefaultIdleTabMinutes, AppStore.LoadIdleTabMinutes(ModuleKind.TwoD));
            Assert.Equal(5, AppStore.LoadIdleTabMinutes(ModuleKind.Pdf));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void InactiveCleanTabsCloseIn2dPdfAndPic()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            Assert.True(AppStore.SaveIdleTabMinutes(new Dictionary<ModuleKind, int>
            {
                [ModuleKind.TwoD] = 1,
                [ModuleKind.Pdf] = 1,
                [ModuleKind.Pic] = 1,
                [ModuleKind.ThreeD] = 1,
            }));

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
                        RunIdleScenario(form);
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

    private static void RunIdleScenario(MainForm form)
    {
        // 2D: inactive clean drawings close; the active and the dirty ones stay.
        form.NewDoc();
        form.NewDoc();
        var docs = DocList(form);
        Assert.Equal(3, docs.Count);
        var dirtyDoc = docs[0];
        var activeDoc = docs[2];
        var drawing = (Drawing)dirtyDoc.GetType().GetProperty("Drawing")!.GetValue(dirtyDoc)!;
        drawing.Transaction("edit", () => drawing.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 10 }));
        Assert.True(drawing.Modified);

        form.CheckIdleTabs(DateTime.UtcNow.AddMinutes(2));
        Pump();
        var remaining = DocList(form);
        Assert.Equal(2, remaining.Count);
        Assert.Contains(dirtyDoc, remaining);
        Assert.Contains(activeDoc, remaining);
        Assert.Same(activeDoc, typeof(MainForm).GetField("_doc", AnyInstance)!.GetValue(form));

        form.CheckIdleTabs(DateTime.UtcNow.AddHours(2));
        Pump();
        Assert.Equal(2, DocList(form).Count);

        drawing.MarkSaved();
        form.CheckIdleTabs(DateTime.UtcNow.AddHours(3));
        Pump();
        remaining = DocList(form);
        Assert.Single(remaining);
        Assert.Same(activeDoc, remaining[0]);

        // PDF: blank windows behave as tabs too; dirty and active windows stay.
        var pdfs = Pdfs(form);
        var pdfsType = pdfs.GetType();
        var newPdfWindow = pdfsType.GetMethod("NewWindow", BindingFlags.Instance | BindingFlags.Public)!;
        newPdfWindow.Invoke(pdfs, null);
        newPdfWindow.Invoke(pdfs, null);
        var pdfWindows = (IList)pdfsType.GetField("_windows", AnyInstance)!.GetValue(pdfs)!;
        Assert.Equal(3, pdfWindows.Count);
        var dirtyPdf = pdfWindows[0]!;
        var activePdf = pdfWindows[2]!;
        var pdfActiveProp = pdfsType.GetProperty("Active")!;
        SetBackingField(dirtyPdf, "Dirty", true);

        form.CheckIdleTabs(DateTime.UtcNow.AddMinutes(2));
        Pump();
        Assert.Equal(2, pdfWindows.Count);
        Assert.Contains(dirtyPdf, pdfWindows.Cast<object>());
        Assert.Contains(activePdf, pdfWindows.Cast<object>());
        Assert.Same(activePdf, pdfActiveProp.GetValue(pdfs));

        SetBackingField(dirtyPdf, "Dirty", false);
        form.CheckIdleTabs(DateTime.UtcNow.AddHours(4));
        Pump();
        Assert.Single(pdfWindows.Cast<object>());
        Assert.Same(activePdf, pdfWindows[0]);
        Assert.Same(activePdf, pdfActiveProp.GetValue(pdfs));

        // PIC: a dirty picture is kept until it is saved, then closes when long inactive.
        form.SetPaintMode(true);
        var paint = typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;
        var paintType = paint.GetType();
        var newBlank = paintType.GetMethod("NewBlank", BindingFlags.Instance | BindingFlags.Public)!;
        newBlank.Invoke(paint, new object[] { 16, 16, SKColors.White });
        newBlank.Invoke(paint, new object[] { 16, 16, SKColors.Red });
        newBlank.Invoke(paint, new object[] { 16, 16, SKColors.Blue });
        var paintWindows = (IList)paintType.GetField("_windows", AnyInstance)!.GetValue(paint)!;
        Assert.Equal(3, paintWindows.Count);
        var dirtyPic = paintWindows[0]!;
        var activePic = paintWindows[2]!;
        var savedStateField = dirtyPic.GetType().GetField("SavedState", AnyInstance)!;
        savedStateField.SetValue(dirtyPic, null);
        var dirtyProp = dirtyPic.GetType().GetProperty("Dirty")!;
        Assert.True((bool)dirtyProp.GetValue(dirtyPic)!);

        form.CheckIdleTabs(DateTime.UtcNow.AddMinutes(2));
        Pump();
        Assert.Equal(2, paintWindows.Count);
        Assert.Contains(dirtyPic, paintWindows.Cast<object>());
        Assert.Contains(activePic, paintWindows.Cast<object>());
        Assert.Same(activePic, paintType.GetField("_active", AnyInstance)!.GetValue(paint));

        var history = dirtyPic.GetType().GetField("History", AnyInstance)!.GetValue(dirtyPic)!;
        var current = history.GetType().GetProperty("Current")!.GetValue(history);
        savedStateField.SetValue(dirtyPic, current);
        Assert.False((bool)dirtyProp.GetValue(dirtyPic)!);
        form.CheckIdleTabs(DateTime.UtcNow.AddHours(5));
        Pump();
        Assert.Single(paintWindows.Cast<object>());
        Assert.Same(activePic, paintWindows[0]);
    }

    private static Dictionary<ModuleKind, TextBox> IdleBoxes(SettingsDialog dialog) =>
        (Dictionary<ModuleKind, TextBox>)typeof(SettingsDialog).GetField("_idleTabMinutes", AnyInstance)!.GetValue(dialog)!;

    private static void ClickOk(SettingsDialog dialog)
    {
        var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
        ok.PerformClick();
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void SetBackingField(object target, string property, object? value)
    {
        var field = target.GetType().GetField($"<{property}>k__BackingField", AnyInstance);
        if (field != null) field.SetValue(target, value);
        else target.GetType().GetProperty(property, AnyInstance)!.SetValue(target, value);
    }

    private static List<object> DocList(MainForm form) =>
        ((IEnumerable)typeof(MainForm).GetField("_docs", AnyInstance)!.GetValue(form)!).Cast<object>().ToList();

    private static object Pdfs(MainForm form) =>
        typeof(MainForm).GetField("_pdfs", AnyInstance)!.GetValue(form)!;

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }
}
