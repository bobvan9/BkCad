// Parametric title bar: ported from app/shell.ts (buildShell) and app/app.ts
// (bindShell command search and syncChrome) — AGPL-3.0-only. TitleBarControl
// paints this in place of the CAD title bar while the parametric workspace is
// active: brand, menubar, quick access, document title and state, command
// search with its results popup, assistant, share, GitHub, Apps, account and
// the narrow-window menu button.

using System.Drawing.Drawing2D;
using BkCad.App.Parametric;

namespace BkCad.App.Chrome;

internal sealed partial class TitleBarControl
{
    private const float TbPadX = 8f;
    private const float TbGap = 6f;

    private TextBox? _searchBox;
    private ParaSearchPopup? _searchPopup;
    private List<ParaCommand> _searchItems = new();
    private int _searchActive;
    private System.Windows.Forms.Timer? _searchBlurTimer;
    private System.Windows.Forms.Timer? _menuHoverTimer;
    private MenuPopup? _menuPopup;
    private int _menuIndex = -1;
    private int _menuClosedIndex = -1;
    private long _menuClosedTick;

    internal ParametricWorkspace Parametric => _host.Parametric;

    internal bool SearchFocused => _searchBox != null && _searchBox.Focused;

    /// <summary>Keeps the parametric title bar parts (search box, menus) in step with the workspace.</summary>
    internal void RefreshParametric()
    {
        var on = _host.ParametricMode && _host.Parametric.Ready;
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

    private static RectangleF SearchInputRect(float w)
    {
        var sw = SearchWidth(w);
        var right = w - 8f;
        right -= 30f;                 // account
        right -= 4f + 28f;            // apps
        if (w > 1180) right -= 4f + 28f; // github
        right -= 4f + 28f;            // share
        right -= 4f + 28f;            // assistant
        right -= 4f;
        return new RectangleF(right - sw, 6, sw, 28);
    }

    private void PlaceSearchBox()
    {
        if (_searchBox == null) return;
        var on = _host.ParametricMode && _host.Parametric.Ready;
        var s = ChromeStyle.Scale(this);
        var w = Width / s;
        _searchBox.Visible = on && w > 0;
        if (!_searchBox.Visible) return;
        var box = SearchInputRect(w);
        var bh = 22f;
        _searchBox.SetBounds(
            (int)Math.Round((box.X + 28) * s),
            (int)Math.Round((box.Y + (box.Height - bh) / 2) * s),
            (int)Math.Round(Math.Max(10, box.Width - 28 - 8) * s),
            (int)Math.Round(bh * s));
        _searchBox.BackColor = ParametricTheme.Color("--panel");
        _searchBox.ForeColor = ParametricTheme.Color("--text");
        var ph = w > 1180 ? "Search commands" : "Search";
        if (_searchBox.PlaceholderText != ph) _searchBox.PlaceholderText = ph;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_searchBox != null) PlaceSearchBox();
    }

    // ---- paint ----

    private void PaintParametric(Graphics g, float w)
    {
        _regions.Clear();
        var fg = ParametricTheme.Color("--text");
        var fg2 = ParametricTheme.Color("--text-2");
        var fg3 = ParametricTheme.Color("--text-3");
        var hover = ParametricTheme.Color("--hover");
        var accent = ParametricTheme.Color("--accent");
        var accentWeak = ParametricTheme.Color("--accent-weak");
        var accentBorder = ParametricTheme.Color("--accent-border");
        var border = ParametricTheme.Color("--border");
        var chrome = ParametricTheme.Color("--chrome");
        var cmds = Parametric.Commands;

        using (var bg = new SolidBrush(chrome)) g.FillRectangle(bg, 0, 0, w, H);
        using (var pen = new Pen(border)) g.DrawLine(pen, 0, H - 0.5f, w, H - 0.5f);

        var x = TbPadX;

        // Mobile menu button (shown while the menubar is hidden, ≤1023px).
        if (w <= 1023)
        {
            var mr = new RectangleF(x, 6, 28, 28);
            if (_hot == "mobile") ChromeStyle.Fill(g, mr, 3, hover);
            ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon("menu"), new RectangleF(mr.X + 4, mr.Y + 4, 20, 20),
                _hot == "mobile" ? fg : fg2);
            var mrect = mr;
            _regions.Add(new Region
            {
                Rect = mr, Tag = "mobile", Tip = new TipSpec("Menu"), Click = () => ShowMobileMenu(mrect),
            });
            x = mr.Right + TbGap;
        }

        // CAD | Parametric switch (BkCad shell addition, drawn as in the CAD bar).
        x = ModeSwitch(g, ThemeManager.Active, x);
        x += TbGap;

