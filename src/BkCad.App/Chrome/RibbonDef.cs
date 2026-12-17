// Ribbon layout ported from reference/everything/src/cad/src/ui/ribbon-def.js
// (AGPL-3.0-only). Variants keep their session choice, like the reference.

using BkCad.Editor.Commands;

namespace BkCad.App.Chrome;

internal sealed class RibbonVariant
{
    public string? Label;
    public string? Icon;
    public string? Cmd;
    public object? Args;
}

internal abstract class RibbonItem;

internal sealed class RibbonCmd : RibbonItem
{
    public required string Cmd;
    public string Size = "sm";
    public string? Label;
    public string? Icon;
    public object? Args;
    public bool IconOnly;
    public List<RibbonVariant>? Variants;
}

internal sealed class RibbonCombo : RibbonItem
{
    public required string Combo;
}

internal sealed class RibbonToggle : RibbonItem
{
    public required string Setting;
    public required string Label;
    public required string Icon;
}

internal sealed class RibbonRow : RibbonItem
{
    public List<RibbonCmd> Items = new();
}

internal sealed class RibbonTheme : RibbonItem;

internal sealed class RibbonMore
{
    public string? Cmd;
    public string? Label;
    public string? Icon;
    public object? Args;
}

internal sealed class RibbonPanel
{
    public required string Title;
    public bool Wide;
    public List<RibbonItem> Items = new();
    public List<RibbonMore>? More;
}

internal sealed class RibbonTab
{
    public required string Id;
    public required string Label;
    public bool Contextual;
    public List<RibbonPanel> Panels = new();
}

internal static class RibbonDef
{
    public const string HatchTabId = "hatch";

    public static readonly RibbonTab[] Tabs = [Home(), Insert(), Annotate(), View(), Manage(), Output()];

    private static RibbonCmd C(string cmd, string size = "sm", string? label = null, string? icon = null,
        object? args = null, bool iconOnly = false, List<RibbonVariant>? variants = null) => new()
        {
            Cmd = cmd, Size = size, Label = label, Icon = icon, Args = args, IconOnly = iconOnly, Variants = variants,
        };

    private static RibbonVariant V(string label, string? icon = null, string? cmd = null, object? args = null) =>
        new() { Label = label, Icon = icon, Cmd = cmd, Args = args };

    private static RibbonMore M(string cmd, string? label = null, string? icon = null) =>
        new() { Cmd = cmd, Label = label, Icon = icon };

    private static RibbonMore Where(string where) =>
        new() { Cmd = "DRAWORDER", Args = where, Icon = "draw-order",
                Label = where == "front" ? "Bring to front" : "Send to back" };

