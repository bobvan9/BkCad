// Ported from reference/everything/src/parametric/src/app/pm.ts (AGPL-3.0-only).
// The PropertyManager pane's control tree (sections, number/select/checkbox/flip
// fields, pick list boxes) and its WinForms host.

using System.Drawing.Drawing2D;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Model;
using MenuItem = BkCad.App.Chrome.MenuItem;
using static BkCad.App.ThreeD.ThreeDWorkspace;

namespace BkCad.App.ThreeD;

internal enum PmHitKind
{
    Button, SectionHead, SectionCheck, Check, Flip, Select, SpinUp, SpinDown, NumberInput, SelBox, SelRemove, RelBtn, RelAction, Seg,
}

internal readonly struct PmHit
{
    public PmHitKind Kind { get; init; }
    public PmNode? Node { get; init; }
    public SelectionBox? Box { get; init; }
    public int Index { get; init; }
    public string Key { get; init; }
}

internal abstract class PmNode
{
    private static int nextId;
    internal readonly int NodeId = Interlocked.Increment(ref nextId);
    internal ThreeDPmControl? Host;
    internal RectangleF Rect;
    private bool hidden;

    public bool Hidden
    {
        get => hidden;
        set
        {
            if (hidden == value) return;
            hidden = value;
            Host?.Relayout();
        }
    }

    public bool Grow { get; set; }
    public virtual bool Visible => !hidden;

    internal abstract void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w);
    internal abstract void Paint(Graphics g, ThreeDPmControl host);
    internal virtual PmHit? Hit(PointF p) => null;
    internal virtual TipSpec? TipAt(PointF p) => null;
    internal virtual string? HoverAt(PointF p) => null;
    internal virtual float PreferredWidth(Graphics g, ThreeDPmControl host) => 0f;

    internal virtual void Translate(float dx, float dy)
    {
        Rect = new RectangleF(Rect.X + dx, Rect.Y + dy, Rect.Width, Rect.Height);
    }
}

internal sealed class PmMsgNode : PmNode
{
    public string Kind { get; private set; } = "";
    public string Text { get; private set; } = "";
    public override bool Visible => Text.Length > 0;

    public void Set(string kind, string text)
    {
        Kind = kind;
        Text = text;
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var innerW = Math.Max(1, w - 20 - 22);
        var th = (float)Math.Ceiling(ThreeDPmControl.WrapHeight(g, Text, ChromeStyle.Ui(12), innerW));
        Rect = new RectangleF(x + 10, y + 8, Math.Max(0, w - 20), th + 18);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host) => ThreeDPmControl.PaintMessage(g, Rect, Kind, Text);
}

internal sealed class PmHelpNode : PmNode
{
    private readonly string text;

    public PmHelpNode(string text) { this.text = text; }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var innerW = Math.Max(1, w - 20 - 22);
        var th = (float)Math.Ceiling(ThreeDPmControl.WrapHeight(g, text, ChromeStyle.Ui(12), innerW));
        Rect = new RectangleF(x + 10, y + 10, Math.Max(0, w - 20), th + 18);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host) => ThreeDPmControl.PaintMessage(g, Rect, "", text);
}

internal sealed class PmStack : PmNode
{
    private readonly float padTop, padRight, padBottom, padLeft, gap;
    internal readonly List<PmNode> Children;

    public PmStack(float padTop, float padRight, float padBottom, float padLeft, float gap, params PmNode?[] children)
    {
        this.padTop = padTop;
        this.padRight = padRight;
        this.padBottom = padBottom;
        this.padLeft = padLeft;
        this.gap = gap;
        Children = children.Where(c => c != null).Cast<PmNode>().ToList();
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var cy = y + padTop;
        var innerW = Math.Max(1, w - padLeft - padRight);
        var first = true;
        foreach (var c in Children)
        {
            if (!c.Visible) continue;
            if (!first) cy += gap;
            first = false;
            c.Layout(g, host, x + padLeft, cy, innerW);
            cy = c.Rect.Bottom;
        }
        Rect = new RectangleF(x, y, w, cy + padBottom - y);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        foreach (var c in Children)
            if (c.Visible) c.Paint(g, host);
    }

    internal override PmHit? Hit(PointF p)
    {
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var c = Children[i];
            if (!c.Visible) continue;
            var h = c.Hit(p);
            if (h != null) return h;
        }
        return null;
    }

    internal override TipSpec? TipAt(PointF p)
    {
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var c = Children[i];
            if (!c.Visible || !c.Rect.Contains(p)) continue;
            var t = c.TipAt(p);
            if (t != null) return t;
        }
        return null;
    }

    internal override string? HoverAt(PointF p)
    {
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var c = Children[i];
            if (!c.Visible || !c.Rect.Contains(p)) continue;
            var h = c.HoverAt(p);
            if (h != null) return h;
        }
        return null;
    }
}

internal sealed class PmRow : PmNode
{
    private const float Gap = 6f;
    internal readonly List<PmNode> Children;

    public PmRow(params PmNode?[] children) => Children = children.Where(c => c != null).Cast<PmNode>().ToList();

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var vis = Children.Where(c => c.Visible).ToList();
        if (vis.Count == 0)
        {
            Rect = new RectangleF(x, y, w, 0);
            return;
        }
        var grow = vis.Sum(c => c.Grow ? 1 : 0);
        var gaps = Gap * (vis.Count - 1);
        var fixedW = 0f;
        foreach (var c in vis)
            if (!c.Grow) fixedW += c.PreferredWidth(g, host);
        var growW = grow > 0 ? Math.Max(0, (w - fixedW - gaps) / grow) : 0;
        var cx = x;
        var rowH = 0f;
        foreach (var c in vis)
        {
            var cw = c.Grow ? growW : c.PreferredWidth(g, host);
            c.Layout(g, host, cx, y, cw);
            rowH = Math.Max(rowH, c.Rect.Height);
            cx += cw + Gap;
        }
        foreach (var c in vis)
        {
            var dy = (rowH - c.Rect.Height) / 2f;
            if (dy > 0) c.Translate(0, dy);
        }
        Rect = new RectangleF(x, y, w, rowH);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        foreach (var c in Children)
            if (c.Visible) c.Paint(g, host);
    }

    internal override PmHit? Hit(PointF p)
    {
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var c = Children[i];
            if (!c.Visible) continue;
            var h = c.Hit(p);
            if (h != null) return h;
        }
        return null;
    }

    internal override TipSpec? TipAt(PointF p)
    {
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var c = Children[i];
            if (!c.Visible || !c.Rect.Contains(p)) continue;
            var t = c.TipAt(p);
            if (t != null) return t;
        }
        return null;
    }

    internal override string? HoverAt(PointF p)
    {
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var c = Children[i];
            if (!c.Visible || !c.Rect.Contains(p)) continue;
            var h = c.HoverAt(p);
            if (h != null) return h;
        }
        return null;
    }
}

internal sealed class PmLabelNode : PmNode
{
    private readonly string text;

    public PmLabelNode(string text) { this.text = text; }

    internal override float PreferredWidth(Graphics g, ThreeDPmControl host) =>
        (float)Math.Ceiling(ChromeStyle.Measure(g, text, ChromeStyle.Ui(12)).Width);

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var th = (float)Math.Ceiling(ChromeStyle.Measure(g, text, ChromeStyle.Ui(12)).Height);
        Rect = new RectangleF(x, y, w, th);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host) =>
        ChromeStyle.Text(g, text, ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"), Rect);
}

/// <summary>A wrapped .field-label paragraph.</summary>
internal sealed class PmParaNode : PmNode
{
    private readonly string text;

    public PmParaNode(string text) { this.text = text; }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var th = (float)Math.Ceiling(ThreeDPmControl.WrapHeight(g, text, ChromeStyle.Ui(12), Math.Max(1, w)));
        Rect = new RectangleF(x, y, w, th + 2);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host) =>
        ChromeStyle.Text(g, text, ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"), Rect,
            StringAlignment.Near, wrap: true, ellipsis: false);
}

/// <summary>The read-only item list of a selection section.</summary>
internal sealed class PmItemListNode : PmNode
{
    private const float Pad = 2f;
    private const float ItemH = 21f;
    private const float Gap = 1f;

    private readonly List<string> items;

    public PmItemListNode(List<string> items) { this.items = items; }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var contentH = items.Count == 0 ? 0f : items.Count * ItemH + (items.Count - 1) * Gap;
        var h = Math.Clamp(contentH + Pad * 2 + 2, 54f, 140f);
        Rect = new RectangleF(x, y, w, h);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        ChromeStyle.Box(g, Rect, 3, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border-strong"));
        var saved = g.Save();
        g.SetClip(new RectangleF(Rect.X + 1, Rect.Y + 1, Math.Max(0, Rect.Width - 2), Math.Max(0, Rect.Height - 2)), CombineMode.Intersect);
        var f12 = ChromeStyle.Ui(12);
        for (var i = 0; i < items.Count; i++)
        {
            var ir = new RectangleF(Rect.X + 1 + Pad, Rect.Y + 1 + Pad + i * (ItemH + Gap), Math.Max(0, Rect.Width - 2 - Pad * 2), ItemH);
            ChromeStyle.Text(g, items[i], f12, ThreeDTheme.Color("--text"), new RectangleF(ir.X + 6, ir.Y, Math.Max(0, ir.Width - 12), ItemH));
        }
        g.Restore(saved);
    }
}

