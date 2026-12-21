using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BkCad.App;
using BkCad.App.Ui;

namespace System.Windows.Forms
{
using Color = System.Drawing.Color;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using Font = System.Drawing.Font;
using FontFamily = System.Drawing.FontFamily;
using Image = System.Drawing.Image;
using Brush = System.Drawing.Brush;
using SolidBrush = System.Drawing.SolidBrush;
using Pen = System.Drawing.Pen;
using ContentAlignment = System.Drawing.ContentAlignment;
/// <summary>The form surface: fills the window client area, paints the form and forwards mouse input.</summary>
internal sealed class FormSurface : Panel
{
    private double _cornerRadius;
    private WpfSize _clipSize;
    private double _clipRadius;

    public Form OwnerForm { get; }

    public FormSurface(Form form) => OwnerForm = form;

    /// <summary>Clips the surface to a rounded rectangle of this radius (0 keeps the plain rectangle).</summary>
    internal double CornerRadius
    {
        get => _cornerRadius;
        set
        {
            if (_cornerRadius == value) return;
            _cornerRadius = value;
            UpdateCornerClip(RenderSize);
        }
    }

    // Tracks the arranged size directly: the size-changed notification arrives in a post-layout
    // pass and can be skipped, which left the rounded clip at the old width after the window grew.
    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        UpdateCornerClip(finalSize);
        return arranged;
    }

    private void UpdateCornerClip(WpfSize size)
    {
        if (_cornerRadius <= 0)
        {
            if (Clip != null) Clip = null;
            return;
        }
        if (Clip != null && _clipRadius == _cornerRadius && _clipSize == size) return;
        _clipRadius = _cornerRadius;
        _clipSize = size;
        Clip = new RectangleGeometry(new Rect(0, 0, size.Width, size.Height), _cornerRadius, _cornerRadius);
    }