    private static RibbonTab Home() => new()
    {
        Id = "home",
        Label = "Home",
        Panels =
        [
            new RibbonPanel
            {
                Title = "Draw",
                Items =
                [
                    C("LINE", "lg"),
                    C("PLINE", "lg"),
                    C("CIRCLE", "lg", variants:
                    [
                        V("Center, Radius", "circle", args: "cr"),
                        V("Center, Diameter", "circle", args: "cd"),
                        V("2-Point", "circle-2p", args: "2p"),
                        V("3-Point", "circle-3p", args: "3p"),
                        V("Tan, Tan, Radius", "circle-ttr", args: "ttr"),
                    ]),
                    C("ARC", "lg", variants:
                    [
                        V("3-Point", "arc", args: null),
                        V("Start, Center, End", "arc-sce", args: "sce"),
                        V("Center, Start, End", "arc-cse", args: "cse"),
                        V("Start, End, Radius", "arc-ser", args: "ser"),
                    ]),
                    C("RECTANG", variants:
                    [
                        V("Rectangle", "rectangle", cmd: "RECTANG"),
                        V("Polygon", "polygon", cmd: "POLYGON"),
                    ]),
                    C("ELLIPSE", variants:
                    [
                        V("Center", "ellipse", args: "center"),
                        V("Axis, End", "ellipse", args: null),
                        V("Elliptical arc", "ellipse-arc", args: "arc"),
                    ]),
                    C("HATCH"),
                    C("SPLINE"),
                    C("XLINE"),
                    C("POINT"),
                ],
                More = [M("RAY"), M("POLYGON"), M("DONUT"), M("REVCLOUD")],
            },
            new RibbonPanel
            {
                Title = "Modify",
                Items =
                [
                    C("MOVE"),
                    C("COPY"),
                    C("STRETCH"),
                    C("ROTATE"),
                    C("MIRROR"),
                    C("SCALE"),
                    C("TRIM", variants:
                    [
                        V("Trim", "trim", cmd: "TRIM"),
                        V("Extend", "extend", cmd: "EXTEND"),
                    ]),
                    C("FILLET", variants:
                    [
                        V("Fillet", "fillet", cmd: "FILLET"),
                        V("Chamfer", "chamfer", cmd: "CHAMFER"),
                    ]),
                    C("ARRAYRECT", label: "Array", variants:
                    [
                        V("Rectangular array", "array-rect", cmd: "ARRAYRECT"),
                        V("Polar array", "array-polar", cmd: "ARRAYPOLAR"),
                    ]),
                    C("ERASE", iconOnly: true),
                    C("EXPLODE", iconOnly: true),
                    C("OFFSET", iconOnly: true),
                ],
                More =
                [
                    M("JOIN"), M("BREAK"), M("BREAKATPOINT"), M("LENGTHEN"), M("ALIGN"),
                    Where("front"), Where("back"),
                ],
            },
            new RibbonPanel
            {
                Title = "Annotation",
                Items =
                [
                    C("MTEXT", "lg", label: "Text", variants:
                    [
                        V("Multiline text", "mtext", cmd: "MTEXT"),
                        V("Single line text", "text", cmd: "TEXT"),
                    ]),
                    C("DIMLINEAR", "lg", label: "Dimension", variants:
                    [
                        V("Linear", "dim-linear", cmd: "DIMLINEAR"),
                        V("Aligned", "dim-aligned", cmd: "DIMALIGNED"),
                        V("Angular", "dim-angular", cmd: "DIMANGULAR"),
                        V("Radius", "dim-radius", cmd: "DIMRADIUS"),
                        V("Diameter", "dim-diameter", cmd: "DIMDIAMETER"),
                        V("Ordinate", "dim-ordinate", cmd: "DIMORDINATE"),
                    ]),
                    C("LEADER"),
                    C("DIMCONTINUE", label: "Continue"),
                    C("DIMBASELINE", label: "Baseline"),
                ],
            },
            new RibbonPanel
            {
                Title = "Layers",
                Wide = true,
                Items =
                [
                    C("LAYER", "lg", label: "Layer Properties"),
                    new RibbonCombo { Combo = "layer" },
                    new RibbonRow
                    {
                        Items =
                        [
                            C("LAYOFF", iconOnly: true),
                            C("LAYISO", iconOnly: true),
                            C("LAYFRZ", iconOnly: true),
                            C("LAYLCK", iconOnly: true),
                            C("LAYMCUR", label: "Make Current"),
                        ],
                    },
                    new RibbonRow
                    {
                        Items =
                        [
                            C("LAYON", iconOnly: true),
                            C("LAYUNISO", iconOnly: true),
                            C("LAYTHW", iconOnly: true),
                            C("LAYULK", iconOnly: true),
                            C("LAYMATCH", label: "Match Layer"),
                        ],
                    },
                ],
            },
            new RibbonPanel
            {
                Title = "Block",
                Items =
                [
                    C("INSERT", "lg", label: "Insert"),
                    C("BLOCK", label: "Create"),
                    C("BLOCKS", label: "Library"),
                ],
            },
            new RibbonPanel
            {
                Title = "Properties",
                Wide = true,
                Items =
                [
                    C("MATCHPROP", "lg", label: "Match Properties"),
                    new RibbonCombo { Combo = "color" },
                    new RibbonCombo { Combo = "linetype" },
                    new RibbonCombo { Combo = "lineweight" },
                ],
            },
            new RibbonPanel
            {
                Title = "Utilities",
                Items =
                [
                    C("DIST", "lg", label: "Measure", variants:
                    [
                        V("Distance", "measure-dist", cmd: "DIST"),
                        V("Area", "measure-area", cmd: "AREA"),
                        V("Point coordinates", "id-point", cmd: "ID"),
                        V("List", "list", cmd: "LIST"),
                    ]),
                    C("QSELECT", iconOnly: true),
                    C("SELECTALL", iconOnly: true),
                    C("SELECTSIMILAR", iconOnly: true),
                ],
            },
            new RibbonPanel
            {
                Title = "Clipboard",
                Items =
                [
                    C("PASTECLIP", "lg", label: "Paste"),
                    C("CUTCLIP", iconOnly: true),
                    C("COPYCLIP", iconOnly: true),
                    C("COPYBASE", iconOnly: true),
                ],
            },
        ],
    };

    private static RibbonTab Insert() => new()
    {
        Id = "insert",
        Label = "Insert",
        Panels =
        [
            new RibbonPanel
            {
                Title = "Block",
                Items =
                [
                    C("INSERT", "lg", label: "Insert"),
                    C("BLOCK", "lg", label: "Create Block"),
                    C("BLOCKS", "lg", label: "Block Library"),
                    C("EXPLODE", "lg"),
                ],
            },
            new RibbonPanel
            {
                Title = "Import",
                Items =
                [
                    C("IMPORT", "lg", label: "Import"),
                    C("PASTECLIP", "lg", label: "Paste"),
                ],
            },
        ],
    };

