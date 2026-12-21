using System.Reflection;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.Editor;
using Microsoft.Win32;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class AutoStartTests
{
    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    [Fact]
    public void RegistrationWritesReadsAndClearsTheStartupEntry()
    {
        var root = @"Software\BkCad.Tests\" + Guid.NewGuid().ToString("N");
        var runKey = root + @"\Run";
        var approvedKey = root + @"\Approved";
        var exe = Environment.ProcessPath!;
        var command = "\"" + exe + "\"";
        var registration = new AutoStartRegistration(command, runKey, approvedKey, "BkCad");
        try
        {
            Assert.False(registration.IsEnabled());

            Assert.True(registration.SetEnabled(true));
            Assert.True(registration.IsEnabled());
            using (var run = Registry.CurrentUser.OpenSubKey(runKey, writable: false))
                Assert.Equal(command, run?.GetValue("BkCad"));

            // Task Manager / Settings "disabled" flag: the entry stays but is off.
            using (var approved = Registry.CurrentUser.CreateSubKey(approvedKey))
                approved.SetValue("BkCad", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            Assert.False(registration.IsEnabled());

            // Enabling again clears the disabled flag.
            Assert.True(registration.SetEnabled(true));
            Assert.True(registration.IsEnabled());
            using (var approved = Registry.CurrentUser.OpenSubKey(approvedKey, writable: false))
                Assert.Null(approved?.GetValue("BkCad"));

            // An enabled flag value is treated as on.
            using (var approved = Registry.CurrentUser.CreateSubKey(approvedKey))
                approved.SetValue("BkCad", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            Assert.True(registration.IsEnabled());

            // A startup entry that points at another executable does not count.
            using (var run = Registry.CurrentUser.CreateSubKey(runKey))
                run.SetValue("BkCad", "\"C:\\Other\\Tool.exe\"", RegistryValueKind.String);
            Assert.False(registration.IsEnabled());

            Assert.True(registration.SetEnabled(false));
            Assert.False(registration.IsEnabled());
            using (var run = Registry.CurrentUser.OpenSubKey(runKey, writable: false))
                Assert.Null(run?.GetValue("BkCad"));
            using (var approved = Registry.CurrentUser.OpenSubKey(approvedKey, writable: false))
                Assert.Null(approved?.GetValue("BkCad"));

            // Without a command there is nothing to register.
            var empty = new AutoStartRegistration("", runKey, approvedKey, "BkCad");
            Assert.False(empty.SetEnabled(true));
            Assert.False(empty.IsEnabled());
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void StartupCardAppliesOnlyChangedChoice()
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
                Assert.Equal("随系统自动启动", TranslationsZh.Map["Start with Windows"]);
                Assert.Equal("启动", TranslationsZh.Map["Startup"]);
                Assert.Equal("登录 Windows 后自动启动 BkCad。", TranslationsZh.Map["Launch BkCad automatically when you sign in to Windows."]);
                Assert.Equal("无法修改 Windows 启动项设置。", TranslationsZh.Map["Could not change the Windows startup setting."]);

                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var checkboxField = typeof(SettingsDialog).GetField("_autoStart", AnyInstance)!;

                SettingsDialogActions Actions(bool initial, List<bool> calls, Func<bool, bool>? save = null) => new(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { },
                    () => initial, v => { calls.Add(v); return save?.Invoke(v) ?? true; });

                void ClickOk(SettingsDialog dialog)
                {
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                }

                // Unchanged choice does not touch the startup entry.
                var calls = new List<bool>();
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(false, calls) }))
                {
                    var box = (CheckBox)checkboxField.GetValue(dialog)!;
                    Assert.Equal("Start with Windows", box.Text);
                    Assert.False(box.Checked);
                    ClickOk(dialog);
                }
                Assert.Empty(calls);

                // Turning it on writes the startup entry once the dialog is accepted.
                calls.Clear();
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(false, calls) }))
                {
                    var box = (CheckBox)checkboxField.GetValue(dialog)!;
                    box.Checked = true;
                    Assert.Empty(calls);
                    ClickOk(dialog);
                }
                Assert.Equal(new[] { true }, calls);

                // Turning it off removes the startup entry.
                calls.Clear();
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(true, calls) }))
                {
                    var box = (CheckBox)checkboxField.GetValue(dialog)!;
                    Assert.True(box.Checked);
                    box.Checked = false;
                    ClickOk(dialog);
                }
                Assert.Equal(new[] { false }, calls);
            }
            finally
            {
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }
}
