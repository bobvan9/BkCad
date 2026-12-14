// Ported from reference/everything/src/cad/src/editor/commands/misc.js (AGPL-3.0-only).
//
// View, inquiry, block, layer and clipboard commands.

using System.Globalization;
using System.Text.RegularExpressions;
using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor.Commands;

public static partial class CmdMisc
{
    /// <summary>ZOOM arguments (the reference args object).</summary>
    public sealed class ZoomArgs
    {
        public string? Mode;
    }

    /// <summary>INSERT arguments (the reference args object).</summary>
    public sealed class InsertArgs
    {
        public string? Name;
        public bool Repeat;
    }

    // View ------------------------------------------------------------------

    public static readonly CommandDef ZOOM = new()
    {
        Name = "ZOOM",
        Aliases = ["Z"],
        Label = "Zoom",
        Icon = "zoom-window",
        Transparent = true,
        Run = (ed, args) => RunZoom(ed, args),
    };

    private static async Task RunZoom(Editor ed, object? args)
    {
        var how = (args as ZoomArgs)?.Mode;
        if (how == null)
        {
            how = await ed.GetKeyword("Zoom",
            [
                new("E", "Extents", "extents"),
                new("W", "Window", "window"),
                new("P", "Previous", "previous"),
                new("I", "In", "in"),
                new("O", "Out", "out"),
                new("A", "All", "extents"),
            ], "window");
        }
        if (how == null) return;
        if (how == "extents")
        {
            ed.ZoomExtents();
            return;
        }
        if (how == "in")
        {
            ed.ZoomBy(2);
            return;
        }
        if (how == "out")
        {
            ed.ZoomBy(0.5);
            return;
        }
        if (how == "previous")
        {
            ed.App?.ZoomPrevious();
            return;
        }
        var a = await ed.GetPoint("First corner of zoom window", new AskOpts { NoSnap = true });
        if (a?.Point is not { } pa) return;
        var b = await ed.GetPoint("Opposite corner", new AskOpts
        {
            NoSnap = true,
            Rubber = false,
            OnMove = p =>
            {
                var s1 = ed.Camera.ToScreen(pa.X, pa.Y);
                var s2 = ed.Camera.ToScreen(p.X, p.Y);
                ed.Window = new WindowBox { X1 = s1.X, Y1 = s1.Y, X2 = s2.X, Y2 = s2.Y };
            },
        });
        ed.Window = null;
        if (b?.Point is not { } pb) return;
        if (Math.Abs(pb.X - pa.X) < 1e-12 || Math.Abs(pb.Y - pa.Y) < 1e-12) return;
        ed.App?.PushView();
        ed.Camera.Fit(Math.Min(pa.X, pb.X), Math.Min(pa.Y, pb.Y), Math.Max(pa.X, pb.X), Math.Max(pa.Y, pb.Y), 8);
        ed.ViewChanged();
    }

    public static readonly CommandDef PAN = new()
    {
        Name = "PAN",
        Aliases = ["P"],
        Label = "Pan",
        Icon = "pan",
        Transparent = true,
        Run = (ed, _) => RunPan(ed),
    };

    private static async Task RunPan(Editor ed)
    {
        ed.PanTool = true;
        ed.Ui.Panning(true);
        try
        {
            await ed.GetPoint("Drag to pan. Press Esc or Enter to exit.", new AskOpts { NoSnap = true, Rubber = false });
        }
        finally
        {
            ed.PanTool = false;
            ed.Ui.Panning(false);
        }
    }

    public static readonly CommandDef ZOOMEXTENTS = new()
    {
        Name = "ZOOMEXTENTS",
        Aliases = ["ZE"],
        Label = "Zoom extents",
        Icon = "zoom-extents",
        NoRepeat = true,
        Transparent = true,
        Run = (ed, _) =>
        {
            ed.ZoomExtents();
            return Task.CompletedTask;
        },
    };

    public static readonly CommandDef REGEN = new()
    {
        Name = "REGEN",
        Aliases = ["RE", "REGENALL"],
        Label = "Regenerate",
        Icon = "regen",
        Transparent = true,
        Run = (ed, _) =>
        {
            ed.Renderer.RebuildAll();
            return Task.CompletedTask;
        },
    };

    // Inquiry ---------------------------------------------------------------

    public static readonly CommandDef DIST = new()
    {
        Name = "DIST",
        Aliases = ["DI"],
        Label = "Measure distance",
        Icon = "measure-dist",
        Run = (ed, _) => RunDist(ed),
    };

