using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BkCad.App.Chrome;
using BkCad.App.Ui;

namespace System.Windows.Forms
{
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using WpfRect = System.Windows.Rect;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Color = System.Drawing.Color;
using WfFlowDirection = System.Windows.Forms.FlowDirection;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;
using Font = System.Drawing.Font;
using FontFamily = System.Drawing.FontFamily;
using Image = System.Drawing.Image;
using Brush = System.Drawing.Brush;
using SolidBrush = System.Drawing.SolidBrush;
using Pen = System.Drawing.Pen;
using ContentAlignment = System.Drawing.ContentAlignment;
/// <summary>A dock-layout container with WinForms DefaultLayout semantics.</summary>
public class Panel : Control
{
    private const double ScrollbarGutter = 12;

    private bool _autoScroll;
    private double _scrollX, _scrollY;
    private double _maxScroll;
    private AutoScrollBar? _vbar;

    public Panel()
    {
        Focusable = false;
    }

    public BorderStyle BorderStyle { get; set; } = BorderStyle.None;

    protected override void OnAfterPaint(UiGraphics g, PaintEventArgs args)
    {
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (BorderStyle == BorderStyle.None || w <= 0 || h <= 0) return;
        var t = ThemeManager.Active;
        var color = BorderStyle == BorderStyle.FixedSingle ? t.BorderStrong : t.Border;
        using var pen = new Pen(color, 1f);
        g.DrawRectangle(pen, 0.5f, 0.5f, Math.Max(0, w - 1), Math.Max(0, h - 1));
    }

    public bool AutoScroll
    {
        get => _autoScroll;
        set
        {
            if (_autoScroll == value) return;
            _autoScroll = value;
            if (value) ClipToBounds = true;
            if (!value) { _scrollY = 0; _scrollX = 0; }
            InvalidateMeasure();
        }
    }

    /// <summary>WinForms semantics: the getter returns negative offsets, the setter takes positive offsets.</summary>
    public Point AutoScrollPosition
    {
        get => new((int)Math.Round(-_scrollX), (int)Math.Round(-_scrollY));
        set
        {
            _scrollX = Math.Max(0, value.X);
            _scrollY = Math.Max(0, value.Y);
            InvalidateArrange();
            if (_vbar != null) _vbar.InvalidateVisual();
        }
    }

    public Size AutoScrollMinSize { get; set; }

    internal List<Control> LayoutChildren()
    {
        var list = new List<Control>();
        foreach (UIElement u in Children)
            if (u is Control c && u is not AutoScrollBar) list.Add(c);
        return list;
    }

