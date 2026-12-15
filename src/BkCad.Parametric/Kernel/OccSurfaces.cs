// Ported from reference/everything/src/parametric/src/kernel/surfaces.ts (OpenCascade helpers) (AGPL-3.0-only).
// Thin wrappers over the OpenCascade bindings (NetOcc) used by the surface features.

using BkCad.Parametric.Model;
using OCC.Core.BRep;
using OCC.Core.BRepAdaptor;
using OCC.Core.BRepAlgoAPI;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepExtrema;
using OCC.Core.BRepGProp;
using OCC.Core.BRepLib;
using OCC.Core.BRepOffsetAPI;
using OCC.Core.BRepPrimAPI;
using OCC.Core.BRepTools;
using OCC.Core.Extrema;
using OCC.Core.Geom;
using OCC.Core.GeomAPI;
using OCC.Core.GeomAbs;
using OCC.Core.GProp;
using OCC.Core.gp;
using OCC.Core.Message;
using OCC.Core.ShapeFix;
using OCC.Core.ShapeUpgrade;
using OCC.Core.TColgp;
using OCC.Core.TopoDS;
using OCC.Core.TopTools;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

public static partial class Occ
{
    public readonly record struct SewResult(Sh Shape, int Free);

    /// <summary>Sews shapes along edges closer than tol.</summary>
    public static SewResult Sew(List<Sh> shapes, double tol)
    {
        var s = new BRepBuilderAPI_Sewing(tol, true, true, true, false);
        foreach (var x in shapes) s.Add(x);
        var p = new Message_ProgressRange();
        s.Perform(p);
        var outShape = s.SewedShape();
        if (outShape == null || outShape.IsNull()) throw new InvalidOperationException("sewing failed");
        return new SewResult(outShape, s.NbFreeEdges());
    }

    /// <summary>A shell (or a single face) of faces that already share their edges.</summary>
    public static Sh ShellOf(List<Sh> faces)
    {
        if (faces.Count == 1) return faces[0];
        var b = new TopoDS_Builder();
        var sh = new TopoDS_Shell();
        b.MakeShell(sh);
        foreach (var f in faces) b.Add(sh, f);
        return sh;
    }

    /// <summary>A shell of one face (ShellOf leaves a single face as it is).</summary>
    public static Sh ClosedShellOfFace(Sh face)
    {
        var b = new TopoDS_Builder();
        var sh = new TopoDS_Shell();
        b.MakeShell(sh);
        b.Add(sh, face);
        return sh;
    }

    public static double AreaOf(Sh s)
    {
        var p = new GProp_GProps();
        BRepGProp.SurfaceProperties(s, p, 1e-7, true);
        return p.Mass();
    }

    public static double SizeOf(Sh s)
    {
        var b = Bbox(s);
        return b is { } v ? Vec.Dist(v.Min, v.Max) : 1;
    }

    public static Sh VertexAt(Vec3 p) => MakeVertex(p);

    private static BRepExtrema_DistShapeShape? distCalc;

    /// <summary>Distance between two shapes and the nearest points.</summary>
    public static (double D, Vec3 P1, Vec3 P2)? Nearest(Sh a, Sh b)
    {
        // One calculator, loaded again for each pair: a trim asks for hundreds of distances.
        var ext = distCalc ??= new BRepExtrema_DistShapeShape();
        try
        {
            ext.LoadS1(a);
            ext.LoadS2(b);
            var pr = new Message_ProgressRange();
            ext.Perform(pr);
            if (!ext.IsDone() || ext.NbSolution() < 1) return null;
            return (ext.Value(), Xyz(ext.PointOnShape1(1)), Xyz(ext.PointOnShape2(1)));
        }
        catch
        {
            // A failed calculation may leave it in any state: the next call makes a new one.
            distCalc = null;
            return null;
        }
    }