    private static async Task RunDist(Editor ed)
    {
        var a = await ed.GetPoint("First point");
        if (a?.Point is not { } pa) return;
        var b = await ed.GetPoint("Second point", new AskOpts { Base = pa });
        if (b?.Point is not { } pb) return;
        var h = ed.Header;
        var dist = Hypot(pb.X - pa.X, pb.Y - pa.Y);
        var msg = Loc.F("Distance = {0},  Angle = {1},  Delta X = {2},  Delta Y = {3}",
            Units.FormatLinear(dist, h),
            Units.FormatDirection(Math.Atan2(pb.Y - pa.Y, pb.X - pa.X), h, symbol: true),
            Units.FormatLinear(pb.X - pa.X, h), Units.FormatLinear(pb.Y - pa.Y, h));
        ed.Ui.Log(msg, "result");
        ed.Ui.Toast(Loc.F("Distance {0}", Units.FormatLinear(dist, h)));
    }

    public static readonly CommandDef AREA = new()
    {
        Name = "AREA",
        Aliases = ["AA"],
        Label = "Measure area",
        Icon = "measure-area",
        Run = (ed, _) => RunArea(ed),
    };

    private static async Task RunArea(Editor ed)
    {
        var first = await ed.GetPoint("First corner point", new AskOpts { Options = Input.Opts("Object") });
        if (first == null) return;
        var h = ed.Header;
        if (first.Option == "object")
        {
            var pick = await ed.GetEntity("Select object", new AskOpts
            {
                Filter = e => e.Type is EntityType.Circle or EntityType.Polyline or EntityType.Ellipse
                    or EntityType.Spline or EntityType.Hatch or EntityType.Arc,
            });
            if (pick?.Entity is not { } pr) return;
            double a = 0, p = 0;
            try
            {
                a = Measure.AreaOf(pr.Ent);
                p = Measure.LengthOf(pr.Ent) ?? 0;
            }
            catch
            {
                // unsupported
            }
            ed.Ui.Log(Loc.F("Area = {0},  Perimeter = {1}", FormatArea(a, h), Units.FormatLinear(p, h)), "result");
            ed.Ui.Toast(Loc.F("Area {0}", FormatArea(a, h)));
            return;
        }
        if (first.Point is not { } p0) return;
        var pts = new List<Pt> { p0 };
        PolylineEntity Poly(Pt? extra)
        {
            var flat = new List<double>();
            foreach (var q in pts) { flat.Add(q.X); flat.Add(q.Y); flat.Add(0); }
            if (extra is { } x) { flat.Add(x.X); flat.Add(x.Y); flat.Add(0); }
            var poly = ed.Make(new PolylineEntity { Pts = flat, Closed = true, Width = 0 });
            poly.Color = 3;
            return poly;
        }
        for (;;)
        {
            var q = await ed.GetPoint("Next point (Enter for total)", new AskOpts
            {
                Base = pts[^1],
                Preview = c => [Poly(c)],
            });
            if (q == null) break;
            if (q.Option != null) return;
            if (q.Point is not { } pq) break;
            pts.Add(pq);
        }
        if (pts.Count < 3) return;
        double area = 0, per = 0;
        // Relative to the first point, so far from the origin stays precise.
        var o = pts[0];
        for (var i = 0; i < pts.Count; i++)
        {
            var p1 = pts[i];
            var p2 = pts[(i + 1) % pts.Count];
            area += (p1.X - o.X) * (p2.Y - o.Y) - (p2.X - o.X) * (p1.Y - o.Y);
            per += Hypot(p2.X - p1.X, p2.Y - p1.Y);
        }
        area = Math.Abs(area) / 2;
        ed.Ui.Log(Loc.F("Area = {0},  Perimeter = {1}", FormatArea(area, h), Units.FormatLinear(per, h)), "result");
        ed.Ui.Toast(Loc.F("Area {0}", FormatArea(area, h)));
    }

