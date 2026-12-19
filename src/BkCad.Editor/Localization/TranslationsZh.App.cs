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
        m["The PDF has unsaved changes. Save before closing?"] = "PDF 有未保存的更改。是否保存？";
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
        m["Open Download Page"] = "打开下载页面";
        m["Updated to BkCad {0}"] = "已更新到 BkCad {0}";
        m["Previous version: {0}"] = "之前版本：{0}";
        m["Thanks for updating."] = "感谢更新。";
        m["This update includes improvements and fixes."] = "本次更新包含多项改进与修复。";
        m["BkCad is up to date"] = "已是最新版本";
        m["Could not check for updates"] = "检查更新失败";
        m["Check your network connection and try again."] = "请检查网络连接后重试。";
        m["The request timed out."] = "请求超时。";
        m["Update to {0}"] = "更新到 {0}";
        m["Downloading..."] = "正在下载…";
        m["Downloading... {0}%"] = "正在下载… {0}%";
        m["Installing..."] = "正在安装…";
        m["The update could not be downloaded. Check your network connection and try again."] =
            "更新下载失败，请检查网络连接后重试。";
        m["The installer could not be started."] = "无法启动安装程序。";

        // Special property values (shown like AutoCAD's 随层/随块).
        m["ByLayer"] = "随层";
        m["ByBlock"] = "随块";

        // Notification-area icon.
        m["Show main window"] = "显示主窗口";
        m["New window"] = "新建窗口";
        m["New window..."] = "新建窗口...";
        m["Screenshot"] = "截图";
        m["Screen translate"] = "截屏翻译";
        m["Enable screen translate"] = "启用截屏翻译";
        m["Online translation"] = "在线翻译";
        m["The screen translate shortcut {0} is already in use by another application. Change it in Options."] = "截屏翻译快捷键 {0} 已被其他程序占用，请在「选项」中更换。";
        m["Notepad"] = "记事本";
        m["Calculator"] = "计算器";
        m["Exit"] = "退出";

        // Screenshot translate.
        m["Drag to select an area to translate. Esc or right-click to cancel."] = "拖动框选要翻译的区域，按 Esc 或右键取消";
        m["Type Chinese or English..."] = "输入中文或英文…";
        m["Press Ctrl+Enter to translate."] = "按 Ctrl+Enter 翻译。";
        m["Translate"] = "翻译";
        m["Clear"] = "清空";
        m["Recognizing text..."] = "正在识别文字…";
        m["Translating..."] = "正在翻译…";
        m["Original"] = "原文";
        m["Translation"] = "译文";
        m["Copy original"] = "复制原文";
        m["Copy translation"] = "复制译文";
        m["Copied"] = "已复制";
        m["Retry"] = "重试";
        m["Abort"] = "中止";
        m["Ignore"] = "忽略";
        m["Bing Translate"] = "必应翻译";
        m["No text was recognized. Try selecting the text again."] = "未识别到文字，请重新框选。";
        m["Text recognition failed."] = "文字识别失败，请重试。";
        m["No Windows OCR language pack is installed."] = "未安装 Windows 文字识别语言包，请在系统设置中添加中文或英语语言。";
        m["Could not reach the translation service. Check the network connection."] = "无法连接翻译服务，请检查网络后重试。";
        m["Translation failed."] = "翻译失败，请稍后重试。";
        m["BkCad is still running in the notification area. Right-click the tray icon to exit."] =
            "BkCad 仍在后台运行。右键单击托盘图标可退出。";
    }
}
