using BkCad.Editor;

namespace BkCad.App.Chrome;

/// <summary>Release notes embedded in the build, shown after an update.</summary>
internal static class ReleaseNotes
{
    public static string For(string version)
    {
        switch (version)
        {
            case "1.0.6.38":
                return Loc.IsZh ? Zh_1_0_6_38 : En_1_0_6_38;
            case "1.0.6.37":
                return Loc.IsZh ? Zh_1_0_6_37 : En_1_0_6_37;
            case "1.0.6.36":
                return Loc.IsZh ? Zh_1_0_6_36 : En_1_0_6_36;
            case "1.0.6.35":
                return Loc.IsZh ? Zh_1_0_6_35 : En_1_0_6_35;
            case "1.0.6.34":
                return Loc.IsZh ? Zh_1_0_6_34 : En_1_0_6_34;
            case "1.0.6.33":
                return Loc.IsZh ? Zh_1_0_6_33 : En_1_0_6_33;
            case "1.0.6.32":
                return Loc.IsZh ? Zh_1_0_6_32 : En_1_0_6_32;
            case "1.0.6.31":
                return Loc.IsZh ? Zh_1_0_6_31 : En_1_0_6_31;
            case "1.0.6.30":
                return Loc.IsZh ? Zh_1_0_6_30 : En_1_0_6_30;
            case "1.0.6.29":
                return Loc.IsZh ? Zh_1_0_6_29 : En_1_0_6_29;
            case "1.0.6.28":
                return Loc.IsZh ? Zh_1_0_6_28 : En_1_0_6_28;
            case "1.0.6.27":
                return Loc.IsZh ? Zh_1_0_6_27 : En_1_0_6_27;
            case "1.0.6.26":
                return Loc.IsZh ? Zh_1_0_6_26 : En_1_0_6_26;
            case "1.0.6.25":
                return Loc.IsZh ? Zh_1_0_6_25 : En_1_0_6_25;
            case "1.0.6.24":
                return Loc.IsZh ? Zh_1_0_6_24 : En_1_0_6_24;
            case "1.0.6.23":
                return Loc.IsZh ? Zh_1_0_6_23 : En_1_0_6_23;
            case "1.0.6.22":
                return Loc.IsZh ? Zh_1_0_6_22 : En_1_0_6_22;
            case "1.0.6.21":
                return Loc.IsZh ? Zh_1_0_6_21 : En_1_0_6_21;
            case "1.0.6.20":
                return Loc.IsZh ? Zh_1_0_6_20 : En_1_0_6_20;
            case "1.0.6.19":
                return Loc.IsZh ? Zh_1_0_6_19 : En_1_0_6_19;
            case "1.0.6.18":
                return Loc.IsZh ? Zh_1_0_6_18 : En_1_0_6_18;
            case "1.0.6.17":
                return Loc.IsZh ? Zh_1_0_6_17 : En_1_0_6_17;
            case "1.0.6.16":
                return Loc.IsZh ? Zh_1_0_6_16 : En_1_0_6_16;
            case "1.0.6.15":
                return Loc.IsZh ? Zh_1_0_6_15 : En_1_0_6_15;
            case "1.0.6.14":
                return Loc.IsZh ? Zh_1_0_6_14 : En_1_0_6_14;
            case "1.0.6.13":
                return Loc.IsZh ? Zh_1_0_6_13 : En_1_0_6_13;
            case "1.0.6.12":
                return Loc.IsZh ? Zh_1_0_6_12 : En_1_0_6_12;
            case "1.0.6.11":
                return Loc.IsZh ? Zh_1_0_6_11 : En_1_0_6_11;
            case "1.0.6.10":
                return Loc.IsZh ? Zh_1_0_6_10 : En_1_0_6_10;
            case "1.0.6.9":
                return Loc.IsZh ? Zh_1_0_6_9 : En_1_0_6_9;
            case "1.0.6.8":
                return Loc.IsZh ? Zh_1_0_6_8 : En_1_0_6_8;
            case "1.0.6.7":
                return Loc.IsZh ? Zh_1_0_6_7 : En_1_0_6_7;
            case "1.0.6.6":
                return Loc.IsZh ? Zh_1_0_6_6 : En_1_0_6_6;
            case "1.0.6.5":
                return Loc.IsZh ? Zh_1_0_6_5 : En_1_0_6_5;
            case "1.0.6.4":
                return Loc.IsZh ? Zh_1_0_6_4 : En_1_0_6_4;
            case "1.0.6.3":
                return Loc.IsZh ? Zh_1_0_6_3 : En_1_0_6_3;
            case "1.0.6.2":
                return Loc.IsZh ? Zh_1_0_6_2 : En_1_0_6_2;
            case "1.0.6.1":
                return Loc.IsZh ? Zh_1_0_6_1 : En_1_0_6_1;
            case "1.0.6.0":
                return Loc.IsZh ? Zh_1_0_6_0 : En_1_0_6_0;
            case "1.0.5.24":
                return Loc.IsZh ? Zh_1_0_5_24 : En_1_0_5_24;
            case "1.0.5.23":
                return Loc.IsZh ? Zh_1_0_5_23 : En_1_0_5_23;
            case "1.0.5.22":
                return Loc.IsZh ? Zh_1_0_5_22 : En_1_0_5_22;
            case "1.0.5.21":
                return Loc.IsZh ? Zh_1_0_5_21 : En_1_0_5_21;
            case "1.0.5.20":
                return Loc.IsZh ? Zh_1_0_5_20 : En_1_0_5_20;
            case "1.0.5.19":
                return Loc.IsZh ? Zh_1_0_5_19 : En_1_0_5_19;
            case "1.0.5.18":
                return Loc.IsZh ? Zh_1_0_5_18 : En_1_0_5_18;
            case "1.0.5.17":
                return Loc.IsZh ? Zh_1_0_5_17 : En_1_0_5_17;
            case "1.0.5.16":
                return Loc.IsZh ? Zh_1_0_5_16 : En_1_0_5_16;
            case "1.0.5.15":
                return Loc.IsZh ? Zh_1_0_5_15 : En_1_0_5_15;
            case "1.0.5.14":
                return Loc.IsZh ? Zh_1_0_5_14 : En_1_0_5_14;
            case "1.0.5.13":
                return Loc.IsZh ? Zh_1_0_5_13 : En_1_0_5_13;
            case "1.0.5.12":
                return Loc.IsZh ? Zh_1_0_5_12 : En_1_0_5_12;
            case "1.0.5.11":
                return Loc.IsZh ? Zh_1_0_5_11 : En_1_0_5_11;
            case "1.0.5.10":
                return Loc.IsZh ? Zh_1_0_5_10 : En_1_0_5_10;
            case "1.0.5.9":
                return Loc.IsZh ? Zh_1_0_5_9 : En_1_0_5_9;
            case "1.0.5.8":
                return Loc.IsZh ? Zh_1_0_5_8 : En_1_0_5_8;
            case "1.0.5.7":
                return Loc.IsZh ? Zh_1_0_5_7 : En_1_0_5_7;
            case "1.0.5.6":
                return Loc.IsZh ? Zh_1_0_5_6 : En_1_0_5_6;
            case "1.0.5.5":
                return Loc.IsZh ? Zh_1_0_5_5 : En_1_0_5_5;
            case "1.0.5.4":
                return Loc.IsZh ? Zh_1_0_5_4 : En_1_0_5_4;
            case "1.0.5.3":
                return Loc.IsZh ? Zh_1_0_5_3 : En_1_0_5_3;
            case "1.0.5.2":
                return Loc.IsZh ? Zh_1_0_5_2 : En_1_0_5_2;
            case "1.0.5.1":
                return Loc.IsZh ? Zh_1_0_5_1 : En_1_0_5_1;
            case "1.0.5.0":
                return Loc.IsZh ? Zh_1_0_5_0 : En_1_0_5_0;
            case "1.0.4.0":
                return Loc.IsZh ? Zh_1_0_4_0 : En_1_0_4_0;
            case "1.0.3.0":
                return Loc.IsZh ? Zh_1_0_3_0 : En_1_0_3_0;
            case "1.0.2.0":
                return Loc.IsZh ? Zh_1_0_2_0 : En_1_0_2_0;
            case "1.0.1.0":
                return Loc.IsZh ? Zh_1_0_1_0 : En_1_0_1_0;
            case "1.0.0.7":
                return Loc.IsZh ? Zh_1_0_0_7 : En_1_0_0_7;
            case "1.0.0.6":
                return Loc.IsZh ? Zh_1_0_0_6 : En_1_0_0_6;
            case "1.0.0.5":
                return Loc.IsZh ? Zh_1_0_0_5 : En_1_0_0_5;
            case "1.0.0.4":
                return Loc.IsZh ? Zh_1_0_0_4 : En_1_0_0_4;
            case "1.0.0.3":
                return Loc.IsZh ? Zh_1_0_0_3 : En_1_0_0_3;
            case "1.0.0.2":
                return Loc.IsZh ? Zh_1_0_0_2 : En_1_0_0_2;
            case "1.0.0.1":
                return Loc.IsZh ? Zh_1_0_0_1 : En_1_0_0_1;
            default:
                return "";
        }
    }

    private const string Zh_1_0_6_38 =
        "• 3D 工作区已拆分到独立项目 Bk3D：本版移除 BkCad 的 3D 工作区、渲染引擎及其文件关联和安装包内的 3D 图标，3D 文件请使用独立程序 Bk3D 打开。\n" +
        "• 升级时自动清理旧版遗留的 3D 注册表项、文件图标与打开方式能力项。\n" +
        "• 翻译窗口默认全局快捷键改为 Alt+E，默认翻译引擎改为讯飞，仍可在“选项”中修改。";

    private const string En_1_0_6_38 =
        "• The 3D workspace has been split into the standalone Bk3D project: this release removes the 3D workspace, rendering engine, file associations, and bundled 3D icons from BkCad; open 3D files with the standalone Bk3D program.\n" +
        "• Upgrading automatically cleans up legacy 3D registry entries, file icons, and open-with capability entries.\n" +
        "• The translation window's default global shortcut is now Alt+E and its default engine is Xfyun; both remain configurable in Options.";

    private const string Zh_1_0_6_37 =
        "• 新增内置轻量区域截图工具：从托盘菜单或全局快捷键启动，冻结屏幕后框选区域，松开鼠标即把截图复制到剪贴板并在选区旁短暂提示；默认快捷键 Alt+X，可在“选项 → 通用 → 截图”中修改，设置随云端配置同步。\n" +
        "• 快捷键冲突提示改进：保存全局快捷键（截图、截屏翻译、翻译窗口）被其他程序占用时，冲突对话框可点击“检测”后按一次该快捷键，BkCad 会识别响应窗口所属的程序并在设置页显示占用程序名称；仅能识别弹出可见窗口的程序，后台驻留程序需自行排查。\n" +
        "• 3D 工作区支持显示 STEP AP242 图形 PMI：导入带图形 PMI 的 STEP 文件后，尺寸、公差和文字注释等图形标注会叠加显示在模型上并随零件变换同步移动；“隐藏/显示”菜单和命令新增 PMI 开关，状态保存在 3D 设置中。\n" +
        "• 修复双击或单独打开 .bk2d 文件时独立编辑窗口首次显示空白的问题。\n" +
        "• 关闭 3D 模块时立即销毁并释放 3D 工作区、渲染器、GPU 资源、定时器和已打开的文档以释放内存；重新开启 3D 模块时再按需创建新的工作区。";

    private const string En_1_0_6_37 =
        "• Added a built-in lightweight region screenshot tool: launch it from the tray menu or a global shortcut, select an area on the frozen screen, and release the mouse to copy the capture to the clipboard with a brief notice beside the selection; the default shortcut is Alt+X and can be changed in Options → General → Screenshot, with the setting synced through cloud configuration.\n" +
        "• Improved shortcut conflict reporting: when saving a global shortcut (screenshot, screen translate, or translation window) already used by another program, the conflict dialog can Detect it—press the shortcut once and BkCad identifies the program behind the responding window and shows its name in the settings hint; only programs that respond with a visible window can be identified, while background-only programs need manual checking.\n" +
        "• The 3D workspace displays STEP AP242 graphical PMI: importing a STEP file with graphical PMI overlays dimensions, tolerances, and text annotations on the model, moving with part transforms; a PMI toggle is available in the Hide/Show menu and command and is persisted in 3D settings.\n" +
        "• Fixed the standalone BK2D editor window opening blank on first launch.\n" +
        "• Turning off the 3D module now disposes the 3D workspace, renderer, GPU resources, timers, and open documents immediately to free memory, and a fresh workspace is created on demand when the module is enabled again.";

    private const string Zh_1_0_6_36 =
        "• BK2D 编辑器的红色虚线尺寸框支持通过 8 个控制点调整大小；拖动或调整尺寸框不再写入尺寸项的更改记录，数值和字段修改仍会记录。\n" +
        "• 工具栏的“全选 / 取消全选”改为标准大小按钮，工具栏布局更统一。\n" +
        "• 修复双击打开 .bk2d 或启动主窗口时未按“启动窗口”百分比显示的问题：窗口按设置百分比打开，换算结果小于最小尺寸时按最小尺寸打开，不再直接最大化；设置页提示同步更新。";

    private const string En_1_0_6_36 =
        "• Red dashed dimension boxes in the BK2D editor can now be resized with eight handles; dragging or resizing a box no longer writes per-dimension change-log entries, while value and field edits are still recorded.\n" +
        "• The Select all / Unselect all toolbar button now uses the standard full-size button layout.\n" +
        "• Fixed the startup window percentage not being honored when double-clicking a .bk2d file or opening the main window: windows now open at the configured percentage and clamp to their minimum size instead of maximizing when the result is smaller; the settings hint was updated accordingly.";

    private const string Zh_1_0_6_35 =
        "• 2D 尺寸编辑器的工具栏和“工具”菜单新增“重算公差”：按图纸默认公差和 API 尺寸类型默认公差规则统一重算所有数值尺寸的公差，并写入各项更改记录。\n" +
        "• 新增“自动编号”复选框（默认选中）：尺寸新增、删除或调整后按图纸顺序自动重排编号；取消选中后保留现有编号，可在列表中手工修改编号（校验正整数和重复）。\n" +
        "• 尺寸列表按图纸顺序排列；预览中的红色虚线尺寸框支持直接拖动调整位置，修改位置随 .bk2d 保存。";

    private const string En_1_0_6_35 =
        "• Added Recalculate tolerances to the 2D dimension editor toolbar and Tools menu: recalculates tolerances for all numeric dimensions from the drawing default tolerance and the API dimension-type rules, and records the changes in each item's change log.\n" +
        "• Added the Auto numbering checkbox (enabled by default): dimensions are renumbered in drawing order after additions, deletions, or adjustments; uncheck it to preserve current numbers and edit individual numbers in the list with positive-integer and duplicate validation.\n" +
        "• The dimension list stays in drawing order, and the red dashed dimension boxes in the preview can now be dragged to reposition them; custom positions are saved in .bk2d files.";

    private const string Zh_1_0_6_34 =
        "• 尺寸编辑器支持通过“打开”（Ctrl+O、工具栏或菜单）直接切换其他 .bk2d 文件，并新增撤销/重做（最多 100 步）；自动沿用 PDF 工作区的自定义快捷键设置，窗口启动大小与最大化行为与主窗口启动设置保持一致。\n" +
        "• 尺寸项编辑补全：显示尺寸编号，可切换数值型与启用状态，新增检验工具下拉（含金属成分分析仪）、重要性单选、备注和每项独立更改记录；.bk2d 保存数值型、启用状态和更改记录，文件修改日志仅保留创建/新增/删除事件，识别结果提交到 BkErpC 时保留启用状态和更改记录。\n" +
        "• 统一尺寸编辑器中文标签（检验工具、重要性、尺寸编号等）并更新检验工具映射。";

    private const string En_1_0_6_34 =
        "• The dimension editor can now open another .bk2d file directly via Open (Ctrl+O, toolbar, or menu) and supports Undo/Redo with up to 100 steps; it follows the PDF workspace's custom shortcut settings and uses the same startup window size and maximized behavior as the main window.\n" +
        "• Dimension editing now includes the dimension number, numeric and active toggles, an inspection tool dropdown (including the metal composition analyzer), importance radio options, remarks, and a per-dimension change log. .bk2d files persist the numeric flag, active state, and change log; the file-level log keeps create/add/delete events, and recognition results sent to BkErpC preserve active state and change logs.\n" +
        "• Unified Chinese labels in the dimension editor and updated inspection tool mappings.";

    private const string Zh_1_0_6_33 =
        "• 尺寸识别结果改为保存为内置 AES-GCM 加密的可编辑尺寸文件（.bk2d）：包含多页图纸预览、尺寸项、图纸默认公差和完整修改日志，可随时重新打开继续编辑，不再分别生成 PDF 和 Excel 文件。\n" +
        "• .bk2d 独立编辑器升级为标准窗口菜单与工具栏，左侧栏显示默认公差和修改日志，右侧仅保留尺寸列表；支持手动添加编号并填写属性、拖动调整编号位置，点击编号或日志可定位对应尺寸。\n" +
        "• 全面更换文件类型图标：.bk2d 为红色四叶草、.bk3d 为棕色四叶草；PDF、CAD/DWG/DXF、STEP/STP、IGES/IGS、SLDPRT、X_T、STL 及 PNG/JPG/JPEG/BMP/GIF/WEBP 图片使用按工作区配色的字母文档图标，并新增 .stp、.igs 和图片格式的“打开方式”关联。";

    private const string En_1_0_6_33 =
        "• Dimension recognition results are now saved as editable .bk2d files encrypted with the built-in AES-GCM envelope, containing multi-page previews, dimension items, drawing default tolerance, and a complete change log that can be reopened and edited at any time instead of exporting separate PDF and Excel files.\n" +
        "• The standalone .bk2d editor now has standard window menus and toolbar, a left sidebar for the default tolerance and change log, and a dimensions-only right panel; manually add numbered dimensions and properties, drag to adjust number positions, and click a number or log entry to locate the matching dimension.\n" +
        "• Replaced all file type icons: .bk2d uses a red clover and .bk3d a brown clover; PDF, CAD/DWG/DXF, STEP/STP, IGES/IGS, SLDPRT, X_T, STL, and PNG/JPG/JPEG/BMP/GIF/WEBP images use workspace-colored letter document icons, with new Open With associations for .stp, .igs, and image formats.";

