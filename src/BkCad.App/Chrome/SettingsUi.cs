// Modern layout pieces for the Options dialog: a fixed-size frame with a
// painted navigation rail on the left and a scrolling page area on the right,
// where each group of settings sits in a rounded card.

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal static class SettingsUi
{
    public const int FrameWidth = 952;
    public const int NavWidth = 190;
    public const int ViewportPadLeft = 26;
    public const int ViewportPadTop = 22;
    public const int ViewportPadRight = 22;
    public const int ViewportPadBottom = 24;
    public const int PageWidth = 702;
    public const int CardPadX = 18;
    public const int CardInnerWidth = PageWidth - CardPadX * 2;
    public const int FieldLabelWidth = 184;
    public const int FieldHintWidth = CardInnerWidth - FieldLabelWidth - 8;
    public const int NoticeChipLeft = 18;
    public const int NoticeChipTop = 14;
    public const int NoticeChipSize = 34;
    public const int NoticeTextLeft = 64;
    public const int NoticeTextWidth = PageWidth - NoticeTextLeft - 18;

    public static TableLayoutPanel PageHeader(string title, string subtitle)
    {
        var t = ThemeManager.Active;
        var box = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(2, 0, 0, 14),
        };
        box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        box.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        box.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var titleLabel = new Label
        {
            Text = Loc.T(title),
            AutoSize = true,
            ForeColor = t.Fg,
            Font = Dlg.Font(bold: true, pt: 16f),
            Margin = new Padding(0, 0, 0, 4),
        };
        var subtitleLabel = new Label
        {
            Text = Loc.T(subtitle),
            AutoSize = true,
            ForeColor = t.FgMuted,
            Font = Dlg.Font(pt: 9.5f),
            MaximumSize = new Size(CardInnerWidth, 0),
            Margin = new Padding(0),
        };
        box.Controls.Add(titleLabel, 0, 0);
        box.Controls.Add(subtitleLabel, 0, 1);
        return box;
    }

    public static TableLayoutPanel Page(ref int nextTint, params Control[] children)
    {
        var page = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 0,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var child in children)
        {
            child.Dock = DockStyle.Top;
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(child, 0, page.RowCount);
            page.RowCount++;
        }
        var cards = new List<SettingsCard>();
        foreach (var child in children) CollectCards(child, cards);
        var count = SettingsCard.Palette.Length;
        nextTint = ((nextTint % count) + count) % count;
        for (var i = 0; i < cards.Count; i++)
            cards[i].Tint = SettingsCard.Palette[(nextTint + i) % count];
        nextTint = (nextTint + cards.Count) % count;
        return page;
    }

    private static void CollectCards(Control control, List<SettingsCard> cards)
    {
        if (control is SettingsCard card)
        {
            cards.Add(card);
            return;
        }
        foreach (Control child in control.Controls) CollectCards(child, cards);
    }

    public static SettingsCard Card(string title, params Control[] children) =>
        new(title, children, new Padding(CardPadX, 14, CardPadX, 16));

    public static TableLayoutPanel Field(string label, Control ctl, string? hint, out Label? hintLabel,
        int hintWidth = FieldHintWidth, bool fill = true, CheckBox? toggle = null)
    {
        var t = ThemeManager.Active;
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 5, 0, 5),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, FieldLabelWidth));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Control caption;
        if (toggle != null)
        {
            toggle.AutoSize = true;
            toggle.MaximumSize = new Size(FieldLabelWidth - 8, 0);
            toggle.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            toggle.Margin = new Padding(0, 4, 8, 0);
            caption = toggle;
        }
        else
        {
            caption = new Label
            {
                Text = Loc.T(label),
                AutoSize = true,
                MaximumSize = new Size(FieldLabelWidth - 8, 0),
                ForeColor = t.FgMuted,
                Margin = new Padding(0, 6, 8, 0),
            };
        }
        var column = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        column.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        column.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        ctl.Margin = new Padding(0);
        ctl.Dock = fill ? DockStyle.Top : DockStyle.None;
        column.Controls.Add(ctl, 0, 0);
        hintLabel = null;
        if (!string.IsNullOrEmpty(hint))
        {
            hintLabel = MakeHint(hint, hintWidth);
            column.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            column.Controls.Add(hintLabel, 0, column.RowCount);
            column.RowCount++;
        }
        row.Controls.Add(caption, 0, 0);
        row.Controls.Add(column, 1, 0);
        return row;
    }

    public static Label Hint(string text, int width, int leftIndent = 0)
    {
        var label = MakeHint(text, Math.Max(60, width - leftIndent));
        label.Margin = new Padding(leftIndent, 2, 0, 2);
        return label;
    }

    public static Panel Divider(int top = 8, int bottom = 8) => new()
    {
        Height = 1,
        Dock = DockStyle.Top,
        BackColor = ThemeManager.Active.Border,
        Margin = new Padding(0, top, 0, bottom),
    };

    public static NoticeCard NoticeCard(string icon, string title, string body) => new(icon, title, body);

    private static Label MakeHint(string text, int width)
    {
        var label = Dlg.Label(text, muted: true);
        label.MaximumSize = new Size(Math.Max(60, width), 0);
        label.Margin = new Padding(0, 2, 0, 2);
        label.Dock = DockStyle.Top;
        return label;
    }
}

