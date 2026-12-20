using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BkCad.App.Chrome;
using BkCad.App.Ui;
using BkCad.Editor;
using System.Windows.Threading;

namespace System.Windows.Forms
{
using Color = System.Drawing.Color;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;
using Matrix = System.Drawing.Drawing2D.Matrix;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfKey = System.Windows.Input.Key;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseButton = System.Windows.Input.MouseButton;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfMouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using WpfRect = System.Windows.Rect;
using Font = System.Drawing.Font;
using FontFamily = System.Drawing.FontFamily;
using Image = System.Drawing.Image;
using Brush = System.Drawing.Brush;
using SolidBrush = System.Drawing.SolidBrush;
using Pen = System.Drawing.Pen;
using ContentAlignment = System.Drawing.ContentAlignment;
internal static class RegionClip
{
    /// <summary>A GDI+ region's scan bands only tile it together; any single band is just a sliver.</summary>
    public static Geometry GeometryOf(System.Drawing.Region region)
    {
        var scans = region.GetRegionScans(new Matrix());
        if (scans.Length == 0) return new RectangleGeometry(new WpfRect(0, 0, 0, 0));
        if (scans.Length == 1)
            return new RectangleGeometry(new WpfRect(scans[0].X, scans[0].Y, Math.Max(0, scans[0].Width), Math.Max(0, scans[0].Height)));
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var r in scans)
            if (r.Width > 0 && r.Height > 0)
                group.Children.Add(new RectangleGeometry(new WpfRect(r.X, r.Y, r.Width, r.Height)));
        return group;
    }
}

/// <summary>
/// A WinForms-shaped control base hosted on WPF: layout coordinates are CSS
/// pixels (DIPs), painting goes through <see cref="UiGraphics"/> on the WPF
/// DrawingContext, and WinForms virtuals/events are re-raised from WPF input.
/// </summary>
public class Control : System.Windows.Controls.Canvas, IWin32Window, IDisposable
{
    internal double _left, _top, _w, _h;
    internal bool _wSet, _hSet;
    private bool _visible = true;
    private DockStyle _dock = DockStyle.None;
    private AnchorStyles _anchor = AnchorStyles.Top | AnchorStyles.Left;
    internal Padding _margin = new(3);
    private Padding _padding = Padding.Empty;
    private bool _autoSize;
    private AutoSizeMode _autoSizeMode = AutoSizeMode.GrowOnly;
    private Size _minimumSize = Size.Empty;
    private Size _maximumSize = Size.Empty;
    private Color _backColor = Color.Empty;
    private Color _foreColor = Color.Empty;
    private Font? _font;
    private System.Windows.Forms.Cursor? _cursor;
    private int _tabIndex;
    private bool _tabStop = true;
    private bool _loaded;
    private bool _disposed;
    private bool _capture;
    private bool _leftPressed;
    private System.Drawing.Region? _region;
    private readonly ControlCollection _controls;

    private static Font? _defaultFont;

    public Control()
    {
        _controls = CreateControlCollection();
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;
        Background = WpfBrushes.Transparent;
        Focusable = true;
        Loaded += (_, _) => { _loaded = true; OnLoadInternal(); OnHandleCreated(EventArgs.Empty); HandleCreated?.Invoke(this, EventArgs.Empty); };
        Unloaded += (_, _) => _loaded = false;
        IsEnabledChanged += (_, _) => InvalidateVisual();
    }

    protected virtual ControlCollection CreateControlCollection() => new(this);

    /// <summary>The WinForms-style child collection (index 0 is the topmost child).</summary>
    public ControlCollection Controls => _controls;

    // ---- geometry ----------------------------------------------------------

    public int Left { get => (int)Math.Round(_left); set => SetBounds(value, Top, Width, Height, BoundsSpecified.X); }

    public int Top { get => (int)Math.Round(_top); set => SetBounds(Left, value, Width, Height, BoundsSpecified.Y); }

    public int Width
    {
        get => _wSet ? (int)Math.Round(_w) : (int)Math.Round(ActualWidth);
        set => SetBounds(Left, Top, value, Height, BoundsSpecified.Width);
    }

