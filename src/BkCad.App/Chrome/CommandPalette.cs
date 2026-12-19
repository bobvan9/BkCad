// Command palette (Ctrl+K), ported from
// reference/everything/src/cad/src/ui/dialogs.js commandPalette
// (AGPL-3.0-only): a search field over every registered command with the
// reference's scoring (exact name/alias, label prefix, substring) and Enter to
// run the highlighted one. The PDF and PIC workspaces search their title-bar
// menus through the same palette.

using System.Windows.Threading;
using BkCad.Editor;
using BkCad.Editor.Commands;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.Chrome;

internal sealed class CommandPaletteForm : Form
{
    private sealed class Row
    {
        public CommandDef? Cmd;
        public MenuItem? Item;
        public string? Group;
        public string? Alias;
        public int Score;
        public string Label => Cmd != null ? Cmd.Label ?? Cmd.Name : Item?.Label ?? "";
    }

    private readonly TextBox _input = new();
    private readonly ListBox _list = new();
    private readonly List<Row> _rows = new();
    private readonly List<CommandDef>? _commands;
    private readonly List<(string Group, MenuItem Item)>? _menuItems;
    private readonly Font _nameFont;
    private readonly Font _labelFont;
    private string? _result;
    private Action? _action;

    private CommandPaletteForm(BkCad.Editor.Editor? ed, IEnumerable<(string Group, MenuItem Item)>? menuItems)
    {
        _commands = ed != null ? CommandRegistry.CommandList(ed.Commands) : null;
        _menuItems = menuItems?.ToList();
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
        using var form = new CommandPaletteForm(ed, null);
        ShowOwned(form, owner);
        return form._result;
    }

    /// <summary>Shows the palette over a workspace's menu items; returns the chosen item's action.</summary>
    public static Action? ShowMenuCommands(IWin32Window owner, IEnumerable<(string Group, MenuItem Item)> items)
    {
        using var form = new CommandPaletteForm(null, items);
        ShowOwned(form, owner);
        return form._action;
    }

    // Non-modal so the owner stays enabled: clicking anywhere outside the popup
    // activates the owner, which deactivates the palette and closes it. Callers
    // stay synchronous by pumping a nested dispatcher frame until FormClosed.
    private static void ShowOwned(CommandPaletteForm form, IWin32Window owner)
    {
        var frame = new DispatcherFrame();
        void Stop(object? sender, EventArgs e) => frame.Continue = false;
        form.FormClosed += Stop;
        try
        {
            form.Show(owner);
            if (frame.Continue) Dispatcher.PushFrame(frame);
        }
        finally
        {
            form.FormClosed -= Stop;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var s = ChromeStyle.Scale(this);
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
        if (_commands != null)
        {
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
                _rows.Add(new Row { Cmd = c, Alias = alias, Score = score });
            }
        }
        else if (_menuItems != null)
        {
            foreach (var (group, item) in _menuItems)
            {
                var label = item.Label ?? "";
                var translated = Loc.T(label);
                var score = 0;
                if (q.Length == 0)
                {
                    score = 1;
                }
                else
                {
                    if (translated.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                        || label.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                        score = 50;
                    if (score == 0
                        && (translated.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || label.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || Loc.T(group).Contains(q, StringComparison.OrdinalIgnoreCase)
                            || group.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || (item.Shortcut ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)))
                        score = 10;
                    if (score == 0) continue;
                }
                _rows.Add(new Row { Item = item, Group = group, Score = score });
            }
        }
        _rows.Sort((a, b) => a.Score != b.Score
            ? b.Score - a.Score
            : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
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
        if (row.Cmd != null) _result = row.Cmd.Name;
        else _action = row.Item?.Action;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void DrawRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        if (_list.Items[e.Index] is not Row row) return;
        var t = ThemeManager.Active;
        var s = ChromeStyle.Scale(this);
        if ((e.State & DrawItemState.Selected) != 0)
        {
            using var sel = new SolidBrush(t.AccentSoft);
            e.Graphics.FillRectangle(sel, e.Bounds);
        }
        var pad = (int)(8 * s);
        var mid = e.Bounds.Y + (e.Bounds.Height - _nameFont.Height) / 2;
        var x = e.Bounds.X + pad;
        var primary = row.Cmd != null ? row.Cmd.Name : Loc.T(row.Label);
        var primaryFont = row.Cmd != null ? _nameFont : _labelFont;
        TextRenderer.DrawText(e.Graphics, primary, primaryFont,
            new Point(x, e.Bounds.Y + (e.Bounds.Height - primaryFont.Height) / 2), t.Fg, TextFormatFlags.NoPadding);
        x += TextRenderer.MeasureText(e.Graphics, primary, primaryFont,
            Size.Empty, TextFormatFlags.NoPadding).Width + (int)(10 * s);
        var labelY = e.Bounds.Y + (e.Bounds.Height - _labelFont.Height) / 2;
        var right = row.Cmd != null ? row.Alias : row.Item?.Shortcut;
        if (x < e.Bounds.Right - pad)
        {
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            var rightW = right != null
                ? TextRenderer.MeasureText(e.Graphics, right, _labelFont, Size.Empty, TextFormatFlags.NoPadding).Width + (int)(8 * s)
                : 0;
            var avail = new Rectangle(x, labelY, Math.Max(0, e.Bounds.Right - x - pad - rightW), _labelFont.Height);
            var secondary = row.Cmd != null ? Loc.T(row.Cmd.Label ?? "") : Loc.T(row.Group ?? "");
            TextRenderer.DrawText(e.Graphics, secondary, _labelFont, avail, t.FgMuted, flags);
        }
        if (right != null)
        {
            var aliasW = TextRenderer.MeasureText(e.Graphics, right, _labelFont,
                Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(e.Graphics, right, _labelFont,
                new Point(e.Bounds.Right - pad - aliasW, labelY), t.FgFaint,
                TextFormatFlags.NoPadding);
        }
    }
}
