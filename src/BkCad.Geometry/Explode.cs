// Ported from reference/everything/src/cad/src/core/geom/explode.js (AGPL-3.0-only).

using BkCad.Core;

namespace BkCad.Geometry;

public static class Explode
{
    /// <summary>Lines and arcs (no ids) for every non-degenerate segment of a polyline.</summary>
    public static List<Entity> ExplodePolyline(PolylineEntity poly)
    {
        var pts = poly.Pts;
        var n = pts.Count / 3;
        var output = new List<Entity>();
        if (n < 2) return output;
        var segs = poly.Closed ? n : n - 1;
        for (var i = 0; i < segs; i++)
        {
            int a = i * 3;
            var b = (i + 1) % n * 3;
            double x1 = pts[a], y1 = pts[a + 1], x2 = pts[b], y2 = pts[b + 1];
            var bulge = pts[a + 2];
            if (x1 == x2 && y1 == y2) continue;
            var arc = Math.Abs(bulge) > Bulge.BulgeEps ? Bulge.ArcFromBulge(x1, y1, x2, y2, bulge) : null;
            if (arc is not { } ra)
            {
                var l = EntityOps.LineFrom(poly, x1, y1, x2, y2);
                l.Id = 0;
                output.Add(l);
            }
            else
            {
                var s = ra.Ccw ? ra.A0 : ra.A1;
                var e = ra.Ccw ? ra.A1 : ra.A0;
                var ar = EntityOps.ArcFrom(poly, ra.Cx, ra.Cy, ra.R, Vec.NormAngle(s), Vec.NormAngle(e));
                ar.Id = 0;
                output.Add(ar);
            }
        }
        return output;
    }

    /// <summary>Explode an entity into simpler ones (polylines only here), or null.</summary>
    public static List<Entity>? ExplodeEntity(Entity ent) =>
        ent is PolylineEntity p ? ExplodePolyline(p) : null;
}
