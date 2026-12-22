// Simplified Chinese display texts for the ERP workspace and configuration
// roaming: the title bar, menus, roaming notices and start-up fallbacks.

namespace BkCad.Editor;

public static partial class TranslationsZh
{
    private static void AddRoam(Dictionary<string, string> m)
    {
        // Title bar and menus.
        m["Switch to ERP"] = "切换到 ERP";
        m["ERP home"] = "ERP 首页";
        m["Open in browser"] = "在浏览器中打开";
        m["Upload local config to cloud"] = "上传本机配置到云端";
        m["Download cloud config"] = "下载云端配置";
        m["Get WireGuard config for this PC"] = "获取本机 WireGuard 配置";
        m["Reconnect BkCad WireGuard tunnel"] = "重新连接 BkCad 隧道";
        m["Disconnect BkCad WireGuard tunnel"] = "断开 BkCad 隧道";

        // Options > General.
        m["Cloud configuration"] = "云端配置";
        m["Download cloud settings"] = "下载云端设置";
        m["Upload local settings to cloud"] = "上传本地设置到云端";
        m["Download replaces this computer's settings with the cloud copy; upload overwrites the cloud copy. Settings are only uploaded or downloaded when you click these buttons."] =
            "下载会用云端配置替换本机设置；上传会用本机设置覆盖云端配置。只有点击这两个按钮时才会上传或下载配置。";

        // Roaming notices.
        m["Configuration uploaded to the cloud."] = "配置已上传到云端。";
        m["Configuration downloaded from the cloud."] = "已从云端下载配置。";
        m["Sign in to the ERP workspace first."] = "请先在 ERP 工作区登录。";
        m["Sign in to the ERP workspace first to use translation."] = "请先在 ERP 工作区登录后再使用翻译。";
        m["Sign in to the ERP workspace first to use dimension recognition."] = "请先在 ERP 工作区登录后再使用尺寸识别。";
        m["Sign in to the ERP workspace first to use remote assistance."] = "请先在 ERP 工作区登录后再使用远程协助。";
        m["Sign in to the ERP workspace first to upload or download the configuration."] = "请先在 ERP 工作区登录后再上传或下载配置。";
        m["Sign in to the ERP workspace first to receive this PC's WireGuard configuration."] = "请先在 ERP 工作区登录后再领取本机的 WireGuard 配置。";
        m["The ERP sign-in has expired. Sign in again in the ERP workspace."] = "ERP 登录已失效，请在 ERP 工作区重新登录。";
        m["No configuration is saved in the cloud yet."] = "云端还没有保存的配置。";
        m["Could not upload or download the configuration. Check the network and try again."] = "上传或下载配置失败，请检查网络后重试。";
        m["Signed in to ERP as {0}."] = "已登录 ERP：{0}";
        m["Signed out of ERP."] = "已退出 ERP 登录。";

        // WireGuard self-provisioning notices.
        m["This PC is registered in ERP as WireGuard device {0} ({1}); the configuration was saved to {2}."] =
            "已为本机在 ERP 中登记 WireGuard 设备 {0}（{1}），配置已保存到 {2}。";
        m["WireGuard configuration for {0} ({1}) was saved to {2}."] =
            "已获取 WireGuard 配置 {0}（{1}），已保存到 {2}。";
        m["WireGuard configuration for {0} ({1}) is up to date: {2}"] =
            "WireGuard 配置已是最新（{0}，{1}）：{2}";
        m["This PC was linked to the existing ERP WireGuard device {0} ({1}); no new configuration is needed."] =
            "已关联 ERP 中已有的 WireGuard 设备 {0}（{1}），无需新的配置。";
        m["This PC is linked to the ERP WireGuard device {0} ({1}), which keeps its own keys; no configuration file was generated."] =
            "本机已关联 ERP 中的 WireGuard 设备 {0}（{1}），该设备自行保管密钥，未生成配置文件。";
        m["Could not reach the ERP server to get the WireGuard configuration. Check the network and try again."] =
            "无法连接 ERP 服务器获取 WireGuard 配置，请检查网络后重试。";
        m["Could not save the WireGuard configuration file to {0}."] =
            "无法将 WireGuard 配置文件保存到 {0}。";
        m["WireGuard provisioning failed. Check the network and try again."] =
            "获取 WireGuard 配置失败，请检查网络后重试。";
        m["The ERP server returned HTTP {0}."] = "ERP 服务器返回了 HTTP {0}。";
        m["The ERP server returned an unexpected response."] = "ERP 服务器返回了无法识别的响应。";

        // Built-in WireGuard tunnel notices.
        m["BkCad built-in WireGuard tunnel {0} is connected."] = "BkCad 内置 WireGuard 隧道 {0} 已连接。";
        m["BkCad built-in WireGuard tunnel {0} is already running."] = "BkCad 内置 WireGuard 隧道 {0} 已在运行。";
        m["The existing WireGuard tunnel {0} on this PC already provides the connection; BkCad did not create a second tunnel."] =
            "本机已有的 WireGuard 隧道 {0} 正在提供连接，BkCad 未重复建立隧道。";
        m["The BkCad tunnel service is not available. Run the BkCad installer and select the built-in WireGuard tunnel engine (use Change for an existing installation, or reinstall BkCad)."] =
            "BkCad 隧道服务不可用。请运行 BkCad 安装程序并勾选「内置 WireGuard 隧道引擎」（已安装时请选择「更改」，或重新安装 BkCad）。";
        m["Could not connect the BkCad WireGuard tunnel: {0}"] = "连接 BkCad WireGuard 隧道失败：{0}";
        m["Could not disconnect the BkCad WireGuard tunnel: {0}"] = "断开 BkCad WireGuard 隧道失败：{0}";
        m["The BkCad tunnel connection was canceled."] = "已取消连接 BkCad 隧道。";
        m["The BkCad tunnel operation failed. Try again."] = "BkCad 隧道操作失败，请重试。";
        m["No BkCad WireGuard tunnel is running."] = "没有正在运行的 BkCad WireGuard 隧道。";
        m["Disconnected {0} BkCad WireGuard tunnel(s)."] = "已断开 {0} 个 BkCad WireGuard 隧道。";
        m["The WireGuard tunnel {0} is managed outside BkCad."] = "WireGuard 隧道 {0} 由 BkCad 之外的程序管理。";
        m["No saved WireGuard configuration was found for this PC. Use \"Get WireGuard config for this PC\" first."] =
            "未找到本机已保存的 WireGuard 配置，请先执行「获取本机 WireGuard 配置」。";

        // Start-up fallbacks.
        m["The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use the ERP workspace."] =
            "未安装 Microsoft Edge WebView2 运行时，请从 https://aka.ms/webview2 安装后使用 ERP 工作区。";
        m["The ERP workspace could not start. {0}"] = "ERP 工作区无法启动。{0}";
    }
}
