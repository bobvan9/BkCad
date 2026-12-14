// Ported from reference/everything/src/cad/src/editor/editor.js (AGPL-3.0-only).
//
// Grip editing: stretch the hot grip, or press Space/Enter to cycle through
// move, rotate, scale and mirror for the whole selection.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor;

internal static class GripEdit
{
    private sealed class HotGrip
    {
        public int Id;
        public Entity Ent = null!;
        public List<int> Idx = new();
    }

    /// <summary>Objects whose grips are a list of vertices.</summary>
    private static readonly HashSet<EntityType> VertexGrips =
        [EntityType.Polyline, EntityType.Spline, EntityType.Leader, EntityType.Hatch];

    public static async Task RunAsync(Editor ed, Grip grip, bool fromPointer)
    {
        string[] modes = ["stretch", "move", "rotate", "scale", "mirror"];
        var mode = 0;
        var basePt = new Pt(grip.X, grip.Y);
        var copy = false;
        // Objects on layers locked since they were selected stay put.
        var ids = ed.InDrawOrder(ed.Selection.Where(ed.Editable).ToList());
        ed.HotGrip = grip;
        var options = new List<PromptOption>
        {
            new("B", "Base point", "base"),
            new("C", "Copy", "copy"),
            new("X", "Exit", "exit"),
        };
        try
        {
            for (;;)
            {
                var m = modes[mode];
                var label = m switch
                {
                    "stretch" => "Stretch to point",
                    "move" => "Move to point",
                    "rotate" => "Rotation angle",
                    "scale" => "Scale factor",
                    _ => "Second point of mirror line",
                };
                Matrix2D MatrixFor(Pt p) => GripMatrix(m, basePt, p);
                if (m == "stretch")
                {
                    var hot = CoincidentGrips(ed, ids, grip);
                    IReadOnlyList<Entity> Stretched(Pt p)
                    {
                        // The grip moves by base -> point (base is the grip unless Base point moved it).
                        var x = grip.X + p.X - basePt.X;
                        var y = grip.Y + p.Y - basePt.Y;
                        return hot.Select(h => h.Idx.Aggregate(h.Ent, (e, i) => GripOps.ApplyGrip(e, i, x, y))).ToList();
                    }
                    ed.Renderer.SetHidden(new HashSet<int>(hot.Select(h => h.Id)));
                    ed.Renderer.SetDragMatrix(null);
                    var r = await ed.GetPoint(Loc.F("{0} (Space for next mode)", Loc.T(label)),
                        new AskOpts { Base = basePt, Options = options, Drag = fromPointer, Preview = Stretched });
                    fromPointer = false;
                    if (r == null)
                    {
                        mode = (mode + 1) % modes.Length;
                        continue;
                    }
                    if (r.Option == "exit") return;
                    if (r.Option == "base")
                    {
                        var b = await ed.GetPoint("Base point");
                        if (b?.Point is { } bp) basePt = bp;
                        continue;
                    }
                    if (r.Option == "copy")
                    {
                        copy = true;
                        continue;
                    }
                    var stretched = Stretched(r.Point!.Value);
                    var hotIds = hot.Select(h => h.Id).ToList();
                    ed.Commit("Stretch", () =>
                    {
                        for (var k = 0; k < hotIds.Count; k++)
                        {
                            if (copy) ed.Drawing!.Add(WithNewId(stretched[k]));
                            else ed.Drawing!.Replace(hotIds[k], stretched[k]);
                        }
                    });
                    if (!copy) return;
                    continue;
                }
                ed.Renderer.SetHidden(null);
                var ask = new AskOpts { Base = basePt, Options = options, OnMove = p => ed.Renderer.SetDragMatrix(MatrixFor(p)) };
                var prompt = Loc.F("{0} (Space for next mode)", Loc.T(label));
                Answer? rr;
                if (m == "rotate")
                {
                    rr = await ed.GetAngle(prompt, ask);
                    if (rr?.Num is { } ang) rr = Answer.FromPoint(basePt.X + Math.Cos(ang), basePt.Y + Math.Sin(ang));
                }
                else if (m == "scale")
                {
                    var scaleAsk = ask.Clone();
                    scaleAsk.Factor = true;
                    rr = await ed.GetDistance(prompt, scaleAsk);
                    if (rr != null && rr.Point == null && rr.Option == null)
                    {
                        var k = rr.Num ?? double.NaN;
                        if (!(k > 0))
                        {
                            ed.Ui.Log("The scale factor must be greater than zero.", "error");
                            continue;
                        }
                        rr = Answer.FromPoint(basePt.X + k, basePt.Y);
                    }
                }
                else rr = await ed.GetPoint(prompt, ask);
                if (rr == null)
                {
                    mode = (mode + 1) % modes.Length;
                    continue;
                }
                if (rr.Option == "exit") return;
                if (rr.Option == "base")
                {
                    var b = await ed.GetPoint("Base point");
                    if (b?.Point is { } bp) basePt = bp;
                    continue;
                }
                if (rr.Option == "copy")
                {
                    copy = true;
                    continue;
                }
                var mtx = MatrixFor(rr.Point!.Value);
                var labelName = char.ToUpperInvariant(m[0]) + m[1..];
                ed.Commit(labelName, () =>
                {
                    foreach (var id in ids)
                    {
                        var e = ed.Drawing!.Get(id);
                        if (e == null) continue;
                        var t = Transform.TransformEntity(e, mtx);
                        if (copy) ed.Drawing.Add(WithNewId(t));
                        else ed.Drawing.Replace(id, t);
                    }
                });
                if (!copy) return;
            }
        }
        finally
        {
            ed.HotGrip = null;
            ed.Renderer.SetDragMatrix(null);
            ed.Renderer.SetHidden(null);
        }
    }

