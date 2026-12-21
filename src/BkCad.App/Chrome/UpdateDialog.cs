using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.Update;

namespace BkCad.App.Chrome;

internal sealed class UpdateDialog : ThreeDFormDialog
{
    private readonly string _heading;
    private readonly string _sub;
    private readonly string _body;
    private readonly List<(string Text, RectangleF Rect)> _paras = new();
    private RectangleF _iconRect, _headingRect, _subRect;

    private UpdateDialog(string title, string heading, string sub, string body, params FootSpec[] foot)
        : base(title, wide: false, foot)
    {
        _heading = heading;
        _sub = sub;
        _body = body;
        ThreeDTheme.SyncChoice(ThemeManager.Mode);
        BackColor = ThreeDTheme.Color("--panel");
    }

    public static UpdateDialog Available(ReleaseInfo release)
    {
        var notes = release.Notes.Length > 0 ? release.Notes : Loc.T("Visit the release page for details.");
        return new UpdateDialog(Loc.T("Software Update"),
            Loc.F("BkCad {0} is available", release.Version),
            Loc.F("You have version {0}", AppInfo.VersionText),
            notes,
            new FootSpec("Skip This Version", "skip"),
            new FootSpec("Later", "later"),
            new FootSpec("Update Now", "update", primary: true));
    }

    public static UpdateDialog WhatsNew(string version, string previous, string notes)
    {
        var body = notes.Length > 0 ? notes : Loc.T("This update includes improvements and fixes.");
        return new UpdateDialog(Loc.T("What's New"),
            Loc.F("Updated to BkCad {0}", version),
            previous.Length > 0 ? Loc.F("Previous version: {0}", previous) : Loc.T("Thanks for updating."),
            body,
            new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true));
    }

    public static UpdateDialog UpToDate() =>
        new(Loc.T("Software Update"),
            Loc.T("BkCad is up to date"),
            Loc.F("You have version {0}", AppInfo.VersionText),
            "",
            new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true));

    public static UpdateDialog Failed(string detail) =>
        new(Loc.T("Software Update"),
            Loc.T("Could not check for updates"),
            Loc.T("Check your network connection and try again."),
            detail,
            new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true));

    public static UpdateDialog UpdateFailed(string detail) =>
        new(Loc.T("Software Update"),
            Loc.T("The update could not be installed"),
            Loc.T("Check your network connection and try again."),
            detail,
            new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true));

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        _paras.Clear();
        _iconRect = new RectangleF(0, 0, 52, 52);
        _headingRect = new RectangleF(66, 3, Math.Max(0, contentW - 66), 24);
        _subRect = new RectangleF(66, 29, Math.Max(0, contentW - 66), 18);
        var y = 52 + 12f;
        if (_body.Length > 0)
        {
            var font = ChromeStyle.Ui(13);
            foreach (var raw in _body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var text = raw.TrimEnd();
                if (text.Length == 0)
                {
                    y += 8;
                    continue;
                }
                var h = (float)Math.Ceiling(WpfText.WrappedHeight(text, font, Math.Max(1, Math.Floor(contentW))));
                _paras.Add((text, new RectangleF(0, y, contentW, h + 1)));
                y += h + 1;
            }
        }
        ContentH = y;
    }

    protected override void PaintBody(UiGraphics g)
    {
        AppIcon.Draw(g, ViewRect(_iconRect));
        ChromeStyle.Text(g, _heading, ChromeStyle.Ui(15, bold: true), ThreeDTheme.Color("--text"),
            ViewRect(_headingRect), StringAlignment.Near, ellipsis: false);
        ChromeStyle.Text(g, _sub, ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"),
            ViewRect(_subRect), StringAlignment.Near, ellipsis: false);
        if (_paras.Count == 0) return;
        var font = ChromeStyle.Ui(13);
        foreach (var (text, rect) in _paras)
        {
            var r = ViewRect(rect);
            ChromeStyle.Text(g, text, font, ThreeDTheme.Color("--text-2"),
                new RectangleF(r.X, r.Y, r.Width, r.Height + 6), StringAlignment.Near, wrap: true, ellipsis: false);
        }
    }
}
