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

        // Ribbon and menus.
        m["Mail tools"] = "邮件工具";
        m["Compose"] = "写信";
        m["Sync"] = "同步";
        m["Fetch"] = "收取";
        m["Fetch mail"] = "收取邮件";
        m["Sync the latest mail from the server now."] = "立即从服务器同步最新邮件。";
        m["Reply"] = "回复";
        m["Reply all"] = "全部回复";
        m["Forward"] = "转发";
        m["Folders"] = "文件夹";
        m["Message"] = "当前邮件";
        m["Inbox"] = "收件箱";
        m["Starred"] = "星标";
        m["Sent"] = "已发送";
        m["Drafts"] = "草稿";
        m["Snoozed"] = "已延后";
        m["Trash"] = "垃圾箱";
        m["Select all on this page"] = "全选本页邮件";
        m["Clear selection"] = "取消选择";
        m["Mark all as read"] = "全部标为已读";

        // Account dialog.
        m["Mail account"] = "邮箱账号";
        m["Mail accounts"] = "邮箱账号";
        m["Accounts"] = "账号列表";
        m["Add..."] = "添加...";
        m["Edit..."] = "编辑...";
        m["Remove"] = "移除";
        m["Set as current"] = "设为当前";
        m["current"] = "当前";
        m["No accounts yet. Use Add... to set up a mailbox."] = "还没有邮箱账号，点击“添加...”设置邮箱。";
        m["An account with this email address already exists."] = "已存在使用该邮箱地址的账号。";
        m["Account"] = "账号";
        m["Email address"] = "邮箱地址";
        m["Display name"] = "显示名称";
        m["Icon"] = "图标";
        m["Shown at the top left of the mail window for this account."] = "显示在邮件窗口左上方，用于区分各个邮箱账号。";
        m["Work"] = "工作";
        m["Personal"] = "个人";
        m["Team"] = "团队";
        m["Company"] = "公司";
        m["VIP"] = "重要";
        m["Finance"] = "财务";
        m["Project"] = "项目";
        m["Username"] = "用户名";
        m["Must be the full email address; do not enter a custom name."] = "必须填写完整邮箱地址，不能使用自定义名称。";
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

        // Reading and sync settings.
        m["Mailbox"] = "邮箱";
        m["Mailbox sync"] = "邮箱同步";
        m["Reading"] = "阅读";
        m["Recent messages to read"] = "读取最近的邮件数";
        m["Each folder only reads its newest messages; older messages stay on the mail server."] =
            "每个文件夹只读取最新的这么多封邮件，更早的邮件保留在邮件服务器上。";
        m["Check for new mail every (minutes)"] = "每隔多少分钟检查新邮件";
        m["New mail is downloaded in the background at this interval. The mailbox window shows only messages saved on this computer."] =
            "后台按此间隔下载新邮件。邮件窗口只显示已保存在本机的邮件，不读取服务器。";
        m["Messages to download initially"] = "首次下载的邮件数";
        m["The first sync of each folder downloads this many of its newest messages. Later syncs only download new mail."] =
            "每个文件夹首次同步时下载最新的这么多封邮件，之后只下载新邮件。";
        m["Enter a number from {0} to {1}."] = "请输入 {0} 到 {1} 之间的整数。";
        m["Enter a whole number of minutes from {0} to {1}."] = "请输入 {0} 到 {1} 之间的整数分钟。";

        // Local storage settings.
        m["Local storage"] = "本地存储";
        m["Storage folder"] = "存放文件夹";
        m["Always keep the local folder path"] = "始终保留本地的文件夹路径";
        m["When checked, downloading the cloud configuration keeps this PC's folder path."] = "勾选后，从云端下载配置时保留本机的文件夹路径。";
        m["Mail storage folder"] = "邮件存放文件夹";
        m["The cloud configuration uses a different folder for local mail storage on this PC. Choose which folder to use."] =
            "云端配置在这台电脑上使用了另一个本地邮件存放文件夹。请选择要使用的文件夹。";
        m["This PC: {0}"] = "本机：{0}";
        m["Cloud: {0}"] = "云端：{0}";
        m["Default folder ({0})"] = "默认文件夹（{0}）";
        m["Keep local folder"] = "保留本地文件夹";
        m["Use cloud folder"] = "使用云端文件夹";
        m["The mail storage folder from the cloud cannot be used on this PC: {0}"] =
            "云端配置的邮件存放文件夹在这台电脑上无法使用：{0}";
        m["Choose another folder for local mail storage."] = "请选择另一个本地邮件存放文件夹。";
        m["The folder path is not valid."] = "文件夹路径无效。";
        m["The drive is not available on this PC."] = "这台电脑上没有该驱动器。";
        m["Access to the folder was denied."] = "无法访问该文件夹（没有权限）。";
        m["Browse..."] = "浏览...";
        m["Choose the folder for local mail storage"] = "选择本地邮件存放文件夹";
        m["Leave empty for the default folder ({0})."] = "留空则使用默认文件夹（{0}）。";
        m["Size limit (MB)"] = "大小上限 (MB)";
        m["0 means no limit. When the folder is full, the oldest local message copies are deleted; messages on the mail server stay."] =
            "0 表示不限制。超过上限时会删除最早的本地邮件副本；服务器上的邮件不受影响。";
        m["0 means no limit. When the folder exceeds this size, the oldest local message copies are deleted from this computer, not from the mail server, and are not downloaded again."] =
            "0 表示不限制。超过上限时会删除本机最早的本地邮件副本；不会删除邮件服务器上的邮件，也不会再次下载这些邮件。";
        m["The storage folder cannot be used. {0}"] = "无法使用该存放文件夹。{0}";
        m["The size limit must be 0 (no limit) or a whole number of megabytes."] =
            "大小上限必须为 0（不限制）或整数 MB。";
        m["The mail storage folder cannot be inside the folder already in use."] =
            "新的邮件存放文件夹不能位于当前正在使用的文件夹内。";

        // Server mail is never deleted; the settings page says so prominently.
        m["Server mail is never deleted"] = "不会删除服务器上的邮件";
        m["BkCad never deletes messages on the mail server. Moving a message to Trash only moves it into the server's Trash folder; to remove mail for good, empty Trash in your mail provider's own app or web page."] =
            "BkCad 绝不删除邮件服务器上的邮件。把邮件移到“垃圾箱”只是将它移入服务器上的垃圾箱文件夹；如确实需要彻底清除邮件，请在邮箱服务商自带的客户端或网页中清空垃圾箱。";
        m["BkCad never deletes messages from the mail server. Move the message to Trash instead."] =
            "BkCad 不会删除邮件服务器上的邮件，请将邮件移到垃圾箱。";
        m["The folder cannot be created."] = "无法创建该文件夹。";

        // Mail preferences.
        m["Density"] = "密度";
        m["Compact"] = "紧凑";
        m["Compact rows fit more messages on screen."] = "紧凑列表每屏可以显示更多邮件。";
        m["Show unread count on the tray icon"] = "在托盘图标上显示未读邮件数量";
        m["When the Inbox has unread messages, show the count as an orange badge on the BkCad tray icon."] =
            "收件箱有未读邮件时，在 BkCad 托盘图标上以橙色数字标显示未读数量。";
        m["Priority reminders"] = "重点提醒";
        m["I am the first recipient"] = "我是第一收件人";
        m["I am the second recipient"] = "我是第二收件人";
        m["I am the third or later recipient"] = "我是第三及以后收件人";
        m["Checks your address position in the To order; Cc addresses are not counted."] =
            "按收件人顺序判断当前邮箱地址的位置，不计算抄送地址，所有抄送地址均不计算。";
        m["Subject keywords"] = "标题关键词";
        m["Separate multiple keywords with commas. Matches the message subject."] =
            "可填写多个关键词，用逗号分隔，匹配邮件标题。";
        m["Body keywords"] = "正文关键词";
        m["Separate multiple keywords with commas. Matches the message body."] =
            "可填写多个关键词，用逗号分隔，匹配邮件正文。";
        m["Sender address keywords"] = "发件人地址关键词";
        m["Separate multiple addresses or keywords with commas. Matches the sender address."] =
            "可填写多个地址或关键词，用逗号分隔，匹配发件人地址。";
        m["Recipient address keywords"] = "收件人地址关键词";
        m["Separate multiple addresses or keywords with commas. Matches the To and Cc addresses."] =
            "可填写多个地址或关键词，用逗号分隔，匹配收件人和抄送地址。";
        m["Messages that match any rule appear in the reminder banner above the mailbox until they are handled. Click a title to open the message."] =
            "符合任一条件的邮件会显示在邮箱顶部的提醒横幅中并滚动标题；点击标题可打开邮件，直到该邮件被视作已处理。";
        m["These rules only apply to messages in Inbox and the 规则收件箱 folder (including its subfolders)."] =
            "此规则只对收件箱和规则收件箱（含子文件夹）中的邮件生效。";
        m["End reminder"] = "终止提醒";
        m["Must reply to end the reminder"] = "必须回复才终止提醒";
        m["Delayed reading"] = "延迟阅读";
        m["Deleted"] = "已删除";
        m["Reading time (seconds)"] = "阅读时间（秒）";
        m["Check one or more handling methods. The reminder ends as soon as any checked method is met; unselected methods do not count."] =
            "可复选一种或多种处理方式：满足任一所勾选的方式即终止提醒，未勾选的方式不参与判断。";
        m["Select at least one way to handle a reminder: reply, delayed reading or deleted."] =
            "请至少选择一种提醒处理方式：回复、延迟阅读或已删除。";
        m["When delayed reading is selected, a reminder ends after the message body has been open for this long. Default: 10 seconds."] =
            "选择“延迟阅读”后，在邮件正文界面阅读超过此秒数即视为已处理，提醒随之消失。默认 10 秒。";
        m["Reminder period"] = "提醒时间范围";
        m["Only remind messages from the last month"] = "只提醒一个月之内的邮件";
        m["Only remind messages from the last week"] = "只提醒一周之内的邮件";
        m["Only remind messages from the last 3 days"] = "只提醒三天之内的邮件";
        m["The reading time must be between {0} and {1} whole seconds."] =
            "阅读时间必须是 {0} 到 {1} 之间的整数秒。";
        m["Writing"] = "撰写";
        m["Undo send"] = "撤销发送";
        m["No undo send"] = "不提供撤销发送";
        m["Undo send for {0} seconds"] = "发送后撤销时限 {0} 秒";
        m["Signature"] = "签名";
        m["Added at the end of every new message, and above the quoted text in a reply. Leave it empty to sign nothing."] =
            "添加在每封新邮件的末尾，回复时位于引用内容之前。留空则不添加签名。";
        m["Could not save the mail settings: {0}"] = "无法保存邮件设置：{0}";
        m["Added at the end of every new message, and above the quoted text in a reply. The style and logo below apply to it; leave text and logo empty to sign nothing."] =
            "添加在每封新邮件的末尾，回复时位于引用内容之前。下方的样式和 Logo 会应用到签名；文字和 Logo 都留空则不添加签名。";
        m["Signature font"] = "签名字体";
        m["Signature size"] = "签名字号";
        m["Signature colour"] = "签名颜色";
        m["Signature bold"] = "签名加粗";
        m["Signature logo"] = "签名 Logo";
        m["Shown below the signature text. PNG, JPEG or GIF up to 256 KB."] =
            "显示在签名文字下方。支持 PNG、JPEG 或 GIF，最大 256 KB。";
        m["Choose logo..."] = "选择 Logo...";
        m["Choose a signature logo"] = "选择签名 Logo";
        m["Remove logo"] = "移除 Logo";
        m["No logo"] = "无 Logo";
        m["The logo image could not be read. {0}"] = "无法读取 Logo 图片。{0}";
        m["The logo file is empty."] = "Logo 文件为空。";
        m["The logo image is too large. Choose an image up to 256 KB."] = "Logo 图片过大，请选择不超过 256 KB 的图片。";
        m["The logo must be a PNG, JPEG or GIF image."] = "Logo 必须是 PNG、JPEG 或 GIF 图片。";
        m["Sans serif"] = "无衬线";
        m["Serif"] = "衬线";
        m["Fixed width"] = "等宽";
        m["Wide"] = "宽";
        m["Narrow"] = "窄";
        m["Microsoft YaHei"] = "微软雅黑";
        m["SimSun"] = "宋体";
        m["SimHei"] = "黑体";
        m["KaiTi"] = "楷体";
        m["FangSong"] = "仿宋";
        m["DengXian"] = "等线";
        m["Calibri"] = "Calibri";
        m["Grey"] = "灰色";
        m["Orange"] = "橙色";
        m["Purple"] = "紫色";

        // Attachment download folder.
        m["Attachments"] = "附件";
        m["Attachment download folder"] = "附件下载文件夹";
        m["Downloaded attachments are saved to this folder first. Leave it empty to use the system Downloads folder."] =
            "下载的附件会优先保存到此文件夹。留空则使用系统默认的“下载”文件夹。";
        m["Choose the folder for downloaded attachments"] = "选择附件下载文件夹";
        m["The attachment download folder cannot be used. {0}"] = "无法使用附件下载文件夹。{0}";

        // Saving attachments with the system save dialog.
        m["Save attachment"] = "保存附件";
        m["Save image"] = "保存图片";
        m["Save message"] = "保存邮件";
        m["The message is no longer available."] = "邮件已不可用。";
        m["The attachment is no longer available."] = "附件已不可用。";
        m["Only web links can be saved."] = "只能保存网页链接。";
        m["The image could not be downloaded."] = "无法下载图片。";
        m["The image is too large to save."] = "图片太大，无法保存。";
        m["Choose the folder to save all attachments"] = "选择保存全部附件的文件夹";
        m["The save folder is no longer available."] = "保存文件夹已失效，请重新选择。";
        m["Could not write the file: {0}"] = "无法写入文件：{0}";
        m["Could not use the folder: {0}"] = "无法使用文件夹：{0}";

        // Connection and request errors.
        m["The mail server did not accept the user name or password."] = "邮件服务器未接受用户名或密码。";
        m["The incoming (IMAP) server did not accept the user name or password."] = "收件服务器 (IMAP) 未接受用户名或密码。";
        m["The outgoing (SMTP) server did not accept the user name or password."] = "发件服务器 (SMTP) 未接受用户名或密码。";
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
        m["The clipboard item is no longer available."] = "剪贴板中的内容已失效，请重新复制。";
        m["The file is no longer available."] = "文件已不可用。";
        m["The file could not be read."] = "无法读取该文件。";
        m["The folder kept changing while it was being synchronized."] = "文件夹在同步期间不断发生变化。";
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