    private static double SafeSub(double a, double b) => double.IsInfinity(a) ? a : Math.Max(0, a - b);

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var pad = Padding;
        var availW = _wSet ? _w : availableSize.Width;
        var availH = _hSet ? _h : availableSize.Height;
        var innerW = double.IsInfinity(availW) ? double.PositiveInfinity : Math.Max(0, availW - pad.Horizontal);
        var innerH = double.IsInfinity(availH) ? double.PositiveInfinity : Math.Max(0, availH - pad.Vertical);
        double usedTop = 0, usedBottom = 0, usedLeft = 0, usedRight = 0;
        double contentR = 0, contentB = 0;
        double fillW = 0, fillH = 0, sideH = 0, topW = 0;
        foreach (var c in LayoutChildren())
        {
            if (!c.IsLayoutVisible) continue;
            switch (c.Dock)
            {
                case DockStyle.Top:
                case DockStyle.Bottom:
                {
                    var w = SafeSub(SafeSub(innerW, usedLeft), usedRight);
                    var h = _autoScroll ? double.PositiveInfinity : SafeSub(SafeSub(innerH, usedTop), usedBottom);
                    c.Measure(new WpfSize(w, h));
                    var ch = c.ExplicitOrDesiredHeight;
                    if (c.Dock == DockStyle.Top) usedTop += ch; else usedBottom += ch;
                    topW = Math.Max(topW, c.PreferredLayoutSize().Width);
                    break;
                }
                case DockStyle.Left:
                case DockStyle.Right:
                {
                    var w = SafeSub(SafeSub(innerW, usedLeft), usedRight);
                    c.Measure(new WpfSize(w, double.PositiveInfinity));
                    var cw = c.ExplicitOrDesiredWidth;
                    if (c.Dock == DockStyle.Left) usedLeft += cw; else usedRight += cw;
                    sideH = Math.Max(sideH, c.PreferredLayoutSize().Height);
                    break;
                }
                case DockStyle.Fill:
                {
                    var w = SafeSub(SafeSub(innerW, usedLeft), usedRight);
                    var h = _autoScroll ? double.PositiveInfinity : SafeSub(SafeSub(innerH, usedTop), usedBottom);
                    c.Measure(new WpfSize(w, h));
                    var ps = c.PreferredLayoutSize();
                    fillW = Math.Max(fillW, ps.Width);
                    fillH = Math.Max(fillH, ps.Height);
                    break;
                }
                default:
                {
                    c.Measure(new WpfSize(innerW, double.PositiveInfinity));
                    var sz = c.PreferredLayoutSize();
                    contentR = Math.Max(contentR, c._left + sz.Width + c._margin.Right);
                    contentB = Math.Max(contentB, c._top + sz.Height + c._margin.Bottom);
                    break;
                }
            }
        }
        contentR = Math.Max(contentR, Math.Max(topW, usedLeft + usedRight + fillW));
        contentB = Math.Max(contentB, Math.Max(sideH, usedTop + usedBottom + fillH));
        var pw = _wSet ? _w : contentR + pad.Horizontal;
        var ph = _hSet ? _h : contentB + pad.Vertical;
        if (_autoScroll)
        {
            // A scrolling viewport must not report its content height as desired:
            // WPF arranges oversized children at their desired size and clips them
            // instead of keeping the slot, which leaves the scrollbar with no range.
            if (!double.IsInfinity(availW)) pw = Math.Min(pw, availW);
            if (!double.IsInfinity(availH)) ph = Math.Min(ph, availH);
        }
        return ClampDesired(pw, ph);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        var pad = Padding;
        var innerW = Math.Max(0, finalSize.Width - pad.Horizontal);
        var innerH = Math.Max(0, finalSize.Height - pad.Vertical);
        double contentH = 0;
        if (_autoScroll)
        {
            double dockedH = 0, sideH = 0, fillH = 0;
            foreach (var c in LayoutChildren())
            {
                if (!c.IsLayoutVisible) continue;
                switch (c.Dock)
                {
                    case DockStyle.Top:
                    case DockStyle.Bottom:
                        dockedH += c.ExplicitOrDesiredHeight;
                        break;
                    case DockStyle.Left:
                    case DockStyle.Right:
                        sideH = Math.Max(sideH, c.ExplicitOrDesiredHeight);
                        break;
                    case DockStyle.Fill:
                        fillH = Math.Max(fillH, c.ExplicitOrDesiredHeight);
                        break;
                    default:
                    {
                        double ch = c._hSet ? c._h : c.DesiredSize.Height;
                        contentH = Math.Max(contentH, c._top + ch + c._margin.Bottom);
                        break;
                    }
                }
            }
            contentH = Math.Max(contentH, Math.Max(dockedH + fillH, sideH));
            contentH = Math.Max(contentH, AutoScrollMinSize.Height);
        }
        ApplyAutoScroll(contentH, finalSize);
        var gutter = _autoScroll && _maxScroll > 0.5 ? ScrollbarGutter : 0;
        double rx = pad.Left, ry = pad.Top;
        double rw = Math.Max(0, innerW - gutter), rh = innerH;
        foreach (var c in LayoutChildren())
        {
            if (!c.IsLayoutVisible) continue;
            switch (c.Dock)
            {
                case DockStyle.Top:
                {
                    var h = c.ExplicitOrDesiredHeight;
                    c.Arrange(new WpfRect(rx, ry - _scrollY, rw, h));
                    ry += h;
                    rh = Math.Max(0, rh - h);
                    break;
                }
                case DockStyle.Bottom:
                {
                    var h = c.ExplicitOrDesiredHeight;
                    c.Arrange(new WpfRect(rx, ry + rh - h, rw, h));
                    rh = Math.Max(0, rh - h);
                    break;
                }
                case DockStyle.Left:
                {
                    var w = c.ExplicitOrDesiredWidth;
                    c.Arrange(new WpfRect(rx, ry, w, rh));
                    rx += w;
                    rw = Math.Max(0, rw - w);
                    break;
                }
                case DockStyle.Right:
                {
                    var w = c.ExplicitOrDesiredWidth;
                    c.Arrange(new WpfRect(rx + rw - w, ry, w, rh));
                    rw = Math.Max(0, rw - w);
                    break;
                }
                case DockStyle.Fill:
                {
                    c.Arrange(new WpfRect(rx, ry, rw, rh));
                    rh = 0;
                    break;
                }
                default:
                {
                    var w = c._wSet ? c._w : c.DesiredSize.Width;
                    var h = c._hSet ? c._h : c.DesiredSize.Height;
                    c.Arrange(new WpfRect(pad.Left + c._left - _scrollX, pad.Top + c._top - _scrollY, w, h));
                    break;
                }
            }
        }
        UpdateScrollBar(finalSize, contentH);
        return finalSize;
    }

