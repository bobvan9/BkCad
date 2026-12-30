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

    [Fact]
    public void PriorityReminderFieldsNormalizeAndReportChanges()
    {
        UiHost.Run(() =>
        {
            var previousLang = Loc.Current;
            try
            {
                Loc.Set(Lang.En);
                var panel = new MailPreferencesPanel(new MailPreferences());
                var recipient = Field<WinForms.CheckBox>(panel, "_remindRecipient");
                var senders = Field<WinForms.TextBox>(panel, "_remindSenders");
                var keywords = Field<WinForms.TextBox>(panel, "_remindKeywords");
                Assert.False(recipient.Checked);
                Assert.Equal("", senders.Text);
                Assert.Equal("", keywords.Text);
                Assert.Equal("name@example.com, other@example.com", senders.PlaceholderText);
                Assert.Equal("invoice, urgent", keywords.PlaceholderText);

                var initial = panel.TryRead(out var initialError);
                Assert.NotNull(initial);
                Assert.Equal("", initialError);
                Assert.False(initial!.RemindRecipient);
                Assert.False(panel.HasChanges(initial));

                recipient.Checked = true;
                senders.Text = " Alice@Example.com，bob@example.com; alice@example.com ";
                keywords.Text = " Invoice\nURGENT, invoice ";
                var next = panel.TryRead(out var error);
                Assert.NotNull(next);
                Assert.Equal("", error);
                Assert.True(next!.RemindRecipient);
                Assert.Equal("Alice@Example.com, bob@example.com", next.RemindSenders);
                Assert.Equal("Invoice, URGENT", next.RemindKeywords);
                Assert.True(panel.HasChanges(next));

                var existing = new MailPreferencesPanel(new MailPreferences
                {
                    RemindRecipient = true,
                    RemindSenders = "a@example.com, b@example.com",
                    RemindKeywords = "invoice",
                });
                var unchanged = existing.TryRead(out var existingError);
                Assert.NotNull(unchanged);
                Assert.Equal("", existingError);
                Assert.True(unchanged!.RemindRecipient);
                Assert.Equal("a@example.com, b@example.com", unchanged.RemindSenders);
                Assert.Equal("invoice", unchanged.RemindKeywords);
                Assert.False(existing.HasChanges(unchanged));

                Assert.Equal("重点提醒", TranslationsZh.Map["Priority reminders"]);
                Assert.Equal("本人是收件人", TranslationsZh.Map["When I am a recipient"]);
                Assert.Equal("发件人", TranslationsZh.Map["Senders"]);
                Assert.Equal("可填写多个发送人，用逗号分隔。", TranslationsZh.Map["Separate multiple senders with commas."]);
                Assert.Equal("关键词", TranslationsZh.Map["Keywords"]);
                Assert.Equal("可填写多个关键词，用逗号分隔，匹配邮件主题和正文。",
                    TranslationsZh.Map["Separate multiple keywords with commas. Matches the subject and message text."]);
                Assert.Equal("符合任一条件且尚未回复的邮件会显示在邮箱顶部的红色横幅中并滚动标题；点击标题可打开邮件，回复后提醒才会消失。",
                    TranslationsZh.Map["Messages that match any rule stay in the red reminder banner above the mailbox until you reply to them. Click a title to open the message."]);
            }
            finally
            {
                Loc.Set(previousLang);
            }
        }, TimeSpan.FromSeconds(30));
    }

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, AnyInstance)!.GetValue(target)!;
}
