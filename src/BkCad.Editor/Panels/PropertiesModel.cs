// Ported from reference/everything/src/cad/src/ui/properties.js (AGPL-3.0-only).
//
// The palette's state and edit pipeline without any windowing toolkit: a
// Render() produces sections of rows; the controls it hands out commit with
// the same rules as the reference inputs (Enter/blur commit, Escape restores,
// rejected values leave the drawing alone). Edits commit to the drawing the
// rows were built for, even after another drawing became active.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor.Panels;

/// <summary>What the palette needs from the application shell.</summary>
public interface IPropertiesHost
{
    Drawing? ActiveDrawing { get; }
    IReadOnlySet<int> Selection { get; }
    (double Cx, double Cy, double Width, double Height, double Scale) View { get; }
    /// <summary>Set color/linetype/lineweight for new objects (header fields).</summary>
    void ApplyCurrentProperty(string key, object? value);
    void SetCurrentLayer(string name);
}

public sealed record TypeOption(string Key, string Label)
{
    public string Display => Loc.T(Label);
}

public sealed class PropertiesSection
{
    public required string Title { get; init; }
    public bool Open { get; init; } = true;
    public List<PropRow> Rows { get; } = new();
}

public sealed class PropRow
{
    public required string Label { get; init; }
    public required PropControl Control { get; init; }
}

public sealed class PropertiesPanelState
{
    public List<TypeOption> TypeOptions { get; } = new();
    public int TypeIndex { get; set; } = -1;
    public bool TypeDisabled { get; set; }
    public List<PropertiesSection> Sections { get; } = new();
}

public abstract class PropControl
{
    /// <summary>Stable field key ("prop:{Label}"), the reference's data-key.</summary>
    public string Key = "";
}

/// <summary>A read-only value already formatted for display.</summary>
public sealed class RoControl : PropControl
{
    public string Text = "";
}

public enum PropInput { Length, Angle, Number, Text, Area, TextArea }

/// <summary>
/// A text input following the reference _input: commit parses the text and
/// rejects unparsable or out-of-range values, keeping the previous value;
/// Escape restores the last accepted text.
/// </summary>
public sealed class TextEditControl : PropControl
{
    public PropInput Input { get; init; }
    public string Display { get; init; } = "";
    public string Original { get; set; } = "";
    public string? Placeholder { get; init; }
    public bool Multiline => Input == PropInput.TextArea;

    /// <summary>Parses the typed text; null = unparsable.</summary>
    public required Func<string, object?> Parse { get; init; }
    /// <summary>Commits the parsed value; false = rejected (nothing changed).</summary>
    public required Func<object?, bool> CommitValue { get; init; }

    /// <summary>Returns false when the value was rejected (the input must flag it).</summary>
    public bool Commit(string text)
    {
        if (text == Original) return true;
        var v = Parse(text);
        if (v is null || (v is double d && !double.IsFinite(d))) return false;
        var prev = Original;
        Original = text;
        if (!CommitValue(v))
        {
            Original = prev;
            return false;
        }
        return true;
    }

    /// <summary>The text to show when the edit is cancelled.</summary>
    public string Cancel() => Original;
}

public sealed record SelectOption(object? Value, string Label)
{
    public string Display => Loc.T(Label);
}

/// <summary>A chooser whose entries are strings, numbers or booleans.</summary>
public sealed class SelectControl : PropControl
{
    public List<SelectOption> Options { get; } = new();
    public int SelectedIndex { get; set; } = -1;
    /// <summary>True while the selection has no single shared value.</summary>
    public bool HasVaries { get; set; }
    public Action<object?>? OnChange { get; set; }

    public void Choose(int index)
    {
        if (index < 0 || index >= Options.Count) return;
        if (Options[index].Value is null && HasVaries) return;
        OnChange?.Invoke(Options[index].Value);
    }