    private const string Zh_1_0_6_32 =
        "• 尺寸识别进度弹窗新增动态等待条和“已等待 mm:ss”计时器：渲染页面、调用大模型以及打开确认窗口期间持续显示等待时长，取消或完成后自动停止计时。";

    private const string En_1_0_6_32 =
        "• The dimension recognition progress dialog now shows an animated waiting bar and an “Elapsed mm:ss” timer while rendering pages, calling the vision model, and opening the results window, stopping when cancelled or finished.";

    private const string Zh_1_0_6_31 =
        "• 尺寸识别导出的文件名改为英文并附加时间戳：尺寸表格为“原文件名_dimension_table_yyyyMMdd-HHmmss.xlsx”，编号 PDF 为“原文件名_numbered_yyyyMMdd-HHmmss.pdf”，两者共用同一导出时间戳。\n" +
        "• 应用窗口、托盘与安装包的绿色四叶草图标颜色调整为更鲜明的绿色。";

    private const string En_1_0_6_31 =
        "• Dimension recognition exports now use English file suffixes with timestamps: the dimension table is named “<original>_dimension_table_yyyyMMdd-HHmmss.xlsx” and the numbered PDF “<original>_numbered_yyyyMMdd-HHmmss.pdf”, both sharing the same export timestamp.\n" +
        "• Brightened the green four-leaf clover icon across the app window, tray, and installer.";

    private const string Zh_1_0_6_30 =
        "• 图片（PIC）查看模式支持向左 / 向右旋转 90°：仅旋转显示视图，不修改图片也不标记未保存；切回编辑时再将旋转应用到图片，可作为一步撤销。\n" +
        "• 修复被控端仍显示远程连接管理窗口和任务栏条目的问题：远程协助引擎版本未随隐藏逻辑递增，升级时旧引擎没有被替换；现已提升远程引擎版本并随本次更新重新安装。\n" +
        "• 被控端在无待确认连接时自动隐藏远程连接管理窗口和任务栏条目，仅在有待审批的无密码连接时显示确认窗口。";

    private const string En_1_0_6_30 =
        "• Picture (PIC) viewing mode now supports rotating 90° left or right without modifying the picture or marking it dirty; switching back to Edit applies the rotation to the picture as a single undoable step.\n" +
        "• Fixed the controlled computer still showing the remote connection manager window and taskbar entry: the remote engine version was not bumped with the hide logic, so upgrades kept the old engine; the remote engine version is now raised and reinstalled with this update.\n" +
        "• The controlled computer now hides the remote connection manager window and taskbar entry when no approval is pending, showing it only for passwordless connections waiting for confirmation.";

    private const string Zh_1_0_6_29 =
        "• 修复安装程序自动升级失败后旧版本被提前卸载、三个后台服务残留且无法替换的问题：升级时旧版本卸载改为可回滚，引擎服务改为按安装路径调用，不再触发 MSI 2753 错误。\n" +
        "• 全新安装时可自动识别残留服务所在的旧安装目录，并重新安装、替换隧道、远程协助与更新服务；卸载或取消组件时也能正确移除对应服务。";

    private const string En_1_0_6_29 =
        "• Fixed failed in-app upgrades leaving the old product uninstalled with the three engine services stranded and unreplaceable: old-product removal is now rollback-protected and engine services are invoked by installed path, avoiding MSI error 2753.\n" +
        "• A fresh install now detects the previous installation folder from leftover services and reinstalls/replaces the tunnel, remote assistance, and update services; uninstall and feature removal also remove the matching services correctly.";

    private const string Zh_1_0_6_28 =
        "• 全新绿色四叶草品牌图标：应用窗口、主程序、托盘、安装包与内置矢量标志统一换新。\n" +
        "• PDF 尺寸识别升级：确认结果改为独立可缩放 / 最大化窗口；自动读取图纸默认公差并回填无公差尺寸，图纸未定义默认公差时按 ISO 2768-F 回填；多页 PDF 一次识别全部页面并连续编号。\n" +
        "• 尺寸预览支持 Ctrl+滚轮、按钮与快捷键缩放和拖动平移；可手动拖动编号调整位置（同步到编号 PDF），点击编号可定位到右侧对应尺寸行。\n" +
        "• “生成尺寸表格”一步同时生成与 BKERP QC 尺寸模型对齐的 Excel 和带编号 PDF；移除 JSON 导出与零件编号输入。\n" +
        "• 邮件：点击“回复”或“全部回复”后自动将光标聚焦到回复编辑区。\n" +
        "• 隧道服务改为延迟启动并在失败时自动重启；远程协助受控端空闲时隐藏连接管理器，有待审批的无密码请求时仍显示审批窗口。";

    private const string En_1_0_6_28 =
        "• New green four-leaf clover brand icon across the app window, executable, tray, installer, and built-in vector logo.\n" +
        "• PDF dimension recognition upgrades: confirmation opens in a standalone resizable and maximizable window; drawing default tolerances are read and applied to dimensions without tolerances, falling back to ISO 2768-F when none are defined; multi-page PDFs are recognized in one pass with continuous numbering.\n" +
        "• The dimension preview supports Ctrl+wheel, button, and keyboard zoom plus drag panning; drag number badges to fine-tune their positions (kept in the numbered PDF), and click a badge to jump to its dimension row on the right.\n" +
        "• Generate dimension table now creates the BKERP QC-dimension-aligned Excel workbook and the numbered PDF in one step; JSON export and the part-number field were removed.\n" +
        "• Mail now focuses the reply editor after clicking Reply or Reply All.\n" +
        "• Tunnel services start delayed and automatically restart on failure; the controlled-side remote connection manager stays hidden when idle and appears when a password-less request awaits approval.";

    private const string Zh_1_0_6_27 =
        "• 设置 → 通用 → 启动 的“启动窗口”新增生效时机单选：修改后可直接“马上启用”调整现有窗口，也可选择“下次软件启动时启用”，现有窗口保持不变。\n" +
        "• 远程协助工作区在宽屏和中等宽度窗口下改为左右两列：主机列表在左，NAS 文件夹（共享文件夹）移到右侧；窗口较窄时仍按原上下布局显示。\n" +
        "• 界面细节优化：设置页选中项增加强调色指示条并调整间距与分隔线；修复浅色主题强调色的颜色偏差；统一对话框底部按钮尺寸与主按钮（保存）样式，改进标签页与单选按钮的排版。";

    private const string En_1_0_6_27 =
        "• The Startup window setting under Options > General > Startup now includes a \"When to apply\" choice: apply immediately adjusts the current window, while apply on next launch keeps the current window unchanged.\n" +
        "• The Remote assistance workspace now uses two columns on wide and medium windows: hosts stay on the left and NAS folders (shared folders) move to the right; narrow windows keep the original stacked layout.\n" +
        "• UI refinements: the Settings page adds an accent indicator for the selected item and adjusts spacing and dividers; the light theme accent color is corrected; dialog footer buttons now use consistent sizing and primary (Save) styling, and tabs and radio buttons are laid out more cleanly.";

    private const string Zh_1_0_6_26 =
        "• 翻译功能新增后台服务 `BKTranslateService`：BkCad 关闭后，截屏翻译（Alt+D）和翻译窗口（Ctrl+Alt+T）全局快捷键仍可在后台使用；服务随系统启动，默认开启。\n" +
        "• 设置 → 通用 → 启动 新增“翻译功能以服务在后台运行”选项，默认勾选，可随时关闭；关闭后会停止后台服务并移除其启动项。\n" +
        "• 设置 → 通用 新增“启动窗口”选项：显示本机分辨率，可按屏幕宽高百分比（10–100，默认 75% × 87.5%）设置启动窗口，也可选择以最大化或最小化到托盘启动；最小化到托盘仅在未打开文件启动时生效。\n" +
        "• 邮件搜索框为空时恢复显示当前文件夹的邮件列表或空状态，不再停留在搜索结果提示；无结果提示更加醒目并说明了搜索范围。";

    private const string En_1_0_6_26 =
        "• Translation now has a background service `BKTranslateService`: after BkCad closes, the screenshot translation (Alt+D) and translation window (Ctrl+Alt+T) global shortcuts keep working in the background; the service starts with Windows and is enabled by default.\n" +
        "• Options > General > Startup now has a \"Run translation as a background service\" option, checked by default and can be turned off; turning it off stops the background service and removes its startup entry.\n" +
        "• Options > General now has a \"Startup window\" section that shows the local screen resolution and lets you set the startup window as a percentage of screen width and height (10–100, 75% × 87.5% by default), or start maximized or minimized to the tray; minimized to the tray applies when BkCad starts without opening a file.\n" +
        "• In Mail, an empty search box now returns to the folder's message list or empty state instead of leaving a search result notice on screen, and the no-results notice is more prominent and explains the search scope.";

    private const string Zh_1_0_6_25 =
        "• 邮件搜索现在可以匹配完整正文：默认搜索和 body: 都会检索整封邮件的正文内容（不包含附件），同时保留只查主题、发件人、日期等方式的快速路径。\n" +
        "• 邮件全文搜索在后台渐进执行并显示进度；正文按账号缓存到本地，重复搜索无需重新读取，首次搜索大文件夹时结果会边找边显示。\n" +
        "• 手动上传或下载本地配置到云端后，现在会弹出提示告知操作是否成功。";

    private const string En_1_0_6_25 =
        "• Mail search now matches the complete message body: both plain queries and body: search the full body text (attachments are excluded), while subject, sender and date queries keep their fast paths.\n" +
        "• Full-body mail search runs progressively in the background with visible progress; body text is cached locally per account so repeat searches do not reread messages, and results appear as they are found on a large folder's first search.\n" +
        "• Manually uploading or downloading local configuration to the cloud now shows a confirmation dialog reporting whether it succeeded.";

    private const string Zh_1_0_6_24 =
        "• 远程协助后台服务新增主动心跳：完成远程主机登记后，后台服务会定期向 ERP 上报在线状态，即使 BkCad 主程序未运行也能保持远程主机在线（远程协助引擎版本更新至 1.0.0.5）。\n" +
        "• ERP 工作区中通过新窗口打开的站内链接（例如 PDF 预览）改为在独立的 BkCad 窗口中打开，与主工作区共享登录状态且不影响当前页面。\n" +
        "• 最小化 BkCad 窗口时保留在任务栏，不再收进通知区域托盘；关闭最后一个窗口仍会收进托盘，只有托盘菜单的“退出”才退出程序。";

    private const string En_1_0_6_24 =
        "• The remote assistance background service now sends an active heartbeat: after a remote host is registered it periodically reports online status to ERP, keeping the host online even when the BkCad main application is not running (remote assistance engine updated to 1.0.0.5).\n" +
        "• Internal ERP links that open in a new window (such as PDF previews) now open in a separate BkCad window that shares the signed-in session and leaves the current page untouched.\n" +
        "• Minimizing a BkCad window now keeps it on the taskbar instead of hiding it to the notification area; closing the last window still hides it to the tray, and only Exit in the tray menu quits the application.";

    private const string Zh_1_0_6_23 =
        "• 图片（PIC）工作区绘图区新增右键菜单：可粘贴、复制、剪切、保存、另存为、旋转 / 翻转、调整图片大小以及缩放（放大、缩小、适应窗口、实际大小），查看模式下编辑相关命令自动禁用。\n" +
        "• 图片（PIC）画布支持从四条边和四个角拖动调整大小，拖动时显示手柄、对应光标和当前尺寸，支持撤销 / 重做。\n" +
        "• 图片（PIC）连续粘贴时不再覆盖原图：第二张及之后的图片会扩充画布并放到已有内容右侧；新粘贴的图块右上角显示移动图标，可拖动到画布内任意位置，支持撤销 / 重做。\n" +
        "• 邮件暗色模式下回复 / 转发引用的原邮件不再因原有深色文字而看不清；阅读器正文内嵌页面中的右键菜单现在按实际位置弹出，不再偏移。";

    private const string En_1_0_6_23 =
        "• The picture (PIC) drawing area now has a right-click menu with Paste, Copy, Cut, Save, Save As, Rotate / Flip, Resize picture and zoom commands (Zoom in, Zoom out, Fit to window, Actual size); editing commands are disabled while viewing.\n" +
        "• The PIC canvas can be resized by dragging any of its four edges or four corners, with handles, matching cursors and a live size readout, plus undo/redo.\n" +
        "• Pasting another picture into an editable PIC document no longer overwrites the old one: the canvas extends and the new picture is placed to the right of existing content; the newly pasted block shows a move icon at its top-right that drags it anywhere inside the canvas, with undo/redo.\n" +
        "• Mail replies and forwards in dark mode no longer lose dark sender text in quotes, and right-click menus opened inside embedded message frames now appear at the pointer instead of being offset.";

    private const string Zh_1_0_6_22 =
        "• 设置（选项）中各模块页面新增“快捷键”设置：2D、3D、PDF、PIC、邮件、ERP 可分别自定义撤销、重做、保存（2D、3D、PDF、PIC 还可设置另存为），默认 Ctrl+Z / Ctrl+Y / Ctrl+S / Ctrl+Shift+S；支持点击录入、恢复默认与同模块重复校验，设置保存在 shortcuts.json 并随云配置漫游同步，保存后立即应用到各模块菜单、功能区和页面（邮件中 Ctrl+S 保存当前打开的草稿）。\n" +
        "• 邮件阅读器正文新增右键菜单：可复制选中文本、全选，打开链接或复制链接地址、复制邮箱地址，以及将图片另存为、复制图片或复制图片地址。\n" +
        "• 图片（PIC）工作区新增区域“复制”工具：框选后仅把选区复制到剪贴板，不修改原图；位于“剪切”工具旁，查看模式下不可用。\n" +
        "• PDF 编辑器形状工具新增“实心矩形”：拖动绘制以当前颜色填充的实心矩形，按住 Shift 绘制正方形，不显示线宽选项。\n" +
        "• 写信窗口的第二个“发送”按钮从标题栏移到正文格式工具栏同一行右侧，紧邻最后一个文字工具图标；发送期间仍与底部发送按钮同步禁用并显示忙碌状态。";

    private const string En_1_0_6_22 =
        "• Each module page in Options now has a Shortcuts card: 2D, 3D, PDF, PIC, Email and ERP can customise Undo, Redo and Save (2D, 3D, PDF and PIC can also set Save As), defaulting to Ctrl+Z / Ctrl+Y / Ctrl+S / Ctrl+Shift+S. Click a box to record a combination, reset to defaults and get duplicate checks within a module; settings are stored in shortcuts.json, synchronised through cloud configuration roaming, and applied immediately to menus, ribbons and pages (Ctrl+S in mail saves open drafts).\n" +
        "• The mail reader's message body now has a right-click menu: copy selected text, select all, open a link or copy its link address, copy an email address, and save an image as, copy the image or copy its image address.\n" +
        "• The picture (PIC) workspace adds a region Copy tool: marquee the area to copy it to the clipboard without changing the picture; it sits beside Cut and is unavailable while viewing.\n" +
        "• The PDF editor's shape tool adds Solid rectangle: drag to draw a rectangle filled with the chosen colour, hold Shift for a square, and no line width option is shown.\n" +
        "• The second Send button in the compose window moves from the title bar to the right end of the formatting toolbar row, just after the last text tool icon; while sending it still disables and shows a busy state together with the bottom Send button.";

    private const string Zh_1_0_6_21 =
        "• 图片（PIC）工作区支持从剪贴板粘贴图片：起始页新增“从剪贴板粘贴”入口，功能区新增“剪贴板”面板（粘贴 / 复制），支持 Ctrl+V 与文件菜单粘贴；可读取 PNG（保留透明通道）、位图以及资源管理器中复制的图片文件，查看模式下粘贴会打开新的可编辑窗口。新增区域剪切工具：框选后把区域从原图清除为透明并复制到剪贴板，支持撤销 / 重做，查看模式下禁用。\n" +
        "• 写信窗口在顶部新增第二个“发送”按钮，与底部“发送”按钮一样可提交发送，发送期间同步禁用并显示忙碌状态。\n" +
        "• 邮件签名支持样式与 Logo：可设置签名字体、字号、颜色与加粗，并选择 PNG / JPEG / GIF Logo（最大 256 KB）；Logo 作为内嵌图片随邮件发送，签名样式与 Logo 随云端配置同步。\n" +
        "• 写信正文与签名字体新增微软雅黑、宋体、黑体、楷体、仿宋、等线、Calibri 共 7 种字体，字体与字号菜单名称支持中文显示。\n" +
        "• 把文件拖入写信窗口时，如果主题为空，会用第一个附件的文件名（不含扩展名）自动填写主题。\n" +
        "• ERP 工作区：浏览器与 BkCad 桌面端使用相互独立的 ERP 主题；在 BkCad 内通过 ERP 页面主题选择器切换主题后，会停止跟随 BkCad 应用主题并保留页面中的选择。";

    private const string En_1_0_6_21 =
        "• The picture (PIC) workspace now pastes pictures from the Windows clipboard: the start screen has a Paste from clipboard button, the ribbon has a Clipboard panel (Paste / Copy), and Ctrl+V and File menu paste are supported. PNG (with transparency), bitmap data and image files copied in File Explorer are read; pasting while viewing opens a new editable window. A new Cut tool clears the selected region to transparent and copies it to the clipboard, with undo/redo; it is disabled in viewing mode.\n" +
        "• The mail compose dialog has a second Send button at the top that submits like the bottom Send button; both buttons disable and show a busy state together while sending.\n" +
        "• Mail signatures now support styling and a logo: signature font, size, colour and bold can be chosen, along with a PNG / JPEG / GIF logo up to 256 KB. The logo is sent as an inline image and the signature style and logo are included in cloud configuration sync.\n" +
        "• The compose editor and signature font list adds seven fonts (Microsoft YaHei, SimSun, SimHei, KaiTi, FangSong, DengXian and Calibri), and font and size menu names are shown in Chinese.\n" +
        "• Dropping files into the compose window fills an empty subject with the first attachment's file name without its extension.\n" +
        "• ERP workspace: the browser and the BkCad desktop now keep separate ERP themes; choosing a theme with the ERP page's own picker inside BkCad stops following the BkCad application theme and keeps the page's choice.";