    private static string FormatArea(double a, BkCad.Core.Header h)
    {
        var prec = Math.Max(0, h.LinearPrecision);
        var value = a.ToString("F" + prec.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return Loc.F("{0} sq {1}", value, Loc.T(h.Units == "unitless" ? "units" : h.Units));
    }

    public static readonly CommandDef ID = new()
    {
        Name = "ID",
        Label = "Point coordinates",
        Icon = "id-point",
        Run = (ed, _) => RunId(ed),
    };

    private static async Task RunId(Editor ed)
    {
        var p = await ed.GetPoint("Point");
        if (p?.Point is not { } pt) return;
        ed.Ui.Log(Loc.F("X = {0}   Y = {1}", Units.FormatLinear(pt.X, ed.Header), Units.FormatLinear(pt.Y, ed.Header)), "result");
    }

    public static readonly CommandDef LIST = new()
    {
        Name = "LIST",
        Aliases = ["LI", "LS"],
        Label = "List",
        Icon = "list",
        Run = (ed, _) => RunList(ed),
    };

    private static async Task RunList(Editor ed)
    {
        var ids = await ed.GetSelection();
        var h = ed.Header;
        var d = ed.Drawing!;
        foreach (var id in ids.Take(50))
        {
            var e = d.Get(id);
            if (e == null) continue;
            var parts = new List<string> { Loc.F("{0}  Layer: {1}", Loc.T(TypeName(e).ToUpperInvariant()), e.Layer) };
            switch (e)
            {
                case LineEntity l:
                    parts.Add(Loc.F("from {0} to {1}, length {2}", FmtP(l.X1, l.Y1, h), FmtP(l.X2, l.Y2, h), Units.FormatLinear(Hypot(l.X2 - l.X1, l.Y2 - l.Y1), h)));
                    break;
                case CircleEntity c:
                    parts.Add(Loc.F("center {0}, radius {1}", FmtP(c.Cx, c.Cy, h), Units.FormatLinear(c.R, h)));
                    break;
                case ArcEntity a:
                    parts.Add(Loc.F("center {0}, radius {1}", FmtP(a.Cx, a.Cy, h), Units.FormatLinear(a.R, h)));
                    break;
                default:
                    var at = e switch
                    {
                        PointEntity q => ((double X, double Y)?)(q.X, q.Y),
                        TextEntity t => (t.X, t.Y),
                        MTextEntity m => (m.X, m.Y),
                        InsertEntity ins => (ins.X, ins.Y),
                        XLineEntity xl => (xl.X, xl.Y),
                        RayEntity r => (r.X, r.Y),
                        _ => null,
                    };
                    if (at is { } ap) parts.Add(Loc.F("at {0}", FmtP(ap.X, ap.Y, h)));
                    break;
            }
            var len = Measure.LengthOf(e);
            if (len is double lv && lv != 0 && e is not LineEntity)
                parts.Add(Loc.F("length {0}", Units.FormatLinear(lv, h)));
            ed.Ui.Log(string.Join("  ", parts), "result");
        }
        if (ids.Count > 50) ed.Ui.Log(Loc.F("and {0} more", ids.Count - 50), "muted");
        ed.ClearSelection();
    }

    private static string FmtP(double x, double y, BkCad.Core.Header h) => $"({Units.FormatLinear(x, h)}, {Units.FormatLinear(y, h)})";

    private static string TypeName(Entity e) => e.Type switch
    {
        EntityType.XLine => "xline",
        EntityType.MText => "mtext",
        _ => e.Type.ToString().ToLowerInvariant(),
    };

    // Blocks ----------------------------------------------------------------

    public static readonly CommandDef BLOCK = new()
    {
        Name = "BLOCK",
        Aliases = ["B"],
        Label = "Create block",
        Icon = "block-create",
        Run = (ed, _) => RunBlock(ed),
    };

    private static async Task RunBlock(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection("Select objects for the block"));
        if (ids.Count == 0) return;
        var d = ed.Drawing!;
        string name;
        for (;;)
        {
            name = (await ed.GetString("Block name", new AskOpts { Spaces = true })).Trim();
            if (name.Length == 0) return;
            if (InvalidBlockChars().IsMatch(name))
            {
                ed.Ui.Log("Block names cannot contain < > / \\ \" : ; ? * | = or `.", "error");
                continue;
            }
            // An existing block in another letter case is the same name.
            var same = Drawing.TableKey(d.Blocks, name);
            if (same != null)
            {
                name = same;
                var r = await ed.GetKeyword(Loc.F("A block named \"{0}\" exists. Redefine it?", name), Input.Opts("Yes", "No"), "no");
                if (r != "yes") continue;
            }
            break;
        }
        ed.SetSelection(ids);
        var baseAns = await ed.GetPoint("Base point");
        if (baseAns?.Point is not { } bp) return;
        var ents = ids.Select(id => d.Get(id)).Where(e => e != null).Cast<Entity>().ToList();
        if (ents.OfType<InsertEntity>().Any(ins => ins.Name == name || RefersTo(d, ins.Name, name)))
        {
            ed.Ui.Log("A block cannot contain a reference to itself.", "error");
            return;
        }
        var local = ents.Select((e, i) =>
        {
            var c = e.Clone();
            c.Id = i + 1;
            return c;
        }).ToList();
        ed.Commit("Create block", () =>
        {
            d.SetBlock(name, new Block { Name = name, Bx = bp.X, By = bp.Y, Entities = local, Description = "" });
            foreach (var id in ids) d.Remove(id);
            d.Add(ed.Make(new InsertEntity { Name = name, X = bp.X, Y = bp.Y, Sx = 1, Sy = 1, Rot = 0 }));
        });
        ed.ClearSelection();
        ed.Ui.Log(Loc.F("Block \"{0}\" created from {1} object{2}.", name, ids.Count, ids.Count == 1 ? "" : "s"), "muted");
    }

    [GeneratedRegex("[<>/\\\\\":;?*|=`]")]
    private static partial Regex InvalidBlockChars();

