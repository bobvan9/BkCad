// Command palette (Ctrl+K), ported from
// reference/everything/src/cad/src/ui/dialogs.js commandPalette
// (AGPL-3.0-only): a search field over every registered command with the
// reference's scoring (exact name/alias, label prefix, substring) and Enter to
// run the highlighted one.

using BkCad.Editor;
using BkCad.Editor.Commands;

namespace BkCad.App.Chrome;

internal sealed class CommandPaletteForm : Form
{
    private sealed record Row(CommandDef Cmd, string? Alias, int Score);

    private readonly TextBox _input = new();
    private readonly ListBox _list = new();
    private readonly List<Row> _rows = new();
    private readonly List<CommandDef> _commands;
    private readonly Font _nameFont;
    private readonly Font _labelFont;
    private string? _result;

    private CommandPaletteForm(BkCad.Editor.Editor ed)
    {
        _commands = CommandRegistry.CommandList(ed.Commands);
        var t = ThemeManager.Active;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        BackColor = t.BgElev;
        _nameFont = ChromeStyle.Ui(12, mono: true);
        _labelFont = ChromeStyle.Ui(12);

        _input.BorderStyle = BorderStyle.FixedSingle;
        _input.Font = ChromeStyle.Ui(13);
        _input.BackColor = t.BgInput;
        _input.ForeColor = t.Fg;
        _input.PlaceholderText = Loc.T("Search commands");
        _input.TextChanged += (_, _) => Rebuild();

        _list.BorderStyle = BorderStyle.None;
        _list.DrawMode = DrawMode.OwnerDrawFixed;
        _list.BackColor = t.BgElev;
        _list.ForeColor = t.Fg;
        _list.DrawItem += DrawRow;
        _list.DoubleClick += (_, _) => Accept();
        _list.IntegralHeight = false;

        Controls.Add(_list);
        Controls.Add(_input);
        Deactivate += (_, _) => Close();
        Rebuild();
    }

    public static string? ShowCommands(IWin32Window owner, BkCad.Editor.Editor ed)
    {
        using var form = new CommandPaletteForm(ed);
        form.ShowDialog(owner);
        return form._result;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var s = DeviceDpi / 96f;
        var w = (int)(560 * s);
        var h = (int)(400 * s);
        var b = Owner?.Bounds ?? Screen.PrimaryScreen!.WorkingArea;
        Bounds = new Rectangle(b.X + (b.Width - w) / 2, b.Y + Math.Max(0, (b.Height - h) / 3), w, h);
        var pad = (int)(12 * s);
        var inputH = (int)(30 * s);
        _input.SetBounds(pad, pad, w - 2 * pad, inputH);
        _list.ItemHeight = (int)(26 * s);
        _list.SetBounds(pad, pad + inputH + (int)(8 * s), w - 2 * pad,
            h - 2 * pad - inputH - (int)(8 * s));
        _input.Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Down:
                if (_list.Items.Count > 0)
                    _list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.Items.Count - 1);
                return true;
            case Keys.Up:
                if (_list.Items.Count > 0)
                    _list.SelectedIndex = Math.Max(_list.SelectedIndex - 1, 0);
                return true;
            case Keys.Enter:
                Accept();
                return true;
            case Keys.Escape:
                Close();
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(ThemeManager.Active.BorderStrong);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private void Rebuild()
    {
        var q = _input.Text.Trim().ToLowerInvariant();
        _rows.Clear();
        foreach (var c in _commands)
        {
            var name = c.Name.ToLowerInvariant();
            var label = c.Label ?? c.Name;
            string? alias = null;
            var score = 0;
            if (q.Length == 0)
            {
                score = 1;
            }
            else
            {
                if (name == q) score = 100;
                else
                {
                    foreach (var a in c.Aliases)
                    {
                        if (string.Equals(a, q, StringComparison.OrdinalIgnoreCase))
                        {
                            score = 100;
                            alias = a;
                            break;
                        }
                    }
                }
                if (score < 100 && label.StartsWith(q, StringComparison.OrdinalIgnoreCase)) score = 50;
                if (score == 0
                    && (name.Contains(q, StringComparison.Ordinal)
                        || label.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || c.Aliases.Any(a => a.Contains(q, StringComparison.OrdinalIgnoreCase))))
                    score = 10;
                if (score == 0) continue;
            }
            _rows.Add(new Row(c, alias, score));
        }
        _rows.Sort((a, b) => a.Score != b.Score
            ? b.Score - a.Score
            : string.Compare(a.Cmd.Label ?? a.Cmd.Name, b.Cmd.Label ?? b.Cmd.Name,
                StringComparison.OrdinalIgnoreCase));
        while (_rows.Count > 50) _rows.RemoveAt(_rows.Count - 1);
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var r in _rows) _list.Items.Add(r);
        _list.EndUpdate();
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private void Accept()
    {
        if (_list.SelectedItem is not Row row) return;
        _result = row.Cmd.Name;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void DrawRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        if (_list.Items[e.Index] is not Row row) return;
        var t = ThemeManager.Active;
        var s = DeviceDpi / 96f;
        if ((e.State & DrawItemState.Selected) != 0)
        {
            using var sel = new SolidBrush(t.AccentSoft);
            e.Graphics.FillRectangle(sel, e.Bounds);
        }
        var pad = (int)(8 * s);
        var mid = e.Bounds.Y + (e.Bounds.Height - _nameFont.Height) / 2;
        var x = e.Bounds.X + pad;
        TextRenderer.DrawText(e.Graphics, row.Cmd.Name, _nameFont,
            new Point(x, mid), t.Fg, TextFormatFlags.NoPadding);
        x += TextRenderer.MeasureText(e.Graphics, row.Cmd.Name, _nameFont,
            Size.Empty, TextFormatFlags.NoPadding).Width + (int)(10 * s);
        var labelY = e.Bounds.Y + (e.Bounds.Height - _labelFont.Height) / 2;
        if (x < e.Bounds.Right - pad)
        {
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            var avail = new Rectangle(x, labelY, e.Bounds.Right - x - pad, _labelFont.Height);
            TextRenderer.DrawText(e.Graphics, Loc.T(row.Cmd.Label ?? ""), _labelFont, avail,
                t.FgMuted, flags | TextFormatFlags.SingleLine);
        }
        if (row.Alias != null)
        {
            var aliasW = TextRenderer.MeasureText(e.Graphics, row.Alias, _labelFont,
                Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(e.Graphics, row.Alias, _labelFont,
                new Point(e.Bounds.Right - pad - aliasW, labelY), t.FgFaint,
                TextFormatFlags.NoPadding);
        }
    }
}
