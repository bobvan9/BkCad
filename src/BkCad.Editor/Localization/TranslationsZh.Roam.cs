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

        // Options > General.
        m["Cloud sync"] = "云端同步";
        m["Sync cloud settings"] = "同步云端设置";
        m["Upload local settings to cloud"] = "上传本地设置到云端";
        m["Sync replaces this computer's settings with the cloud copy; upload overwrites the cloud copy."] =
            "同步会用云端配置替换本机设置；上传会用本机设置覆盖云端配置。";

        // Roaming notices.
        m["Configuration uploaded to the cloud."] = "配置已上传到云端。";
        m["Configuration restored from the cloud."] = "已从云端同步配置。";
        m["Sign in to ERP with \"Remember me\" to sync the configuration."] = "请先在 ERP 页面登录并勾选「记住我」后再同步配置。";
        m["No configuration is saved in the cloud yet."] = "云端还没有保存的配置。";
        m["Configuration sync failed. Check the network and try again."] = "配置同步失败，请检查网络后重试。";
        m["Configuration roaming is on for {0}."] = "配置漫游已启用：{0}";
        m["Configuration roaming is off."] = "配置漫游已关闭。";

        // Start-up fallbacks.
        m["The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use the ERP workspace."] =
            "未安装 Microsoft Edge WebView2 运行时，请从 https://aka.ms/webview2 安装后使用 ERP 工作区。";
        m["The ERP workspace could not start. {0}"] = "ERP 工作区无法启动。{0}";
    }
}
