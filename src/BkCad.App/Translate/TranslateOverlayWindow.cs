using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using BkCad.App.Chrome;
using BkCad.Editor;
using WpfWindow = System.Windows.Window;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using WpfSize = System.Windows.Size;
using WpfPen = System.Windows.Media.Pen;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;
using WpfFrameworkElement = System.Windows.FrameworkElement;
using WpfDrawingContext = System.Windows.Media.DrawingContext;
using WpfVisualTreeHelper = System.Windows.Media.VisualTreeHelper;
using WpfBitmapSource = System.Windows.Media.Imaging.BitmapSource;
using WpfBitmapFrame = System.Windows.Media.Imaging.BitmapFrame;
using WpfBitmapCreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions;
using WpfBitmapCacheOption = System.Windows.Media.Imaging.BitmapCacheOption;
using WpfTimer = System.Windows.Threading.DispatcherTimer;

namespace BkCad.App.Translate;

/// <summary>
/// In-place result overlay drawn on the selected screen region. It starts in a waiting
/// state (sampled background + spinner + status line), then turns into the translated
/// single block that auto-fits the selection, with copy/close icons, scrolling when the
/// minimum font does not fit, and in-place error text.
/// </summary>
internal sealed class TranslateOverlayWindow : WpfWindow
{
    internal const int WaitingStatusDelayMs = 400;
    internal const int WaitingCountUpdateMs = 500;
    private const int CopyDoneMs = 1500;
    private const int ToastMs = 2200;
    private const int SpinnerIntervalMs = 30;
    private const int ErrorMinFontPt = 12;
    private const float WaitingStatusGap = 10f;
    private const float WaitingStatusMargin = 12f;
    private const float IconButtonSize = 28f;
    private const float IconGap = 6f;
    private const float IconMargin = 8f;
    private const float IconTextGap = 8f;
    private const float IconGlyphSize = 14f;
    private const float IconMaxWidthShare = 0.35f;
    private const int PillPadX = 12;
    private const int PillPadY = 6;
    private const int PillMargin = 10;
    private const float ScrollbarWidth = 5f;
    private const float ScrollbarInset = 2f;
    private const float ScrollbarGap = 2f;
    private const float MinThumbHeight = 16f;
    private const float ScrollbarReserve = ScrollbarWidth + ScrollbarInset * 2f + ScrollbarGap;

    private const int WM_HOTKEY = 0x0312;
    private const int WM_DPICHANGED = 0x02E0;
    private const int EscHotkeyId = 0x7B02;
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

    private static readonly Color ErrorColor = Color.FromArgb(0xB4, 0x23, 0x18);
    private static readonly Color ErrorPillFill = Color.FromArgb(0xF8, 0xFF, 0xF1, 0xF0);
    private static readonly Color ErrorPillBorder = Color.FromArgb(0x4D, 0xB4, 0x23, 0x18);
    private static readonly Color ErrorTextOnDark = Color.FromArgb(255, 255, 158, 150);

    private readonly record struct IconMetrics(
        float Scale, float Margin, float Size, float Gap,
        RectangleF CopyRect, RectangleF CloseRect, float ReserveWidth, float ReserveBottom);

    private sealed class DrawnBlock
    {
        public RectangleF Box { get; init; }
        public Color Foreground { get; init; }
        public Font Font { get; init; } = null!;
        public IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();
        public float LineHeight { get; init; }
        public float ContentHeight { get; init; }
        public bool Scrollable { get; init; }
        public float ScrollOffset { get; set; }
        public RectangleF ScrollTrack { get; set; }
        public RectangleF ScrollThumb { get; set; }
        public float MaxScroll => Math.Max(0f, ContentHeight - Box.Height);
    }

    private readonly Bitmap _crop;
    private readonly Rectangle _bounds;
    private readonly WpfBitmapSource _snapshot;
    private readonly Layer _layer;
    private readonly int _overlayFontPt;
    private readonly float _overlayFontPx;
    private readonly Dictionary<(bool Bold, float FontPx), Font> _fonts = new();
    private readonly Font _pillFont = UiFonts.Create(13f, false, GraphicsUnit.Pixel);
    private readonly WpfTimer _spinnerTimer = new() { Interval = TimeSpan.FromMilliseconds(SpinnerIntervalMs) };
    private readonly WpfTimer _feedbackTimer = new();
    private readonly Stopwatch _spinnerClock = new();
    private readonly Color _background;
    private readonly Color _foreground;
    private readonly Color _waitingForeground;
    private IntPtr _hwnd;
    private bool _escRegistered;
    private bool _waiting;
    private bool _activated;
    private bool _closed;
    private string? _errorText;
    private string? _resultText;
    private string? _copyError;
    private bool _copyDone;
    private string? _waitService;
    private TranslateWaitPhase? _waitPhase;
    private long _waitPhaseSeenMs;
    private int _waitReceivedChars;
    private TranslateWaitPhase? _shownWaitPhase;
    private int _shownWaitChars;
    private long _shownWaitCountMs;
    private string? _waitingStatusText;
    private float _layoutW;
    private float _layoutH;
    private bool _layoutDirty = true;
    private IconMetrics _icons;
    private RectangleF _copyButton;
    private RectangleF _closeButton;
    private bool _hoverCopy;
    private bool _hoverClose;
    private DrawnBlock? _block;
    private float _scrollOffset;
    private int _fittedFontPt;
    private float _errorFontPx;
    private IReadOnlyList<string> _errorLines = Array.Empty<string>();
    private float _errorLineHeight;
    private RectangleF _errorContent;
    private float _errorScroll;
    private float _errorMaxScroll;
    private DrawnBlock? _dragBlock;
    private float _dragGrab;

