// Ported from reference/everything/src/parametric/tests/iges.test.ts (AGPL-3.0-only).
// IGES export and import. Exports are read back by this reader and checked
// against the model; the fixtures in fixtures/iges were written by another
// IGES writer (OpenCascade's, in trimmed-surface and B-rep modes) from a plate
// with a hole and a filleted edge (one in inches), a loft and a revolved
// spline profile.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BkCad.Parametric;
using BkCad.Parametric.App;
using BkCad.Parametric.Assembly;
using BkCad.Parametric.Formats.Iges;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepGProp;
using OCC.Core.BRepPrimAPI;
using OCC.Core.GProp;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.Parametric.Tests;

public class IgesTests
{
    private static string Text(byte[] data) => Encoding.UTF8.GetString(data);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "iges", name));

    /// <summary>Volume integrated to a tight tolerance (rational surfaces need it).</summary>
    private static double Volume(Sh shape)
    {
        var p = new GProp_GProps();
        BRepGProp.VolumeProperties(shape, p, 1e-9, true, false);
        return Math.Abs(p.Mass());
    }

    private static ModelBuilder Built(List<Feature> features)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest { Features = features, UpTo = features.Count, Blobs = new(), Quality = 0 });
        Assert.Empty(res.Status.Where(s => !s.Ok));
        return b;
    }

    /// <summary>Imports through the regular import feature, as the app does after converting.</summary>
    private static (List<FaceInfo> Faces, Sh Shape) Imported(string step)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { new ImportFeature { Id = "i", Name = "i", Format = "step", Blob = "b", FileName = "x.igs" } },
            UpTo = 1,
            Blobs = new() { ["b"] = step },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok);
        return (res.Faces, b.CurrentShapes().Body!);
    }

    private static HashSet<string> Types(IEnumerable<FaceInfo> faces) => faces.Select(f => f.Type).ToHashSet();

    private static HashSet<string> Types(IEnumerable<(Sh Shape, SurfDesc Desc)> faces) => faces.Select(f => f.Desc.Type).ToHashSet();

    private static IgesParam[] A(params IgesParam[] xs) => xs;

    private static double[][] Z0(params (double X, double Y)[] pts) => pts.Select(p => new[] { p.X, p.Y, 0.0 }).ToArray();

    private static double[] Nums(IEnumerable<string> ps) =>
        ps.Select(p => double.Parse(p.Replace('D', 'E'), CultureInfo.InvariantCulture)).ToArray();

    /// <summary>A unit square plane patch (128) as a trimmed face (144) bounded by `loop`.</summary>
    private static int SquareFace(IgesWrite.IgesWriter w, Func<int, int> loop, string? status = null)
    {
        var srf = w.Add(128, A(1, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 1, 1, 1, 0, 0, 0, 10, 0, 0, 0, 10, 0, 10, 10, 0, 0, 1, 0, 1), status: "00010000");
        return w.Add(144, A(srf, 1, 0, loop(srf)), status: status ?? "00000000");
    }

    private static int[] Lines(IgesWrite.IgesWriter w, double[][] pts) => pts.Select((p, i) =>
    {
        var q = pts[(i + 1) % pts.Length];
        return w.Add(110, A(p[0], p[1], p[2], q[0], q[1], q[2]), status: "00010000");
    }).ToArray();

    private static IgesParam[] Join(int head, IEnumerable<int> rest)
    {
        var list = new List<IgesParam> { head };
        foreach (var r in rest) list.Add(r);
        return list.ToArray();
    }

    private static IgesModel Convert(IgesWrite.IgesWriter w) => IgesConvert.ConvertIges(IgesParse.ParseIges(w.ToString(new IgesWriteOptions { Name = "t", FileName = "t.igs", Resolution = 1e-6 })));

    private static List<SkEntity> Revolved() => new()
    {
        new SkPoint { Id = "p0", X = 2, Y = 0 }, new SkPoint { Id = "p1", X = 8, Y = 2 }, new SkPoint { Id = "p2", X = 10, Y = 10 },
        new SkPoint { Id = "p3", X = 4, Y = 18 }, new SkPoint { Id = "p4", X = 2, Y = 12 },
        new SkSpline { Id = "sp", Pts = new() { "p0", "p1", "p2", "p3" } },
        new SkLine { Id = "l1", A = "p3", B = "p4" }, new SkLine { Id = "l2", A = "p4", B = "p0" },
        new SkPoint { Id = "a1", X = 0, Y = -5 }, new SkPoint { Id = "a2", X = 0, Y = 25 },
        new SkLine { Id = "ax", A = "a1", B = "a2", Construction = true },
    };

    // ---------- IGES NURBS geometry ----------

    [Fact]
    public void WritesExactArcsWhoseParameterMapsToTheAngle()
    {
        var c = new double[] { 1, 2, 3 };
        var e1 = new double[] { 4, 0, 0 };
        var e2 = new double[] { 0, 0, 4 };
        var arc = Nurbs.ArcCurve(c, e1, e2, -0.3, 4.1);
        foreach (var t in new[] { -0.3, 0.2, 1.3, 2.9, 4.1 })
        {
            var u = Nurbs.AngleToParam(-0.3, 4.1, t);
            H.CloseTo(t, Nurbs.ParamToAngle(-0.3, 4.1, u), 12);
            var p = Nurbs.CurvePoint(arc, u);
            var want = Enumerable.Range(0, 3).Select(i => c[i] + Math.Cos(t) * e1[i] + Math.Sin(t) * e2[i]).ToArray();
            Assert.True(Nurbs.Distance(p, want) < 1e-12);
        }
    }

    [Fact]
    public void RevolvesAGeneratrixExactlyASphereFromAHalfCircle()
    {
        var gen = Nurbs.ArcCurve(new double[] { 0, 0, 0 }, new double[] { 5, 0, 0 }, new double[] { 0, 0, 5 }, -Math.PI / 2, Math.PI / 2);
        var s = Nurbs.RevolveCurve(gen, new double[] { 0, 0, 0 }, new double[] { 0, 0, 1 }, 0, 2 * Math.PI);
        foreach (var u in new[] { 0.0, 1, 2.5, 5, 6.28 })
            foreach (var v in new[] { -1.5, -0.2, 0.7, 1.5 })
            {
                var p = Nurbs.SurfacePoint(s, Nurbs.AngleToParam(0, 2 * Math.PI, u), Nurbs.AngleToParam(-Math.PI / 2, Math.PI / 2, v));
                H.CloseTo(5, Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]), 12);
            }
    }

    [Fact]
    public void ClampsAnUnclampedBSplineAndRaisesItsDegreeWithoutMovingIt()
    {
        var c = new NurbsCurve
        {
            Degree = 3,
            Knots = new double[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 },
            Poles = new double[][] { new double[] { 0, 0, 0 }, new double[] { 1, 2, 0 }, new double[] { 3, 3, 1 }, new double[] { 4, 0, 2 }, new double[] { 6, -1, 1 }, new double[] { 7, 2, 0 } },
            Weights = new double[] { 1, 2, 1, 0.5, 1, 1 },
        };
        var k = Nurbs.ClampCurve(c);
        var (a, b) = Nurbs.CurveDomain(c);
        var (ka, kb) = Nurbs.CurveDomain(k);
        Assert.Equal(a, ka);
        Assert.Equal(b, kb);
        Assert.Equal(new[] { a, a, a, a }, k.Knots.Take(4).ToArray());
        var e = Nurbs.ElevateDegree(k);
        for (var i = 0; i <= 10; i++)
        {
            var t = a + ((b - a) * i) / 10;
            Assert.True(Nurbs.Distance(Nurbs.CurvePoint(k, t), Nurbs.CurvePoint(c, t)) < 1e-12);
            Assert.True(Nurbs.Distance(Nurbs.CurvePoint(e, t), Nurbs.CurvePoint(c, t)) < 1e-12);
        }
    }

    [Fact]
    public void InterpolatesCurvesWithinTheToleranceItIsGiven()
    {
        double[] Ev(double t) => new[] { Math.Cos(t) * 10, Math.Sin(3 * t), t * t };
        var c = Nurbs.FitCurve(Ev, 0, 2, 1e-7);
        for (var i = 0; i <= 50; i++) Assert.True(Nurbs.Distance(Nurbs.CurvePoint(c, (2.0 * i) / 50), Ev((2.0 * i) / 50)) < 2e-7);
    }

    // ---------- IGES file format ----------

    [Fact]
    public void WritesRealsWithADecimalPointAndOnly7BitText()
    {
        Assert.Equal("0.", IgesWrite.IgesReal(0));
        Assert.Equal("0.", IgesWrite.IgesReal(-0.0));
        Assert.Equal("3.", IgesWrite.IgesReal(3));
        Assert.Equal("-2.5", IgesWrite.IgesReal(-2.5));
        Assert.Equal("1.E-7", IgesWrite.IgesReal(1e-7));
        Assert.Equal("1.5E21", IgesWrite.IgesReal(1.5e21));
        Assert.Equal("Stra_e Unit __", IgesWrite.AsciiOnly("Straße Ünit 🙂"));
    }

    [Fact]
    public void WritesFixed80ColumnSectionsWithSequenceNumbersAndAMatchingTerminateLine()
    {
        var w = new IgesWrite.IgesWriter();
        var longStr = new string('x', 150);
        w.Add(110, A(0, 0, 0, IgesParam.Real(1), IgesParam.Real(2), IgesParam.Real(3)));
        w.Add(406, A(1, $"{longStr.Length}H{longStr}"), form: 15);
        var output = w.ToString(new IgesWriteOptions { Name = "O'Brien, Bracket", FileName = "b.igs", Resolution = 1e-6, Date = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) });
        var lines = output.TrimEnd().Split((char)10);
        foreach (var l in lines) Assert.Equal(80, l.Length);
        var counts = new Dictionary<char, int>();
        foreach (var l in lines)
        {
            var s = l[72];
            counts[s] = counts.GetValueOrDefault(s) + 1;
            Assert.Equal(counts[s], int.Parse(l.Substring(73), CultureInfo.InvariantCulture));
        }
        var wantLast = $"S{("1".PadLeft(7, '0'))}G{counts['G'].ToString(CultureInfo.InvariantCulture).PadLeft(7, '0')}D{counts['D'].ToString(CultureInfo.InvariantCulture).PadLeft(7, '0')}P{counts['P'].ToString(CultureInfo.InvariantCulture).PadLeft(7, '0')}";
        Assert.Equal(wantLast, lines[^1].Substring(0, 32));
        // Read back: the long string spans lines, the name keeps its comma.
        var f = IgesParse.ParseIges(output);
        Assert.Equal("16HO'Brien, Bracket", f.Global[2]);
        Assert.Equal("15H20260102.030405", f.Global[17]);
        Assert.Equal($"150H{longStr}", f.Entities[3].Params[1]);
        Assert.Equal(new double[] { 0, 0, 0, 1, 2, 3 }, f.Entities[1].Params.Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray());
    }

    [Fact]
    public void ReadsOtherDelimitersDExponentsAndStringsHoldingDelimiters()
    {
        Assert.Equal(new List<string> { "5Ha;b,c", "2.D1", "", "" }, IgesParse.Tokenize("5Ha;b,c;2.D1;;/", ";", "/"));
        string G(string s) => s.PadRight(72) + "G0000001";
        var nl = new string(new[] { (char)13, (char)10 });
        var file = string.Join(nl, new[]
        {
            new string(' ', 72) + "S0000001",
            G("1H;;1H/;4Hname;6Hb;.igs;;;32;38;6;308;15;;1.;1;2HIN;1;0.01;;0.0001;100./"),
            "     110       1       0       0       0       0       0       000000000D0000001",
            "     110       0       0       1       0                               0D0000002",
            "110;1.D0;2.;3.;4.;5.;6./                                               1P0000001",
            "S0000001G0000001D0000002P0000001".PadRight(72) + "T0000001",
        });
        var f = IgesParse.ParseIges(file);
        Assert.Equal(25.4, f.Unit);
        Assert.Equal(0.0001, f.Resolution);
        Assert.Equal(new double[] { 1, 2, 3, 4, 5, 6 }, Nums(f.Entities[1].Params));
    }

    [Fact]
    public void SaysWhyAFileCannotBeRead()
    {
        Assert.Throws<IgesError>(() => IgesParse.ParseIges("ISO-10303-21;" + (char)10 + "HEADER;"));
        var e1 = Assert.Throws<IgesError>(() => IgesParse.ParseIges(new string(new[] { (char)0, (char)1 }) + "binary"));
        Assert.Matches("binary IGES", e1.Message);
        var e2 = Assert.Throws<IgesError>(() => IgesParse.ParseIges(new string(' ', 72) + "C0000001" + (char)10));
        Assert.Matches("compressed IGES", e2.Message);
        // Only curves: nothing to import as a body.
        var w = new IgesWrite.IgesWriter();
        w.Add(110, A(0, 0, 0, 1, 1, 1));
        var e3 = Assert.Throws<IgesError>(() => IgesConvert.ConvertIges(IgesParse.ParseIges(w.ToString(new IgesWriteOptions { Name = "x", FileName = "x.igs", Resolution = 1e-6 }))));
        Assert.Matches("only curves or points", e3.Message);
    }

    // ---------- IGES entities ----------

    [Fact]
    public void ReadsATrimmedPlaneBuildingModelSpaceEdgesFromABoundaryGivenOnlyInParameterSpace()
    {
        var w = new IgesWrite.IgesWriter();
        SquareFace(w, srf =>
        {
            // A triangle in (u, v) from 0 to 1: CPTR is 0.
            var uv = new[] { new double[] { 0, 0, 0 }, new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 } };
            var segs = Lines(w, uv);
            var comp = w.Add(102, Join(3, segs), status: "00010500");
            return w.Add(142, A(1, srf, comp, 0, 1), status: "00010500");
        });
        var m = Convert(w);
        Assert.Equal(1, m.Faces.Count);
        Assert.Equal("plane", m.Faces[0].Surface.Kind);
        var loop = m.Faces[0].Loops[0];
        Assert.Equal(3, loop.Length);
        Assert.True(Nurbs.Distance(IgesConvert.CurveStart(loop[0]), new double[] { 0, 0, 0 }) < 1e-9);
        Assert.True(Nurbs.Distance(IgesConvert.CurveEnd(loop[0]), new double[] { 10, 0, 0 }) < 1e-9);
        Assert.True(Nurbs.Distance(IgesConvert.CurveEnd(loop[1]), new double[] { 0, 10, 0 }) < 1e-9);
    }

    [Fact]
    public void PlacesCurvesWithTheirTransformationAndReadsBoundedSurfacesAndSubfigures()
    {
        var w = new IgesWrite.IgesWriter();
        // 124: a quarter turn about z, then up 5.
        var tr = w.Add(124, A(0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1, 5));
        // A 143 bounded plane: a square through a 141 boundary whose pieces run the other way (SENSE 2).
        var srf = w.Add(128, A(1, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 1, 1, 1, 0, 0, 0, 10, 0, 0, 0, 10, 0, 10, 10, 0, 0, 1, 0, 1), status: "00010000");
        var comp = w.Add(102, Join(4, Lines(w, Z0((0, 0), (0, 10), (10, 10), (10, 0)))), status: "00010000");
        var bnd = w.Add(141, A(0, 2, srf, 1, comp, 2, 0), status: "00010000");
        w.Add(143, A(0, srf, 1, bnd));
        // A face bounded by a full circle of radius 2, placed by the 124.
        var s2 = w.Add(128, A(1, 1, 1, 1, 0, 0, 1, 0, 0, -5, -5, 5, 5, -5, -5, 5, 5, 1, 1, 1, 1, -5, -5, 0, 5, -5, 0, -5, 5, 0, 5, 5, 0, -5, 5, -5, 5), status: "00010000");
        var arc = w.Add(100, A(0, 0, 0, 2, 0, 2, 0), status: "00010000");
        w.Add(144, A(s2, 1, 0, w.Add(142, A(1, s2, 0, arc, 2), status: "00010000")));
        // 308/408: a unit square bounded plane, twice as large and moved 100 along x.
        var sqc = w.Add(102, Join(4, Lines(w, Z0((0, 0), (1, 0), (1, 1), (0, 1)))), status: "00010000");
        var sub = w.Add(108, A(0, 0, 1, 0, sqc, 0, 0, 0, 0), form: 1, status: "00010000");
        var def = w.Add(308, A(0, "3HSUB", 1, sub), status: "00010200");
        w.Add(408, A(def, 100, 0, 0, 2));
        // The arc's directory entry names the transformation (field 7).
        var file = string.Join(((char)10).ToString(), w.ToString(new IgesWriteOptions { Name = "t", FileName = "t.igs", Resolution = 1e-6 }).Split((char)10)
            .Select(l => l.Length > 72 && l[72] == 'D' && int.Parse(l.Substring(73), CultureInfo.InvariantCulture) == arc
                ? l.Substring(0, 48) + tr.ToString(CultureInfo.InvariantCulture).PadLeft(8) + l.Substring(56)
                : l));
        var m = IgesConvert.ConvertIges(IgesParse.ParseIges(file));
        Assert.Equal(0, m.Skipped);
        Assert.Equal(3, m.Faces.Count);
        var bounded = m.Faces[0];
        var round = m.Faces[1];
        var instance = m.Faces[2];
        // The 141's reversed pieces run head to tail.
        var loop = bounded.Loops[0];
        for (var i = 0; i < loop.Length; i++)
            Assert.True(Nurbs.Distance(IgesConvert.CurveEnd(loop[i]), IgesConvert.CurveStart(loop[(i + 1) % loop.Length])) < 1e-9);
        // The circle turned a quarter and lifted to z = 5.
        var c = round.Loops[0][0];
        Assert.Equal("circle", c.Kind);
        Assert.Equal(2, c.R);
        Assert.True(Nurbs.Distance(c.C!, new double[] { 0, 0, 5 }) < 1e-12);
        Assert.True(Nurbs.Distance(IgesConvert.CurveStart(c), new double[] { 0, 2, 5 }) < 1e-12);
        Assert.Equal("plane", instance.Surface.Kind);
        var xs = instance.Loops[0].Select(k => IgesConvert.CurveStart(k)[0]).OrderBy(x => x).ToArray();
        H.CloseTo(100, xs[0], 12);
        H.CloseTo(102, xs[3], 12);
    }

    [Fact]
    public void ReadsConicsAndParametricSplinesExactly()
    {
        var w = new IgesWrite.IgesWriter();
        var s2 = w.Add(128, A(1, 1, 1, 1, 0, 0, 1, 0, 0, -9, -9, 9, 9, -9, -9, 9, 9, 1, 1, 1, 1, -9, -9, 0, 9, -9, 0, -9, 9, 0, 9, 9, 0, -9, 9, -9, 9), status: "00010000");
        // 104: the ellipse x^2/16 + y^2/4 = 1, a full turn from (4, 0).
        var ell = w.Add(104, A(IgesParam.Real(1.0 / 16), 0, IgesParam.Real(1.0 / 4), 0, 0, -1, 0, 4, 0, 4, 0), form: 1, status: "00010000");
        w.Add(144, A(s2, 1, 0, w.Add(142, A(1, s2, 0, ell, 2), status: "00010000")));
        // 112: x = t, y = t^2 / 2 on [0, 2] in one cubic segment, and a line back.
        var splParams = new List<IgesParam> { 3, 3, 3, 1, 0, 2, 0, 1, 0, 0, 0, 0, IgesParam.Real(0.5), 0, 0, 0, 0, 0 };
        splParams.AddRange(Enumerable.Repeat(0.0, 12).Select(x => (IgesParam)x));
        var spl = w.Add(112, splParams.ToArray(), status: "00010000");
        var back = w.Add(110, A(2, 2, 0, 0, 0, 0), status: "00010000");
        w.Add(144, A(s2, 1, 0, w.Add(142, A(1, s2, 0, w.Add(102, A(2, spl, back), status: "00010000"), 2), status: "00010000")));
        var m = Convert(w);
        Assert.Equal(2, m.Faces.Count);
        var e = m.Faces[0].Loops[0][0];
        Assert.Equal("ellipse", e.Kind);
        Assert.Equal(4, e.R1);
        Assert.Equal(2, e.R2);
        var sp = m.Faces[1].Loops[0][0];
        Assert.Equal("nurbs", sp.Kind);
        if (sp.N is not null)
            foreach (var t in new[] { 0.0, 0.3, 1.1, 2 })
            {
                var p = Nurbs.CurvePoint(sp.N, t);
                H.CloseTo(t, p[0], 12);
                H.CloseTo((t * t) / 2, p[1], 12);
            }
    }

    [Fact]
    public void ReadsABicubicParametricSplineSurface114PatchByPatch()
    {
        var w = new IgesWrite.IgesWriter();
        // One patch on [0, 2] x [0, 1]: x = s, y = t, z = s t^2 (coefficient of s^1 t^2 is the 10th, index 9).
        double[] Co(int axis) => Enumerable.Range(0, 16).Select(i => axis == 0 && i == 1 ? 1.0 : axis == 1 && i == 4 ? 1.0 : axis == 2 && i == 9 ? 1.0 : 0.0).ToArray();
        var patch = Co(0).Concat(Co(1)).Concat(Co(2)).ToArray();
        var dummy = Enumerable.Repeat(0.0, 48).ToArray();
        var ps = new List<IgesParam> { 3, 1, 1, 1, 0, 2, 0, 1 };
        ps.AddRange(patch.Select(x => (IgesParam)x));
        ps.AddRange(dummy.Select(x => (IgesParam)x));
        ps.AddRange(dummy.Select(x => (IgesParam)x));
        ps.AddRange(dummy.Select(x => (IgesParam)x));
        w.Add(114, ps.ToArray());
        var m = Convert(w);
        Assert.Equal(1, m.Faces.Count);
        var s = m.Faces[0].Surface;
        Assert.Equal("nurbs", s.Kind);
        if (s.N is not null)
            foreach (var (u, v) in new[] { (0.0, 0.0), (0.5, 0.25), (2.0, 1.0), (1.3, 0.8) })
                Assert.True(Nurbs.Distance(Nurbs.SurfacePoint(s.N, u, v), new[] { u, v, u * v * v }) < 1e-12);
    }

    [Fact]
    public void LeavesOutBlankedEntitiesUnlessEveryFaceIsBlanked()
    {
        int Square(IgesWrite.IgesWriter w, string status) => SquareFace(w, srf => w.Add(142, A(1, srf, 0, w.Add(102, Join(4, Lines(w, Z0((0, 0), (10, 0), (10, 10), (0, 10)))), status: "00010000"), 2), status: "00010500"), status);
        var a = new IgesWrite.IgesWriter();
        Square(a, "00000000");
        Square(a, "01000000");
        Assert.Equal(1, Convert(a).Faces.Count);
        var b = new IgesWrite.IgesWriter();
        Square(b, "01000000");
        Assert.Equal(1, Convert(b).Faces.Count);
    }

    [Fact]
    public void SkipsAFaceWhoseBSplinesHaveWeightsThatAreNotPositiveKeepingTheOthers()
    {
        foreach (var bad in new[] { 0.0, -1.0 })
        {
            var w = new IgesWrite.IgesWriter();
            SquareFace(w, srf => w.Add(142, A(1, srf, 0, w.Add(102, Join(4, Lines(w, Z0((0, 0), (10, 0), (10, 10), (0, 10)))), status: "00010000"), 2), status: "00010000"));
            // A side that is a rational quadratic with a middle weight of `bad`.
            SquareFace(w, srf =>
            {
                var side = w.Add(126, A(2, 2, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, IgesParam.Real(bad), 1, 0, 0, 0, 5, -1, 0, 10, 0, 0, 0, 1, 0, 0, 0), status: "00010000");
                var rest = Lines(w, Z0((10, 0), (10, 10), (0, 10), (0, 0))).Take(3);
                return w.Add(142, A(1, srf, 0, w.Add(102, Join(4, new[] { side }.Concat(rest)), status: "00010000"), 2), status: "00010000");
            });
            // A surface with a weight of `bad`.
            var srfBad = w.Add(128, A(1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, IgesParam.Real(bad), 1, 1, 0, 0, 0, 10, 0, 0, 0, 10, 0, 10, 10, 0, 0, 1, 0, 1));
            var m = Convert(w);
            Assert.Equal(1, m.Faces.Count);
            Assert.Equal(2, m.Skipped);
            Assert.Equal(2, m.Problems.Count);
            Assert.Matches("curve has invalid weights", m.Problems[0]);
            Assert.Matches($"^128#{srfBad}: .*surface has invalid weights", m.Problems[1]);
        }
    }

    // ---------- IGES with the geometry kernel ----------

    private static IEnumerable<(string Name, Func<ModelBuilder> Make)> Parts()
    {
        foreach (var ex in Examples.EXAMPLES)
        {
            var doc = ex.Make;
            yield return (ex.Name, () => Built(doc().Features));
        }
        yield return ("a revolved spline profile", () => Built(new List<Feature> { H.Sketch("S1", Revolved()), H.Revolve("R1", "S1", 250) }));
        yield return ("an extruded spline profile", () => Built(new List<Feature> { H.Sketch("S1", Revolved().Take(8).ToList()), H.Extrude("E1", "S1", 7) }));
    }

    [Fact]
    public void ExportsEachPartAndReadsItBackWithTheSameVolumeAndFaces()
    {
        foreach (var (name, make) in Parts())
        {
            var b = make();
            var body = b.CurrentShapes().Body!;
            var data = b.ExportIges(name);
            var file = IgesParse.ParseIges(Text(data));
            Assert.Equal($"{name.Length}H{name}", file.Global[2]);
            var r = Iges.Import(Text(data), name);
            Assert.Equal(1, r.Solids);
            Assert.Equal(0, r.Sheets);
            Assert.Equal(0, r.Skipped);
            Assert.Equal(Occ.SubShapes(body, TopoKind.face).Count, r.Faces);
            var back = Imported(r.Step);
            H.CloseTo(1, Volume(back.Shape) / Volume(body), 7);
            // Planes, cylinders and the like come back as themselves.
            var want = Types(b.CurrentShapes().Faces);
            foreach (var t in new[] { "plane", "cylinder", "cone", "torus", "sphere" })
                if (want.Contains(t)) Assert.Contains(t, Types(back.Faces));
        }
    }

    [Fact]
    public void WritesEachBoundaryTwiceInModelSpaceAndOnTheSurfaceAndTheTwoAgree()
    {
        var b = Built(Examples.EXAMPLES[1].Make().Features);
        var file = IgesParse.ParseIges(Text(b.ExportIges("Flange")));
        var all = file.Entities.Values.ToList();
        var cos = all.Where(e => e.Type == 142).ToList();
        Assert.Equal(Occ.SubShapes(b.CurrentShapes().Body!, TopoKind.face).Count, all.Count(e => e.Type == 144));
        // Every boundary has a parameter-space curve, preferred equally (PREF 3).
        Assert.True(cos.All(e => double.Parse(e.Params[2], CultureInfo.InvariantCulture) > 0 && double.Parse(e.Params[4], CultureInfo.InvariantCulture) == 3));
        // Rebuilt from the parameter-space curves alone, the faces close into the same solid.
        var only2d = Text(b.ExportIges("Flange"));
        var rx = new Regex("^142,1,([0-9]+),([0-9]+),[0-9]+,3;", RegexOptions.Multiline);
        var m2 = IgesConvert.ConvertIges(IgesParse.ParseIges(rx.Replace(only2d, m => ("142,1," + m.Groups[1].Value + "," + m.Groups[2].Value + ",0,1;").PadRight(m.Value.Length))));
        Assert.Equal(0, m2.Skipped);
        var reference = IgesConvert.ConvertIges(file);
        // Same corner points either way.
        for (var i = 0; i < m2.Faces.Count; i++)
            for (var j = 0; j < m2.Faces[i].Loops.Count; j++)
            {
                var l = m2.Faces[i].Loops[j];
                var wantL = reference.Faces[i].Loops[j];
                for (var k = 0; k < l.Length; k++)
                {
                    if (k >= wantL.Length) continue;
                    Assert.True(Nurbs.Distance(IgesConvert.CurveStart(l[k]), IgesConvert.CurveStart(wantL[k])) < 1e-6);
                }
            }
    }

    [Fact]
    public void ReadsFilesFromAnotherIgesWriterTrimmedSurfacesInInchesBrepSolidsBSplineLoftsAndRevolvedSplines()
    {
        var plate = 6000 - Math.PI * 9 * 10 - 10 * (16 - 4 * Math.PI);
        var cases = new (string File, double Vol, string[] Want)[]
        {
            ("plate-faces-inch.igs", plate, new[] { "plane", "cylinder" }),
            ("plate-brep.igs", plate, new[] { "plane", "cylinder" }),
            ("loft-faces.igs", 4113.199133465324, new[] { "bspline", "plane" }),
            ("revolve-faces.igs", 17961.866781636614, new[] { "revolution", "plane" }),
        };
        foreach (var (fileName, vol, want) in cases)
        {
            var r = Iges.Import(Fixture(fileName), fileName);
            Assert.Equal(1, r.Solids);
            Assert.Equal(0, r.Sheets);
            Assert.Equal(0, r.Skipped);
            var back = Imported(r.Step);
            H.CloseTo(1, Volume(back.Shape) / vol, 7);
            foreach (var t in want) Assert.Contains(t, Types(back.Faces));
        }
    }

    private static AsmSceneItem Item(string part, (double X, double Y, double Z) p, string name, string color) => new()
    {
        Part = part,
        M = Compose.PlacementMatrix(new Placement { P = new Vec3(p.X, p.Y, p.Z), Q = Quat.Identity }),
        Name = name,
        Color = color,
    };

    [Fact]
    public void ExportsAnAssemblyWithEachComponentAsANamedColouredGroup()
    {
        var a = new AssemblyBuilder();
        a.Build(new List<AsmPartBuild>
        {
            new() { Key = "box", Features = new List<Feature> { H.Sketch("S1", H.Rect(0, 0, 20, 10)), H.Extrude("E1", "S1", 10) }, Blobs = new(), Quality = 0 },
            new() { Key = "pin", Features = new List<Feature> { H.Sketch("S1", H.Circle(0, 0, 3)), H.Extrude("E1", "S1", 30) }, Blobs = new(), Quality = 0 },
        });
        a.SetScene(new List<AsmSceneItem>
        {
            Item("box", (0, 0, 0), "bracket<1>", "#ff0000"), Item("box", (40, 0, 0), "bracket<2>", "#ff0000"), Item("pin", (0, 0, 20), "pin<1>", "#0080ff"),
        });
        var data = a.ExportIges("Assy");
        var file = IgesParse.ParseIges(Text(data));
        var all = file.Entities.Values.ToList();
        var groups = all.Where(e => e.Type == 402 && e.Form == 7).ToList();
        Assert.Equal(3, groups.Count);
        var names = all.Where(e => e.Type == 406 && e.Form == 15).Select(e => e.Params[1]).ToList();
        Assert.Equal(new[] { "10Hbracket<1>", "10Hbracket<2>", "6Hpin<1>" }, names);
        // Two colours, each a 314 the faces point to.
        var colors = all.Where(e => e.Type == 314).ToList();
        Assert.Equal(2, colors.Count);
        Assert.Equal(new double[] { 100, 0, 0 }, Nums(colors[0].Params));
        Assert.Equal(new double[] { 0, 50.2, 100 }, Nums(colors[1].Params));
        var faces = all.Where(e => e.Type == 144).ToList();
        Assert.Equal(new HashSet<int>(colors.Select(c => c.De)), new HashSet<int>(faces.Select(f => -f.Color)));
        // Grouped faces are logically dependent, so readers take them once (through their group).
        Assert.True(faces.All(f => f.Subordinate == 2));
        var r = Iges.Import(Text(data), "Assy");
        Assert.Equal(3, r.Solids);
        var read = Occ.ReadStep(r.Step);
        H.CloseTo(4000 + Math.PI * 9 * 30, Occ.SubShapes(read, TopoKind.solid).Sum(Volume), 4);
    }

    [Fact]
    public void ExportsSurfaceBodiesWhichReadBackAsSurfaces()
    {
        var sheet = new List<Feature>
        {
            H.Sketch("S2", new List<SkEntity>
            {
                new SkPoint { Id = "q0", X = -5, Y = 20 }, new SkPoint { Id = "q1", X = 25, Y = 20 }, new SkLine { Id = "ql", A = "q0", B = "q1" },
            }),
        };
        var sf = (SurfaceExtrudeFeature)Surfaces.NewSurfaceFeature(FeatureType.surfaceExtrude, "F1", "F1", 10);
        sf.Sketch = "S2";
        sf.Depth = 30;
        sheet.Add(sf);
        var features = new List<Feature> { H.Sketch("S1", H.Rect(0, 0, 20, 10)), H.Extrude("E1", "S1", 10) };
        features.AddRange(sheet);
        var b = Built(features);
        var r = Iges.Import(Text(b.ExportIges("Sheet")), "Sheet");
        Assert.Equal(1, r.Solids);
        Assert.Equal(1, r.Sheets);
        Assert.Equal(7, r.Faces);
    }

    [Fact]
    public void ReadsAClosedShellInsideAnotherAsAHollowNotASecondSolid()
    {
        var b = Built(new List<Feature> { H.Sketch("S1", H.Rect(0, 0, 20, 20)), H.Extrude("E1", "S1", 20) });
        var outer = b.CurrentShapes().Body!;
        // A hollow cube: the outer box with a smaller box cut from its middle.
        var inner = new BRepPrimAPI_MakeBox(new gp_Pnt(5, 5, 5), 10, 10, 10);
        var hollow = Occ.Cut(outer, inner.Shape());
        Assert.Equal(2, Occ.SubShapes(hollow, TopoKind.shell).Count);
        var r = Iges.Import(Text(Iges.Export(new List<IgesExportItem> { new() { Shape = hollow } }, "Hollow")), "Hollow");
        Assert.Equal(1, r.Solids);
        H.CloseTo(8000 - 1000, Volume(Occ.ReadStep(r.Step)), 6);
        // A cube floating in the hollow is a solid of its own again.
        var core = new BRepPrimAPI_MakeBox(new gp_Pnt(8, 8, 8), 4, 4, 4);
        var both = Iges.Import(Text(Iges.Export(new List<IgesExportItem> { new() { Shape = hollow }, new() { Shape = core.Shape() } }, "Nested")), "Nested");
        Assert.Equal(2, both.Solids);
        var solids = Occ.SubShapes(Occ.ReadStep(both.Step), TopoKind.solid).Select(Volume).OrderBy(v => v).ToArray();
        H.CloseTo(64, solids[0], 6);
        H.CloseTo(7000, solids[1], 6);
    }

    [Fact]
    public void ReadsASolidInTheNotchOfAnotherAsASolidOfItsOwn()
    {
        var u = Built(new List<Feature> { H.Sketch("S1", H.Polygon(new[] { (0.0, 0.0), (30.0, 0.0), (30.0, 30.0), (20.0, 30.0), (20.0, 10.0), (10.0, 10.0), (10.0, 30.0), (0.0, 30.0) })), H.Extrude("E1", "S1", 10) });
        var block = Built(new List<Feature> { H.Sketch("S1", H.Rect(12, 12, 18, 28)), H.Extrude("E1", "S1", 10) });
        var items = new List<IgesExportItem> { new() { Shape = u.CurrentShapes().Body! }, new() { Shape = block.CurrentShapes().Body! } };
        var r = Iges.Import(Text(Iges.Export(items, "Notch")), "Notch");
        Assert.Equal(2, r.Solids);
        var solids = Occ.SubShapes(Occ.ReadStep(r.Step), TopoKind.solid).Select(Volume).OrderBy(v => v).ToArray();
        H.CloseTo(6 * 16 * 10, solids[0], 6);
        H.CloseTo((900 - 200) * 10, solids[1], 6);
    }

    [Fact]
    public void KeepsTheTrimmedPartOfABSplineSurfaceReadAsATorusWhicheverWayItsNormalPoints()
    {
        // A band round the inside of a torus (R 40, r 30), half a turn: the trimmed
        // part of a closed surface, whose other side is a valid face too.
        double R = 40, r = 30, t0 = Math.PI - 0.4, t1 = Math.PI + 0.4;
        var band = Nurbs.RevolveCurve(Nurbs.ArcCurve(new double[] { R, 0, 0 }, new double[] { r, 0, 0 }, new double[] { 0, 0, r }, t0, t1), new double[] { 0, 0, 0 }, new double[] { 0, 0, 1 }, 0, Math.PI);
        var want = Math.PI * r * (R * (t1 - t0) + r * (Math.Sin(t1) - Math.Sin(t0)));
        // Transposed, the same band has its normal the other way.
        foreach (var s in new[] { band, Nurbs.TransposeSurface(band) })
        {
            var (u0, u1, v0, v1) = Nurbs.SurfaceDomain(s);
            // The boundary runs counterclockwise in (u, v), as IGES has it.
            var model = new List<EdgeCurve>
            {
                new() { Curve = Nurbs.IsoCurve(s, "u", v0) },
                new() { Curve = Nurbs.IsoCurve(s, "v", u1) },
                new() { Curve = Nurbs.ReverseCurve(Nurbs.IsoCurve(s, "u", v1)) },
                new() { Curve = Nurbs.ReverseCurve(Nurbs.IsoCurve(s, "v", u0)) },
            };
            var file = IgesWrite.WriteIges(new List<IgesBody>
            {
                new() { Faces = new() { new() { Surface = s, Loops = new() { new() { Model = model, Param = null } } } } },
            }, new IgesWriteOptions { Name = "Band", FileName = "band.igs", Resolution = 1e-6 });
            Assert.Equal("torus", IgesConvert.ConvertIges(IgesParse.ParseIges(file)).Faces[0].Surface.Kind);
            var read = Occ.ReadStep(Iges.Import(file, "Band").Step);
            var p = new GProp_GProps();
            BRepGProp.SurfaceProperties(read, p, 1e-9, false);
            H.CloseTo(1, p.Mass() / want, 6);
        }
    }

    [Fact]
    public void ReadsAPartAFractionOfAMillimetreAcrossWithAllItsFacesWhateverResolutionItsFileGives()
    {
        // The example bracket at a thousandth of its size (60 micrometres long).
        var b = Built(Examples.EXAMPLES[0].Make().Features);
        var trsf = new gp_Trsf();
        trsf.SetScale(new gp_Pnt(0, 0, 0), 0.001);
        var small = new BRepBuilderAPI_Transform(b.CurrentShapes().Body!, trsf, true, false).Shape();
        // A resolution of half a micrometre: about the size of its smaller edges.
        var file = Text(Iges.Export(new List<IgesExportItem> { new() { Shape = small } }, "Small")).Replace(",0.000001,", ",0.000500,");
        Assert.Equal(5e-4, IgesParse.ParseIges(file).Resolution);
        var r = Iges.Import(file, "Small");
        Assert.Equal(1, r.Solids);
        Assert.Equal(0, r.Sheets);
        Assert.Equal(Occ.SubShapes(small, TopoKind.face).Count, r.Faces);
        H.CloseTo(1, Volume(Occ.ReadStep(r.Step)) / Volume(small), 6);
    }

    [Fact]
    public void LeavesOutFacesWithNoAreaRatherThanReadingThemAsSurfacesOrSolidsOfTheirOwn()
    {
        // Shelling a smooth loft outwards leaves four sliver faces of no area where the rounds meet the top.
        var b = Built(new List<Feature>
        {
            H.Sketch("A", H.Rect(-10, -10, 10, 10)),
            new PlaneFeature { Id = "P1", Name = "P1", Ref = PlaneRef.OfBase(BasePlane.front), Offset = 20, Flip = false },
            H.Sketch("B", H.Circle(0, 0, 5), PlaneRef.OfFeature("P1")),
            new LoftFeature { Id = "L", Name = "L", Profiles = new() { "A", "B" }, Cut = false, Ruled = false },
            new ShellFeature { Id = "SH", Name = "SH", Faces = new(), Thickness = 1, Outward = true },
        });
        var body = b.CurrentShapes().Body!;
        var r = Iges.Import(Text(b.ExportIges("Shelled")), "Shelled");
        Assert.Equal(1, r.Solids);
        Assert.Equal(0, r.Sheets);
        Assert.Equal(Occ.SubShapes(body, TopoKind.face).Count - 4, r.Faces);
        H.CloseTo(1, Volume(Occ.ReadStep(r.Step)) / Volume(body), 4);
    }

    [Fact]
    public void SaysWhatIsWrongWithAFileItCannotImport()
    {
        var ex = Assert.Throws<FeatureError>(() => Iges.Import("not an IGES file", "x"));
        Assert.Matches("not an IGES file", ex.Message);
        var w = new IgesWrite.IgesWriter();
        w.Add(110, A(0, 0, 0, 1, 1, 1));
        var ex2 = Assert.Throws<FeatureError>(() => Iges.Import(w.ToString(new IgesWriteOptions { Name = "x", FileName = "x.igs", Resolution = 1e-6 }), "x"));
        Assert.Matches("only curves or points", ex2.Message);
        var empty = new ModelBuilder();
        var ex3 = Assert.Throws<FeatureError>(() => empty.ExportIges("x"));
        Assert.Matches("no geometry", ex3.Message);
    }

    [Fact]
    public void WritesTheSameFileTwiceForTheSamePartAndDate()
    {
        var b = Built(new List<Feature> { H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 5) });
        var date = new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
        var body = b.CurrentShapes().Body!;
        Assert.Equal(
            Text(Iges.Export(new List<IgesExportItem> { new() { Shape = body } }, "A", new IgesExportOptions { Date = date })),
            Text(Iges.Export(new List<IgesExportItem> { new() { Shape = body } }, "A", new IgesExportOptions { Date = date })));
        // writeIges directly: a face without loops is left out rather than written unbounded.
        Assert.Contains("T0000001", IgesWrite.WriteIges(new List<IgesBody> { new() { Faces = new() } }, new IgesWriteOptions { Name = "e", FileName = "e.igs", Resolution = 1e-6, Date = date }));
    }
}