    public int Height
    {
        get => _hSet ? (int)Math.Round(_h) : (int)Math.Round(ActualHeight);
        set => SetBounds(Left, Top, Width, value, BoundsSpecified.Height);
    }

    public int Right { get => Left + Width; set => Left = value - Width; }
    public int Bottom { get => Top + Height; set => Top = value - Height; }

    public Point Location { get => new(Left, Top); set { _left = value.X; _top = value.Y; InvalidateParentLayout(); } }

    public Size Size { get => new(Width, Height); set => SetBounds(Left, Top, value.Width, value.Height); }

    public Rectangle Bounds { get => new(Left, Top, Width, Height); set => SetBounds(value.X, value.Y, value.Width, value.Height); }

    // WinForms updates ClientSize synchronously with Bounds; WPF's ActualWidth
    // only follows after the layout pass, so prefer the values set via SetBounds.
    public Size ClientSize => new(Width, Height);

    public Rectangle ClientRectangle => new(0, 0, ClientSize.Width, ClientSize.Height);

    public void SetBounds(int x, int y, int width, int height) => SetBounds(x, y, width, height, BoundsSpecified.All);

    public void SetBounds(int x, int y, int width, int height, BoundsSpecified specified)
    {
        var changed = false;
        if ((specified & BoundsSpecified.X) != 0 && _left != x) { _left = x; changed = true; }
        if ((specified & BoundsSpecified.Y) != 0 && _top != y) { _top = y; changed = true; }
        if ((specified & BoundsSpecified.Width) != 0) { _wSet = true; if (_w != width) { _w = width; changed = true; } }
        if ((specified & BoundsSpecified.Height) != 0) { _hSet = true; if (_h != height) { _h = height; changed = true; } }
        if (!changed) return;
        InvalidateMeasure();
        InvalidateParentLayout();
    }

