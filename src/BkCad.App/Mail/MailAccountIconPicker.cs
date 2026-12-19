// The row of coloured account badges in the mailbox account dialog. One tile
// is selected at a time; the selected tile is filled with its colour and its
// label is shown below the row.

using BkCad.App.Chrome;
using BkCad.Editor;
using WpfKey = System.Windows.Input.Key;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfSize = System.Windows.Size;

namespace BkCad.App.Mail;

internal sealed class MailAccountIconPicker : Control
{
    private const float TileSize = 38f;
    private const float Gap = 6f;
    private const float LabelHeight = 18f;
    private const float GlyphSize = 21f;

    private readonly IReadOnlyList<MailAccountIcon> _options = MailAccountIcons.All;
    private string _value;
    private int _hover = -1;

    private float TilesWidth => _options.Count * TileSize + (_options.Count - 1) * Gap;

    public MailAccountIconPicker(string? value)
    {
        _value = MailAccountIcons.NormalizeId(value);
        TabStop = true;
        HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        AccessibleName = Loc.T("Icon");
        Margin = new Padding(0, 3, 0, 3);
    }

    public event EventHandler? ValueChanged;

    public string Value
    {
        get => _value;
        set
        {
            var next = MailAccountIcons.NormalizeId(value);
            if (next == _value) return;
            _value = next;
            InvalidateVisual();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        return ClampDesired(TilesWidth, TileSize + LabelHeight + 2);
    }

    private static RectangleF TileRect(int index) => new(index * (TileSize + Gap), 0, TileSize, TileSize);

    private int IndexAt(int x, int y)
    {
        if (y < 0 || y > TileSize) return -1;
        for (var i = 0; i < _options.Count; i++)
        {
            var r = TileRect(i);
            if (x >= r.Left && x <= r.Right) return i;
        }
        return -1;
    }

    private int IndexOf(string id)
    {
        for (var i = 0; i < _options.Count; i++)
            if (_options[i].Id == id) return i;
        return 0;
    }

    protected override void OnPaint(UiGraphics g)
    {
        var t = ThemeManager.Active;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;
        var selected = -1;
        for (var i = 0; i < _options.Count; i++)
        {
            var icon = _options[i];
            var r = TileRect(i);
            var glyph = ChromeStyle.Center(r, GlyphSize, GlyphSize);
            if (icon.Id == _value)
            {
                selected = i;
                ChromeStyle.Fill(g, r, 10, icon.Color);
                ChromeStyle.Icon(g, icon.Glyph, glyph, MailAccountIcons.LabelText);
                if (Focused)
                    ChromeStyle.Stroke(g, RectangleF.Inflate(r, 1.5f, 1.5f), 11, t.Fg, 1.5f);
            }
            else if (i == _hover)
            {
                ChromeStyle.Fill(g, r, 10, icon.Color);
                ChromeStyle.Icon(g, icon.Glyph, glyph, MailAccountIcons.LabelText);
            }
            else
            {
                ChromeStyle.Fill(g, r, 10, t.BgInput);
                ChromeStyle.Stroke(g, r, 10, t.Border);
                ChromeStyle.Icon(g, icon.Glyph, glyph, icon.Color);
            }
        }
        if (selected < 0) return;
        var label = Loc.T(_options[selected].Label);
        ChromeStyle.Text(g, label, ChromeStyle.Ui(12f), t.Fg, new RectangleF(0, TileSize + 2, TilesWidth, LabelHeight),
            ContentAlignment.MiddleCenter);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = IndexAt(e.X, e.Y);
        if (index == _hover) return;
        _hover = index;
        Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover < 0) return;
        _hover = -1;
        Cursor = Cursors.Default;
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var index = IndexAt(e.X, e.Y);
        if (index < 0) return;
        Value = _options[index].Id;
        Focus();
    }

    protected override void OnKeyDown(WpfKeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        var index = IndexOf(_value);
        var next = e.Key switch
        {
            WpfKey.Left => (index - 1 + _options.Count) % _options.Count,
            WpfKey.Right => (index + 1) % _options.Count,
            WpfKey.Home => 0,
            WpfKey.End => _options.Count - 1,
            _ => -1,
        };
        if (next < 0) return;
        Value = _options[next].Id;
        e.Handled = true;
    }
}
