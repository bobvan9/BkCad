// Title bar menus, quick access buttons and document state for the workspaces
// that share the parametric title bar layout (2D drafting, PDF, PIC). The 3D
// workspace supplies its own through ThreeDWorkspace.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.App.Paint;
using BkCad.App.Roam;
using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.Editor.Commands;
using SkiaSharp;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App;

public sealed partial class MainForm
{
    private bool ShowingThreeD => _threeDMode && _threeD is { Ready: true };

    (string Label, Func<List<MenuItem>> Items)[] ITitleHost.TitleMenus()
    {
        if (_pdfMode) return PdfTitleMenus();
        if (_paintMode) return PicTitleMenus();
        if (_mailMode) return MailTitleMenus();
        if (_erpMode) return ErpTitleMenus();
        if (_remoteMode) return RemoteTitleMenus();
        if (ShowingThreeD) return _threeD!.TitleMenus();
        return CadTitleMenus();
    }

    List<TitleQuick> ITitleHost.TitleQuick(float width)
    {
        if (_pdfMode) return PdfTitleQuick(width);
        if (_paintMode) return PicTitleQuick(width);
        if (_mailMode) return MailTitleQuick(width);
        if (_erpMode) return ErpTitleQuick(width);
        if (_remoteMode) return RemoteTitleQuick(width);
        if (ShowingThreeD) return ThreeDTitleQuick(width);
        return CadTitleQuick(width);
    }

    string ITitleHost.DocState
    {
        get
        {
            if (_pdfMode) return _pdfDirty ? "Edited" : _pdf.CurrentPath != null ? "Saved" : "";
            if (_paintMode) return _paintDirty ? "Edited" : _paint.FilePath != null ? "Saved" : "";
            if (_mailMode) return "";
            if (_erpMode) return "";
            if (_remoteMode) return "";
            if (ShowingThreeD) return _threeD!.Dirty ? "Edited" : _threeD.HasLocation ? "Saved" : "";
            if (_doc == null) return "";
            return _doc.Drawing.Modified ? "Edited" : _doc.Ed.File != null ? "Saved" : "";
        }
    }

    /// <summary>The active workspace's title menus as a flat list, for the command search box.</summary>
    internal List<(string Group, MenuItem Item)> FlattenTitleMenus()
    {
        var list = new List<(string Group, MenuItem Item)>();
        foreach (var (label, items) in ((ITitleHost)this).TitleMenus())
        {
            void Walk(IEnumerable<MenuItem> source, string group)
            {
                foreach (var it in source)
                {
                    if (it.Separator || it.Disabled || it.Action == null) continue;
                    if (it.Submenu != null)
                    {
                        Walk(it.Submenu, group);
                        continue;
                    }
                    list.Add((group, it));
                }
            }
            Walk(items(), label);
        }
        return list;
    }

    private static MenuItem Sep() => new() { Separator = true };

    private List<MenuItem> AppHelpItems() => new()
    {
        new() { Label = "Check for updates...", Icon = MenuIcon.FromName("refresh"), Action = () => RunAppCommand("CHECK_UPDATES") },
        new() { Label = "About BkCad", Icon = MenuIcon.FromName("info"), Action = () => RunAppCommand("ABOUT") },
    };

