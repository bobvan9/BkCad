// Themed dialog scaffolding for the shell's app dialogs, matching
// reference/everything/src/cad/src/ui/dialogs.js openDialog() layout
// (AGPL-3.0-only): a titled form with a stacked body and a right-aligned
// action row (Cancel, then the primary action).

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed record ComboOption(object Value, string Label)
{
    public override string ToString() => Loc.T(Label);
}

/// <summary>Factory helpers for themed dialog controls.</summary>
internal static class Dlg
{
    public static Label Label(string text, bool muted = false, bool bold = false, bool mono = false) => new()
    {
        Text = Loc.T(text),
        AutoSize = true,
        ForeColor = muted ? ThemeManager.Active.FgMuted : ThemeManager.Active.Fg,
        Font = Font(bold, mono),
        Margin = new Padding(0, 2, 0, 2),
    };

    public static Font Font(bool bold = false, bool mono = false, float pt = 9f)
    {
        if (mono) return new Font(ChromeStyle.UiFamily(mono: true), pt, bold ? FontStyle.Bold : FontStyle.Regular);
        return UiFonts.Create(pt, bold, System.Drawing.GraphicsUnit.Point);
    }

    public static CheckBox Check(string text, bool value) => new()
    {
        Text = Loc.T(text),
        Checked = value,
        AutoSize = true,
        BackColor = ThemeManager.Active.BgElev,
        ForeColor = ThemeManager.Active.Fg,
        Margin = new Padding(0, 3, 0, 3),
    };

    public static RadioButton Radio(string text, bool value) => new()
    {
        Text = Loc.T(text),
        Checked = value,
        AutoSize = true,
        BackColor = ThemeManager.Active.BgElev,
        ForeColor = ThemeManager.Active.Fg,
        Margin = new Padding(0, 3, 12, 3),
    };

    public static ComboBox Combo(IEnumerable<ComboOption> options, object? selected, int widthCss = 0)
    {
        var t = ThemeManager.Active;
        var cb = new FlatComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = t.BgInput,
            ForeColor = t.Fg,
            Margin = new Padding(0, 3, 0, 3),
        };
        if (widthCss > 0) cb.Width = widthCss;
        foreach (var o in options) cb.Items.Add(o);
        if (selected != null)
            foreach (ComboOption o in cb.Items)
                if (Equals(o.Value, selected))
                {
                    cb.SelectedItem = o;
                    break;
                }
        if (cb.SelectedIndex < 0 && cb.Items.Count > 0) cb.SelectedIndex = 0;
        return cb;
    }

    public static T? SelectedValue<T>(ComboBox cb) =>
        cb.SelectedItem is ComboOption o && o.Value is T v ? v : default;

    public static TextBox Input(string text, int widthCss = 0)
    {
        var t = ThemeManager.Active;
        var tb = new TextBox
        {
            Text = text,
            BackColor = t.BgInput,
            ForeColor = t.Fg,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 3, 0, 3),
        };
        if (widthCss > 0) tb.Width = widthCss;
        return tb;
    }

    public static Button Action(string text, bool primary = false)
    {
        var t = ThemeManager.Active;
        var b = new Button
        {
            Text = Loc.T(text),
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            MinimumSize = new Size(80, 30),
            Margin = new Padding(6, 0, 0, 0),
            Padding = new Padding(14, 3, 14, 4),
            BackColor = primary ? t.Accent : t.BgElev,
            ForeColor = primary ? t.AccentFg : t.Fg,
        };
        b.FlatAppearance.BorderColor = primary ? t.Accent : t.Border;
        b.FlatAppearance.MouseOverBackColor = primary ? t.AccentStrong : t.BgHover;
        b.FlatAppearance.MouseDownBackColor = primary ? t.AccentStrong : t.BgActive;
        return b;
    }

    public static Button SmallButton(string text)
    {
        var t = ThemeManager.Active;
        var b = new Button
        {
            Text = Loc.T(text),
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 2, 6, 2),
            Padding = new Padding(6, 1, 6, 2),
            BackColor = t.BgElev,
            ForeColor = t.Fg,
        };
        b.FlatAppearance.BorderColor = t.Border;
        b.FlatAppearance.MouseOverBackColor = t.BgHover;
        b.FlatAppearance.MouseDownBackColor = t.BgActive;
        return b;
    }

    /// <summary>A label + control + optional hint row (the reference's field()).</summary>
    public static TableLayoutPanel Field(string label, Control ctl, string? hint = null) =>
        Field(label, ctl, hint, out _);

    /// <summary>Same row, also handing back the hint label so callers can update it.</summary>
    public static TableLayoutPanel Field(string label, Control ctl, string? hint, out Label? hintLabel,
        CheckBox? toggle = null)
    {
        hintLabel = null;
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 4, 0, 0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Control caption;
        if (toggle != null)
        {
            toggle.AutoSize = true;
            toggle.MaximumSize = new Size(160, 0);
            toggle.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            toggle.Margin = new Padding(0, 4, 8, 0);
            caption = toggle;
        }
        else
        {
            var lab = Label(label, muted: true);
            lab.Anchor = AnchorStyles.Left;
            lab.Margin = new Padding(0, 6, 8, 0);
            caption = lab;
        }
        row.Controls.Add(caption, 0, 0);
        var col = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        col.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ctl.Dock = DockStyle.Top;
        col.RowCount = 1;
        col.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        col.Controls.Add(ctl, 0, 0);
        if (hint != null)
        {
            var h = Label(hint, muted: true);
            h.Dock = DockStyle.Top;
            h.Margin = new Padding(0, 1, 0, 2);
            col.RowCount = 2;
            col.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            col.Controls.Add(h, 0, 1);
            hintLabel = h;
        }
        row.Controls.Add(col, 1, 0);
        return row;
    }

    /// <summary>A legend + children section (the reference's fieldset.fs).</summary>
    public static TableLayoutPanel Section(string title, params Control[] children)
    {
        var box = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 8, 0, 2),
        };
        box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var legend = Label(title, bold: true);
        legend.ForeColor = ThemeManager.Active.FgMuted;
        legend.Margin = new Padding(0, 0, 0, 4);
        box.RowCount = 1;
        box.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        box.Controls.Add(legend, 0, 0);
        foreach (var c in children)
        {
            c.Dock = DockStyle.Top;
            box.RowCount++;
            box.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            box.Controls.Add(c, 0, box.RowCount - 1);
        }
        return box;
    }
}

