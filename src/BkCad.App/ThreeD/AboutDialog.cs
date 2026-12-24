// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The About ThreeD dialog.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD.Platform;

namespace BkCad.App.ThreeD;

internal sealed class AboutDialog : ThreeDFormDialog
{
    private const string P1 = "3D is an open-source 3D CAD application for importing, viewing, measuring and exporting parts, on the OpenCascade geometry kernel.";
    private const string P2 = "BkCad is free software under the GNU AGPL-3.0 license. Keep copies of important parts.";
    private const string Link = "Third-party notices";
    private const float LineH = 18.2f;

    private readonly Action _onNotices;
    private RectangleF _logoRect, _nameRect, _verRect, _p1Rect, _p2Rect, _p3Rect, _linkRect;

    public AboutDialog(Action onNotices) : base(Loc.T("About 3D"), wide: false,
        new FootSpec(Loc.IsZh ? "打开日志文件夹" : "Open Log Folder", "logs"),
        new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true))
    {
        _onNotices = onNotices;
    }

    protected override bool OnAction(string value)
    {
        if (value != "logs") return true;
        AppInfo.OpenLogFolder();
        return false;
    }

    protected override void OnHit(string id)
    {
        if (id == "link:notices") _onNotices();
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        _logoRect = new RectangleF(0, 0, 44, 44);
        _nameRect = new RectangleF(56, 1, contentW - 56, 22);
        _verRect = new RectangleF(56, 23, contentW - 56, 17);
        var font = ChromeStyle.Ui(13);
        var y = 44 + 12f;
        var p1H = WrappedTextH(g, P1, 13, contentW);
        _p1Rect = new RectangleF(0, y, contentW, p1H);
        y += p1H + 12;
        var p2H = WrappedTextH(g, P2, 13, contentW);
        _p2Rect = new RectangleF(0, y, contentW, p2H);
        y += p2H + 12;
        _p3Rect = new RectangleF(0, y, contentW, LineH);
        var w = ChromeStyle.Measure(g, Link, font).Width;
        _linkRect = new RectangleF(0, y, w, LineH);
        AddHit("link:notices", _linkRect);
        ContentH = y + LineH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        AppIcon.Draw(g, ViewRect(_logoRect));
        ChromeStyle.Text(g, "BkCad", ChromeStyle.Ui(15, bold: true), ThreeDTheme.Color("--text"), ViewRect(_nameRect));
        ChromeStyle.Text(g, Loc.F("Version {0}", AppInfo.VersionText), ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"), ViewRect(_verRect));
        PaintWrapped(g, P1, 13, "--text-2", _p1Rect);
        PaintWrapped(g, P2, 13, "--text-2", _p2Rect);
        var font = ChromeStyle.Ui(13);
        // Browser defaults: link blue in light mode, soft violet in dark mode.
        var link = Theme.Resolved == "dark" ? Color.FromArgb(0x9E, 0x9E, 0xFF) : Color.FromArgb(0, 0, 0xEE);
        var r = ViewRect(_linkRect);
        ChromeStyle.Text(g, Link, font, link, r, StringAlignment.Near, ellipsis: false);
        using var pen = new Pen(link);
        g.DrawLine(pen, r.X, r.Bottom - 1.5f, r.Right, r.Bottom - 1.5f);
    }
}