/// <summary>A .seg group of segmented buttons (pm.ts segmented).</summary>
internal sealed class PmSegNode : PmNode
{
    private readonly List<(string Value, string Label, string? Icon)> options;
    private readonly Action<string> onChange;
    private readonly string value;
    private readonly List<RectangleF> segRects = new();

    public PmSegNode(string label, string value, IEnumerable<(string Value, string Label, string? Icon)> options, Action<string> onChange)
    {
        this.value = value;
        this.options = options.ToList();
        this.onChange = onChange;
        for (var i = 0; i < this.options.Count; i++) segRects.Add(default);
    }

    private static float SegW(Graphics g, (string Value, string Label, string? Icon) o)
    {
        var w = (o.Icon != null ? 16f + 5f : 0f)
            + (float)Math.Ceiling(ChromeStyle.Measure(g, o.Label, ChromeStyle.Ui(12, bold: true)).Width);
        return 20f + w;
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        if (options.Count == 0)
        {
            Rect = new RectangleF(x, y, 0, 0);
            return;
        }
        var widths = options.Select(o => SegW(g, o)).ToArray();
        var total = 2f + widths.Sum() + (options.Count - 1);
        Rect = new RectangleF(x, y, total, 30f);
        var cx = x + 1f;
        for (var i = 0; i < options.Count; i++)
        {
            segRects[i] = new RectangleF(cx, y + 1f, widths[i], 28f);
            cx += widths[i] + 1f;
        }
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        if (options.Count == 0) return;
        ChromeStyle.Fill(g, Rect, 3, ThreeDTheme.Color("--panel"));
        var saved = g.Save();
        using (var clip = ChromeStyle.Round(Rect, 3)) g.SetClip(clip, CombineMode.Intersect);
        for (var i = 0; i < options.Count; i++)
        {
            var r = segRects[i];
            if (options[i].Value == value)
            {
                using var brush = new SolidBrush(ThreeDTheme.Color("--accent-weak"));
                g.FillRectangle(brush, r);
            }
            if (i > 0)
            {
                using var pen = new Pen(ThreeDTheme.Color("--border-strong"));
                g.DrawLine(pen, r.X - 0.5f, Rect.Y + 1, r.X - 0.5f, Rect.Bottom - 1);
            }
        }
        g.Restore(saved);
        ChromeStyle.Stroke(g, Rect, 3, ThreeDTheme.Color("--border-strong"));
        var f12 = ChromeStyle.Ui(12);
        var b12 = ChromeStyle.Ui(12, bold: true);
        for (var i = 0; i < options.Count; i++)
        {
            var o = options[i];
            var r = segRects[i];
            var pressed = o.Value == value;
            var fg = ThreeDTheme.Color(pressed ? "--accent-on-weak" : "--text-2");
            var tx = r.X + 10f;
            if (o.Icon != null)
            {
                ChromeStyle.Icon(g, ThreeDIcon(o.Icon), new RectangleF(tx, r.Y + 6f, 16, 16), fg);
                tx += 16f + 5f;
            }
            ChromeStyle.Text(g, o.Label, pressed ? b12 : f12, fg,
                new RectangleF(tx, r.Y, Math.Max(0, r.Right - 10f - tx), r.Height), StringAlignment.Near);
        }
    }

    internal override PmHit? Hit(PointF p)
    {
        for (var i = 0; i < options.Count; i++)
            if (segRects[i].Contains(p))
                return new PmHit { Kind = PmHitKind.Seg, Node = this, Index = i, Key = "seg:" + NodeId + ":" + i };
        return null;
    }

    public void Click(int i)
    {
        if (i < 0 || i >= options.Count) return;
        onChange(options[i].Value);
        Host?.Relayout();
    }
}

/// <summary>The results table of MeasurePanel (CSS .table) or its .field-label placeholder.</summary>
internal sealed class PmTableNode : PmNode
{
    private const string EmptyText = "Select entities to measure.";
    private readonly List<(string Key, string Value)> rows = new();
    private readonly List<(float KeyW, float ContentH, float RowH)> metrics = new();

    public void SetRows(List<(string Key, string Value)> next)
    {
        rows.Clear();
        rows.AddRange(next);
        Host?.Relayout();
        Host?.Invalidate();
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        metrics.Clear();
        if (rows.Count == 0)
        {
            var th = (float)Math.Ceiling(ThreeDPmControl.WrapHeight(g, EmptyText, ChromeStyle.Ui(12), Math.Max(1, w)));
            Rect = new RectangleF(x, y, w, th + 2);
            return;
        }
        var keyFont = ChromeStyle.Ui(12, bold: true);
        var valFont = ChromeStyle.Ui(12, mono: true);
        var kw = 0f;
        foreach (var (k, _) in rows) kw = Math.Max(kw, (float)Math.Ceiling(ChromeStyle.Measure(g, k, keyFont).Width));
        kw += 16f;
        var keyW = Math.Min(Math.Max(0, w - 40), kw);
        var valW = Math.Max(1, w - keyW);
        var total = 0f;
        foreach (var (k, v) in rows)
        {
            var kh = ThreeDPmControl.WrapHeight(g, k, keyFont, Math.Max(1, keyW - 16));
            var vh = ThreeDPmControl.WrapHeight(g, v, valFont, Math.Max(1, valW - 16));
            var contentH = (float)Math.Ceiling(Math.Max(kh, vh));
            var rowH = contentH + 12f + 1f;
            metrics.Add((keyW, contentH, rowH));
            total += rowH;
        }
        Rect = new RectangleF(x, y, w, total);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        if (rows.Count == 0)
        {
            ChromeStyle.Text(g, EmptyText, ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"), Rect,
                StringAlignment.Near, wrap: true, ellipsis: false);
            return;
        }
        var keyFont = ChromeStyle.Ui(12, bold: true);
        var valFont = ChromeStyle.Ui(12, mono: true);
        var cy = Rect.Y;
        using var pen = new Pen(ThreeDTheme.Color("--border"));
        for (var i = 0; i < rows.Count; i++)
        {
            var (keyW, contentH, rowH) = metrics[i];
            ChromeStyle.Text(g, rows[i].Key, keyFont, ThreeDTheme.Color("--text-2"),
                new RectangleF(Rect.X + 8, cy + 6, Math.Max(0, keyW - 16), contentH),
                StringAlignment.Near, wrap: true, ellipsis: false);
            ChromeStyle.Text(g, rows[i].Value, valFont, ThreeDTheme.Color("--text"),
                new RectangleF(Rect.X + keyW + 8, cy + 6, Math.Max(0, Rect.Width - keyW - 16), contentH),
                StringAlignment.Near, wrap: true, ellipsis: false);
            g.DrawLine(pen, Rect.X, cy + rowH - 0.5f, Rect.Right, cy + rowH - 0.5f);
            cy += rowH;
        }
    }
}

/// <summary>The heading-less .pm-section that holds the Measure output.</summary>
internal sealed class PmBodySectionNode : PmNode
{
    private readonly PmStack body;

    internal PmStack Body => body;

    public PmBodySectionNode(params PmNode?[] children)
    {
        body = new PmStack(2, 10, 10, 10, 8, children);
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        body.Layout(g, host, x, y, w);
        Rect = new RectangleF(x, y, w, body.Rect.Height + 1);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        body.Paint(g, host);
        using var pen = new Pen(ThreeDTheme.Color("--border"));
        g.DrawLine(pen, Rect.X, Rect.Bottom - 0.5f, Rect.Right, Rect.Bottom - 0.5f);
    }

    internal override PmHit? Hit(PointF p) => body.Hit(p);
    internal override TipSpec? TipAt(PointF p) => body.TipAt(p);
    internal override string? HoverAt(PointF p) => body.HoverAt(p);
}

/// <summary>
/// A .rel-btn row: a leading icon or relation glyph, a grow label and an optional
/// trailing action (a trash icon button or a small text button).
/// </summary>
internal sealed class PmRelBtnNode : PmNode
{
    private readonly string? icon;
    private readonly string? glyph;
    private readonly float glyphSize;
    private readonly string label;
    private readonly Action? onClick;
    private readonly string? actionIcon;
    private readonly string? actionLabel;
    private readonly string actionTip;
    private readonly Action? onAction;
    private readonly bool danger;
    private RectangleF iconRect, labelRect, actionRect;
    private float iconW;

    public PmRelBtnNode(string? icon, string? glyph, float glyphSize, string label, Action? onClick = null,
        string? actionIcon = null, string? actionLabel = null, string actionTip = "", Action? onAction = null, bool danger = false)
    {
        this.icon = icon;
        this.glyph = glyph;
        this.glyphSize = glyphSize;
        this.label = label;
        this.onClick = onClick;
        this.actionIcon = actionIcon;
        this.actionLabel = actionLabel;
        this.actionTip = actionTip;
        this.onAction = onAction;
        this.danger = danger;
    }

    private float ActionWidth(Graphics g)
    {
        if (actionIcon != null) return 20f;
        if (actionLabel != null)
            return (float)Math.Ceiling(ChromeStyle.Measure(g, actionLabel, ChromeStyle.Ui(11)).Width) + 14f;
        return 0f;
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var th = (float)Math.Ceiling(ChromeStyle.Measure(g, label, ChromeStyle.Ui(12)).Height);
        var rowH = Math.Max(20f, th) + 8f;
        Rect = new RectangleF(x, y, w, rowH);
        iconW = icon != null || glyph != null ? 16f : 0f;
        iconRect = new RectangleF(x + 6, y + (rowH - 16) / 2f, 16, 16);
        var aw = ActionWidth(g);
        actionRect = aw > 0 ? new RectangleF(x + w - 6 - aw, y + (rowH - 20) / 2f, aw, 20) : default;
        var lx = x + 6 + (iconW > 0 ? iconW + 8 : 0);
        labelRect = new RectangleF(lx, y, Math.Max(0, (aw > 0 ? actionRect.X - 4 : x + w - 6) - lx), rowH);
    }

