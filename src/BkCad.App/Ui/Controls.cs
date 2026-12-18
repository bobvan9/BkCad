using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BkCad.App.Chrome;
using BkCad.App.Ui;

namespace System.Windows.Forms
{
using Color = System.Drawing.Color;
using Pen = System.Drawing.Pen;
using FontFamily = System.Drawing.FontFamily;
using HorizontalAlignment = System.Windows.Forms.HorizontalAlignment;
using HAlign = System.Windows.Forms.HorizontalAlignment;
using Image = System.Drawing.Image;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;
using WpfPopup = System.Windows.Controls.Primitives.Popup;
using WpfSize = System.Windows.Size;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfTextBlock = System.Windows.Controls.TextBlock;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfVerticalAlignment = System.Windows.VerticalAlignment;
using WpfVisibility = System.Windows.Visibility;
using WpfTextWrapping = System.Windows.TextWrapping;
using WpfScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;
using Font = System.Drawing.Font;
using Brush = System.Drawing.Brush;
using SolidBrush = System.Drawing.SolidBrush;
using ContentAlignment = System.Drawing.ContentAlignment;
internal static class UiImages
{
    private static readonly ConditionalWeakTable<Image, BitmapSource> Cache = new();

    public static BitmapSource? ToSource(Image? img)
    {
        if (img == null) return null;
        if (Cache.TryGetValue(img, out var src)) return src;
        try
        {
            using var ms = new MemoryStream();
            img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            Cache.AddOrUpdate(img, bmp);
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}

internal static class ControlText
{
    public static WpfSize Measure(string text, Font font)
    {
        if (string.IsNullOrEmpty(text)) return new WpfSize(0, 0);
        var ft = WpfText.Make(text, font, Color.Black, 1.0, false, false, 0);
        return new WpfSize(Math.Ceiling(ft.WidthIncludingTrailingWhitespace), Math.Ceiling(ft.Height));
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (int)Math.Round(a.A + (b.A - a.A) * t),
        (int)Math.Round(a.R + (b.R - a.R) * t),
        (int)Math.Round(a.G + (b.G - a.G) * t),
        (int)Math.Round(a.B + (b.B - a.B) * t));
}

/// <summary>A single- or multi-line text label.</summary>
public class Label : Control
{
    public bool AutoEllipsis { get; set; }

    private ContentAlignment _textAlign = ContentAlignment.MiddleLeft;
    private string _text = "";

    public Label()
    {
        Focusable = false;
        TabStop = false;
    }

    public override string Text
    {
        get => _text;
        set
        {
            value ??= "";
            if (_text == value) return;
            _text = value;
            InvalidateMeasure();
            InvalidateParentLayout();
            InvalidateVisual();
        }
    }

    public ContentAlignment TextAlign
    {
        get => _textAlign;
        set { _textAlign = value; InvalidateVisual(); }
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var pad = Padding;
        var font = Font;
        double textW, textH;
        if (MaximumSize.Width > 0)
        {
            var maxText = Math.Max(1, MaximumSize.Width - pad.Horizontal);
            var ft = WpfText.Make(_text, font, Color.Black, 1.0, true, false, maxText);
            textW = Math.Min(maxText, Math.Ceiling(ft.WidthIncludingTrailingWhitespace));
            textH = Math.Ceiling(ft.Height);
        }
        else
        {
            var sz = ControlText.Measure(_text, font);
            textW = sz.Width;
            textH = sz.Height;
        }
        var w = _wSet ? _w : textW + pad.Horizontal;
        var h = _hSet ? _h : textH + pad.Vertical;
        return ClampDesired(w, h);
    }

    protected override void OnPaint(UiGraphics g)
    {
        base.OnPaint(g);
        if (string.IsNullOrEmpty(_text)) return;
        var pad = Padding;
        var r = new RectangleF(pad.Left, pad.Top, Math.Max(0, (float)ActualWidth - pad.Horizontal), Math.Max(0, (float)ActualHeight - pad.Vertical));
        if (r.Width <= 0) return;
        var wrap = MaximumSize.Width > 0;
        ChromeStyle.Text(g, _text, Font, ForeColor, r, _textAlign, wrap, !AutoSize || wrap);
    }
}

public sealed class FlatButtonAppearance
{
    public int BorderSize { get; set; } = 1;
    public Color BorderColor { get; set; } = Color.Empty;
    public Color MouseOverBackColor { get; set; } = Color.Empty;
    public Color MouseDownBackColor { get; set; } = Color.Empty;
    public Color CheckedBackColor { get; set; } = Color.Empty;
    public Color BackColor { get; set; } = Color.Empty;
}

public class Button : Control
{
    private string _text = "";
    private bool _hot, _down;
    private ContentAlignment _textAlign = ContentAlignment.MiddleCenter;
    private ContentAlignment _imageAlign = ContentAlignment.MiddleCenter;

    public Button()
    {
        TabStop = true;
    }

    public override string Text
    {
        get => _text;
        set
        {
            value ??= "";
            if (_text == value) return;
            _text = value;
            InvalidateMeasure();
            InvalidateParentLayout();
            InvalidateVisual();
        }
    }

    public ContentAlignment TextAlign { get => _textAlign; set { _textAlign = value; InvalidateVisual(); } }

    public ContentAlignment ImageAlign { get => _imageAlign; set { _imageAlign = value; InvalidateVisual(); } }

    public Image? Image { get; set; }

    /// <summary>Paints the image slot as vectors (no bitmap) when set, in the given strip-sized box;
    /// ImagePaintSize is the slot's nominal CSS size.</summary>
    public Action<UiGraphics, RectangleF>? ImagePaint { get; set; }

    public Size ImagePaintSize { get; set; } = new(14, 14);

    public TextImageRelation TextImageRelation { get; set; } = TextImageRelation.Overlay;

    public ImageList? ImageList { get; set; }

    public int ImageIndex { get; set; } = -1;

    public FlatStyle FlatStyle { get; set; } = FlatStyle.Standard;

    public FlatButtonAppearance FlatAppearance { get; } = new();

    public bool UseVisualStyleBackColor { get; set; }

    public DialogResult DialogResult { get; set; } = DialogResult.None;

    public void PerformClick()
    {
        if (!IsEnabled || !Visible) return;
        OnClick(EventArgs.Empty);
        if (DialogResult != DialogResult.None)
        {
            var form = FindForm();
            if (form is { IsModal: true }) form.DialogResult = DialogResult;
        }
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var font = Font;
        var textSz = ControlText.Measure(_text, font);
        double iw = 0, ih = 0;
        if (Image != null)
        {
            iw = Image.Width;
            ih = Image.Height;
        }
        else if (ImagePaint != null)
        {
            iw = ImagePaintSize.Width;
            ih = ImagePaintSize.Height;
        }
        var pad = Padding;
        var contentW = iw > 0 && textSz.Width > 0 ? iw + 6 + textSz.Width : Math.Max(textSz.Width, iw);
        var contentH = Math.Max(textSz.Height, ih);
        var w = _wSet ? _w : Math.Max(24, contentW + pad.Horizontal + 12);
        var h = _hSet ? _h : Math.Max(24, contentH + pad.Vertical + 5);
        return ClampDesired(w, h);
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        var fill = BackColor;
        if (fill.A == 0) fill = t.BgElev;
        var fg = ForeColor;
        var fa = FlatAppearance;
        var border = fa.BorderColor.A > 0 ? fa.BorderColor : t.Border;
        if (!IsEnabled)
        {
            fg = t.FgFaint;
        }
        else if (_down)
        {
            fill = fa.MouseDownBackColor.A > 0 ? fa.MouseDownBackColor : t.BgActive;
        }
        else if (_hot)
        {
            fill = fa.MouseOverBackColor.A > 0 ? fa.MouseOverBackColor : t.BgHover;
        }
        using (var b = new SolidBrush(fill)) g.FillRectangle(b, 0, 0, w, h);
        var bs = Math.Max(0, fa.BorderSize);
        if (bs > 0)
        {
            using var pen = new Pen(border, bs);
            g.DrawRectangle(pen, bs / 2f, bs / 2f, Math.Max(0, w - bs), Math.Max(0, h - bs));
        }
        var pad = Padding;
        var inner = new RectangleF(pad.Left + bs, pad.Top + bs, Math.Max(0, w - pad.Horizontal - 2 * bs), Math.Max(0, h - pad.Vertical - 2 * bs));
        var img = UiImages.ToSource(Image);
        var hasText = !string.IsNullOrEmpty(_text);
        var font = Font;
        var textRect = inner;
        if (img != null || ImagePaint != null)
        {
            double iw, ih;
            if (img != null)
            {
                iw = img.PixelWidth * 96.0 / img.DpiX;
                ih = img.PixelHeight * 96.0 / img.DpiY;
            }
            else
            {
                iw = Math.Max(0, ImagePaintSize.Width);
                ih = Math.Max(0, ImagePaintSize.Height);
            }
            if (iw > inner.Width) { ih *= inner.Width / iw; iw = inner.Width; }
            if (ih > inner.Height) { iw *= inner.Height / ih; ih = inner.Height; }
            double ix = inner.X, iy = inner.Y;
            if (_imageAlign is ContentAlignment.MiddleLeft or ContentAlignment.MiddleCenter or ContentAlignment.MiddleRight) iy = inner.Y + (inner.Height - ih) / 2;
            if (_imageAlign is ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight) iy = inner.Bottom - ih;
            if (_imageAlign is ContentAlignment.MiddleCenter or ContentAlignment.TopCenter or ContentAlignment.BottomCenter) ix = inner.X + (inner.Width - iw) / 2;
            if (_imageAlign is ContentAlignment.MiddleRight or ContentAlignment.TopRight or ContentAlignment.BottomRight) ix = inner.Right - iw;
            if (img != null) g.DrawImage(img, (float)ix, (float)iy, (float)iw, (float)ih);
            else ImagePaint!(g, new RectangleF((float)ix, (float)iy, (float)iw, (float)ih));
            if (hasText)
            {
                var leftUsed = ix + iw + 6 - inner.X;
                textRect = new RectangleF((float)(inner.X + leftUsed), inner.Y, Math.Max(0, (float)(inner.Width - leftUsed)), inner.Height);
                ChromeStyle.Text(g, _text, font, fg, textRect, ContentAlignment.MiddleLeft, false, true);
                return;
            }
        }
        if (hasText)
            ChromeStyle.Text(g, _text, font, fg, textRect, _textAlign, false, true);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!IsEnabled) return;
        _hot = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_hot && !_down) return;
        _hot = false;
        _down = false;
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _down = true;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var wasDown = _down;
        _down = false;
        InvalidateVisual();
        if (wasDown && e.X >= 0 && e.Y >= 0 && e.X < ActualWidth && e.Y < ActualHeight)
            PerformClick();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            PerformClick();
            e.Handled = true;
        }
    }

