// Ported from reference/everything/src/cad/src/ui/properties.js (the palette
// shell around the fields; the field table itself is in
// BkCad.Editor.Panels/PropertySpecs.cs, AGPL-3.0-only).
//
// WinForms side of the palette: a type chooser with Select all / Quick select,
// collapsible sections, and one control per field kind. Commits follow the
// reference inputs: Enter commits and re-renders (the same field keeps focus),
// blur commits, Escape restores, rejected values flash and keep the old value.

using BkCad.App.Chrome;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Panels;

namespace BkCad.App.Panels;

public sealed class PropertiesPaletteControl : UserControl
{
    private readonly PropertiesModel _model;
    private readonly Action<string> _runCommand;
    private readonly FlatComboBox _type = new();
    private Button _selectAll = null!;
    private Button _quickSelect = null!;
    private readonly Panel _body = new();
    private readonly System.Windows.Forms.Timer _timer;
    private System.Windows.Forms.Timer? _flashTimer;
    private UiTheme _t = ThemeManager.Active;
    private bool _building;
    private bool _force;
    private string? _wantFocus;

    public PropertiesPaletteControl(PropertiesModel model, Action<string> runCommand)
    {
        _model = model;
        _runCommand = runCommand;
        Dock = DockStyle.Fill;
        BackColor = _t.BgPanel;
        Padding = new Padding(0, 2, 0, 0);

        _type.DropDownStyle = ComboBoxStyle.DropDownList;
        _type.FlatStyle = FlatStyle.Flat;
        _type.Dock = DockStyle.Fill;
        _type.DisplayMember = "Display";
        _type.Margin = new Padding(6, 4, 4, 4);
        _type.BackColor = _t.BgInput;
        _type.ForeColor = _t.Fg;
        _type.SelectedIndexChanged += (_, _) =>
        {
            if (_building || _type.SelectedIndex < 0) return;
            if (_type.Items[_type.SelectedIndex] is not TypeOption o) return;
            _model.Filter = o.Key;
            RefreshPanel(force: true);
        };

        var head = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 1 };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.Controls.Add(_type, 0, 0);
        _selectAll = HeadButton(Loc.T("Select all"), "SELECTALL");
        _quickSelect = HeadButton(Loc.T("Quick select"), "QSELECT");
        head.Controls.Add(_selectAll, 1, 0);
        head.Controls.Add(_quickSelect, 2, 0);

        _body.Dock = DockStyle.Fill;
        _body.AutoScroll = true;
        _body.BackColor = _t.BgPanel;
        _body.HandleCreated += (_, _) => NativeTheme.Scrollbars(_body, _t.IsDark);

        Controls.Add(_body);
        Controls.Add(head);

