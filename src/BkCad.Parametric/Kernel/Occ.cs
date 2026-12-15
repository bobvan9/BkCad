// Ported from reference/everything/src/parametric/src/kernel/occ.ts and stepfile.ts (AGPL-3.0-only).
// Thin wrappers over the OpenCascade bindings (NetOcc) used by the model builder.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using BkCad.Parametric.Model;
using OCC.Core.BRep;
using OCC.Core.BRepAdaptor;
using OCC.Core.BRepAlgoAPI;
using OCC.Core.BRepBndLib;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepCheck;
using OCC.Core.BRepExtrema;
using OCC.Core.BRepGProp;
using OCC.Core.BRepMesh;
using OCC.Core.BRepOffsetAPI;
using OCC.Core.BRepPrimAPI;
using OCC.Core.BRepTools;
using OCC.Core.Bnd;
using OCC.Core.GC;
using OCC.Core.Geom;
using OCC.Core.GeomAbs;
using OCC.Core.GProp;
using OCC.Core.gp;
using OCC.Core.GCPnts;
using OCC.Core.IFSelect;
using OCC.Core.Interface;
using OCC.Core.Message;
using OCC.Core.Poly;
using OCC.Core.Quantity;
using OCC.Core.STEPCAFControl;
using OCC.Core.STEPControl;
using OCC.Core.TColgp;
using OCC.Core.TDataStd;
using OCC.Core.TDocStd;
using OCC.Core.TopAbs;
using OCC.Core.TopExp;
using OCC.Core.TopLoc;
using OCC.Core.TopoDS;
using OCC.Core.TopTools;
using OCC.Core.XCAFDoc;
using OCC.Core.XSControl;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Kernel;

public enum TopoKind { face, edge, vertex, solid, shell, wire }

/// <summary>Surface of a face with everything the builder needs to recognize and describe it.</summary>
public sealed class SurfDesc
{
    public string Type { get; set; } = "other";
    public Vec3 P { get; set; }
    public Vec3 D { get; set; }
    public double R { get; set; }
    public Vec3 Center { get; set; }
    public double Area { get; set; }
}

public sealed class EdgeDesc
{
    public string Type { get; set; } = "other";
    public Vec3 A { get; set; }
    public Vec3 B { get; set; }
    public Vec3 Mid { get; set; }
    public double Length { get; set; }
    public Vec3? Dir { get; set; }
    public Vec3? Center { get; set; }
    public Vec3? Axis { get; set; }
    public double? Radius { get; set; }
    public bool Closed { get; set; }
}

public sealed class RawMesh
{
    public float[] Positions { get; set; } = Array.Empty<float>();
    public float[] Normals { get; set; } = Array.Empty<float>();
    public uint[] Indices { get; set; } = Array.Empty<uint>();
    public int[] FaceGroups { get; set; } = Array.Empty<int>();
}

public sealed class EdgeMeshRaw
{
    public float[] Lines { get; set; } = Array.Empty<float>();
    public int[] Groups { get; set; } = Array.Empty<int>();
}

public static partial class Occ
{
    // ---------- basic conversions ----------

    public static gp_Pnt Pnt(Vec3 p) => new(p.X, p.Y, p.Z);
    public static gp_Dir Gdir(Vec3 v) => new(v.X, v.Y, v.Z);
    public static gp_Vec Gvec(Vec3 v) => new(v.X, v.Y, v.Z);

    public static Vec3 Xyz(gp_Pnt p) => new(p.X(), p.Y(), p.Z());
    public static Vec3 Xyz(gp_Dir d) => new(d.X(), d.Y(), d.Z());
    public static Vec3 Xyz(gp_Vec v) => new(v.X(), v.Y(), v.Z());

    public static int HashOf(Sh shape) => shape.GetHashCode();

    private static TopAbs_ShapeEnum KindEnum(TopoKind k) => k switch
    {
        TopoKind.face => TopAbs_ShapeEnum.TopAbs_FACE,
        TopoKind.edge => TopAbs_ShapeEnum.TopAbs_EDGE,
        TopoKind.vertex => TopAbs_ShapeEnum.TopAbs_VERTEX,
        TopoKind.solid => TopAbs_ShapeEnum.TopAbs_SOLID,
        TopoKind.shell => TopAbs_ShapeEnum.TopAbs_SHELL,
        _ => TopAbs_ShapeEnum.TopAbs_WIRE,
    };

    private static Sh Downcast(TopoKind kind, Sh s) => kind switch
    {
        TopoKind.face => TopoDS.Face(s),
        TopoKind.edge => TopoDS.Edge(s),
        TopoKind.vertex => TopoDS.Vertex(s),
        TopoKind.solid => TopoDS.Solid(s),
        TopoKind.shell => TopoDS.Shell(s),
        _ => TopoDS.Wire(s),
    };