    private static Entity WithNewId(Entity e)
    {
        var c = e.Clone();
        c.Id = 0;
        return c;
    }

    /// <summary>
    /// Grips of the selection that sit on the picked grip, so a shared corner
    /// stretches every object meeting there.
    /// </summary>
    private static List<HotGrip> CoincidentGrips(Editor ed, List<int> ids, Grip grip)
    {
        var drawing = ed.Drawing!;
        var tol = 1e-9 * Math.Max(1, Math.Max(Math.Abs(grip.X), Math.Abs(grip.Y)));
        var output = new List<HotGrip> { new() { Id = grip.Id, Ent = drawing.Get(grip.Id)!, Idx = [grip.I] } };
        foreach (var id in ids)
        {
            var ent = drawing.Get(id);
            if (ent == null || !drawing.LayerEditable(ent.Layer)) continue;
            var idx = new List<int>();
            var grips = GripOps.GripsOf(ent);
            // Within the picked object only repeated vertices move together (a
            // polyline closed by repeating its first vertex), never a midpoint or
            // center grip that happens to sit there (as on a zero-length line).
            var own = id == grip.Id && VertexGrips.Contains(ent.Type)
                      && (grip.I >= grips.Count || grips[grip.I].Kind == null);
            for (var i = 0; i < grips.Count; i++)
            {
                var g = grips[i];
                if (id == grip.Id && (i == grip.I || !own || g.Kind != null)) continue;
                if (Math.Abs(g.X - grip.X) <= tol && Math.Abs(g.Y - grip.Y) <= tol) idx.Add(i);
            }
            if (idx.Count == 0) continue;
            if (id == grip.Id) output[0].Idx.AddRange(idx);
            else output.Add(new HotGrip { Id = id, Ent = ent, Idx = idx });
        }
        return output;
    }

    public static Matrix2D GripMatrix(string mode, Pt basePt, Pt p)
    {
        var dx = p.X - basePt.X;
        var dy = p.Y - basePt.Y;
        switch (mode)
        {
            case "move":
                return new Matrix2D(1, 0, 0, 1, dx, dy);
            case "rotate":
            {
                var a = Math.Atan2(dy, dx);
                var c = Math.Cos(a);
                var s = Math.Sin(a);
                return new Matrix2D(c, s, -s, c, basePt.X - c * basePt.X + s * basePt.Y, basePt.Y - s * basePt.X - c * basePt.Y);
            }
            case "scale":
            {
                var k = Math.Max(1e-6, Math.Sqrt(dx * dx + dy * dy));
                return new Matrix2D(k, 0, 0, k, basePt.X - k * basePt.X, basePt.Y - k * basePt.Y);
            }
            case "mirror":
            {
                var l = Math.Sqrt(dx * dx + dy * dy);
                if (l < 1e-12) return Matrix2D.Identity;
                var ux = dx / l;
                var uy = dy / l;
                var a = 2 * ux * ux - 1;
                var b = 2 * ux * uy;
                var d = 2 * uy * uy - 1;
                return new Matrix2D(a, b, b, d, basePt.X - a * basePt.X - b * basePt.Y, basePt.Y - b * basePt.X - d * basePt.Y);
            }
        }
        return Matrix2D.Identity;
    }
}
