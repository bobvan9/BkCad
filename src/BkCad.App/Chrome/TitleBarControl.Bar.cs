// Unified title bar paint: brand + workspace name, menubar, quick access,
// document title and state, command search with its results popup, the
// PDF | 2D | 3D | PIC switch and the narrow-window menu button. Ported from
// app/shell.ts (buildShell) and app/app.ts (bindShell command search and
// syncChrome) — AGPL-3.0-only. The other workspaces feed their menus and
// quick access items through ITitleHost.

using BkCad.App.ThreeD;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed partial class TitleBarControl
{
    private const float TbPadX = 8f;
    private const float TbGap = 6f;

    private TextBox? _searchBox;
    private ThreeDSearchPopup? _searchPopup;
    private List<ThreeDCommand> _searchItems = new();
    private int _searchActive;
    private System.Windows.Forms.Timer? _searchBlurTimer;
    private System.Windows.Forms.Timer? _menuHoverTimer;
    private MenuPopup? _menuPopup;
    private int _menuIndex = -1;
    private int _menuClosedIndex = -1;
    private long _menuClosedTick;

    internal ThreeDWorkspace ThreeD => _host.ThreeD;

    private bool ShowingThreeD => _host.ThreeDMode && _host.ThreeD.Ready;

    internal bool SearchFocused => _searchBox != null && _searchBox.Focused;

    private string ModeName() => _host.PdfMode ? "PDF" : _host.PaintMode ? "PIC" : _host.MailMode ? "MAIL" : _host.ErpMode ? "ERP" : _host.RemoteMode ? "REMOTE" : _host.ThreeDMode ? "3D" : "2D";

    /// <summary>Keeps the 3D command search box and menus in step with the workspace.</summary>
    internal void RefreshThreeD()
    {
        var on = _host.ThreeDMode && _host.ThreeD.Ready;
        if (!on)
        {
            _menuHoverTimer?.Stop();
            if (_menuPopup != null) MenuPopup.CloseAllMenus();
            _searchPopup?.HidePopup();
            if (_searchBox != null)
            {
                _searchBox.Visible = false;
                if (_searchBox.Text.Length > 0) _searchBox.Text = "";
            }
            Invalidate();
            return;
        }
        EnsureSearchControls();
        PlaceSearchBox();
        Invalidate();
    }

    private void EnsureSearchControls()
    {
        if (_searchBox != null) return;
        _searchBlurTimer = new System.Windows.Forms.Timer { Interval = 120 };
        _searchBlurTimer.Tick += (_, _) =>
        {
            _searchBlurTimer!.Stop();
            HideSearchResults();
        };
        _menuHoverTimer = new System.Windows.Forms.Timer { Interval = 60 };
        _menuHoverTimer.Tick += (_, _) => OnMenuHoverTick();
        _searchBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = false,
            Font = ChromeStyle.Ui(12),
            Visible = false,
            TabStop = true,
        };
        _searchBox.TextChanged += (_, _) => OnSearchChanged();
        _searchBox.KeyDown += (_, e) => OnSearchKeyDown(e);
        _searchBox.Enter += (_, _) => Invalidate();
        _searchBox.Leave += (_, _) =>
        {
            _searchBlurTimer?.Stop();
            _searchBlurTimer?.Start();
            Invalidate();
        };
        Controls.Add(_searchBox);
    }

    private static float SearchWidth(float w) => w > 1180 ? 190f : 130f;

    private static bool ShowSettingsButton(float w) => w > 1180;

    private static RectangleF SearchInputRect(float w)
    {
        var sw = SearchWidth(w);
        var right = w - 8f;
        right -= ModeSwitchWidth();   // ERP | PDF | PIC | 2D | 3D | MAIL | REMOTE switch at the far right
        right -= 6f;                  // gap before the theme/settings buttons
        if (ShowSettingsButton(w)) right -= 30f + 2f; // settings
        right -= 30f;                 // theme
        right -= 6f;                  // gap before the search box
        return new RectangleF(right - sw, 6, sw, 28);
    }

    private static float SearchBadgeReserve() =>
        ChromeStyle.Measure(null, "Ctrl K", ChromeStyle.Ui(11, mono: true)).Width + 12 + 6;

    private void PlaceSearchBox()
    {
        if (_searchBox == null) return;
        var on = _host.ThreeDMode && _host.ThreeD.Ready;
        var s = ChromeStyle.Scale(this);
        var w = Width / s;
        _searchBox.Visible = on && w > 0;
        if (!_searchBox.Visible) return;
        var box = SearchInputRect(w);
        var bh = 22f;
        _searchBox.SetBounds(
            (int)Math.Round((box.X + 28) * s),
            (int)Math.Round((box.Y + (box.Height - bh) / 2) * s),
            (int)Math.Round(Math.Max(10, box.Width - 28 - SearchBadgeReserve()) * s),
            (int)Math.Round(bh * s));
        _searchBox.BackColor = ThreeDTheme.Color("--panel");
        _searchBox.ForeColor = ThreeDTheme.Color("--text");
        var ph = Loc.T(w > 1180 ? "Search commands" : "Search");
        if (_searchBox.PlaceholderText != ph) _searchBox.PlaceholderText = ph;
    }

    /// <summary>Moves keyboard focus to the command search box (Ctrl+K in the 3D workspace).</summary>
    internal void FocusThreeDSearch()
    {
        if (!_host.ThreeDMode || !_host.ThreeD.Ready) return;
        EnsureSearchControls();
        PlaceSearchBox();
        FocusSearch();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_searchBox != null) PlaceSearchBox();
    }

    // ---- paint ----

    private void PaintBar(UiGraphics g, float w)
    {
        _regions.Clear();
        var kind = ActiveModule();
        var uiTheme = ThemeManager.Active;
        var dark = uiTheme.IsDark;
        var fg = ThreeDTheme.Color("--text");
        var fg2 = ThreeDTheme.Color("--text-2");
        var fg3 = ThreeDTheme.Color("--text-3");
        var hover = ModuleTheme.Mix(ThreeDTheme.Color("--hover"), ModuleTheme.Soft(kind, dark), 0.28f);
        var accent = ThreeDTheme.Color("--accent");
        var accentWeak = ThreeDTheme.Color("--accent-weak");
        var accentBorder = ThreeDTheme.Color("--accent-border");
        var border = ModuleTheme.Mix(ThreeDTheme.Color("--border"), ModuleTheme.Soft(kind, dark), 0.30f);
        var chrome = ModuleTheme.Surface(ThreeDTheme.Color("--chrome"), kind, dark, chrome: true);
        var showingThreeD = ShowingThreeD;

        using (var bg = new SolidBrush(chrome)) g.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(border)) g.DrawLine(pen, 0, H - 0.5f, w, H - 0.5f);

        var x = TbPadX;

        // Mobile menu button (shown while the menubar is hidden, ≤1023px).
        if (w <= 1023)
        {
            var mr = new RectangleF(x, 6, 28, 28);
            if (_hot == "mobile") ChromeStyle.Fill(g, mr, 3, hover);
            ChromeStyle.Icon(g, ThreeDWorkspace.ThreeDIcon("menu"), new RectangleF(mr.X + 4, mr.Y + 4, 20, 20),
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
                Rect = r, Tag = "qc:" + q.Id, Tip = enabled ? tip : null,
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
        var searchRect = SearchInputRect(w);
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
            _regions.Add(new Region
            {
                Rect = titleRect, Tag = "doctitle",
                Tip = showingThreeD ? new TipSpec(Loc.F("Rename {0}", docName)) : null,
                Click = showingThreeD ? () => ThreeD.Commands.Run("rename") : null,
            });
            if (showState)
                ChromeStyle.Text(g, state, stateFont, fg3, new RectangleF(titleRect.Right + 6, 0, stateW + 2, H));
        }

        // .tb-right: command search, theme, settings and the mode switch at the far right.
        var switchW = ModeSwitchWidth(g);
        if (switchW > 0) ModeSwitch(g, uiTheme, w - 8f - switchW);
        var rp = w - 8f - switchW - 6f;
        if (ShowSettingsButton(w))
        {
            var settingsRect = new RectangleF(rp - 30, 5, 30, 30);
            if (_hot == "settings") ChromeStyle.Fill(g, settingsRect, 4, hover);
            ChromeStyle.Icon(g, "settings", new RectangleF(settingsRect.X + 6, 11, 18, 18), fg2);
            _regions.Add(new Region
            {
                Rect = settingsRect, Tag = "settings",
                Tip = new TipSpec(Loc.T("Options...")),
                Click = _host.ShowOptions,
            });
            rp -= 30f + 2f;
        }
        var themeIcon = _host.ThemePreference switch
        {
            ThemeMode.Light => "sun",
            ThemeMode.Dark => "moon",
            _ => "contrast",
        };
        var themeRect = new RectangleF(rp - 30, 5, 30, 30);
        if (_hot == "theme") ChromeStyle.Fill(g, themeRect, 4, hover);
        ChromeStyle.Icon(g, themeIcon, new RectangleF(themeRect.X + 6, 11, 18, 18), fg2);
        _regions.Add(new Region
        {
            Rect = themeRect, Tag = "theme",
            Tip = new TipSpec(Loc.F("Theme: {0}", Loc.T(_host.ThemePreference.ToString()))),
            Click = ShowThemeMenu,
        });

        // Command search box: the 3D workspace types into a TextBox child that
        // sits on top of the box; the other workspaces open the command palette.
        var searchFocused = showingThreeD && _searchBox?.Focused == true;
        ChromeStyle.Box(g, searchRect, 5, ThreeDTheme.Color("--panel"),
            searchFocused ? ThreeDTheme.Color("--focus") : border, searchFocused ? 2f : 1f);
        ChromeStyle.Icon(g, ThreeDWorkspace.ThreeDIcon("search"),
            new RectangleF(searchRect.X + 8, searchRect.Y + 7, 14, 14), fg3);
        var kbd = "Ctrl K";
        var kw = ChromeStyle.Measure(g, kbd, ChromeStyle.Ui(11, mono: true)).Width + 12;
        var kr = new RectangleF(searchRect.Right - 6 - kw, searchRect.Y + 5, kw, 18);
        if (!showingThreeD)
            ChromeStyle.Text(g, w > 1180 ? "Search commands" : "Search", ChromeStyle.Ui(12), fg3,
                new RectangleF(searchRect.X + 28, searchRect.Y, Math.Max(10f, kr.X - 4 - searchRect.X - 28),
                    searchRect.Height));
        ChromeStyle.Box(g, kr, 4, ThreeDTheme.Color("--panel-2"), border);
        ChromeStyle.Text(g, kbd, ChromeStyle.Ui(11, mono: true), fg3, kr, StringAlignment.Center);
        _regions.Add(new Region
        {
            Rect = searchRect, Tag = "search", Tip = new TipSpec("Search commands", null, "Ctrl+K"),
            Click = showingThreeD ? FocusSearch : () => _host.OpenSearch(),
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
        var popup = MenuPopup.ShowMenu(_host.HostForm, menus[index].Items(), anchor, theme: ThreeDTheme.Ui(),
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
        _menuHoverTimer?.Start();
        Invalidate();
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
        MenuPopup.ShowMenu(_host.HostForm, items, anchor, theme: ThreeDTheme.Ui());
    }

    // ---- command search ----

    private void FocusSearch()
    {
        if (_searchBox == null) return;
        _searchBox.Focus();
        _searchBox.SelectAll();
    }

    private void OnSearchChanged()
    {
        var cmds = ThreeD.Commands;
        _searchItems = cmds.Search(_searchBox?.Text ?? "");
        _searchActive = 0;
        if (_searchItems.Count == 0)
        {
            HideSearchResults();
            return;
        }
        ShowSearchResults();
    }

    private void ShowSearchResults()
    {
        if (_searchBox == null || _searchItems.Count == 0) return;
        _searchPopup ??= new ThreeDSearchPopup();
        var cmds = ThreeD.Commands;
        var s = ChromeStyle.Scale(this);
        var box = SearchInputRect(Width / s);
        var inputScreen = RectangleToScreen(new Rectangle(
            (int)Math.Round(box.X * s), (int)Math.Round(box.Y * s),
            (int)Math.Round(box.Width * s), (int)Math.Round(box.Height * s)));
        _searchPopup.SetItems(_host.HostForm, _searchItems, id => cmds.IsEnabled(id), _searchActive, RunSearchResult,
            inputScreen, s);
    }

    private void HideSearchResults() => _searchPopup?.HidePopup();

    private void OnSearchKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
        {
            e.Handled = e.SuppressKeyPress = true;
            if (_searchItems.Count == 0) return;
            if (_searchPopup == null || !_searchPopup.Visible)
            {
                _searchActive = 0;
                ShowSearchResults();
                return;
            }
            var n = Math.Max(1, _searchItems.Count);
            _searchActive = (_searchActive + (e.KeyCode == Keys.Down ? 1 : -1) + n) % n;
            _searchPopup.UpdateActive(_searchActive);
        }
        else if (e.KeyCode == Keys.Enter)
        {
            e.Handled = e.SuppressKeyPress = true;
            var list = ThreeD.Commands.Search(_searchBox?.Text ?? "");
            if (_searchActive >= 0 && _searchActive < list.Count) RunSearchResult(_searchActive);
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.Handled = e.SuppressKeyPress = true;
            if (_searchBox != null) _searchBox.Text = "";
            HideSearchResults();
            LeaveSearch();
        }
    }

    private void RunSearchResult(int index)
    {
        var cmds = ThreeD.Commands;
        var list = cmds.Search(_searchBox?.Text ?? "");
        if (index < 0 || index >= list.Count || index >= _searchItems.Count) return;
        var id = list[index].Id;
        if (!cmds.IsEnabled(id))
        {
            // A disabled result keeps the list open and the status bar says why nothing ran.
            ThreeD.SetStatus(Loc.F("{0} is not available right now.", Loc.T(cmds.Label(id))), true);
            return;
        }
        if (_searchBox != null) _searchBox.Text = "";
        HideSearchResults();
        LeaveSearch();
        cmds.Run(id);
    }

    private void LeaveSearch() => ThreeD.ReturnFocusFromSearch();
}