    /// <summary>Distinct sub-shapes of the given kind (the same topology reached twice is listed once).</summary>
    public static List<Sh> SubShapes(Sh shape, TopoKind kind, TopoKind? avoid = null)
    {
        var output = new List<Sh>();
        if (shape.IsNull()) return output;
        var buckets = new Dictionary<int, List<Sh>>();
        var ex = new TopExp_Explorer(shape, KindEnum(kind), avoid is { } a ? KindEnum(a) : TopAbs_ShapeEnum.TopAbs_SHAPE);
        while (ex.More())
        {
            var cur = ex.Current();
            var h = HashOf(cur);
            if (!buckets.TryGetValue(h, out var list)) buckets[h] = list = new List<Sh>();
            var dup = false;
            foreach (var s in list) if (s.IsSame(cur)) { dup = true; break; }
            if (!dup)
            {
                var w = Downcast(kind, cur);
                list.Add(w);
                output.Add(w);
            }
            ex.Next();
        }
        return output;
    }

    /// <summary>Finds a sub-shape's index in a list by topology.</summary>
    public sealed class ShapeIndex
    {
        private readonly Dictionary<int, List<(Sh S, int I)>> buckets = new();

        public ShapeIndex(IReadOnlyList<Sh> shapes)
        {
            for (var i = 0; i < shapes.Count; i++)
            {
                var h = HashOf(shapes[i]);
                if (!buckets.TryGetValue(h, out var list)) buckets[h] = list = new List<(Sh, int)>();
                list.Add((shapes[i], i));
            }
        }

        public int Find(Sh raw)
        {
            if (!buckets.TryGetValue(HashOf(raw), out var list)) return -1;
            if (list.Count == 1) return list[0].I;
            foreach (var e in list) if (e.S.IsSame(raw)) return e.I;
            return -1;
        }

        public List<int> FindHash(int h)
        {
            var result = new List<int>();
            if (!buckets.TryGetValue(h, out var list)) return result;
            foreach (var e in list) result.Add(e.I);
            return result;
        }
    }

    private sealed class RefComparer : IEqualityComparer<Sh>
    {
        public static readonly RefComparer Instance = new();
        public bool Equals(Sh? x, Sh? y) => ReferenceEquals(x, y);
        public int GetHashCode(Sh obj) => RuntimeHelpers.GetHashCode(obj);
    }

    // ---------- faces ----------

    public static (Vec3 Center, double Area) FaceProps(Sh face)
    {
        var props = new GProp_GProps();
        BRepGProp.SurfaceProperties(face, props, 1e-7, true);
        return (Xyz(props.CentreOfMass()), props.Mass());
    }

    public static Vec3 FaceMidPoint(Sh w)
    {
        var face = TopoDS.Face(w);
        var ad = new BRepAdaptor_Surface(face, true);
        var u = (ad.FirstUParameter() + ad.LastUParameter()) / 2;
        var v = (ad.FirstVParameter() + ad.LastVParameter()) / 2;
        return Xyz(ad.Value(u, v));
    }

    public static Vec3 FaceNormalAtCenter(TopoDS_Face face, BRepAdaptor_Surface ad)
    {
        try
        {
            var u = (ad.FirstUParameter() + ad.LastUParameter()) / 2;
            var v = (ad.FirstVParameter() + ad.LastVParameter()) / 2;
            var p = new gp_Pnt();
            var n = new gp_Vec();
            var gf = new BRepGProp_Face(face, false);
            gf.Normal(u, v, ref p, ref n);
            return Vec.Normalize(Xyz(n));
        }
        catch
        {
            return new Vec3(0, 0, 1);
        }
    }

    public static SurfDesc CanonicalAxis(SurfDesc d)
    {
        var dir = Vec.Normalize(d.D);
        var k = Math.Abs(dir.X) > 1e-9 ? 0 : Math.Abs(dir.Y) > 1e-9 ? 1 : 2;
        if (dir[k] < 0) dir = Vec.Neg(dir);
        var p = Vec.Sub(d.P, Vec.Scale(dir, Vec.Dot(d.P, dir)));
        return new SurfDesc { Type = d.Type, P = p, D = dir, R = d.R, Center = d.Center, Area = d.Area };
    }

    private static string SurfaceTypeName(GeomAbs_SurfaceType t) => t switch
    {
        GeomAbs_SurfaceType.GeomAbs_Cone => "cone",
        GeomAbs_SurfaceType.GeomAbs_Torus => "torus",
        GeomAbs_SurfaceType.GeomAbs_BSplineSurface => "bspline",
        GeomAbs_SurfaceType.GeomAbs_BezierSurface => "bspline",
        GeomAbs_SurfaceType.GeomAbs_SurfaceOfRevolution => "revolution",
        GeomAbs_SurfaceType.GeomAbs_SurfaceOfExtrusion => "extrusion",
        _ => "other",
    };

