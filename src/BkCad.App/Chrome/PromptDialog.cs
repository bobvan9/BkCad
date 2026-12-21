// Small single-input prompt in the shell's own style, used where the
// reference asked for a value in the command line (LTSCALE, text height).

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class PromptDialog : Form
{
    private readonly TextBox _input = new();
    private readonly Label _error = new();
    private readonly Func<string, string?> _valid;

    private PromptDialog(string title, string label, string initial, Func<string, string?> valid)
    {
        _valid = valid;
        var t = ThemeManager.Active;
        Text = Loc.T(title);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = t.BgElev;
        ForeColor = t.Fg;

        var caption = new Label
        {
            Text = Loc.T(label),
            AutoSize = false,
            ForeColor = t.FgMuted,
            BackColor = Color.Transparent,
        };
        _input.Text = initial;
        _input.BorderStyle = BorderStyle.FixedSingle;
        _input.BackColor = t.BgInput;
        _input.ForeColor = t.Fg;
        _input.SelectAll();

        _error.Text = "";
        _error.AutoSize = false;
        _error.ForeColor = t.Danger;
        _error.BackColor = Color.Transparent;

        var ok = new Button { Text = "OK", DialogResult = DialogResult.None };
        var cancel = new Button { Text = Loc.T("Cancel"), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) =>
        {
            var error = _valid(_input.Text.Trim());
            if (error != null)
            {
                _error.Text = error;
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };
        _input.TextChanged += (_, _) => _error.Text = "";
        _input.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                DialogResult = DialogResult.Cancel;
                Close();
            }
        };
        Controls.Add(caption);
        Controls.Add(_input);
        Controls.Add(_error);
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        caption.Name = "caption";
        _input.Name = "input";
        _error.Name = "error";
        ok.Name = "ok";
        cancel.Name = "cancel";
    }

    public static string? Show(IWin32Window owner, string title, string label, string initial,
        Func<string, bool> valid)
    {
        return Show(owner, title, label, initial, s => valid(s) ? null : Loc.T("Enter a valid value."));
    }

    /// <summary>The validator returns an error message, or null when the value is accepted.</summary>
    public static string? Show(IWin32Window owner, string title, string label, string initial,
        Func<string, string?> valid)
    {
        using var form = new PromptDialog(title, label, initial, valid);
        return form.ShowDialog(owner) == DialogResult.OK ? form._input.Text.Trim() : null;
    }

    private bool _okShown;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_okShown) return;
        _okShown = true;
        var s = ChromeStyle.Scale(this);
        var w = (int)(380 * s);
        var h = (int)(170 * s);
        ClientSize = new Size(w, h);
        var pad = (int)(16 * s);
        var caption = Controls["caption"]!;
        var error = _error;
        var ok = Controls["ok"]!;
        var cancel = Controls["cancel"]!;
        caption.SetBounds(pad, pad, w - 2 * pad, (int)(18 * s));
        _input.SetBounds(pad, pad + (int)(24 * s), w - 2 * pad, (int)(26 * s));
        error.SetBounds(pad, pad + (int)(54 * s), w - 2 * pad, (int)(16 * s));
        var bw = (int)(84 * s);
        var bh = (int)(30 * s);
        var by = h - pad - bh;
        cancel.SetBounds(w - pad - bw, by, bw, bh);
        ok.SetBounds(cancel.Left - (int)(8 * s) - bw, by, bw, bh);
        _input.Focus();
        _input.SelectAll();
    }
}