        _timer = new System.Windows.Forms.Timer { Interval = 60 };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            DoRefresh();
        };
        ThemeManager.Changed += OnThemeChanged;
        Loc.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged()
    {
        _selectAll.Text = Loc.T("Select all");
        _quickSelect.Text = Loc.T("Quick select");
        _type.Invalidate();
        RefreshPanel(force: true);
    }

    private void OnThemeChanged()
    {
        _t = ThemeManager.Active;
        BackColor = _t.BgPanel;
        _body.BackColor = _t.BgPanel;
        _type.BackColor = _t.BgInput;
        _type.ForeColor = _t.Fg;
        NativeTheme.Scrollbars(_body, _t.IsDark);
        RefreshPanel(force: true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ThemeManager.Changed -= OnThemeChanged;
            Loc.Changed -= OnLanguageChanged;
        }
        base.Dispose(disposing);
    }

    private Button HeadButton(string text, string command)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(2, 4, 4, 4),
            Padding = new Padding(6, 1, 6, 1),
            BackColor = _t.BgElev,
            ForeColor = _t.Fg,
        };
        b.FlatAppearance.BorderColor = _t.Border;
        b.FlatAppearance.MouseOverBackColor = _t.BgHover;
        b.FlatAppearance.MouseDownBackColor = _t.BgActive;
        b.Click += (_, _) => _runCommand(command);
        return b;
    }

    /// <summary>Coalesced re-render; force ignores the "an input has focus" guard.</summary>
    public void RefreshPanel(bool force = false)
    {
        _force |= force;
        _timer.Stop();
        _timer.Start();
    }

    private void DoRefresh()
    {
        if (!Visible || _building) return;
        var force = _force;
        _force = false;
        if (!force && _model.ActiveDrawing == _model.LastDrawing && Editing()) return;
        var state = _model.Render();
        Rebuild(state);
        if (_wantFocus is { } key)
        {
            _wantFocus = null;
            FocusKey(key);
        }
    }

    private bool Editing()
    {
        var f = FindFocused(_body);
        return f is TextBoxBase or ComboBox;
    }

    private void Rebuild(PropertiesPanelState state)
    {
        _building = true;
        var scroll = _body.AutoScrollPosition;
        _body.SuspendLayout();
        _body.Controls.Clear();

        _type.BeginUpdate();
        _type.Items.Clear();
        foreach (var o in state.TypeOptions) _type.Items.Add(o);
        _type.SelectedIndex = state.TypeIndex >= 0 && state.TypeIndex < _type.Items.Count ? state.TypeIndex : -1;
        _type.Enabled = !state.TypeDisabled;
        _type.EndUpdate();

        var stack = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var row = 0;
        foreach (var section in state.Sections)
        {
            stack.RowCount = row + 1;
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(SectionHeader(section), 0, row++);
            if (!section.Open) continue;
            foreach (var r in section.Rows)
            {
                stack.RowCount = row + 1;
                stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                stack.Controls.Add(RowControl(r), 0, row++);
            }
        }
        _body.Controls.Add(stack);
        _body.ResumeLayout();
        _body.AutoScrollPosition = new Point(Math.Abs(scroll.X), Math.Abs(scroll.Y));
        _building = false;
    }

    private Control SectionHeader(PropertiesSection section)
    {
        var b = new Button
        {
            Text = (section.Open ? "\u25BE  " : "\u25B8  ") + Loc.T(section.Title),
            TextAlign = ContentAlignment.MiddleLeft,
            FlatStyle = FlatStyle.Flat,
            Dock = DockStyle.Top,
            Height = 26,
            Margin = new Padding(2, 8, 2, 2),
            Padding = new Padding(6, 0, 0, 0),
            Font = new Font(Font, FontStyle.Bold),
            BackColor = _t.BgPanel,
            ForeColor = _t.Fg,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = _t.BgHover;
        b.FlatAppearance.MouseDownBackColor = _t.BgActive;
        b.Click += (_, _) =>
        {
            _model.Collapsed[section.Title] = section.Open;
            RefreshPanel(force: true);
        };
        return b;
    }

    private Control RowControl(PropRow r)
    {
        var t = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.Controls.Add(new Label
        {
            Text = Loc.T(r.Label),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(10, 4, 4, 4),
            ForeColor = _t.Fg,
        }, 0, 0);
        t.Controls.Add(ValueControl(r.Control), 1, 0);
        return t;
    }

    private Control ValueControl(PropControl c)
    {
        switch (c)
        {
            case RoControl ro:
                return new Label
                {
                    Text = Loc.T(ro.Text),
                    AutoSize = true,
                    Anchor = AnchorStyles.Left,
                    Margin = new Padding(2, 4, 8, 4),
                    ForeColor = _t.Fg,
                };
            case TextEditControl te:
                return TextInput(te);
            case SelectControl se:
                return SelectInput(se);
            case ColorControl cc:
                return ColorButton(cc);
            default:
                throw new InvalidOperationException(c.GetType().Name);
        }
    }

    private TextBox TextInput(TextEditControl te)
    {
        var tb = new TextBox
        {
            Text = te.Display,
            Tag = te.Key,
            BorderStyle = BorderStyle.FixedSingle,
            Dock = DockStyle.Fill,
            Margin = new Padding(2, 3, 8, 3),
            BackColor = _t.BgInput,
            ForeColor = _t.Fg,
        };
        if (te.Placeholder != null) tb.PlaceholderText = Loc.T(te.Placeholder);
        if (te.Multiline)
        {
            tb.Multiline = true;
            tb.AcceptsReturn = true;
            tb.ScrollBars = ScrollBars.Vertical;
            tb.Height = 64;
        }
        tb.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                tb.Text = te.Cancel();
                tb.SelectAll();
            }
            else if (e.KeyCode == Keys.Enter && !te.Multiline)
            {
                e.SuppressKeyPress = true;
                if (TryCommit(tb, te))
                {
                    _wantFocus = te.Key;
                    RefreshPanel(force: true);
                }
            }
        };
        tb.Leave += (_, _) =>
        {
            if (_building) return;
            TryCommit(tb, te);
            RefreshPanel();
        };
        return tb;
    }

    private bool TryCommit(TextBox tb, TextEditControl te)
    {
        if (te.Commit(tb.Text)) return true;
        tb.Text = te.Cancel();
        Flash(tb);
        return false;
    }

    private void Flash(TextBox tb)
    {
        tb.BackColor = _t.IsDark ? Color.FromArgb(92, 36, 36) : Color.FromArgb(255, 205, 205);
        _flashTimer?.Stop();
        _flashTimer?.Dispose();
        var t = new System.Windows.Forms.Timer { Interval = 1200 };
        _flashTimer = t;
        t.Tick += (_, _) =>
        {
            t.Stop();
            t.Dispose();
            if (!tb.IsDisposed) tb.BackColor = ThemeManager.Active.BgInput;
        };
        t.Start();
    }

    private ComboBox SelectInput(SelectControl se)
    {
        var cb = new FlatComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Dock = DockStyle.Fill,
            Margin = new Padding(2, 3, 8, 3),
            Tag = se.Key,
            DisplayMember = "Display",
            BackColor = _t.BgInput,
            ForeColor = _t.Fg,
        };
        foreach (var o in se.Options) cb.Items.Add(o);
        cb.SelectedIndex = se.SelectedIndex;
        cb.SelectedIndexChanged += (_, _) =>
        {
            if (_building || cb.SelectedIndex < 0) return;
            se.Choose(cb.SelectedIndex);
        };
        return cb;
    }

    private Button ColorButton(ColorControl cc)
    {
        var b = new Button
        {
            Text = Loc.T(cc.Label),
            TextAlign = ContentAlignment.MiddleLeft,
            TextImageRelation = TextImageRelation.ImageBeforeText,
            AutoSize = false,
            Height = 24,
            Dock = DockStyle.Fill,
            Margin = new Padding(2, 3, 8, 3),
            Tag = cc.Key,
            FlatStyle = FlatStyle.Flat,
            BackColor = _t.BgElev,
            ForeColor = _t.Fg,
        };
        b.FlatAppearance.BorderColor = _t.Border;
        b.FlatAppearance.MouseOverBackColor = _t.BgHover;
        b.FlatAppearance.MouseDownBackColor = _t.BgActive;
        if (cc.Value is int i)
        {
            var color = i switch
            {
                7 or Schema.ColorByLayer => _t.Fg,
                Schema.ColorByBlock => _t.FgFaint,
                >= 1 and <= 255 => Color.FromArgb(Colors.Palette[i].R, Colors.Palette[i].G, Colors.Palette[i].B),
                _ => _t.BgPanel,
            };
            b.Image = Swatch(color);
            b.ImageAlign = ContentAlignment.MiddleLeft;
        }
        b.Click += (_, _) =>
        {
            var picked = AciColorPicker.Pick(this, cc.Value);
            if (picked is null) return;
            cc.Pick(picked.Value);
            RefreshPanel(force: true);
        };
        return b;
    }

    private static Bitmap Swatch(Color color)
    {
        var bmp = new Bitmap(14, 14);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        using var brush = new SolidBrush(color);
        g.FillRectangle(brush, 0, 0, 13, 13);
        g.DrawRectangle(Pens.Gray, 0, 0, 13, 13);
        return bmp;
    }

    private static Control? FindFocused(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child.Focused) return child;
            var deep = FindFocused(child);
            if (deep != null) return deep;
        }
        return null;
    }

    private void FocusKey(string key)
    {
        var target = FindByKey(_body, key);
        if (target == null) return;
        target.Focus();
        if (target is TextBox tb) tb.SelectAll();
    }

    private static Control? FindByKey(Control root, string key)
    {
        foreach (Control child in root.Controls)
        {
            if (Equals(child.Tag, key)) return child;
            var deep = FindByKey(child, key);
            if (deep != null) return deep;
        }
        return null;
    }
}
