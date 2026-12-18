// Ported from reference/everything/src/cad/src/editor/commands/modify.js (AGPL-3.0-only).
//
// Editing commands: erase, move, copy, rotate, scale, mirror, offset, trim,
// extend, fillet, chamfer, arrays, stretch, break, join, explode, lengthen,
// match properties and draw order.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor.Commands;

public static class CmdModify
{
    private const int MaxArrayObjects = 200000;
    private const string TooMany = "That array would create too many objects (limit 200,000).";

    private static List<int> TransformAll(Editor ed, List<int> ids, Matrix2D m, bool copy, string label) =>
        ed.Commit(label, () =>
        {
            var output = new List<int>();
            foreach (var id in ids)
            {
                var e = ed.Drawing!.Get(id);
                if (e == null) continue;
                var t = Transform.TransformEntity(e, m);
                if (copy) output.Add(ed.Drawing!.Add(CmdUtil.Fresh(t)).Id);
                else output.Add(ed.Drawing!.Replace(id, t)?.Id ?? id);
            }
            return output;
        });

    private static void ShowSelection(Editor ed, List<int> ids) => ed.Renderer.SetSelection(new HashSet<int>(ids));

    /// <summary>Select ids while fn runs (to highlight a pick) and deselect them however it ends.</summary>
    private static async Task<T> WhileSelected<T>(Editor ed, List<int> ids, Func<Task<T>> fn)
    {
        var doc = ed.Doc;
        ed.SetSelection(ids);
        try
        {
            return await fn();
        }
        finally
        {
            // Not if the user switched drawings meanwhile: that one's selection is its own.
            if (ed.Doc == doc) ed.ClearSelection();
            else if (doc != null) doc.Selection = new HashSet<int>();
        }
    }

    // ERASE -----------------------------------------------------------------

    public static readonly CommandDef ERASE = new()
    {
        Name = "ERASE", Aliases = ["E", "DELETE"], Label = "Erase", Icon = "erase",
        Run = (ed, _) => RunErase(ed),
    };

    private static async Task RunErase(Editor ed)
    {
        var ids = await ed.GetSelection();
        if (ids.Count == 0) return;
        ed.Commit("Erase", () => { foreach (var id in ids) ed.Drawing!.Remove(id); });
        ed.ClearSelection();
        ed.Ui.Log(Loc.F("{0} object{1} erased", ids.Count, ids.Count == 1 ? "" : "s"), "muted");
    }

    // MOVE ------------------------------------------------------------------

    public static readonly CommandDef MOVE = new()
    {
        Name = "MOVE", Aliases = ["M"], Label = "Move", Icon = "move",
        Run = (ed, _) => RunMove(ed),
    };

    private static async Task RunMove(Editor ed)
    {
        var ids = await ed.GetSelection();
        if (ids.Count == 0) return;
        ShowSelection(ed, ids);
        var baseAns = await ed.GetPoint("Base point", new AskOpts { Options = Input.Opts("Displacement") });
        if (baseAns == null) return;
        if (baseAns.Option == "displacement")
        {
            var d = await ed.GetPoint("Displacement (x,y)");
            if (d?.Point is not { } dp) return;
            TransformAll(ed, ids, Matrix2D.Translate(dp.X, dp.Y), false, "Move");
            ed.ClearSelection();
            return;
        }
        if (baseAns.Point is not { } basePt) return;
        var to = await ed.GetPoint("Second point", new AskOpts
        {
            Base = basePt,
            OnMove = p => ed.Renderer.SetDragMatrix(Matrix2D.Translate(p.X - basePt.X, p.Y - basePt.Y)),
        });
        ed.Renderer.SetDragMatrix(null);
        if (to?.Point is not { } toP) return;
        TransformAll(ed, ids, Matrix2D.Translate(toP.X - basePt.X, toP.Y - basePt.Y), false, "Move");
        ed.ClearSelection();
    }

    // COPY ------------------------------------------------------------------

    public static readonly CommandDef COPY = new()
    {
        Name = "COPY", Aliases = ["CO", "CP"], Label = "Copy", Icon = "copy",
        Run = (ed, _) => RunCopy(ed),
    };

    private static async Task RunCopy(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        ShowSelection(ed, ids);
        var baseAns = await ed.GetPoint("Base point");
        if (baseAns?.Point is not { } basePt) return;
        for (;;)
        {
            var to = await ed.GetPoint("Second point (Enter to finish)", new AskOpts
            {
                Base = basePt,
                Options = Input.Opts("Array"),
                OnMove = p => ed.Renderer.SetDragMatrix(Matrix2D.Translate(p.X - basePt.X, p.Y - basePt.Y)),
            });
            ed.Renderer.SetDragMatrix(null);
            if (to == null) break;
            if (to.Option == "array")
            {
                var n0 = await ed.GetNumber("Number of items to array", new AskOpts { Default = 3, Min = 2, Max = 10000 });
                if (n0?.Num is not { } nv || !double.IsFinite(nv)) continue;
                var n = (int)Math.Max(2, Math.Floor(nv + 0.5));
                if (n * ids.Count > MaxArrayObjects)
                {
                    ed.Ui.Log(TooMany, "error");
                    continue;
                }
                var last = await ed.GetPoint("Second point", new AskOpts
                {
                    Base = basePt,
                    OnMove = p => ed.Renderer.SetDragMatrix(Matrix2D.Translate(p.X - basePt.X, p.Y - basePt.Y)),
                });
                if (last?.Point is not { } lastP) continue;
                ed.Commit("Copy", () =>
                {
                    for (var i = 1; i < n; i++)
                        TransformAll(ed, ids, Matrix2D.Translate((lastP.X - basePt.X) * i, (lastP.Y - basePt.Y) * i), true, "Copy");
                });
                continue;
            }
            if (to.Point is not { } toP) break;
            TransformAll(ed, ids, Matrix2D.Translate(toP.X - basePt.X, toP.Y - basePt.Y), true, "Copy");
        }
        ed.ClearSelection();
    }

    // ROTATE ----------------------------------------------------------------

    public static readonly CommandDef ROTATE = new()
    {
        Name = "ROTATE", Aliases = ["RO"], Label = "Rotate", Icon = "rotate",
        Run = (ed, _) => RunRotate(ed),
    };

    private static async Task RunRotate(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        ShowSelection(ed, ids);
        var baseAns = await ed.GetPoint("Base point");
        if (baseAns?.Point is not { } basePt) return;
        var copy = false;
        for (;;)
        {
            var a = await ed.GetAngle("Rotation angle", new AskOpts
            {
                Base = basePt,
                Default = ed.CmdState.LastRotation ?? 0,
                Options = Input.Opts("Copy", "Reference"),
                OnMove = p => ed.Renderer.SetDragMatrix(Matrix2D.Rotate(CmdUtil.AngleOf(basePt, p), basePt.X, basePt.Y)),
            });
            ed.Renderer.SetDragMatrix(null);
            if (a == null) return;
            if (a.Option == "copy")
            {
                copy = true;
                ed.Ui.Log("Rotating a copy of the selected objects.", "muted");
                continue;
            }
            if (a.Option == "reference")
            {
                var r0 = await ed.GetAngle("Reference angle", new AskOpts { Default = 0 });
                if (r0?.Num is not { } r0v) return;
                var r1 = await ed.GetAngle("New angle", new AskOpts
                {
                    Base = basePt,
                    OnMove = p => ed.Renderer.SetDragMatrix(Matrix2D.Rotate(CmdUtil.AngleOf(basePt, p) - r0v, basePt.X, basePt.Y)),
                });
                ed.Renderer.SetDragMatrix(null);
                if (r1?.Num is not { } r1v) return;
                TransformAll(ed, ids, Matrix2D.Rotate(r1v - r0v, basePt.X, basePt.Y), copy, "Rotate");
                break;
            }
            if (a.Num is not { } av) return;
            ed.CmdState.LastRotation = av;
            TransformAll(ed, ids, Matrix2D.Rotate(av, basePt.X, basePt.Y), copy, "Rotate");
            break;
        }
        ed.ClearSelection();
    }