    public static SurfDesc DescribeFace(Sh w)
    {
        var face = TopoDS.Face(w);
        var ad = new BRepAdaptor_Surface(face, true);
        var (center, area) = FaceProps(w);
        var reversed = face.Orientation() == TopAbs_Orientation.TopAbs_REVERSED;
        var kind = ad.GetType();
        if (kind == GeomAbs_SurfaceType.GeomAbs_Plane)
        {
            var pl = ad.Plane();
            var ax = pl.Axis();
            var pos = pl.Position();
            var d = Xyz(ax.Direction());
            if (reversed != !pos.Direct()) d = Vec.Neg(d);
            return new SurfDesc { Type = "plane", P = center, D = d, R = 0, Center = center, Area = area };
        }
        if (kind == GeomAbs_SurfaceType.GeomAbs_Cylinder)
        {
            var cy = ad.Cylinder();
            var ax = cy.Axis();
            return CanonicalAxis(new SurfDesc { Type = "cylinder", P = Xyz(ax.Location()), D = Xyz(ax.Direction()), R = cy.Radius(), Center = center, Area = area });
        }
        if (kind == GeomAbs_SurfaceType.GeomAbs_Sphere)
        {
            var sp = ad.Sphere();
            return new SurfDesc { Type = "sphere", P = Xyz(sp.Location()), D = new Vec3(0, 0, 1), R = sp.Radius(), Center = center, Area = area };
        }
        return new SurfDesc { Type = SurfaceTypeName(kind), P = center, D = FaceNormalAtCenter(face, ad), R = 0, Center = center, Area = area };
    }

    public static bool SameSurface(SurfDesc a, SurfDesc b, double tol)
    {
        if (a.Type != b.Type) return false;
        if (a.Type == "plane")
            return Math.Abs(Vec.Dot(a.D, b.D)) >= 1 - 1e-9 && Math.Abs(Vec.Dot(Vec.Sub(b.P, a.P), a.D)) < tol;
        if (a.Type == "cylinder")
            return Math.Abs(a.R - b.R) < tol && Math.Abs(Math.Abs(Vec.Dot(a.D, b.D)) - 1) < 1e-9 && Vec.Len(Vec.Sub(a.P, b.P)) < tol;
        if (a.Type == "sphere")
            return Math.Abs(a.R - b.R) < tol && Vec.Len(Vec.Sub(a.P, b.P)) < tol;
        return Vec.Len(Vec.Sub(a.Center, b.Center)) < tol * 10 && Vec.Dot(a.D, b.D) > 0.999;
    }

    /// <summary>Caches the geometric surface of faces (two faces share a surface object: same underlying geometry).</summary>
    public sealed class SurfaceCache
    {
        private readonly Dictionary<Sh, Geom_Surface?> handles = new(RefComparer.Instance);

        public Geom_Surface? Get(Sh face)
        {
            if (handles.TryGetValue(face, out var s)) return s;
            try
            {
                var loc = new TopLoc_Location();
                s = BRep_Tool.Surface(TopoDS.Face(face), loc);
                if (!loc.IsIdentity()) s = null;
            }
            catch
            {
                s = null;
            }
            handles[face] = s;
            return s;
        }
    }

    public static bool SharesSurface(Sh a, Sh b, SurfaceCache cache)
    {
        var sa = cache.Get(a);
        var sb = cache.Get(b);
        return sa != null && sb != null && (ReferenceEquals(sa, sb) || sa.Equals(sb));
    }

    public static Frame PlanarFaceFrame(SurfDesc d, Vec3? x = null) => Planes.PlaneFrame(d.P, d.D, x);

    // ---------- edges ----------

    public static EdgeDesc DescribeEdge(Sh w)
    {
        var edge = TopoDS.Edge(w);
        var ad = new BRepAdaptor_Curve(edge);
        var f = ad.FirstParameter();
        var l = ad.LastParameter();
        var a = Xyz(ad.Value(f));
        var b = Xyz(ad.Value(l));
        var mid = Xyz(ad.Value((f + l) / 2));
        var props = new GProp_GProps();
        BRepGProp.LinearProperties(edge, props, true, false);
        var length = props.Mass();
        var d = new EdgeDesc { A = a, B = b, Mid = mid, Length = length };
        var closed = Vec.Dist(a, b) < 1e-7 && length > 1e-7;
        var kind = ad.GetType();
        if (kind == GeomAbs_CurveType.GeomAbs_Line)
        {
            d.Type = "line";
            d.Dir = Vec.Normalize(Vec.Sub(b, a));
            d.Closed = false;
            return d;
        }
        if (kind == GeomAbs_CurveType.GeomAbs_Circle)
        {
            var c = ad.Circle();
            var ax = c.Axis();
            d.Type = "circle";
            d.Center = Xyz(ax.Location());
            d.Axis = Xyz(ax.Direction());
            d.Radius = c.Radius();
            d.Closed = closed;
            return d;
        }
        d.Type = kind == GeomAbs_CurveType.GeomAbs_Ellipse ? "ellipse"
            : kind is GeomAbs_CurveType.GeomAbs_BSplineCurve or GeomAbs_CurveType.GeomAbs_BezierCurve ? "bspline"
            : "other";
        d.Closed = closed;
        return d;
    }

