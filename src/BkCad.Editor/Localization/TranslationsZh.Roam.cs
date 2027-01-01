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
        m["Cloud configuration"] = "云端配置";
        m["Download cloud settings"] = "下载云端设置";
        m["Upload local settings to cloud"] = "上传本地设置到云端";
        m["Download replaces this computer's settings with the cloud copy; upload overwrites the cloud copy. Settings are only uploaded or downloaded when you click these buttons."] =
            "下载会用云端配置替换本机设置；上传会用本机设置覆盖云端配置。只有点击这两个按钮时才会上传或下载配置。";

        // Roaming notices.
        m["Configuration uploaded to the cloud."] = "配置已上传到云端。";
        m["Configuration downloaded from the cloud."] = "已从云端下载配置。";
        m["Sign in to BkCad first."] = "请先登录 BkCad。";
        m["Sign in to BkCad first to use translation."] = "请先登录 BkCad 后再使用翻译。";
        m["Sign in to BkCad first to use dimension recognition."] = "请先登录 BkCad 后再使用尺寸识别。";
        m["Sign in to BkCad first to upload or download the configuration."] = "请先登录 BkCad 后再上传或下载配置。";
        m["The BkCad sign-in has expired. Sign in again."] = "BkCad 登录已失效，请重新登录。";
        m["Sign in to BkCad to open the ERP workspace."] = "请先登录 BkCad 再打开 ERP 工作区。";
        m["No configuration is saved in the cloud yet."] = "云端还没有保存的配置。";
        m["Could not upload or download the configuration. Check the network and try again."] = "上传或下载配置失败，请检查网络后重试。";
        m["Signed in to ERP as {0}."] = "已登录 ERP：{0}";
        m["Signed out of ERP."] = "已退出 ERP 登录。";

        // Start-up fallbacks.
        m["The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use the ERP workspace."] =
            "未安装 Microsoft Edge WebView2 运行时，请从 https://aka.ms/webview2 安装后使用 ERP 工作区。";
        m["The ERP workspace could not start. {0}"] = "ERP 工作区无法启动。{0}";

        // BkCad's own sign-in card, shown in the middle of the ERP workspace.
        m["Sign in to BkCad"] = "登录 BkCad";
        m["Sign in with your ERP account."] = "使用 ERP 账号登录。";
        m["Keep me signed in on this PC"] = "在本机保持登录";
        m["Sign in"] = "登录";
        m["Signing in..."] = "正在登录...";
        m["Enter the account name."] = "请输入账号。";
        m["Enter the password."] = "请输入密码。";
        m["The account or the password is not correct."] = "账号或密码不正确。";

        // Sign-in prompt for the entry points that need the account.
        m["Not now"] = "暂不登录";
        m["ERP, translation and configuration roaming need the BkCad account. Drawing, PDF, pictures and mail keep working without it."] =
            "ERP、翻译和配置漫游需要 BkCad 账号；绘图、PDF、图片和邮件不登录也能用。";
    }
}
