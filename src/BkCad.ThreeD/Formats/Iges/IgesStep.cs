// Ported from reference/everything/src/parametric/src/formats/iges/step.ts (AGPL-3.0-only).
// Writes converted IGES faces as STEP (AP214) for the geometry kernel's STEP
// reader, which builds the faces' topology and parameter-space curves and
// repairs small gaps. Trimmed surfaces become faces of an open shell (sewn
// together afterwards); IGES B-rep solids keep their shared edges.

namespace BkCad.ThreeD.Formats.Iges;

public static class IgesStep
{
    private static string Ref(int id) => "#" + id;
    private static string List(IEnumerable<int> ids) => "(" + string.Join(",", ids.Select(Ref)) + ")";
    private static string Reals(IEnumerable<double> xs) => "(" + string.Join(",", xs.Select(IgesWrite.IgesReal)) + ")";
    private static string Ints(IEnumerable<int> xs) => "(" + string.Join(",", xs) + ")";

    private static string Str(string s) =>
        "'" + IgesWrite.AsciiOnly(s).Replace("'", "''").Replace(((char)92).ToString(), new string((char)92, 2)) + "'";

    internal sealed class StepWriter
    {
        public List<string> Lines { get; } = new();
        private int n;

        public int Add(string body)
        {
            Lines.Add($"#{++n}={body};");
            return n;
        }

        public int Point(double[] p) => Add($"CARTESIAN_POINT('',{Reals(new[] { p[0], p[1], p[2] })})");

        public int Dir(double[] d) => Add($"DIRECTION('',{Reals(Nurbs.Unit(d))})");

        public int Axis2(double[] o, double[] z, double[] x) =>
            Add($"AXIS2_PLACEMENT_3D('',{Ref(Point(o))},{Ref(Dir(z))},{Ref(Dir(x))})");

        public int BsplineCurve(NurbsCurve c0)
        {
            var c = Nurbs.SimplifyCurve(c0);
            var (knots, mults) = Nurbs.CompressKnots(c.Knots);
            var pts = List(c.Poles.Select(p => Point(p)));
            if (c.Weights == null)
                return Add($"B_SPLINE_CURVE_WITH_KNOTS('',{c.Degree},{pts},.UNSPECIFIED.,.F.,.F.,{Ints(mults)},{Reals(knots)},.UNSPECIFIED.)");
            return Add($"(BOUNDED_CURVE()B_SPLINE_CURVE({c.Degree},{pts},.UNSPECIFIED.,.F.,.F.)B_SPLINE_CURVE_WITH_KNOTS({Ints(mults)},{Reals(knots)},.UNSPECIFIED.)CURVE()GEOMETRIC_REPRESENTATION_ITEM()RATIONAL_B_SPLINE_CURVE({Reals(c.Weights)})REPRESENTATION_ITEM(''))");
        }

        public int BsplineSurface(NurbsSurface s0)
        {
            var s = Nurbs.SimplifySurface(s0);
            var u = Nurbs.CompressKnots(s.KnotsU);
            var v = Nurbs.CompressKnots(s.KnotsV);
            var net = "(" + string.Join(",", s.Poles.Select(row => List(row.Select(p => Point(p))))) + ")";
            if (s.Weights == null)
                return Add($"B_SPLINE_SURFACE_WITH_KNOTS('',{s.DegU},{s.DegV},{net},.UNSPECIFIED.,.F.,.F.,.F.,{Ints(u.Mults)},{Ints(v.Mults)},{Reals(u.Knots)},{Reals(v.Knots)},.UNSPECIFIED.)");
            var w = "(" + string.Join(",", s.Weights.Select(r => Reals(r))) + ")";
            return Add($"(BOUNDED_SURFACE()B_SPLINE_SURFACE({s.DegU},{s.DegV},{net},.UNSPECIFIED.,.F.,.F.,.F.)B_SPLINE_SURFACE_WITH_KNOTS({Ints(u.Mults)},{Ints(v.Mults)},{Reals(u.Knots)},{Reals(v.Knots)},.UNSPECIFIED.)GEOMETRIC_REPRESENTATION_ITEM()RATIONAL_B_SPLINE_SURFACE({w})REPRESENTATION_ITEM('')SURFACE())");
        }

