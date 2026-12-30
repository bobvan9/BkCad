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
                var sendersEnabled = Field<WinForms.CheckBox>(panel, "_remindSendersEnabled");
                var senders = Field<WinForms.TextBox>(panel, "_remindSenders");
                var keywordsEnabled = Field<WinForms.CheckBox>(panel, "_remindKeywordsEnabled");
                var keywords = Field<WinForms.TextBox>(panel, "_remindKeywords");
                var endReply = Field<WinForms.RadioButton>(panel, "_remindEndReply");
                var endRead = Field<WinForms.RadioButton>(panel, "_remindEndRead");
                var readSeconds = Field<WinForms.TextBox>(panel, "_remindReadSeconds");
                Assert.False(recipient.Checked);
                Assert.False(sendersEnabled.Checked);
                Assert.False(senders.Enabled);
                Assert.True(sendersEnabled.Text == "Senders");
                Assert.Equal("", senders.Text);
                Assert.False(keywordsEnabled.Checked);
                Assert.False(keywords.Enabled);
                Assert.True(keywordsEnabled.Text == "Keywords");
                Assert.Equal("", keywords.Text);
                Assert.Equal("name@example.com, other@example.com", senders.PlaceholderText);
                Assert.Equal("invoice, urgent", keywords.PlaceholderText);
                Assert.True(endReply.Checked);
                Assert.False(endRead.Checked);
                Assert.Equal("10", readSeconds.Text);
                Assert.False(readSeconds.Enabled);

                var initial = panel.TryRead(out var initialError);
                Assert.NotNull(initial);
                Assert.Equal("", initialError);
                Assert.False(initial!.RemindRecipient);
                Assert.False(initial.RemindSendersEnabled);
                Assert.False(initial.RemindKeywordsEnabled);
                Assert.Equal("reply", initial.RemindEndMode);
                Assert.Equal(10, initial.RemindReadSeconds);
                Assert.False(panel.HasChanges(initial));

                recipient.Checked = true;
                sendersEnabled.Checked = true;
                Assert.True(senders.Enabled);
                keywordsEnabled.Checked = true;
                Assert.True(keywords.Enabled);
                senders.Text = " Alice@Example.com，bob@example.com; alice@example.com ";
                keywords.Text = " Invoice\nURGENT, invoice ";
                endRead.Checked = true;
                Assert.False(endReply.Checked);
                Assert.True(readSeconds.Enabled);
                readSeconds.Text = "25";
                var next = panel.TryRead(out var error);
                Assert.NotNull(next);
                Assert.Equal("", error);
                Assert.True(next!.RemindRecipient);
                Assert.True(next.RemindSendersEnabled);
                Assert.Equal("Alice@Example.com, bob@example.com", next.RemindSenders);
                Assert.True(next.RemindKeywordsEnabled);
                Assert.Equal("Invoice, URGENT", next.RemindKeywords);
                Assert.Equal("read", next.RemindEndMode);
                Assert.Equal(25, next.RemindReadSeconds);
                Assert.True(panel.HasChanges(next));

                sendersEnabled.Checked = false;
                keywordsEnabled.Checked = false;
                Assert.False(senders.Enabled);
                Assert.False(keywords.Enabled);
                var disabled = panel.TryRead(out var disabledError);
                Assert.NotNull(disabled);
                Assert.Equal("", disabledError);
                Assert.True(disabled!.RemindRecipient);
                Assert.False(disabled.RemindSendersEnabled);
                Assert.Equal("Alice@Example.com, bob@example.com", disabled.RemindSenders);
                Assert.False(disabled.RemindKeywordsEnabled);
                Assert.Equal("Invoice, URGENT", disabled.RemindKeywords);
                Assert.True(panel.HasChanges(disabled));
                sendersEnabled.Checked = true;
                keywordsEnabled.Checked = true;

                readSeconds.Text = "0";
                Assert.Null(panel.TryRead(out var delayError));
                Assert.Equal("The reading time must be between 1 and 600 whole seconds.", delayError);
                readSeconds.Text = "601";
                Assert.Null(panel.TryRead(out _));
                readSeconds.Text = "2.5";
                Assert.Null(panel.TryRead(out _));
                readSeconds.Text = "1";
                var shortest = panel.TryRead(out _);
                Assert.NotNull(shortest);
                Assert.Equal(1, shortest!.RemindReadSeconds);

                endReply.Checked = true;
                Assert.False(endRead.Checked);
                Assert.False(readSeconds.Enabled);
                readSeconds.Text = "";
                var replyMode = panel.TryRead(out _);
                Assert.NotNull(replyMode);
                Assert.Equal("reply", replyMode!.RemindEndMode);
                Assert.Equal(10, replyMode.RemindReadSeconds);

                var existing = new MailPreferencesPanel(new MailPreferences
                {
                    RemindRecipient = true,
                    RemindSenders = "a@example.com, b@example.com",
                    RemindKeywords = "invoice",
                    RemindEndMode = "read",
                    RemindReadSeconds = 25,
                });
                var existingSendersEnabled = Field<WinForms.CheckBox>(existing, "_remindSendersEnabled");
                var existingSenders = Field<WinForms.TextBox>(existing, "_remindSenders");
                var existingKeywordsEnabled = Field<WinForms.CheckBox>(existing, "_remindKeywordsEnabled");
                var existingKeywords = Field<WinForms.TextBox>(existing, "_remindKeywords");
                var existingEndReply = Field<WinForms.RadioButton>(existing, "_remindEndReply");
                var existingEndRead = Field<WinForms.RadioButton>(existing, "_remindEndRead");
                var existingSeconds = Field<WinForms.TextBox>(existing, "_remindReadSeconds");
                Assert.True(existingSendersEnabled.Checked);
                Assert.True(existingSenders.Enabled);
                Assert.True(existingKeywordsEnabled.Checked);
                Assert.True(existingKeywords.Enabled);
                Assert.False(existingEndReply.Checked);
                Assert.True(existingEndRead.Checked);
                Assert.Equal("25", existingSeconds.Text);
                Assert.True(existingSeconds.Enabled);
                var unchanged = existing.TryRead(out var existingError);
                Assert.NotNull(unchanged);
                Assert.Equal("", existingError);
                Assert.True(unchanged!.RemindRecipient);
                Assert.True(unchanged.RemindSendersEnabled);
                Assert.Equal("a@example.com, b@example.com", unchanged.RemindSenders);
                Assert.True(unchanged.RemindKeywordsEnabled);
                Assert.Equal("invoice", unchanged.RemindKeywords);
                Assert.Equal("read", unchanged.RemindEndMode);
                Assert.Equal(25, unchanged.RemindReadSeconds);
                Assert.False(existing.HasChanges(unchanged));

                var existingDisabled = new MailPreferencesPanel(new MailPreferences
                {
                    RemindSendersEnabled = false,
                    RemindSenders = "kept@example.com",
                    RemindKeywordsEnabled = false,
                    RemindKeywords = "kept keyword",
                });
                var disabledSendersEnabled = Field<WinForms.CheckBox>(existingDisabled, "_remindSendersEnabled");
                var disabledSenders = Field<WinForms.TextBox>(existingDisabled, "_remindSenders");
                var disabledKeywordsEnabled = Field<WinForms.CheckBox>(existingDisabled, "_remindKeywordsEnabled");
                var disabledKeywords = Field<WinForms.TextBox>(existingDisabled, "_remindKeywords");
                Assert.False(disabledSendersEnabled.Checked);
                Assert.False(disabledSenders.Enabled);
                Assert.Equal("kept@example.com", disabledSenders.Text);
                Assert.False(disabledKeywordsEnabled.Checked);
                Assert.False(disabledKeywords.Enabled);
                Assert.Equal("kept keyword", disabledKeywords.Text);
                var stillDisabled = existingDisabled.TryRead(out var disabledReadError);
                Assert.NotNull(stillDisabled);
                Assert.Equal("", disabledReadError);
                Assert.False(stillDisabled!.RemindSendersEnabled);
                Assert.False(stillDisabled.RemindKeywordsEnabled);
                Assert.False(existingDisabled.HasChanges(stillDisabled));

                Assert.Equal("重点提醒", TranslationsZh.Map["Priority reminders"]);
                Assert.Equal("本人是收件人", TranslationsZh.Map["When I am a recipient"]);
                Assert.Equal("发件人", TranslationsZh.Map["Senders"]);
                Assert.Equal("可填写多个发送人，用逗号分隔。", TranslationsZh.Map["Separate multiple senders with commas."]);
                Assert.Equal("关键词", TranslationsZh.Map["Keywords"]);
                Assert.Equal("可填写多个关键词，用逗号分隔，匹配邮件主题和正文。",
                    TranslationsZh.Map["Separate multiple keywords with commas. Matches the subject and message text."]);
                Assert.Equal("符合任一条件的邮件会显示在邮箱顶部的红色横幅中并滚动标题；点击标题可打开邮件，直到该邮件被视作已处理。",
                    TranslationsZh.Map["Messages that match any rule appear in the red reminder banner above the mailbox until they are handled. Click a title to open the message."]);
                Assert.Equal("终止提醒", TranslationsZh.Map["End reminder"]);
                Assert.Equal("必须回复才终止提醒", TranslationsZh.Map["Must reply to end the reminder"]);
                Assert.Equal("延迟阅读", TranslationsZh.Map["Delayed reading"]);
                Assert.Equal("阅读时间（秒）", TranslationsZh.Map["Reading time (seconds)"]);
                Assert.Equal("选择“延迟阅读”后，在邮件正文界面阅读超过此秒数即视为已处理，提醒随之消失。默认 10 秒。",
                    TranslationsZh.Map["When delayed reading is selected, a reminder ends after the message body has been open for this long. Default: 10 seconds."]);
                Assert.Equal("阅读时间必须是 {0} 到 {1} 之间的整数秒。",
                    TranslationsZh.Map["The reading time must be between {0} and {1} whole seconds."]);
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
