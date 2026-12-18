// Ported from reference/everything/src/parametric/src/app/taskpane.ts (AGPL-3.0-only).
// The Appearance dialog (the task pane's appearance tab): part colour swatches
// and a custom colour. With a part or sub-assembly selected in the assembly
// tree, the choice colours only that component; otherwise it colours the whole part.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Platform;

namespace BkCad.App.ThreeD;

internal sealed class AppearanceDialog : ThreeDFormDialog
{
    private const int Columns = 6;

    private static readonly (string Hex, string Label)[] Swatches =
    {
        ("#b8c4d2", "Light steel"), ("#d0d3d8", "Silver"), ("#8e9aa8", "Steel grey"),
        ("#5d6b7c", "Slate"), ("#3a4452", "Charcoal"), ("#c9b28b", "Sand"),
        ("#d48a4e", "Copper"), ("#c45a4a", "Brick red"), ("#c9a33d", "Brass"),
        ("#6aa36a", "Green"), ("#4f8fc0", "Blue"), ("#7a6bc2", "Violet"),
        ("#e8eaed", "White"), ("#a9a39a", "Warm grey"), ("#7a5230", "Brown"),
        ("#23262b", "Black"), ("#d64545", "Crimson"), ("#e07a5f", "Coral"),
        ("#e3b23c", "Gold"), ("#3f9b6e", "Emerald"), ("#2f8f8f", "Teal"),
        ("#2c5aa0", "Navy"), ("#4b3f9e", "Indigo"), ("#cf6fa8", "Pink"),
    };

    private const string DefaultHex = "#b8c4d2";
    private const string ScopeHint = "Select a part or sub-assembly in the assembly tree to colour only it.";

    private readonly ThreeDWorkspace _app;
    private readonly AssemblyNode? _target;
    private RectangleF _labelRect, _hintRect, _gridRect, _customLabelRect, _customRect;
    private readonly RectangleF[] _swatchRects = new RectangleF[Swatches.Length];
    private float _cell, _hintH;
    private bool _hasHint;
    private string _label = "";

    public AppearanceDialog(ThreeDWorkspace app)
        : base(Loc.T("Appearance"), wide: false,
            new FootSpec(Loc.T("Reset colour"), "reset"),
            new FootSpec(Loc.IsZh ? "关闭" : "Close", "close", primary: true))
    {
        _app = app;
        _target = app.AppearanceTarget();
    }

    private static Color Css(string? hex)
    {
        if (string.IsNullOrEmpty(hex)) return Color.Black;
        var c = Theme.ParseColor(hex);
        return Color.FromArgb(255,
            (int)Math.Round(Math.Clamp(c[0], 0, 1) * 255),
            (int)Math.Round(Math.Clamp(c[1], 0, 1) * 255),
            (int)Math.Round(Math.Clamp(c[2], 0, 1) * 255));
    }

    private static bool IsHex(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#') return false;
        for (var i = 1; i < 7; i++)
            if (!Uri.IsHexDigit(hex[i])) return false;
        return true;
    }

    /// <summary>The colour the dialog is editing: the target node's own or inherited component colour,
    /// else the whole-part override; null when the file's own colours are what shows.</summary>
    private string? EffectiveHex()
    {
        var doc = _app.Store.Doc;
        if (_target is { } node)
        {
            for (var n = node; n != null; n = n.Parent)
                if (doc.NodeColors != null && doc.NodeColors.TryGetValue(n.Id, out var hex) && IsHex(hex)) return hex;
        }
        return doc.ColorOverride && IsHex(doc.Color) ? doc.Color : null;
    }