        /// <summary>A curve's unbounded geometry (edges are bounded by their vertices).</summary>
        public int Curve(Curve3 c)
        {
            switch (c.Kind)
            {
                case "line":
                {
                    var d = new[] { c.B[0] - c.A[0], c.B[1] - c.A[1], c.B[2] - c.A[2] };
                    var nd = Nurbs.Norm(d);
                    var len = nd == 0 || double.IsNaN(nd) ? 1 : nd;
                    return Add($"LINE('',{Ref(Point(c.A))},{Ref(Add($"VECTOR('',{Ref(Dir(d))},{IgesWrite.IgesReal(len)})"))})");
                }
                case "circle":
                    return Add($"CIRCLE('',{Ref(Axis2(c.C!, Nurbs.Cross(c.X!, c.Y!), c.X!))},{IgesWrite.IgesReal(c.R)})");
                case "ellipse":
                    // STEP ellipses have the major axis along x.
                    if (c.R1 >= c.R2) return Add($"ELLIPSE('',{Ref(Axis2(c.C!, Nurbs.Cross(c.X!, c.Y!), c.X!))},{IgesWrite.IgesReal(c.R1)},{IgesWrite.IgesReal(c.R2)})");
                    return Add($"ELLIPSE('',{Ref(Axis2(c.C!, Nurbs.Cross(c.X!, c.Y!), c.Y!))},{IgesWrite.IgesReal(c.R2)},{IgesWrite.IgesReal(c.R1)})");
                default:
                    return BsplineCurve(c.N!);
            }
        }

        public int Surface(Surf s)
        {
            switch (s.Kind)
            {
                case "plane": return Add($"PLANE('',{Ref(Axis2(s.O, s.Z, s.X))})");
                case "cylinder": return Add($"CYLINDRICAL_SURFACE('',{Ref(Axis2(s.O, s.Z, s.X))},{IgesWrite.IgesReal(s.R)})");
                case "cone": return Add($"CONICAL_SURFACE('',{Ref(Axis2(s.O, s.Z, s.X))},{IgesWrite.IgesReal(s.R)},{IgesWrite.IgesReal(s.Angle)})");
                case "sphere": return Add($"SPHERICAL_SURFACE('',{Ref(Axis2(s.O, s.Z, s.X))},{IgesWrite.IgesReal(s.R)})");
                case "torus": return Add($"TOROIDAL_SURFACE('',{Ref(Axis2(s.O, s.Z, s.X))},{IgesWrite.IgesReal(s.R)},{IgesWrite.IgesReal(s.Minor)})");
                case "revolution":
                {
                    var ax = Add($"AXIS1_PLACEMENT('',{Ref(Point(s.O))},{Ref(Dir(s.Z))})");
                    return Add($"SURFACE_OF_REVOLUTION('',{Ref(Curve(s.Curve!))},{Ref(ax)})");
                }
                case "extrusion":
                {
                    var nd = Nurbs.Norm(s.D!);
                    var len = nd == 0 || double.IsNaN(nd) ? 1 : nd;
                    return Add($"SURFACE_OF_LINEAR_EXTRUSION('',{Ref(Curve(s.Curve!))},{Ref(Add($"VECTOR('',{Ref(Dir(s.D!))},{IgesWrite.IgesReal(len)})"))})");
                }
                default:
                    return BsplineSurface(s.N!);
            }
        }
    }

    /// <summary>A point halfway along a curve's parameter range (for matching seams).</summary>
    private static double[] MidPoint(Curve3 c)
    {
        switch (c.Kind)
        {
            case "line":
            {
                var o = new double[3];
                for (var i = 0; i < 3; i++) o[i] = (c.A[i] + c.B[i]) / 2;
                return o;
            }
            case "circle":
            {
                var t = (c.A0 + c.A1) / 2;
                var o = new double[3];
                for (var i = 0; i < 3; i++) o[i] = c.C![i] + c.R * (Math.Cos(t) * c.X![i] + Math.Sin(t) * c.Y![i]);
                return o;
            }
            case "ellipse":
            {
                var t = (c.A0 + c.A1) / 2;
                var o = new double[3];
                for (var i = 0; i < 3; i++) o[i] = c.C![i] + c.R1 * Math.Cos(t) * c.X![i] + c.R2 * Math.Sin(t) * c.Y![i];
                return o;
            }
            default:
            {
                var (a, b) = Nurbs.CurveDomain(c.N!);
                return Nurbs.CurvePoint(c.N!, (a + b) / 2);
            }
        }
    }

