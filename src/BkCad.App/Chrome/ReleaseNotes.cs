using BkCad.Editor;

namespace BkCad.App.Chrome;

/// <summary>Release notes embedded in the build, shown after an update.</summary>
internal static class ReleaseNotes
{
    public static string For(string version)
    {
        switch (version)
        {
            case "1.0.0.1":
                return Loc.IsZh ? Zh_1_0_0_1 : En_1_0_0_1;
            default:
                return "";
        }
    }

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
