using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Pdf;
using BkCad.Core;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class StartupWindowSettingsTests
{
    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private sealed class DataDirScope : IDisposable
    {
        private readonly string? _old;

        public DataDirScope()
        {
            _old = Environment.GetEnvironmentVariable("BKCad_DATA");
            Dir = Path.Combine(Path.GetTempPath(), "BkCad.StartupWindow.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Environment.SetEnvironmentVariable("BKCad_DATA", Dir);
        }

        public string Dir { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", _old);
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    [Fact]
    public void AppStore_StartupWindowDefaultsToPercentagesAndPersistsModes()
    {
        using var scope = new DataDirScope();
        var defaults = new StartupWindowSettings(StartupWindowMode.Percent, 75, 87.5);
        Assert.Equal(defaults, AppStore.LoadStartupWindow());

        Assert.True(AppStore.SaveStartupWindow(new StartupWindowSettings(StartupWindowMode.Percent, 60.5, 70.25)));
        Assert.Equal(new StartupWindowSettings(StartupWindowMode.Percent, 60.5, 70.25), AppStore.LoadStartupWindow());

        Assert.True(AppStore.SaveStartupWindow(new StartupWindowSettings(StartupWindowMode.Maximized, 60, 70)));
        Assert.Equal(new StartupWindowSettings(StartupWindowMode.Maximized, 60, 70), AppStore.LoadStartupWindow());
        Assert.Contains("\"mode\":\"maximized\"", File.ReadAllText(Path.Combine(scope.Dir, "startup-window.json")));

        Assert.True(AppStore.SaveStartupWindow(new StartupWindowSettings(StartupWindowMode.MinimizedToTray, 55, 65)));
        Assert.Equal(new StartupWindowSettings(StartupWindowMode.MinimizedToTray, 55, 65), AppStore.LoadStartupWindow());
    }

    [Fact]
    public void AppStore_StartupWindowDamagedOrOutOfRangeValuesFallBackAndClamp()
    {
        using var scope = new DataDirScope();
        var path = Path.Combine(scope.Dir, "startup-window.json");
        var defaults = StartupWindowSettings.Default;

        File.WriteAllText(path, "{ broken");
        Assert.Equal(defaults, AppStore.LoadStartupWindow());

        File.WriteAllText(path, "{\"mode\":\"percent\",\"widthPercent\":5,\"heightPercent\":250}");
        Assert.Equal(new StartupWindowSettings(StartupWindowMode.Percent, 10, 100), AppStore.LoadStartupWindow());

        File.WriteAllText(path, "{\"mode\":\"unknown\",\"widthPercent\":\"wide\",\"heightPercent\":55}");
        Assert.Equal(new StartupWindowSettings(StartupWindowMode.Percent, 75, 55), AppStore.LoadStartupWindow());
    }

    [Fact]
    public void InitialWindowFor_AppliesConfiguredPercentagesAndMaximizedMode()
    {
        var screen = new Rectangle(0, 0, 2560, 1440);
        var minimum = new Size(900, 600);

        var (size, maximized) = MainForm.InitialWindowFor(screen, minimum,
            new StartupWindowSettings(StartupWindowMode.Percent, 50, 50));
        Assert.False(maximized);
        Assert.Equal(new Size(1280, 720), size);

        var (maxSize, isMaximized) = MainForm.InitialWindowFor(screen, minimum,
            new StartupWindowSettings(StartupWindowMode.Maximized, 50, 50));
        Assert.True(isMaximized);
        Assert.Equal(Size.Empty, maxSize);

        // Minimized-to-tray still sizes an explicitly opened main window by the saved percentages.
        var (traySize, trayMaximized) = MainForm.InitialWindowFor(screen, minimum,
            new StartupWindowSettings(StartupWindowMode.MinimizedToTray, 50, 50));
        Assert.False(trayMaximized);
        Assert.Equal(new Size(1280, 720), traySize);

        var (clampedSize, clampedMaximized) = MainForm.InitialWindowFor(screen, minimum,
            new StartupWindowSettings(StartupWindowMode.Percent, 50, 20));
        Assert.False(clampedMaximized);
        Assert.Equal(new Size(1280, 600), clampedSize);

        var (_, screenTooSmall) = MainForm.InitialWindowFor(new Rectangle(0, 0, 800, 720), minimum);
        Assert.True(screenTooSmall);
    }

    [Fact]
    public void DimensionWindow_InitialBoundsFollowConfiguredPercentage()
    {
        var screen = new Rectangle(0, 0, 3440, 1440);
        var work = new Rectangle(0, 0, 3440, 1392);
        var settings = new StartupWindowSettings(StartupWindowMode.Percent, 40, 80);

        var (bounds, maximized) = DimensionWindow.InitialBoundsFor(screen, work, settings);

        Assert.False(maximized);
        Assert.Equal(new Rectangle(1032, 120, 1376, 1152), bounds);

        var hdScreen = new Rectangle(0, 0, 1920, 1080);
        var hdWork = new Rectangle(0, 0, 1920, 1040);
        var (hdBounds, hdMaximized) = DimensionWindow.InitialBoundsFor(hdScreen, hdWork,
            new StartupWindowSettings(StartupWindowMode.Percent, 50, 50));

        Assert.False(hdMaximized);
        Assert.Equal(new Rectangle(480, 250, 960, 540), hdBounds);
    }

    [Fact]
    public void DimensionWindow_InitialBoundsClampToMinimumAndHonorMaximizedMode()
    {
        var screen = new Rectangle(-1920, 0, 1920, 1080);
        var work = new Rectangle(-1920, 0, 1920, 1040);

        var (clamped, clampedMaximized) = DimensionWindow.InitialBoundsFor(screen, work,
            new StartupWindowSettings(StartupWindowMode.Percent, 10, 10));
        Assert.False(clampedMaximized);
        Assert.Equal(new Rectangle(-1360, 270, 800, 500), clamped);

        var (maximum, isMaximized) = DimensionWindow.InitialBoundsFor(screen, work,
            new StartupWindowSettings(StartupWindowMode.Maximized, 40, 80));
        Assert.True(isMaximized);
        Assert.Equal(work, maximum);
    }

    [Fact]
    public void StartsInTray_OnlyForMinimizedToTrayMode()
    {
        var tray = new StartupWindowSettings(StartupWindowMode.MinimizedToTray, 75, 87.5);
        Assert.True(AppWindows.StartsInTray(tray));
        Assert.False(AppWindows.StartsInTray(new StartupWindowSettings(StartupWindowMode.Maximized, 75, 87.5)));
        Assert.False(AppWindows.StartsInTray(StartupWindowSettings.Default));
    }

    [Fact]
    public void MainForm_ApplyStartupWindowNow_UpdatesCurrentWindow()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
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
                        var percent = new StartupWindowSettings(StartupWindowMode.Percent, 50, 50);
                        var (expectedSize, expectedMaximized) =
                            MainForm.InitialWindowFor(Screen.PrimaryScreen.Bounds, form.MinimumSize, percent);
                        form.ApplyStartupWindowNow(percent);
                        Assert.Equal(expectedMaximized, form.WindowState == FormWindowState.Maximized);
                        if (!expectedMaximized) Assert.Equal(expectedSize, form.Size);

                        form.ApplyStartupWindowNow(new StartupWindowSettings(StartupWindowMode.Maximized, 50, 50));
                        Assert.Equal(FormWindowState.Maximized, form.WindowState);

                        form.ApplyStartupWindowNow(percent);
                        Assert.Equal(expectedMaximized, form.WindowState == FormWindowState.Maximized);
                        if (!expectedMaximized) Assert.Equal(expectedSize, form.Size);

                        form.ApplyStartupWindowNow(new StartupWindowSettings(StartupWindowMode.MinimizedToTray, 50, 50));
                        Assert.False(form.Visible);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        try
                        {
                            if (!form.IsDisposed)
                            {
                                form.RestoreFromTray();
                                form.Close();
                            }
                        }
                        catch
                        {
                        }
                    }
                };
                Application.Run(form);
                if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            }, TimeSpan.FromSeconds(60));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public void MainForm_DetachedWindow_UsesConfiguredStartupSize()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        try
        {
            Loc.Set(Lang.En);
            var configured = new StartupWindowSettings(StartupWindowMode.Percent, 45, 85);
            Assert.True(AppStore.SaveStartupWindow(configured));
            UiHost.Run(() =>
            {
                Exception? error = null;
                using var form = new MainForm(detached: true);
                var (expectedSize, expectedMaximized) =
                    MainForm.InitialWindowFor(Screen.PrimaryScreen.Bounds, form.MinimumSize, configured);
                form.Shown += (_, _) =>
                {
                    try
                    {
                        Assert.Equal(expectedMaximized, form.WindowState == FormWindowState.Maximized);
                        if (!expectedMaximized) Assert.Equal(expectedSize, form.Size);
                        form.Close();
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                        form.Close();
                    }
                };
                Application.Run(form);
                if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public void SettingsDialog_StartupWindowShowsResolutionValidatesPercentagesAndSaves()
    {
        UiHost.Run(() =>
        {
            using var scope = new DataDirScope();
            var previousLang = Loc.Current;
            try
            {
                Loc.Set(Lang.En);
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var percentField = typeof(SettingsDialog).GetField("_startupPercent", AnyInstance)!;
                var maximizedField = typeof(SettingsDialog).GetField("_startupMaximized", AnyInstance)!;
                var trayField = typeof(SettingsDialog).GetField("_startupTray", AnyInstance)!;
                var widthField = typeof(SettingsDialog).GetField("_startupWidth", AnyInstance)!;
                var heightField = typeof(SettingsDialog).GetField("_startupHeight", AnyInstance)!;
                var sizeLabelField = typeof(SettingsDialog).GetField("_startupSizeLabel", AnyInstance)!;
                var applyNowField = typeof(SettingsDialog).GetField("_startupApplyNow", AnyInstance)!;
                var applyNextField = typeof(SettingsDialog).GetField("_startupApplyNextLaunch", AnyInstance)!;
                var actions = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { });
                var physical = Screen.PrimaryPhysicalSize();
                string Preview(double widthPercent, double heightPercent) =>
                    $"Startup size: {(int)Math.Round(physical.Width * widthPercent / 100.0)} × {(int)Math.Round(physical.Height * heightPercent / 100.0)}";

                void ClickOk(SettingsDialog dialog)
                {
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                }

                StartupWindowSettings? applied;
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var percent = (RadioButton)percentField.GetValue(dialog)!;
                    var maximized = (RadioButton)maximizedField.GetValue(dialog)!;
                    var tray = (RadioButton)trayField.GetValue(dialog)!;
                    var width = (TextBox)widthField.GetValue(dialog)!;
                    var height = (TextBox)heightField.GetValue(dialog)!;
                    var sizeLabel = (Label)sizeLabelField.GetValue(dialog)!;
                    var applyNow = (RadioButton)applyNowField.GetValue(dialog)!;
                    var applyNext = (RadioButton)applyNextField.GetValue(dialog)!;

                    Assert.Equal("By screen percentage", percent.Text);
                    Assert.Equal("Maximized", maximized.Text);
                    Assert.Equal("Minimized to the tray", tray.Text);
                    Assert.Equal("Apply now (adjust the current window)", applyNow.Text);
                    Assert.Equal("On next app launch (keep the current window unchanged)", applyNext.Text);
                    Assert.True(percent.Checked);
                    Assert.False(maximized.Checked);
                    Assert.False(tray.Checked);
                    Assert.True(applyNow.Checked);
                    Assert.False(applyNext.Checked);
                    Assert.Equal("75", width.Text);
                    Assert.Equal("87.5", height.Text);
                    Assert.True(width.Enabled);
                    Assert.True(height.Enabled);
                    Assert.Equal(Preview(75, 87.5), sizeLabel.Text);

                    var labels = dialog.Controls.SelectMany(Descendants).OfType<Label>().Select(l => l.Text).ToList();
                    Assert.Contains($"Screen resolution: {physical.Width} × {physical.Height}", labels);
                    Assert.Contains("Width", labels);
                    Assert.Contains("Height", labels);
                    Assert.Contains("Percentage (%)", labels);
                    Assert.Contains(labels, t => t.StartsWith("Used when BkCad opens its main window"));

                    width.Text = "50";
                    height.Text = "50";
                    Assert.Equal(Preview(50, 50), sizeLabel.Text);

                    width.Text = "5";
                    Assert.Equal("Enter a width and height percentage between 10 and 100.", sizeLabel.Text);
                    width.Text = "101";
                    Assert.Equal("Enter a width and height percentage between 10 and 100.", sizeLabel.Text);
                    width.Text = "abc";
                    Assert.Equal("Enter a width and height percentage between 10 and 100.", sizeLabel.Text);

                    width.Text = "60";
                    height.Text = "70";
                    Assert.Equal(Preview(60, 70), sizeLabel.Text);

                    maximized.Checked = true;
                    Assert.False(percent.Checked);
                    Assert.True(maximized.Checked);
                    Assert.False(width.Enabled);
                    Assert.False(height.Enabled);
                    Assert.Equal("Starts maximized.", sizeLabel.Text);

                    tray.Checked = true;
                    Assert.False(maximized.Checked);
                    Assert.True(tray.Checked);
                    Assert.False(width.Enabled);
                    Assert.Equal("Starts minimized to the tray.", sizeLabel.Text);

                    percent.Checked = true;
                    Assert.True(width.Enabled);
                    Assert.Equal(Preview(60, 70), sizeLabel.Text);

                    maximized.Checked = true;
                    ClickOk(dialog);
                    applied = dialog.StartupWindowToApply;
                }
                Assert.Equal(new StartupWindowSettings(StartupWindowMode.Maximized, 60, 70), AppStore.LoadStartupWindow());
                Assert.Equal(new StartupWindowSettings(StartupWindowMode.Maximized, 60, 70), applied);

                applied = null;
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var percent = (RadioButton)percentField.GetValue(dialog)!;
                    var maximized = (RadioButton)maximizedField.GetValue(dialog)!;
                    var tray = (RadioButton)trayField.GetValue(dialog)!;
                    var width = (TextBox)widthField.GetValue(dialog)!;
                    var height = (TextBox)heightField.GetValue(dialog)!;
                    var sizeLabel = (Label)sizeLabelField.GetValue(dialog)!;
                    var applyNow = (RadioButton)applyNowField.GetValue(dialog)!;
                    var applyNext = (RadioButton)applyNextField.GetValue(dialog)!;

                    Assert.True(maximized.Checked);
                    Assert.False(percent.Checked);
                    Assert.False(width.Enabled);
                    Assert.Equal("60", width.Text);
                    Assert.Equal("70", height.Text);
                    Assert.Equal("Starts maximized.", sizeLabel.Text);
                    Assert.True(applyNow.Checked);
                    Assert.False(applyNext.Checked);

                    tray.Checked = true;
                    applyNext.Checked = true;
                    Assert.False(applyNow.Checked);
                    ClickOk(dialog);
                    applied = dialog.StartupWindowToApply;
                }
                Assert.Equal(new StartupWindowSettings(StartupWindowMode.MinimizedToTray, 60, 70), AppStore.LoadStartupWindow());
                Assert.Null(applied);

                applied = null;
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var applyNow = (RadioButton)applyNowField.GetValue(dialog)!;
                    var applyNext = (RadioButton)applyNextField.GetValue(dialog)!;
                    applyNext.Checked = true;
                    applyNow.Checked = true;
                    ClickOk(dialog);
                    applied = dialog.StartupWindowToApply;
                }
                Assert.Equal(new StartupWindowSettings(StartupWindowMode.MinimizedToTray, 60, 70), applied);

                Loc.Set(Lang.Zh);
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions }))
                {
                    var percent = (RadioButton)percentField.GetValue(dialog)!;
                    var maximized = (RadioButton)maximizedField.GetValue(dialog)!;
                    var tray = (RadioButton)trayField.GetValue(dialog)!;
                    var sizeLabel = (Label)sizeLabelField.GetValue(dialog)!;
                    var applyNow = (RadioButton)applyNowField.GetValue(dialog)!;
                    var applyNext = (RadioButton)applyNextField.GetValue(dialog)!;
                    Assert.Equal("按屏幕百分比", percent.Text);
                    Assert.Equal("最大化", maximized.Text);
                    Assert.Equal("最小化到托盘", tray.Text);
                    Assert.Equal("马上启用（调整现有窗口）", applyNow.Text);
                    Assert.Equal("下次软件启动时启用（现有窗口不变）", applyNext.Text);
                    Assert.True(applyNow.Checked);
                    Assert.True(tray.Checked);
                    Assert.Equal("以最小化到托盘启动。", sizeLabel.Text);
                    var labels = dialog.Controls.SelectMany(Descendants).OfType<Label>().Select(l => l.Text).ToList();
                    Assert.Contains($"本机分辨率：{physical.Width} × {physical.Height}", labels);
                    Assert.Contains("百分比 (%)", labels);
                    Assert.Contains(labels, t => t.StartsWith("打开 BkCad 主窗口时使用"));
                }
            }
            finally
            {
                Loc.Set(previousLang);
            }
        }, TimeSpan.FromSeconds(30));
    }
}