    protected double ScrollYOffset => _scrollY;

    protected void ApplyAutoScroll(double contentH, WpfSize finalSize)
    {
        if (!_autoScroll)
        {
            _scrollY = 0;
            _scrollX = 0;
            _maxScroll = 0;
            return;
        }
        _maxScroll = Math.Max(0, contentH + Padding.Top + Padding.Bottom - finalSize.Height);
        _scrollY = Math.Clamp(_scrollY, 0, _maxScroll);
    }

    protected void UpdateScrollBar(WpfSize finalSize, double contentH)
    {
        if (!_autoScroll || _maxScroll <= 0.5)
        {
            if (_vbar != null) _vbar.Visibility = Visibility.Collapsed;
            return;
        }
        if (_vbar == null)
        {
            _vbar = new AutoScrollBar(this);
            Children.Add(_vbar);
        }
        _vbar.Visibility = Visibility.Visible;
        _vbar.SetState(finalSize.Height, contentH + Padding.Vertical, _scrollY, _maxScroll);
        var barSize = new WpfSize(ScrollbarGutter, finalSize.Height);
        _vbar.Measure(barSize);
        _vbar.Arrange(new WpfRect(Math.Max(0, finalSize.Width - ScrollbarGutter), 0, ScrollbarGutter, finalSize.Height));
    }

    internal void ScrollFromBar(double value)
    {
        _scrollY = Math.Clamp(value, 0, _maxScroll);
        InvalidateArrange();
    }

    public void ScrollTo(int offsetY)
    {
        _scrollY = Math.Clamp(offsetY, 0, _maxScroll);
        InvalidateArrange();
        if (_vbar != null) _vbar.InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_autoScroll && _maxScroll > 0)
        {
            ScrollTo((int)Math.Round(_scrollY - Math.Sign(e.Delta) * 56));
            e.Handled = true;
            return;
        }
        base.OnMouseWheel(e);
    }
}

internal sealed class AutoScrollBar : Control
{
    private readonly Panel _panel;
    private double _viewH = 1, _contentH = 1, _value, _max = 1;

    public AutoScrollBar(Panel panel)
    {
        _panel = panel;
        Focusable = false;
    }

    public void SetState(double viewH, double contentH, double value, double max)
    {
        _viewH = viewH;
        _contentH = contentH;
        _value = value;
        _max = Math.Max(1e-6, max);
        InvalidateVisual();
    }

    private void Thumb(out double top, out double h)
    {
        var view = ActualHeight > 0 ? ActualHeight : _viewH;
        h = Math.Max(26, view * Math.Min(1, _viewH / Math.Max(1, _contentH)));
        top = (view - h) * Math.Clamp(_value / _max, 0, 1);
    }

    protected override void OnPaint(UiGraphics g)
    {
        Thumb(out var top, out var h);
        var w = ActualWidth;
        using var track = new SolidBrush(Color.FromArgb(28, 128, 128, 128));
        using var thumb = new SolidBrush(Color.FromArgb(120, 128, 128, 128));
        ChromeStyle.Fill(g, new RectangleF((float)(w / 2 - 2), 2, 4, (float)Math.Max(0, ActualHeight - 4)), 2, track);
        ChromeStyle.Fill(g, new RectangleF((float)(w / 2 - 3.5), (float)top + 1, 7, (float)Math.Max(8, h - 2)), 3.5f, thumb);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Thumb(out var top, out var h);
        if (e.Y >= top && e.Y <= top + h)
        {
            Capture = true;
            CaptureOffset = e.Y - top;
        }
        else
        {
            var view = Math.Max(1, ActualHeight);
            _panel.ScrollFromBar(_value + (e.Y < top ? -1 : 1) * _viewH * 0.85);
            var _ = view;
        }
    }

    private double CaptureOffset { get; set; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Capture) return;
        Thumb(out var top, out var h);
        var view = Math.Max(1, ActualHeight);
        var range = Math.Max(1, view - h);
        var newTop = Math.Clamp(e.Y - CaptureOffset, 0, range);
        _panel.ScrollFromBar(newTop / range * _max);
        _value = newTop / range * _max;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Capture = false;
    }
}

public class UserControl : Panel
{
}

public sealed class TableLayoutControlCollection : ControlCollection
{
    private readonly TableLayoutPanel _tlp;

    internal TableLayoutControlCollection(TableLayoutPanel owner) : base(owner) => _tlp = owner;

    public void Add(Control control, int column, int row)
    {
        Add(control);
        _tlp.SetCell(control, column, row);
    }

