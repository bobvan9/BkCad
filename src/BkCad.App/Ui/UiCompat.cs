using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using BkCad.App;

namespace System.Windows.Forms
{
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;
using Color = System.Drawing.Color;
using Font = System.Drawing.Font;
using FontFamily = System.Drawing.FontFamily;
using Image = System.Drawing.Image;
using Brush = System.Drawing.Brush;
using SolidBrush = System.Drawing.SolidBrush;
using Pen = System.Drawing.Pen;
using ContentAlignment = System.Drawing.ContentAlignment;
[Flags]
public enum Keys
{
    None = 0,
    Back = 8,
    Tab = 9,
    Enter = 13,
    Return = 13,
    ShiftKey = 16,
    ControlKey = 17,
    Alt = 262144,
    Shift = 65536,
    Control = 131072,
    Escape = 27,
    Space = 32,
    PageUp = 33,
    PageDown = 34,
    End = 35,
    Home = 36,
    Left = 37,
    Up = 38,
    Right = 39,
    Down = 40,
    Insert = 45,
    Delete = 46,
    D0 = 48,
    D1 = 49,
    D2 = 50,
    D3 = 51,
    D4 = 52,
    D5 = 53,
    D6 = 54,
    D7 = 55,
    D8 = 56,
    D9 = 57,
    A = 65,
    B = 66,
    C = 67,
    D = 68,
    E = 69,
    F = 70,
    G = 71,
    H = 72,
    I = 73,
    J = 74,
    K = 75,
    L = 76,
    M = 77,
    N = 78,
    O = 79,
    P = 80,
    Q = 81,
    R = 82,
    S = 83,
    T = 84,
    U = 85,
    V = 86,
    W = 87,
    X = 88,
    Y = 89,
    Z = 90,
    NumPad0 = 96,
    NumPad1 = 97,
    NumPad2 = 98,
    NumPad3 = 99,
    NumPad4 = 100,
    NumPad5 = 101,
    NumPad6 = 102,
    NumPad7 = 103,
    NumPad8 = 104,
    NumPad9 = 105,
    Multiply = 106,
    Add = 107,
    Separator = 108,
    Subtract = 109,
    Decimal = 110,
    Divide = 111,
    F1 = 112,
    F2 = 113,
    F3 = 114,
    F4 = 115,
    F5 = 116,
    F6 = 117,
    F7 = 118,
    F8 = 119,
    F9 = 120,
    F10 = 121,
    F11 = 122,
    F12 = 123,
    F13 = 124,
    F14 = 125,
    F15 = 126,
    F16 = 127,
    F17 = 128,
    F18 = 129,
    F19 = 130,
    F20 = 131,
    F21 = 132,
    F22 = 133,
    F23 = 134,
    F24 = 135,
    LWin = 91,
    RWin = 92,
    Menu = 18,
    NumLock = 144,
    Scroll = 145,
    LShiftKey = 160,
    RShiftKey = 161,
    LControlKey = 162,
    RControlKey = 163,
    LMenu = 164,
    RMenu = 165,
    Oemplus = 187,
    Oemcomma = 188,
    OemMinus = 189,
    OemPeriod = 190,
    OemQuestion = 191,
    Oemtilde = 192,
    OemOpenBrackets = 219,
    OemPipe = 220,
    OemCloseBrackets = 221,
    OemQuotes = 222,
    Oem8 = 223,
    OemBackslash = 226,
    KeyCode = 65535,
}

public class ControlEventArgs : EventArgs
{
    public Control? Control { get; init; }
}

public class HandledMouseEventArgs : MouseEventArgs
{
    public bool Handled { get; set; }
}

public enum TextImageRelation
{
    Overlay = 0,
    ImageAboveTextLabel = 1,
    ImageBeforeText = 4,
    TextBeforeImage = 8,
    TextAboveImage = 16,
}

[Flags]
public enum MouseButtons
{
    None = 0,
    Left = 1048576,
    Right = 2097152,
    Middle = 4194304,
    XButton1 = 8388608,
    XButton2 = 16777216,
}

public enum DialogResult
{
    None,
    OK,
    Cancel,
    Abort,
    Retry,
    Ignore,
    Yes,
    No,
}

public enum MessageBoxButtons { OK, OKCancel, AbortRetryIgnore, YesNoCancel, YesNo, RetryCancel }

public enum MessageBoxIcon
{
    None = 0,
    Hand = 16,
    Question = 32,
    Exclamation = 48,
    Asterisk = 64,
    Stop = 16,
    Error = 16,
    Warning = 48,
    Information = 64,
}

public enum MessageBoxDefaultButton { Button1, Button2, Button3 }

public enum CloseReason { None, WindowsShutDown, MdiFormClosing, UserClosing, TaskManagerClosing, FormOwnerClosing, ApplicationExitCall }

public class MouseEventArgs : EventArgs
{
    public MouseEventArgs() { }

