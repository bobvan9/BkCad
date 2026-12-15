// Ported from reference/everything/src/parametric/src/app/sketch/dimgfx.ts (AGPL-3.0-only).
// Geometry of dimension annotations in sketch coordinates: extension lines,
// dimension lines, arrowheads and default label positions.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Sketch;

public sealed class DimGfx
{
    public List<Vec2[]> Lines { get; set; } = new();
    /// <summary>Where the label is drawn.</summary>
    public Vec2 Label { get; set; }
}

public static class SketchDims
{
    /// <summary><paramref name="px"/> is the size of one screen pixel in sketch units. Pass <paramref name="ix"/> when drawing many dimensions.</summary>
    public static DimGfx? DimGraphics(SketchFeature sk, SkConstraint d, double px, SketchIndex? ixIn = null)
    {
        var ix = ixIn ?? new SketchIndex(sk.Entities);
        SkEntity? Ent(string id) => id == SketchGeom.ORIGIN_ID ? null : ix.Get(id);
        Vec2 Center(string id)
        {
            var e = Ent(id);
            return e is SkCircle c ? ix.Pt(c.C) : e is SkArc a ? ix.Pt(a.C) : ix.Pt(id);
        }
        List<Vec2[]> Arrow(Vec2 tip, Vec2 dir)
        {
            var s = px * 9;
            var w = px * 3.2;
            var n = new Vec2(-dir.Y, dir.X);
            var b = new Vec2(tip.X - dir.X * s, tip.Y - dir.Y * s);
            return new List<Vec2[]> { new[] { new Vec2(b.X + n.X * w, b.Y + n.Y * w), tip, new Vec2(b.X - n.X * w, b.Y - n.Y * w) } };
        }
        var at = d.At ?? Vec2.Zero;
        var ext = px * 6;
        DimGfx Linear(Vec2 p, Vec2 q, Vec2 u)
        {
            // u: unit measuring direction. Dimension line sits at the label's offset.
            var n = new Vec2(-u.Y, u.X);
            var off = Vec.Dot2(Vec.Sub2(at, p), n);
            var offQ = Vec.Dot2(Vec.Sub2(at, q), n);
            var p2 = new Vec2(p.X + n.X * off, p.Y + n.Y * off);
            var q2 = new Vec2(q.X + n.X * offQ, q.Y + n.Y * offQ);
            double Sgn(double v) => v >= 0 ? 1 : -1;
            var lines = new List<Vec2[]>
            {
                new[] { p, new Vec2(p2.X + n.X * ext * Sgn(off), p2.Y + n.Y * ext * Sgn(off)) },
                new[] { q, new Vec2(q2.X + n.X * ext * Sgn(offQ), q2.Y + n.Y * ext * Sgn(offQ)) },
            };
            var dir = Vec.Norm2(Vec.Sub2(q2, p2));
            // Extend the dimension line to the label when it sits outside.
            var tl = Vec.Dot2(Vec.Sub2(at, p2), dir);
            var len = Math.Sqrt((q2.X - p2.X) * (q2.X - p2.X) + (q2.Y - p2.Y) * (q2.Y - p2.Y));
            var a0 = Math.Min(0, tl - px * 20);
            var a1 = Math.Max(len, tl + px * 20);
            var start = new Vec2(p2.X + dir.X * (tl < 0 ? a0 : 0), p2.Y + dir.Y * (tl < 0 ? a0 : 0));
            var end = new Vec2(p2.X + dir.X * (tl > len ? a1 : len), p2.Y + dir.Y * (tl > len ? a1 : len));
            lines.Add(new[] { start, end });
            if (len > px * 2)
            {
                lines.AddRange(Arrow(p2, new Vec2(-dir.X, -dir.Y)));
                lines.AddRange(Arrow(q2, dir));
            }
            return new DimGfx { Lines = lines, Label = at };
        }
        var a = d.Refs.ElementAtOrDefault(0) ?? "";
        var b = d.Refs.ElementAtOrDefault(1) ?? "";
        switch (d.Type)
        {
            case "hdistance":
            case "vdistance":
            {
                Vec2 p, q;
                if (d.Refs.Count == 1)
                {
                    var l = (SkLine)Ent(a)!;
                    p = ix.Pt(l.A);
                    q = ix.Pt(l.B);
                }
                else
                {
                    p = Center(a);
                    q = Center(b);
                }
                if (d.Type == "hdistance") return Linear(p.X <= q.X ? p : q, p.X <= q.X ? q : p, new Vec2(1, 0));
                return Linear(p.Y <= q.Y ? p : q, p.Y <= q.Y ? q : p, new Vec2(0, 1));
            }
            case "distance":
            {
                if (d.Refs.Count == 1)
                {
                    var l = (SkLine)Ent(a)!;
                    var p = ix.Pt(l.A);
                    var q = ix.Pt(l.B);
                    return Linear(p, q, Vec.Norm2(Vec.Sub2(q, p)));
                }
                var ea = Ent(a);
                var eb = Ent(b);
                if (ea is SkLine || eb is SkLine)
                {
                    var line = ea is SkLine ? (SkLine)ea : (SkLine)eb!;
                    var other = ReferenceEquals(line, ea) ? b : a;
                    var oe = Ent(other);
                    var la = ix.Pt(line.A);
                    var lb = ix.Pt(line.B);
                    var u = Vec.Norm2(Vec.Sub2(lb, la));
                    Vec2 p;
                    if (oe is SkLine ol)
                    {
                        var q1 = ix.Pt(ol.A);
                        var q2 = ix.Pt(ol.B);
                        p = new Vec2((q1.X + q2.X) / 2, (q1.Y + q2.Y) / 2);
                    }
                    else p = Center(other);
                    var t = Vec.Dot2(Vec.Sub2(p, la), u);
                    var foot = new Vec2(la.X + u.X * t, la.Y + u.Y * t);
                    var dir = Vec.Norm2(Vec.Sub2(p, foot));
                    if (Math.Sqrt((p.X - foot.X) * (p.X - foot.X) + (p.Y - foot.Y) * (p.Y - foot.Y)) < 1e-12) return new DimGfx { Lines = new(), Label = at };
                    return Linear(foot, p, dir);
                }
                var pp = Center(a);
                var qq = Center(b);
                return Linear(pp, qq, Vec.Norm2(Vec.Sub2(qq, pp)));
            }
            case "radius":
            case "diameter":
            {
                var e = Ent(a)!;
                Vec2 c;
                double r;
                if (e is SkCircle ci)
                {
                    c = ix.Pt(ci.C);
                    r = ci.R;
                }
                else
                {
                    var ar = (SkArc)e;
                    c = ix.Pt(ar.C);
                    r = SketchGeom.ArcRadius(ix, ar);
                }
                var u = Vec.Norm2(Vec.Sub2(at, c));
                var dir = u.X == 0 && u.Y == 0 ? new Vec2(1, 0) : u;
                var edge = new Vec2(c.X + dir.X * r, c.Y + dir.Y * r);
                // A label inside the circle still has the line reach the arrow on its edge.
                var reach = Math.Sqrt((at.X - c.X) * (at.X - c.X) + (at.Y - c.Y) * (at.Y - c.Y)) < r ? edge : at;
                var lines = new List<Vec2[]>();
                if (d.Type == "diameter")
                {
                    var opp = new Vec2(c.X - dir.X * r, c.Y - dir.Y * r);
                    lines.Add(new[] { opp, reach });
                    lines.AddRange(Arrow(edge, dir));
                    lines.AddRange(Arrow(opp, new Vec2(-dir.X, -dir.Y)));
                }
                else
                {
                    lines.Add(new[] { c, reach });
                    lines.AddRange(Arrow(edge, dir));
                }
                return new DimGfx { Lines = lines, Label = at };
            }
            case "angle":
            {
                var l1 = (SkLine)Ent(a)!;
                var p1 = ix.Pt(l1.A);
                var q1 = ix.Pt(l1.B);
                Vec2 p2, q2;
                if (b != "")
                {
                    var l2 = (SkLine)Ent(b)!;
                    p2 = ix.Pt(l2.A);
                    q2 = ix.Pt(l2.B);
                }
                else
                {
                    p2 = p1;
                    q2 = new Vec2(p1.X + 1, p1.Y);
                }
                var c = SketchOps.LineIntersection(p1, q1, p2, q2) ?? p1;
                var s = d.Sector ?? 0;
                var d1 = Vec.Norm2(Vec.Sub2(q1, p1));
                var d2 = Vec.Norm2(Vec.Sub2(q2, p2));
                var u1 = (s & 1) != 0 ? new Vec2(-d1.X, -d1.Y) : d1;
                var u2 = (s & 2) != 0 ? new Vec2(-d2.X, -d2.Y) : d2;
                var r = Math.Max(px * 12, Math.Sqrt((at.X - c.X) * (at.X - c.X) + (at.Y - c.Y) * (at.Y - c.Y)));
                var a1 = Math.Atan2(u1.Y, u1.X);
                var sweep = Math.Atan2(Vec.Cross2(u1, u2), Vec.Dot2(u1, u2));
                var pts = new Vec2[33];
                const int n = 32;
                for (var i = 0; i <= n; i++)
                {
                    var t = a1 + (sweep * i) / n;
                    pts[i] = new Vec2(c.X + r * Math.Cos(t), c.Y + r * Math.Sin(t));
                }
                var lines = new List<Vec2[]> { pts };
                // Extension lines from the geometry to the arc when the arc is beyond.
                lines.Add(new[] { c, pts[0] });
                lines.Add(new[] { c, pts[n] });
                var sgn = sweep > 0 ? 1 : sweep < 0 ? -1 : 1;
                var tan0 = new Vec2(-Math.Sin(a1) * sgn, Math.Cos(a1) * sgn);
                var a2 = a1 + sweep;
                var tan1 = new Vec2(Math.Sin(a2) * sgn, -Math.Cos(a2) * sgn);
                lines.AddRange(Arrow(pts[0], new Vec2(-tan0.X, -tan0.Y)));
                lines.AddRange(Arrow(pts[n], new Vec2(-tan1.X, -tan1.Y)));
                return new DimGfx { Lines = lines, Label = at };
            }
        }
        return null;
    }

    /// <summary>A sensible default label position for a new dimension.</summary>
    public static Vec2 DefaultLabel(SketchFeature sk, List<string> refs, string type, double px)
    {
        var ix = new SketchIndex(sk.Entities);
        var e = refs.Count > 0 && refs[0] != SketchGeom.ORIGIN_ID ? ix.Get(refs[0]) : null;
        if (refs.Count == 1 && e is SkLine line)
        {
            var a = ix.Pt(line.A);
            var b = ix.Pt(line.B);
            var m = new Vec2((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            var n = Vec.Norm2(new Vec2(-(b.Y - a.Y), b.X - a.X));
            return new Vec2(m.X + n.X * px * 28, m.Y + n.Y * px * 28);
        }
        if (e is SkCircle || e is SkArc)
        {
            Vec2 c;
            double r;
            if (e is SkCircle ci)
            {
                c = ix.Pt(ci.C);
                r = ci.R;
            }
            else
            {
                var arc = (SkArc)e;
                c = ix.Pt(arc.C);
                r = SketchGeom.ArcRadius(ix, arc);
            }
            return new Vec2(c.X + r * 0.9 + px * 30, c.Y + r * 0.6 + px * 20);
        }
        return new Vec2(0, 0);
    }
}