    /// <summary>
    /// A trimmed face: each loop gets its own vertices (joined where pieces meet)
    /// and edges. A piece that runs back along an earlier piece of the loop (the
    /// seam of a closed surface) reuses that edge the other way round.
    /// </summary>
    private static int TrimmedFace(StepWriter w, Surf surface, bool sense, List<Curve3[]> loops, double tol)
    {
        var surf = w.Surface(surface);
        var bounds = new List<int>();
        for (var li = 0; li < loops.Count; li++)
        {
            var loop = loops[li];
            var n = loop.Length;
            // The vertex between piece i-1 and piece i: the middle of the two ends.
            var pts = new double[n][];
            for (var i = 0; i < n; i++)
            {
                var prevEnd = IgesConvert.CurveEnd(loop[(i + n - 1) % n]);
                var start = IgesConvert.CurveStart(loop[i]);
                if (Nurbs.Distance(prevEnd, start) <= tol * 100)
                {
                    var mid = new double[3];
                    for (var k = 0; k < 3; k++) mid[k] = (prevEnd[k] + start[k]) / 2;
                    pts[i] = mid;
                }
                else pts[i] = start;
            }
            // Ends that meet are one vertex (a seam's ends are shared with the pieces around it).
            var vid = new int[n];
            var made = new List<(double[] P, int Id)>();
            for (var i = 0; i < n; i++)
            {
                var p = pts[i];
                var hit = -1;
                for (var k = 0; k < made.Count; k++)
                {
                    if (Nurbs.Distance(made[k].P, p) <= tol * 10) { hit = k; break; }
                }
                if (hit >= 0) { vid[i] = made[hit].Id; continue; }
                var id = w.Add($"VERTEX_POINT('',{Ref(w.Point(p))})");
                made.Add((p, id));
                vid[i] = id;
            }
            var mids = loop.Select(MidPoint).ToArray();
            var edges = new List<(int Id, int A, int B, double[] Mid)>();
            var oes = new List<int>();
            for (var i = 0; i < n; i++)
            {
                var a = vid[i]; var b = vid[(i + 1) % n];
                var back = -1;
                for (var k = 0; k < edges.Count; k++)
                {
                    if (edges[k].A == b && edges[k].B == a && Nurbs.Distance(edges[k].Mid, mids[i]) <= tol * 10) { back = k; break; }
                }
                if (back >= 0) { oes.Add(w.Add($"ORIENTED_EDGE('',*,*,{Ref(edges[back].Id)},.F.)")); continue; }
                var id = w.Add($"EDGE_CURVE('',{Ref(a)},{Ref(b)},{Ref(w.Curve(loop[i]))},.T.)");
                edges.Add((id, a, b, mids[i]));
                oes.Add(w.Add($"ORIENTED_EDGE('',*,*,{Ref(id)},.T.)"));
            }
            var el = w.Add($"EDGE_LOOP('',{List(oes)})");
            bounds.Add(w.Add($"{(li == 0 ? "FACE_OUTER_BOUND" : "FACE_BOUND")}('',{Ref(el)},.T.)"));
        }
        return w.Add($"ADVANCED_FACE('',{List(bounds)},{Ref(surf)},{(sense ? ".T." : ".F.")})");
    }

    private static int BrepSolid(StepWriter w, Brep b)
    {
        var verts = b.Vertices.Select(p => w.Add($"VERTEX_POINT('',{Ref(w.Point(p))})")).ToList();
        var edges = b.Edges.Select(e => w.Add($"EDGE_CURVE('',{Ref(verts[e.V0])},{Ref(verts[e.V1])},{Ref(w.Curve(e.Curve))},.T.)")).ToList();
        var shells = new List<int>();
        foreach (var faces in b.Shells)
        {
            var ids = new List<int>();
            foreach (var f in faces)
            {
                var surf = w.Surface(f.Surface);
                var bounds = new List<int>();
                for (var li = 0; li < f.Loops.Count; li++)
                {
                    var loop = f.Loops[li];
                    var oes = loop.Select(x => w.Add($"ORIENTED_EDGE('',*,*,{Ref(edges[x.E])},{(x.Fwd ? ".T." : ".F.")})")).ToList();
                    var el = w.Add($"EDGE_LOOP('',{List(oes)})");
                    bounds.Add(w.Add($"{(li == 0 ? "FACE_OUTER_BOUND" : "FACE_BOUND")}('',{Ref(el)},.T.)"));
                }
                ids.Add(w.Add($"ADVANCED_FACE('',{List(bounds)},{Ref(surf)},{(f.Sense ? ".T." : ".F.")})"));
            }
            shells.Add(w.Add($"CLOSED_SHELL('',{List(ids)})"));
        }
        if (shells.Count == 1) return w.Add($"MANIFOLD_SOLID_BREP('',{Ref(shells[0])})");
        var voids = shells.Skip(1).Select(s => w.Add($"ORIENTED_CLOSED_SHELL('',*,{Ref(s)},.F.)")).ToList();
        return w.Add($"BREP_WITH_VOIDS('',{Ref(shells[0])},{List(voids)})");
    }

