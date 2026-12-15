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
        m["Unsaved drawings cannot be kept for recovery. Close anyway?"] =
            "未保存的图形无法保留用于恢复。仍要关闭吗？";
        m["{0} drawings"] = "{0} 个图形";
        m["{0} could not be recovered because the copy kept on this computer is damaged."] =
            "{0} 无法恢复，因为本机保留的副本已损坏。";
        m["Opened {0} ({1:N0} objects)"] = "已打开 {0} ({1:N0} 个对象)";
        m["Saved {0}"] = "已保存 {0}";
        m["Exported {0}"] = "已输出 {0}";
        m["Could not open the file. {0}"] = "无法打开文件。{0}";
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
        m["Choose a workspace"] = "选择工作模式";
        m["2D Drawing"] = "2D 绘图";
        m["3D Viewer"] = "3D 查看";
        m["Create a new drawing or open an existing 2D drawing."] = "新建图形或打开已有的二维图纸。";
        m["Open a 3D part or model file."] = "打开三维零件或模型文件。";
        m["Open File"] = "打开文件";
        m["Open 3D file"] = "打开 3D 文件";
        m["Lineweight display"] = "线宽显示";
        m["Sample drawing"] = "示例图形";
        m["Sample plate"] = "示例图纸";
        m["First corner of plot window"] = "打印窗口的第一个角点";
        m["Height in drawing units"] = "高度 (图形单位)";
        m["Edit text"] = "编辑文字";
        m["Recovery storage is not available"] = "恢复存储不可用";

        // Special property values (shown like AutoCAD's 随层/随块).
        m["ByLayer"] = "随层";
        m["ByBlock"] = "随块";
    }
}
