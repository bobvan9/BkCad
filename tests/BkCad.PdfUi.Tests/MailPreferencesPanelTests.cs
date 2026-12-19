using System.Reflection;
using BkCad.App.Mail;
using BkCad.Editor;
using WinForms = System.Windows.Forms;

namespace BkCad.PdfUi.Tests;

public sealed class MailPreferencesPanelTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void AttachmentFolderIsValidatedAndNormalized()
    {
        UiHost.Run(() =>
        {
            var previousLang = Loc.Current;
            var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
            var folder = Path.Combine(root, "Attachments");
            Directory.CreateDirectory(root);
            try
            {
                Loc.Set(Lang.En);
                var panel = new MailPreferencesPanel(new MailPreferences());
                var box = Field<WinForms.TextBox>(panel, "_attachmentFolder");

                box.Text = "  " + folder + "  ";
                var result = panel.TryRead(out var error);
                Assert.NotNull(result);
                Assert.Equal("", error);
                Assert.Equal(folder, result!.AttachmentFolder);
                Assert.True(panel.HasChanges(result));
                Assert.Equal("附件下载文件夹", TranslationsZh.Map["Attachment download folder"]);
                Assert.Equal("无法使用附件下载文件夹。{0}", TranslationsZh.Map["The attachment download folder cannot be used. {0}"]);

                var file = Path.Combine(root, "not-a-folder.txt");
                File.WriteAllText(file, "x");
                box.Text = file;
                Assert.Null(panel.TryRead(out error));
                Assert.StartsWith("The attachment download folder cannot be used.", error);
                panel.ShowError(error);
                var message = Field<WinForms.Label>(panel, "_message");
                Assert.True(message.Visible);
                panel.ClearError();
                Assert.False(message.Visible);
            }
            finally
            {
                Loc.Set(previousLang);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, AnyInstance)!.GetValue(target)!;
}