    /// <summary>
    /// The reference select(): a value the list lacks is still shown (first),
    /// and "Varies" heads the list when there is no shared value.
    /// </summary>
    public static SelectControl Build(IEnumerable<object> options, object? value, Action<object?> onChange,
        Func<object, string>? labelFn = null)
    {
        var list = options.ToList();
        var sel = new SelectControl { OnChange = onChange };
        if (value is null)
        {
            sel.Options.Add(new SelectOption(null, "Varies"));
            sel.HasVaries = true;
        }
        else if (!list.Any(o => KeyOf(o) == KeyOf(value))) list.Insert(0, value);
        foreach (var o in list)
            sel.Options.Add(new SelectOption(o, labelFn != null ? labelFn(o) : KeyOf(o)));
        sel.SelectedIndex = value is null
            ? 0
            : sel.Options.FindIndex(o => o.Value is not null && KeyOf(o.Value) == KeyOf(value));
        return sel;
    }

    private static string KeyOf(object o) => o switch
    {
        bool b => b ? "true" : "false",
        double d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => o.ToString() ?? "",
    };
}

/// <summary>An indexed (ACI) color button.</summary>
public sealed class ColorControl : PropControl
{
    public int? Value { get; init; }
    public string Label { get; init; } = "Varies";
    public Action<int>? OnPick { get; set; }

    public void Pick(int color) => OnPick?.Invoke(color);
}

public sealed class PropertiesModel
{
    private readonly IPropertiesHost _host;

    /// <summary>"all" or a type key (TypeKey of the reference).</summary>
    public string Filter = "all";
    public Dictionary<string, bool> Collapsed { get; } = new();

    /// <summary>The drawing the last render was built for (focus preservation).</summary>
    public Drawing? LastDrawing { get; private set; }

    public PropertiesModel(IPropertiesHost host) => _host = host;

    /// <summary>The drawing a render would belong to right now.</summary>
    public Drawing? ActiveDrawing => _host.ActiveDrawing;

    public PropertiesPanelState Render()
    {
        var state = new PropertiesPanelState();
        var d = _host.ActiveDrawing;
        if (d == null) return state;
        var sel = _host.Selection.Select(id => d.Get(id)).OfType<Entity>().ToList();

        var groups = new List<(EntityType Type, List<Entity> List)>();
        foreach (var e in sel)
        {
            var i = groups.FindIndex(g => g.Type == e.Type);
            if (i < 0) groups.Add((e.Type, [e]));
            else groups[i].List.Add(e);
        }

        if (sel.Count == 0)
        {
            state.TypeOptions.Add(new("none", "No selection"));
            state.TypeDisabled = true;
            state.TypeIndex = 0;
        }
        else
        {
            state.TypeDisabled = groups.Count == 1;
            if (groups.Count > 1) state.TypeOptions.Add(new("all", Loc.F("All ({0})", sel.Count)));
            foreach (var g in groups)
                state.TypeOptions.Add(new(PropertySpecs.TypeKey(g.Type),
                    Loc.F("{0} ({1})", Loc.T(PropertySpecs.TypeLabel(g.Type)), g.List.Count)));
            if (Filter != "all" && !groups.Any(g => PropertySpecs.TypeKey(g.Type) == Filter)) Filter = "all";
            if (groups.Count == 1) Filter = PropertySpecs.TypeKey(groups[0].Type);
            state.TypeIndex = Math.Max(0, state.TypeOptions.FindIndex(o => o.Key == Filter));
        }

        LastDrawing = d;
        if (sel.Count == 0)
        {
            state.Sections.Add(Section("General", CurrentFields(d), startCollapsed: false));
            state.Sections.Add(Section("View", ViewFields(d), startCollapsed: true));
            return state;
        }

        var ents = Filter == "all" ? sel : groups.FirstOrDefault(g => PropertySpecs.TypeKey(g.Type) == Filter).List ?? sel;
        state.Sections.Add(Section("General", GeneralFields(d, ents), startCollapsed: false));
        if (Filter != "all" || groups.Count == 1)
        {
            var type = ents[0].Type;
            var rows = PropertySpecs.Fields(type).Select(f => EntityField(d, ents, f)).ToList();
            var title = type is EntityType.Text or EntityType.MText ? "Text"
                : type is EntityType.Dimension or EntityType.Leader ? "Annotation"
                : type is EntityType.Hatch ? "Pattern"
                : type is EntityType.Insert ? "Block"
                : "Geometry";
            state.Sections.Add(Section(title, rows, startCollapsed: false));
            if (type == EntityType.Polyline && ents.Count == 1)
                state.Sections.Add(Section("Vertices", VertexFields(d, (PolylineEntity)ents[0]), startCollapsed: true));
        }

        state.TypeIndex = Math.Max(0, state.TypeOptions.FindIndex(o => o.Key == Filter));
        return state;
    }