    /// <summary>Unit normal of a face (as oriented in its shape) at the point of it nearest p.</summary>
    public static Vec3? NormalAt(Sh face, Vec3 p)
    {
        try
        {
            var surf = BRep_Tool.Surface(TopoDS.Face(face));
            var g = Pnt(p);
            var proj = new GeomAPI_ProjectPointOnSurf(g, surf, Extrema_ExtAlgo.Extrema_ExtAlgo_Grad);
            if (proj.NbPoints() == 0) return null;
            double u = 0, v = 0;
            proj.LowerDistanceParameters(ref u, ref v);
            var gf = new BRepGProp_Face(TopoDS.Face(face), false);
            var q = new gp_Pnt();
            var n = new gp_Vec();
            gf.Normal(u, v, ref q, ref n);
            var vec = Xyz(n);
            return Vec.Len(vec) > 1e-12 ? Vec.Normalize(vec) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A large planar face on a frame, reaching reach from its origin.</summary>
    public static Sh BigPlane(Frame fr, double reach)
    {
        var pl = Plane(fr.O, fr.N);
        var mk = new BRepBuilderAPI_MakeFace(pl, -reach, reach, -reach, reach);
        return mk.Face();
    }

    public static Sh CopyShape(Sh s)
    {
        // A transform by the identity copies the geometry.
        var tr = new gp_Trsf();
        return new BRepBuilderAPI_Transform(s, tr, true, false).Shape();
    }

    /// <summary>The shape split by the tools (null when the operation fails).</summary>
    public static Sh? SplitShape(Sh shape, List<Sh> tools)
    {
        try
        {
            var args = new TopTools_ListOfShape();
            var list = new TopTools_ListOfShape();
            var sp = new BRepAlgoAPI_Splitter();
            args.Append(shape);
            foreach (var t in tools) list.Append(t);
            sp.SetArguments(args);
            sp.SetTools(list);
            var p = new Message_ProgressRange();
            sp.Build(p);
            if (!sp.IsDone() || sp.HasErrors()) return null;
            var s = sp.Shape();
            return s == null || s.IsNull() ? null : s;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A prism of a shape (edge or face) swept along v.</summary>
    public static Sh Prism(Sh profile, Vec3 v)
    {
        var gv = Gvec(v);
        var s = new BRepPrimAPI_MakePrism(profile, gv, false, true).Shape();
        return Guard(s);
    }

    /// <summary>Parameters (u, v) of the point of a face's surface nearest p.</summary>
    public static (double U, double V)? SurfaceParams(Sh face, Vec3 p)
    {
        try
        {
            var surf = BRep_Tool.Surface(TopoDS.Face(face));
            var g = Pnt(p);
            var proj = new GeomAPI_ProjectPointOnSurf(g, surf, Extrema_ExtAlgo.Extrema_ExtAlgo_Grad);
            if (proj.NbPoints() == 0) return null;
            double u = 0, v = 0;
            proj.LowerDistanceParameters(ref u, ref v);
            return (u, v);
        }
        catch
        {
            return null;
        }
    }

    public static void UVBounds(Sh face, out double uMin, out double uMax, out double vMin, out double vMax)
    {
        double a = 0, b = 0, c = 0, d = 0;
        BRepTools.UVBounds(TopoDS.Face(face), ref a, ref b, ref c, ref d);
        uMin = a; uMax = b; vMin = c; vMax = d;
    }

    public static bool IsClosedInFace(Sh edge, Sh face) => BRep_Tool.IsClosed(TopoDS.Edge(edge), TopoDS.Face(face));

    /// <summary>Extends a face's surface by d past the sides flagged (null when the operation fails or is empty).</summary>
    public static Sh? ExtendFace(Sh face, double d, bool uMin, bool uMax, bool vMin, bool vMax)
    {
        try
        {
            var ext = new TopoDS_Face();
            BRepLib.ExtendFace(TopoDS.Face(face), d, uMin, uMax, vMin, vMax, ext);
            return ext.IsNull() ? null : ext;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A patch over a closed loop of edges, or null when it cannot be made.</summary>
    public static Sh? MakeFilling(List<Sh> edges)
    {
        try
        {
            var mk = new BRepOffsetAPI_MakeFilling(3, 15, 2, false, 1e-5, 1e-4, 1e-2, 0.1, 8, 9);
            foreach (var e in edges) mk.Add(TopoDS.Edge(e), GeomAbs_Shape.GeomAbs_C0, true);
            var p = new Message_ProgressRange();
            mk.Build(p);
            if (!mk.IsDone()) return null;
            var s = mk.Shape();
            return s == null || s.IsNull() ? null : s;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A surface ruled or smooth through wires (loft, extension strip), or null when it cannot be made.</summary>
    public static Sh? ThruSectionsSurface(List<Sh> wires, bool ruled)
    {
        try
        {
            var ts = new BRepOffsetAPI_ThruSections(false, ruled, 1e-6);
            foreach (var w in wires) ts.AddWire(TopoDS.Wire(w));
            var p = new Message_ProgressRange();
            ts.Build(p);
            if (!ts.IsDone()) return null;
            var s = ts.Shape();
            return s == null || s.IsNull() ? null : s;
        }
        catch
        {
            return null;
        }
    }

    public static Sh MakeBSplineApproximation(IReadOnlyList<Vec3> pts, double tol)
    {
        var poles = new TColgp_Array1OfPnt(1, pts.Count);
        for (var i = 0; i < pts.Count; i++)
        {
            var p = Pnt(pts[i]);
            poles.SetValue(i + 1, p);
        }
        var mk = new GeomAPI_PointsToBSpline(poles, 1, 8, GeomAbs_Shape.GeomAbs_C2, tol);
        if (!mk.IsDone()) throw new FeatureError("The curve could not be approximated");
        Geom_Curve curve = mk.Curve();
        return new BRepBuilderAPI_MakeEdge(curve).Edge();
    }

    /// <summary>A planar face bounded by one closed wire, as a planar surface feature makes it (no fallback).</summary>
    public static Sh? PlanarFaceFromWire(Sh wire)
    {
        try
        {
            var mk = new BRepBuilderAPI_MakeFace(TopoDS.Wire(wire), true);
            if (!mk.IsDone()) return null;
            var f = mk.Face();
            return f == null || f.IsNull() ? null : f;
        }
        catch
        {
            return null;
        }
    }

    public static Sh UnifySameDomain(Sh shape)
    {
        var u = new ShapeUpgrade_UnifySameDomain(shape, true, true, false);
        u.Build();
        return u.Shape();
    }

    /// <summary>A solid bounded by a closed shell, oriented so its volume is positive (null when it fails).</summary>
    public static Sh? SolidFromShellOrNull(Sh shell)
    {
        try
        {
            var fix = new ShapeFix_Solid();
            var raw = TopoDS.Shell(shell);
            Sh s = fix.SolidFromShell(raw);
            if (s == null || s.IsNull()) return null;
            if (VolumeOf(s) < 0) s = s.Reversed();
            return VolumeOf(s) > 0 ? s : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Thickens a shell or face by offsetting it (BRepOffsetAPI_MakeThickSolid::MakeThickSolidBySimple).</summary>
    public static Sh? ThickSolidSimple(Sh baseShape, double off)
    {
        try
        {
            var mk = new BRepOffsetAPI_MakeThickSolid();
            mk.MakeThickSolidBySimple(baseShape, off);
            if (!mk.IsDone()) return null;
            var s = mk.Shape();
            if (s == null || s.IsNull()) return null;
            if (VolumeOf(s) < 0) s = s.Reversed();
            return s;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Offset of a shape by off (BRepOffsetAPI_MakeOffsetShape::PerformBySimple).</summary>
    public static Sh? OffsetBySimple(Sh baseShape, double off)
    {
        try
        {
            var mk = new BRepOffsetAPI_MakeOffsetShape();
            mk.PerformBySimple(baseShape, off);
            if (!mk.IsDone()) return null;
            var s = mk.Shape();
            return s == null || s.IsNull() ? null : s;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Offset of a shape by d joining the faces' corners (BRepOffsetAPI_MakeOffsetShape::PerformByJoin).</summary>
    public static Sh? OffsetByJoin(Sh baseShape, double d, Message_ProgressRange p)
    {
        try
        {
            var mk = new BRepOffsetAPI_MakeOffsetShape();
            mk.PerformByJoin(baseShape, d, 1e-4, OCC.Core.BRepOffset.BRepOffset_Mode.BRepOffset_Skin, false, false, GeomAbs_JoinType.GeomAbs_Intersection, false, p);
            if (!mk.IsDone()) return null;
            var s = mk.Shape();
            return s == null || s.IsNull() ? null : s;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Fuses the pieces with a BRepAlgoAPI_Fuse builder (null when it fails).</summary>
    public static Sh? FuseParts(Sh first, List<Sh> rest)
    {
        try
        {
            var args = new TopTools_ListOfShape();
            var tools = new TopTools_ListOfShape();
            var builder = new BRepAlgoAPI_Fuse();
            args.Append(first);
            foreach (var t in rest) tools.Append(t);
            builder.SetArguments(args);
            builder.SetTools(tools);
            var p = new Message_ProgressRange();
            builder.Build(p);
            if (!builder.IsDone()) return null;
            var s = builder.Shape();
            return s == null || s.IsNull() ? null : s;
        }
        catch
        {
            return null;
        }
    }
}
