// Unified title bar paint: brand + workspace name, menubar, quick access,
// document title and state, command search placeholder, the workspace switch
// and the narrow-window menu button. Ported from app/shell.ts (buildShell) and
// app/app.ts (syncChrome) — AGPL-3.0-only. The workspaces feed their menus and
// quick access items through ITitleHost.

using BkCad.App.Account;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed partial class TitleBarControl
{
    private const float TbPadX = 8f;
    private const float TbGap = 6f;

    private System.Windows.Forms.Timer? _menuHoverTimer;
    private MenuPopup? _menuPopup;
    private int _menuIndex = -1;
    private int _menuClosedIndex = -1;
    private long _menuClosedTick;

    private string ModeName() => _modeName ?? (_host.PdfMode ? "PDF" : _host.PaintMode ? "PIC" : _host.MailMode ? "MAIL" : _host.ErpMode ? "ERP" : _host.RemoteMode ? "REMOTE" : "2D");

    private static float SearchWidth(float w) => w > 1180 ? 190f : 130f;

    private static bool ShowSettingsButton(float w) => w > 1180;

    /// <summary>
    /// The right-hand cluster, laid out left to right as: command search,
    /// workspace switch, theme, settings, then the account chip last — the
    /// avatar sits at the far right (Chrome style) instead of next to the brand.
    /// </summary>
    private readonly struct BarRightCluster
    {
        public RectangleF Search { get; init; }
        public RectangleF? Switch { get; init; }
        public RectangleF Theme { get; init; }
        public RectangleF? Settings { get; init; }
        public RectangleF Chip { get; init; }
    }

    private BarRightCluster RightCluster(UiGraphics? g, float w)
    {
        var chipW = AccountChipWidth(g, w);
        var chip = new RectangleF(w - 8f - chipW, 6, chipW, 28);
        var rp = chip.X - TbGap;
        RectangleF? settings = null;
        if (ShowSettingsButton(w))
        {
            settings = new RectangleF(rp - 30f, 5, 30, 30); // settings, left of the avatar
            rp -= 30f + 2f;
        }
        var theme = new RectangleF(rp - 30f, 5, 30, 30);    // theme, left of settings
        rp -= 30f + 6f;
        RectangleF? modeSwitch = null;
        var switchW = ModeSwitchWidthForPaint(g);
        if (switchW > 0f)
        {
            modeSwitch = new RectangleF(rp - switchW, 6, switchW, 28);
            rp = modeSwitch.Value.X - 6f;
        }
        var search = new RectangleF(rp - SearchWidth(w), 6, SearchWidth(w), 28);
        return new BarRightCluster
        {
            Search = search, Switch = modeSwitch, Theme = theme, Settings = settings, Chip = chip,
        };
    }

    // ---- paint ----

    private void PaintBar(UiGraphics g, float w)
    {
        _regions.Clear();
        var kind = ActiveModule();
        var uiTheme = ThemeManager.Active;
        var dark = uiTheme.IsDark;
        var fg = AppTheme.Color("--text");
        var fg2 = AppTheme.Color("--text-2");
        var fg3 = AppTheme.Color("--text-3");
        var hover = ModuleTheme.Mix(AppTheme.Color("--hover"), ModuleTheme.Soft(kind, dark), 0.28f);
        var accent = AppTheme.Color("--accent");
        var accentWeak = AppTheme.Color("--accent-weak");
        var accentBorder = AppTheme.Color("--accent-border");
        var border = ModuleTheme.Mix(AppTheme.Color("--border"), ModuleTheme.Soft(kind, dark), 0.30f);
        var chrome = ModuleTheme.Surface(AppTheme.Color("--chrome"), kind, dark, chrome: true);

        using (var bg = new SolidBrush(chrome)) g.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(border)) g.DrawLine(pen, 0, H - 0.5f, w, H - 0.5f);

        var x = TbPadX;

        // Mobile menu button (shown while the menubar is hidden, ≤1023px).
        if (w <= 1023)
        {
            var mr = new RectangleF(x, 6, 28, 28);
            if (_hot == "mobile") ChromeStyle.Fill(g, mr, 3, hover);
            ChromeStyle.Icon(g, "menu", new RectangleF(mr.X + 4, mr.Y + 4, 20, 20),
                _hot == "mobile" ? fg : fg2);
            var mrect = mr;
            _regions.Add(new Region
            {
                Rect = mr, Tag = "mobile", Tip = new TipSpec("Menu"), Click = () => ShowMobileMenu(mrect),
            });
            x = mr.Right + TbGap;
        }

        // .tb-brand: icon and workspace name (the name hides at ≤1240px).
        AppIcon.Draw(g, new RectangleF(x, 9, 22, 22));
        x += 22f;
        if (w > 1240)
        {
            x += 7f;
            var nameFont = ChromeStyle.Ui(14, bold: true);
            var mode = ModeName();
            var nameW = ChromeStyle.Measure(g, mode, nameFont).Width;
            ChromeStyle.Text(g, mode, nameFont, ModuleTheme.Ink(kind, dark), new RectangleF(x, 0, nameW + 2, H));
            x += nameW;
        }
        x += 4f;

        // .menubar (hidden at ≤1023px).
        if (w > 1023)
        {
            x += TbGap;
            var menus = _host.TitleMenus();
            var mf = ChromeStyle.Ui(13);
            for (var i = 0; i < menus.Length; i++)
            {
                if (i > 0) x += 1f;
                var tw = ChromeStyle.Measure(g, menus[i].Label, mf).Width;
                var r = new RectangleF(x, 6, tw + 18, 28);
                var open = _menuPopup != null && _menuIndex == i;
                if (open || _hot == "menu:" + i) ChromeStyle.Fill(g, r, 3, hover);
                ChromeStyle.Text(g, menus[i].Label, mf, fg, r, StringAlignment.Center);
                var idx = i;
                var rect = r;
                _regions.Add(new Region { Rect = r, Tag = "menu:" + idx, Click = () => OpenTitleMenu(idx, rect) });
                x = r.Right;
            }
            x += TbGap;
            // .tb-sep
            x += 4f;
            using (var pen = new Pen(border)) g.DrawLine(pen, x + 0.5f, 10, x + 0.5f, 30);
            x += 1f + 4f + TbGap;
        }

        // .quick
        float QuickButton(float bx, TitleQuick q)
        {
            var r = new RectangleF(bx, 6, 28, 28);
            var enabled = q.Enabled;
            var pressed = enabled && q.Pressed;
            var hot = _hot == "qc:" + q.Id && enabled;
            if (pressed)
            {
                ChromeStyle.Fill(g, r, 3, accentWeak);
                ChromeStyle.Stroke(g, r, 3, accentBorder);
            }
            else if (hot)
            {
                ChromeStyle.Fill(g, r, 3, hover);
            }
            var col = pressed ? accent : hot ? fg : fg2;
            if (!enabled) col = ChromeStyle.Mixed(fg2, chrome, 0.62f);
            ChromeStyle.Icon(g, q.Icon, new RectangleF(bx + 5, 11, 18, 18), col);
            var tip = new TipSpec(q.Label, q.Desc, q.Keys);
            _regions.Add(new Region
            {
                Rect = r, Tag = "qc:" + q.Id, Tip = tip,
                Click = () => { if (q.Enabled) q.Click(); },
            });
            return bx + 28f + 1f;
        }
        float QuickSep(float bx)
        {
            using var pen = new Pen(border);
            g.DrawLine(pen, bx + 4.5f, 10, bx + 4.5f, 30);
            return bx + 4f + 1f + 4f + 1f;
        }
        foreach (var q in _host.TitleQuick(w))
        {
            if (q.Separator) x = QuickSep(x);
            else x = QuickButton(x, q);
        }
        x -= 1f; // the trailing .quick gap

        // .tb-center: document title and state, centered between the quick
        // access tools and the right-hand controls.
        var cluster = RightCluster(g, w);
        var searchRect = cluster.Search;
        var accountRect = cluster.Chip;
        var centerLeft = x + TbGap;
        var centerRight = searchRect.X - TbGap;
        if (centerRight > centerLeft)
        {
            var docName = _title;
            var state = _host.DocState;
            var titleFont = ChromeStyle.Ui(13);
            var nameW = ChromeStyle.Measure(g, docName, titleFont).Width;
            var colored = _host.ShowWindowColor;
            var pad = colored ? 10f : 8f;
            var titleW = nameW + pad * 2;
            var stateFont = ChromeStyle.Ui(11);
            var showState = w > 980 && state.Length > 0;
            var stateW = showState ? ChromeStyle.Measure(g, state, stateFont).Width : 0f;
            var total = titleW + (showState ? 6f + stateW : 0f);
            var maxW = centerRight - centerLeft;
            if (total > maxW)
            {
                titleW = Math.Max(24f, titleW - (total - maxW));
                total = maxW;
            }
            var cx = centerLeft + Math.Max(0f, (maxW - total) / 2f);
            var titleRect = new RectangleF(cx, 8, titleW, 24);
            var titleText = new RectangleF(titleRect.X + pad, titleRect.Y, Math.Max(1f, titleRect.Width - pad * 2), titleRect.Height);
            if (colored)
            {
                ChromeStyle.Fill(g, titleRect, 4, WindowColors.At(_host.WindowColorIndex));
                if (_hot == "doctitle")
                    ChromeStyle.Stroke(g, titleRect, 4, System.Drawing.Color.FromArgb(200, 255, 255, 255));
                ChromeStyle.Text(g, docName, titleFont, WindowColors.LabelText, titleText, StringAlignment.Center);
            }
            else
            {
                if (_hot == "doctitle") ChromeStyle.Stroke(g, titleRect, 3, border);
                ChromeStyle.Text(g, docName, titleFont, fg, titleText, StringAlignment.Center);
            }
            _regions.Add(new Region { Rect = titleRect, Tag = "doctitle" });
            if (showState)
                ChromeStyle.Text(g, state, stateFont, fg3, new RectangleF(titleRect.Right + 6, 0, stateW + 2, H));
        }

        // .tb-right: command search, workspace switch, theme and settings, with
        // the account chip last so the avatar sits at the far right.
        if (cluster.Switch is { } switchRect) ModeSwitch(g, uiTheme, switchRect.X);
        if (cluster.Settings is { } settingsRect)
        {
            if (_hot == "settings") ChromeStyle.Fill(g, settingsRect, 4, hover);
            ChromeStyle.Icon(g, "settings", new RectangleF(settingsRect.X + 6, 11, 18, 18), fg2);
            _regions.Add(new Region
            {
                Rect = settingsRect, Tag = "settings",
                Tip = new TipSpec(Loc.T("Options...")),
                Click = _host.ShowOptions,
            });
        }
        var themeIcon = _host.ThemePreference switch
        {
            ThemeMode.Light => "sun",
            ThemeMode.Dark => "moon",
            _ => "contrast",
        };
        var themeRect = cluster.Theme;
        if (_hot == "theme") ChromeStyle.Fill(g, themeRect, 4, hover);
        ChromeStyle.Icon(g, themeIcon, new RectangleF(themeRect.X + 6, 11, 18, 18), fg2);
        _regions.Add(new Region
        {
            Rect = themeRect, Tag = "theme",
            Tip = new TipSpec(Loc.F("Theme: {0}", Loc.T(_host.ThemePreference.ToString()))),
            Click = ShowThemeMenu,
        });

        // Command search box: opens the command palette.
        ChromeStyle.Box(g, searchRect, 5, AppTheme.Color("--panel"), border, 1f);
        ChromeStyle.Icon(g, "search",
            new RectangleF(searchRect.X + 8, searchRect.Y + 7, 14, 14), fg3);
        var kbd = "Ctrl K";
        var kw = ChromeStyle.Measure(g, kbd, ChromeStyle.Ui(11, mono: true)).Width + 12;
        var kr = new RectangleF(searchRect.Right - 6 - kw, searchRect.Y + 5, kw, 18);
        ChromeStyle.Text(g, w > 1180 ? "Search commands" : "Search", ChromeStyle.Ui(12), fg3,
            new RectangleF(searchRect.X + 28, searchRect.Y, Math.Max(10f, kr.X - 4 - searchRect.X - 28),
                searchRect.Height));
        ChromeStyle.Box(g, kr, 4, AppTheme.Color("--panel-2"), border);
        ChromeStyle.Text(g, kbd, ChromeStyle.Ui(11, mono: true), fg3, kr, StringAlignment.Center);
        _regions.Add(new Region
        {
            Rect = searchRect, Tag = "search", Tip = new TipSpec("Search commands", null, "Ctrl+K"),
            Click = _host.OpenSearch,
        });

        PaintAccountChip(g, accountRect);
    }

    /// <summary>Width of the account chip: the avatar alone when narrow, avatar + name when there is room.</summary>
    private static float AccountChipWidth(UiGraphics? g, float w)
    {
        if (w < 1000) return 32f;
        float textW = g == null ? 64f : ChromeStyle.Measure(g, AccountCaption(), ChromeStyle.Ui(12)).Width;
        return Math.Min(200f, 32f + textW + 10f);
    }

    private static string AccountCaption()
    {
        if (!RoamService.Shared.Connected) return Loc.T("Sign in");
        var name = RoamService.Shared.DisplayName;
        return name.Length > 0 ? name : RoamService.Shared.Username;
    }

    /// <summary>The account chip: avatar plus the signed-in name; a click opens the account menu.</summary>
    private void PaintAccountChip(UiGraphics g, RectangleF r)
    {
        var t = ThemeManager.Active;
        bool connected = RoamService.Shared.Connected;
        ChromeStyle.Box(g, r, 6, t.BgInput, t.BorderStrong);

        var avatar = new RectangleF(r.X + 4f, r.Y + 4f, 20f, 20f);
        AccountAvatar.Paint(g, avatar, connected ? RoamService.Shared.AvatarUrl : "", AccountCaption());

        if (r.Width > 40f)
        {
            ChromeStyle.Text(g, AccountCaption(), ChromeStyle.Ui(12), connected ? t.Fg : t.FgMuted,
                new RectangleF(avatar.Right + 6f, r.Y, r.Right - avatar.Right - 10f, r.Height));
        }

        _regions.Add(new Region
        {
            Rect = r, Tag = "account",
            Tip = new TipSpec(AccountCaption(), null, null),
            Click = ShowAccountMenu,
        });
    }

    // ---- title menus ----

    private RectangleF? MenuRectCss(int index) =>
        _regions.FirstOrDefault(q => q.Tag == "menu:" + index)?.Rect;

    private void OpenTitleMenu(int index, RectangleF? cssRect = null)
    {
        var menus = _host.TitleMenus();
        if (menus.Length == 0) return;
        index = ((index % menus.Length) + menus.Length) % menus.Length;
        if (_menuPopup != null && _menuIndex == index)
        {
            MenuPopup.CloseAllMenus();
            return;
        }
        var r = cssRect ?? MenuRectCss(index);
        if (r == null) return;
        // A press on the anchor that closed the open menu only closes it (the
        // popup deactivates before the click arrives on the title bar).
        if (_menuPopup == null && _menuClosedIndex == index && Environment.TickCount64 - _menuClosedTick < 350)
        {
            _menuClosedIndex = -1;
            return;
        }
        var s = ChromeStyle.Scale(this);
        var anchor = RectangleToScreen(new Rectangle(
            (int)Math.Round(r.Value.X * s), (int)Math.Round(r.Value.Bottom * s), 0, 0));
        Tooltips.Hide();
        var popup = MenuPopup.ShowMenu(_host.HostForm, menus[index].Items(), anchor, theme: AppTheme.Ui(),
            onNavigate: dir => OpenTitleMenu(index + dir, MenuRectCss(index + dir)));
        if (popup == null) return;
        _menuPopup = popup;
        _menuIndex = index;
        _menuClosedIndex = -1;
        popup.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_menuPopup, popup))
            {
                _menuClosedIndex = _menuIndex;
                _menuClosedTick = Environment.TickCount64;
                _menuPopup = null;
                _menuIndex = -1;
            }
            _menuHoverTimer?.Stop();
            Invalidate();
        };
        EnsureMenuHoverTimer();
        _menuHoverTimer?.Start();
        Invalidate();
    }

    private void EnsureMenuHoverTimer()
    {
        if (_menuHoverTimer != null) return;
        _menuHoverTimer = new System.Windows.Forms.Timer { Interval = 60 };
        _menuHoverTimer.Tick += (_, _) => OnMenuHoverTick();
    }

    private void OnMenuHoverTick()
    {
        if (_menuPopup == null || _menuPopup.IsDisposed)
        {
            _menuHoverTimer?.Stop();
            _menuPopup = null;
            _menuIndex = -1;
            Invalidate();
            return;
        }
        var s = ChromeStyle.Scale(this);
        var p = PointToClient(Cursor.Position);
        var tag = Hit(new PointF(p.X / s, p.Y / s));
        if (tag != null && tag.StartsWith("menu:", StringComparison.Ordinal) &&
            int.TryParse(tag[5..], out var idx) && idx != _menuIndex)
            OpenTitleMenu(idx);
    }

    private void ShowMobileMenu(RectangleF cssRect)
    {
        var menus = _host.TitleMenus();
        var items = menus.Select(m => new MenuItem { Label = m.Label, Submenu = m.Items() }).ToList();
        var s = ChromeStyle.Scale(this);
        var anchor = RectangleToScreen(new Rectangle(
            (int)Math.Round(cssRect.X * s), (int)Math.Round(cssRect.Bottom * s), 0, 0));
        Tooltips.Hide();
        MenuPopup.ShowMenu(_host.HostForm, items, anchor, theme: AppTheme.Ui());
    }
}