    private const string Zh_1_0_6_20 =
        "• Parasolid X_T 导入支持旧版标准 schema：除现有的 V30（30000）与 13006 外，新增 8008–37102 共 21 个旧版标准键，客户提供的旧版 .x_t 文件可直接打开，无需先转换为 STEP。\n" +
        "• 标题栏模式切换中的 ERP / MAIL / REMOTE 模块可拖出到窗口外（或右键“在新窗口中打开”）在新窗口中打开；拖出当前正在显示的模块时，原窗口回到 2D 工作区。\n" +
        "• 3D 视口在可创建 D3D11 硬件设备时直接使用 GPU 渲染，不再先对比 CPU/GPU 试用帧耗时再决定（仅在无法创建 D3D11 设备时回退 CPU 光栅器）；纯置顶叠加层的空闲帧也由 GPU 合成，渲染诊断日志改为记录当前后端状态。";

    private const string En_1_0_6_20 =
        "• Parasolid X_T import supports older standard schemas: in addition to V30 (30000) and 13006, 21 legacy standard keys from 8008 through 37102 are now read directly, so older .x_t files open without being converted to STEP first.\n" +
        "• The ERP / MAIL / REMOTE modules in the title-bar mode switch can be dragged out of the window (or opened with Open in new window from the context menu) into a detached window; dragging out the module shown in the source window returns that window to the 2D workspace.\n" +
        "• The 3D viewport now uses the GPU whenever a D3D11 hardware device can be created instead of timing trial CPU and GPU frames first (falling back to the CPU rasteriser only when device creation fails); idle frames with only an always-on-top overlay also composite on the GPU, and the diagnostics log reports the backend state instead of trial timings.";

    private const string Zh_1_0_6_19 =
        "• 新增窗口拖出：将 2D 图纸标签或 PDF / PIC / 3D 工作区窗口标签拖到标签栏外，即可在落点附近打开新的 BkCad 主窗口同时查看多个文档；文档内容、未保存修改、撤销历史和视图状态保持不变，标签右键菜单也提供“在新窗口中打开”，拖出最后一个标签后原窗口回到空白仍可继续使用。\n" +
        "• 邮件链接处理：邮件中的外部网页链接改为在系统默认浏览器中打开；mailto 链接直接在写信窗口中打开并自动填入收件人、抄送、主题和正文。\n" +
        "• 安装程序在安装或升级时把安装目录加入 Microsoft Defender 排除项（完整卸载时移除；受第三方杀毒软件或策略限制时自动跳过，不影响安装），减少首次打开 3D 文件时的实时扫描等待。\n" +
        "• “关于 BkCad”对话框新增“打开日志文件夹”按钮；3D 导入日志补充 Parasolid 转换与 STEP 校验耗时。\n" +
        "• 未安装内置 WireGuard 隧道引擎时不再自动下发隧道配置或启动隧道监控；隧道连通性探测间隔由 10 分钟缩短为 2 分钟，断线后更快自动恢复。";

    private const string En_1_0_6_19 =
        "• Detached windows: drag a 2D drawing tab or a PDF / PIC / 3D workspace window tab outside its tab strip to open a new BkCad app window near the drop point and view multiple documents side by side; document content, unsaved changes, undo history and view state are preserved, the tab context menu also offers \"Open in new window\", and detaching the last tab leaves the source window blank and usable.\n" +
        "• Mail links: external web links in mail open in the system default browser; mailto links open the compose window with recipient, cc, subject and body prefilled.\n" +
        "• Setup adds the install folder to Microsoft Defender exclusions during install or upgrade and removes it on full uninstall (best effort; skipped without failing setup when blocked by third-party antivirus or policy), reducing real-time scanning delays on the first 3D open.\n" +
        "• About BkCad now has an Open log folder button; 3D import logging now records Parasolid conversion and STEP validation timings.\n" +
        "• Automatic WireGuard provisioning and tunnel monitoring are skipped when the built-in tunnel engine is not installed; the tunnel probe interval is reduced from 10 minutes to 2 minutes for faster recovery.";

    private const string Zh_1_0_6_18 =
        "• 修复安装包在未安装“内置 WireGuard 隧道引擎 / 内置远程协助引擎”时的升级与卸载问题：此前升级会先卸载旧版本，随后因清理动作引用未安装功能的文件而报错中断（MSI 2753 / 1603），导致 BkCad 被卸载且新版装不上；现在只会在该组件确实已安装时执行清理，默认不勾选可选组件也能正常升级和卸载。";

    private const string En_1_0_6_18 =
        "• Fixed installer upgrades and uninstalls when the optional Tunnel Engine / Remote Assistance Engine features are not installed: upgrades previously removed the old version first and then failed (MSI 2753 / 1603) because a cleanup action referenced a file from an absent feature, leaving BkCad uninstalled; cleanup now only runs when the feature was actually installed, so the default selection without optional components upgrades and uninstalls normally.";

    private const string Zh_1_0_6_17 =
        "• 每日自动更新改为凌晨 02:00–05:00 之间随机错峰执行，并放宽更新源检查与下载超时，避免多台电脑同时更新造成网络拥塞或下载失败。\n" +
        "• 每天 05:00 的运行日志上传现在也包含更新服务日志 update.log / update.log.old，便于排查自动更新问题。\n" +
        "• 远程协助主机管理更新：自动流程先查询主机列表，本机已有自身主机记录时仅修复本机配置并继续发送心跳，只有记录缺失时才重新注册；心跳发现记录丢失会自动恢复登记。\n" +
        "• REMOTE 主机面板新增“重新绑定”和“修复远程配置”操作，主机列表显示服务端设置的“固定”“锁定”标记。";

    private const string En_1_0_6_17 =
        "• Daily automatic updates now run at a random time between 02:00 and 05:00 local time, and update feed checks and downloads use longer timeouts so PCs no longer update all at once or fail on slow networks.\n" +
        "• The daily 05:00 log upload now also includes the update service logs update.log / update.log.old for easier troubleshooting of automatic updates.\n" +
        "• Remote assistance provisioning now checks the host list first: when this PC already has its own host record it only repairs the local configuration and keeps sending heartbeats, registering again only when the record is missing; a heartbeat reporting a lost record triggers automatic recovery.\n" +
        "• The REMOTE host panel adds Rebind and Repair remote config actions, and host rows show the server-side Fixed and Locked badges.";

    private const string Zh_1_0_6_16 =
        "• PDF 尺寸识别只识别零件视图本体上的尺寸标注，自动跳过图纸右下角说明区以及标题栏、明细栏、表格、图框中的文字和数字，不再把未注倒角、技术要求等说明误识别为尺寸。\n" +
        "• 尺寸编号标记改为红色空心圆圈加红色编号，不再用红底遮住原图；标记和引线放在空白处，自动避开图纸原有文字、图形和其他编号，不再盖住原字符或图案。";

    private const string En_1_0_6_16 =
        "• PDF dimension recognition now reads only dimension callouts on the part views: notes in the lower-right of the drawing, along with text and numbers in the title block, parts list, tables and drawing frame, are skipped, so notes such as unspecified chamfers and technical requirements are no longer mistaken for dimensions.\n" +
        "• Numbered markers are now red outline circles with red numbers instead of solid red discs; each marker and leader line is placed in blank space, avoiding original drawing text, graphics and other markers so the drawing is not covered.";

    private const string Zh_1_0_6_15 =
        "• PDF 尺寸识别改为独立后台账号授权：使用单独的「尺寸识别」开通名单，与「翻译服务」的开通名单互不影响。\n" +
        "• 未开通的账号点击尺寸识别时提示“该账号未开通尺寸识别服务，请联系管理员在「尺寸识别」中开通。”，不再上传页面；管理员在「尺寸识别」管理页开通或关闭后无需重启应用即可生效。";

    private const string En_1_0_6_15 =
        "• PDF dimension recognition now uses its own backend account authorization: it has a separate enable list in Dimension recognition management, independent of the Translation service list.\n" +
        "• Accounts without access see “This account has not enabled the dimension recognition service. Contact your administrator to enable it in Dimension recognition management.” before any page is uploaded; changes made by an administrator take effect without restarting the app.";

    private const string Zh_1_0_6_14 =
        "• PDF 尺寸识别改为需要后台账号授权：与翻译功能共用开通权限，只有已在「翻译服务管理」中开通的账号才能使用尺寸识别。\n" +
        "• 未开通的账号点击尺寸识别时直接提示“该账号未开通翻译服务，请联系管理员在「翻译服务管理」中开通。”，不再上传页面；在后台新开通后无需重启应用即可使用。";

    private const string En_1_0_6_14 =
        "• PDF dimension recognition now requires backend account authorization: it shares the translation service entitlement, so only accounts enabled in Translation service management can use it.\n" +
        "• Accounts without access see “This account has not enabled the translation service. Contact your administrator to enable it in Translation service management.” before any page is uploaded; accounts enabled in the backend work without restarting the app.";

    private const string Zh_1_0_6_13 =
        "• 点击“相关邮件”面板中的邮件时，左侧邮件列表会同步高亮并滚动到对应邮件；目标位于其他文件夹或尚未加载的较早分页时会自动定位。\n" +
        "• 当前打开的邮件行改为更醒目的选中样式：更深的填充色、整圈强调色描边与加粗的发件人、主题和时间，浅色和深色主题均已适配。";

    private const string En_1_0_6_13 =
        "• Clicking a message in the “Related messages” panel now highlights its row in the left list and scrolls it into view, including messages in other folders or on older pages that have not been loaded yet.\n" +
        "• The row currently open uses a more prominent selection style with a deeper fill, a full accent outline and bold sender, subject and time in both light and dark themes.";

    private const string Zh_1_0_6_12 =
        "• 邮件打开与读取优化：打开邮件时只传输头部、正文和必要的内联小图，大附件与大内联图片改为按需加载；预览、下载、另存附件，回复 / 转发引用，查看源码和保存原始 .eml 时才读取对应部分，不再把整封缓存邮件或大附件一次性传给界面。\n" +
        "• 邮件标题右侧新增“相关邮件”按钮：按会话关系查找回复、转发和同主题邮件，面板中高亮当前邮件并标注关系与所属文件夹，点击条目即可跳转且面板保持打开。\n" +
        "• 回复 / 转发邮件时保留原内联图片的显示尺寸，不再因引用而变得过大。\n" +
        "• 安装包中的“内置 WireGuard 隧道引擎”和“内置远程协助引擎”默认不勾选，已有安装升级时保持原有选择；新增 `scripts/Remove-BkCadTunnel.bat` 用于在已安装电脑上移除隧道与远程组件。";

    private const string En_1_0_6_12 =
        "• Faster mail opening and reading: opening a message now transfers only its headers, bodies and necessary small inline images, while large attachments and large inline images are loaded on demand; previewing, downloading or saving attachments, quoting them in replies/forwards, viewing the source and saving the original .eml read only the needed parts instead of sending the whole cached message or attachments to the UI.\n" +
        "• A new “Related messages” button beside the subject finds replies, forwards and same-subject messages in the conversation; the panel highlights the current message, labels its relation and folder, and keeps the panel open when jumping between entries.\n" +
        "• Quoting a message in a reply or forward now preserves the original inline image display size instead of letting it grow too large.\n" +
        "• The “Built-in WireGuard tunnel engine” and “Built-in remote assistance engine” installer components are now unselected by default, while upgrades keep the existing selection; `scripts/Remove-BkCadTunnel.bat` removes the tunnel and remote components from computers where they are already installed.";

    private const string Zh_1_0_6_11 =
        "• 修复 1.0.6.10 中尺寸识别与翻译请求一发出就立即报“已等待 1 秒”超时的问题：客户端请求超时恢复为 120 秒，识别完成后正常弹出确认对话框。\n" +
        "• 包含 1.0.6.10 的全部更新：修复 PDF 尺寸识别完成后界面一直等待、不显示确认对话框的问题；启动页与托盘菜单的设置齿轮；修复工作区在界面事件循环就绪前创建导致 WebView2 偶尔初始化失败的问题。";

    private const string En_1_0_6_11 =
        "• Fixed requests in 1.0.6.10 (dimension recognition and translation) failing immediately with a “timed out after 1 second” error: the client request timeout is restored to 120 seconds and the confirmation dialog opens normally after recognition.\n" +
        "• Includes all 1.0.6.10 changes: PDF dimension recognition no longer hangs after results return without showing the confirmation dialog; settings gears on the start page and tray menu; fixed workspaces being created before the UI event loop was running, which could prevent WebView2 from initializing.";

    private const string Zh_1_0_6_10 =
        "• 修复 PDF 尺寸识别在模型返回结果后界面一直等待、不显示确认对话框的问题：识别完成后会正常显示确认对话框；客户端请求超过 120 秒会提示“尺寸识别超时，请稍后重试。”，页面侧也有超时保护，不会再无限等待；识别的开始、成功、取消与失败都会写入运行日志。\n" +
        "• 启动页的设置齿轮移到右上角版本号旁，托盘菜单右上角新增设置齿轮，可直接打开选项；两处共用不依赖主窗口的选项对话框。\n" +
        "• 修复应用窗口在界面事件循环就绪前创建、导致邮件、PDF、ERP 工作区（WebView2）偶尔初始化失败的问题。";

    private const string En_1_0_6_10 =
        "• Fixed PDF dimension recognition hanging after the model returned results without showing the confirmation dialog: the confirmation dialog now opens as expected; client requests that exceed 120 seconds report “Dimension recognition timed out. Please try again later.”, the page adds its own timeout guard so it never waits forever, and recognition start, success, cancellation and failure are written to the runtime log.\n" +
        "• The start page settings gear moved to the top-right beside the version, and the tray menu gained a settings gear at its top-right; both open Options through a shared standalone dialog that does not need an owner window.\n" +
        "• Fixed app windows being created before the UI event loop was running, which could occasionally prevent the mail, PDF and ERP (WebView2) workspaces from initializing.";

    private const string Zh_1_0_6_9 =
        "• PDF 图纸尺寸识别：阅读视图新增“尺寸识别”按钮，编辑功能区、菜单和命令搜索也可打开；调用公司 ERP 的尺寸识别服务识别当前页图纸的全部尺寸，在可编辑的确认对话框中核对、勾选、修改或删除后，生成带红色编号圆标、引线和数字的“原文件名_尺寸编号.pdf”，并在同目录保存 BKERP C “PartQcDimension”格式的 .json 文件（也可单独“复制 JSON”）；导出不会修改或切换当前打开的文档，原 PDF 保持不变。\n" +
        "• PDF 默认保存目录：“选项 → PDF”新增“默认保存目录”（默认桌面，可浏览选择）。从本机打开的 PDF 默认保存到原文件所在目录；从在线地址打开或尚未保存的 PDF 使用该默认目录，编号 PDF 等另存文件同样适用。\n" +
        "• 每日 03:00 自动更新不再检查未保存文档，到点直接显示提示、退出并静默安装新版；启动检查和手动“检查更新”仍会先检查未保存文档并推迟安装。\n" +
        "• 运行日志自动上传：每天 05:00 将当前 app.log、上一份 app.1.log 和最近 10 份崩溃报告上传到公司 API 服务器；应用运行时由应用上传，应用未运行时由更新服务在登录桌面启动无界面上传进程。更新服务随本版升级到 1.0.0.2。";

    private const string En_1_0_6_9 =
        "• PDF drawing dimension recognition: the reading view now has a “Recognize dimensions” button, also available from the edit ribbon, menus and command search; it calls the company ERP dimension recognition service to recognize all dimensions on the current page, then opens an editable confirmation dialog to review, select, edit or delete them and generate a numbered PDF with red numbered circles, leader lines and numbers named “<original>_尺寸编号.pdf”, along with a BKERP C “PartQcDimension”-format .json file in the same folder (or copy the JSON separately); exporting neither modifies nor switches the open document, and the original PDF stays unchanged.\n" +
        "• PDF default save folder: Options → PDF now has a “Default save folder” setting (Desktop by default, with Browse). PDFs opened from this computer still save beside their original file by default; PDFs opened from an online address or not yet saved use this default folder, including exported numbered PDFs.\n" +
        "• The daily 03:00 automatic update no longer checks for unsaved documents and proceeds to the notice, exit and silent install at 03:00; startup checks and manual Check for Updates still check for unsaved documents and postpone the install.\n" +
        "• Automatic runtime log upload: every day at 05:00 the current app.log, the previous app.1.log and the 10 most recent crash reports are uploaded to the company API server; the running app performs the upload itself, and when the app is not running the update service starts a headless upload process on the signed-in desktop. The update service is upgraded to 1.0.0.2 with this release.";

    private const string Zh_1_0_6_8 =
        "• 自动更新（启动检查、每日 03:00、手动“立即更新”及回退安装）在退出安装前先显示约 5 秒的倒计时提示：有新版本发布，软件将退出并重新安装，安装完成后会自动重新启动；提示无需确认，倒计时结束前不能关闭。\n" +
        "• 安装完成后自动重新启动 BkCad，包括凌晨 03:00 应用未运行时由更新服务先在登录桌面显示提示再安装的情况；更新服务与通信协议随本版本同步升级。\n" +
        "• 3D 关闭零件窗口后立即释放该零件的文档、几何与缓存并解除对模型所在文件夹的占用，可以马上移动或删除该文件夹。\n" +
        "• “写邮件”窗口高度调整为接近软件主窗口高度，仍可拖动边框调整大小。";

    private const string En_1_0_6_8 =
        "• Automatic updates (startup check, daily 03:00, manual Update Now and fallback installs) now show a roughly 5-second countdown notice before exiting to install: a new version is available, the app will exit and reinstall it, and BkCad will restart automatically after installation; the notice needs no confirmation and cannot be closed before the countdown ends.\n" +
        "• BkCad now restarts automatically after installation, including the 03:00 case when the app is not running and the update service first shows the notice on the signed-in desktop; the update service and protocol are upgraded alongside this release.\n" +
        "• Closing a 3D part window now immediately releases its document, geometry and caches and unlocks the folder containing the model, so the folder can be moved or deleted right away.\n" +
        "• The Compose window is now nearly as tall as the main window while remaining resizable.";

    private const string Zh_1_0_6_7 =
        "• 邮件回复、全部回复与转发现在完整保留原邮件的 HTML 正文、格式和链接，内嵌图片（包括 Foxmail、阿里邮箱等下划线开头的 Content-ID）会随引用一起带入回信或转发；无法恢复的内嵌图片只移除该图片，不再把整封邮件降级为纯文本。\n" +
        "• 所有外发邮件固定包含 HTML 正文（同时保留标准纯文本替代部分），即使只输入普通文字或以纯文本撰写回复、转发草稿；签名位于正文与 HTML 引用之间。";

