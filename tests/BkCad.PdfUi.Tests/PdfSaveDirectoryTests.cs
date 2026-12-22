using System.Reflection;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Pdf;
using BkCad.Editor;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class PdfSaveDirectoryTests
{
    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void StoreDefaultsToDesktopAndPersistsFolder()
    {
        var root = TempRoot();
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            Assert.False(string.IsNullOrWhiteSpace(AppStore.DefaultPdfSaveDirectory));
            Assert.Equal(AppStore.DefaultPdfSaveDirectory, AppStore.LoadPdfSaveDirectory());

            var custom = Path.Combine(root, "pdf outputs");
            Assert.True(AppStore.SavePdfSaveDirectory("  " + custom + "  "));
            var full = Path.GetFullPath(custom);
            Assert.Equal(full, AppStore.LoadPdfSaveDirectory());
            Assert.Equal(full, File.ReadAllText(Path.Combine(dataDir, "pdf-save-dir.txt")).Trim());

            Assert.True(AppStore.SavePdfSaveDirectory("   "));
            Assert.Equal(AppStore.DefaultPdfSaveDirectory, AppStore.LoadPdfSaveDirectory());

            Assert.False(AppStore.SavePdfSaveDirectory(@"relative\pdfs"));
            Assert.Equal(AppStore.DefaultPdfSaveDirectory, AppStore.LoadPdfSaveDirectory());

            File.WriteAllText(Path.Combine(dataDir, "pdf-save-dir.txt"), "bad\0path");
            Assert.Equal(AppStore.DefaultPdfSaveDirectory, AppStore.LoadPdfSaveDirectory());

            File.Delete(Path.Combine(dataDir, "pdf-save-dir.txt"));
            Assert.Equal(AppStore.DefaultPdfSaveDirectory, AppStore.LoadPdfSaveDirectory());
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            Cleanup(root);
        }
    }

    [Fact]
    public void SaveDialogDirectoryPrefersLocalSourceThenConfiguredDefaultThenDesktop()
    {
        var root = TempRoot();
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            var localDir = Path.Combine(root, "local");
            Directory.CreateDirectory(localDir);
            var localPdf = Path.Combine(localDir, "drawing.pdf");
            File.WriteAllText(localPdf, "%PDF-1.4");
            var configured = Path.Combine(root, "defaults", "pdf");

            Assert.Equal(localDir, PdfWorkspace.ResolveInitialSaveDirectory(localPdf, configured, ""));
            Assert.Equal(localDir, PdfWorkspace.ResolveInitialSaveDirectory(new Uri(localPdf).AbsoluteUri, configured, ""));
            Assert.Equal(Path.GetFullPath(configured),
                PdfWorkspace.ResolveInitialSaveDirectory("https://example.com/files/drawing.pdf", configured, ""));
            Assert.True(Directory.Exists(configured));
            Assert.Equal(Path.GetFullPath(configured),
                PdfWorkspace.ResolveInitialSaveDirectory(null, configured, ""));
            Assert.Equal(Path.GetFullPath(configured),
                PdfWorkspace.ResolveInitialSaveDirectory(Path.Combine(root, "gone", "drawing.pdf"), configured, ""));

            var fresh = Path.Combine(root, "defaults", "fresh");
            Assert.Equal(Path.GetFullPath(fresh), PdfWorkspace.ResolveInitialSaveDirectory("blob:https://example.com/x", fresh, ""));
            Assert.True(Directory.Exists(fresh));

            // A blocked configured folder falls back to the Desktop, not the blocker path.
            var blocker = Path.Combine(root, "blocker");
            File.WriteAllText(blocker, "x");
            Assert.Equal(AppStore.DefaultPdfSaveDirectory,
                PdfWorkspace.ResolveInitialSaveDirectory("data:application/pdf;base64,AA", blocker, ""));

            Assert.False(PdfWorkspace.TryGetLocalFilePath("https://example.com/a.pdf", out _));
            Assert.False(PdfWorkspace.TryGetLocalFilePath("blob:https://example.com/id", out _));
            Assert.False(PdfWorkspace.TryGetLocalFilePath("data:application/pdf;base64,AA", out _));
            Assert.False(PdfWorkspace.TryGetLocalFilePath(@"relative\drawing.pdf", out _));
            Assert.True(PdfWorkspace.TryGetLocalFilePath(localPdf, out var fullLocal));
            Assert.Equal(Path.GetFullPath(localPdf), fullLocal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            Cleanup(root);
        }
    }

    [Fact]
    public void SettingsDialogShowsAndPersistsDefaultSaveFolder()
    {
        UiHost.Run(() =>
        {
            var root = TempRoot();
            var dataDir = Path.Combine(root, "data");
            Directory.CreateDirectory(dataDir);
            var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
            var previousLang = Loc.Current;
            Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
            try
            {
                Loc.Set(Lang.En);
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });
                var custom = Path.Combine(root, "saved", "pdfs");

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var box = Field<TextBox>(dialog, "_pdfSaveDirectory");
                    Assert.Equal(AppStore.DefaultPdfSaveDirectory, box.Text);
                    Assert.Contains(dialog.Controls.SelectMany(Descendants).OfType<Label>(),
                        label => label.Text == "Default save folder");
                    box.Text = "  " + custom + "  ";
                    ClickOk(dialog);
                }
                Assert.Equal(Path.GetFullPath(custom), AppStore.LoadPdfSaveDirectory());
                Assert.True(Directory.Exists(custom));

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var box = Field<TextBox>(dialog, "_pdfSaveDirectory");
                    Assert.Equal(Path.GetFullPath(custom), box.Text);

                    box.Text = @"relative\folder";
                    ClickOk(dialog);
                    var hint = Field<Label>(dialog, "_pdfSaveHint");
                    Assert.Contains("cannot be used", hint.Text);
                    Assert.Equal(ThemeManager.Active.Danger.ToArgb(), hint.ForeColor.ToArgb());
                    Assert.Equal(Path.GetFullPath(custom), AppStore.LoadPdfSaveDirectory());

                    // An empty folder means the default Desktop location.
                    box.Text = "   ";
                    ClickOk(dialog);
                }
                Assert.Equal(AppStore.DefaultPdfSaveDirectory, AppStore.LoadPdfSaveDirectory());
                Assert.Equal("默认保存目录", TranslationsZh.Map["Default save folder"]);
                Assert.Equal("PDF 默认保存目录、标签页与窗口。", TranslationsZh.Map["PDF save folder, tabs and windows."]);
            }
            finally
            {
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                Cleanup(root);
            }
        }, TimeSpan.FromSeconds(30));
    }

    private static string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static T Field<T>(SettingsDialog dialog, string name) =>
        (T)typeof(SettingsDialog).GetField(name, AnyInstance)!.GetValue(dialog)!;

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
}