    /// <summary>STEP text of the converted model, in millimetres.</summary>
    public static string ModelToStep(IgesModel model, string name, double tol) =>
        GeometryToStep(model.Faces, model.Breps, name, tol);

    /// <summary>STEP text of one geometry set, in millimetres.</summary>
    public static string GeometryToStep(IReadOnlyList<TrimmedFace> modelFaces, IReadOnlyList<Brep> modelBreps, string name, double tol)
    {
        var w = new StepWriter();
        var appCtx = w.Add("APPLICATION_CONTEXT('core data for automotive mechanical design processes')");
        w.Add($"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,{Ref(appCtx)})");
        var prodCtx = w.Add($"PRODUCT_CONTEXT('',{Ref(appCtx)},'mechanical')");
        var prod = w.Add($"PRODUCT({Str(name)},{Str(name)},'',({Ref(prodCtx)}))");
        var pdf = w.Add($"PRODUCT_DEFINITION_FORMATION('','',{Ref(prod)})");
        var pdc = w.Add($"PRODUCT_DEFINITION_CONTEXT('part definition',{Ref(appCtx)},'design')");
        var pd = w.Add($"PRODUCT_DEFINITION('design','',{Ref(pdf)},{Ref(pdc)})");
        var pds = w.Add($"PRODUCT_DEFINITION_SHAPE('','',{Ref(pd)})");
        var lu = w.Add("(LENGTH_UNIT()NAMED_UNIT(*)SI_UNIT(.MILLI.,.METRE.))");
        var au = w.Add("(NAMED_UNIT(*)PLANE_ANGLE_UNIT()SI_UNIT($,.RADIAN.))");
        var su = w.Add("(NAMED_UNIT(*)SI_UNIT($,.STERADIAN.)SOLID_ANGLE_UNIT())");
        var unc = w.Add($"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE({IgesWrite.IgesReal(tol)}),{Ref(lu)},'distance_accuracy_value','')");
        var gctx = w.Add($"(GEOMETRIC_REPRESENTATION_CONTEXT(3)GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT(({Ref(unc)}))GLOBAL_UNIT_ASSIGNED_CONTEXT(({Ref(lu)},{Ref(au)},{Ref(su)}))REPRESENTATION_CONTEXT('',''))");
        var items = new List<int> { w.Axis2(new double[] { 0, 0, 0 }, new double[] { 0, 0, 1 }, new double[] { 1, 0, 0 }) };
        foreach (var b in modelBreps) items.Add(BrepSolid(w, b));
        if (modelFaces.Count > 0)
        {
            var faces = modelFaces.Select(f => TrimmedFace(w, f.Surface, f.Sense, f.Loops, tol)).ToList();
            items.Add(w.Add($"SHELL_BASED_SURFACE_MODEL('',({Ref(w.Add($"OPEN_SHELL('',{List(faces)})"))}))"));
        }
        var rep = w.Add($"ADVANCED_BREP_SHAPE_REPRESENTATION('',{List(items)},{Ref(gctx)})");
        w.Add($"SHAPE_DEFINITION_REPRESENTATION({Ref(pds)},{Ref(rep)})");
        var lines = new List<string>
        {
            "ISO-10303-21;",
            "HEADER;",
            "FILE_DESCRIPTION(('IGES model'),'2;1');",
            $"FILE_NAME({Str(name)},'',(''),(''),'3D','3D','');",
            "FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));",
            "ENDSEC;",
            "DATA;",
        };
        lines.AddRange(w.Lines);
        lines.Add("ENDSEC;");
        lines.Add("END-ISO-10303-21;");
        lines.Add("");
        return string.Join("\n", lines);
    }
}