    // SCALE -----------------------------------------------------------------

    public static readonly CommandDef SCALE = new()
    {
        Name = "SCALE", Aliases = ["SC"], Label = "Scale", Icon = "scale",
        Run = (ed, _) => RunScale(ed),
    };

    private static async Task RunScale(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        ShowSelection(ed, ids);
        var baseAns = await ed.GetPoint("Base point");
        if (baseAns?.Point is not { } basePt) return;
        var copy = false;
        for (;;)
        {
            var k = await ed.GetDistance("Scale factor", new AskOpts
            {
                Base = basePt,
                Default = ed.CmdState.LastScale ?? 1,
                Factor = true,
                Options = Input.Opts("Copy", "Reference"),
                OnMove = p => ed.Renderer.SetDragMatrix(Matrix2D.Scale(Math.Max(1e-9, CmdUtil.Dist(basePt, p)), basePt.X, basePt.Y)),
            });
            ed.Renderer.SetDragMatrix(null);
            if (k == null) return;
            if (k.Option == "copy")
            {
                copy = true;
                continue;
            }
            if (k.Option == "reference")
            {
                var l0 = await ed.GetDistance("Reference length", new AskOpts { Default = 1 });
                if (l0?.Num is not { } l0v || l0v <= 0) return;
                var l1 = await ed.GetDistance("New length", new AskOpts
                {
                    Base = basePt,
                    OnMove = p => ed.Renderer.SetDragMatrix(Matrix2D.Scale(Math.Max(1e-9, CmdUtil.Dist(basePt, p) / l0v), basePt.X, basePt.Y)),
                });
                ed.Renderer.SetDragMatrix(null);
                if (l1?.Num is not { } l1v || l1v <= 0) return;
                TransformAll(ed, ids, Matrix2D.Scale(l1v / l0v, basePt.X, basePt.Y), copy, "Scale");
                break;
            }
            if (k.Num is not { } kv) return;
            if (!(kv > 0))
            {
                ed.Ui.Log("The scale factor must be greater than zero.", "error");
                continue;
            }
            ed.CmdState.LastScale = kv;
            TransformAll(ed, ids, Matrix2D.Scale(kv, basePt.X, basePt.Y), copy, "Scale");
            break;
        }
        ed.ClearSelection();
    }

    // MIRROR ----------------------------------------------------------------

    public static readonly CommandDef MIRROR = new()
    {
        Name = "MIRROR", Aliases = ["MI"], Label = "Mirror", Icon = "mirror",
        Run = (ed, _) => RunMirror(ed),
    };

    private static async Task RunMirror(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        ShowSelection(ed, ids);
        var aAns = await ed.GetPoint("First point of mirror line");
        if (aAns?.Point is not { } a) return;
        var bAns = await ed.GetPoint("Second point of mirror line", new AskOpts
        {
            Base = a,
            OnMove = p => ed.Renderer.SetDragMatrix(CmdUtil.Dist(a, p) > 1e-12 ? Matrix2D.Mirror(a.X, a.Y, p.X, p.Y) : null),
        });
        ed.Renderer.SetDragMatrix(null);
        if (bAns?.Point is not { } b || CmdUtil.Dist(a, b) < 1e-12) return;
        var erase = await ed.GetKeyword("Erase source objects?", Input.Opts("Yes", "No"), "no");
        if (erase == null) return;
        TransformAll(ed, ids, Matrix2D.Mirror(a.X, a.Y, b.X, b.Y), erase != "yes", "Mirror");
        ed.ClearSelection();
    }

    // OFFSET ----------------------------------------------------------------

    public static readonly CommandDef OFFSET = new()
    {
        Name = "OFFSET", Aliases = ["O"], Label = "Offset", Icon = "offset",
        Run = (ed, _) => RunOffset(ed),
    };

    private static async Task RunOffset(Editor ed)
    {
        ed.ClearSelection();
        var d = await ed.GetDistance("Offset distance", new AskOpts
        {
            Default = ed.CmdState.OffsetThrough ? null : ed.CmdState.OffsetDist,
            Options = Input.Opts("Through"),
        });
        bool through;
        double dist = 0;
        // Enter takes the default: the last distance, or Through when none was given yet.
        if (d == null) through = true;
        else if (d.Option == "through") through = true;
        else if (d.Num is { } dv)
        {
            if (!(dv > 0))
            {
                ed.Ui.Log("The offset distance must be greater than zero.", "error");
                return;
            }
            ed.CmdState.OffsetDist = dv;
            through = false;
            dist = dv;
        }
        else return;
        ed.CmdState.OffsetThrough = through;
        var filter = new AskOpts
        {
            Filter = e => e is LineEntity or XLineEntity or RayEntity or CircleEntity or ArcEntity
                or EllipseEntity or PolylineEntity or SplineEntity,
        };
        for (;;)
        {
            var pick = await ed.GetEntity("Select object to offset (Enter to finish)", filter);
            if (pick == null || pick.Option != null || pick.Entity is not { } pr) return;
            var ent = pr.Ent;
            var side = await WhileSelected(ed, [pr.Id], () => ed.GetPoint(through ? "Through point" : "Point on side to offset", new AskOpts
            {
                Preview = p =>
                {
                    var dd = through ? DistanceTo(ent, p) : dist;
                    if (!(dd > 0)) return new List<Entity>();
                    try
                    {
                        return Offset.OffsetEntity(ent, dd, p.X, p.Y) ?? new List<Entity>();
                    }
                    catch (Exception err)
                    {
                        Diagnostics.Report("Offset preview failed", err);
                        return new List<Entity>();
                    }
                },
            }));
            if (side?.Point is not { } sp) return;
            var alt = through ? DistanceTo(ent, sp) : dist;
            List<Entity>? result;
            try
            {
                result = Offset.OffsetEntity(ent, alt, sp.X, sp.Y);
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Offset failed for {ent.Type} #{ent.Id}", err);
                result = null;
            }
            if (result == null)
            {
                ed.Ui.Log("That object cannot be offset by this distance.", "error");
                continue;
            }
            var pieces = result;
            ed.Commit("Offset", () => { foreach (var e in pieces) ed.Drawing!.Add(CmdUtil.Fresh(e)); });
        }
    }

    private static double DistanceTo(Entity ent, Pt p)
    {
        var c = Nearest.ClosestPoint(ent, p.X, p.Y);
        return c == null ? 0 : Math.Sqrt((c.X - p.X) * (c.X - p.X) + (c.Y - p.Y) * (c.Y - p.Y));
    }

    /// <summary>Primitives of visible geometric entities overlapping a rectangle, excluding some ids.</summary>
    private static List<Prim> CuttingPrims(Editor ed, double[] rect, HashSet<int>? exclude, List<int>? onlyIds)
    {
        var output = new List<Prim>();
        var ids = onlyIds ?? ed.Doc!.Index.Search(rect[0], rect[1], rect[2], rect[3], true);
        foreach (var id in ids)
        {
            if (exclude != null && exclude.Contains(id)) continue;
            var e = ed.Drawing!.Get(id);
            if (e == null || !ed.Drawing!.LayerVisible(e.Layer)) continue;
            try
            {
                output.AddRange(Prims.ToPrims(e));
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Cutting primitives for {e.Type} #{e.Id} failed", err);
            }
        }
        return output;
    }

    // TRIM / EXTEND ---------------------------------------------------------

    public static readonly CommandDef TRIM = new()
    {
        Name = "TRIM", Aliases = ["TR"], Label = "Trim", Icon = "trim",
        Run = (ed, _) => TrimOrExtend(ed, false),
    };

    public static readonly CommandDef EXTEND = new()
    {
        Name = "EXTEND", Aliases = ["EX"], Label = "Extend", Icon = "extend",
        Run = (ed, _) => TrimOrExtend(ed, true),
    };