internal sealed class SettingsFrame : Panel
{
    private readonly SettingsNav _nav;
    private readonly List<Control> _pages = new();

    public SettingsFrame(int width, int height)
    {
        var t = ThemeManager.Active;
        Width = width;
        Height = height;
        Margin = new Padding(0);
        BackColor = t.BgApp;
        Viewport = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = t.BgApp,
            Padding = new Padding(SettingsUi.ViewportPadLeft, SettingsUi.ViewportPadTop, SettingsUi.ViewportPadRight, SettingsUi.ViewportPadBottom),
        };
        _nav = new SettingsNav { Dock = DockStyle.Left, Width = SettingsUi.NavWidth, BackColor = t.BgChrome };
        _nav.SelectionChanged += index => ShowPage(index);
        Controls.Add(Viewport);
        Controls.Add(_nav);
    }

    public Panel Viewport { get; }

    public SettingsNav Nav => _nav;

    public int TabCount => _pages.Count;

    public void AddPage(string title, string icon, Control page)
    {
        page.Dock = DockStyle.Top;
        page.Visible = false;
        Viewport.Controls.Add(page);
        _pages.Add(page);
        _nav.AddItem(title, icon);
        if (_pages.Count == 1) Select(0);
    }

    public void Select(int index) => _nav.Select(index);

    private void ShowPage(int index)
    {
        if (index < 0 || index >= _pages.Count) return;
        for (var i = 0; i < _pages.Count; i++) _pages[i].Visible = i == index;
        Viewport.ScrollTo(0);
    }
}

internal sealed class SettingsNav : Control
{
    public const int ItemX = 12;
    public const int ItemWidth = 166;
    public const int ItemHeight = 36;
    public const int ItemGap = 4;
    public const int ItemsTop = 66;
    private const int IconSize = 18;
    private const int IconLeft = 12;
    private const int TextLeft = 38;

    private readonly List<(string Title, string Icon)> _items = new();
    private int _selected = -1;
    private int _hover = -1;
    private int _pressed = -1;
    private bool _showFocus;

    public SettingsNav()
    {
        TabStop = true;
        Focusable = true;
    }

    public event Action<int>? SelectionChanged;

    public int SelectedIndex => _selected;

    public int Count => _items.Count;

    public void AddItem(string title, string icon)
    {
        _items.Add((title, icon));
        Invalidate();
    }

    public void Select(int index)
    {
        if (index < 0 || index >= _items.Count || index == _selected) return;
        _selected = index;
        SelectionChanged?.Invoke(index);
        Invalidate();
    }

