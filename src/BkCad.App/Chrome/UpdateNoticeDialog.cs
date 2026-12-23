using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.Update;

namespace BkCad.App.Chrome;

/// <summary>
/// Short, non-dismissible notice shown for a few seconds before an automatic
/// update stops the app and starts the installer. It explains that a new
/// version was released, that BkCad will exit and be reinstalled, and that it
/// starts again automatically when the installation finishes.
/// </summary>
internal sealed class UpdateNoticeDialog : ThreeDFormDialog
{
    private readonly string _heading;
    private readonly string _sub;
    private readonly string _message;
    private readonly List<(string Text, RectangleF Rect)> _paras = new();
    private RectangleF _iconRect, _headingRect, _subRect, _countdownRect;
    private int _remaining;
    private System.Windows.Forms.Timer? _timer;

    private UpdateNoticeDialog(string version, int seconds)
        : base(Loc.T("Software Update"), wide: false)
    {
        _remaining = Math.Max(1, seconds);
        _heading = Loc.F("BkCad {0} is available", version);
        _sub = Loc.F("You have version {0}", AppInfo.VersionText);
        _message = Loc.T("A new version of BkCad has been released. BkCad will exit, reinstall the new version, and start again automatically after installation.");
        ThreeDTheme.SyncChoice(ThemeManager.Mode);
        BackColor = ThreeDTheme.Color("--panel");
        Icon = AppIcon.Small;
        Topmost = true;
        ShowInTaskbar = true;
        AccessibleName = _heading;
    }

    public static UpdateNoticeDialog For(string version, int seconds = 5) => new(version, seconds);

    protected override bool Dismissible => false;
    internal int RemainingSeconds => _remaining;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!IsFinished) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void OnDialogShown()
    {
        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Activate();
    }

    private void Tick()
    {
        if (IsDisposed) return;
        _remaining--;
        if (_remaining <= 0)
        {
            StopTimer();
            Finish("ok");
            return;
        }
        Invalidate();
    }

    protected override void OnDialogClosed()
    {
        StopTimer();
    }

    private void StopTimer()
    {
        var timer = _timer;
        _timer = null;
        timer?.Stop();
        timer?.Dispose();
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        _paras.Clear();
        _iconRect = new RectangleF(0, 0, 52, 52);
        _headingRect = new RectangleF(66, 3, Math.Max(0, contentW - 66), 24);
        _subRect = new RectangleF(66, 29, Math.Max(0, contentW - 66), 18);
        var y = 52 + 12f;
        var font = ChromeStyle.Ui(13);
        foreach (var raw in _message.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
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
        y += 10f;
        var countdown = CountdownText();
        var ch = (float)Math.Ceiling(WpfText.WrappedHeight(countdown, font, Math.Max(1, Math.Floor(contentW))));
        _countdownRect = new RectangleF(0, y, contentW, ch + 1);
        y += ch + 1;
        ContentH = y;
    }

    private string CountdownText() => Loc.F("Installing in {0} seconds...", _remaining);

    protected override void PaintBody(UiGraphics g)
    {
        AppIcon.Draw(g, ViewRect(_iconRect));
        ChromeStyle.Text(g, _heading, ChromeStyle.Ui(15, bold: true), ThreeDTheme.Color("--text"),
            ViewRect(_headingRect), StringAlignment.Near, ellipsis: false);
        ChromeStyle.Text(g, _sub, ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"),
            ViewRect(_subRect), StringAlignment.Near, ellipsis: false);
        var font = ChromeStyle.Ui(13);
        foreach (var (text, rect) in _paras)
        {
            var r = ViewRect(rect);
            ChromeStyle.Text(g, text, font, ThreeDTheme.Color("--text-2"),
                new RectangleF(r.X, r.Y, r.Width, r.Height + 6), StringAlignment.Near, wrap: true, ellipsis: false);
        }
        var cr = ViewRect(_countdownRect);
        ChromeStyle.Text(g, CountdownText(), ChromeStyle.Ui(13, bold: true), ThreeDTheme.Color("--accent"),
            new RectangleF(cr.X, cr.Y, cr.Width, cr.Height + 6), StringAlignment.Near, wrap: true, ellipsis: false);
    }
}

/// <summary>
/// Stand-alone entry point for `BkCad.App --update-notice &lt;version&gt;`: the
/// BKUpdateService starts it in the user's desktop session at the daily update
/// time (a random time in the 02:00–05:00 window) when the app
/// is not running, so the update notice is still visible before installing.
/// Exit codes: 0 notice finished, 2 bad arguments, 3 another BkCad instance owns
/// the session, 5 the notice could not be shown.
/// </summary>
internal static class UpdateNoticeHost
{
    public const int ExitOk = UpdateNoticeExitCodes.Ok;
    public const int ExitBadArguments = UpdateNoticeExitCodes.BadArguments;
    public const int ExitAlreadyRunning = UpdateNoticeExitCodes.AlreadyRunning;
    public const int ExitFailed = UpdateNoticeExitCodes.Failed;

    public static int Run(string version, int seconds = 5)
    {
        if (string.IsNullOrWhiteSpace(version)) return ExitBadArguments;
        try
        {
            using var guard = SingleInstance.Acquire();
            if (guard == null)
            {
                AppLog.Info($"Update notice skipped: another BkCad instance is already running (notice for {version}).");
                return ExitAlreadyRunning;
            }
            guard.Listen(_ => { });
            Loc.Set(AppStore.LoadLanguage());
            ThemeManager.Set(AppStore.LoadTheme());
            AppLog.Info($"Showing update notice for BkCad {version}.");
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            using var dialog = UpdateNoticeDialog.For(version, seconds);
            dialog.ShowDialog();
            if (dialog.ResultValue != "ok")
            {
                AppLog.Warn($"Update notice for BkCad {version} closed before the countdown finished.");
                return ExitFailed;
            }
            AppLog.Info($"Update notice for BkCad {version} finished.");
            return ExitOk;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Update notice for BkCad {version} failed.", ex);
            return ExitFailed;
        }
    }
}
