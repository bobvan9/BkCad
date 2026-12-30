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
    public void TrayUnreadBadgeDefaultsOnAndCanBeDisabled()
    {
        UiHost.Run(() =>
        {
            var previousLang = Loc.Current;
            try
            {
                Loc.Set(Lang.En);
                var panel = new MailPreferencesPanel(new MailPreferences());
                var badge = Field<WinForms.CheckBox>(panel, "_trayUnreadBadge");
                Assert.True(badge.Checked);
                Assert.Equal("Show unread count on the tray icon", badge.Text);
                Assert.Contains(panel.Controls.Cast<WinForms.Control>().SelectMany(Descendants)
                    .OfType<WinForms.Label>(), label => label.Text ==
                    "When the Inbox has unread messages, show the count as an orange badge on the BkCad tray icon.");
                var initial = panel.TryRead(out var error);
                Assert.NotNull(initial);
                Assert.Equal("", error);
                Assert.True(initial!.TrayUnreadBadge);
                Assert.False(panel.HasChanges(initial));

                badge.Checked = false;
                var disabled = panel.TryRead(out error);
                Assert.NotNull(disabled);
                Assert.Equal("", error);
                Assert.False(disabled!.TrayUnreadBadge);
                Assert.True(panel.HasChanges(disabled));

                var existing = new MailPreferencesPanel(new MailPreferences { TrayUnreadBadge = false });
                var existingBadge = Field<WinForms.CheckBox>(existing, "_trayUnreadBadge");
                Assert.False(existingBadge.Checked);
                existingBadge.Checked = true;
                var enabled = existing.TryRead(out error);
                Assert.NotNull(enabled);
                Assert.Equal("", error);
                Assert.True(enabled!.TrayUnreadBadge);
                Assert.True(existing.HasChanges(enabled));

                Assert.Equal("在托盘图标上显示未读邮件数量", TranslationsZh.Map["Show unread count on the tray icon"]);
                Assert.Equal("收件箱有未读邮件时，在 BkCad 托盘图标上以橙色数字标显示未读数量。",
                    TranslationsZh.Map["When the Inbox has unread messages, show the count as an orange badge on the BkCad tray icon."]);
            }
            finally
            {
                Loc.Set(previousLang);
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
                Assert.Contains(panel.Controls.Cast<WinForms.Control>().SelectMany(Descendants)
                    .OfType<WinForms.Label>(), label => label.Text ==
                    "These rules only apply to messages in Inbox and the 规则收件箱 folder (including its subfolders).");
                var recipientFirst = Field<WinForms.CheckBox>(panel, "_remindRecipientFirst");
                var recipientSecond = Field<WinForms.CheckBox>(panel, "_remindRecipientSecond");
                var recipientLater = Field<WinForms.CheckBox>(panel, "_remindRecipientLater");
                var subjectEnabled = Field<WinForms.CheckBox>(panel, "_remindSubjectEnabled");
                var subject = Field<WinForms.TextBox>(panel, "_remindSubject");
                var bodyEnabled = Field<WinForms.CheckBox>(panel, "_remindBodyEnabled");
                var body = Field<WinForms.TextBox>(panel, "_remindBody");
                var senderEnabled = Field<WinForms.CheckBox>(panel, "_remindSenderAddressEnabled");
                var sender = Field<WinForms.TextBox>(panel, "_remindSenderAddress");
                var recipientAddressEnabled = Field<WinForms.CheckBox>(panel, "_remindRecipientAddressEnabled");
                var recipientAddress = Field<WinForms.TextBox>(panel, "_remindRecipientAddress");
                var endReply = Field<WinForms.CheckBox>(panel, "_remindEndReply");
                var endRead = Field<WinForms.CheckBox>(panel, "_remindEndRead");
                var endDeleted = Field<WinForms.CheckBox>(panel, "_remindEndDeleted");
                var readSeconds = Field<WinForms.TextBox>(panel, "_remindReadSeconds");
                var withinMonth = Field<WinForms.RadioButton>(panel, "_remindWithinMonth");
                var withinWeek = Field<WinForms.RadioButton>(panel, "_remindWithinWeek");
                var withinThreeDays = Field<WinForms.RadioButton>(panel, "_remindWithinThreeDays");
                Assert.False(recipientFirst.Checked);
                Assert.False(recipientSecond.Checked);
                Assert.False(recipientLater.Checked);
                Assert.Equal("I am the first recipient", recipientFirst.Text);
                Assert.Equal("I am the second recipient", recipientSecond.Text);
                Assert.Equal("I am the third or later recipient", recipientLater.Text);
                var recipientHint = Assert.Single(panel.Controls.Cast<WinForms.Control>().SelectMany(Descendants)
                    .OfType<WinForms.Label>(), label => label.Text ==
                    "Checks your address position in the To order; Cc addresses are not counted.");
                Assert.Same(recipientLater.Parent, recipientHint.Parent);
                Assert.False(subjectEnabled.Checked);
                Assert.False(subject.Enabled);
                Assert.Equal("Subject keywords", subjectEnabled.Text);
                Assert.Equal("", subject.Text);
                Assert.Equal("invoice, urgent", subject.PlaceholderText);
                Assert.False(bodyEnabled.Checked);
                Assert.False(body.Enabled);
                Assert.Equal("Body keywords", bodyEnabled.Text);
                Assert.Equal("", body.Text);
                Assert.Equal("invoice, urgent", body.PlaceholderText);
                Assert.False(senderEnabled.Checked);
                Assert.False(sender.Enabled);
                Assert.Equal("Sender address keywords", senderEnabled.Text);
                Assert.Equal("", sender.Text);
                Assert.Equal("name@example.com, other@example.com", sender.PlaceholderText);
                Assert.False(recipientAddressEnabled.Checked);
                Assert.False(recipientAddress.Enabled);
                Assert.Equal("Recipient address keywords", recipientAddressEnabled.Text);
                Assert.Equal("", recipientAddress.Text);
                Assert.Equal("name@example.com, other@example.com", recipientAddress.PlaceholderText);
                Assert.True(endReply.Checked);
                Assert.False(endRead.Checked);
                Assert.True(endDeleted.Checked);
                Assert.Equal("Must reply to end the reminder", endReply.Text);
                Assert.Equal("Delayed reading", endRead.Text);
                Assert.Equal("Deleted", endDeleted.Text);
                Assert.Equal("10", readSeconds.Text);
                Assert.False(readSeconds.Enabled);
                Assert.True(withinMonth.Checked);
                Assert.False(withinWeek.Checked);
                Assert.False(withinThreeDays.Checked);
                Assert.Equal("Only remind messages from the last month", withinMonth.Text);
                Assert.Equal("Only remind messages from the last week", withinWeek.Text);
                Assert.Equal("Only remind messages from the last 3 days", withinThreeDays.Text);
                Assert.Same(withinMonth.Parent, withinWeek.Parent);
                Assert.Same(withinWeek.Parent, withinThreeDays.Parent);
                Assert.Contains(panel.Controls.Cast<WinForms.Control>().SelectMany(Descendants)
                    .OfType<WinForms.Label>(), label => label.Text == "Reminder period");

                var initial = panel.TryRead(out var initialError);
                Assert.NotNull(initial);
                Assert.Equal("", initialError);
                Assert.False(initial!.RemindRecipientFirst);
                Assert.False(initial.RemindRecipientSecond);
                Assert.False(initial.RemindRecipientLater);
                Assert.False(initial.RemindSubjectKeywordsEnabled);
                Assert.False(initial.RemindBodyKeywordsEnabled);
                Assert.False(initial.RemindSenderAddressKeywordsEnabled);
                Assert.False(initial.RemindRecipientAddressKeywordsEnabled);
                Assert.True(initial.RemindEndReply);
                Assert.False(initial.RemindEndRead);
                Assert.True(initial.RemindEndDeleted);
                Assert.Equal(10, initial.RemindReadSeconds);
                Assert.Equal(30, initial.RemindWithinDays);
                Assert.False(panel.HasChanges(initial));

                withinWeek.Checked = true;
                Assert.False(withinMonth.Checked);
                Assert.True(withinWeek.Checked);
                Assert.False(withinThreeDays.Checked);
                var weekOnly = panel.TryRead(out var weekError);
                Assert.NotNull(weekOnly);
                Assert.Equal("", weekError);
                Assert.Equal(7, weekOnly!.RemindWithinDays);
                Assert.True(panel.HasChanges(weekOnly));
                withinThreeDays.Checked = true;
                Assert.False(withinMonth.Checked);
                Assert.False(withinWeek.Checked);
                Assert.True(withinThreeDays.Checked);
                var threeDaysOnly = panel.TryRead(out var daysError);
                Assert.NotNull(threeDaysOnly);
                Assert.Equal("", daysError);
                Assert.Equal(3, threeDaysOnly!.RemindWithinDays);
                withinMonth.Checked = true;
                Assert.True(withinMonth.Checked);
                Assert.False(withinWeek.Checked);
                Assert.False(withinThreeDays.Checked);
                Assert.False(panel.HasChanges(panel.TryRead(out _)!));

                recipientFirst.Checked = true;
                recipientSecond.Checked = false;
                recipientLater.Checked = true;
                subjectEnabled.Checked = true;
                bodyEnabled.Checked = true;
                senderEnabled.Checked = true;
                recipientAddressEnabled.Checked = true;
                Assert.True(subject.Enabled);
                Assert.True(body.Enabled);
                Assert.True(sender.Enabled);
                Assert.True(recipientAddress.Enabled);
                subject.Text = " Subject One，urgent; subject one ";
                body.Text = " Body One\r\nTERM, body one ";
                sender.Text = " Alice@Example.com，bob@example.com; alice@example.com ";
                recipientAddress.Text = " Team@Example.com；other@example.com ";
                endRead.Checked = true;
                Assert.True(endReply.Checked);
                Assert.True(endDeleted.Checked);
                Assert.True(readSeconds.Enabled);
                readSeconds.Text = "25";
                var next = panel.TryRead(out var error);
                Assert.NotNull(next);
                Assert.Equal("", error);
                Assert.True(next!.RemindRecipientFirst);
                Assert.False(next.RemindRecipientSecond);
                Assert.True(next.RemindRecipientLater);
                Assert.True(next.RemindSubjectKeywordsEnabled);
                Assert.Equal("Subject One, urgent", next.RemindSubjectKeywords);
                Assert.True(next.RemindBodyKeywordsEnabled);
                Assert.Equal("Body One, TERM", next.RemindBodyKeywords);
                Assert.True(next.RemindSenderAddressKeywordsEnabled);
                Assert.Equal("Alice@Example.com, bob@example.com", next.RemindSenderAddressKeywords);
                Assert.True(next.RemindRecipientAddressKeywordsEnabled);
                Assert.Equal("Team@Example.com, other@example.com", next.RemindRecipientAddressKeywords);
                Assert.True(next.RemindEndReply);
                Assert.True(next.RemindEndRead);
                Assert.True(next.RemindEndDeleted);
                Assert.Equal(25, next.RemindReadSeconds);
                Assert.Equal(30, next.RemindWithinDays);
                Assert.True(panel.HasChanges(next));

                subjectEnabled.Checked = false;
                bodyEnabled.Checked = false;
                senderEnabled.Checked = false;
                recipientAddressEnabled.Checked = false;
                Assert.False(subject.Enabled);
                Assert.False(body.Enabled);
                Assert.False(sender.Enabled);
                Assert.False(recipientAddress.Enabled);
                var disabled = panel.TryRead(out var disabledError);
                Assert.NotNull(disabled);
                Assert.Equal("", disabledError);
                Assert.True(disabled!.RemindRecipientFirst);
                Assert.False(disabled.RemindRecipientSecond);
                Assert.True(disabled.RemindRecipientLater);
                Assert.False(disabled.RemindSubjectKeywordsEnabled);
                Assert.Equal("Subject One, urgent", disabled.RemindSubjectKeywords);
                Assert.False(disabled.RemindBodyKeywordsEnabled);
                Assert.Equal("Body One, TERM", disabled.RemindBodyKeywords);
                Assert.False(disabled.RemindSenderAddressKeywordsEnabled);
                Assert.Equal("Alice@Example.com, bob@example.com", disabled.RemindSenderAddressKeywords);
                Assert.False(disabled.RemindRecipientAddressKeywordsEnabled);
                Assert.Equal("Team@Example.com, other@example.com", disabled.RemindRecipientAddressKeywords);
                Assert.True(panel.HasChanges(disabled));
                subjectEnabled.Checked = true;
                bodyEnabled.Checked = true;
                senderEnabled.Checked = true;
                recipientAddressEnabled.Checked = true;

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
                endRead.Checked = false;
                endDeleted.Checked = false;
                Assert.False(readSeconds.Enabled);
                readSeconds.Text = "";
                var replyMode = panel.TryRead(out _);
                Assert.NotNull(replyMode);
                Assert.True(replyMode!.RemindEndReply);
                Assert.False(replyMode.RemindEndRead);
                Assert.False(replyMode.RemindEndDeleted);
                Assert.Equal(10, replyMode.RemindReadSeconds);

                endReply.Checked = false;
                Assert.Null(panel.TryRead(out var endHandlingError));
                Assert.Equal(
                    "Select at least one way to handle a reminder: reply, delayed reading or deleted.",
                    endHandlingError);
                endDeleted.Checked = true;
                var deletedOnly = panel.TryRead(out _);
                Assert.NotNull(deletedOnly);
                Assert.False(deletedOnly!.RemindEndReply);
                Assert.False(deletedOnly.RemindEndRead);
                Assert.True(deletedOnly.RemindEndDeleted);
                endReply.Checked = true;

                var existing = new MailPreferencesPanel(new MailPreferences
                {
                    RemindRecipientFirst = true,
                    RemindRecipientSecond = false,
                    RemindRecipientLater = true,
                    RemindSubjectKeywords = "subject one, subject two",
                    RemindBodyKeywords = "body one",
                    RemindSenderAddressKeywords = "a@example.com, b@example.com",
                    RemindRecipientAddressKeywords = "team@example.com",
                    RemindEndReply = true,
                    RemindEndRead = true,
                    RemindEndDeleted = false,
                    RemindReadSeconds = 25,
                    RemindWithinDays = 7,
                });
                var existingRecipientFirst = Field<WinForms.CheckBox>(existing, "_remindRecipientFirst");
                var existingRecipientSecond = Field<WinForms.CheckBox>(existing, "_remindRecipientSecond");
                var existingRecipientLater = Field<WinForms.CheckBox>(existing, "_remindRecipientLater");
                var existingSubjectEnabled = Field<WinForms.CheckBox>(existing, "_remindSubjectEnabled");
                var existingSubject = Field<WinForms.TextBox>(existing, "_remindSubject");
                var existingBodyEnabled = Field<WinForms.CheckBox>(existing, "_remindBodyEnabled");
                var existingBody = Field<WinForms.TextBox>(existing, "_remindBody");
                var existingSenderEnabled = Field<WinForms.CheckBox>(existing, "_remindSenderAddressEnabled");
                var existingSender = Field<WinForms.TextBox>(existing, "_remindSenderAddress");
                var existingRecipientEnabled = Field<WinForms.CheckBox>(existing, "_remindRecipientAddressEnabled");
                var existingRecipient = Field<WinForms.TextBox>(existing, "_remindRecipientAddress");
                var existingEndReply = Field<WinForms.CheckBox>(existing, "_remindEndReply");
                var existingEndRead = Field<WinForms.CheckBox>(existing, "_remindEndRead");
                var existingEndDeleted = Field<WinForms.CheckBox>(existing, "_remindEndDeleted");
                var existingSeconds = Field<WinForms.TextBox>(existing, "_remindReadSeconds");
                var existingWithinMonth = Field<WinForms.RadioButton>(existing, "_remindWithinMonth");
                var existingWithinWeek = Field<WinForms.RadioButton>(existing, "_remindWithinWeek");
                var existingWithinThreeDays = Field<WinForms.RadioButton>(existing, "_remindWithinThreeDays");
                Assert.True(existingRecipientFirst.Checked);
                Assert.False(existingRecipientSecond.Checked);
                Assert.True(existingRecipientLater.Checked);
                Assert.True(existingSubjectEnabled.Checked);
                Assert.True(existingSubject.Enabled);
                Assert.True(existingBodyEnabled.Checked);
                Assert.True(existingBody.Enabled);
                Assert.True(existingSenderEnabled.Checked);
                Assert.True(existingSender.Enabled);
                Assert.True(existingRecipientEnabled.Checked);
                Assert.True(existingRecipient.Enabled);
                Assert.True(existingEndReply.Checked);
                Assert.True(existingEndRead.Checked);
                Assert.False(existingEndDeleted.Checked);
                Assert.Equal("25", existingSeconds.Text);
                Assert.True(existingSeconds.Enabled);
                Assert.False(existingWithinMonth.Checked);
                Assert.True(existingWithinWeek.Checked);
                Assert.False(existingWithinThreeDays.Checked);
                var unchanged = existing.TryRead(out var existingError);
                Assert.NotNull(unchanged);
                Assert.Equal("", existingError);
                Assert.True(unchanged!.RemindRecipientFirst);
                Assert.False(unchanged.RemindRecipientSecond);
                Assert.True(unchanged.RemindRecipientLater);
                Assert.True(unchanged.RemindSubjectKeywordsEnabled);
                Assert.Equal("subject one, subject two", unchanged.RemindSubjectKeywords);
                Assert.True(unchanged.RemindBodyKeywordsEnabled);
                Assert.Equal("body one", unchanged.RemindBodyKeywords);
                Assert.True(unchanged.RemindSenderAddressKeywordsEnabled);
                Assert.Equal("a@example.com, b@example.com", unchanged.RemindSenderAddressKeywords);
                Assert.True(unchanged.RemindRecipientAddressKeywordsEnabled);
                Assert.Equal("team@example.com", unchanged.RemindRecipientAddressKeywords);
                Assert.True(unchanged.RemindEndReply);
                Assert.True(unchanged.RemindEndRead);
                Assert.False(unchanged.RemindEndDeleted);
                Assert.Equal(25, unchanged.RemindReadSeconds);
                Assert.Equal(7, unchanged.RemindWithinDays);
                Assert.False(existing.HasChanges(unchanged));

                var existingDisabled = new MailPreferencesPanel(new MailPreferences
                {
                    RemindSubjectKeywordsEnabled = false,
                    RemindSubjectKeywords = "kept subject",
                    RemindBodyKeywordsEnabled = false,
                    RemindBodyKeywords = "kept body",
                    RemindSenderAddressKeywordsEnabled = false,
                    RemindSenderAddressKeywords = "kept@example.com",
                    RemindRecipientAddressKeywordsEnabled = false,
                    RemindRecipientAddressKeywords = "kept-recipient@example.com",
                });
                var disabledRecipientFirst = Field<WinForms.CheckBox>(existingDisabled, "_remindRecipientFirst");
                var disabledRecipientSecond = Field<WinForms.CheckBox>(existingDisabled, "_remindRecipientSecond");
                var disabledRecipientLater = Field<WinForms.CheckBox>(existingDisabled, "_remindRecipientLater");
                var disabledSubjectEnabled = Field<WinForms.CheckBox>(existingDisabled, "_remindSubjectEnabled");
                var disabledSubject = Field<WinForms.TextBox>(existingDisabled, "_remindSubject");
                var disabledBodyEnabled = Field<WinForms.CheckBox>(existingDisabled, "_remindBodyEnabled");
                var disabledBody = Field<WinForms.TextBox>(existingDisabled, "_remindBody");
                var disabledSenderEnabled = Field<WinForms.CheckBox>(existingDisabled, "_remindSenderAddressEnabled");
                var disabledSender = Field<WinForms.TextBox>(existingDisabled, "_remindSenderAddress");
                var disabledRecipientEnabled = Field<WinForms.CheckBox>(existingDisabled, "_remindRecipientAddressEnabled");
                var disabledRecipient = Field<WinForms.TextBox>(existingDisabled, "_remindRecipientAddress");
                var disabledWithinMonth = Field<WinForms.RadioButton>(existingDisabled, "_remindWithinMonth");
                var disabledWithinWeek = Field<WinForms.RadioButton>(existingDisabled, "_remindWithinWeek");
                Assert.False(disabledRecipientFirst.Checked);
                Assert.False(disabledRecipientSecond.Checked);
                Assert.False(disabledRecipientLater.Checked);
                Assert.False(disabledSubjectEnabled.Checked);
                Assert.False(disabledSubject.Enabled);
                Assert.Equal("kept subject", disabledSubject.Text);
                Assert.False(disabledBodyEnabled.Checked);
                Assert.False(disabledBody.Enabled);
                Assert.Equal("kept body", disabledBody.Text);
                Assert.False(disabledSenderEnabled.Checked);
                Assert.False(disabledSender.Enabled);
                Assert.Equal("kept@example.com", disabledSender.Text);
                Assert.False(disabledRecipientEnabled.Checked);
                Assert.False(disabledRecipient.Enabled);
                Assert.Equal("kept-recipient@example.com", disabledRecipient.Text);
                Assert.True(disabledWithinMonth.Checked);
                Assert.False(disabledWithinWeek.Checked);
                var stillDisabled = existingDisabled.TryRead(out var disabledReadError);
                Assert.NotNull(stillDisabled);
                Assert.Equal("", disabledReadError);
                Assert.False(stillDisabled!.RemindRecipientFirst);
                Assert.False(stillDisabled.RemindRecipientSecond);
                Assert.False(stillDisabled.RemindRecipientLater);
                Assert.False(stillDisabled.RemindSubjectKeywordsEnabled);
                Assert.False(stillDisabled.RemindBodyKeywordsEnabled);
                Assert.False(stillDisabled.RemindSenderAddressKeywordsEnabled);
                Assert.False(stillDisabled.RemindRecipientAddressKeywordsEnabled);
                Assert.Equal(30, stillDisabled.RemindWithinDays);
                Assert.False(existingDisabled.HasChanges(stillDisabled));

                Assert.Equal("重点提醒", TranslationsZh.Map["Priority reminders"]);
                Assert.Equal("我是第一收件人", TranslationsZh.Map["I am the first recipient"]);
                Assert.Equal("我是第二收件人", TranslationsZh.Map["I am the second recipient"]);
                Assert.Equal("我是第三及以后收件人", TranslationsZh.Map["I am the third or later recipient"]);
                Assert.Equal("按收件人顺序判断当前邮箱地址的位置，不计算抄送地址，所有抄送地址均不计算。",
                    TranslationsZh.Map["Checks your address position in the To order; Cc addresses are not counted."]);
                Assert.Equal("标题关键词", TranslationsZh.Map["Subject keywords"]);
                Assert.Equal("可填写多个关键词，用逗号分隔，匹配邮件标题。",
                    TranslationsZh.Map["Separate multiple keywords with commas. Matches the message subject."]);
                Assert.Equal("正文关键词", TranslationsZh.Map["Body keywords"]);
                Assert.Equal("可填写多个关键词，用逗号分隔，匹配邮件正文。",
                    TranslationsZh.Map["Separate multiple keywords with commas. Matches the message body."]);
                Assert.Equal("发件人地址关键词", TranslationsZh.Map["Sender address keywords"]);
                Assert.Equal("可填写多个地址或关键词，用逗号分隔，匹配发件人地址。",
                    TranslationsZh.Map["Separate multiple addresses or keywords with commas. Matches the sender address."]);
                Assert.Equal("收件人地址关键词", TranslationsZh.Map["Recipient address keywords"]);
                Assert.Equal("可填写多个地址或关键词，用逗号分隔，匹配收件人和抄送地址。",
                    TranslationsZh.Map["Separate multiple addresses or keywords with commas. Matches the To and Cc addresses."]);
                Assert.Equal("符合任一条件的邮件会显示在邮箱顶部的提醒横幅中并滚动标题；点击标题可打开邮件，直到该邮件被视作已处理。",
                    TranslationsZh.Map["Messages that match any rule appear in the reminder banner above the mailbox until they are handled. Click a title to open the message."]);
                Assert.Equal("此规则只对收件箱和规则收件箱（含子文件夹）中的邮件生效。",
                    TranslationsZh.Map["These rules only apply to messages in Inbox and the 规则收件箱 folder (including its subfolders)."]);
                Assert.Equal("终止提醒", TranslationsZh.Map["End reminder"]);
                Assert.Equal("必须回复才终止提醒", TranslationsZh.Map["Must reply to end the reminder"]);
                Assert.Equal("延迟阅读", TranslationsZh.Map["Delayed reading"]);
                Assert.Equal("已删除", TranslationsZh.Map["Deleted"]);
                Assert.Equal("可复选一种或多种处理方式：满足任一所勾选的方式即终止提醒，未勾选的方式不参与判断。",
                    TranslationsZh.Map["Check one or more handling methods. The reminder ends as soon as any checked method is met; unselected methods do not count."]);
                Assert.Equal("请至少选择一种提醒处理方式：回复、延迟阅读或已删除。",
                    TranslationsZh.Map["Select at least one way to handle a reminder: reply, delayed reading or deleted."]);
                Assert.Equal("阅读时间（秒）", TranslationsZh.Map["Reading time (seconds)"]);
                Assert.Equal("选择“延迟阅读”后，在邮件正文界面阅读超过此秒数即视为已处理，提醒随之消失。默认 10 秒。",
                    TranslationsZh.Map["When delayed reading is selected, a reminder ends after the message body has been open for this long. Default: 10 seconds."]);
                Assert.Equal("阅读时间必须是 {0} 到 {1} 之间的整数秒。",
                    TranslationsZh.Map["The reading time must be between {0} and {1} whole seconds."]);
                Assert.Equal("提醒时间范围", TranslationsZh.Map["Reminder period"]);
                Assert.Equal("只提醒一个月之内的邮件", TranslationsZh.Map["Only remind messages from the last month"]);
                Assert.Equal("只提醒一周之内的邮件", TranslationsZh.Map["Only remind messages from the last week"]);
                Assert.Equal("只提醒三天之内的邮件", TranslationsZh.Map["Only remind messages from the last 3 days"]);
            }
            finally
            {
                Loc.Set(previousLang);
            }
        }, TimeSpan.FromSeconds(30));
    }

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, AnyInstance)!.GetValue(target)!;

    private static IEnumerable<WinForms.Control> Descendants(WinForms.Control root)
    {
        foreach (WinForms.Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
