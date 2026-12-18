// App-themed replacement for the OS message box: the rounded AppDialog frame, a vector severity
// glyph and the standard button sets (OK, OK/Cancel, Yes/No, Yes/No/Cancel, Retry/Cancel, ...).

using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class MessageDialog : AppDialog
{
    private const float MinW = 320f;
    private const float MaxW = 480f;
    private const float IconBox = 30f;
    private const float IconGap = 14f;

    private readonly string _message;
    private readonly MessageBoxIcon _icon;
    private RectangleF _iconRect, _textRect;
    private float _textH;

    public MessageDialog(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon,
        MessageBoxDefaultButton defaultButton)
        : base(string.IsNullOrEmpty(caption) ? "BkCad" : caption, WidthFor(text, icon, buttons))
    {
        _message = text ?? "";
        _icon = icon;
        var items = ItemsFor(buttons);
        var def = Math.Clamp((int)defaultButton, 0, Math.Max(0, items.Count - 1));
        var set = new DialogButton[items.Count];
        for (var i = 0; i < items.Count; i++)
            set[i] = new DialogButton(items[i].Label, items[i].Result, i == def);
        SetButtons(set);
        DefaultButtonIndex = def;
    }

    protected override DialogResult CloseResult => EscapeResult;

    protected override DialogResult EscapeResult
    {
        get
        {
            // Windows convention: Escape and the close box cancel when there is a Cancel button,
            // otherwise they take the negative choice (No), or dismiss an OK-only box.
            foreach (var b in ButtonList)
                if (b.Result == DialogResult.Cancel) return DialogResult.Cancel;
            foreach (var b in ButtonList)
                if (b.Result == DialogResult.No) return DialogResult.No;
            return ButtonList.Count > 0 ? ButtonList[0].Result : DialogResult.OK;
        }
    }

    private static bool ShowIcon(MessageBoxIcon icon) => icon != MessageBoxIcon.None;

    private static List<(string Label, DialogResult Result)> ItemsFor(MessageBoxButtons buttons) => buttons switch
    {
        MessageBoxButtons.OKCancel => new()
        {
            ("OK", DialogResult.OK), ("Cancel", DialogResult.Cancel),
        },
        MessageBoxButtons.YesNoCancel => new()
        {
            ("Yes", DialogResult.Yes), ("No", DialogResult.No), ("Cancel", DialogResult.Cancel),
        },
        MessageBoxButtons.YesNo => new()
        {
            ("Yes", DialogResult.Yes), ("No", DialogResult.No),
        },
        MessageBoxButtons.AbortRetryIgnore => new()
        {
            ("Abort", DialogResult.Abort), ("Retry", DialogResult.Retry), ("Ignore", DialogResult.Ignore),
        },
        MessageBoxButtons.RetryCancel => new()
        {
            ("Retry", DialogResult.Retry), ("Cancel", DialogResult.Cancel),
        },
        _ => new() { ("OK", DialogResult.OK) },
    };

    private static float WidthFor(string text, MessageBoxIcon icon, MessageBoxButtons buttons)
    {
        var font = ChromeStyle.Ui(13);
        var widest = 0f;
        foreach (var line in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            if (line.Length > 0) widest = Math.Max(widest, ChromeStyle.Measure(null, line, font).Width);
        var iconW = ShowIcon(icon) ? IconBox + IconGap : 0f;
        var textW = widest + iconW + PadX * 2 + 2;
        var btnW = 0f;
        foreach (var (label, _) in ItemsFor(buttons))
            btnW += Math.Max(76f, (float)Math.Ceiling(ChromeStyle.Measure(null, label, font).Width) + 26) + 8;
        return Math.Clamp(Math.Max(textW, btnW - 8 + PadX * 2), MinW, MaxW);
    }

    protected override float MeasureBody(UiGraphics? g, float contentWidth)
    {
        var hasIcon = ShowIcon(_icon);
        var textX = hasIcon ? IconBox + IconGap : 0f;
        var wrapW = Math.Max(40f, contentWidth - textX);
        var font = ChromeStyle.Ui(13);
        _textH = _message.Length == 0
            ? 0f
            : (float)Math.Ceiling(WpfText.WrappedHeight(Loc.T(_message), font, Math.Max(1, Math.Floor(wrapW))));
        var rowH = Math.Max(hasIcon ? IconBox : 0f, _textH);
        _iconRect = new RectangleF(0, (rowH - IconBox) / 2, IconBox, IconBox);
        _textRect = new RectangleF(textX, (rowH - _textH) / 2, wrapW, _textH);
        return rowH;
    }

    protected override void PaintBody(UiGraphics g)
    {
        var t = T;
        if (ShowIcon(_icon))
        {
            var (glyph, color) = _icon switch
            {
                MessageBoxIcon.Error or MessageBoxIcon.Hand or MessageBoxIcon.Stop => ("error", t.Danger),
                MessageBoxIcon.Warning or MessageBoxIcon.Exclamation => ("warning", t.Warning),
                MessageBoxIcon.Question => ("help", t.AccentText),
                _ => ("info", t.AccentText),
            };
            ChromeStyle.Icon(g, glyph, _iconRect, color);
        }
        ChromeStyle.Text(g, _message, ChromeStyle.Ui(13), t.Fg, _textRect, StringAlignment.Near, wrap: true, ellipsis: false);
    }
}