    internal override void Translate(float dx, float dy)
    {
        base.Translate(dx, dy);
        iconRect = Shift(iconRect, dx, dy);
        labelRect = Shift(labelRect, dx, dy);
        actionRect = Shift(actionRect, dx, dy);
    }

    private static RectangleF Shift(RectangleF r, float dx, float dy) => new(r.X + dx, r.Y + dy, r.Width, r.Height);

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        if (onClick != null && host.HoverKey == "rb:" + NodeId && host.PressKey != "rb:" + NodeId)
            ChromeStyle.Fill(g, Rect, 4, ThreeDTheme.Color("--hover"));
        if (glyph != null)
            ChromeStyle.Icon(g, glyph, ChromeStyle.Center(iconRect, glyphSize, glyphSize), ThreeDTheme.Color("--text-2"));
        else if (icon != null)
            ChromeStyle.Icon(g, ThreeDIcon(icon), iconRect, ThreeDTheme.Color("--text-2"));
        ChromeStyle.Text(g, label, ChromeStyle.Ui(12), ThreeDTheme.Color(danger ? "--danger" : "--text"), labelRect);
        if (actionIcon != null)
        {
            var hot = host.HoverKey == "rba:" + NodeId;
            if (hot) ChromeStyle.Fill(g, actionRect, 3, ThreeDTheme.Color("--hover"));
            ChromeStyle.Icon(g, ThreeDIcon(actionIcon), ChromeStyle.Center(actionRect, 14, 14),
                ThreeDTheme.Color(hot ? "--danger" : "--text-2"));
        }
        else if (actionLabel != null)
        {
            var hot = host.HoverKey == "rba:" + NodeId;
            ChromeStyle.Box(g, actionRect, 4, ThreeDTheme.Color(hot ? "--hover" : "--panel"), ThreeDTheme.Color("--border-strong"));
            ChromeStyle.Text(g, actionLabel, ChromeStyle.Ui(11), ThreeDTheme.Color("--text"), actionRect, StringAlignment.Center);
        }
    }

    internal override PmHit? Hit(PointF p)
    {
        if (onAction != null && actionRect.Contains(p))
            return new PmHit { Kind = PmHitKind.RelAction, Node = this, Key = "rba:" + NodeId };
        if (onClick != null && Rect.Contains(p))
            return new PmHit { Kind = PmHitKind.RelBtn, Node = this, Key = "rb:" + NodeId };
        return null;
    }

    internal override string? HoverAt(PointF p)
    {
        if (onAction != null && actionRect.Contains(p)) return "rba:" + NodeId;
        if (onClick != null && Rect.Contains(p)) return "rb:" + NodeId;
        return null;
    }

    internal override TipSpec? TipAt(PointF p) =>
        onAction != null && actionTip.Length > 0 && actionRect.Contains(p) ? new TipSpec(actionTip) : null;

    internal void Click() => onClick?.Invoke();

    internal void RunAction() => onAction?.Invoke();
}

internal sealed class PmCheckNode : PmNode
{
    private readonly string label;
    private readonly Action<bool> onChange;
    private bool checkedState;

    public PmCheckNode(string label, bool isChecked, Action<bool> onChange)
    {
        this.label = label;
        this.onChange = onChange;
        checkedState = isChecked;
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var th = Math.Max(15f, (float)Math.Ceiling(ChromeStyle.Measure(g, label, ChromeStyle.Ui(13)).Height));
        Rect = new RectangleF(x, y, w, th);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        var box = new RectangleF(Rect.X, Rect.Y + (Rect.Height - 15) / 2f, 15, 15);
        ThreeDPmControl.PaintCheck(g, box, checkedState);
        ChromeStyle.Text(g, label, ChromeStyle.Ui(13), ThreeDTheme.Color("--text"),
            new RectangleF(Rect.X + 22, Rect.Y, Math.Max(0, Rect.Width - 22), Rect.Height));
    }

    internal override PmHit? Hit(PointF p) =>
        Rect.Contains(p) ? new PmHit { Kind = PmHitKind.Check, Node = this, Key = "chk:" + NodeId } : null;

    internal void Toggle()
    {
        checkedState = !checkedState;
        onChange(checkedState);
    }
}

internal sealed class PmFlipNode : PmNode
{
    private readonly string label;
    private readonly Action<bool> onChange;
    private bool pressed;

    public PmFlipNode(string label, bool isPressed, Action<bool> onChange)
    {
        this.label = label;
        this.onChange = onChange;
        pressed = isPressed;
    }

    internal override float PreferredWidth(Graphics g, ThreeDPmControl host) => 28f;

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        Rect = new RectangleF(x, y, 28, 28);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        var hot = host.HoverKey == "flip:" + NodeId;
        Color fg;
        if (pressed)
        {
            ChromeStyle.Fill(g, Rect, 3, ThreeDTheme.Color("--accent-weak"));
            ChromeStyle.Stroke(g, Rect, 3, ThreeDTheme.Color("--accent-border"));
            fg = ThreeDTheme.Color("--accent");
        }
        else
        {
            if (hot) ChromeStyle.Fill(g, Rect, 3, ThreeDTheme.Color("--hover"));
            else if (host.PressKey == "flip:" + NodeId) ChromeStyle.Fill(g, Rect, 3, ThreeDTheme.Color("--active"));
            fg = ThreeDTheme.Color(hot ? "--text" : "--text-2");
        }
        ChromeStyle.Icon(g, ThreeDIcon("reset"), ChromeStyle.Center(Rect, 16, 16), fg);
    }

    internal override PmHit? Hit(PointF p) =>
        Rect.Contains(p) ? new PmHit { Kind = PmHitKind.Flip, Node = this, Key = "flip:" + NodeId } : null;

    internal override TipSpec? TipAt(PointF p) => Rect.Contains(p) ? new TipSpec(label) : null;

    internal void Toggle()
    {
        pressed = !pressed;
        onChange(pressed);
    }
}

internal sealed class PmSelectNode : PmNode
{
    private readonly string label;
    private readonly string? icon;
    private readonly List<(string Value, string Label)> options;
    private readonly Action<string> onChange;
    private string value;
    private RectangleF labelRect, boxRect, iconRect;

    public PmSelectNode(string label, string? icon, string value, List<(string Value, string Label)> options, Action<string> onChange)
    {
        this.label = label;
        this.icon = icon;
        this.value = value;
        this.options = options;
        this.onChange = onChange;
    }

    private float LabelHeight(Graphics g) =>
        icon == null ? (float)Math.Ceiling(ChromeStyle.Measure(g, label, ChromeStyle.Ui(12)).Height) : 0f;

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var labelH = LabelHeight(g);
        var boxX = x + (icon != null ? 24 : 0);
        var boxW = Math.Max(40, w - (icon != null ? 24 : 0));
        labelRect = new RectangleF(x, y, w, labelH);
        boxRect = new RectangleF(boxX, y + labelH, boxW, 28);
        iconRect = icon != null ? new RectangleF(x, y + labelH + 5, 18, 18) : default;
        Rect = new RectangleF(x, y, w, labelH + 28);
    }

    internal override void Translate(float dx, float dy)
    {
        base.Translate(dx, dy);
        labelRect = Shift(labelRect, dx, dy);
        boxRect = Shift(boxRect, dx, dy);
        iconRect = Shift(iconRect, dx, dy);
    }

    private static RectangleF Shift(RectangleF r, float dx, float dy) => new(r.X + dx, r.Y + dy, r.Width, r.Height);

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        if (icon != null)
            ChromeStyle.Icon(g, ThreeDIcon(icon), iconRect, ThreeDTheme.Color("--text-2"));
        else
            ChromeStyle.Text(g, label, ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"), new RectangleF(labelRect.X, labelRect.Y, labelRect.Width, LabelHeight(g)));
        ChromeStyle.Box(g, boxRect, 3, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border-strong"));
        var current = options.FirstOrDefault(o => o.Value == value);
        var text = current.Label ?? value;
        ChromeStyle.Text(g, text, ChromeStyle.Ui(13), ThreeDTheme.Color("--text"),
            new RectangleF(boxRect.X + 8, boxRect.Y, Math.Max(0, boxRect.Width - 8 - 26), boxRect.Height));
        ChromeStyle.Icon(g, ThreeDIcon("chevronDown"), new RectangleF(boxRect.Right - 8 - 14, boxRect.Y + 7, 14, 14), ThreeDTheme.Color("--text-2"));
    }

    internal override PmHit? Hit(PointF p) =>
        boxRect.Contains(p) ? new PmHit { Kind = PmHitKind.Select, Node = this, Key = "sel:" + NodeId } : null;

    internal void OpenMenu()
    {
        var items = options.Select(o => new MenuItem
        {
            Label = o.Label,
            Radio = true,
            Checked = o.Value == value,
            Action = () =>
            {
                if (value == o.Value) return;
                value = o.Value;
                onChange(value);
                Host?.Relayout();
            },
        }).ToList();
        Host?.ShowSelectMenu(boxRect, items);
    }
}

internal sealed class PmNumberNode : PmNode
{
    internal const float RowH = 28f;
    private const float BtnsW = 19f;
    internal const float InputPadCss = 7f;