    public static Vec3 VertexPoint(Sh w) => Xyz(BRep_Tool.Pnt(TopoDS.Vertex(w)));

    // ---------- transforms ----------

    public static Sh TransformShape(Sh shape, gp_Trsf t)
    {
        var trsf = t;
        return new BRepBuilderAPI_Transform(shape, trsf, true).Shape();
    }

    public static Sh Translated(Sh shape, Vec3 v)
    {
        var tr = new gp_Trsf();
        var gv = Gvec(v);
        tr.SetTranslation(gv);
        return TransformShape(shape, tr);
    }

    public static Sh Rotated(Sh shape, Vec3 p, Vec3 d, double angleRad)
    {
        var tr = new gp_Trsf();
        var gp = Pnt(p);
        var gd = Gdir(d);
        var ax = new gp_Ax1(gp, gd);
        tr.SetRotation(ax, angleRad);
        return TransformShape(shape, tr);
    }

    public static Sh Mirrored(Sh shape, Vec3 p, Vec3 n)
    {
        var tr = new gp_Trsf();
        var gp = Pnt(p);
        var gd = Gdir(n);
        var ax = new gp_Ax2(gp, gd);
        tr.SetMirror(ax);
        return TransformShape(shape, tr);
    }

    public static gp_Pln Plane(Vec3 p, Vec3 n)
    {
        var pp = Pnt(p);
        var gd = Gdir(n);
        return new gp_Pln(pp, gd);
    }

    public static Vec3 UnitCross(Vec3 a, Vec3 b) => Vec.Normalize(Vec.Cross(a, b));

    // ---------- booleans ----------

    /// <summary>A failed OpenCascade operation can return a null shape; calling ShapeType on it crashes natively in NetOcc.</summary>
    private static Sh Guard(Sh? shape)
    {
        if (shape == null || shape.IsNull()) throw new FeatureError("The feature could not be built");
        return shape;
    }

    private static Sh RunBoolean(BRepAlgoAPI_BuilderAlgo builder)
    {
        builder.Build();
        if (!builder.IsDone()) throw new FeatureError("The feature could not be built");
        builder.SimplifyResult(true, true, 1e-3);
        return Guard(builder.Shape());
    }

    public static bool IsCompound(Sh s) => !s.IsNull() && s.ShapeType() == TopAbs_ShapeEnum.TopAbs_COMPOUND;

    /// <summary>Solids, open shells and loose faces of a shape, as separate pieces.</summary>
    public static List<Sh> Pieces(List<Sh> shapes)
    {
        var result = new List<Sh>();
        foreach (var s in shapes)
        {
            if (IsCompound(s))
            {
                result.AddRange(SubShapes(s, TopoKind.solid));
                result.AddRange(SubShapes(s, TopoKind.shell, TopoKind.solid));
                result.AddRange(SubShapes(s, TopoKind.face, TopoKind.shell));
            }
            else
            {
                result.Add(s);
            }
        }
        return result;
    }

    public static Sh Fuse(Sh a, Sh b) => IsCompound(a) || IsCompound(b) ? FuseAll(new List<Sh> { a, b }) : RunBoolean(new BRepAlgoAPI_Fuse(a, b));

    public static Sh FuseAll(List<Sh> shapes)
    {
        if (shapes.Count == 1 && !IsCompound(shapes[0])) return shapes[0];
        shapes = Pieces(shapes);
        if (shapes.Count == 1) return shapes[0];
        var args = new TopTools_ListOfShape();
        var tools = new TopTools_ListOfShape();
        args.Append(shapes[0]);
        for (var i = 1; i < shapes.Count; i++) tools.Append(shapes[i]);
        var builder = new BRepAlgoAPI_Fuse();
        builder.SetArguments(args);
        builder.SetTools(tools);
        return RunBoolean(builder);
    }

    public static Sh Cut(Sh a, Sh b)
    {
        if (!IsCompound(b)) return RunBoolean(new BRepAlgoAPI_Cut(a, b));
        var args = new TopTools_ListOfShape();
        var tools = new TopTools_ListOfShape();
        args.Append(a);
        foreach (var t in Pieces(new List<Sh> { b })) tools.Append(t);
        var builder = new BRepAlgoAPI_Cut();
        builder.SetArguments(args);
        builder.SetTools(tools);
        return RunBoolean(builder);
    }

    public static Sh Common(Sh a, Sh b) => RunBoolean(new BRepAlgoAPI_Common(a, b));