    private PropertiesSection Section(string title, List<PropRow> rows, bool startCollapsed)
    {
        var closed = Collapsed.TryGetValue(title, out var c) ? c : startCollapsed;
        var s = new PropertiesSection { Title = title, Open = !closed };
        s.Rows.AddRange(rows);
        return s;
    }

    private static PropRow Row(string label, PropControl c)
    {
        c.Key = "prop:" + label;
        return new PropRow { Label = label, Control = c };
    }

    // Commit ------------------------------------------------------------------

    /// <summary>Commit one edit per object to the captured drawing, as one step.</summary>
    private static void ApplyField(Drawing d, List<Entity> ents, FieldSpec f, object? value)
    {
        d.Transaction("Change properties", () =>
        {
            foreach (var e in ents)
            {
                var cur = d.Get(e.Id);
                if (cur == null) continue;
                var next = cur.Clone();
                if (f.Set!(next, value)) d.Replace(e.Id, next);
            }
        });
    }

    private static void ApplyIds(Drawing d, IEnumerable<int> ids, string label, Action<Entity> mutate)
    {
        d.Transaction(label, () =>
        {
            foreach (var id in ids)
            {
                var cur = d.Get(id);
                if (cur == null) continue;
                var next = cur.Clone();
                mutate(next);
                d.Replace(id, next);
            }
        });
    }

    // General fields ------------------------------------------------------------

    private static object? Common(List<Entity> ents, Func<Entity, object?> get)
    {
        var first = get(ents[0]);
        foreach (var e in ents.Skip(1))
        {
            var v = get(e);
            var same = v is double dv && first is double df
                ? Math.Abs(dv - df) < 1e-12
                : Equals(v, first);
            if (!same) return null;
        }
        return first;
    }

    private static double? CommonDouble(List<Entity> ents, Func<Entity, double> get)
    {
        var first = get(ents[0]);
        foreach (var e in ents.Skip(1))
            if (Math.Abs(get(e) - first) >= 1e-12) return null;
        return first;
    }

    private List<PropRow> GeneralFields(Drawing d, List<Entity> ents)
    {
        var ids = ents.Select(e => e.Id).ToList();
        var rows = new List<PropRow>();

        var color = Common(ents, e => e.Color);
        rows.Add(Row("Color", new ColorControl
        {
            Value = color as int?,
            Label = color is int c ? BkCad.Core.Colors.ColorLabel(c) : "Varies",
            OnPick = v => ApplyIds(d, ids, "Change color", e => e.Color = v),
        }));

        var layer = Common(ents, e => e.Layer);
        var layerSel = SelectControl.Build(d.Layers.Keys.Cast<object>(), layer,
            v => ApplyIds(d, ids, "Change layer", e => e.Layer = (string)v!));
        rows.Add(Row("Layer", layerSel));

        var lt = Common(ents, e => e.Linetype);
        rows.Add(Row("Linetype", SelectControl.Build(
            new object[] { "ByLayer", "ByBlock" }.Concat(d.Linetypes.Keys.Cast<object>()), lt,
            v => ApplyIds(d, ids, "Change linetype", e => e.Linetype = (string)v!))));

        var ltscale = CommonDouble(ents, e => e.Ltscale);
        rows.Add(Row("Linetype scale", NumberCtl(ltscale,
            v => (double)v! > 0 && CommitNumber(() => ApplyIds(d, ids, "Change properties", e => e.Ltscale = (double)v!)))));

        var lw = Common(ents, e => e.Lineweight);
        rows.Add(Row("Lineweight", SelectControl.Build(
            PropertySpecs.LineweightOptions(), lw,
            v => ApplyIds(d, ids, "Change properties", e => e.Lineweight = Convert.ToInt32(v)),
            PropertySpecs.LwLabel)));
        return rows;
    }