    private readonly string label;
    private readonly string? icon;
    private readonly string kind;
    private readonly UnitContext ctx;
    private readonly double? min;
    private readonly double? max;
    private readonly Action<double> onChange;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 350 };
    private double current;
    private double atFocus;
    private bool retired;
    private bool setting;
    private float rowOffset;
    private float spinOffset;
    private RectangleF iconRect, inputRect, unitRect, btnsRect, spinRect, upRect, downRect;

    public TextBox Input { get; }
    public string Label => label;
    public bool Invalid { get; private set; }
    public string TitleError { get; private set; } = "";
    internal bool Retired => retired;
    internal bool Attached => Host != null;
    internal float RowOffset => rowOffset;
    internal float SpinOffset => spinOffset;
    internal float InputWidthCss => inputRect.Width;

    public PmNumberNode(string label, string? icon, double value, string kind, UnitContext ctx, double? min, double? max,
        Action<double> onChange)
    {
        this.label = label;
        this.icon = icon;
        this.kind = kind;
        this.ctx = ctx;
        this.min = min;
        this.max = max;
        this.onChange = onChange;
        current = value;
        atFocus = value;
        Input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = true,
            Font = ChromeStyle.Ui(13),
            Text = Pm.ParamText(value, kind, ctx),
            TabStop = false,
        };
        Input.TextChanged += (_, _) =>
        {
            if (!setting) ScheduleCommit();
            Host?.Invalidate();
            Host?.SyncInputs();
        };
        Input.GotFocus += (_, _) =>
        {
            atFocus = current;
            Input.SelectAll();
            Host?.Invalidate();
        };
        Input.LostFocus += (_, _) =>
        {
            if (retired) return;
            CancelPending();
            Commit();
            Host?.SyncInputs();
            Host?.Invalidate();
        };
        Input.MouseWheel += (_, e) =>
        {
            Host?.WheelFromChild(e.Delta);
            if (e is HandledMouseEventArgs h) h.Handled = true;
        };
        Input.MouseMove += (_, _) =>
        {
            if (Invalid && TitleError.Length > 0) Tooltips.Hover(Input, new TipSpec(TitleError), Cursor.Position);
        };
        Input.MouseLeave += (_, _) => Tooltips.Hide();
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!retired) Commit();
        };
    }

    internal void Attach() => Host?.SyncInputs();

    internal void Retire()
    {
        if (retired) return;
        CancelPending();
        retired = true;
        timer.Dispose();
    }

    private void ScheduleCommit()
    {
        timer.Stop();
        if (retired) return;
        timer.Start();
    }

    private void CancelPending() => timer.Stop();

    private void SetText(string text)
    {
        setting = true;
        try { Input.Text = text; }
        finally { setting = false; }
    }

    private void SetInvalid(string error)
    {
        Invalid = true;
        TitleError = ThreeDText.Error(error);
        Host?.SyncInputs();
        Host?.Invalidate();
    }

    private void ClearInvalid()
    {
        if (!Invalid && TitleError.Length == 0) return;
        Invalid = false;
        TitleError = "";
        Host?.SyncInputs();
        Host?.Invalidate();
    }

    private void Commit()
    {
        if (retired || Host == null) return;
        var r = Pm.ParseParam(Input.Text, kind, ctx, true);
        if (!r.Ok)
        {
            SetInvalid(r.Error);
            return;
        }
        var range = Pm.RangeError(r.Num, kind, ctx, min, max);
        if (range != null)
        {
            SetInvalid(range);
            return;
        }
        ClearInvalid();
        current = r.Num;
        onChange(current);
    }

    internal void CommitNow()
    {
        CancelPending();
        Commit();
    }

    internal bool EscapeRestore()
    {
        var text = Pm.ParamText(atFocus, kind, ctx);
        if (Input.Text == text && current == atFocus) return false;
        CancelPending();
        SetText(text);
        Invalid = false;
        TitleError = "";
        Input.SelectAll();
        if (current != atFocus)
        {
            current = atFocus;
            Host?.SyncInputs();
            onChange(atFocus);
        }
        else
        {
            Host?.SyncInputs();
            Host?.Invalidate();
        }
        return true;
    }

    internal void Step(int dir)
    {
        var r = Pm.ParseParam(Input.Text, kind, ctx);
        var baseNum = r.Ok ? r.Num : 0;
        var next = Pm.StepValue(baseNum, kind, ctx, min, max, dir);
        SetText(Pm.ParamText(next, kind, ctx));
        CancelPending();
        Commit();
    }

    internal void FocusInput()
    {
        if (Host == null || retired) return;
        if (Host.IsHandleCreated && Input.CanFocus) Input.Focus();
        Input.SelectAll();
    }

    private string InputDisplayText(Graphics g)
    {
        var suffix = Pm.UnitSuffix(kind, ctx);
        var l = Loc.T(label);
        return suffix.Length > 0 ? $"{l} ({suffix})" : l;
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var suffix = Pm.UnitSuffix(kind, ctx);
        var labelH = 0f;
        if (icon == null)
            labelH = (float)Math.Ceiling(ChromeStyle.Measure(g, InputDisplayText(g), ChromeStyle.Ui(12)).Height);
        var spinX = icon != null ? 24f : 0f;
        var spinW = Math.Max(40f, w - spinX);
        var unitW = icon != null && suffix.Length > 0
            ? (float)Math.Ceiling(ChromeStyle.Measure(g, suffix, ChromeStyle.Ui(11)).Width) + 13
            : 0f;
        var inputW = Math.Max(10f, spinW - unitW - BtnsW);
        spinRect = new RectangleF(x + spinX, y + labelH, spinW, RowH);
        inputRect = new RectangleF(spinRect.X, spinRect.Y, inputW, RowH);
        unitRect = unitW > 0 ? new RectangleF(inputRect.Right, spinRect.Y, unitW, RowH) : default;
        btnsRect = new RectangleF(unitW > 0 ? unitRect.Right : inputRect.Right, spinRect.Y, BtnsW, RowH);
        upRect = new RectangleF(btnsRect.X, btnsRect.Y, BtnsW, RowH / 2f);
        downRect = new RectangleF(btnsRect.X, btnsRect.Y + RowH / 2f, BtnsW, RowH / 2f);
        iconRect = new RectangleF(x, y + labelH + (RowH - 18) / 2f, 18, 18);
        rowOffset = labelH;
        spinOffset = spinX;
        Rect = new RectangleF(x, y, w, labelH + RowH);
    }

    internal override void Translate(float dx, float dy)
    {
        base.Translate(dx, dy);
        iconRect = Shift(iconRect, dx, dy);
        inputRect = Shift(inputRect, dx, dy);
        unitRect = Shift(unitRect, dx, dy);
        btnsRect = Shift(btnsRect, dx, dy);
        spinRect = Shift(spinRect, dx, dy);
        upRect = Shift(upRect, dx, dy);
        downRect = Shift(downRect, dx, dy);
    }

    private static RectangleF Shift(RectangleF r, float dx, float dy) => new(r.X + dx, r.Y + dy, r.Width, r.Height);

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        if (icon == null)
        {
            ChromeStyle.Text(g, InputDisplayText(g), ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"),
                new RectangleF(Rect.X, Rect.Y, Rect.Width, rowOffset));
        }
        else
        {
            ChromeStyle.Icon(g, ThreeDIcon(icon), iconRect, ThreeDTheme.Color("--text-2"));
        }
        var border = ThreeDTheme.Color("--border-strong");
        var panel = ThreeDTheme.Color("--panel");
        var panel2 = ThreeDTheme.Color("--panel-2");
        var inputFill = Invalid ? ThreeDTheme.Color("--danger-weak") : panel;
        ThreeDPmControl.FillSide(g, inputRect, inputFill, 3, 0, 0, 3);
        if (unitRect.Width > 0) ThreeDPmControl.FillSide(g, unitRect, panel2, 0, 0, 0, 0);
        var hotUp = host.HoverKey == "up:" + NodeId;
        var hotDown = host.HoverKey == "dn:" + NodeId;
        ThreeDPmControl.FillSide(g, upRect, hotUp ? ThreeDTheme.Color("--hover") : panel2, 0, 3, 0, 0);
        ThreeDPmControl.FillSide(g, downRect, hotDown ? ThreeDTheme.Color("--hover") : panel2, 0, 0, 3, 0);
        using (var sep = new Pen(border))
        {
            g.DrawLine(sep, btnsRect.X, btnsRect.Y, btnsRect.X, btnsRect.Bottom);
            if (unitRect.Width > 0) g.DrawLine(sep, unitRect.X, unitRect.Y, unitRect.X, unitRect.Bottom);
            g.DrawLine(sep, btnsRect.X, btnsRect.Y + RowH / 2f, btnsRect.Right, btnsRect.Y + RowH / 2f);
        }
        var cx = btnsRect.X + (BtnsW - 12) / 2f;
        var chev = ThreeDTheme.Color("--text-2");
        ChromeStyle.Icon(g, ThreeDIcon("chevronUp"), new RectangleF(cx, btnsRect.Y + 2, 12, 12),
            hotUp ? ThreeDTheme.Color("--text") : chev);
        ChromeStyle.Icon(g, ThreeDIcon("chevronDown"), new RectangleF(cx, btnsRect.Y + RowH / 2f + 2, 12, 12),
            hotDown ? ThreeDTheme.Color("--text") : chev);
        if (unitRect.Width > 0)
            ChromeStyle.Text(g, Pm.UnitSuffix(kind, ctx), ChromeStyle.Ui(11), ThreeDTheme.Color("--text-2"), unitRect, StringAlignment.Center);
        ThreeDPmControl.StrokeSpinFrame(g, spinRect, border);
        if (Input.Focused || Invalid)
        {
            var c = Invalid ? ThreeDTheme.Color("--danger") : ThreeDTheme.Color("--accent");
            ThreeDPmControl.StrokeSpinFrame(g, inputRect, c);
        }
    }

    internal override PmHit? Hit(PointF p)
    {
        if (inputRect.Contains(p))
            return new PmHit { Kind = PmHitKind.NumberInput, Node = this, Key = "num:" + NodeId };
        if (upRect.Contains(p))
            return new PmHit { Kind = PmHitKind.SpinUp, Node = this, Key = "up:" + NodeId };
        if (downRect.Contains(p))
            return new PmHit { Kind = PmHitKind.SpinDown, Node = this, Key = "dn:" + NodeId };
        return null;
    }

    internal override string? HoverAt(PointF p)
    {
        if (upRect.Contains(p)) return "up:" + NodeId;
        if (downRect.Contains(p)) return "dn:" + NodeId;
        return null;
    }

    internal override TipSpec? TipAt(PointF p)
    {
        if (icon != null && iconRect.Contains(p)) return new TipSpec(label);
        if (Invalid && TitleError.Length > 0 && inputRect.Contains(p)) return new TipSpec(TitleError);
        return null;
    }
}

