// Ported from reference/everything/src/cad/src/ui/layers.js (the layer manager
// window; its data rules are in BkCad.Editor.Panels/LayerModel.cs,
// AGPL-3.0-only).
//
// WinForms side of the layer manager: New/Delete/Set current, a search box,
// and one dense row per layer with the current mark, inline rename, the four
// toggle buttons, color, linetype, lineweight, transparency and description.
// Row controls commit through the model so messages and undo steps match the
// reference exactly.

using BkCad.App.Chrome;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Panels;

namespace BkCad.App.Panels;

public sealed class LayerManagerControl : UserControl
{
    private readonly LayerModel _model;
    private readonly TextBox _search = new();
    private readonly Label _status = new();
    private Button _newButton = null!;
    private Button _deleteButton = null!;
    private Button _currentButton = null!;
    private readonly FlowLayoutPanel _list = new();
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Dictionary<string, Panel> _rowPanels = new();
    private UiTheme _t = ThemeManager.Active;
    private bool _building;
    private bool _force;
    private string? _renameAfter;
    private string? _statusOverride;
    private string? _wantFocusName;

    private const int RowWidth = 780;
    private static readonly int[] ColX = [0, 26, 144, 174, 226, 270, 308, 392, 480, 576, 630];
    private static readonly int[] ColW = [26, 118, 30, 52, 44, 38, 84, 88, 96, 54, 150];

    public LayerManagerControl(LayerModel model)
    {
        _model = model;
        Dock = DockStyle.Fill;
        BackColor = _t.BgPanel;

        var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.Controls.Add(_newButton = ToolButton(Loc.T("New"), NewLayer), 0, 0);
        toolbar.Controls.Add(_deleteButton = ToolButton(Loc.T("Delete"), DeleteLayer), 1, 0);
        toolbar.Controls.Add(_currentButton = ToolButton(Loc.T("Set current"), MakeCurrent), 2, 0);
        _search.Dock = DockStyle.Fill;
        _search.Margin = new Padding(6, 4, 6, 4);
        _search.PlaceholderText = Loc.T("Search layers");
        _search.BackColor = _t.BgInput;
        _search.ForeColor = _t.Fg;
        _search.TextChanged += (_, _) =>
        {
            _model.Query = _search.Text.Trim();
            RefreshPanel(force: true);
        };
        toolbar.Controls.Add(_search, 3, 0);

        _status.Dock = DockStyle.Bottom;
        _status.Height = 26;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Padding = new Padding(8, 0, 6, 0);
        _status.AutoEllipsis = true;
        _status.ForeColor = _t.FgMuted;

        _list.Dock = DockStyle.Fill;
        _list.AutoScroll = true;
        _list.FlowDirection = FlowDirection.TopDown;
        _list.WrapContents = false;
        _list.BackColor = _t.BgPanel;
        _list.HandleCreated += (_, _) => NativeTheme.Scrollbars(_list, _t.IsDark);

        Controls.Add(_list);
        Controls.Add(_status);
        Controls.Add(toolbar);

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
        _newButton.Text = Loc.T("New");
        _deleteButton.Text = Loc.T("Delete");
        _currentButton.Text = Loc.T("Set current");
        _search.PlaceholderText = Loc.T("Search layers");
        RefreshPanel(force: true);
    }