    public MouseEventArgs(MouseButtons button, int clicks, int x, int y, int delta)
    {
        Button = button;
        Clicks = clicks;
        X = x;
        Y = y;
        Delta = delta;
    }

    public MouseButtons Button { get; init; }
    public MouseButtons LeftButton { get; init; }
    public MouseButtons RightButton { get; init; }
    public MouseButtons MiddleButton { get; init; }
    public int Clicks { get; init; } = 1;
    public int X { get; init; }
    public int Y { get; init; }
    public int Delta { get; init; }
    public Point Location => new(X, Y);
    public bool Handled { get; set; }
}

public class KeyEventArgs : EventArgs
{
    public Keys KeyCode { get; init; }
    public Keys KeyData { get; init; }
    public int KeyValue => (int)(KeyData & Keys.KeyCode);
    public bool Shift => (KeyData & Keys.Shift) != 0;
    public bool Control => (KeyData & Keys.Control) != 0;
    public bool Alt => (KeyData & Keys.Alt) != 0;
    public bool Handled { get; set; }
    public bool SuppressKeyPress { get; set; }
}

public class KeyPressEventArgs : EventArgs
{
    public KeyPressEventArgs(char keyChar) => KeyChar = keyChar;
    public char KeyChar { get; set; }
    public bool Handled { get; set; }
}

public class FormClosingEventArgs : CancelEventArgs
{
    public FormClosingEventArgs(CloseReason reason) => CloseReason = reason;
    public CloseReason CloseReason { get; }
}

public struct Padding
{
    public int Left, Top, Right, Bottom;
    public Padding(int all) { Left = Top = Right = Bottom = all; }
    public Padding(int left, int top, int right, int bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }
    public static Padding Empty => new(0);
    public static Padding operator +(Padding a, Padding b) => new(a.Left + b.Left, a.Top + b.Top, a.Right + b.Right, a.Bottom + b.Bottom);
    public int Horizontal => Left + Right;
    public int Vertical => Top + Bottom;
}

public enum DockStyle { None, Top, Bottom, Left, Right, Fill }

[Flags]
public enum AnchorStyles { None = 0, Top = 1, Bottom = 2, Left = 4, Right = 8 }

public enum AutoSizeMode { GrowOnly, GrowAndShrink }

public enum BorderStyle { None, FixedSingle, Fixed3D }

public enum FlatStyle { Flat, Popup, Standard, System }

public enum FormBorderStyle { None, FixedSingle, Fixed3D, FixedDialog, Sizable, FixedToolStrip, FixedToolWindow, SizableToolWindow }

public enum FormStartPosition { Manual, CenterScreen, WindowsDefaultLocation, WindowsDefaultBounds, CenterParent }

public enum FormWindowState { Normal, Minimized, Maximized }

public enum AutoScaleMode { None, Font, Dpi, Inherit }

public enum SizeType { AutoSize, Absolute, Percent }

public enum FlowDirection { LeftToRight, TopDown, RightToLeft, BottomUp }

public enum DrawItemState { None = 0, Selected = 1, Grayed = 2, Disabled = 4, Checked = 8, Focus = 16, HotLight = 64 }

public enum ScrollBars { None, Horizontal, Vertical, Both }

public enum HorizontalAlignment { Left, Center, Right }

public enum DrawMode { Normal, OwnerDrawFixed, OwnerDrawVariable }

public enum PictureBoxSizeMode { Normal, StretchImage, AutoSize, CenterImage, Zoom }

public interface IWin32Window
{
    IntPtr Handle { get; }
}

public static class Cursors
{
    public static Cursor Arrow => Cursor.Default;
    public static Cursor Default => Cursor.Default;
    public static Cursor Hand => Cursor.Hand;
    public static Cursor Cross => Cursor.Cross;
    public static Cursor SizeAll => Cursor.SizeAll;
    public static Cursor SizeWE => Cursor.SizeWE;
    public static Cursor SizeNS => Cursor.SizeNS;
    public static Cursor SizeNWSE => Cursor.SizeNWSE;
    public static Cursor SizeNESW => Cursor.SizeNESW;
    public static Cursor IBeam => Cursor.IBeam;
    public static Cursor Wait => Cursor.WaitCursor;
    public static Cursor Help => Cursor.Help;
    public static Cursor VSplit => Cursor.VSplit;
}

public enum ComboBoxStyle { Simple, DropDown, DropDownList }

public class ColumnStyle
{
    public SizeType SizeType { get; set; }
    public float Width { get; set; }
    public ColumnStyle(SizeType sizeType, float width = 0) { SizeType = sizeType; Width = width; }
}

public class RowStyle
{
    public SizeType SizeType { get; set; }
    public float Height { get; set; }
    public RowStyle(SizeType sizeType, float height = 0) { SizeType = sizeType; Height = height; }
}

public class FormClosedEventArgs : EventArgs
{
    public FormClosedEventArgs(CloseReason reason) => CloseReason = reason;
    public CloseReason CloseReason { get; }
}

public class DrawItemEventArgs : EventArgs
{
    public BkCad.App.Ui.UiGraphics Graphics { get; init; } = null!;
    public Font Font { get; init; } = null!;
    public Rectangle Bounds { get; init; }
    public int Index { get; init; }
    public DrawItemState State { get; init; }
    public Color ForeColor { get; init; }
    public Color BackColor { get; init; }