    private const string En_1_0_6_7 =
        "• Mail replies, reply all and forwards now keep the original message's HTML body, formatting and links, and inline images (including underscore-prefixed Content-IDs used by Foxmail and Aliyun Mail) are carried into the reply or forward; an inline image that cannot be recovered is removed on its own instead of downgrading the whole message to plain text.\n" +
        "• Every outgoing message now carries an HTML body (with the standard plain-text alternative), even when only plain text was typed or when composing a reply or forward draft from plain text; the signature sits between the writing area and the HTML quote.";

    private const string Zh_1_0_6_6 =
        "• 3D 导入保留装配体结构：Parasolid X_T 文本与 IGES 文件中的子装配、实例和变换现在会按装配体打开，保留零件名称、层级与位置，同一零件被多次引用时只构建一次并共享；此前这类文件会被压平成单个零件。IGES 的 308 子图定义 / 408 实例（含 124 变换矩阵）会转换为装配体，单件文件以及无法识别的非相似变换仍按原方式打开；.sldasm / .slddrw 现在会明确提示不支持，不再被当作单个零件静默打开。\n" +
        "• 标签栏新增“关闭所有”按钮（2D 文档标签与 PDF / PIC / 3D 窗口标签），托盘菜单也提供“关闭所有标签”：一次关闭所有窗口中的文档标签，有未保存修改时仍逐个提示保存。\n" +
        "• “选项”新增 PDF、PIC 页，并与 2D、3D 页一起提供“自动关闭不活动标签（分钟）”：默认 30 分钟，设为 0 不自动关闭；当前活动标签和未保存的标签不会被自动关闭。\n" +
        "• 标题栏模式切换中 MAIL 移到 ERP 右侧（ERP | MAIL | PDF | PIC | 2D | 3D，安装远程协助组件后末尾还有 REMOTE）；“选项 → 通用”的“双击托盘图标打开”改为单选并新增明确的“主窗口”选项。\n" +
        "• 邮件：所有文件夹（含草稿、垃圾箱和自定义文件夹）的列表按日期分组且日期标题更醒目（搜索结果保持平铺）；星标视图汇总收件箱和所有自定义文件夹的星标邮件与未读角标；邮件可拖到收件箱、垃圾箱或自定义文件夹，自定义文件夹中的邮件可稍后提醒或删除，从垃圾箱恢复、取消稍后提醒或稍后提醒到期时邮件会回到原来的文件夹（自定义文件夹的稍后提醒到期也回到该文件夹）；新邮件提示会显示自定义文件夹名称并可直接打开该文件夹。\n" +
        "• 邮件深色主题下 HTML 正文自动适配深色画布：近白背景映射为深色表面、深色文字提亮并保留色相，发件人设计的彩色背景 / 文字和图片保持不变；切换浅色 / 深色主题时已打开的邮件立即重绘。";

    private const string En_1_0_6_6 =
        "• 3D import now keeps assemblies: sub-assemblies, instances and transforms in Parasolid X_T text and IGES files open as assemblies with part names, hierarchy and placements preserved, and a part referenced several times is built once and shared; previously these files were flattened into one part. IGES 308 subfigure definitions / 408 instances (and 124 transforms) become assemblies, while single-part files and unsupported non-similarity transforms still open the old way; .sldasm / .slddrw now give a clear unsupported message instead of opening silently as a single part.\n" +
        "• Tab strips gain a Close all button (2D document tabs and PDF / PIC / 3D window tabs), and the tray menu adds Close all tabs: every document tab in every window closes at once, still prompting to save each tab with unsaved changes.\n" +
        "• Options gains PDF and PIC pages with an Auto-close inactive tabs (minutes) setting, joined by 2D and 3D: default 30 minutes, 0 keeps tabs open, and active tabs or tabs with unsaved changes are never closed automatically.\n" +
        "• In the title-bar mode switch MAIL now sits beside ERP (ERP | MAIL | PDF | PIC | 2D | 3D, with REMOTE at the end when remote assistance is installed); Double-click tray icon opens is now a single-choice list with an explicit Main window option.\n" +
        "• Mail: every folder list (including Drafts, Trash and custom folders) is grouped by date with more prominent date headers (search results stay flat); Starred gathers starred mail and unread badges from the inbox and all custom folders; mail can be dragged to the inbox, Trash or custom folders, custom-folder mail can be snoozed or deleted, and restoring, unsnoozing or a snooze expiring returns mail to its original folder (including custom folders); new-mail notices name the custom folder and open it directly.\n" +
        "• Mail HTML bodies adapt to the dark theme: near-white backgrounds map to the dark surface, dark text is lightened while keeping its hue, and sender-designed colours and images stay as sent; open messages repaint immediately when switching between light and dark themes.";

    private const string Zh_1_0_6_5 =
        "• 打开 3D 文件时自动尝试修补破面：STEP / IGES 导入的模型若存在未闭合的壳体，会自动修复缝隙、缝合开放面、封闭小的平面缺口并把闭合壳体转为实体；STL 网格会自动补上小的平面孔洞。修补失败或无需修补的模型保持原样打开。\n" +
        "• 3D 导入支持 Parasolid X_T 文本格式的 V30 标准 schema（30000），此前提示 schema 无法读取的 V30 文件现在可以直接打开。\n" +
        "• 修复旧版 R12 风格 DXF 文件中圆弧（ARC）圆心丢失的问题：导入后圆弧和圆角不再全部落在原点。\n" +
        "• 邮件：写信时可直接把截图或图片粘贴到正文中作为内嵌图片随信发送，图片数据随草稿保存，撤销发送后也能完整恢复；所有文件夹（包括自定义文件夹）显示未读数量角标；收件箱按今天 / 昨天 / 前天 / 三天前 / 一周前 / 一个月前分组；查看邮件源码的预览限制长度并提示已省略；已打开的邮件始终提供“全部回复”；未读邮件的主题使用随浅色 / 深色主题变化的强调色。\n" +
        "• “选项 → 通用”新增“单击托盘图标打开”：可选择最近使用的窗口、主窗口或直接打开某个工作区，与双击托盘图标的设置相互独立，并随云端配置同步。\n" +
        "• 新增 3D 渲染诊断日志（默认写入 %AppData%\\BkCad\\logs\\app.log）：模型显示后记录显卡型号与显存、CPU / GPU 试用耗时与最终后端、模型面数以及视口与光栅尺寸；旋转或平移结束后记录交互帧耗时（平均 / 中位 / P95 / 最大）、GPU / CPU 帧数与缩放比例，便于排查卡顿。";

    private const string En_1_0_6_5 =
        "• Opening a 3D file now tries once to repair broken surfaces: STEP / IGES models with open shells have gaps fixed, open faces sewn, small planar holes capped and closed shells turned into solids; STL meshes get small planar holes filled. Models that need no repair or cannot be repaired open unchanged.\n" +
        "• 3D import now supports the V30 standard Parasolid X_T text schema (30000), so V30 files that previously reported an unreadable schema open directly.\n" +
        "• Fixed lost ARC centres in legacy R12-style DXF files: arcs and fillets no longer collapse onto the origin after import.\n" +
        "• Mail: screenshots and images pasted while composing are inserted into the body as inline images (their bytes are kept with drafts and across Undo Send); every folder, including custom folders, shows an unread badge; the inbox is grouped by date (Today, Yesterday, Day before yesterday, 3 days ago, A week ago, A month ago); the raw source preview is bounded and notes when it is truncated; an open message always offers Reply all even when it matches Reply; and unread subjects use a theme-aware accent colour.\n" +
        "• Options > General gains Single-click tray icon opens: choose the most recent window, the main window or a workspace to open on a single click, independent of the double-click setting and synced with cloud settings.\n" +
        "• New 3D render diagnostics written to logs\\app.log under the data folder: once a model is on screen it records the graphics adapter and VRAM, CPU / GPU trial timings and final backend, model triangle count and viewport / raster size; after each orbit or pan gesture it records interactive frame times (mean / median / P95 / max), GPU / CPU frame counts and render scale to help diagnose stuttering.";

    private const string Zh_1_0_6_4 =
        "• ERP 登录改为所有登录方式共用：在 ERP 工作区登录后即可使用依赖 ERP 账号的功能，不再要求必须勾选“记住我”；未勾选“记住我”的登录只在本次运行期间有效、不写入磁盘，勾选“记住我”仍会保存会话供下次启动使用。\n" +
        "• 依赖 ERP 账号的功能（在线翻译、截屏翻译、远程协助、上传 / 下载云端配置、领取本机 WireGuard 配置）现在需要先登录 ERP 工作区：未登录时按钮置灰，鼠标悬停提示“请先在 ERP 工作区登录后再使用…”；登录、退出或会话失效后，各工作区、托盘菜单与启动页的入口状态立即同步刷新。\n" +
        "• 修复在线翻译窗口开始翻译后再勾选其它引擎时界面冲出边框、结果卡片与底部按钮被裁切的问题：窗口变宽后圆角裁剪区域现在随布局尺寸同步更新。";

    private const string En_1_0_6_4 =
        "• ERP sign-in is now shared by all sign-in modes: signing in to the ERP workspace is enough to use the features backed by the ERP account (ticking Remember me is no longer required). A session without Remember me stays in memory for the current run only and is never written to disk; Remember me still saves the session for the next launch.\n" +
        "• Features backed by the ERP account (online translate, screen translate, remote assistance, uploading / downloading the cloud configuration and receiving this PC's WireGuard configuration) now require signing in to the ERP workspace first: while signed out their buttons are greyed out with a hover hint; after signing in, signing out or session expiry, the entries in every workspace, the tray menu and the start page refresh immediately.\n" +
        "• Fixed the online translate window growing past its frame with result cards and bottom buttons clipped when extra engines were ticked after a translation had started: the rounded clip region now follows the arranged size.";

    private const string Zh_1_0_6_3 =
        "• 设置界面全面改版：各工作区共用的“选项”对话框改为卡片式分组布局，分类更清楚、留白更舒适；“选项 → 通用”新增“随系统自动启动”，登录 Windows 后自动启动 BkCad（写入当前用户启动项，可在任务管理器或系统设置中查看）；启动页右下角新增设置齿轮，可在进入工作区前直接打开选项。\n" +
        "• “选项”新增 ERP 页：可让 ERP 工作区主题跟随 BkCad 的浅色 / 深色外观（默认浅色使用“简约灰”、深色使用“星空黑”），并可分别改选其它 ERP 主题或关闭跟随；只在 BkCad 的 ERP 工作区当前页面生效，不会修改 ERP 账号个人主题，也不影响浏览器中打开的 ERP。\n" +
        "• 自动更新改由随安装包安装的 BKUpdateService 服务静默执行（LocalSystem，msiexec /qn /norestart）：启动时、每天凌晨 03:00 的自动更新以及“检查更新...”中的“立即更新”都不再弹出 UAC 或安装界面（存在未保存文档时提示先保存）；服务未安装时仍回退到原来的应用内下载与管理员安装。更新检查按完整四段版本号比较。\n" +
        "• 深色模式最上方的系统标题栏现在会同步切换为深色（主窗口、提示对话框与颜色选择器），不再保留浅灰色边框。\n" +
        "• 修复选项对话框中按百分比分列的表格在部分窗口宽度下排版错位的问题，并微调启动页右下角设置齿轮与版本号的位置。";

    private const string En_1_0_6_3 =
        "• Redesigned Options dialog: the shared Options window uses card-style sections across all workspaces for clearer grouping and spacing; Options > General gains Start with Windows to launch BkCad after signing in (written to the current user's startup entry and visible in Task Manager / Settings); the start page gains a settings gear in the bottom-right corner to open Options before entering a workspace.\n" +
        "• New ERP page in Options: the ERP workspace can follow BkCad's light/dark appearance (light defaults to Minimal grey, dark to Starry black), with any ERP theme selectable for each mode or follow turned off; it applies to the current page inside BkCad's ERP workspace only and never changes the ERP account theme or what a browser sees.\n" +
        "• Automatic updates are now installed silently by the bundled BKUpdateService Windows service (LocalSystem, msiexec /qn /norestart): startup, the daily 03:00 update and Update Now under Check for updates... no longer show a UAC prompt or installer UI (unsaved documents ask you to save first); when the service is not installed BkCad falls back to the in-app download and elevated installer. Update checks compare the full four-part version.\n" +
        "• In dark mode the native Windows title bar at the very top now switches to dark as well (main window, prompt dialogs and colour picker) instead of keeping a light grey border.\n" +
        "• Fixed misaligned percent-column tables in the Options dialog at some window widths, and fine-tuned the position of the start page settings gear and version line.";

    private const string Zh_1_0_6_2 =
        "• 远程协助主机列表支持逐台隐藏：每台自己的主机旁都有“隐藏 / 显示”按钮，可单独决定是否对其他 ERP 用户隐藏（隐藏后其他用户包括管理员都看不到这台主机，自己始终可见并显示“已对他人隐藏”标记）；“选项 → 通用”里原有的全局“对其他用户隐藏我的主机”开关已移除。\n" +
        "• 远程主机状态改为醒目的 online / offline 文字（在线绿色、离线灰色），离线主机不再提供连接；点击“注册此电脑”后无论成功、已注册还是失败都会弹出提示框。\n" +
        "• 主机卡片不再拉满整行，最大宽度收窄并靠左排列；NAS 文件夹快捷方式仍按窗口宽度平铺。\n" +
        "• NAS 文件夹快捷方式优先使用本机已有的 Windows 凭据打开，本机没有可用凭据或连接失败时再向 ERP 获取当前账号同步到 NAS 的凭据自动登录（旧版服务端不支持该接口时仍直接打开）。\n" +
        "• 首次启动的主窗口默认大小调整为主屏宽度的 75%、高度的 87.5%，仅当算出的尺寸小于最小窗口（900×600）时才最大化。\n" +
        "• 邮件写信窗口新增右键菜单：粘贴、清空正文、清空附件、存为草稿；ERP 工作区的“在浏览器中打开”按钮改用地球图标。";

    private const string En_1_0_6_2 =
        "• Remote assistance hosts can be hidden individually: every host of your own now has its own Hide / Show button (hidden hosts disappear for other ERP users, including admins, while you always see them with a Hidden from others marker); the global Hide my hosts from other users option under Options > General is removed.\n" +
        "• Host status is now shown as bold online / offline text (green when online, grey when offline), and offline hosts can no longer be connected; Register this PC now shows a notice whether it succeeded, was already registered or failed.\n" +
        "• Host cards no longer stretch across the whole window: they are capped at a narrower width and left-aligned, while NAS folder shortcuts still fill the window.\n" +
        "• NAS folder shortcuts now try existing Windows credentials first and fall back to the signed-in ERP account's NAS-synced credentials to connect automatically when none are available or the first attempt fails (older servers still open the folder directly).\n" +
        "• On first launch the main window now opens at 75% of the primary screen width and 87.5% of its height, and is maximized only when that falls below the 900×600 minimum.\n" +
        "• Mail Compose gains a right-click menu: Paste, Clear body, Clear attachments and Save as draft; the ERP workspace's Open in browser button now uses a globe icon.";

    private const string Zh_1_0_6_1 =
        "• REMOTE 工作区新增“NAS 文件夹”快捷方式区：按当前 ERP 账号权限列出可访问的 NAS 文件夹，点击后直接以 SMB 在文件资源管理器中打开；打开前按本机 IP 自动选择服务器配置的 NAS 访问地址（公司网段使用局域网地址，其它网络使用 WireGuard 地址），访问失败时给出提示并可重试。\n" +
        "• 修复自己的电脑后面仍显示“连接”按钮的问题：本机行改为标注“此电脑”且不再提供连接按钮。远程协助引擎升级至 1.0.0.4，修复 getId 指令大小写兼容问题，主机服务未上报本机 ID 时直接从 BkRemote 运行时读取，并移除远程打印驱动适配器。\n" +
        "• “选项 → 通用”新增“双击托盘图标打开”设置：可指定双击托盘图标时直接打开 ERP / PDF / PIC / 2D / 3D / EMAIL / REMOTE 中的一个工作区，全部不选则显示主窗口；该设置随云端配置同步。\n" +
        "• 启动页在“打开”下方新增“最小化”按钮，安装远程协助组件后还有“REMOTE”按钮，可直接进入远程协助工作区。\n" +
        "• 邮件：附件新增“另存为”和“全部另存为”（选择一个文件夹后逐个保存，同名文件自动编号）；“写信”移入邮件功能区；写信窗口的附件列表移到“发送”按钮上方并以高亮框显示，避免漏看附件。\n" +
        "• 文件类型图标换用新配色：PDF 保持玫红，CAD / DWG / DXF 分别改为宝石红、红橙和橙色，STEP 改为蓝色，BK3D 改为棕色配金色点缀。";

    private const string En_1_0_6_1 =
        "• The REMOTE workspace adds a NAS folders shortcut section: folders the signed-in ERP account may access are listed, and clicking one opens it over SMB in File Explorer; the NAS address is chosen automatically from the server-side address list for this PC's IP (LAN address on the office subnet, WireGuard address elsewhere), with a notice and retry when access fails.\n" +
        "• Fixed this PC still showing a Connect button: the local row is marked This PC and no longer offers Connect. The remote assistance engine is raised to 1.0.0.4, which accepts getId case-insensitively, reads the local ID straight from the BkRemote runtime when the host service does not report one, and drops the remote printer driver adapter.\n" +
        "• Options > General gains Double-click tray icon opens: choose one workspace (ERP / PDF / PIC / 2D / 3D / EMAIL / REMOTE) to open directly on a tray double-click, or leave all unchecked to show the main window; the choice syncs with cloud settings.\n" +
        "• The start page adds a Minimize button below Open and, when the remote assistance component is installed, a REMOTE button that opens the remote workspace directly.\n" +
        "• Mail: attachments gain Save as and Save all as (pick a folder once and files are saved into it with numbered names when they clash); Compose moves into the mail ribbon; attachments in the compose window now sit above Send in a highlighted box so they are not overlooked.\n" +
        "• File type icons use a new palette: PDF stays rose red, CAD / DWG / DXF become ruby, red-orange and orange, STEP becomes blue, and BK3D becomes brown with a gold accent.";