    public override void Add(Control value)
    {
        if (value != null && IndexOf(value) < 0) _tlp.SetCell(value, 0, _tlp.NextAutoRow());
        // Record the cell before the base Add triggers layout invalidation.
        base.Add(value);
    }

    public override void Remove(Control value)
    {
        _tlp.ClearCell(value);
        base.Remove(value);
    }

    public override void Clear()
    {
        _tlp.ClearCells();
        base.Clear();
    }
}

public class TableLayoutPanel : Panel
{
    private readonly List<ColumnStyle> _columnStyles = new();
    private readonly List<RowStyle> _rowStyles = new();
    private readonly Dictionary<Control, (int Col, int Row)> _cells = new();
    private readonly Dictionary<Control, int> _colSpans = new();
    private readonly Dictionary<Control, int> _rowSpans = new();
    private int _columnCount, _rowCount;

    protected override ControlCollection CreateControlCollection() => new TableLayoutControlCollection(this);

    public new TableLayoutControlCollection Controls => (TableLayoutControlCollection)base.Controls;

    public int ColumnCount { get => _columnCount; set => _columnCount = value; }

    public int RowCount { get => _rowCount; set => _rowCount = value; }

    public List<ColumnStyle> ColumnStyles => _columnStyles;

    public List<RowStyle> RowStyles => _rowStyles;

    internal void SetCell(Control c, int col, int row) => _cells[c] = (col, row);

    internal void ClearCell(Control c)
    {
        _cells.Remove(c);
        _colSpans.Remove(c);
        _rowSpans.Remove(c);
    }

    internal void ClearCells()
    {
        _cells.Clear();
        _colSpans.Clear();
        _rowSpans.Clear();
    }

    internal int NextAutoRow()
    {
        var max = -1;
        foreach (var v in _cells.Values) if (v.Row > max) max = v.Row;
        return max + 1;
    }

    public void SetColumnSpan(Control c, int span)
    {
        if (span <= 1) _colSpans.Remove(c);
        else _colSpans[c] = span;
        InvalidateMeasure();
        InvalidateParentLayout();
    }

    public void SetRowSpan(Control c, int span)
    {
        if (span <= 1) _rowSpans.Remove(c);
        else _rowSpans[c] = span;
        InvalidateMeasure();
        InvalidateParentLayout();
    }

    public int GetColumnSpan(Control c) => _colSpans.TryGetValue(c, out var s) ? s : 1;

    public int GetRowSpan(Control c) => _rowSpans.TryGetValue(c, out var s) ? s : 1;

    private int EffectiveColumns()
    {
        var n = Math.Max(_columnCount, _columnStyles.Count);
        foreach (var v in _cells.Values) n = Math.Max(n, v.Col + 1);
        return Math.Max(1, n);
    }

    private int EffectiveRows()
    {
        var n = Math.Max(_rowCount, _rowStyles.Count);
        foreach (var v in _cells.Values) n = Math.Max(n, v.Row + 1);
        return Math.Max(1, n);
    }

    private SizeType ColType(int i) => i < _columnStyles.Count ? _columnStyles[i].SizeType : SizeType.AutoSize;

    private SizeType RowType(int i) => i < _rowStyles.Count ? _rowStyles[i].SizeType : SizeType.AutoSize;

    private readonly struct ColPlan
    {
        public readonly int Cols, Rows;
        public readonly double[] ColW, RowH;
        public readonly bool[] ColPct, RowPct;
        public ColPlan(int cols, int rows, double[] cw, double[] rh, bool[] cp, bool[] rp)
        {
            Cols = cols; Rows = rows; ColW = cw; RowH = rh; ColPct = cp; RowPct = rp;
        }
    }