    private static bool RefersTo(Drawing d, string name, string target, int depth = 0)
    {
        var b = d.Blocks.GetValueOrDefault(name);
        if (b == null || depth > 16) return false;
        return b.Entities.OfType<InsertEntity>().Any(ins => ins.Name == target || RefersTo(d, ins.Name, target, depth + 1));
    }

    public static readonly CommandDef INSERT = new()
    {
        Name = "INSERT",
        Aliases = ["I"],
        Label = "Insert block",
        Icon = "block-insert",
        Run = (ed, args) => RunInsert(ed, args),
    };

    private static async Task RunInsert(Editor ed, object? args)
    {
        var a = args as InsertArgs;
        var name = a?.Name;
        var d = ed.Drawing!;
        if (string.IsNullOrEmpty(name))
        {
            var names = d.Blocks.Keys.Where(n => !n.StartsWith("*")).ToList();
            if (names.Count == 0)
            {
                ed.Ui.Log("This drawing has no blocks yet. Use Create block first.", "error");
                return;
            }
            var choose = ed.Ui.ChooseBlock();
            name = choose != null
                ? await choose
                : await ed.GetString(Loc.F("Block name ({0})", string.Join(", ", names.Take(10))), new AskOpts { Spaces = true });
            if (string.IsNullOrEmpty(name)) return;
        }
        var key = Drawing.TableKey(d.Blocks, name);
        if (key == null)
        {
            ed.Ui.Log(Loc.F("There is no block named \"{0}\".", name), "error");
            return;
        }
        name = key;
        double sx = 1, rot = 0;
        for (;;)
        {
            InsertEntity Mk(Pt p) => ed.Make(new InsertEntity { Name = name, X = p.X, Y = p.Y, Sx = sx, Sy = sx, Rot = rot });
            var p = await ed.GetPoint("Insertion point", new AskOpts
            {
                Options = Input.Opts("Scale", "Rotate"),
                Preview = c => [Mk(c)],
            });
            if (p == null) return;
            if (p.Option == "scale")
            {
                var k = await ed.GetNumber("Scale factor", new AskOpts { Default = sx });
                if (k?.Num is double kv && kv != 0) sx = kv;
                continue;
            }
            if (p.Option == "rotate")
            {
                var ang = await ed.GetAngle("Rotation angle", new AskOpts { Default = rot });
                if (ang?.Num is double av) rot = av;
                continue;
            }
            if (p.Point is not { } pp) return;
            ed.Commit("Insert block", () => ed.Drawing!.Add(Mk(pp)));
            if (a?.Repeat != true) return;
        }
    }

    // Layers ----------------------------------------------------------------

    private static async Task PickLayerAction(Editor ed, string label, Action<string> fn)
    {
        for (;;)
        {
            var pick = await ed.GetEntity(Loc.F("{0} (select an object on the layer, Enter to finish)", Loc.T(label)));
            if (pick?.Entity is not { } pr) return;
            fn(pr.Ent.Layer);
        }
    }

    public static readonly CommandDef LAYMCUR = new()
    {
        Name = "LAYMCUR",
        Label = "Make object layer current",
        Icon = "layer-current",
        Run = (ed, _) => RunLayMcur(ed),
    };

    private static async Task RunLayMcur(Editor ed)
    {
        Entity? ent;
        if (ed.Doc!.Selection.Count == 1)
        {
            ent = ed.Drawing!.Get(ed.Doc.Selection.First());
        }
        else
        {
            var pick = await ed.GetEntity("Select object whose layer will become current");
            ent = pick?.Entity?.Ent;
        }
        if (ent == null) return;
        var layer = ent.Layer;
        ed.Commit("Set current layer", () => ed.Drawing!.UpdateHeader(h => h.Clayer = layer));
        ed.Ui.Log(Loc.F("Current layer is now \"{0}\".", layer), "muted");
    }

    public static readonly CommandDef LAYMATCH = new()
    {
        Name = "LAYMATCH",
        Label = "Match layer",
        Icon = "layer-match",
        Run = (ed, _) => RunLayMatch(ed),
    };

    private static async Task RunLayMatch(Editor ed)
    {
        var ids = await ed.GetSelection("Select objects to change");
        if (ids.Count == 0) return;
        var t = await ed.GetEntity("Select object on destination layer");
        if (t?.Entity is not { } target) return;
        var layer = target.Ent.Layer;
        var d = ed.Drawing!;
        ed.Commit("Match layer", () =>
        {
            foreach (var id in ids)
            {
                var e = d.Get(id);
                if (e == null) continue;
                var c = e.Clone();
                c.Layer = layer;
                d.Replace(id, c);
            }
        });
        ed.ClearSelection();
    }

    private static void SetLayer(Editor ed, string name, Action<Layer> patch, string label)
    {
        var l = ed.Drawing!.Layers.GetValueOrDefault(name);
        if (l == null) return;
        var c = l.Clone();
        patch(c);
        if (!c.On && name == ed.Header.Clayer) ed.Ui.Log("The current layer was turned off.", "muted");
        ed.Commit(label, () => ed.Drawing.SetTable(TableKind.Layers, name, c));
    }