    /// <summary>A compound of the shapes (which stay usable).</summary>
    public static Sh Compound(List<Sh> shapes)
    {
        var builder = new TopoDS_Builder();
        var c = new TopoDS_Compound();
        builder.MakeCompound(c);
        foreach (var s in shapes) builder.Add(c, s);
        return c;
    }

    public static bool IsValid(Sh shape) => !shape.IsNull() && new BRepCheck_Analyzer(shape, true, false).IsValid();

    public static bool IsEmpty(Sh? shape)
    {
        if (shape == null || shape.IsNull()) return true;
        return SubShapes(shape, TopoKind.face).Count == 0;
    }

    /// <summary>Signed volume of a shape (0 for shapes without solids, negative when inside out).</summary>
    public static double VolumeOf(Sh shape)
    {
        if (shape.IsNull()) return 0;
        var props = new GProp_GProps();
        BRepGProp.VolumeProperties(shape, props, true, false, false);
        return props.Mass();
    }

    public static (Vec3 Min, Vec3 Max)? Bbox(Sh shape)
    {
        var box = new Bnd_Box();
        BRepBndLib.AddOptimal(shape, ref box, false, false);
        if (box.IsVoid()) return null;
        return (Xyz(box.CornerMin()), Xyz(box.CornerMax()));
    }

    // ---------- meshing ----------

    public static RawMesh MeshShape(Sh shape, double tolerance, double angular)
    {
        new BRepMesh_IncrementalMesh(shape, tolerance, false, angular, true).Perform();
        var positions = new List<float>();
        var normals = new List<float>();
        var indices = new List<uint>();
        var faceGroups = new List<int>();
        foreach (var fsh in SubShapes(shape, TopoKind.face))
        {
            var face = TopoDS.Face(fsh);
            Poly_Triangulation? tri = null;
            var loc = new TopLoc_Location();
            try { tri = BRep_Tool.Triangulation(face, loc); } catch { tri = null; }
            if (tri == null) continue;
            var nbNodes = tri.NbNodes();
            var nbTris = tri.NbTriangles();
            if (nbNodes == 0 || nbTris == 0) continue;
            var hasTf = !loc.IsIdentity();
            var tf = hasTf ? loc.Transformation() : new gp_Trsf();
            var pts = new Vec3[nbNodes + 1];
            var baseIndex = positions.Count / 3;
            for (var i = 1; i <= nbNodes; i++)
            {
                var p = tri.Node(i);
                if (hasTf) p = p.Transformed(tf);
                var v = Xyz(p);
                pts[i] = v;
                positions.Add((float)v.X);
                positions.Add((float)v.Y);
                positions.Add((float)v.Z);
            }
            var flip = face.Orientation() == TopAbs_Orientation.TopAbs_REVERSED;
            var nsum = new Vec3[nbNodes + 1];
            var start = indices.Count;
            for (var t = 1; t <= nbTris; t++)
            {
                var tr = tri.Triangle(t);
                int i1 = tr.Value(1), i2 = tr.Value(2), i3 = tr.Value(3);
                var p1 = pts[i1];
                var p2 = pts[i2];
                var p3 = pts[i3];
                var n = Vec.Cross(Vec.Sub(p2, p1), Vec.Sub(p3, p1));
                if (flip) n = Vec.Neg(n);
                nsum[i1] = Vec.Add(nsum[i1], n);
                nsum[i2] = Vec.Add(nsum[i2], n);
                nsum[i3] = Vec.Add(nsum[i3], n);
                indices.Add((uint)(baseIndex + i1 - 1));
                if (flip)
                {
                    indices.Add((uint)(baseIndex + i3 - 1));
                    indices.Add((uint)(baseIndex + i2 - 1));
                }
                else
                {
                    indices.Add((uint)(baseIndex + i2 - 1));
                    indices.Add((uint)(baseIndex + i3 - 1));
                }
            }
            for (var i = 1; i <= nbNodes; i++)
            {
                var n = Vec.Len(nsum[i]) > 1e-20 ? Vec.Normalize(nsum[i]) : new Vec3(0, 0, 1);
                normals.Add((float)n.X);
                normals.Add((float)n.Y);
                normals.Add((float)n.Z);
            }
            faceGroups.Add(start);
            faceGroups.Add(indices.Count - start);
            faceGroups.Add(HashOf(fsh));
        }
        return new RawMesh
        {
            Positions = positions.ToArray(),
            Normals = normals.ToArray(),
            Indices = indices.ToArray(),
            FaceGroups = faceGroups.ToArray(),
        };
    }

