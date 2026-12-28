// Simplified Chinese display texts for the REMOTE workspace: the ribbon, host
// list, session launch, edit dialog, remote host service and ERP remote client.

namespace BkCad.Editor;

public static partial class TranslationsZh
{
    private static void AddRemote(Dictionary<string, string> m)
    {
        // Title bar, tray and Options > General.
        m["Switch to REMOTE"] = "切换到 REMOTE";
        m["Hosts"] = "主机";
        m["The remote component is not installed."] = "未安装远程组件。";

        // Ribbon and title menus.
        m["Refresh hosts"] = "刷新主机";
        m["Reload the host list from the ERP server."] = "从 ERP 服务器重新加载主机列表。";
        m["Register this PC"] = "重新注册";
        m["Register or refresh this PC as a remote host under your ERP account."] =
            "重新注册或刷新这台电脑在 ERP 账号下的远程主机登记。";
        m["Registering this PC..."] = "正在重新注册此电脑...";
        m["Rebind this PC"] = "重新绑定";
        m["Bind this PC to your ERP account again and reset its remote password."] =
            "将这台电脑重新绑定到你的 ERP 账号，并重置远程密码。";
        m["Rebinding this PC..."] = "正在重新绑定此电脑...";
        m["Repair remote config"] = "修复远程配置";
        m["Fetch the host settings from the ERP server and repair the local remote configuration."] =
            "从 ERP 服务器获取主机设置并修复本机远程配置。";
        m["Repairing remote configuration..."] = "正在修复远程配置...";

        // Host list.
        m["Remote assistance"] = "远程协助";
        m["Remote hosts"] = "远程主机";
        m["IT administrator"] = "IT 管理员";
        m["Control your own hosts directly; other users' hosts need their approval on the target PC."] =
            "自己的主机可直接控制；其他人的主机需要对方在目标电脑上同意后才能连接。";
        m["Loading hosts..."] = "正在加载主机...";
        m["No remote hosts found."] = "未找到远程主机。";
        m["No hosts."] = "暂无主机。";
        m["My hosts ({0})"] = "我的主机（{0}）";
        m["Other users' hosts ({0})"] = "其他用户的主机（{0}）";
        m["Connect"] = "连接";
        m["Show"] = "显示";
        m["Hide"] = "隐藏";
        m["Edit host"] = "编辑主机";
        m["Rename, annotate or turn remote control on or off."] = "重命名、添加备注或开关远程控制。";
        m["Load the host list again."] = "重新加载主机列表。";
        m["{0} · not controllable"] = "{0} · 不可远程控制";
        m["Not controllable"] = "不可远程控制";
        m["Remote control off"] = "远程控制已关闭";
        m["Hidden from others"] = "已对他人隐藏";
        m["Hide this host from other ERP users."] = "对其他 ERP 用户隐藏此主机。";
        m["Show this host to other ERP users."] = "对其他 ERP 用户显示此主机。";
        m["This host is now hidden from other ERP users."] = "此主机现已对其他 ERP 用户隐藏。";
        m["This host is now visible to other ERP users."] = "此主机现已对其他 ERP 用户可见。";
        m["This PC"] = "此电脑";
        m["Fixed"] = "固定";
        m["Locked"] = "锁定";
        m["Owner: {0}"] = "所有者：{0}";
        m["Last seen {0}"] = "上次在线 {0}";
        m["Remote control is turned off for this host."] = "此主机已关闭远程控制。";
        m["This host cannot be controlled."] = "此主机无法被远程控制。";
        m["This host is offline."] = "此主机当前离线。";
        m["Open a remote desktop session to this host."] = "打开到此主机的远程桌面会话。";
        m["Open a remote desktop session. The user at this host must accept the connection."] =
            "打开远程桌面会话，需要对方在此主机上同意连接。";

        // Session launch.
        m["Opening remote session..."] = "正在打开远程会话...";

        // NAS folder shortcuts.
        m["NAS folders"] = "NAS 文件夹";
        m["NAS folders ({0})"] = "NAS 文件夹（{0}）";
        m["Loading NAS folders..."] = "正在加载 NAS 文件夹...";
        m["No accessible NAS folders."] = "没有可访问的 NAS 文件夹。";
        m["Open this NAS folder in File Explorer."] = "在资源管理器中打开此 NAS 文件夹。";
        m["Reload the NAS folder list."] = "重新加载 NAS 文件夹列表。";
        m["No usable NAS access address is configured. Contact the administrator."] = "未配置可用的 NAS 访问地址，请联系管理员。";
        m["This NAS folder shortcut is invalid."] = "此 NAS 文件夹快捷方式无效。";
        m["Could not open the NAS folder: {0}"] = "无法打开 NAS 文件夹：{0}";
        m["The ERP server did not return valid NAS credentials."] = "ERP 服务器未返回有效的 NAS 凭据。";
        m["The NAS denied this ERP account access to the folder."] = "NAS 拒绝了此 ERP 账号访问该文件夹。";
        m["The NAS did not accept the ERP account user name or password. If you changed your ERP password recently, ask the administrator to sync it to the NAS."] =
            "NAS 未接受该 ERP 账号的用户名或密码。如果最近修改过 ERP 密码，请联系管理员同步到 NAS。";
        m["The NAS cannot be reached. Check the network or VPN connection and try again."] =
            "无法连接 NAS，请检查网络或 VPN 连接后重试。";
        m["Windows could not connect to the NAS: {0}"] = "Windows 无法连接到 NAS：{0}";

        // Edit host dialog.
        m["Edit remote host"] = "编辑远程主机";
        m["Note"] = "备注";
        m["Shown under the host name to every ERP user who can see this host."] =
            "显示在主机名称下方，对所有能看到此主机的 ERP 用户可见。";
        m["Allow remote control"] = "允许远程控制";
        m["Only Windows hosts can be controlled."] = "仅 Windows 主机可被远程控制。";
        m["Enter a name for this host."] = "请输入此主机的名称。";
        m["The name can be at most {0} characters."] = "名称最多 {0} 个字符。";
        m["The note can be at most {0} characters."] = "备注最多 {0} 个字符。";
        m["Could not reach the ERP server. Check the network and try again."] = "无法连接 ERP 服务器，请检查网络后重试。";

        // Remote host service and ERP client.
        m["The remote host service is not available. Install or repair the remote component."] =
            "远程主机服务不可用，请安装或修复远程组件。";
        m["The remote host service closed the connection without a reply."] =
            "远程主机服务未回复即关闭了连接。";
        m["The remote host service returned an invalid reply."] = "远程主机服务返回了无效回复。";
        m["The remote host service did not respond in time."] = "远程主机服务响应超时。";
        m["The remote host service connection failed: {0}"] = "连接远程主机服务失败：{0}";
        m["The remote host service is starting. Register this PC again in a moment."] =
            "远程主机服务正在启动，请稍后重新注册此电脑。";
        m["The remote host service is starting. Try again in a moment."] =
            "远程主机服务正在启动，请稍后重试。";
        m["The ERP server did not return a valid remote host password."] = "ERP 服务器未返回有效的远程主机密码。";
        m["The ERP server did not return remote server settings."] = "ERP 服务器未返回远程服务器配置。";
        m["This PC was registered as remote host {0}."] = "此电脑已注册为远程主机 {0}。";
        m["This PC was linked to your ERP account as remote host {0}."] =
            "此电脑已关联到你的 ERP 账号，远程主机名为 {0}。";
        m["This PC is already registered as remote host {0}. No need to register again."] =
            "此电脑已注册为远程主机 {0}，无需重复注册。";
        m["This PC is registered as a remote host."] = "此电脑已注册为远程主机。";
        m["Could not register this PC as a remote host."] = "无法将此电脑注册为远程主机。";
        m["Could not register this PC as a remote host: {0}"] = "无法将此电脑注册为远程主机：{0}";
        m["This PC was rebound to your ERP account as remote host {0}."] =
            "此电脑已重新绑定到你的 ERP 账号，远程主机名为 {0}。";
        m["This PC was rebound as remote host {0} and its remote password was reset."] =
            "此电脑已重新绑定为远程主机 {0}，远程密码已重置。";
        m["This PC is rebound as a remote host."] = "此电脑已重新绑定为远程主机。";
        m["Could not rebind this PC as a remote host."] = "无法重新绑定此电脑为远程主机。";
        m["Could not rebind this PC as a remote host: {0}"] = "无法重新绑定此电脑为远程主机：{0}";
        m["This PC is bound to another ERP account. Rebind this PC first."] =
            "此电脑已绑定到其他 ERP 账号，请先重新绑定此电脑。";
        m["No remote host record was found for this PC. Re-register this PC first."] =
            "未找到此电脑的远程主机记录，请先重新注册此电脑。";
        m["Remote configuration was repaired."] = "远程配置已修复。";
        m["Remote configuration is already up to date."] = "远程配置已是最新，无需修复。";
        m["Remote configuration is repaired."] = "远程配置已修复。";
        m["Could not repair the remote configuration."] = "无法修复远程配置。";
        m["Could not repair the remote configuration: {0}"] = "无法修复远程配置：{0}";
        m["Could not write the BkRemote viewer configuration: {0}"] =
            "无法写入 BkRemote 查看器配置：{0}";
        m["The ERP server returned HTTP {0}."] = "ERP 服务器返回了 HTTP {0}。";
        m["The ERP server returned an unexpected response."] = "ERP 服务器返回了无法识别的内容。";
        m["Could not reach the ERP server for remote assistance. Check the network and try again."] =
            "无法连接 ERP 服务器进行远程协助，请检查网络后重试。";

        // Viewer session.
        m["The remote host id is invalid."] = "远程主机 ID 无效。";
        m["The BkRemote program is not installed. Reinstall the BkCad remote component."] =
            "未安装 BkRemote 程序，请重新安装 BkCad 远程组件。";
        m["The BkRemote viewer could not be started: {0}"] = "无法启动 BkRemote 查看器：{0}";
        m["The BkRemote viewer did not start."] = "BkRemote 查看器未能启动。";
        m["The remote desktop window did not appear. Check the network and try again."] =
            "远程桌面窗口未出现，请检查网络后重试。";
    }
}