    public static readonly CommandDef LAYOFF = new()
    {
        Name = "LAYOFF", Label = "Turn layer off", Icon = "layer-off",
        Run = (ed, _) => PickLayerAction(ed, "Turn off layer", n => SetLayer(ed, n, l => l.On = false, "Layer off")),
    };

    public static readonly CommandDef LAYFRZ = new()
    {
        Name = "LAYFRZ", Label = "Freeze layer", Icon = "layer-freeze",
        Run = (ed, _) => PickLayerAction(ed, "Freeze layer", n =>
        {
            if (n == ed.Header.Clayer)
            {
                ed.Ui.Log("The current layer cannot be frozen.", "error");
                return;
            }
            SetLayer(ed, n, l => l.Frozen = true, "Layer freeze");
        }),
    };

    public static readonly CommandDef LAYLCK = new()
    {
        Name = "LAYLCK", Label = "Lock layer", Icon = "layer-lock",
        Run = (ed, _) => PickLayerAction(ed, "Lock layer", n => SetLayer(ed, n, l => l.Locked = true, "Layer lock")),
    };

    public static readonly CommandDef LAYULK = new()
    {
        Name = "LAYULK", Label = "Unlock layer", Icon = "layer-unlock",
        Run = (ed, _) => RunLayUlk(ed),
    };

    private static async Task RunLayUlk(Editor ed)
    {
        // Locked layers are not selectable, so pick by hovering any object on them.
        var locked = ed.Drawing!.Layers.Values.Where(l => l.Locked).Select(l => l.Name).ToList();
        if (locked.Count == 0)
        {
            ed.Ui.Log("No layers are locked.", "muted");
            return;
        }
        var name = await ed.GetString(Loc.F("Layer to unlock ({0})", string.Join(", ", locked)), new AskOpts { DefaultText = locked[0], Spaces = true });
        if (string.IsNullOrEmpty(name)) return;
        var key = Drawing.TableKey(ed.Drawing.Layers, name);
        if (key != null) SetLayer(ed, key, l => l.Locked = false, "Layer unlock");
        else ed.Ui.Log(Loc.F("There is no layer named \"{0}\".", name), "error");
    }

    public static readonly CommandDef LAYON = new()
    {
        Name = "LAYON", Label = "Turn all layers on", Icon = "layers-on",
        Run = (ed, _) =>
        {
            ed.Commit("All layers on", () =>
            {
                foreach (var l in ed.Drawing!.Layers.Values.ToList())
                    if (!l.On)
                    {
                        var c = l.Clone();
                        c.On = true;
                        ed.Drawing.SetTable(TableKind.Layers, l.Name, c);
                    }
            });
            return Task.CompletedTask;
        },
    };

    public static readonly CommandDef LAYTHW = new()
    {
        Name = "LAYTHW", Label = "Thaw all layers", Icon = "thaw",
        Run = (ed, _) =>
        {
            ed.Commit("Thaw all layers", () =>
            {
                foreach (var l in ed.Drawing!.Layers.Values.ToList())
                    if (l.Frozen)
                    {
                        var c = l.Clone();
                        c.Frozen = false;
                        ed.Drawing.SetTable(TableKind.Layers, l.Name, c);
                    }
            });
            return Task.CompletedTask;
        },
    };

    public static readonly CommandDef LAYISO = new()
    {
        Name = "LAYISO", Label = "Isolate layers", Icon = "layer-iso",
        Run = (ed, _) => RunLayIso(ed),
    };

    private static async Task RunLayIso(Editor ed)
    {
        var ids = await ed.GetSelection("Select objects on the layers to isolate");
        if (ids.Count == 0) return;
        var d = ed.Drawing!;
        var keep = new HashSet<string>(ids.Select(id => d.Get(id)).Where(e => e != null).Select(e => e!.Layer));
        // The layers turned off are kept in the drawing, in the same step, so
        // that undoing LAYISO also forgets them.
        ed.Commit("Isolate layers", () =>
        {
            var off = new List<string>(ed.Header.Layiso ?? []);
            foreach (var l in d.Layers.Values.ToList())
            {
                if (!keep.Contains(l.Name) && l.On)
                {
                    var c = l.Clone();
                    c.On = false;
                    d.SetTable(TableKind.Layers, l.Name, c);
                    off.Add(l.Name);
                }
            }
            if (keep.Count > 0 && !keep.Contains(ed.Header.Clayer))
            {
                var first = keep.First();
                d.UpdateHeader(h => h.Clayer = first);
            }
            d.UpdateHeader(h => h.Layiso = off);
        });
        ed.ClearSelection();
        ed.Ui.Log(Loc.F("Isolated {0} layer{1}. Use Unisolate to restore.", keep.Count, keep.Count == 1 ? "" : "s"), "muted");
    }