    private const string Zh_1_0_6_0 =
        "• 安装与升级时自动清理旧安装程序留下的注册表项和系统文件夹文件：移除旧版文件关联 BkCad.STP / BkCad.IGS（含 .stp / .step / .igs / .iges 的旧 ProgID 与注册表键）、仍指向 BkCad 的旧默认打开方式、安装目录中多余的非中文语言资源目录与 WebView2 XML 文档、早期版本放在安装目录根部的隧道 / 远程引擎文件，以及旧版远程协助运行时 %ProgramData%\\BkCad\\Remote\\runtime；保留 WireGuard 隧道配置、远程主机状态与日志、BkRemote 配置及用户设置。\n" +
        "• 安装足迹大幅精简：主程序文件按目录合并为 MSI 组件（每个目录一个组件），注册表组件登记由数千项降到约 70 项；安装包只携带简繁中文附属资源；.stp 与 .step 共用 BkCad.STEP，.igs 与 .iges 共用 BkCad.IGES。\n" +
        "• 远程协助运行时改为解压到 <安装目录>\\Remote\\runtime，不再写入系统数据目录；完整卸载或取消远程组件时随 Remote 目录一并删除。远程协助引擎版本升至 1.0.0.3，升级时自动替换。";

    private const string En_1_0_6_0 =
        "• Installing or upgrading now cleans up registry entries and system-folder files left by older installers: legacy file associations BkCad.STP / BkCad.IGS (including the old ProgIDs and keys for .stp / .step / .igs / .iges), default handlers that still point to BkCad, unused non-Chinese satellite resource folders and WebView2 XML documentation in the install folder, pre-folder tunnel / remote engine files at the install root, and the old remote runtime under %ProgramData%\\BkCad\\Remote\\runtime; WireGuard tunnel configs, remote state and logs, BkRemote config and user settings are kept.\n" +
        "• Much smaller installation footprint: app files are grouped into one MSI component per directory, cutting Windows Installer component registrations from thousands to about 70; only Simplified and Traditional Chinese satellite resources are packaged; .stp and .step share BkCad.STEP, while .igs and .iges share BkCad.IGES.\n" +
        "• The remote assistance runtime is now extracted to <InstallFolder>\\Remote\\runtime instead of the system data folder, and is removed together with the Remote folder on a full uninstall or when the remote feature is cleared. The remote assistance engine version is raised to 1.0.0.3 and is replaced automatically on upgrade.";

    private const string Zh_1_0_5_24 =
        "• 远程协助客户端精简：被控端不再出现 BkRemote 托盘图标与 RustDesk 客户端界面（隐藏托盘与停止服务项，隐藏设置、安全、网络、服务器、代理、WebSocket、远程打印机与账号密码登录页面，去掉帮助卡片、Powered by 与用户名显示）；连接窗口工具栏隐藏摄像头、终端、TCP 隧道、语音通话、系统密码、发送剪贴板按键、切换控制方向、截屏、键盘设置、录制与提权按钮，主界面隐藏发现与分组面板、只保留最近与收藏标签页，并禁止自动更新、局域网发现与修改远端配置。文件传输、剪贴板和键鼠控制保留，远程音频回传关闭（查看端默认静音，被控端禁止音频采集）。\n" +
        "• 修复未最大化的远程会话窗口在移动鼠标时远端桌面跟着滚动或偏移的问题：连接前把查看端配置改为适应窗口（adaptive）与滚动条模式，并保留已有的其它连接设置；每次连接仍使用独立的 BkRemote 窗口。\n" +
        "• 标题栏设置齿轮移到右侧主题图标旁边，所有工作区保持一致（窗口较窄时隐藏）；标题栏左侧快捷按钮区不再重复放置“选项”按钮，工具菜单末尾的“选项...”保留。\n" +
        "• 远程协助引擎版本升至 1.0.0.2，安装或升级 BkCad 时会自动停止旧服务并替换 BkRemote 运行时。";

    private const string En_1_0_5_24 =
        "• Trimmed the remote assistance client: the controlled PC no longer shows a BkRemote tray icon or the RustDesk client UI (the tray and stop-service items are hidden, and the settings, security, network, server, proxy, WebSocket, remote printer and account-password login pages, help cards, powered-by badge and user name display are removed); the connection toolbar hides camera, terminal, TCP tunnelling, voice call, OS password, send-clipboard-keystrokes, switch sides, screenshot, keyboard settings, recording and elevation buttons, the home screen hides discovery and group panels and keeps only Recent and Favorites tabs, and auto-update, LAN discovery and remote config modification are disabled. File transfer, clipboard and keyboard/mouse control stay enabled, while remote audio return is turned off (the viewer starts muted and the host refuses audio capture).\n" +
        "• Fixed the remote desktop scrolling or shifting when the mouse moves in a non-maximized session window: the viewer configuration now uses adaptive view and scrollbar mode before each connection while keeping other existing connection settings; every connection still opens in its own BkRemote window.\n" +
        "• The settings gear in the title bar now sits on the right, beside the theme icon, in every workspace (hidden in narrow windows); the duplicate Options quick button was removed from the left quick-access group, while Options... in the Tools menu remains.\n" +
        "• The remote assistance engine version is raised to 1.0.0.2, so installing or upgrading BkCad stops the old service and replaces the BkRemote runtime.";

    private const string Zh_1_0_5_23 =
        "• 云端配置改为只在手动点击时上传或下载：只有点击“上传本地设置到云端”才会把本机设置保存到云端，只有点击“下载云端设置”才会从云端读取配置；登录 ERP、启动程序和平时修改设置都不再自动上传或下载，避免把刚保存的邮箱账号、翻译快捷键等本机设置覆盖掉。\n" +
        "• 云端配置补全全部设置项：通用设置、主题、语言、快捷键、截屏翻译与在线翻译设置、打印默认设置、功能模块与托盘工具开关、邮箱账号（含邮箱密码）、邮件偏好与附件下载文件夹、邮件本地存储文件夹与上限、3D 设置以及远程协助“隐藏我的主机”偏好都会上传；在其它电脑登录同一账号后手动下载即可恢复，并兼容旧版云端数据中缺少密码或附件文件夹的情况。\n" +
        "• 远程协助改为独立的 BkRemote 会话窗口：每次连接打开一个单独窗口（保留其自带的工具栏与全屏支持），可同时连接多台电脑，不再嵌入 BkCad 内部。\n" +
        "• 安装向导所有页面统一为 640×370 并带 BkCad 横幅，切换步骤时窗口大小不再变化；从 1.0.5.18 升级时，如果 Remote 组件因旧版默认未勾选而被记录为不安装且内置 WireGuard 隧道引擎仍为安装状态，会恢复为默认勾选（组件选择页中仍可取消）。\n" +
        "• 修复在线翻译窗口结果卡片在引擎返回超长单行文本时不换行、撑宽窗口或超出卡片的问题：长文本现在在卡片内自动折行，标题与语言标签空间不足时自动隐藏语言标签。\n" +
        "• 修复远程协助工作区不显示主机、点击“注册此电脑”无反应的问题（连接与应答超时被错误初始化为 0），本机在主机列表中照常显示在线并标注“此电脑”、不再显示连接按钮。\n" +
        "• 修复安装或升级时在注册内置服务（如 InstallTunnelService）阶段报错 1721、安装回滚的问题：相关自定义操作改用 Windows Installer 解析的完整可执行文件路径。";

    private const string En_1_0_5_23 =
        "• Cloud configuration is now uploaded or downloaded only when you click the buttons: Upload local settings to cloud saves this PC's settings to the cloud, and Download cloud settings reads the cloud copy; signing in to ERP, starting the app and changing settings no longer sync automatically, so saved mailbox accounts, translation hotkeys and other local settings are no longer overwritten.\n" +
        "• All settings are now included in the cloud configuration: general settings, theme, language, hotkeys, screen and online translation settings, plot defaults, module and tray tool switches, mail accounts (including mailbox passwords), mail preferences and attachment download folder, mail local storage folder and limits, 3D settings and the remote assistance Hide my hosts preference are uploaded, and a manual download restores them on another PC; cloud data saved by older versions without passwords or the attachment folder is handled safely.\n" +
        "• Remote assistance sessions now open in standalone BkRemote windows: each connection gets its own window with the viewer's toolbar and fullscreen support, and several computers can be connected at once instead of embedding the remote desktop inside BkCad.\n" +
        "• Every installer wizard page now uses the same 640x370 size with the BkCad banner, so the window no longer changes size between steps; when upgrading from 1.0.5.18, if the Remote component was recorded as not installed because older setup left it unchecked while the built-in WireGuard tunnel engine is still installed, Remote is restored to selected by default (it can still be cleared on the feature page).\n" +
        "• Fixed long single-line translation results inflating the online translation window or overflowing their result cards: long text now wraps inside the card, and the language label is hidden when the card header runs out of room.\n" +
        "• Fixed the remote assistance workspace showing no hosts and \"Register this PC\" doing nothing (connect and reply timeouts were initialised to zero); this PC is shown online with a \"This PC\" badge and no Connect button.\n" +
        "• Fixed error 1721 and rollback at the built-in service registration step during install or upgrade (such as InstallTunnelService): the related custom actions now use full executable paths resolved by Windows Installer.";

    private const string Zh_1_0_5_22 =
        "• 修复远程协助工作区不显示主机、点击“注册此电脑”无反应的问题：客户端访问内置远程协助服务的连接与应答超时被错误初始化为 0，导致主机查询和注册请求立即超时；现已恢复正常并补充回归测试。\n" +
        "• 远程协助主机列表会识别当前运行 BkCad 的这台电脑，照常显示在线状态并标注“此电脑”，不再显示连接按钮。";

    private const string En_1_0_5_22 =
        "• Fixed the remote assistance workspace showing no hosts and \"Register this PC\" doing nothing: the client's connect and reply timeouts for the built-in remote assistance service were initialised to zero, so host queries and registration requests timed out immediately; they are now initialised correctly and covered by a regression test.\n" +
        "• The remote host list now recognises the computer running BkCad, shows its online status with a \"This PC\" badge and omits its Connect button.";

    private const string Zh_1_0_5_21 =
        "• 修复安装或升级时在注册内置服务（如 “InstallTunnelService”）阶段报错 1721、安装回滚的问题：安装程序调用隧道引擎与远程协助引擎宿主程序时，改由 Windows Installer 解析已安装文件的完整路径（此前只写了相对路径，在部分电脑上无法启动程序）；同时修正了停止/卸载服务、清理引擎目录与版本登记等安装自定义操作的可执行文件路径。";

    private const string En_1_0_5_21 =
        "• Fixed error 1721 and rollback when installing or upgrading, reported at the step that registers the built-in services (such as InstallTunnelService): the installer now lets Windows Installer resolve the full path of the installed tunnel engine and remote assistance engine host executables instead of relying on a relative path that failed to start on some PCs; executable paths in the stop/uninstall service, engine folder cleanup and version marker custom actions are corrected as well.";

    private const string Zh_1_0_5_20 =
        "• 安装向导新增 WireGuard 冲突提示：在“自定义安装”（组件选择）页点击“下一步”（或维护模式点击“修复”）时，安装程序会先扫描本机；若发现安装隧道引擎时将停止并移除的外部 WireGuard 隧道服务（与本机 BkCad 隧道同名或 IP 网段重叠），会先列出这些服务并请求确认，可单击“返回上一步”取消勾选“内置 WireGuard 隧道引擎”或取消安装，确认后才会继续安装。只移除冲突的系统服务，不删除外部配置文件，也不卸载 WireGuard 客户端本身；静默安装不弹提示，仍按原方式在安装时处理冲突。\n" +
        "• 安装向导的“自定义安装”（组件选择）窗口已放大，组件说明可以完整显示、不再被截断，并换上 BkCad 横幅；可选组件名称后显示各自的版本号（内置 WireGuard 隧道引擎、内置远程协助引擎），组件树默认展开。\n" +
        "• 内置远程协助引擎改为默认勾选（仍须与内置 WireGuard 隧道引擎一同安装）；组件说明改为用于远程控制电脑，例如在家中远程控制公司的电脑，或从公司反向控制家中的电脑。\n" +
        "• 安装程序按微软 UAC 规范声明需要管理员权限：启动安装时由 Windows 弹出标准的 UAC 提权提示（普通用户需输入管理员凭据），确认页的“安装”按钮带盾牌图标；不再用自定义启动条件拦截界面。";

    private const string En_1_0_5_20 =
        "• The installer now warns about WireGuard conflicts: when Next is clicked on the Customize (feature selection) dialog (or Repair in maintenance mode), setup first scans this PC and, if it finds external WireGuard tunnel services that installing the tunnel engine will stop and remove (same name or overlapping IP subnet as the BkCad tunnel for this PC), lists them and asks for confirmation; click Back to clear the Built-in WireGuard tunnel engine check box or cancel setup instead, and nothing is stopped or removed. Only the conflicting system services are removed; external configuration files and the WireGuard client itself are not touched. Silent installs show no prompt and still resolve conflicts during installation as before.\n" +
        "• The installer's Customize (feature selection) dialog is enlarged so component descriptions are shown in full without clipping, with a BkCad banner; optional components show their own version numbers (Built-in WireGuard tunnel engine, Built-in remote assistance engine) and the feature tree starts expanded.\n" +
        "• The built-in remote assistance engine is now selected by default (it still requires the built-in WireGuard tunnel engine), and its description now explains that it is for controlling computers remotely, for example controlling the office PC from home or the home PC from the office.\n" +
        "• The installer declares administrator rights the standard UAC way: Windows shows its normal UAC elevation prompt when setup starts (standard users are asked for administrator credentials) and the Install button on the confirmation page carries the shield icon, instead of a custom launch condition blocking the UI.";

    private const string Zh_1_0_5_19 =
        "• 安装向导的“自定义安装”（组件选择）窗口已放大，组件说明可以完整显示、不再被截断，并换上 BkCad 横幅；可选组件名称后显示各自的版本号（内置 WireGuard 隧道引擎、内置远程协助引擎），组件树默认展开。\n" +
        "• 内置远程协助引擎改为默认勾选（仍须与内置 WireGuard 隧道引擎一同安装）；组件说明改为用于远程控制电脑，例如在家中远程控制公司的电脑，或从公司反向控制家中的电脑。\n" +
        "• 安装程序按微软 UAC 规范声明需要管理员权限：启动安装时由 Windows 弹出标准的 UAC 提权提示（普通用户需输入管理员凭据），确认页的“安装”按钮带盾牌图标；不再用自定义启动条件拦截界面。";

    private const string En_1_0_5_19 =
        "• The installer's Customize (feature selection) dialog is enlarged so component descriptions are shown in full without clipping, with a BkCad banner; optional components show their own version numbers (Built-in WireGuard tunnel engine, Built-in remote assistance engine) and the feature tree starts expanded.\n" +
        "• The built-in remote assistance engine is now selected by default (it still requires the built-in WireGuard tunnel engine), and its description now explains that it is for controlling computers remotely, for example controlling the office PC from home or the home PC from the office.\n" +
        "• The installer declares administrator rights the standard UAC way: Windows shows its normal UAC elevation prompt when setup starts (standard users are asked for administrator credentials) and the Install button on the confirmation page carries the shield icon, instead of a custom launch condition blocking the UI.";

    private const string Zh_1_0_5_18 =
        "• 新增内置 WireGuard 隧道引擎：安装包新增“内置 WireGuard 隧道引擎”可选组件（默认勾选），由 BKTunnelManager 服务驱动 WireGuard 内核建立公司网络隧道，无需另行安装 WireGuard 客户端；在 ERP 工作区勾选“记住我”登录后自动登记本机、获取配置并连接，隧道断开时自动重新获取配置恢复；各工作区“工具”菜单提供“获取本机 WireGuard 配置”“重新连接 BkCad WireGuard 隧道”“断开 BkCad WireGuard 隧道”；安装或升级隧道引擎时会先清理与本机 BkCad 隧道同名或 IP 网段冲突的外部 WireGuard 隧道服务（不删除外部配置文件，也不会接管其他外部隧道）；BkCad 的隧道服务统一以 BK 开头（BKTunnelManager 与 BKTunnel$<隧道名>）。\n" +
        "• 新增内置远程协助组件（安装包可选组件，须与隧道引擎一同勾选，使用独立版本号）：随包安装随 Windows 启动的 BKRemoteHost 服务，并在 BkCad 中增加 REMOTE 工作区；标题栏模式切换、托盘菜单、启动页入口和“选项 → 通用”的模块开关仅在安装该组件后出现。REMOTE 工作区列出“我的主机”和“其他用户的主机”：自己的主机可直接远程控制；控制他人的主机必须由对方在目标电脑上点击“允许控制”（也可仅允许查看或拒绝）；Linux 等无法远控的主机有标记且不能连接；IT 管理员可编辑主机（重命名、备注、启用或停用远程控制）；远程桌面显示在 BkCad 内部，会话栏可返回主机列表或断开连接。\n" +
        "• “选项 → 通用”的远程协助设置可勾选“对其他用户隐藏我的主机”：隐藏后其他用户（包括管理员）都看不到你名下的主机，自己始终可见，该设置与 ERP 服务器同步。\n" +
        "• 在线翻译与截屏翻译改为按 ERP 账号授权：需在 ERP 工作区勾选“记住我”登录，可用引擎由公司服务端按账号下发，未开通翻译服务的账号会提示联系管理员开通。";

    private const string En_1_0_5_18 =
        "• New built-in WireGuard tunnel engine: the installer offers an optional Built-in WireGuard tunnel engine component (selected by default) that drives the WireGuard kernel through the BKTunnelManager service to bring up the company network tunnel, so no separate WireGuard client is needed; signing in to the ERP workspace with Remember me registers this PC, fetches its configuration and connects automatically, and a dropped tunnel re-provisions itself; the Tools menu of every workspace offers Get WireGuard config for this PC, Reconnect BkCad WireGuard tunnel and Disconnect BkCad WireGuard tunnel; installing or upgrading the engine first removes external WireGuard tunnel services whose name or IP subnet conflicts with BkCad's tunnels (their config files are kept and other external tunnels are never adopted); BkCad's tunnel services all start with BK (BKTunnelManager and BKTunnel$<tunnel>).\n" +
        "• New built-in remote assistance component (optional installer component that requires the tunnel engine and has its own version): it installs the auto-start BKRemoteHost service and adds the REMOTE workspace to BkCad; the title bar mode switch, tray entry, start page button and the Options > General module switch appear only when the component is installed. The REMOTE workspace lists My hosts and Other users' hosts: your own hosts can be controlled directly, while controlling another user's host requires that user to click Accept on the target PC (view-only or deny are also offered); hosts that cannot be controlled (such as Linux) are marked and cannot be connected; IT administrators can edit hosts (rename, note, enable or disable remote control); the remote desktop is shown inside BkCad, with Back to host list and Disconnect in the session bar.\n" +
        "• The Remote assistance section of Options > General offers Hide my hosts from other users: hidden hosts are invisible to other users (including administrators) while remaining visible to their owner, and the preference is synced with the ERP server.\n" +
        "• Online translation and screen translation are now authorized per ERP account: sign in to the ERP workspace with Remember me; the available engines are supplied by the company server for the account, and accounts without the translation service are told to contact the administrator.";

