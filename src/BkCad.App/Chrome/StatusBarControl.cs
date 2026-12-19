// Status bar, ported from
// reference/everything/src/cad/src/ui/statusbar.js (AGPL-3.0-only):
// Model chip, cycling coordinate readout, and the drafting-aid toggles with
// their option menus (snap spacing, polar increment, object snap modes).

using BkCad.Core;
using BkCad.Editor;
using BkCad.Geometry;

namespace BkCad.App.Chrome;

internal interface IStatusHost
{
    BkCad.Editor.Editor Ed { get; }
    Drawing? ActiveDrawing { get; }
    Form HostForm { get; }
    bool GetToggle(string key);
    void ToggleSetting(string key);
    void SetSetting(string key, object value);
    void RunAppCommand(string name);
    void ToggleCleanScreen();
    void Redraw();
}

internal sealed class StatusBarControl : Control
{
    private const float H = 30;

    private readonly IStatusHost _host;
    private string _coordMode = "abs";
    private string _coords = "0, 0";
    private double _lastX, _lastY;
    private Pt? _lastBase;

    private readonly (string Key, string Label, string Icon, string? Keys, string? Menu)[] _toggles =
    [
        ("grid", "Grid", "grid", "F7", null),
        ("snap", "Snap to grid", "snap", "F9", "snap"),
        ("ortho", "Ortho mode", "ortho", "F8", null),
        ("polar", "Polar tracking", "polar", "F10", "polar"),
        ("osnap", "Object snap", "osnap", "F3", "osnap"),
        ("otrack", "Object snap tracking", "otrack", "F11", null),
        ("dyn", "Dynamic input", "dyn-input", "F12", null),
        ("lwDisplay", "Show lineweights", "lineweight", null, null),
        ("selPreview", "Selection preview", "sel-cycle", null, null),
    ];

    private sealed class Region
    {
        public RectangleF Rect;
        public string Tag = "";
        public Action? Click;
        public Action? Context;
        public TipSpec? Tip;
    }

    private readonly List<Region> _regions = new();
    private string? _hot;

    public StatusBarControl(IStatusHost host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
        Invalidate();
    }

    public void RefreshState() => Invalidate();