    public RectangleF ItemRect(int index) =>
        new(ItemX, ItemsTop + index * (ItemHeight + ItemGap), ItemWidth, ItemHeight);

    private int HitIndex(PointF p)
    {
        for (var i = 0; i < _items.Count; i++)
            if (ItemRect(i).Contains(p)) return i;
        return -1;
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        ChromeStyle.Text(g, Loc.T("Settings"), ChromeStyle.Ui(17f, bold: true), t.Fg, new RectangleF(20, 18, w - 32, 28));
        using (var pen = new Pen(t.Border, 1f))
            g.DrawLine(pen, w - 0.5f, 0, w - 0.5f, h);
        for (var i = 0; i < _items.Count; i++)
        {
            var r = ItemRect(i);
            var (title, icon) = _items[i];
            var selected = i == _selected;
            if (selected)
            {
                ChromeStyle.Fill(g, r, 8f, t.AccentSoft);
                ChromeStyle.Fill(g, new RectangleF(r.X + 3, r.Y + 9, 3, r.Height - 18), 1.5f, t.Accent);
            }
            else if (i == _hover) ChromeStyle.Fill(g, r, 8f, t.BgHover);
            var fg = selected ? t.AccentText : i == _hover ? t.Fg : t.FgMuted;
            ChromeStyle.Icon(g, icon, new RectangleF(r.X + IconLeft, r.Y + (r.Height - IconSize) / 2f, IconSize, IconSize), fg);
            ChromeStyle.Text(g, Loc.T(title), ChromeStyle.Ui(13f, bold: selected), fg, new RectangleF(r.X + TextLeft, r.Y, r.Width - TextLeft - 8, r.Height));
            if (selected && _showFocus && Focused) ChromeStyle.Stroke(g, r, 8f, t.Focus, 1.5f);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var idx = HitIndex(new PointF(e.X, e.Y));
        if (idx == _hover) return;
        _hover = idx;
        Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == -1 && _pressed == -1) return;
        _hover = -1;
        _pressed = -1;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _showFocus = false;
        if (e.Button != MouseButtons.Left) return;
        _pressed = HitIndex(new PointF(e.X, e.Y));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var idx = _pressed;
        _pressed = -1;
        if (idx >= 0 && HitIndex(new PointF(e.X, e.Y)) == idx) Select(idx);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        _showFocus = false;
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_items.Count == 0) return false;
        var key = keyData & Keys.KeyCode;
        if (key is Keys.Up or Keys.Down or Keys.Home or Keys.End)
        {
            _showFocus = true;
            var next = key switch
            {
                Keys.Up => (_selected - 1 + _items.Count) % _items.Count,
                Keys.Down => (_selected + 1) % _items.Count,
                Keys.Home => 0,
                _ => _items.Count - 1,
            };
            if (next >= 0) Select(next);
            Invalidate();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}

internal enum SettingsCardTint
{
    White,
    Blue,
    Yellow,
    Green,
    Pink,
    Orange,
    Purple,
    Teal,
    Red,
    Sky,
    Lime,
    Indigo,
    Peach,
    Cyan,
    Rose,
    Amber,
    Mint,
    Violet,
    Coral,
    Olive,
    Lavender,
    Turquoise,
    Apricot,
    Periwinkle,
    Magenta,
    Sand,
    Sage,
    Orchid,
    Azure,
    Cherry,
    Slate,
    Mauve,
}

internal sealed class SettingsCard : TableLayoutPanel
{
    internal static readonly SettingsCardTint[] Palette =
    {
        SettingsCardTint.White,
        SettingsCardTint.Blue,
        SettingsCardTint.Yellow,
        SettingsCardTint.Green,
        SettingsCardTint.Pink,
        SettingsCardTint.Orange,
        SettingsCardTint.Purple,
        SettingsCardTint.Teal,
        SettingsCardTint.Red,
        SettingsCardTint.Sky,
        SettingsCardTint.Lime,
        SettingsCardTint.Indigo,
        SettingsCardTint.Peach,
        SettingsCardTint.Cyan,
        SettingsCardTint.Rose,
        SettingsCardTint.Amber,
        SettingsCardTint.Mint,
        SettingsCardTint.Violet,
        SettingsCardTint.Coral,
        SettingsCardTint.Olive,
        SettingsCardTint.Lavender,
        SettingsCardTint.Turquoise,
        SettingsCardTint.Apricot,
        SettingsCardTint.Periwinkle,
        SettingsCardTint.Magenta,
        SettingsCardTint.Sand,
        SettingsCardTint.Sage,
        SettingsCardTint.Orchid,
        SettingsCardTint.Azure,
        SettingsCardTint.Cherry,
        SettingsCardTint.Slate,
        SettingsCardTint.Mauve,
    };