    public static readonly CommandDef LAYUNISO = new()
    {
        Name = "LAYUNISO", Label = "Unisolate layers", Icon = "layer-uniso",
        Run = (ed, _) =>
        {
            var off = ed.Header.Layiso;
            if (off == null || off.Count == 0)
            {
                ed.Ui.Log("No layers are isolated.", "muted");
                return Task.CompletedTask;
            }
            var d = ed.Drawing!;
            // Only the layers LAYISO turned off, if they are still off: other
            // changes made since are kept.
            ed.Commit("Unisolate layers", () =>
            {
                foreach (var name in off)
                {
                    var l = d.Layers.GetValueOrDefault(name);
                    if (l != null && !l.On)
                    {
                        var c = l.Clone();
                        c.On = true;
                        d.SetTable(TableKind.Layers, name, c);
                    }
                }
                d.UpdateHeader(h => h.Layiso = null);
            });
            return Task.CompletedTask;
        },
    };

    // Clipboard -------------------------------------------------------------

    private const string ClipPrefix = "web-cad-clipboard:";

    private static double[]? BoundsOf(Editor ed, List<int> ids)
    {
        double[]? b = null;
        foreach (var id in ids)
        {
            var c = ed.Doc!.Index.Bounds(id);
            if (c == null) continue;
            b = b == null
                ? (double[])c.Clone()
                : [Math.Min(b[0], c[0]), Math.Min(b[1], c[1]), Math.Max(b[2], c[2]), Math.Max(b[3], c[3])];
        }
        return b;
    }

    private static Task CopyToClipboard(Editor ed, List<int> ids, Pt basePt)
    {
        var d = ed.Drawing!;
        var ents = ids.Select(id => d.Get(id)).Where(e => e != null).Cast<Entity>().ToList();
        // Carry the block definitions the objects depend on.
        var blocks = new Dictionary<string, Block>();
        void Collect(IEnumerable<Entity> list, int depth)
        {
            foreach (var e in list)
            {
                if (e is InsertEntity ins && !blocks.ContainsKey(ins.Name) && depth < 16)
                {
                    var b = d.Blocks.GetValueOrDefault(ins.Name);
                    if (b != null)
                    {
                        blocks[ins.Name] = b;
                        Collect(b.Entities, depth + 1);
                    }
                }
            }
        }
        Collect(ents, 0);
        // And the layers, linetypes and styles they use (inside those blocks too).
        var all = new List<Entity>(ents);
        foreach (var b in blocks.Values) all.AddRange(b.Entities);
        var layers = all.Select(e => e.Layer).Distinct()
            .Select(n => d.Layers.GetValueOrDefault(n)).Where(l => l != null).Cast<Layer>().ToList();
        var linetypes = all.Select(e => e.Linetype).Concat(layers.Select(l => l.Linetype)).Distinct()
            .Select(n => d.Linetypes.GetValueOrDefault(n)).Where(l => l != null).Cast<Linetype>().ToList();
        var dimmed = all.Where(e => e.Type is EntityType.Dimension or EntityType.Leader).ToList();
        var dimStyles = dimmed.Select(e => e switch
            {
                DimensionEntity dm => dm.Style,
                LeaderEntity le => le.Style,
                _ => "",
            }).Distinct()
            .Select(n => d.DimStyles.GetValueOrDefault(n)).Where(s => s != null).Cast<DimStyle>().ToList();
        var texts = all.Where(e => e.Type is EntityType.Text or EntityType.MText).ToList();
        var textStyles = texts.Select(e => e switch
            {
                TextEntity t => t.Style,
                MTextEntity m => m.Style,
                _ => "",
            }).Concat(dimStyles.Select(s => s.TextStyle)).Distinct()
            .Select(n => d.TextStyles.GetValueOrDefault(n)).Where(s => s != null).Cast<TextStyle>().ToList();
        if (ed.App != null)
        {
            var data = new ClipboardData
            {
                BaseX = basePt.X,
                BaseY = basePt.Y,
                Entities = ents,
                Blocks = blocks.Values.ToList(),
                Layers = layers,
                Linetypes = linetypes,
                TextStyles = textStyles,
                DimStyles = dimStyles,
            };
            ed.App.Clipboard = data;
            ed.App.CopyToSystemClipboard(data);
        }
        return Task.CompletedTask;
    }

    public static readonly CommandDef COPYCLIP = new()
    {
        Name = "COPYCLIP",
        Label = "Copy to clipboard",
        Icon = "copy-clip",
        NoRepeat = true,
        Run = (ed, _) => RunCopyClip(ed),
    };

    private static async Task RunCopyClip(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        var b = BoundsOf(ed, ids);
        await CopyToClipboard(ed, ids, b != null ? new Pt(b[0], b[1]) : new Pt(0, 0));
        ed.Ui.Log(Loc.F("{0} object{1} copied", ids.Count, ids.Count == 1 ? "" : "s"), "muted");
    }

