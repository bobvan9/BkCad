// Simplified Chinese display texts. Keys are the reference's English strings
// exactly as the ported code emits them; values replace them at paint/log
// time when the UI language is Chinese (see Loc).

namespace BkCad.Editor;

public static partial class TranslationsZh
{
    public static readonly Dictionary<string, string> Map = Build();

    private static Dictionary<string, string> Build()
    {
        var m = new Dictionary<string, string>(StringComparer.Ordinal);
        AddRibbon(m);
        AddChrome(m);
        AddDialogs(m);
        AddEditor(m);
        AddApp(m);
        AddHelp(m);
        AddPaint(m);
        AddMail(m);
        AddRoam(m);
        AddPdfMenus(m);
        AddRemote(m);
        return m;
    }

    // Ribbon labels, command labels, tab and panel titles.
    private static void AddRibbon(Dictionary<string, string> m)
    {
        // RibbonDef literal labels.
        m["2-Point"] = "两点";
        m["3-Point"] = "三点";
        m["Aligned"] = "对齐";
        m["Angular"] = "角度";
        m["Annotate"] = "注释";
        m["Annotation"] = "注释";
        m["Area"] = "面积";
        m["Array"] = "阵列";
        m["Axis, End"] = "轴、端点";
        m["Baseline"] = "基线";
        m["Block"] = "块";
        m["Block Library"] = "块库";
        m["Blocks"] = "块";
        m["Bring to front"] = "前置";
        m["Center"] = "圆心";
        m["Center, Diameter"] = "圆心、直径";
        m["Center, Radius"] = "圆心、半径";
        m["Center, Start, End"] = "圆心、起点、端点";
        m["Chamfer"] = "倒角";
        m["Clean Screen"] = "全屏显示";
        m["Cleanup"] = "清理";
        m["Clipboard"] = "剪贴板";
        m["Command Line"] = "命令行";
        m["Continue"] = "继续";
        m["Coordinate Icon"] = "坐标图标";
        m["Create"] = "新建";
        m["Create Block"] = "创建块";
        m["Diameter"] = "直径";
        m["Dim Styles"] = "标注样式";
        m["Dimension"] = "标注";
        m["Dimension Styles"] = "标注样式";
        m["Dimensions"] = "标注";
        m["Display"] = "显示";
        m["Distance"] = "距离";
        m["Drafting"] = "草图设置";
        m["Draw"] = "绘图";
        m["Drawing Setup"] = "图形设置";
        m["Elliptical arc"] = "椭圆弧";
        m["Export"] = "输出";
        m["Extend"] = "延伸";
        m["Extents"] = "范围";
        m["Fillet"] = "圆角";
        m["Grid"] = "栅格";
        m["Home"] = "常用";
        m["Import"] = "输入";
        m["Insert"] = "插入";
        m["Interface"] = "界面";
        m["Layer Properties"] = "图层特性";
        m["Layers"] = "图层";
        m["Leader"] = "引线";
        m["Leaders"] = "引线";
        m["Library"] = "库";
        m["Linear"] = "线性";
        m["Linetypes"] = "线型";
        m["Lineweight"] = "线宽";
        m["List"] = "列表";
        m["Make Current"] = "置为当前";
        m["Manage"] = "管理";
        m["Match Layer"] = "匹配图层";
        m["Match Properties"] = "特性匹配";
        m["Measure"] = "测量";
        m["Modify"] = "修改";
        m["Multiline Text"] = "多行文字";
        m["Multiline text"] = "多行文字";
        m["Navigate"] = "导航";
        m["Ordinate"] = "坐标";
        m["Output"] = "输出";
        m["Palettes"] = "选项板";
        m["Paste"] = "粘贴";
        m["Plot"] = "打印";
        m["Point coordinates"] = "点坐标";
        m["Polar array"] = "环形阵列";
        m["Polygon"] = "多边形";
        m["Previous"] = "上一个";
        m["Properties"] = "特性";
        m["Purge"] = "清理";
        m["Radius"] = "半径";
        m["Rectangle"] = "矩形";
        m["Rectangular array"] = "矩形阵列";
        m["Regenerate"] = "重生成";
        m["Send to back"] = "后置";
        m["Settings"] = "设置";
        m["Shortcuts"] = "快捷键";
        m["Single Line"] = "单行";
        m["Single line text"] = "单行文字";
        m["Start, Center, End"] = "起点、圆心、端点";
        m["Start, End, Radius"] = "起点、端点、半径";
        m["Styles"] = "样式";
        m["Tan, Tan, Radius"] = "相切、相切、半径";
        m["Text"] = "文字";
        m["Text Styles"] = "文字样式";
        m["Trim"] = "修剪";
        m["Units"] = "单位";
        m["Utilities"] = "实用工具";
        m["View"] = "视图";
        m["Window"] = "窗口";
        m["Zoom In"] = "放大";
        m["Zoom Out"] = "缩小";

        // Command definition labels (suggestions, palettes, ribbon defaults).
        m["Align"] = "对齐";
        m["Aligned dimension"] = "对齐标注";
        m["Angular dimension"] = "角度标注";
        m["Arc"] = "圆弧";
        m["Baseline dimension"] = "基线标注";
        m["Continued dimension"] = "连续标注";
        m["Break"] = "打断";
        m["Break at point"] = "打断于点";
        m["Circle"] = "圆";
        m["Construction line"] = "构造线";
        m["Continue dimension"] = "连续标注";
        m["Copy"] = "复制";
        m["Copy to clipboard"] = "复制到剪贴板";
        m["Copy with base point"] = "带基点复制";
        m["Create block"] = "创建块";
        m["Cut"] = "剪切";
        m["Diameter dimension"] = "直径标注";
        m["Donut"] = "圆环";
        m["Draw order"] = "绘图次序";
        m["Ellipse"] = "椭圆";
        m["Erase"] = "删除";
        m["Explode"] = "分解";
        m["Freeze layer"] = "冻结图层";
        m["Hatch"] = "图案填充";
        m["Insert block"] = "插入块";
        m["Isolate layers"] = "隔离图层";
        m["Join"] = "合并";
        m["Lengthen"] = "拉长";
        m["Line"] = "直线";
        m["Linear dimension"] = "线性标注";
        m["Lock layer"] = "锁定图层";
        m["Make object layer current"] = "将对象的图层置为当前";
        m["Match layer"] = "匹配图层";
        m["Match properties"] = "特性匹配";
        m["Measure area"] = "测量面积";
        m["Measure distance"] = "测量距离";
        m["Mirror"] = "镜像";
        m["Move"] = "移动";
        m["Offset"] = "偏移";
        m["Ordinate dimension"] = "坐标标注";
        m["Pan"] = "平移";
        m["Point"] = "点";
        m["Polyline"] = "多段线";
        m["Radius dimension"] = "半径标注";
        m["Ray"] = "射线";
        m["Redo"] = "重做";
        m["Revision cloud"] = "修订云线";
        m["Rotate"] = "旋转";
        m["Scale"] = "缩放";
        m["Select all"] = "全选";
        m["Select similar"] = "选择类似对象";
        m["Spline"] = "样条曲线";
        m["Stretch"] = "拉伸";
        m["Thaw all layers"] = "解冻所有图层";
        m["Turn all layers on"] = "打开所有图层";
        m["Turn layer off"] = "关闭图层";
        m["Undo"] = "放弃";
        m["Unisolate layers"] = "取消图层隔离";
        m["Unlock layer"] = "解锁图层";
        m["Zoom"] = "缩放";
        m["Zoom extents"] = "范围缩放";

        // App command labels.
        m["New drawing"] = "新建图形";
        m["Open"] = "打开";
        m["Save"] = "保存";
        m["Save as"] = "另存为";
        m["Export DXF"] = "输出 DXF";
        m["Export DWG"] = "输出 DWG";
        m["Import DXF or DWG"] = "输入 DXF 或 DWG";
        m["Close drawing"] = "关闭图形";
        m["Layer properties"] = "图层特性";
        m["Layer properties..."] = "图层特性...";
        m["Drawing units"] = "图形单位";
        m["Drafting settings"] = "草图设置";
        m["Text styles"] = "文字样式";
        m["Dimension styles"] = "标注样式";
        m["Dimension style"] = "标注样式";
        m["Purge unused"] = "清理未使用项";
        m["Help"] = "帮助";
        m["Keyboard shortcuts"] = "键盘快捷键";
        m["Quick select"] = "快速选择";
        m["Blocks palette"] = "块选项板";
        m["Linetype scale"] = "线型比例";
        m["Grid display"] = "栅格显示";

        // Composed ribbon strings (templates for Loc.F).
        m["{0}: {1}"] = "{0}: {1}";
        m["Command: {0}{1}"] = "命令: {0}{1}";
        m["{0} theme"] = "{0} 主题";
        m["Expand the ribbon"] = "展开功能区";
        m["Minimize the ribbon"] = "最小化功能区";
        m["More colors..."] = "更多颜色...";
        m["Load linetypes..."] = "加载线型...";
        m["Manage text styles..."] = "管理文字样式...";
        m["Manage dimension styles..."] = "管理标注样式...";
        m["Other..."] = "其他...";
        m["Varies"] = "多种";
        m["Close Hatch"] = "关闭图案填充";
        m["Pick Points"] = "拾取点";
        m["Select"] = "选择";
        m["Undo Last"] = "放弃上一个";
        m["Boundaries"] = "边界";
        m["Close"] = "关闭";
    }

