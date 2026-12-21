// The Mail workspace's ribbon: a shared RibbonBar with the Home page.
// Buttons send commands to the bundled mail app (MailWorkspace.Execute), and
// enabled or checked states follow the state the page reports.

using BkCad.App.Chrome;

namespace BkCad.App.Mail;

internal sealed class MailRibbon
{
    private static readonly (string Id, string Label, string Icon)[] Folders =
    {
        ("inbox", "Inbox", "inbox"),
        ("starred", "Starred", "star"),
        ("sent", "Sent", "send"),
        ("drafts", "Drafts", "pencil"),
        ("snoozed", "Snoozed", "clock"),
        ("trash", "Trash", "trash"),
    };

    private readonly MailWorkspace _ws;

    private MailRibbon(MailWorkspace ws) => _ws = ws;

    public static List<RibbonBarTab> Build(MailWorkspace ws)
    {
        var ribbon = new MailRibbon(ws);
        return new List<RibbonBarTab> { ribbon.HomeTab() };
    }

    private static RibbonBarItem Big(string id, string icon, string label, Action click,
        Func<bool>? disabled = null, Func<bool>? check = null) => new()
    {
        Id = id, Icon = icon, Label = label, Click = click, Disabled = disabled, Checked = check,
    };

    private RibbonBarTab HomeTab()
    {
        var sync = new RibbonBarPanel { Title = "Sync" };
        sync.Items.Add(new RibbonBarItem
        {
            Id = "fetch",
            Icon = "download",
            Label = "Fetch",
            Tip = "Fetch mail",
            Desc = "Sync the latest mail from the server now.",
            Click = () => _ws.Execute("fetch"),
        });

        var message = new RibbonBarPanel { Title = "Message" };
        message.Items.Add(Big("compose", "pencil", "Compose", () => _ws.Execute("compose"), () => !_ws.CanCompose));
        message.Items.Add(Big("reply", "reply", "Reply", () => _ws.Execute("reply"), () => !_ws.CanReply));
        message.Items.Add(Big("reply-all", "reply-all", "Reply all", () => _ws.Execute("replyAll"), () => !_ws.CanReplyAll));
        message.Items.Add(Big("forward", "forward", "Forward", () => _ws.Execute("forward"), () => !_ws.CanForward));

        var folders = new RibbonBarPanel { Title = "Folders" };
        foreach (var f in Folders)
        {
            folders.Items.Add(new RibbonBarItem
            {
                Id = "folder:" + f.Id,
                Icon = f.Icon,
                Label = f.Label,
                Click = () => _ws.Execute("folder", f.Id),
                Checked = () => _ws.CurrentFolder == f.Id,
            });
        }

        return new RibbonBarTab
        {
            Id = "home",
            Label = "Home",
            Panels = { sync, message, folders },
        };
    }
}
