using System.Reflection;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.Editor;
using WinForms = System.Windows.Forms;

namespace BkCad.PdfUi.Tests;

public sealed class MailAccountDialogTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void UsernameDefaultsToEmailAndHintWarnsAgainstCustomNames()
    {
        UiHost.Run(() =>
        {
            var previousLang = Loc.Current;
            try
            {
                Loc.Set(Lang.En);
                var ctor = typeof(MailAccountDialog).GetConstructors(AnyInstance).Single(c => c.GetParameters().Length == 2);
                using var dialog = (MailAccountDialog)ctor.Invoke(new object?[] { null, null });
                var email = Field<WinForms.TextBox>(dialog, "_email");
                var username = Field<WinForms.TextBox>(dialog, "_username");

                Assert.Equal("", username.Text);
                email.Text = "bob@boke3d.cn";
                Assert.Equal("bob@boke3d.cn", username.Text);
                email.Text = "  other@example.com  ";
                Assert.Equal("other@example.com", username.Text);

                username.Text = "CnBob";
                email.Text = "third@example.com";
                Assert.Equal("CnBob", username.Text);

                var hint = dialog.Controls.Cast<WinForms.Control>().SelectMany(Descendants).OfType<WinForms.Label>()
                    .Single(l => l.Text == "Must be the full email address; do not enter a custom name.");
                Assert.Equal(ThemeManager.Active.Warning.ToArgb(), hint.ForeColor.ToArgb());
                Assert.True(hint.Font.Bold);
                Assert.Equal("必须填写完整邮箱地址，不能使用自定义名称。",
                    TranslationsZh.Map["Must be the full email address; do not enter a custom name."]);
            }
            finally
            {
                Loc.Set(previousLang);
            }
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void EditingKeepsExistingUsernameOrFillsEmailWhenBlank()
    {
        UiHost.Run(() =>
        {
            var ctor = typeof(MailAccountDialog).GetConstructors(AnyInstance).Single(c => c.GetParameters().Length == 2);
            var custom = new MailAccount { Email = "saved@example.com", Username = "custom-login" };
            using var customDialog = (MailAccountDialog)ctor.Invoke(new object?[] { custom, null });
            var customEmail = Field<WinForms.TextBox>(customDialog, "_email");
            var customUsername = Field<WinForms.TextBox>(customDialog, "_username");
            Assert.Equal("custom-login", customUsername.Text);
            customEmail.Text = "changed@example.com";
            Assert.Equal("custom-login", customUsername.Text);

            var blank = new MailAccount { Email = "saved@example.com", Username = "" };
            using var blankDialog = (MailAccountDialog)ctor.Invoke(new object?[] { blank, null });
            var blankEmail = Field<WinForms.TextBox>(blankDialog, "_email");
            var blankUsername = Field<WinForms.TextBox>(blankDialog, "_username");
            Assert.Equal("saved@example.com", blankUsername.Text);
            blankEmail.Text = "changed@example.com";
            Assert.Equal("changed@example.com", blankUsername.Text);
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
