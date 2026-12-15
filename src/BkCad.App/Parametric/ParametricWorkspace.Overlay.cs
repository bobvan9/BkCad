// Viewport overlay: the adaptive view toolbar at the top centre and the
// notification toasts at the bottom right (app.ts buildHud, ui/overlay.ts
// toast, app.css .hud / .toast).

using System.Diagnostics;
using BkCad.App.Chrome;

namespace BkCad.App.Parametric;

internal sealed partial class ParametricWorkspace
{
    private sealed class ParaToast
    {
        public string Kind = "info";
        public string? Title;
        public string Message = "";
        public List<(string Label, Action Run, bool Primary)> Actions = new();
        public int TimeoutMs;
        public long ExpiresAt;
        public bool Hovered;
    }

    private readonly List<ParaToast> _toasts = new();
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = 100 };
    private readonly List<(ParaToast Toast, RectangleF Rect, List<(RectangleF Rect, int Index)> Buttons)> _toastLayout = new();
    private (string CmdId, bool Caret)? _hudHot;
    private (string CmdId, bool Caret)? _hudDown;
    private (ParaToast Toast, int Index)? _toastHot;
    private (ParaToast Toast, int Index)? _toastDown;
    private PointF? _vpMouse;
    private RectangleF _hudRect;
    private float _hudLayoutW = -1;
    private readonly List<(RectangleF Rect, bool Caret, string CmdId, string Tip)> _hudHits = new();
    private readonly List<RectangleF> _hudSeps = new();

    // ---- toasts ----

    private ParaToast AddToast(string kind, string? title, string message,
        List<(string Label, Action Run, bool Primary)>? actions = null, int? timeout = null)
    {
        var toast = new ParaToast
        {
            Kind = kind,
            Title = title,
            Message = message,
            Actions = actions ?? new(),
            TimeoutMs = timeout ?? (kind == "error" ? 9000 : actions != null && actions.Count > 0 ? 0 : 4500),
        };
        if (toast.TimeoutMs > 0) toast.ExpiresAt = Environment.TickCount64 + toast.TimeoutMs;
        _toasts.Add(toast);
        if (!_toastTimer.Enabled) _toastTimer.Start();
        _viewport?.Invalidate();
        return toast;
    }

    private void RemoveToast(ParaToast? toast)
    {
        if (toast == null || !_toasts.Remove(toast)) return;
        if (_toastHot?.Toast == toast) _toastHot = null;
        if (_toastDown?.Toast == toast) _toastDown = null;
        if (_toasts.Count == 0) _toastTimer.Stop();
        _viewport?.Invalidate();
    }

    private void TickToasts()
    {
        var now = Environment.TickCount64;
        var removed = _toasts.RemoveAll(t => !t.Hovered && t.TimeoutMs > 0 && t.ExpiresAt > 0 && t.ExpiresAt <= now) > 0;
        if (_toasts.Count == 0) _toastTimer.Stop();
        if (removed) _viewport?.Invalidate();
    }

    // ---- the view toolbar ----

    private void LayoutHud(float w)
    {
        if (_hudLayoutW == w) return;
        _hudLayoutW = w;
        _hudHits.Clear();
        _hudSeps.Clear();
        // b(zoomFit), b(previousView), b(sectionView), sep, split viewOrientation,
        // split displayStyle, split toggleVisibility, sep, b(perspective), b(normalTo).
        (bool Sep, string Cmd, bool Split, string Tip)[] items =
        {
            (false, "zoomFit", false, ""),
            (false, "previousView", false, ""),
            (false, "sectionView", false, ""),
            (true, "", false, ""),
            (false, "viewOrientation", true, "Standard views"),
            (false, "displayStyle", true, "Display style options"),
            (false, "toggleVisibility", true, "Hide or show items"),
            (true, "", false, ""),
            (false, "perspective", false, ""),
            (false, "normalTo", false, ""),
        };
        // .hud: padding 2, gap 1, 1px border, buttons 30x28, caret 14x28, sep 1 wide with 2px margins.
        float innerW = 0;
        foreach (var it in items) innerW += it.Sep ? 5 : it.Split ? 44 : 30;
        innerW += (items.Length - 1) * 1;
        var totalW = innerW + 6;
        _hudRect = new RectangleF((w - totalW) / 2, 8, totalW, 34);
        var cx = _hudRect.X + 3;
        var cy = _hudRect.Y + 3;
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0) cx += 1;
            var it = items[i];
            if (it.Sep)
            {
                cx += 2;
                _hudSeps.Add(new RectangleF(cx, cy + 5, 1, 18));
                cx += 3;
            }
            else if (it.Split)
            {
                _hudHits.Add((new RectangleF(cx, cy, 30, 28), false, it.Cmd, ""));
                _hudHits.Add((new RectangleF(cx + 30, cy, 14, 28), true, it.Cmd, it.Tip));
                cx += 44;
            }
            else
            {
                _hudHits.Add((new RectangleF(cx, cy, 30, 28), false, it.Cmd, ""));
                cx += 30;
            }
        }
    }

    private void PaintViewportOverlay(Graphics g, float w, float h)
    {
        LayoutHud(w);
        PaintHud(g);
        PaintConfirmCorner(g, w);
        PaintToasts(g, w, h);
    }

    private void PaintHud(Graphics g)
    {
        var r = _hudRect;
        ChromeStyle.Fill(g, r, 5, ParametricTheme.Color("--panel", 224));
        ChromeStyle.Stroke(g, r, 5, ParametricTheme.Color("--border"));
        using (var sep = new SolidBrush(ParametricTheme.Color("--border")))
            foreach (var s in _hudSeps) g.FillRectangle(sep, s);
        foreach (var hit in _hudHits)
        {
            var c = _commands.Get(hit.CmdId);
            if (c == null) continue;
            var enabled = hit.Caret || _commands.IsEnabled(hit.CmdId);
            var hover = _hudHot is { } hh && hh.CmdId == hit.CmdId && hh.Caret == hit.Caret;
            var down = _hudDown is { } hd && hd.CmdId == hit.CmdId && hd.Caret == hit.Caret;
            if (down) ChromeStyle.Fill(g, hit.Rect, 3, ParametricTheme.Color("--active"));
            else if (hover && enabled) ChromeStyle.Fill(g, hit.Rect, 3, ParametricTheme.Color("--hover"));
            Color fg;
            if (!enabled) fg = ChromeStyle.Mixed(ParametricTheme.Color("--text-2"), ParametricTheme.Color("--panel"), 0.62f);
            else if (hover) fg = ParametricTheme.Color("--text");
            else fg = ParametricTheme.Color("--text-2");
            if (hit.Caret)
                ChromeStyle.Icon(g, ParaIcon("chevronDown"), new RectangleF(hit.Rect.X + 1, hit.Rect.Y + 8, 12, 12), fg);
            else
                ChromeStyle.Icon(g, c.Icon ?? ParaIcon("settings"), new RectangleF(hit.Rect.X + 6, hit.Rect.Y + 5, 18, 18), fg);
        }
    }

    private void PaintToasts(Graphics g, float w, float h)
    {
        _toastLayout.Clear();
        if (_toasts.Count == 0) return;
        var toastW = Math.Min(360f, w - 24);
        var right = w - 12;
        var bottom = h - 12;
        var bodyW = toastW - 92;
        for (var i = _toasts.Count - 1; i >= 0; i--)
        {
            var toast = _toasts[i];
            var kindColor = ParametricTheme.Color(toast.Kind switch
            {
                "success" => "--success",
                "warning" => "--warning",
                "error" => "--danger",
                _ => "--accent",
            });
            var titleH = toast.Title != null
                ? (float)Math.Ceiling(WrapHeight(g, toast.Title, ChromeStyle.Ui(13, bold: true), bodyW)) + 2
                : 0f;
            var msgH = (float)Math.Ceiling(WrapHeight(g, toast.Message, ChromeStyle.Ui(12), bodyW));
            var actionsH = toast.Actions.Count > 0 ? 8 + 26 : 0;
            var th = 2 + 20 + Math.Max(28, titleH + msgH + actionsH);
            var rect = new RectangleF(right - toastW, bottom - th, toastW, th);
            ChromeStyle.Box(g, rect, 5, ParametricTheme.Color("--panel"), ParametricTheme.Color("--border-strong"));
            ChromeStyle.Fill(g, new RectangleF(rect.X + 1, rect.Y + 1, 3, th - 2), 1.5f, kindColor);
            var icon = toast.Kind switch
            {
                "success" => "check",
                "warning" => "warning",
                "error" => "error",
                _ => "info",
            };
            ChromeStyle.Icon(g, ParaIcon(icon), new RectangleF(rect.X + 15, rect.Y + 11, 18, 18), kindColor);

            var textX = rect.X + 43;
            var cy = rect.Y + 11;
            if (toast.Title != null)
            {
                ChromeStyle.Text(g, toast.Title, ChromeStyle.Ui(13, bold: true), ParametricTheme.Color("--text"),
                    new RectangleF(textX, cy, bodyW, titleH - 2), StringAlignment.Near, wrap: true, ellipsis: false);
                cy += titleH;
            }
            ChromeStyle.Text(g, toast.Message, ChromeStyle.Ui(12), ParametricTheme.Color("--text-2"),
                new RectangleF(textX, cy, bodyW, msgH + 2), StringAlignment.Near, wrap: true, ellipsis: false);
            cy += msgH;

            var buttons = new List<(RectangleF Rect, int Index)>();
            if (toast.Actions.Count > 0)
            {
                cy += 8;
                var bx = textX;
                for (var k = 0; k < toast.Actions.Count; k++)
                {
                    var a = toast.Actions[k];
                    var bw = (float)Math.Ceiling(ChromeStyle.Measure(g, a.Label, ChromeStyle.Ui(12)).Width) + 20;
                    var br = new RectangleF(bx, cy, bw, 26);
                    var hover = _toastHot is { } h0 && ReferenceEquals(h0.Toast, toast) && h0.Index == k;
                    if (a.Primary)
                    {
                        var fill = ParametricTheme.Color(hover ? "--accent-hover" : "--accent");
                        ChromeStyle.Box(g, br, 5, fill, fill);
                        ChromeStyle.Text(g, a.Label, ChromeStyle.Ui(12), ParametricTheme.Color("--accent-text"), br, StringAlignment.Center);
                    }
                    else
                    {
                        ChromeStyle.Box(g, br, 5, ParametricTheme.Color(hover ? "--hover" : "--panel"), ParametricTheme.Color("--border-strong"));
                        ChromeStyle.Text(g, a.Label, ChromeStyle.Ui(12), ParametricTheme.Color("--text"), br, StringAlignment.Center);
                    }
                    buttons.Add((br, k));
                    bx += bw + 6;
                }
            }

            var cr = new RectangleF(rect.Right - 1 - 10 - 28, rect.Y + 11, 28, 28);
            var closeHover = _toastHot is { } hc && ReferenceEquals(hc.Toast, toast) && hc.Index == -1;
            if (closeHover) ChromeStyle.Fill(g, cr, 3, ParametricTheme.Color("--hover"));
            ChromeStyle.Icon(g, ParaIcon("close"), new RectangleF(cr.X + 6, cr.Y + 6, 16, 16),
                ParametricTheme.Color(closeHover ? "--text" : "--text-2"));
            buttons.Add((cr, -1));

            _toastLayout.Add((toast, rect, buttons));
            bottom = rect.Y - 8;
        }
    }

    // ---- overlay pointer hit testing ----

    private (RectangleF Rect, bool Caret, string CmdId, string Tip)? HitHud(float x, float y, float w)
    {
        LayoutHud(w);
        foreach (var h in _hudHits)
            if (h.Rect.Contains(x, y)) return h;
        return null;
    }

    private (ParaToast Toast, int? Button)? HitToast(float x, float y)
    {
        var p = new PointF(x, y);
        for (var i = _toastLayout.Count - 1; i >= 0; i--)
        {
            var entry = _toastLayout[i];
            if (!entry.Rect.Contains(p)) continue;
            foreach (var (rect, index) in entry.Buttons)
                if (rect.Contains(p)) return (entry.Toast, index);
            return (entry.Toast, null);
        }
        return null;
    }

    private void UpdateToastHover(ParaToast? hot)
    {
        var changed = false;
        foreach (var t in _toasts)
        {
            var over = ReferenceEquals(t, hot);
            if (t.Hovered == over) continue;
            t.Hovered = over;
            changed = true;
            // Leaving a timed toast gives it a moment to be read before it goes.
            if (!over && t.TimeoutMs > 0) t.ExpiresAt = Environment.TickCount64 + 2500;
        }
        if (changed) _viewport?.Invalidate();
    }

    private bool OverlayMoveHandler(float x, float y)
    {
        _vpMouse = new PointF(x, y);
        var w = _viewport.ClientSize.Width / ChromeStyle.Scale(_viewport);
        var ch = HitConfirm(x, y);
        if (ch != 0)
        {
            var wasHot = _hudHot != null || _toastHot != null;
            _hudHot = null;
            _toastHot = null;
            UpdateToastHover(null);
            var chChanged = _confirmHot != ch;
            _confirmHot = ch;
            if (chChanged || wasHot) _viewport.Invalidate();
            Tooltips.Hover(_viewport, new TipSpec(ch == 1 ? "OK (Enter)" : "Cancel (Esc)"), Cursor.Position);
            _viewport.Cursor = Cursors.Hand;
            return true;
        }
        if (_confirmHot != 0)
        {
            _confirmHot = 0;
            _viewport.Invalidate();
        }
        var hit = HitHud(x, y, w);
        if (hit != null || _hudRect.Contains(x, y))
        {
            UpdateToastHover(null);
            var wasToastHot = _toastHot != null;
            _toastHot = null;
            var next = hit != null ? (hit.Value.CmdId, hit.Value.Caret) : ((string, bool)?)null;
            var changed = _hudHot != next;
            _hudHot = next;
            if (changed || wasToastHot) _viewport.Invalidate();
            if (hit != null)
            {
                var c = _commands.Get(hit.Value.CmdId);
                if (hit.Value.Caret)
                {
                    Tooltips.Hover(_viewport, new TipSpec(hit.Value.Tip), Cursor.Position);
                }
                else if (c != null)
                {
                    var keys = ParaCommandRegistry.FormatShortcut(c.Shortcut);
                    Tooltips.Hover(_viewport, new TipSpec(c.Label, c.Description, keys.Length > 0 ? keys : null), Cursor.Position);
                }
                _viewport.Cursor = Cursors.Hand;
            }
            else
            {
                Tooltips.Hide();
                _viewport.Cursor = Cursors.Default;
            }
            return true;
        }
        if (_hudHot != null)
        {
            _hudHot = null;
            _viewport.Invalidate();
        }
        Tooltips.Hide();
        var th = HitToast(x, y);
        if (th != null)
        {
            var toast = th.Value.Toast;
            var next = (toast, th.Value.Button ?? -2);
            var changed = _toastHot != next;
            _toastHot = next;
            UpdateToastHover(toast);
            if (changed) _viewport.Invalidate();
            _viewport.Cursor = th.Value.Button != null ? Cursors.Hand : Cursors.Default;
            return true;
        }
        UpdateToastHover(null);
        if (_toastHot != null)
        {
            _toastHot = null;
            _viewport.Invalidate();
        }
        _viewport.Cursor = Cursors.Default;
        return false;
    }

    private bool OverlayDownHandler(float x, float y)
    {
        var w = _viewport.ClientSize.Width / ChromeStyle.Scale(_viewport);
        var cd = HitConfirm(x, y);
        if (cd != 0)
        {
            _hudDown = null;
            _toastDown = null;
            _confirmDown = cd;
            _viewport.Invalidate();
            return true;
        }
        var hit = HitHud(x, y, w);
        if (hit != null || _hudRect.Contains(x, y))
        {
            if (hit == null) return true;
            var enabled = hit.Value.Caret || _commands.IsEnabled(hit.Value.CmdId);
            if (!enabled) return true;
            _hudDown = (hit.Value.CmdId, hit.Value.Caret);
            _viewport.Invalidate();
            return true;
        }
        var th = HitToast(x, y);
        if (th != null)
        {
            if (th.Value.Button != null)
            {
                _toastDown = (th.Value.Toast, th.Value.Button.Value);
                _viewport.Invalidate();
            }
            return true;
        }
        return false;
    }

    private void OverlayUpHandler(float x, float y)
    {
        var w = _viewport.ClientSize.Width / ChromeStyle.Scale(_viewport);
        if (_confirmDown != 0)
        {
            var cd = _confirmDown;
            _confirmDown = 0;
            if (HitConfirm(x, y) == cd) ClosePanel(cd == 1);
            _viewport.Invalidate();
            return;
        }
        if (_hudDown is { } down)
        {
            _hudDown = null;
            var hit = HitHud(x, y, w);
            if (hit != null && hit.Value.CmdId == down.CmdId && hit.Value.Caret == down.Caret)
            {
                if (hit.Value.Caret)
                {
                    // openMenu(items, r.left - 20, r.bottom + 4).
                    var s = ChromeStyle.Scale(_viewport);
                    var pt = _viewport.PointToScreen(new Point(
                        (int)Math.Round((hit.Value.Rect.Left - 20) * s),
                        (int)Math.Round((hit.Value.Rect.Bottom + 4) * s)));
                    var items = down.CmdId switch
                    {
                        "viewOrientation" => ViewMenuItems(),
                        "displayStyle" => DisplayMenuItems(),
                        "toggleVisibility" => VisibilityMenuItems(),
                        _ => null,
                    };
                    if (items != null) ShowContextMenu(items, pt);
                }
                else
                {
                    _commands.Run(down.CmdId);
                }
            }
            _viewport.Invalidate();
            return;
        }
        if (_toastDown is { } td)
        {
            _toastDown = null;
            var th = HitToast(x, y);
            if (th != null && ReferenceEquals(th.Value.Toast, td.Toast) && th.Value.Button == td.Index)
            {
                var toast = td.Toast;
                if (td.Index == -1)
                {
                    RemoveToast(toast);
                }
                else if (td.Index >= 0 && td.Index < toast.Actions.Count)
                {
                    var run = toast.Actions[td.Index].Run;
                    RemoveToast(toast);
                    run();
                }
            }
            _viewport.Invalidate();
        }
    }

    private void OverlayLeaveHandler()
    {
        _vpMouse = null;
        var changed = false;
        if (_confirmHot != 0)
        {
            _confirmHot = 0;
            changed = true;
        }
        if (_hudHot != null)
        {
            _hudHot = null;
            changed = true;
        }
        if (_toastHot != null)
        {
            _toastHot = null;
            changed = true;
        }
        UpdateToastHover(null);
        Tooltips.Hide();
        _viewport.Cursor = Cursors.Default;
        if (changed) _viewport.Invalidate();
    }
}