    private string ScopeLabel()
    {
        var label = Loc.T("Part colour");
        return _target is { } node ? label + " · " + node.Name : label;
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        const float gap = 6f;
        _label = ScopeLabel();
        var labelH = (float)Math.Ceiling(ChromeStyle.Measure(g, _label, ChromeStyle.Ui(12)).Height);
        var y = 0f;
        _labelRect = new RectangleF(0, y, contentW, labelH);
        y += labelH + gap;
        _cell = (contentW - (Columns - 1) * gap) / Columns;
        var rows = (Swatches.Length + Columns - 1) / Columns;
        _gridRect = new RectangleF(0, y, contentW, rows * _cell + (rows - 1) * gap);
        for (var i = 0; i < Swatches.Length; i++)
        {
            var col = i % Columns;
            var row = i / Columns;
            _swatchRects[i] = new RectangleF(col * (_cell + gap), y + row * (_cell + gap), _cell, _cell);
            AddHit("swatch:" + i, _swatchRects[i]);
        }
        y += _gridRect.Height + 12f;
        _customLabelRect = new RectangleF(0, y, contentW, labelH);
        y += labelH + gap;
        _customRect = new RectangleF(0, y, contentW, 32f);
        AddHit("custom", _customRect);
        y += 32f;
        _hasHint = _target == null && _app.HasAssembly;
        _hintH = _hasHint ? WrappedTextH(g, ScopeHint, 12, contentW) : 0;
        if (_hasHint)
        {
            y += 12f;
            _hintRect = new RectangleF(0, y, contentW, _hintH);
            y += _hintH;
        }
        ContentH = y;
    }

    protected override void PaintBody(UiGraphics g)
    {
        var cur = EffectiveHex();
        var f12 = ChromeStyle.Ui(12);
        ChromeStyle.Text(g, _label, f12, ThreeDTheme.Color("--text-2"), ViewRect(_labelRect), StringAlignment.Near);
        for (var i = 0; i < Swatches.Length; i++)
        {
            var r = ViewRect(_swatchRects[i]);
            ChromeStyle.Box(g, r, 4, Css(Swatches[i].Hex), ThreeDTheme.Color("--border-strong"));
            if (cur != null && string.Equals(Swatches[i].Hex, cur, StringComparison.OrdinalIgnoreCase))
                ChromeStyle.Stroke(g, RectangleF.Inflate(r, 3, 3), 5, ThreeDTheme.Color("--accent"), 2);
        }
        ChromeStyle.Text(g, "Custom colour", f12, ThreeDTheme.Color("--text-2"), ViewRect(_customLabelRect), StringAlignment.Near);
        ChromeStyle.Box(g, ViewRect(_customRect), 4, Css(cur ?? _app.Store.Doc.Color ?? DefaultHex), ThreeDTheme.Color("--border-strong"));
        if (_hasHint) PaintWrapped(g, ScopeHint, 12, "--text-3", _hintRect);
    }

    protected override void OnHit(string id)
    {
        if (id == "custom")
        {
            var start = EffectiveHex() ?? _app.Store.Doc.Color ?? DefaultHex;
            var picked = ColorPickerDialog.Pick(this, Css(IsHex(start) ? start : DefaultHex));
            if (picked is { } col)
                ChangeColor("#" + (col.ToArgb() & 0xFFFFFF).ToString("x6"));
            return;
        }
        if (id.StartsWith("swatch:", StringComparison.Ordinal)
            && int.TryParse(id.AsSpan(7), out var i) && i >= 0 && i < Swatches.Length)
            ChangeColor(Swatches[i].Hex);
    }

    protected override bool OnAction(string value)
    {
        if (value != "reset") return true;
        var label = Loc.T("Appearance");
        var target = _target;
        _app.Store.Change(label, d =>
        {
            if (target != null)
            {
                for (var n = target; n != null; n = n.Parent)
                {
                    if (d.NodeColors == null || !d.NodeColors.Remove(n.Id)) continue;
                    if (d.NodeColors.Count == 0) d.NodeColors = null;
                    return;
                }
            }
            d.ColorOverride = false;
            d.Color = DefaultHex;
        });
        Relayout();
        return false;
    }

    private void ChangeColor(string hex)
    {
        var label = Loc.T("Appearance");
        if (_target is { } node)
        {
            _app.Store.Change(label, d =>
            {
                d.NodeColors ??= new Dictionary<string, string>(StringComparer.Ordinal);
                d.NodeColors[node.Id] = hex;
            });
        }
        else
        {
            _app.Store.Change(label, d =>
            {
                d.Color = hex;
                d.ColorOverride = true;
            });
        }
        Relayout();
    }
}
