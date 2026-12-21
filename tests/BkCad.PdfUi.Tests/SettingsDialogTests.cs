using System.Reflection;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Remote;
using BkCad.Editor;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class SettingsDialogTests
{
    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void GeneralPageOffersTrayDoubleClickTargets()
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
                AppModules.SetKeys(Array.Empty<string>());
                TrayDoubleClick.SetForTests(null);
                RemoteComponent.SetInstalledForTests(true);
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var modulesField = typeof(SettingsDialog).GetField("_modules", AnyInstance)!;
                var targetsField = typeof(SettingsDialog).GetField("_doubleClickTargets", AnyInstance)!;
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var targets = CheckMap(dialog, targetsField);
                    Assert.Equal(new[] { "Erp", "Pdf", "Pic", "TwoD", "ThreeD", "Mail", "Remote" }, targets.Keys);
                    Assert.Equal(new[] { "ERP", "PDF", "PIC", "2D", "3D", "EMAIL", "REMOTE" },
                        targets.Values.Select(c => c.Text));
                    Assert.All(targets.Values, c =>
                    {
                        Assert.False(c.Checked);
                        Assert.True(c.Enabled);
                    });
                    Assert.Equal("双击托盘图标打开", TranslationsZh.Map["Double-click tray icon opens"]);
                    Assert.Equal("选择双击时要打开的单个工作区；全部不选则显示主窗口。",
                        TranslationsZh.Map["Choose one workspace to open on double-click; leave all unchecked to show the main window."]);

                    // Checking one target clears the previous one.
                    targets["Mail"].Checked = true;
                    targets["TwoD"].Checked = true;
                    Assert.True(targets["TwoD"].Checked);
                    Assert.False(targets["Mail"].Checked);

                    // Turning a module off disables and clears its target; turning it back on re-enables it.
                    var modules = CheckMap(dialog, modulesField);
                    targets["Mail"].Checked = true;
                    modules["Mail"].Checked = false;
                    Assert.False(targets["Mail"].Checked);
                    Assert.False(targets["Mail"].Enabled);
                    modules["Mail"].Checked = true;
                    Assert.True(targets["Mail"].Enabled);
                    targets["Mail"].Checked = true;

                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.Equal(ModuleKind.Mail, TrayDoubleClick.Target);
                    Assert.Equal("mail", File.ReadAllText(Path.Combine(dataDir, "tray-double-click.txt")));
                }

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var targets = CheckMap(dialog, targetsField);
                    Assert.True(targets["Mail"].Checked);
                    Assert.False(targets["TwoD"].Checked);
                    targets["Mail"].Checked = false;
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.Null(TrayDoubleClick.Target);
                    Assert.Equal("", File.ReadAllText(Path.Combine(dataDir, "tray-double-click.txt")));
                }

                // REMOTE is offered only when its component is installed.
                RemoteComponent.SetInstalledForTests(false);
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var targets = CheckMap(dialog, targetsField);
                    Assert.False(targets.ContainsKey("Remote"));
                    Assert.Equal(6, targets.Count);
                }
            }
            finally
            {
                TrayDoubleClick.SetForTests(null);
                AppModules.SetKeys(Array.Empty<string>());
                RemoteComponent.SetInstalledForTests(null);
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void GeneralPageOffersManualCloudDownloadAndUpload()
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
                var calls = new List<string>();
                var actions = new SettingsDialogActions(
                    (key, _) => calls.Add("setting:" + key),
                    _ => calls.Add("theme"),
                    _ => calls.Add("language"),
                    () => new ThreeDSettings(),
                    _ => calls.Add("3d"),
                    _ => calls.Add("drafting"),
                    new MailAccountBook(),
                    new MailStorageSettings(),
                    new MailPreferences(),
                    _ => calls.Add("mail"),
                    _ => calls.Add("mail-prefs"));
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                using var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions });

                var buttons = dialog.Controls.SelectMany(Descendants).OfType<Button>().ToList();
                var download = Assert.Single(buttons, b => b.Text == "Download cloud settings");
                var upload = Assert.Single(buttons, b => b.Text == "Upload local settings to cloud");
                Assert.Equal("下载云端设置", TranslationsZh.Map["Download cloud settings"]);
                Assert.Equal("上传本地设置到云端", TranslationsZh.Map["Upload local settings to cloud"]);
                Assert.Equal("下载会用云端配置替换本机设置；上传会用本机设置覆盖云端配置。只有点击这两个按钮时才会上传或下载配置。",
                    TranslationsZh.Map["Download replaces this computer's settings with the cloud copy; upload overwrites the cloud copy. Settings are only uploaded or downloaded when you click these buttons."]);

                download.PerformClick();
                Assert.Equal(SettingsDialogOutcome.DownloadCloud, dialog.Outcome);
                Assert.Empty(calls);

                upload.PerformClick();
                Assert.Equal(SettingsDialogOutcome.UploadCloud, dialog.Outcome);
                Assert.Contains("setting:trackpadPan", calls);
                Assert.DoesNotContain("mail", calls);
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
    public void RemoteModuleAndHideOwnOptionFollowComponentInstallation()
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
                AppModules.SetKeys(Array.Empty<string>());
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var modulesField = typeof(SettingsDialog).GetField("_modules", AnyInstance)!;
                var hideOwnField = typeof(SettingsDialog).GetField("_remoteHideOwn", AnyInstance)!;

                RemoteComponent.SetInstalledForTests(true);
                bool? applied = null;
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { },
                    () => false, hide => applied = hide);
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var modules = CheckMap(dialog, modulesField);
                    Assert.True(modules.TryGetValue("Remote", out var remoteCheck));
                    Assert.True(remoteCheck!.Checked);
                    Assert.Equal(7, modules.Count);

                    var hideOwn = (CheckBox?)hideOwnField.GetValue(dialog);
                    Assert.NotNull(hideOwn);
                    Assert.False(hideOwn!.Checked);
                    hideOwn.Checked = true;

                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.True(applied);
                }

                RemoteComponent.SetInstalledForTests(false);
                applied = null;
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var modules = CheckMap(dialog, modulesField);
                    Assert.False(modules.ContainsKey("Remote"));
                    Assert.Equal(6, modules.Count);
                    Assert.Null(hideOwnField.GetValue(dialog));

                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.Null(applied);
                }
            }
            finally
            {
                RemoteComponent.SetInstalledForTests(null);
                AppModules.SetKeys(Array.Empty<string>());
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    private static Dictionary<string, CheckBox> CheckMap(SettingsDialog dialog, FieldInfo field)
    {
        var result = new Dictionary<string, CheckBox>();
        foreach (var entry in (System.Collections.IEnumerable)field.GetValue(dialog)!)
        {
            var type = entry.GetType();
            string key = type.GetProperty("Key")!.GetValue(entry)!.ToString()!;
            result[key] = (CheckBox)type.GetProperty("Value")!.GetValue(entry)!;
        }
        return result;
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
