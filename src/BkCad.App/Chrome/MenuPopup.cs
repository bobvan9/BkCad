// Popover menus, ported from reference/everything/src/cad/src/ui/menu.js
// (AGPL-3.0-only): arrow-key navigation, letter jump, submenus, check and
// radio marks, shortcuts, and viewport-aware placement.

using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace BkCad.App.Chrome;

internal enum MenuIconKind
{
    None,
    Name,
    Swatch,
    Lineweight,
    Linetype,
}

internal sealed class MenuIcon
{
    public MenuIconKind Kind { get; init; }
    public string? Name { get; init; }
    public Color Color { get; init; }
    public int Lineweight { get; init; }
    public float[]? Pattern { get; init; }

    public static MenuIcon FromName(string? name) => new() { Kind = name == null ? MenuIconKind.None : MenuIconKind.Name, Name = name };
    public static MenuIcon Swatch(Color c) => new() { Kind = MenuIconKind.Swatch, Color = c };
    public static MenuIcon Lw(int lw) => new() { Kind = MenuIconKind.Lineweight, Lineweight = lw };
    public static MenuIcon Lt(float[]? pattern) => new() { Kind = MenuIconKind.Linetype, Pattern = pattern };
}

internal sealed class MenuItem
{
    public string? Label;
    public MenuIcon? Icon;
    public string? Shortcut;
    public bool Checked;
    public bool Radio;
    public bool Disabled;
    public bool Separator;
    public string? Header;
    public Action? Action;
    public List<MenuItem>? Submenu;
    public string? Title;
}