internal sealed class PmSelBoxNode : PmNode
{
    internal const float MinListH = 54f;
    internal const float MaxListH = 140f;
    internal const float ItemH = 22f;

    private readonly SelectionBox box;
    private float headH;
    private float contentH;
    private float fullH;
    private float scrollY;
    private RectangleF listRect;
    private RectangleF iconRect;
    private RectangleF headTextRect;
    private bool active;

    public PmSelBoxNode(SelectionBox box) { this.box = box; }

    public RectangleF ListRect => listRect;
    private float MaxScroll => Math.Max(0, contentH - (listRect.Height - 6));

    internal void SetActive(bool on)
    {
        active = on;
        Host?.Invalidate();
    }

    internal void Redraw()
    {
        if (Host != null) Host.Relayout();
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var f12 = ChromeStyle.Ui(12);
        headH = box.IconName != null ? 18f : (float)Math.Ceiling(ChromeStyle.Measure(g, box.Label, f12).Height);
        var n = box.Items.Count;
        if (n == 0)
            contentH = 2f + (float)Math.Ceiling(ChromeStyle.Measure(g, box.Placeholder, f12).Height) + 8f + 2f;
        else
            contentH = 2f + n * ItemH + (n - 1) * 1f + 2f;
        fullH = contentH + 6f;
        var listH = Math.Clamp(fullH, MinListH, MaxListH);
        scrollY = Math.Clamp(scrollY, 0, Math.Max(0, contentH - (listH - 6)));
        Rect = new RectangleF(x, y, w, headH + listH);
        listRect = new RectangleF(x, y + headH, w, listH);
        if (box.IconName != null)
        {
            iconRect = new RectangleF(x, y + (headH - 18) / 2f, 18, 18);
            headTextRect = new RectangleF(x + 24, y, Math.Max(0, w - 24), headH);
        }
        else
        {
            iconRect = default;
            headTextRect = new RectangleF(x, y, w, headH);
        }
    }

    internal override void Translate(float dx, float dy)
    {
        base.Translate(dx, dy);
        listRect = Shift(listRect, dx, dy);
        iconRect = Shift(iconRect, dx, dy);
        headTextRect = Shift(headTextRect, dx, dy);
    }

    private static RectangleF Shift(RectangleF r, float dx, float dy) => new(r.X + dx, r.Y + dy, r.Width, r.Height);

    private RectangleF ItemRect(int i)
    {
        var rightPad = MaxScroll > 0 ? 8f : 0f;
        return new RectangleF(listRect.X + 3, listRect.Y + 3 + i * (ItemH + 1) - scrollY, Math.Max(0, listRect.Width - 6 - rightPad), ItemH);
    }

    private RectangleF RemoveRect(int i)
    {
        var ir = ItemRect(i);
        return new RectangleF(ir.Right - 4 - 20, ir.Y + (ItemH - 20) / 2f, 20, 20);
    }

    private bool ItemVisible(int i)
    {
        var ir = ItemRect(i);
        return ir.Bottom > listRect.Y + 1 && ir.Y < listRect.Bottom - 1;
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        var f12 = ChromeStyle.Ui(12);
        if (box.IconName != null)
            ChromeStyle.Icon(g, ThreeDIcon(box.IconName), iconRect, ThreeDTheme.Color("--text-2"));
        ChromeStyle.Text(g, box.Label, f12, ThreeDTheme.Color("--text-2"), headTextRect);
        var panel = ThreeDTheme.Color("--panel");
        var fill = active ? ChromeStyle.Mixed(ThreeDTheme.Color("--accent-weak"), panel, 0.55f) : panel;
        var border = active ? ThreeDTheme.Color("--accent") : ThreeDTheme.Color("--border-strong");
        ChromeStyle.Box(g, listRect, 3, fill, border);
        if (active) ChromeStyle.Stroke(g, RectangleF.Inflate(listRect, 1, 1), 4, ThreeDTheme.Color("--accent"));
        if (box.Items.Count == 0)
        {
            var r = new RectangleF(listRect.X + 1 + 6, listRect.Y + 1 + 2 + 4, Math.Max(0, listRect.Width - 2 - 12), Math.Max(0, listRect.Height - 8));
            ChromeStyle.Text(g, box.Placeholder, f12, ThreeDTheme.Color(active ? "--text-2" : "--text-3"), r);
            return;
        }
        var saved = g.Save();
        g.SetClip(new RectangleF(listRect.X + 1, listRect.Y + 1, listRect.Width - 2, listRect.Height - 2), CombineMode.Intersect);
        for (var i = 0; i < box.Items.Count; i++)
        {
            if (!ItemVisible(i)) continue;
            var it = box.Items[i];
            var ir = ItemRect(i);
            var rm = RemoveRect(i);
            var hotItem = host.HoverKey == "it:" + NodeId + ":" + i;
            var hotRm = host.HoverKey == "rm:" + NodeId + ":" + i;
            if (hotItem) ChromeStyle.Fill(g, ir, 2, ThreeDTheme.Color("--hover"));
            if (hotRm) ChromeStyle.Fill(g, rm, 3, ThreeDTheme.Color("--hover"));
            ChromeStyle.Text(g, it.Label, f12, ThreeDTheme.Color("--text"),
                new RectangleF(ir.X + 6, ir.Y, Math.Max(0, rm.X - 6 - (ir.X + 6)), ItemH));
            ChromeStyle.Icon(g, ThreeDIcon("close"), new RectangleF(rm.X + 3, rm.Y + 3, 14, 14),
                ThreeDTheme.Color(hotRm ? "--text" : "--text-2"));
        }
        g.Restore(saved);
        var maxScroll = MaxScroll;
        if (maxScroll > 0)
        {
            var track = listRect.Height - 6;
            var thumbH = Math.Min(track, Math.Max(20f, listRect.Height * listRect.Height / (listRect.Height + maxScroll)));
            var thumbY = listRect.Y + 3 + (track - thumbH) * Math.Clamp(scrollY / maxScroll, 0, 1);
            ChromeStyle.Fill(g, new RectangleF(listRect.Right - 1 - 4 - 6, thumbY, 6, thumbH), 3, ThreeDTheme.Color("--border-strong"));
        }
    }

    internal override PmHit? Hit(PointF p)
    {
        if (headTextRect.Contains(p) || (box.IconName != null && iconRect.Contains(p)))
            return new PmHit { Kind = PmHitKind.SelBox, Node = this, Box = box, Key = "sb:" + NodeId };
        if (!listRect.Contains(p)) return null;
        var n = box.Items.Count;
        for (var i = 0; i < n; i++)
        {
            if (!ItemVisible(i)) continue;
            if (RemoveRect(i).Contains(p))
                return new PmHit { Kind = PmHitKind.SelRemove, Node = this, Box = box, Index = i, Key = "rm:" + NodeId + ":" + i };
            if (ItemRect(i).Contains(p))
                return new PmHit { Kind = PmHitKind.SelBox, Node = this, Box = box, Key = "sb:" + NodeId };
        }
        return new PmHit { Kind = PmHitKind.SelBox, Node = this, Box = box, Key = "sb:" + NodeId };
    }

    internal override string? HoverAt(PointF p)
    {
        if (!listRect.Contains(p)) return null;
        var n = box.Items.Count;
        for (var i = 0; i < n; i++)
        {
            if (!ItemVisible(i)) continue;
            if (RemoveRect(i).Contains(p)) return "rm:" + NodeId + ":" + i;
            if (ItemRect(i).Contains(p)) return "it:" + NodeId + ":" + i;
        }
        return null;
    }

    internal override TipSpec? TipAt(PointF p)
    {
        if (!listRect.Contains(p)) return null;
        for (var i = 0; i < box.Items.Count; i++)
            if (ItemVisible(i) && RemoveRect(i).Contains(p)) return new TipSpec(Loc.F("Remove {0}", Loc.T(box.Items[i].Label)));
        return null;
    }

    internal bool Wheel(float dy)
    {
        var m = MaxScroll;
        if (m <= 0) return false;
        var next = Math.Clamp(scrollY + dy, 0, m);
        if (Math.Abs(next - scrollY) < 0.01f) return false;
        scrollY = next;
        Host?.Invalidate();
        return true;
    }
}