    public static EdgeMeshRaw MeshEdgesOf(Sh shape, double tolerance, double angular)
    {
        var lines = new List<float>();
        var groups = new List<int>();
        foreach (var esh in SubShapes(shape, TopoKind.edge))
        {
            try
            {
                var edge = TopoDS.Edge(esh);
                var ad = new BRepAdaptor_Curve(edge);
                var f = ad.FirstParameter();
                var l = ad.LastParameter();
                var td = new GCPnts_TangentialDeflection(ad, f, l, angular, tolerance, 2, 1e-9, 1e-7);
                var n = td.NbPoints();
                if (n < 2) continue;
                var start = lines.Count / 3;
                var prev = Xyz(td.Value(1));
                for (var i = 2; i <= n; i++)
                {
                    var cur = Xyz(td.Value(i));
                    lines.Add((float)prev.X);
                    lines.Add((float)prev.Y);
                    lines.Add((float)prev.Z);
                    lines.Add((float)cur.X);
                    lines.Add((float)cur.Y);
                    lines.Add((float)cur.Z);
                    prev = cur;
                }
                groups.Add(start);
                groups.Add((n - 1) * 2);
                groups.Add(HashOf(esh));
            }
            catch
            {
                // An edge that cannot be sampled is left out of the display mesh.
            }
        }
        return new EdgeMeshRaw { Lines = lines.ToArray(), Groups = groups.ToArray() };
    }

    // ---------- geometry builders ----------

    public static Sh MakeLine(Vec3 a, Vec3 b)
    {
        var p1 = Pnt(a);
        var p2 = Pnt(b);
        return new BRepBuilderAPI_MakeEdge(p1, p2).Edge();
    }

    public static Sh MakeCircle(double r, Vec3 center, Vec3 normal)
    {
        var p = Pnt(center);
        var d = Gdir(normal);
        var ax = new gp_Ax2(p, d);
        var c = new gp_Circ(ax, r);
        return new BRepBuilderAPI_MakeEdge(c).Edge();
    }

    public static Sh MakeCylinder(double r, double height, Vec3 origin, Vec3 axis)
    {
        var ax = new gp_Ax2(Pnt(origin), Gdir(axis));
        return Guard(new BRepPrimAPI_MakeCylinder(ax, r, height).Shape());
    }

    public static Sh MakeThreePointArc(Vec3 a, Vec3 mid, Vec3 b)
    {
        var p1 = Pnt(a);
        var p2 = Pnt(mid);
        var p3 = Pnt(b);
        var arc = new GC_MakeArcOfCircle(p1, p2, p3).Value();
        Geom_Curve curve = arc;
        return new BRepBuilderAPI_MakeEdge(curve).Edge();
    }

    public static Sh MakeBezierCurve(IReadOnlyList<Vec3> pts)
    {
        var poles = new TColgp_Array1OfPnt(1, pts.Count);
        for (var i = 0; i < pts.Count; i++)
        {
            var p = Pnt(pts[i]);
            poles.SetValue(i + 1, p);
        }
        var curve = new Geom_BezierCurve(poles);
        return new BRepBuilderAPI_MakeEdge(curve).Edge();
    }

    public static Sh AssembleWire(List<Sh> edges)
    {
        var mk = new BRepBuilderAPI_MakeWire();
        foreach (var e in edges) mk.Add(TopoDS.Edge(e));
        if (!mk.IsDone()) throw new FeatureError("The sketch edges could not be joined into a wire");
        return mk.Wire();
    }

    public static Sh MakeFace(Sh wire)
    {
        var w = TopoDS.Wire(wire);
        var mk = new BRepBuilderAPI_MakeFace(w, true);
        if (!mk.IsDone()) mk = new BRepBuilderAPI_MakeFace(w);
        if (!mk.IsDone()) throw new FeatureError("A face could not be made from the sketch loop");
        return mk.Face();
    }

    /// <summary>A closed planar wire offset in its plane by distance, corners rounded with arcs (replicad offset2D).</summary>
    public static Sh OffsetWire2D(Sh wire, double distance)
    {
        var mk = new BRepOffsetAPI_MakeOffset(TopoDS.Wire(wire), GeomAbs_JoinType.GeomAbs_Arc, false);
        mk.Perform(distance);
        if (!mk.IsDone()) throw new FeatureError("The wire could not be offset");
        var shape = Guard(mk.Shape());
        if (shape.ShapeType() == TopAbs_ShapeEnum.TopAbs_WIRE) return shape;
        var wires = SubShapes(shape, TopoKind.wire);
        return wires.Count > 0 ? wires[0] : shape;
    }

    public static Sh AddHolesInFace(Sh face, List<Sh> holeWires)
    {
        var f = TopoDS.Face(face);
        var mk = new BRepBuilderAPI_MakeFace(f);
        foreach (var h in holeWires) mk.Add(TopoDS.Wire(h));
        if (!mk.IsDone()) throw new FeatureError("The holes could not be cut in the face");
        return mk.Face();
    }

    public static Sh BasicFaceExtrusion(Sh face, Vec3 vec)
    {
        var v = Gvec(vec);
        return Guard(new BRepPrimAPI_MakePrism(face, v, true).Shape());
    }

