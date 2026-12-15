// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The About Parametric dialog.

using BkCad.App.Chrome;
using BkCad.Parametric.Platform;

namespace BkCad.App.Parametric;

internal sealed class AboutDialog : ParaFormDialog
{
    private const string P1 = "Parametric is an open-source, browser-based 3D CAD application for feature-based part modeling: constrained sketches, extrudes, revolves, fillets, shells, patterns and more, on the OpenCascade geometry kernel.";
    private const string P2 = "This is an early alpha. Please do not rely on it for production designs yet, and keep copies of important parts.";
    private const string Link1 = "Source code on GitHub";
    private const string Link2 = "Third-party notices";
    private const string Sep = " · ";
    private const float LineH = 18.2f;

    private readonly Action _onGithub;
    private readonly Action _onNotices;
    private RectangleF _p1Rect, _p2Rect, _p3Rect, _link1Rect, _link2Rect;

    public AboutDialog(Action onGithub, Action onNotices) : base("About Parametric", wide: false, new FootSpec("Close", "ok", primary: true))
    {
        _onGithub = onGithub;
        _onNotices = onNotices;
    }

    protected override void OnHit(string id)
    {
        if (id == "link:github") _onGithub();
        else if (id == "link:notices") _onNotices();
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
        var w1 = ChromeStyle.Measure(g, Link1, font).Width;
        // MeasureString drops leading/trailing spaces, so take the separator plus its spaces from a wrapped word.
        var wSep = ChromeStyle.Measure(g, "x" + Sep + "x", font).Width - ChromeStyle.Measure(g, "xx", font).Width;
        var w2 = ChromeStyle.Measure(g, Link2, font).Width;
        _link1Rect = new RectangleF(0, y, w1, LineH);
        _link2Rect = new RectangleF(w1 + wSep, y, w2, LineH);
        AddHit("link:github", _link1Rect);
        AddHit("link:notices", _link2Rect);
        ContentH = y + LineH;
    }

    protected override void PaintBody(Graphics g)
    {
        PaintWrapped(g, P1, 13, "--text-2", _p1Rect);
        PaintWrapped(g, P2, 13, "--text-2", _p2Rect);
        var font = ChromeStyle.Ui(13);
        // Browser defaults: link blue in light mode, soft violet in dark mode.
        var link = Theme.Resolved == "dark" ? Color.FromArgb(0x9E, 0x9E, 0xFF) : Color.FromArgb(0, 0, 0xEE);
        var r1 = ViewRect(_link1Rect);
        var r2 = ViewRect(_link2Rect);
        ChromeStyle.Text(g, Link1, font, link, r1, StringAlignment.Near, ellipsis: false);
        ChromeStyle.Text(g, Sep.Trim(), font, ParametricTheme.Color("--text-2"), new RectangleF(r1.Right, r1.Y, r2.X - r1.Right, LineH), StringAlignment.Center, ellipsis: false);
        ChromeStyle.Text(g, Link2, font, link, r2, StringAlignment.Near, ellipsis: false);
        using var pen = new Pen(link);
        g.DrawLine(pen, r1.X, r1.Bottom - 1.5f, r1.Right, r1.Bottom - 1.5f);
        g.DrawLine(pen, r2.X, r2.Bottom - 1.5f, r2.Right, r2.Bottom - 1.5f);
    }
}