    public void NotifyAppearanceChanged() => InvalidateVisual();

    public void SetHot(bool hot)
    {
        _hot = hot;
        InvalidateVisual();
    }

    public void SetDown(bool down)
    {
        _down = down;
        InvalidateVisual();
    }
}

/// <summary>Marker class kept for API compatibility; ImageList is not used by the WPF port.</summary>
public sealed class ImageList : IDisposable
{
    public int ImageSize { get; set; } = 16;
    public void Dispose() { }
}

public abstract class ButtonBase : Button
{
}

public class CheckBox : ButtonBase
{
    private bool _checked;
    private bool _hot;

    public event EventHandler? CheckedChanged;

    public CheckBox()
    {
        TabStop = true;
    }

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            OnCheckedChanged(EventArgs.Empty);
            InvalidateVisual();
        }
    }

    public bool AutoCheck { get; set; } = true;

    public event EventHandler<EventArgs>? AppearanceChanged;

    protected virtual void OnCheckedChanged(EventArgs e) => CheckedChanged?.Invoke(this, e);

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var pad = Padding;
        var sz = ControlText.Measure(Text, Font);
        var w = _wSet ? _w : 14 + 6 + sz.Width + pad.Horizontal + 6;
        var h = _hSet ? _h : Math.Max(16, sz.Height) + pad.Vertical + 1;
        return ClampDesired(w, h);
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        var pad = Padding;
        var boxX = pad.Left + 1f;
        var boxY = (float)Math.Round((h - 14) / 2);
        var fill = _checked ? t.Accent : t.BgInput;
        if (!IsEnabled) fill = t.BgHover;
        var border = _checked ? t.Accent : (_hot ? t.BorderStrong : t.Border);
        using (var b = new SolidBrush(fill)) g.FillRectangle(b, boxX, boxY, 14, 14);
        using (var pen = new Pen(border, 1f)) g.DrawRectangle(pen, boxX + 0.5f, boxY + 0.5f, 13, 13);
        if (_checked)
        {
            using var tick = new Pen(IsEnabled ? t.AccentFg : t.FgFaint, 1.8f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
            g.DrawLine(tick, boxX + 3.4f, boxY + 7.2f, boxX + 6.0f, boxY + 10.0f);
            g.DrawLine(tick, boxX + 6.0f, boxY + 10.0f, boxX + 10.8f, boxY + 4.2f);
        }
        var textRect = new RectangleF(boxX + 14 + 6, pad.Top, Math.Max(0, w - (boxX + 20) - pad.Right), Math.Max(0, h - pad.Vertical));
        if (!string.IsNullOrEmpty(Text))
            ChromeStyle.Text(g, Text, Font, IsEnabled ? ForeColor : t.FgFaint, textRect, ContentAlignment.MiddleLeft, false, true);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hot = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hot = false;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && IsEnabled && e.X >= 0 && e.Y >= 0 && e.X < ActualWidth && e.Y < ActualHeight)
        {
            if (AutoCheck) Checked = !Checked;
            OnClick(EventArgs.Empty);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Space)
        {
            if (AutoCheck) Checked = !Checked;
            OnClick(EventArgs.Empty);
            e.Handled = true;
        }
    }
}