internal sealed class PmSectionNode : PmNode
{
    private readonly string title;
    private readonly string? icon;
    private readonly bool hasCheck;
    private readonly Action<bool>? onCheck;
    private bool checkedState;
    private RectangleF headRect;
    private RectangleF checkRect;

    public bool Collapsed { get; set; }
    public bool Checked { get => checkedState; set => checkedState = value; }
    public Action<bool>? OnCheck => onCheck;
    internal readonly PmStack Body;

    public PmSectionNode(string title, IEnumerable<PmNode?> children, bool collapsed = false, bool hasCheck = false,
        bool isChecked = false, Action<bool>? onCheck = null, string? icon = null)
    {
        this.title = title;
        this.icon = icon;
        this.hasCheck = hasCheck;
        checkedState = isChecked;
        this.onCheck = onCheck;
        Collapsed = collapsed;
        Body = new PmStack(2, 10, 10, 10, 8, children.ToArray());
    }

    internal override void Layout(Graphics g, ThreeDPmControl host, float x, float y, float w)
    {
        var th = (float)Math.Ceiling(ChromeStyle.Measure(g, title, ChromeStyle.Ui(12, true)).Height);
        var contentH = Math.Max(Math.Max(th, 14f), Math.Max(hasCheck ? 14f : 0f, icon != null ? 16f : 0f));
        var headH = 8 + contentH + 8;
        headRect = new RectangleF(x, y, w, headH);
        checkRect = new RectangleF(x + 10, y + (headH - 14) / 2f, 14, 14);
        var bottom = y + headH;
        if (!Collapsed)
        {
            Body.Layout(g, host, x, bottom, w);
            bottom = Body.Rect.Bottom;
        }
        Rect = new RectangleF(x, y, w, bottom - y + 1);
    }

    internal override void Paint(Graphics g, ThreeDPmControl host)
    {
        var cy = headRect.Y + headRect.Height / 2f;
        float titleX;
        if (hasCheck)
        {
            ThreeDPmControl.PaintCheck(g, checkRect, checkedState);
            titleX = headRect.X + 10 + 14 + 6;
        }
        else
        {
            titleX = headRect.X + 10;
        }
        var right = headRect.Right - 10;
        if (icon != null)
        {
            ChromeStyle.Icon(g, ThreeDIcon(icon), new RectangleF(titleX, cy - 8, 16, 16), ThreeDTheme.Color("--text-2"));
            titleX += 16 + 6;
        }
        var chev = new RectangleF(right - 14, cy - 7, 14, 14);
        ChromeStyle.Text(g, title, ChromeStyle.Ui(12, bold: true), ThreeDTheme.Color("--text"),
            new RectangleF(titleX, headRect.Y, Math.Max(0, chev.X - 6 - titleX), headRect.Height));
        ThreeDPmControl.PaintChevron(g, chev, Collapsed);
        if (!Collapsed) Body.Paint(g, host);
        using var pen = new Pen(ThreeDTheme.Color("--border"));
        g.DrawLine(pen, Rect.X, Rect.Bottom - 0.5f, Rect.Right, Rect.Bottom - 0.5f);
    }

    internal override PmHit? Hit(PointF p)
    {
        if (hasCheck && checkRect.Contains(p))
            return new PmHit { Kind = PmHitKind.SectionCheck, Node = this, Key = "seccb:" + NodeId };
        if (headRect.Contains(p))
            return new PmHit { Kind = PmHitKind.SectionHead, Node = this, Key = "sech:" + NodeId };
        if (!Collapsed) return Body.Hit(p);
        return null;
    }

    internal override TipSpec? TipAt(PointF p) => !Collapsed ? Body.TipAt(p) : null;
    internal override string? HoverAt(PointF p) => !Collapsed ? Body.HoverAt(p) : null;
}

internal sealed class ThreeDPmControl : Control
{
    private PropertyPanel? panel;
    private List<PmNode> roots = new();
    private readonly List<PmNumberNode> numbers = new();
    private readonly HashSet<PmNumberNode> laidOut = new();
    private SelectionBox? selFocus;
    private float scrollY, maxScroll, contentH, bodyTop, headH, cssW, cssH;
    private RectangleF okRect, cancelRect, closeRect;
    private string hoverKey = "";
    private string pressKey = "";
    private bool leftDown;
    private bool mounting;

    public Action<bool>? OnOkCancel;

    internal string HoverKey => hoverKey;
    internal string PressKey => pressKey;
    internal bool TextFocus => numbers.Any(n => !n.Retired && n.Input.Focused);
    internal bool AnyFocus => Focused || ContainsFocus;

