// Simplified Chinese for the application dialogs (dialog titles, labels,
// options, hints and messages).

namespace BkCad.Editor;

public static partial class TranslationsZh
{
    private static void AddDialogs(Dictionary<string, string> m)
    {
        // Shared.
        m["Cancel"] = "取消";
        m["OK"] = "确定";
        m["Delete"] = "删除";
        m["New"] = "新建";
        m["Current"] = "当前";
        m["Set current"] = "置为当前";
        m["None"] = "无";
        m["Type"] = "类型";
        m["Value"] = "值";
        m["Style"] = "样式";
        m["Standard"] = "Standard";

        // Drawing units.
        m["Angle"] = "角度";
        m["Architectural"] = "建筑";
        m["Centimeters"] = "厘米";
        m["Decimal"] = "小数";
        m["Decimal degrees"] = "十进制度数";
        m["Degrees, minutes, seconds"] = "度、分、秒";
        m["Engineering"] = "工程";
        m["Feet"] = "英尺";
        m["Fractional"] = "分数";
        m["Gradians"] = "百分度";
        m["Inches"] = "英寸";
        m["Insertion scale (units of this drawing)"] = "插入比例(此图形的单位)";
        m["Length"] = "长度";
        m["Meters"] = "米";
        m["Millimeters"] = "毫米";
        m["Precision"] = "精度";
        m["Radians"] = "弧度";
        m["Sample: "] = "样例: ";
        m["   Angle: "] = "   角度: ";
        m["Scientific"] = "科学";
        m["Used when plotting to scale and when other drawings are inserted."] =
            "按比例打印以及插入其他图形时使用。";

        // Drafting settings.
        m["Clear all"] = "全部清除";
        m["Dynamic input (F12)"] = "动态输入 (F12)";
        m["Grid on (F7)"] = "栅格开 (F7)";
        m["Increment angle (degrees)"] = "增量角度(度)";
        m["Object snap on (F3)"] = "对象捕捉开 (F3)";
        m["Object snap tracking on (F11)"] = "对象捕捉追踪开 (F11)";
        m["Ortho mode (F8)"] = "正交模式 (F8)";
        m["Pickbox size (px)"] = "拾取框大小(像素)";
        m["Polar tracking on (F10)"] = "极轴追踪开 (F10)";
        m["Snap"] = "捕捉";
        m["Snap and grid"] = "捕捉和栅格";
        m["Snap aperture (px)"] = "捕捉靶框(像素)";
        m["Snap on (F9)"] = "捕捉开 (F9)";
        m["Spacing"] = "间距";

        // Settings.
        m["Grip size (px)"] = "夹点大小(像素)";
        m["Highlight objects under the cursor"] = "亮显光标下的对象";
        m["Interaction"] = "交互";
        m["Language"] = "语言";
        m["Takes effect immediately."] = "切换后立即生效。";
        m["Takes effect when you click OK."] = "单击“确定”后生效。";
        m["Show the command line"] = "显示命令行";
        m["Show the coordinate system icon"] = "显示坐标系图标";
        m["System follows the device setting."] = "系统跟随设备设置。";
        m["Theme"] = "主题";
        m["Two-finger scroll pans (pinch or Ctrl+scroll zooms)"] = "双指滚动平移(捏合或 Ctrl+滚动缩放)";
        m["Shortcut"] = "快捷键";
        m["Click the box and press a new key combination."] = "点击输入框后按下新的快捷键组合。";
        m["Press a shortcut..."] = "请按下快捷键…";
        m["Reset"] = "恢复默认";
        m["Include Ctrl, Alt or Win."] = "需同时按下 Ctrl、Alt 或 Win。";
        m["This shortcut is already in use by another application."] = "该快捷键已被其他程序占用。";
        m["This shortcut is already in use by another application. Choose a different one."] =
            "该快捷键已被其他程序占用，请换一个组合。";
        m["This shortcut is already in use by {0}. Choose a different one."] =
            "该快捷键已被 {0} 占用，请换一个组合。";
        m["Shortcut conflict"] = "快捷键冲突";
        m["The shortcut {0} is already in use by another application."] = "快捷键 {0} 已被其他程序占用。";
        m["Click Detect, then press {0} once. Windows does not report which program owns a shortcut, so BkCad identifies the program from the window that responds."] =
            "点击“检测”，然后按一次 {0}。Windows 不提供快捷键占用程序的查询接口，BkCad 会根据响应快捷键的窗口来识别程序。";
        m["Detect"] = "检测";
        m["Detect again"] = "重新检测";
        m["Detecting..."] = "正在检测…";
        m["Dismiss"] = "关闭";
        m["Press {0} once to identify the program using it."] = "请按一次 {0}，以识别占用它的程序。";
        m["Waiting for {0}... Press it once now."] = "正在等待 {0}… 请现在按一次。";
        m["Detected: {0} is using {1}."] = "已识别：{0} 正在使用 {1}。";
        m["No visible window responded to {0}. The program using it may be running in the background; check the notification area or running apps, or choose another shortcut."] =
            "没有检测到可见窗口响应 {0}。占用它的程序可能在后台运行，请检查通知区域或正在运行的程序，或换一个快捷键。";
        m["Detection canceled."] = "已取消检测。";
        m["Unknown application"] = "未知程序";
        m["Translation defaults"] = "翻译默认设置";
        m["Default target language"] = "默认翻译语言";
        m["Auto translates Chinese into English and other languages into Chinese."] = "自动：中文译为英文，其他语言译为中文。";
        m["Default engine"] = "默认引擎";
        m["Engines are assigned to your account by the server. Only the engines enabled for this account are listed."] =
            "引擎由服务端按账号分配，此处只列出本账号已开启的翻译引擎。";
        m["Minimum font size (pt)"] = "最小字号 (pt)";
        m["Overlay text grows to fill the selected area and shrinks to this size before scrolling."] =
            "选区译文会放大到铺满选区，缩至此字号后仍放不下才出现滚动条。";
        m["Global shortcuts"] = "全局快捷键";
        m["Screenshot shortcut"] = "截图快捷键";
        m["Capture an area, copy it to the clipboard and open it for editing in PIC. Click the box and press a new key combination."] =
            "框选屏幕区域，复制到剪贴板并在 PIC 中打开编辑。点击输入框后按下新的快捷键组合。";
        m["Screenshot translate shortcut"] = "截图翻译快捷键";
        m["Translation window shortcut"] = "翻译窗口快捷键";
        m["Both shortcuts need Ctrl, Alt or Win and are reserved for translation while the feature is on."] =
            "两个快捷键都需包含 Ctrl、Alt 或 Win，启用翻译期间归翻译专用。";
        m["The two shortcuts must be different."] = "两个快捷键不能相同。";
        m["The shortcuts must be different."] = "快捷键不能重复。";
        m["A shortcut needs Ctrl, Alt or Win plus another key."] = "快捷键需包含 Ctrl、Alt 或 Win 加另一个按键。";
        m["Startup"] = "启动";
        m["Start with Windows"] = "随系统自动启动";
        m["Launch BkCad automatically when you sign in to Windows."] = "登录 Windows 后自动启动 BkCad。";
        m["Could not change the Windows startup setting."] = "无法修改 Windows 启动项设置。";
        m["Run translation as a background service"] = "翻译功能以服务在后台运行";
        m["Keep translation shortcuts working in the background after BkCad exits."] = "BkCad 退出后，翻译快捷键仍在后台可用。";
        m["Could not change the background translation service setting."] = "无法修改后台翻译服务设置。";
        m["Startup window"] = "启动窗口";
        m["Startup mode"] = "启动方式";
        m["Screen resolution: {0} × {1}"] = "本机分辨率：{0} × {1}";
        m["By screen percentage"] = "按屏幕百分比";
        m["Maximized"] = "最大化";
        m["Minimized to the tray"] = "最小化到托盘";
        m["Percentage (%)"] = "百分比 (%)";
        m["Startup size: {0} × {1}"] = "启动窗口大小：{0} × {1}";
        m["Starts maximized."] = "以最大化启动。";
        m["Starts minimized to the tray."] = "以最小化到托盘启动。";
        m["Apply now (adjust the current window)"] = "马上启用（调整现有窗口）";
        m["On next app launch (keep the current window unchanged)"] = "下次软件启动时启用（现有窗口不变）";
        m["When to apply"] = "生效时机";
        m["Used when BkCad opens its main window. Minimized to the tray applies only when no file is opened; files opened from Explorer or the command line still open a window. The BK2D editor follows the same percentage. If the percentage is smaller than the minimum window size, the window opens at the minimum size instead."] =
            "打开 BkCad 主窗口时使用。仅“最小化到托盘”在未打开文件时生效；从资源管理器或命令行打开文件时仍会打开窗口。BK2D 编辑器也遵循相同的百分比；若百分比换算后的窗口小于最小尺寸，则按最小尺寸打开。";
        m["Enter a width and height percentage between 10 and 100."] = "请输入 10 到 100 之间的宽度和高度百分比。";
        m["Could not save the startup window setting."] = "无法保存启动窗口设置。";
        m["Language, startup and cloud configuration."] = "语言、启动与云端配置。";
        m["Logs"] = "日志";
        m["Open app log folder"] = "打开应用日志文件夹";
        m["Open service log folder"] = "打开服务日志文件夹";
        m["Could not open the log folder."] = "无法打开日志文件夹。";
        m["App logs (app.log and crash reports) are kept in your user folder. Service logs share one logs folder that standard users can open read-only without administrator approval."] =
            "应用日志（app.log 与崩溃报告）保存在当前用户目录；服务日志统一保存在共享 logs 文件夹，普通用户无需管理员权限即可只读打开。";
        m["Modules, tray menu and tray click behavior."] = "模块、托盘菜单与托盘单击/双击行为。";
        m["Choose how the application window looks."] = "选择应用窗口的外观。";
        m["Screen translation defaults and global shortcuts."] = "截屏翻译的默认选项与全局快捷键。";
        m["Drawing editor interaction and display."] = "二维绘图编辑器的交互与显示。";
        m["Default units, image quality and zoom direction."] = "默认单位、图像质量与缩放方向。";
        m["PDF tabs and windows."] = "PDF 标签页与窗口。";
        m["PDF save folder, tabs and windows."] = "PDF 默认保存目录、标签页与窗口。";
        m["Save location"] = "保存位置";
        m["Default save folder"] = "默认保存目录";
        m["A PDF opened from this computer saves beside its original file. A PDF opened from an online address or not yet saved uses this folder. Defaults to the Desktop."] =
            "从本机打开的 PDF 默认保存到原文件所在目录；从在线地址打开或尚未保存的 PDF 使用此目录。默认为桌面。";
        m["Choose the default folder for saving PDFs"] = "选择 PDF 默认保存目录";
        m["The PDF save folder cannot be used. {0}"] = "无法使用 PDF 默认保存目录。{0}";
        m["Could not save the PDF save folder."] = "无法保存 PDF 默认保存目录设置。";
        m["Picture tabs, windows and screenshot shortcut."] = "图片标签页、窗口与截图快捷键。";
        m["Tabs"] = "标签页";
        m["Auto-close inactive tabs (minutes)"] = "自动关闭未激活标签页（分钟）";
        m["Tabs that have not been active for this many minutes close automatically to save memory. Set 0 to keep them open; tabs with unsaved changes are never closed automatically."] =
            "标签页超过此分钟数未被激活时会自动关闭以节约内存。设为 0 则不自动关闭；有未保存更改的标签页永远不会自动关闭。";
        m["Could not save the tab settings."] = "无法保存标签页设置。";
        m["Shortcuts in the same module must be different."] = "同一模块内的快捷键不能相同。";
        m["Could not save the shortcut settings."] = "无法保存快捷键设置。";
        m["Click the box and press a new key combination. Reset restores the default; shortcuts in one module must be different."] =
            "点击输入框后按下新的快捷键组合；点击“恢复默认”可还原。同一模块内的快捷键不能重复。";
        m["Mailbox accounts, local storage and writing preferences."] = "邮箱账号、本地存储与写信偏好。";

        // Options dialog pages.
        m["Modules"] = "模块";
        m["Turned-off modules are hidden from the workspace switch, the start page, the tray menu and file opening."] =
            "关闭的模块将从工作区切换、启动页、托盘菜单和打开文件中隐藏。";
        m["Tray menu"] = "托盘菜单";
        m["Turned-off tools are hidden from the tray menu; the start page keeps its buttons and still opens them."] =
            "关闭的工具不会显示在托盘菜单中；起始页仍保留这些按钮并可照常打开。";
        m["Single-click tray icon opens"] = "单击托盘图标打开";
        m["Choose what a single click opens: the most recent window, the main window, or a workspace."] =
            "选择单击时打开的内容：最近使用的窗口、主窗口或某个工作区。";
        m["Recent window"] = "最近使用的窗口";
        m["Main window"] = "主窗口";
        m["Double-click tray icon opens"] = "双击托盘图标打开";
        m["Choose what a double click opens: the main window or a workspace."] =
            "选择双击时打开的内容：主窗口或某个工作区。";
        m["The {0} module is turned off in Options > Modules."] = "已在「选项 > 模块」中关闭 {0} 模块。";
        m["Email"] = "邮箱";
        m["Drafting settings..."] = "草图设置...";
        m["Object snap, snap and grid, polar tracking and dynamic input."] =
            "对象捕捉、捕捉和栅格、极轴追踪与动态输入。";
        m["PDF settings are not available yet. They will be added here in future versions."] =
            "暂无 PDF 设置，后续版本会在此添加。";
        m["No mail settings are available."] = "暂无邮件设置。";

        // Text styles / dimension styles.
        m["\"{0}\" is used by {1} object{2} or style{3} and cannot be deleted."] =
            "“{0}”正被 {1} 个对象或样式使用，无法删除。";
        m["0 asks for the height each time text is placed."] = "0 表示每次放置文字时询问高度。";
        m["Above the line"] = "在线上方";
        m["Aligned with the line"] = "与线对齐";
        m["Architectural tick"] = "建筑标记";
        m["Arrow size"] = "箭头大小";
        m["Arrowheads"] = "箭头";
        m["Centered in the line"] = "在行中居中";
        m["Closed filled"] = "实心闭合";
        m["Dot"] = "点";
        m["Drafting (fixed width)"] = "草图(固定宽度)";
        m["Drafting (proportional)"] = "草图(比例)";
        m["Extend beyond dimension line"] = "超出标注线的距离";
        m["Extension line offset"] = "尺寸界线偏移";
        m["Font"] = "字体";
        m["From -85 to 85."] = "范围 -85 到 85。";
        m["Height"] = "高度";
        m["Horizontal"] = "水平";
        m["Keep trailing zeros"] = "保留尾随零";
        m["Oblique angle (degrees)"] = "倾斜角度(度)";
        m["Overall scale"] = "全局比例";
        m["Precision (decimal places)"] = "精度(小数位数)";
        m["Prefix"] = "前缀";
        m["Suffix"] = "后缀";
        m["Text alignment"] = "文字对齐";
        m["Text gap"] = "文字间隙";
        m["Text height"] = "文字高度";
        m["Text placement"] = "文字位置";
        m["Text style"] = "文字样式";
        m["The current and Standard styles cannot be deleted."] = "当前样式和 Standard 样式无法删除。";
        m["Width factor"] = "宽度因子";

        // Linetypes.
        m["Applies to the whole drawing; each object can scale its pattern too."] =
            "应用于整个图形；每个对象也可以缩放其图案。";
        m["Checked linetypes are available in this drawing."] = "勾选的线型在此图形中可用。";
        m["Global linetype scale"] = "全局线型比例";
        m["{0}   {1}"] = "{0}   {1}";

        // Quick select.
        m["Add to the current selection"] = "添加到当前选择集";
        m["All object types"] = "所有对象类型";
        m["Color"] = "颜色";
        m["Does not equal"] = "不等于";
        m["Equals"] = "等于";
        m["Layer"] = "图层";
        m["Linetype"] = "线型";
        m["Lineweight"] = "线宽";
        m["Object type"] = "对象类型";
        m["Operator"] = "运算符";
        m["Property"] = "特性";
        m["Select"] = "选择";
        m["The drawing has no objects to select."] = "图形中没有可选择的对象。";
        m["{0} object{1} selected"] = "{0} 个对象已选择";

        // Purge.
        m["Nothing to purge. Every layer, linetype, style and block is in use."] =
            "没有可清理的项。每个图层、线型、样式和块都在使用中。";
        m["Purge unused items"] = "清理未使用项";
        m["Purge {0} item{1}"] = "清理 {0} 项";
        m["Purged {0} unused item{1}."] = "已清理 {0} 个未使用项。";
        m["{0} ({1})"] = "{0} ({1})";

        // Export.
        m["AutoCAD drawing for other CAD programs"] = "供其他 CAD 程序使用的 AutoCAD 图形";
        m["Background"] = "背景";
        m["Black and white"] = "黑白";
        m["Current view"] = "当前视图";
        m["Drawing exchange file for other CAD programs"] = "供其他 CAD 程序使用的图形交换文件";
        m["Drawing extents"] = "图形范围";
        m["Format"] = "格式";
        m["PNG width (pixels)"] = "PNG 宽度(像素)";
        m["Plot lineweights"] = "打印线宽";
        m["Raster image"] = "光栅图像";
        m["Transparent"] = "透明";
        m["Vector document at a paper size"] = "按纸张尺寸的矢量文档";
        m["Vector image for the web and illustration tools"] = "用于 Web 和插图工具的矢量图像";
        m["White"] = "白色";

        // Plot.
        m["Black and white (monochrome)"] = "黑白(单色)";
        m["Center the plot"] = "居中打印";
        m["Display"] = "显示";
        m["Fit to paper"] = "布满图纸";
        m["Landscape"] = "横向";
        m["Margins (mm)"] = "页边距(毫米)";
        m["Orientation"] = "方向";
        m["Paper size"] = "图纸尺寸";
        m["Pick window"] = "拾取窗口";
        m["Plot area"] = "打印区域";
        m["Portrait"] = "纵向";
        m["Print..."] = "打印...";
        m["Save PDF"] = "保存 PDF";
        m["Save PNG"] = "保存 PNG";
        m["Scale {0}"] = "比例 {0}";
        m["mm ="] = "毫米 =";
        m["{0} ({1} x {2} mm)"] = "{0} ({1} x {2} 毫米)";

        // Prompt dialog.
        m["Enter a valid value."] = "请输入有效的值。";

        // ERP.
        m["Match the ERP system theme to the BkCad window."] = "让 ERP 系统的主题跟随 BkCad 窗口。";
        m["Theme sync"] = "主题同步";
        m["Follow the BkCad theme"] = "跟随 BkCad 主题";
        m["Light mode theme"] = "浅色模式主题";
        m["Dark mode theme"] = "深色模式主题";
        m["When BkCad switches between light and dark, the ERP workspace applies the matching ERP theme. By default light mode uses Minimal grey and dark mode uses Starry black; choose any ERP theme above to change that. Turn off the checkbox to keep the theme picked inside ERP."] =
            "BkCad 在浅色与深色之间切换时，ERP 工作区会应用对应的 ERP 主题。默认浅色使用简约灰、深色使用星空黑，可在上方选择其他 ERP 主题；取消勾选后则由 ERP 自身的主题设置决定。";
        m["Could not save the ERP theme settings."] = "无法保存 ERP 主题设置。";
        m["Classic white"] = "经典白";
        m["Sky blue"] = "天空蓝";
        m["Night blue"] = "暗夜蓝";
        m["Clear teal"] = "清波翠";
        m["Warm orange"] = "温暖橙";
        m["Minimal grey"] = "简约灰";
        m["Royal purple"] = "皇家紫";
        m["Deep indigo"] = "深靛蓝";
        m["Rose pink"] = "玫瑰粉";
        m["Wave cyan"] = "碧波青";
        m["Forest green"] = "森林绿";
        m["Night purple"] = "暗夜紫";
        m["Amber yellow"] = "琥珀黄";
        m["Starry black"] = "星空黑";
    }
}