public class RadioButton : CheckBox
{
    public RadioButton()
    {
        TabStop = true;
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        if (Checked)
        {
            var parent = Parent;
            if (parent != null)
            {
                foreach (var c in parent.Controls)
                {
                    if (ReferenceEquals(c, this) || c is not RadioButton rb || !rb.Checked) continue;
                    if (rb.GetType() == typeof(RadioButton)) rb.SetCheckedSilently();
                }
            }
        }
        base.OnCheckedChanged(e);
    }

    private void SetCheckedSilently()
    {
        // Uncheck without triggering a sibling sweep (the new checked one already is).
        if (!Checked) return;
        Checked = false;
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var h = (float)ActualHeight;
        var w = (float)ActualWidth;
        var pad = Padding;
        var cx = pad.Left + 1f + 7f;
        var cy = (float)Math.Round(h / 2);
        var fill = t.BgInput;
        if (!IsEnabled) fill = t.BgHover;
        var border = Checked ? t.Accent : t.Border;
        using (var b = new SolidBrush(fill)) g.FillEllipse(b, cx - 7, cy - 7, 14, 14);
        using (var pen = new Pen(border, 1f)) g.DrawEllipse(pen, cx - 6.5f, cy - 6.5f, 13, 13);
        if (Checked)
        {
            using var dot = new SolidBrush(t.Accent);
            g.FillEllipse(dot, cx - 3.5f, cy - 3.5f, 7, 7);
        }
        var textRect = new RectangleF(cx + 7 + 6, pad.Top, Math.Max(0, w - (cx + 13) - pad.Right), Math.Max(0, h - pad.Vertical));
        if (!string.IsNullOrEmpty(Text))
            ChromeStyle.Text(g, Text, Font, IsEnabled ? ForeColor : t.FgFaint, textRect, ContentAlignment.MiddleLeft, false, true);
    }
}

/// <summary>Simple object list used by the ComboBox/ListBox shims.</summary>
public sealed class UiObjectCollection : IEnumerable<object?>
{
    private readonly List<object?> _items = new();
    private readonly Action _changed;

    internal UiObjectCollection(Action changed) => _changed = changed;

    public int Count => _items.Count;

    public object? this[int index]
    {
        get => _items[index];
        set { _items[index] = value; _changed(); }
    }

    public int Add(object? item)
    {
        _items.Add(item);
        _changed();
        return _items.Count - 1;
    }

    public void AddRange(object?[] items)
    {
        _items.AddRange(items);
        _changed();
    }

    public void AddRange(IEnumerable<object?> items)
    {
        _items.AddRange(items);
        _changed();
    }

    public void Clear()
    {
        _items.Clear();
        _changed();
    }

    public int IndexOf(object? item) => _items.IndexOf(item);

    public bool Contains(object? item) => _items.Contains(item);

    public void Remove(object? item)
    {
        if (_items.Remove(item)) _changed();
    }

    public void RemoveAt(int index)
    {
        _items.RemoveAt(index);
        _changed();
    }

    public void Insert(int index, object? item)
    {
        _items.Insert(index, item);
        _changed();
    }

    public IEnumerator<object?> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal static class DisplayText
{
    private static readonly Dictionary<(Type, string), PropertyInfo?> Props = new();

    public static string Of(object? item, string? member)
    {
        if (item == null) return "";
        if (!string.IsNullOrEmpty(member))
        {
            var key = (item.GetType(), member!);
            if (!Props.TryGetValue(key, out var pi))
            {
                pi = item.GetType().GetProperty(member!, BindingFlags.Public | BindingFlags.Instance);
                Props[key] = pi;
            }
            if (pi != null) return pi.GetValue(item)?.ToString() ?? "";
        }
        return item.ToString() ?? "";
    }
}

/// <summary>Themed combo box (replaces FlatComboBox); uses a WPF popup for the list.</summary>
public class ComboBox : Control
{
    private readonly UiObjectCollection _items;
    private int _selectedIndex = -1;
    private readonly ComboDropDown _drop;
    private readonly WpfPopup _popup;
    private bool _hot;
    private bool _open;

    public ComboBox()
    {
        _items = new UiObjectCollection(OnItemsChanged);
        TabStop = true;
        _drop = new ComboDropDown(this);
        _popup = new WpfPopup
        {
            Child = _drop,
            PlacementTarget = this,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = false,
            Focusable = false,
        };
        _popup.Closed += (_, _) =>
        {
            _open = false;
            InvalidateVisual();
        };
    }

