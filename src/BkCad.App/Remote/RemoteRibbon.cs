// The REMOTE workspace ribbon: a shared RibbonBar with the Home page. The
// session view (embedded desktop) has no ribbon; back and disconnect live in
// the session bar.

using BkCad.App.Chrome;

namespace BkCad.App.Remote;

internal sealed class RemoteRibbon
{
    private readonly RemoteWorkspace _ws;

    private RemoteRibbon(RemoteWorkspace ws) => _ws = ws;

    public static List<RibbonBarTab> Build(RemoteWorkspace ws) => new() { new RemoteRibbon(ws).HomeTab() };

    private static RibbonBarItem Big(string id, string icon, string label, Action click,
        Func<bool>? disabled = null, Func<bool>? check = null, string? tip = null, string? desc = null) => new()
    {
        Id = id, Icon = icon, Label = label, Tip = tip ?? label, Desc = desc, Click = click, Disabled = disabled,
        Checked = check,
    };

    private RibbonBarTab HomeTab()
    {
        var hosts = new RibbonBarPanel { Title = "Hosts" };
        hosts.Items.Add(Big("refresh", "refresh", "Refresh", () => _ws.Reload(),
            tip: "Refresh hosts", desc: "Reload the host list from the ERP server."));
        hosts.Items.Add(Big("hide-own", "eye-off", "Hide my hosts", () => _ws.ToggleHideOwn(),
            check: () => _ws.HideOwnHosts,
            desc: "Hide your hosts from other ERP users. You always see your own hosts."));
        hosts.Items.Add(Big("register", "monitor", "Register this PC", () => _ws.RegisterThisPc(),
            disabled: () => _ws.Busy,
            desc: "Register this PC as a remote host under your ERP account."));

        return new RibbonBarTab
        {
            Id = "home",
            Label = "Home",
            Panels = { hosts },
        };
    }
}
