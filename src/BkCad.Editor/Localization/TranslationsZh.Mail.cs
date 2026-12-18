// Simplified Chinese display texts for the Mail workspace: the account
// dialog, connection errors, the title bar and the start-up fallbacks.

namespace BkCad.Editor;

public static partial class TranslationsZh
{
    private static void AddMail(Dictionary<string, string> m)
    {
        // Title bar and menus.
        m["Mail"] = "邮件";
        m["Switch to MAIL"] = "切换到 MAIL";
        m["Account settings..."] = "账号设置...";
        m["Refresh"] = "刷新";

        // Account dialog.
        m["Mail account"] = "邮箱账号";
        m["Account"] = "账号";
        m["Email address"] = "邮箱地址";
        m["Display name"] = "显示名称";
        m["Username"] = "用户名";
        m["Leave empty to use the email address."] = "留空则使用邮箱地址。";
        m["Password"] = "密码";
        m["Incoming mail (IMAP)"] = "收件服务器 (IMAP)";
        m["IMAP server"] = "IMAP 服务器";
        m["Port"] = "端口";
        m["Encryption"] = "加密方式";
        m["Outgoing mail (SMTP)"] = "发件服务器 (SMTP)";
        m["SMTP server"] = "SMTP 服务器";
        m["Testing connection..."] = "正在测试连接...";
        m["Enter your email address."] = "请输入邮箱地址。";
        m["Enter the IMAP server address."] = "请输入 IMAP 服务器地址。";
        m["Port numbers must be between 1 and 65535."] = "端口号必须在 1 到 65535 之间。";

        // Connection and request errors.
        m["The mail server did not accept the user name or password."] = "邮件服务器未接受用户名或密码。";
        m["The folder does not exist on the mail server."] = "邮件服务器上不存在该文件夹。";
        m["The mail server could not be reached. Check the server address and your network connection."] =
            "无法连接邮件服务器。请检查服务器地址和网络连接。";
        m["The mail server refused the request."] = "邮件服务器拒绝了请求。";
        m["No mailbox account is set up yet."] = "尚未设置邮箱账号。";
        m["No outgoing mail server (SMTP) is set up for this account."] = "此账号未设置发件服务器 (SMTP)。";
        m["The message could not be prepared for sending."] = "无法准备要发送的邮件。";
        m["The message is too large."] = "邮件过大。";
        m["The requested file or folder does not exist."] = "请求的文件或文件夹不存在。";
        m["The upload data is damaged."] = "上传的数据已损坏。";
        m["The upload does not match its declared size."] = "上传的数据与声明的大小不符。";
        m["The upload is no longer active."] = "上传已失效。";
        m["The value to store is missing."] = "缺少要保存的值。";
        m["Unknown request."] = "未知请求。";

        // Start-up fallbacks.
        m["The mail component is missing. Reinstall BkCad to restore it."] =
            "邮件组件缺失。请重新安装 BkCad 以恢复。";
        m["The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use the mail workspace."] =
            "未安装 Microsoft Edge WebView2 运行时。请从 https://aka.ms/webview2 安装后使用邮件功能。";
        m["The mail workspace could not start. {0}"] = "邮件工作区无法启动。{0}";
    }
}