    public UiObjectCollection Items => _items;

    public ComboBoxStyle DropDownStyle { get; set; } = ComboBoxStyle.DropDownList;

    public FlatStyle FlatStyle { get; set; } = FlatStyle.Standard;

    public string? DisplayMember { get; set; }

    public string? ValueMember { get; set; }

    public bool IntegralHeight { get; set; } = true;

    public int DropDownWidth { get; set; }

    public int MaxDropDownItems { get; set; } = 8;

    public int ItemHeight { get; set; } = 24;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var idx = value < -1 ? -1 : value >= _items.Count ? -1 : value;
            if (_selectedIndex == idx) return;
            _selectedIndex = idx;
            InvalidateVisual();
            OnSelectedIndexChanged(EventArgs.Empty);
        }
    }

    public object? SelectedItem
    {
        get => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;
        set
        {
            var idx = value == null ? -1 : _items.IndexOf(value);
            SelectedIndex = idx;
        }
    }

    public object? SelectedValue
    {
        get => SelectedItem;
        set => SelectedItem = value;
    }

    public event EventHandler? SelectedIndexChanged;
    public event EventHandler? DropDown;
    public event EventHandler? DropDownClosed;

    protected virtual void OnSelectedIndexChanged(EventArgs e) => SelectedIndexChanged?.Invoke(this, e);

    public string SelectedText => _selectedIndex >= 0 && _selectedIndex < _items.Count ? DisplayText.Of(_items[_selectedIndex], DisplayMember) : "";

    private void OnItemsChanged()
    {
        if (_selectedIndex >= _items.Count) _selectedIndex = _items.Count - 1;
        InvalidateVisual();
        InvalidateMeasure();
    }

    public void BeginUpdate() { }

    public void EndUpdate() { InvalidateMeasure(); InvalidateVisual(); }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var font = Font;
        double maxW = 0;
        foreach (var it in _items)
        {
            var sz = ControlText.Measure(DisplayText.Of(it, DisplayMember), font);
            if (sz.Width > maxW) maxW = sz.Width;
        }
        var textSz = ControlText.Measure(SelectedText, font);
        var w = _wSet ? _w : Math.Max(70, Math.Max(maxW, textSz.Width) + 34);
        var h = _hSet ? _h : Math.Max(24, Math.Max(textSz.Height, ControlText.Measure("Xg", font).Height) + 8);
        return ClampDesired(w, h);
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        var fill = BackColor;
        if (fill.A == 0) fill = t.BgInput;
        using (var b = new SolidBrush(fill)) g.FillRectangle(b, 0, 0, w, h);
        var border = _open || Focused ? t.Accent : (_hot ? t.BorderStrong : t.Border);
        using (var pen = new Pen(border, 1f)) g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);
        var textRect = new RectangleF(8, 0, Math.Max(0, w - 30), h);
        ChromeStyle.Text(g, SelectedText, Font, IsEnabled ? ForeColor : t.FgFaint, textRect, ContentAlignment.MiddleLeft, false, true);
        using var arrow = new Pen(IsEnabled ? t.FgMuted : t.FgFaint, 1.4f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
        var ax = w - 15;
        var ay = h / 2 - 2;
        g.DrawLine(arrow, ax, ay, ax + 4, ay + 4);
        g.DrawLine(arrow, ax + 4, ay + 4, ax + 8, ay);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hot = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hot = false;
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        ToggleDropDown();
    }

    private void ToggleDropDown()
    {
        if (!IsEnabled) return;
        if (_open)
        {
            _popup.IsOpen = false;
            return;
        }
        if (_items.Count == 0) return;
        var rows = Math.Min(_items.Count, Math.Max(1, MaxDropDownItems));
        var w = (int)Math.Round(ActualWidth);
        var h = rows * ItemHeight + 2;
        _drop.SetBounds(0, 0, w, h);
        _drop.SetOwner(this, _selectedIndex);
        _open = true;
        _popup.Placement = PlacementMode.Bottom;
        _popup.IsOpen = true;
        DropDown?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    internal void CommitIndex(int index)
    {
        _popup.IsOpen = false;
        SelectedIndex = index;
        DropDownClosed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsEnabled) return;
        if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
        {
            if (!_open && DropDownStyle == ComboBoxStyle.DropDownList) ToggleDropDown();
            if (_open)
            {
                var next = Math.Clamp(_selectedIndex + (e.KeyCode == Keys.Down ? 1 : -1), 0, Math.Max(0, _items.Count - 1));
                _drop.Hover = next;
                SelectedIndex = next;
            }
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter)
        {
            if (_open)
            {
                CommitIndex(_drop.Hover);
                e.Handled = true;
            }
        }
        else if (e.KeyCode == Keys.Escape)
        {
            if (_open)
            {
                _popup.IsOpen = false;
                e.Handled = true;
            }
        }
        else if (e.KeyCode == Keys.Space && DropDownStyle == ComboBoxStyle.DropDownList)
        {
            ToggleDropDown();
            e.Handled = true;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (IsEnabled && !_open && DropDownStyle == ComboBoxStyle.DropDownList && _items.Count > 0)
        {
            var next = Math.Clamp(_selectedIndex + (e.Delta < 0 ? 1 : -1), 0, _items.Count - 1);
            SelectedIndex = next;
            return;
        }
        base.OnMouseWheel(e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }
}

public class FlatComboBox : ComboBox
{
}

internal sealed class ComboDropDown : Control
{
    private ComboBox? _owner;
    private int _hover = -1;
    private int _selected = -1;

    public ComboDropDown(ComboBox owner)
    {
        _owner = owner;
        Focusable = false;
    }

    public void SetOwner(ComboBox owner, int selected)
    {
        _owner = owner;
        _selected = selected;
        _hover = selected;
        InvalidateVisual();
    }

    public int Hover
    {
        get => _hover;
        set
        {
            if (_hover == value) return;
            _hover = value;
            InvalidateVisual();
        }
    }

    private int RowAt(int y) => _owner == null || _owner.ItemHeight <= 0 ? -1 : (y - 1) / _owner.ItemHeight;

    protected override void OnPaint(UiGraphics g)
    {
        if (_owner == null) return;
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        using (var b = new SolidBrush(t.BgElev)) g.FillRectangle(b, 0, 0, w, h);
        using (var pen = new Pen(t.BorderStrong, 1f)) g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);
        var ih = _owner.ItemHeight;
        var count = _owner.Items.Count;
        for (var i = 0; i < count; i++)
        {
            var y = 1 + i * ih;
            if (y > h) break;
            if (i == _hover)
            {
                using var hb = new SolidBrush(t.BgHover);
                g.FillRectangle(hb, 1, y, w - 2, ih);
            }
            else if (i == _selected)
            {
                using var sb = new SolidBrush(t.AccentSoft);
                g.FillRectangle(sb, 1, y, w - 2, ih);
            }
            var text = DisplayText.Of(_owner.Items[i], _owner.DisplayMember);
            ChromeStyle.Text(g, text, _owner.Font, t.Fg, new RectangleF(8, y, w - 12, ih), ContentAlignment.MiddleLeft, false, true);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var row = RowAt(e.Y);
        if (row >= 0 && row < (_owner?.Items.Count ?? 0)) Hover = row;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var row = RowAt(e.Y);
        if (_owner != null && row >= 0 && row < _owner.Items.Count) _owner.CommitIndex(row);
    }
}

public class ListBox : Control
{
    private readonly UiObjectCollection _items;
    private int _selectedIndex = -1;
    private double _scroll;
    private double _itemHeight = 16;
    private bool _suspend;
    private bool _integralHeight = true;

    public ListBox()
    {
        _items = new UiObjectCollection(OnItemsChanged);
        TabStop = true;
    }

    public UiObjectCollection Items => _items;

    public DrawMode DrawMode { get; set; } = DrawMode.Normal;

    public int ItemHeight
    {
        get => (int)_itemHeight;
        set { _itemHeight = Math.Max(1, value); InvalidateMeasure(); InvalidateVisual(); }
    }

    public bool IntegralHeight { get => _integralHeight; set => _integralHeight = value; }

    public BorderStyle BorderStyle { get; set; } = BorderStyle.Fixed3D;

    public bool MultiColumn { get; set; }

    public int ColumnWidth { get; set; }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var idx = value < -1 ? -1 : value >= _items.Count ? -1 : value;
            if (_selectedIndex == idx) return;
            _selectedIndex = idx;
            EnsureVisible(_selectedIndex);
            InvalidateVisual();
            OnSelectedIndexChanged(EventArgs.Empty);
        }
    }

    public object? SelectedItem
    {
        get => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;
        set => SelectedIndex = value == null ? -1 : _items.IndexOf(value);
    }

    public event EventHandler<DrawItemEventArgs>? DrawItem;
    public event EventHandler? SelectedIndexChanged;

    protected virtual void OnSelectedIndexChanged(EventArgs e) => SelectedIndexChanged?.Invoke(this, e);

    protected virtual void OnDrawItem(DrawItemEventArgs e) => DrawItem?.Invoke(this, e);

    public void BeginUpdate() => _suspend = true;

    public void EndUpdate()
    {
        _suspend = false;
        InvalidateVisual();
    }

    private void OnItemsChanged()
    {
        if (_selectedIndex >= _items.Count) _selectedIndex = _items.Count - 1;
        InvalidateMeasure();
        InvalidateParentLayout();
        InvalidateVisual();
    }

    public void ClearSelected() => SelectedIndex = -1;

    public void SetSelected(int index) => SelectedIndex = index;

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var w = _wSet ? _w : 180;
        var h = _hSet ? _h : _items.Count * _itemHeight + 2;
        return ClampDesired(w, h);
    }

    private int RowAt(double y) => (int)Math.Floor((y + _scroll) / _itemHeight);

    private void EnsureVisible(int index)
    {
        if (index < 0 || !_hSet && DesiredSize.Height <= 0) return;
        var viewH = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
        if (viewH <= 0) return;
        var top = index * _itemHeight;
        var bottom = top + _itemHeight;
        if (top < _scroll) _scroll = top;
        else if (bottom > _scroll + viewH) _scroll = bottom - viewH;
        var contentH = _items.Count * _itemHeight;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, contentH - viewH));
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        var bg = BackColor;
        if (bg.A == 0) bg = t.BgInput;
        using (var b = new SolidBrush(bg)) g.FillRectangle(b, 0, 0, w, h);
        var border = BorderStyle switch
        {
            BorderStyle.FixedSingle => t.BorderStrong,
            BorderStyle.Fixed3D => t.Border,
            _ => Color.Empty,
        };
        var inset = border.A > 0 ? 1f : 0f;
        g.SetClip(new RectangleF(inset, inset, Math.Max(0, w - 2 * inset), Math.Max(0, h - 2 * inset)));
        var fg = ForeColor;
        for (var i = 0; i < _items.Count; i++)
        {
            var y = (float)(i * _itemHeight - _scroll) + inset;
            if (y + _itemHeight < 0) continue;
            if (y > h) break;
            var bounds = new Rectangle((int)Math.Round(inset), (int)Math.Round(y), (int)Math.Max(0, w - 2 * inset - (Scrollable ? 8 : 0)), (int)_itemHeight);
            if (DrawMode is DrawMode.OwnerDrawFixed or DrawMode.OwnerDrawVariable)
            {
                var state = i == _selectedIndex ? DrawItemState.Selected : DrawItemState.None;
                OnDrawItem(new DrawItemEventArgs
                {
                    Graphics = g,
                    Font = Font,
                    Bounds = bounds,
                    Index = i,
                    State = state,
                    ForeColor = fg,
                    BackColor = bg,
                });
            }
            else
            {
                if (i == _selectedIndex)
                {
                    using var sb = new SolidBrush(t.AccentSoft);
                    g.FillRectangle(sb, bounds);
                }
                ChromeStyle.Text(g, DisplayText.Of(_items[i], ""), Font, fg, new RectangleF(bounds.X + 4, bounds.Y, bounds.Width - 8, bounds.Height), ContentAlignment.MiddleLeft, false, true);
            }
        }
        g.ResetClip();
        if (border.A > 0)
        {
            using var pen = new Pen(border, 1f);
            g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);
        }
        if (Scrollable)
        {
            var contentH = _items.Count * _itemHeight;
            var viewH = (double)h;
            var thumbH = Math.Max(20, viewH * Math.Min(1, viewH / Math.Max(1, contentH)));
            var maxScroll = Math.Max(1e-6, contentH - viewH);
            var top = (viewH - thumbH) * Math.Clamp(_scroll / maxScroll, 0, 1);
            using var tb = new SolidBrush(Color.FromArgb(110, 128, 128, 128));
            g.FillRectangle(tb, (float)(w - 7), (float)top + 1, 4, (float)thumbH - 2);
        }
    }

    private bool Scrollable => _items.Count * _itemHeight > ActualHeight + 0.5 && ActualHeight > 0;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!IsEnabled) return;
        var idx = RowAt(e.Y);
        if (idx >= 0 && idx < _items.Count) SelectedIndex = idx;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Capture) return;
        var idx = RowAt(e.Y);
        if (idx >= 0 && idx < _items.Count && idx != _selectedIndex) SelectedIndex = idx;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (IsEnabled && Scrollable)
        {
            var viewH = ActualHeight;
            var contentH = _items.Count * _itemHeight;
            _scroll = Math.Clamp(_scroll - Math.Sign(e.Delta) * _itemHeight * 3, 0, Math.Max(0, contentH - viewH));
            InvalidateVisual();
            return;
        }
        base.OnMouseWheel(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsEnabled || _items.Count == 0) return;
        var cur = _selectedIndex;
        switch (e.KeyCode)
        {
            case Keys.Down:
                _selectedIndex = -1;
                SelectedIndex = Math.Clamp(cur + 1, 0, _items.Count - 1);
                e.Handled = true;
                break;
            case Keys.Up:
                _selectedIndex = _items.Count;
                SelectedIndex = Math.Clamp(cur - 1, 0, _items.Count - 1);
                e.Handled = true;
                break;
            case Keys.PageDown:
                SelectedIndex = Math.Clamp(cur + Math.Max(1, (int)(ActualHeight / _itemHeight) - 1), 0, _items.Count - 1);
                e.Handled = true;
                break;
            case Keys.PageUp:
                SelectedIndex = Math.Clamp(cur - Math.Max(1, (int)(ActualHeight / _itemHeight) - 1), 0, _items.Count - 1);
                e.Handled = true;
                break;
            case Keys.Home:
                SelectedIndex = 0;
                e.Handled = true;
                break;
            case Keys.End:
                SelectedIndex = _items.Count - 1;
                e.Handled = true;
                break;
        }
    }
}

