// The REMOTE workspace ribbon: a shared RibbonBar with the Home page.

using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.Editor;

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
        var register = Big("register", "monitor", "Register this PC", () => _ws.RegisterThisPc(),
            disabled: () => _ws.Busy || !ErpSessionUi.Connected,
            desc: "Register or refresh this PC as a remote host under your ERP account.");
        register.DescOf = () => ErpSessionUi.Connected
            ? Loc.T("Register or refresh this PC as a remote host under your ERP account.")
            : ErpSessionUi.RemoteHint;
        hosts.Items.Add(register);

        var rebind = Big("rebind", "share", "Rebind this PC", () => _ws.RebindThisPc(),
            disabled: () => _ws.Busy || !ErpSessionUi.Connected,
            desc: "Bind this PC to your ERP account again and reset its remote password.");
        rebind.DescOf = () => ErpSessionUi.Connected
            ? Loc.T("Bind this PC to your ERP account again and reset its remote password.")
            : ErpSessionUi.RemoteHint;
        hosts.Items.Add(rebind);

        var repair = Big("repair", "sliders", "Repair remote config", () => _ws.RepairRemoteConfig(),
            disabled: () => _ws.Busy || !ErpSessionUi.Connected,
            desc: "Fetch the host settings from the ERP server and repair the local remote configuration.");
        repair.DescOf = () => ErpSessionUi.Connected
            ? Loc.T("Fetch the host settings from the ERP server and repair the local remote configuration.")
            : ErpSessionUi.RemoteHint;
        hosts.Items.Add(repair);

        var refresh = Big("refresh", "refresh", "Refresh", () => _ws.Reload(),
            disabled: () => _ws.Busy || !ErpSessionUi.Connected,
            tip: "Refresh hosts", desc: "Reload the host list from the ERP server.");
        refresh.DescOf = () => ErpSessionUi.Connected
            ? Loc.T("Reload the host list from the ERP server.")
            : ErpSessionUi.RemoteHint;
        hosts.Items.Add(refresh);

        return new RibbonBarTab
        {
            Id = "home",
            Label = "Home",
            Panels = { hosts },
        };
    }
}