    public TranslateOverlayWindow(Bitmap crop, Rectangle screenBounds, int minFontPt)
    {
        _crop = crop;
        _bounds = screenBounds;
        _snapshot = ToSource(crop);
        _overlayFontPt = TranslateLayout.ClampOverlayFontPt(minFontPt);
        _fittedFontPt = _overlayFontPt;
        _overlayFontPx = TranslateLayout.OverlayFontPx(_overlayFontPt, 96f);
        _background = TranslateLayout.SampleBackground(crop, new Rectangle(0, 0, crop.Width, crop.Height)) ?? Color.White;
        _foreground = TranslateLayout.ContrastColor(_background);
        _waitingForeground = _foreground;
        _waiting = true;

        WindowStyle = System.Windows.WindowStyle.None;
        ResizeMode = System.Windows.ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
        Background = System.Windows.Media.Brushes.Black;
        Title = Loc.T("Screenshot translate");
        Left = 0;
        Top = 0;
        Width = Math.Max(1, screenBounds.Width);
        Height = Math.Max(1, screenBounds.Height);
        _layer = new Layer(this);
        Content = _layer;

        _feedbackTimer.Tick += (_, _) =>
        {
            _feedbackTimer.Stop();
            _copyDone = false;
            _copyError = null;
            _layer.InvalidateVisual();
        };
        _spinnerTimer.Tick += (_, _) =>
        {
            if (!_waiting) return;
            AdvanceWaitingStatus();
            _layer.InvalidateVisual();
        };
        Loaded += (_, _) =>
        {
            PlaceOnScreen();
            WindowFocus.Force(_hwnd);
            Activate();
            Focus();
            if (_waiting) StartWaitingClock();
        };
        Activated += (_, _) => _activated = true;
        Deactivated += (_, _) =>
        {
            if (!_activated || _closed) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_closed) Close();
            }));
        };
    }

    internal bool IsClosed => _closed;

    internal int FittedFontPt => _fittedFontPt;

    internal static string? WaitingStatusText(TranslateWaitPhase phase, int receivedChars, string service)
    {
        return phase switch
        {
            TranslateWaitPhase.Recognizing => Loc.T("Recognizing text on this PC…"),
            TranslateWaitPhase.WaitingResponse => Loc.F("Sent. Waiting for {0}…", service),
            TranslateWaitPhase.Receiving when receivedChars > 0 => Loc.F("{0} responded. Receiving translation (received {1} characters)…", service, receivedChars),
            TranslateWaitPhase.Receiving => Loc.F("{0} responded. Receiving translation…", service),
            _ => null,
        };
    }

    internal void SetWaitingService(string service) => _waitService = service;

    /// <summary>Thread-safe progress from the translation task; phases persist 400 ms before being shown.</summary>
    internal void PostProgress(TranslateWaitPhase phase)
    {
        if (_closed) return;
        if (Dispatcher.CheckAccess()) SetWaitingProgress(phase);
        else Dispatcher.BeginInvoke(new Action(() => SetWaitingProgress(phase)));
    }

    private void SetWaitingProgress(TranslateWaitPhase phase)
    {
        if (_closed || !_waiting) return;
        if (phase == TranslateWaitPhase.Receiving) _waitReceivedChars = Math.Max(_waitReceivedChars, 0);
        if (_waitPhase is null || phase > _waitPhase)
        {
            _waitPhase = phase;
            _waitPhaseSeenMs = _spinnerClock.ElapsedMilliseconds;
        }
    }

    private void StartWaitingClock()
    {
        if (_spinnerClock.IsRunning) return;
        _spinnerClock.Start();
        _spinnerTimer.Start();
    }

    private void AdvanceWaitingStatus()
    {
        if (!_waiting) return;
        var now = _spinnerClock.ElapsedMilliseconds;
        var service = string.IsNullOrEmpty(_waitService) ? TranslateEngines.ShortNameOf(ScreenshotTranslateClient.DoubaoEngine) : _waitService;
        if (_waitPhase is { } phase && _waitPhase != _shownWaitPhase && now - _waitPhaseSeenMs >= WaitingStatusDelayMs)
        {
            _shownWaitPhase = phase;
            _shownWaitChars = phase == TranslateWaitPhase.Receiving ? _waitReceivedChars : 0;
            _shownWaitCountMs = now;
            _waitingStatusText = WaitingStatusText(phase, _shownWaitChars, service);
            return;
        }
        if (_shownWaitPhase == TranslateWaitPhase.Receiving && _waitPhase == TranslateWaitPhase.Receiving
            && _waitReceivedChars != _shownWaitChars && now - _shownWaitCountMs >= WaitingCountUpdateMs)
        {
            _shownWaitChars = _waitReceivedChars;
            _shownWaitCountMs = now;
            _waitingStatusText = WaitingStatusText(_shownWaitPhase.Value, _shownWaitChars, service);
        }
    }

    internal void SetResult(string translation)
    {
        _waiting = false;
        _spinnerTimer.Stop();
        _spinnerClock.Stop();
        _waitingStatusText = null;
        _errorText = null;
        _resultText = translation;
        _scrollOffset = 0f;
        _copyDone = false;
        _copyError = null;
        _feedbackTimer.Stop();
        _hoverCopy = false;
        _hoverClose = false;
        _layoutDirty = true;
        _layer.InvalidateVisual();
    }

    internal void ShowError(string message)
    {
        _waiting = false;
        _spinnerTimer.Stop();
        _spinnerClock.Stop();
        _errorText = string.IsNullOrWhiteSpace(message) ? Loc.T("Translation failed.") : message;
        _resultText = null;
        _block = null;
        _copyDone = false;
        _copyError = null;
        _feedbackTimer.Stop();
        _hoverCopy = false;
        _hoverClose = false;
        _waitingStatusText = null;
        _errorScroll = 0f;
        _layoutDirty = true;
        _layer.InvalidateVisual();
    }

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
            Close();
            return IntPtr.Zero;
        }
        if (msg == WM_DPICHANGED)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                PlaceOnScreen();
                _layoutDirty = true;
                _layer.InvalidateVisual();
            }));
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _spinnerTimer.Stop();
        _spinnerClock.Stop();
        _feedbackTimer.Stop();
        if (_escRegistered)
        {
            _escRegistered = false;
            try { UnregisterHotKey(_hwnd, EscHotkeyId); }
            catch (Exception ex)
            {
                AppLog.Warn("Translate overlay: Esc hotkey could not be unregistered.", ex);
            }
        }
        _crop.Dispose();
        foreach (var font in _fonts.Values) font.Dispose();
        _fonts.Clear();
        _pillFont.Dispose();
        base.OnClosed(e);
    }

    private static WpfBitmapSource ToSource(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Bmp);
        ms.Position = 0;
        var frame = WpfBitmapFrame.Create(ms, WpfBitmapCreateOptions.PreservePixelFormat, WpfBitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    // ---- painting ----------------------------------------------------------

    internal void Draw(WpfDrawingContext dc, double w, double h)
    {
        if (w <= 0 || h <= 0) return;
        EnsureLayout((float)w, (float)h);
        var g = new UiGraphics(dc, w, h, WpfVisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (_waiting)
        {
            DrawWaiting(g, (float)w, (float)h);
            return;
        }
        if (_errorText is not null)
        {
            DrawError(g, (float)w, (float)h);
            return;
        }
        dc.DrawImage(_snapshot, new WpfRect(0, 0, w, h));
        if (_block is { } block) DrawBlock(g, block);
        DrawIcons(g);
        DrawFeedback(g, (float)w, (float)h);
    }

    private void DrawWaiting(UiGraphics g, float w, float h)
    {
        AdvanceWaitingStatus();
        using var background = new SolidBrush(_background);
        g.FillRectangle(background, 0, 0, w, h);
        var bounds = new RectangleF(0, 0, w, h);
        var angle = (float)(_spinnerClock.Elapsed.TotalSeconds * 360.0 % 360.0);
        DrawWaitingSpinner(g, bounds, _waitingForeground, angle);
        DrawWaitingStatus(g, bounds);
    }

    private void DrawWaitingStatus(UiGraphics g, RectangleF bounds)
    {
        var text = _waitingStatusText;
        if (string.IsNullOrEmpty(text)) return;
        var diameter = WaitingSpinnerDiameter(bounds.Width, bounds.Height);
        if (diameter <= 0f) return;
        var lineHeight = MeasureText("x", _pillFont).Height;
        var top = bounds.Y + (bounds.Height + diameter) / 2f + WaitingStatusGap;
        if (top + lineHeight > bounds.Bottom - 4f) return;
        var maxWidth = Math.Max(1f, bounds.Width - WaitingStatusMargin * 2f);
        var fitted = FitWaitingStatusText(text, maxWidth);
        if (fitted.Length == 0) return;
        var measured = MeasureText(fitted, _pillFont);
        var left = bounds.X + (bounds.Width - measured.Width) / 2f;
        var ft = WpfText.Make(fitted, _pillFont, Color.FromArgb(220, _waitingForeground), g.PixelsPerDip, false, false, 0);
        g.DrawText(ft, left, top);
    }

    private string FitWaitingStatusText(string text, float maxWidth)
    {
        if (MeasureText(text, _pillFont).Width <= maxWidth) return text;
        const string ellipsis = "…";
        if (MeasureText(ellipsis, _pillFont).Width > maxWidth) return "";
        var body = text.TrimEnd('…');
        for (var length = body.Length - 1; length > 0; length--)
        {
            var candidate = body[..length].TrimEnd() + ellipsis;
            if (MeasureText(candidate, _pillFont).Width <= maxWidth) return candidate;
        }
        return ellipsis;
    }

    private static float WaitingSpinnerDiameter(float width, float height)
    {
        var shortest = Math.Min(width, height);
        if (shortest <= 0f) return 0f;
        var diameter = Math.Clamp(shortest * 0.35f, 12f, 40f);
        return Math.Min(diameter, Math.Max(4f, shortest - 4f));
    }

    private static void DrawWaitingSpinner(UiGraphics g, RectangleF bounds, Color foreground, float angleDegrees)
    {
        var diameter = WaitingSpinnerDiameter(bounds.Width, bounds.Height);
        if (diameter <= 0f) return;
        var stroke = Math.Min(Math.Max(2f, diameter * 0.1f), Math.Max(1f, diameter - 1f));
        var ring = new RectangleF(
            bounds.X + (bounds.Width - diameter) / 2f + stroke / 2f,
            bounds.Y + (bounds.Height - diameter) / 2f + stroke / 2f,
            Math.Max(1f, diameter - stroke),
            Math.Max(1f, diameter - stroke));
        using (var track = new Pen(Color.FromArgb(42, foreground), stroke))
            g.DrawEllipse(track, ring);
        using var path = new GraphicsPath();
        path.AddArc(ring.X, ring.Y, ring.Width, ring.Height, angleDegrees, 250f);
        using var arc = new Pen(Color.FromArgb(235, foreground), stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawPath(arc, path);
    }

    private void DrawError(UiGraphics g, float w, float h)
    {
        using (var background = new SolidBrush(_background))
            g.FillRectangle(background, 0, 0, w, h);
        if (_errorLines.Count > 0)
        {
            var font = FontFor(false, _errorFontPx);
            var state = g.Save();
            g.SetClip(_errorContent);
            var y = _errorContent.Top - _errorScroll;
            foreach (var line in _errorLines)
            {
                var ft = WpfText.Make(line, font, _errorForeground(), g.PixelsPerDip, false, false, 0);
                g.DrawText(ft, _errorContent.Left, y);
                y += _errorLineHeight;
            }
            g.Restore(state);
        }
        DrawIcons(g);
    }

    private Color _errorForeground() =>
        TranslateLayout.ContrastColor(_background) == Color.Black ? ErrorColor : ErrorTextOnDark;

    private void DrawBlock(UiGraphics g, DrawnBlock block)
    {
        using (var cover = new SolidBrush(_background))
            g.FillRectangle(cover, block.Box);
        var state = g.Save();
        g.SetClip(block.Box);
        var y = block.Box.Top - block.ScrollOffset;
        foreach (var line in block.Lines)
        {
            if (y + block.LineHeight > block.Box.Top && y < block.Box.Bottom)
            {
                var ft = WpfText.Make(line, block.Font, block.Foreground, g.PixelsPerDip, false, false, 0);
                g.DrawText(ft, block.Box.Left, y);
            }
            y += block.LineHeight;
        }
        g.Restore(state);
        if (block.Scrollable) DrawScrollbar(g, block);
    }

    private void DrawFeedback(UiGraphics g, float w, float h)
    {
        if (_copyError is null) return;
        var measured = MeasureText(_copyError, _pillFont);
        var pillWidth = Math.Min(Math.Max(1f, w - 16f), measured.Width + PillPadX * 2);
        var pillHeight = measured.Height + PillPadY * 2;
        var x = Math.Max(8f, (w - pillWidth) / 2f);
        var y = Math.Max(8f, h - pillHeight - PillMargin);
        DrawErrorChip(g, new RectangleF(x, y, pillWidth, pillHeight), _copyError);
    }

    private void DrawErrorChip(UiGraphics g, RectangleF pill, string text)
    {
        using (var path = ChromeStyle.Round(pill, 8))
        {
            using (var background = new SolidBrush(ErrorPillFill)) g.FillPath(background, path);
            using (var border = new Pen(ErrorPillBorder, 1f)) g.DrawPath(border, path);
        }
        var state = g.Save();
        g.SetClip(new RectangleF(pill.X + PillPadX, pill.Y, Math.Max(1f, pill.Width - PillPadX * 2), pill.Height));
        var ft = WpfText.Make(text, _pillFont, ErrorColor, g.PixelsPerDip, false, false, 0);
        var textTop = pill.Y + (pill.Height - ft.Height) / 2f;
        g.DrawText(ft, pill.X + PillPadX, textTop);
        g.Restore(state);
    }

    // ---- icons -------------------------------------------------------------

    private static IconMetrics IconsFor(float width, float height)
    {
        var margin = IconMargin;
        var gap = IconGap;
        var size = IconButtonSize;
        var textGap = IconTextGap;
        var neededWidth = 2f * size + gap + margin + textGap;
        var neededHeight = size + margin * 2f;
        var fit = Math.Min(1f, Math.Min(width / Math.Max(1f, neededWidth), height / Math.Max(1f, neededHeight)));
        var share = width * IconMaxWidthShare;
        if (share > 0f && neededWidth * fit > share) fit = Math.Min(fit, share / neededWidth);
        fit = Math.Max(0.25f, fit);
        margin *= fit;
        gap *= fit;
        size *= fit;
        textGap *= fit;
        var closeX = width - margin - size;
        var copyX = closeX - gap - size;
        return new IconMetrics(
            fit, margin, size, gap,
            new RectangleF(copyX, margin, size, size),
            new RectangleF(closeX, margin, size, size),
            2f * size + gap + margin + textGap,
            margin + size + textGap);
    }

    private void DrawIcons(UiGraphics g)
    {
        _copyButton = _icons.CopyRect;
        _closeButton = _icons.CloseRect;
        var foreground = _waitingForeground;
        if (_errorText is null)
        {
            DrawIconButton(g, _icons.CopyRect, foreground, _hoverCopy);
            var glyph = GlyphRect(_icons.CopyRect, _icons.Scale);
            if (_copyDone) DrawCheckGlyph(g, glyph, foreground, _icons.Scale);
            else DrawCopyGlyph(g, glyph, foreground, _icons.Scale);
        }
        DrawIconButton(g, _icons.CloseRect, foreground, _hoverClose);
        DrawCloseGlyph(g, GlyphRect(_icons.CloseRect, _icons.Scale), foreground, _icons.Scale);
    }

    private static RectangleF GlyphRect(RectangleF button, float scale)
    {
        var size = Math.Min(IconGlyphSize * scale, Math.Min(button.Width, button.Height) * 0.52f);
        return new RectangleF(button.X + (button.Width - size) / 2f, button.Y + (button.Height - size) / 2f, size, size);
    }

    private static void DrawIconButton(UiGraphics g, RectangleF rect, Color foreground, bool hover)
    {
        if (rect.Width <= 0f || rect.Height <= 0f) return;
        using var path = ChromeStyle.Round(rect, rect.Width * 0.28f);
        using (var fill = new SolidBrush(Color.FromArgb(hover ? 58 : 26, foreground)))
            g.FillPath(fill, path);
        using var border = new Pen(Color.FromArgb(hover ? 64 : 36, foreground), 1f);
        g.DrawPath(border, path);
    }

    private static void DrawCopyGlyph(UiGraphics g, RectangleF glyph, Color foreground, float scale)
    {
        using var pen = new Pen(Color.FromArgb(235, foreground), Math.Max(1.2f, 1.8f * scale)) { LineJoin = LineJoin.Round };
        using var back = ChromeStyle.Round(new RectangleF(glyph.X, glyph.Y, glyph.Width * 0.62f, glyph.Height * 0.62f), glyph.Width * 0.12f);
        using var front = ChromeStyle.Round(new RectangleF(
            glyph.X + glyph.Width * 0.34f, glyph.Y + glyph.Height * 0.34f, glyph.Width * 0.62f, glyph.Height * 0.62f), glyph.Width * 0.12f);
        g.DrawPath(pen, back);
        g.DrawPath(pen, front);
    }

    private static void DrawCloseGlyph(UiGraphics g, RectangleF glyph, Color foreground, float scale)
    {
        using var pen = new Pen(Color.FromArgb(235, foreground), Math.Max(1.2f, 1.9f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        var left = glyph.X + glyph.Width * 0.16f;
        var right = glyph.Right - glyph.Width * 0.16f;
        var top = glyph.Y + glyph.Height * 0.16f;
        var bottom = glyph.Bottom - glyph.Height * 0.16f;
        g.DrawLine(pen, left, top, right, bottom);
        g.DrawLine(pen, right, top, left, bottom);
    }

    private static void DrawCheckGlyph(UiGraphics g, RectangleF glyph, Color foreground, float scale)
    {
        using var pen = new Pen(Color.FromArgb(235, foreground), Math.Max(1.4f, 2.1f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        var points = new[]
        {
            new PointF(glyph.X + glyph.Width * 0.12f, glyph.Y + glyph.Height * 0.52f),
            new PointF(glyph.X + glyph.Width * 0.40f, glyph.Y + glyph.Height * 0.80f),
            new PointF(glyph.Right - glyph.Width * 0.08f, glyph.Y + glyph.Height * 0.20f),
        };
        g.DrawPolygon(pen, points);
    }

    // ---- layout ------------------------------------------------------------

    private void EnsureLayout(float w, float h)
    {
        if (w <= 0 || h <= 0) return;
        var changed = Math.Abs(w - _layoutW) > 0.01f || Math.Abs(h - _layoutH) > 0.01f;
        if (!changed && !_layoutDirty) return;
        _layoutW = w;
        _layoutH = h;
        _layoutDirty = false;
        _icons = IconsFor(w, h);
        if (_waiting)
        {
            _block = null;
            return;
        }
        if (_errorText is not null)
        {
            LayoutError(w, h);
            return;
        }
        LayoutResult(w, h);
    }

    private void LayoutError(float w, float h)
    {
        var width = Math.Max(1f, w);
        var height = Math.Max(1f, h);
        var scale = _icons.Scale;
        var pad = Math.Min(16f * scale, Math.Min(width, height) * 0.15f);
        var contentRight = Math.Min(width - pad, Math.Max(pad + width * 0.45f, _icons.CloseRect.X - 4f * scale));
        var content = new RectangleF(pad, pad, Math.Max(1f, contentRight - pad), Math.Max(1f, height - pad * 2f));
        var text = _errorText ?? "";
        var maxPt = Math.Clamp(Math.Max(_overlayFontPt, ErrorMinFontPt), TranslateLayout.MinOverlayFontPt, TranslateLayout.MaxOverlayFontPt);
        var fitPt = TranslateLayout.FitOverlayFontPt(TranslateLayout.MinOverlayFontPt, pt =>
        {
            if (pt > maxPt) return true;
            var px = TranslateLayout.OverlayFontPx(pt, 96f);
            var measure = MeasureFor(FontFor(false, px));
            return TranslateLayout.WrapAtFont(text, content.Width, px, content.Height, measure).Overflows;
        });
        _errorFontPx = TranslateLayout.OverlayFontPx(fitPt, 96f);
        var wrapped = TranslateLayout.WrapAtFont(text, content.Width, _errorFontPx, content.Height,
            MeasureFor(FontFor(false, _errorFontPx)));
        _errorLines = wrapped.Lines;
        _errorLineHeight = wrapped.LineHeight;
        _errorContent = content;
        _errorMaxScroll = Math.Max(0f, wrapped.ContentHeight - content.Height);
        _errorScroll = Math.Clamp(_errorScroll, 0f, _errorMaxScroll);
    }

    private void LayoutResult(float w, float h)
    {
        var box = new RectangleF(0, 0, Math.Max(1f, w), Math.Max(1f, h));
        var text = _resultText ?? "";
        _fittedFontPt = FitSelectionFontPt(text, box);
        var fontPx = TranslateLayout.OverlayFontPx(_fittedFontPt, 96f);
        var font = FontFor(false, fontPx);
        var measure = MeasureFor(font);
        var widths = IconAvoidingWidths(box, box.Width, fontPx, measure);
        var wrapped = TranslateLayout.WrapAtFont(text, box.Width, fontPx, box.Height, measure, widths);
        var scrollable = wrapped.Overflows && wrapped.Lines.Count > 1;
        if (scrollable)
        {
            var baseWidth = Math.Max(1f, box.Width - ScrollbarReserve);
            var scrollWidths = IconAvoidingWidths(box, baseWidth, fontPx, measure);
            wrapped = TranslateLayout.WrapAtFont(text, baseWidth, fontPx, box.Height, measure, scrollWidths);
        }
        var block = new DrawnBlock
        {
            Box = box,
            Foreground = _foreground,
            Font = font,
            Lines = wrapped.Lines,
            LineHeight = wrapped.LineHeight,
            ContentHeight = wrapped.ContentHeight,
            Scrollable = scrollable,
        };
        block.ScrollOffset = Math.Clamp(_scrollOffset, 0f, block.MaxScroll);
        _scrollOffset = block.ScrollOffset;
        UpdateScrollbar(block);
        _block = block;
    }

    private int FitSelectionFontPt(string text, RectangleF box)
    {
        return TranslateLayout.FitOverlayFontPt(_overlayFontPt, pt =>
        {
            var fontPx = TranslateLayout.OverlayFontPx(pt, 96f);
            var measure = MeasureFor(FontFor(false, fontPx));
            var widths = IconAvoidingWidths(box, box.Width, fontPx, measure);
            return TranslateLayout.WrapAtFont(text, box.Width, fontPx, box.Height, measure, widths).Overflows;
        });
    }

    private Func<int, float>? IconAvoidingWidths(RectangleF box, float baseWidth, float fontPx, Func<string, float, SizeF> measure)
    {
        var icons = IconsFor(box.Width, box.Height);
        var avoid = Math.Min(icons.ReserveWidth, baseWidth * 0.45f);
        if (baseWidth - avoid < 2f * fontPx) return null;
        var lineHeight = Math.Max(1f, measure("国Ag", fontPx).Height);
        var iconLines = Math.Max(1, (int)MathF.Ceiling(icons.ReserveBottom / lineHeight));
        var narrowWidth = Math.Max(1f, baseWidth - avoid);
        return line => line < iconLines ? narrowWidth : baseWidth;
    }

    private static void UpdateScrollbar(DrawnBlock block)
    {
        if (!block.Scrollable)
        {
            block.ScrollTrack = RectangleF.Empty;
            block.ScrollThumb = RectangleF.Empty;
            return;
        }
        var track = new RectangleF(
            block.Box.Right - ScrollbarInset - ScrollbarWidth,
            block.Box.Top + ScrollbarInset,
            ScrollbarWidth,
            Math.Max(1f, block.Box.Height - ScrollbarInset * 2f));
        var thumbHeight = Math.Min(track.Height, Math.Max(MinThumbHeight, track.Height * block.Box.Height / block.ContentHeight));
        var travel = Math.Max(0f, track.Height - thumbHeight);
        var ratio = block.MaxScroll > 0.01f ? block.ScrollOffset / block.MaxScroll : 0f;
        block.ScrollTrack = track;
        block.ScrollThumb = new RectangleF(track.X, track.Top + travel * Math.Clamp(ratio, 0f, 1f), track.Width, thumbHeight);
    }

    private static void DrawScrollbar(UiGraphics g, DrawnBlock block)
    {
        using (var trackPath = ChromeStyle.Round(block.ScrollTrack, Math.Min(block.ScrollTrack.Width, block.ScrollTrack.Height) / 2f))
        using (var trackBrush = new SolidBrush(Color.FromArgb(28, block.Foreground)))
            g.FillPath(trackBrush, trackPath);
        using var thumbPath = ChromeStyle.Round(block.ScrollThumb, Math.Min(block.ScrollThumb.Width, block.ScrollThumb.Height) / 2f);
        using var thumbBrush = new SolidBrush(Color.FromArgb(150, block.Foreground));
        g.FillPath(thumbBrush, thumbPath);
    }

    // ---- mouse / keyboard --------------------------------------------------

    protected override void OnMouseRightButtonDown(WpfMouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        Close();
    }

    protected override void OnMouseLeftButtonDown(WpfMouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!_activated) _activated = true;
        Focus();
        var w = (float)(ActualWidth > 0 ? ActualWidth : Width);
        var h = (float)(ActualHeight > 0 ? ActualHeight : Height);
        EnsureLayout(w, h);
        if (_waiting) return;
        var p = e.GetPosition(this);
        _copyButton = _icons.CopyRect;
        _closeButton = _icons.CloseRect;
        if (_icons.CloseRect.Contains((float)p.X, (float)p.Y))
        {
            Close();
            return;
        }
        if (_errorText is not null) return;
        if (_icons.CopyRect.Contains((float)p.X, (float)p.Y))
        {
            CopyAll();
            return;
        }
        if (TryBeginScrollbarDrag((float)p.X, (float)p.Y)) return;
        if (_block is { } block && block.Box.Contains((float)p.X, (float)p.Y)) CopyAll();
    }

    protected override void OnMouseMove(WpfMouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_dragBlock is not null)
        {
            MoveThumbTo(_dragBlock, (float)p.Y - _dragGrab);
            return;
        }
        var w = (float)(ActualWidth > 0 ? ActualWidth : Width);
        var h = (float)(ActualHeight > 0 ? ActualHeight : Height);
        EnsureLayout(w, h);
        _copyButton = _icons.CopyRect;
        _closeButton = _icons.CloseRect;
        var canUseIcons = !_waiting;
        var copyOver = canUseIcons && _errorText is null && _icons.CopyRect.Contains((float)p.X, (float)p.Y);
        var closeOver = canUseIcons && _icons.CloseRect.Contains((float)p.X, (float)p.Y);
        if (copyOver != _hoverCopy || closeOver != _hoverClose)
        {
            _hoverCopy = copyOver;
            _hoverClose = closeOver;
            _layer.InvalidateVisual();
        }
        var over = canUseIcons && (copyOver || closeOver || (_errorText is null && _block is { } b && b.Box.Contains((float)p.X, (float)p.Y)));
        var wanted = over ? WpfCursors.Hand : WpfCursors.Arrow;
        if (Cursor != wanted) Cursor = wanted;
    }

    protected override void OnMouseLeave(WpfMouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_hoverCopy && !_hoverClose) return;
        _hoverCopy = false;
        _hoverClose = false;
        _layer.InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(WpfMouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragBlock is not null)
        {
            _dragBlock = null;
            ReleaseMouseCapture();
        }
    }

    protected override void OnLostMouseCapture(WpfMouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragBlock = null;
    }

    protected override void OnMouseWheel(WpfMouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var w = (float)(ActualWidth > 0 ? ActualWidth : Width);
        var h = (float)(ActualHeight > 0 ? ActualHeight : Height);
        EnsureLayout(w, h);
        if (_errorText is not null)
        {
            if (_errorMaxScroll <= 0.01f) return;
            var wheelLines = System.Windows.SystemParameters.WheelScrollLines;
            var wheelStep = wheelLines > 0 ? wheelLines * _errorLineHeight : _errorContent.Height;
            var target = Math.Clamp(_errorScroll - e.Delta / 120f * wheelStep, 0f, _errorMaxScroll);
            if (Math.Abs(target - _errorScroll) > 0.01f)
            {
                _errorScroll = target;
                _layer.InvalidateVisual();
            }
            return;
        }
        if (_block is not { Scrollable: true } block) return;
        var p = e.GetPosition(this);
        if (!block.Box.Contains((float)p.X, (float)p.Y)) return;
        var lines = System.Windows.SystemParameters.WheelScrollLines;
        var step = lines > 0 ? lines * block.LineHeight : block.Box.Height;
        SetScrollOffset(block, block.ScrollOffset - e.Delta / 120f * step);
    }

    protected override void OnKeyDown(WpfKeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key == System.Windows.Input.Key.C && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            if (!_waiting && _errorText is null) CopyAll();
            return;
        }
        base.OnKeyDown(e);
    }

    private bool TryBeginScrollbarDrag(float x, float y)
    {
        if (_block is not { Scrollable: true } block) return false;
        if (!block.Box.Contains(x, y)) return false;
        if (!RectangleF.Inflate(block.ScrollTrack, 3f, 0f).Contains(x, y)) return false;
        if (block.ScrollThumb.Contains(x, y))
        {
            _dragGrab = y - block.ScrollThumb.Y;
        }
        else
        {
            _dragGrab = block.ScrollThumb.Height / 2f;
            MoveThumbTo(block, y - _dragGrab);
        }
        _dragBlock = block;
        CaptureMouse();
        return true;
    }

    private void MoveThumbTo(DrawnBlock block, float thumbTop)
    {
        var travel = block.ScrollTrack.Height - block.ScrollThumb.Height;
        if (travel <= 0.01f) return;
        var clamped = Math.Clamp(thumbTop, block.ScrollTrack.Top, block.ScrollTrack.Bottom - block.ScrollThumb.Height);
        SetScrollOffset(block, (clamped - block.ScrollTrack.Top) / travel * block.MaxScroll);
    }

    private void SetScrollOffset(DrawnBlock block, float offset)
    {
        var clamped = Math.Clamp(offset, 0f, block.MaxScroll);
        if (Math.Abs(clamped - block.ScrollOffset) < 0.01f) return;
        block.ScrollOffset = clamped;
        _scrollOffset = clamped;
        UpdateScrollbar(block);
        _layer.InvalidateVisual();
    }

    // ---- clipboard ---------------------------------------------------------

    private void CopyAll()
    {
        var all = _resultText ?? "";
        if (all.Length == 0) return;
        try
        {
            System.Windows.Forms.Clipboard.SetText(all);
            _copyError = null;
            _copyDone = true;
            _feedbackTimer.Stop();
            _feedbackTimer.Interval = TimeSpan.FromMilliseconds(CopyDoneMs);
            _feedbackTimer.Start();
            _layer.InvalidateVisual();
        }
        catch (ExternalException)
        {
            _copyDone = false;
            _copyError = Loc.T("Copy failed: the clipboard is being used by another program.");
            _feedbackTimer.Stop();
            _feedbackTimer.Interval = TimeSpan.FromMilliseconds(ToastMs);
            _feedbackTimer.Start();
            _layer.InvalidateVisual();
        }
    }

    // ---- measure / fonts ---------------------------------------------------

    private static SizeF MeasureText(string text, Font font)
    {
        var ft = WpfText.Make(string.IsNullOrEmpty(text) ? " " : text, font, Color.Black, 1.0, false, false, 0);
        return new SizeF((float)ft.WidthIncludingTrailingWhitespace, (float)ft.Height);
    }

    private static Func<string, float, SizeF> MeasureFor(Font font) => (text, _) => MeasureText(text, font);

    private Font FontFor(bool bold, float fontPx)
    {
        if (!_fonts.TryGetValue((bold, fontPx), out var font))
        {
            font = UiFonts.Create(fontPx, bold, GraphicsUnit.Pixel);
            _fonts[(bold, fontPx)] = font;
        }
        return font;
    }

    private sealed class Layer : WpfFrameworkElement
    {
        private readonly TranslateOverlayWindow _owner;

        public Layer(TranslateOverlayWindow owner)
        {
            _owner = owner;
            ClipToBounds = true;
            Focusable = false;
        }

        protected override void OnRender(WpfDrawingContext dc) => _owner.Draw(dc, ActualWidth, ActualHeight);
    }
}