    private ColPlan Plan(bool deferPercentColumns = false)
    {
        var cols = EffectiveColumns();
        var rows = EffectiveRows();
        var colW = new double[cols];
        var rowH = new double[rows];
        var colPct = new bool[cols];
        var rowPct = new bool[rows];
        for (var i = 0; i < cols; i++)
        {
            var t = ColType(i);
            if (t == SizeType.Absolute) colW[i] = i < _columnStyles.Count ? _columnStyles[i].Width : 0;
            else if (t == SizeType.Percent) colPct[i] = true;
        }
        for (var i = 0; i < rows; i++)
        {
            var t = RowType(i);
            if (t == SizeType.Absolute) rowH[i] = i < _rowStyles.Count ? _rowStyles[i].Height : 0;
            else if (t == SizeType.Percent) rowPct[i] = true;
        }
        foreach (var (c, cell) in _cells)
        {
            if (!c.IsLayoutVisible) continue;
            var col = Math.Clamp(cell.Col, 0, cols - 1);
            var row = Math.Clamp(cell.Row, 0, rows - 1);
            var colEnd = Math.Min(cols, col + GetColumnSpan(c));
            var rowEnd = Math.Min(rows, row + GetRowSpan(c));
            if (deferPercentColumns && colEnd - col == 1 && colPct[col]) continue;
            c.Measure(new WpfSize(double.PositiveInfinity, double.PositiveInfinity));
            var sz = c.PreferredLayoutSize();
            // Natural sizes for every column/row: ArrangeOverride re-distributes
            // percent tracks over the final size, while this natural size is what
            // sizes an AutoSize dialog.
            var needW = sz.Width + c._margin.Horizontal;
            var needH = sz.Height + c._margin.Vertical;
            if (colEnd - col == 1)
            {
                colW[col] = Math.Max(colW[col], needW);
            }
            else
            {
                double have = 0;
                for (var i = col; i < colEnd; i++) have += colW[i];
                if (needW > have) colW[colEnd - 1] += needW - have;
            }
            if (rowEnd - row == 1)
            {
                rowH[row] = Math.Max(rowH[row], needH);
            }
            else
            {
                double have = 0;
                for (var i = row; i < rowEnd; i++) have += rowH[i];
                if (needH > have) rowH[rowEnd - 1] += needH - have;
            }
        }
        return new ColPlan(cols, rows, colW, rowH, colPct, rowPct);
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var pad = Padding;
        var plan = Plan();
        double naturalW = 0, naturalH = 0;
        for (var i = 0; i < plan.Cols; i++) naturalW += plan.ColW[i];
        for (var i = 0; i < plan.Rows; i++) naturalH += plan.RowH[i];
        naturalW += pad.Horizontal;
        naturalH += pad.Vertical;
        var w = naturalW;
        var h = naturalH;
        var hasPercentColumns = plan.ColPct.Any(p => p);
        if (hasPercentColumns && !_wSet && !double.IsInfinity(availableSize.Width) && !double.IsNaN(availableSize.Width))
        {
            ResolvePercentColumns(plan, Math.Max(0, availableSize.Width - pad.Horizontal));
            RemeasureAutoRows(plan);
            if (plan.RowPct.Any(p => p))
            {
                if (!double.IsInfinity(availableSize.Height) && !double.IsNaN(availableSize.Height))
                {
                    ResolvePercentRows(plan, Math.Max(0, availableSize.Height - pad.Vertical));
                    ConstrainPercentRowCells(plan);
                }
                else
                {
                    RemeasurePercentRowsNatural(plan);
                }
            }
            double plannedW = 0, plannedH = pad.Vertical;
            for (var i = 0; i < plan.Cols; i++) plannedW += plan.ColW[i];
            for (var i = 0; i < plan.Rows; i++) plannedH += plan.RowH[i];
            if (naturalW > availableSize.Width)
            {
                w = Math.Min(plannedW + pad.Horizontal, availableSize.Width);
                h = plannedH;
                if (!double.IsInfinity(availableSize.Height) && !double.IsNaN(availableSize.Height))
                    h = Math.Min(h, availableSize.Height);
            }
            else
            {
                // Keep reporting the natural width for auto-sized containers, but leave
                // percent-column cells measured at the column widths their arrange will use.
                w = naturalW;
                h = plannedH;
            }
        }
        if (_wSet) w = _w;
        if (_hSet) h = _h;
        return ClampDesired(w, h);
    }

    private void ResolvePercentColumns(ColPlan plan, double innerW)
    {
        double fixedW = 0, pctTotal = 0;
        for (var i = 0; i < plan.Cols; i++)
        {
            if (plan.ColPct[i]) pctTotal += i < _columnStyles.Count ? Math.Max(0, _columnStyles[i].Width) : 100;
            else fixedW += plan.ColW[i];
        }
        if (pctTotal <= 0) return;
        var remaining = Math.Max(0, innerW - fixedW);
        for (var i = 0; i < plan.Cols; i++)
            if (plan.ColPct[i])
                plan.ColW[i] = remaining * ((i < _columnStyles.Count ? Math.Max(0, _columnStyles[i].Width) : 100) / pctTotal);
    }

    private void ResolvePercentRows(ColPlan plan, double innerH)
    {
        double fixedH = 0, pctTotal = 0;
        for (var i = 0; i < plan.Rows; i++)
        {
            if (plan.RowPct[i]) pctTotal += i < _rowStyles.Count ? Math.Max(0, _rowStyles[i].Height) : 100;
            else fixedH += plan.RowH[i];
        }
        if (pctTotal <= 0) return;
        var remaining = Math.Max(0, innerH - fixedH);
        for (var i = 0; i < plan.Rows; i++)
            if (plan.RowPct[i])
                plan.RowH[i] = remaining * ((i < _rowStyles.Count ? Math.Max(0, _rowStyles[i].Height) : 100) / pctTotal);
    }

