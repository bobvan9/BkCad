// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Equations and Global Variables dialog.

using System.Globalization;
using System.Text.RegularExpressions;
using BkCad.App.Chrome;
using BkCad.Parametric.Model;

namespace BkCad.App.Parametric;

internal sealed class EquationsDialog : ParaFormDialog
{
    private static readonly Regex NameRx = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
    private const float HeadRowH = 29.3f;
    private const float RowH = 41f;
    private const float AddH = 26f;

    private sealed class Row
    {
        public Variable V = null!;
        public TextBox Name = null!;
        public TextBox Expr = null!;
        public RectangleF NameRect;
        public RectangleF ExprRect;
        public RectangleF DelRect;
        public string ResultText = "";
        public bool ResultError;
    }

    private readonly List<Variable> _rows;
    private readonly List<(string Id, string Was)> _originalNames = new();
    private readonly Dictionary<string, string> _origById = new();
    private readonly HashSet<string> _variableIds = new();
    private readonly Dictionary<Variable, string> _linked = new();
    private readonly Dictionary<string, int> _dimUses = new();
    private readonly List<Row> _cells = new();
    private readonly System.Windows.Forms.Timer _typing = new() { Interval = 250 };
    private Row? _typingRow;
    private string _typingText = "";
    private bool _refreshing;
    private string _errorText = "";
    private readonly string _introText;

    private float _introH;
    private float _tableTop;
    private float _addTop;
    private float _errTop;
    private float _errH;
    private readonly float[] _colX = new float[5];
    private readonly float[] _colW = new float[5];

    public EquationsDialog(PartDocument doc) : base("Equations and Global Variables", wide: true,
        new FootSpec("Cancel", "cancel"), new FootSpec("OK", "ok", primary: true))
    {
        _rows = doc.Variables.Select(v => v.Clone()).ToList();
        foreach (var v in doc.Variables)
        {
            _originalNames.Add((v.Id, v.Name));
            _origById[v.Id] = v.Name;
            _variableIds.Add(v.Id);
        }
        // Feature values and sketch dimensions that use each variable.
        var saved = doc.Variables;
        doc.Variables = new List<Variable>();
        try
        {
            Document.MapExpressions(doc, (src, _) =>
            {
                var body = src.StartsWith('=') ? src[1..] : src;
                foreach (var n in Expr.ReferencedNames(body).Distinct())
                    _dimUses[n] = _dimUses.TryGetValue(n, out var c) ? c + 1 : 1;
                return src;
            });
        }
        finally
        {
            doc.Variables = saved;
        }
        _introText = "Define named values, then type \"=\" and a name (for example =Width/2) in any dimension or feature value to link it. Values use the part's units (" +
                     Units.UNIT_SYSTEMS[doc.Units].Length + ", degrees).";
        _typing.Tick += (_, _) => OnTypingTick();
        DrawRows();
    }

    /// <summary>Applies the accepted edits to the document, carrying renames into equations.</summary>
    public void Apply(DocStore store)
    {
        var doc = store.Doc;
        var renamed = new Dictionary<string, NameReplacement>();
        foreach (var r in _rows)
        {
            if (_origById.TryGetValue(r.Id, out var was) && was != r.Name) renamed[was] = r.Name;
        }
        var before = Expr.EvaluateVariables(doc.Variables.Select(v => (v.Name, v.Expr)).ToList()).Values;
        foreach (var (id, was) in _originalNames)
        {
            if (_rows.Any(r => r.Id == id || r.Name == was) || !before.TryGetValue(was, out var value)) continue;
            renamed[was] = value;
        }
        var rows = _rows;
        store.Change("Edit equations", d =>
        {
            d.Variables = new List<Variable>();
            if (renamed.Count > 0) Document.MapExpressions(d, (src, _) => Expr.RenameReferences(src, renamed));
            d.Variables = rows;
        });
    }

    private string UsedText(Variable v)
    {
        var key = _origById.TryGetValue(v.Id, out var was) ? was : v.Name;
        return (_dimUses.TryGetValue(key, out var n) ? n : 0).ToString(CultureInfo.InvariantCulture);
    }