    // ---- appearance / state ------------------------------------------------

    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value) return;
            _visible = value;
            Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            OnVisibleChanged(EventArgs.Empty);
            VisibleChanged?.Invoke(this, EventArgs.Empty);
            InvalidateParentLayout();
        }
    }

    public void Show() => Visible = true;
    public void Hide() => Visible = false;

    public bool Enabled
    {
        get => IsEnabled;
        set => IsEnabled = value;
    }

    public Color BackColor
    {
        get => _backColor;
        set
        {
            if (_backColor == value) return;
            _backColor = value;
            OnBackColorChanged(EventArgs.Empty);
            InvalidateVisual();
        }
    }

    public Color ForeColor
    {
        get => _foreColor.A > 0 ? _foreColor : (ParentControl()?.ForeColor ?? Color.Black);
        set
        {
            if (_foreColor == value) return;
            _foreColor = value;
            OnForeColorChanged(EventArgs.Empty);
            InvalidateVisual();
        }
    }

    protected virtual void OnBackColorChanged(EventArgs e) { }

    protected virtual void OnForeColorChanged(EventArgs e) { }

    public Font Font
    {
        get => _font ?? (ParentControl()?.Font ?? DefaultFont);
        set
        {
            _font = value;
            OnFontChanged(EventArgs.Empty);
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public static Font DefaultFont => _defaultFont ??= UiFonts.Create(9f, false, System.Drawing.GraphicsUnit.Point);

    public virtual string Text { get; set; } = "";

    public System.Drawing.FontStyle FontStyle { get; set; } = System.Drawing.FontStyle.Regular;

    public new System.Windows.Forms.FlowDirection FlowDirection { get; set; } = System.Windows.Forms.FlowDirection.LeftToRight;

    public string? AccessibleName
    {
        get => _accessibleName;
        set
        {
            _accessibleName = value;
            System.Windows.Automation.AutomationProperties.SetName(this, value ?? "");
        }
    }
    private string? _accessibleName;

    public bool ContainsFocus => IsKeyboardFocusWithin;

    public Padding Padding { get => _padding; set { if (_padding.Equals(value)) return; _padding = value; InvalidateMeasure(); } }

    public Padding Margin { get => _margin; set { if (_margin.Equals(value)) return; _margin = value; InvalidateParentLayout(); } }

    public DockStyle Dock
    {
        get => _dock;
        set { if (_dock == value) return; _dock = value; InvalidateParentLayout(); InvalidateMeasure(); }
    }

    public AnchorStyles Anchor
    {
        get => _anchor;
        set => _anchor = value;
    }

    public bool AutoSize
    {
        get => _autoSize;
        set { if (_autoSize == value) return; _autoSize = value; InvalidateMeasure(); InvalidateParentLayout(); }
    }

    public AutoSizeMode AutoSizeMode { get => _autoSizeMode; set => _autoSizeMode = value; }

    public Size MinimumSize
    {
        get => _minimumSize;
        set { _minimumSize = value; InvalidateMeasure(); }
    }

    public Size MaximumSize
    {
        get => _maximumSize;
        set { _maximumSize = value; InvalidateMeasure(); InvalidateParentLayout(); }
    }

    public int TabIndex
    {
        get => _tabIndex;
        set
        {
            _tabIndex = value;
            KeyboardNavigation.SetTabIndex(this, value);
        }
    }

    public bool TabStop
    {
        get => _tabStop;
        set
        {
            _tabStop = value;
            KeyboardNavigation.SetIsTabStop(this, value);
        }
    }

    public new System.Windows.Forms.Cursor Cursor
    {
        get => _cursor ?? System.Windows.Forms.Cursor.Default;
        set
        {
            _cursor = value;
            if (value is null) base.Cursor = null;
            else base.Cursor = (System.Windows.Input.Cursor)value;
        }
    }

    public bool UseWaitCursor
    {
        get => _cursor == System.Windows.Forms.Cursor.WaitCursor;
        set => Cursor = value ? System.Windows.Forms.Cursor.WaitCursor : System.Windows.Forms.Cursor.Default;
    }

    public bool DoubleBuffered { get; set; } = true;

    public System.Drawing.Region? Region
    {
        get => _region;
        set
        {
            _region = value;
            Clip = value == null ? null : RegionClip.GeometryOf(value);
        }
    }

    public bool IsDisposed => _disposed;

    public new bool IsHandleCreated => _loaded && !_disposed;

    public int DeviceDpi
    {
        get
        {
            try
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                return (int)Math.Round(96 * dpi.DpiScaleX);
            }
            catch (InvalidOperationException)
            {
                return 96;
            }
        }
    }

    /// <summary>The HWND of the window hosting this control.</summary>
    public IntPtr Handle => WindowHandle;

    internal IntPtr WindowHandle
    {
        get
        {
            var w = Window.GetWindow(this) as Form;
            return w?.Hwnd ?? IntPtr.Zero;
        }
    }

    public bool CanFocus => IsEnabled && _visible;

    public void SetStyle(ControlStyles flag, bool value) { }

    public bool InvokeRequired => !Dispatcher.CheckAccess();

    public object? Invoke(Delegate method, params object?[]? args) => Dispatcher.Invoke(method, args ?? Array.Empty<object?>());

    public int LogicalToDeviceUnits(int value) => value;

    public IAsyncResult BeginInvoke(Delegate method, params object?[]? args) =>
        new DispatcherOpResult(Dispatcher.BeginInvoke(method, args ?? Array.Empty<object?>()));

    public IAsyncResult BeginInvoke(Action action) =>
        new DispatcherOpResult(Dispatcher.BeginInvoke(action));

    // ---- tree --------------------------------------------------------------

    internal Control? ParentControl()
    {
        var p = VisualTreeHelper.GetParent(this);
        while (p != null)
        {
            if (p is Control c) return c;
            p = VisualTreeHelper.GetParent(p);
        }
        return null;
    }

    public Control? Parent => ParentControl();

    public Form? FindForm()
    {
        DependencyObject? d = this;
        while (d != null)
        {
            if (d is Form f) return f;
            if (d is FormSurface s) return s.OwnerForm;
            d = VisualTreeHelper.GetParent(d);
        }
        return Window.GetWindow(this) as Form;
    }

    public void BringToFront() => ParentControl()?.Controls.SetChildIndex(this, 0);

    public void SendToBack()
    {
        var p = ParentControl();
        if (p == null) return;
        p.Controls.SetChildIndex(this, p.Controls.Count - 1);
    }

    public new bool Focus()
    {
        if (!IsEnabled || !_visible) return false;
        return base.Focus();
    }

    public virtual bool Focused => IsKeyboardFocused;

    // ---- capture -----------------------------------------------------------

    public bool Capture
    {
        get => _capture || Mouse.Captured == this;
        set
        {
            if (value)
            {
                if (CaptureMouse()) _capture = true;
            }
            else
            {
                _capture = false;
                if (Mouse.Captured == this) ReleaseMouseCapture();
            }
        }
    }

    protected override void OnLostMouseCapture(WpfMouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_capture)
        {
            _capture = false;
            OnMouseCaptureChanged(EventArgs.Empty);
        }
    }

    // ---- coordinates -------------------------------------------------------

    public Point PointToScreen(Point p)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var phys = base.PointToScreen(new WpfPoint(p.X, p.Y));
            return new Point((int)Math.Round(phys.X / dpi.DpiScaleX), (int)Math.Round(phys.Y / dpi.DpiScaleY));
        }
        catch (InvalidOperationException)
        {
            // The control is not connected to a presentation source yet.
            return p;
        }
    }

    public Point PointToClient(Point p)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var local = base.PointFromScreen(new WpfPoint(p.X * dpi.DpiScaleX, p.Y * dpi.DpiScaleY));
            return new Point((int)Math.Round(local.X), (int)Math.Round(local.Y));
        }
        catch (InvalidOperationException)
        {
            // The control is not connected to a presentation source yet.
            return p;
        }
    }

    public Rectangle RectangleToScreen(Rectangle r) => new(PointToScreen(r.Location), r.Size);

    public Rectangle RectangleToClient(Rectangle r) => new(PointToClient(r.Location), r.Size);

    // ---- painting ----------------------------------------------------------

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        using var g = new UiGraphics(dc, w, h, dpi.PixelsPerDip);
        OnPaintBackground(g);
        OnPaint(g);
        var args = new PaintEventArgs(g);
        OnPaint(args);
        Paint?.Invoke(this, args);
        OnAfterPaint(g, args);
    }

    protected virtual void OnAfterPaint(UiGraphics g, PaintEventArgs args)
    {
    }

    protected virtual void OnPaintBackground(UiGraphics g)
    {
        if (_backColor.A > 0) g.Clear(_backColor);
    }

    protected virtual void OnPaint(UiGraphics g)
    {
    }

    /// <summary>WinForms-style paint override (kept for panels that still draw via PaintEventArgs).</summary>
    protected virtual void OnPaint(PaintEventArgs e)
    {
    }

    public void Invalidate() => InvalidateVisual();

    public new void Refresh() => InvalidateVisual();

    public void SuspendLayout() { }

    public void ResumeLayout() { InvalidateMeasure(); }

    public void ResumeLayout(bool performLayout) { InvalidateMeasure(); }

    public void PerformLayout() { InvalidateMeasure(); UpdateLayout(); }

    // ---- layout ------------------------------------------------------------

    internal void InvalidateParentLayout()
    {
        InvalidateArrange();
        var p = VisualTreeHelper.GetParent(this);
        while (p is Control pc)
        {
            pc.InvalidateMeasure();
            p = VisualTreeHelper.GetParent(pc);
        }
        if (p is Form f) f.InvalidateFormArrange();
    }

    internal WpfSize PreferredLayoutSize() =>
        new(_wSet ? _w : DesiredSize.Width, _hSet ? _h : DesiredSize.Height);

    internal double ExplicitOrDesiredWidth => _wSet ? _w : DesiredSize.Width;

    internal double ExplicitOrDesiredHeight => _hSet ? _h : DesiredSize.Height;

    internal bool IsLayoutVisible => _visible && Visibility == Visibility.Visible;

    protected WpfSize ClampDesired(double w, double h)
    {
        if (!double.IsInfinity(w) && !double.IsNaN(w)) w = Math.Max(w, _minimumSize.Width);
        if (!double.IsInfinity(h) && !double.IsNaN(h)) h = Math.Max(h, _minimumSize.Height);
        if (_maximumSize.Width > 0) w = Math.Min(w, _maximumSize.Width);
        if (_maximumSize.Height > 0) h = Math.Min(h, _maximumSize.Height);
        return new WpfSize(Math.Max(0, w), Math.Max(0, h));
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        double maxR = 0, maxB = 0;
        foreach (UIElement u in Children)
        {
            if (u is Control c && c.IsLayoutVisible && u is not AutoScrollBar)
            {
                c.Measure(new WpfSize(double.PositiveInfinity, double.PositiveInfinity));
                var sz = c.PreferredLayoutSize();
                maxR = Math.Max(maxR, c._left + sz.Width + c._margin.Right);
                maxB = Math.Max(maxB, c._top + sz.Height + c._margin.Bottom);
            }
        }
        double pw = _wSet ? _w : (_autoSize ? maxR + _padding.Horizontal : maxR + _padding.Horizontal);
        double ph = _hSet ? _h : (_autoSize ? maxB + _padding.Vertical : maxB + _padding.Vertical);
        return ClampDesired(pw, ph);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        foreach (UIElement u in Children)
        {
            if (u is Control c && u is not AutoScrollBar)
            {
                if (!c.IsLayoutVisible) continue;
                var sz = c.PreferredLayoutSize();
                c.Arrange(new WpfRect(c._left, c._top, sz.Width, sz.Height));
            }
        }
        return finalSize;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        OnResize(EventArgs.Empty);
        Resize?.Invoke(this, EventArgs.Empty);
    }

    protected virtual void OnResize(EventArgs e)
    {
    }

    protected virtual void OnDpiChangedAfterParent(EventArgs e)
    {
    }

    internal void RaiseDpiChanged()
    {
        OnDpiChangedAfterParent(EventArgs.Empty);
        foreach (UIElement u in Children)
            if (u is Control c) c.RaiseDpiChanged();
    }

    // ---- keyboard ----------------------------------------------------------

    internal static Keys KeyDataOf(System.Windows.Input.KeyEventArgs e)
    {
        var key = e.Key == WpfKey.System ? e.SystemKey : e.Key;
        var vk = KeyInterop.VirtualKeyFromKey(key);
        var kd = (Keys)vk;
        var mods = Keyboard.Modifiers;
        if ((mods & System.Windows.Input.ModifierKeys.Shift) != 0) kd |= Keys.Shift;
        if ((mods & System.Windows.Input.ModifierKeys.Control) != 0) kd |= Keys.Control;
        if ((mods & System.Windows.Input.ModifierKeys.Alt) != 0) kd |= Keys.Alt;
        return kd;
    }

    internal static KeyEventArgs MakeKeyArgs(Keys keyData) => new()
    {
        KeyCode = keyData & Keys.KeyCode,
        KeyData = keyData,
    };

    public static Keys ModifierKeys
    {
        get
        {
            var kd = Keys.None;
            var mods = Keyboard.Modifiers;
            if ((mods & System.Windows.Input.ModifierKeys.Shift) != 0) kd |= Keys.Shift;
            if ((mods & System.Windows.Input.ModifierKeys.Control) != 0) kd |= Keys.Control;
            if ((mods & System.Windows.Input.ModifierKeys.Alt) != 0) kd |= Keys.Alt;
            return kd;
        }
    }

    protected override void OnPreviewKeyDown(WpfKeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        var kd = KeyDataOf(e);
        var msg = new Message();
        if (ProcessCmdKey(ref msg, kd))
        {
            e.Handled = true;
            return;
        }
    }

    protected override void OnKeyDown(WpfKeyEventArgs e)
    {
        var args = MakeKeyArgs(KeyDataOf(e));
        OnKeyDown(args);
        if (args.Handled || args.SuppressKeyPress) e.Handled = true;
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(WpfKeyEventArgs e)
    {
        var args = MakeKeyArgs(KeyDataOf(e));
        OnKeyUp(args);
        if (args.Handled) e.Handled = true;
        base.OnKeyUp(e);
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Text))
        {
            var args = new KeyPressEventArgs(e.Text[0]);
            OnKeyPress(args);
            if (args.Handled)
            {
                e.Handled = true;
                return;
            }
        }
        base.OnTextInput(e);
    }

    /// <summary>WinForms ProcessCmdKey with the shim Message struct.</summary>
    protected virtual bool ProcessCmdKey(ref Message msg, Keys keyData) => false;

    protected virtual void OnKeyDown(KeyEventArgs e) => KeyDown?.Invoke(this, e);

    protected virtual void OnKeyUp(KeyEventArgs e) => KeyUp?.Invoke(this, e);

    protected virtual void OnKeyPress(KeyPressEventArgs e) => KeyPress?.Invoke(this, e);

    protected virtual void OnEnter(EventArgs e) => Enter?.Invoke(this, e);

    protected virtual void OnLeave(EventArgs e) => Leave?.Invoke(this, e);

    protected virtual void OnGotFocus(EventArgs e) => GotFocus?.Invoke(this, e);

    protected virtual void OnLostFocus(EventArgs e) => LostFocus?.Invoke(this, e);

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (e.NewFocus == this)
        {
            var a = EventArgs.Empty;
            OnGotFocus(a);
            OnEnter(a);
        }
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (e.OldFocus == this)
        {
            var a = EventArgs.Empty;
            OnLostFocus(a);
            OnLeave(a);
        }
    }

    // ---- mouse -------------------------------------------------------------

    private MouseEventArgs MakeMouseArgs(WpfMouseEventArgs e, MouseButtons button, int clicks = 1)
    {
        var pt = e.GetPosition(this);
        return new MouseEventArgs
        {
            Button = button,
            Clicks = clicks,
            X = (int)Math.Round(pt.X),
            Y = (int)Math.Round(pt.Y),
            LeftButton = e.LeftButton == MouseButtonState.Pressed ? MouseButtons.Left : MouseButtons.None,
            RightButton = e.RightButton == MouseButtonState.Pressed ? MouseButtons.Right : MouseButtons.None,
            MiddleButton = e.MiddleButton == MouseButtonState.Pressed ? MouseButtons.Middle : MouseButtons.None,
        };
    }

    protected override void OnMouseDown(WpfMouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (!IsEnabled) return;
        if (Focusable) Focus();
        var button = e.ChangedButton switch
        {
            WpfMouseButton.Left => MouseButtons.Left,
            WpfMouseButton.Right => MouseButtons.Right,
            WpfMouseButton.Middle => MouseButtons.Middle,
            WpfMouseButton.XButton1 => MouseButtons.XButton1,
            _ => MouseButtons.XButton2,
        };
        var args = MakeMouseArgs(e, button, e.ClickCount);
        if (button == MouseButtons.Left) _leftPressed = true;
        OnMouseDown(args);
        if (e.ClickCount == 2) OnDoubleClick(EventArgs.Empty);
        e.Handled = true;
    }

    protected override void OnMouseUp(WpfMouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        var button = e.ChangedButton switch
        {
            WpfMouseButton.Left => MouseButtons.Left,
            WpfMouseButton.Right => MouseButtons.Right,
            WpfMouseButton.Middle => MouseButtons.Middle,
            WpfMouseButton.XButton1 => MouseButtons.XButton1,
            _ => MouseButtons.XButton2,
        };
        var args = MakeMouseArgs(e, button);
        var click = button == MouseButtons.Left && _leftPressed && IsEnabled &&
                    args.X >= 0 && args.Y >= 0 && args.X < ActualWidth && args.Y < ActualHeight;
        if (button == MouseButtons.Left) _leftPressed = false;
        OnMouseUp(args);
        if (_capture) Capture = false;
        if (click) OnClick(EventArgs.Empty);
        e.Handled = true;
    }

    protected override void OnMouseMove(WpfMouseEventArgs e)
    {
        base.OnMouseMove(e);
        var buttons = MouseButtons.None;
        if (e.LeftButton == MouseButtonState.Pressed) buttons |= MouseButtons.Left;
        if (e.RightButton == MouseButtonState.Pressed) buttons |= MouseButtons.Right;
        if (e.MiddleButton == MouseButtonState.Pressed) buttons |= MouseButtons.Middle;
        var args = MakeMouseArgs(e, buttons);
        OnMouseMove(args);
    }

    protected override void OnMouseWheel(WpfMouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var pt = e.GetPosition(this);
        var args = new MouseEventArgs
        {
            Delta = e.Delta,
            X = (int)Math.Round(pt.X),
            Y = (int)Math.Round(pt.Y),
        };
        OnMouseWheel(args);
        e.Handled = args.Handled;
    }

    protected override void OnMouseEnter(WpfMouseEventArgs e)
    {
        base.OnMouseEnter(e);
        OnMouseEnter(EventArgs.Empty);
    }

    protected override void OnMouseLeave(WpfMouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _leftPressed = false;
        OnMouseLeave(EventArgs.Empty);
    }

    protected virtual void OnMouseDown(MouseEventArgs e) => MouseDown?.Invoke(this, e);

    protected virtual void OnMouseUp(MouseEventArgs e) => MouseUp?.Invoke(this, e);

    protected virtual void OnMouseMove(MouseEventArgs e) => MouseMove?.Invoke(this, e);

    protected virtual void OnMouseWheel(MouseEventArgs e) => MouseWheel?.Invoke(this, e);

    protected virtual void OnMouseEnter(EventArgs e) => MouseEnter?.Invoke(this, e);

    protected virtual void OnMouseLeave(EventArgs e) => MouseLeave?.Invoke(this, e);

    protected virtual void OnClick(EventArgs e) => Click?.Invoke(this, e);

    protected virtual void OnDoubleClick(EventArgs e) => DoubleClick?.Invoke(this, e);

    internal void RaiseClick() => OnClick(EventArgs.Empty);

    // ---- drag & drop (form level) ------------------------------------------

    public bool AllowDrop
    {
        get => base.AllowDrop;
        set => base.AllowDrop = value;
    }

    // ---- lifecycle ---------------------------------------------------------

    protected virtual void OnLoadInternal()
    {
    }

    protected virtual void OnHandleCreated(EventArgs e)
    {
    }

    protected virtual void OnVisibleChanged(EventArgs e)
    {
    }

    protected virtual void OnFontChanged(EventArgs e)
    {
    }

    protected virtual void OnMouseCaptureChanged(EventArgs e)
    {
    }

    internal bool LoadedOnce => _loaded;

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;
        if (disposing)
        {
            foreach (UIElement u in Children) (u as Control)?.Dispose();
        }
    }

    // ---- events ------------------------------------------------------------

    public new event EventHandler<MouseEventArgs>? MouseDown;
    public new event EventHandler<MouseEventArgs>? MouseUp;
    public new event EventHandler<MouseEventArgs>? MouseMove;
    public new event EventHandler<MouseEventArgs>? MouseWheel;
    public new event EventHandler? MouseEnter;
    public new event EventHandler? MouseLeave;
    public event EventHandler? Click;
    public event EventHandler? DoubleClick;
    public new event EventHandler<KeyEventArgs>? KeyDown;
    public new event EventHandler<KeyEventArgs>? KeyUp;
    public event EventHandler<KeyPressEventArgs>? KeyPress;
    public event EventHandler? Enter;
    public event EventHandler? Leave;
    public event EventHandler? GotFocus;
    public event EventHandler? LostFocus;
    public event EventHandler? Resize;
    public event EventHandler? VisibleChanged;
    public event EventHandler? HandleCreated;
    public event EventHandler<PaintEventArgs>? Paint;
    public event EventHandler<ControlEventArgs>? ControlAdded;

    internal void RaiseControlAdded(Control c) => ControlAdded?.Invoke(this, new ControlEventArgs { Control = c });

    // internal callbacks used by FormSurface / shims
    internal void RaiseMouseCaptureChangedInternal(EventArgs e) => OnMouseCaptureChanged(e);
}

