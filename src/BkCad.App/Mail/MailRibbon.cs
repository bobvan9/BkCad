// The Mail workspace's ribbon: a shared RibbonBar with the Home and View pages.
// Buttons send commands to the bundled mail app (MailWorkspace.Execute), and
// enabled or checked states follow the state the page reports.

using BkCad.App.Chrome;

namespace BkCad.App.Mail;

internal sealed class MailRibbon
{
    private static readonly (string Id, string Label, string Icon, string Key, bool Small)[] Folders =
    {
        ("inbox", "Inbox", "inbox", "i", false),
        ("starred", "Starred", "star", "s", false),
        ("sent", "Sent", "send", "t", true),
        ("drafts", "Drafts", "pencil", "d", true),
        ("snoozed", "Snoozed", "clock", "z", true),
        ("archive", "Archive", "archive", "a", false),
        ("trash", "Trash", "trash", "#", false),
    };

    private readonly MailWorkspace _ws;

    private MailRibbon(MailWorkspace ws) => _ws = ws;

    public static List<RibbonBarTab> Build(MailWorkspace ws)
    {
        var ribbon = new MailRibbon(ws);
        return new List<RibbonBarTab> { ribbon.HomeTab(), ribbon.ViewTab() };
    }

    private static RibbonBarItem Big(string id, string icon, string label, string? keys, Action click,
        Func<bool>? disabled = null, Func<bool>? check = null) => new()
    {
        Id = id, Icon = icon, Label = label, Keys = keys, Click = click, Disabled = disabled, Checked = check,
    };

    private RibbonBarTab HomeTab()
    {
        var mail = new RibbonBarPanel { Title = "Mail" };
        mail.Items.Add(Big("search", "search", "Search", "Ctrl+F", () => _ws.Execute("search")));

        var message = new RibbonBarPanel { Title = "Message" };
        message.Items.Add(Big("reply", "reply", "Reply", "R", () => _ws.Execute("reply"), () => !_ws.CanReply));
        message.Items.Add(Big("reply-all", "reply-all", "Reply all", "A", () => _ws.Execute("replyAll"), () => !_ws.CanReplyAll));
        message.Items.Add(Big("forward", "forward", "Forward", "F", () => _ws.Execute("forward"), () => !_ws.CanForward));

        var folders = new RibbonBarPanel { Title = "Folders" };
        foreach (var f in Folders)
        {
            folders.Items.Add(new RibbonBarItem
            {
                Id = "folder:" + f.Id,
                Icon = f.Icon,
                Label = f.Label,
                Keys = "g " + f.Key,
                Small = f.Small,
                Click = () => _ws.Execute("folder", f.Id),
                Checked = () => _ws.CurrentFolder == f.Id,
            });
        }

        return new RibbonBarTab
        {
            Id = "home",
            Label = "Home",
            Panels = { mail, message, folders },
        };
    }

    private RibbonBarTab ViewTab()
    {
        var navigate = new RibbonBarPanel { Title = "Navigate" };
        navigate.Items.Add(Big("view-back", "chevron-left", "Back to list", "Esc", () => _ws.Execute("back"), () => !_ws.IsReading));
        navigate.Items.Add(Big("view-shortcuts", "keyboard", "Keyboard shortcuts", null, () => _ws.Execute("shortcuts")));

        return new RibbonBarTab
        {
            Id = "view",
            Label = "View",
            Panels = { navigate },
        };
    }
}