    private void DrawRows()
    {
        _typing.Stop();
        _typingRow = null;
        foreach (var c in _cells)
        {
            RemoveInput(c.Name);
            RemoveInput(c.Expr);
        }
        _cells.Clear();
        for (var i = 0; i < _rows.Count; i++)
        {
            var v = _rows[i];
            if (!_linked.ContainsKey(v)) _linked[v] = v.Name;
            var name = AddInput(v.Name);
            var expr = AddInput(v.Expr);
            name.AccessibleName = "Name of variable " + (i + 1).ToString(CultureInfo.InvariantCulture);
            var row = new Row { V = v, Name = name, Expr = expr };
            name.Leave += (_, _) => OnNameLeave(row);
            expr.TextChanged += (_, _) => OnExprInput(row);
            expr.Leave += (_, _) => OnExprLeave(row);
            _cells.Add(row);
        }
        RefreshCells();
    }

    private void ShowResults(List<(string Name, string Expr)> trial)
    {
        var (values, errors) = Expr.EvaluateVariables(trial);
        for (var i = 0; i < trial.Count && i < _cells.Count; i++)
        {
            var c = _cells[i];
            var name = trial[i].Name;
            if (errors.TryGetValue(name, out var e))
            {
                c.ResultText = e;
                c.ResultError = true;
            }
            else if (values.TryGetValue(name, out var val))
            {
                c.ResultText = Units.FormatNumber(val, 4);
                c.ResultError = false;
            }
            else
            {
                c.ResultText = "";
                c.ResultError = false;
            }
        }
    }

