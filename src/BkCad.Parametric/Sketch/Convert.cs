// Ported from reference/everything/src/parametric/src/sketch/convert.ts (AGPL-3.0-only).
// Convert Entities: projects model edges into a sketch as fixed curves.
// Lines become lines; circles and arcs parallel to the sketch plane become
// circles and arcs. End points shared by several converted edges are reused.

using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Sketch;

public sealed class ConvertResult
{
    public List<string> Ids = new();
    public int Skipped;
}

public static class Convert
{
    public static ConvertResult ConvertEdges(SketchFeature sk, Frame fr, List<EdgeInfo> edges, Func<string, string> newId)
    {
        var result = new ConvertResult();
        var ids = result.Ids;
        var skipped = 0;
        string PointAt(Vec2 p)
        {
            foreach (var e in sk.Entities)
                if (e is SkPoint sp && Math.Sqrt((sp.X - p.X) * (sp.X - p.X) + (sp.Y - p.Y) * (sp.Y - p.Y)) < 1e-6) return e.Id;
            var pid = newId("p");
            sk.Entities.Add(new SkPoint { Id = pid, X = p.X, Y = p.Y });
            return pid;
        }
        foreach (var e in edges)
        {
            var a = Vec.ToLocal(fr, e.A);
            var b = Vec.ToLocal(fr, e.B);
            if (e.Type == "line")
            {
                if (Vec.Dist2(a, b) < 1e-9) { skipped++; continue; }
                var id = newId("l");
                sk.Entities.Add(new SkLine { Id = id, A = PointAt(a), B = PointAt(b) });
                sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "fix", Refs = new List<string> { id } });
                ids.Add(id);
            }
            else if (e.Type == "circle" && e.Center is { } center && e.Axis is { } axis && e.Radius is { } radius && radius != 0 && Vec.Len(Vec.Cross(Vec.Normalize(axis), fr.N)) < 1e-6)
            {
                var c = Vec.ToLocal(fr, center);
                var full = Vec.Dist2(a, b) < 1e-7;
                if (full)
                {
                    var cid = newId("p");
                    sk.Entities.Add(new SkPoint { Id = cid, X = c.X, Y = c.Y });
                    var id = newId("c");
                    sk.Entities.Add(new SkCircle { Id = id, C = cid, R = radius });
                    sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "fix", Refs = new List<string> { id } });
                    ids.Add(id);
                }
                else
                {
                    var cid = PointAt(c);
                    var m = Vec.ToLocal(fr, e.Mid);
                    var ccw = (a.X - c.X) * (m.Y - c.Y) - (a.Y - c.Y) * (m.X - c.X) > 0;
                    var id = newId("a");
                    var pa = PointAt(a);
                    var pb = PointAt(b);
                    sk.Entities.Add(ccw
                        ? new SkArc { Id = id, C = cid, A = pa, B = pb }
                        : new SkArc { Id = id, C = cid, A = pb, B = pa });
                    sk.Constraints.Add(new SkConstraint { Id = newId("r"), Type = "fix", Refs = new List<string> { id } });
                    ids.Add(id);
                }
            }
            else skipped++;
        }
        result.Skipped = skipped;
        return result;
    }
}