[Flags]
public enum ControlStyles
{
    UserPaint = 0x0001,
    StandardClick = 0x0002,
    Opaque = 0x0004,
    ResizeRedraw = 0x0010,
    Selectable = 0x0020,
    AllPaintingInWmPaint = 0x2000,
    OptimizedDoubleBuffer = 0x4000,
}

internal sealed class DispatcherOpResult : IAsyncResult
{
    private readonly DispatcherOperation _op;
    public DispatcherOpResult(DispatcherOperation op) => _op = op;
    public object? AsyncState => null;
    public WaitHandle AsyncWaitHandle => ((IAsyncResult)_op.Task).AsyncWaitHandle;
    public bool CompletedSynchronously => false;
    public bool IsCompleted => _op.Status is DispatcherOperationStatus.Completed or DispatcherOperationStatus.Aborted;
}

[Flags]
public enum BoundsSpecified
{
    None = 0,
    X = 1,
    Y = 2,
    Width = 4,
    Height = 8,
    Location = X | Y,
    Size = Width | Height,
    All = Location | Size,
}

/// <summary>WinForms-ordered child collection (index 0 is front/topmost).</summary>
public class ControlCollection : IEnumerable<Control>
{
    private readonly Control _owner;

    internal ControlCollection(Control owner) => _owner = owner;