    // 2D drafting ------------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] CadTitleMenus() => new (string, Func<List<MenuItem>>)[]
    {
        ("File", () => new List<MenuItem>
        {
            CadItem("NEW"),
            new() { Label = "New window", Icon = MenuIcon.FromName("app-window"), Action = () => RunAppCommand("NEW_WINDOW") },
            CadItem("OPEN"),
            new() { Label = "Open sample drawing", Icon = MenuIcon.FromName("file-text"), Action = () => RunAppCommand("OPEN_SAMPLE") },
            Sep(),
            CadItem("SAVE", keys: _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.Save].Format()),
            CadItem("SAVEAS", keys: _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.SaveAs].Format()),
            Sep(),
            CadItem("IMPORT"),
            CadItem("EXPORT"),
            CadItem("DXFOUT"),
            CadItem("DWGOUT"),
            Sep(),
            CadItem("PLOT"),
            Sep(),
            CadItem("CLOSE"),
        }),
        ("Edit", () => new List<MenuItem>
        {
            CadHistoryItem(undo: true),
            CadHistoryItem(undo: false),
            Sep(),
            CadItem("CUTCLIP"),
            CadItem("COPYCLIP"),
            CadItem("COPYBASE"),
            CadItem("PASTECLIP"),
            CadItem("SELECTALL"),
            Sep(),
            CadItem("ERASE"),
        }),
        ("View", () => new List<MenuItem>
        {
            CadItem("ZOOMEXTENTS"),
            CadItem("ZOOM", "Zoom window", "zoom-window", new CmdMisc.ZoomArgs { Mode = "window" }),
            CadItem("ZOOM", "Zoom in", "zoom-in", new CmdMisc.ZoomArgs { Mode = "in" }),
            CadItem("ZOOM", "Zoom out", "zoom-out", new CmdMisc.ZoomArgs { Mode = "out" }),
            CadItem("ZOOM", "Previous view", "zoom-prev", new CmdMisc.ZoomArgs { Mode = "previous" }),
            Sep(),
            CadItem("PAN"),
            CadItem("REGEN"),
            Sep(),
            CadItem("PROPERTIES"),
            Sep(),
            CadToggle("Grid display", "grid", "grid", "F7"),
            CadToggle("Lineweight display", "lwDisplay", "lineweight", null),
            CadToggle("Coordinate Icon", "showUcs", "ucs-icon", null),
            CadToggle("Command Line", "showCmdLine", "cmd-line", "Ctrl+9"),
            CadItem("CLEANSCREEN"),
            Sep(),
            new()
            {
                Label = "Theme", Icon = MenuIcon.FromName("contrast"),
                Submenu = new List<MenuItem>
                {
                    new() { Label = "System", Icon = MenuIcon.FromName("contrast"), Radio = true, Checked = _themePref == BkCad.App.Chrome.ThemeMode.System, Action = () => SetThemeMode(BkCad.App.Chrome.ThemeMode.System) },
                    new() { Label = "Light", Icon = MenuIcon.FromName("sun"), Radio = true, Checked = _themePref == BkCad.App.Chrome.ThemeMode.Light, Action = () => SetThemeMode(BkCad.App.Chrome.ThemeMode.Light) },
                    new() { Label = "Dark", Icon = MenuIcon.FromName("moon"), Radio = true, Checked = _themePref == BkCad.App.Chrome.ThemeMode.Dark, Action = () => SetThemeMode(BkCad.App.Chrome.ThemeMode.Dark) },
                },
            },
        }),
        ("Draw", () => new List<MenuItem>
        {
            CadItem("LINE"),
            CadItem("PLINE"),
            CadSub("Circle", "circle", () => new List<MenuItem>
            {
                CadItem("CIRCLE", "Center, Radius", "circle", "cr"),
                CadItem("CIRCLE", "Center, Diameter", "circle", "cd"),
                CadItem("CIRCLE", "2-Point", "circle-2p", "2p"),
                CadItem("CIRCLE", "3-Point", "circle-3p", "3p"),
                CadItem("CIRCLE", "Tan, Tan, Radius", "circle-ttr", "ttr"),
            }),
            CadSub("Arc", "arc", () => new List<MenuItem>
            {
                CadItem("ARC", "3-Point", "arc", null),
                CadItem("ARC", "Start, Center, End", "arc-sce", "sce"),
                CadItem("ARC", "Center, Start, End", "arc-cse", "cse"),
                CadItem("ARC", "Start, End, Radius", "arc-ser", "ser"),
            }),
            CadItem("RECTANG"),
            CadItem("POLYGON"),
            CadSub("Ellipse", "ellipse", () => new List<MenuItem>
            {
                CadItem("ELLIPSE", "Center", "ellipse", "center"),
                CadItem("ELLIPSE", "Axis, End", "ellipse", null),
                CadItem("ELLIPSE", "Elliptical arc", "ellipse-arc", "arc"),
            }),
            CadItem("HATCH"),
            CadItem("SPLINE"),
            CadItem("XLINE"),
            CadItem("POINT"),
            Sep(),
            CadItem("RAY"),
            CadItem("DONUT"),
            CadItem("REVCLOUD"),
        }),
        ("Modify", () => new List<MenuItem>
        {
            CadItem("MOVE"),
            CadItem("COPY"),
            CadItem("STRETCH"),
            CadItem("ROTATE"),
            CadItem("MIRROR"),
            CadItem("SCALE"),
            CadItem("TRIM"),
            CadItem("EXTEND"),
            CadItem("FILLET"),
            CadItem("CHAMFER"),
            CadSub("Array", "array-rect", () => new List<MenuItem>
            {
                CadItem("ARRAYRECT", "Rectangular array", "array-rect"),
                CadItem("ARRAYPOLAR", "Polar array", "array-polar"),
            }),
            CadItem("EXPLODE"),
            CadItem("OFFSET"),
            Sep(),
            CadItem("JOIN"),
            CadItem("BREAK"),
            CadItem("BREAKATPOINT"),
            CadItem("LENGTHEN"),
            CadItem("ALIGN"),
            Sep(),
            CadItem("MATCHPROP", "Match Properties"),
            Sep(),
            CadItem("DRAWORDER", "Bring to front", "draw-order", "front"),
            CadItem("DRAWORDER", "Send to back", "draw-order", "back"),
        }),
        ("Layer", () => new List<MenuItem>
        {
            CadItem("LAYER", "Layer Properties", "layer-props"),
            Sep(),
            CadItem("LAYOFF"),
            CadItem("LAYISO"),
            CadItem("LAYFRZ"),
            CadItem("LAYLCK"),
            CadItem("LAYMCUR", "Make Current"),
            Sep(),
            CadItem("LAYON"),
            CadItem("LAYUNISO"),
            CadItem("LAYTHW"),
            CadItem("LAYULK"),
            CadItem("LAYMATCH", "Match Layer"),
        }),
        ("Insert", () => new List<MenuItem>
        {
            CadItem("INSERT", "Insert"),
            CadItem("BLOCK", "Create Block"),
            CadItem("BLOCKS", "Block Library"),
        }),
        ("Annotate", () => new List<MenuItem>
        {
            CadItem("MTEXT", "Multiline Text"),
            CadItem("TEXT", "Single Line"),
            Sep(),
            CadItem("DIM", "Dimension"),
            CadItem("DIMLINEAR", "Linear"),
            CadItem("DIMALIGNED", "Aligned"),
            CadItem("DIMANGULAR", "Angular"),
            CadItem("DIMRADIUS", "Radius"),
            CadItem("DIMDIAMETER", "Diameter"),
            CadItem("DIMORDINATE", "Ordinate"),
            CadItem("DIMCONTINUE", "Continue"),
            CadItem("DIMBASELINE", "Baseline"),
            Sep(),
            CadItem("LEADER", "Leader"),
            Sep(),
            CadItem("STYLE", "Text Styles"),
            CadItem("DIMSTYLE", "Dimension Styles"),
        }),
        ("Tools", () =>
        {
            var items = new List<MenuItem>
            {
                CadItem("UNITS"),
                CadItem("DSETTINGS"),
                Sep(),
                CadItem("LINETYPE"),
                CadItem("LTSCALE"),
                Sep(),
                CadSub("Measure", "measure-dist", () => new List<MenuItem>
                {
                    CadItem("DIST", "Distance", "measure-dist"),
                    CadItem("AREA", "Area", "measure-area"),
                    CadItem("ID", "Point coordinates", "id-point"),
                    CadItem("LIST", "List", "list"),
                }),
                CadItem("QSELECT"),
                CadItem("SELECTSIMILAR", "Select similar"),
                Sep(),
                CadItem("PURGE"),
                Sep(),
            };
            items.AddRange(RoamConfigItems());
            items.Add(Sep());
            items.Add(CadItem("OPTIONS"));
            return items;
        }),
        ("Help", () => new List<MenuItem>
        {
            CadItem("SHORTCUTS"),
            CadItem("HELP", keys: "F1"),
            Sep(),
            new() { Label = "Check for updates...", Icon = MenuIcon.FromName("refresh"), Action = () => RunAppCommand("CHECK_UPDATES") },
            new() { Label = "About BkCad", Icon = MenuIcon.FromName("info"), Action = () => RunAppCommand("ABOUT") },
            new() { Label = "Source code on GitHub", Icon = MenuIcon.FromName("github"), Action = () => AppInfo.OpenUrl(AppInfo.RepoUrl) },
        }),
    };

    private static MenuItem CadSub(string label, string icon, Func<List<MenuItem>> items) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Submenu = items(),
    };

    private MenuItem CadItem(string cmd, string? label = null, string? icon = null, object? args = null,
        string? keys = null, bool enabled = true)
    {
        var def = _editor.Find(cmd);
        var avail = enabled && def != null && (!def.NeedsDoc || _doc != null);
        return new MenuItem
        {
            Label = label ?? def?.Label ?? cmd,
            Icon = MenuIcon.FromName(icon ?? def?.Icon ?? "file"),
            Shortcut = keys ?? CadShortcut(cmd),
            Disabled = !avail,
            Action = () => RunNamedCommand(cmd, args),
        };
    }

    private string? CadShortcut(string cmd) => cmd switch
    {
        "UNDO" => _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.Undo].Format(),
        "REDO" => _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.Redo].Format(),
        "SAVE" => _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.Save].Format(),
        "SAVEAS" => _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.SaveAs].Format(),
        _ => RibbonControl.Shortcut(cmd),
    };

    public string? ShortcutFor(string cmd) => CadShortcut(cmd);

    private MenuItem CadHistoryItem(bool undo)
    {
        var d = _doc?.Drawing;
        var label = undo
            ? d is { CanUndo: true } ? Loc.F("Undo {0}", Loc.T(d.UndoLabel!)) : Loc.T("Undo")
            : d is { CanRedo: true } ? Loc.F("Redo {0}", Loc.T(d.RedoLabel!)) : Loc.T("Redo");
        return new MenuItem
        {
            Label = label,
            Icon = MenuIcon.FromName(undo ? "undo" : "redo"),
            Shortcut = undo
                ? _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.Undo].Format()
                : _shortcuts[ModuleKind.TwoD][ModuleShortcutAction.Redo].Format(),
            Disabled = undo ? !(d?.CanUndo ?? false) : !(d?.CanRedo ?? false),
            Action = undo ? Undo : Redo,
        };
    }

    private MenuItem CadToggle(string label, string setting, string icon, string? keys) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Shortcut = keys,
        Checked = GetToggle(setting),
        Action = () => ToggleSetting(setting),
    };

    private List<TitleQuick> CadTitleQuick(float width)
    {
        var d = _doc?.Drawing;
        var hasDoc = _doc != null;
        var twoD = _shortcuts[ModuleKind.TwoD];
        var items = new List<TitleQuick>
        {
            CadQuick("NEW", "file-plus", "New drawing", "Ctrl+N"),
            CadQuick("OPEN", "folder-open", "Open", "Ctrl+O"),
            CadQuick("CLOSE", "x", "Close drawing", null, enabled: hasDoc),
            CadQuick("SAVE", "save", "Save", twoD[ModuleShortcutAction.Save].Format(), enabled: hasDoc),
            TitleQuick.Sep(),
            new("UNDO", "undo", "Undo", twoD[ModuleShortcutAction.Undo].Format(), d?.CanUndo == true, Undo),
            new("REDO", "redo", "Redo", twoD[ModuleShortcutAction.Redo].Format(), d?.CanRedo == true, Redo),
            TitleQuick.Sep(),
            CadQuick("PLOT", "printer", "Plot", "Ctrl+P", enabled: hasDoc),
        };
        return items;
    }

    private TitleQuick CadQuick(string cmd, string icon, string label, string? keys, bool enabled = true)
    {
        var def = _editor.Find(cmd);
        var on = enabled && def != null && (!def.NeedsDoc || _doc != null);
        return new TitleQuick(cmd, icon, label, keys, on, () => RunNamedCommand(cmd));
    }

    // 3D ---------------------------------------------------------------------

    private List<TitleQuick> ThreeDTitleQuick(float width)
    {
        var cmds = _threeD!.Commands;
        var items = new List<TitleQuick>();
        void Add(string id)
        {
            var c = cmds.Get(id);
            if (c == null) return;
            var keys = c.Shortcut == null ? null : ThreeDCommandRegistry.FormatShortcut(c.Shortcut);
            var enabled = cmds.IsEnabled(id);
            var pressed = enabled && c.Checked != null && cmds.IsChecked(id);
            items.Add(new TitleQuick(id, c.Icon ?? ThreeDWorkspace.ThreeDIcon("settings"), c.Label, keys, enabled,
                () => { if (cmds.IsEnabled(id)) cmds.Run(id); }, pressed, c.Description));
        }
        Add("open");
        Add("closePart");
        Add("save");
        items.Add(TitleQuick.Sep());
        Add("undo");
        Add("redo");
        items.Add(TitleQuick.Sep());
        Add("rebuild");
        return items;
    }

    // PDF --------------------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] PdfTitleMenus()
    {
        var menus = new List<(string Label, Func<List<MenuItem>> Items)>
        {
            ("File", () =>
            {
                var items = new List<MenuItem>();
                // A PDF just opened shows its pure viewing page: no save until Edit brings the tools.
                if (_pdf.Viewing)
                {
                    items.Add(PdfItem("open", "Open", "folder-open"));
                    items.Add(PdfItem("dimension-recognize", "Recognize dimensions…", "search"));
                    items.Add(Sep());
                    items.Add(PdfItem("print", "Print", "printer"));
                }
                else
                {
                    items.Add(PdfItem("open", "Open…", "folder-open"));
                    items.Add(PdfItem("new", "New blank PDF", "file-plus"));
                    items.Add(Sep());
                    items.Add(PdfItem("save", "Save", "save"));
                    items.Add(PdfItem("save-as", "Save as…", "save-all"));
                    items.Add(PdfItem("save-copy", "Save a copy…", "copy-clip"));
                    items.Add(Sep());
                    items.Add(PdfItem("print", "Print…", "printer"));
                    items.Add(PdfItem("export", "Export a PDF", "download"));
                    items.Add(PdfItem("dimension-recognize", "Recognize dimensions…", "search"));
                }
                items.Add(Sep());
                items.Add(new() { Label = "Close PDF", Icon = MenuIcon.FromName("x"), Action = () => RunAppCommand("CLOSE") });
                return items;
            }),
        };
        if (!_pdf.Viewing)
        {
            menus.Add(("Edit", () => new List<MenuItem>
            {
                PdfItem("undo", "Undo", "undo", _pdf.CanUndo),
                PdfItem("redo", "Redo", "redo", _pdf.CanRedo),
                Sep(),
                PdfItem("tool-text", "Add text", "type"),
                PdfItem("edit-content", "Edit text and images", "pencil"),
                PdfItem("add-image", "Add image", "image"),
                PdfItem("crop-pages-home", "Crop pages", "crop"),
                PdfItem("add-link-home", "Add link", "share"),
                Sep(),
                PdfItem("tool-highlight", "Highlight", "highlighter"),
                PdfItem("tool-ink", "Drawing", "pencil"),
                PdfItem("tool-shape", "Shape", "square"),
                PdfItem("tool-note", "Note", "file-text"),
                PdfItem("tool-hand", "Hand", "pan"),
                PdfItem("tool-select", "Select", "select-all"),
                PdfItem("tool-textbox-home", "Add text comment", "type"),
                Sep(),
                PdfItem("select-all", "Select all text", "select-all"),
                PdfItem("goto", "Go to page…", "hash"),
                PdfItem("find", "Find in PDF", "search"),
            }));
            menus.Add(("Comment", () => new List<MenuItem>
            {
                PdfSub("Comment", "highlighter", () => new List<MenuItem>
                {
                    PdfItem("comment-note", "Sticky note", "file-text"),
                    PdfItem("comment-highlight", "Highlight text", "highlighter"),
                    PdfItem("comment-pencil", "Pencil", "pencil"),
                    PdfItem("comment-underline", "Underline text", "type"),
                    PdfItem("comment-strike", "Strike through text", "type"),
                    PdfItem("comment-textbox", "Add text comment", "type"),
                    PdfItem("comment-callout", "Callout", "file-text"),
                    PdfItem("comment-shapes", "Shapes", "square"),
                    PdfItem("comment-stamp", "Add stamp…", "image"),
                }),
                PdfSub("Share comments", "share", () => new List<MenuItem>
                {
                    PdfItem("comments-export", "Export comments (XFDF)", "download"),
                    PdfItem("comments-summary", "Comment summary", "file-text"),
                    PdfItem("comments-import", "Import comments…", "upload"),
                }),
                PdfSub("Measure", "measure-dist", () => new List<MenuItem>
                {
                    PdfItem("measure-distance", "Distance", "measure-dist"),
                    PdfItem("measure-perimeter", "Perimeter", "measure-dist"),
                    PdfItem("measure-area", "Area", "measure-area"),
                }),
                PdfSub("Redact", "eye-off", () => new List<MenuItem>
                {
                    PdfItem("redact-mark", "Redact text and images", "eye-off"),
                    PdfItem("redact-apply", "Apply redactions…", "check"),
                    PdfItem("redact-find", "Find text and redact…", "search"),
                    PdfItem("redact-pages", "Redact pages…", "file-text"),
                    PdfItem("redact-props", "Redaction properties…", "settings"),
                    PdfItem("redact-sanitize", "Remove hidden information…", "trash"),
                }),
            }));
            menus.Add(("Insert", () => new List<MenuItem>
            {
                PdfSub("Content", "type", () => new List<MenuItem>
                {
                    PdfItem("insert-text", "Add text", "type"),
                    PdfItem("insert-image", "Add image", "image"),
                    PdfItem("insert-signature", "Add signature…", "pencil"),
                    PdfItem("insert-stamp", "Add stamp…", "image"),
                    PdfItem("insert-link", "Add link", "share"),
                    PdfItem("insert-note", "Note", "file-text"),
                }),
                PdfSub("Page design", "file-text", () => new List<MenuItem>
                {
                    PdfItem("page-header-footer", "Header and footer…", "file-text"),
                    PdfItem("page-watermark", "Watermark…", "droplet"),
                    PdfItem("page-numbers", "Page numbers…", "hash"),
                    PdfItem("page-bates", "Bates numbering…", "list"),
                    PdfItem("page-remove-hf", "Remove headers and footers", "x"),
                    PdfItem("page-remove-wm", "Remove watermarks", "x"),
                }),
                PdfSub("Pages", "file-plus", () => new List<MenuItem>
                {
                    PdfItem("page-blank", "Insert blank page after", "file-plus"),
                    PdfItem("page-insert", "Insert pages from PDF…", "download"),
                    PdfItem("page-duplicate", "Duplicate page", "copy"),
                    PdfItem("page-pictures", "Insert pictures as pages…", "images"),
                    PdfItem("page-extract", "Extract pages…", "download"),
                    PdfItem("page-combine", "Combine files", "layers"),
                }),
            }));
            menus.Add(("Page", () => new List<MenuItem>
            {
                PdfSub("Organize", "layers", () => new List<MenuItem>
                {
                    PdfItem("organize-insert", "Insert", "file-plus"),
                    PdfItem("organize-duplicate", "Duplicate pages", "copy"),
                    PdfItem("organize-extract", "Extract pages", "download"),
                    PdfItem("rotate-cw", "Rotate clockwise", "rotate-cw"),
                    PdfItem("rotate-ccw", "Rotate counterclockwise", "rotate-ccw"),
                    PdfItem("delete-page", "Delete pages", "trash"),
                    PdfItem("move-earlier", "Move pages earlier", "chevron-up"),
                    PdfItem("move-later", "Move pages later", "chevron-down"),
                }),
                PdfSub("All pages", "rotate-cw", () => new List<MenuItem>
                {
                    PdfItem("rotate-all-cw", "Rotate all pages clockwise", "rotate-cw"),
                    PdfItem("rotate-all-ccw", "Rotate all pages counterclockwise", "rotate-ccw"),
                }),
                PdfSub("Crop & bookmark", "crop", () => new List<MenuItem>
                {
                    PdfItem("crop-pages", "Crop pages", "crop"),
                    PdfItem("remove-crop", "Remove crop", "expand"),
                    PdfItem("add-bookmark", "Add bookmark for this page…", "star"),
                    PdfItem("page-download-image", "Download page as image", "image"),
                }),
                PdfSub("Process", "settings", () => new List<MenuItem>
                {
                    PdfItem("compress-pdf", "Compress a PDF", "minimize"),
                    PdfItem("compare-files", "Compare files", "copy"),
                    PdfItem("split-pdf", "Split a PDF", "cut"),
                    PdfItem("batch-process", "Batch process", "layers"),
                    PdfItem("doc-details", "Document details…", "info"),
                }),
            }));
        }
        menus.Add(("View", () =>
        {
            var items = new List<MenuItem>
            {
                PdfItem("zoom-in", "Zoom in", "zoom-in"),
                PdfItem("zoom-out", "Zoom out", "zoom-out"),
                Sep(),
                PdfItem("fit-width", "Fit width", "zoom-extents"),
                PdfItem("fit-page", "Fit page", "maximize"),
                PdfItem("actual-size", "Actual size", "expand"),
            };
            if (!_pdf.Viewing)
            {
                items.Add(Sep());
                items.Add(PdfItem("display-continuous", "Scrolling", "panel-left"));
                items.Add(PdfItem("display-single", "Single page", "file-text"));
                items.Add(PdfItem("display-two-continuous", "Two-page scrolling", "layers"));
                items.Add(PdfItem("display-two", "Two-page", "square"));
                items.Add(PdfItem("show-cover", "Show cover page", "file-text"));
            }
            items.Add(Sep());
            items.Add(PdfItem("fullscreen", "Full screen mode", "maximize"));
            items.Add(PdfReadModeItem());
            items.Add(PdfItem("dark-pages", "Dark page colors", "moon"));
            if (!_pdf.Viewing)
            {
                items.Add(Sep());
                items.Add(PdfItem("pages-panel", "Pages panel", "panel-left"));
                items.Add(PdfItem("outline-panel", "Outline panel", "list"));
                items.Add(PdfItem("comments-panel", "Comments panel", "highlighter"));
                items.Add(Sep());
                items.Add(PdfItem("read-aloud", "Read out loud", "send"));
                items.Add(PdfItem("appearance", "Appearance and account…", "settings"));
            }
            return items;
        }));
        if (!_pdf.Viewing)
        {
            menus.Add(("Forms", () => new List<MenuItem>
            {
                PdfSub("Fill & Sign", "pencil", () => new List<MenuItem>
                {
                    PdfItem("fill-forms", "Fill in form fields…", "file-text"),
                    PdfItem("fill-signature", "Add signature…", "pencil"),
                    PdfItem("fill-text", "Add text", "type"),
                    PdfItem("fill-check", "Check mark or cross", "check"),
                }),
                PdfSub("Prepare a form", "file-text", () => new List<MenuItem>
                {
                    PdfItem("field-text", "Text field", "type"),
                    PdfItem("field-checkbox", "Check box", "check"),
                    PdfItem("field-radio", "Radio button", "ring"),
                    PdfItem("field-dropdown", "Dropdown", "chevron-down"),
                    PdfItem("field-listbox", "List box", "list"),
                    PdfItem("field-date", "Date field", "clock"),
                    PdfItem("field-button", "Button", "square"),
                    PdfItem("field-signature", "Signature field", "pencil"),
                    PdfItem("detect-fields", "Detect form fields…", "search"),
                    PdfItem("tab-rows", "Tab order: by rows", "list"),
                    PdfItem("tab-cols", "Tab order: by columns", "list"),
                }),
            }));
            menus.Add(("Protect", () => new List<MenuItem>
            {
                PdfSub("Password", "lock", () => new List<MenuItem>
                {
                    PdfItem("protect-password", "Protect with password…", "lock"),
                    PdfItem("remove-password", "Remove password", "unlock"),
                    PdfItem("flatten", "Flatten…", "layers"),
                    PdfItem("protect-details", "Document details…", "info"),
                }),
                PdfSub("PDF standards", "shield", () => new List<MenuItem>
                {
                    PdfItem("check-pdfa", "Check compliance…", "shield"),
                    PdfItem("convert-pdfa", "Save as PDF/A…", "save"),
                }),
                PdfSub("Accessibility", "help", () => new List<MenuItem>
                {
                    PdfItem("a11y-check", "Accessibility check", "check"),
                    PdfItem("a11y-tags", "Autotag document", "file-text"),
                    PdfItem("a11y-title", "Set the document title…", "type"),
                    PdfItem("a11y-language", "Set the document language…", "languages"),
                    PdfItem("a11y-alt-text", "Add alternate text…", "image"),
                    PdfItem("a11y-field-desc", "Describe form fields…", "list"),
                    PdfItem("a11y-tab-order", "Set tab order", "list"),
                    PdfItem("a11y-bookmarks", "Add bookmarks from headings", "star"),
                }),
            }));
        }
        menus.Add(("Tools", () =>
        {
            var items = RoamConfigItems();
            items.Add(Sep());
            items.Add(OptionsItem());
            return items;
        }));
        menus.Add(("Help", () => AppHelpItems()));
        return menus.ToArray();
    }

    private static MenuItem PdfSub(string label, string icon, Func<List<MenuItem>> items) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Submenu = items(),
    };

    private MenuItem PdfReadModeItem()
    {
        var item = PdfItem("read-mode", "Read mode", "eye");
        item.Checked = _pdf.Viewing;
        return item;
    }

    private MenuItem PdfItem(string command, string label, string icon, bool enabled = true) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Disabled = !enabled,
        Action = () => _pdf.RunCommand(command),
    };

    private MenuItem OptionsItem() => new()
    {
        Label = "Options...", Icon = MenuIcon.FromName("settings"), Action = ShowOptions,
    };

    internal List<MenuItem> RoamConfigItems()
    {
        var connected = ErpSessionUi.Connected;
        return new()
        {
            new() { Label = "Upload local config to cloud", Icon = MenuIcon.FromName("upload"), Disabled = !connected, Hint = connected ? null : ErpSessionUi.RoamHint, Action = () => RunRoamManualAsync(upload: true) },
            new() { Label = "Download cloud config", Icon = MenuIcon.FromName("download"), Disabled = !connected, Hint = connected ? null : ErpSessionUi.RoamHint, Action = () => RunRoamManualAsync(upload: false) },
            new() { Label = "Get WireGuard config for this PC", Icon = MenuIcon.FromName("shield"), Disabled = !connected, Hint = connected ? null : ErpSessionUi.WireGuardHint, Action = RunWireGuardProvisionAsync },
            new() { Label = "Reconnect BkCad WireGuard tunnel", Icon = MenuIcon.FromName("refresh"), Action = () => RunWireGuardTunnelAsync(connect: true) },
            new() { Label = "Disconnect BkCad WireGuard tunnel", Icon = MenuIcon.FromName("log-out"), Action = () => RunWireGuardTunnelAsync(connect: false) },
        };
    }

    private void ShowOptions() => ShowSettingsDialog();
    void ITitleHost.ShowOptions() => ShowOptions();

    private List<TitleQuick> PdfTitleQuick(float width)
    {
        var items = new List<TitleQuick>
        {
            new("OPEN", "folder-open", "Open", null, true, () => RunAppCommand("OPEN")),
            new("CLOSE", "x", "Close PDF", null, true, () => RunAppCommand("CLOSE")),
        };
        if (!_pdf.Viewing)
        {
            items.Add(new("SAVE", "save", "Save", null, true, () => RunAppCommand("SAVE")));
            items.Add(TitleQuick.Sep());
            items.Add(new("UNDO", "undo", "Undo", null, _pdf.CanUndo, () => _pdf.RunCommand("undo")));
            items.Add(new("REDO", "redo", "Redo", null, _pdf.CanRedo, () => _pdf.RunCommand("redo")));
        }
        return items;
    }

    // PIC (pictures) ---------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] PicTitleMenus()
    {
        var menus = new List<(string Label, Func<List<MenuItem>> Items)>
        {
            ("File", () =>
            {
                var items = new List<MenuItem>();
                if (!_paint.Viewing)
                {
                    items.Add(PicItem("New picture", "file-plus", () => _paint.NewPicture()));
                    items.Add(PicItem("Open picture...", "folder-open", () => _paint.OpenPicture()));
                    items.Add(Sep());
                    items.Add(PicItem("Save picture", "save", () => _paint.Save(), _paint.HasDocument,
                        _shortcuts[ModuleKind.Pic][ModuleShortcutAction.Save].Format()));
                    items.Add(PicItem("Save picture as...", "save-all", () => _paint.SaveAs(), _paint.HasDocument,
                        _shortcuts[ModuleKind.Pic][ModuleShortcutAction.SaveAs].Format()));
                    items.Add(PicItem("Export picture...", "download", () => _paint.ExportPicture(), _paint.HasDocument));
                    items.Add(Sep());
                    items.Add(PicItem("Merge pictures...", "layers", () => _paint.MergePictures()));
                    items.Add(PicItem("Batch compress...", "images", () => _paint.BatchCompress()));
                }
                else
                {
                    // A picture just opened shows its pure viewing page: no save until Edit brings the tools.
                    items.Add(PicItem("Open picture...", "folder-open", () => _paint.OpenPicture()));
                    items.Add(PicItem("Paste from clipboard", "paste", _paint.PasteFromClipboard));
                }
                items.Add(Sep());
                items.Add(new() { Label = "Close picture", Icon = MenuIcon.FromName("x"), Disabled = !_paint.HasDocument, Action = () => RunAppCommand("CLOSE") });
                return items;
            }),
        };
        if (!_paint.Viewing)
        {
            menus.Add(("Edit", () => new List<MenuItem>
            {
                PicItem("Undo", "undo", _paint.Undo, _paint.CanUndo,
                    _shortcuts[ModuleKind.Pic][ModuleShortcutAction.Undo].Format()),
                PicItem("Redo", "redo", _paint.Redo, _paint.CanRedo,
                    _shortcuts[ModuleKind.Pic][ModuleShortcutAction.Redo].Format()),
                Sep(),
                PicItem("Copy", "copy", _paint.CopyToClipboard, _paint.HasDocument),
                PicItem("Paste", "paste", _paint.PasteFromClipboard),
                Sep(),
                PicItem("Rotate left 90°", "rotate-ccw", () => _paint.Rotate(-1), _paint.HasDocument),
                PicItem("Rotate right 90°", "rotate-cw", () => _paint.Rotate(1), _paint.HasDocument),
                PicItem("Rotate by angle...", "rotate", _paint.RotateByAngle, _paint.HasDocument),
                PicItem("Flip horizontal", "flip-horizontal", () => _paint.Flip(true), _paint.HasDocument),
                PicItem("Flip vertical", "flip-vertical", () => _paint.Flip(false), _paint.HasDocument),
                Sep(),
                PicItem("Resize picture...", "scale", _paint.ResizePicture, _paint.HasDocument),
            }));
        }
        menus.Add(("View", () => new List<MenuItem>
        {
            PicItem("Zoom in", "zoom-in", _paint.ZoomIn, _paint.HasDocument),
            PicItem("Zoom out", "zoom-out", _paint.ZoomOut, _paint.HasDocument),
            Sep(),
            PicItem("Fit to window", "maximize", _paint.FitToWindow, _paint.HasDocument),
            PicItem("Actual size", "expand", _paint.ActualSize, _paint.HasDocument),
            Sep(),
            PicViewModeItem(),
        }));
        menus.Add(("Tools", () =>
        {
            var items = new List<MenuItem>();
            if (!_paint.Viewing)
            {
                items.AddRange(PicToolItems());
                items.Add(Sep());
                items.Add(PicSub("Colors", "palette", PicColorItems));
                items.Add(PicSub("Stroke width", "ruler", PicStrokeWidthItems));
                items.Add(Sep());
                var shapes = _paint.Tool is PaintTool.Rect or PaintTool.Ellipse;
                items.Add(new MenuItem
                {
                    Label = "Fill shapes", Icon = MenuIcon.FromName("square"), Checked = shapes && _paint.FillShapes,
                    Disabled = !shapes, Action = _paint.ToggleFillShapes,
                });
                items.Add(Sep());
            }
            items.AddRange(RoamConfigItems());
            items.Add(Sep());
            items.Add(OptionsItem());
            return items;
        }));
        menus.Add(("Help", AppHelpItems));
        return menus.ToArray();
    }

    private MenuItem PicViewModeItem()
    {
        var item = PicItem("View mode", "eye", () => _paint.SetViewing(!_paint.Viewing), _paint.HasDocument);
        item.Checked = _paint.Viewing;
        return item;
    }

    private List<MenuItem> PicToolItems()
    {
        var ws = _paint;
        var list = new List<MenuItem>();
        void Tool(PaintTool tool, string label, string icon) => list.Add(new MenuItem
        {
            Label = label, Icon = MenuIcon.FromName(icon), Radio = true,
            Checked = ws.Tool == tool, Action = () => ws.SetTool(tool),
        });
        Tool(PaintTool.Pen, "Brush", "pencil");
        Tool(PaintTool.Eraser, "Eraser", "erase");
        Tool(PaintTool.Fill, "Fill", "paint-bucket");
        Tool(PaintTool.Picker, "Color picker", "pipette");
        Tool(PaintTool.Line, "Line", "diagonal");
        Tool(PaintTool.Arrow, "Arrow", "arrow-up-right");
        Tool(PaintTool.Rect, "Rectangle", "square");
        Tool(PaintTool.Ellipse, "Ellipse", "ring");
        Tool(PaintTool.Text, "Text", "type");
        Tool(PaintTool.Highlight, "Highlight", "highlighter");
        Tool(PaintTool.Number, "Number", "hash");
        Tool(PaintTool.Mosaic, "Mosaic", "grid-3x3");
        Tool(PaintTool.Blur, "Blur", "droplet");
        Tool(PaintTool.Copy, "Copy", "copy");
        Tool(PaintTool.Cut, "Cut", "cut");
        Tool(PaintTool.Crop, "Crop", "crop");
        return list;
    }

    private static readonly int[] PicWidths = { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32 };

    private static MenuItem PicSub(string label, string icon, Func<List<MenuItem>> items) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Submenu = items(),
    };

    private List<MenuItem> PicColorItems()
    {
        var ws = _paint;
        var list = new List<MenuItem>
        {
            new() { Label = "Current color", Icon = MenuIcon.FromName("palette"), Action = PickPicColor },
            Sep(),
        };
        for (var i = 0; i < PaintWorkspace.Palette.Length; i++)
        {
            var c = PaintWorkspace.Palette[i];
            list.Add(new MenuItem
            {
                Label = "Color: " + PaintWorkspace.PaletteNames[i],
                Radio = true,
                Checked = ws.Color.Alpha == 255 && ws.Color.Red == c.Red && ws.Color.Green == c.Green && ws.Color.Blue == c.Blue,
                Action = () => ws.SetColor(c),
            });
        }
        list.Add(Sep());
        list.Add(new MenuItem { Label = "More colors...", Icon = MenuIcon.FromName("palette"), Action = PickPicColor });
        return list;
    }

    private List<MenuItem> PicStrokeWidthItems()
    {
        var ws = _paint;
        var list = new List<MenuItem>();
        foreach (var width in PicWidths)
        {
            var w = width;
            list.Add(new MenuItem
            {
                Label = string.Format(CultureInfo.InvariantCulture, "{0} px", w),
                Radio = true,
                Checked = Math.Abs(ws.StrokeWidth - w) < 0.01f,
                Action = () => ws.SetStrokeWidth(w),
            });
        }
        return list;
    }

    private void PickPicColor()
    {
        Tooltips.Hide();
        var c = _paint.Color;
        var picked = ColorPickerDialog.Pick(_paint.FindForm(), Color.FromArgb(255, c.Red, c.Green, c.Blue));
        if (picked is { } col)
            _paint.SetColor(new SKColor(col.R, col.G, col.B, 255));
    }

    private static MenuItem PicItem(string label, string icon, Action action, bool enabled = true,
        string? shortcut = null) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Shortcut = shortcut,
        Disabled = !enabled,
        Action = action,
    };

    private List<TitleQuick> PicTitleQuick(float width)
    {
        var items = new List<TitleQuick>
        {
            new("OPEN", "folder-open", "Open picture...", null, true, () => RunAppCommand("OPEN")),
            new("CLOSE", "x", "Close picture", null, _paint.HasDocument, () => RunAppCommand("CLOSE")),
        };
        if (!_paint.Viewing)
        {
            items.Add(new("SAVE", "save", "Save picture", null, _paint.HasDocument, () => RunAppCommand("SAVE")));
            items.Add(TitleQuick.Sep());
            items.Add(new("UNDO", "undo", "Undo", null, _paint.CanUndo, _paint.Undo));
            items.Add(new("REDO", "redo", "Redo", null, _paint.CanRedo, _paint.Redo));
        }
        return items;
    }

    // MAIL -------------------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] MailTitleMenus() => new (string, Func<List<MenuItem>>)[]
    {
        ("File", () => new List<MenuItem>
        {
            MailCommandItem("Compose", "pencil", "compose", enabled: _mail.CanCompose),
            MailCommandItem("Refresh", "refresh", "refresh"),
            Sep(),
            new() { Label = "Account settings...", Icon = MenuIcon.FromName("user"), Action = OpenMailAccountSettings },
        }),
        ("Edit", () => new List<MenuItem>
        {
            MailCommandItem("Reply", "reply", "reply", enabled: _mail.CanReply),
            MailCommandItem("Reply all", "reply-all", "replyAll", enabled: _mail.CanReplyAll),
            MailCommandItem("Forward", "forward", "forward", enabled: _mail.CanForward),
            Sep(),
            MailCommandItem("Select all on this page", "select-all", "selectAll", enabled: _mail.CanSelectAll),
            MailCommandItem("Clear selection", "x", "clearSelection", enabled: _mail.HasSelection),
            MailCommandItem("Mark all as read", "check", "markAllRead", enabled: _mail.CanMarkAllRead),
        }),
        ("Tools", () =>
        {
            var items = RoamConfigItems();
            items.Add(Sep());
            items.Add(OptionsItem());
            return items;
        }),
        ("Help", () =>
        {
            var items = new List<MenuItem>();
            items.AddRange(AppHelpItems());
            items.Add(new() { Label = "Source code on GitHub", Icon = MenuIcon.FromName("github"), Action = () => AppInfo.OpenUrl(AppInfo.RepoUrl) });
            return items;
        }),
    };

    private MenuItem MailCommandItem(string label, string icon, string command,
        bool enabled = true) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Disabled = !enabled,
        Action = () => _mail.Execute(command),
    };

    private void OpenMailAccountSettings() => _mail.OpenAccountSettings(this);

    private List<TitleQuick> MailTitleQuick(float width)
    {
        var items = new List<TitleQuick>
        {
            new("REFRESH", "refresh", "Refresh", null, true, () => _mail.Execute("refresh")),
            TitleQuick.Sep(),
            new("ACCOUNT", "user", "Account settings...", null, true, OpenMailAccountSettings),
        };
        return items;
    }

    // ERP --------------------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] ErpTitleMenus() => new (string, Func<List<MenuItem>>)[]
    {
        ("File", () => new List<MenuItem>
        {
            new() { Label = "Refresh", Icon = MenuIcon.FromName("refresh"), Shortcut = "F5", Action = () => _erp.Reload() },
            new() { Label = "ERP home", Icon = MenuIcon.FromName("home"), Action = () => _erp.GoHome() },
            new() { Label = "Open in browser", Icon = MenuIcon.FromName("globe"), Action = () => _erp.OpenExternal() },
        }),
        ("Tools", () =>
        {
            var items = RoamConfigItems();
            items.Add(Sep());
            items.Add(OptionsItem());
            return items;
        }),
        ("Help", () =>
        {
            var items = new List<MenuItem>();
            items.AddRange(AppHelpItems());
            items.Add(new() { Label = "Source code on GitHub", Icon = MenuIcon.FromName("github"), Action = () => AppInfo.OpenUrl(AppInfo.RepoUrl) });
            return items;
        }),
    };

    private List<TitleQuick> ErpTitleQuick(float width)
    {
        var items = new List<TitleQuick>
        {
            new("REFRESH", "refresh", "Refresh", "F5", true, () => _erp.Reload()),
            new("HOME", "home", "ERP home", null, true, () => _erp.GoHome()),
            TitleQuick.Sep(),
            new("BROWSER", "globe", "Open in browser", null, true, () => _erp.OpenExternal()),
        };
        return items;
    }

    // REMOTE -----------------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] RemoteTitleMenus()
    {
        return new (string, Func<List<MenuItem>>)[]
        {
            ("File", () => new List<MenuItem>
            {
                new() { Label = "Register this PC", Icon = MenuIcon.FromName("monitor"), Disabled = !ErpSessionUi.Connected, Hint = ErpSessionUi.Connected ? null : ErpSessionUi.RemoteHint, Action = () => _remote.RegisterThisPc() },
                new() { Label = "Rebind this PC", Icon = MenuIcon.FromName("share"), Disabled = !ErpSessionUi.Connected, Hint = ErpSessionUi.Connected ? null : ErpSessionUi.RemoteHint, Action = () => _remote.RebindThisPc() },
                new() { Label = "Repair remote config", Icon = MenuIcon.FromName("sliders"), Disabled = !ErpSessionUi.Connected, Hint = ErpSessionUi.Connected ? null : ErpSessionUi.RemoteHint, Action = () => _remote.RepairRemoteConfig() },
                new() { Label = "Refresh", Icon = MenuIcon.FromName("refresh"), Shortcut = "F5", Disabled = !ErpSessionUi.Connected, Hint = ErpSessionUi.Connected ? null : ErpSessionUi.RemoteHint, Action = () => _remote.Reload() },
            }),
            ("Tools", () =>
            {
                var items = RoamConfigItems();
                items.Add(Sep());
                items.Add(OptionsItem());
                return items;
            }),
            ("Help", () =>
            {
                var items = new List<MenuItem>();
                items.AddRange(AppHelpItems());
                items.Add(new() { Label = "Source code on GitHub", Icon = MenuIcon.FromName("github"), Action = () => AppInfo.OpenUrl(AppInfo.RepoUrl) });
                return items;
            }),
        };
    }

    private List<TitleQuick> RemoteTitleQuick(float width)
    {
        var connected = ErpSessionUi.Connected;
        var hint = connected ? null : ErpSessionUi.RemoteHint;
        var items = new List<TitleQuick>
        {
            new("REGISTER", "monitor", "Register this PC", null, connected, () => _remote.RegisterThisPc(), Desc: hint),
            new("REBIND", "share", "Rebind this PC", null, connected, () => _remote.RebindThisPc(), Desc: hint),
            new("REPAIR", "sliders", "Repair remote config", null, connected, () => _remote.RepairRemoteConfig(), Desc: hint),
            new("REFRESH", "refresh", "Refresh", "F5", connected, () => _remote.Reload(), Desc: hint),
        };
        return items;
    }
}
