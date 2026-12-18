// Title bar menus, quick access buttons and document state for the workspaces
// that share the parametric title bar layout (2D drafting, PDF, PIC). The 3D
// workspace supplies its own through ThreeDWorkspace.

using BkCad.App.Chrome;
using BkCad.App.Paint;
using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.Editor.Commands;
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
        if (ShowingThreeD) return _threeD!.TitleMenus();
        return CadTitleMenus();
    }

    List<TitleQuick> ITitleHost.TitleQuick(float width)
    {
        if (_pdfMode) return PdfTitleQuick(width);
        if (_paintMode) return PicTitleQuick(width);
        if (_mailMode) return MailTitleQuick(width);
        if (_erpMode) return ErpTitleQuick(width);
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
            CadItem("SAVE"),
            CadItem("SAVEAS", keys: "Ctrl+Shift+S"),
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
            CadItem("LAYER"),
            CadItem("BLOCKS"),
            Sep(),
            CadToggle("Grid display", "grid", "grid", "F7"),
            CadToggle("Lineweight display", "lwDisplay", "lineweight", null),
            CadToggle("Coordinate Icon", "showUcs", "ucs-icon", null),
            CadToggle("Command Line", "showCmdLine", "cmd-line", "Ctrl+9"),
            CadItem("CLEANSCREEN"),
            Sep(),
            new()
            {
                Label = "Theme", Icon = MenuIcon.FromName("monitor"),
                Submenu = new List<MenuItem>
                {
                    new() { Label = "System", Icon = MenuIcon.FromName("monitor"), Radio = true, Checked = _themePref == BkCad.App.Chrome.ThemeMode.System, Action = () => SetThemeMode(BkCad.App.Chrome.ThemeMode.System) },
                    new() { Label = "Light", Icon = MenuIcon.FromName("sun"), Radio = true, Checked = _themePref == BkCad.App.Chrome.ThemeMode.Light, Action = () => SetThemeMode(BkCad.App.Chrome.ThemeMode.Light) },
                    new() { Label = "Dark", Icon = MenuIcon.FromName("moon"), Radio = true, Checked = _themePref == BkCad.App.Chrome.ThemeMode.Dark, Action = () => SetThemeMode(BkCad.App.Chrome.ThemeMode.Dark) },
                },
            },
        }),
        ("Tools", () => new List<MenuItem>
        {
            CadItem("UNITS"),
            CadItem("DSETTINGS"),
            Sep(),
            CadItem("STYLE"),
            CadItem("DIMSTYLE"),
            CadItem("LINETYPE"),
            CadItem("LTSCALE"),
            Sep(),
            CadItem("QSELECT"),
            CadItem("PURGE"),
            Sep(),
            CadItem("OPTIONS"),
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

    private MenuItem CadItem(string cmd, string? label = null, string? icon = null, object? args = null,
        string? keys = null, bool enabled = true)
    {
        var def = _editor.Find(cmd);
        var avail = enabled && def != null && (!def.NeedsDoc || _doc != null);
        return new MenuItem
        {
            Label = label ?? def?.Label ?? cmd,
            Icon = MenuIcon.FromName(icon ?? def?.Icon ?? "file"),
            Shortcut = keys ?? RibbonControl.Shortcut(cmd),
            Disabled = !avail,
            Action = () => RunNamedCommand(cmd, args),
        };
    }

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
            Shortcut = undo ? "Ctrl+Z" : "Ctrl+Y",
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
        var items = new List<TitleQuick>
        {
            CadQuick("NEW", "file-plus", "New drawing", "Ctrl+N"),
            CadQuick("OPEN", "folder-open", "Open", "Ctrl+O"),
            CadQuick("CLOSE", "x", "Close drawing", null, enabled: hasDoc),
            CadQuick("SAVE", "save", "Save", "Ctrl+S", enabled: hasDoc),
            TitleQuick.Sep(),
            new("UNDO", "undo", "Undo", "Ctrl+Z", d?.CanUndo == true, Undo),
            new("REDO", "redo", "Redo", "Ctrl+Y", d?.CanRedo == true, Redo),
            TitleQuick.Sep(),
            CadQuick("PLOT", "printer", "Plot", "Ctrl+P", enabled: hasDoc),
        };
        if (width > 1180) items.Add(CadQuick("OPTIONS", "settings", "Options...", null));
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
        if (width > 1180) Add("options");
        return items;
    }

    // PDF --------------------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] PdfTitleMenus()
    {
        var menus = new List<(string Label, Func<List<MenuItem>> Items)>
        {
            ("File", () =>
            {
                var items = new List<MenuItem> { PdfItem("open", "Open", "folder-open", "Ctrl+O") };
                // A PDF just opened shows its pure viewing page: no save until Edit brings the tools.
                if (!_pdf.Viewing)
                {
                    items.Add(PdfItem("save", "Save", "save", "Ctrl+S"));
                    items.Add(PdfItem("save-as", "Save as", "save-all", "Ctrl+Shift+S"));
                    items.Add(PdfItem("save-copy", "Save a copy", "copy-clip"));
                }
                items.Add(Sep());
                items.Add(PdfItem("print", "Print", "printer", "Ctrl+P"));
                items.Add(Sep());
                items.Add(new() { Label = "Close PDF", Icon = MenuIcon.FromName("x"), Action = () => RunAppCommand("CLOSE") });
                return items;
            }),
        };
        if (!_pdf.Viewing)
        {
            menus.Add(("Edit", () => new List<MenuItem>
            {
                PdfItem("undo", "Undo", "undo", "Ctrl+Z", _pdf.CanUndo),
                PdfItem("redo", "Redo", "redo", "Ctrl+Y", _pdf.CanRedo),
                Sep(),
                PdfItem("select-all", "Select all text", "select-all", "Ctrl+A"),
                PdfItem("goto", "Go to page", "hash", "Ctrl+Alt+G"),
                Sep(),
                PdfItem("find", "Find in PDF", "search", "Ctrl+F"),
            }));
        }
        menus.Add(("View", () =>
        {
            var items = new List<MenuItem>
            {
                PdfItem("zoom-in", "Zoom in", "zoom-in", "Ctrl+="),
                PdfItem("zoom-out", "Zoom out", "zoom-out", "Ctrl+-"),
                Sep(),
                PdfItem("fit-width", "Fit width", "zoom-extents", "Ctrl+2"),
                PdfItem("fit-page", "Fit page", "maximize", "Ctrl+0"),
                PdfItem("actual-size", "Actual size", "expand", "Ctrl+1"),
                Sep(),
                PdfItem("fullscreen", "Full screen mode", "maximize", "Ctrl+L"),
                PdfReadModeItem(),
                PdfItem("dark-pages", "Dark page colors", "moon"),
            };
            if (!_pdf.Viewing)
            {
                items.Add(Sep());
                items.Add(PdfItem("pages-panel", "Pages panel", "panel-left"));
                items.Add(PdfItem("outline-panel", "Outline panel", "list"));
                items.Add(PdfItem("comments-panel", "Comments panel", "highlighter"));
            }
            return items;
        }));
        menus.Add(("Tools", () => new List<MenuItem>
        {
            PdfItem("doc-details", "Document details", "info"),
            PdfItem("compare-files", "Compare files", "copy"),
            Sep(),
            OptionsItem(),
        }));
        menus.Add(("Help", () =>
        {
            var items = new List<MenuItem> { PdfItem("shortcuts", "Keyboard shortcuts", "keyboard"), Sep() };
            items.AddRange(AppHelpItems());
            return items;
        }));
        return menus.ToArray();
    }

    private MenuItem PdfReadModeItem()
    {
        var item = PdfItem("read-mode", "Read mode", "eye");
        item.Checked = _pdf.Viewing;
        return item;
    }

    private MenuItem PdfItem(string command, string label, string icon, string? keys = null, bool enabled = true) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Shortcut = keys,
        Disabled = !enabled,
        Action = () => _pdf.RunCommand(command),
    };

    private MenuItem OptionsItem() => new()
    {
        Label = "Options...", Icon = MenuIcon.FromName("settings"), Action = ShowOptions,
    };

    private void ShowOptions() => SettingsDialog.ShowOptions(this, _themePref, SetThemeMode, SetLanguage);

    private List<TitleQuick> PdfTitleQuick(float width)
    {
        var items = new List<TitleQuick>
        {
            new("OPEN", "folder-open", "Open", "Ctrl+O", true, () => RunAppCommand("OPEN")),
            new("CLOSE", "x", "Close PDF", null, true, () => RunAppCommand("CLOSE")),
        };
        if (!_pdf.Viewing)
        {
            items.Add(new("SAVE", "save", "Save", "Ctrl+S", true, () => RunAppCommand("SAVE")));
            items.Add(TitleQuick.Sep());
            items.Add(new("UNDO", "undo", "Undo", "Ctrl+Z", _pdf.CanUndo, () => _pdf.RunCommand("undo")));
            items.Add(new("REDO", "redo", "Redo", "Ctrl+Y", _pdf.CanRedo, () => _pdf.RunCommand("redo")));
        }
        if (width > 1180) items.Add(new("OPTIONS", "settings", "Options...", null, true, ShowOptions));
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
                    items.Add(PicItem("New picture", "file-plus", "Ctrl+N", () => _paint.NewPicture()));
                    items.Add(PicItem("Open picture...", "folder-open", "Ctrl+O", () => _paint.OpenPicture()));
                    items.Add(Sep());
                    items.Add(PicItem("Save picture", "save", "Ctrl+S", () => _paint.Save(), _paint.HasDocument));
                    items.Add(PicItem("Save picture as...", "save-all", "Ctrl+Shift+S", () => _paint.SaveAs(), _paint.HasDocument));
                    items.Add(PicItem("Export picture...", "download", null, () => _paint.ExportPicture(), _paint.HasDocument));
                    items.Add(Sep());
                    items.Add(PicItem("Merge pictures...", "layers", null, () => _paint.MergePictures()));
                    items.Add(PicItem("Batch compress...", "images", null, () => _paint.BatchCompress()));
                }
                else
                {
                    // A picture just opened shows its pure viewing page: no save until Edit brings the tools.
                    items.Add(PicItem("Open picture...", "folder-open", "Ctrl+O", () => _paint.OpenPicture()));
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
                PicItem("Undo", "undo", "Ctrl+Z", _paint.Undo, _paint.CanUndo),
                PicItem("Redo", "redo", "Ctrl+Y", _paint.Redo, _paint.CanRedo),
                Sep(),
                PicItem("Copy", "copy", "Ctrl+C", _paint.CopyToClipboard, _paint.HasDocument),
                PicItem("Paste", "paste", "Ctrl+V", _paint.PasteFromClipboard),
                Sep(),
                PicItem("Rotate left 90°", "rotate-ccw", null, () => _paint.Rotate(-1), _paint.HasDocument),
                PicItem("Rotate right 90°", "rotate-cw", null, () => _paint.Rotate(1), _paint.HasDocument),
                PicItem("Rotate by angle...", "rotate", null, _paint.RotateByAngle, _paint.HasDocument),
                PicItem("Flip horizontal", "flip-horizontal", null, () => _paint.Flip(true), _paint.HasDocument),
                PicItem("Flip vertical", "flip-vertical", null, () => _paint.Flip(false), _paint.HasDocument),
                Sep(),
                PicItem("Resize picture...", "scale", null, _paint.ResizePicture, _paint.HasDocument),
            }));
        }
        menus.Add(("View", () => new List<MenuItem>
        {
            PicItem("Zoom in", "zoom-in", "Ctrl++", _paint.ZoomIn, _paint.HasDocument),
            PicItem("Zoom out", "zoom-out", "Ctrl+-", _paint.ZoomOut, _paint.HasDocument),
            Sep(),
            PicItem("Fit to window", "maximize", "Ctrl+0", _paint.FitToWindow, _paint.HasDocument),
            PicItem("Actual size", "expand", "Ctrl+1", _paint.ActualSize, _paint.HasDocument),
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
                var shapes = _paint.Tool is PaintTool.Rect or PaintTool.Ellipse;
                items.Add(new MenuItem
                {
                    Label = "Fill shapes", Icon = MenuIcon.FromName("square"), Checked = shapes && _paint.FillShapes,
                    Disabled = !shapes, Action = _paint.ToggleFillShapes,
                });
                items.Add(Sep());
            }
            items.Add(OptionsItem());
            return items;
        }));
        menus.Add(("Help", () =>
        {
            var items = new List<MenuItem>
            {
                PicItem("Keyboard shortcuts", "keyboard", null, () => ShortcutsDialog.ShowPicture(this)),
                Sep(),
            };
            items.AddRange(AppHelpItems());
            return items;
        }));
        return menus.ToArray();
    }

    private MenuItem PicViewModeItem()
    {
        var item = PicItem("View mode", "eye", null, () => _paint.SetViewing(!_paint.Viewing), _paint.HasDocument);
        item.Checked = _paint.Viewing;
        return item;
    }

    private List<MenuItem> PicToolItems()
    {
        var ws = _paint;
        var list = new List<MenuItem>();
        void Tool(PaintTool tool, string label, string icon, string key) => list.Add(new MenuItem
        {
            Label = label, Icon = MenuIcon.FromName(icon), Shortcut = key, Radio = true,
            Checked = ws.Tool == tool, Action = () => ws.SetTool(tool),
        });
        Tool(PaintTool.Pen, "Brush", "pencil", "B");
        Tool(PaintTool.Eraser, "Eraser", "erase", "E");
        Tool(PaintTool.Fill, "Fill", "paint-bucket", "G");
        Tool(PaintTool.Picker, "Color picker", "pipette", "I");
        Tool(PaintTool.Line, "Line", "diagonal", "L");
        Tool(PaintTool.Arrow, "Arrow", "arrow-up-right", "A");
        Tool(PaintTool.Rect, "Rectangle", "square", "R");
        Tool(PaintTool.Ellipse, "Ellipse", "ring", "O");
        Tool(PaintTool.Text, "Text", "type", "T");
        Tool(PaintTool.Highlight, "Highlight", "highlighter", "H");
        Tool(PaintTool.Number, "Number", "hash", "N");
        Tool(PaintTool.Mosaic, "Mosaic", "grid-3x3", "M");
        Tool(PaintTool.Blur, "Blur", "droplet", "U");
        Tool(PaintTool.Crop, "Crop", "crop", "C");
        return list;
    }

    private static MenuItem PicItem(string label, string icon, string? keys, Action action, bool enabled = true) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Shortcut = keys,
        Disabled = !enabled,
        Action = action,
    };

    private List<TitleQuick> PicTitleQuick(float width)
    {
        var items = new List<TitleQuick>
        {
            new("OPEN", "folder-open", "Open picture...", "Ctrl+O", true, () => RunAppCommand("OPEN")),
            new("CLOSE", "x", "Close picture", null, _paint.HasDocument, () => RunAppCommand("CLOSE")),
        };
        if (!_paint.Viewing)
        {
            items.Add(new("SAVE", "save", "Save picture", "Ctrl+S", _paint.HasDocument, () => RunAppCommand("SAVE")));
            items.Add(TitleQuick.Sep());
            items.Add(new("UNDO", "undo", "Undo", "Ctrl+Z", _paint.CanUndo, _paint.Undo));
            items.Add(new("REDO", "redo", "Redo", "Ctrl+Y", _paint.CanRedo, _paint.Redo));
        }
        if (width > 1180) items.Add(new("OPTIONS", "settings", "Options...", null, true, ShowOptions));
        return items;
    }

    // MAIL -------------------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] MailTitleMenus() => new (string, Func<List<MenuItem>>)[]
    {
        ("File", () => new List<MenuItem>
        {
            MailCommandItem("Compose", "pencil", "Ctrl+N", "compose", enabled: _mail.CanCompose),
            MailCommandItem("Refresh", "refresh", "F5", "refresh"),
            Sep(),
            new() { Label = "Account settings...", Icon = MenuIcon.FromName("user"), Action = OpenMailAccountSettings },
        }),
        ("Edit", () => new List<MenuItem>
        {
            MailCommandItem("Reply", "reply", "R", "reply", enabled: _mail.CanReply),
            MailCommandItem("Reply all", "reply-all", "A", "replyAll", enabled: _mail.CanReplyAll),
            MailCommandItem("Forward", "forward", "F", "forward", enabled: _mail.CanForward),
            Sep(),
            MailCommandItem("Select all on this page", "select-all", null, "selectAll", enabled: _mail.CanSelectAll),
            MailCommandItem("Clear selection", "x", null, "clearSelection", enabled: _mail.HasSelection),
            MailCommandItem("Mark all as read", "check", null, "markAllRead", enabled: _mail.CanMarkAllRead),
            Sep(),
            MailCommandItem("Search messages", "search", "Ctrl+F", "search"),
        }),
        ("View", () => new List<MenuItem>
        {
            MailFolderItem("inbox", "Inbox", "inbox", "i"),
            MailFolderItem("starred", "Starred", "star", "s"),
            MailFolderItem("sent", "Sent", "send", "t"),
            MailFolderItem("drafts", "Drafts", "pencil", "d"),
            MailFolderItem("snoozed", "Snoozed", "clock", "z"),
            MailFolderItem("archive", "Archive", "archive", "a"),
            MailFolderItem("trash", "Trash", "trash", "#"),
            Sep(),
            MailCommandItem("Back to list", "chevron-left", "Esc", "back", enabled: _mail.IsReading),
        }),
        ("Tools", () => new List<MenuItem>
        {
            new() { Label = "Account settings...", Icon = MenuIcon.FromName("user"), Action = OpenMailAccountSettings },
            OptionsItem(),
        }),
        ("Help", () =>
        {
            var items = new List<MenuItem>
            {
                MailCommandItem("Keyboard shortcuts", "keyboard", null, "shortcuts"),
                Sep(),
            };
            items.AddRange(AppHelpItems());
            items.Add(new() { Label = "Source code on GitHub", Icon = MenuIcon.FromName("github"), Action = () => AppInfo.OpenUrl(AppInfo.RepoUrl) });
            return items;
        }),
    };

    private MenuItem MailCommandItem(string label, string icon, string? keys, string command,
        string? folder = null, bool enabled = true) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Shortcut = keys,
        Disabled = !enabled,
        Action = () => _mail.Execute(command, folder),
    };

    private MenuItem MailFolderItem(string id, string label, string icon, string key) => new()
    {
        Label = label,
        Icon = MenuIcon.FromName(icon),
        Shortcut = "g " + key,
        Radio = true,
        Checked = _mail.CurrentFolder == id,
        Action = () => _mail.Execute("folder", id),
    };

    private void OpenMailAccountSettings() => _mail.OpenAccountSettings(this);

    private List<TitleQuick> MailTitleQuick(float width)
    {
        var items = new List<TitleQuick>
        {
            new("COMPOSE", "pencil", "Compose", "Ctrl+N", _mail.CanCompose, () => _mail.Execute("compose")),
            new("REFRESH", "refresh", "Refresh", "F5", true, () => _mail.Execute("refresh")),
            TitleQuick.Sep(),
            new("ACCOUNT", "user", "Account settings...", null, true, OpenMailAccountSettings),
        };
        if (width > 1180) items.Add(new("OPTIONS", "settings", "Options...", null, true, ShowOptions));
        return items;
    }

    // ERP --------------------------------------------------------------------

    private (string Label, Func<List<MenuItem>> Items)[] ErpTitleMenus() => new (string, Func<List<MenuItem>>)[]
    {
        ("File", () => new List<MenuItem>
        {
            new() { Label = "Refresh", Icon = MenuIcon.FromName("refresh"), Shortcut = "F5", Action = () => _erp.Reload() },
            new() { Label = "ERP home", Icon = MenuIcon.FromName("monitor"), Action = () => _erp.GoHome() },
            new() { Label = "Open in browser", Icon = MenuIcon.FromName("arrow-up-right"), Action = () => _erp.OpenExternal() },
        }),
        ("Tools", () => new List<MenuItem>
        {
            new() { Label = "Upload local config to cloud", Icon = MenuIcon.FromName("upload"), Action = () => RunRoamManualAsync(upload: true) },
            new() { Label = "Download cloud config", Icon = MenuIcon.FromName("download"), Action = () => RunRoamManualAsync(upload: false) },
            Sep(),
            OptionsItem(),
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
            new("HOME", "monitor", "ERP home", null, true, () => _erp.GoHome()),
            TitleQuick.Sep(),
            new("BROWSER", "arrow-up-right", "Open in browser", null, true, () => _erp.OpenExternal()),
        };
        if (width > 1180) items.Add(new("OPTIONS", "settings", "Options...", null, true, ShowOptions));
        return items;
    }
}
