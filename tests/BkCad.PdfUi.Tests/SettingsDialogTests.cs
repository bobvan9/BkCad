using System.Reflection;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.Editor;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class SettingsDialogTests
{
    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void GeneralPageOffersCloudSyncAndUpload()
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
                var sync = Assert.Single(buttons, b => b.Text == "Sync cloud settings");
                var upload = Assert.Single(buttons, b => b.Text == "Upload local settings to cloud");
                Assert.Equal("同步云端设置", TranslationsZh.Map["Sync cloud settings"]);
                Assert.Equal("上传本地设置到云端", TranslationsZh.Map["Upload local settings to cloud"]);

                sync.PerformClick();
                Assert.Equal(SettingsDialogOutcome.SyncCloud, dialog.Outcome);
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

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
