// Floating command line, ported from
// reference/everything/src/cad/src/ui/commandline.js (AGPL-3.0-only): the
// prompt with clickable option pills, typed input, command suggestions, a
// fresh-lines history that expands with F2, and the recent-commands menu.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal interface ICommandLineHost
{
    Form HostForm { get; }
    Control InputParent { get; }
    BkCad.Editor.Editor Ed { get; }
    void RunCommand(string name, object? args);
    void FocusDrawing();
    void Redraw();
}

internal sealed class CommandLine
{
    private const int MaxHistory = 400;
    private const float MaxWidth = 880;
    private const float BottomGap = 14;
    private const float LineH = 36;

    private sealed record LogEntry(string Text, string Kind, DateTime FreshUntil);

    private readonly ICommandLineHost _host;
    private readonly TextBox _input;
    private readonly List<LogEntry> _history = new();
    private readonly List<string> _typed = new();
    private int _typedIndex = -1;
    private readonly List<(CommandDef Cmd, bool Exact, string? Alias)> _suggestions = new();
    private int _suggestIndex = -1;
    private bool _expanded;
    private bool _busy;
    private string? _prompt;
    private IReadOnlyList<PromptOption> _options = [];
    private string? _defaultLabel;
    private float _scroll;
    private readonly System.Windows.Forms.Timer _freshTimer;

    private float _canvasW;
    private float _canvasH;
    private RectangleF _line;
    private RectangleF _menuBtn;
    private RectangleF _expandBtn;
    private readonly List<(RectangleF Rect, PromptOption Option, bool IsDefault)> _optionRects = new();
    private readonly List<(RectangleF Rect, int Index)> _suggestRects = new();
    private RectangleF _suggestBox;
    private RectangleF _historyBox;
    private float _historyContent;
    private string? _hot = null;