    internal Control OwnerControl => _owner;

    protected System.Windows.Controls.UIElementCollection WpfChildren => _owner.Children;

    private bool IsUser(UIElement u) => u is Control && u is not AutoScrollBar;

    private List<Control> WpfOrderUsers()
    {
        var list = new List<Control>();
        foreach (UIElement u in WpfChildren)
            if (IsUser(u)) list.Add((Control)u);
        return list;
    }

    /// <summary>Children in WinForms order: index 0 is the topmost child.</summary>
    public List<Control> WinFormsOrder()
    {
        var list = WpfOrderUsers();
        list.Reverse();
        return list;
    }

    public int Count => WpfOrderUsers().Count;

    public bool HasChildren => Count > 0;

    public Control this[int index] => WinFormsOrder()[index];

    public Control? this[string name] => WinFormsOrder().FirstOrDefault(c => c.Name == name);

    public virtual void Add(Control value)
    {
        if (value == null) throw new ArgumentNullException(nameof(value));
        var oldParent = VisualTreeHelper.GetParent(value);
        if (oldParent is Control oc && oc.Children.Contains(value))
            oc.Children.Remove(value);
        // Controls.Add appends at the back of the z-order: bottom of the WPF child list.
        WpfChildren.Insert(0, value);
        _owner.InvalidateMeasure();
        _owner.InvalidateParentLayout();
        _owner.RaiseControlAdded(value);
    }

