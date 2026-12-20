// Shared widgets for the text-translation window, ported from BobIme:
// flat rounded buttons, white rounded result cards, the draggable header bar
// and the target-language picker with its owner-drawn popup list.

using System.Runtime.InteropServices;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Translate;

/// <summary>Colours and fonts shared by the translation window controls.</summary>
internal static class TranslateUi
{
    public static readonly Color WindowColor = Color.FromArgb(0xF2, 0xF4, 0xF8);
    public static readonly Color InkColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
    public static readonly Color HintColor = Color.FromArgb(0x6E, 0x76, 0x81);
    public static readonly Color PlaceholderColor = Color.FromArgb(0x98, 0xA2, 0xB3);
    public static readonly Color ErrorColor = Color.FromArgb(0xB4, 0x23, 0x18);
    public static readonly Color OkColor = Color.FromArgb(0x10, 0x7C, 0x10);
    public static readonly Color AccentColor = Color.FromArgb(0x0F, 0x6C, 0xBD);
    public static readonly Color AccentHoverColor = Color.FromArgb(0x0C, 0x5A, 0xA0);
    public static readonly Color AccentPressedColor = Color.FromArgb(0x0A, 0x4A, 0x85);
    public static readonly Color CardBorderColor = Color.FromArgb(0xE3, 0xE7, 0xEE);
    public static readonly Color ControlBorderColor = Color.FromArgb(0xD8, 0xDE, 0xE7);

    public static Font BodyFont() => UiFonts.Create(9.75f, false, GraphicsUnit.Point);

    public static Font BoldFont() => UiFonts.Create(9.75f, true, GraphicsUnit.Point);

    public static Font ContentFont() => UiFonts.Create(10.5f, false, GraphicsUnit.Point);

    public static Font TitleFont() => UiFonts.Create(12f, true, GraphicsUnit.Point);

    public static Font SmallFont() => UiFonts.Create(8.5f, false, GraphicsUnit.Point);

    public static Font BadgeFont() => UiFonts.Create(9f, true, GraphicsUnit.Point);

    /// <summary>Copies the text and shows the "Copied" feedback until the caller's timer resets it.</summary>
    public static bool CopyText(TextBoxBase output, Control button, System.Windows.Forms.Timer timer)
    {
        if (output.Text.Length == 0) return false;
        try
        {
            Clipboard.SetText(output.Text);
        }
        catch (ExternalException)
        {
            return false;
        }
        button.Text = Loc.T("Copied");
        timer.Stop();
        timer.Start();
        return true;
    }
}

internal static class TranslateWindowDrag
{
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    public static void BeginDrag(IntPtr formHandle)
    {
        if (formHandle == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(formHandle, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
    }
}

internal enum ButtonKind
{
    Primary,
    Secondary,
}

/// <summary>Rounded push button: accent fill for primary actions, white with a thin border otherwise.</summary>
internal sealed class RoundedButton : Control
{
    private const float PadX = 16f;
    private const float Radius = 8f;
    private string _text = "";
    private ButtonKind _kind = ButtonKind.Secondary;
    private int _minWidth = 68;
    private Color _surfaceColor = TranslateUi.WindowColor;
    private bool _hover;
    private bool _pressed;
    private bool _sizing;

    public RoundedButton()
    {
        Height = 34;
        Width = 72;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleName = Loc.T("Button");
    }

    public override string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            UpdateWidth();
            Invalidate();
        }
    }