    // Wrapping children in percent columns must be measured at the width the track gets:
    // measuring them with infinity makes a single long line report its full unwrapped width
    // (and a grid inside a fixed-width card then stretches WPF's arrange slot past the card).
    private void RemeasureAutoRows(ColPlan plan)
    {
        foreach (var (c, cell) in _cells)
        {
            if (!c.IsLayoutVisible) continue;
            var col = Math.Clamp(cell.Col, 0, plan.Cols - 1);
            var row = Math.Clamp(cell.Row, 0, plan.Rows - 1);
            var colEnd = Math.Min(plan.Cols, col + GetColumnSpan(c));
            var rowEnd = Math.Min(plan.Rows, row + GetRowSpan(c));
            var inPercentColumn = false;
            double cellW = 0;
            for (var i = col; i < colEnd; i++)
            {
                cellW += plan.ColW[i];
                if (plan.ColPct[i]) inPercentColumn = true;
            }
            if (!inPercentColumn) continue;
            var inPercentRow = false;
            for (var i = row; i < rowEnd; i++)
                if (plan.RowPct[i]) inPercentRow = true;
            if (inPercentRow) continue;
            c.Measure(new WpfSize(Math.Max(0, cellW - c._margin.Horizontal), double.PositiveInfinity));
            var needH = c.PreferredLayoutSize().Height + c._margin.Vertical;
            if (rowEnd - row == 1)
            {
                plan.RowH[row] = Math.Max(plan.RowH[row], needH);
                continue;
            }
            double have = 0;
            var lastAuto = -1;
            for (var i = row; i < rowEnd; i++)
            {
                if (plan.RowPct[i]) continue;
                have += plan.RowH[i];
                lastAuto = i;
            }
            if (lastAuto >= 0 && needH > have) plan.RowH[lastAuto] += needH - have;
        }
    }

    // Height-unconstrained grids (AutoSize containers) distribute the wrapped content height over percent rows.
    private void RemeasurePercentRowsNatural(ColPlan plan)
    {
        foreach (var (c, cell) in _cells)
        {
            if (!c.IsLayoutVisible) continue;
            var col = Math.Clamp(cell.Col, 0, plan.Cols - 1);
            var row = Math.Clamp(cell.Row, 0, plan.Rows - 1);
            var colEnd = Math.Min(plan.Cols, col + GetColumnSpan(c));
            var rowEnd = Math.Min(plan.Rows, row + GetRowSpan(c));
            var inPercentColumn = false;
            double cellW = 0;
            for (var i = col; i < colEnd; i++)
            {
                cellW += plan.ColW[i];
                if (plan.ColPct[i]) inPercentColumn = true;
            }
            if (!inPercentColumn) continue;
            var hasPercentRow = false;
            for (var i = row; i < rowEnd; i++)
                if (plan.RowPct[i]) hasPercentRow = true;
            if (!hasPercentRow) continue;
            c.Measure(new WpfSize(Math.Max(0, cellW - c._margin.Horizontal), double.PositiveInfinity));
            var needH = c.PreferredLayoutSize().Height + c._margin.Vertical;
            double fixedH = 0, pctTotal = 0;
            for (var i = row; i < rowEnd; i++)
            {
                if (plan.RowPct[i]) pctTotal += i < _rowStyles.Count ? Math.Max(0, _rowStyles[i].Height) : 100;
                else fixedH += plan.RowH[i];
            }
            var extra = needH - fixedH;
            if (pctTotal <= 0 || extra <= 0) continue;
            for (var i = row; i < rowEnd; i++)
            {
                if (!plan.RowPct[i]) continue;
                var weight = i < _rowStyles.Count ? Math.Max(0, _rowStyles[i].Height) : 100;
                plan.RowH[i] = Math.Max(plan.RowH[i], extra * (weight / pctTotal));
            }
        }
    }