    public CommandLine(ICommandLineHost host)
    {
        _host = host;
        _input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = false,
            Font = ChromeStyle.Ui(13 * ChromeStyle.Scale(host.InputParent), mono: true),
        };
        _input.KeyDown += OnKeyDown;
        _input.TextChanged += (_, _) =>
        {
            Suggest();
            _host.Redraw();
        };
        _input.Enter += (_, _) => _host.Redraw();
        _input.Leave += (_, _) =>
        {
            if (_suggestions.Count > 0)
            {
                _suggestions.Clear();
                _suggestIndex = -1;
            }
            _host.Redraw();
        };
        host.InputParent.Controls.Add(_input);
        _input.Visible = false;
        _freshTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _freshTimer.Tick += (_, _) =>
        {
            PruneFresh();
            if (!_history.Any(h => h.FreshUntil > DateTime.UtcNow)) _freshTimer.Stop();
            _host.Redraw();
        };
        ApplyTheme();
    }

    public TextBox Input => _input;
    public bool InputFocused => _input.Focused;

    private float _fontPx;

    private BkCad.Editor.Editor Ed => _host.Ed;

    public void ApplyTheme()
    {
        var theme = ThemeManager.Active;
        _input.BackColor = SolidCmdBg(theme);
        _input.ForeColor = theme.Fg;
        _input.PlaceholderText = _busy ? "" : Loc.T("Type a command");
    }

    private static Color SolidCmdBg(UiTheme t)
    {
        var fg = t.CmdBg;
        var bg = t.BgCanvas;
        var a = fg.A / 255f;
        return Color.FromArgb(255,
            (int)Math.Round(fg.R * a + bg.R * (1 - a)),
            (int)Math.Round(fg.G * a + bg.G * (1 - a)),
            (int)Math.Round(fg.B * a + bg.B * (1 - a)));
    }

    public void Prompt(string? text, IReadOnlyList<PromptOption>? options = null, string? defaultLabel = null)
    {
        _busy = text != null;
        _prompt = text;
        _options = options ?? [];
        _defaultLabel = defaultLabel;
        _input.PlaceholderText = _busy ? "" : Loc.T("Type a command");
        _host.Redraw();
    }

    public void Log(string text, string kind = "info")
    {
        _history.Add(new LogEntry(text, kind, DateTime.UtcNow.AddSeconds(6)));
        while (_history.Count > MaxHistory) _history.RemoveAt(0);
        if (!_freshTimer.Enabled) _freshTimer.Start();
        _host.Redraw();
    }

    public void ToggleHistory(bool? force = null)
    {
        _expanded = force ?? !_expanded;
        if (_expanded) _scroll = 0;
        _host.Redraw();
    }

    public void RevealForTyping()
    {
        if (!_input.Visible) return;
        if (!_input.Focused) _input.Focus();
        _input.SelectionStart = _input.TextLength;
    }

    public void TypeChar(char ch)
    {
        if (!_input.Visible) return;
        _input.Focus();
        var start = _input.SelectionStart;
        _input.Text = _input.Text.Insert(start, ch.ToString());
        _input.SelectionStart = start + 1;
    }

    public void Submit()
    {
        var text = _input.Text;
        _input.Clear();
        HideSuggest();
        if (text.Trim().Length > 0) Remember(text);
        _typedIndex = -1;
        Ed.Submit(text);
        _host.Redraw();
        Ed.ViewChanged();
    }

    public void Cancel()
    {
        if (_suggestions.Count > 0)
        {
            HideSuggest();
            _host.Redraw();
            return;
        }
        _input.Clear();
        Ed.CancelAll();
        _input.PlaceholderText = _busy ? "" : Loc.T("Type a command");
        _host.FocusDrawing();
        _host.Redraw();
    }

    private void Remember(string text)
    {
        _typed.Add(text);
        if (_typed.Count > 100) _typed.RemoveAt(0);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter:
                e.SuppressKeyPress = true;
                if (_suggestions.Count > 0 && _suggestIndex >= 0)
                {
                    Pick(_suggestIndex);
                    return;
                }
                Submit();
                return;
            case Keys.Space:
                if (Ed.SpaceSubmits)
                {
                    e.SuppressKeyPress = true;
                    if (_suggestions.Count > 0 && _suggestIndex >= 0)
                    {
                        Pick(_suggestIndex);
                        return;
                    }
                    Submit();
                }
                return;
            case Keys.Escape:
                e.SuppressKeyPress = true;
                Cancel();
                return;
            case Keys.Down:
            case Keys.Up:
            {
                e.SuppressKeyPress = true;
                var dir = e.KeyCode == Keys.Down ? 1 : -1;
                if (_suggestions.Count > 0)
                {
                    _suggestIndex = (_suggestIndex + dir + _suggestions.Count) % _suggestions.Count;
                    _host.Redraw();
                    return;
                }
                if (_typed.Count == 0) return;
                if (_typedIndex < 0) _typedIndex = _typed.Count;
                _typedIndex = Math.Max(0, Math.Min(_typed.Count, _typedIndex + dir));
                _input.Text = _typedIndex < _typed.Count ? _typed[_typedIndex] : "";
                _input.SelectionStart = _input.TextLength;
                return;
            }
            case Keys.Tab:
                if (_suggestions.Count > 0)
                {
                    e.SuppressKeyPress = true;
                    var dir = e.Shift ? -1 : 1;
                    _suggestIndex = (_suggestIndex + dir + _suggestions.Count) % _suggestions.Count;
                    _host.Redraw();
                }
                return;
            case Keys.F2:
                e.SuppressKeyPress = true;
                ToggleHistory();
                return;
        }
    }

    private void Suggest()
    {
        var t = _input.Text.Trim().ToUpperInvariant();
        if (t.Length == 0 || _busy || "0123456789@#<,.-".Contains(t[0]))
        {
            _suggestions.Clear();
            _suggestIndex = -1;
            return;
        }
        var hit = Ed.Find(t);
        var seen = new HashSet<string>();
        _suggestions.Clear();
        if (hit != null && !seen.Contains(hit.Name))
        {
            seen.Add(hit.Name);
            _suggestions.Add((hit, true, t != hit.Name ? t : null));
        }
        foreach (var (key, cmd) in Ed.Commands)
        {
            if (seen.Contains(cmd.Name)) continue;
            if (!key.StartsWith(t, StringComparison.OrdinalIgnoreCase) &&
                !(cmd.Label ?? cmd.Name).StartsWith(t, StringComparison.OrdinalIgnoreCase)) continue;
            seen.Add(cmd.Name);
            _suggestions.Add((cmd, key.Equals(t, StringComparison.OrdinalIgnoreCase), key != cmd.Name ? key : null));
        }
        var sorted = _suggestions
            .OrderByDescending(s => s.Exact)
            .ThenBy(s => s.Cmd.Name.Length)
            .Take(8)
            .ToList();
        _suggestions.Clear();
        _suggestions.AddRange(sorted);
        _suggestIndex = _suggestions.Count > 0 ? 0 : -1;
    }

    private void HideSuggest()
    {
        _suggestions.Clear();
        _suggestIndex = -1;
    }

    private void Pick(int index)
    {
        if (index < 0 || index >= _suggestions.Count) return;
        var choice = _suggestions[index].Cmd;
        _input.Clear();
        HideSuggest();
        Remember(choice.Name);
        _typedIndex = -1;
        _host.RunCommand(choice.Name, null);
        _host.Redraw();
    }

    private void PruneFresh()
    {
        // Fresh lines fade after six seconds; painting checks the deadline.
    }

    // Painting --------------------------------------------------------------

    public void Paint(Graphics g, Size canvasPx)
    {
        var s = ChromeStyle.Scale(_host.InputParent);
        _canvasW = canvasPx.Width / s;
        _canvasH = canvasPx.Height / s;
        var theme = ThemeManager.Active;
        var show = Ed.Settings.ShowCmdLine;
        _input.Visible = show;
        if (!show) return;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        var state = g.Save();
        g.ScaleTransform(s, s);

        _optionRects.Clear();
        _suggestRects.Clear();
        var width = Math.Min(MaxWidth, _canvasW - 140);
        width = Math.Max(200, width);
        var x = (_canvasW - width) / 2;
        var y = _canvasH - BottomGap - LineH;
        _line = new RectangleF(x, y, width, LineH);

        var uid = ChromeStyle.Ui(12);
        var mono = ChromeStyle.Ui(12, mono: true);
        var promptFont = ChromeStyle.Ui(13, bold: true);

        // Suggestions sit above the line (or above the expanded history).
        var stackBottom = y;
        if (_suggestions.Count > 0 && _input.Focused)
        {
            var wMax = 0f;
            foreach (var (cmd, _, alias) in _suggestions)
            {
                var w = 8 + 16 + 8 + ChromeStyle.Measure(g, cmd.Name, mono).Width + 8 +
                        ChromeStyle.Measure(g, cmd.Label ?? cmd.Name, uid).Width + 8 +
                        (alias != null ? ChromeStyle.Measure(g, alias, ChromeStyle.Ui(11, mono: true)).Width + 8 : 0);
                wMax = Math.Max(wMax, w);
            }
            var boxW = Math.Min(420, wMax + 16);
            var boxH = 8 + _suggestions.Count * 27;
            _suggestBox = new RectangleF(x, stackBottom - 4 - boxH, boxW, boxH);
            ChromeStyle.Box(g, _suggestBox, 6, theme.BgElev, theme.BorderStrong);
            for (var i = 0; i < _suggestions.Count; i++)
            {
                var (cmd, _, alias) = _suggestions[i];
                var row = new RectangleF(_suggestBox.X + 4, _suggestBox.Y + 4 + i * 27, _suggestBox.Width - 8, 27);
                if (i == _suggestIndex) ChromeStyle.Fill(g, row, 4, theme.AccentSoft);
                var rx = row.X + 8;
                ChromeStyle.Icon(g, cmd.Icon ?? "command", new RectangleF(rx, row.Y + 5.5f, 16, 16), theme.FgMuted);
                rx += 24;
                ChromeStyle.Text(g, cmd.Name, monoFont(12, bold: true), theme.Fg, new RectangleF(rx, row.Y, row.Width, 27));
                rx += ChromeStyle.Measure(g, cmd.Name, monoFont(12, bold: true)).Width + 8;
                var label = cmd.Label ?? cmd.Name;
                ChromeStyle.Text(g, label, uid, theme.FgMuted, new RectangleF(rx, row.Y, row.Width - (rx - row.X), 27));
                if (alias != null)
                {
                    var aw = ChromeStyle.Measure(g, alias, ChromeStyle.Ui(11, mono: true)).Width;
                    ChromeStyle.Text(g, alias, ChromeStyle.Ui(11, mono: true), theme.FgFaint,
                        new RectangleF(row.Right - aw - 2, row.Y, aw + 2, 27));
                }
                _suggestRects.Add((row, i));
            }
            stackBottom = _suggestBox.Y;
        }
        else
        {
            _suggestBox = RectangleF.Empty;
        }

        // History: fresh lines when collapsed, the full log when expanded.
        _historyBox = RectangleF.Empty;
        if (_expanded)
        {
            var (contentH, heights, texts) = MeasureHistory(g, mono, width - 16);
            _historyContent = contentH;
            var viewH = Math.Min(240, contentH + 12);
            var box = new RectangleF(x, stackBottom - 4 - viewH, width, viewH);
            _historyBox = box;
            ChromeStyle.Box(g, box, 6, SolidCmdBg(theme), theme.Border);
            var maxScroll = Math.Max(0, contentH + 12 - viewH);
            _scroll = Math.Clamp(_scroll, 0, maxScroll);
            var clip = g.Save();
            g.SetClip(new RectangleF(box.X + 1, box.Y + 1, box.Width - 2, box.Height - 2));
            var ly = box.Y + 6 - maxScroll + _scroll;
            for (var i = 0; i < _history.Count; i++)
            {
                DrawLogLine(g, _history[i], mono, texts[i], new RectangleF(box.X + 8, ly, box.Width - 16, heights[i]), expanded: true);
                ly += heights[i];
            }
            g.Restore(clip);
            stackBottom = box.Y;
        }
        else
        {
            _historyContent = 0;
            var fresh = _history.Where(h => h.FreshUntil > DateTime.UtcNow).TakeLast(3).ToList();
            var ly = stackBottom;
            var heights = new List<float>();
            var wrapped = new List<string>();
            foreach (var entry in fresh)
            {
                var (h, lines) = WrapLog(g, entry.Text, mono, width - 16);
                heights.Add(h);
                wrapped.Add(lines);
            }
            for (var i = fresh.Count - 1; i >= 0; i--)
            {
                var h = heights[i];
                var row = new RectangleF(x, ly - 2 - h, Math.Min(width, ChromeStyle.Measure(g, LogFirstLine(fresh[i].Text), mono).Width + 16), h);
                ChromeStyle.Fill(g, row, 4, SolidCmdBg(theme));
                DrawLogLine(g, fresh[i], mono, wrapped[i], new RectangleF(row.X + 8, row.Y + 1, row.Width - 16, h - 2), expanded: false);
                ly -= h + 2;
            }
        }

        // The line itself.
        ChromeStyle.Box(g, _line, 6, SolidCmdBg(theme), _input.Focused ? theme.Focus : theme.BorderStrong);
        _menuBtn = new RectangleF(_line.X + 4, _line.Y + 4, 28, 28);
        _expandBtn = new RectangleF(_line.Right - 4 - 28, _line.Y + 4, 28, 28);
        if (_hot == "menu") ChromeStyle.Fill(g, _menuBtn, 4, theme.BgHover);
        if (_hot == "expand") ChromeStyle.Fill(g, _expandBtn, 4, theme.BgHover);
        ChromeStyle.Icon(g, "terminal", new RectangleF(_menuBtn.X + 6, _menuBtn.Y + 6, 16, 16), theme.FgMuted);
        ChromeStyle.Icon(g, "history", new RectangleF(_expandBtn.X + 6, _expandBtn.Y + 6, 16, 16), theme.FgMuted);

        var cx = _menuBtn.Right + 4;
        if (_busy && _prompt != null)
        {
            var pw = ChromeStyle.Measure(g, _prompt, promptFont).Width;
            ChromeStyle.Text(g, _prompt, promptFont, theme.Fg, new RectangleF(cx, _line.Y, pw + 2, LineH));
            cx += pw + 8;
            foreach (var o in _options)
            {
                var isDef = o.Key == _defaultLabel || o.Value == _defaultLabel;
                var label = o.Label;
                var ow = ChromeStyle.Measure(g, label, uid).Width + 14;
                var pill = new RectangleF(cx, _line.Y + 7, ow, 22);
                var hovered = _hot == "opt:" + o.Key;
                if (hovered) ChromeStyle.Fill(g, pill, 4, theme.AccentSoft);
                ChromeStyle.Box(g, pill, 4, hovered ? theme.AccentSoft : theme.BgPanel, isDef ? theme.Accent : theme.BorderStrong);
                ChromeStyle.Text(g, label, uid, theme.AccentText, pill, StringAlignment.Center);
                _optionRects.Add((pill, o, isDef));
                cx += ow + 4;
            }
        }

        var inputX = cx + 4;
        var inputW = Math.Max(60, _expandBtn.X - 4 - inputX);
        var inputRect = new RectangleF(inputX, _line.Y + 4, inputW, 28);
        var oldBounds = _input.Bounds;
        var newBounds = new Rectangle(
            (int)Math.Round(inputRect.X * s),
            (int)Math.Round(inputRect.Y * s),
            (int)Math.Round(inputRect.Width * s),
            (int)Math.Round(inputRect.Height * s));
        if (newBounds != oldBounds) _input.Bounds = newBounds;
        var wantFont = 13 * s;
        if (Math.Abs(_fontPx - wantFont) > 0.1f)
        {
            _fontPx = wantFont;
            _input.Font = ChromeStyle.Ui(wantFont, mono: true);
        }
        _input.BackColor = SolidCmdBg(theme);
        g.Restore(state);
    }

    private Font monoFont(float px, bool bold = false) => ChromeStyle.Ui(px, bold, mono: true);

    private static Color LogColor(UiTheme theme, string kind) => kind switch
    {
        "command" => theme.Fg,
        "error" => theme.Danger,
        "result" => theme.Fg,
        "input" => theme.FgMuted,
        _ => theme.FgMuted,
    };

    private (float H, string Lines) WrapLog(Graphics g, string text, Font font, float width)
    {
        var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = 0 };
        var size = g.MeasureString(text, font, (int)Math.Max(40, width), sf);
        return (Math.Max(18, (float)Math.Ceiling(size.Height)), text);
    }

    private (float ContentH, List<float> Heights, List<string> Texts) MeasureHistory(Graphics g, Font font, float width)
    {
        var heights = new List<float>();
        var texts = new List<string>();
        var total = 0f;
        foreach (var entry in _history)
        {
            var (h, lines) = WrapLog(g, entry.Text, font, width);
            heights.Add(h + 1);
            texts.Add(lines);
            total += h + 1;
        }
        return (total, heights, texts);
    }

    private static string LogFirstLine(string text)
    {
        var i = text.IndexOf('\n');
        return i < 0 ? text : text[..i];
    }

    private void DrawLogLine(Graphics g, LogEntry entry, Font font, string text, RectangleF rect, bool expanded)
    {
        var theme = ThemeManager.Active;
        var color = LogColor(theme, entry.Kind);
        text = Loc.T(text);
        using var brush = new SolidBrush(color);
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = 0,
            Trimming = expanded ? StringTrimming.None : StringTrimming.EllipsisCharacter,
        };
        if (entry.Kind == "command") font = ChromeStyle.Ui(12, bold: true, mono: true);
        g.DrawString(text, font, brush, rect, sf);
    }

    // Input ----------------------------------------------------------------

    public bool MouseDown(PointF p)
    {
        if (!Ed.Settings.ShowCmdLine) return false;
        foreach (var (rect, index) in _suggestRects)
        {
            if (!rect.Contains(p)) continue;
            Pick(index);
            return true;
        }
        foreach (var (rect, option, _) in _optionRects)
        {
            if (!rect.Contains(p)) continue;
            _input.Text = option.Key;
            Submit();
            return true;
        }
        if (_menuBtn.Contains(p))
        {
            ShowRecentMenu();
            return true;
        }
        if (_expandBtn.Contains(p))
        {
            ToggleHistory();
            return true;
        }
        if (_line.Contains(p) || (_expanded && _historyBox.Contains(p)))
        {
            _input.Focus();
            return true;
        }
        return false;
    }

    public bool MouseMove(PointF p)
    {
        if (!Ed.Settings.ShowCmdLine) return false;
        string? tag = null;
        foreach (var (rect, index) in _suggestRects)
            if (rect.Contains(p)) tag = "sug:" + index;
        foreach (var (rect, option, _) in _optionRects)
            if (rect.Contains(p)) tag = "opt:" + option.Key;
        if (_menuBtn.Contains(p)) tag = "menu";
        if (_expandBtn.Contains(p)) tag = "expand";
        var over = tag != null || _line.Contains(p);
        if (tag != _hot)
        {
            _hot = tag;
            if (over || tag != null) _host.Redraw();
        }
        if (tag == "menu") Tooltips.Hover(_host.InputParent, new TipSpec("Recent commands"), Cursor.Position);
        else if (tag == "expand") Tooltips.Hover(_host.InputParent, new TipSpec("Command history", null, "F2"), Cursor.Position);
        return over;
    }

    public bool Wheel(int delta)
    {
        if (!_expanded || !Ed.Settings.ShowCmdLine) return false;
        var viewH = Math.Min(240, _historyContent + 12);
        var max = Math.Max(0, _historyContent + 12 - viewH);
        _scroll = Math.Clamp(_scroll - delta / 2f, 0, max);
        _host.Redraw();
        return true;
    }

    private void ShowRecentMenu()
    {
        Tooltips.Hide();
        var seen = new List<CommandDef>();
        for (var i = _typed.Count - 1; i >= 0 && seen.Count < 10; i--)
        {
            var c = Ed.Find(_typed[i]);
            if (c != null && !seen.Contains(c)) seen.Add(c);
        }
        var last = Ed.LastCommand != null ? Ed.Find(Ed.LastCommand) : null;
        if (last != null && !seen.Contains(last)) seen.Insert(0, last);
        var items = seen.Count > 0
            ? seen.Select(c => new MenuItem
            {
                Label = c.Label ?? c.Name,
                Icon = MenuIcon.FromName(c.Icon),
                Action = () => _host.RunCommand(c.Name, null),
            }).ToList()
            : [new MenuItem { Label = "No recent commands", Disabled = true }];
        var s = ChromeStyle.Scale(_host.InputParent);
        var p = _host.InputParent.PointToScreen(new Point((int)(_menuBtn.Left * s), (int)(_menuBtn.Top * s)));
        MenuPopup.ShowMenu(_host.HostForm, items, new Rectangle(p.X, p.Y, (int)(_menuBtn.Width * s), (int)(_menuBtn.Height * s)));
    }
}
