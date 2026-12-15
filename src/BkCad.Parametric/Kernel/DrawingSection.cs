// Ported from reference/everything/src/parametric/src/kernel/drawing-section.ts (AGPL-3.0-only).
// Section views of drawings: the body cut by a plane (the half between the viewer and
// the plane taken away) and the outline of the faces the cut makes, which the sheet hatches.

using BkCad.Parametric.Model;
using OCC.Core.BRepAdaptor;
using OCC.Core.GCPnts;
using OCC.Core.GeomAbs;
using OCC.Core.TopoDS;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

public static class DrawingSection
{
    /// <summary>
    /// Outlines of the cut faces of `half` (made by HalfOf with the same plane) as polylines in
    /// a view's coordinates (paper x along `xAxis`, y down along -(dir x xAxis), model millimetres),
    /// flat [x0, y0, x1, y1, ...]. Arcs and curves are drawn within `tol`.
    /// </summary>
    public static List<double[]> CutOutlines(Sh half, Vec3 p, Vec3 n, Vec3 dir, Vec3 xAxis, double tol)
    {
        var up = Vec.Cross(dir, xAxis);
        var nn = Vec.Normalize(n);
        var output = new List<double[]>();
        var size = Math.Max(tol * 1000, 1);
        foreach (var f in Occ.SubShapes(half, TopoKind.face))
        {
            var d = Occ.DescribeFace(f);
            // A cut face lies in the plane and faces the half taken away.
            if (d.Type != "plane" || Vec.Dot(d.D, nn) > -1 + 1e-7 || Math.Abs(Vec.Dot(d.Center, nn) - Vec.Dot(p, nn)) > 1e-6 * size) continue;
            foreach (var e in Occ.SubShapes(f, TopoKind.edge))
            {
                var ad = new BRepAdaptor_Curve(TopoDS.Edge(e));
                var pts = new List<double>();
                void Push(Vec3 q)
                {
                    pts.Add(Vec.Dot(q, xAxis));
                    pts.Add(-Vec.Dot(q, up));
                }
                var u0 = ad.FirstParameter();
                var u1 = ad.LastParameter();
                if (!(u1 > u0)) continue;
                if (ad.GetType() == GeomAbs_CurveType.GeomAbs_Line)
                {
                    var a = ad.Value(u0);
                    var b = ad.Value(u1);
                    Push(Occ.Xyz(a));
                    Push(Occ.Xyz(b));
                }
                else
                {
                    var td = new GCPnts_TangentialDeflection(ad, u0, u1, 0.1, tol, 2, 1e-9, 1e-7);
                    for (var i = 1; i <= td.NbPoints(); i++) Push(Occ.Xyz(td.Value(i)));
                }
                if (pts.Count >= 4) output.Add(pts.ToArray());
            }
        }
        return output;
    }

    /// <summary>A section view's projection: the half of the body behind the cutting plane, with the cut faces' outlines.</summary>
    public static ProjectionResult ProjectSection(Sh body, (Vec3 Min, Vec3 Max) box, ProjectionRequest v, double tol)
    {
        var p = v.Section!.P;
        var n = v.Section.N;
        // Larger than the body wherever on it the plane passes.
        var size = 2 * (Vec.Dist(box.Max, box.Min) + Vec.Len(p) + Vec.Len(box.Min) + 1);
        var half = Occ.HalfOf(body, p, n, size);
        if (Occ.SubShapes(half, TopoKind.face).Count == 0)
            return new ProjectionResult { Id = v.Id, Visible = new(), Hidden = new(), Bounds = null, Cut = new() };
        var lines = Occ.ProjectShape(half, v.Dir, v.X, tol, tol / 10, v.Hidden != false, v.Smooth != false);
        return new ProjectionResult
        {
            Id = v.Id,
            Visible = lines.Visible,
            Hidden = lines.Hidden,
            Bounds = lines.Bounds,
            Cut = CutOutlines(half, p, n, v.Dir, v.X, tol),
        };
    }
}