    // Unlike WPF controls, a WinForms panel never sizes its frame: the client area is fixed by
    // the window. WPF arranges a stretched child at its unclipped desired size when it exceeds
    // the slot, so the content-driven size (from children's explicit bounds) must not exceed
    // the client area, or a restored window keeps its previous maximized content size.
    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var desired = base.MeasureOverride(availableSize);
        if (!double.IsInfinity(availableSize.Width)) desired.Width = Math.Min(desired.Width, availableSize.Width);
        if (!double.IsInfinity(availableSize.Height)) desired.Height = Math.Min(desired.Height, availableSize.Height);
        return desired;
    }

    protected override void OnPaint(UiGraphics g)
    {
        OwnerForm.RaisePaint(g);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        OwnerForm.RaiseMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        OwnerForm.RaiseMouseUp(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        OwnerForm.RaiseMouseMove(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        OwnerForm.RaiseMouseWheel(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        OwnerForm.RaiseMouseLeave(e);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        OwnerForm.RaiseClick(e);
    }

    internal bool HasExplicitSize => _wSet || _hSet;

    internal void SetExplicitSize(double w, double h)
    {
        _wSet = true;
        _hSet = true;
        _w = w;
        _h = h;
        InvalidateMeasure();
    }

    internal void ClearExplicitSize()
    {
        _wSet = false;
        _hSet = false;
        InvalidateMeasure();
    }
}

public class Form : Window, IWin32Window, IDisposable
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_SETICON = 0x0080;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    private readonly FormSurface _surface;
    private DialogResult _dialogResult;
    private bool _modal;
    private bool _autoSize;
    private bool _loadedOnce;
    private bool _shownOnce;
    private bool _disposed;
    private bool _formClosing;
    private bool _showIcon = true;
    private bool _maximizeBox = true;
    private bool _minimizeBox = true;
    private bool _controlBox = true;
    private FormBorderStyle _borderStyle = FormBorderStyle.Sizable;
    private FormStartPosition _startPosition = FormStartPosition.WindowsDefaultLocation;
    private bool _keyPreview;
    private bool _handleCreated;
    private bool _roundedCorners;
    private bool _borderlessResizable;
    private Color _backColor = Color.Empty;
    private bool _autoScroll;
    private Size? _pendingClientSize;

    /// <summary>The corner radius of custom-painted rounded windows (dialog frames).</summary>
    protected const float RoundedCornerRadius = 8f;

    internal bool HasRoundedCorners => _roundedCorners;

    /// <summary>Makes a borderless window transparent outside its rounded corners, so the
    /// painted frame is not squared off by an opaque window background. Call it in the
    /// constructor, after FormBorderStyle is set to None and before the window is shown.</summary>
    protected void EnableRoundedCorners(float radius = RoundedCornerRadius)
    {
        if (_roundedCorners) return;
        _roundedCorners = true;
        AllowsTransparency = true;
        base.Background = null;
        _surface.CornerRadius = radius;
    }

    /// <summary>Keeps a borderless window resizable: the system frame stays hidden and the
    /// form tests its own edges in WM_NCHITTEST. Call it in the constructor after
    /// FormBorderStyle is set to None and before the window is shown.</summary>
    protected void EnableBorderlessResize()
    {
        _borderlessResizable = true;
        ApplyBorderStyle();
    }

    public Form()
    {
        _surface = new FormSurface(this);
        Content = _surface;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Loaded += OnLoadedInternal;
        ContentRendered += OnContentRenderedInternal;
        Closing += OnClosingInternal;
        Closed += OnClosedInternal;
        Activated += (_, _) => OnActivated(EventArgs.Empty);
        // Destroying the handle during Close() raises Deactivated while the window is already
        // closing; forwarding that to OnDeactivate (which closes on focus loss) would re-enter
        // Close() and WPF throws InvalidOperationException for the nested call.
        Deactivated += (_, _) =>
        {
            if (_formClosing || _disposed) return;
            OnDeactivate(EventArgs.Empty);
            Deactivate?.Invoke(this, EventArgs.Empty);
        };
        SourceInitialized += OnSourceInitializedInternal;
        DpiChanged += (_, _) =>
        {
            _surface.RaiseDpiChanged();
            Invalidate();
            OnDpiChanged(new DpiChangedEventArgs());
        };
        SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Width == 0 && e.PreviousSize.Height == 0) return;
            OnResize(EventArgs.Empty);
            Resize?.Invoke(this, EventArgs.Empty);
        };
        // WinForms raises Resize when the window is minimized too; WPF's SizeChanged does not.
        StateChanged += (_, _) =>
        {
            OnResize(EventArgs.Empty);
            Resize?.Invoke(this, EventArgs.Empty);
        };
    }

    // ---- identity / chrome -------------------------------------------------

    public string Text { get => Title; set => Title = value; }

    public FormBorderStyle FormBorderStyle
    {
        get => _borderStyle;
        set
        {
            _borderStyle = value;
            ApplyBorderStyle();
        }
    }

    private bool IsFixedSizeStyle => _borderStyle is FormBorderStyle.FixedDialog or FormBorderStyle.FixedSingle
        or FormBorderStyle.FixedToolWindow || (_borderStyle == FormBorderStyle.None && !_borderlessResizable);

    private void ApplyBorderStyle()
    {
        switch (_borderStyle)
        {
            case FormBorderStyle.None:
                WindowStyle = WindowStyle.None;
                ResizeMode = _borderlessResizable ? ResizeMode.CanResize : ResizeMode.NoResize;
                break;
            case FormBorderStyle.FixedDialog:
            case FormBorderStyle.FixedSingle:
            case FormBorderStyle.Fixed3D:
            case FormBorderStyle.FixedToolWindow:
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.NoResize;
                break;
            case FormBorderStyle.SizableToolWindow:
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                break;
            default:
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                break;
        }
        if (_borderStyle == FormBorderStyle.None)
        {
            // Custom painted windows keep no system frame; allow content to define size.
            base.WindowStyle = WindowStyle.None;
        }
        UpdateSizeToContent();
    }

    public FormStartPosition StartPosition
    {
        get => _startPosition;
        set
        {
            _startPosition = value;
            WindowStartupLocation = value switch
            {
                FormStartPosition.CenterScreen => WindowStartupLocation.CenterScreen,
                FormStartPosition.CenterParent => WindowStartupLocation.CenterOwner,
                _ => WindowStartupLocation.Manual,
            };
        }
    }

    public bool ShowIcon
    {
        get => _showIcon;
        set { _showIcon = value; ApplyStyleBits(); }
    }

    public bool MaximizeBox
    {
        get => _maximizeBox;
        set { _maximizeBox = value; ApplyStyleBits(); }
    }

    public bool MinimizeBox
    {
        get => _minimizeBox;
        set { _minimizeBox = value; ApplyStyleBits(); }
    }

    public bool ControlBox
    {
        get => _controlBox;
        set { _controlBox = value; ApplyStyleBits(); }
    }

    public bool KeyPreview { get => _keyPreview; set => _keyPreview = value; }

    public new bool Visible
    {
        get => IsVisible;
        set
        {
            if (value) { if (!IsVisible) Show(); }
            else if (IsVisible) Hide();
        }
    }

    public bool Enabled { get => IsEnabled; set => IsEnabled = value; }

    public bool DoubleBuffered { get; set; } = true;

    public Control? ActiveControl { get; set; }

    public bool InvokeRequired => !Dispatcher.CheckAccess();

    public object? Invoke(Delegate method, params object?[]? args) => Dispatcher.Invoke(method, args ?? Array.Empty<object?>());

    public IAsyncResult BeginInvoke(Delegate method, params object?[]? args) =>
        new DispatcherOpResult(Dispatcher.BeginInvoke(method, args ?? Array.Empty<object?>()));

    public IAsyncResult BeginInvoke(Action action) => new DispatcherOpResult(Dispatcher.BeginInvoke(action));

    public AutoScaleMode AutoScaleMode { get; set; } = System.Windows.Forms.AutoScaleMode.Dpi;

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

    public bool ResizeRedraw { get; set; }

    public bool Capture { get => _surface.Capture; set => _surface.Capture = value; }

    private System.Drawing.Icon? _icon;

    public System.Drawing.Icon? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            try
            {
                base.Icon = value == null
                    ? null
                    : System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                        value.Handle, Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
            catch (Exception ex)
            {
                AppLog.Warn("Window icon could not be converted for WPF.", ex);
            }
        }
    }

    private System.Drawing.Region? _region;

    public System.Drawing.Region? Region
    {
        get => _region;
        set
        {
            _region = value;
            _surface.Clip = value == null ? null : RegionClip.GeometryOf(value);
        }
    }

    public void CenterToScreen()
    {
        var wa = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(
            wa.Left + Math.Max(0, (wa.Width - Width) / 2),
            wa.Top + Math.Max(0, (wa.Height - Height) / 2));
    }

    private static int Dip(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : (int)Math.Round(v);

    public new int Left
    {
        get => Dip(double.IsNaN(base.Left) ? 0 : base.Left);
        set => base.Left = value;
    }

    public new int Top
    {
        get => Dip(double.IsNaN(base.Top) ? 0 : base.Top);
        set => base.Top = value;
    }

    public new int Width
    {
        get => Dip(double.IsNaN(base.Width) ? ActualWidth : base.Width);
        set => base.Width = value;
    }

    public new int Height
    {
        get => Dip(double.IsNaN(base.Height) ? ActualHeight : base.Height);
        set => base.Height = value;
    }

    public int Right { get => Left + Width; set => Left = value - Width; }

    public int Bottom { get => Top + Height; set => Top = value - Height; }

    public void SetStyle(ControlStyles flag, bool value) { }

    public void BringToFront() => Activate();

    public bool AutoScroll
    {
        get => _autoScroll;
        set { _autoScroll = value; _surface.AutoScroll = value; }
    }

    public Point AutoScrollPosition
    {
        get => _surface.AutoScrollPosition;
        set => _surface.AutoScrollPosition = value;
    }

    public new FormWindowState WindowState
    {
        get => (FormWindowState)base.WindowState;
        set => base.WindowState = (System.Windows.WindowState)value;
    }

    public bool AutoSize
    {
        get => _autoSize;
        set
        {
            _autoSize = value;
            UpdateSizeToContent();
        }
    }

    public AutoSizeMode AutoSizeMode { get; set; }

    public Padding Padding { get => _surface.Padding; set => _surface.Padding = value; }

    public Size MinimumSize
    {
        get => new((int)Math.Round(MinWidth), (int)Math.Round(MinHeight));
        set { MinWidth = value.Width; MinHeight = value.Height; }
    }

    public Size MaximumSize
    {
        get => new((int)Math.Round(MaxWidth), (int)Math.Round(MaxHeight));
        set { MaxWidth = value.Width; MaxHeight = value.Height; }
    }

    public Color BackColor
    {
        get => _backColor;
        set
        {
            _backColor = value;
            _surface.BackColor = value;
            base.Background = _roundedCorners || value.A == 0
                ? null
                : new SolidColorBrush(System.Windows.Media.Color.FromArgb(value.A, value.R, value.G, value.B));
        }
    }

    public Color ForeColor
    {
        get => _surface.ForeColor;
        set => _surface.ForeColor = value;
    }

    public Font Font
    {
        get => _surface.Font;
        set => _surface.Font = value;
    }

    public bool UseWaitCursor
    {
        get => Mouse.OverrideCursor == System.Windows.Input.Cursors.Wait;
        set => Mouse.OverrideCursor = value ? System.Windows.Input.Cursors.Wait : null;
    }

    public ControlCollection Controls => _surface.Controls;

    public new Form? Owner
    {
        get => base.Owner as Form;
        set => base.Owner = value;
    }

    internal bool IsModal => _modal;

    public Button? AcceptButton { get; set; }

    public Button? CancelButton { get; set; }

    // ---- geometry ----------------------------------------------------------

    public new Size Size
    {
        get => new(Width, Height);
        set { Width = value.Width; Height = value.Height; }
    }

    public Size ClientSize
    {
        get => new((int)Math.Round(_surface.ActualWidth), (int)Math.Round(_surface.ActualHeight));
        set
        {
            if (_borderStyle == FormBorderStyle.None && _borderlessResizable)
            {
                // A borderless window has no frame to add: the client area is the whole window.
                Width = value.Width;
                Height = value.Height;
                return;
            }
            _surface.SetExplicitSize(value.Width, value.Height);
            if (IsFixedSizeStyle || _autoSize)
            {
                UpdateSizeToContent();
                return;
            }
            if (_surface.ActualWidth > 0 && ActualWidth > _surface.ActualWidth)
            {
                var fw = ActualWidth - _surface.ActualWidth;
                var fh = ActualHeight - _surface.ActualHeight;
                Width = (int)Math.Round(value.Width + fw);
                Height = (int)Math.Round(value.Height + fh);
            }
            else
            {
                _pendingClientSize = value;
            }
        }
    }

    public Rectangle ClientRectangle => new(0, 0, ClientSize.Width, ClientSize.Height);

    public Point Location
    {
        get => new(Left, Top);
        set { Left = value.X; Top = value.Y; }
    }

    public Rectangle Bounds
    {
        get => new(Left, Top, Width, Height);
        set { Left = value.X; Top = value.Y; Width = value.Width; Height = value.Height; }
    }

    public int DeviceDpi
    {
        get
        {
            try
            {
                var dpi = VisualTreeHelper.GetDpi(_surface);
                return (int)Math.Round(96 * dpi.DpiScaleX);
            }
            catch (InvalidOperationException)
            {
                return 96;
            }
        }
    }

    public int LogicalToDeviceUnits(int value) => value;

    public event EventHandler? Deactivate;

    internal IntPtr Hwnd => new WindowInteropHelper(this).Handle;

    public IntPtr Handle => Hwnd;

    public bool IsDisposed => _disposed;

    public new bool IsHandleCreated => _handleCreated && !_disposed;

    public Point PointToClient(Point p) => _surface.PointToClient(p);

    public Point PointToScreen(Point p) => _surface.PointToScreen(p);

    public Rectangle RectangleToScreen(Rectangle r) => _surface.RectangleToScreen(r);

    // ---- custom paint / input forwarding -----------------------------------

    internal void RaisePaint(UiGraphics g)
    {
        OnPaint(g);
        OnPaint(new PaintEventArgs(g));
    }

    internal void RaiseMouseDown(MouseEventArgs e) => OnMouseDown(e);
    internal void RaiseMouseUp(MouseEventArgs e) => OnMouseUp(e);
    internal void RaiseMouseMove(MouseEventArgs e) => OnMouseMove(e);
    internal void RaiseMouseWheel(MouseEventArgs e) => OnMouseWheel(e);
    internal void RaiseMouseLeave(EventArgs e) => OnMouseLeave(e);
    internal void RaiseClick(EventArgs e) => OnClick(e);

    protected virtual void OnPaint(UiGraphics g) { }

    protected virtual void OnPaint(PaintEventArgs e) { }

    protected virtual void OnMouseDown(MouseEventArgs e) => MouseDown?.Invoke(this, e);
    protected virtual void OnMouseUp(MouseEventArgs e) => MouseUp?.Invoke(this, e);
    protected virtual void OnMouseMove(MouseEventArgs e) => MouseMove?.Invoke(this, e);
    protected virtual void OnMouseWheel(MouseEventArgs e) => MouseWheel?.Invoke(this, e);
    protected virtual void OnMouseLeave(EventArgs e) => MouseLeave?.Invoke(this, e);
    protected virtual void OnClick(EventArgs e) => Click?.Invoke(this, e);

    public void Invalidate()
    {
        _surface.InvalidateVisual();
    }

    public void Refresh()
    {
        _surface.InvalidateVisual();
    }

    public void SuspendLayout() { }

    public void ResumeLayout() { }

    public void ResumeLayout(bool performLayout) { }

    protected void SetBounds(int x, int y, int w, int h)
    {
        Left = x;
        Top = y;
        Width = w;
        Height = h;
    }

    internal void InvalidateFormArrange() => _surface.InvalidateMeasure();

    // ---- keyboard ----------------------------------------------------------

    protected virtual bool ProcessCmdKey(ref Message msg, Keys keyData) => false;

    protected virtual CreateParams CreateParams => new();

    protected virtual void WndProc(ref Message m) { }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        var m = new Message { HWnd = hwnd, Msg = msg, WParam = wParam, LParam = lParam };
        WndProc(ref m);
        if (m.Result != IntPtr.Zero)
        {
            handled = true;
            return m.Result;
        }
        return IntPtr.Zero;
    }

    protected virtual bool ShowWithoutActivation => false;

    protected virtual void OnDpiChanged(DpiChangedEventArgs e) { }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        var kd = Control.KeyDataOf(e);
        var msg = new Message();
        if (ProcessCmdKey(ref msg, kd))
        {
            e.Handled = true;
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (key == Key.Escape && CancelButton is { IsEnabled: true, Visible: true } cancel)
        {
            cancel.PerformClick();
            e.Handled = true;
            return;
        }
        if (key == Key.Enter && AcceptButton is { IsEnabled: true, Visible: true } accept)
        {
            var multiline = focused is System.Windows.Controls.TextBox tb && tb.AcceptsReturn;
            if (!multiline)
            {
                accept.PerformClick();
                e.Handled = true;
                return;
            }
        }
        if (_keyPreview)
        {
            var args = Control.MakeKeyArgs(kd);
            OnKeyDown(args);
            if (args.Handled || args.SuppressKeyPress) e.Handled = true;
        }
    }

    protected virtual void OnKeyDown(KeyEventArgs e) => KeyDown?.Invoke(this, e);

    // ---- modal / lifecycle -------------------------------------------------

    public new DialogResult DialogResult
    {
        get => _dialogResult;
        set
        {
            _dialogResult = value;
            if (_modal && value != DialogResult.None) Close();
        }
    }

    public DialogResult ShowDialog() => ShowDialog(null);

    public DialogResult ShowDialog(object? owner)
    {
        if (owner is Window w0 && !ReferenceEquals(w0, this))
        {
            try
            {
                if (w0.IsLoaded || new WindowInteropHelper(w0).Handle != IntPtr.Zero) base.Owner = w0;
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Warn("Dialog owner could not be attached; showing as an ownerless dialog.", ex);
            }
        }
        if (WindowStartupLocation == WindowStartupLocation.CenterOwner && Owner == null)
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _modal = true;
        _dialogResult = DialogResult.None;
        bool? r;
        try
        {
            r = base.ShowDialog();
        }
        finally
        {
            _modal = false;
        }
        if (_dialogResult != DialogResult.None) return _dialogResult;
        return r == true ? DialogResult.OK : DialogResult.Cancel;
    }

    public void Show(object? owner)
    {
        if (owner is Window w0 && !ReferenceEquals(w0, this))
        {
            try
            {
                if (w0.IsLoaded || new WindowInteropHelper(w0).Handle != IntPtr.Zero) base.Owner = w0;
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Warn("Window owner could not be attached.", ex);
            }
        }
        Show();
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            try
            {
                if (IsVisible || _loadedOnce) Close();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Window could not be closed cleanly during dispose.", ex);
            }
            _surface.Dispose();
        }
        _disposed = true;
    }

    // ---- internals: events -------------------------------------------------

    protected virtual void OnWindowSourceInitialized(IntPtr hwnd) { }

    protected virtual void OnHandleCreated(EventArgs e) { }

    private void OnSourceInitializedInternal(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        _handleCreated = true;
        var cp = CreateParams;
        if (ShowWithoutActivation || (cp.ExStyle & WS_EX_NOACTIVATE) != 0)
        {
            ShowActivated = false;
            cp.ExStyle |= WS_EX_NOACTIVATE;
        }
        if ((cp.ExStyle & WS_EX_TOOLWINDOW) != 0) ShowInTaskbar = false;
        ApplyCreateParams(hwnd, cp);
        System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook(WndProcHook);
        OnHandleCreated(EventArgs.Empty);
        OnWindowSourceInitialized(hwnd);
        ApplyStyleBits();
        if (_pendingClientSize is { } cs && !IsFixedSizeStyle && !_autoSize)
        {
            _pendingClientSize = null;
            if (_surface.ActualWidth > 0 && ActualWidth > _surface.ActualWidth)
            {
                var fw = ActualWidth - _surface.ActualWidth;
                var fh = ActualHeight - _surface.ActualHeight;
                Width = (int)Math.Round(cs.Width + fw);
                Height = (int)Math.Round(cs.Height + fh);
            }
            else
            {
                Width = cs.Width + 16;
                Height = cs.Height + 39;
            }
        }
    }

    private static void ApplyCreateParams(IntPtr hwnd, CreateParams cp)
    {
        var changed = false;
        if (cp.ExStyle != 0)
        {
            var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            var next = ex | (uint)cp.ExStyle;
            if ((cp.ExStyle & WS_EX_TOOLWINDOW) != 0) next &= ~(long)WS_EX_APPWINDOW;
            if (next != ex)
            {
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(next));
                changed = true;
            }
        }
        if (cp.Style != 0)
        {
            var style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            var next = style | (uint)cp.Style;
            if (next != style)
            {
                SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(next));
                changed = true;
            }
        }
        if (changed) RefreshWindowFrame(hwnd);
    }

    private static void RefreshWindowFrame(IntPtr hwnd) =>
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

    private void ApplyStyleBits()
    {
        if (!_handleCreated) return;
        var hwnd = Hwnd;
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        var next = style;
        if (!_minimizeBox) next &= ~(long)WS_MINIMIZEBOX;
        if (!_maximizeBox) next &= ~(long)WS_MAXIMIZEBOX;
        if (!_controlBox) next &= ~(long)WS_SYSMENU;
        if (!_showIcon) next &= ~(long)WS_SYSMENU;
        if (next != style)
        {
            SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(next));
            RefreshWindowFrame(hwnd);
        }
        if (!_showIcon)
        {
            SendMessage(hwnd, WM_SETICON, IntPtr.Zero, IntPtr.Zero);
            SendMessage(hwnd, WM_SETICON, new IntPtr(1), IntPtr.Zero);
        }
    }

    private void UpdateSizeToContent()
    {
        if (_autoSize || IsFixedSizeStyle)
        {
            if (_surface.HasExplicitSize || _autoSize)
                SizeToContent = SizeToContent.WidthAndHeight;
        }
        else
        {
            SizeToContent = SizeToContent.Manual;
        }
    }

    private void OnLoadedInternal(object? sender, RoutedEventArgs e)
    {
        if (!_loadedOnce)
        {
            _loadedOnce = true;
            OnLoad(EventArgs.Empty);
            Load?.Invoke(this, EventArgs.Empty);
            FocusInitialControl();
        }
    }

    private void FocusInitialControl()
    {
        if (Keyboard.FocusedElement is DependencyObject fo && System.Windows.Window.GetWindow(fo) == this && fo != this) return;
        if (ActiveControl is { IsEnabled: true } ac && ac.Focus()) return;
        foreach (var c in EnumerateFocusable(_surface))
        {
            if (c.Focus()) return;
        }
    }

    private static IEnumerable<Control> EnumerateFocusable(Control root)
    {
        foreach (var c in root.Controls)
        {
            if (c.TabStop && c.IsEnabled && c.Visibility == Visibility.Visible)
            {
                yield return c;
                yield break;
            }
            foreach (var inner in EnumerateFocusable(c)) yield return inner;
        }
    }

    private void OnContentRenderedInternal(object? sender, EventArgs e)
    {
        if (!_shownOnce)
        {
            _shownOnce = true;
            OnShown(EventArgs.Empty);
            Shown?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnClosingInternal(object? sender, CancelEventArgs e)
    {
        var args = new FormClosingEventArgs(CloseReason.UserClosing);
        OnFormClosing(args);
        FormClosing?.Invoke(this, args);
        if (args.Cancel) e.Cancel = true;
        else _formClosing = true;
    }

    private void OnClosedInternal(object? sender, EventArgs e)
    {
        var args = new FormClosedEventArgs(CloseReason.UserClosing);
        try
        {
            OnFormClosed(args);
            FormClosed?.Invoke(this, args);
        }
        finally
        {
            _formClosing = false;
            _disposed = true;
            _handleCreated = false;
            try { _surface.Dispose(); }
            catch (ObjectDisposedException) { }
        }
    }

    protected virtual void OnLoad(EventArgs e) { }

    protected virtual void OnShown(EventArgs e) { }

    protected virtual void OnFormClosing(FormClosingEventArgs e) { }

    protected virtual void OnFormClosed(FormClosedEventArgs e) { }

    protected virtual void OnActivated(EventArgs e) { }

    protected virtual void OnDeactivate(EventArgs e) { }

    protected virtual void OnResize(EventArgs e) { }

    // ---- events ------------------------------------------------------------

    public event EventHandler? Load;
    public event EventHandler? Shown;
    public event EventHandler? FormClosing;
    public event EventHandler? FormClosed;
    public event EventHandler? Resize;
    public new event EventHandler<KeyEventArgs>? KeyDown;
    public new event EventHandler<MouseEventArgs>? MouseDown;
    public new event EventHandler<MouseEventArgs>? MouseUp;
    public new event EventHandler<MouseEventArgs>? MouseMove;
    public new event EventHandler<MouseEventArgs>? MouseWheel;
    public new event EventHandler? MouseLeave;
    public new event EventHandler? Click;
}
}