    public ThreeDPmControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false;
        BackColor = ThreeDTheme.Color("--panel");
    }

    // ---- mounting ----

    internal void ShowPanel(PropertyPanel p)
    {
        Unmount();
        panel = p;
        p.Host = this;
        mounting = true;
        try
        {
            roots = p.Mount();
            if (!string.IsNullOrEmpty(p.HelpText)) roots.Add(new PmHelpNode(p.HelpText));
            foreach (var r in roots) AttachRoots(r);
        }
        finally
        {
            mounting = false;
        }
        scrollY = 0;
        BackColor = ThreeDTheme.Color("--panel");
        Relayout();
    }

    internal void Unmount()
    {
        foreach (var n in numbers) n.Retire();
        foreach (var n in numbers)
        {
            if (Controls.Contains(n.Input)) Controls.Remove(n.Input);
            n.Input.Dispose();
        }
        foreach (var r in roots) DetachRoots(r);
        numbers.Clear();
        laidOut.Clear();
        roots = new();
        panel = null;
        selFocus = null;
        hoverKey = "";
        pressKey = "";
        leftDown = false;
        scrollY = 0;
        maxScroll = 0;
        contentH = 0;
        if (Capture) Capture = false;
        Invalidate();
    }

    private void AttachRoots(PmNode node)
    {
        node.Host = this;
        switch (node)
        {
            case PmStack s:
                foreach (var c in s.Children) AttachRoots(c);
                break;
            case PmRow r:
                foreach (var c in r.Children) AttachRoots(c);
                break;
            case PmSectionNode sec:
                AttachRoots(sec.Body);
                break;
            case PmBodySectionNode bodySec:
                bodySec.Host = this;
                foreach (var c in bodySec.Body.Children) AttachRoots(c);
                break;
            case PmNumberNode num:
                numbers.Add(num);
                Controls.Add(num.Input);
                break;
        }
    }

    private void DetachRoots(PmNode node)
    {
        switch (node)
        {
            case PmStack s:
                foreach (var c in s.Children) DetachRoots(c);
                break;
            case PmRow r:
                foreach (var c in r.Children) DetachRoots(c);
                break;
            case PmSectionNode sec:
                DetachRoots(sec.Body);
                break;
            case PmBodySectionNode bodySec:
                foreach (var c in bodySec.Body.Children) DetachRoots(c);
                break;
        }
        node.Host = null;
    }

    internal void RefreshColors()
    {
        BackColor = ThreeDTheme.Color("--panel");
        SyncInputs();
        Invalidate();
    }

    // ---- layout ----

    internal void Relayout()
    {
        if (mounting || !IsHandleCreated) return;
        using (var g = CreateGraphics())
        {
            var s = ChromeStyle.Scale(this);
            cssW = Math.Max(1f, ClientSize.Width / s);
            cssH = Math.Max(1f, ClientSize.Height / s);
            LayoutChrome(g, cssW);
            var y = 0f;
            foreach (var r in roots)
            {
                if (!r.Visible) continue;
                r.Layout(g, this, 0, y, cssW);
                y = r.Rect.Bottom;
            }
            contentH = y;
            var bodyH = Math.Max(0f, cssH - bodyTop);
            maxScroll = Math.Max(0f, contentH - bodyH);
            scrollY = Math.Clamp(scrollY, 0, maxScroll);
        }
        laidOut.Clear();
        foreach (var r in roots) CollectLaidOut(r, laidOut);
        SyncInputs();
        Invalidate();
    }

    // Inputs live in their own windows, so only the numbers whose section is open
    // and laid out get one: a folded section leaves its fields without a Rect.
    private static void CollectLaidOut(PmNode node, HashSet<PmNumberNode> set)
    {
        if (!node.Visible) return;
        switch (node)
        {
            case PmNumberNode num:
                set.Add(num);
                break;
            case PmStack s:
                foreach (var c in s.Children) CollectLaidOut(c, set);
                break;
            case PmRow r:
                foreach (var c in r.Children) CollectLaidOut(c, set);
                break;
            case PmSectionNode sec:
                if (!sec.Collapsed) CollectLaidOut(sec.Body, set);
                break;
            case PmBodySectionNode bodySec:
                CollectLaidOut(bodySec.Body, set);
                break;
        }
    }

    private void LayoutChrome(Graphics g, float w)
    {
        var titleH = panel != null ? (float)Math.Ceiling(ChromeStyle.Measure(g, panel.Title, ChromeStyle.Ui(14, true)).Height) : 0f;
        headH = 8 + Math.Max(18f, titleH) + 6 + 1;
        if (panel == null)
        {
            bodyTop = headH;
            return;
        }
        if (panel.Confirm)
        {
            okRect = new RectangleF(10, headH + 6, 28, 28);
            cancelRect = new RectangleF(10 + 28 + 4, headH + 6, 28, 28);
            closeRect = default;
            bodyTop = headH + 6 + 28 + 6 + 1;
        }
        else
        {
            var bw = (float)Math.Ceiling(ChromeStyle.Measure(g, panel.CloseLabel, ChromeStyle.Ui(12)).Width) + 20;
            closeRect = new RectangleF(10, headH + 6, bw, 26);
            okRect = cancelRect = default;
            bodyTop = headH + 6 + 26 + 6 + 1;
        }
    }

    internal void SyncInputs()
    {
        if (!IsHandleCreated) return;
        var s = ChromeStyle.Scale(this);
        var font = ChromeStyle.Ui(13 * s);
        var clipTop = (int)Math.Round(bodyTop * s);
        var clipBottom = ClientSize.Height;
        foreach (var n in numbers)
        {
            var show = panel != null && !n.Retired && n.Visible && n.Attached && laidOut.Contains(n);
            if (!show)
            {
                if (n.Input.Parent != null) n.Input.Visible = false;
                continue;
            }
            var x = (int)Math.Round((n.Rect.X + n.SpinOffset + PmNumberNode.InputPadCss) * s);
            var w = Math.Max(8, (int)Math.Round((n.InputWidthCss - 2 * PmNumberNode.InputPadCss) * s));
            var rowH = (int)Math.Round(PmNumberNode.RowH * s);
            if (!Equals(n.Input.Font, font)) n.Input.Font = font;
            var yCss = bodyTop + n.Rect.Y + n.RowOffset - scrollY;
            var y = (int)Math.Round(yCss * s) + Math.Max(0, rowH - n.Input.Height) / 2;
            var bounds = new Rectangle(x, y, w, n.Input.Height);
            if (n.Input.Bounds != bounds) n.Input.SetBounds(x, y, w, n.Input.Height);
            if (!n.Input.Visible) n.Input.Visible = true;
            var back = ThreeDTheme.Color(n.Invalid ? "--danger-weak" : "--panel");
            if (n.Input.BackColor.ToArgb() != back.ToArgb()) n.Input.BackColor = back;
            var fore = ThreeDTheme.Color("--text");
            if (n.Input.ForeColor.ToArgb() != fore.ToArgb()) n.Input.ForeColor = fore;
            if (y >= clipTop && y + n.Input.Height <= clipBottom)
            {
                if (n.Input.Region != null)
                {
                    n.Input.Region.Dispose();
                    n.Input.Region = null;
                }
            }
            else
            {
                var visTop = Math.Max(y, clipTop);
                var visBottom = Math.Min(y + n.Input.Height, clipBottom);
                var old = n.Input.Region;
                n.Input.Region = new Region(new Rectangle(0, visTop - y, w, Math.Max(0, visBottom - visTop)));
                old?.Dispose();
            }
        }
    }

    internal PmNumberNode? FirstInvalidNumber() => numbers.FirstOrDefault(n => n.Invalid && !n.Retired && n.Visible && n.Attached);

    private void EnsureVisible(PmNumberNode n)
    {
        var s = ChromeStyle.Scale(this);
        var h = ClientSize.Height / s;
        var bodyH = Math.Max(0f, h - bodyTop);
        if (n.Rect.Y < scrollY) scrollY = n.Rect.Y;
        else if (n.Rect.Bottom > scrollY + bodyH) scrollY = n.Rect.Bottom - bodyH;
        scrollY = Math.Clamp(scrollY, 0, maxScroll);
    }

    internal void FocusNode(PmNumberNode n)
    {
        if (panel == null || n.Retired || !numbers.Contains(n)) return;
        EnsureVisible(n);
        SyncInputs();
        n.FocusInput();
        Invalidate();
    }

    // ---- keyboard ----

    internal bool HandleKey(Keys keyData)
    {
        var n = numbers.FirstOrDefault(x => !x.Retired && x.Input.Focused);
        if (n == null) return false;
        var code = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        if (ctrl || alt) return false;
        switch (code)
        {
            case Keys.Up:
                n.Step(1);
                return true;
            case Keys.Down:
                n.Step(-1);
                return true;
            case Keys.Return:
                n.CommitNow();
                return true;
            case Keys.Escape:
                Tooltips.Hide();
                return n.EscapeRestore();
        }
        return false;
    }

    internal bool HandleHostKey(Keys keyData)
    {
        if (panel == null || selFocus == null) return false;
        var code = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        var shift = (keyData & Keys.Shift) != 0;
        if (ctrl || alt || shift) return false;
        if (code is not (Keys.Delete or Keys.Back)) return false;
        selFocus.PopLast();
        return true;
    }

    // ---- pointer ----

    private PointF CssPoint(Point p)
    {
        var s = ChromeStyle.Scale(this);
        return new PointF(p.X / s, p.Y / s);
    }

    private PointF ContentPoint(PointF css) => new(css.X, css.Y - bodyTop + scrollY);

    private PmHit? HitAtCss(PointF p)
    {
        if (panel == null) return null;
        if (p.X < 0 || p.Y < 0 || p.X > ClientSize.Width / ChromeStyle.Scale(this) || p.Y > ClientSize.Height / ChromeStyle.Scale(this))
            return null;
        if (p.Y < bodyTop)
        {
            if (panel.Confirm && okRect.Contains(p)) return new PmHit { Kind = PmHitKind.Button, Key = "act:ok" };
            if (panel.Confirm && cancelRect.Contains(p)) return new PmHit { Kind = PmHitKind.Button, Key = "act:cancel" };
            if (!panel.Confirm && closeRect.Contains(p)) return new PmHit { Kind = PmHitKind.Button, Key = "act:close" };
            return null;
        }
        var cp = ContentPoint(p);
        for (var i = roots.Count - 1; i >= 0; i--)
        {
            var r = roots[i];
            if (!r.Visible || !r.Rect.Contains(cp)) continue;
            var h = r.Hit(cp);
            if (h != null) return h;
        }
        return null;
    }

    private void Execute(PmHit h)
    {
        var p = panel;
        if (p == null) return;
        switch (h.Kind)
        {
            case PmHitKind.Button:
                if (h.Key == "act:ok") OnOkCancel?.Invoke(true);
                else if (h.Key == "act:cancel") OnOkCancel?.Invoke(false);
                else if (h.Key == "act:close")
                {
                    if (p.OnCloseClick != null) p.OnCloseClick();
                    else OnOkCancel?.Invoke(false);
                }
                break;
            case PmHitKind.SectionHead:
                if (h.Node is PmSectionNode sec1)
                {
                    sec1.Collapsed = !sec1.Collapsed;
                    Relayout();
                }
                break;
            case PmHitKind.SectionCheck:
                if (h.Node is PmSectionNode sec2)
                {
                    var v = !sec2.Checked;
                    sec2.Checked = v;
                    sec2.OnCheck?.Invoke(v);
                    if (panel == p)
                    {
                        sec2.Collapsed = !v;
                        Relayout();
                    }
                }
                break;
            case PmHitKind.Check:
                if (h.Node is PmCheckNode chk)
                {
                    chk.Toggle();
                    Relayout();
                }
                break;
            case PmHitKind.Flip:
                if (h.Node is PmFlipNode flip)
                {
                    flip.Toggle();
                    Relayout();
                }
                break;
            case PmHitKind.Select:
                if (h.Node is PmSelectNode sel) sel.OpenMenu();
                break;
            case PmHitKind.SpinUp:
                if (h.Node is PmNumberNode nu)
                {
                    selFocus = null;
                    nu.Step(1);
                }
                break;
            case PmHitKind.SpinDown:
                if (h.Node is PmNumberNode nd)
                {
                    selFocus = null;
                    nd.Step(-1);
                }
                break;
            case PmHitKind.NumberInput:
                if (h.Node is PmNumberNode ni)
                {
                    selFocus = null;
                    FocusNode(ni);
                }
                break;
            case PmHitKind.SelBox:
                if (h.Box != null)
                {
                    selFocus = h.Box;
                    if (IsHandleCreated) Focus();
                    p.Activate(h.Box);
                    Invalidate();
                }
                break;
            case PmHitKind.SelRemove:
                if (h.Box != null) h.Box.RemoveAt(h.Index);
                break;
            case PmHitKind.RelBtn:
                if (h.Node is PmRelBtnNode rb) rb.Click();
                break;
            case PmHitKind.RelAction:
                if (h.Node is PmRelBtnNode ra) ra.RunAction();
                break;
            case PmHitKind.Seg:
                if (h.Node is PmSegNode seg) seg.Click(h.Index);
                break;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || panel == null) return;
        if (!Focused) Focus();
        var hit = HitAtCss(CssPoint(e.Location));
        leftDown = true;
        Capture = true;
        pressKey = hit?.Key ?? "";
        if (hit == null || (hit.Value.Kind != PmHitKind.SelBox && hit.Value.Kind != PmHitKind.SelRemove))
            selFocus = null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !leftDown) return;
        leftDown = false;
        Capture = false;
        var now = HitAtCss(CssPoint(e.Location));
        if (now != null && pressKey.Length > 0 && now.Value.Key == pressKey) Execute(now.Value);
        pressKey = "";
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && leftDown)
        {
            leftDown = false;
            pressKey = "";
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (panel == null) return;
        var css = CssPoint(e.Location);
        var cp = ContentPoint(css);
        var hit = HitAtCss(css);
        var key = "";
        if (hit != null)
        {
            if (hit.Value.Kind == PmHitKind.NumberInput) key = "";
            else key = hit.Value.Node?.HoverAt(cp) ?? hit.Value.Key;
        }
        var wantCursor = hit?.Node is PmSelBoxNode sb && sb.ListRect.Contains(cp) ? Cursors.IBeam : Cursors.Default;
        if (Cursor != wantCursor) Cursor = wantCursor;
        TipSpec? tip = null;
        if (hit != null)
        {
            if (hit.Value.Kind == PmHitKind.Button)
            {
                if (hit.Value.Key == "act:ok") tip = new TipSpec("OK (Enter)");
                else if (hit.Value.Key == "act:cancel") tip = new TipSpec("Cancel (Esc)");
                else if (hit.Value.Key == "act:close") tip = new TipSpec(panel.CloseLabel);
            }
            else
            {
                tip = hit.Value.Node?.TipAt(cp);
            }
        }
        if (tip != null) Tooltips.Hover(this, tip, Cursor.Position);
        else Tooltips.Hide();
        if (key != hoverKey)
        {
            hoverKey = key;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hoverKey.Length > 0)
        {
            hoverKey = "";
            Invalidate();
        }
        Tooltips.Hide();
        Cursor = Cursors.Default;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (panel == null) return;
        var css = CssPoint(e.Location);
        var cp = ContentPoint(css);
        var hit = HitAtCss(css);
        var notches = e.Delta / 120f;
        if (hit?.Node is PmSelBoxNode sb && sb.ListRect.Contains(cp))
        {
            sb.Wheel(-notches * 48f);
            return;
        }
        WheelFromChild(e.Delta);
    }

    internal void WheelFromChild(int delta)
    {
        if (panel == null) return;
        var notches = delta / 120f;
        var next = Math.Clamp(scrollY - notches * 56f, 0, maxScroll);
        if (Math.Abs(next - scrollY) < 0.01f) return;
        scrollY = next;
        SyncInputs();
        Invalidate();
    }

    internal void ShowSelectMenu(RectangleF contentRect, List<MenuItem> items)
    {
        var s = ChromeStyle.Scale(this);
        var clientY = bodyTop + contentRect.Y - scrollY;
        var pt = PointToScreen(new Point((int)Math.Round(contentRect.X * s), (int)Math.Round(clientY * s)));
        Tooltips.Hide();
        var form = FindForm();
        if (form == null) return;
        MenuPopup.ShowMenu(form, items,
            new Rectangle(pt.X, pt.Y + (int)Math.Round(contentRect.Height * s), (int)Math.Round(contentRect.Width * s), 0),
            theme: ThreeDTheme.Ui());
    }

    // ---- painting ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = ClientSize.Width / s;
        var h = ClientSize.Height / s;
        using (var bg = new SolidBrush(ThreeDTheme.Color("--panel"))) g.FillRectangle(bg, 0, 0, w, h);
        if (panel == null) return;
        ChromeStyle.Icon(g, ThreeDIcon(panel.Icon), new RectangleF(10, (headH - 1 - 18) / 2f, 18, 18), ThreeDTheme.Color("--text-2"));
        ChromeStyle.Text(g, panel.Title, ChromeStyle.Ui(14, true), ThreeDTheme.Color("--text"),
            new RectangleF(34, 0, Math.Max(0, w - 42), headH - 1));
        if (panel.Confirm)
        {
            PaintIconButton(g, okRect, "check", 20, ThreeDTheme.Color("--success"), hoverKey == "act:ok");
            PaintIconButton(g, cancelRect, "close", 20, ThreeDTheme.Color("--danger"), hoverKey == "act:cancel");
        }
        else
        {
            var hover = hoverKey == "act:close";
            ChromeStyle.Box(g, closeRect, 5, ThreeDTheme.Color(hover ? "--hover" : "--panel"), ThreeDTheme.Color("--border-strong"));
            ChromeStyle.Text(g, panel.CloseLabel, ChromeStyle.Ui(12), ThreeDTheme.Color("--text"), closeRect, StringAlignment.Center);
        }
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
        {
            g.DrawLine(pen, 0, headH - 0.5f, w, headH - 0.5f);
            g.DrawLine(pen, 0, bodyTop - 0.5f, w, bodyTop - 0.5f);
        }
        var bodyH = Math.Max(0f, h - bodyTop);
        var saved = g.Save();
        g.SetClip(new RectangleF(0, bodyTop, w, bodyH), CombineMode.Intersect);
        g.TranslateTransform(0, bodyTop - scrollY);
        foreach (var r in roots)
            if (r.Visible) r.Paint(g, this);
        g.Restore(saved);
        if (maxScroll > 0 && bodyH > 1)
        {
            var track = bodyH - 8;
            var thumbH = Math.Min(track, Math.Max(24f, bodyH * bodyH / (bodyH + maxScroll)));
            var thumbY = bodyTop + 4 + (track - thumbH) * Math.Clamp(scrollY / maxScroll, 0, 1);
            ChromeStyle.Fill(g, new RectangleF(w - 10, thumbY, 6, thumbH), 3, ThreeDTheme.Color("--border-strong"));
        }
    }

    private static void PaintIconButton(Graphics g, RectangleF r, string icon, float size, Color color, bool hover)
    {
        if (hover) ChromeStyle.Fill(g, r, 3, ThreeDTheme.Color("--hover"));
        ChromeStyle.Icon(g, ThreeDIcon(icon), ChromeStyle.Center(r, size, size), color);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Relayout();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Relayout();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        hoverKey = "";
        Invalidate();
    }

    // ---- shared drawing helpers ----

    internal static float WrapHeight(Graphics g, string text, Font font, float width)
    {
        text = Loc.T(text);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };
        sf.FormatFlags = 0;
        return g.MeasureString(text, font, (int)Math.Max(1, Math.Floor(width)), sf).Height;
    }

    internal static void PaintMessage(Graphics g, RectangleF r, string kind, string text)
    {
        Color fill, border, fg;
        switch (kind)
        {
            case "error":
                fill = ThreeDTheme.Color("--danger-weak");
                fg = ThreeDTheme.Color("--danger");
                border = Color.FromArgb(89, fg);
                break;
            case "warn":
                fill = ThreeDTheme.Color("--warning-weak");
                fg = ThreeDTheme.Color("--warning");
                border = Color.FromArgb(89, fg);
                break;
            case "info":
                fill = ThreeDTheme.Color("--accent-weak");
                border = ThreeDTheme.Color("--accent-border");
                fg = ThreeDTheme.Color("--text");
                break;
            default:
                fill = ThreeDTheme.Color("--panel-2");
                border = ThreeDTheme.Color("--border");
                fg = ThreeDTheme.Color("--text-2");
                break;
        }
        ChromeStyle.Box(g, r, 5, fill, border);
        ChromeStyle.Text(g, text, ChromeStyle.Ui(12), fg,
            new RectangleF(r.X + 11, r.Y + 9, Math.Max(0, r.Width - 22), Math.Max(0, r.Height - 18)),
            StringAlignment.Near, wrap: true, ellipsis: false);
    }

    internal static void PaintCheck(Graphics g, RectangleF box, bool on)
    {
        if (on)
        {
            var accent = ThreeDTheme.Color("--accent");
            ChromeStyle.Box(g, box, 3, accent, accent);
            ChromeStyle.Icon(g, ThreeDIcon("check"), RectangleF.Inflate(box, -2.5f, -2.5f), ThreeDTheme.Color("--accent-text"));
        }
        else
        {
            ChromeStyle.Box(g, box, 3, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border-strong"));
        }
    }

    internal static void PaintChevron(Graphics g, RectangleF box, bool collapsed)
    {
        var color = ThreeDTheme.Color("--text-3");
        if (!collapsed)
        {
            ChromeStyle.Icon(g, ThreeDIcon("chevronDown"), box, color);
            return;
        }
        var state = g.Save();
        var cx = box.X + box.Width / 2f;
        var cy = box.Y + box.Height / 2f;
        g.TranslateTransform(cx, cy);
        g.RotateTransform(-90);
        ChromeStyle.Icon(g, ThreeDIcon("chevronDown"), new RectangleF(-box.Width / 2f, -box.Height / 2f, box.Width, box.Height), color);
        g.Restore(state);
    }

    internal static GraphicsPath SidePath(RectangleF r, float tl, float tr, float br, float bl)
    {
        var p = new GraphicsPath();
        var x = r.X;
        var y = r.Y;
        var w = r.Width;
        var h = r.Height;
        if (w <= 0 || h <= 0)
        {
            p.AddRectangle(r);
            return p;
        }
        if (tl > 0) p.AddArc(x, y, tl * 2, tl * 2, 180, 90);
        p.AddLine(x + tl, y, x + w - tr, y);
        if (tr > 0) p.AddArc(x + w - tr * 2, y, tr * 2, tr * 2, 270, 90);
        p.AddLine(x + w, y + tr, x + w, y + h - br);
        if (br > 0) p.AddArc(x + w - br * 2, y + h - br * 2, br * 2, br * 2, 0, 90);
        p.AddLine(x + w - br, y + h, x + bl, y + h);
        if (bl > 0) p.AddArc(x, y + h - bl * 2, bl * 2, bl * 2, 90, 90);
        p.AddLine(x, y + h - bl, x, y + tl);
        p.CloseFigure();
        return p;
    }

    internal static void FillSide(Graphics g, RectangleF r, Color color, float tl, float tr, float br, float bl)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        using var path = SidePath(r, tl, tr, br, bl);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    internal static void StrokeSpinFrame(Graphics g, RectangleF r, Color color)
    {
        var inset = RectangleF.Inflate(r, -0.5f, -0.5f);
        using var path = SidePath(inset, 2.5f, 2.5f, 2.5f, 2.5f);
        using var pen = new Pen(color);
        g.DrawPath(pen, path);
    }
}