    private static readonly IReadOnlyDictionary<SettingsCardTint, Color> TintHues =
        new Dictionary<SettingsCardTint, Color>
        {
            [SettingsCardTint.Blue] = Color.FromArgb(0x1f, 0x6f, 0xeb),
            [SettingsCardTint.Yellow] = Color.FromArgb(0xf0, 0xb4, 0x29),
            [SettingsCardTint.Green] = Color.FromArgb(0x16, 0xa3, 0x4a),
            [SettingsCardTint.Pink] = Color.FromArgb(0xec, 0x48, 0x99),
            [SettingsCardTint.Orange] = Color.FromArgb(0xf9, 0x73, 0x16),
            [SettingsCardTint.Purple] = Color.FromArgb(0x8b, 0x5c, 0xf6),
            [SettingsCardTint.Teal] = Color.FromArgb(0x14, 0xb8, 0xa6),
            [SettingsCardTint.Red] = Color.FromArgb(0xef, 0x44, 0x44),
            [SettingsCardTint.Sky] = Color.FromArgb(0x0e, 0xa5, 0xe9),
            [SettingsCardTint.Lime] = Color.FromArgb(0x84, 0xcc, 0x16),
            [SettingsCardTint.Indigo] = Color.FromArgb(0x63, 0x66, 0xf1),
            [SettingsCardTint.Peach] = Color.FromArgb(0xfb, 0x92, 0x3c),
            [SettingsCardTint.Cyan] = Color.FromArgb(0x06, 0xb6, 0xd4),
            [SettingsCardTint.Rose] = Color.FromArgb(0xe1, 0x1d, 0x48),
            [SettingsCardTint.Amber] = Color.FromArgb(0xf5, 0x9e, 0x0b),
            [SettingsCardTint.Mint] = Color.FromArgb(0x10, 0xb9, 0x81),
            [SettingsCardTint.Violet] = Color.FromArgb(0xa8, 0x55, 0xf7),
            [SettingsCardTint.Coral] = Color.FromArgb(0xf4, 0x3f, 0x5e),
            [SettingsCardTint.Olive] = Color.FromArgb(0x84, 0xa0, 0x2a),
            [SettingsCardTint.Lavender] = Color.FromArgb(0x9b, 0x87, 0xf5),
            [SettingsCardTint.Turquoise] = Color.FromArgb(0x22, 0xc1, 0xa8),
            [SettingsCardTint.Apricot] = Color.FromArgb(0xf4, 0xa2, 0x61),
            [SettingsCardTint.Periwinkle] = Color.FromArgb(0x7c, 0x8c, 0xf8),
            [SettingsCardTint.Magenta] = Color.FromArgb(0xd9, 0x46, 0xef),
            [SettingsCardTint.Sand] = Color.FromArgb(0xc2, 0xa3, 0x70),
            [SettingsCardTint.Sage] = Color.FromArgb(0x7f, 0xa8, 0x8b),
            [SettingsCardTint.Orchid] = Color.FromArgb(0xc0, 0x84, 0xfc),
            [SettingsCardTint.Azure] = Color.FromArgb(0x3b, 0x82, 0xf6),
            [SettingsCardTint.Cherry] = Color.FromArgb(0xf0, 0x62, 0x92),
            [SettingsCardTint.Slate] = Color.FromArgb(0x64, 0x74, 0x8b),
            [SettingsCardTint.Mauve] = Color.FromArgb(0xb0, 0x7a, 0xa8),
        };