    // A stretched WPF child is arranged at its DesiredSize when that exceeds its slot, so
    // children in percent rows have to be re-measured against the resolved row height.
    private void ConstrainPercentRowCells(ColPlan plan)
    {
        foreach (var (c, cell) in _cells)
        {
            if (!c.IsLayoutVisible) continue;
            var col = Math.Clamp(cell.Col, 0, plan.Cols - 1);
            var row = Math.Clamp(cell.Row, 0, plan.Rows - 1);
            var colEnd = Math.Min(plan.Cols, col + GetColumnSpan(c));
            var rowEnd = Math.Min(plan.Rows, row + GetRowSpan(c));
            var inPercentColumn = false;
            double cellW = 0;
            for (var i = col; i < colEnd; i++)
            {
                cellW += plan.ColW[i];
                if (plan.ColPct[i]) inPercentColumn = true;
            }
            if (!inPercentColumn) continue;
            var hasPercentRow = false;
            double cellH = 0;
            for (var i = row; i < rowEnd; i++)
            {
                cellH += plan.RowH[i];
                if (plan.RowPct[i]) hasPercentRow = true;
            }
            if (!hasPercentRow) continue;
            c.Measure(new WpfSize(Math.Max(0, cellW - c._margin.Horizontal), Math.Max(0, cellH - c._margin.Vertical)));
        }
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        var pad = Padding;
        var innerW = Math.Max(0, finalSize.Width - pad.Horizontal);
        var innerH = Math.Max(0, finalSize.Height - pad.Vertical);
        var plan = Plan(deferPercentColumns: true);
        var colW = plan.ColW;
        var rowH = plan.RowH;
        if (plan.ColPct.Any(p => p))
        {
            ResolvePercentColumns(plan, innerW);
            RemeasureAutoRows(plan);
        }
        ResolvePercentRows(plan, innerH);
        if (plan.ColPct.Any(p => p) && plan.RowPct.Any(p => p))
            ConstrainPercentRowCells(plan);
        var colX = new double[plan.Cols + 1];
        for (var i = 0; i < plan.Cols; i++) colX[i + 1] = colX[i] + colW[i];
        var rowY = new double[plan.Rows + 1];
        for (var i = 0; i < plan.Rows; i++) rowY[i + 1] = rowY[i] + rowH[i];

        foreach (var (c, cell) in _cells)
        {
            if (!c.IsLayoutVisible) continue;
            var col = Math.Clamp(cell.Col, 0, plan.Cols - 1);
            var row = Math.Clamp(cell.Row, 0, plan.Rows - 1);
            var colEnd = Math.Min(plan.Cols, col + GetColumnSpan(c));
            var rowEnd = Math.Min(plan.Rows, row + GetRowSpan(c));
            var cellX = pad.Left + colX[col];
            var cellY = pad.Top + rowY[row];
            var cellW = colX[colEnd] - colX[col];
            var cellH = rowY[rowEnd] - rowY[row];
            var x = cellX + c._margin.Left;
            var y = cellY + c._margin.Top;
            var w = Math.Max(0, cellW - c._margin.Horizontal);
            var h = Math.Max(0, cellH - c._margin.Vertical);
            var sz = c.PreferredLayoutSize();
            switch (c.Dock)
            {
                case DockStyle.Top:
                    c.Arrange(new WpfRect(x, y, w, sz.Height));
                    break;
                case DockStyle.Bottom:
                    c.Arrange(new WpfRect(x, y + h - sz.Height, w, sz.Height));
                    break;
                case DockStyle.Left:
                    c.Arrange(new WpfRect(x, y, sz.Width, h));
                    break;
                case DockStyle.Right:
                    c.Arrange(new WpfRect(x + w - sz.Width, y, sz.Width, h));
                    break;
                case DockStyle.Fill:
                    c.Arrange(new WpfRect(x, y, w, h));
                    break;
                default:
                {
                    var cw = c._wSet ? c._w : Math.Min(sz.Width, w);
                    var ch = c._hSet ? c._h : Math.Min(sz.Height, h);
                    double cx = x, cy = y;
                    if ((c.Anchor & AnchorStyles.Right) != 0 && (c.Anchor & AnchorStyles.Left) == 0) cx = x + w - cw;
                    if ((c.Anchor & AnchorStyles.Bottom) != 0 && (c.Anchor & AnchorStyles.Top) == 0) cy = y + h - ch;
                    c.Arrange(new WpfRect(cx, cy, cw, ch));
                    break;
                }
            }
        }
        return finalSize;
    }
}

public class FlowLayoutPanel : Panel
{
    public WfFlowDirection FlowDirection { get; set; } = WfFlowDirection.LeftToRight;