    private static RibbonTab Annotate() => new()
    {
        Id = "annotate",
        Label = "Annotate",
        Panels =
        [
            new RibbonPanel
            {
                Title = "Text",
                Wide = true,
                Items =
                [
                    C("MTEXT", "lg", label: "Multiline Text"),
                    C("TEXT", "lg", label: "Single Line"),
                    new RibbonCombo { Combo = "textStyle" },
                    new RibbonCombo { Combo = "textHeight" },
                ],
            },
            new RibbonPanel
            {
                Title = "Dimensions",
                Wide = true,
                Items =
                [
                    C("DIM", "lg", label: "Dimension"),
                    C("DIMLINEAR", label: "Linear"),
                    C("DIMALIGNED", label: "Aligned"),
                    C("DIMANGULAR", label: "Angular"),
                    C("DIMRADIUS", label: "Radius"),
                    C("DIMDIAMETER", label: "Diameter"),
                    C("DIMORDINATE", label: "Ordinate"),
                    C("DIMCONTINUE", label: "Continue"),
                    C("DIMBASELINE", label: "Baseline"),
                    new RibbonCombo { Combo = "dimStyle" },
                ],
            },
            new RibbonPanel
            {
                Title = "Leaders",
                Items = [C("LEADER", "lg", label: "Leader")],
            },
            new RibbonPanel
            {
                Title = "Styles",
                Items =
                [
                    C("STYLE", "lg", label: "Text Styles"),
                    C("DIMSTYLE", "lg", label: "Dimension Styles"),
                ],
            },
        ],
    };

    private static RibbonTab View() => new()
    {
        Id = "view",
        Label = "View",
        Panels =
        [
            new RibbonPanel
            {
                Title = "Navigate",
                Items =
                [
                    C("ZOOMEXTENTS", "lg", label: "Extents"),
                    C("ZOOM", "lg", label: "Window", args: new CmdMisc.ZoomArgs { Mode = "window" }),
                    C("PAN", "lg"),
                    C("ZOOM", label: "Zoom In", icon: "zoom-in", args: new CmdMisc.ZoomArgs { Mode = "in" }),
                    C("ZOOM", label: "Zoom Out", icon: "zoom-out", args: new CmdMisc.ZoomArgs { Mode = "out" }),
                    C("ZOOM", label: "Previous", icon: "zoom-prev", args: new CmdMisc.ZoomArgs { Mode = "previous" }),
                ],
            },
            new RibbonPanel
            {
                Title = "Palettes",
                Items =
                [
                    C("PROPERTIES", "lg"),
                    C("LAYER", "lg", label: "Layers"),
                    C("BLOCKS", "lg", label: "Blocks"),
                ],
            },
            new RibbonPanel
            {
                Title = "Display",
                Items =
                [
                    new RibbonToggle { Setting = "grid", Label = "Grid", Icon = "grid" },
                    new RibbonToggle { Setting = "lwDisplay", Label = "Lineweight", Icon = "lineweight" },
                    new RibbonToggle { Setting = "showUcs", Label = "Coordinate Icon", Icon = "ucs-icon" },
                    new RibbonToggle { Setting = "showCmdLine", Label = "Command Line", Icon = "cmd-line" },
                    C("REGEN", label: "Regenerate"),
                    C("CLEANSCREEN", label: "Clean Screen"),
                ],
            },
            new RibbonPanel
            {
                Title = "Interface",
                Items = [new RibbonTheme()],
            },
        ],
    };

    private static RibbonTab Manage() => new()
    {
        Id = "manage",
        Label = "Manage",
        Panels =
        [
            new RibbonPanel
            {
                Title = "Drawing Setup",
                Items =
                [
                    C("UNITS", "lg", label: "Units"),
                    C("LINETYPE", "lg", label: "Linetypes"),
                    C("STYLE", "lg", label: "Text Styles"),
                    C("DIMSTYLE", "lg", label: "Dim Styles"),
                ],
            },
            new RibbonPanel
            {
                Title = "Settings",
                Items =
                [
                    C("DSETTINGS", "lg", label: "Drafting"),
                    C("OPTIONS", "lg", label: "Options..."),
                    C("SHORTCUTS", "lg", label: "Shortcuts"),
                ],
            },
            new RibbonPanel
            {
                Title = "Cleanup",
                Items = [C("PURGE", "lg", label: "Purge")],
            },
        ],
    };

    private static RibbonTab Output() => new()
    {
        Id = "output",
        Label = "Output",
        Panels =
        [
            new RibbonPanel
            {
                Title = "Plot",
                Items = [C("PLOT", "lg", label: "Plot")],
            },
            new RibbonPanel
            {
                Title = "Export",
                Items =
                [
                    C("EXPORT", "lg", label: "Export"),
                    C("DWGOUT", "lg", label: "DWG"),
                    C("DXFOUT", "lg", label: "DXF"),
                ],
            },
        ],
    };
}
