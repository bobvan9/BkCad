// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Keyboard Shortcuts dialog.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.ThreeD;

internal sealed class ThreeDShortcutsDialog : ThreeDFormDialog
{
    private sealed class Line
    {
        public bool Section;
        public string Text = "";
        public string Keys = "";
        public RectangleF Rect;
        public RectangleF PillRect;
    }

    private readonly List<Line> _lines = new();

    public ThreeDShortcutsDialog(ThreeDCommandRegistry commands) : base(Loc.T("Keyboard Shortcuts"), wide: true,
        new FootSpec(Loc.IsZh ? "关闭" : "Close", "ok", primary: true))
    {
        void Section(string title) => _lines.Add(new Line { Section = true, Text = title });
        void Add(string label, string keys) => _lines.Add(new Line { Text = label, Keys = keys });

        Section("Mouse and touch");
        Add("Rotate view", "Middle drag, right drag or left drag on the model");
        Add("Pan", "Ctrl + middle drag, Shift + right drag");
        Add("Zoom at cursor", "Wheel, Shift + middle drag, pinch");
        Add("Pan and zoom on touch", "Two fingers");
        Add("Context menu", "Right click or long press");
        Section("Commands");
        // Commands with a second shortcut (Redo, Keyboard Shortcuts) are one row.
        var keys = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var c in commands.All)
        {
            if (string.IsNullOrEmpty(c.Shortcut)) continue;
            if (!keys.TryGetValue(c.Label, out var list)) keys[c.Label] = list = new List<string>();
            list.Add(ThreeDCommandRegistry.FormatShortcut(c.Shortcut));
        }
        foreach (var kv in keys.OrderBy(k => k.Key, StringComparer.InvariantCulture)) Add(kv.Key, string.Join(", ", kv.Value));
        Section("View");
        Add("Rotate 15 degrees", "Arrow keys");
        Add("Rotate 90 degrees", "Shift + Arrow keys");
        Add("Roll", "Alt + Left/Right");
        Add("Pan", "Ctrl + Arrow keys");
        Add("Cancel or clear selection", "Esc");
        Section("Keyboard navigation");
        Add("Next or previous area (menu bar, CommandManager, graphics area, task pane, status bar, notifications)", "F6, Shift + F6");
        Add("Close the panel", "Enter");
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        const float colGap = 16f;
        var mono = ChromeStyle.Ui(12, mono: true);
        var maxPill = 0f;
        foreach (var l in _lines)
        {
            if (l.Section) continue;
            var w = ChromeStyle.Measure(g, l.Keys, mono).Width;
            maxPill = Math.Max(maxPill, (float)Math.Ceiling(w) + 10 + 2);
        }
        var col2 = maxPill;
        var col1 = Math.Max(60, contentW - colGap - col2);
        var y = 0f;
        var first = true;
        foreach (var l in _lines)
        {
            if (l.Section)
            {
                if (!first) y += 4;
                y += 10;
                l.Rect = new RectangleF(0, y, contentW, 16.8f);
                y += 16.8f + 2;
                first = false;
                continue;
            }
            y += 4;
            var rowH = Math.Max(18.2f, WrappedTextH(g, l.Text, 13, col1));
            l.Rect = new RectangleF(0, y, col1, rowH);
            l.PillRect = new RectangleF(col1 + colGap, y + (18.2f - 17) / 2, col2, 17);
            y += rowH;
            first = false;
        }
        ContentH = y;
    }

    protected override void PaintBody(UiGraphics g)
    {
        var bold = ChromeStyle.Ui(12, bold: true);
        var font = ChromeStyle.Ui(13);
        var mono = ChromeStyle.Ui(12, mono: true);
        foreach (var l in _lines)
        {
            if (l.Section)
            {
                var heading = Loc.T(l.Text);
                if (!Loc.IsZh) heading = heading.ToUpperInvariant();
                ChromeStyle.Text(g, heading, bold, ThreeDTheme.Color("--text-3"), ViewRect(l.Rect), StringAlignment.Near, ellipsis: false);
                continue;
            }
            ChromeStyle.Text(g, l.Text, font, ThreeDTheme.Color("--text"), ViewRect(l.Rect), StringAlignment.Near, wrap: true, ellipsis: false);
            var r = ViewRect(l.PillRect);
            var border = ThreeDTheme.Color("--border-strong");
            ChromeStyle.Box(g, r, 4, ThreeDTheme.Color("--panel-2"), border);
            using (var pen = new Pen(border, 2))
                g.DrawLine(pen, r.X + 3, r.Bottom - 1, r.Right - 3, r.Bottom - 1);
            ChromeStyle.Text(g, l.Keys, mono, ThreeDTheme.Color("--text"), new RectangleF(r.X + 6, r.Y, r.Width - 12, r.Height), StringAlignment.Near, ellipsis: false);
        }
    }
}