    public static Sh Revolution(Sh face, Vec3 p, Vec3 d, double angleDeg)
    {
        var pp = Pnt(p);
        var gd = Gdir(d);
        var ax = new gp_Ax1(pp, gd);
        return Guard(new BRepPrimAPI_MakeRevol(face, ax, angleDeg * Math.PI / 180, true).Shape());
    }

    public static Sh Loft(List<Sh> wires, bool ruled)
    {
        var mk = new BRepOffsetAPI_ThruSections(true, ruled, 1e-6);
        foreach (var w in wires) mk.AddWire(TopoDS.Wire(w));
        mk.CheckCompatibility(true);
        mk.Build();
        return Guard(mk.Shape());
    }

    public static Sh GenericSweep(Sh profile, Sh spine, bool frenet)
    {
        var mk = new BRepOffsetAPI_MakePipeShell(TopoDS.Wire(spine));
        // As replicad's genericSweep: the builder's own default transition mode mangles corners.
        mk.SetTransitionMode(BRepBuilderAPI_TransitionMode.BRepBuilderAPI_RightCorner);
        if (frenet) mk.SetMode(true);
        mk.Add(profile, false, false);
        mk.Build();
        mk.MakeSolid();
        return Guard(mk.Shape());
    }

    public static Sh MakeOffsetShape(Sh solid, double offset)
    {
        var builder = new BRepOffsetAPI_MakeOffsetShape();
        var progress = new Message_ProgressRange();
        builder.PerformByJoin(solid, offset, 1e-3, OCC.Core.BRepOffset.BRepOffset_Mode.BRepOffset_Skin, false, false, GeomAbs_JoinType.GeomAbs_Arc, false, progress);
        return Guard(builder.Shape());
    }

    public static Sh MakeThickSolid(Sh solid, List<Sh> closingFaces, double offset)
    {
        var list = new TopTools_ListOfShape();
        foreach (var f in closingFaces) list.Append(f);
        var builder = new BRepOffsetAPI_MakeThickSolid();
        builder.MakeThickSolidByJoin(solid, list, offset, 1e-3, OCC.Core.BRepOffset.BRepOffset_Mode.BRepOffset_Skin, false, false, GeomAbs_JoinType.GeomAbs_Arc, false);
        builder.Build();
        return Guard(builder.Shape());
    }

    public static Sh SolidFromShell(Sh shell) => Guard(new OCC.Core.ShapeFix.ShapeFix_Solid().SolidFromShell(TopoDS.Shell(shell)));

    public static Sh MakeVertex(Vec3 p)
    {
        var pp = Pnt(p);
        return new BRepBuilderAPI_MakeVertex(pp).Vertex();
    }

    /// <summary>Closest points between two shapes and the distance between them.</summary>
    public static (double Distance, Vec3 P1, Vec3 P2) DistShapeShape(Sh s1, Sh s2)
    {
        var ext = new BRepExtrema_DistShapeShape();
        var progress = new Message_ProgressRange();
        ext.LoadS1(s1);
        ext.LoadS2(s2);
        ext.Perform(progress);
        if (!ext.IsDone() || ext.NbSolution() < 1) throw new FeatureError("Distance could not be computed");
        return (ext.Value(), Xyz(ext.PointOnShape1(1)), Xyz(ext.PointOnShape2(1)));
    }

    // ---------- STEP ----------