    private SettingsCardTint _tint;

    public SettingsCard(string? title, IEnumerable<Control> children, Padding padding)
    {
        var t = ThemeManager.Active;
        ColumnCount = 1;
        RowCount = 0;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Margin = new Padding(0, 0, 0, 12);
        Padding = padding;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (!string.IsNullOrEmpty(title))
        {
            var legend = new Label
            {
                Text = Loc.T(title),
                AutoSize = true,
                ForeColor = t.Fg,
                Font = Dlg.Font(bold: true, pt: 10f),
                Margin = new Padding(0, 0, 0, 6),
                Dock = DockStyle.Top,
            };
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(legend, 0, RowCount);
            RowCount++;
        }
        foreach (var child in children)
        {
            child.Dock = DockStyle.Top;
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(child, 0, RowCount);
            RowCount++;
        }
    }

    internal SettingsCardTint Tint
    {
        get => _tint;
        set
        {
            if (_tint == value) return;
            _tint = value;
            Invalidate();
        }
    }

    internal static (Color Fill, Color Border) CardColors(SettingsCardTint tint)
    {
        var t = ThemeManager.Active;
        if (tint == SettingsCardTint.White || !TintHues.TryGetValue(tint, out var hue))
            return (t.BgElev, t.Border);
        return (
            ChromeStyle.Mixed(t.BgElev, hue, t.IsDark ? 0.11f : 0.08f),
            ChromeStyle.Mixed(t.Border, hue, t.IsDark ? 0.24f : 0.21f));
    }

    protected override void OnPaint(UiGraphics g)
    {
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        var (fill, border) = CardColors(_tint);
        ChromeStyle.Box(g, new RectangleF(0, 0, w, h), 10f, fill, border, 1f);
    }
}

internal sealed class NoticeCard : TableLayoutPanel
{
    private readonly string _icon;

    public NoticeCard(string icon, string title, string body)
    {
        _icon = icon;
        var t = ThemeManager.Active;
        ColumnCount = 1;
        RowCount = 0;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Margin = new Padding(0, 0, 0, 12);
        Padding = new Padding(SettingsUi.NoticeTextLeft, SettingsUi.NoticeChipTop, 18, 15);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var titleLabel = new Label
        {
            Text = Loc.T(title),
            AutoSize = true,
            ForeColor = t.Fg,
            Font = Dlg.Font(bold: true, pt: 10f),
            Margin = new Padding(0, 0, 0, 2),
            Dock = DockStyle.Top,
        };
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(titleLabel, 0, RowCount);
        RowCount++;
        if (!string.IsNullOrEmpty(body))
        {
            var bodyLabel = new Label
            {
                Text = Loc.T(body),
                AutoSize = true,
                ForeColor = t.FgMuted,
                MaximumSize = new Size(SettingsUi.NoticeTextWidth, 0),
                Margin = new Padding(0),
                Dock = DockStyle.Top,
            };
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(bodyLabel, 0, RowCount);
            RowCount++;
        }
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        var fill = ChromeStyle.Mixed(t.BgElev, t.Accent, t.IsDark ? 0.08f : 0.04f);
        var border = ChromeStyle.Mixed(t.Border, t.Accent, t.IsDark ? 0.25f : 0.22f);
        ChromeStyle.Box(g, new RectangleF(0, 0, w, h), 10f, fill, border, 1f);
        var chip = new RectangleF(SettingsUi.NoticeChipLeft, SettingsUi.NoticeChipTop, SettingsUi.NoticeChipSize, SettingsUi.NoticeChipSize);
        ChromeStyle.Fill(g, chip, 9f, t.AccentSoft);
        ChromeStyle.Icon(g, _icon, ChromeStyle.Center(chip, 18f, 18f), t.AccentText);
    }
}
