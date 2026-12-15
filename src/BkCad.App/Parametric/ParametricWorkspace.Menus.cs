// Title bar menus: the port of buildMenus / recentMenu of app/actions.ts and
// app/taskpane.ts (AGPL-3.0-only). Item lists are rebuilt on every open so the
// enabled, checked and undo-label states are current.

using BkCad.App.Chrome;
using BkCad.Parametric.App;
using BkCad.Parametric.Platform;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.Parametric;

internal sealed partial class ParametricWorkspace
{
    internal (string Label, Func<List<MenuItem>> Items)[] TitleMenus()
    {
        MenuItem M(string id, Action<MenuItem>? extra = null)
        {
            var cmd = _commands.Get(id);
            var it = new MenuItem
            {
                Label = cmd?.Label ?? id,
                Icon = cmd?.Icon == null ? null : MenuIcon.FromName(cmd.Icon),
                Shortcut = cmd?.Shortcut == null ? null : ParaCommandRegistry.FormatShortcut(cmd.Shortcut),
                Disabled = cmd == null || !_commands.IsEnabled(id),
                Checked = cmd?.Checked != null && _commands.IsChecked(id),
                Action = () => _commands.Run(id),
            };
            extra?.Invoke(it);
            return it;
        }

        MenuItem Sub(string label, string icon, Func<List<MenuItem>> items) => new()
        {
            Label = label,
            Icon = MenuIcon.FromName(ParaIcon(icon)),
            Submenu = items(),
        };

        return new (string, Func<List<MenuItem>>)[]
        {
            ("File", () =>
            {
                var items = new List<MenuItem> { M("new") };
                if (_commands.Get("newAssembly") != null) items.Add(M("newAssembly"));
                items.AddRange(new[]
                {
                    M("open"), M("openDevice"),
                    new MenuItem { Label = "Recent", Icon = MenuIcon.FromName(ParaIcon("files")), Submenu = RecentMenuItems() },
                    Sep(), M("save"), M("saveAs"), M("downloadPart"), Sep(),
                    M("importStep"), M("exportStep"), M("exportIges"), M("exportStl"), Sep(),
                    M("openDrawing"), M("drawing:pdf"), M("drawing:dxf"), Sep(), M("share"), M("rename"), M("properties"),
                });
                return items;
            }),
            ("Edit", () =>
            {
                var store = _session.Store;
                return new List<MenuItem>
                {
                    M("undo", it => it.Label = store.CanUndo ? "Undo " + store.UndoLabel : "Undo"),
                    M("redo", it => it.Label = store.CanRedo ? "Redo " + store.RedoLabel : "Redo"),
                    Sep(), M("rebuild"), M("forceRebuild"), Sep(),
                    M("editFeature"), M("delete"), M("suppress"), M("unsuppress"), M("rollToEnd"), Sep(),
                    M("appearance"), M("material"),
                };
            }),
            ("View", () => new List<MenuItem>
            {
                new() { Label = "Display", Icon = MenuIcon.FromName(ParaIcon("shadedEdges")), Submenu = DisplayMenuItems() },
                new() { Label = "Orientation", Icon = MenuIcon.FromName(ParaIcon("viewOrientation")), Submenu = ViewMenuItems() },
                M("zoomFit"), M("zoomIn"), M("zoomOut"), M("previousView"), M("perspective"), M("sectionView"), Sep(),
                new()
                {
                    Label = "Hide/Show", Icon = MenuIcon.FromName(ParaIcon("eye")),
                    Submenu = new[] { "showPlanes", "showOrigin", "showSketches", "showRelations", "showDimensions" }
                        .Select(id => M(id)).ToList(),
                },
                new()
                {
                    Label = "Theme", Icon = MenuIcon.FromName(ParaIcon("system")),
                    Submenu = new[]
                    {
                        M("theme:system", it => it.Radio = true), M("theme:light", it => it.Radio = true),
                        M("theme:dark", it => it.Radio = true),
                    }.ToList(),
                },
                M("toggleTree"),
            }),
            ("Insert", () =>
            {
                var items = new List<MenuItem>
                {
                    M("sketch"), Sep(),
                    Sub("Boss/Base", "extrude", () => new List<MenuItem> { M("extrude"), M("revolve"), M("sweep"), M("loft") }),
                    Sub("Cut", "extrudeCut", () => new List<MenuItem> { M("extrudeCut"), M("revolveCut"), M("sweepCut"), M("loftCut") }),
                    Sub("Features", "fillet", () => new List<MenuItem> { M("fillet"), M("chamfer"), M("hole"), M("shell"), M("draft") }),
                    Sub("Pattern/Mirror", "linearPattern", () => new List<MenuItem> { M("linearPattern"), M("circularPattern"), M("mirror") }),
                    Sub("Reference Geometry", "plane", () => new List<MenuItem> { M("plane") }),
                    Sub("Surface", "surfaceExtrude", () => new[]
                    {
                        "surfaceExtrude", "surfaceRevolve", "surfaceSweep", "surfaceLoft", "surfacePlanar",
                        "surfaceOffset", "surfaceFill", "surfaceTrim", "surfaceExtend", "surfaceKnit",
                        "thicken", "thickenCut", "surfaceCut", "deleteFace",
                    }.Select(id => M(id)).ToList()),
                    Sub("Weldments", "structuralMember", () => new[]
                    {
                        "structuralMember", "trimExtend", "endCap", "gusset", "weldBead", "cutList",
                    }.Select(id => M(id)).ToList()),
                    Sep(), M("importStep"),
                };
                if (_commands.Get("insertComponent") != null)
                {
                    items.Add(Sep());
                    items.Add(M("insertComponent"));
                    items.Add(M("mate"));
                }
                return items;
            }),
            ("Tools", () => new List<MenuItem>
            {
                Sub("Sketch Entities", "line", () => new[]
                {
                    "line", "centerline", "rectangle", "centerRectangle", "circle", "perimeterCircle",
                    "centerArc", "tangentArc", "arc3", "polygon", "slot", "spline", "point",
                }.Select(t => M("tool:" + t)).ToList()),
                Sub("Sketch Tools", "trim", () => new[]
                {
                    "tool:sketchFillet", "tool:trim", "tool:extend", "offset", "mirrorEntities", "convertEntities", "construction",
                }.Select(id => M(id)).ToList()),
                Sub("Dimensions and Constraints", "smartDimension", () =>
                {
                    var list = new List<MenuItem> { M("tool:smartDimension"), Sep() };
                    list.AddRange(ConstraintTypes.Select(t => M("constraint:" + t)));
                    return list;
                }),
                Sub("Evaluate", "measure", () => new List<MenuItem> { M("measure"), M("massProperties"), M("sectionView") }),
                Sep(), M("equations"), M("material"), M("options"),
            }),
            ("Help", () => new List<MenuItem>
            {
                M("shortcuts"),
                new() { Label = "Getting Started", Icon = MenuIcon.FromName(ParaIcon("help")), Action = ShowGettingStarted },
                Sep(), M("github"), M("about"),
            }),
        };
    }

    private List<MenuItem> RecentMenuItems()
    {
        var parts = Files.RecentParts();
        if (parts.Count == 0) return new List<MenuItem> { new() { Label = "No recent parts", Disabled = true } };
        return parts.Take(10).Select(r => new MenuItem
        {
            Label = $"{r.Name}  ({Files.LocationLabel(r.Location)})",
            Icon = MenuIcon.FromName(ParaIcon(r.Location.Type == "cloud" ? "cloud" : "device")),
            Action = () => { _ = OpenLocationAsync(r.Location, r.Name); },
        }).ToList();
    }

    private void ShowGettingStarted()
    {
        // The help task pane is not ported yet.
        AddToast("info", null, "Getting Started is not available yet.", null, 2500);
    }
}
