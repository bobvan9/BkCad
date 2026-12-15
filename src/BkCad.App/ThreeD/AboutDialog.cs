// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The About ThreeD dialog.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD.Platform;

namespace BkCad.App.ThreeD;

internal sealed class AboutDialog : ThreeDFormDialog
{
    private const string P1 = "3D is an open-source 3D CAD application for importing, viewing, measuring and exporting parts, on the OpenCascade geometry kernel.";
    private const string P2 = "This is an early alpha. Please do not rely on it for production designs yet, and keep copies of important parts.";
    private const string Link = "Third-party notices";
    private const float LineH = 18.2f;

    private readonly Action _onNotices;
    private RectangleF _p1Rect, _p2Rect, _p3Rect, _linkRect;

    public AboutDialog(Action onNotices) : base(Loc.T("About 3D"), wide: false, new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true))
    {
        _onNotices = onNotices;
    }

    protected override void OnHit(string id)
    {
        if (id == "link:notices") _onNotices();
    }

    protected override void LayoutBody(Graphics g, float contentW)
    {
        var font = ChromeStyle.Ui(13);
        var p1H = WrappedTextH(g, P1, 13, contentW);
        _p1Rect = new RectangleF(0, 0, contentW, p1H);
        var y = p1H + 12;
        var p2H = WrappedTextH(g, P2, 13, contentW);
        _p2Rect = new RectangleF(0, y, contentW, p2H);
        y += p2H + 12;
        _p3Rect = new RectangleF(0, y, contentW, LineH);
        var w = ChromeStyle.Measure(g, Link, font).Width;
        _linkRect = new RectangleF(0, y, w, LineH);
        AddHit("link:notices", _linkRect);
        ContentH = y + LineH;
    }

    protected override void PaintBody(Graphics g)
    {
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