    /// <summary>Fills the row background the way WinForms ListBox.DrawItem expects.</summary>
    public void DrawBackground()
    {
        if ((State & DrawItemState.Selected) != 0)
        {
            using var b = new SolidBrush(BackColor);
            Graphics.FillRectangle(b, Bounds);
        }
    }

    public void DrawFocusRectangle()
    {
        using var pen = new Pen(ForeColor) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
        Graphics.DrawRectangle(pen, Bounds.X + 1, Bounds.Y + 1, Math.Max(0, Bounds.Width - 2), Math.Max(0, Bounds.Height - 2));
    }
}

public class PaintEventArgs : EventArgs
{
    public PaintEventArgs(UiGraphics graphics) => Graphics = graphics;
    public UiGraphics Graphics { get; }
    public Rectangle ClipRectangle => new(0, 0, (int)Math.Ceiling(Graphics.SurfaceWidth), (int)Math.Ceiling(Graphics.SurfaceHeight));
}

public struct Message
{
    public IntPtr HWnd { get; set; }
    public int Msg { get; set; }
    public IntPtr WParam { get; set; }
    public IntPtr LParam { get; set; }
    public IntPtr Result { get; set; }
}

public class CreateParams
{
    public int Style;
    public int ExStyle;
    public string? Caption;
    public string? ClassName;
}

[Flags]
public enum DragDropEffects
{
    None = 0,
    Copy = 1,
    Move = 2,
    Link = 4,
    Scroll = int.MinValue,
    All = Copy | Move | Link,
}

public class DragEventArgs : EventArgs
{
    public System.Windows.IDataObject Data { get; init; } = null!;
    public DragDropEffects AllowedEffect { get; init; }
    public DragDropEffects Effect { get; set; }
    public int X { get; init; }
    public int Y { get; init; }
}

public delegate void DragEventHandler(object? sender, DragEventArgs e);

public static class DataFormats
{
    public static string FileDrop => System.Windows.DataFormats.FileDrop;
    public static string Text => System.Windows.DataFormats.Text;
    public static string UnicodeText => System.Windows.DataFormats.UnicodeText;
}

public class DpiChangedEventArgs : EventArgs
{
}

/// <summary>A DispatcherTimer with the WinForms Timer surface.</summary>
public sealed class Timer : IDisposable
{
    private readonly DispatcherTimer _timer;
    private int _interval = 100;