    private static async Task TrimOrExtend(Editor ed, bool extendFirst)
    {
        ed.ClearSelection();
        List<int>? edges = null;
        // Steps made by this command, so Undo never reaches earlier work.
        var steps = 0;
        var filter = new Func<Entity, bool>(e => e is LineEntity or XLineEntity or RayEntity or CircleEntity
            or ArcEntity or EllipseEntity or PolylineEntity or SplineEntity);
        for (;;)
        {
            var verb = extendFirst ? "extend" : "trim";
            var options = Input.Opts("Edges", "Undo");
            options.Add(new PromptOption("R", "eRase", "erase"));
            var pick = await ed.GetEntity(Loc.F("Select object to {0} (Shift to {1}, Enter to finish)", Loc.T(verb), Loc.T(extendFirst ? "trim" : "extend")),
                new AskOpts { Filter = filter, Options = options });
            if (pick == null) return;
            if (pick.Option == "edges")
            {
                ed.Ui.Log("Select the cutting or boundary edges, then press Enter. Press Enter right away to use every object.", "muted");
                var ids = await ed.GetSelection("Select edges", new AskOpts { Fresh = true });
                edges = ids.Count > 0 ? ids : null;
                ed.ClearSelection();
                continue;
            }
            if (pick.Option == "undo")
            {
                if (steps > 0)
                {
                    ed.Drawing!.Undo();
                    steps--;
                }
                else ed.Ui.Log("Nothing to undo in this command.", "muted");
                continue;
            }
            if (pick.Option == "erase")
            {
                var e = await ed.GetEntity("Select object to erase");
                if (e?.Entity is { } er)
                {
                    var eid = er.Id;
                    ed.Commit("Erase", () => ed.Drawing!.Remove(eid));
                    steps++;
                }
                continue;
            }
            if (pick.Entity is not { } pr) return;
            var ent = pr.Ent;
            var doExtend = extendFirst != ed.ShiftDown;
            if (doExtend)
            {
                Entity? ExtendTo(double[] rect)
                {
                    try
                    {
                        return Trim.ExtendEntity(ent, CuttingPrims(ed, rect, new HashSet<int> { pr.Id }, edges), pr.X, pr.Y);
                    }
                    catch (Exception err)
                    {
                        Diagnostics.Report($"Extend failed for {ent.Type} #{ent.Id}", err);
                        return null;
                    }
                }
                var r = ExtendTo(ed.Camera.Bounds());
                // Nothing in view: the boundary may lie off-screen, so try every object.
                if (r == null && edges == null)
                {
                    var all = ed.Doc!.Index.Extents();
                    if (all != null) r = ExtendTo(all);
                }
                if (r == null) ed.Ui.Log("No boundary in that direction.", "error");
                else
                {
                    var rr = r;
                    ed.Commit("Extend", () => ed.Drawing!.Replace(pr.Id, rr));
                    steps++;
                }
            }
            else
            {
                var b = ed.Doc!.Index.Bounds(pr.Id) ?? ed.Camera.Bounds();
                var pad = (b[2] - b[0] + b[3] - b[1]) * 0.01 + 1e-9;
                var prims = CuttingPrims(ed, [b[0] - pad, b[1] - pad, b[2] + pad, b[3] + pad], new HashSet<int> { pr.Id }, edges);
                // A closed polyline can cut itself only through other objects; open ones may self-cut.
                TrimResult? r;
                try
                {
                    r = Trim.TrimEntity(ent, prims, pr.X, pr.Y);
                }
                catch (Exception err)
                {
                    Diagnostics.Report($"Trim failed for {ent.Type} #{ent.Id}", err);
                    ed.Ui.Log("That object could not be trimmed.", "error");
                    continue;
                }
                if (r == null && edges != null)
                {
                    // Erasing is only for trimming against everything: an object clear
                    // of the chosen cutting edges is not theirs to cut.
                    ed.Ui.Log("That object does not cross a cutting edge.", "error");
                    continue;
                }
                if (r == null)
                {
                    // Nothing crosses it: trimming removes it entirely, as an eraser would.
                    ed.Commit("Trim", () => ed.Drawing!.Remove(pr.Id));
                }
                else
                {
                    var res = r;
                    ed.Commit("Trim", () =>
                    {
                        if (res.Remove) ed.Drawing!.Remove(pr.Id);
                        foreach (var e in res.Add) ed.Drawing!.Add(CmdUtil.Fresh(e));
                    });
                }
                steps++;
            }
        }
    }

    // FILLET / CHAMFER ------------------------------------------------------

    public static readonly CommandDef FILLET = new()
    {
        Name = "FILLET", Aliases = ["F"], Label = "Fillet", Icon = "fillet",
        Run = (ed, _) => FilletOrChamfer(ed, false),
    };

    public static readonly CommandDef CHAMFER = new()
    {
        Name = "CHAMFER", Aliases = ["CHA"], Label = "Chamfer", Icon = "chamfer",
        Run = (ed, _) => FilletOrChamfer(ed, true),
    };

    private static async Task FilletOrChamfer(Editor ed, bool isChamfer)
    {
        ed.ClearSelection();
        // The kernel fillets lines and arcs, and chamfers lines.
        Func<Entity, bool> filter = e => isChamfer ? e is LineEntity : e is LineEntity or ArcEntity;
        var multiple = false;
        for (;;)
        {
            var specR = ed.CmdState.FilletR ?? 0;
            var cham = ed.CmdState.ChamferD ?? [0.0, 0.0];
            var desc = isChamfer ? Loc.F("distances {0}, {1}", cham[0], cham[1]) : Loc.F("radius {0}", specR);
            var options = Input.Opts(isChamfer ? "Distance" : "Radius", "Polyline", "Multiple");
            var first = await ed.GetEntity(Loc.F("Select first object (current {0})", desc), new AskOpts { Filter = filter, Options = options });
            if (first == null) return;
            if (first.Option == "radius")
            {
                var v = await ed.GetDistance("Fillet radius", new AskOpts { Default = specR });
                if (v?.Num is { } vv && vv >= 0) ed.CmdState.FilletR = vv;
                else if (v?.Num != null) ed.Ui.Log("The radius cannot be negative.", "error");
                continue;
            }
            if (first.Option == "distance")
            {
                var d1 = await ed.GetDistance("First chamfer distance", new AskOpts { Default = cham[0] });
                if (d1?.Num is not { } d1v) continue;
                if (d1v < 0)
                {
                    ed.Ui.Log("Chamfer distances cannot be negative.", "error");
                    continue;
                }
                var d2 = await ed.GetDistance("Second chamfer distance", new AskOpts { Default = d1v });
                if (d2?.Num is not { } d2v) continue;
                if (d2v < 0)
                {
                    ed.Ui.Log("Chamfer distances cannot be negative.", "error");
                    continue;
                }
                ed.CmdState.ChamferD = [d1v, d2v];
                continue;
            }
            if (first.Option == "multiple")
            {
                multiple = true;
                continue;
            }
            if (first.Option == "polyline")
            {
                var p = await ed.GetEntity("Select 2D polyline", new AskOpts { Filter = e => e is PolylineEntity });
                if (p == null || p.Option != null || p.Entity is not { } polyRef) continue;
                PolylineEntity? output;
                try
                {
                    output = isChamfer
                        ? Fillet.RunChamferPolyline((PolylineEntity)polyRef.Ent, cham[0], cham[1])
                        : Fillet.RunPolyline((PolylineEntity)polyRef.Ent, specR);
                }
                catch (Exception err)
                {
                    Diagnostics.Report($"{(isChamfer ? "Chamfer" : "Fillet")} polyline failed", err);
                    output = null;
                }
                if (output != null)
                {
                    var oo = output;
                    ed.Commit(isChamfer ? "Chamfer" : "Fillet", () => ed.Drawing!.Replace(polyRef.Id, oo));
                }
                else if (isChamfer) ed.Ui.Log("No corner was chamfered: the distances are zero or too large for the segments, or there are no straight corners.", "error");
                else ed.Ui.Log("No corner was filleted: the radius is zero or too large for the segments, or there are no straight corners.", "error");
                if (!multiple) return;
                continue;
            }
            if (first.Entity is not { } firstRef) return;
            var second = await WhileSelected(ed, [firstRef.Id], () =>
                ed.GetEntity("Select second object (Shift for a sharp corner)", new AskOpts { Filter = filter }));
            if (second == null || second.Option != null || second.Entity is not { } secondRef) return;
            var sharp = ed.ShiftDown;
            FilletResult? res;
            try
            {
                if (isChamfer)
                    res = Fillet.RunChamfer(firstRef.Ent, new Pt(firstRef.X, firstRef.Y), secondRef.Ent, new Pt(secondRef.X, secondRef.Y), sharp ? 0 : cham[0], sharp ? 0 : cham[1]);
                else
                    res = Fillet.Run(firstRef.Ent, new Pt(firstRef.X, firstRef.Y), secondRef.Ent, new Pt(secondRef.X, secondRef.Y), sharp ? 0 : specR);
            }
            catch (Exception err)
            {
                Diagnostics.Report($"{(isChamfer ? "Chamfer" : "Fillet")} failed", err);
                res = null;
            }
            if (res == null)
            {
                ed.Ui.Log(isChamfer ? "Those objects cannot be chamfered." : "Those objects cannot be filleted with this radius.", "error");
            }
            else
            {
                var rr = res;
                ed.Commit(isChamfer ? "Chamfer" : "Fillet", () =>
                {
                    // A null side means that object shrank to nothing.
                    if (rr.E1 != null) ed.Drawing!.Replace(firstRef.Id, rr.E1);
                    else ed.Drawing!.Remove(firstRef.Id);
                    if (secondRef.Id != firstRef.Id)
                    {
                        if (rr.E2 != null) ed.Drawing!.Replace(secondRef.Id, rr.E2);
                        else ed.Drawing!.Remove(secondRef.Id);
                    }
                    var extra = rr.Arc ?? rr.Line;
                    if (extra != null) ed.Drawing!.Add(CmdUtil.Fresh(extra));
                });
            }
            if (!multiple) return;
        }
    }

