using System.Reflection;
using System.Windows.Threading;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Remote;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class SettingsDialogTests
{
    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void ModulesPageOffersTrayDoubleClickTargets()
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
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var targets = CheckMap(dialog, targetsField);
                    Assert.Equal(new[] { "MainWindow", "Erp", "Mail", "Pdf", "Pic", "TwoD", "Remote" },
                        targets.Keys);
                    Assert.Equal(new[] { "Main window", "ERP", "EMAIL", "PDF", "PIC", "2D", "REMOTE" },
                        targets.Values.Select(c => c.Text));
                    Assert.True(targets["MainWindow"].Checked);
                    Assert.All(targets.Values.Skip(1), c => Assert.False(c.Checked));
                    Assert.All(targets.Values, c => Assert.True(c.Enabled));
                    Assert.Equal("双击托盘图标打开", TranslationsZh.Map["Double-click tray icon opens"]);
                    Assert.Equal("选择双击时打开的内容：主窗口或某个工作区。",
                        TranslationsZh.Map["Choose what a double click opens: the main window or a workspace."]);

                    // Selecting one target clears the previous one.
                    targets["Mail"].Checked = true;
                    Assert.False(targets["MainWindow"].Checked);
                    targets["TwoD"].Checked = true;
                    Assert.True(targets["TwoD"].Checked);
                    Assert.False(targets["Mail"].Checked);

                    // Turning a module off disables its target and falls back to the main window; turning it back on re-enables it.
                    var modules = CheckMap(dialog, modulesField);
                    targets["Mail"].Checked = true;
                    modules["Mail"].Checked = false;
                    Assert.False(targets["Mail"].Enabled);
                    Assert.True(targets["MainWindow"].Checked);
                    modules["Mail"].Checked = true;
                    Assert.True(targets["Mail"].Enabled);
                    Assert.True(targets["MainWindow"].Checked);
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
                    Assert.False(targets["MainWindow"].Checked);
                    targets["MainWindow"].Checked = true;
                    Assert.False(targets["Mail"].Checked);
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
    public void ModulesPageOffersTraySingleClickTargets()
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
                TraySingleClick.SetForTests(TraySingleClickTarget.RecentWindow);
                TrayDoubleClick.SetForTests(null);
                RemoteComponent.SetInstalledForTests(true);
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var modulesField = typeof(SettingsDialog).GetField("_modules", AnyInstance)!;
                var targetsField = typeof(SettingsDialog).GetField("_singleClickTargets", AnyInstance)!;
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var targets = CheckMap(dialog, targetsField);
                    Assert.Equal(new[]
                    {
                        "RecentWindow", "MainWindow", "Erp", "Mail", "Pdf", "Pic", "TwoD", "Remote",
                    }, targets.Keys);
                    Assert.Equal(new[]
                    {
                        "Recent window", "Main window", "ERP", "EMAIL", "PDF", "PIC", "2D", "REMOTE",
                    }, targets.Values.Select(c => c.Text));
                    Assert.True(targets["RecentWindow"].Checked);
                    Assert.All(targets.Values.Skip(1), c => Assert.False(c.Checked));
                    Assert.All(targets.Values, c => Assert.True(c.Enabled));
                    Assert.Equal("单击托盘图标打开", TranslationsZh.Map["Single-click tray icon opens"]);
                    Assert.Equal("选择单击时打开的内容：最近使用的窗口、主窗口或某个工作区。",
                        TranslationsZh.Map["Choose what a single click opens: the most recent window, the main window, or a workspace."]);
                    Assert.Equal("最近使用的窗口", TranslationsZh.Map["Recent window"]);
                    Assert.Equal("主窗口", TranslationsZh.Map["Main window"]);

                    // Selecting one target clears the previous one.
                    targets["MainWindow"].Checked = true;
                    Assert.True(targets["MainWindow"].Checked);
                    Assert.False(targets["RecentWindow"].Checked);
                    targets["Mail"].Checked = true;
                    Assert.True(targets["Mail"].Checked);
                    Assert.False(targets["MainWindow"].Checked);

                    // Turning a module off disables its target and falls back to the recent window.
                    var modules = CheckMap(dialog, modulesField);
                    modules["Mail"].Checked = false;
                    Assert.False(targets["Mail"].Enabled);
                    Assert.False(targets["Mail"].Checked);
                    Assert.True(targets["RecentWindow"].Checked);
                    modules["Mail"].Checked = true;
                    Assert.True(targets["Mail"].Enabled);
                    Assert.True(targets["RecentWindow"].Checked);
                    targets["Mail"].Checked = true;

                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.Equal(TraySingleClickTarget.Mail, TraySingleClick.Target);
                    Assert.Equal("mail", File.ReadAllText(Path.Combine(dataDir, "tray-single-click.txt")));
                }

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var targets = CheckMap(dialog, targetsField);
                    Assert.True(targets["Mail"].Checked);
                    Assert.False(targets["RecentWindow"].Checked);
                    targets["MainWindow"].Checked = true;
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.Equal(TraySingleClickTarget.MainWindow, TraySingleClick.Target);
                    Assert.Equal("main", File.ReadAllText(Path.Combine(dataDir, "tray-single-click.txt")));
                }

                // REMOTE is offered only when its component is installed.
                RemoteComponent.SetInstalledForTests(false);
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var targets = CheckMap(dialog, targetsField);
                    Assert.False(targets.ContainsKey("Remote"));
                    Assert.Equal(7, targets.Count);
                }

                // A stored workspace whose module is off starts on the recent-window fallback.
                RemoteComponent.SetInstalledForTests(true);
                AppModules.Save(new[] { AppModule.Mail });
                TraySingleClick.SetForTests(TraySingleClickTarget.Mail);
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var targets = CheckMap(dialog, targetsField);
                    Assert.True(targets["RecentWindow"].Checked);
                    Assert.False(targets["Mail"].Checked);
                    Assert.False(targets["Mail"].Enabled);
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.Target);
                    Assert.Equal("recent", File.ReadAllText(Path.Combine(dataDir, "tray-single-click.txt")));
                }
            }
            finally
            {
                TraySingleClick.SetForTests(TraySingleClickTarget.RecentWindow);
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
    public void ModulesPageGroupsModuleAndTraySettingsAndPicPageOffersScreenshotShortcut()
    {
        UiHost.Run(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
            var dataDir = Path.Combine(root, "data");
            Directory.CreateDirectory(dataDir);
            var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
            var previousLang = Loc.Current;
            Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
            RoamService.Shared.ClearSessionForTests();
            try
            {
                Loc.Set(Lang.En);
                AppModules.SetKeys(Array.Empty<string>());
                RemoteComponent.SetInstalledForTests(true);
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                using var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions });
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = new Point(40, 40);
                dialog.Show();
                PumpIdle();

                var frame = Field<SettingsFrame>(dialog, "_frame");
                Assert.Equal(9, frame.TabCount);
                var moduleTabs = Field<Dictionary<ModuleKind, int>>(dialog, "_moduleTabIndex");
                var modules = CheckMap(dialog, typeof(SettingsDialog).GetField("_modules", AnyInstance)!);
                var trayTools = Field<Dictionary<TrayTool, CheckBox>>(dialog, "_trayTools").Values.ToList();
                var singleClick = Field<Dictionary<TraySingleClickTarget, RadioButton>>(dialog, "_singleClickTargets").Values.ToList();
                var doubleClick = Field<Dictionary<string, RadioButton>>(dialog, "_doubleClickTargets").Values.ToList();
                var screenshot = Field<HotkeyBox>(dialog, "_screenshotHotkey");
                Assert.False(modules["Mail"].IsVisible, "module toggles should not be on the General page");
                Assert.False(screenshot.IsVisible, "the screenshot shortcut should not be on the General page");

                frame.Select(1);
                PumpIdle();
                Assert.True(modules["Mail"].IsVisible, "module toggles should be on the Modules page");
                Assert.True(trayTools[0].IsVisible, "tray menu tools should be on the Modules page");
                Assert.True(singleClick[0].IsVisible, "single-click targets should be on the Modules page");
                Assert.True(doubleClick[0].IsVisible, "double-click targets should be on the Modules page");
                Assert.False(screenshot.IsVisible);

                frame.Select(moduleTabs[ModuleKind.Pic]);
                PumpIdle();
                Assert.True(screenshot.IsVisible, "the screenshot shortcut should be on the PIC page");
                Assert.False(modules["Mail"].IsVisible);
                Assert.False(trayTools[0].IsVisible);
                Assert.Equal("模块、托盘菜单与托盘单击/双击行为。",
                    TranslationsZh.Map["Modules, tray menu and tray click behavior."]);
                Assert.Equal("图片标签页、窗口与截图快捷键。",
                    TranslationsZh.Map["Picture tabs, windows and screenshot shortcut."]);
            }
            finally
            {
                RemoteComponent.SetInstalledForTests(null);
                AppModules.SetKeys(Array.Empty<string>());
                RoamService.Shared.ClearSessionForTests();
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void PicPageOffersEditableScreenshotShortcutWithoutSignIn()
    {
        UiHost.Run(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
            var dataDir = Path.Combine(root, "data");
            Directory.CreateDirectory(dataDir);
            var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
            var previousLang = Loc.Current;
            Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
            RoamService.Shared.ClearSessionForTests();
            try
            {
                Loc.Set(Lang.En);
                ScreenshotHotkey.Load();
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var box = Field<HotkeyBox>(dialog, "_screenshotHotkey");
                    Assert.Equal(ScreenshotHotkey.Default, box.Gesture);
                    Assert.Equal("Alt+X", box.Gesture.Format());
                    Assert.True(box.Enabled, "the screenshot shortcut is not gated on the ERP session");
                    Assert.False(Field<CheckBox>(dialog, "_translateOn").Enabled);

                    var gesture = new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, 0x58);
                    box.Gesture = gesture;
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.Equal("Ctrl+Alt+X", AppStore.LoadScreenshotHotkey());
                    Assert.Equal("Ctrl+Alt+X", File.ReadAllText(Path.Combine(dataDir, "screenshot-hotkey.txt")));
                    Assert.Equal(gesture, ScreenshotHotkey.Current);
                }

                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var box = Field<HotkeyBox>(dialog, "_screenshotHotkey");
                    Assert.Equal(new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, 0x58), box.Gesture);
                    var reset = Field<Button>(dialog, "_resetScreenshotHotkey");
                    reset.PerformClick();
                    Assert.Equal(ScreenshotHotkey.Default, box.Gesture);
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                    Assert.Equal("Alt+X", AppStore.LoadScreenshotHotkey());
                }
            }
            finally
            {
                ScreenshotHotkey.CommitEdit(ScreenshotHotkey.Default);
                RoamService.Shared.ClearSessionForTests();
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
                RoamService.Shared.SetSessionForTests("alice", "test-token");
                var calls = new List<string>();
                var actions = new SettingsDialogActions(
                    (key, _) => calls.Add("setting:" + key),
                    _ => calls.Add("theme"),
                    _ => calls.Add("language"),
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
                RoamService.Shared.ClearSessionForTests();
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void GeneralPageOffersLogFolderButtons()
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
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                using var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions });

                var appLogs = Field<Button>(dialog, "_openAppLogs");
                var serviceLogs = Field<Button>(dialog, "_openServiceLogs");
                Assert.Equal("Open app log folder", appLogs.Text);
                Assert.Equal("Open service log folder", serviceLogs.Text);
                Assert.Equal("打开应用日志文件夹", TranslationsZh.Map["Open app log folder"]);
                Assert.Equal("打开服务日志文件夹", TranslationsZh.Map["Open service log folder"]);
                Assert.Equal("日志", TranslationsZh.Map["Logs"]);
                Assert.Equal("无法打开日志文件夹。", TranslationsZh.Map["Could not open the log folder."]);
                Assert.Contains("无需管理员权限", TranslationsZh.Map[
                    "App logs (app.log and crash reports) are kept in your user folder. Service logs share one logs folder that standard users can open read-only without administrator approval."]);
                Assert.Equal(AppInfo.AppLogFolder, Path.Combine(dataDir, "logs"));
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
    public async Task SignedOutGatesErpFeaturesShowsHintsAndFollowsSessionChanges()
    {
        await UiHost.RunAsync(async () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
            var dataDir = Path.Combine(root, "data");
            Directory.CreateDirectory(dataDir);
            var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
            var previousLang = Loc.Current;
            var oldFactory = TranslateAccess.ClientFactory;
            Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
            RoamService.Shared.ClearSessionForTests();
            TranslateAccess.Reset();
            TranslateAccess.ClientFactory = () => new ErpTranslateClient(
                new HttpClient(new FailingHandler()), "https://erp.test/", () => "tok",
                (_, _) => Task.FromResult<string?>(null));
            Tooltips.Hide();
            SettingsDialog? dialog = null;
            try
            {
                Loc.Set(Lang.En);
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions });
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = new Point(40, 40);
                dialog.Show();
                PumpIdle();

                var download = Field<Button>(dialog, "_downloadCloud");
                var upload = Field<Button>(dialog, "_uploadCloud");
                var gate = Field<List<Control>>(dialog, "_translateGateControls");
                var syncHint = Field<Label>(dialog, "_syncHint");
                var engineHint = Field<Label>(dialog, "_translateEngineHint");
                var frame = Field<SettingsFrame>(dialog, "_frame");

                Assert.False(download.Enabled);
                Assert.False(upload.Enabled);
                Assert.All(gate, control => Assert.False(control.Enabled));
                Assert.Equal(ErpSessionUi.RoamHint, syncHint.Text);
                Assert.Equal(ErpSessionUi.TranslationHint, engineHint.Text);
                download.PerformClick();
                upload.PerformClick();
                Assert.Equal(SettingsDialogOutcome.None, dialog.Outcome);

                RaiseMouseMove(dialog, download);
                var cloudTip = GateTip();
                Assert.NotNull(cloudTip);
                Assert.Equal(download.Text, cloudTip!.Title);
                Assert.Equal(ErpSessionUi.RoamHint, cloudTip.Desc);

                RaiseMouseMove(dialog, null);
                Assert.Null(GateTip());

                frame.Select(1);
                PumpIdle();
                var translateOn = Field<CheckBox>(dialog, "_translateOn");
                Assert.True(translateOn.IsVisible, "the tray-menu toggle should be visible on the Modules page");
                RaiseMouseMove(dialog, translateOn);
                var translateTip = GateTip();
                Assert.NotNull(translateTip);
                Assert.Equal(translateOn.Text, translateTip!.Title);
                Assert.Equal(ErpSessionUi.TranslationHint, translateTip.Desc);

                RaiseMouseMove(dialog, null);
                frame.Select(3);
                PumpIdle();
                var shotHotkey = Field<HotkeyBox>(dialog, "_shotHotkey");
                Assert.True(shotHotkey.IsVisible, "the shortcut box should be visible on the Translate page");
                RaiseMouseMove(dialog, shotHotkey);
                var hotkeyTip = GateTip();
                Assert.NotNull(hotkeyTip);
                Assert.Equal(Loc.T("Shortcut"), hotkeyTip!.Title);
                Assert.Equal(ErpSessionUi.TranslationHint, hotkeyTip.Desc);

                await RoamService.Shared.HandleErpSessionAsync("alice",
                    "aaaaaaaaaaaaaaaaaaaa.bbbbbbbbbb.cccccccccc", remember: false);
                PumpIdle();
                await Task.Delay(50);
                PumpIdle();
                Assert.True(download.Enabled);
                Assert.True(upload.Enabled);
                Assert.All(gate, control => Assert.True(control.Enabled));
                Assert.Equal(Loc.T("Download replaces this computer's settings with the cloud copy; upload overwrites the cloud copy. Settings are only uploaded or downloaded when you click these buttons."),
                    syncHint.Text);
                Assert.Equal(Loc.T("Engines are assigned to your account by the server. Only the engines enabled for this account are listed."),
                    engineHint.Text);

                frame.Select(0);
                PumpIdle();
                Tooltips.Hide();
                RaiseMouseMove(dialog, download);
                Assert.Null(GateTip());

                await RoamService.Shared.HandleErpSessionClearedAsync();
                PumpIdle();
                Assert.False(download.Enabled);
                Assert.False(upload.Enabled);
                Assert.All(gate, control => Assert.False(control.Enabled));
                Assert.Equal(ErpSessionUi.RoamHint, syncHint.Text);
                Assert.Equal(ErpSessionUi.TranslationHint, engineHint.Text);
            }
            finally
            {
                Tooltips.Hide();
                if (dialog != null)
                {
                    if (!dialog.IsDisposed) dialog.Close();
                    dialog.Dispose();
                }
                TranslateAccess.ClientFactory = oldFactory;
                TranslateAccess.Reset();
                RoamService.Shared.ClearSessionForTests();
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void EmailPageStacksCardsInOneColumn()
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
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook
                    {
                        Accounts = new List<MailAccount> { new() { Email = "alice@example.com" } },
                        ActiveEmail = "alice@example.com",
                    },
                    new MailStorageSettings(),
                    new MailPreferences(),
                    _ => { }, _ => { });
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                using var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions });
                dialog.Show();
                PumpIdle();
                var frame = Field<SettingsFrame>(dialog, "_frame");
                var moduleTab = Field<Dictionary<ModuleKind, int>>(dialog, "_moduleTabIndex");
                frame.Select(moduleTab[ModuleKind.Mail]);
                PumpIdle();
                Application.DoEvents();
                dialog.Refresh();
                Application.DoEvents();

                var mail = Field<MailAccountsPanel>(dialog, "_mailPanel");
                var prefs = Field<MailPreferencesPanel>(dialog, "_mailPrefsPanel");
                var page = Assert.IsType<TableLayoutPanel>(mail.Parent);
                Assert.Same(page, prefs.Parent);
                Assert.Equal(1, page.ColumnCount);
                Assert.Equal(page.Controls.IndexOf(mail) + 1, page.Controls.IndexOf(prefs));
                Assert.Equal(SettingsUi.PageWidth, mail.Width);
                Assert.Equal(mail.Width, prefs.Width);
                foreach (var card in mail.Controls.OfType<SettingsCard>())
                {
                    Assert.Equal(DockStyle.Top, card.Dock);
                    Assert.Equal(SettingsUi.PageWidth, card.Width);
                }
                foreach (var card in prefs.Controls.OfType<SettingsCard>())
                {
                    Assert.Equal(DockStyle.Top, card.Dock);
                    Assert.Equal(SettingsUi.PageWidth, card.Width);
                }
                Assert.Equal(3, mail.Controls.OfType<SettingsCard>().Count());
                var prefCards = prefs.Controls.OfType<SettingsCard>().ToList();
                Assert.Equal(4, prefCards.Count);
                Assert.Equal(4, prefCards.Select(card => card.Tint).Distinct().Count());
                Assert.All(prefCards, card => Assert.Contains(card.Tint, SettingsCard.Palette));
                Assert.Equal("Display", prefCards[0].Controls.OfType<Label>().First().Text);
                Assert.Equal("Priority reminders", prefCards[1].Controls.OfType<Label>().First().Text);
                Assert.Equal("Writing", prefCards[2].Controls.OfType<Label>().First().Text);
                Assert.Equal("Attachments", prefCards[3].Controls.OfType<Label>().First().Text);

                var pageCards = new List<SettingsCard>();
                void CollectCards(Control control)
                {
                    if (control is SettingsCard card)
                    {
                        pageCards.Add(card);
                        return;
                    }
                    foreach (Control child in control.Controls) CollectCards(child);
                }
                foreach (Control child in page.Controls) CollectCards(child);
                Assert.Equal(8, pageCards.Count);
                Assert.True(SettingsCard.Palette.Length >= 30);
                Assert.Equal(SettingsCard.Palette.Length, SettingsCard.Palette.Distinct().Count());
                var emailStart = Array.IndexOf(SettingsCard.Palette, pageCards[0].Tint);
                Assert.True(emailStart >= 0);
                for (var i = 0; i < pageCards.Count; i++)
                    Assert.Equal(SettingsCard.Palette[(emailStart + i) % SettingsCard.Palette.Length], pageCards[i].Tint);
                Assert.Equal(pageCards.Count, pageCards.Select(card => card.Tint).Distinct().Count());

                var fills = SettingsCard.Palette.Select(tint => SettingsCard.CardColors(tint).Fill).ToList();
                Assert.Equal(SettingsCard.Palette.Length, fills.Distinct().Count());
                var white = SettingsCard.CardColors(SettingsCardTint.White);
                var blue = SettingsCard.CardColors(SettingsCardTint.Blue);
                var yellow = SettingsCard.CardColors(SettingsCardTint.Yellow);
                Assert.NotEqual(white.Fill, blue.Fill);
                Assert.NotEqual(white.Fill, yellow.Fill);
                Assert.NotEqual(blue.Fill, yellow.Fill);
                Assert.True(blue.Fill.B > blue.Fill.R);
                Assert.True(yellow.Fill.R > yellow.Fill.B);
                var green = SettingsCard.CardColors(SettingsCardTint.Green);
                Assert.True(green.Fill.G > green.Fill.R && green.Fill.G > green.Fill.B);
                Assert.Equal("邮箱同步", TranslationsZh.Map["Mailbox sync"]);
                dialog.Close();
            }
            finally
            {
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    private static T Field<T>(SettingsDialog dialog, string name) =>
        (T)typeof(SettingsDialog).GetField(name, AnyInstance)!.GetValue(dialog)!;

    private static void RaiseMouseMove(Form dialog, Control? control)
    {
        MouseEventArgs args;
        if (control == null)
        {
            args = new MouseEventArgs(MouseButtons.None, 1, 2, 2, 0);
        }
        else
        {
            var screen = control.PointToScreen(new Point(control.Width / 2, control.Height / 2));
            var p = dialog.PointToClient(screen);
            args = new MouseEventArgs(MouseButtons.None, 1, p.X, p.Y, 0);
        }
        var method = typeof(Form).GetMethod("RaiseMouseMove", AnyInstance)
            ?? throw new MissingMethodException(nameof(Form), "RaiseMouseMove");
        method.Invoke(dialog, new object[] { args });
    }

    private static TipSpec? GateTip() =>
        (TipSpec?)typeof(Tooltips).GetField("_tip", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);

    private static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void RemoteModuleFollowsComponentInstallation()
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

                RemoteComponent.SetInstalledForTests(true);
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var modules = CheckMap(dialog, modulesField);
                    Assert.True(modules.TryGetValue("Remote", out var remoteCheck));
                    Assert.True(remoteCheck!.Checked);
                    Assert.Equal(6, modules.Count);

                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                }

                RemoteComponent.SetInstalledForTests(false);
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var modules = CheckMap(dialog, modulesField);
                    Assert.False(modules.ContainsKey("Remote"));
                    Assert.Equal(5, modules.Count);

                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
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
            var key = type.GetProperty("Key")!.GetValue(entry)?.ToString() ?? "MainWindow";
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
