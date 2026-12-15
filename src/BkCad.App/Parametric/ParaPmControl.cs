// Ported from reference/everything/src/parametric/src/app/pm.ts (AGPL-3.0-only).
// The PropertyManager pane's control tree (sections, number/select/checkbox/flip
// fields, pick list boxes) and its WinForms host.

using System.Drawing.Drawing2D;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Parametric.App;
using BkCad.Parametric.Model;
using MenuItem = BkCad.App.Chrome.MenuItem;
using static BkCad.App.Parametric.ParametricWorkspace;

namespace BkCad.App.Parametric;

internal enum PmHitKind
{
    Button, SectionHead, SectionCheck, Check, Flip, Select, SpinUp, SpinDown, NumberInput, SelBox, SelRemove,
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
    internal ParaPmControl? Host;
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

    internal abstract void Layout(Graphics g, ParaPmControl host, float x, float y, float w);
    internal abstract void Paint(Graphics g, ParaPmControl host);
    internal virtual PmHit? Hit(PointF p) => null;
    internal virtual TipSpec? TipAt(PointF p) => null;
    internal virtual string? HoverAt(PointF p) => null;
    internal virtual float PreferredWidth(Graphics g, ParaPmControl host) => 0f;

    internal virtual void Translate(float dx, float dy)
    {
        Rect = new RectangleF(Rect.X + dx, Rect.Y + dy, Rect.Width, Rect.Height);
    }
}

internal sealed class PmMsgNode : PmNode
{
    public string Kind { get; private set; } = "";
    public string Text { get; private set; } = "";
    public override bool Visible => Kind.Length > 0 && Text.Length > 0;

    public void Set(string kind, string text)
    {
        Kind = kind;
        Text = text;
    }

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
    {
        var innerW = Math.Max(1, w - 20 - 22);
        var th = (float)Math.Ceiling(ParaPmControl.WrapHeight(g, Text, ChromeStyle.Ui(12), innerW));
        Rect = new RectangleF(x + 10, y + 8, Math.Max(0, w - 20), th + 18);
    }

    internal override void Paint(Graphics g, ParaPmControl host) => ParaPmControl.PaintMessage(g, Rect, Kind, Text);
}

internal sealed class PmHelpNode : PmNode
{
    private readonly string text;

    public PmHelpNode(string text) { this.text = text; }

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
    {
        var innerW = Math.Max(1, w - 20 - 22);
        var th = (float)Math.Ceiling(ParaPmControl.WrapHeight(g, text, ChromeStyle.Ui(12), innerW));
        Rect = new RectangleF(x + 10, y + 10, Math.Max(0, w - 20), th + 18);
    }

    internal override void Paint(Graphics g, ParaPmControl host) => ParaPmControl.PaintMessage(g, Rect, "", text);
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

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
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

    internal override void Paint(Graphics g, ParaPmControl host)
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

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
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

    internal override void Paint(Graphics g, ParaPmControl host)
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

    internal override float PreferredWidth(Graphics g, ParaPmControl host) =>
        (float)Math.Ceiling(ChromeStyle.Measure(g, text, ChromeStyle.Ui(12)).Width);

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
    {
        var th = (float)Math.Ceiling(ChromeStyle.Measure(g, text, ChromeStyle.Ui(12)).Height);
        Rect = new RectangleF(x, y, w, th);
    }

    internal override void Paint(Graphics g, ParaPmControl host) =>
        ChromeStyle.Text(g, text, ChromeStyle.Ui(12), ParametricTheme.Color("--text-2"), Rect);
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

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
    {
        var th = Math.Max(15f, (float)Math.Ceiling(ChromeStyle.Measure(g, label, ChromeStyle.Ui(13)).Height));
        Rect = new RectangleF(x, y, w, th);
    }

