// Full-screen frozen snapshot with a dimmed drag-selection rectangle.
// One opaque topmost window covers the whole virtual screen (physical pixel
// bounds via SetWindowPos) so the snapshot draws through the compositor with
// no layered window; the selection is returned in physical screen pixels.

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using BkCad.App.Chrome;
using BkCad.App.Ui;
using BkCad.Editor;
using WpfWindow = System.Windows.Window;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using WpfPen = System.Windows.Media.Pen;
using WpfRectangleGeometry = System.Windows.Media.RectangleGeometry;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfFrameworkElement = System.Windows.FrameworkElement;
using WpfDrawingContext = System.Windows.Media.DrawingContext;
using WpfVisualTreeHelper = System.Windows.Media.VisualTreeHelper;
using WpfBitmapSource = System.Windows.Media.Imaging.BitmapSource;

namespace BkCad.App.Translate;

internal sealed record ScreenCapture(Bitmap Region, Rectangle ScreenRect);

internal static class ScreenCaptureOverlay
{
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private static CaptureWindow? _active;

    /// <summary>Lets the user drag a rectangle over a frozen screenshot; null when cancelled.</summary>
    public static async Task<ScreenCapture?> PickAsync(string hint)
    {
        if (_active != null) return null;
        AppLog.Info("Screen capture: grabbing virtual screen.");
        var (snapshot, bounds) = GrabVirtualScreen();
        AppLog.Info($"Screen capture: grabbed {bounds.Width}x{bounds.Height} at ({bounds.X},{bounds.Y}).");
        CaptureWindow window;
        try
        {
            AppLog.Info("Screen capture: creating overlay.");
            window = new CaptureWindow(snapshot, bounds, hint);
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
        _active = window;
        try
        {
            AppLog.Info("Screen capture: showing overlay.");
            window.Show();
            AppLog.Info("Screen capture: overlay shown.");
            var capture = await window.Result;
            if (capture == null)
                AppLog.Info("Screen capture: cancelled.");
            else
                AppLog.Info($"Screen capture: selected {capture.ScreenRect.Width}x{capture.ScreenRect.Height} at ({capture.ScreenRect.X},{capture.ScreenRect.Y}).");
            return capture;
        }
        finally
        {
            if (ReferenceEquals(_active, window)) _active = null;
        }
    }

    internal static void CancelActive() => _active?.CancelPick();

    private static (Bitmap Bitmap, Rectangle Bounds) GrabVirtualScreen()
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
        var bitmap = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bitmap))
            g.CopyFromScreen(x, y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
        return (bitmap, new Rectangle(x, y, w, h));
    }

    private sealed class CaptureWindow : WpfWindow
    {
        private const int WM_HOTKEY = 0x0312;
        private const int WM_DPICHANGED = 0x02E0;
        private const int EscHotkeyId = 0x7B01;
        private const uint MOD_NOREPEAT = 0x4000;
        private const uint VK_ESCAPE = 0x1B;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private static readonly IntPtr HwndTopmost = new(-1);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        private readonly Bitmap _bitmap;
        private readonly Rectangle _bounds;
        private readonly WpfBitmapSource _snapshot;
        private readonly string _hint;
        private readonly Layer _layer;
        // Asynchronous continuations: Finish()/Cancel() complete the result while the window
        // is still tearing down, and the awaiting flow (which shows the translate panel) must
        // not run inline inside the overlay's mouse handler.
        private readonly TaskCompletionSource<ScreenCapture?> _result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IntPtr _hwnd;
        private bool _escRegistered;
        private bool _dragging;
        private bool _finished;
        private bool _activated;
        private Point _start, _current;
        private Rectangle _selection;

        public CaptureWindow(Bitmap bitmap, Rectangle bounds, string hint)
        {
            _bitmap = bitmap;
            _bounds = bounds;
            _hint = hint ?? "";
            _snapshot = ToSource(bitmap);
            WindowStyle = System.Windows.WindowStyle.None;
            ResizeMode = System.Windows.ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            Background = System.Windows.Media.Brushes.Black;
            Left = 0;
            Top = 0;
            Width = Math.Max(1, bounds.Width);
            Height = Math.Max(1, bounds.Height);
            Cursor = WpfCursors.Cross;
            _layer = new Layer(this);
            Content = _layer;
            Loaded += (_, _) =>
            {
                PlaceOnScreen();
                WindowFocus.Force(_hwnd);
                Activate();
                Focus();
            };
            Activated += (_, _) => _activated = true;
            Deactivated += (_, _) =>
            {
                if (_activated && !_finished) Cancel();
            };
        }

        public Task<ScreenCapture?> Result => _result.Task;

        private static WpfBitmapSource ToSource(Bitmap bitmap) => BitmapConversion.ToFrozenBitmapSource(bitmap);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwnd = new WindowInteropHelper(this).Handle;
            PlaceOnScreen();
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            try
            {
                _escRegistered = RegisterHotKey(_hwnd, EscHotkeyId, MOD_NOREPEAT, VK_ESCAPE);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Translate overlay: Esc hotkey could not be registered; window key handling still works.", ex);
            }
        }

        // Re-assert the physical monitor bounds; WPF rescales a window to the
        // suggested rect when WM_DPICHANGED arrives, which breaks full coverage.
        private void PlaceOnScreen()
        {
            if (_hwnd == IntPtr.Zero) return;
            SetWindowPos(_hwnd, HwndTopmost, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && (int)wParam == EscHotkeyId)
            {
                handled = true;
                Cancel();
                return IntPtr.Zero;
            }
            if (msg == WM_DPICHANGED)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    PlaceOnScreen();
                    _layer.InvalidateVisual();
                }));
            return IntPtr.Zero;
        }

        protected override void OnClosed(EventArgs e)
        {
            if (_escRegistered)
            {
                _escRegistered = false;
                try { UnregisterHotKey(_hwnd, EscHotkeyId); }
                catch (Exception ex)
                {
                    AppLog.Warn("Translate overlay: Esc hotkey could not be unregistered.", ex);
                }
            }
            if (!_finished)
            {
                _finished = true;
                _result.TrySetResult(null);
            }
            _bitmap.Dispose();
            base.OnClosed(e);
        }

        protected override void OnMouseMove(WpfMouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                _current = FromDip(e.GetPosition(this));
                UpdateSelection();
            }
            _layer.InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(WpfMouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            _dragging = true;
            _start = _current = FromDip(e.GetPosition(this));
            UpdateSelection();
            CaptureMouse();
            _layer.InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(WpfMouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            _current = FromDip(e.GetPosition(this));
            UpdateSelection();
            if (_selection.Width < 8 || _selection.Height < 8)
            {
                _selection = Rectangle.Empty;
                _layer.InvalidateVisual();
                return;
            }
            Finish();
        }

        protected override void OnMouseRightButtonDown(WpfMouseButtonEventArgs e)
        {
            base.OnMouseRightButtonDown(e);
            Cancel();
        }

        protected override void OnKeyDown(WpfKeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                Cancel();
            }
        }

        private Point FromDip(WpfPoint p)
        {
            var w = ActualWidth > 0 ? ActualWidth : _bounds.Width;
            var h = ActualHeight > 0 ? ActualHeight : _bounds.Height;
            return new Point(
                _bounds.X + (int)Math.Round(p.X * _bounds.Width / w),
                _bounds.Y + (int)Math.Round(p.Y * _bounds.Height / h));
        }

        private WpfRect ToDip(Rectangle r)
        {
            var w = ActualWidth > 0 ? ActualWidth : _bounds.Width;
            var h = ActualHeight > 0 ? ActualHeight : _bounds.Height;
            return new WpfRect(
                (r.X - _bounds.X) * w / _bounds.Width,
                (r.Y - _bounds.Y) * h / _bounds.Height,
                r.Width * w / _bounds.Width,
                r.Height * h / _bounds.Height);
        }

        private void UpdateSelection()
        {
            var x = Math.Min(_start.X, _current.X);
            var y = Math.Min(_start.Y, _current.Y);
            var w = Math.Abs(_current.X - _start.X);
            var h = Math.Abs(_current.Y - _start.Y);
            _selection = Rectangle.Intersect(_bounds, new Rectangle(x, y, w, h));
        }

        private void Finish()
        {
            if (_finished) return;
            _finished = true;
            var sel = _selection;
            AppLog.Info($"Screen capture: finishing selection {sel.Width}x{sel.Height} at ({sel.X},{sel.Y}).");
            var crop = _bitmap.Clone(
                new Rectangle(sel.X - _bounds.X, sel.Y - _bounds.Y, sel.Width, sel.Height),
                PixelFormat.Format32bppRgb);
            _result.TrySetResult(new ScreenCapture(crop, sel));
            Close();
        }

        private void Cancel()
        {
            if (_finished) return;
            _finished = true;
            _result.TrySetResult(null);
            Close();
        }

        internal void CancelPick() => Cancel();

        internal void Draw(WpfDrawingContext dc, double w, double h)
        {
            if (w <= 0 || h <= 0) return;
            dc.DrawImage(_snapshot, new WpfRect(0, 0, w, h));
            var g = new UiGraphics(dc, w, h, WpfVisualTreeHelper.GetDpi(this).PixelsPerDip);
            using (var dim = new SolidBrush(Color.FromArgb(0x66, 0, 0, 0)))
                g.FillRectangle(dim, 0, 0, (float)w, (float)h);
            if (!_selection.IsEmpty)
            {
                var sel = ToDip(_selection);
                dc.PushClip(new WpfRectangleGeometry(sel));
                dc.DrawImage(_snapshot, new WpfRect(0, 0, w, h));
                dc.Pop();
                var pen = new WpfPen(WpfText.Brush(ThemeManager.Active.Accent), 2);
                pen.Freeze();
                dc.DrawRectangle(null, pen, new WpfRect(sel.X + 1, sel.Y + 1, Math.Max(0, sel.Width - 2), Math.Max(0, sel.Height - 2)));
            }
            DrawHint(g, w, h);
        }

        private void DrawHint(UiGraphics g, double w, double h)
        {
            var text = _hint;
            if (text.Length == 0) return;
            var font = ChromeStyle.Ui(12.5f);
            var size = ChromeStyle.Measure(g, text, font);
            const float padX = 14f, padY = 8f;
            var pillW = (float)Math.Ceiling(size.Width) + padX * 2;
            var pillH = (float)Math.Ceiling(size.Height) + padY * 2;
            var primaryW = Math.Max(1, GetSystemMetrics(SM_CXSCREEN));
            var centerX = (primaryW / 2f - _bounds.X) * (float)(w / _bounds.Width);
            var x = Math.Clamp(centerX - pillW / 2f, 16f, Math.Max(16f, (float)w - pillW - 16f));
            var y = Math.Max(16f, (24f - _bounds.Y) * (float)(h / _bounds.Height));
            var pill = new RectangleF(x, y, pillW, pillH);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            ChromeStyle.Fill(g, new RectangleF(pill.X, pill.Y + 2, pill.Width, pill.Height), 8f, Color.FromArgb(0x3D, 0, 0, 0));
            ChromeStyle.Fill(g, pill, 8f, Color.FromArgb(0xF2, 255, 255, 255));
            ChromeStyle.Stroke(g, pill, 8f, Color.FromArgb(0x26, 0x1F, 0x1F, 0x1F), 1f);
            ChromeStyle.Text(g, text, font, Color.FromArgb(0x1F, 0x1F, 0x1F),
                new RectangleF(pill.X + padX, pill.Y, (float)Math.Ceiling(size.Width) + 2, pillH),
                StringAlignment.Near, ellipsis: false);
        }

        private sealed class Layer : WpfFrameworkElement
        {
            private readonly CaptureWindow _owner;

            public Layer(CaptureWindow owner)
            {
                _owner = owner;
                ClipToBounds = true;
                Focusable = false;
            }

            protected override void OnRender(WpfDrawingContext dc) => _owner.Draw(dc, ActualWidth, ActualHeight);
        }
    }
}
