// Ported from reference/everything/src/cad/src/ui/dialogs.js styleManager,
// textStylesDialog and dimStylesDialog (AGPL-3.0-only): a style list with
// New / Set current / Delete and a field form; OK applies every change in one
// transaction.

using System.Globalization;
using System.Reflection;
using BkCad.Core;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class StyleDialog : ShellDialog
{
    private sealed record FieldSpec(string Key, string Label, string Kind,
        Func<IEnumerable<ComboOption>>? Options = null, double? Min = null, double? Max = null,
        string? Hint = null, bool Degrees = false);

    private static readonly FieldSpec[] TextFields =
    [
        new("font", "Font", "select", () => [new("sans", "Drafting (proportional)"), new("mono", "Drafting (fixed width)")]),
        new("height", "Height", "number", Min: 0, Hint: "0 asks for the height each time text is placed."),
        new("widthFactor", "Width factor", "number", Min: 0.01),
        new("oblique", "Oblique angle (degrees)", "number", Min: -85, Max: 85, Hint: "From -85 to 85.", Degrees: true),
    ];

    private static readonly FieldSpec[] DimFields =
    [
        new("textStyle", "Text style", "select"),
        new("textHeight", "Text height", "number", Min: 0.0001),
        new("arrowType", "Arrowheads", "select", () =>
        [
            new("closed", "Closed filled"), new("open", "Open"), new("tick", "Architectural tick"),
            new("dot", "Dot"), new("none", "None"),
        ]),
        new("arrowSize", "Arrow size", "number", Min: 0),
        new("precision", "Precision (decimal places)", "select", () =>
            Enumerable.Range(0, 7).Select(p => new ComboOption((object)p, p.ToString()))),
        new("textPlacement", "Text placement", "select", () =>
            [new("above", "Above the line"), new("centered", "Centered in the line")]),
        new("textAlign", "Text alignment", "select", () =>
            [new("aligned", "Aligned with the line"), new("horizontal", "Horizontal")]),
        new("extOffset", "Extension line offset", "number", Min: 0),
        new("extExtend", "Extend beyond dimension line", "number", Min: 0),
        new("textGap", "Text gap", "number", Min: 0),
        new("scale", "Overall scale", "number", Min: 0.0001),
        new("prefix", "Prefix", "text"),
        new("suffix", "Suffix", "text"),
        new("trailingZeros", "Keep trailing zeros", "bool"),
    ];

    private readonly Drawing _d;
    private readonly bool _dim;
    private readonly List<string> _names;
    private readonly Dictionary<string, object> _work = new();
    private string _current;
    private string _selected;
    private readonly ListBox _list = new();
    private readonly TableLayoutPanel _formHost;
    private readonly Label _status;
    private bool _rebuilding;

    private StyleDialog(Drawing drawing, bool dim) : base(dim ? "Dimension styles" : "Text styles", 640)
    {
        _d = drawing;
        _dim = dim;
        if (dim)
        {
            _names = drawing.DimStyles.Keys.ToList();
            foreach (var (n, st) in drawing.DimStyles) _work[n] = st.Clone();
        }
        else
        {
            _names = drawing.TextStyles.Keys.ToList();
            foreach (var (n, st) in drawing.TextStyles) _work[n] = st.Clone();
        }
        _current = dim ? drawing.Header.DimStyle : drawing.Header.TextStyle;
        if (!_work.ContainsKey(_current)) _current = _names.FirstOrDefault() ?? "Standard";
        _selected = _current;

        var s = ChromeStyle.Scale(this);
        _list.DrawMode = DrawMode.OwnerDrawFixed;
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.BackColor = T.BgElev;
        _list.ForeColor = T.Fg;
        _list.IntegralHeight = false;
        _list.ItemHeight = (int)(24 * s);
        _list.Width = (int)(238 * s);
        _list.Height = (int)(240 * s);
        _list.Margin = new Padding(0, 0, 0, 4);
        _list.DrawItem += DrawStyleRow;
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_rebuilding || _list.SelectedItem is not string name) return;
            _selected = name;
            RenderForm();
        };

        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0), WrapContents = false };
        var add = Dlg.SmallButton("New");
        add.Click += (_, _) => NewStyle();
        var cur = Dlg.SmallButton("Set current");
        cur.Click += (_, _) =>
        {
            _current = _selected;
            RenderList();
        };
        var del = Dlg.SmallButton("Delete");
        del.Click += (_, _) => DeleteStyle();
        actions.Controls.Add(add);
        actions.Controls.Add(cur);
        actions.Controls.Add(del);

        _status = Dlg.Label("", muted: true);
        _status.MaximumSize = new Size((int)(238 * s), 0);

        var left = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        left.RowCount = 3;
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.Controls.Add(_list, 0, 0);
        left.Controls.Add(actions, 0, 1);
        left.Controls.Add(_status, 0, 2);

        _formHost = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding((int)(14 * s), 0, 0, 0) };
        _formHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var two = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
        two.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, (int)(252 * s)));
        two.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        left.Dock = DockStyle.Top;
        _formHost.Dock = DockStyle.Top;
        two.Controls.Add(left, 0, 0);
        two.Controls.Add(_formHost, 1, 0);

        Add(two);
        RenderList();
        RenderForm();

        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
    }

    public static void Show(IWin32Window owner, Drawing drawing, bool dim)
    {
        using var dlg = new StyleDialog(drawing, dim);
        dlg.ShowDialog(owner);
    }

    private FieldSpec[] Fields => _dim ? DimFields : TextFields;

    private void RenderList()
    {
        _rebuilding = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var n in _work.Keys) _list.Items.Add(n);
        _list.SelectedItem = _selected;
        _list.EndUpdate();
        _rebuilding = false;
    }

    private void DrawStyleRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        var name = (string)_list.Items[e.Index];
        var s = e.Graphics.DpiX / 96f;
        if ((e.State & DrawItemState.Selected) != 0)
        {
            using var sel = new SolidBrush(T.AccentSoft);
            e.Graphics.FillRectangle(sel, e.Bounds);
        }
        var mid = e.Bounds.Y + (e.Bounds.Height - Font.Height) / 2;
        TextRenderer.DrawText(e.Graphics, name, Font, new Point(e.Bounds.X + (int)(6 * s), mid),
            T.Fg, TextFormatFlags.NoPadding);
        if (name == _current)
        {
            var badge = "Current";
            var w = TextRenderer.MeasureText(e.Graphics, badge, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(e.Graphics, badge, Font,
                new Point(e.Bounds.Right - (int)(8 * s) - w, mid), T.FgMuted, TextFormatFlags.NoPadding);
        }
    }

    private void NewStyle()
    {
        var name = Schema.FreeTableName(_work.Keys, "Style");
        var baseStyle = _work[_selected];
        var st = _dim ? (object)((DimStyle)baseStyle).Clone() : ((TextStyle)baseStyle).Clone();
        SetField(st, "name", name);
        _work[name] = st;
        _selected = name;
        RenderList();
        RenderForm();
    }

    private void DeleteStyle()
    {
        if (_selected == "Standard" || _selected == _current)
        {
            _status.Text = Loc.T("The current and Standard styles cannot be deleted.");
            return;
        }
        var n = UseCount(_selected);
        if (n != 0)
        {
            _status.Text = Loc.F("\"{0}\" is used by {1} object{2} or style{3} and cannot be deleted.",
                _selected, n, n == 1 ? "" : "s", n == 1 ? "" : "s");
            return;
        }
        _status.Text = "";
        _work.Remove(_selected);
        _selected = _current;
        RenderList();
        RenderForm();
    }

    private int UseCount(string name)
    {
        var count = 0;
        void Scan(IEnumerable<Entity> list)
        {
            foreach (var e in list)
            {
                if (_dim)
                {
                    if (e is DimensionEntity or LeaderEntity && StyleName(e) == name) count++;
                }
                else if (e is TextEntity or MTextEntity && StyleName(e) == name) count++;
            }
        }
        Scan(_d.Entities);
        foreach (var b in _d.Blocks.Values) Scan(b.Entities);
        if (!_dim) count += _d.DimStyles.Values.Count(s => s.TextStyle == name);
        return count;
    }

    private static string StyleName(Entity e) => e switch
    {
        TextEntity t => t.Style,
        MTextEntity t => t.Style,
        DimensionEntity d => d.Style,
        LeaderEntity l => l.Style,
        _ => "",
    };

    private void RenderForm()
    {
        _formHost.SuspendLayout();
        _formHost.Controls.Clear();
        var st = _work[_selected];
        var rows = 0;
        foreach (var f in Fields)
        {
            if (f.Kind == "bool")
            {
                var c = Dlg.Check(f.Label, (bool)GetField(st, f.Key)!);
                c.Dock = DockStyle.Top;
                _formHost.RowCount = ++rows;
                _formHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _formHost.Controls.Add(c, 0, rows - 1);
                c.CheckedChanged += (_, _) => Set(st, f.Key, c.Checked);
                continue;
            }
            Control ctl;
            if (f.Kind == "select")
            {
                IEnumerable<ComboOption> opts = f.Key == "textStyle"
                    ? _d.TextStyles.Keys.Select(k => new ComboOption((object)k, k))
                    : f.Options!();
                var cb = Dlg.Combo(opts, GetField(st, f.Key));
                cb.SelectedIndexChanged += (_, _) =>
                {
                    if (cb.SelectedItem is ComboOption o) SetField(st, f.Key, o.Value);
                };
                ctl = cb;
            }
            else if (f.Kind == "text")
            {
                var tb = Dlg.Input((string)GetField(st, f.Key)!);
                void Commit() => Set(st, f.Key, tb.Text);
                tb.Leave += (_, _) => Commit();
                tb.KeyDown += (_, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        Commit();
                    }
                };
                ctl = tb;
            }
            else
            {
                var shown = (double)GetField(st, f.Key)!;
                var tb = Dlg.Input(Num(f.Degrees ? shown * 180 / Math.PI : shown));
                void Commit()
                {
                    var ok = double.TryParse(tb.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                             && double.IsFinite(v)
                             && v >= (f.Min ?? double.NegativeInfinity)
                             && v <= (f.Max ?? double.PositiveInfinity);
                    if (!ok)
                    {
                        tb.Text = Num(f.Degrees ? (double)GetField(st, f.Key)! * 180 / Math.PI : (double)GetField(st, f.Key)!);
                        tb.BackColor = T.IsDark ? Color.FromArgb(92, 36, 36) : Color.FromArgb(255, 205, 205);
                        var timer = new System.Windows.Forms.Timer { Interval = 1200 };
                        timer.Tick += (_, _) =>
                        {
                            timer.Dispose();
                            if (!tb.IsDisposed) tb.BackColor = T.BgInput;
                        };
                        timer.Start();
                        return;
                    }
                    SetField(st, f.Key, f.Degrees ? v * Math.PI / 180 : v);
                }
                tb.Leave += (_, _) => Commit();
                tb.KeyDown += (_, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        Commit();
                    }
                };
                ctl = tb;
            }
            var row = Dlg.Field(f.Label, ctl, f.Hint);
            _formHost.RowCount = ++rows;
            _formHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _formHost.Controls.Add(row, 0, rows - 1);
        }
        _formHost.ResumeLayout();
    }

    private static string Num(double v) => v.ToString("0.#########", CultureInfo.InvariantCulture);

    private static FieldInfo Find(object o, string key) =>
        o.GetType().GetField(key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)!;

    private static object? GetField(object o, string key) => Find(o, key).GetValue(o);

    private static void Set(object o, string key, object v) => SetField(o, key, v);

    private static void SetField(object o, string key, object v)
    {
        var f = Find(o, key);
        try
        {
            f.SetValue(o, Convert.ChangeType(v, f.FieldType, CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            AppLog.Warn($"Style dialog could not apply option value for '{key}'.", ex);
        }
    }

    private void SetField(object o, string key, double v) => SetFieldRaw(o, key, v);

    private static void SetFieldRaw(object o, string key, double v)
    {
        var f = Find(o, key);
        f.SetValue(o, f.FieldType == typeof(int) ? (int)Math.Round(v) : v);
    }

    private bool Apply()
    {
        var kind = _dim ? TableKind.DimStyles : TableKind.TextStyles;
        var label = _dim ? "Dimension styles" : "Text styles";
        var removed = _names.Where(n => !_work.ContainsKey(n)).ToList();
        _d.Transaction(label, () =>
        {
            foreach (var n in removed) _d.SetTable<object>(kind, n, null);
            foreach (var (n, st) in _work)
            {
                if (_dim) _d.SetTable(kind, n, (DimStyle)st);
                else _d.SetTable(kind, n, (TextStyle)st);
            }
            _d.UpdateHeader(h =>
            {
                if (_dim) h.DimStyle = _current;
                else h.TextStyle = _current;
            });
        });
        return true;
    }
}