internal sealed class MenuPopup : Form
{
    private static readonly List<MenuPopup> Open = new();
    private static bool _bulkClosing;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);

    private readonly List<MenuItem> _items;
    private readonly UiTheme _theme;
    private int _hot = -1;
    private MenuPopup? _child;
    private bool _ignoreDeactivate;
    private readonly bool _parentMenu;
    private readonly Form? _rootOwner;
    private readonly Action<int>? _onNavigate;
    private readonly bool _focusLast;

    private MenuPopup(List<MenuItem> items, bool parentMenu, UiTheme theme, Form? rootOwner, Action<int>? onNavigate = null, bool focusLast = false)
    {
        _items = items;
        _parentMenu = parentMenu;
        _theme = theme;
        _rootOwner = rootOwner;
        _onNavigate = onNavigate;
        _focusLast = focusLast;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = _theme.BgElev;
        KeyPreview = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Padding = new Padding(0);
        EnableRoundedCorners(6f);
    }

    public static MenuPopup? ShowMenu(Form? owner, IEnumerable<MenuItem> items, Rectangle anchor, bool alignRight = false,
        UiTheme? theme = null, Action<int>? onNavigate = null, bool focusLast = false)
    {
        CloseAll();
        var menu = new MenuPopup(items.Where(i => i != null).ToList(), parentMenu: false, theme ?? ThemeManager.Active,
            owner, onNavigate, focusLast);
        menu.ComputeSize();
        menu.Place(anchor, alignRight);
        Open.Add(menu);
        menu.Show(owner);
        if (owner == null) menu.ClaimForeground();
        menu.Focus();
        if (focusLast) menu.PickLast();
        else menu.PickFirst();
        return menu;
    }

    // A tray popup opens from a shell callback while another window (often the desktop or
    // Explorer) still holds the foreground. Without the foreground Windows never sends
    // WA_INACTIVE, so clicks outside would leave the menu on screen. SetForegroundWindow is
    // refused by the foreground lock in that context; SwitchToThisWindow performs the switch.
    private void ClaimForeground()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero || GetForegroundWindow() == hwnd) return;
        SetForegroundWindow(hwnd);
        if (GetForegroundWindow() != hwnd) SwitchToThisWindow(hwnd, false);
    }

    /// <summary>Dismisses every open menu (Escape outside a focused menu, viewport clicks).</summary>
    public static void CloseAllMenus() => CloseAll();

    private static void CloseAll()
    {
        _bulkClosing = true;
        try
        {
            while (Open.Count > 0)
            {
                var m = Open[^1];
                Open.RemoveAt(Open.Count - 1);
                m._child = null;
                if (!m.IsDisposed) m.Close();
            }
        }
        finally
        {
            _bulkClosing = false;
        }
    }

    private void CloseFromHere()
    {
        var i = Open.IndexOf(this);
        if (i < 0)
        {
            if (!IsDisposed) Close();
            return;
        }
        _bulkClosing = true;
        try
        {
            while (Open.Count > i)
            {
                var m = Open[^1];
                Open.RemoveAt(Open.Count - 1);
                if (!ReferenceEquals(m, this) && !m.IsDisposed) m.Close();
            }
        }
        finally
        {
            _bulkClosing = false;
        }
        _child = null;
        if (!IsDisposed) Close();
    }

    private void ComputeSize()
    {
        var labelFont = ChromeStyle.Ui(12);
        var kbdFont = ChromeStyle.Ui(11, mono: true);
        var headerFont = ChromeStyle.Ui(11);
        var max = 0f;
        foreach (var it in _items)
        {
            if (it.Separator) continue;
            if (it.Header != null)
            {
                max = Math.Max(max, ChromeStyle.Measure(null, it.Header, headerFont).Width + 16);
                continue;
            }
            var w = 4f + 14 + 8 + 16 + 8;
            w += ChromeStyle.Measure(null, it.Label ?? "", labelFont).Width;
            if (it.Shortcut != null) w += 8 + ChromeStyle.Measure(null, it.Shortcut, kbdFont).Width;
            if (it.Submenu != null) w += 8 + 14;
            w += 8;
            max = Math.Max(max, w);
        }
        var width = Math.Clamp((int)Math.Ceiling(max) + 8, 200, 360);
        var height = 8;
        foreach (var it in _items)
        {
            if (it.Separator) height += 9;
            else if (it.Header != null) height += 25;
            else height += 30;
        }
        var s = ChromeStyle.Scale(this);
        Size = new Size((int)Math.Ceiling(width * s), (int)Math.Ceiling(height * s));
        MinimumSize = Size;
    }

    private void Place(Rectangle anchor, bool alignRight)
    {
        var s = ChromeStyle.Scale(this);
        var w = Width;
        var h = Height;
        var x = alignRight ? anchor.Right - w : anchor.Left;
        var y = anchor.Bottom + (int)(2 * s);
        var screen = Screen.FromPoint(anchor.Location).WorkingArea;
        if (y + h > screen.Bottom - 8 && anchor.Top - h - (int)(2 * s) > screen.Top + 8)
            y = anchor.Top - h - (int)(2 * s);
        x = Math.Max(screen.Left + 8, Math.Min(x, screen.Right - w - 8));
        y = Math.Max(screen.Top + 8, Math.Min(y, screen.Bottom - h - 8));
        Location = new Point(x, y);
    }

    private void PickFirst()
    {
        _hot = -1;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Separator || _items[i].Header != null || _items[i].Disabled) continue;
            _hot = i;
            break;
        }
        Invalidate();
    }

    private void PickLast()
    {
        _hot = -1;
        for (var i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i].Separator || _items[i].Header != null || _items[i].Disabled) continue;
            _hot = i;
            break;
        }
        Invalidate();
    }

    private RectangleF ItemRect(int index)
    {
        var y = 4f;
        for (var i = 0; i < index; i++)
        {
            if (_items[i].Separator) y += 9;
            else if (_items[i].Header != null) y += 25;
            else y += 30;
        }
        var h = _items[index].Separator ? 9 : _items[index].Header != null ? 25 : 30;
        var s = ChromeStyle.Scale(this);
        return new RectangleF(4, y, Width / s - 8, h);
    }

    private int HitTest(PointF p)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.Separator || it.Header != null) continue;
            if (ItemRect(i).Contains(p)) return it.Disabled ? -1 : i;
        }
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        using (var bg = new SolidBrush(_theme.BgElev)) e.Graphics.FillRectangle(bg, 0, 0, Width / s, Height / s);
        ChromeStyle.Stroke(e.Graphics, new RectangleF(0, 0, Width / s, Height / s), 6, _theme.BorderStrong);
        var labelFont = ChromeStyle.Ui(12);
        var kbdFont = ChromeStyle.Ui(11, mono: true);
        var headerFont = ChromeStyle.Ui(11);
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = ItemRect(i);
            if (it.Separator)
            {
                using var pen = new Pen(_theme.Border);
                e.Graphics.DrawLine(pen, r.X + 2, r.Y + 4, r.Right - 2, r.Y + 4);
                continue;
            }
            if (it.Header != null)
            {
                ChromeStyle.Text(e.Graphics, it.Header, headerFont, _theme.FgMuted,
                    new RectangleF(r.X + 8, r.Y + 6, r.Width - 16, 15));
                continue;
            }
            if (i == _hot)
                ChromeStyle.Fill(e.Graphics, new RectangleF(r.X, r.Y, r.Width, 30), 4, _theme.AccentSoft);
            var x = r.X + 4;
            if (it.Checked)
                ChromeStyle.Icon(e.Graphics, "check", new RectangleF(x, r.Y + 8, 14, 14), _theme.AccentText);
            x += 14 + 8;
            DrawIcon(e.Graphics, it.Icon, new RectangleF(x, r.Y + 7, 16, 16), r.Y);
            x += 16 + 8;
            var color = it.Disabled ? _theme.FgFaint : _theme.Fg;
            var right = r.Right - 8;
            if (it.Submenu != null)
            {
                ChromeStyle.Icon(e.Graphics, "chevron-right", new RectangleF(right - 14, r.Y + 8, 14, 14), _theme.FgMuted);
                right -= 14 + 8;
            }
            if (it.Shortcut != null)
            {
                var kw = ChromeStyle.Measure(e.Graphics, it.Shortcut, kbdFont).Width;
                ChromeStyle.Text(e.Graphics, it.Shortcut, kbdFont, _theme.FgMuted,
                    new RectangleF(right - kw, r.Y, kw + 1, 30), StringAlignment.Far);
                right -= kw + 8;
            }
            ChromeStyle.Text(e.Graphics, it.Label ?? "", labelFont, color,
                new RectangleF(x, r.Y, Math.Max(5, right - x), 30));
        }
    }

    private void DrawIcon(UiGraphics g, MenuIcon? icon, RectangleF box, float itemY)
    {
        if (icon == null) return;
        switch (icon.Kind)
        {
            case MenuIconKind.Name:
                ChromeStyle.Icon(g, icon.Name!, box, _theme.FgMuted);
                break;
            case MenuIconKind.Swatch:
                ChromeStyle.Box(g, new RectangleF(box.X + 1, itemY + 8, 14, 14), 2, icon.Color, Color.FromArgb(120, _theme.Fg));
                break;
            case MenuIconKind.Lineweight:
            {
                var px = icon.Lineweight >= 0 ? Math.Clamp((int)Math.Round(icon.Lineweight / 100f * 4), 1, 6) : 1;
                using var brush = new SolidBrush(_theme.FgMuted);
                g.FillRectangle(brush, box.X, itemY + 15 - px / 2f, 15, px);
                break;
            }
            case MenuIconKind.Linetype:
            {
                var y = itemY + 15;
                using var pen = new Pen(_theme.FgMuted, 1.5f);
                if (icon.Pattern is { Length: > 0 } pat && pat.Any(v => v != 0))
                {
                    var k = 15f / Math.Max(4, pat.Where(v => v > 0).Sum());
                    var cx = box.X;
                    var on = true;
                    foreach (var v in pat)
                    {
                        var len = Math.Max(1, Math.Abs(v) * k);
                        if (on && v > 0) g.DrawLine(pen, cx, y, Math.Min(cx + len, box.X + 16), y);
                        cx += len;
                        if (cx > box.X + 16) break;
                        on = !on;
                    }
                }
                else
                {
                    g.DrawLine(pen, box.X, y, box.X + 15, y);
                }
                break;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var hit = HitTest(new PointF(e.X / s, e.Y / s));
        if (hit != _hot)
        {
            _hot = hit;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var hit = HitTest(new PointF(e.X / s, e.Y / s));
        if (hit >= 0) Activate(hit);
    }

    private void Activate(int index)
    {
        var it = _items[index];
        if (it.Disabled) return;
        if (it.Submenu != null)
        {
            var r = ItemRect(index);
            var s = ChromeStyle.Scale(this);
            var pt = PointToScreen(new Point((int)((r.Right - 2) * s), (int)((r.Y - 4) * s)));
            var screen = Screen.FromPoint(pt).WorkingArea;
            var child = new MenuPopup(it.Submenu, parentMenu: true, _theme, _rootOwner);
            child.ComputeSize();
            _ignoreDeactivate = true;
            child.Place(new Rectangle(pt.X, pt.Y, 0, 0), alignRight: false);
            _child = child;
            Open.Add(child);
            child.Show(this);
            child.Focus();
            child.PickFirst();
            _ignoreDeactivate = false;
            return;
        }
        var action = it.Action;
        var owner = _rootOwner;
        CloseAll();
        // Destroying the active child popup and its owner popup in one pass leaves Windows no
        // active window to fall back to, so the foreground lands on another application. Hand
        // it back to the window the menu belongs to before the command runs.
        RestoreOwner(owner);
        action?.Invoke();
    }

    private static void RestoreOwner(Form? owner)
    {
        if (owner == null || owner.IsDisposed || !owner.Visible || owner.WindowState == FormWindowState.Minimized) return;
        owner.Activate();
        var hwnd = owner.Handle;
        if (hwnd != IntPtr.Zero && GetForegroundWindow() != hwnd) SwitchToThisWindow(hwnd, false);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (_bulkClosing || _ignoreDeactivate) return;
        if (_child is { IsDisposed: false, Visible: true }) return;
        CloseAll();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var list = _items;
        switch (keyData)
        {
            case Keys.Down:
                Move(1);
                return true;
            case Keys.Up:
                Move(-1);
                return true;
            case Keys.Home:
                PickFirst();
                return true;
            case Keys.End:
                for (var i = list.Count - 1; i >= 0; i--)
                    if (!list[i].Separator && list[i].Header == null && !list[i].Disabled)
                    {
                        _hot = i;
                        Invalidate();
                        break;
                    }
                return true;
            case Keys.Escape:
                CloseFromHere();
                return true;
            case Keys.Left:
                if (_parentMenu)
                {
                    CloseFromHere();
                    return true;
                }
                if (_onNavigate != null)
                {
                    CloseAll();
                    _onNavigate(-1);
                }
                return true;
            case Keys.Right:
                if (_hot >= 0 && list[_hot].Submenu != null) Activate(_hot);
                else if (!_parentMenu && _onNavigate != null)
                {
                    CloseAll();
                    _onNavigate(1);
                }
                return true;
            case Keys.Enter:
            case Keys.Space:
                if (_hot >= 0) Activate(_hot);
                return true;
            case Keys.Tab:
                CloseAll();
                RestoreOwner(_rootOwner);
                return true;
        }
        if (keyData >= Keys.A && keyData <= Keys.Z)
        {
            var ch = (char)('A' + (keyData - Keys.A));
            Jump(ch);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Move(int dir)
    {
        var count = _items.Count;
        if (count == 0) return;
        var i = _hot;
        for (var k = 0; k < count; k++)
        {
            i = (i + dir + count) % count;
            var it = _items[i];
            if (it.Separator || it.Header != null || it.Disabled) continue;
            _hot = i;
            Invalidate();
            return;
        }
    }

    private void Jump(char ch)
    {
        var list = _items;
        var start = _hot;
        for (var k = 1; k <= list.Count; k++)
        {
            var i = (start + k + list.Count) % list.Count;
            var it = list[i];
            if (it.Separator || it.Header != null || it.Disabled) continue;
            if ((it.Label ?? "").StartsWith(ch.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                _hot = i;
                Invalidate();
                return;
            }
        }
    }
}