    private const string Zh_1_0_5_17 =
        "• 新增在线翻译窗口（默认快捷键 Ctrl+Alt+T，可在“选项 → 翻译”中更改）：可选择必应网页翻译、微软翻译、讯飞机器翻译、豆包翻译中的一个或多个引擎并排对比译文；目标语言可选“自动”（中文译英文、其余译中文）或 32 种语言；勾选引擎后自动翻译，每个引擎的结果卡片可单独复制，窗口随卡片增多自动加宽。\n" +
        "• 新增截屏翻译（默认快捷键 Alt+D，可在“选项 → 翻译”中更改）：框选屏幕区域后识别并翻译其中的文字，译文浮动显示在原选区内，支持复制与滚轮滚动；必应 / 微软 / 讯飞引擎在本机用 PP-OCRv6 识别文字后调用公司翻译服务，豆包引擎由服务端直接识别并翻译。\n" +
        "• 翻译功能使用 ERP 工作区勾选“记住我”登录后的账号调用公司 ERP 服务器的翻译接口，各引擎的可用状态与凭据由服务器统一管理；翻译页新增默认引擎、默认目标语言、最小字号与两个快捷键设置，并随配置漫游同步；“选项 → 通用”的模块开关新增“截屏翻译”，托盘菜单与启动页新增“截屏翻译”“在线翻译”入口。\n" +
        "• ERP 工作区登录后自动获取本机 WireGuard 配置：本机首次登录时自动在 ERP 中登记为 WireGuard 设备并取得 IP 与配置文件（保存到 %AppData%\\BkCad\\wireguard\\<设备名>.conf）；已登记的电脑直接复用原设备与配置，旧设备按其 WireGuard 隧道名自动关联。各工作区“工具”菜单新增“获取本机 WireGuard 配置”，可手动重新获取。\n" +
        "• 3D：提升点选与旋转时的交互流畅度（拾取改用索引结构，旋转等交互帧复用 GPU 边线数据）；STEP 装配体再次打开时复用已缓存的网格，打开更快；读取 STEP 装配体期间逐步显示预览，在精确几何生成完成前即可看到模型。";

    private const string En_1_0_5_17 =
        "• New Online translation window (default shortcut Ctrl+Alt+T, changeable under Options > Translate): pick one or more of Bing web translate, Microsoft Translator, Xfyun machine translation and Doubao translate to compare the results side by side; the target language can be Auto (Chinese to English, anything else to Chinese) or any of 32 languages; selected engines translate straight away, every engine's result card has its own Copy button, and the window widens as cards are added.\n" +
        "• New Screen translate (default shortcut Alt+D, changeable under Options > Translate): drag over an area of the screen to recognize and translate its text, with the translation floating in place over the selection, scrollable and copyable; Bing / Microsoft / Xfyun recognize the text locally with PP-OCRv6 and call the company translation service, while Doubao recognizes and translates on the server.\n" +
        "• Translation uses the account signed in to the ERP workspace with Remember me to call the company ERP server's translation API; engine availability and credentials are managed on the server; the Translate page adds the default engine, default target language, minimum font size and the two shortcuts, all roaming with cloud settings; Options > General gains a Screen translate module switch, and the tray menu and start page offer Screen translate and Online translation.\n" +
        "• Signing in to the ERP workspace now fetches this PC's WireGuard configuration automatically: on first sign-in the PC is registered as an ERP WireGuard device and receives an IP address and configuration file (saved to %AppData%\\BkCad\\wireguard\\<device>.conf); already registered PCs reuse their device and configuration, and old devices are matched by their WireGuard tunnel name. The Tools menu of every workspace gains Get WireGuard config for this PC to fetch it again by hand.\n" +
        "• 3D: smoother picking and rotation (indexed picking and GPU edge data reused on interactive frames); STEP assemblies reopen faster by reusing cached meshes, and loading a STEP assembly shows a progressive preview of the model before the exact geometry finishes building.";

    private const string Zh_1_0_5_16 =
        "• 邮件工作区：改为本地优先显示，后台按设定间隔（默认 15 分钟，可在“选项 → 邮箱”修改）增量同步新邮件；首次同步只下载每个文件夹最近若干封，界面只显示保存在本机的邮件；超出本地存储上限时只删除最早的本地副本并记下同步位置，不会重新下载。宽窗口下列表与右侧预览并排显示（列表只显示主题，可拖动调整列表宽度并记住），未选择邮件时预览区显示占位提示；邮件改为单封显示，移除会话聚合与“归档或删除后打开下一会话”设置；HTML 邮件在禁止脚本的沙盒中按发件人原始排版显示，支持内嵌 cid 图片和远程图片。\n" +
        "• 3D 功能区将原“编辑 / 测量 / 视图 / 装配”四个选项卡合并为单个“主页”（11 个面板），不再显示标签栏，工具栏上保留收起 / 展开箭头，收起后仍显示可点击的细条；PIC 功能区将“视图”页的 4 个缩放命令并入“主页”的“缩放”面板，同样改为单页并保留工具栏上的收起 / 展开箭头。\n" +
        "• PIC：修复“编号”图标空白（SVG 解析未支持 x1、x2、y1、y2 这类带数字的属性名，同时也修复了分享、计算器、显示器等线条图标）；默认颜色改为红色，色板颜色改为不透明；画布周围改用与白色画布明显区分的灰色背景（适配深色主题）。\n" +
        "• 快捷键整理：PIC、PDF、邮件工作区移除标题栏菜单、功能区和帮助中不生效或冗余的快捷键标注及键盘绑定，只保留实际可用的快捷键（如 PIC / PDF 的 Ctrl+Tab 切换窗口、PIC 中键平移）；2D 改为仅中键双击缩放范围，其他键双击不再触发打开对象；3D 中键拖动旋转视图，快捷键对话框只列实际支持的操作并完整中文化。\n" +
        "• “选项 → 通用”新增“云同步”区，提供“同步云端设置”和“上传本地设置到云端”按钮；2D、3D、PIC、PDF 的工具菜单统一加入“上传本地配置到云端”“下载云端配置”；邮箱同步间隔与首次下载封数等设置一并随配置漫游。\n" +
        "• PDF：测量默认单位改为毫米（mm）；修复点击多级子菜单项后焦点跳到其他窗口再跳回的问题，命令执行前把前台交还给 BkCad 窗口。\n" +
        "• 修复自绘滚动面板（如快捷键窗口）的内容高度与滚动条布局，长内容可正常滚动且底部按钮不再被遮挡。";

    private const string En_1_0_5_16 =
        "• Mail workspace: the message list now reads from the local store while a background loop downloads new mail at the configured interval (default 15 minutes, under Options > Email); the first sync downloads only the newest configured messages of each folder and the window shows only messages saved on this computer; when the local size limit is reached the oldest local copies are deleted while a per-folder watermark keeps them from being downloaded again. On wide windows the list and a right-hand preview sit side by side (rows show only subjects, the divider drags and the list width is remembered) with an empty-preview hint; messages open one at a time, so conversation grouping and the Open the next conversation after archiving or deleting option are removed; HTML mail renders with the sender's original layout and images in a script-blocked sandbox, including inline cid images and remote images.\n" +
        "• The 3D ribbon merges the Edit / Measure / View / Assembly tabs into one Home page with 11 panels; the single-tab ribbon hides the tab strip and keeps the collapse / expand arrow on the toolbar, collapsing to a slim clickable bar. PIC merges the four View tab zoom commands into the Home page's Zoom panel, also as a single page with the toolbar collapse / expand arrow.\n" +
        "• PIC: fixed the blank Number tool icon (SVG parsing ignored numeric attribute names such as x1, x2, y1 and y2, which also fixes the Share, Calculator and Monitor line icons); the default colour is now red and palette colours are opaque; the canvas is framed by a grey backdrop that clearly separates it from a white picture (dark theme included).\n" +
        "• Shortcut cleanup: the PIC, PDF and Mail title menus, ribbons and help no longer show or bind shortcuts that do nothing, keeping only working keys (such as Ctrl+Tab to cycle windows in PIC and PDF, and middle-drag to pan in PIC); 2D now zooms to extents only on a middle-button double-click and other double-clicks no longer open objects; in 3D a middle-button drag orbits the view, and the keyboard-shortcuts dialog lists only supported inputs with a full Chinese translation.\n" +
        "• Options > General gains a Cloud sync section with Sync cloud settings and Upload local settings to cloud buttons; the Tools menus of 2D, 3D, PIC and PDF all offer Upload local config to cloud and Download cloud config; the mail sync interval and initial download count roam with the rest of the settings.\n" +
        "• PDF: measurement now defaults to millimetres (mm); fixed focus jumping to another window and back after choosing a nested menu item — the foreground returns to the BkCad window before the command runs.\n" +
        "• Fixed the layout of custom scrolling panels (such as Keyboard shortcuts): tall content scrolls properly and the footer buttons are no longer covered.";

    private const string Zh_1_0_5_15 =
        "• 安装包内置的 .NET 运行时升级到最新的 .NET 10.0.16（修复 1.0.5.14 误带旧版 10.0.8 的问题），并统一使用 .NET 10 SDK 10.0.405 构建；安装包继续自带完整运行时，安装 BkCad 无需另外安装 .NET。\n" +
        "• 本版同时包含 1.0.5.14 的全部更新：3D 质量属性材料下拉框与“自定义密度”（g/cm³）并即时重算质量、重心和惯性；修复对话框与弹出菜单圆角；修复新建图片等表单输入框，默认 1024 × 768 且可直接输入长宽。";

    private const string En_1_0_5_15 =
        "• The .NET runtime bundled in the installer is upgraded to the latest .NET 10.0.16 (1.0.5.14 shipped the older 10.0.8), and the build is unified on .NET 10 SDK 10.0.405; the installer still carries the full runtime, so BkCad needs no separate .NET installation.\n" +
        "• This release also includes all 1.0.5.14 changes: the Material drop-down and Custom density (g/cm³) option in 3D Mass Properties with immediate mass, centre of mass and inertia recalculation; rounded dialogs and pop-up menus; and the New Picture and form inputs (1024 × 768 defaults, editable width and height).";

    private const string Zh_1_0_5_14 =
        "• 3D 质量属性：材料改为下拉框，可直接选择预设材料，切换后立即按新材料密度重新计算质量、重心与惯性；材料右侧新增“自定义密度”按钮，弹出密度输入框（单位 g/cm³，校验为正数），输入后按自定义密度计算并自动显示为“自定义材料”；关闭对话框时材料修改作为一次可撤销操作保存。\n" +
        "• 修复自绘对话框和弹出菜单（消息框、确认框、输入框、颜色选择器、托盘菜单、命令搜索和提示框等）的圆角显示：圆角不再被方形窗口背景和裁剪破坏，四角透明并带圆角边框。\n" +
        "• 修复新建图片等表单对话框无法输入或看不到默认值的问题：输入框改用正确的默认高度，新建图片默认填入 1024 × 768 并自动聚焦，可直接修改长宽；缩放、旋转、文字、导出等对话框的输入框一并修复。";

    private const string En_1_0_5_14 =
        "• 3D Mass Properties: the material row is now a drop-down that lists the preset materials, and choosing one immediately recalculates mass, centre of mass and inertia for its density; a Custom density button beside it opens a density field in g/cm³ (validated as a positive number) and the row then shows Custom material while the mass follows the entered density; the material change is saved as one undoable edit when the dialog closes.\n" +
        "• Fixed rounding on the custom-drawn dialogs and popup menus (message and confirmation boxes, prompts, colour picker, tray menu, command search and tooltips): the rounded corners are no longer clipped by a square window background and now show transparent corners with a rounded border.\n" +
        "• Fixed inputs being uneditable or showing no default value in the New Picture and other form dialogs: edit boxes now get their proper default height, New Picture opens with 1024 × 768 filled in and focused so the size can be changed right away, and the resize, rotate, text and export dialogs are fixed by the same change.";

    private const string Zh_1_0_5_13 =
        "• 3D 功能区重新分区为编辑 / 测量 / 视图 / 装配：编辑页包含位置（居中到原点、一键对齐、绕 Z 轴旋转）、缩放（放大 ×25.4 英制转公制、缩小 ÷25.4 公制转英制、按比例缩放，均绕世界原点并可撤销）和外观；测量工具归入测量页，菜单新增“装配”并提供“评估”子菜单，编辑 / 测量 / 装配菜单与功能区一一对应。\n" +
        "• 3D 打开大文件：STEP / IGES 超过 60 MB 先确认，超过 200 MB 拒绝打开；打开前检查可用内存，不足时给出提示；读取提示显示“解析 / 生成几何”阶段、进度、已用时间与取消按钮，取消后保留原模型；STEP 直接从磁盘读取，减少内存占用。\n" +
        "• 2D、PIC、PDF 标题栏菜单补齐功能区命令：2D 新增绘图 / 修改 / 图层 / 插入 / 标注菜单并完善工具菜单；PDF 菜单按功能区选项卡分组并补齐中文翻译；PIC 工具菜单新增颜色、线宽和填充形状。\n" +
        "• 各工作区使用各自的淡彩主题色（标题栏、功能区、状态栏、窗口标签和模式切换按钮，适配浅色 / 深色主题）；同时打开多个主窗口时文档标题以不同底色区分；双击托盘图标恢复窗口后不再立刻被再次收进托盘。\n" +
        "• 起始页在启用 3D 模块时单独列出支持的 3D 格式（STEP/STP、IGES/IGS、STL、SLDPRT、X_T、BK3D、JSON）。\n" +
        "• 邮件：侧栏显示服务器上的自定义文件夹，可用行操作或拖动在文件夹间移动邮件；不再提供清空垃圾箱或永久删除，BkCad 绝不删除服务器上的邮件，垃圾箱只移动邮件并给出说明；邮箱账号可选择图标；邮件存放文件夹路径随配置漫游，可勾选“始终保留本地的文件夹路径”，云端路径与本机冲突时选择保留本地或使用云端，路径不可用时引导重新选择。";

    private const string En_1_0_5_13 =
        "• The 3D ribbon is regrouped into Edit / Measure / View / Assembly pages: Edit holds Position (center on origin, align to XY, rotate about Z), Scale (Magnify ×25.4 inch to millimetre, Shrink ÷25.4 millimetre to inch, Scale by Ratio, all about the world origin and undoable) and Appearance; the measure tools move to the Measure page, the menu bar gains an Assembly menu and an Evaluate submenu, and the Edit / Measure / Assembly menus mirror the ribbon.\n" +
        "• Opening large 3D files: STEP / IGES files over 60 MB ask for confirmation and files over 200 MB are refused; available memory is checked first with a clear message when it is too low; the reading notice shows Parsing / Transferring stages, progress, elapsed time and a Cancel button that keeps the current model; STEP is read straight from disk to use less memory.\n" +
        "• 2D, PIC and PDF title menus now cover every ribbon command: 2D gains Draw / Modify / Layer / Insert / Annotate menus and a fuller Tools menu; PDF menus are grouped by ribbon tab with complete Chinese translations; PIC Tools adds Colors, Stroke width and Fill shapes.\n" +
        "• Each workspace gets its own soft pastel theme colour (title bar, ribbon, status bar, window tabs and mode switcher, light and dark themes); with several main windows open each document title gets a different colour; restoring a window by double-clicking the tray icon no longer minimizes it straight back to the tray.\n" +
        "• The start page lists the supported 3D formats (STEP/STP, IGES/IGS, STL, SLDPRT, X_T, BK3D, JSON) on their own line when the 3D module is on.\n" +
        "• Mail: custom folders on the server appear in the sidebar and messages can be moved into and out of them by row actions or dragging; Empty Trash and permanent delete are gone, BkCad never deletes messages on the server, and Trash only moves mail with a clear note; accounts can pick an icon; the mail storage folder roams with cloud settings, an Always keep the local folder path option keeps this PC's path, conflicting cloud paths let you keep the local or use the cloud folder, and an unusable path prompts for another folder.";

    private const string Zh_1_0_5_12 =
        "• 起始页新增内更新：后台检查到新版本后在右上角显示“更新到 <版本>”按钮，直接从内网共享、公司服务器或 GitHub 依次尝试下载并启动安装；下载时显示进度，校验文件大小与 SHA-256，校验不通过自动换下一个下载点。\n" +
        "• 桌面双击、再次启动或拖入的 2D 图纸、PDF、图片和 3D 文件都进入现有主窗体的对应工作区以标签打开，同一文件切回已有标签，不再弹出一堆顶层窗口；仅显式“新建窗口”才创建新主窗口。启动窗口默认显示为主屏分辨率的 60%，只有 60% 小于最小窗口尺寸（900×600）时才最大化。\n" +
        "• 整理菜单与工具栏入口：同一功能最多保留菜单栏和工具栏各一个入口，2D / 邮件 / 图片 / 3D 功能区与菜单中重复的按钮已移除；去掉标题栏问号按钮；命令搜索弹窗和托盘右键菜单点击外部空白处自动关闭；更新“系统”主题与 ERP 首页图标。\n" +
        "• “选项 → 通用”新增托盘菜单工具开关：可分别隐藏托盘菜单中的截图、启用截屏翻译、在线翻译、记事本和计算器（只影响托盘菜单，启动页按钮仍可使用），并随配置漫游同步。\n" +
        "• 邮件页的显示密度、会话视图、归档或删除后打开下一会话、撤销发送时限与签名整合到“选项 → 邮箱”页，修改后立即作用于邮件页，邮件页内不再显示齿轮设置菜单；首次启动时自动导入旧版邮件页设置，这些偏好也随配置漫游同步。";

