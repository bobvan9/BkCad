// Ported from reference/everything/src/parametric/src/app/taskpane.ts (AGPL-3.0-only).
// The Appearance dialog (the task pane's appearance tab): part colour swatches
// and a custom colour.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD.Platform;

namespace BkCad.App.ThreeD;

internal sealed class AppearanceDialog : ThreeDFormDialog
{
    private static readonly (string Hex, string Label)[] Swatches =
    {
        ("#b8c4d2", "Light steel"), ("#d0d3d8", "Silver"), ("#8e9aa8", "Steel grey"),
        ("#5d6b7c", "Slate"), ("#3a4452", "Charcoal"), ("#c9b28b", "Sand"),
        ("#d48a4e", "Copper"), ("#c45a4a", "Brick red"), ("#c9a33d", "Brass"),
        ("#6aa36a", "Green"), ("#4f8fc0", "Blue"), ("#7a6bc2", "Violet"),
    };

    private readonly ThreeDWorkspace _app;
    private RectangleF _labelRect, _gridRect, _customLabelRect, _customRect;
    private readonly RectangleF[] _swatchRects = new RectangleF[Swatches.Length];
    private float _cell;

    public AppearanceDialog(ThreeDWorkspace app)
        : base(Loc.T("Appearance"), wide: false, new FootSpec(Loc.IsZh ? "关闭" : "Close", "close", primary: true))
    {
        _app = app;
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

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        const float gap = 6f;
        var labelH = (float)Math.Ceiling(ChromeStyle.Measure(g, "Part colour", ChromeStyle.Ui(12)).Height);
        var y = 0f;
        _labelRect = new RectangleF(0, y, contentW, labelH);
        y += labelH + gap;
        _cell = (contentW - 5 * gap) / 6f;
        _gridRect = new RectangleF(0, y, contentW, 2 * _cell + gap);
        for (var i = 0; i < Swatches.Length; i++)
        {
            var col = i % 6;
            var row = i / 6;
            _swatchRects[i] = new RectangleF(col * (_cell + gap), y + row * (_cell + gap), _cell, _cell);
            AddHit("swatch:" + i, _swatchRects[i]);
        }
        y += _gridRect.Height + 12f;
        _customLabelRect = new RectangleF(0, y, contentW, labelH);
        y += labelH + gap;
        _customRect = new RectangleF(0, y, contentW, 32f);
        AddHit("custom", _customRect);
        y += 32f;
        ContentH = y;
    }

    protected override void PaintBody(UiGraphics g)
    {
        var cur = _app.Store.Doc.Color;
        var f12 = ChromeStyle.Ui(12);
        ChromeStyle.Text(g, "Part colour", f12, ThreeDTheme.Color("--text-2"), ViewRect(_labelRect), StringAlignment.Near);
        for (var i = 0; i < Swatches.Length; i++)
        {
            var r = ViewRect(_swatchRects[i]);
            ChromeStyle.Box(g, r, 4, Css(Swatches[i].Hex), ThreeDTheme.Color("--border-strong"));
            if (string.Equals(Swatches[i].Hex, cur, StringComparison.OrdinalIgnoreCase))
                ChromeStyle.Stroke(g, RectangleF.Inflate(r, 3, 3), 5, ThreeDTheme.Color("--accent"), 2);
        }
        ChromeStyle.Text(g, "Custom colour", f12, ThreeDTheme.Color("--text-2"), ViewRect(_customLabelRect), StringAlignment.Near);
        ChromeStyle.Box(g, ViewRect(_customRect), 4, Css(cur ?? "#000000"), ThreeDTheme.Color("--border-strong"));
    }

    protected override void OnHit(string id)
    {
        if (id == "custom")
        {
            using var cd = new ColorDialog { FullOpen = true, Color = Css(_app.Store.Doc.Color ?? "#000000") };
            if (cd.ShowDialog(this) == DialogResult.OK)
            {
                var hex = "#" + (cd.Color.ToArgb() & 0xFFFFFF).ToString("x6");
                ChangeColor(hex);
            }
            return;
        }
        if (id.StartsWith("swatch:", StringComparison.Ordinal)
            && int.TryParse(id.AsSpan(7), out var i) && i >= 0 && i < Swatches.Length)
            ChangeColor(Swatches[i].Hex);
    }

    private void ChangeColor(string hex)
    {
        _app.Store.Change(Loc.T("Appearance"), d => d.Color = hex);
        Relayout();
    }
}