    public void SetCoords(double x, double y, Pt? basePoint)
    {
        _lastX = x;
        _lastY = y;
        _lastBase = basePoint;
        var hd = _host.ActiveDrawing?.Header;
        if (_coordMode == "off")
        {
            _coords = "Coordinates off";
        }
        else if (_coordMode == "rel" && basePoint is { } b)
        {
            var d = Math.Sqrt((x - b.X) * (x - b.X) + (y - b.Y) * (y - b.Y));
            var a = Math.Atan2(y - b.Y, x - b.X);
            _coords = $"{Units.FormatLinear(d, hd)} < {Units.FormatDirection(a, hd)}";
        }
        else
        {
            _coords = $"{Units.FormatLinear(x, hd)}, {Units.FormatLinear(y, hd)}";
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var theme = ModuleTheme.Ui(ModuleKind.TwoD);
        var w = Width / s;
        using (var bg = new SolidBrush(theme.BgApp)) e.Graphics.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(theme.Border)) e.Graphics.DrawLine(pen, 0, 0.5f, w, 0.5f);
        _regions.Clear();

        // Left: Model chip and coordinates.
        var modelFont = ChromeStyle.Ui(11, bold: true);
        var modelW = ChromeStyle.Measure(e.Graphics, "Model", modelFont).Width + 20;
        var model = new RectangleF(6, 3, modelW, 24);
        ChromeStyle.Box(e.Graphics, model, 4, theme.BgChrome, theme.Border);
        ChromeStyle.Text(e.Graphics, "Model", modelFont, theme.Fg, model, StringAlignment.Center);
        var coordsFont = ChromeStyle.Ui(12, mono: true);
        var coordsW = Math.Min(260, ChromeStyle.Measure(e.Graphics, _coords, coordsFont).Width + 12);

        // Right: drafting aids, units, settings, clean screen.
        var x = w - 6;
        var cs = new RectangleF(x - 28, 3, 28, 24);
        if (_hot == "cs") ChromeStyle.Fill(e.Graphics, cs, 4, theme.BgHover);
        ChromeStyle.Icon(e.Graphics, "clean-screen", new RectangleF(cs.X + 5.5f, cs.Y + 3.5f, 17, 17), theme.FgFaint);
        Add(new Region
        {
            Rect = cs, Tag = "cs", Tip = new TipSpec("Clean screen", null, "Ctrl+0"),
            Click = () => _host.ToggleCleanScreen(),
        });
        x = cs.X;
        var gear = new RectangleF(x - 28, 3, 28, 24);
        if (_hot == "gear") ChromeStyle.Fill(e.Graphics, gear, 4, theme.BgHover);
        ChromeStyle.Icon(e.Graphics, "settings", new RectangleF(gear.X + 5.5f, gear.Y + 3.5f, 17, 17), theme.FgFaint);
        Add(new Region
        {
            Rect = gear, Tag = "gear", Tip = new TipSpec("Drafting settings"),
            Click = () => _host.RunAppCommand("DSETTINGS"),
        });
        x = gear.X;
        var unitsText = _host.ActiveDrawing?.Header.Units ?? "mm";
        if (unitsText == "unitless") unitsText = "Unitless";
        var unitsW = ChromeStyle.Measure(e.Graphics, unitsText, ChromeStyle.Ui(12)).Width + 16;
        var units = new RectangleF(x - unitsW, 3, unitsW, 24);
        if (_hot == "units") ChromeStyle.Fill(e.Graphics, units, 4, theme.BgHover);
        ChromeStyle.Text(e.Graphics, unitsText, ChromeStyle.Ui(12), theme.FgMuted, units, StringAlignment.Center);
        Add(new Region
        {
            Rect = units, Tag = "units", Tip = new TipSpec("Drawing units"),
            Click = () => _host.RunAppCommand("UNITS"),
        });
        x = units.X;
        using (var sep = new Pen(theme.Border)) e.Graphics.DrawLine(sep, x - 4.5f, 7, x - 4.5f, 23);
        x -= 4 + 4;

        for (var i = _toggles.Length - 1; i >= 0; i--)
        {
            var (key, label, icon, keys, menu) = _toggles[i];
            var pressed = _host.GetToggle(key);
            var arrowW = menu != null ? 14f : 0f;
            var btnW = Math.Max(28, arrowW > 0 ? 28 : 28);
            var group = new RectangleF(x - (btnW + arrowW), 3, btnW + arrowW, 24);
            var btn = new RectangleF(group.X, group.Y, btnW, 24);
            if (pressed) ChromeStyle.Fill(e.Graphics, btn, 4, theme.AccentSoft);
            if (_hot == "t:" + key) ChromeStyle.Fill(e.Graphics, btn, 4, pressed ? theme.AccentSoft : theme.BgHover);
            ChromeStyle.Icon(e.Graphics, icon, new RectangleF(btn.X + 5.5f, btn.Y + 3.5f, 17, 17),
                pressed ? theme.AccentText : theme.FgFaint);
            var tip = new TipSpec(label, null, keys);
            Add(new Region
            {
                Rect = btn, Tag = "t:" + key, Tip = tip,
                Click = () => _host.ToggleSetting(key),
                Context = menu != null ? () => ShowMenu(menu, new RectangleF(group.Right, group.Top, 0, group.Height)) : null,
            });
            if (menu != null)
            {
                var arrow = new RectangleF(btn.Right, btn.Y, 14, 24);
                if (_hot == "a:" + key) ChromeStyle.Fill(e.Graphics, arrow, 4, theme.BgHover);
                ChromeStyle.Icon(e.Graphics, "chevron-down", new RectangleF(arrow.X + 2, arrow.Y + 7, 11, 11), theme.FgMuted);
                Add(new Region
                {
                    Rect = arrow, Tag = "a:" + key, Tip = new TipSpec(Loc.F("{0} settings", Loc.T(label))),
                    Click = () => ShowMenu(menu, new RectangleF(group.Right, group.Top, 0, group.Height)),
                });
            }
            x = group.X - 1;
        }

        var coords = new RectangleF(model.Right + 8, 3, Math.Max(40, x - 8 - (model.Right + 8)), 24);
        if (_hot == "coords") ChromeStyle.Fill(e.Graphics, coords, 4, theme.BgHover);
        ChromeStyle.Text(e.Graphics, _coords, coordsFont, theme.FgMuted,
            new RectangleF(coords.X + 6, coords.Y - 1, Math.Min(coords.Width - 12, coordsW), 24));
        Add(new Region
        {
            Rect = coords, Tag = "coords",
            Tip = new TipSpec("Coordinates", "Click to switch between absolute, relative and off"),
            Click = CycleCoords,
        });
    }

