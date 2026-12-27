// Simplified Chinese display texts for the app shell (MainForm): file dialogs,
// toasts, recovery messages, transactions and command-line status lines.

namespace BkCad.Editor;

public static partial class TranslationsZh
{
    private static void AddApp(Dictionary<string, string> m)
    {
        // File dialogs.
        m["Open drawing"] = "打开图形";
        m["Save drawing"] = "保存图形";
        m["Import DXF or DWG"] = "导入 DXF 或 DWG";
        m["Export DXF"] = "输出 DXF";
        m["Export DWG"] = "输出 DWG";
        m["Save plot as PDF"] = "将打印保存为 PDF";
        m["Save plot as PNG"] = "将打印保存为 PNG";
        m["Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg|BkCad drawing (*.cad)|*.cad|All files (*.*)|*.*"] =
            "图形 (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg|BkCad 图形 (*.cad)|*.cad|所有文件 (*.*)|*.*";
        m["DXF/DWG (*.dxf;*.dwg)|*.dxf;*.dwg|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg"] =
            "DXF/DWG (*.dxf;*.dwg)|*.dxf;*.dwg|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg";
        m["DWG (*.dwg)|*.dwg|DXF (*.dxf)|*.dxf|BkCad drawing (*.cad)|*.cad"] =
            "DWG (*.dwg)|*.dwg|DXF (*.dxf)|*.dxf|BkCad 图形 (*.cad)|*.cad";
        m["DXF (*.dxf)|*.dxf"] = "DXF (*.dxf)|*.dxf";
        m["DWG (*.dwg)|*.dwg"] = "DWG (*.dwg)|*.dwg";
        m["PDF document (*.pdf)|*.pdf"] = "PDF 文档 (*.pdf)|*.pdf";
        m["PNG image (*.png)|*.png"] = "PNG 图像 (*.png)|*.png";
        m["SVG image (*.svg)|*.svg"] = "SVG 图像 (*.svg)|*.svg";
        m["Export {0}"] = "输出 {0}";

        // Documents and recovery.
        m["Save changes to {0}?"] = "是否保存对 {0} 的更改？";
        m["Close BkCad"] = "关闭 BkCad";
        m["{0} drawings"] = "{0} 个图形";
        m["{0} could not be recovered because the copy kept on this computer is damaged."] =
            "{0} 无法恢复，因为本机保留的副本已损坏。";
        m["Opened {0} ({1:N0} objects)"] = "已打开 {0} ({1:N0} 个对象)";
        m["Skipped unsupported objects: {0}"] = "已跳过不支持的对象：{0}";
        m["Missing fonts"] = "字体缺失";
        m["Missing fonts: {0}"] = "缺少字体：{0}";
        m["The drawing references fonts that are missing or cannot be loaded. Text is displayed with the built-in or system substitute font instead, so the appearance may differ from the original."] =
            "图形引用了以下缺失或无法加载的字体。文字将使用内置字体或系统字体替代显示，字形可能与原图不同。";
        m["Saved {0}"] = "已保存 {0}";
        m["Exported {0}"] = "已输出 {0}";
        m["Could not open the file. {0}"] = "无法打开文件。{0}";
        m["Unsupported DWG version ({0}). Save the file as DXF or as a DWG from R14 (AC1014) or newer, then open it again."] =
            "不支持该 DWG 版本（{0}）。请用原绘图软件将文件另存为 DXF 或 R14 (AC1014) 及以上版本的 DWG，再重新打开。";
        m["Could not save the file. {0}"] = "无法保存文件。{0}";
        m["Could not export the file. {0}"] = "无法输出文件。{0}";
        m["Could not export the drawing. {0}"] = "无法输出图形。{0}";
        m["Could not plot the drawing. {0}"] = "无法打印图形。{0}";
        m["Open or create a drawing first."] = "请先打开或新建图形。";
        m["Choose a .dwg or .dxf file."] = "请选择 .dwg 或 .dxf 文件。";
        m["Drawings cannot be kept for recovery (storage is unavailable or full). Save your work to a file."] =
            "图形无法保留用于恢复(存储不可用或已满)。请将工作保存到文件。";
        m["The app is also open in another window. Drawings in this window are not kept for recovery, so save your work."] =
            "应用也在另一个窗口中打开。此窗口中的图形不会保留用于恢复，请保存您的工作。";
        m["The sample drawing"] = "示例图形";

        // Command line and status.
        m["Ready. Type a command, or pick a tool from the ribbon. Press F1 for help."] =
            "就绪。键入命令，或从功能区选择工具。按 F1 获取帮助。";
        m["Opened the sample drawing."] = "已打开示例图形。";
        m["{0}: this command is not available yet."] = "{0}: 此命令尚不可用。";
        m["{0}: this dialog is not available yet."] = "{0}: 此对话框尚不可用。";
        m["Exporting..."] = "正在输出...";
        m["Export complete"] = "输出完成";
        m["Preparing plot..."] = "正在准备打印...";
        m["Plot saved"] = "打印已保存";
        m["Sent to printer"] = "已发送到打印机";
        m["Sent to printer {0}"] = "已发送到打印机 {0}";
        m["No previous view."] = "没有上一视图。";
        m["Nothing to undo."] = "没有可放弃的操作。";
        m["Nothing to redo."] = "没有可重做的操作。";
        m["Clean screen on. Press Ctrl+0 to restore the interface."] =
            "全屏显示已开启。按 Ctrl+0 恢复界面。";
        m["Clean screen off"] = "全屏显示已关闭";
        m["Hatch Creation"] = "图案填充创建";

        // History and property transactions.
        m["Undo: {0}"] = "放弃: {0}";
        m["Redo: {0}"] = "重做: {0}";
        m["Change {0}"] = "更改{0}";
        m["Current {0}"] = "当前{0}";
        m["Change style"] = "更改样式";
        m["color"] = "颜色";
        m["linetype"] = "线型";
        m["lineweight"] = "线宽";
        m["layer"] = "图层";

        // Color picker, start screen and remaining shell labels.
        m["Select color"] = "选择颜色";
        m["Index colors"] = "索引颜色";
        m["No change"] = "无更改";
        m["No drawing open"] = "未打开图形";
        m["Get started"] = "开始使用";
        m["Minimize"] = "最小化";
        m["Opened files switch to the matching workspace automatically."] = "打开的各类文件会自动进入对应工作区。";
        m["New PDF"] = "新建 PDF";
        m["New DWG"] = "新建 DWG";
        m["Open File"] = "打开文件";
        m["Open 3D file"] = "打开 3D 文件";
        m["This file type is not supported by BkCad."] = "不支持打开该类型的文件。";
        m["Supported files (*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json)|*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json|PDF documents (*.pdf)|*.pdf|Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|3D parts and models (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|All files (*.*)|*.*"] =
            "支持的文件 (*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json)|*.pdf;*.dwg;*.dxf;*.cad;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl;*.bk3d;*.json|PDF 文档 (*.pdf)|*.pdf|图形 (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|3D 零件与模型 (*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl)|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|所有文件 (*.*)|*.*";

        // PDF workspace.
        m["Switch to PDF"] = "切换到 PDF";
        m["PDF Editor"] = "PDF 编辑";
        m["Open PDF"] = "打开 PDF";
        m["Close PDF"] = "关闭 PDF";
        m["Print"] = "打印";
        m["Save a copy"] = "保存副本";
        m["Select all text"] = "选择所有文本";
        m["Go to page"] = "转到页面";
        m["Find in PDF"] = "在 PDF 中查找";
        m["Previous view"] = "上一视图";
        m["Fit width"] = "适合宽度";
        m["Fit page"] = "适合页面";
        m["Full screen mode"] = "全屏模式";
        m["Read mode"] = "阅读模式";
        m["Dark page colors"] = "深色页面";
        m["Pages panel"] = "页面面板";
        m["Outline panel"] = "大纲面板";
        m["Comments panel"] = "批注面板";
        m["Document details"] = "文档详情";
        m["Compare files"] = "比较文件";
        m["Save file"] = "保存文件";
        m["Save Excel"] = "保存 Excel";
        m["Save dimension file"] = "保存尺寸文件";
        m["Open dimension file"] = "打开尺寸文件";
        m["Excel workbook (*.xlsx)|*.xlsx|All files (*.*)|*.*"] = "Excel 工作簿 (*.xlsx)|*.xlsx|所有文件 (*.*)|*.*";
        m["BkCad dimension file (*.bk2d)|*.bk2d|All files (*.*)|*.*"] =
            "BkCad 尺寸文件 (*.bk2d)|*.bk2d|所有文件 (*.*)|*.*";
        m["Open, annotate, fill and organize PDF files on this device."] = "在本机打开、批注、填写并整理 PDF 文件。";
        m["PDF documents (*.pdf)|*.pdf|Pictures (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|All files (*.*)|*.*"] =
            "PDF 文档 (*.pdf)|*.pdf|图片 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|所有文件 (*.*)|*.*";
        m["Pictures (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|All files (*.*)|*.*"] =
            "图片 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|所有文件 (*.*)|*.*";
        m["PDF (*.pdf)|*.pdf|All files (*.*)|*.*"] = "PDF 文档 (*.pdf)|*.pdf|所有文件 (*.*)|*.*";
        m["All files (*.*)|*.*"] = "所有文件 (*.*)|*.*";
        m["The PDF component is missing. Reinstall BkCad to restore it."] =
            "PDF 组件缺失，请重新安装 BkCad 以恢复。";
        m["The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use PDF files."] =
            "未安装 Microsoft Edge WebView2 运行时。请从 https://aka.ms/webview2 安装后使用 PDF 功能。";
        m["The PDF workspace could not start. {0}"] = "PDF 工作区无法启动。{0}";
        m["Confirm recognized dimensions"] = "确认识别到的尺寸";
        m["Recalculate tolerances"] = "重算公差";
        m["Recalculate tolerances for all dimensions using drawing defaults and the API settings"] =
            "按图纸默认公差和尺寸类型设置重新计算所有尺寸的公差";
        m["Auto numbering"] = "自动编号";
        m["Automatically renumber dimensions in drawing order when dimensions change; uncheck to keep numbers for manual editing"] =
            "尺寸变化时按图纸顺序自动重排编号；取消勾选后编号保持不变，可手工修改";
        m["The tolerance recalculation request is invalid."] = "重算公差请求无效。";
        m["Add number"] = "添加编号";
        m["Cancel adding"] = "取消添加";
        m["Unselect all"] = "取消全选";
        m["Dimension editor tools"] = "尺寸编辑器工具";
        m["Click a page to place a new number. Press Esc to cancel."] =
            "在图纸上单击以放置新编号。按 Esc 取消。";
        m["Click a page to place a new number; click again to cancel"] =
            "在图纸上单击以放置新编号；再次单击可取消。";
        m["The dimension window component is missing. Reinstall BkCad to restore it."] =
            "尺寸确认窗口组件缺失，请重新安装 BkCad 以恢复。";
        m["The dimension window could not start. {0}"] = "尺寸确认窗口无法启动。{0}";
        m["The dimension window could not be loaded."] = "尺寸确认窗口无法加载。";
        m["Too many dimension windows are being opened."] = "正在打开的尺寸确认窗口过多，请稍后再试。";
        m["Close dimension file"] = "关闭尺寸文件";
        m["Save changes to the dimension file before closing?"] = "尺寸文件有未保存的更改。关闭前是否保存？";
        m["The dimension file could not be read."] = "无法读取尺寸文件。";
        m["The PDF has unsaved changes. Save before closing?"] = "PDF 有未保存的更改。是否保存？";
        m["The PDF workspace is not available."] = "PDF 工作区不可用。";
        m["The PDF transfer is no longer active."] = "PDF 传输已失效。";
        m["The PDF transfer is not ready."] = "PDF 传输尚未就绪。";
        m["The PDF transfer is invalid."] = "PDF 传输无效。";
        m["The PDF transfer is already complete."] = "PDF 传输已完成。";
        m["The PDF transfer is incomplete."] = "PDF 传输不完整。";
        m["Another PDF transfer is already in progress."] = "另一个 PDF 传输正在进行。";
        m["The PDF is too large to move to a new window."] = "PDF 过大，无法移动到新窗口。";
        m["The PDF could not be moved to a new window."] = "无法将 PDF 移动到新窗口。";
        m["Could not open the PDF in a new window."] = "无法在新窗口中打开 PDF。";
        m["Could not open a new window."] = "无法打开新窗口。";
        m["Could not detach the window."] = "无法将窗口分离到新窗口。";
        m["No application window is available."] = "没有可用的应用窗口。";
        m["Untitled.pdf"] = "未命名.pdf";
        m["Unknown request."] = "未知请求。";
        m["The file has no folder."] = "该文件没有所在文件夹。";
        m["The save is no longer active."] = "保存操作已失效。";
        m["The file name is not valid."] = "文件名无效。";
        m["A file named {0} already exists in that folder."] = "该文件夹中已存在名为 {0} 的文件。";
        m["The notices file is missing."] = "第三方声明文件缺失。";
        m["Could not find the file {0}."] = "找不到文件 {0}。";
        m["The folder could not be found."] = "找不到指定的文件夹。";
        m["Access to the file was denied."] = "没有访问该文件的权限。";
        m["The file could not be read or written. It may be in use by another program."] =
            "文件读写失败，该文件可能正被其他程序占用。";
        m["Lineweight display"] = "线宽显示";
        m["Sample drawing"] = "示例图形";
        m["Sample plate"] = "示例图纸";
        m["First corner of plot window"] = "打印窗口的第一个角点";
        m["Height in drawing units"] = "高度 (图形单位)";
        m["Edit text"] = "编辑文字";
        m["Recovery storage is not available"] = "恢复存储不可用";

        // Version, About and update prompts.
        m["Version {0}"] = "版本 {0}";
        m["Check for updates..."] = "检查更新...";
        m["About BkCad"] = "关于 BkCad";
        m["BkCad is an open-source CAD workspace for 2D drafting, 3D part viewing and PDF editing."] =
            "BkCad 是一款开源 CAD 工作区，集 2D 绘图、3D 零件查看与 PDF 编辑于一体。";
        m["Software Update"] = "软件更新";
        m["What's New"] = "更新内容";
        m["BkCad {0} is available"] = "发现新版本 {0}";
        m["You have version {0}"] = "当前版本：{0}";
        m["Visit the release page for details."] = "请前往发布页面查看详细信息。";
        m["Skip This Version"] = "跳过此版本";
        m["Later"] = "稍后";
        m["Download"] = "前往下载";
        m["Update Now"] = "立即更新";
        m["Updated to BkCad {0}"] = "已更新到 BkCad {0}";
        m["Previous version: {0}"] = "之前版本：{0}";
        m["Thanks for updating."] = "感谢更新。";
        m["This update includes improvements and fixes."] = "本次更新包含多项改进与修复。";
        m["BkCad is up to date"] = "已是最新版本";
        m["Could not check for updates"] = "检查更新失败";
        m["The update could not be installed"] = "无法安装更新";
        m["Check your network connection and try again."] = "请检查网络连接后重试。";
        m["The request timed out."] = "请求超时。";
        m["Update to {0}"] = "更新到 {0}";
        m["Downloading..."] = "正在下载…";
        m["Downloading... {0}%"] = "正在下载… {0}%";
        m["Installing..."] = "正在安装…";
        m["A new version of BkCad has been released. BkCad will exit, reinstall the new version, and start again automatically after installation."] =
            "有新版本发布了。软件将退出并重新安装新版，安装完成后会自动重新启动。";
        m["Installing in {0} seconds..."] = "{0} 秒后将自动退出并安装新版…";
        m["The update could not be downloaded. Check your network connection and try again."] =
            "更新下载失败，请检查网络连接后重试。";
        m["The installer could not be started."] = "无法启动安装程序。";
        m["Save your changes before updating BkCad."] = "当前有未保存的文档，请先保存后再更新 BkCad。";
        m["An update is already in progress."] = "已有更新正在进行中，请稍候。";
        m["The elevation prompt was declined."] = "已取消管理员授权，无法启动安装程序。";

        // Special property values (shown like AutoCAD's 随层/随块).
        m["ByLayer"] = "随层";
        m["ByBlock"] = "随块";

        // Notification-area icon.
        m["Show main window"] = "显示主窗口";
        m["Close all tabs"] = "关闭所有标签";
        m["Open windows"] = "已打开的窗口";
        m["Workspaces"] = "工作区";
        m["New window"] = "新建窗口";
        m["New window..."] = "新建窗口...";
        m["Screenshot"] = "截图";
        m["Screen translate"] = "截屏翻译";
        m["Enable screen translate"] = "启用截屏翻译";
        m["Online translation"] = "在线翻译";
        m["Notepad"] = "记事本";
        m["Calculator"] = "计算器";
        m["Exit"] = "退出";

        // Screenshot translate.
        m["Screenshot translate"] = "截屏翻译";
        m["Drag to select an area to translate. Esc or right-click to cancel."] = "拖动鼠标框选要翻译的区域　Esc / 右键取消";
        m["Drag to select an area to capture. Esc or right-click to cancel."] = "拖动鼠标框选截图区域　Esc / 右键取消";
        m["Screenshot copied to clipboard."] = "截图已复制到剪贴板";
        m["Could not copy the screenshot to the clipboard: {0}"] = "无法将截图复制到剪贴板：{0}";
        m["Screen capture failed: {0}"] = "截屏失败：{0}";
        m["Type Chinese or English..."] = "输入中文或英文…";
        m["Press Ctrl+Enter to translate."] = "按 Ctrl+Enter 翻译。";
        m["Translate"] = "翻译";
        m["Clear"] = "清空";
        m["Translating..."] = "正在翻译…";
        m["Original"] = "原文";
        m["Translation"] = "译文";
        m["Copy original"] = "复制原文";
        m["Copy translation"] = "复制译文";
        m["Copied"] = "已复制";
        m["Engine"] = "引擎";
        m["All engines (compare)"] = "全部引擎（对照）";
        m["Compared all engines."] = "已对照全部引擎。";
        m["Failed"] = "失败";
        m["BkErp Translate"] = "BkErp 翻译服务";
        m["Doubao Translate"] = "豆包翻译";
        m["Bing Translate (free)"] = "必应网页翻译（免 Key）";
        m["Microsoft Translate (Azure)"] = "微软翻译（Azure）";
        m["Xfyun Translate (new)"] = "讯飞机器翻译（新）";
        m["Doubao (Volcano Ark)"] = "豆包（火山方舟）";
        m["This ERP account cannot use translation."] = "当前 ERP 账号没有翻译权限。";
        m["The translation service returned HTTP {0}."] = "翻译服务返回 HTTP {0}。";
        m["The translation service returned an unexpected response."] = "翻译服务返回的数据无法识别。";
        m["Recognize dimensions…"] = "尺寸识别…";
        m["This ERP account cannot use dimension recognition."] = "当前 ERP 账号无法使用尺寸识别。";
        m["The dimension recognition service returned HTTP {0}."] = "尺寸识别服务返回 HTTP {0}。";
        m["The dimension recognition service returned an unexpected response."] = "尺寸识别服务返回的数据无法识别。";
        m["Too many dimension recognition requests are open."] = "尺寸识别请求过多，请稍后再试。";
        m["The dimension recognition request is no longer active."] = "尺寸识别请求已失效。";
        m["The drawing image is too large (limit {0} MB)."] = "图纸图片过大（上限 {0} MB）。";
        m["The drawing image is empty."] = "图纸图片为空。";
        m["Dimension recognition timed out after {0} seconds. Please try again later."] = "尺寸识别超时（已等待 {0} 秒），请稍后重试。";
        m["The translation service timed out after {0} seconds."] = "翻译服务超时（已等待 {0} 秒）。";
        m["Dimension recognition was cancelled."] = "已取消尺寸识别。";
        m["Multi-engine translation"] = "多引擎翻译";
        m["Translate to"] = "翻译为";
        m["Engines"] = "引擎";
        m["Bing"] = "必应";
        m["Microsoft"] = "微软";
        m["Xfyun"] = "讯飞";
        m["Doubao"] = "豆包";
        m["Bing Translate"] = "必应网页翻译";
        m["Microsoft Translate"] = "微软翻译";
        m["Xfyun Translate"] = "讯飞机器翻译";
        m["Button"] = "按钮";
        m["Auto (Chinese → English, otherwise → Chinese)"] = "自动（中文→英文，其他→中文）";
        m["Chinese (Simplified)"] = "中文（简体）";
        m["English"] = "英语";
        m["Japanese"] = "日语";
        m["Korean"] = "韩语";
        m["French"] = "法语";
        m["German"] = "德语";
        m["Spanish"] = "西班牙语";
        m["Portuguese"] = "葡萄牙语";
        m["Russian"] = "俄语";
        m["Arabic"] = "阿拉伯语";
        m["Italian"] = "意大利语";
        m["Dutch"] = "荷兰语";
        m["Polish"] = "波兰语";
        m["Romanian"] = "罗马尼亚语";
        m["Swedish"] = "瑞典语";
        m["Danish"] = "丹麦语";
        m["Norwegian"] = "挪威语";
        m["Finnish"] = "芬兰语";
        m["Hungarian"] = "匈牙利语";
        m["Czech"] = "捷克语";
        m["Croatian"] = "克罗地亚语";
        m["Greek"] = "希腊语";
        m["Hebrew"] = "希伯来语";
        m["Turkish"] = "土耳其语";
        m["Ukrainian"] = "乌克兰语";
        m["Thai"] = "泰语";
        m["Vietnamese"] = "越南语";
        m["Indonesian"] = "印度尼西亚语";
        m["Malay"] = "马来语";
        m["Filipino"] = "菲律宾语";
        m["Hindi"] = "印地语";
        m["Chinese (Traditional)"] = "中文（繁体）";
        m["Ctrl + Enter to translate · Esc to close"] = "Ctrl + Enter 翻译 · Esc 关闭";
        m["Select engines above and click Translate to compare translations side by side"] =
            "勾选上方引擎并点击「翻译」，并排对照译文";
        m["Enter or paste text to translate..."] = "输入或粘贴要翻译的文字…";
        m["Translation appears here"] = "译文将显示在这里";
        m["{0} chars"] = "{0} 字符";
        m["Enter text to translate first"] = "请先输入要翻译的文字";
        m["Select at least one translation engine"] = "请至少勾选一个翻译引擎";
        m["Translating ({0} engines)…"] = "正在翻译（{0} 个引擎）…";
        m["Translated to {0}"] = "已译为{0}";
        m["Translation failed"] = "翻译失败";
        m["{0} engines failed"] = "{0} 个引擎翻译失败";
        m["Translation failed: {0}"] = "翻译失败：{0}";
        m["This translation engine is not available right now."] = "该翻译引擎当前不可用。";
        m["This account has not enabled the translation service. Contact your administrator to enable it in Translation service management."] =
            "该账号未开通翻译服务，请联系管理员在「翻译服务管理」中开通。";
        m["Could not verify the translation service. Check the network connection and try again."] =
            "无法确认翻译服务状态，请检查网络连接后重试。";
        m["This account has not enabled the dimension recognition service. Contact your administrator to enable it in Dimension recognition management."] =
            "该账号未开通尺寸识别服务，请联系管理员在「尺寸识别」中开通。";
        m["Could not verify dimension recognition access. Check the network connection and try again."] =
            "无法确认尺寸识别授权状态，请检查网络连接后重试。";
        m["No translation engine is assigned to this account. Contact your administrator."] =
            "该账号未分配可用的翻译引擎，请联系管理员。";
        m["No translation engine available"] = "无可用翻译引擎";
        m["Automatic (first enabled engine)"] = "自动（第一个已开启的引擎）";
        m["Loading engines..."] = "正在加载引擎…";
        m["Could not load the translation engines. Reopen the window to try again."] =
            "无法加载翻译引擎，请关闭窗口后重试。";
        m["Copy failed: the clipboard is being used by another program."] = "复制失败：剪贴板正被其他程序占用。";
        m["Recognizing text on this PC…"] = "正在本机识别文字…";
        m["Sent. Waiting for {0}…"] = "已发送，等待 {0} 响应…";
        m["{0} responded. Receiving translation (received {1} characters)…"] = "{0} 已响应，正在接收译文（已收到 {1} 字）…";
        m["{0} responded. Receiving translation…"] = "{0} 已响应，正在接收译文…";
        m["Local OCR failed: {0}"] = "本机 OCR 识别失败：{0}";
        m["No text was recognized. Select the text area again."] = "未识别到文字，请重新框选。";
        m["No text to translate was found. It may already be in the target language, or the text box is too small."] =
            "没有找到需要翻译的文字：可能已经是目标语言，或者选区太小。";

        // Message box buttons.
        m["Retry"] = "重试";
        m["Abort"] = "中止";
        m["Ignore"] = "忽略";
        m["No text was recognized. Try selecting the text again."] = "未识别到文字，请重新框选。";
        m["Could not reach the translation service. Check the network connection."] = "无法连接翻译服务，请检查网络后重试。";
        m["Translation failed."] = "翻译失败，请稍后重试。";
        m["BkCad is still running in the notification area. Right-click the tray icon to exit."] =
            "BkCad 仍在后台运行。右键单击托盘图标可退出。";
    }
}
