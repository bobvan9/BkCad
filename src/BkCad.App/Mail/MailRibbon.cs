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

    private static RibbonBarItem Small(string id, string icon, string label, string? keys, Action click,
        Func<bool>? disabled = null) => new()
    {
        Id = id, Icon = icon, Label = label, Keys = keys, Click = click, Disabled = disabled, Small = true,
    };

    private RibbonBarTab HomeTab()
    {
        var mail = new RibbonBarPanel { Title = "Mail" };
        mail.Items.Add(Big("compose", "pencil", "Compose", "Ctrl+N", () => _ws.Execute("compose"), () => !_ws.CanCompose));
        mail.Items.Add(Big("refresh", "refresh", "Refresh", "F5", () => _ws.Execute("refresh")));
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

        var account = new RibbonBarPanel { Title = "Account" };
        account.Items.Add(Big("account-settings", "user", "Account settings...", null,
            () => _ws.OpenAccountSettings(_ws.FindForm())));
        account.Items.Add(Small("options", "settings", "Options...", null, () => _ws.RequestOptions()));

        return new RibbonBarTab
        {
            Id = "home",
            Label = "Home",
            Panels = { mail, message, folders, account },
        };
    }

    private RibbonBarTab ViewTab()
    {
        var folders = new RibbonBarPanel { Title = "Folders" };
        foreach (var f in Folders)
        {
            folders.Items.Add(Big("view-folder:" + f.Id, f.Icon, f.Label, "g " + f.Key,
                () => _ws.Execute("folder", f.Id), check: () => _ws.CurrentFolder == f.Id));
        }

        var navigate = new RibbonBarPanel { Title = "Navigate" };
        navigate.Items.Add(Big("view-search", "search", "Search", "Ctrl+F", () => _ws.Execute("search")));
        navigate.Items.Add(Big("view-back", "chevron-left", "Back to list", "Esc", () => _ws.Execute("back"), () => !_ws.IsReading));
        navigate.Items.Add(Big("view-shortcuts", "keyboard", "Keyboard shortcuts", null, () => _ws.Execute("shortcuts")));

        return new RibbonBarTab
        {
            Id = "view",
            Label = "View",
            Panels = { folders, navigate },
        };
    }
}