    private void RefreshCells()
    {
        _typing.Stop();
        _typingRow = null;
        var trial = _rows.Select(v => (v.Name, v.Expr)).ToList();
        var (values, errors) = Expr.EvaluateVariables(trial);
        _refreshing = true;
        try
        {
            foreach (var c in _cells)
            {
                var v = c.V;
                if (c.Expr.Text != v.Expr) c.Expr.Text = v.Expr;
                c.Expr.AccessibleName = "Value or expression of " + (v.Name.Length > 0 ? v.Name : "variable");
                if (errors.TryGetValue(v.Name, out var e))
                {
                    c.ResultText = e;
                    c.ResultError = true;
                }
                else if (values.TryGetValue(v.Name, out var val))
                {
                    c.ResultText = Units.FormatNumber(val, 4);
                    c.ResultError = false;
                }
                else
                {
                    c.ResultText = "";
                    c.ResultError = false;
                }
                SetInputInvalid(c.Expr, errors.ContainsKey(v.Name));
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void OnExprInput(Row row)
    {
        if (_refreshing) return;
        _typingRow = row;
        _typingText = row.Expr.Text;
        _typing.Stop();
        _typing.Start();
    }

    private void OnTypingTick()
    {
        _typing.Stop();
        if (_typingRow == null) return;
        var row = _typingRow;
        var text = _typingText.Trim();
        var trial = _rows.Select(r => r == row.V ? (r.Name, text) : (r.Name, r.Expr)).ToList();
        ShowResults(trial);
        Relayout();
    }

    private void OnExprLeave(Row row)
    {
        if (_refreshing) return;
        if (row.Expr.Text == row.V.Expr) return;
        row.V.Expr = row.Expr.Text.Trim();
        RefreshCells();
        Relayout();
    }

    private void OnNameLeave(Row row)
    {
        if (_refreshing) return;
        if (row.Name.Text.Trim() == row.V.Name) return;
        CommitName(row);
    }

    private void CommitName(Row row)
    {
        var v = row.V;
        var was = _linked[v];
        SetInputInvalid(row.Name, false);
        v.Name = row.Name.Text.Trim();
        var renamed = new Dictionary<string, NameReplacement> { [was] = v.Name };
        var shared = _rows.Any(r => r != v && (r.Name == was || r.Name == v.Name || (_linked.TryGetValue(r, out var lr) && lr == v.Name)));
        if (NameRx.IsMatch(v.Name) && !shared)
        {
            foreach (var r in _rows)
                if (r != v) r.Expr = Expr.RenameReferences(r.Expr, renamed);
            _linked[v] = v.Name;
        }
        RefreshCells();
        Relayout();
    }

    private void CommitFocusedEdit()
    {
        if (ActiveControl is not TextBox box) return;
        foreach (var row in _cells)
        {
            if (row.Name == box)
            {
                if (row.Name.Text.Trim() != row.V.Name) CommitName(row);
                return;
            }
            if (row.Expr == box)
            {
                if (row.Expr.Text == row.V.Expr) return;
                row.V.Expr = row.Expr.Text.Trim();
                RefreshCells();
                Relayout();
                return;
            }
        }
    }

    protected override void OnHit(string id)
    {
        if (id == "add")
        {
            CommitFocusedEdit();
            var n = _rows.Count + 1;
            while (_rows.Any(r => r.Name == "Var" + n.ToString(CultureInfo.InvariantCulture))) n++;
            _rows.Add(new Variable { Id = Ids.UniqueId("v", _variableIds), Name = "Var" + n.ToString(CultureInfo.InvariantCulture), Expr = "10" });
            DrawRows();
            Relayout();
            if (_cells.Count > 0) FocusInput(_cells[^1].Name);
            return;
        }
        if (id.StartsWith("del:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) &&
            i >= 0 && i < _rows.Count)
        {
            CommitFocusedEdit();
            _rows.RemoveAt(i);
            DrawRows();
            Relayout();
            if (_cells.Count > 0) FocusInput(_cells[Math.Min(i, _cells.Count - 1)].Name);
            else Focus();
        }
    }

    protected override bool OnAction(string value)
    {
        if (value != "ok") return true;
        CommitFocusedEdit();
        foreach (var c in _cells) SetInputInvalid(c.Name, false);
        for (var i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            if (!NameRx.IsMatch(r.Name))
                return Fault(_cells[i], false, "\"" + r.Name + "\" is not a valid name. Use letters, digits and underscores, starting with a letter.");
        }
        for (var i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            // Checked for new and renamed variables only, so a part saved with such a name still opens here.
            var sameAsSaved = _origById.TryGetValue(r.Id, out var was) && was == r.Name;
            if (!sameAsSaved && Expr.ReservedName(r.Name))
                return Fault(_cells[i], false, "\"" + r.Name + "\" is a constant, unit or function name. Choose another name.");
        }
        var names = _rows.Select(r => r.Name).ToList();
        for (var i = 0; i < _rows.Count; i++)
        {
            if (names.IndexOf(names[i]) != i)
                return Fault(_cells[i], false, "Variable names must be unique.");
        }
        var (_, errors) = Expr.EvaluateVariables(_rows.Select(r => (r.Name, r.Expr)).ToList());
        var broken = _rows.FindIndex(r => errors.ContainsKey(r.Name));
        if (broken >= 0)
            return Fault(_cells[broken], true, "Fix the errors first: " + string.Join("; ", errors.Select(kv => kv.Key + ": " + kv.Value)));
        return true;
    }

    private bool Fault(Row row, bool exprField, string message)
    {
        _errorText = message;
        if (!exprField) SetInputInvalid(row.Name, true);
        Relayout();
        FocusInput(exprField ? row.Expr : row.Name);
        return false;
    }

    protected override void OnDialogShown()
    {
        if (_cells.Count > 0) FocusInput(_cells[0].Name);
    }

    protected override void OnDialogClosed()
    {
        _typing.Stop();
        _typing.Dispose();
    }

    protected override void LayoutBody(Graphics g, float contentW)
    {
        _introH = WrappedTextH(g, _introText, 13, contentW);
        _tableTop = _introH + 12;
        var mono = ChromeStyle.Ui(12, mono: true);
        var bold = ChromeStyle.Ui(12, bold: true);
        var m2 = Math.Max(ChromeStyle.Measure(g, "Evaluates to", bold).Width, MaxMeasure(g, _cells.Select(c => c.ResultText), mono));
        var m3 = Math.Max(ChromeStyle.Measure(g, "Used by", bold).Width, MaxMeasure(g, _cells.Select(c => UsedText(c.V)), mono));
        var mxw = new[] { 179f, 179f, 16 + (float)Math.Ceiling(m2), 16 + (float)Math.Ceiling(m3), 44f };
        var cols = ProportionalColumns(contentW, mxw);
        var x = 0f;
        for (var i = 0; i < 5; i++)
        {
            _colX[i] = x;
            _colW[i] = cols[i];
            x += cols[i];
        }
        var rowTop = _tableTop + HeadRowH;
        for (var i = 0; i < _cells.Count; i++)
        {
            var c = _cells[i];
            c.NameRect = new RectangleF(_colX[0] + 8, rowTop + 7.5f, _colW[0] - 16, 26);
            c.ExprRect = new RectangleF(_colX[1] + 8, rowTop + 7.5f, _colW[1] - 16, 26);
            c.DelRect = new RectangleF(_colX[4] + 8, rowTop + 6.5f, 28, 28);
            PlaceInput(c.Name, c.NameRect);
            PlaceInput(c.Expr, c.ExprRect);
            AddHit("del:" + i.ToString(CultureInfo.InvariantCulture), c.DelRect);
            rowTop += RowH;
        }
        _addTop = rowTop + 12;
        AddHit("add", new RectangleF(0, _addTop, contentW, AddH));
        _errTop = _addTop + AddH + 12;
        _errH = _errorText.Length > 0 ? WrappedTextH(g, _errorText, 12, contentW) : 0;
        ContentH = _errTop + _errH;
    }

    protected override void PaintBody(Graphics g)
    {
        PaintWrapped(g, _introText, 13, "--text-2", new RectangleF(0, 0, ContentW, _introH));
        var bold = ChromeStyle.Ui(12, bold: true);
        var header = new[] { "Name", "Value / Equation", "Evaluates to", "Used by" };
        for (var i = 0; i < header.Length; i++)
            ChromeStyle.Text(g, header[i], bold, ParametricTheme.Color("--text-2"),
                new RectangleF(ViewX(_colX[i] + 8), ViewY(_tableTop), _colW[i] - 16, HeadRowH - 1), StringAlignment.Near);
        Rule(g, _tableTop + HeadRowH);
        var rowTop = _tableTop + HeadRowH;
        var mono = ChromeStyle.Ui(12, mono: true);
        for (var i = 0; i < _cells.Count; i++)
        {
            var c = _cells[i];
            PaintInputBox(g, c.NameRect, c.Name);
            PaintInputBox(g, c.ExprRect, c.Expr);
            ChromeStyle.Text(g, c.ResultText, mono, ParametricTheme.Color(c.ResultError ? "--danger" : "--text"),
                new RectangleF(ViewX(_colX[2] + 8), ViewY(rowTop), _colW[2] - 16, RowH - 1), StringAlignment.Near);
            ChromeStyle.Text(g, UsedText(c.V), mono, ParametricTheme.Color("--text"),
                new RectangleF(ViewX(_colX[3] + 8), ViewY(rowTop), _colW[3] - 16, RowH - 1), StringAlignment.Near);
            var id = "del:" + i.ToString(CultureInfo.InvariantCulture);
            var hot = IsHover(id);
            if (hot) ChromeStyle.Fill(g, ViewRect(c.DelRect), 3, ParametricTheme.Color("--hover"));
            var dr = ViewRect(c.DelRect);
            ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon("trash"), new RectangleF(dr.X + 6, dr.Y + 6, 16, 16),
                ParametricTheme.Color(hot ? "--text" : "--text-2"));
            Rule(g, rowTop + RowH);
            rowTop += RowH;
        }
        PaintSmallButton(g, new RectangleF(0, _addTop, ContentW, AddH), "plus", "Add variable", IsHover("add"));
        if (_errH > 0) PaintWrapped(g, _errorText, 12, "--danger", new RectangleF(0, _errTop, ContentW, _errH));
    }
}