        // .tb-brand: icon and name (the name hides at ≤1240px).
        ChromeStyle.Fill(g, new RectangleF(x, 9, 22, 22), 5, accent);
        ChromeStyle.Icon(g, "logo", new RectangleF(x + 3, 12, 16, 16), Color.White);
        x += 22f;
        if (w > 1240)
        {
            x += 7f;
            var nameFont = ChromeStyle.Ui(14, bold: true);
            var nameW = ChromeStyle.Measure(g, "Parametric", nameFont).Width;
            ChromeStyle.Text(g, "Parametric", nameFont, fg, new RectangleF(x, 0, nameW + 2, H));
            x += nameW;
        }
        x += 4f;

        // .menubar (hidden at ≤1023px).
        if (w > 1023)
        {
            x += TbGap;
            var menus = Parametric.TitleMenus();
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
        float QuickButton(float bx, string id)
        {
            var c = cmds.Get(id);
            if (c == null) return bx;
            var r = new RectangleF(bx, 6, 28, 28);
            var enabled = cmds.IsEnabled(id);
            var pressed = enabled && c.Checked != null && cmds.IsChecked(id);
            var hot = _hot == "qc:" + id && enabled;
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
            ChromeStyle.Icon(g, c.Icon ?? ParametricWorkspace.ParaIcon("settings"), new RectangleF(bx + 5, 11, 18, 18), col);
            var cid = id;
            var tip = new TipSpec(c.Label, c.Description,
                c.Shortcut == null ? null : ParaCommandRegistry.FormatShortcut(c.Shortcut));
            _regions.Add(new Region
            {
                Rect = r, Tag = "qc:" + cid, Tip = enabled ? tip : null,
                Click = () => { if (cmds.IsEnabled(cid)) cmds.Run(cid); },
            });
            return bx + 28f + 1f;
        }
        float QuickSep(float bx)
        {
            using var pen = new Pen(border);
            g.DrawLine(pen, bx + 4.5f, 10, bx + 4.5f, 30);
            return bx + 4f + 1f + 4f + 1f;
        }
        x = QuickButton(x, "new");
        x = QuickButton(x, "open");
        x = QuickButton(x, "save");
        x = QuickSep(x);
        x = QuickButton(x, "undo");
        x = QuickButton(x, "redo");
        x = QuickSep(x);
        x = QuickButton(x, "rebuild");
        if (w > 1180) x = QuickButton(x, "options");
        x -= 1f; // the trailing .quick gap

        // .tb-center: document title and state, centered between the quick
        // access tools and the right-hand controls.
        var searchRect = SearchInputRect(w);
        var centerLeft = x + TbGap;
        var centerRight = searchRect.X - TbGap;
        if (centerRight > centerLeft)
        {
            var docName = Parametric.DocName;
            var state = Parametric.Dirty ? "Edited" : Parametric.HasLocation ? "Saved" : "";
            var titleFont = ChromeStyle.Ui(13);
            var nameW = ChromeStyle.Measure(g, docName, titleFont).Width;
            var titleW = nameW + 18f;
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
            if (_hot == "doctitle") ChromeStyle.Stroke(g, titleRect, 3, border);
            ChromeStyle.Text(g, docName, titleFont, fg,
                new RectangleF(titleRect.X + 8, titleRect.Y, titleRect.Width - 16, titleRect.Height), StringAlignment.Center);
            _regions.Add(new Region
            {
                Rect = titleRect, Tag = "doctitle", Tip = new TipSpec("Rename " + docName),
                Click = () => Parametric.Commands.Run("rename"),
            });
            if (showState)
                ChromeStyle.Text(g, state, stateFont, fg3, new RectangleF(titleRect.Right + 6, 0, stateW + 2, H));
        }

        // .tb-right, laid out from the right edge: account, apps, github,
        // share, assistant, search.
        var rp = w - 8f;
        rp -= 30f;
        var accountRect = new RectangleF(rp, 5, 30, 30);
        rp -= 4f;
        rp -= 28f;
        var appsRect = new RectangleF(rp, 6, 28, 28);
        rp -= 4f;
        RectangleF? githubRect = null;
        if (w > 1180)
        {
            rp -= 28f;
            githubRect = new RectangleF(rp, 6, 28, 28);
            rp -= 4f;
        }
        rp -= 28f;
        var shareRect = new RectangleF(rp, 6, 28, 28);
        rp -= 4f;
        rp -= 28f;
        var assistantRect = new RectangleF(rp, 6, 28, 28);

        // Command search input (the TextBox child sits on top of the box).
        var searchFocused = _searchBox?.Focused == true;
        ChromeStyle.Box(g, searchRect, 5, ParametricTheme.Color("--panel"),
            searchFocused ? ParametricTheme.Color("--focus") : border, searchFocused ? 2f : 1f);
        ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon("search"),
            new RectangleF(searchRect.X + 8, searchRect.Y + 7, 14, 14), fg3);
        _regions.Add(new Region { Rect = searchRect, Tag = "search", Click = FocusSearch });