/// <summary>A themed modal dialog with a stacked body and right-aligned actions.</summary>
internal abstract class ShellDialog : Form
{
    protected readonly UiTheme T = ThemeManager.Active;
    protected readonly TableLayoutPanel Body;
    private readonly FlowLayoutPanel _footer;
    private int _rows;

    protected ShellDialog(string title, int widthCss)
    {
        Text = Loc.T(title);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = T.BgElev;
        ForeColor = T.Fg;
        Font = Dlg.Font();
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var s = ChromeStyle.Scale(this);
        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Padding = new Padding((int)(14 * s), (int)(12 * s), (int)(14 * s), (int)(12 * s)),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowCount = 2;
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Body = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
            MinimumSize = new Size((int)(widthCss * s), 0),
        };
        Body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _footer = new FlowLayoutPanel
        {
            FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, (int)(12 * s), 0, 0),
        };
        root.Controls.Add(Body, 0, 0);
        root.Controls.Add(_footer, 0, 1);
        Controls.Add(root);
    }

    /// <summary>Add a body row.</summary>
    protected T2 Add<T2>(T2 c) where T2 : Control
    {
        c.Dock = DockStyle.Top;
        _rows++;
        Body.RowCount = _rows;
        Body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Body.Controls.Add(c, 0, _rows - 1);
        return c;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, T.IsDark);
    }

    /// <summary>Footer action; returning false keeps the dialog open.</summary>
    protected Button Action(string text, bool primary, Func<bool>? onClick = null)
    {
        var b = Dlg.Action(text, primary);
        b.Click += (_, _) =>
        {
            if (onClick != null && !onClick()) return;
            DialogResult = primary ? DialogResult.OK : DialogResult.Cancel;
            Close();
        };
        _footer.Controls.Add(b);
        _footer.Controls.SetChildIndex(b, 0);
        return b;
    }

    /// <summary>A plain button in the footer that does not close the dialog.</summary>
    protected Button Footer(string text, Action onClick, bool primary = false)
    {
        var b = Dlg.Action(text, primary);
        b.Click += (_, _) => onClick();
        _footer.Controls.Add(b);
        _footer.Controls.SetChildIndex(b, 0);
        return b;
    }
}

/// <summary>Reference-style tab strip for dialogs (flat tab buttons + a panel).</summary>
internal sealed class TabStrip : TableLayoutPanel
{
    private readonly FlowLayoutPanel _strip;
    private readonly Panel _host;
    private readonly List<Button> _tabs = new();
    private readonly List<Control> _panels = new();

    public TabStrip()
    {
        ColumnCount = 1;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        RowCount = 2;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _strip = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 2, 0, 6),
            WrapContents = false,
        };
        _host = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) };
        Controls.Add(_strip, 0, 0);
        Controls.Add(_host, 0, 1);
    }

    public int TabCount => _tabs.Count;

    public void AddTab(string title, Control panel)
    {
        var t = ThemeManager.Active;
        var b = new Button
        {
            Text = Loc.T(title),
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 0, 6, 0),
            Padding = new Padding(10, 2, 10, 3),
        };
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = t.Border;
        b.Click += (_, _) => Select(_tabs.IndexOf(b));
        _tabs.Add(b);
        _panels.Add(panel);
        _strip.Controls.Add(b);
        panel.Dock = DockStyle.Top;
        panel.AutoSize = true;
        if (panel is TableLayoutPanel tlp) tlp.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        panel.Visible = false;
        _host.Controls.Add(panel);
        if (_tabs.Count == 1) Select(0);
    }

    public void Select(int i)
    {
        if (i < 0 || i >= _tabs.Count) return;
        var t = ThemeManager.Active;
        for (var j = 0; j < _tabs.Count; j++)
        {
            var sel = j == i;
            _tabs[j].BackColor = sel ? t.BgElev : t.BgChrome;
            _tabs[j].ForeColor = sel ? t.AccentText : t.FgMuted;
            _tabs[j].FlatAppearance.BorderColor = sel ? t.Accent : t.Border;
            _panels[j].Visible = sel;
        }
    }
}
