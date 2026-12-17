// Ported from reference/everything/src/cad/src/ui/dialogs.js helpDialog and
// shortcutsDialog (AGPL-3.0-only): getting started, coordinate typing, the
// command list with short aliases, and the keyboard shortcut reference.

using BkCad.Editor;
using BkCad.Editor.Commands;

namespace BkCad.App.Chrome;

internal sealed class HelpDialog : ShellDialog
{
    private static readonly string[] GettingStarted =
    [
        "Pick a tool from the ribbon, or type a command name (or its short alias, like L for Line) and press Enter.",
        "Follow the prompt on the command line. Click the options shown there, or type the highlighted letter.",
        "Press Enter or Space to finish a command or repeat the last one. Press Esc to cancel.",
        "Select objects first and then pick a command, or start the command and select when asked.",
        "Drag from left to right to select objects fully inside the window; right to left selects everything the window touches.",
        "Drag the blue grips of selected objects to stretch them. Press Space while dragging to move, rotate, scale or mirror.",
    ];

    private static readonly (string Syntax, string Meaning)[] CoordinateRows =
    [
        ("10,20", "Absolute point"),
        ("@5,0", "Relative to the last point"),
        ("@50<30", "Distance 50 at 30 degrees from the last point"),
        ("25", "Distance along the current cursor direction"),
        ("<45", "Lock the angle for the next point"),
    ];

    private HelpDialog(IEnumerable<CommandDef> commands) : base("Help", 580)
    {
        var s = ChromeStyle.Scale(this);

        var bullets = new List<Control>();
        foreach (var line in GettingStarted)
        {
            var l = Dlg.Label("\u2022  " + Loc.T(line));
            l.MaximumSize = new Size((int)(520 * s), 0);
            l.Margin = new Padding(0, 1, 0, 3);
            bullets.Add(l);
        }
        Add(Dlg.Section("Getting started", bullets.ToArray()));
        Add(Dlg.Section("Typing coordinates", HelpRows.Kv(CoordinateRows.Select(r => (r.Syntax, r.Meaning)), monoLeft: true, monoRight: false)));

        var cmds = commands
            .Where(c => c.Name is not ("GRIPEDIT" or "TEXTEDIT"))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var grid = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, (int)(220 * s)));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var r = 0;
        foreach (var c in cmds)
        {
            var aliases = string.Join(", ", c.Aliases.Where(a => a.Length <= 4));
            var left = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 1, 0, 1), WrapContents = false };
            left.Controls.Add(Dlg.Label(c.Name, mono: true));
            if (aliases.Length > 0) left.Controls.Add(Dlg.Label(aliases, muted: true, mono: true));
            grid.RowCount = ++r;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(left, 0, r - 1);
            grid.Controls.Add(Dlg.Label(c.Label ?? "", muted: true), 1, r - 1);
        }
        var scroll = new Panel
        {
            AutoScroll = true,
            Dock = DockStyle.Top,
            Height = (int)(340 * s),
            Margin = new Padding(0, 2, 0, 0),
        };
        scroll.Controls.Add(grid);
        scroll.HandleCreated += (_, _) => NativeTheme.Scrollbars(scroll, T.IsDark);
        Add(Dlg.Section(Loc.F("Commands ({0})", cmds.Count), scroll));

        Footer("Keyboard shortcuts", () => ShortcutsDialog.Show(this));
        // "Close" is the prompt keyword (闭合) in the dictionary; dialog buttons say 关闭.
        Action(Loc.IsZh ? "关闭" : "Close", primary: true);
    }

    public static void Show(IWin32Window owner, IEnumerable<CommandDef> commands)
    {
        using var dlg = new HelpDialog(commands);
        dlg.ShowDialog(owner);
    }
}

