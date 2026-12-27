using System.Reflection;
using BkCad.App.Chrome;
using BkCad.App.Erp;
using BkCad.App.Mail;
using BkCad.Editor;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class ErpThemeTests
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
    public void DefaultsMirrorLightAndDarkWithErpThemes()
    {
        var defaults = ErpThemeSettings.Default;
        Assert.True(defaults.FollowAppTheme);
        Assert.Equal(ErpTheme.Grey, defaults.LightTheme);
        Assert.Equal(ErpTheme.Dark, defaults.DarkTheme);
        Assert.Equal(ErpTheme.Grey, defaults.Resolve(dark: false));
        Assert.Equal(ErpTheme.Dark, defaults.Resolve(dark: true));

        // Enum values and CSS classes match the ERP system's ThemeType / theme.css.
        Assert.Equal(5, (int)ErpTheme.Grey);
        Assert.Equal(13, (int)ErpTheme.Dark);
        Assert.Equal(14, ErpThemes.All.Length);
        Assert.Equal("", ErpThemes.CssClass(ErpTheme.Default));
        Assert.Equal("grey", ErpThemes.CssClass(ErpTheme.Grey));
        Assert.Equal("dark", ErpThemes.CssClass(ErpTheme.Dark));
        Assert.Equal("darkpurple", ErpThemes.CssClass(ErpTheme.Darkpurple));

        var invalid = new ErpThemeSettings(false, (ErpTheme)99, (ErpTheme)(-1)).Normalized();
        Assert.Equal(new ErpThemeSettings(false, ErpTheme.Grey, ErpTheme.Dark), invalid);

        Assert.Equal("简约灰", TranslationsZh.Map["Minimal grey"]);
        Assert.Equal("星空黑", TranslationsZh.Map["Starry black"]);
        Assert.Equal("跟随 BkCad 主题", TranslationsZh.Map["Follow the BkCad theme"]);
        Assert.Equal("主题同步", TranslationsZh.Map["Theme sync"]);
    }

    [Fact]
    public void StoreRoundTripsAndFallsBackOnDamage()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            Assert.Equal(ErpThemeSettings.Default, ErpThemeStore.Load());

            var custom = new ErpThemeSettings(true, ErpTheme.Skyblue, ErpTheme.Darkpurple);
            Assert.True(ErpThemeStore.Save(custom));
            Assert.Equal(custom, ErpThemeStore.Load());
            var text = File.ReadAllText(Path.Combine(dataDir, "erp-theme.json"));
            Assert.Contains("\"followAppTheme\":true", text);
            Assert.Contains("\"lightTheme\":1", text);
            Assert.Contains("\"darkTheme\":11", text);

            File.WriteAllText(Path.Combine(dataDir, "erp-theme.json"), "{not json");
            Assert.Equal(ErpThemeSettings.Default, ErpThemeStore.Load());

            File.WriteAllText(Path.Combine(dataDir, "erp-theme.json"),
                "{\"followAppTheme\":false,\"lightTheme\":99,\"darkTheme\":-1}");
            Assert.Equal(new ErpThemeSettings(false, ErpTheme.Grey, ErpTheme.Dark), ErpThemeStore.Load());
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void DialogErpPageEditsThemeSyncOnlyWhenChanged()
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
                var calls = new List<ErpThemeSettings>();
                SettingsDialogActions Actions(ErpThemeSettings initial, List<ErpThemeSettings> sink, bool save = true) => new(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { },
                    () => false, _ => true,
                    () => initial, s => { sink.Add(s); return save; });

                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var followField = typeof(SettingsDialog).GetField("_erpFollow", AnyInstance)!;
                var lightField = typeof(SettingsDialog).GetField("_erpLight", AnyInstance)!;
                var darkField = typeof(SettingsDialog).GetField("_erpDark", AnyInstance)!;
                var frameField = typeof(SettingsDialog).GetField("_frame", AnyInstance)!;

                void ClickOk(SettingsDialog dialog)
                {
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                }

                // The ERP tab is the last page; defaults are Minimal grey (light) and Starry black (dark).
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(ErpThemeSettings.Default, calls) }))
                {
                    var frame = frameField.GetValue(dialog)!;
                    Assert.Equal(10, (int)frame.GetType().GetProperty("TabCount")!.GetValue(frame)!);
                    var follow = (CheckBox)followField.GetValue(dialog)!;
                    var light = (ComboBox)lightField.GetValue(dialog)!;
                    var dark = (ComboBox)darkField.GetValue(dialog)!;
                    Assert.Equal("Follow the BkCad theme", follow.Text);
                    Assert.True(follow.Checked);
                    Assert.True(light.Enabled);
                    Assert.True(dark.Enabled);
                    Assert.Equal(ErpTheme.Grey, ((ComboOption)light.SelectedItem!).Value);
                    Assert.Equal(ErpTheme.Dark, ((ComboOption)dark.SelectedItem!).Value);
                    Assert.Equal(14, light.Items.Count);
                    Assert.Equal(14, dark.Items.Count);

                    // Unchanged settings do not call the setter.
                    ClickOk(dialog);
                }
                Assert.Empty(calls);

                // Dropping the checkbox disables both theme choices; checking it re-enables them.
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(ErpThemeSettings.Default, calls) }))
                {
                    var follow = (CheckBox)followField.GetValue(dialog)!;
                    var light = (ComboBox)lightField.GetValue(dialog)!;
                    var dark = (ComboBox)darkField.GetValue(dialog)!;
                    follow.Checked = false;
                    Assert.False(light.Enabled);
                    Assert.False(dark.Enabled);
                    follow.Checked = true;
                    Assert.True(light.Enabled);
                    Assert.True(dark.Enabled);

                    light.SelectedItem = light.Items.Cast<ComboOption>().Single(o => Equals(o.Value, ErpTheme.Skyblue));
                    dark.SelectedItem = dark.Items.Cast<ComboOption>().Single(o => Equals(o.Value, ErpTheme.Indigo));
                    ClickOk(dialog);
                }
                Assert.Equal(new[] { new ErpThemeSettings(true, ErpTheme.Skyblue, ErpTheme.Indigo) }, calls);

                // Turning sync off saves the flag while keeping the chosen themes.
                calls.Clear();
                var custom = new ErpThemeSettings(true, ErpTheme.Skyblue, ErpTheme.Indigo);
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(custom, calls) }))
                {
                    var follow = (CheckBox)followField.GetValue(dialog)!;
                    Assert.True(follow.Checked);
                    follow.Checked = false;
                    ClickOk(dialog);
                }
                Assert.Equal(new[] { new ErpThemeSettings(false, ErpTheme.Skyblue, ErpTheme.Indigo) }, calls);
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