    public ButtonKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            Invalidate();
        }
    }

    public int MinWidth
    {
        get => _minWidth;
        set
        {
            if (_minWidth == value) return;
            _minWidth = value;
            UpdateWidth();
            Invalidate();
        }
    }

    /// <summary>The colour showing outside the rounded corners: the window colour, or white on a card.</summary>
    public Color SurfaceColor
    {
        get => _surfaceColor;
        set
        {
            if (_surfaceColor == value) return;
            _surfaceColor = value;
            Invalidate();
        }
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateWidth();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Cursor = IsEnabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !IsEnabled) return;
        _pressed = true;
        Focus();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_pressed) return;
        _pressed = false;
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsEnabled && e.KeyCode is Keys.Enter or Keys.Space)
        {
            e.Handled = true;
            OnClick(EventArgs.Empty);
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(UiGraphics g)
    {
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var surface = new SolidBrush(SurfaceColor)) g.FillRectangle(surface, 0, 0, w, h);
        var rect = new RectangleF(0.5f, 0.5f, w - 1f, h - 1f);
        Color fill;
        Color border;
        Color ink;
        if (_kind == ButtonKind.Primary)
        {
            fill = !IsEnabled ? Color.FromArgb(0xB8, 0xC6, 0xD9)
                : _pressed ? TranslateUi.AccentPressedColor
                : _hover ? TranslateUi.AccentHoverColor
                : TranslateUi.AccentColor;
            border = fill;
            ink = Color.White;
        }
        else
        {
            fill = !IsEnabled ? Color.FromArgb(0xF7, 0xF8, 0xFA)
                : _pressed ? Color.FromArgb(0xEA, 0xF0, 0xF7)
                : _hover ? Color.FromArgb(0xF5, 0xF8, 0xFC)
                : Color.White;
            border = !IsEnabled ? Color.FromArgb(0xE7, 0xEB, 0xF1) : TranslateUi.ControlBorderColor;
            ink = !IsEnabled ? TranslateUi.PlaceholderColor : TranslateUi.InkColor;
        }

        using (var path = ChromeStyle.Round(rect, Radius))
        {
            using (var fillBrush = new SolidBrush(fill)) g.FillPath(fillBrush, path);
            if (_kind == ButtonKind.Secondary || Focused)
            {
                var borderColor = Focused ? TranslateUi.AccentColor : border;
                using var borderPen = new Pen(borderColor, Focused ? 1.5f : 1f);
                g.DrawPath(borderPen, path);
            }
        }

        ChromeStyle.Text(g, Text, Font, ink, new RectangleF(0f, 0f, w, h), ContentAlignment.MiddleCenter, false, true);
    }

    private void UpdateWidth()
    {
        if (_sizing || string.IsNullOrEmpty(Text)) return;
        _sizing = true;
        try
        {
            var measured = ChromeStyle.Measure(Text, Font);
            var width = Math.Max(MinWidth, (int)Math.Ceiling(measured.Width + PadX * 2f));
            if (Width != width) Width = width;
        }
        finally
        {
            _sizing = false;
        }
    }
}

/// <summary>White rounded card that paints its own plate and border behind the padded children.</summary>
internal sealed class CardPanel : Panel
{
    private Color _borderColor = TranslateUi.CardBorderColor;

    public CardPanel()
    {
        BackColor = TranslateUi.WindowColor;
        Padding = new Padding(12, 8, 8, 8);
    }

    public float Radius { get; set; } = 10f;

    public Color BorderColor
    {
        get => _borderColor;
        set
        {
            if (_borderColor == value) return;
            _borderColor = value;
            Invalidate();
        }
    }

    protected override void OnPaint(UiGraphics g)
    {
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, w - 1f, h - 1f);
        using var path = ChromeStyle.Round(rect, Radius);
        using var fill = new SolidBrush(Color.White);
        using var border = new Pen(_borderColor, 1f);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
    }
}

/// <summary>Window header: accent badge, title/subtitle and the close button; blank areas drag the window.</summary>
internal sealed class HeaderBar : Control
{
    private readonly Font _titleFont;
    private readonly Font _smallFont;
    private readonly Font _badgeFont;
    private bool _closeHover;

    public HeaderBar(Font titleFont, Font smallFont, Font badgeFont)
    {
        _titleFont = titleFont;
        _smallFont = smallFont;
        _badgeFont = badgeFont;
        Focusable = false;
        TabStop = false;
        BackColor = TranslateUi.WindowColor;
        Dock = DockStyle.Fill;
    }

    public event EventHandler? CloseClicked;

