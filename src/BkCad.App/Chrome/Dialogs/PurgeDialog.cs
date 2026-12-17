// Ported from reference/everything/src/cad/src/ui/dialogs.js purgeDialog
// (AGPL-3.0-only): unused layers, linetypes, text and dimension styles and
// blocks (including those only referenced from unused blocks) in one pass.

using BkCad.Core;
using BkCad.Editor;

namespace BkCad.App.Chrome;

internal sealed class PurgeDialog : ShellDialog
{
    private readonly Drawing _d;
    private readonly Action<string> _toast;
    private readonly List<(string Table, string Name)> _doomed = new();
    private readonly int _total;

    private PurgeDialog(Drawing drawing, Action<string> toast) : base("Purge unused items", 460)
    {
        _d = drawing;
        _toast = toast;

        var usedLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0", drawing.Header.Clayer };
        var usedLts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Continuous", "ByLayer", "ByBlock", drawing.Header.Cltype };
        var usedText = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Standard", drawing.Header.TextStyle };
        var usedDim = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Standard", drawing.Header.DimStyle };
        var usedBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();

        void Scan(IEnumerable<Entity> list)
        {
            foreach (var e in list)
            {
                usedLayers.Add(e.Layer);
                usedLts.Add(e.Linetype);
                var style = e switch
                {
                    TextEntity t => t.Style,
                    MTextEntity t => t.Style,
                    DimensionEntity dim => dim.Style,
                    LeaderEntity l => l.Style,
                    _ => null,
                };
                if (style != null)
                {
                    usedText.Add(style);
                    usedDim.Add(style);
                }
                if (e is InsertEntity ins && usedBlocks.Add(ins.Name)) pending.Enqueue(ins.Name);
            }
        }
        Scan(drawing.Entities);
        // Blocks nested in used blocks are used too, whatever order they were defined in.
        while (pending.Count > 0)
        {
            var key = Drawing.TableKey(drawing.Blocks, pending.Dequeue());
            if (key != null) Scan(drawing.Blocks[key].Entities);
        }
        foreach (var l in drawing.Layers.Values) usedLts.Add(l.Linetype);
        foreach (var st in drawing.DimStyles.Values) usedText.Add(st.TextStyle);

        var groups = new (string Label, string Table, List<string> Names)[]
        {
            ("Layers", "layers", drawing.Layers.Keys.Where(n => !usedLayers.Contains(n)).ToList()),
            ("Linetypes", "linetypes", drawing.Linetypes.Keys.Where(n => !usedLts.Contains(n)).ToList()),
            ("Text styles", "textStyles", drawing.TextStyles.Keys.Where(n => !usedText.Contains(n)).ToList()),
            ("Dimension styles", "dimStyles", drawing.DimStyles.Keys.Where(n => !usedDim.Contains(n)).ToList()),
            ("Blocks", "blocks", drawing.Blocks.Keys.Where(n => !usedBlocks.Contains(n)).ToList()),
        };
        foreach (var g in groups)
            foreach (var n in g.Names) _doomed.Add((g.Table, n));
        _total = _doomed.Count;

        var s = ChromeStyle.Scale(this);
        if (_total == 0)
        {
            Add(Dlg.Label("Nothing to purge. Every layer, linetype, style and block is in use."));
        }
        else
        {
            foreach (var g in groups)
            {
                if (g.Names.Count == 0) continue;
                var names = Dlg.Label(string.Join(", ", g.Names), muted: true);
                names.MaximumSize = new Size((int)(430 * s), 0);
                Add(Dlg.Section(Loc.F("{0} ({1})", Loc.T(g.Label), g.Names.Count), names));
            }
            Action("Cancel", primary: false);
            Action(Loc.F("Purge {0} item{1}", _total, _total == 1 ? "" : "s"), primary: true, Apply);
            return;
        }
        Action(Loc.IsZh ? "关闭" : "Close", primary: true);
    }

    public static void Show(IWin32Window owner, Drawing drawing, Action<string> toast)
    {
        using var dlg = new PurgeDialog(drawing, toast);
        dlg.ShowDialog(owner);
    }

    private bool Apply()
    {
        _d.Transaction("Purge", () =>
        {
            foreach (var (table, name) in _doomed)
            {
                switch (table)
                {
                    case "layers": _d.SetTable<Layer>(TableKind.Layers, name, null); break;
                    case "linetypes": _d.SetTable<Linetype>(TableKind.Linetypes, name, null); break;
                    case "textStyles": _d.SetTable<TextStyle>(TableKind.TextStyles, name, null); break;
                    case "dimStyles": _d.SetTable<DimStyle>(TableKind.DimStyles, name, null); break;
                    case "blocks": _d.SetBlock(name, null); break;
                }
            }
        });
        _toast(Loc.F("Purged {0} unused item{1}.", _total, _total == 1 ? "" : "s"));
        return true;
    }
}