    public bool WrapContents { get; set; } = true;

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var pad = Padding;
        var availW = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width - pad.Horizontal);
        double totalW = 0, totalH = 0, lineW = 0, lineH = 0;
        var vertical = FlowDirection is WfFlowDirection.TopDown or WfFlowDirection.BottomUp;
        // Flow layout follows the WinForms Controls collection order; the raw WPF child
        // list is its reverse (index 0 is the topmost z-order child).
        foreach (var c in Controls.WinFormsOrder())
        {
            if (!c.IsLayoutVisible) continue;
            c.Measure(new WpfSize(double.PositiveInfinity, double.PositiveInfinity));
            var sz = c.PreferredLayoutSize();
            var cw = sz.Width + c._margin.Horizontal;
            var ch = sz.Height + c._margin.Vertical;
            if (vertical)
            {
                lineW = Math.Max(lineW, cw);
                lineH += ch;
            }
            else
            {
                if (WrapContents && !double.IsInfinity(availW) && lineW > 0 && lineW + cw > availW + 0.01)
                {
                    totalW = Math.Max(totalW, lineW);
                    totalH += lineH;
                    lineW = 0;
                    lineH = 0;
                }
                lineW += cw;
                lineH = Math.Max(lineH, ch);
            }
        }
        if (vertical)
        {
            totalW = lineW;
            totalH = lineH;
        }
        else
        {
            totalW = Math.Max(totalW, lineW);
            totalH += lineH;
        }
        var pw = _wSet ? _w : totalW + pad.Horizontal;
        var ph = _hSet ? _h : totalH + pad.Vertical;
        return ClampDesired(pw, ph);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        var pad = Padding;
        var innerW = Math.Max(0, finalSize.Width - pad.Horizontal);
        var children = Controls.WinFormsOrder().Where(c => c.IsLayoutVisible).ToList();
        var vertical = FlowDirection is WfFlowDirection.TopDown or WfFlowDirection.BottomUp;
        // Natural content height (same line wrapping as MeasureOverride) for AutoScroll.
        double contentH = 0;
        if (vertical)
        {
            foreach (var c in children)
            {
                var sz = c.PreferredLayoutSize();
                contentH += sz.Height + c.Margin.Vertical;
            }
        }
        else
        {
            double lineW = 0, lineH = 0;
            foreach (var c in children)
            {
                var sz = c.PreferredLayoutSize();
                var cw = sz.Width + c.Margin.Horizontal;
                var ch = sz.Height + c.Margin.Vertical;
                if (WrapContents && lineW > 0 && lineW + cw > innerW + 0.01)
                {
                    contentH += lineH;
                    lineW = 0;
                    lineH = 0;
                }
                lineW += cw;
                lineH = Math.Max(lineH, ch);
            }
            contentH += lineH;
        }
        if (AutoScroll) contentH = Math.Max(contentH, AutoScrollMinSize.Height);
        ApplyAutoScroll(contentH, finalSize);
        var scrollY = ScrollYOffset;
        switch (FlowDirection)
        {
            case WfFlowDirection.RightToLeft:
            {
                var right = finalSize.Width - pad.Right;
                var y = (double)pad.Top - scrollY;
                double lineH = 0;
                var startRight = right;
                foreach (var c in children)
                {
                    var sz = c.PreferredLayoutSize();
                    var m = c.Margin;
                    var cw = sz.Width + m.Horizontal;
                    var ch = sz.Height + m.Vertical;
                    if (WrapContents && right < startRight - 0.01 && right - cw < startRight - innerW - 0.01)
                    {
                        right = startRight;
                        y += lineH;
                        lineH = 0;
                    }
                    c.Arrange(new WpfRect(right - cw + m.Left, y + m.Top, sz.Width, sz.Height));
                    right -= cw;
                    lineH = Math.Max(lineH, ch);
                }
                break;
            }
            case WfFlowDirection.TopDown:
            {
                var x = (double)pad.Left;
                var y = (double)pad.Top - scrollY;
                foreach (var c in children)
                {
                    var sz = c.PreferredLayoutSize();
                    var m = c.Margin;
                    c.Arrange(new WpfRect(x + m.Left, y + m.Top, sz.Width, sz.Height));
                    y += sz.Height + m.Vertical;
                }
                break;
            }
            default:
            {
                var x = (double)pad.Left;
                var y = (double)pad.Top - scrollY;
                double lineH = 0;
                var startX = x;
                foreach (var c in children)
                {
                    var sz = c.PreferredLayoutSize();
                    var m = c.Margin;
                    var cw = sz.Width + m.Horizontal;
                    var ch = sz.Height + m.Vertical;
                    if (WrapContents && x > startX + 0.01 && x + cw > startX + innerW + 0.01)
                    {
                        x = startX;
                        y += lineH;
                        lineH = 0;
                    }
                    c.Arrange(new WpfRect(x + m.Left, y + m.Top, sz.Width, sz.Height));
                    x += cw;
                    lineH = Math.Max(lineH, ch);
                }
                break;
            }
        }
        UpdateScrollBar(finalSize, contentH);
        return finalSize;
    }
}
}