    protected override void OnPaint(UiGraphics g)
    {
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var badge = new RectangleF(0f, (h - 30f) / 2f, 30f, 30f);
        using (var badgePath = ChromeStyle.Round(badge, 8f))
        using (var badgeFill = new SolidBrush(TranslateUi.AccentColor))
        {
            g.FillPath(badgeFill, badgePath);
        }

        ChromeStyle.Text(g, "译", _badgeFont, Color.White, badge, ContentAlignment.MiddleCenter, false, false);

        var titleHeight = ChromeStyle.Measure("Translate", _titleFont).Height;
        var smallHeight = ChromeStyle.Measure("Multi-engine translation", _smallFont).Height;
        var top = (h - (titleHeight + smallHeight + 1f)) / 2f;
        ChromeStyle.Text(g, "Translate", _titleFont, TranslateUi.InkColor,
            new RectangleF(42f, top, Math.Max(0, w - 90f), titleHeight + 2f), ContentAlignment.MiddleLeft, false, true);
        ChromeStyle.Text(g, "Multi-engine translation", _smallFont, TranslateUi.HintColor,
            new RectangleF(42f, top + titleHeight + 1f, Math.Max(0, w - 90f), smallHeight + 2f), ContentAlignment.MiddleLeft, false, true);

        var close = CloseRect();
        if (_closeHover)
        {
            using var hoverPath = ChromeStyle.Round(new RectangleF(close.X, close.Y, close.Width, close.Height), 7f);
            using var hoverFill = new SolidBrush(Color.FromArgb(0xE7, 0xEC, 0xF3));
            g.FillPath(hoverFill, hoverPath);
        }

        var cx = close.X + close.Width / 2f;
        var cy = close.Y + close.Height / 2f;
        using var pen = new Pen(_closeHover ? TranslateUi.InkColor : Color.FromArgb(0x55, 0x60, 0x70), 1.6f)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
        };
        g.DrawLine(pen, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
        g.DrawLine(pen, cx + 4.5f, cy - 4.5f, cx - 4.5f, cy + 4.5f);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var over = CloseRect().Contains(e.Location);
        Cursor = over ? Cursors.Hand : Cursors.Default;
        if (over == _closeHover) return;
        _closeHover = over;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_closeHover) return;
        _closeHover = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (CloseRect().Contains(e.Location))
        {
            CloseClicked?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (FindForm() is { } form) TranslateWindowDrag.BeginDrag(form.Handle);
    }

    private Rectangle CloseRect() => new(Width - 32, (Height - 30) / 2, 30, 30);
}

internal sealed record LanguageChoice(string Text, string Code);

/// <summary>Target-language selector: rounded white box that opens a scrollable popup list.</summary>
internal sealed class TargetPicker : Control
{
    private IReadOnlyList<LanguageChoice> _items = Array.Empty<LanguageChoice>();
    private int _selectedIndex = -1;
    private bool _hover;
    private bool _wasOpenOnDown;
    private long _popupClosedAt;
    private LanguagePopup? _popup;

    public TargetPicker()
    {
        BackColor = TranslateUi.WindowColor;
        Height = 34;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleName = Loc.T("Translate to");
    }

    public event EventHandler? SelectedIndexChanged;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var clamped = _items.Count == 0 ? -1 : Math.Clamp(value, 0, _items.Count - 1);
            if (clamped == _selectedIndex) return;
            _selectedIndex = clamped;
            Invalidate();
        }
    }

    public string SelectedCode => SelectedIndex >= 0 ? _items[SelectedIndex].Code : TranslateProtocol.AutoTarget;

    public void SetItems(IReadOnlyList<LanguageChoice> items, string selectedCode)
    {
        _items = items;
        var index = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (!string.Equals(items[i].Code, selectedCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            index = i;
            break;
        }
        _selectedIndex = items.Count == 0 ? -1 : index;
        Invalidate();
    }

    protected override void OnPaint(UiGraphics g)
    {
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, w - 1f, h - 1f);
        using (var path = ChromeStyle.Round(rect, 8f))
        {
            using (var fill = new SolidBrush(_hover ? Color.FromArgb(0xFA, 0xFB, 0xFD) : Color.White))
                g.FillPath(fill, path);
            using var border = new Pen(Focused ? TranslateUi.AccentColor : TranslateUi.ControlBorderColor, Focused ? 1.5f : 1f);
            g.DrawPath(border, path);
        }

        var text = SelectedIndex >= 0 ? _items[SelectedIndex].Text : "";
        ChromeStyle.Text(g, text, Font, TranslateUi.InkColor, new RectangleF(12f, 0f, Math.Max(0, w - 38f), h),
            ContentAlignment.MiddleLeft, false, true);

        var cx = w - 17f;
        var cy = h / 2f;
        using var chevron = new Pen(Color.FromArgb(0x55, 0x60, 0x70), 1.6f)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
        };
        g.DrawLine(chevron, cx - 4f, cy - 2f, cx, cy + 2f);
        g.DrawLine(chevron, cx, cy + 2f, cx + 4f, cy - 2f);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _wasOpenOnDown = _popup is { IsDisposed: false };
        if (_wasOpenOnDown) _popup?.Close();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && !_wasOpenOnDown &&
            Environment.TickCount64 - _popupClosedAt >= 250 && ClientRectangle.Contains(e.Location))
        {
            OpenPopup();
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space || (e.Alt && e.KeyCode == Keys.Down))
        {
            e.Handled = true;
            OpenPopup();
            return;
        }
        base.OnKeyDown(e);
    }

    private void OpenPopup()
    {
        if (_popup is { IsDisposed: false } || _items.Count == 0 || FindForm() is not { } owner) return;
        var popup = new LanguagePopup(_items, SelectedIndex, RectangleToScreen(ClientRectangle), Font, index =>
        {
            if (index == SelectedIndex) return;
            SelectedIndex = index;
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        });
        _popup = popup;
        popup.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_popup, popup))
            {
                _popup = null;
                _popupClosedAt = Environment.TickCount64;
            }
            if (IsHandleCreated && !IsDisposed && FindForm() is { Visible: true }) Focus();
        };
        popup.Show(owner);
    }
}