internal sealed class ShortcutsDialog : ShellDialog
{
    private static readonly (string Group, (string Label, string Keys)[] Rows)[] Shortcuts =
    [
        ("General",
        [
            ("Command search", "Ctrl+K"), ("Repeat last command", "Enter or Space"), ("Cancel", "Esc"),
            ("Undo", "Ctrl+Z"), ("Redo", "Ctrl+Y"), ("Help", "F1"), ("Command history", "F2"),
        ]),
        ("Files",
        [
            ("New drawing", "Ctrl+N"), ("Open", "Ctrl+O"), ("Save", "Ctrl+S"),
            ("Save as", "Ctrl+Shift+S"), ("Plot", "Ctrl+P"),
        ]),
        ("Editing",
        [
            ("Copy", "Ctrl+C"), ("Cut", "Ctrl+X"), ("Paste", "Ctrl+V"),
            ("Copy with base point", "Ctrl+Shift+C"), ("Select all", "Ctrl+A"),
            ("Erase selection", "Delete"), ("Properties", "Ctrl+1"),
        ]),
        ("Drafting aids",
        [
            ("Object snap", "F3"), ("Grid", "F7"), ("Ortho", "F8"), ("Snap", "F9"),
            ("Polar tracking", "F10"), ("Object snap tracking", "F11"), ("Dynamic input", "F12"),
        ]),
        ("View",
        [
            ("Zoom", "Mouse wheel, pinch"), ("Pan", "Middle drag, two-finger drag"),
            ("Zoom extents", "Double click middle button"), ("Pan with keys", "Arrow keys"),
            ("Zoom in or out", "Ctrl+= / Ctrl+-"), ("Clean screen", "Ctrl+0"), ("Command line", "Ctrl+9"),
        ]),
    ];

    private static readonly (string Group, (string Label, string Keys)[] Rows)[] PictureShortcuts =
    [
        ("General",
        [
            ("Command search", "Ctrl+K"), ("Undo", "Ctrl+Z"), ("Redo", "Ctrl+Y"),
            ("Copy", "Ctrl+C"), ("Paste", "Ctrl+V"), ("Cancel", "Esc"), ("Help", "F1"),
        ]),
        ("Files",
        [
            ("New picture", "Ctrl+N"), ("Open picture", "Ctrl+O"), ("Save picture", "Ctrl+S"),
            ("Save picture as", "Ctrl+Shift+S"),
        ]),
        ("Tools",
        [
            ("Brush", "B"), ("Eraser", "E"), ("Fill", "G"), ("Color picker", "I"),
            ("Line", "L"), ("Arrow", "A"), ("Rectangle", "R"), ("Ellipse", "O"),
            ("Text", "T"), ("Highlight", "H"), ("Number", "N"), ("Mosaic", "M"),
            ("Blur", "U"), ("Crop", "C"),
        ]),
        ("View",
        [
            ("Zoom in", "Ctrl++"), ("Zoom out", "Ctrl+-"), ("Fit to window", "Ctrl+0"),
            ("Actual size", "Ctrl+1"), ("Pan", "Middle drag"),
        ]),
    ];

    private ShortcutsDialog((string Group, (string Label, string Keys)[] Rows)[]? shortcuts = null) : base("Keyboard shortcuts", 560)
    {
        var s = ChromeStyle.Scale(this);
        var inner = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var row = 0;
        foreach (var (group, rows) in shortcuts ?? Shortcuts)
        {
            var section = Dlg.Section(group, HelpRows.Kv(rows.Select(r => (r.Label, r.Keys)), monoLeft: false, monoRight: true));
            section.Dock = DockStyle.Top;
            inner.RowCount = ++row;
            inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            inner.Controls.Add(section, 0, row - 1);
        }
        var scroll = new Panel { AutoScroll = true, Dock = DockStyle.Top, Height = (int)(620 * s), Margin = new Padding(0) };
        scroll.Controls.Add(inner);
        scroll.HandleCreated += (_, _) => NativeTheme.Scrollbars(scroll, T.IsDark);
        Add(scroll);
        Action(Loc.IsZh ? "关闭" : "Close", primary: true);
    }

    public static void Show(IWin32Window owner)
    {
        using var dlg = new ShortcutsDialog();
        dlg.ShowDialog(owner);
    }

    public static void ShowPicture(IWin32Window owner)
    {
        using var dlg = new ShortcutsDialog(PictureShortcuts);
        dlg.ShowDialog(owner);
    }
}

internal static class HelpRows
{
    /// <summary>A two-column label/value list (the reference's dl.kv).</summary>
    public static TableLayoutPanel Kv(IEnumerable<(string Left, string Right)> rows, bool monoLeft, bool monoRight)
    {
        var grid = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        var r = 0;
        foreach (var (left, right) in rows)
        {
            grid.RowCount = ++r;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var rt = Dlg.Label(right, mono: monoRight);
            rt.Anchor = AnchorStyles.Right;
            grid.Controls.Add(Dlg.Label(left, mono: monoLeft), 0, r - 1);
            grid.Controls.Add(rt, 1, r - 1);
        }
        if (r == 0)
        {
            grid.RowCount = 1;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }
        return grid;
    }
}