    /// <summary>The shape in STEP text, optionally with its product named.</summary>
    public static byte[] WriteStepShape(Sh shape, string? name = null)
    {
        var writer = new STEPControl_Writer();
        Interface_Static.SetIVal("write.step.schema", 5);
        Interface_Static.SetCVal("write.step.unit", "MM");
        var progress = new Message_ProgressRange();
        var tmp = TempPath("step");
        try
        {
            writer.Transfer(shape, STEPControl_StepModelType.STEPControl_AsIs, true, progress);
            if (writer.Write(tmp) != IFSelect_ReturnStatus.IFSelect_RetDone) throw new FeatureError("STEP export failed");
            var data = File.ReadAllBytes(tmp);
            return name != null ? NamedStep(data, name) : data;
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    private static byte[] NamedStep(byte[] data, string name)
    {
        var text = Encoding.UTF8.GetString(data);
        var value = StepString(name);
        var named = Regex.Replace(text, "'Open CASCADE STEP translator [^']*'", _ => value);
        named = Regex.Replace(named, "FILE_NAME\\('Open CASCADE Shape Model',('[^']*'),\\('Author'\\)", m => $"FILE_NAME({value},{m.Groups[1].Value},('')");
        return Encoding.UTF8.GetBytes(named);
    }

    /// <summary>A STEP file with every shape a named, coloured product of its own (replicad's exportSTEP).</summary>
    public static byte[] WriteStepAssembly(List<(Sh Shape, string Name, string? Color)> items)
    {
        string[] ints = { "write.surfacecurve.mode", "write.precision.mode", "write.step.assembly", "write.step.schema" };
        string[] strs = { "write.step.unit", "xstep.cascade.unit" };
        var savedI = ints.Select(k => Interface_Static.IVal(k)).ToArray();
        var savedC = strs.Select(k => Interface_Static.CVal(k)).ToArray();
        var naming = XCAFDoc_ShapeTool.AutoNaming();
        var tmp = TempPath("step");
        try
        {
            var doc = new TDocStd_Document("XmlOcaf");
            XCAFDoc_ShapeTool.SetAutoNaming(false);
            var main = doc.Main();
            var tool = XCAFDoc_DocumentTool.ShapeTool(main);
            var ctool = XCAFDoc_DocumentTool.ColorTool(main);
            foreach (var (shape, name, color) in items)
            {
                var node = tool.NewShape();
                tool.SetShape(node, shape);
                TDataStd_Name.Set(node, string.IsNullOrEmpty(name) ? Guid.NewGuid().ToString() : name);
                var c = WrapColor(color);
                ctool.SetColor(node, in c, XCAFDoc_ColorType.XCAFDoc_ColorSurf);
            }
            tool.UpdateAssemblies();
            Interface_Static.SetCVal("xstep.cascade.unit", "MM");
            Interface_Static.SetCVal("write.step.unit", "MM");
            var session = new XSControl_WorkSession();
            var writer = new STEPCAFControl_Writer(session, false);
            writer.SetColorMode(true);
            writer.SetLayerMode(true);
            writer.SetNameMode(true);
            Interface_Static.SetIVal("write.surfacecurve.mode", 1);
            Interface_Static.SetIVal("write.precision.mode", 0);
            Interface_Static.SetIVal("write.step.assembly", 2);
            Interface_Static.SetIVal("write.step.schema", 5);
            var progress = new Message_ProgressRange();
            if (!writer.Perform(doc, tmp, progress)) throw new FeatureError("STEP export failed");
            return File.ReadAllBytes(tmp);
        }
        finally
        {
            for (var j = 0; j < ints.Length; j++) Interface_Static.SetIVal(ints[j], savedI[j]);
            for (var j = 0; j < strs.Length; j++) Interface_Static.SetCVal(strs[j], savedC[j]);
            XCAFDoc_ShapeTool.SetAutoNaming(naming);
            TryDelete(tmp);
        }
    }

    private static Quantity_ColorRGBA WrapColor(string? hex)
    {
        var c = string.IsNullOrEmpty(hex) ? "#f00" : hex!;
        if (c.StartsWith("#")) c = c.Substring(1);
        if (c.Length == 3) c = string.Concat(c.Select(ch => new string(ch, 2)));
        double Slice(int index) => int.Parse(c.Substring(index * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new Quantity_ColorRGBA((float)(Slice(0) / 255.0), (float)(Slice(1) / 255.0), (float)(Slice(2) / 255.0), 1f);
    }

    /// <summary>A STEP string literal: quotes and backslashes doubled, other than printable ASCII as \X2\ (UTF-16) hex.</summary>
    public static string StepString(string s)
    {
        var sb = new StringBuilder();
        var wide = new StringBuilder();
        void Flush() { if (wide.Length > 0) { sb.Append("\\X2\\").Append(wide).Append("\\X0\\"); wide.Clear(); } }
        foreach (var ch in s)
        {
            var c = (int)ch;
            if (c >= 0x20 && c <= 0x7e)
            {
                Flush();
                sb.Append(c == 0x27 ? "''" : c == 0x5c ? "\\\\" : ch.ToString());
            }
            else if (c >= 0x20)
            {
                wide.Append(c.ToString("X4", CultureInfo.InvariantCulture));
            }
        }
        Flush();
        return "'" + sb + "'";
    }

    public static Sh ReadStep(string text)
    {
        var tmp = TempPath("step");
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            var reader = new STEPControl_Reader();
            var progress = new Message_ProgressRange();
            if (reader.ReadFile(tmp) != IFSelect_ReturnStatus.IFSelect_RetDone) throw new FeatureError("The STEP file could not be read");
            reader.TransferRoots(progress);
            var shape = reader.OneShape();
            if (IsEmpty(shape)) throw new FeatureError("The STEP file contains no geometry");
            return shape;
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    public static Sh ReadBrep(string text)
    {
        var tmp = TempPath("brep");
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            var shape = new TopoDS_Shape();
            var builder = new BRep_Builder();
            if (!BRepTools.Read(shape, tmp, builder)) throw new FeatureError("The BREP file could not be read");
            if (IsEmpty(shape)) throw new FeatureError("The BREP file contains no geometry");
            return shape;
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    private static string TempPath(string ext) => Path.Combine(Path.GetTempPath(), $"bkcad-{Guid.NewGuid():N}.{ext}");

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* best effort */ }
    }
}