        void CommandIcon(RectangleF r, string tag, string id)
        {
            var c = cmds.Get(id);
            if (c == null) return;
            var enabled = cmds.IsEnabled(id);
            var hot = _hot == tag && enabled;
            if (hot) ChromeStyle.Fill(g, r, 3, hover);
            var col = hot ? fg : fg2;
            if (!enabled) col = ChromeStyle.Mixed(fg2, chrome, 0.62f);
            ChromeStyle.Icon(g, c.Icon ?? ParametricWorkspace.ParaIcon("settings"),
                new RectangleF(r.X + (r.Width - 18) / 2, r.Y + (r.Height - 18) / 2, 18, 18), col);
            var cid = id;
            var tip = new TipSpec(c.Label, c.Description,
                c.Shortcut == null ? null : ParaCommandRegistry.FormatShortcut(c.Shortcut));
            _regions.Add(new Region
            {
                Rect = r, Tag = tag, Tip = enabled ? tip : null,
                Click = () => { if (cmds.IsEnabled(cid)) cmds.Run(cid); },
            });
        }
        CommandIcon(assistantRect, "qc:assistant", "assistant");
        CommandIcon(shareRect, "qc:share", "share");

        if (githubRect is { } gr)
        {
            var hot = _hot == "github";
            if (hot) ChromeStyle.Fill(g, gr, 3, hover);
            ChromeStyle.Icon(g, "github", new RectangleF(gr.X + 5, gr.Y + 5, 18, 18), hot ? fg : fg2);
            _regions.Add(new Region
            {
                Rect = gr, Tag = "github", Tip = new TipSpec("Source code on GitHub"),
                Click = () => Parametric.Commands.Run("github"),
            });
        }

        {
            var hot = _hot == "apps";
            if (hot) ChromeStyle.Fill(g, appsRect, 3, hover);
            ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon("apps"),
                new RectangleF(appsRect.X + 5, appsRect.Y + 5, 18, 18), hot ? fg : fg2);
            _regions.Add(new Region
            {
                Rect = appsRect, Tag = "apps", Tip = new TipSpec("Apps"),
                Click = () => Parametric.ShowInfoToast("The Apps launcher is only available in the browser edition."),
            });
        }

        {
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(accountRect);
                using var br = new SolidBrush(ParametricTheme.Color("--panel-2"));
                g.FillPath(br, path);
            }
            ChromeStyle.Stroke(g, accountRect, 15, border);
            ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon("users"),
                new RectangleF(accountRect.X + 7, accountRect.Y + 7, 16, 16), fg2);
            _regions.Add(new Region
            {
                Rect = accountRect, Tag = "account", Tip = new TipSpec("Account"),
                Click = () => Parametric.ShowInfoToast("Sign-in is only available in the browser edition."),
            });
        }
    }

    // ---- title menus ----

    private RectangleF? MenuRectCss(int index) =>
        _regions.FirstOrDefault(q => q.Tag == "menu:" + index)?.Rect;

    private void OpenTitleMenu(int index, RectangleF? cssRect = null)
    {
        var menus = Parametric.TitleMenus();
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
        var popup = MenuPopup.ShowMenu(_host.HostForm, menus[index].Items(), anchor, theme: ParametricTheme.Ui(),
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
        var menus = Parametric.TitleMenus();
        var items = menus.Select(m => new MenuItem { Label = m.Label, Submenu = m.Items() }).ToList();
        var s = ChromeStyle.Scale(this);
        var anchor = RectangleToScreen(new Rectangle(
            (int)Math.Round(cssRect.X * s), (int)Math.Round(cssRect.Bottom * s), 0, 0));
        Tooltips.Hide();
        MenuPopup.ShowMenu(_host.HostForm, items, anchor, theme: ParametricTheme.Ui());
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
        var cmds = Parametric.Commands;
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
        _searchPopup ??= new ParaSearchPopup();
        var cmds = Parametric.Commands;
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
            var list = Parametric.Commands.Search(_searchBox?.Text ?? "");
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
        var cmds = Parametric.Commands;
        var list = cmds.Search(_searchBox?.Text ?? "");
        if (index < 0 || index >= list.Count || index >= _searchItems.Count) return;
        var id = list[index].Id;
        if (!cmds.IsEnabled(id))
        {
            // A disabled result keeps the list open and the status bar says why nothing ran.
            Parametric.SetStatus($"{cmds.Label(id)} is not available right now.", true);
            return;
        }
        if (_searchBox != null) _searchBox.Text = "";
        HideSearchResults();
        LeaveSearch();
        cmds.Run(id);
    }

    private void LeaveSearch() => Parametric.ReturnFocusFromSearch();
}