    private List<PropRow> CurrentFields(Drawing d)
    {
        var hd = d.Header;
        var rows = new List<PropRow>();

        rows.Add(Row("Color", new ColorControl
        {
            Value = hd.Ccolor,
            Label = BkCad.Core.Colors.ColorLabel(hd.Ccolor),
            OnPick = v => _host.ApplyCurrentProperty("color", v),
        }));
        rows.Add(Row("Layer", SelectControl.Build(d.Layers.Keys.Cast<object>(), hd.Clayer,
            v => _host.SetCurrentLayer((string)v!))));
        rows.Add(Row("Linetype", SelectControl.Build(
            new object[] { "ByLayer", "ByBlock" }.Concat(d.Linetypes.Keys.Cast<object>()), hd.Cltype,
            v => _host.ApplyCurrentProperty("linetype", (string)v!))));
        rows.Add(Row("Lineweight", SelectControl.Build(
            PropertySpecs.LineweightOptions(), hd.Clweight,
            v => _host.ApplyCurrentProperty("lineweight", Convert.ToInt32(v)),
            PropertySpecs.LwLabel)));
        rows.Add(Row("Global linetype scale", NumberCtl(hd.Ltscale,
            v => (double)v! > 0 && CommitNumber(() => d.Transaction("Linetype scale", () => d.UpdateHeader(h => h.Ltscale = (double)v!))))));
        rows.Add(Row("Text height", LengthCtl(hd.TextHeight,
            v => (double)v! > 0 && CommitNumber(() => d.Transaction("Text height", () => d.UpdateHeader(h => h.TextHeight = (double)v!))), d)));
        return rows;
    }

    private static bool CommitNumber(Action a)
    {
        a();
        return true;
    }

    private List<PropRow> ViewFields(Drawing d)
    {
        var (cx, cy, w, h, scale) = _host.View;
        var hd = d.Header;
        return
        [
            Row("Center X", new RoControl { Text = Units.FormatLinear(cx, hd) }),
            Row("Center Y", new RoControl { Text = Units.FormatLinear(cy, hd) }),
            Row("Width", new RoControl { Text = Units.FormatLinear(w / scale, hd) }),
            Row("Height", new RoControl { Text = Units.FormatLinear(h / scale, hd) }),
        ];
    }

    private static List<PropRow> VertexFields(Drawing d, PolylineEntity ent)
    {
        var rows = new List<PropRow>();
        var n = Math.Min(ent.Pts.Count / 3, 200);
        for (var i = 0; i < n; i++)
        {
            var index = i;
            rows.Add(Row(Loc.F("Vertex {0} X", i + 1), LengthCtl(ent.Pts[i * 3],
                v => CommitNumber(() => EditVertex(d, ent.Id, index, 0, (double)v!)), d)));
            rows.Add(Row(Loc.F("Vertex {0} Y", i + 1), LengthCtl(ent.Pts[i * 3 + 1],
                v => CommitNumber(() => EditVertex(d, ent.Id, index, 1, (double)v!)), d)));
        }
        return rows;
    }

    private static void EditVertex(Drawing d, int id, int vertex, int k, double v)
    {
        if (d.Get(id) is not PolylineEntity cur) return;
        var pts = new List<double>(cur.Pts);
        if (vertex * 3 + k < pts.Count) pts[vertex * 3 + k] = v;
        d.Transaction("Edit vertex", () =>
        {
            var next = (PolylineEntity)cur.Clone();
            next.Pts = pts;
            d.Replace(id, next);
        });
    }

    // Entity fields ---------------------------------------------------------

    private PropRow EntityField(Drawing d, List<Entity> ents, FieldSpec f)
    {
        var vals = ents.Select(e => Safe(f.Get, e)).ToList();
        var same = vals.All(v => SameValue(v, vals[0]));
        var v = same ? vals[0] : null;

        if (f.Kind == PropKind.Ro) return Row(f.Label, new RoControl { Text = RoText(v, f, d) });

        var commit = (object? val) =>
        {
            ApplyField(d, ents, f, val);
            return true;
        };

        PropControl control = f.Kind switch
        {
            PropKind.Length => LengthCtl(DoubleOf(v),
                x => (f.Min == null || (double)x! >= f.Min) && commit(x), d),
            PropKind.Area => NumberCtl(DoubleOf(v),
                x => (double)x! > 0 && commit(x)),
            PropKind.Angle => AngleCtl(DoubleOf(v),
                x => (f.Valid == null || f.Valid((double)x!)) && commit(x), d),
            PropKind.Number => NumberCtl(DoubleOf(v), x => commit(x)),
            PropKind.Text => new TextEditControl
            {
                Input = PropInput.Text,
                Display = v as string ?? "",
                Original = v as string ?? "",
                Placeholder = f.Placeholder != null && v != null ? f.Placeholder : null,
                Parse = s => s,
                CommitValue = x => commit(x),
            },
            PropKind.TextArea => new TextEditControl
            {
                Input = PropInput.TextArea,
                Display = v as string ?? "",
                Original = v as string ?? "",
                Parse = s => s,
                CommitValue = x => commit(x),
            },
            PropKind.Bool => SelectControl.Build([true, false], v,
                x => commit((bool)x!), b => (bool)b ? "Yes" : "No"),
            PropKind.Select => SelectControl.Build(
                (f.Options ?? f.TableOptions!(d).ToArray()).Cast<object>(), v,
                x => commit(x), f.LabelFn),
            _ => throw new InvalidOperationException(f.Kind.ToString()),
        };
        return Row(f.Label, control);
    }