/// <summary>Borderless rounded popup list for the target-language picker.</summary>
internal sealed class LanguagePopup : Form
{
    private const int ItemHeight = 32;
    private const int VisibleItems = 10;

    private readonly ListBox _list;
    private readonly Action<int> _picked;

    public LanguagePopup(IReadOnlyList<LanguageChoice> items, int selectedIndex, Rectangle anchorScreen, Font font, Action<int> picked)
    {
        _picked = picked;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        EnableRoundedCorners(8f);
        BackColor = TranslateUi.CardBorderColor;
        Padding = new Padding(1);

        var visible = Math.Min(items.Count, VisibleItems);
        var width = Math.Max(anchorScreen.Width, 260);
        var height = visible * ItemHeight + 2;
        ClientSize = new Size(width, height);

        var area = Screen.FromRectangle(anchorScreen).WorkingArea;
        var x = Math.Clamp(anchorScreen.Left, area.Left, Math.Max(area.Left, area.Right - width));
        var below = anchorScreen.Bottom + 4;
        var y = below + height <= area.Bottom ? below : Math.Max(area.Top, anchorScreen.Top - 4 - height);
        Location = new Point(x, y);

        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = ItemHeight,
            IntegralHeight = false,
            Font = font,
            BackColor = Color.White,
            ForeColor = TranslateUi.InkColor,
            TabStop = false,
        };
        foreach (var item in items) _list.Items.Add(item);

        if (items.Count > 0) _list.SelectedIndex = Math.Clamp(selectedIndex, 0, items.Count - 1);

        _list.DrawItem += (_, e) => OnDrawItem(e);
        _list.Click += (_, _) => Commit();
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                Commit();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        Controls.Add(_list);
        Shown += (_, _) =>
        {
            if (_list.SelectedIndex >= 0)
            {
                var top = Math.Clamp(_list.SelectedIndex - VisibleItems / 2, 0, Math.Max(0, items.Count - visible));
                _list.TopIndex = top;
            }
            _list.Focus();
        };
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }

    private void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        if (_list.Items[e.Index] is not LanguageChoice choice) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var back = new SolidBrush(selected ? Color.FromArgb(0xEA, 0xF2, 0xFD) : Color.White))
            g.FillRectangle(back, e.Bounds);

        ChromeStyle.Text(g, choice.Text, _list.Font, selected ? TranslateUi.AccentColor : TranslateUi.InkColor,
            new RectangleF(e.Bounds.X + 14f, e.Bounds.Y, e.Bounds.Width - 34f, e.Bounds.Height),
            ContentAlignment.MiddleLeft, false, false);

        if (e.Index != _list.SelectedIndex) return;
        var cx = e.Bounds.Right - 17f;
        var cy = e.Bounds.Y + e.Bounds.Height / 2f;
        using var check = new Pen(TranslateUi.AccentColor, 1.8f)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
        };
        g.DrawLine(check, cx - 4f, cy, cx - 1f, cy + 3.5f);
        g.DrawLine(check, cx - 1f, cy + 3.5f, cx + 5f, cy - 3.5f);
    }

    private void Commit()
    {
        var index = _list.SelectedIndex;
        Close();
        if (index >= 0) _picked(index);
    }
}