public class NumericUpDown : Control
{
    private decimal _value;
    private decimal _minimum;
    private decimal _maximum = 100;
    private decimal _increment = 1;
    private int _decimalPlaces;

    public decimal Value
    {
        get => _value;
        set
        {
            var v = Math.Clamp(value, _minimum, _maximum);
            if (_value == v) return;
            _value = v;
            InvalidateVisual();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public decimal Minimum { get => _minimum; set { _minimum = value; if (_value < _minimum) Value = _minimum; } }

    public decimal Maximum { get => _maximum; set { _maximum = value; if (_value > _maximum) Value = _maximum; } }

    public decimal Increment { get => _increment; set => _increment = value == 0 ? 1 : value; }

    public int DecimalPlaces { get => _decimalPlaces; set { _decimalPlaces = Math.Clamp(value, 0, 10); InvalidateVisual(); } }

    public event EventHandler? ValueChanged;

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var w = _wSet ? _w : 90;
        var h = _hSet ? _h : 24;
        return ClampDesired(w, h);
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        using (var b = new SolidBrush(BackColor.A > 0 ? BackColor : t.BgInput)) g.FillRectangle(b, 0, 0, w, h);
        using (var pen = new Pen(t.Border, 1f)) g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);
        var text = Math.Round(_value, _decimalPlaces).ToString("F" + _decimalPlaces);
        ChromeStyle.Text(g, text, Font, ForeColor, new RectangleF(6, 0, w - 10, h), ContentAlignment.MiddleLeft, false, true);
    }
}

