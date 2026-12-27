// Shortcut conflict dialog for the translation global shortcuts. Windows does
// not report which application owns a registered hotkey, so the dialog offers a
// guided detection: press the shortcut once and BkCad reports the program whose
// window comes to the foreground or appears in response.

using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class HotkeyConflictDialog : ShellDialog
{
    private static readonly TimeSpan DetectTimeout = TimeSpan.FromSeconds(10);

    private readonly HotkeyGesture _gesture;
    private readonly Label _status;
    private readonly Button _detect;
    private HotkeyOwnerDetector? _detector;
    private TranslateNoticeWindow? _notice;
    private bool _detecting;

    public HotkeyOwnerInfo? Owner { get; private set; }

    private HotkeyConflictDialog(HotkeyGesture gesture) : base("Shortcut conflict", 460)
    {
        _gesture = gesture;
        var s = ChromeStyle.Scale(this);
        var max = new Size((int)(430 * s), 0);
        var gestureText = gesture.Format();

        var message = Dlg.Label(Loc.F("The shortcut {0} is already in use by another application.", gestureText), bold: true);
        message.MaximumSize = max;
        Add(message);

        _status = Dlg.Label(Loc.F(
            "Click Detect, then press {0} once. Windows does not report which program owns a shortcut, so BkCad identifies the program from the window that responds.",
            gestureText), muted: true);
        _status.MaximumSize = max;
        _status.Margin = new Padding(0, 8, 0, 0);
        Add(_status);

        var close = Action("Dismiss", primary: false);
        CancelButton = close;
        _detect = Footer("Detect", StartDetection, primary: true);
    }

    private void StartDetection()
    {
        if (_detecting || IsDisposed) return;
        _detecting = true;
        _detect.Enabled = false;
        _detect.Text = Loc.T("Detecting...");
        SetStatus(Loc.F("Waiting for {0}... Press it once now.", _gesture.Format()));

        try
        {
            var notice = new TranslateNoticeWindow(
                Loc.F("Press {0} once to identify the program using it.", _gesture.Format()),
                error: false, anchor: null, autoClose: DetectTimeout + TimeSpan.FromSeconds(2), activate: false,
                title: Text);
            _notice = notice;
            notice.Closed += OnNoticeClosed;
            notice.Show();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hotkey conflict notice could not be shown.", ex);
            _notice = null;
        }

        var detector = new HotkeyOwnerDetector(DetectTimeout, OnDetected);
        _detector = detector;
        detector.Start();
    }

    private void OnDetected(HotkeyOwnerInfo? owner)
    {
        if (IsDisposed || !_detecting) return;
        _detecting = false;
        var detector = _detector;
        _detector = null;
        detector?.Dispose();
        CloseNotice();
        _detect.Enabled = true;
        _detect.Text = Loc.T("Detect again");
        if (owner != null)
        {
            Owner = owner;
            SetStatus(Loc.F("Detected: {0} is using {1}.", owner.Label, _gesture.Format()), danger: true);
            return;
        }
        SetStatus(Loc.F(
            "No visible window responded to {0}. The program using it may be running in the background; check the notification area or running apps, or choose another shortcut.",
            _gesture.Format()));
    }

    private void OnNoticeClosed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _notice)) return;
        _notice = null;
        if (!_detecting) return;
        _detecting = false;
        var detector = _detector;
        _detector = null;
        detector?.Dispose();
        _detect.Enabled = true;
        _detect.Text = Loc.T("Detect");
        SetStatus(Loc.T("Detection canceled."), muted: true);
    }

    private void StopDetection(bool resetButton)
    {
        _detecting = false;
        var detector = _detector;
        _detector = null;
        detector?.Dispose();
        CloseNotice();
        if (!resetButton || IsDisposed) return;
        _detect.Enabled = true;
        _detect.Text = Loc.T("Detect");
    }

    private void CloseNotice()
    {
        var notice = _notice;
        _notice = null;
        if (notice == null) return;
        notice.Closed -= OnNoticeClosed;
        try
        {
            if (!notice.IsClosed) notice.Close();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hotkey conflict notice could not be closed.", ex);
        }
    }

    private void SetStatus(string text, bool danger = false, bool muted = false)
    {
        _status.Text = text;
        _status.ForeColor = danger ? ThemeManager.Active.Danger : muted ? ThemeManager.Active.FgMuted : ThemeManager.Active.Fg;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        StopDetection(resetButton: false);
        base.OnFormClosed(e);
    }

    internal static HotkeyOwnerInfo? Show(IWin32Window? owner, HotkeyGesture gesture)
    {
        using var dlg = new HotkeyConflictDialog(gesture);
        dlg.ShowDialog(owner);
        return dlg.Owner;
    }
}