    public static readonly CommandDef CUTCLIP = new()
    {
        Name = "CUTCLIP",
        Label = "Cut",
        Icon = "cut",
        NoRepeat = true,
        Run = (ed, _) => RunCutClip(ed),
    };

    private static async Task RunCutClip(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        var b = BoundsOf(ed, ids);
        var doc = ed.Doc;
        await CopyToClipboard(ed, ids, b != null ? new Pt(b[0], b[1]) : new Pt(0, 0));
        if (ed.Doc != doc) return;
        ed.Commit("Cut", () =>
        {
            foreach (var id in ids) ed.Drawing!.Remove(id);
        });
        ed.ClearSelection();
    }

    public static readonly CommandDef COPYBASE = new()
    {
        Name = "COPYBASE",
        Label = "Copy with base point",
        Icon = "copy-base",
        NoRepeat = true,
        Run = (ed, _) => RunCopyBase(ed),
    };

    private static async Task RunCopyBase(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        ed.Renderer.SetSelection(new HashSet<int>(ids));
        var baseAns = await ed.GetPoint("Base point");
        if (baseAns?.Point is not { } bp) return;
        await CopyToClipboard(ed, ids, bp);
        ed.ClearSelection();
    }

    /// <summary>
    /// Map clipboard objects and definitions onto names the drawing already has
    /// in another letter case ('holes' onto 'Holes'), which DWG and DXF treat as
    /// the same name.
    /// </summary>
    private sealed class NameMap
    {
        public readonly Dictionary<string, string> Linetypes = new();
        public readonly Dictionary<string, string> TextStyles = new();
        public readonly Dictionary<string, string> DimStyles = new();
        public readonly Dictionary<string, string> Layers = new();
        public readonly Dictionary<string, string> Blocks = new();
        public string Ren(Dictionary<string, string> map, string n) => map.TryGetValue(n, out var k) ? k : n;
    }

    private static NameMap SameNames(Drawing d, ClipboardData data)
    {
        var m = new NameMap();
        void Scan<T>(Dictionary<string, T> table, List<T> list, Func<T, string> name, Dictionary<string, string> map)
        {
            foreach (var v in list)
            {
                var key = Drawing.TableKey(table, name(v));
                if (key != null && key != name(v)) map[name(v)] = key;
            }
        }
        Scan(d.Linetypes, data.Linetypes, v => v.Name, m.Linetypes);
        Scan(d.TextStyles, data.TextStyles, v => v.Name, m.TextStyles);
        Scan(d.DimStyles, data.DimStyles, v => v.Name, m.DimStyles);
        Scan(d.Layers, data.Layers, v => v.Name, m.Layers);
        Scan(d.Blocks, data.Blocks, v => v.Name, m.Blocks);
        return m;
    }

    private static Layer FixRecord(Layer v, NameMap m)
    {
        var c = v.Clone();
        c.Linetype = m.Ren(m.Linetypes, c.Linetype);
        return c;
    }

    private static DimStyle FixRecord(DimStyle v, NameMap m)
    {
        var c = v.Clone();
        c.TextStyle = m.Ren(m.TextStyles, c.TextStyle);
        return c;
    }

    private static Entity FixRecord(Entity e, NameMap m)
    {
        var c = e.Clone();
        c.Linetype = m.Ren(m.Linetypes, c.Linetype);
        c.Layer = m.Ren(m.Layers, c.Layer);
        switch (c)
        {
            case TextEntity t: t.Style = m.Ren(m.TextStyles, t.Style); break;
            case MTextEntity mt: mt.Style = m.Ren(m.TextStyles, mt.Style); break;
            case DimensionEntity dm: dm.Style = m.Ren(m.DimStyles, dm.Style); break;
            case LeaderEntity le: le.Style = m.Ren(m.DimStyles, le.Style); break;
            case InsertEntity ins: ins.Name = m.Ren(m.Blocks, ins.Name); break;
        }
        return c;
    }

    public static readonly CommandDef PASTECLIP = new()
    {
        Name = "PASTECLIP",
        Label = "Paste",
        Icon = "paste",
        NoRepeat = true,
        Run = (ed, _) => RunPasteClip(ed),
    };