    public void AddRange(Control[] controls)
    {
        foreach (var c in controls) Add(c);
    }

    public virtual void Remove(Control value)
    {
        if (value == null) return;
        if (!WpfChildren.Contains(value)) return;
        WpfChildren.Remove(value);
        _owner.InvalidateMeasure();
        _owner.InvalidateParentLayout();
    }

    public void RemoveAt(int index)
    {
        var order = WinFormsOrder();
        if (index < 0 || index >= order.Count) return;
        Remove(order[index]);
    }

    public virtual void Clear()
    {
        foreach (var c in WpfOrderUsers()) WpfChildren.Remove(c);
        _owner.InvalidateMeasure();
        _owner.InvalidateParentLayout();
    }

    public bool Contains(Control value) => WpfChildren.Contains(value);

    public int IndexOf(Control value) => WinFormsOrder().IndexOf(value);

    public virtual void SetChildIndex(Control child, int newIndex)
    {
        if (child is null) return;
        var users = WpfOrderUsers(); // bottom..top
        var cur = users.IndexOf(child);
        if (cur < 0) return;
        var n = users.Count;
        newIndex = Math.Clamp(newIndex, 0, n - 1);
        var targetWpf = n - 1 - newIndex;
        if (targetWpf == cur) return;
        WpfChildren.Remove(child);
        users.RemoveAt(cur);
        if (targetWpf >= users.Count)
        {
            // Topmost: insert right below the scrollbar overlay if any, else at the end.
            var idx = WpfChildren.Count;
            foreach (UIElement u in WpfChildren)
                if (u is AutoScrollBar) { idx = WpfChildren.IndexOf(u); break; }
            WpfChildren.Insert(idx, child);
        }
        else
        {
            WpfChildren.Insert(WpfChildren.IndexOf(users[targetWpf]), child);
        }
        _owner.InvalidateMeasure();
    }

    public IEnumerator<Control> GetEnumerator() => WinFormsOrder().GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
}