public class PictureBox : Control
{
    private Image? _image;
    private PictureBoxSizeMode _sizeMode = PictureBoxSizeMode.Normal;

    public PictureBox()
    {
        Focusable = false;
    }

    public Image? Image
    {
        get => _image;
        set { _image = value; InvalidateVisual(); }
    }

    public PictureBoxSizeMode SizeMode
    {
        get => _sizeMode;
        set { _sizeMode = value; InvalidateVisual(); }
    }

    public BorderStyle BorderStyle { get; set; }

    protected override void OnPaint(UiGraphics g)
    {
        base.OnPaint(g);
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        var src = UiImages.ToSource(_image);
        if (src != null && w > 0 && h > 0)
        {
            double iw = src.PixelWidth, ih = src.PixelHeight;
            switch (_sizeMode)
            {
                case PictureBoxSizeMode.StretchImage:
                    g.DrawImage(src, 0, 0, w, h);
                    break;
                case PictureBoxSizeMode.CenterImage:
                    g.DrawImage(src, (float)Math.Round((w - iw) / 2), (float)Math.Round((h - ih) / 2), (float)iw, (float)ih);
                    break;
                case PictureBoxSizeMode.Zoom:
                {
                    var k = Math.Min(w / iw, h / ih);
                    var dw = (float)(iw * k);
                    var dh = (float)(ih * k);
                    g.DrawImage(src, (w - dw) / 2, (h - dh) / 2, dw, dh);
                    break;
                }
                default:
                    g.DrawImage(src, 0, 0, (float)iw, (float)ih);
                    break;
            }
        }
        if (BorderStyle != BorderStyle.None)
        {
            using var pen = new Pen(ThemeManager.Active.Border, 1f);
            g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);
        }
    }
}

public abstract class TextBoxBase : Control
{
}