    private const string En_1_0_5_12 =
        "• The start page can now update in place: after a background check finds a newer release, an Update to <version> button appears at the top right; it downloads the installer from the intranet share, the company server and GitHub in that order and starts setup, showing progress and verifying size and SHA-256, falling back to the next source on failure.\n" +
        "• Double-clicking files on the desktop, launching BkCad again or dropping files now opens 2D drawings, PDFs, pictures and 3D models as tabs in the matching workspace of the existing main window, and reopening a file activates its tab instead of spawning extra top-level windows; only an explicit New window creates another main window. The initial window takes 60% of the primary screen and maximizes only when 60% is smaller than the minimum window size (900×600).\n" +
        "• Menu and toolbar entries are de-duplicated: each command keeps at most one menu-bar and one toolbar entry; repeated buttons were removed from the 2D, mail, picture and 3D ribbons and menus; the title-bar help button is gone; the command palette and tray menu close when clicking outside; the System theme and ERP home icons were refreshed.\n" +
        "• Options > General gains tray-menu tool switches: hide Screenshot, Enable screen translate, Online translation, Notepad and Calculator from the tray menu individually (the start page keeps its buttons and still opens them); the switches sync through cloud settings.\n" +
        "• Mail display density, conversation view, open next conversation after archiving or deleting, undo-send delay and signature now live on the Options > Email page and apply to the open mail page immediately; the gear settings menu is gone from the mail page, old mail-page settings are imported once, and these preferences sync through cloud settings.";

    private const string Zh_1_0_5_11 =
        "• “选项 → 常规”新增“模块”开关：可分别关闭 3D、PDF、PIC、MAIL、ERP 和截屏翻译；关闭后从标题栏模式切换、启动页、托盘菜单和文件打开中隐藏，并随配置漫游同步。选项对话框移除预留的空白 PDF 页。\n" +
        "• 邮件工作区新增“最近封数”设置（默认 100 封，范围 1–10000）：文件夹先列出最近 10 封，其余每批 10 封、间隔约 1 秒继续同步，大邮箱首屏更快；修复无字符集 GBK 邮件头的主题与发件人乱码；按主题搜索时自动补读旧邮件的主题。\n" +
        "• DXF/DWG 导入保留块参照的属性文字，并在打开后汇总提示未支持的实体、标注和图纸空间对象，不再静默遗漏。\n" +
        "• 修复残留 Config.Msi 导致安装/修复报 error 1926 的问题；托盘消息窗改用原生隐藏 Win32 窗口，避免最小化时抢占前台。全库异常统一写入日志 app.log，3D 重建与打开失败会记录并提示。";

    private const string En_1_0_5_11 =
        "• Options > General gains Modules switches: turn 3D, PDF, PIC, MAIL, ERP and screen translate off individually; a turned-off module leaves the title-bar switcher, the start page, the tray menu and file opening, and syncs through cloud settings. The reserved empty PDF page is removed from the Options dialog.\n" +
        "• The mail workspace adds Recent messages to read (default 100, range 1–10000): a folder lists its newest 10 messages first, then syncs the rest in batches of 10 about one second apart, so large mailboxes open faster; raw GBK mail headers decode correctly, and subject search reads older subjects when needed.\n" +
        "• DXF/DWG import keeps block attribute values as text and reports unsupported entities, dimensions and paper-space objects after opening instead of dropping them silently.\n" +
        "• Setup removes a stale Config.Msi before installing, fixing error 1926 during install or repair; the tray message window is a native hidden Win32 window so minimizing no longer steals the foreground. Errors across the app are written to app.log, and 3D rebuild or open failures are logged and reported.";

    private const string Zh_1_0_5_10 =
        "• “选项”对话框改为选项卡式，所有工作区（2D、3D、PDF、PIC、MAIL、ERP）统一入口，按 常规 / 主题 / 翻译 / 2D / 3D / 邮箱 分页，每页管理一组设置。\n" +
        "• 2D 页：交互与显示设置（双指滚动平移、光标下对象亮显、夹点大小、坐标系图标、命令行）以及“草图设置...”入口；3D 页：默认单位、图像质量和鼠标滚轮缩放方向；翻译页新增截屏翻译启用开关与快捷键设置；邮箱页可直接管理邮箱账号与本地存储。\n" +
        "• 3D 与其它工作区共用同一个设置对话框，不再使用单独的设置窗口。";

    private const string En_1_0_5_10 =
        "• The Options dialog is now tabbed and shared by every workspace (2D, 3D, PDF, PIC, MAIL, ERP), with General / Theme / Translate / 2D / 3D / Email pages that each own one group of settings.\n" +
        "• 2D page: interaction and display settings (two-finger scroll panning, highlight objects under the cursor, grip size, coordinate system icon, command line) plus the Drafting settings... button; 3D page: default units, image quality and mouse wheel zoom direction; Translate page gains the screen translate switch and shortcut; Email page manages mailbox accounts and local storage directly.\n" +
        "• 3D shares the same Options dialog with the other workspaces instead of a separate settings window.";

    private const string Zh_1_0_5_9 =
        "• 新增 ERP 工作区：标题栏模式切换最前面加入 ERP，在窗口内打开公司 ERP 网站（bkerp.cn）；在 ERP 页面勾选“记住我”登录后，客户端会取得登录会话用于配置漫游。\n" +
        "• 新增配置漫游：登录 ERP 后，设置、主题、语言、快捷键、截屏翻译开关、打印默认设置和邮箱账号自动同步到云端，在其它电脑登录同一账号即可恢复；启动时自动同步，修改后自动上传，ERP 工作区的“工具”菜单也可手动上传本地配置或下载云端配置。\n" +
        "• 启动页在“打开”与 EMAIL 之间新增 ERP 按钮，三个按钮同样大小、上下排列，点击直接进入 ERP 工作区。\n" +
        "• 标题栏模式切换顺序调整为 ERP / PDF / PIC / 2D / 3D / MAIL。\n" +
        "• 安装程序在升级前先关闭正在运行的 BkCad，不再出现文件被占用、需要重启的提示。";

    private const string En_1_0_5_9 =
        "• New ERP workspace: an ERP segment at the start of the title-bar mode switcher opens the company ERP site (bkerp.cn) in the window; after signing in on the ERP page with Remember me, the app receives the sign-in session for configuration roaming.\n" +
        "• New configuration roaming: once signed in to ERP, settings, theme, language, hotkey, the translate switch, plot defaults and mail accounts sync to the cloud automatically and are restored on another PC signed in to the same account; syncing runs at startup and uploads after changes, and the Tools menu of the ERP workspace can upload the local config or download the cloud config by hand.\n" +
        "• The launch page adds an ERP button between Open and EMAIL; the three buttons share one size in a stack and ERP opens the ERP workspace directly.\n" +
        "• The title-bar mode switcher is now ordered ERP / PDF / PIC / 2D / 3D / MAIL.\n" +
        "• Setup closes a running BkCad before upgrading, so the files-in-use restart prompt no longer appears.";

    private const string Zh_1_0_5_8 =
        "• 邮件工作区支持多个邮箱账号：“文件 → 账号设置...”打开账号管理，可添加、编辑、移除账号并设为当前，本地存放文件夹与大小上限由所有账号共用。\n" +
        "• 邮件页右上角的账号菜单列出所有账号，点击即可切换当前邮箱（只有一个账号时菜单保持不变）。";

    private const string En_1_0_5_8 =
        "• The mail workspace supports multiple mailbox accounts: File → Account settings... opens the account manager, where accounts can be added, edited, removed and made current, with the local storage folder and size limit shared by all accounts.\n" +
        "• The account menu at the top right of the mail page lists every account; clicking one switches the current mailbox (with a single account the menu stays as before).";

    private const string Zh_1_0_5_7 =
        "• 启动页新增 EMAIL 按钮：位于“打开”正下方，与“打开”同尺寸，点击直接进入 MAIL 邮件工作区。\n" +
        "• 启动页换新配色：打开、EMAIL、新建 PDF / DWG / 图片和四个辅助工具按钮分别使用淡彩底色、彩色图标徽章和同色文字，打开保持蓝色渐变主按钮，背景加入柔和渐变光晕；浅色与深色主题均已适配。";

    private const string En_1_0_5_7 =
        "• The startup page adds an EMAIL button directly below Open, the same size as Open, which opens the MAIL workspace right away.\n" +
        "• The startup page has a fresh colour scheme: Open, EMAIL, New PDF / DWG / picture and the four accessory tools each get tinted backgrounds, coloured icon badges and matching labels, Open stays the blue gradient primary button, and the backdrop gains soft gradient glows; both light and dark themes are covered.";

    private const string Zh_1_0_5_6 =
        "• MAIL 邮件工作区界面中文化，并新增与其它工作区一致的标题栏菜单（文件 / 编辑 / 视图 / 工具 / 帮助）和功能区工具栏（主页 / 视图）：可写信、回复、转发、切换文件夹、搜索、全选与全部标为已读，支持 Ctrl+N、Ctrl+F、F5 等快捷键。\n" +
        "• 未配置邮箱账号时直接进入邮件列表（空收件箱），不再显示账号提示或欢迎页；点击“写信”或账号设置会打开邮箱账号对话框。\n" +
        "• 邮箱账号设置新增“本地存储”：可指定本地邮件存放文件夹和大小上限（默认 10 GB，0 为不限制）；超出上限时只删除最早缓存的本地邮件副本，服务器上的邮件不受影响；修改存放文件夹时自动迁移已有账号数据与本地配置。";

    private const string En_1_0_5_6 =
        "• The MAIL workspace is now localized in Chinese and gets title-bar menus (File / Edit / View / Tools / Help) and a ribbon toolbar (Home / View) matching the other workspaces: compose, reply, forward, switch folders, search, select all and mark all as read, with Ctrl+N, Ctrl+F, F5 and other shortcuts.\n" +
        "• With no mailbox account set up, the workspace opens directly on the empty inbox list instead of an account prompt or welcome page; Compose or Account settings opens the mailbox account dialog.\n" +
        "• Mailbox account settings gain Local storage: choose the folder for local mail data and a size limit (default 10 GB, 0 for no limit). When the limit is exceeded, only the oldest locally cached message copies are deleted; messages on the mail server stay. Changing the folder migrates existing account data and local profile automatically.";

    private const string Zh_1_0_5_5 =
        "• 新增 MAIL 邮件工作区：标题栏模式切换在 PIC / PDF / 2D / 3D 之后增加 MAIL，内置基于 Puter Mail 的邮件界面，通过 IMAP 收件、SMTP 发件；在“文件 → 账号设置...”中填写邮箱地址与收发服务器，密码用 Windows 数据保护加密保存。\n" +
        "• 3D：评估 → 测量面板新增 9 个专用测量工具（点到点、点到线、点到面、线到线、线到面、面到面、半径、直径、角度），拾取时只选中对应类型的对象；点到面与线到面按面的法线方向计算距离。\n" +
        "• 修复最大化窗口恢复为普通窗口后，PDF 或图片仍按最大化时的尺寸排版、显示区中的内容跑到窗口之外不再居中的问题（2D、3D 窗口由同一处修复一并解决）。";

    private const string En_1_0_5_5 =
        "• New MAIL workspace: the title-bar mode switcher gains MAIL after PIC / PDF / 2D / 3D. The bundled mail app (based on Puter Mail) reads mail over IMAP and sends over SMTP; set the mailbox address and servers under File → Account settings... and the password is stored encrypted with Windows data protection.\n" +
        "• 3D: the Evaluate → Measure panel adds 9 dedicated measuring tools (point to point, point to line, point to face, line to line, line to face, face to face, radius, diameter, angle); picking only selects the matching entity types, and point-to-face and line-to-face distances are measured along the face normal.\n" +
        "• Fixed PDF and image content staying laid out at its maximized size after a maximized window is restored to normal, which pushed it out of the window instead of keeping it centered (2D and 3D windows are fixed by the same change).";

    private const string Zh_1_0_5_4 =
        "• 修复 2D 图纸中直径 / 半径标注的导入位置错误：此前会把部分图纸（如 S13 FRONT.dwg）的图形范围撑大，打开后整张图缩成一个点、只剩两条交叉的标注线。\n" +
        "• 2D：坐标远离原点的图纸放大后线条和圆弧显示更平滑。\n" +
        "• 2D：打开图纸时不再把 txt.shx、gbcbig.shx 等 SHX 字体误报为缺失字体（显示时本来就由内置字体替代）。\n" +
        "• 3D：装配体中选中一个部件时，其余部件真正以半透明显示。";

    private const string En_1_0_5_4 =
        "• Fixed diameter and radius dimensions importing with the wrong points, which stretched the drawing extents on some files (such as S13 FRONT.dwg) so the whole drawing collapsed to a point with only two crossing dimension lines visible.\n" +
        "• 2D: lines and arcs stay smooth when zooming into drawings far from the origin.\n" +
        "• 2D: txt.shx, gbcbig.shx and other SHX fonts are no longer reported as missing when opening a drawing (they are drawn with the substitute fonts).\n" +
        "• 3D: selecting one component of an assembly now makes the other components truly translucent.";

    private const string Zh_1_0_5_3 =
        "• 修复 PDF 打开后页面区域显示一片空白的问题。\n" +
        "• PDF：未嵌入的 Helvetica、Times、Courier 等标准 14 字体不再弹出“未嵌入字体”提示；其他未嵌入字体仍会提示实际使用的替代字体。";

    private const string En_1_0_5_3 =
        "• Fixed the PDF page area showing blank after opening a PDF.\n" +
        "• PDF: unembedded standard 14 fonts such as Helvetica, Times and Courier no longer raise the unembedded-font notice; other unembedded fonts still list the substitute font in use.";

    private const string Zh_1_0_5_2 =
        "• 界面全面现代化：应用标志改为矢量绘制（标题栏、启动页、关于与更新内容窗口），缩放不再发糊；图层管理器与特性面板的颜色色块改为矢量绘制。\n" +
        "• 新的自定义颜色选择器与统一风格的消息框：跟随浅色/深色主题，与各工作区圆角对话框外观一致。\n" +
        "• 界面字体统一为内置的思源黑体（Noto Sans SC），未安装该字体的电脑上 2D、3D、画图与 PDF 工作区也使用同一字体显示。\n" +
        "• 3D 装配体：在装配树中选中组件时，其余组件淡化显示；在绘图区点选面、边或顶点时，左侧装配树同步高亮对应部件并展开、滚动到可见位置。\n" +
        "• 3D 装配树新增“全部展开 / 全部折叠”按钮；子装配体也可以单独打开为零件窗口。\n" +
        "• 3D 功能区图标描边加粗并优化填充，与 2D、PDF 功能区一样清晰锐利。\n" +
        "• 修复截屏翻译第二次截屏时程序卡死退出的问题。";

    private const string En_1_0_5_2 =
        "• UI modernization: the app logo is drawn as vector art (title bar, launch page, About and What's New windows) and stays sharp at any scale; the colour swatches in the layer manager and properties palette are vector-drawn as well.\n" +
        "• A new custom colour picker and a unified message box: both follow the light and dark themes and match the rounded dialogs of the workspaces.\n" +
        "• The interface font is now the bundled Noto Sans SC, so the 2D, 3D, PIC and PDF workspaces use the same typeface even on machines where it is not installed.\n" +
        "• 3D assembly: selecting a component in the assembly tree fades the other components; clicking a face, edge or vertex in the viewport highlights the matching part in the tree and expands and scrolls it into view.\n" +
        "• The 3D assembly tree gains Expand All / Collapse All buttons, and sub-assemblies can now be opened as their own part windows.\n" +
        "• 3D ribbon icons use heavier strokes and better fills, as crisp as the 2D and PDF ribbon icons.\n" +
        "• Fixed the app freezing and exiting on the second screen-translate capture.";

    private const string Zh_1_0_5_1 =
        "• 修复升级后首次启动弹出的“更新内容”窗口显示为空白、无法点击也无法关闭，导致整个程序看起来卡死的问题。\n" +
        "• 修复 3D 与 PIC 工作区的弹出对话框（更新内容、关于、选项、材料、属性、质量属性、外观、快捷键等）及消息弹窗在 WPF 界面下显示空白的问题。";

    private const string En_1_0_5_1 =
        "• Fixed the What's New window shown on the first start after an update appearing blank and unclickable, which made the app look frozen.\n" +
        "• Fixed blank popup dialogs (What's New, About, Options, Material, Properties, Mass Properties, Appearance, Shortcuts and more) and message boxes in the 3D and PIC workspaces.";

    private const string Zh_1_0_5_0 =
        "• 3D：打开 STEP 装配体的速度大幅提升（以 74 个部件的测试装配体为例，打开时间从约 27 秒缩短到约 4 秒）：装配体直接读取，不再先把文件解析两遍；面的描述、包围盒、命名与网格划分按面并行计算；同一零件被多个实例引用时只计算一次几何，其余实例按位姿复用；移动或旋转过的实例直接复用源零件的包围盒结果。\n" +
        "• 3D：打开或导入 STEP 文件时显示读取进度（“正在读取 文件名... N%”）。\n" +
        "• 修复系统显示缩放大于 100% 时部分对话框和弹出菜单被重复放大的问题。";

    private const string En_1_0_5_0 =
        "• 3D: opening STEP assemblies is much faster (a 74-component test assembly opens in about 4 seconds instead of about 27): assemblies are read in one pass instead of parsing the file twice; face descriptions, bounding boxes, naming and meshing run face by face in parallel; a part placed by several instances is computed once and the rest reuse its geometry by placement; moved or rotated instances reuse the bounding boxes of the source part.\n" +
        "• 3D: opening or importing a STEP file shows reading progress (\"Reading <name>... N%\").\n" +
        "• Fixed dialogs and popup menus being scaled twice when the Windows display scaling is above 100%.";

    private const string Zh_1_0_4_0 =
        "• 3D：模块内支持多窗口。从装配体打开部件时新开一个零件窗口，原装配体窗口保持不变，“返回装配体”直接切回原窗口；功能区下方的窗口标签栏可在各窗口间切换（也可按 Ctrl+Tab），并可新建窗口或关闭其他窗口；打开部件直接复用装配体已构建的几何数据，显示更快。\n" +
        "• 3D：装配树右键菜单新增“隐藏其他 / 显示其他”；切换网格质量只重新划分网格，不再重复命名拓扑。\n" +
        "• PDF / PIC：模块内支持多窗口。每个打开的文档或图片在各自的窗口标签中，打开新文件不再替换当前内容，Ctrl+Tab 切换窗口；关闭窗口只影响该窗口。\n" +
        "• 截屏翻译：按 Alt+D（可在“选项”中更改快捷键），或点击托盘菜单、启动页的“截屏翻译”，框选屏幕区域即可识别并翻译其中的文字；托盘菜单新增“启用截屏翻译”开关和“在线翻译”窗口（中英互译，Ctrl+Enter 翻译）。\n" +
        "• 关闭窗口的行为：关闭窗口会真正关闭（有未保存修改先提示保存）；关闭最后一个窗口时改为收进托盘图标（文档保持打开，可从托盘恢复），只有托盘菜单的“退出”才退出程序。最小化窗口仍收进托盘。\n" +
        "• PDF：未命名文档的标题按界面语言显示（中文“未命名.pdf”，英文“Untitled.pdf”）。";

