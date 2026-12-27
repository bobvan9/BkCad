// Small topmost notice pill for screenshot-translate failures that happen before
// the result overlay exists (not signed in, screen capture failed, overlay could
// not be created). Mirrors the original BobIme notice form: rounded borderless
// capsule anchored near the selection's top center or the cursor, dismissed by
// left click or Esc, and stays open when it loses focus.

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using BkCad.App.Chrome;
using BkCad.Editor;
using WpfWindow = System.Windows.Window;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfFrameworkElement = System.Windows.FrameworkElement;
using WpfDrawingContext = System.Windows.Media.DrawingContext;
using WpfVisualTreeHelper = System.Windows.Media.VisualTreeHelper;

namespace BkCad.App.Translate;

internal sealed class TranslateNoticeWindow : WpfWindow
{
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const int WM_DPICHANGED = 0x02E0;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HwndTopmost = new(-1);

    internal const float PadX = 16f;
    internal const float PadY = 10f;
    internal const float MaxTextWidth = 460f;
    private const int ScreenMargin = 8;

    private static readonly Color ErrorBackground = Color.FromArgb(0xFF, 0xF4, 0xF3);
    private static readonly Color ErrorBorder = Color.FromArgb(0x4D, 0xB4, 0x23, 0x18);
    private static readonly Color NeutralBorder = Color.FromArgb(0x26, 0x1F, 0x1F, 0x1F);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    private readonly string _text;
    private readonly bool _error;
    private readonly Rectangle? _anchor;
    private readonly Font _font = TranslateUi.BodyFont();
    private readonly float _textWidth;
    private readonly float _textHeight;
    private readonly bool _wrap;
    private readonly float _widthDip;
    private readonly float _heightDip;
    private readonly Layer _layer;
    private readonly DispatcherTimer? _autoClose;
    private IntPtr _hwnd;
    private bool _closed;

    public TranslateNoticeWindow(string text, bool error, Rectangle? anchor,
        TimeSpan? autoClose = null, bool activate = true, string? title = null)
    {
        _text = text ?? "";
        _error = error;
        _anchor = anchor;
        (_textWidth, _textHeight, _wrap) = MeasureContent(_text, _font);
        _widthDip = _textWidth + PadX * 2;
        _heightDip = _textHeight + PadY * 2;

        WindowStyle = System.Windows.WindowStyle.None;
        ResizeMode = System.Windows.ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
        Title = title ?? Loc.T("Screenshot translate");
        ShowActivated = activate;
        if (!activate) Focusable = false;
        Width = _widthDip;
        Height = _heightDip;
        Cursor = WpfCursors.Arrow;
        _layer = new Layer(this);
        Content = _layer;
        if (autoClose is { } delay)
        {
            _autoClose = new DispatcherTimer { Interval = delay };
            _autoClose.Tick += (_, _) =>
            {
                _autoClose.Stop();
                if (!_closed) Close();
            };
        }
        Loaded += (_, _) =>
        {
            PlaceOnScreen();
            if (activate)
            {
                WindowFocus.Force(_hwnd);
                Activate();
                Focus();
            }
            _autoClose?.Start();
        };
    }

    internal float NoticeWidth => _widthDip;

    internal bool IsClosed => _closed;

    internal float NoticeHeight => _heightDip;

    internal bool Wrapped => _wrap;

    internal SizeF TextArea => new(_textWidth, _textHeight);

    internal static (float Width, float Height, bool Wrap) MeasureContent(string text, Font font)
    {
        var sample = string.IsNullOrEmpty(text) ? " " : text;
        var single = WpfText.Make(sample, font, Color.Black, 1.0, wrap: false, ellipsis: false, 0);
        var singleWidth = (float)single.WidthIncludingTrailingWhitespace;
        if (singleWidth <= MaxTextWidth)
            return (Math.Max(1f, (float)Math.Ceiling(singleWidth)), Math.Max(1f, (float)Math.Ceiling(single.Height)), false);
        var wrapped = WpfText.Make(text, font, Color.Black, 1.0, wrap: true, ellipsis: false, MaxTextWidth);
        return (MaxTextWidth, Math.Max(1f, (float)Math.Ceiling(wrapped.Height)), true);
    }

    internal static Point Place(Rectangle? anchor, Point cursor, Size size, Rectangle screen)
    {
        int x, y;
        if (anchor is { IsEmpty: false } region)
        {
            x = region.Left + (region.Width - size.Width) / 2;
            y = region.Top + 16;
        }
        else
        {
            x = cursor.X - size.Width / 2;
            y = cursor.Y + 24;
        }
        var minX = screen.Left + ScreenMargin;
        var minY = screen.Top + ScreenMargin;
        var maxX = Math.Max(minX, screen.Right - size.Width - ScreenMargin);
        var maxY = Math.Max(minY, screen.Bottom - size.Height - ScreenMargin);
        return new Point(Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        PlaceOnScreen();
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DPICHANGED)
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                PlaceOnScreen();
                _layer.InvalidateVisual();
            }));
        return IntPtr.Zero;
    }

    private void PlaceOnScreen()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        var dpi = WpfVisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        var width = Math.Max(1, (int)Math.Round(_widthDip * scaleX));
        var height = Math.Max(1, (int)Math.Round(_heightDip * scaleY));
        var cursor = new Point(0, 0);
        if (GetCursorPos(out var native)) cursor = new Point(native.X, native.Y);
        var location = Place(_anchor, cursor, new Size(width, height), VirtualScreen());
        SetWindowPos(_hwnd, HwndTopmost, location.X, location.Y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private static Rectangle VirtualScreen()
    {
        var x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0)
        {
            x = 0;
            y = 0;
            w = Math.Max(1, GetSystemMetrics(SM_CXSCREEN));
            h = Math.Max(1, GetSystemMetrics(SM_CYSCREEN));
        }
        return new Rectangle(x, y, w, h);
    }

    protected override void OnMouseLeftButtonDown(WpfMouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Close();
    }

    protected override void OnKeyDown(WpfKeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _autoClose?.Stop();
        _font.Dispose();
        base.OnClosed(e);
    }

    internal void Draw(WpfDrawingContext dc, double w, double h)
    {
        if (_closed || w <= 0 || h <= 0) return;
        var g = new UiGraphics(dc, w, h, WpfVisualTreeHelper.GetDpi(this).PixelsPerDip);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var pill = new RectangleF(0, 0, (float)w, (float)h);
        ChromeStyle.Fill(g, pill, 8f, _error ? ErrorBackground : Color.White);
        ChromeStyle.Stroke(g, pill, 8f, _error ? ErrorBorder : NeutralBorder, 1f);
        ChromeStyle.Text(g, _text, _font, _error ? TranslateUi.ErrorColor : TranslateUi.InkColor,
            new RectangleF(PadX, PadY, _textWidth, _textHeight), StringAlignment.Near, wrap: _wrap, ellipsis: false);
    }

    private sealed class Layer : WpfFrameworkElement
    {
        private readonly TranslateNoticeWindow _owner;

        public Layer(TranslateNoticeWindow owner)
        {
            _owner = owner;
            ClipToBounds = true;
            Focusable = false;
        }

        protected override void OnRender(WpfDrawingContext dc) => _owner.Draw(dc, ActualWidth, ActualHeight);
    }
}