/// <summary>Text box shim: a custom-painted frame hosting a borderless WPF TextBox for editing.</summary>
public class TextBox : TextBoxBase
{
    private readonly WpfTextBox _edit = new();
    private readonly WpfTextBlock _ph = new();
    private bool _multiline;
    private bool _wordWrap = true;
    private ScrollBars _scrollBars = ScrollBars.None;
    private string _placeholder = "";
    private BorderStyle _borderStyle = BorderStyle.Fixed3D;
    private HAlign _textAlign = HAlign.Left;
    private bool _acceptsTab;

    public TextBox()
    {
        Focusable = false;
        TabStop = false;
        _edit.BorderThickness = new Thickness(0);
        _edit.Background = System.Windows.Media.Brushes.Transparent;
        _edit.Padding = new Thickness(0);
        _edit.FocusVisualStyle = null;
        _edit.AcceptsReturn = false;
        _edit.AcceptsTab = false;
        _edit.VerticalContentAlignment = WpfVerticalAlignment.Center;
        _edit.TextWrapping = WpfTextWrapping.NoWrap;
        ScrollViewer.SetHorizontalScrollBarVisibility(_edit, WpfScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollBarVisibility(_edit, WpfScrollBarVisibility.Hidden);
        _edit.TextChanged += (_, _) => OnTextChanged(EventArgs.Empty);
        _edit.GotKeyboardFocus += (_, _) =>
        {
            OnGotFocus(EventArgs.Empty);
            OnEnter(EventArgs.Empty);
            UpdatePlaceholder();
            InvalidateVisual();
        };
        _edit.LostKeyboardFocus += (_, _) =>
        {
            OnLostFocus(EventArgs.Empty);
            OnLeave(EventArgs.Empty);
            UpdatePlaceholder();
            InvalidateVisual();
        };
        _edit.PreviewKeyDown += OnEditPreviewKeyDown;
        _edit.PreviewMouseDown += (_, _) => { InvalidateVisual(); };
        _edit.MouseMove += (_, e) =>
        {
            var pt = e.GetPosition(this);
            OnMouseMove(new MouseEventArgs { X = (int)Math.Round(pt.X), Y = (int)Math.Round(pt.Y) });
        };
        _edit.MouseLeave += (_, _) => OnMouseLeave(EventArgs.Empty);
        Children.Add(_edit);
        _ph.IsHitTestVisible = false;
        _ph.TextTrimming = TextTrimming.CharacterEllipsis;
        _ph.Visibility = WpfVisibility.Collapsed;
        Children.Add(_ph);
        SyncVisuals();
    }

    private void OnEditPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        var args = KeyDataAndMake(e);
        OnKeyDown(args);
        if (args.Handled || args.SuppressKeyPress) e.Handled = true;
    }

    private static KeyEventArgs KeyDataAndMake(WpfKeyEventArgs e)
    {
        var kd = Control.KeyDataOf(e);
        return Control.MakeKeyArgs(kd);
    }

    // Skip the Canvas-level bubbling key handling: the inner editor already raised our KeyDown.
    protected override void OnKeyDown(WpfKeyEventArgs e)
    {
    }

    protected override void OnKeyUp(WpfKeyEventArgs e)
    {
    }

    protected override void OnMouseWheel(WpfMouseWheelEventArgs e)
    {
        var pt = e.GetPosition(this);
        OnMouseWheel(new MouseEventArgs { Delta = e.Delta, X = (int)Math.Round(pt.X), Y = (int)Math.Round(pt.Y) });
        // Not handled: lets an AutoScroll panel above scroll when the editor itself cannot.
    }

    public override bool Focused => _edit.IsKeyboardFocused;

    public new bool Focus() => _edit.Focus();

    public void Select() => _edit.Focus();

    public override string Text
    {
        get => _edit.Text;
        set
        {
            value ??= "";
            if (_edit.Text == value) return;
            _edit.Text = value;
            UpdatePlaceholder();
        }
    }

    public int TextLength => _edit.Text.Length;

    public string[] Lines
    {
        get => _edit.Text.Length == 0 ? Array.Empty<string>() : _edit.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        set => _edit.Text = value == null ? "" : string.Join(Environment.NewLine, value);
    }

    public bool Multiline
    {
        get => _multiline;
        set
        {
            if (_multiline == value) return;
            _multiline = value;
            _edit.AcceptsReturn = value;
            _edit.AcceptsTab = value && _acceptsTab;
            _edit.TextWrapping = value && _wordWrap ? WpfTextWrapping.Wrap : WpfTextWrapping.NoWrap;
            _edit.VerticalContentAlignment = value ? WpfVerticalAlignment.Top : WpfVerticalAlignment.Center;
            ApplyScrollBars();
            InvalidateMeasure();
            InvalidateParentLayout();
            InvalidateVisual();
        }
    }

    public bool AcceptsTab { get => _acceptsTab; set { _acceptsTab = value; _edit.AcceptsTab = _multiline && value; } }

    public bool WordWrap
    {
        get => _wordWrap;
        set
        {
            if (_wordWrap == value) return;
            _wordWrap = value;
            _edit.TextWrapping = _multiline && value ? WpfTextWrapping.Wrap : WpfTextWrapping.NoWrap;
            ApplyScrollBars();
        }
    }

    public ScrollBars ScrollBars
    {
        get => _scrollBars;
        set { _scrollBars = value; ApplyScrollBars(); }
    }

    private void ApplyScrollBars()
    {
        var v = _multiline && _scrollBars is ScrollBars.Vertical or ScrollBars.Both;
        var h = _multiline && _scrollBars is ScrollBars.Horizontal or ScrollBars.Both;
        ScrollViewer.SetVerticalScrollBarVisibility(_edit, v ? WpfScrollBarVisibility.Auto : WpfScrollBarVisibility.Hidden);
        ScrollViewer.SetHorizontalScrollBarVisibility(_edit, h ? WpfScrollBarVisibility.Auto : WpfScrollBarVisibility.Hidden);
    }

    public override string ToString() => _edit.Text;

    public string PlaceholderText
    {
        get => _placeholder;
        set { _placeholder = value ?? ""; UpdatePlaceholder(); }
    }

    public HAlign TextAlign
    {
        get => _textAlign;
        set { _textAlign = value; _edit.TextAlignment = value switch { HAlign.Center => System.Windows.TextAlignment.Center, HAlign.Right => System.Windows.TextAlignment.Right, _ => System.Windows.TextAlignment.Left }; _ph.TextAlignment = _edit.TextAlignment; }
    }

