using BkCad.App.ThreeD;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class AboutAppDialog : ThreeDFormDialog
{
    private const string Desc = "BkCad is an open-source CAD workspace for 2D drafting, 3D part viewing and PDF editing.";
    private const string GitHub = "Source code on GitHub";
    private const string Notices = "Third-party notices";
    private const float LineH = 18.2f;

    private RectangleF _logoRect, _nameRect, _verRect, _descRect, _gitRect, _noticesRect;

    public AboutAppDialog() : base(Loc.T("About BkCad"), wide: false,
        new FootSpec(Loc.IsZh ? "打开日志文件夹" : "Open Log Folder", "logs"),
        new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true))
    {
        ThreeDTheme.SyncChoice(ThemeManager.Mode);
        BackColor = ThreeDTheme.Color("--panel");
    }

    protected override bool OnAction(string value)
    {
        if (value != "logs") return true;
        AppInfo.OpenLogFolder();
        return false;
    }

    protected override void OnHit(string id)
    {
        if (id == "link:github") AppInfo.OpenUrl(AppInfo.RepoUrl);
        else if (id == "link:notices") AppInfo.OpenNotices();
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        _logoRect = new RectangleF(0, 0, 48, 48);
        _nameRect = new RectangleF(60, 3, contentW - 60, 24);
        _verRect = new RectangleF(60, 27, contentW - 60, 18);
        var y = 48 + 12f;
        var descH = WrappedTextH(g, Desc, 13, contentW);
        _descRect = new RectangleF(0, y, contentW, descH);
        y += descH + 12;
        var font = ChromeStyle.Ui(13);
        _gitRect = new RectangleF(0, y, ChromeStyle.Measure(g, GitHub, font).Width, LineH);
        AddHit("link:github", _gitRect);
        y += LineH + 4;
        _noticesRect = new RectangleF(0, y, ChromeStyle.Measure(g, Notices, font).Width, LineH);
        AddHit("link:notices", _noticesRect);
        ContentH = y + LineH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        AppIcon.Draw(g, ViewRect(_logoRect));
        ChromeStyle.Text(g, "BkCad", ChromeStyle.Ui(16, bold: true), ThreeDTheme.Color("--text"), ViewRect(_nameRect));
        ChromeStyle.Text(g, Loc.F("Version {0}", AppInfo.VersionText), ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"), ViewRect(_verRect));
        PaintWrapped(g, Desc, 13, "--text-2", _descRect);
        var font = ChromeStyle.Ui(13);
        var link = ThreeDTheme.Ui().AccentText;
        PaintLink(g, GitHub, font, link, _gitRect, "link:github");
        PaintLink(g, Notices, font, link, _noticesRect, "link:notices");
    }

    private void PaintLink(UiGraphics g, string text, Font font, Color color, RectangleF contentRect, string id)
    {
        var r = ViewRect(contentRect);
        var hover = IsHover(id);
        ChromeStyle.Text(g, text, font, hover ? ThreeDTheme.Color("--text") : color, r, StringAlignment.Near, ellipsis: false);
        if (!hover)
        {
            using var pen = new Pen(color);
            g.DrawLine(pen, r.X, r.Bottom - 1.5f, r.Right, r.Bottom - 1.5f);
        }
    }
}
