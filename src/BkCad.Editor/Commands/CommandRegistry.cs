// Ported from reference/everything/src/cad/src/editor/commands/index.js (AGPL-3.0-only).
//
// Command registry: every command by name and alias.

namespace BkCad.Editor.Commands;

public static class CommandRegistry
{
    /// <summary>Commands implemented by the application shell (files, panels, dialogs).</summary>
    private static CommandDef App(string name, string label, string icon, string method,
        string[] aliases, bool needsDoc = true, bool immediate = true, object? args = null) => new()
    {
        Name = name,
        Label = label,
        Icon = icon,
        Aliases = aliases,
        NoRepeat = true,
        Immediate = immediate,
        NeedsDoc = needsDoc,
        Run = (ed, a) => ed.App?.RunAppCommand(method, a ?? args) ?? Task.CompletedTask,
    };

    private static readonly CommandDef[] AppCommands =
    [
        App("NEW", "New drawing", "file-plus", "newDrawing", ["QNEW"], needsDoc: false),
        App("OPEN", "Open", "folder-open", "open", [], needsDoc: false),
        App("SAVE", "Save", "save", "save", ["QSAVE"]),
        App("SAVEAS", "Save as", "save-all", "saveAs", []),
        App("EXPORT", "Export", "download", "exportDialog", ["EXP"]),
        App("DXFOUT", "Export DXF", "download", "exportDxf", []),
        App("DWGOUT", "Export DWG", "download", "exportDwg", []),
        App("IMPORT", "Import DXF or DWG", "upload", "importFile", ["DXFIN", "DWGIN"], needsDoc: false),
        App("PLOT", "Plot", "printer", "plotDialog", ["PRINT"]),
        App("CLOSE", "Close drawing", "x", "closeDrawing", []),
        App("LAYER", "Layer properties", "layer-props", "toggleLayers", ["LA", "LAYERS"]),
        App("PROPERTIES", "Properties", "sliders", "toggleProperties", ["PR", "PROPS", "CH"]),
        App("UNITS", "Drawing units", "units", "unitsDialog", ["UN"]),
        App("OPTIONS", "Options...", "settings", "settingsDialog", ["OP", "SETTINGS"], needsDoc: false),
        App("DSETTINGS", "Drafting settings", "osnap", "draftingDialog", ["DS", "OSNAP", "SE"]),
        App("STYLE", "Text styles", "text-style", "textStylesDialog", ["ST"]),
        App("DIMSTYLE", "Dimension styles", "dim-style", "dimStylesDialog", ["D", "DST"]),
        App("LINETYPE", "Linetypes", "lineweight", "linetypesDialog", ["LT", "LTYPE"]),
        App("LTSCALE", "Linetype scale", "lineweight", "ltscalePrompt", ["LTS"], immediate: false),
        App("PURGE", "Purge unused", "trash", "purge", ["PU"]),
        App("HELP", "Help", "help", "help", ["?"], needsDoc: false),
        App("SHORTCUTS", "Keyboard shortcuts", "keyboard", "shortcuts", [], needsDoc: false),
        App("QSELECT", "Quick select", "quick-select", "quickSelect", []),
        App("BLOCKS", "Blocks palette", "block-insert", "toggleBlocks", ["BLOCKSPALETTE"]),
        App("CLEANSCREEN", "Clean screen", "clean-screen", "toggleCleanScreen", ["CLEANSCREENON"]),
        App("GRID", "Grid display", "grid", "toggleSetting", [], args: "grid"),
    ];

    /// <summary>Build the name/alias -> command map.</summary>
    public static Dictionary<string, CommandDef> BuildRegistry()
    {
        var map = new Dictionary<string, CommandDef>();
        var all = CmdDraw.All.Concat(CmdModify.All).Concat(CmdAnnotate.All).Concat(CmdMisc.All).Concat(AppCommands);
        foreach (var c in all)
        {
            if (c == null || string.IsNullOrEmpty(c.Name) || c.Run == null) continue;
            map.TryAdd(c.Name, c);
            foreach (var a in c.Aliases)
                if (!map.ContainsKey(a)) map[a] = c;
        }
        return map;
    }

    /// <summary>Unique command list (for search and autocomplete).</summary>
    public static List<CommandDef> CommandList(Dictionary<string, CommandDef> map)
    {
        var seen = new HashSet<CommandDef>(ReferenceEqualityComparer.Instance);
        var list = new List<CommandDef>();
        foreach (var c in map.Values)
            if (seen.Add(c)) list.Add(c);
        return list;
    }
}