    private const string En_1_0_4_0 =
        "• 3D: multiple windows inside the 3D workspace. Opening a component from an assembly opens it in a new part window while the assembly window stays open, and Back to Assembly switches to that window; the tab strip under the ribbon switches between windows (Ctrl+Tab works too), with new-window and close-others commands; opening a part reuses the geometry already built for the assembly, so it appears faster.\n" +
        "• 3D: the assembly tree context menu gains Hide Others / Show Others; changing mesh quality only remeshes, without renaming the topology again.\n" +
        "• PDF / PIC: multiple windows inside each module. Every open document or picture has its own window tab, opening a file adds a window instead of replacing the current content, and Ctrl+Tab cycles windows; closing a window affects only that window.\n" +
        "• Screen translate: press Alt+D (changeable in Options), or pick Screen translate from the tray menu or the launch page, to drag over an area of the screen and translate the text in it; the tray menu gains an Enable screen translate switch and an Online translation window (Chinese-English, Ctrl+Enter to translate).\n" +
        "• Closing windows: closing a window really closes it (unsaved changes are offered for saving); closing the last window now puts it away to the tray icon with its documents still open, restore it from the tray, and only Exit on the tray menu ends the app. Minimizing still hides to the tray.\n" +
        "• PDF: the title of an untitled document follows the interface language (Untitled.pdf in English, 未命名.pdf in Chinese).";

    private const string Zh_1_0_3_0 =
        "• 3D：显示 STEP / IGES 装配体文件中定义的零件和面颜色，每个部件按文件中的原有颜色着色。\n" +
        "• 3D：改进着色效果：新增环境反射（曲面高光和掠射角反光），降低环境光、提高明暗对比，视口背景改为纵向渐变（亮色与暗色主题均适用）。\n" +
        "• 3D：打开装配体时逐步显示重建进度（“正在重建 n/总数 · 部件名”）并先绘制已完成的部件，大装配体打开后不再长时间空白。\n" +
        "• 3D：在左侧装配树中点击部件，右侧视口同步高亮该部件；交互时 GPU 渲染保持全分辨率。\n" +
        "• PDF：内置 Noto Sans SC 作为中文标准字体的备用字体，未嵌入字体的中文 PDF 在没有对应系统字体的电脑上不再缺字。\n" +
        "• 安装程序不再强制把 BkCad 设为文件类型的默认打开程序，只注册到“打开方式”和默认应用列表，由用户按需选择。\n" +
        "• 从启动页、文件或再次启动打开的窗口默认最大化显示。";

    private const string En_1_0_3_0 =
        "• 3D: parts and faces now show the colors defined in STEP / IGES assembly files.\n" +
        "• 3D: improved shading — environment reflection (sheen on curved surfaces and grazing angles), lower ambient light with stronger contrast, and a vertical gradient viewport background in both light and dark themes.\n" +
        "• 3D: opening an assembly reports rebuild progress (\"Rebuilding n/total · component\") and draws components as they finish, so large assemblies no longer start with a long blank viewport.\n" +
        "• 3D: clicking a component in the left assembly tree highlights it in the viewport; interactive frames stay at full resolution on the GPU renderer.\n" +
        "• PDF: a built-in Noto Sans SC fallback for standard CJK fonts, so Chinese PDFs without embedded fonts no longer show missing glyphs on PCs without a matching system font.\n" +
        "• The installer no longer forces BkCad as the default opener for file types; it registers under Open with and Default apps so you choose when to make it the default.\n" +
        "• Windows opened from the start page, a file or a second launch start maximized.";

    private const string Zh_1_0_2_0 =
        "• 启动页重新布局：“打开”按钮放大放在最左侧；新建 PDF、新建 DWG、新建图片竖排在其右侧；截图、记事本、计算器竖排在最右侧。\n" +
        "• PDF：从磁盘打开的 PDF 默认进入纯阅读视图，只显示页面、翻页控件和右上角的“编辑”按钮；点击“编辑”或按 Esc 恢复功能区和侧栏。视图菜单新增“阅读模式”开关，阅读时标题栏同步隐藏编辑菜单和保存、放弃、重做按钮。\n" +
        "• PDF：未嵌入字体的提示改为列出实际使用的替代字体（例如 Helvetica → Arial，并标注“内置”或“系统回退”）。\n" +
        "• PDF：左侧面板的页面、大纲、批注、附件、图层、无障碍检查改为面板顶部的横向文字标签页（可用左右方向键及 Home / End 切换）。\n" +
        "• PDF：整理页面改用左侧页面面板多选：按住 Ctrl 或 Shift 点选、或使用键盘选择多页，拖动缩略图排序；页面功能区中的插入、复制、提取、旋转、删除和上下移动作用于所选页面，未选择时作用于当前页。移除了原来的独立网格整理视图。\n" +
        "• PIC：打开图片同样默认进入查看视图，只显示图片和右上角的“编辑”按钮，可拖动平移、滚轮缩放；点击“编辑”或按 Esc 恢复工具。新建、粘贴、合并得到的图片保持编辑状态，视图菜单提供“查看模式”开关。";

    private const string En_1_0_2_0 =
        "• New launch page layout: a larger Open button leads on the left, New PDF, New DWG and New picture are stacked in a column beside it, and Screenshot, Notepad and Calculator sit in a far-right column.\n" +
        "• PDF: a PDF opened from disk starts as a pure reading view showing only the pages, the page controls and an Edit button at the top right; Edit or Escape brings the ribbon and side panels back. The View menu gains a Read mode switch, and while reading the title bar hides the Edit menu and the Save, Undo and Redo buttons.\n" +
        "• PDF: the unembedded-font notice now lists the substitute fonts actually used (for example Helvetica → Arial, marked built-in or system fallback).\n" +
        "• PDF: the side panel tabs (Pages, Outline, Comments, Attachments, Layers, Accessibility check) are now horizontal text tabs across the top of the panel, switched with Left / Right and Home / End as well as the mouse.\n" +
        "• PDF: organizing pages now works in the left Pages panel: Ctrl-click, Shift-click or the keyboard chooses several pages and thumbnails drag to reorder; the Page ribbon inserts, duplicates, extracts, rotates, deletes and moves the chosen pages, or the current page when none are chosen. The separate organize grid view is removed.\n" +
        "• PIC: pictures opened from disk start in a viewing page too, showing only the picture and an Edit button at the top right, with drag to pan and the wheel to zoom; Edit or Escape restores the tools. New, pasted and merged pictures stay editable, and the View menu offers a View mode switch.";

    private const string Zh_1_0_1_0 =
        "• 修复安装新版本不能覆盖旧版本的问题：安装时会检测并先卸载已安装的旧版本，再安装新版本。\n" +
        "• 安装路径默认沿用上次选择的目录（例如 D:\\Program Files\\BkCad），不再总是显示 C:\\Program Files\\BkCad，仍可在安装向导中修改。\n" +
        "• 四个工作区（PIC / PDF / 2D / 3D）的标题栏统一为 3D 样式：左侧为应用图标、模式名和文件 / 编辑 / 视图 / 工具 / 帮助菜单，接着是打开、关闭、保存、放弃、重做等快捷图标，居中显示文档名和状态，右侧为命令搜索、主题、帮助和模式切换。\n" +
        "• 各工作区的菜单保持一致：工具菜单末尾都有“选项...”，标题栏也有对应的齿轮快捷图标；2D 原来的“设置”改名为“选项...”，PDF 与 PIC 的选项窗口提供主题和语言设置。\n" +
        "• 画图模式更名为 PIC，四个模式名统一为英文缩写：PIC / PDF / 2D / 3D。";

    private const string En_1_0_1_0 =
        "• Fixed installing a new version over an existing one: setup now detects and removes the previous installation before installing.\n" +
        "• The install path defaults to the folder chosen last time (for example D:\\Program Files\\BkCad) instead of always C:\\Program Files\\BkCad; it can still be changed in the wizard.\n" +
        "• Unified the title bar of all four workspaces (PIC / PDF / 2D / 3D) with the 3D layout: app icon, mode name and File / Edit / View / Tools / Help menus on the left, then quick icons such as Open, Close, Save, Undo and Redo, the document name and state in the center, and command search, theme, help and the mode switch on the right.\n" +
        "• Kept the menus consistent across workspaces: every Tools menu ends with Options... and the title bar has the matching gear icon; the 2D \"Settings\" entry is now called Options..., and the PDF and PIC options dialog offers theme and language.\n" +
        "• Renamed the Paint mode to PIC so the four mode names are consistent English abbreviations: PIC / PDF / 2D / 3D.";

    private const string Zh_1_0_0_7 =
        "• 四个工作区的菜单统一为功能区（ribbon）风格：3D 和画图改用与 2D 相同的功能区，PDF 编辑器顶部新增功能区（常用 / 批注 / 插入 / 页面 / 视图 / 表单 / 保护）。\n" +
        "• PDF：移除左侧“所有工具”栏，工具集中到功能区，搜索框可直接跳转到对应工具；页面、大纲、批注等侧栏移到窗口左侧；“应用涂黑”对话框内列出待应用的涂黑标记，可逐条移除；批注颜色改用新的颜色选择器。\n" +
        "• PDF：打开使用了未嵌入字体的 PDF 时，顶部提示具体缺失的字体名称。\n" +
        "• 2D：打开 DXF/DWG 图形时，如文字样式引用的字体缺失或无法加载，弹窗列出缺失的字体（文字改用内置或系统字体替代显示）。\n" +
        "• 多窗口：关闭窗口即真正关闭（有未保存的修改先提示保存，关闭最后一个窗口后退出程序）；最小化窗口时才收进托盘图标。\n" +
        "• 安装程序为各类关联文件（PDF、DWG/DXF/CAD、STEP/IGES、SolidWorks 零件、X_T、STL、BK3D）设置各自的文件图标。";

    private const string En_1_0_0_7 =
        "• All four workspaces share the ribbon menu style: 3D and Paint move to the same ribbon as 2D, and the PDF editor gains a top ribbon (Home / Comment / Insert / Page / View / Forms / Protect).\n" +
        "• PDF: the All tools pane is gone and its tools live on the ribbon (the find box jumps to them); the pages, outline, comments and other panels move to the left side of the window; the Apply redactions dialog lists the marks waiting to be applied with per-mark removal; annotations pick colours from a new colour picker.\n" +
        "• PDF: a notice at the top names the fonts when a PDF relies on fonts that are not embedded.\n" +
        "• 2D: opening a DXF/DWG drawing lists text-style fonts that are missing or cannot be loaded (text falls back to the built-in or a system font).\n" +
        "• Multi-window: closing a window really closes it (unsaved changes are offered for saving, and the app exits with its last window); minimizing puts the window in the notification area instead.\n" +
        "• The installer gives each associated file type (PDF, DWG/DXF/CAD, STEP/IGES, SolidWorks part, X_T, STL, BK3D) its own file icon.";

    private const string Zh_1_0_0_6 =
        "• 新增画图工作区（第 4 个模式）：查看、旋转、翻转、调整大小、裁剪图片，添加文字、箭头、高亮、编号、马赛克和模糊，批量压缩、合并与输出图片（PNG/JPG/BMP/GIF/WebP）。\n" +
        "• 主窗口关闭后驻留通知区域（托盘图标），右键菜单可退出，并可直接启动截图、记事本和计算器；启动页同样提供这三个小工具。\n" +
        "• 单实例运行：再次启动或双击文件会交给已运行的进程，在新窗口中打开；同一文件只会切回已打开的窗口。\n" +
        "• PDF、2D 和画图在关闭或退出时如有未保存的修改会先提示保存（3D 不提示）；PDF 和画图标题栏新增“打开 / 关闭 / 保存”按钮。\n" +
        "• PDF 修复未内嵌字体的中文 PDF（例如打印生成的文档）文字缺失的问题。\n" +
        "• 3D 材料编辑与质量属性中的密度单位改为 g/cm³。";

    private const string En_1_0_0_6 =
        "• New Paint workspace (the fourth mode): view, rotate, flip, resize and crop pictures, add text, arrows, highlights, numbers, mosaic and blur, and compress, merge or export images (PNG/JPG/BMP/GIF/WebP).\n" +
        "• Closing the main window keeps BkCad in the notification area (tray icon); right-click the icon to exit, or launch Screenshot, Notepad and Calculator from the same menu — the launch page offers these three tools too.\n" +
        "• Single instance: launching again or double-clicking a file hands it to the running process, which opens a new window; the same file only brings forward the window already showing it.\n" +
        "• PDF, 2D and Paint ask to save unsaved changes before closing or exiting (3D does not); the PDF and Paint title bars gain Open, Close and Save buttons.\n" +
        "• PDF: fixed missing text in Chinese PDFs without embedded fonts (for example print-to-PDF documents).\n" +
        "• 3D material editing and mass properties now show density in g/cm³.";

    private const string Zh_1_0_0_5 =
        "• 3D 修复薄壁表面透出隐藏边线的问题（缩小视图时的假横线）。\n" +
        "• 3D 打开入口统一：“文件 → 打开”、标题栏“打开”、起始页和 Ctrl+O 都直接使用系统文件对话框，并移除了旧的零件库弹窗和重复的“从设备打开”项。\n" +
        "• 启动引导页简化为“新建 PDF / 新建 DWG / 打开”。\n" +
        "• 更新检查优先访问公司更新源（app.bkerp.cn），无法访问 GitHub 的电脑也能收到升级提示。";

    private const string En_1_0_0_5 =
        "• 3D: hidden edges no longer bleed through thin faces (the false lines seen when zoomed out).\n" +
        "• 3D: Open is unified — File > Open, the title bar Open button, the start card and Ctrl+O all use the system file dialog; the legacy parts-library dialog and the duplicate Open from Device item are gone.\n" +
        "• The launch page is simplified to New PDF, New DWG and Open.\n" +
        "• Update checks go through a company-hosted feed (app.bkerp.cn) first, so PCs that cannot reach GitHub still receive upgrade prompts.";

    private const string Zh_1_0_0_4 =
        "• 安装程序改为按计算机安装（需要管理员权限），默认安装到 Program Files，安装时可以选择安装目录（例如 D:\\BkCad）。\n" +
        "• 快捷方式与文件关联写入本机，对这台计算机上的所有用户生效。\n" +
        "• 包含 1.0.0.3 的文件关联、启动路径识别和 3D GPU 加速等更新。";

    private const string En_1_0_0_4 =
        "• The installer is now a per-machine installation (administrator required), defaults to Program Files, and lets you choose the install folder (for example D:\\BkCad).\n" +
        "• Shortcuts and file associations are registered machine-wide for every user on the PC.\n" +
        "• Includes the 1.0.0.3 file associations, startup path handling and 3D GPU acceleration.";

    private const string Zh_1_0_0_3 =
        "• 安装包注册 PDF、DWG/DXF/CAD、STEP/STP、IGS/IGES、SolidWorks 零件、X_T、STL 和 BK3D 文件关联；双击文件或通过命令行传入路径可直接进入对应工作区。\n" +
        "• Windows 已设置的默认应用不会被强制覆盖，可在“打开方式”中选择 BkCad 并设为始终使用。\n" +
        "• 3D 视口新增 D3D11 GPU 加速：实测更快时自动启用，边线、剖切和悬停拾取一并优化，渲染耗时大幅降低。\n" +
        "• 3D 帧改由独立渲染线程绘制并输出到界面，交互时保持流畅。";

    private const string En_1_0_0_3 =
        "• The installer registers file associations for PDF, DWG/DXF/CAD, STEP/STP, IGS/IGES, SolidWorks parts, X_T, STL and BK3D; double-clicking a file or passing a path on the command line opens it directly in the matching workspace.\n" +
        "• Existing Windows default apps are not overridden; choose BkCad under Open with and set it as the default when needed.\n" +
        "• The 3D viewport gains D3D11 GPU acceleration, enabled when it measures faster, with faster edge overlays, section planes and hover picking.\n" +
        "• 3D frames are drawn on a dedicated render thread and presented to the window, keeping interaction responsive.";

    private const string Zh_1_0_0_2 =
        "• 支持 STL 导入（二进制与 ASCII），SolidWorks 零件文本流可读出特征名称。\n" +
        "• 3D 部件文件改用压缩容器：文件约为原来的四分之一，打开快约四倍，旧部件文件照常打开。\n" +
        "• 3D 显示画质提升：静态画面超采样、伽马校正光照、操作时抗锯齿，放大时自动细化网格。\n" +
        "• 打开部件时先显示简化网格并提示重建进度，导入大装配体期间界面保持响应。\n" +
        "• 2D 文字缺字改用系统字体绘制，不再显示为方框；打印对话框可直接送到系统打印机。";

    private const string En_1_0_0_2 =
        "• STL import (binary and ASCII), and feature names read from SolidWorks part text streams.\n" +
        "• 3D part files use a compressed container: about a quarter of the size and roughly four times faster to open, with older part files still loading.\n" +
        "• Better 3D display quality: supersampled still frames, gamma-correct lighting, antialiasing while interacting, and finer meshes when zoomed in.\n" +
        "• Opening a part shows a simplified mesh first and reports the rebuild in progress, so the interface stays responsive through a large assembly.\n" +
        "• 2D text draws missing glyphs from system fonts instead of boxes, and the plot dialog can send the page to a system printer.";

    private const string Zh_1_0_0_1 =
        "• 全新应用图标，窗口、启动界面与程序文件统一使用新图标。\n" +
        "• 新增更新提示：后台检查新版本，发现更新时显示发布说明，可直接前往下载，也可跳过该版本；更新后首次启动显示本次更新内容。\n" +
        "• 3D 重建改为后台执行，旋转、对齐与编辑期间界面保持响应。\n" +
        "• 支持 STEP 装配体导入，保留零件结构与位置偏移。\n" +
        "• 同一窗口整合 PDF 编辑、2D 绘图与 3D 查看三种工作区。";

    private const string En_1_0_0_1 =
        "• A new app icon across the window, launcher and executable.\n" +
        "• Update notifications: BkCad checks for new versions in the background, shows release notes when one is available, and lets you download it or skip that version. The first launch after an update shows what changed.\n" +
        "• 3D rebuilds run in the background, so the interface stays responsive while rotating, aligning and editing.\n" +
        "• STEP assembly import keeps part structure and placement offsets.\n" +
        "• PDF editing, 2D drafting and 3D viewing share one window as three workspaces.";
}
