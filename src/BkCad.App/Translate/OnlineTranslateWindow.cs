// Tray menu's online translate tool: type Chinese or English and read the
// translation the other way round, using the same key-free Edge/Bing endpoint
// as screenshot translate. One modeless window; picking the menu item again
// brings it back to the front.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal sealed class OnlineTranslateWindow : Form
{
    private const float W = 440f;
    private const float H = 358f;
    private const float Pad = 16f;

    private static OnlineTranslateWindow? _instance;

    private readonly UiTheme _theme = ThemeManager.Active;
    private readonly TextBox _input = new();
    private readonly TextBox _output = new();
    private readonly Label _status = new();
    private readonly Label _credit = new();
    private readonly Button _translate;
    private readonly Button _copy;
    private readonly Button _clear;
    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 1400 };
    private CancellationTokenSource? _cts;
    private bool _laidOut;

    private OnlineTranslateWindow()
    {
        var t = _theme;
        Text = Loc.T("Online translation");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = t.BgElev;
        ForeColor = t.Fg;
        Font = Dlg.Font();

        _input.Multiline = true;
        _input.WordWrap = true;
        _input.ScrollBars = ScrollBars.Vertical;
        _input.BorderStyle = BorderStyle.FixedSingle;
        _input.BackColor = t.BgInput;
        _input.ForeColor = t.Fg;
        _input.PlaceholderText = Loc.T("Type Chinese or English...");

        _output.Multiline = true;
        _output.WordWrap = true;
        _output.ScrollBars = ScrollBars.Vertical;
        _output.ReadOnly = true;
        _output.BorderStyle = BorderStyle.FixedSingle;
        _output.BackColor = t.BgInput;
        _output.ForeColor = t.Fg;
        _output.PlaceholderText = Loc.T("Translation");

        _status.AutoSize = false;
        _status.BackColor = Color.Transparent;
        _status.ForeColor = t.FgMuted;
        _status.Text = Loc.T("Press Ctrl+Enter to translate.");

        _credit.AutoSize = false;
        _credit.BackColor = Color.Transparent;
        _credit.ForeColor = t.FgFaint;
        _credit.Text = "Bing Translate";

        _translate = Dlg.Action("Translate", primary: true);
        _translate.AutoSize = false;
        _translate.Click += (_, _) => _ = TranslateAsync();

        _copy = Dlg.Action("Copy translation");
        _copy.AutoSize = false;
        _copy.Click += (_, _) => CopyResult();

        _clear = Dlg.Action("Clear");
        _clear.AutoSize = false;
        _clear.Click += (_, _) => Clear();

        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            if (!IsDisposed) _copy.Text = Loc.T("Copy translation");
        };

        Controls.Add(_input);
        Controls.Add(_status);
        Controls.Add(_translate);
        Controls.Add(_output);
        Controls.Add(_credit);
        Controls.Add(_clear);
        Controls.Add(_copy);
    }

    /// <summary>Shows the single online-translate window, or brings it to the front.</summary>
    public static void ShowWindow()
    {
        if (!AppModules.IsEnabled(AppModule.Translate)) return;
        if (_instance is { IsDisposed: false } existing)
        {
            if (existing.WindowState == FormWindowState.Minimized) existing.WindowState = FormWindowState.Normal;
            existing.Show();
            existing.Activate();
            existing._input.Focus();
            return;
        }
        var form = new OnlineTranslateWindow();
        _instance = form;
        form.Show();
        form.Activate();
        form._input.Focus();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, _theme.IsDark);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_laidOut) return;
        _laidOut = true;
        var s = ChromeStyle.Scale(this);
        int Px(float v) => (int)Math.Round(v * s);
        ClientSize = new Size(Px(W), Px(H));
        _input.SetBounds(Px(Pad), Px(14), Px(W - 2 * Pad), Px(112));
        _status.SetBounds(Px(Pad), Px(136), Px(W - 2 * Pad - 98), Px(26));
        _translate.SetBounds(Px(W - Pad - 88), Px(134), Px(88), Px(30));
        _output.SetBounds(Px(Pad), Px(172), Px(W - 2 * Pad), Px(128));
        _credit.SetBounds(Px(Pad), Px(312), Px(140), Px(30));
        _clear.SetBounds(Px(222), Px(312), Px(74), Px(30));
        _copy.SetBounds(Px(304), Px(312), Px(120), Px(30));
        _input.Focus();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _input.Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape && keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        if (key == Keys.Enter && (keyData & Keys.Control) != 0)
        {
            _ = TranslateAsync();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private async Task TranslateAsync()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            _input.Focus();
            return;
        }
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _translate.Enabled = false;
        SetStatus(Loc.T("Translating..."), _theme.AccentText);
        try
        {
            var result = await BingTranslateClient.TranslateAsync(text, cts.Token);
            if (IsDisposed || cts.IsCancellationRequested) return;
            _output.Text = result.Text;
            SetStatus(ScreenTranslator.DirectionLabel(result), _theme.FgMuted);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Cancelled by Clear or a newer request.
        }
        catch (Exception ex)
        {
            if (IsDisposed || cts.IsCancellationRequested) return;
            SetStatus(ScreenTranslator.ErrorText(ex), _theme.Danger);
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
                cts.Dispose();
                if (!IsDisposed) _translate.Enabled = true;
            }
        }
    }

    private void SetStatus(string text, Color color)
    {
        _status.Text = text;
        _status.ForeColor = color;
    }

    private void Clear()
    {
        _cts?.Cancel();
        _cts = null;
        _translate.Enabled = true;
        _input.Text = "";
        _output.Text = "";
        SetStatus(Loc.T("Press Ctrl+Enter to translate."), _theme.FgMuted);
        _input.Focus();
    }

    private void CopyResult()
    {
        var text = _output.Text;
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            AppLog.Warn("Clipboard copy failed.", ex);
            return;
        }
        _copy.Text = Loc.T("Copied");
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _cts?.Cancel();
        _copiedTimer.Dispose();
        if (ReferenceEquals(_instance, this)) _instance = null;
        base.OnFormClosed(e);
    }
}