    internal override void Paint(Graphics g, ParaPmControl host)
    {
        var box = new RectangleF(Rect.X, Rect.Y + (Rect.Height - 15) / 2f, 15, 15);
        ParaPmControl.PaintCheck(g, box, checkedState);
        ChromeStyle.Text(g, label, ChromeStyle.Ui(13), ParametricTheme.Color("--text"),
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

    internal override float PreferredWidth(Graphics g, ParaPmControl host) => 28f;

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
    {
        Rect = new RectangleF(x, y, 28, 28);
    }

    internal override void Paint(Graphics g, ParaPmControl host)
    {
        var hot = host.HoverKey == "flip:" + NodeId;
        Color fg;
        if (pressed)
        {
            ChromeStyle.Fill(g, Rect, 3, ParametricTheme.Color("--accent-weak"));
            ChromeStyle.Stroke(g, Rect, 3, ParametricTheme.Color("--accent-border"));
            fg = ParametricTheme.Color("--accent");
        }
        else
        {
            if (hot) ChromeStyle.Fill(g, Rect, 3, ParametricTheme.Color("--hover"));
            else if (host.PressKey == "flip:" + NodeId) ChromeStyle.Fill(g, Rect, 3, ParametricTheme.Color("--active"));
            fg = ParametricTheme.Color(hot ? "--text" : "--text-2");
        }
        ChromeStyle.Icon(g, ParaIcon("reset"), ChromeStyle.Center(Rect, 16, 16), fg);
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

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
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

    internal override void Paint(Graphics g, ParaPmControl host)
    {
        if (icon != null)
            ChromeStyle.Icon(g, ParaIcon(icon), iconRect, ParametricTheme.Color("--text-2"));
        else
            ChromeStyle.Text(g, label, ChromeStyle.Ui(12), ParametricTheme.Color("--text-2"), new RectangleF(labelRect.X, labelRect.Y, labelRect.Width, LabelHeight(g)));
        ChromeStyle.Box(g, boxRect, 3, ParametricTheme.Color("--panel"), ParametricTheme.Color("--border-strong"));
        var current = options.FirstOrDefault(o => o.Value == value);
        var text = current.Label ?? value;
        ChromeStyle.Text(g, text, ChromeStyle.Ui(13), ParametricTheme.Color("--text"),
            new RectangleF(boxRect.X + 8, boxRect.Y, Math.Max(0, boxRect.Width - 8 - 26), boxRect.Height));
        ChromeStyle.Icon(g, ParaIcon("chevronDown"), new RectangleF(boxRect.Right - 8 - 14, boxRect.Y + 7, 14, 14), ParametricTheme.Color("--text-2"));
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
    private readonly bool allowExpr;
    private readonly Action<Param> onChange;
    private readonly Action<double>? onLive;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 350 };
    private Param current;
    private Param atFocus;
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
    internal bool IsExpr => current.IsExpr;

    public PmNumberNode(string label, string? icon, Param value, string kind, UnitContext ctx, double? min, double? max,
        bool allowExpr, Action<Param> onChange, Action<double>? onLive)
    {
        this.label = label;
        this.icon = icon;
        this.kind = kind;
        this.ctx = ctx;
        this.min = min;
        this.max = max;
        this.allowExpr = allowExpr;
        this.onChange = onChange;
        this.onLive = onLive;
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
        TitleError = error;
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

    private void Commit(bool live = false, UnitContext? useCtx = null, Func<Param, double, Param>? map = null)
    {
        if (retired || Host == null) return;
        var context = useCtx ?? ctx;
        var r = Pm.ParseParam(Input.Text, kind, context, allowExpr, true);
        if (!r.Ok)
        {
            SetInvalid(r.Error);
            return;
        }
        var range = Pm.RangeError(r.Num, kind, context, min, max);
        if (range != null)
        {
            SetInvalid(range);
            return;
        }
        ClearInvalid();
        if (live)
        {
            onLive?.Invoke(r.Num);
            return;
        }
        current = map != null ? map(r.Value, r.Num) : r.Value;
        onChange(current);
    }

    internal void CommitNow()
    {
        CancelPending();
        Commit();
    }

    internal void Settle(UnitContext useCtx, Func<Param, double, Param>? map)
    {
        if (retired) return;
        var pending = timer.Enabled;
        CancelPending();
        if (pending) Commit(false, useCtx, map);
        retired = true;
        timer.Dispose();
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
        if (Input.Text.Trim().StartsWith('=')) return;
        var r = Pm.ParseParam(Input.Text, kind, ctx, false);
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
        return suffix.Length > 0 ? $"{label} ({suffix})" : label;
    }

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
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

    internal override void Paint(Graphics g, ParaPmControl host)
    {
        if (icon == null)
        {
            ChromeStyle.Text(g, InputDisplayText(g), ChromeStyle.Ui(12), ParametricTheme.Color("--text-2"),
                new RectangleF(Rect.X, Rect.Y, Rect.Width, rowOffset));
        }
        else
        {
            ChromeStyle.Icon(g, ParaIcon(icon), iconRect, ParametricTheme.Color("--text-2"));
        }
        var border = ParametricTheme.Color("--border-strong");
        var panel = ParametricTheme.Color("--panel");
        var panel2 = ParametricTheme.Color("--panel-2");
        var inputFill = Invalid ? ParametricTheme.Color("--danger-weak") : panel;
        ParaPmControl.FillSide(g, inputRect, inputFill, 3, 0, 0, 3);
        if (unitRect.Width > 0) ParaPmControl.FillSide(g, unitRect, panel2, 0, 0, 0, 0);
        var linked = Input.Text.Trim().StartsWith('=');
        var hotUp = !linked && host.HoverKey == "up:" + NodeId;
        var hotDown = !linked && host.HoverKey == "dn:" + NodeId;
        ParaPmControl.FillSide(g, upRect, hotUp ? ParametricTheme.Color("--hover") : panel2, 0, 3, 0, 0);
        ParaPmControl.FillSide(g, downRect, hotDown ? ParametricTheme.Color("--hover") : panel2, 0, 0, 3, 0);
        using (var sep = new Pen(border))
        {
            g.DrawLine(sep, btnsRect.X, btnsRect.Y, btnsRect.X, btnsRect.Bottom);
            if (unitRect.Width > 0) g.DrawLine(sep, unitRect.X, unitRect.Y, unitRect.X, unitRect.Bottom);
            g.DrawLine(sep, btnsRect.X, btnsRect.Y + RowH / 2f, btnsRect.Right, btnsRect.Y + RowH / 2f);
        }
        var cx = btnsRect.X + (BtnsW - 12) / 2f;
        var chev = linked ? Color.FromArgb(102, ParametricTheme.Color("--text-2")) : ParametricTheme.Color("--text-2");
        ChromeStyle.Icon(g, ParaIcon("chevronUp"), new RectangleF(cx, btnsRect.Y + 2, 12, 12),
            hotUp ? ParametricTheme.Color("--text") : chev);
        ChromeStyle.Icon(g, ParaIcon("chevronDown"), new RectangleF(cx, btnsRect.Y + RowH / 2f + 2, 12, 12),
            hotDown ? ParametricTheme.Color("--text") : chev);
        if (unitRect.Width > 0)
            ChromeStyle.Text(g, Pm.UnitSuffix(kind, ctx), ChromeStyle.Ui(11), ParametricTheme.Color("--text-2"), unitRect, StringAlignment.Center);
        ParaPmControl.StrokeSpinFrame(g, spinRect, border);
        if (Input.Focused || Invalid)
        {
            var c = Invalid ? ParametricTheme.Color("--danger") : ParametricTheme.Color("--accent");
            ParaPmControl.StrokeSpinFrame(g, inputRect, c);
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
        if (btnsRect.Contains(p) && Input.Text.Trim().StartsWith('='))
            return new TipSpec("Driven by an equation: edit the equation to change the value");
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

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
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

    internal override void Paint(Graphics g, ParaPmControl host)
    {
        var f12 = ChromeStyle.Ui(12);
        if (box.IconName != null)
            ChromeStyle.Icon(g, ParaIcon(box.IconName), iconRect, ParametricTheme.Color("--text-2"));
        ChromeStyle.Text(g, box.Label, f12, ParametricTheme.Color("--text-2"), headTextRect);
        var panel = ParametricTheme.Color("--panel");
        var fill = active ? ChromeStyle.Mixed(ParametricTheme.Color("--accent-weak"), panel, 0.55f) : panel;
        var border = active ? ParametricTheme.Color("--accent") : ParametricTheme.Color("--border-strong");
        ChromeStyle.Box(g, listRect, 3, fill, border);
        if (active) ChromeStyle.Stroke(g, RectangleF.Inflate(listRect, 1, 1), 4, ParametricTheme.Color("--accent"));
        if (box.Items.Count == 0)
        {
            var r = new RectangleF(listRect.X + 1 + 6, listRect.Y + 1 + 2 + 4, Math.Max(0, listRect.Width - 2 - 12), Math.Max(0, listRect.Height - 8));
            ChromeStyle.Text(g, box.Placeholder, f12, ParametricTheme.Color(active ? "--text-2" : "--text-3"), r);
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
            if (hotItem) ChromeStyle.Fill(g, ir, 2, ParametricTheme.Color("--hover"));
            if (hotRm) ChromeStyle.Fill(g, rm, 3, ParametricTheme.Color("--hover"));
            ChromeStyle.Text(g, it.Label, f12, ParametricTheme.Color("--text"),
                new RectangleF(ir.X + 6, ir.Y, Math.Max(0, rm.X - 6 - (ir.X + 6)), ItemH));
            ChromeStyle.Icon(g, ParaIcon("close"), new RectangleF(rm.X + 3, rm.Y + 3, 14, 14),
                ParametricTheme.Color(hotRm ? "--text" : "--text-2"));
        }
        g.Restore(saved);
        var maxScroll = MaxScroll;
        if (maxScroll > 0)
        {
            var track = listRect.Height - 6;
            var thumbH = Math.Min(track, Math.Max(20f, listRect.Height * listRect.Height / (listRect.Height + maxScroll)));
            var thumbY = listRect.Y + 3 + (track - thumbH) * Math.Clamp(scrollY / maxScroll, 0, 1);
            ChromeStyle.Fill(g, new RectangleF(listRect.Right - 1 - 4 - 6, thumbY, 6, thumbH), 3, ParametricTheme.Color("--border-strong"));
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
            if (ItemVisible(i) && RemoveRect(i).Contains(p)) return new TipSpec("Remove " + box.Items[i].Label);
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

    internal override void Layout(Graphics g, ParaPmControl host, float x, float y, float w)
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

    internal override void Paint(Graphics g, ParaPmControl host)
    {
        var cy = headRect.Y + headRect.Height / 2f;
        float titleX;
        if (hasCheck)
        {
            ParaPmControl.PaintCheck(g, checkRect, checkedState);
            titleX = headRect.X + 10 + 14 + 6;
        }
        else
        {
            titleX = headRect.X + 10;
        }
        var right = headRect.Right - 10;
        if (icon != null)
        {
            ChromeStyle.Icon(g, ParaIcon(icon), new RectangleF(titleX, cy - 8, 16, 16), ParametricTheme.Color("--text-2"));
            titleX += 16 + 6;
        }
        var chev = new RectangleF(right - 14, cy - 7, 14, 14);
        ChromeStyle.Text(g, title, ChromeStyle.Ui(12, bold: true), ParametricTheme.Color("--text"),
            new RectangleF(titleX, headRect.Y, Math.Max(0, chev.X - 6 - titleX), headRect.Height));
        ParaPmControl.PaintChevron(g, chev, Collapsed);
        if (!Collapsed) Body.Paint(g, host);
        using var pen = new Pen(ParametricTheme.Color("--border"));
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

internal sealed class ParaPmControl : Control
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

    public ParaPmControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false;
        BackColor = ParametricTheme.Color("--panel");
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
        BackColor = ParametricTheme.Color("--panel");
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
        }
        node.Host = null;
    }

    internal void RefreshColors()
    {
        BackColor = ParametricTheme.Color("--panel");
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
            var show = panel != null && n.Visible && n.Attached && laidOut.Contains(n);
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
            var back = ParametricTheme.Color(n.Invalid ? "--danger-weak" : "--panel");
            if (n.Input.BackColor.ToArgb() != back.ToArgb()) n.Input.BackColor = back;
            var fore = ParametricTheme.Color(n.IsExpr ? "--accent" : "--text");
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

    internal PmNumberNode? FirstInvalidNumber() => numbers.FirstOrDefault(n => n.Invalid && n.Visible && n.Attached);

    internal void SettleNumberFields(UnitContext ctx, Func<Param, double, Param>? map = null)
    {
        foreach (var n in numbers.ToList()) n.Settle(ctx, map);
        Invalidate();
    }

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
            theme: ParametricTheme.Ui());
    }

    // ---- painting ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = ClientSize.Width / s;
        var h = ClientSize.Height / s;
        using (var bg = new SolidBrush(ParametricTheme.Color("--panel"))) g.FillRectangle(bg, 0, 0, w, h);
        if (panel == null) return;
        ChromeStyle.Icon(g, ParaIcon(panel.Icon), new RectangleF(10, (headH - 1 - 18) / 2f, 18, 18), ParametricTheme.Color("--text-2"));
        ChromeStyle.Text(g, panel.Title, ChromeStyle.Ui(14, true), ParametricTheme.Color("--text"),
            new RectangleF(34, 0, Math.Max(0, w - 42), headH - 1));
        if (panel.Confirm)
        {
            PaintIconButton(g, okRect, "check", 20, ParametricTheme.Color("--success"), hoverKey == "act:ok");
            PaintIconButton(g, cancelRect, "close", 20, ParametricTheme.Color("--danger"), hoverKey == "act:cancel");
        }
        else
        {
            var hover = hoverKey == "act:close";
            ChromeStyle.Box(g, closeRect, 5, ParametricTheme.Color(hover ? "--hover" : "--panel"), ParametricTheme.Color("--border-strong"));
            ChromeStyle.Text(g, panel.CloseLabel, ChromeStyle.Ui(12), ParametricTheme.Color("--text"), closeRect, StringAlignment.Center);
        }
        using (var pen = new Pen(ParametricTheme.Color("--border")))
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
            ChromeStyle.Fill(g, new RectangleF(w - 10, thumbY, 6, thumbH), 3, ParametricTheme.Color("--border-strong"));
        }
    }

    private static void PaintIconButton(Graphics g, RectangleF r, string icon, float size, Color color, bool hover)
    {
        if (hover) ChromeStyle.Fill(g, r, 3, ParametricTheme.Color("--hover"));
        ChromeStyle.Icon(g, ParaIcon(icon), ChromeStyle.Center(r, size, size), color);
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
                fill = ParametricTheme.Color("--danger-weak");
                fg = ParametricTheme.Color("--danger");
                border = Color.FromArgb(89, fg);
                break;
            case "warn":
                fill = ParametricTheme.Color("--warning-weak");
                fg = ParametricTheme.Color("--warning");
                border = Color.FromArgb(89, fg);
                break;
            case "info":
                fill = ParametricTheme.Color("--accent-weak");
                border = ParametricTheme.Color("--accent-border");
                fg = ParametricTheme.Color("--text");
                break;
            default:
                fill = ParametricTheme.Color("--panel-2");
                border = ParametricTheme.Color("--border");
                fg = ParametricTheme.Color("--text-2");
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
            var accent = ParametricTheme.Color("--accent");
            ChromeStyle.Box(g, box, 3, accent, accent);
            ChromeStyle.Icon(g, ParaIcon("check"), RectangleF.Inflate(box, -2.5f, -2.5f), ParametricTheme.Color("--accent-text"));
        }
        else
        {
            ChromeStyle.Box(g, box, 3, ParametricTheme.Color("--panel"), ParametricTheme.Color("--border-strong"));
        }
    }

    internal static void PaintChevron(Graphics g, RectangleF box, bool collapsed)
    {
        var color = ParametricTheme.Color("--text-3");
        if (!collapsed)
        {
            ChromeStyle.Icon(g, ParaIcon("chevronDown"), box, color);
            return;
        }
        var state = g.Save();
        var cx = box.X + box.Width / 2f;
        var cy = box.Y + box.Height / 2f;
        g.TranslateTransform(cx, cy);
        g.RotateTransform(-90);
        ChromeStyle.Icon(g, ParaIcon("chevronDown"), new RectangleF(-box.Width / 2f, -box.Height / 2f, box.Width, box.Height), color);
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
