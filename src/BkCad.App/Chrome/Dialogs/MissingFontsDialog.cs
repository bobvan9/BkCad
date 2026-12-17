using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class MissingFontsDialog : ShellDialog
{
    private MissingFontsDialog(IReadOnlyList<string> fonts) : base("Missing fonts", 460)
    {
        var s = ChromeStyle.Scale(this);
        var message = Dlg.Label(
            "The drawing references fonts that are missing or cannot be loaded. Text is displayed with the built-in or system substitute font instead, so the appearance may differ from the original.");
        message.MaximumSize = new Size((int)(420 * s), 0);
        Add(message);

        var list = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var row = 0;
        foreach (var font in fonts)
        {
            var label = Dlg.Label("\u2022  " + font, mono: true);
            label.Margin = new Padding(0, 1, 0, 1);
            list.RowCount = ++row;
            list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            list.Controls.Add(label, 0, row - 1);
        }

        var scroll = new Panel
        {
            AutoScroll = true,
            Dock = DockStyle.Top,
            Height = (int)((Math.Min(fonts.Count, 8) * 16 + 4) * s),
            Margin = new Padding(0, 6, 0, 0),
        };
        scroll.Controls.Add(list);
        scroll.HandleCreated += (_, _) => NativeTheme.Scrollbars(scroll, T.IsDark);
        Add(scroll);

        Action(Loc.IsZh ? "关闭" : "Close", primary: true);
    }

    public static void Show(IWin32Window owner, IReadOnlyList<string> fonts)
    {
        if (fonts.Count == 0) return;
        using var dlg = new MissingFontsDialog(fonts);
        dlg.ShowDialog(owner);
    }
}