    private static object? Safe(Func<Entity, object?> get, Entity e)
    {
        try { return get(e); } catch { return double.NaN; }
    }

    private static bool SameValue(object? a, object? b) =>
        a is double da && b is double db
            ? Math.Abs(da - db) < 1e-12
            : Equals(a, b);

    private static double? DoubleOf(object? v) => v is double d ? d : null;

    private string RoText(object? v, FieldSpec f, Drawing d)
    {
        if (v == null) return "Varies";
        var hd = d.Header;
        switch (f.Fmt)
        {
            case RoFormat.Angle:
                return Units.FormatAngle((double)v, hd, symbol: true);
            case RoFormat.Int:
                return Convert.ToInt64(v).ToString(System.Globalization.CultureInfo.InvariantCulture);
            case RoFormat.Bool:
                return (bool)v ? "Yes" : "No";
            case RoFormat.Text:
                return v.ToString() ?? "";
            case RoFormat.Area:
                return double.IsFinite((double)v)
                    ? ((double)v).ToString("F" + Math.Max(0, hd.LinearPrecision),
                        System.Globalization.CultureInfo.InvariantCulture)
                    : "";
            case RoFormat.Dim:
            {
                var ent = (DimensionEntity)v;
                var clone = (DimensionEntity)ent.Clone();
                clone.Text = "";
                var ds = d.DimStyles.GetValueOrDefault(ent.Style) ?? d.DimStyles.GetValueOrDefault("Standard");
                return Dims.DimensionText(clone, ds, hd);
            }
            default:
                return double.IsFinite((double)v)
                    ? Units.FormatLinear((double)v, hd)
                    : "";
        }
    }

    // Input builders --------------------------------------------------------

    private static TextEditControl LengthCtl(double? v, Func<object?, bool> onCommit, Drawing d)
    {
        var hd = d.Header;
        var display = v is { } x && double.IsFinite(x) ? Units.FormatLinear(x, hd) : "";
        return new TextEditControl
        {
            Input = PropInput.Length,
            Display = display,
            Original = display,
            Placeholder = v is null ? "Varies" : null,
            Parse = s => Units.ParseLength(s, hd),
            CommitValue = onCommit,
        };
    }

    private static TextEditControl AngleCtl(double? v, Func<object?, bool> onCommit, Drawing d)
    {
        var hd = d.Header;
        var display = v is { } x && double.IsFinite(x) ? Units.FormatDirection(x, hd) : "";
        return new TextEditControl
        {
            Input = PropInput.Angle,
            Display = display,
            Original = display,
            Placeholder = v is null ? "Varies" : null,
            Parse = s => Units.ParseAngle(s, hd),
            CommitValue = onCommit,
        };
    }

    private static TextEditControl NumberCtl(double? v, Func<object?, bool> onCommit)
    {
        var display = v is { } x && double.IsFinite(x) ? NumberText(x) : "";
        return new TextEditControl
        {
            Input = PropInput.Number,
            Display = display,
            Original = display,
            Placeholder = v is null ? "Varies" : null,
            Parse = s => s.Trim() == "" ? null : ParseNumber(s),
            CommitValue = onCommit,
        };
    }

    private static object? ParseNumber(string s) =>
        double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? v
            : double.NaN;

    private static string NumberText(double v) =>
        Math.Round(v, 6).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
}