    private void OnThemeChanged()
    {
        _t = ThemeManager.Active;
        BackColor = _t.BgPanel;
        _list.BackColor = _t.BgPanel;
        _status.ForeColor = _t.FgMuted;
        _search.BackColor = _t.BgInput;
        _search.ForeColor = _t.Fg;
        NativeTheme.Scrollbars(_list, _t.IsDark);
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

    private Button ToolButton(string text, Action action)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(4, 4, 2, 4),
            Padding = new Padding(6, 1, 6, 1),
            BackColor = _t.BgElev,
            ForeColor = _t.Fg,
        };
        b.FlatAppearance.BorderColor = _t.Border;
        b.FlatAppearance.MouseOverBackColor = _t.BgHover;
        b.FlatAppearance.MouseDownBackColor = _t.BgActive;
        b.Click += (_, _) => action();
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
        if (!force && Editing()) return;
        var state = _model.Render();
        Rebuild(state);
        if (_statusOverride != null)
        {
            _status.Text = _statusOverride;
            _statusOverride = null;
        }
        else _status.Text = Loc.T(state.Status);
        if (_renameAfter is { } rename)
        {
            _renameAfter = null;
            BeginRename(rename);
        }
        else if (_wantFocusName is { } name)
        {
            _wantFocusName = null;
            foreach (Control c in _list.Controls)
                if (c is Panel p)
                    foreach (Control inner in p.Controls)
                        if (inner is Button { FlatStyle: FlatStyle.Flat } b2 && b2.Text == name && inner.Tag is string tag && tag == name)
                        {
                            b2.Focus();
                            return;
                        }
        }
    }

    private bool Editing()
    {
        if (_search.ContainsFocus) return false;
        var f = FindFocused(_list);
        return f is TextBoxBase or ComboBox or NumericUpDown;
    }

    private void Say(string message)
    {
        _statusOverride = Loc.T(message);
        _status.Text = _statusOverride;
    }

    private void Rebuild(LayerPanelState state)
    {
        _building = true;
        var scroll = _list.AutoScrollPosition;
        _list.SuspendLayout();
        _list.Controls.Clear();
        _rowPanels.Clear();

        _list.Controls.Add(HeaderRow());
        foreach (var r in state.Rows) _list.Controls.Add(LayerRow(r));

        _list.ResumeLayout();
        _list.AutoScrollPosition = new Point(Math.Abs(scroll.X), Math.Abs(scroll.Y));
        _building = false;
    }

    private Color RowSelectedBg => ChromeStyle.Mixed(_t.BgPanel, _t.Accent, 0.14f);

    private Panel HeaderRow()
    {
        var p = new Panel { Width = RowWidth, Height = 26, Margin = new Padding(0), BackColor = _t.BgChrome };
        string[] labels = ["", "Name", "On", "Freeze", "Lock", "Plot", "Color", "Linetype", "Lineweight", "Transparency", "Description"];
        for (var i = 0; i < labels.Length; i++)
            p.Controls.Add(new Label
            {
                Text = Loc.T(labels[i]),
                Location = new Point(ColX[i] + 3, 5),
                Width = ColW[i] - 4,
                Height = 18,
                AutoEllipsis = true,
                Font = new Font(Font, FontStyle.Bold),
                ForeColor = _t.FgMuted,
            });
        return p;
    }

    private Panel LayerRow(LayerRow r)
    {
        var bg = r.Selected ? RowSelectedBg : _t.BgPanel;
        var row = new Panel
        {
            Width = RowWidth,
            Height = 31,
            Margin = new Padding(0),
            BackColor = bg,
        };
        _rowPanels[r.Name] = row;

        var cur = new Button
        {
            Text = r.Current ? "\u2713" : "\u2022",
            FlatStyle = FlatStyle.Flat,
            Location = new Point(ColX[0] + 2, 3),
            Size = new Size(ColW[0] - 4, 25),
            Tag = r.Name,
            TabStop = false,
            BackColor = bg,
        };
        cur.FlatAppearance.BorderSize = 0;
        cur.FlatAppearance.MouseOverBackColor = _t.BgHover;
        cur.ForeColor = r.Current ? _t.Success : _t.FgFaint;
        cur.Click += (_, _) => _model.SetCurrentLayer(r.Name);
        row.Controls.Add(cur);

        var name = new Button
        {
            Text = r.Name,
            TextAlign = ContentAlignment.MiddleLeft,
            FlatStyle = FlatStyle.Flat,
            Location = new Point(ColX[1], 3),
            Size = new Size(ColW[1] - 2, 25),
            Tag = r.Name,
            Font = r.Current ? new Font(Font, FontStyle.Bold) : Font,
            BackColor = bg,
            ForeColor = _t.Fg,
        };
        name.FlatAppearance.BorderSize = 0;
        name.FlatAppearance.MouseOverBackColor = _t.BgHover;
        name.Click += (_, _) => Select(r.Name);
        name.DoubleClick += (_, _) => BeginRename(r.Name);
        name.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F2)
            {
                e.SuppressKeyPress = true;
                BeginRename(r.Name);
            }
        };
        row.Controls.Add(name);

        row.Controls.Add(Toggle(r, 2, "on", r.On, bg));
        row.Controls.Add(Toggle(r, 3, "frozen", r.Frozen, bg));
        row.Controls.Add(Toggle(r, 4, "locked", r.Locked, bg));
        row.Controls.Add(Toggle(r, 5, "plot", r.Plot, bg));

        var color = new Button
        {
            Text = Loc.T(Colors.ColorLabel(r.Color)),
            TextAlign = ContentAlignment.MiddleLeft,
            TextImageRelation = TextImageRelation.ImageBeforeText,
            ImageAlign = ContentAlignment.MiddleLeft,
            Location = new Point(ColX[6] + 2, 3),
            Size = new Size(ColW[6] - 4, 25),
            Tag = r.Name,
            FlatStyle = FlatStyle.Flat,
            BackColor = bg,
            ForeColor = _t.Fg,
        };
        color.FlatAppearance.BorderColor = _t.Border;
        color.FlatAppearance.MouseOverBackColor = _t.BgHover;
        color.FlatAppearance.MouseDownBackColor = _t.BgActive;
        var rgb = Colors.Palette[r.Color is >= 1 and <= 255 ? r.Color : 7];
        color.Image = Swatch(Color.FromArgb(rgb.R, rgb.G, rgb.B));
        color.Click += (_, _) =>
        {
            var picked = AciColorPicker.Pick(this, r.Color, allowBy: false);
            if (picked is null) return;
            _model.SetProp(r.Name, l => l.Color = picked.Value);
            RefreshPanel();
        };
        row.Controls.Add(color);

        var lt = new FlatComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Location = new Point(ColX[7] + 2, 3),
            Size = new Size(ColW[7] - 4, 24),
            Tag = r.Name,
            BackColor = _t.BgInput,
            ForeColor = _t.Fg,
        };
        var types = _model.Drawing?.Linetypes.Keys.ToList() ?? [];
        if (!types.Contains(r.Linetype)) types.Insert(0, r.Linetype);
        foreach (var t in types) lt.Items.Add(t);
        lt.SelectedItem = r.Linetype;
        lt.SelectedIndexChanged += (_, _) =>
        {
            if (_building || lt.SelectedItem is not string v) return;
            _model.SetProp(r.Name, l => l.Linetype = v);
            RefreshPanel();
        };
        row.Controls.Add(lt);

        var lw = new FlatComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Location = new Point(ColX[8] + 2, 3),
            Size = new Size(ColW[8] - 4, 24),
            Tag = r.Name,
            BackColor = _t.BgInput,
            ForeColor = _t.Fg,
        };
        var weights = new List<int> { Schema.LwDefault };
        weights.AddRange(Schema.Lineweights);
        if (!weights.Contains(r.Lineweight)) weights.Insert(0, r.Lineweight);
        foreach (var w in weights) lw.Items.Add(new LwItem(w, PropertySpecs.LwLabel(w)));
        lw.DisplayMember = "Display";
        var pick = lw.Items.Cast<LwItem>().Select((item, i) => (item, i)).FirstOrDefault(x => x.item.Value == r.Lineweight);
        if (pick.item != null) lw.SelectedIndex = pick.i;
        lw.SelectedIndexChanged += (_, _) =>
        {
            if (_building || lw.SelectedItem is not LwItem v) return;
            _model.SetProp(r.Name, l => l.Lineweight = v.Value);
            RefreshPanel();
        };
        row.Controls.Add(lw);

        var tr = new TextBox
        {
            Text = Math.Clamp(r.Transparency, 0, 90).ToString(),
            Location = new Point(ColX[9] + 2, 4),
            Width = ColW[9] - 6,
            Tag = r.Name,
            BackColor = _t.BgInput,
            ForeColor = _t.Fg,
        };
        tr.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                CommitTransparency(tr, r.Name);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                tr.Text = Math.Clamp(r.Transparency, 0, 90).ToString();
            }
        };
        tr.Leave += (_, _) =>
        {
            if (_building) return;
            CommitTransparency(tr, r.Name);
        };
        row.Controls.Add(tr);

        var desc = new TextBox
        {
            Text = r.Description,
            Location = new Point(ColX[10] + 2, 4),
            Width = ColW[10] - 6,
            Tag = r.Name,
            BackColor = _t.BgInput,
            ForeColor = _t.Fg,
        };
        desc.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                CommitDescription(desc, r.Name);
            }
        };
        desc.Leave += (_, _) =>
        {
            if (_building) return;
            CommitDescription(desc, r.Name);
        };
        row.Controls.Add(desc);

        return row;
    }

    private void CommitDescription(TextBox box, string name)
    {
        if (box.IsDisposed) return;
        var v = box.Text;
        if (v == (_model.Drawing?.Layers.GetValueOrDefault(name)?.Description ?? "")) return;
        _model.SetProp(name, l => l.Description = v);
        RefreshPanel();
    }

    private void CommitTransparency(TextBox box, string name)
    {
        if (box.IsDisposed) return;
        var current = Math.Clamp(_model.Drawing?.Layers.GetValueOrDefault(name)?.Transparency ?? 0, 0, 90);
        if (!int.TryParse(box.Text.Trim(), out var v))
        {
            box.Text = current.ToString();
            return;
        }
        v = Math.Clamp(v, 0, 90);
        if (v == current)
        {
            box.Text = v.ToString();
            return;
        }
        _model.SetProp(name, l => l.Transparency = v);
        RefreshPanel();
    }

    private CheckBox Toggle(LayerRow r, int col, string prop, bool value, Color bg)
    {
        var cb = new CheckBox
        {
            Checked = value,
            Location = new Point(ColX[col] + (ColW[col] - 16) / 2, 7),
            Size = new Size(16, 16),
            Tag = $"{r.Name}|{prop}",
            BackColor = bg,
        };
        cb.CheckedChanged += (_, _) =>
        {
            if (_building) return;
            var message = _model.Toggle(r.Name, prop);
            if (message != null)
            {
                _building = true;
                cb.Checked = !cb.Checked;
                _building = false;
                Say(message);
                return;
            }
            RefreshPanel();
        };
        return cb;
    }

    private void Select(string name)
    {
        _model.SelectedLayer = name;
        foreach (var (n, panel) in _rowPanels)
            RecolorRow(panel, n == name ? RowSelectedBg : _t.BgPanel);
    }

    private static void RecolorRow(Panel row, Color bg)
    {
        row.BackColor = bg;
        foreach (Control c in row.Controls)
            if (c is CheckBox or Button)
                c.BackColor = bg;
    }

    private void NewLayer()
    {
        var name = _model.NewLayer();
        if (name == null) return;
        if (_search.Text != _model.Query) _search.Text = _model.Query;
        _model.SelectedLayer = name;
        _renameAfter = name;
        RefreshPanel(force: true);
    }

    private void MakeCurrent()
    {
        if (_model.SelectedLayer is { } name) _model.SetCurrentLayer(name);
    }

    private void DeleteLayer()
    {
        var name = _model.SelectedLayer;
        var req = _model.RequestDelete(name);
        if (req.Error != null)
        {
            Say(req.Error);
            return;
        }
        if (req.ConfirmMessage != null)
        {
            var answer = MessageBox.Show(this, Loc.T(req.ConfirmMessage), Loc.T(req.ConfirmTitle),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
        }
        _model.DeleteConfirmed(name!);
        RefreshPanel(force: true);
    }

    private void BeginRename(string name)
    {
        if (name == "0")
        {
            Say("Layer 0 cannot be renamed.");
            return;
        }
        if (!_rowPanels.TryGetValue(name, out var row)) return;
        Control? nameButton = null;
        foreach (Control c in row.Controls)
            if (c is Button { FlatStyle: FlatStyle.Flat } b && Equals(b.Tag, name) && b.Location.X == ColX[1])
                nameButton = b;
        if (nameButton == null) return;
        row.Controls.Remove(nameButton);
        nameButton.Dispose();

        var inp = new TextBox
        {
            Text = name,
            Location = new Point(ColX[1], 4),
            Width = ColW[1] - 4,
            BackColor = _t.BgInput,
            ForeColor = _t.Fg,
        };
        row.Controls.Add(inp);
        inp.Focus();
        inp.SelectAll();
        var done = false;
        void Finish(bool ok)
        {
            if (done) return;
            done = true;
            var v = inp.Text.Trim();
            string? error = null;
            if (ok && v.Length > 0 && v != name)
            {
                error = _model.Rename(name, v);
                if (error == null) _model.SelectedLayer = v;
            }
            _wantFocusName = ok && error == null && v.Length > 0 ? v : name;
            RefreshPanel(force: true);
            if (error != null) Say(error);
        }
        inp.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                Finish(true);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                Finish(false);
            }
        };
        inp.Leave += (_, _) => Finish(true);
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

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Alt | Keys.N))
        {
            NewLayer();
            return true;
        }
        if (keyData == (Keys.Alt | Keys.C))
        {
            MakeCurrent();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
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

    private sealed record LwItem(int Value, string Label)
    {
        public string Display => Loc.T(Label);
    }
}