    // ARRAYRECT -------------------------------------------------------------

    public static readonly CommandDef ARRAYRECT = new()
    {
        Name = "ARRAYRECT", Aliases = ["AR", "ARRAY"], Label = "Rectangular array", Icon = "array-rect",
        Run = (ed, _) => RunArrayRect(ed),
    };

    private static async Task RunArrayRect(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        ShowSelection(ed, ids);
        var x0 = double.PositiveInfinity;
        var y0 = double.PositiveInfinity;
        var x1 = double.NegativeInfinity;
        var y1 = double.NegativeInfinity;
        foreach (var id in ids)
        {
            var b = ed.Doc!.Index.Bounds(id);
            if (b == null) continue;
            x0 = Math.Min(x0, b[0]);
            y0 = Math.Min(y0, b[1]);
            x1 = Math.Max(x1, b[2]);
            y1 = Math.Max(y1, b[3]);
        }
        double w = 10, h = 10;
        if (double.IsFinite(x0))
        {
            var ww = (x1 - x0) * 1.5;
            w = ww != 0 ? ww : 10;
            var hh = (y1 - y0) * 1.5;
            h = hh != 0 ? hh : 10;
        }
        var c0 = await ed.GetNumber("Number of columns", new AskOpts { Default = ed.CmdState.ArrCols ?? 4, Min = 1, Max = 10000 });
        if (c0?.Num is not { } cv || !double.IsFinite(cv)) return;
        var r0 = await ed.GetNumber("Number of rows", new AskOpts { Default = ed.CmdState.ArrRows ?? 3, Min = 1, Max = 10000 });
        if (r0?.Num is not { } rv || !double.IsFinite(rv)) return;
        var cols = (int)Math.Max(1, Math.Floor(cv + 0.5));
        var rows = (int)Math.Max(1, Math.Floor(rv + 0.5));
        if (cols * rows * ids.Count > MaxArrayObjects)
        {
            ed.Ui.Log(TooMany, "error");
            return;
        }
        var dx = await ed.GetDistance("Distance between columns", new AskOpts { Default = ed.CmdState.ArrDx ?? w });
        if (dx?.Num is not { } dxv) return;
        var dy = await ed.GetDistance("Distance between rows", new AskOpts { Default = ed.CmdState.ArrDy ?? h });
        if (dy?.Num is not { } dyv) return;
        ed.CmdState.ArrCols = cols;
        ed.CmdState.ArrRows = rows;
        ed.CmdState.ArrDx = dxv;
        ed.CmdState.ArrDy = dyv;
        ed.Commit("Array", () =>
        {
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < cols; c++)
                {
                    if (r == 0 && c == 0) continue;
                    var m = Matrix2D.Translate(c * dxv, r * dyv);
                    foreach (var id in ids)
                    {
                        var e = ed.Drawing!.Get(id);
                        if (e == null) continue;
                        ed.Drawing!.Add(CmdUtil.Fresh(Transform.TransformEntity(e, m)));
                    }
                }
        });
        ed.ClearSelection();
    }

    // ARRAYPOLAR ------------------------------------------------------------

    public static readonly CommandDef ARRAYPOLAR = new()
    {
        Name = "ARRAYPOLAR", Aliases = ["ARP"], Label = "Polar array", Icon = "array-polar",
        Run = (ed, _) => RunArrayPolar(ed),
    };

    private static async Task RunArrayPolar(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        ShowSelection(ed, ids);
        var cAns = await ed.GetPoint("Center point of array");
        if (cAns?.Point is not { } c) return;
        var n0 = await ed.GetNumber("Number of items", new AskOpts { Default = ed.CmdState.PolarItems ?? 6, Min = 2, Max = 10000 });
        if (n0?.Num is not { } nv || !double.IsFinite(nv)) return;
        var n = (int)Math.Max(2, Math.Floor(nv + 0.5));
        if (n * ids.Count > MaxArrayObjects)
        {
            ed.Ui.Log(TooMany, "error");
            return;
        }
        double fill;
        for (;;)
        {
            var fa = await ed.GetAngle("Angle to fill (+ counter-clockwise, - clockwise)", new AskOpts { Default = CmdUtil.Tau });
            if (fa?.Num is not { } fv) return;
            // A zero angle would stack every copy on the original.
            if (Math.Abs(fv) > 1e-9)
            {
                fill = fv;
                break;
            }
            ed.Ui.Log("The angle to fill cannot be zero.", "error");
        }
        var rot = await ed.GetKeyword("Rotate items as copied?", Input.Opts("Yes", "No"), "yes");
        if (rot == null) return;
        ed.CmdState.PolarItems = n;
        var full = Math.Abs(Math.Abs(fill) - CmdUtil.Tau) < 1e-9;
        var step = full ? fill / n : fill / (n - 1);
        ed.Commit("Polar array", () =>
        {
            for (var i = 1; i < n; i++)
            {
                var a = step * i;
                var m = Matrix2D.Rotate(a, c.X, c.Y);
                foreach (var id in ids)
                {
                    var e = ed.Drawing!.Get(id);
                    if (e == null) continue;
                    if (rot == "no")
                    {
                        // Move each object along the arc without turning it.
                        var b = ed.Doc!.Index.Bounds(id);
                        var ctrX = b != null ? (b[0] + b[2]) / 2 : c.X;
                        var ctrY = b != null ? (b[1] + b[3]) / 2 : c.Y;
                        var p = m.Apply(ctrX, ctrY);
                        ed.Drawing!.Add(CmdUtil.Fresh(Transform.TransformEntity(e, Matrix2D.Translate(p.X - ctrX, p.Y - ctrY))));
                    }
                    else ed.Drawing!.Add(CmdUtil.Fresh(Transform.TransformEntity(e, m)));
                }
            }
        });
        ed.ClearSelection();
    }

    // STRETCH ---------------------------------------------------------------

    public static readonly CommandDef STRETCH = new()
    {
        Name = "STRETCH", Aliases = ["S"], Label = "Stretch", Icon = "stretch",
        Run = (ed, _) => RunStretch(ed),
    };

    private static async Task RunStretch(Editor ed)
    {
        ed.ClearSelection();
        var aAns = await ed.GetPoint("First corner of crossing window");
        if (aAns?.Point is not { } a) return;
        var bAns = await ed.GetPoint("Opposite corner", new AskOpts
        {
            Base = a,
            Rubber = false,
            NoSnap = true,
            OnMove = p =>
            {
                var s1 = ed.Camera.ToScreen(a.X, a.Y);
                var s2 = ed.Camera.ToScreen(p.X, p.Y);
                ed.Window = new WindowBox { X1 = s1.X, Y1 = s1.Y, X2 = s2.X, Y2 = s2.Y, Crossing = true };
            },
        });
        ed.Window = null;
        if (bAns?.Point is not { } b) return;
        var rect = new[] { Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y) };
        var ids = ed.WindowSelect(rect[0], rect[1], rect[2], rect[3], true);
        if (ids.Count == 0) return;
        bool Inside(double x, double y) => x >= rect[0] && x <= rect[2] && y >= rect[1] && y <= rect[3];
        List<(int Id, Entity E)> StretchAll(double dx, double dy)
        {
            var output = new List<(int, Entity)>();
            foreach (var id in ids)
            {
                var e = ed.Drawing!.Get(id);
                if (e != null) output.Add((id, StretchEntity(e, Inside, dx, dy)));
            }
            return output;
        }
        await WhileSelected(ed, ids, async () =>
        {
            var baseAns = await ed.GetPoint("Base point");
            if (baseAns?.Point is not { } basePt) return 0;
            ed.Renderer.SetHidden(new HashSet<int>(ids));
            var to = await ed.GetPoint("Second point", new AskOpts
            {
                Base = basePt,
                Preview = p => StretchAll(p.X - basePt.X, p.Y - basePt.Y).Select(x => x.E).ToList(),
            });
            ed.Renderer.SetHidden(new HashSet<int>());
            if (to?.Point is not { } toP) return 0;
            ed.Commit("Stretch", () =>
            {
                foreach (var (id, e) in StretchAll(toP.X - basePt.X, toP.Y - basePt.Y)) ed.Drawing!.Replace(id, e);
            });
            return 0;
        });
    }

    /// <summary>Move the parts of an entity whose defining points lie inside the window.</summary>
    public static Entity StretchEntity(Entity e, Func<double, double, bool> inside, double dx, double dy)
    {
        (double X, double Y) Mv(double x, double y) => inside(x, y) ? (x + dx, y + dy) : (x, y);
        switch (e)
        {
            case LineEntity l:
            {
                var (x1, y1) = Mv(l.X1, l.Y1);
                var (x2, y2) = Mv(l.X2, l.Y2);
                return EntityOps.Update(l, o => { o.X1 = x1; o.Y1 = y1; o.X2 = x2; o.Y2 = y2; });
            }
            case PolylineEntity p:
            {
                var pts = new List<double>(p.Pts);
                for (var i = 0; i + 1 < pts.Count; i += 3)
                {
                    var (x, y) = Mv(pts[i], pts[i + 1]);
                    pts[i] = x;
                    pts[i + 1] = y;
                }
                return EntityOps.Update(p, o => o.Pts = pts);
            }
            case ArcEntity arc:
            {
                var sx = arc.Cx + arc.R * Math.Cos(arc.Start);
                var sy = arc.Cy + arc.R * Math.Sin(arc.Start);
                var tx = arc.Cx + arc.R * Math.Cos(arc.End);
                var ty = arc.Cy + arc.R * Math.Sin(arc.End);
                var ins = inside(sx, sy);
                var intt = inside(tx, ty);
                if (ins && intt) return Transform.TransformEntity(arc, Matrix2D.Translate(dx, dy));
                if (!ins && !intt) return arc;
                // One end moves: the arc through the new ends with the same height
                // over its chord (the sagitta), on the same side.
                var sweep = Vec.CcwSweep(arc.Start, arc.End);
                var height = arc.R * (1 - Math.Cos(sweep / 2));
                if (ins) { sx += dx; sy += dy; }
                else { tx += dx; ty += dy; }
                var chord = Math.Sqrt((tx - sx) * (tx - sx) + (ty - sy) * (ty - sy));
                if (!(chord > 1e-300)) return arc;
                var bulge = 2 * height / chord;
                var a = Math.Abs(bulge) > Bulge.BulgeEps ? Bulge.ArcFromBulge(sx, sy, tx, ty, bulge) : (BulgeArc?)null;
                if (a is not { } ra || !double.IsFinite(ra.R + ra.Cx + ra.Cy)) return arc;
                return EntityOps.Update(arc, o =>
                {
                    o.Cx = ra.Cx;
                    o.Cy = ra.Cy;
                    o.R = ra.R;
                    o.Start = ra.A0;
                    o.End = ra.A1;
                });
            }
            case DimensionEntity dim:
            {
                // Definition points (the angular vertex too) move one by one; with all
                // of them inside, the whole dimension moves with its line.
                var pts = new List<(double X, double Y)> { (dim.X1, dim.Y1), (dim.X2, dim.Y2) };
                if (dim.DimType == "angular") pts.Add((dim.X3, dim.Y3));
                if (pts.All(q => inside(q.X, q.Y))) return Transform.TransformEntity(dim, Matrix2D.Translate(dx, dy));
                var output = (DimensionEntity)dim.Clone();
                if (inside(dim.X1, dim.Y1)) { output.X1 += dx; output.Y1 += dy; }
                if (inside(dim.X2, dim.Y2)) { output.X2 += dx; output.Y2 += dy; }
                if (dim.DimType == "angular" && inside(dim.X3, dim.Y3)) { output.X3 += dx; output.Y3 += dy; }
                return output;
            }
            case HatchEntity hatch:
            {
                // Boundary vertices stretch like a polyline's.
                var loops = new List<List<double>>(hatch.Loops.Count);
                foreach (var l in hatch.Loops)
                {
                    var q = new List<double>(l);
                    for (var i = 0; i + 1 < q.Count; i += 3)
                    {
                        var (x, y) = Mv(q[i], q[i + 1]);
                        q[i] = x;
                        q[i + 1] = y;
                    }
                    loops.Add(q);
                }
                return EntityOps.Update(hatch, o => o.Loops = loops);
            }
            case LeaderEntity leader:
            {
                var pts = new List<double>(leader.Pts);
                for (var i = 0; i + 1 < pts.Count; i += 2)
                {
                    var (x, y) = Mv(pts[i], pts[i + 1]);
                    pts[i] = x;
                    pts[i + 1] = y;
                }
                return EntityOps.Update(leader, o => o.Pts = pts);
            }
            case SplineEntity sp:
            {
                var ctrl = new List<double>(sp.Ctrl);
                for (var i = 0; i + 1 < ctrl.Count; i += 2)
                {
                    var (x, y) = Mv(ctrl[i], ctrl[i + 1]);
                    ctrl[i] = x;
                    ctrl[i + 1] = y;
                }
                var fit = new List<double>(sp.Fit);
                for (var i = 0; i + 1 < fit.Count; i += 2)
                {
                    var (x, y) = Mv(fit[i], fit[i + 1]);
                    fit[i] = x;
                    fit[i + 1] = y;
                }
                // A spline defined by fit points is rebuilt through them so curve and data agree.
                if (fit.Count >= 4 && Spline.Refit(sp, fit) is { } g)
                {
                    var gg = g;
                    return EntityOps.Update(sp, o =>
                    {
                        o.Degree = gg.Degree;
                        o.Ctrl = gg.Ctrl;
                        o.Knots = gg.Knots;
                        o.Fit = fit;
                    });
                }
                return EntityOps.Update(sp, o => { o.Ctrl = ctrl; o.Fit = fit; });
            }
            default:
            {
                // Objects with a single reference point move when it is inside.
                if (RefPoint(e) is { } rp && inside(rp.X, rp.Y)) return Transform.TransformEntity(e, Matrix2D.Translate(dx, dy));
                return e;
            }
        }
    }

    private static (double X, double Y)? RefPoint(Entity e) => e switch
    {
        CircleEntity c => (c.Cx, c.Cy),
        EllipseEntity el => (el.Cx, el.Cy),
        PointEntity p => (p.X, p.Y),
        TextEntity t => (t.X, t.Y),
        MTextEntity m => (m.X, m.Y),
        InsertEntity ins => (ins.X, ins.Y),
        XLineEntity x => (x.X, x.Y),
        RayEntity r => (r.X, r.Y),
        _ => null,
    };

    // BREAK -----------------------------------------------------------------

    public static readonly CommandDef BREAK = new()
    {
        Name = "BREAK", Aliases = ["BR"], Label = "Break", Icon = "break",
        Run = (ed, _) => RunBreak(ed),
    };

    private static async Task RunBreak(Editor ed)
    {
        ed.ClearSelection();
        var pick = await ed.GetEntity("Select object (the pick point is the first break point)", new AskOpts
        {
            Filter = e => e is LineEntity or XLineEntity or RayEntity or CircleEntity or ArcEntity or EllipseEntity or PolylineEntity,
        });
        if (pick == null || pick.Option != null || pick.Entity is not { } pr) return;
        // "@" for the second point means the first one: break without a gap.
        ed.LastPoint = new Pt(pr.X, pr.Y);
        var pts = await WhileSelected<(Pt A, Pt B)?>(ed, [pr.Id], async () =>
        {
            var p2 = await ed.GetPoint("Second break point", new AskOpts { Options = Input.Opts("First point") });
            if (p2 == null) return null;
            if (p2.Point is { } p2P) return (new Pt(pr.X, pr.Y), p2P);
            var a = await ed.GetPoint("First break point");
            if (a?.Point is not { } aP) return null;
            var b = await ed.GetPoint("Second break point", new AskOpts { Base = aP });
            return b?.Point is { } bP ? (aP, bP) : ((Pt A, Pt B)?)null;
        });
        if (pts == null) return;
        var (p1, p2b) = pts.Value;
        List<Entity>? output = null;
        try
        {
            var c1 = Nearest.ClosestPoint(pr.Ent, p1.X, p1.Y);
            var c2 = Nearest.ClosestPoint(pr.Ent, p2b.X, p2b.Y);
            if (c1 != null && c2 != null) output = Break.BreakEntity(pr.Ent, c1.X, c1.Y, c2.X, c2.Y);
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Break failed for {pr.Ent.Type} #{pr.Id}", err);
            output = null;
        }
        if (output == null)
        {
            ed.Ui.Log("That object cannot be broken there.", "error");
            return;
        }
        var pieces = output;
        ed.Commit("Break", () =>
        {
            ed.Drawing!.Remove(pr.Id);
            foreach (var e in pieces) ed.Drawing!.Add(CmdUtil.Fresh(e));
        });
    }

    public static readonly CommandDef BREAKATPOINT = new()
    {
        Name = "BREAKATPOINT", Aliases = ["BAP"], Label = "Break at point", Icon = "break-point",
        Run = (ed, _) => RunBreakAtPoint(ed),
    };

    private static async Task RunBreakAtPoint(Editor ed)
    {
        ed.ClearSelection();
        var pick = await ed.GetEntity("Select object to break", new AskOpts
        {
            Filter = e => e is LineEntity or ArcEntity or EllipseEntity or PolylineEntity or SplineEntity,
        });
        if (pick == null || pick.Option != null || pick.Entity is not { } pr) return;
        var p = await WhileSelected(ed, [pr.Id], () => ed.GetPoint("Break point"));
        if (p?.Point is not { } pP) return;
        List<Entity>? output = null;
        try
        {
            var c = Nearest.ClosestPoint(pr.Ent, pP.X, pP.Y);
            if (c != null) output = Break.BreakAtPoint(pr.Ent, c.X, c.Y);
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Break failed for {pr.Ent.Type} #{pr.Id}", err);
            output = null;
        }
        if (output == null || output.Count == 0)
        {
            ed.Ui.Log("That object cannot be broken there.", "error");
            return;
        }
        var pieces = output;
        ed.Commit("Break at point", () =>
        {
            ed.Drawing!.Remove(pr.Id);
            foreach (var e in pieces) ed.Drawing!.Add(CmdUtil.Fresh(e));
        });
    }

    // JOIN ------------------------------------------------------------------

    public static readonly CommandDef JOIN = new()
    {
        Name = "JOIN", Aliases = ["J"], Label = "Join", Icon = "join",
        Run = (ed, _) => RunJoin(ed),
    };

    private static async Task RunJoin(Editor ed)
    {
        var ids = await ed.GetSelection("Select objects to join");
        if (ids.Count < 2)
        {
            if (ids.Count > 0) ed.Ui.Log("Select at least two objects to join.", "error");
            return;
        }
        var ents = new List<Entity>();
        foreach (var id in ids)
            if (ed.Drawing!.Get(id) is { } e) ents.Add(e);
        // Endpoints must meet within a tolerance relative to the size of the
        // selection; a non-positive tolerance picks that default.
        JoinResult? res;
        try
        {
            res = Join.JoinEntities(ents, 0);
        }
        catch (Exception err)
        {
            Diagnostics.Report("Join failed", err);
            res = null;
        }
        if (res == null || res.ConsumedIds.Count == 0)
        {
            ed.Ui.Log("Nothing could be joined. Objects must touch end to end.", "error");
            return;
        }
        var joined = res;
        ed.Commit("Join", () =>
        {
            foreach (var id in joined.ConsumedIds) ed.Drawing!.Remove(id);
            foreach (var e in joined.Result) ed.Drawing!.Add(CmdUtil.Fresh(e));
        });
        ed.ClearSelection();
        ed.Ui.Log(Loc.F("{0} objects joined into {1}", joined.ConsumedIds.Count, joined.Result.Count), "muted");
    }

    // EXPLODE ---------------------------------------------------------------

    /// <summary>Plain entities that an entity breaks into, or null if it cannot be exploded.</summary>
    public static List<Entity>? ExplodeOne(Editor ed, Entity e)
    {
        var d = ed.Drawing!;
        switch (e)
        {
            case PolylineEntity p:
                return Explode.ExplodePolyline(p);
            case InsertEntity ins:
            {
                var block = d.Blocks.GetValueOrDefault(ins.Name);
                if (block == null) return null;
                var m = Emit.InsertMatrix(ins, block);
                var overrideColor = Emit.OverridesContentColor(ins);
                var output = new List<Entity>();
                foreach (var sub in block.Entities)
                {
                    var t = Transform.TransformEntity(sub, m);
                    t.Layer = sub.Layer == "0" ? ins.Layer : sub.Layer;
                    if (sub.Color == Schema.ColorByBlock ||
                        (overrideColor && (sub.TrueColor != null || sub.Color != Schema.ColorByLayer)))
                    {
                        t.Color = ins.Color;
                        t.TrueColor = ins.TrueColor;
                    }
                    t.Lineweight = sub.Lineweight == Schema.LwByBlock ? ins.Lineweight : sub.Lineweight;
                    t.Linetype = sub.Linetype == "ByBlock" ? ins.Linetype : sub.Linetype;
                    output.Add(t);
                }
                return output;
            }
            case DimensionEntity:
            case LeaderEntity:
            {
                var ds = Dims.DimStyleOf(d, e is LeaderEntity ldr ? ldr.Style : ((DimensionEntity)e).Style);
                var g = e is LeaderEntity lea ? Dims.BuildLeader(lea, ds) : Dims.BuildDimension((DimensionEntity)e, ds, d.Header);
                var output = new List<Entity>();
                void Base(Entity t)
                {
                    t.Layer = e.Layer;
                    t.Color = e.Color;
                    t.Linetype = "ByLayer";
                    t.Lineweight = e.Lineweight;
                    t.Ltscale = 1;
                }
                foreach (var line in g.Lines)
                {
                    if (line.Pts.Length == 4 && !line.Closed)
                    {
                        var ln = new LineEntity { X1 = line.Pts[0], Y1 = line.Pts[1], X2 = line.Pts[2], Y2 = line.Pts[3] };
                        Base(ln);
                        output.Add(ln);
                    }
                    else
                    {
                        var pts = new List<double>(line.Pts.Length / 2 * 3);
                        for (var i = 0; i + 1 < line.Pts.Length; i += 2)
                        {
                            pts.Add(line.Pts[i]);
                            pts.Add(line.Pts[i + 1]);
                            pts.Add(0);
                        }
                        var pl = new PolylineEntity { Pts = pts, Closed = line.Closed, Width = 0 };
                        Base(pl);
                        output.Add(pl);
                    }
                }
                foreach (var fill in g.Fills)
                {
                    var h = new HatchEntity { Pattern = "SOLID", Scale = 1, Angle = 0 };
                    foreach (var ring in fill)
                    {
                        var loop = new List<double>(ring.Length / 2 * 3);
                        for (var i = 0; i + 1 < ring.Length; i += 2)
                        {
                            loop.Add(ring[i]);
                            loop.Add(ring[i + 1]);
                            loop.Add(0);
                        }
                        h.Loops.Add(loop);
                    }
                    Base(h);
                    output.Add(h);
                }
                if (g.Text is { Value: not "" } txt)
                {
                    var ten = (TextEntity)txt.Clone();
                    ten.Style = ds.TextStyle;
                    ten.WidthFactor = 1;
                    ten.Oblique = 0;
                    Base(ten);
                    output.Add(ten);
                }
                return output;
            }
            case MTextEntity mt:
            {
                // One text per laid-out line (paragraphs and word wrap), aligned like
                // the attachment so every line stays where it was drawn.
                var st = d.TextStyles.GetValueOrDefault(mt.Style);
                var lines = TextLayout.MTextLines(mt, st).Where(l => l.Value.Trim().Length > 0).ToList();
                if (lines.Count == 0) return null;
                var wf = st != null && st.WidthFactor > 0 ? st.WidthFactor : 1;
                var oblique = st?.Oblique ?? 0;
                var output = new List<Entity>();
                foreach (var line in lines)
                {
                    var ten = new TextEntity
                    {
                        X = line.X,
                        Y = line.Y,
                        Value = line.Value,
                        H = mt.H,
                        Rot = mt.Rot,
                        Style = mt.Style,
                        Halign = line.Halign,
                        Valign = "baseline",
                        WidthFactor = wf,
                        Oblique = oblique,
                    };
                    mt.CopyPropsTo(ten);
                    output.Add(ten);
                }
                return output;
            }
            case HatchEntity h:
            {
                var pat = HatchPattern.HatchPatternOf(h);
                if (pat != null)
                {
                    // A pattern hatch breaks into its pattern lines, drawn as before (unbroken).
                    var rings = HatchFill.LoopsToRings(h.Loops);
                    var res = HatchFill.PatternSegments(rings, pat.Families, h.Scale != 0 ? h.Scale : 1, h.Angle);
                    if (res.Truncated) return null;
                    var output = new List<Entity>();
                    void Base(Entity t)
                    {
                        t.Layer = h.Layer;
                        t.Color = h.Color;
                        t.Linetype = "Continuous";
                        t.Lineweight = h.Lineweight;
                        t.Ltscale = 1;
                    }
                    var s = res.Segs;
                    for (var i = 0; i + 3 < s.Length; i += 4)
                    {
                        var ln = new LineEntity { X1 = s[i], Y1 = s[i + 1], X2 = s[i + 2], Y2 = s[i + 3] };
                        Base(ln);
                        output.Add(ln);
                    }
                    var dots = res.Dots;
                    for (var i = 0; i + 1 < dots.Length; i += 2)
                    {
                        var pt = new PointEntity { X = dots[i], Y = dots[i + 1] };
                        Base(pt);
                        output.Add(pt);
                    }
                    return output.Count > 0 ? output : null;
                }
                // An unknown pattern name has no definition to break into.
                if (h.Pattern != "SOLID") return null;
                // A solid fill breaks into its boundary.
                var solid = new List<Entity>();
                foreach (var l in h.Loops)
                {
                    var pl = new PolylineEntity
                    {
                        Pts = new List<double>(l),
                        Closed = true,
                        Width = 0,
                        Layer = h.Layer,
                        Color = h.Color,
                        Linetype = h.Linetype,
                        Lineweight = h.Lineweight,
                        Ltscale = h.Ltscale,
                    };
                    solid.Add(pl);
                }
                return solid;
            }
        }
        return null;
    }

    public static readonly CommandDef EXPLODE = new()
    {
        Name = "EXPLODE", Aliases = ["X"], Label = "Explode", Icon = "explode",
        Run = (ed, _) => RunExplode(ed),
    };

    private static async Task RunExplode(Editor ed)
    {
        var ids = ed.InDrawOrder(await ed.GetSelection());
        if (ids.Count == 0) return;
        var count = 0;
        ed.Commit("Explode", () =>
        {
            foreach (var id in ids)
            {
                var e = ed.Drawing!.Get(id);
                if (e == null) continue;
                var parts = ExplodeOne(ed, e);
                if (parts == null) continue;
                ed.Drawing!.Remove(id);
                foreach (var p in parts) ed.Drawing!.Add(CmdUtil.Fresh(p));
                count++;
            }
        });
        ed.ClearSelection();
        if (count == 0) ed.Ui.Log("None of the selected objects can be exploded.", "error");
        else ed.Ui.Log(Loc.F("{0} object{1} exploded", count, count == 1 ? "" : "s"), "muted");
    }

    // LENGTHEN --------------------------------------------------------------

    public static readonly CommandDef LENGTHEN = new()
    {
        Name = "LENGTHEN", Aliases = ["LEN"], Label = "Lengthen", Icon = "lengthen",
        Run = (ed, _) => RunLengthen(ed),
    };

    private static async Task RunLengthen(Editor ed)
    {
        ed.ClearSelection();
        var mode = await ed.GetKeyword("Measure", Input.Opts("Delta", "Total", "Percent"), ed.CmdState.LenMode ?? "delta");
        if (mode == null) return;
        ed.CmdState.LenMode = mode;
        var label = mode switch
        {
            "total" => "Total length",
            "percent" => "Percent of current length",
            _ => "Length to add (negative to shorten)",
        };
        var def = ed.CmdState.LenValues != null && ed.CmdState.LenValues.TryGetValue(mode, out var saved)
            ? saved
            : mode == "percent" ? 100 : 1;
        // A percentage is a plain number, not a length in drawing units.
        double v;
        if (mode == "percent")
        {
            var num = await ed.GetNumber(label, new AskOpts { Default = def, Min = 0 });
            if (num?.Num is not { } nv) return;
            v = nv;
        }
        else
        {
            var num = await ed.GetDistance(label, new AskOpts { Default = def });
            if (num?.Num is not { } nv) return;
            v = nv;
        }
        ed.CmdState.LenValues ??= new Dictionary<string, double>();
        ed.CmdState.LenValues[mode] = v;
        for (;;)
        {
            var pick = await ed.GetEntity("Select an end to change (Enter to finish)", new AskOpts
            {
                Filter = e => e is LineEntity or ArcEntity,
            });
            if (pick == null || pick.Option != null || pick.Entity is not { } pr) return;
            var e = pr.Ent;
            if (Measure.LengthOf(e) is not { } len || !(len > 1e-12))
            {
                // A zero-length line has no direction to grow along.
                ed.Ui.Log("That object has no length to change.", "error");
                continue;
            }
            var target = mode == "delta" ? len + v : mode == "total" ? v : len * v / 100;
            if (!(target > 1e-12))
            {
                ed.Ui.Log("The new length must be greater than zero.", "error");
                continue;
            }
            Entity next;
            if (e is LineEntity l)
            {
                var nearStart = Math.Sqrt((pr.X - l.X1) * (pr.X - l.X1) + (pr.Y - l.Y1) * (pr.Y - l.Y1))
                              < Math.Sqrt((pr.X - l.X2) * (pr.X - l.X2) + (pr.Y - l.Y2) * (pr.Y - l.Y2));
                var ux = (l.X2 - l.X1) / len;
                var uy = (l.Y2 - l.Y1) / len;
                next = EntityOps.Update(l, o =>
                {
                    if (nearStart)
                    {
                        o.X1 = l.X2 - ux * target;
                        o.Y1 = l.Y2 - uy * target;
                    }
                    else
                    {
                        o.X2 = l.X1 + ux * target;
                        o.Y2 = l.Y1 + uy * target;
                    }
                });
            }
            else
            {
                var arc = (ArcEntity)e;
                var sweep = target / arc.R;
                if (sweep >= CmdUtil.Tau)
                {
                    ed.Ui.Log("That length would close the arc.", "error");
                    continue;
                }
                var psx = arc.Cx + arc.R * Math.Cos(arc.Start);
                var psy = arc.Cy + arc.R * Math.Sin(arc.Start);
                var pex = arc.Cx + arc.R * Math.Cos(arc.End);
                var pey = arc.Cy + arc.R * Math.Sin(arc.End);
                var nearStart = Math.Sqrt((pr.X - psx) * (pr.X - psx) + (pr.Y - psy) * (pr.Y - psy))
                              < Math.Sqrt((pr.X - pex) * (pr.X - pex) + (pr.Y - pey) * (pr.Y - pey));
                next = EntityOps.Update(arc, o =>
                {
                    if (nearStart) o.Start = CmdUtil.Norm(arc.End - sweep);
                    else o.End = CmdUtil.Norm(arc.Start + sweep);
                });
            }
            ed.Commit("Lengthen", () => ed.Drawing!.Replace(pr.Id, next));
        }
    }

    // MATCHPROP -------------------------------------------------------------

    public static readonly CommandDef MATCHPROP = new()
    {
        Name = "MATCHPROP", Aliases = ["MA", "PAINTER"], Label = "Match properties", Icon = "match-props",
        Run = (ed, _) => RunMatchProp(ed),
    };

    private static async Task RunMatchProp(Editor ed)
    {
        ed.ClearSelection();
        var src = await ed.GetEntity("Select source object");
        if (src == null || src.Option != null || src.Entity is not { } sr) return;
        var s = sr.Ent;
        await WhileSelected(ed, [sr.Id], async () =>
        {
            for (;;)
            {
                var dst = await ed.GetEntity("Select destination object (Enter to finish)");
                if (dst == null || dst.Option != null || dst.Entity is not { } dr) break;
                var d = dr.Ent;
                var clone = d.Clone();
                clone.Layer = s.Layer;
                clone.Color = s.Color;
                clone.Linetype = s.Linetype;
                clone.Lineweight = s.Lineweight;
                clone.Ltscale = s.Ltscale;
                switch (clone)
                {
                    case TextEntity dt when s is TextEntity st: dt.H = st.H; dt.Style = st.Style; break;
                    case TextEntity dt when s is MTextEntity sm: dt.H = sm.H; dt.Style = sm.Style; break;
                    case MTextEntity dm when s is MTextEntity sm2: dm.H = sm2.H; dm.Style = sm2.Style; break;
                    case MTextEntity dm when s is TextEntity st2: dm.H = st2.H; dm.Style = st2.Style; break;
                    case DimensionEntity dd when s is DimensionEntity sd: dd.Style = sd.Style; break;
                    case HatchEntity dh when s is HatchEntity sh:
                        // the imported definition and mirroring are part of the pattern's look
                        dh.Pattern = sh.Pattern;
                        dh.Scale = sh.Scale;
                        dh.Angle = sh.Angle;
                        dh.Families = sh.Families?.Select(f => f with { Dashes = f.Dashes == null ? null : new List<double>(f.Dashes) }).ToList();
                        dh.Mirror = sh.Mirror;
                        break;
                }
                ed.Commit("Match properties", () => ed.Drawing!.Replace(dr.Id, clone));
            }
            return 0;
        });
    }

    // DRAWORDER -------------------------------------------------------------

    public static readonly CommandDef DRAWORDER = new()
    {
        Name = "DRAWORDER", Aliases = ["DR"], Label = "Draw order", Icon = "draw-order",
        Run = (ed, args) => RunDrawOrder(ed, args as string),
    };

    private static async Task RunDrawOrder(Editor ed, string? whereArg)
    {
        var ids = await ed.GetSelection();
        if (ids.Count == 0) return;
        var where = whereArg;
        if (where == null)
        {
            where = await ed.GetKeyword("Draw order", new List<PromptOption>
            {
                new("F", "Front", "front"),
                new("B", "Back", "back"),
            }, "front");
        }
        if (where == null) return;
        ed.Commit("Draw order", () =>
        {
            // Objects ordered together form one draw-order band (see drawBands).
            var group = ed.Drawing!.NewId();
            foreach (var id in ids)
            {
                var e = ed.Drawing!.Get(id);
                if (e == null) continue;
                var c = e.Clone();
                c.OrderGroup = group;
                ed.Drawing!.Replace(id, c);
            }
            ed.Drawing!.Reorder(ids, where == "front");
        });
        ed.ClearSelection();
    }

    // ALIGN -----------------------------------------------------------------

    public static readonly CommandDef ALIGN = new()
    {
        Name = "ALIGN", Aliases = ["AL"], Label = "Align", Icon = "align",
        Run = (ed, _) => RunAlign(ed),
    };

    private static async Task RunAlign(Editor ed)
    {
        var ids = await ed.GetSelection();
        if (ids.Count == 0) return;
        ShowSelection(ed, ids);
        var s1Ans = await ed.GetPoint("First source point");
        if (s1Ans?.Point is not { } s1) return;
        var d1Ans = await ed.GetPoint("First destination point", new AskOpts { Base = s1 });
        if (d1Ans?.Point is not { } d1) return;
        // Each pair of points gives a direction (and a length to scale by), so
        // the second point of a pair cannot sit on the first.
        Pt? s2 = null;
        for (;;)
        {
            var a = await ed.GetPoint("Second source point (Enter to only move)");
            if (a == null || a.Option != null) break;
            if (a.Point is { } ap && CmdUtil.Dist(s1, ap) > 1e-12)
            {
                s2 = ap;
                break;
            }
            ed.Ui.Log("The second source point must differ from the first.", "error");
        }
        if (s2 == null)
        {
            TransformAll(ed, ids, Matrix2D.Translate(d1.X - s1.X, d1.Y - s1.Y), false, "Align");
            ed.ClearSelection();
            return;
        }
        Pt d2;
        for (;;)
        {
            var a = await ed.GetPoint("Second destination point", new AskOpts { Base = s2.Value });
            if (a?.Point is not { } ap) return;
            if (CmdUtil.Dist(d1, ap) > 1e-12)
            {
                d2 = ap;
                break;
            }
            ed.Ui.Log("The second destination point must differ from the first.", "error");
        }
        var scale = await ed.GetKeyword("Scale objects to the alignment points?", Input.Opts("Yes", "No"), "no");
        if (scale == null) return;
        var ang = CmdUtil.AngleOf(d1, d2) - CmdUtil.AngleOf(s1, s2.Value);
        var m = Matrix2D.Multiply(Matrix2D.Rotate(ang, d1.X, d1.Y), Matrix2D.Translate(d1.X - s1.X, d1.Y - s1.Y));
        if (scale == "yes")
        {
            var k = CmdUtil.Dist(d1, d2) / CmdUtil.Dist(s1, s2.Value);
            m = Matrix2D.Multiply(Matrix2D.Scale(k, d1.X, d1.Y), m);
        }
        TransformAll(ed, ids, m, false, "Align");
        ed.ClearSelection();
    }

    public static IReadOnlyList<CommandDef> All =>
    [
        ERASE, MOVE, COPY, ROTATE, SCALE, MIRROR, OFFSET, TRIM, EXTEND, FILLET, CHAMFER,
        ARRAYRECT, ARRAYPOLAR, STRETCH, BREAK, BREAKATPOINT, JOIN, EXPLODE, LENGTHEN,
        MATCHPROP, DRAWORDER, ALIGN,
    ];
}