    private void Add(Region r) => _regions.Add(r);

    private void CycleCoords()
    {
        _coordMode = _coordMode == "abs" ? "rel" : _coordMode == "rel" ? "off" : "abs";
        SetCoords(_lastX, _lastY, _lastBase);
    }

    private void ShowMenu(string kind, RectangleF localCss)
    {
        Tooltips.Hide();
        var s = ChromeStyle.Scale(this);
        var p = PointToScreen(new Point((int)(localCss.X * s), (int)(localCss.Y * s)));
        var anchor = new Rectangle(p.X, p.Y, (int)(14 * s), (int)(Math.Max(24, localCss.Height) * s));
        var ed = _host.Ed;
        var items = new List<MenuItem>();
        switch (kind)
        {
            case "osnap":
            {
                foreach (var mode in ObjectSnap.Modes)
                {
                    var id = mode.Id;
                    var on = ed.Settings.OsnapModes.Contains(id);
                    items.Add(new MenuItem
                    {
                        Label = mode.Label,
                        Icon = MenuIcon.FromName("snap-" + id),
                        Checked = on,
                        Action = () =>
                        {
                            var next = new List<string>(ed.Settings.OsnapModes);
                            if (next.Contains(id)) next.Remove(id);
                            else next.Add(id);
                            _host.SetSetting("osnapModes", next);
                            if (!ed.Settings.Osnap) _host.SetSetting("osnap", true);
                            ShowMenu("osnap", localCss);
                        },
                    });
                }
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem
                {
                    Label = "Object snap settings...", Icon = MenuIcon.FromName("settings"),
                    Action = () => _host.RunAppCommand("DSETTINGS"),
                });
                break;
            }
            case "polar":
            {
                foreach (var a in new[] { 90.0, 45, 30, 22.5, 18, 15, 10, 5 })
                {
                    var inc = a;
                    items.Add(new MenuItem
                    {
                        Label = $"{a:0.##}, {a * 2:0.##}, {a * 3:0.##}, {a * 4:0.##}...",
                        Checked = Math.Abs(ed.Settings.PolarInc - inc) < 1e-9,
                        Radio = true,
                        Action = () =>
                        {
                            _host.SetSetting("polarInc", inc);
                            _host.SetSetting("polar", true);
                        },
                    });
                }
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem
                {
                    Label = "Tracking settings...", Icon = MenuIcon.FromName("settings"),
                    Action = () => _host.RunAppCommand("DSETTINGS"),
                });
                break;
            }
            case "snap":
            {
                foreach (var v in new[] { 1.0, 2.5, 5, 10, 25, 50, 100 })
                {
                    var sp = v;
                    items.Add(new MenuItem
                    {
                        Label = Loc.F("Spacing {0:0.##}", v),
                        Checked = Math.Abs(ed.Settings.SnapSpacing - sp) < 1e-9,
                        Radio = true,
                        Action = () =>
                        {
                            _host.SetSetting("snapSpacing", sp);
                            _host.SetSetting("snap", true);
                        },
                    });
                }
                items.Add(new MenuItem { Separator = true });
                items.Add(new MenuItem
                {
                    Label = "Snap settings...", Icon = MenuIcon.FromName("settings"),
                    Action = () => _host.RunAppCommand("DSETTINGS"),
                });
                break;
            }
        }
        MenuPopup.ShowMenu(_host.HostForm, items, anchor, alignRight: true);
    }

    // Input -----------------------------------------------------------------

    private Region? Hit(PointF p)
    {
        for (var i = _regions.Count - 1; i >= 0; i--)
            if (_regions[i].Rect.Contains(p)) return _regions[i];
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var region = Hit(p);
        if (region?.Tag != _hot)
        {
            _hot = region?.Tag;
            Invalidate();
        }
        if (region?.Tip != null) Tooltips.Hover(this, region.Tip, Cursor.Position);
        else Tooltips.Hide();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = null;
        Tooltips.Hide();
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var region = Hit(new PointF(e.X / s, e.Y / s));
        if (region == null) return;
        if (e.Button == MouseButtons.Right)
        {
            region.Context?.Invoke();
            return;
        }
        if (e.Button == MouseButtons.Left)
        {
            Tooltips.Hide();
            region.Click?.Invoke();
        }
    }
}