    // Title bar, status bar, doc bar, view navigation, dock and command line chrome.
    private static void AddChrome(Dictionary<string, string> m)
    {
        // Title bar / application menu.
        m["Application menu"] = "应用程序菜单";
        m["File"] = "文件";
        m["Edit"] = "编辑";
        m["Menu"] = "菜单";
        m["Edited"] = "已修改";
        m["Saved"] = "已保存";
        m["Search"] = "搜索";
        m["Switch to 2D"] = "切换到 2D";
        m["Options..."] = "选项...";
        m["Undo {0}"] = "放弃 {0}";
        m["Redo {0}"] = "重做 {0}";
        m["Close Others"] = "关闭其他窗口";
        m["More commands to the left"] = "更多命令（向左滚动）";
        m["More commands to the right"] = "更多命令（向右滚动）";
        m["Search commands"] = "搜索命令";
        m["Source code on GitHub"] = "GitHub 上的源代码";
        m["System"] = "系统";
        m["Dark"] = "深色";
        m["Light"] = "浅色";
        m["Theme: {0}"] = "主题: {0}";
        m["New"] = "新建";
        m["Open sample drawing"] = "打开示例图形";
        m["Open..."] = "打开...";
        m["Save as..."] = "另存为...";
        m["Import DXF or DWG..."] = "输入 DXF 或 DWG...";
        m["Export..."] = "输出...";
        m["Plot..."] = "打印...";
        m["Drawing units..."] = "图形单位...";
        m["Settings..."] = "设置...";
        m["Purge unused..."] = "清理未使用项...";
        m["Close all others"] = "关闭其他全部";
        m["Close all"] = "关闭所有";
        m["Workspace"] = "工作区";

        // Status bar.
        m["Click to switch between absolute, relative and off"] = "单击可在绝对、相对和关闭之间切换";
        m["Coordinates"] = "坐标";
        m["Coordinates off"] = "坐标关闭";
        m["Dynamic input"] = "动态输入";
        m["Model"] = "模型";
        m["Object snap"] = "对象捕捉";
        m["Object snap settings..."] = "对象捕捉设置...";
        m["Object snap tracking"] = "对象捕捉追踪";
        m["Ortho mode"] = "正交模式";
        m["Polar tracking"] = "极轴追踪";
        m["Selection preview"] = "选择预览";
        m["Show lineweights"] = "显示线宽";
        m["Snap settings..."] = "捕捉设置...";
        m["Snap to grid"] = "捕捉到栅格";
        m["Spacing {0:0.##}"] = "间距 {0:0.##}";
        m["Tracking settings..."] = "追踪设置...";
        m["Unitless"] = "无单位";
        m["{0} settings"] = "{0} 设置";

        // View navigation.
        m["Zoom in"] = "放大";
        m["Zoom out"] = "缩小";
        m["Zoom window"] = "窗口缩放";

        // Dock and document tabs.
        m["Close palette"] = "关闭选项板";
        m["Close {0}"] = "关闭 {0}";

        // Workspace window tabs.
        m["PDF windows"] = "PDF 窗口";
        m["Picture windows"] = "图片窗口";
        m["Open in new window"] = "在新窗口中打开";

        // Command line and palette.
        m["Command history"] = "命令历史记录";
        m["No recent commands"] = "没有最近的命令";
        m["Recent commands"] = "最近的命令";
        m["Type a command"] = "键入命令";
    }
}