    public Timer()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Normal);
        _timer.Tick += (_, _) => Tick?.Invoke(this, EventArgs.Empty);
    }

    public Timer(IContainer? _) : this() { }

    public event EventHandler? Tick;

    public int Interval
    {
        get => _interval;
        set
        {
            _interval = value;
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, value));
        }
    }

    public bool Enabled
    {
        get => _timer.IsEnabled;
        set
        {
            if (value) _timer.Start();
            else _timer.Stop();
        }
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();
    public void Dispose() => _timer.Stop();
}

public static class Win32Screen
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfoW(IntPtr hmon, ref MONITORINFO info);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] public static extern uint GetDoubleClickTime();

    public static double SystemScale()
    {
        try
        {
            var dpi = GetDpiForSystem();
            if (dpi >= 48) return dpi / 96.0;
        }
        catch (EntryPointNotFoundException)
        {
            // Older Windows without GetDpiForSystem: assume 96 dpi.
        }
        return 1.0;
    }
}

/// <summary>A monitor's work and bounds rectangles in screen DIP units.</summary>
public sealed class Screen
{
    public Rectangle Bounds { get; private init; }
    public Rectangle WorkingArea { get; private init; }

    public static Screen FromPoint(Point p)
    {
        var scale = Win32Screen.SystemScale();
        var mi = new Win32Screen.MONITORINFO { cbSize = Marshal.SizeOf<Win32Screen.MONITORINFO>() };
        var pt = new Win32Screen.POINT { X = (int)Math.Round(p.X * scale), Y = (int)Math.Round(p.Y * scale) };
        var mon = Win32Screen.MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (mon != IntPtr.Zero) Win32Screen.GetMonitorInfoW(mon, ref mi);
        var work = new Rectangle(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
        var bounds = new Rectangle(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
        return FromPhysical(bounds, work, scale);
    }

    public static Screen FromRectangle(Rectangle r) => FromPoint(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));

    public static Screen FromControl(object? c)
    {
        var hwnd = c switch
        {
            Control ctl => ctl.WindowHandle,
            Form f => f.Hwnd,
            _ => IntPtr.Zero,
        };
        if (hwnd == IntPtr.Zero) return PrimaryScreen;
        double scale = 1;
        try
        {
            var dpi = Win32Screen.GetDpiForWindow(hwnd);
            if (dpi >= 48) scale = dpi / 96.0;
        }
        catch (EntryPointNotFoundException)
        {
            // Older Windows without GetDpiForWindow: keep 96 dpi.
        }
        var mi = new Win32Screen.MONITORINFO { cbSize = Marshal.SizeOf<Win32Screen.MONITORINFO>() };
        var mon = Win32Screen.MonitorFromWindow(hwnd, 2);
        if (mon != IntPtr.Zero) Win32Screen.GetMonitorInfoW(mon, ref mi);
        var work = new Rectangle(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
        var bounds = new Rectangle(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
        return FromPhysical(bounds, work, scale);
    }

    private static Screen FromPhysical(Rectangle bounds, Rectangle work, double scale) => new()
    {
        Bounds = ToDip(bounds, scale),
        WorkingArea = ToDip(work, scale),
    };

    private static Rectangle ToDip(Rectangle r, double scale) => new(
        (int)Math.Round(r.X / scale), (int)Math.Round(r.Y / scale),
        (int)Math.Round(r.Width / scale), (int)Math.Round(r.Height / scale));

    public static Screen PrimaryScreen
    {
        get
        {
            var scale = Win32Screen.SystemScale();
            var mi = new Win32Screen.MONITORINFO { cbSize = Marshal.SizeOf<Win32Screen.MONITORINFO>() };
            var mon = Win32Screen.MonitorFromPoint(new Win32Screen.POINT { X = 0, Y = 0 }, 1);
            if (mon != IntPtr.Zero) Win32Screen.GetMonitorInfoW(mon, ref mi);
            var work = new Rectangle(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
            var bounds = new Rectangle(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
            return FromPhysical(bounds, work, scale);
        }
    }

    public static Size PrimaryPhysicalSize()
    {
        var scale = Win32Screen.SystemScale();
        var bounds = PrimaryScreen.Bounds;
        return new Size(
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale));
    }
}

public sealed class Cursor
{
    private readonly System.Windows.Input.Cursor _wpf;

    private Cursor(System.Windows.Input.Cursor wpf) => _wpf = wpf;

    public static implicit operator System.Windows.Input.Cursor(Cursor c) => c._wpf;

    public static Cursor Default { get; } = new(System.Windows.Input.Cursors.Arrow);
    public static Cursor Hand { get; } = new(System.Windows.Input.Cursors.Hand);
    public static Cursor Cross { get; } = new(System.Windows.Input.Cursors.Cross);
    public static Cursor SizeAll { get; } = new(System.Windows.Input.Cursors.SizeAll);
    public static Cursor SizeWE { get; } = new(System.Windows.Input.Cursors.SizeWE);
    public static Cursor SizeNS { get; } = new(System.Windows.Input.Cursors.SizeNS);
    public static Cursor SizeNWSE { get; } = new(System.Windows.Input.Cursors.SizeNWSE);
    public static Cursor SizeNESW { get; } = new(System.Windows.Input.Cursors.SizeNESW);
    public static Cursor IBeam { get; } = new(System.Windows.Input.Cursors.IBeam);
    public static Cursor WaitCursor { get; } = new(System.Windows.Input.Cursors.Wait);
    public static Cursor Help { get; } = new(System.Windows.Input.Cursors.Help);
    public static Cursor VSplit { get; } = new(System.Windows.Input.Cursors.SizeNS);

    /// <summary>The pointer position in screen DIP units.</summary>
    public static Point Position
    {
        get
        {
            Win32Screen.GetCursorPos(out var p);
            var s = Win32Screen.SystemScale();
            return new Point((int)Math.Round(p.X / s), (int)Math.Round(p.Y / s));
        }
        set
        {
            var s = Win32Screen.SystemScale();
            Win32Screen.SetCursorPos((int)Math.Round(value.X * s), (int)Math.Round(value.Y * s));
        }
    }
}

public static class SystemInformation
{
    public static int DoubleClickTime => (int)Win32Screen.GetDoubleClickTime();
}

public static class Application
{
    /// <summary>Processes the queued dispatcher work once (the WinForms DoEvents pump).</summary>
    public static void DoEvents()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    public static void EnableVisualStyles() { }

    public static void SetCompatibleTextRenderingDefault(bool defaultValue) { }

    /// <summary>Runs a dispatcher loop on this thread until the form closes (Application.Run(form)).</summary>
    public static void Run(Form form)
    {
        var frame = new DispatcherFrame();
        void Stop(object? sender, EventArgs e) => frame.Continue = false;
        form.Closed += Stop;
        try
        {
            form.Show();
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            form.Closed -= Stop;
        }
    }
}

public static class Clipboard
{
    private const int ClipboardBusy = unchecked((int)0x800401D0);
    private const int MaxAttempts = 24;

    private static T Retry<T>(Func<T> op)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return op();
            }
            catch (System.Runtime.InteropServices.COMException ex) when (attempt < MaxAttempts && ex.HResult == ClipboardBusy)
            {
                Thread.Sleep(25);
            }
        }
    }

    private static void Retry(Action op) => Retry<object?>(() => { op(); return null; });

    public static void SetText(string text) => Retry(() => System.Windows.Clipboard.SetText(text));

    public static string GetText() =>
        Retry(() => System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : "");

    public static bool ContainsText() => ContainsText(null);

    public static bool ContainsText(string? format) =>
        Retry(() => System.Windows.Clipboard.ContainsText());

    public static void SetDataObject(object data, bool copy) =>
        Retry(() => System.Windows.Clipboard.SetDataObject(data, copy));

    public static bool ContainsImage() =>
        Retry(() => System.Windows.Clipboard.ContainsImage());

    public static System.Windows.Media.Imaging.BitmapSource? GetImageSource() =>
        Retry(() => System.Windows.Clipboard.GetImage());

    public static object? GetData(string format) =>
        Retry(() => System.Windows.Clipboard.GetData(format));

    public static string[] GetFileDropList() => Retry(() =>
    {
        var data = System.Windows.Clipboard.GetDataObject();
        if (data == null || !data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            return Array.Empty<string>();
        var value = data.GetData(System.Windows.DataFormats.FileDrop);
        if (value is string[] files) return files;
        if (value is System.Collections.Specialized.StringCollection list)
        {
            var paths = new string[list.Count];
            list.CopyTo(paths, 0);
            return paths;
        }
        return Array.Empty<string>();
    });

    public static byte[]? GetPngBytes() => Retry(() =>
    {
        var src = System.Windows.Clipboard.GetImage();
        if (src == null) return null;
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    });

    public static Image? GetImage()
    {
        var bytes = GetPngBytes();
        if (bytes == null) return null;
        using var stream = new MemoryStream(bytes);
        using var tmp = Image.FromStream(stream);
        return new Bitmap(tmp);
    }
}

public static class MessageBox
{
    public static DialogResult Show(string text) => Show(null, text, "BkCad", MessageBoxButtons.OK, MessageBoxIcon.None);

    public static DialogResult Show(string text, string caption) => Show(null, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None);

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons) =>
        Show(null, text, caption, buttons, MessageBoxIcon.None);

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) =>
        Show(null, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(object? owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) =>
        Show(owner, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(object? owner, string text, string caption, MessageBoxButtons buttons,
        MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
    {
        var win = WindowOf(owner);
        var app = System.Windows.Application.Current;
        if (app != null && app.Dispatcher.CheckAccess())
        {
            using var dlg = new BkCad.App.Chrome.MessageDialog(text, caption, buttons, icon, defaultButton);
            dlg.ShowDialog(win);
            return dlg.Result != DialogResult.None ? dlg.Result : DialogResult.Cancel;
        }
        // No WPF dispatcher (a background caller or a headless test): fall back to the native box.
        var b = buttons switch
        {
            MessageBoxButtons.OKCancel => System.Windows.MessageBoxButton.OKCancel,
            MessageBoxButtons.YesNo => System.Windows.MessageBoxButton.YesNo,
            MessageBoxButtons.YesNoCancel => System.Windows.MessageBoxButton.YesNoCancel,
            _ => System.Windows.MessageBoxButton.OK,
        };
        var i = icon switch
        {
            MessageBoxIcon.Error or MessageBoxIcon.Hand or MessageBoxIcon.Stop => System.Windows.MessageBoxImage.Error,
            MessageBoxIcon.Warning or MessageBoxIcon.Exclamation => System.Windows.MessageBoxImage.Warning,
            MessageBoxIcon.Question => System.Windows.MessageBoxImage.Question,
            MessageBoxIcon.Information or MessageBoxIcon.Asterisk => System.Windows.MessageBoxImage.Information,
            _ => System.Windows.MessageBoxImage.None,
        };
        var d = defaultButton switch
        {
            MessageBoxDefaultButton.Button2 => System.Windows.MessageBoxResult.No,
            MessageBoxDefaultButton.Button3 => System.Windows.MessageBoxResult.Cancel,
            _ => System.Windows.MessageBoxResult.OK,
        };
        System.Windows.MessageBoxResult r = win != null
            ? System.Windows.MessageBox.Show(win, text, caption, b, i, d)
            : System.Windows.MessageBox.Show(text, caption, b, i, d);
        return r switch
        {
            System.Windows.MessageBoxResult.OK => DialogResult.OK,
            System.Windows.MessageBoxResult.Cancel => DialogResult.Cancel,
            System.Windows.MessageBoxResult.Yes => DialogResult.Yes,
            System.Windows.MessageBoxResult.No => DialogResult.No,
            _ => DialogResult.None,
        };
    }

    internal static System.Windows.Window? WindowOf(object? owner)
    {
        if (owner is System.Windows.Window w) return w;
        if (owner is System.Windows.UIElement e) return System.Windows.Window.GetWindow(e) ?? System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>().FirstOrDefault(x => x.IsActive);
        return System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>().FirstOrDefault(x => x.IsActive);
    }
}

public class FileDialogBase : IDisposable
{
    public void Dispose() { }

    public string Filter { get; set; } = "";
    public string Title { get; set; } = "";
    public string FileName { get; set; } = "";
    public string InitialDirectory { get; set; } = "";
    public string DefaultExt { get; set; } = "";
    public bool CheckFileExists { get; set; }
    public bool CheckPathExists { get; set; } = true;
    public bool OverwritePrompt { get; set; } = true;
    public bool AddExtension { get; set; } = true;
    public bool RestoreDirectory { get; set; } = true;
    public bool Multiselect { get; set; }
    public int FilterIndex { get; set; } = 1;
    public string[] FileNames { get; protected set; } = Array.Empty<string>();
}

internal static class DialogWorkingDirectory
{
    public static string Capture()
    {
        try { return Environment.CurrentDirectory; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
    }

    public static void Restore(string directory)
    {
        if (string.IsNullOrEmpty(directory)) return;
        try
        {
            if (!string.Equals(Environment.CurrentDirectory, directory, StringComparison.OrdinalIgnoreCase))
                Environment.CurrentDirectory = directory;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }
}

public sealed class OpenFileDialog : FileDialogBase
{
    public DialogResult ShowDialog() => ShowDialog(null);

    public DialogResult ShowDialog(object? owner)
    {
        var d = new Microsoft.Win32.OpenFileDialog
        {
            Title = Title,
            Filter = Filter,
            FileName = FileName,
            InitialDirectory = InitialDirectory,
            DefaultExt = DefaultExt,
            CheckFileExists = CheckFileExists,
            CheckPathExists = CheckPathExists,
            AddExtension = AddExtension,
            RestoreDirectory = RestoreDirectory,
            Multiselect = Multiselect,
            FilterIndex = Math.Max(1, FilterIndex),
        };
        var cwd = DialogWorkingDirectory.Capture();
        bool? ok;
        try { ok = d.ShowDialog(MessageBox.WindowOf(owner)); }
        finally { DialogWorkingDirectory.Restore(cwd); }
        if (ok != true)
        {
            FileNames = Array.Empty<string>();
            return DialogResult.Cancel;
        }
        FileNames = d.FileNames.ToArray();
        FileName = d.FileName;
        FilterIndex = d.FilterIndex;
        return DialogResult.OK;
    }
}

public sealed class SaveFileDialog : FileDialogBase
{
    public DialogResult ShowDialog() => ShowDialog(null);

    public DialogResult ShowDialog(object? owner)
    {
        var d = new Microsoft.Win32.SaveFileDialog
        {
            Title = Title,
            Filter = Filter,
            FileName = FileName,
            InitialDirectory = InitialDirectory,
            DefaultExt = DefaultExt,
            CheckPathExists = CheckPathExists,
            OverwritePrompt = OverwritePrompt,
            AddExtension = AddExtension,
            RestoreDirectory = RestoreDirectory,
            FilterIndex = Math.Max(1, FilterIndex),
        };
        var cwd = DialogWorkingDirectory.Capture();
        bool? ok;
        try { ok = d.ShowDialog(MessageBox.WindowOf(owner)); }
        finally { DialogWorkingDirectory.Restore(cwd); }
        if (ok != true)
        {
            FileNames = Array.Empty<string>();
            return DialogResult.Cancel;
        }
        FileName = d.FileName;
        FileNames = new[] { FileName };
        FilterIndex = d.FilterIndex;
        return DialogResult.OK;
    }
}

public sealed class FolderBrowserDialog : IDisposable
{
    public void Dispose() { }

    public string Description { get; set; } = "";
    public string SelectedPath { get; set; } = "";
    public bool ShowNewFolderButton { get; set; } = true;
    public bool UseDescriptionForTitle { get; set; }

    public DialogResult ShowDialog() => ShowDialog(null);

    public DialogResult ShowDialog(object? owner)
    {
        var d = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Description,
            InitialDirectory = SelectedPath,
            Multiselect = false,
        };
        var cwd = DialogWorkingDirectory.Capture();
        bool? ok;
        try { ok = d.ShowDialog(MessageBox.WindowOf(owner)); }
        finally { DialogWorkingDirectory.Restore(cwd); }
        if (ok != true) return DialogResult.Cancel;
        SelectedPath = d.FolderName;
        return DialogResult.OK;
    }
}

public sealed class PrintDialog : IDisposable
{
    public void Dispose() { }

    public System.Drawing.Printing.PrintDocument? Document { get; set; }
    public bool AllowSomePages { get; set; } = true;
    public bool AllowSelection { get; set; } = true;
    public bool AllowPrintToFile { get; set; } = true;
    public bool UseEXDialog { get; set; }

    public DialogResult ShowDialog() => ShowDialog(null);

    public DialogResult ShowDialog(object? owner)
    {
        var d = new System.Windows.Controls.PrintDialog
        {
            UserPageRangeEnabled = AllowSomePages,
            SelectedPagesEnabled = AllowSelection,
            CurrentPageEnabled = false,
        };
        if (d.ShowDialog() != true) return DialogResult.Cancel;
        if (Document != null)
        {
            var ps = Document.PrinterSettings;
            if (d.PrintQueue is { } q) ps.PrinterName = q.FullName;
            if (d.PrintTicket is { } ticket)
            {
                ApplyTicket(ps, ticket);
            }
            if (AllowSomePages && d.PageRangeSelection == System.Windows.Controls.PageRangeSelection.UserPages)
            {
                ps.PrintRange = System.Drawing.Printing.PrintRange.SomePages;
                ps.FromPage = d.PageRange.PageFrom;
                ps.ToPage = d.PageRange.PageTo;
            }
            else
            {
                ps.PrintRange = System.Drawing.Printing.PrintRange.AllPages;
            }
        }
        return DialogResult.OK;
    }

    private static void ApplyTicket(System.Drawing.Printing.PrinterSettings ps, System.Printing.PrintTicket ticket)
    {
        try
        {
            var copies = ticket.CopyCount;
            if (copies is int n && n > 0) ps.Copies = (short)Math.Min(short.MaxValue, n);
            var orientation = ticket.PageOrientation;
            if (orientation is System.Printing.PageOrientation o)
                ps.DefaultPageSettings.Landscape = o == System.Printing.PageOrientation.Landscape;
            var duplex = ticket.Duplexing switch
            {
                System.Printing.Duplexing.OneSided => System.Drawing.Printing.Duplex.Simplex,
                System.Printing.Duplexing.TwoSidedLongEdge => System.Drawing.Printing.Duplex.Horizontal,
                System.Printing.Duplexing.TwoSidedShortEdge => System.Drawing.Printing.Duplex.Vertical,
                _ => (System.Drawing.Printing.Duplex?)null,
            };
            if (duplex is { } d) ps.Duplex = d;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            AppLog.Warn("Print ticket could not be applied; printer name and page range only.", ex);
        }
    }
}
}
