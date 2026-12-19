// The fixed set of account badges a user can choose for each mailbox. The same
// ids and colours are used by the desktop picker and the bundled mail page
// (src/BkCad.MailApp/src/lib/accountIcons.js).

using System.Drawing;
using BkCad.Editor;

namespace BkCad.App.Mail;

internal sealed record MailAccountIcon(string Id, string Glyph, Color Color, string Label);

internal static class MailAccountIcons
{
    public const string DefaultId = "mail";

    public static readonly Color LabelText = Color.White;

    public static readonly IReadOnlyList<MailAccountIcon> All = new[]
    {
        new MailAccountIcon("mail", "mail", Parse("#1d4ed8"), "Default"),
        new MailAccountIcon("briefcase", "briefcase", Parse("#b45309"), "Work"),
        new MailAccountIcon("user", "user", Parse("#047857"), "Personal"),
        new MailAccountIcon("users", "users", Parse("#6d28d9"), "Team"),
        new MailAccountIcon("building", "building-2", Parse("#0e7490"), "Company"),
        new MailAccountIcon("star", "star", Parse("#b91c1c"), "VIP"),
        new MailAccountIcon("shield", "shield", Parse("#4d7c0f"), "Finance"),
        new MailAccountIcon("folder", "folder", Parse("#475569"), "Project"),
    };

    private static Color Parse(string hex) => ColorTranslator.FromHtml(hex);

    public static MailAccountIcon Find(string? id) =>
        All.FirstOrDefault(i => string.Equals(i.Id, (id ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static string NormalizeId(string? id) => Find(id).Id;

    public static string LabelOf(string? id) => Loc.T(Find(id).Label);
}