    private static async Task RunPasteClip(Editor ed)
    {
        // The system clipboard may hold objects copied in another window;
        // fall back to the in-app clipboard.
        var data = ed.App?.ReadSystemClipboard() ?? ed.App?.Clipboard;
        if (data == null || data.Entities.Count == 0)
        {
            ed.Ui.Log("The clipboard has no drawing objects.", "error");
            return;
        }
        var basePt = new Pt(data.BaseX, data.BaseY);
        List<Entity> At(Pt p) => data.Entities
            .Select(e => Transform.TransformEntity(e, Matrix2D.Translate(p.X - basePt.X, p.Y - basePt.Y)))
            .ToList();
        // The preview is the copied objects drawn moved, not a moved copy of each per mouse move.
        var moved = new MovedPreview
        {
            Entities = data.Entities,
            Matrix = c => Matrix2D.Translate(c.X - basePt.X, c.Y - basePt.Y),
        };
        var p = await ed.GetPoint("Insertion point", new AskOpts { Moved = moved });
        if (p?.Point is not { } pp) return;
        var d = ed.Drawing!;
        var fix = SameNames(d, data);
        ed.Commit("Paste", () =>
        {
            // Definitions the drawing already has keep their own settings.
            foreach (var v in data.Linetypes)
                if (Drawing.TableKey(d.Linetypes, v.Name) == null)
                    d.SetTable(TableKind.Linetypes, v.Name, v.Clone());
            foreach (var v in data.TextStyles)
                if (Drawing.TableKey(d.TextStyles, v.Name) == null)
                    d.SetTable(TableKind.TextStyles, v.Name, v.Clone());
            foreach (var v in data.DimStyles)
                if (Drawing.TableKey(d.DimStyles, v.Name) == null)
                    d.SetTable(TableKind.DimStyles, v.Name, FixRecord(v, fix));
            foreach (var v in data.Layers)
                if (Drawing.TableKey(d.Layers, v.Name) == null)
                    d.SetTable(TableKind.Layers, v.Name, FixRecord(v, fix));
            foreach (var b in data.Blocks)
            {
                if (Drawing.TableKey(d.Blocks, b.Name) != null) continue;
                var c = b.Clone();
                c.Entities = b.Entities.Select(e => FixRecord(e, fix)).ToList();
                d.SetBlock(b.Name, c);
            }
            foreach (var e in At(pp)) d.Add(CmdUtil.Fresh(FixRecord(e, fix)));
        });
    }

    public static readonly CommandDef SELECTALL = new()
    {
        Name = "SELECTALL",
        Aliases = ["AI_SELALL"],
        Label = "Select all",
        Icon = "select-all",
        NoRepeat = true,
        Run = (ed, _) =>
        {
            ed.SetSelection(ed.AllEditable());
            return Task.CompletedTask;
        },
    };

    public static readonly CommandDef SELECTSIMILAR = new()
    {
        Name = "SELECTSIMILAR",
        Label = "Select similar",
        Icon = "select-similar",
        Run = (ed, _) => RunSelectSimilar(ed),
    };

    private static async Task RunSelectSimilar(Editor ed)
    {
        var ids = await ed.GetSelection("Select example objects");
        if (ids.Count == 0) return;
        // Same type, layer and name (block, style or hatch pattern), like
        // AutoCAD's default SELECTSIMILARMODE.
        static string? NameOf(Entity e) => e switch
        {
            InsertEntity ins => ins.Name,
            HatchEntity h => h.Pattern,
            TextEntity t => t.Style,
            MTextEntity m => m.Style,
            DimensionEntity dm => dm.Style,
            LeaderEntity le => le.Style,
            _ => null,
        };
        static string KeyOf(Entity e) => $"{TypeName(e)}|{e.Layer}|{NameOf(e) ?? ""}";
        var d = ed.Drawing!;
        var keys = new HashSet<string>(ids.Select(id => d.Get(id)).Where(e => e != null).Select(e => KeyOf(e!)));
        var output = new List<int>();
        foreach (var e in d.Entities)
            if (keys.Contains(KeyOf(e)) && d.LayerEditable(e.Layer)) output.Add(e.Id);
        ed.SetSelection(output);
    }

    public static readonly CommandDef UNDO = new()
    {
        Name = "U",
        Aliases = ["UNDO"],
        Label = "Undo",
        Icon = "undo",
        NoRepeat = true,
        Immediate = true,
        NeedsDoc = false,
        Run = (ed, _) =>
        {
            ed.App?.Undo();
            return Task.CompletedTask;
        },
    };

    public static readonly CommandDef REDO = new()
    {
        Name = "REDO",
        Aliases = ["MREDO"],
        Label = "Redo",
        Icon = "redo",
        NoRepeat = true,
        Immediate = true,
        NeedsDoc = false,
        Run = (ed, _) =>
        {
            ed.App?.Redo();
            return Task.CompletedTask;
        },
    };

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    public static IReadOnlyList<CommandDef> All =>
    [
        ZOOM, PAN, ZOOMEXTENTS, REGEN,
        DIST, AREA, ID, LIST,
        BLOCK, INSERT,
        LAYMCUR, LAYMATCH, LAYOFF, LAYFRZ, LAYLCK, LAYULK, LAYON, LAYTHW, LAYISO, LAYUNISO,
        COPYCLIP, CUTCLIP, COPYBASE, PASTECLIP, SELECTALL, SELECTSIMILAR,
        UNDO, REDO,
    ];
}