    public bool ReadOnly
    {
        get => _edit.IsReadOnly;
        set => _edit.IsReadOnly = value;
    }

    public BorderStyle BorderStyle
    {
        get => _borderStyle;
        set { _borderStyle = value; InvalidateVisual(); }
    }

    public bool AcceptsReturn { get => _edit.AcceptsReturn; set => _edit.AcceptsReturn = value; }

    public int MaxLength { get => _edit.MaxLength; set => _edit.MaxLength = value; }

    public char PasswordChar { get; set; }

    public bool UseSystemPasswordChar { get; set; }

    public bool ShortcutsEnabled { get; set; } = true;

    public bool HideSelection { get; set; } = true;

    public bool Modified { get; set; }

    public void SelectAll() => _edit.SelectAll();

    public int SelectionStart
    {
        get => _edit.SelectionStart;
        set => _edit.SelectionStart = Math.Clamp(value, 0, _edit.Text.Length);
    }

    public int SelectionLength
    {
        get => _edit.SelectionLength;
        set => _edit.SelectionLength = Math.Clamp(value, 0, _edit.Text.Length - _edit.SelectionStart);
    }

    public string SelectedText
    {
        get => _edit.SelectedText;
        set => _edit.SelectedText = value ?? "";
    }

    public void AppendText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (_edit.Text.Length == 0) _edit.Text = text.Replace("\r\n", "\n").Replace('\n', '\r'); // WinForms uses \r\n; WPF normalizes
        else _edit.AppendText(text);
        _edit.CaretIndex = _edit.Text.Length;
    }

    public void Clear() => _edit.Clear();

    public void Copy() => _edit.Copy();

    public void Cut() => _edit.Cut();

    public void Paste() => _edit.Paste();

    public void Undo() => _edit.Undo();

    public bool CanUndo => _edit.CanUndo;

    public void ScrollToCaret()
    {
        _edit.ScrollToLine(_edit.GetLineIndexFromCharacterIndex(_edit.CaretIndex));
    }

    public event EventHandler? TextChanged;

    protected virtual void OnTextChanged(EventArgs e) => TextChanged?.Invoke(this, e);

    protected override void OnBackColorChanged(EventArgs e)
    {
        base.OnBackColorChanged(e);
        SyncVisuals();
    }

    protected override void OnForeColorChanged(EventArgs e)
    {
        base.OnForeColorChanged(e);
        SyncVisuals();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        SyncVisuals();
        InvalidateMeasure();
    }

    private void SyncVisuals()
    {
        var font = Font;
        var tf = WpfText.TypefaceFor(font);
        _edit.FontFamily = tf.FontFamily;
        _edit.FontSize = WpfText.PxSize(font);
        _edit.FontWeight = tf.Weight;
        _edit.FontStyle = tf.Style;
        var fg = ForeColor;
        _edit.Foreground = WpfText.Brush(fg);
        _edit.CaretBrush = WpfText.Brush(fg);
        _ph.FontFamily = tf.FontFamily;
        _ph.FontSize = WpfText.PxSize(font);
        _ph.FontWeight = tf.Weight;
        _ph.FontStyle = tf.Style;
        var bg = BackColor;
        if (bg.A == 0) bg = ThemeManager.Active.BgInput;
        var phColor = ControlText.Mix(fg, bg, 0.55);
        _ph.Foreground = WpfText.Brush(phColor);
        var accent = ThemeManager.Active.Accent;
        _edit.SelectionBrush = WpfText.Brush(Color.FromArgb(80, accent.R, accent.G, accent.B));
        UpdatePlaceholder();
    }

    private void UpdatePlaceholder()
    {
        _ph.Text = _placeholder;
        _ph.Visibility = _edit.Text.Length == 0 && _placeholder.Length > 0 ? WpfVisibility.Visible : WpfVisibility.Collapsed;
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var pad = Padding;
        var font = Font;
        double textW, textH;
        if (_multiline)
        {
            var sz = ControlText.Measure("Xg", font);
            textW = Math.Max(120, ControlText.Measure(Text, font).Width + 12);
            textH = 4 * Math.Max(16, sz.Height) + 10;
        }
        else
        {
            var sz = ControlText.Measure(string.IsNullOrEmpty(Text) ? "Xg" : Text, font);
            textW = Math.Max(80, sz.Width + 12);
            textH = Math.Max(23, sz.Height + 8);
        }
        var w = _wSet ? _w : textW + pad.Horizontal;
        var h = _hSet ? _h : textH + pad.Vertical;
        return ClampDesired(w, h);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        var pad = Padding;
        var w = Math.Max(0, finalSize.Width - pad.Horizontal);
        var h = Math.Max(0, finalSize.Height - pad.Vertical);
        var border = _borderStyle == BorderStyle.None ? 0.0 : 1.0;
        var left = pad.Left + border + 2;
        var top = pad.Top + border + (_multiline ? 2 : 0);
        var ew = Math.Max(0, w - 2 * (border + 2));
        var eh = Math.Max(0, h - 2 * border - (_multiline ? 4 : 0));
        var rect = new WpfRect(left, top, ew, eh);
        _edit.Measure(new WpfSize(ew, eh));
        _edit.Arrange(rect);
        _ph.Measure(new WpfSize(ew, eh));
        var phY = _multiline ? rect.Y : rect.Y + Math.Max(0, (eh - _ph.DesiredSize.Height) / 2);
        _ph.Arrange(new WpfRect(rect.X, phY, ew, Math.Min(eh, _ph.DesiredSize.Height)));
        return finalSize;
    }

    protected override void OnPaint(UiGraphics g)
    {
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        var pad = Padding;
        if (_borderStyle != BorderStyle.None)
        {
            var t = ThemeManager.Active;
            var penColor = _edit.IsKeyboardFocused ? t.BorderStrong : t.Border;
            using var pen = new Pen(penColor, 1f);
            g.DrawRectangle(pen, pad.Left + 0.5f, pad.Top + 0.5f, Math.Max(0, w - pad.Horizontal - 1), Math.Max(0, h - pad.Vertical - 1));
        }
    }
}
}
