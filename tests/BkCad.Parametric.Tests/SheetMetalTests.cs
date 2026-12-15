// Ported from reference/everything/src/parametric/tests/sheetmetal.test.ts (AGPL-3.0-only).
// Sheet metal features on the real OpenCascade kernel: volumes, bounding
// boxes and the flat pattern against the bend allowance formula.

using System.Globalization;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class SheetMetalTests
{
    private const double T = 2, R = 1, K = 0.5;
    private static readonly double BA90 = Math.PI / 2 * (R + K * T);

    /// <summary>Open polyline sketch entities.</summary>
    private static List<SkEntity> Chain((double X, double Y)[] pts, string prefix = "c")
    {
        var ents = new List<SkEntity>();
        for (var i = 0; i < pts.Length; i++) ents.Add(new SkPoint { Id = $"{prefix}p{i}", X = pts[i].X, Y = pts[i].Y });
        for (var i = 0; i + 1 < pts.Length; i++) ents.Add(new SkLine { Id = $"{prefix}l{i}", A = $"{prefix}p{i}", B = $"{prefix}p{i + 1}" });
        return ents;
    }

    private static BaseFlangeFeature Base(string id, string sk, Action<BaseFlangeFeature>? extra = null)
    {
        var f = Model.SheetMetal.NewBaseFlange(id, id, sk, T, 40);
        f.Sm.Radius = R;
        f.Sm.KFactor = K;
        extra?.Invoke(f);
        return f;
    }

    private static EdgeRef EdgeRefOf(EdgeInfo e) => new() { Name = e.Name, Sig = new EdgeSig { Type = e.Type, M = e.Mid, Len = e.Length } };

    private static EdgeFlangeFeature Flange(string id, List<EdgeRef> edges, Action<EdgeFlangeFeature>? extra = null)
    {
        var f = Model.SheetMetal.NewEdgeFlange(id, id, 20);
        f.Edges = edges;
        extra?.Invoke(f);
        return f;
    }

    private static PlaneRef FacePlane(FaceInfo f) => PlaneRef.OfFace(new FaceRef
    {
        Name = f.Name,
        Sig = new FaceSig { Type = "plane", C = f.Center, N = f.Normal, Area = f.Area },
    });

    private static BuildRequest Req(params Feature[] features)
    {
        var list = features.ToList();
        return new BuildRequest { Features = list, UpTo = list.Count, Blobs = new(), Quality = 0 };
    }

    private static double Volume(ModelBuilder b) => b.MassProperties()!.Volume;

    private static void Ok(BuildResult res)
    {
        var got = res.Status.Select(s => s.Error ?? s.Warning ?? "ok").ToList();
        Assert.Equal(got.Select(_ => "ok").ToList(), got);
    }

    private static Vec3 Size(BuildResult res) => new(res.Bbox!.Max.X - res.Bbox.Min.X, res.Bbox.Max.Y - res.Bbox.Min.Y, res.Bbox.Max.Z - res.Bbox.Min.Z);

    private static void IsVec(Vec3 v, double x, double y, double z, int digits = 6)
    {
        H.CloseTo(x, v.X, digits);
        H.CloseTo(y, v.Y, digits);
        H.CloseTo(z, v.Z, digits);
    }

    private static void SizeIs(BuildResult res, double x, double y, double z)
    {
        var s = Size(res);
        H.CloseTo(x, s.X, 6);
        H.CloseTo(y, s.Y, 6);
        H.CloseTo(z, s.Z, 6);
    }

    /// <summary>Straight edges of a face parallel to a direction, longest first.</summary>
    private static List<EdgeInfo> EdgesOn(BuildResult res, FaceInfo face, Vec3 dir)
    {
        var fi = res.Faces.IndexOf(face);
        return res.Edges
            .Where(e => e.Faces.Contains(fi) && e.Type == "line" && e.Dir is { } d && Math.Abs(d.X * dir.X + d.Y * dir.Y + d.Z * dir.Z) > 0.999)
            .OrderByDescending(e => e.Length)
            .ToList();
    }

    // ---- base flange ----

    [Fact]
    public void BaseFlange_MakesFlatPlateFromClosedProfile()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", H.Rect(0, 0, 100, 60).Concat(H.Circle(50, 30, 10)).ToList()),
            Base("B1", "S1")));
        Ok(res);
        H.CloseTo((6000 - Math.PI * 100) * T, Volume(b), 3);
        SizeIs(res, 100, 60, T);
        var names = res.Faces.Select(f => f.Name).ToList();
        Assert.Contains("B1:cap0", names);
        Assert.Contains("B1:cap1", names);
        var flat = b.FlatPattern().Pattern!;
        var fs = FlatPatterns.FlatSize(flat);
        H.CloseTo(100, fs.X, 6);
        H.CloseTo(60, fs.Y, 6);
        Assert.Empty(flat.Bends);
        Assert.Single(flat.Loops.Where(l => !l.Outer));
        Assert.Empty(flat.Notes);
    }

    [Fact]
    public void BaseFlange_ThickensLProfileWithBendAtCorner()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0) })),
            Base("B1", "S1")));
        Ok(res);
        // Material to the left of the chain: inside the corner, so the sketch is the outside.
        IsVec(res.Bbox!.Min, 0, 0, 0);
        IsVec(res.Bbox!.Max, 50, 30, 40);
        var straight = (50 - (R + T)) + (30 - (R + T));
        var bendVolume = Math.PI / 4 * ((R + T) * (R + T) - R * R);
        H.CloseTo((straight * T + bendVolume) * 40, Volume(b), 3);
        var names = res.Faces.Select(f => f.Name).ToList();
        foreach (var n in new[] { "B1:cap0", "B1:cap1", "B1:end0", "B1:end1", "B1:bend:cl0:in", "B1:bend:cl0:out", "B1:cl0:a", "B1:cl1:b" })
            Assert.Contains(n, names);
        var flat = b.FlatPattern().Pattern!;
        // Flat length: A + B - 2 * setback + bend allowance.
        H.CloseTo(50 + 30 - 2 * (R + T) + BA90, FlatPatterns.FlatSize(flat).X, 6);
        H.CloseTo(40, FlatPatterns.FlatSize(flat).Y, 6);
        Assert.Single(flat.Bends);
        var fb = flat.Bends[0];
        Assert.True(fb.Up);
        H.CloseTo(90, fb.Angle, 9);
        Assert.Equal(R, fb.Radius);
        H.CloseTo(BA90, fb.Allowance, 9);
        Assert.Empty(flat.Notes);
    }

    [Fact]
    public void BaseFlange_BendsOtherWayWithFlipAndCentresOnMidPlane()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0) })),
            Base("B1", "S1", f => f.Flip = true)));
        Ok(res);
        // Material outside the corner: the sketch is the inside.
        H.CloseTo(0, res.Bbox!.Min.X, 6);
        H.CloseTo(-T, res.Bbox!.Min.Y, 6);
        H.CloseTo(50 + T, res.Bbox!.Max.X, 6);
        H.CloseTo(30, res.Bbox!.Max.Y, 6);
        H.CloseTo(50 + 30 - 2 * R + BA90, FlatPatterns.FlatSize(b.FlatPattern().Pattern!).X, 6);
        res = b.Build(Req(
            H.Sketch("S1", Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0) })),
            Base("B1", "S1", f => f.Mid = true)));
        Ok(res);
        H.CloseTo(50 + T / 2, res.Bbox!.Max.X, 6);
        H.CloseTo(50 + 30 - 2 * (R + T / 2) + BA90, FlatPatterns.FlatSize(b.FlatPattern().Pattern!).X, 6);
    }

    [Fact]
    public void BaseFlange_MakesUChannelAndUsesArcAsBend()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", Chain(new[] { (0.0, 30.0), (0.0, 0.0), (40.0, 0.0), (40.0, 30.0) })),
            Base("B1", "S1", f => f.Flip = true)));
        Ok(res);
        Assert.Equal(2, b.FlatPattern().Pattern!.Bends.Count);
        // Line, tangent arc of radius 5 (the sketch is on the outside: inner radius 5 - T), line.
        var ents = new List<SkEntity>
        {
            new SkPoint { Id = "a", X = 0, Y = 0 }, new SkPoint { Id = "b", X = 30, Y = 0 }, new SkPoint { Id = "c", X = 35, Y = 5 }, new SkPoint { Id = "d", X = 35, Y = 30 },
            new SkPoint { Id = "o", X = 30, Y = 5 },
            new SkLine { Id = "l1", A = "a", B = "b" }, new SkArc { Id = "arc", C = "o", A = "b", B = "c" }, new SkLine { Id = "l2", A = "c", B = "d" },
        };
        res = b.Build(Req(H.Sketch("S1", ents), Base("B1", "S1")));
        Ok(res);
        var flat = b.FlatPattern().Pattern!;
        H.CloseTo(5 - T, flat.Bends[0].Radius, 9);
        H.CloseTo(30 + 25 + Math.PI / 2 * (5 - T + K * T), FlatPatterns.FlatSize(flat).X, 6);
    }

    [Fact]
    public void BaseFlange_ReportsProfilesItCannotUse()
    {
        var b = new ModelBuilder();
        var branch = Chain(new[] { (0.0, 0.0), (10.0, 0.0) }, "a")
            .Concat(Chain(new[] { (10.0, 0.0), (10.0, 10.0) }, "b"))
            .Concat(Chain(new[] { (10.0, 0.0), (20.0, 0.0) }, "d")).ToList();
        var res = b.Build(Req(H.Sketch("S1", branch), Base("B1", "S1")));
        Assert.Matches("single chain", res.Status[1].Error ?? "");
        res = b.Build(Req(H.Sketch("S1", Chain(new[] { (0.0, 0.0), (2.0, 0.0), (2.0, 30.0) })), Base("B1", "S1")));
        Assert.Matches("too short", res.Status[1].Error ?? "");
        // A chain that crosses itself, and one whose last leg runs into the first one's thickness.
        res = b.Build(Req(H.Sketch("S1", Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0), (20.0, 30.0), (20.0, -20.0) })), Base("B1", "S1")));
        Assert.Matches("crosses itself", res.Status[1].Error ?? "");
        res = b.Build(Req(H.Sketch("S1", Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0), (10.0, 30.0), (10.0, 1.0) })), Base("B1", "S1")));
        Assert.Matches("crosses itself", res.Status[1].Error ?? "");
        res = b.Build(Req(H.Sketch("S1", Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0), (10.0, 30.0), (10.0, 10.0) })), Base("B1", "S1")));
        Ok(res);
        res = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), Base("B1", "S1", f => f.Sm.Thickness = 0)));
        Assert.Matches("Thickness", res.Status[1].Error ?? "");
    }

    // ---- edge flange ----

    /// <summary>A 100 x 60 plate on the front plane, its top face at z = T.</summary>
    private static List<Feature> Plate() => new() { H.Sketch("S1", H.Rect(0, 0, 100, 60, "pl")), Base("B1", "S1") };

    private static EdgeInfo PlateEdge(ModelBuilder b, double y = 60)
    {
        var res = b.Build(Req(Plate().ToArray()));
        var top = res.Faces.First(f => f.Name == "B1:cap1");
        return EdgesOn(res, top, new Vec3(1, 0, 0)).First(e => Math.Abs(e.Mid.Y - y) < 1e-6);
    }

    [Fact]
    public void EdgeFlange_Adds90DegreeFlangeInsidePlate()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        var res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }) }).ToArray()));
        Ok(res);
        // The outer face of the flange is flush with the plate's old edge; the flange is 20 high from the outer sharp.
        IsVec(res.Bbox!.Max, 100, 60, 20);
        IsVec(res.Bbox!.Min, 0, 0, 0);
        var flatPlate = 60 - (R + T);
        var flatFlange = 20 - (R + T);
        var bendVolume = Math.PI / 4 * ((R + T) * (R + T) - R * R) * 100;
        H.CloseTo((flatPlate + flatFlange) * T * 100 + bendVolume, Volume(b), 3);
        var flat = b.FlatPattern().Pattern!;
        var fs = FlatPatterns.FlatSize(flat);
        H.CloseTo(100, fs.X, 6);
        H.CloseTo(flatPlate + BA90 + flatFlange, fs.Y, 6);
        Assert.True(flat.Bends[0].Up);
        H.CloseTo(90, flat.Bends[0].Angle);
        var names = res.Faces.Select(f => f.Name).ToList();
        foreach (var n in new[] { "F1:e0:bend:in", "F1:e0:bend:out", "F1:e0:flange:in", "F1:e0:flange:out", "F1:e0:end" })
            Assert.Contains(n, names);
    }

    [Fact]
    public void EdgeFlange_MeasuresLengthAndPlacesBendAsAsked()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        // Bend outside, length from the bend's end: plate untouched, flange straight 20 past the bend.
        var res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => { f.Position = "bendOutside"; f.LengthRef = "tangent"; }) }).ToArray()));
        Ok(res);
        H.CloseTo(60 + R + T, res.Bbox!.Max.Y, 6);
        H.CloseTo(T + R + 20, res.Bbox!.Max.Z, 6);
        H.CloseTo(60 + BA90 + 20, FlatPatterns.FlatSize(b.FlatPattern().Pattern!).Y, 6);
        // Material outside, inner virtual sharp: the inner face is flush with the edge.
        res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => { f.Position = "materialOutside"; f.LengthRef = "inner"; }) }).ToArray()));
        Ok(res);
        H.CloseTo(60 + T, res.Bbox!.Max.Y, 6);
        H.CloseTo(20 + T, res.Bbox!.Max.Z, 6);
        // Flipped: the flange goes down.
        res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => f.Flip = true) }).ToArray()));
        Ok(res);
        H.CloseTo(T - 20, res.Bbox!.Min.Z, 6);
        Assert.False(b.FlatPattern().Pattern!.Bends[0].Up);
    }

    [Fact]
    public void EdgeFlange_BendsAtOtherAnglesWithKFactorAllowance()
    {
        foreach (var angle in new[] { 45.0, 120.0 })
        {
            var b = new ModelBuilder();
            var e = PlateEdge(b);
            var res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => { f.Angle = angle; f.Position = "bendOutside"; f.LengthRef = "tangent"; }) }).ToArray()));
            Ok(res);
            var a = angle * Math.PI / 180;
            // Top of the flange's end: on its inner face below 90 degrees, its outer face past it.
            var top = T + R + 20 * Math.Sin(a) - (angle <= 90 ? R : R + T) * Math.Cos(a);
            H.CloseTo(top, res.Bbox!.Max.Z, 6);
            var ba = a * (R + K * T);
            H.CloseTo(60 + ba + 20, FlatPatterns.FlatSize(b.FlatPattern().Pattern!).Y, 6);
            var bendVolume = a / 2 * ((R + T) * (R + T) - R * R) * 100;
            H.CloseTo((60 + 20) * T * 100 + bendVolume, Volume(b), 3);
        }
    }

    [Fact]
    public void EdgeFlange_AddsReliefsWhereFlangeStopsShortOfEdge()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        var res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => { f.Offset1 = 10; f.Offset2 = 20; }) }).ToArray()));
        Ok(res);
        var rw = 0.5 * T;
        var trim = R + T;
        var flatPlate = 60 * 100 - trim * 70 - 2 * rw * (trim + rw);
        var bendVolume = Math.PI / 4 * ((R + T) * (R + T) - R * R) * 70;
        H.CloseTo(flatPlate * T + (20 - trim) * T * 70 + bendVolume, Volume(b), 3);
        var flat = b.FlatPattern().Pattern!;
        Assert.Empty(flat.Notes);
        H.CloseTo(70, Math.Abs(flat.Bends[0].B.X - flat.Bends[0].A.X), 6);
    }

    [Fact]
    public void EdgeFlange_FlangesTwoEdgesInOneFeatureAndRejectsNonSheetEdges()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(Plate().ToArray()));
        var top = res.Faces.First(f => f.Name == "B1:cap1");
        var es = EdgesOn(res, top, new Vec3(1, 0, 0));
        var e1 = es[0];
        var e2 = es[1];
        res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e1), EdgeRefOf(e2) }) }).ToArray()));
        Ok(res);
        SizeIs(res, 100, 60, 20);
        Assert.Equal(2, b.FlatPattern().Pattern!.Bends.Count);
        // An edge across the thickness.
        res = b.Build(Req(Plate().ToArray()));
        var shortEdge = res.Edges.First(x => x.Type == "line" && Math.Abs(x.Length - T) < 1e-6);
        res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(shortEdge) }) }).ToArray()));
        Assert.Matches("across its thickness", res.Status[2].Error ?? "");
        // A reference from a hand-edited file without its signature: found by name, else a clear error.
        var name = EdgeRefOf(e1).Name;
        Ok(b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { new EdgeRef { Name = name } }) }).ToArray())));
        res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { new EdgeRef { Name = "B1:gone" } }) }).ToArray()));
        Assert.Matches("no longer exists", res.Status[2].Error ?? "");
        // Without a sheet metal part.
        res = b.Build(Req(new Feature[] { H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 5), Flange("F1", new() { EdgeRefOf(shortEdge) }) }));
        Assert.Matches("Base Flange", res.Status[2].Error ?? "");
    }

    [Fact]
    public void EdgeFlange_SaysWhenHoleIsWhereBendGoes()
    {
        var b = new ModelBuilder();
        var holed = new List<Feature>
        {
            H.Sketch("S1", H.Rect(0, 0, 100, 60, "pl").Concat(H.Circle(50, 58, 1.5)).ToList()),
            Base("B1", "S1"),
        };
        var res = b.Build(Req(holed.ToArray()));
        var top = res.Faces.First(f => f.Name == "B1:cap1");
        var e = EdgesOn(res, top, new Vec3(1, 0, 0)).First(x => Math.Abs(x.Mid.Y - 60) < 1e-6);
        res = b.Build(Req(holed.Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }) }).ToArray()));
        Assert.Matches("hole or cut where its bend goes", res.Status[2].Error ?? "");
        Ok(b.Build(Req(holed.Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => f.Position = "bendOutside") }).ToArray())));
    }

    [Fact]
    public void EdgeFlange_SaysWhenFlangeWouldRunIntoPart()
    {
        var b = new ModelBuilder();
        var L = new List<Feature> { H.Sketch("S1", Chain(new[] { (0.0, 0.0), (60.0, 0.0), (60.0, 40.0) })), Base("B1", "S1") };
        var res = b.Build(Req(L.ToArray()));
        // The top edge of the upright leg, on its inner face: a 135 degree flange back over the base reaches through it.
        var e = res.Edges.First(x => x.Type == "line" && Math.Abs(x.Mid.Y - 40) < 1e-6 && Math.Abs(x.Mid.X - (60 - T)) < 1e-6 && Math.Abs(x.Dir!.Value.Z) > 0.99);
        res = b.Build(Req(L.Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => { f.Angle = 135; f.Length = 80; }) }).ToArray()));
        Assert.Matches("runs into the part", res.Status[2].Error ?? "");
        res = b.Build(Req(L.Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => { f.Angle = 135; f.Length = 30; }) }).ToArray()));
        Ok(res);
        res = b.Build(Req(L.Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }, f => { f.Angle = 135; f.Length = 80; f.Flip = true; }) }).ToArray()));
        Ok(res);
    }

    [Fact]
    public void EdgeFlange_KeepsFilletsAndHolesThroughThicknessChanges()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        var f1 = Flange("F1", new() { EdgeRefOf(e) });
        var res = b.Build(Req(Plate().Concat(new Feature[] { f1 }).ToArray()));
        var outFace = res.Faces.First(f => f.Name == "F1:e0:flange:out");
        var corner = res.Edges.First(x => x.Name.Contains("F1:e0:end") && Math.Abs(x.Length - T) < 1e-6);
        var fillet = new FilletFeature { Id = "FL", Name = "FL", Edges = new() { EdgeRefOf(corner) }, Faces = new(), Radius = 3 };
        var hole = H.Sketch("S2", H.Circle(50, -10, 3), FacePlane(outFace));
        var cutHole = H.Extrude("C1", "S2", 1, x => { x.Cut = true; x.End = "throughAll"; });
        res = b.Build(Req(Plate().Concat(new Feature[] { f1, fillet, hole, cutHole }).ToArray()));
        Ok(res);
        var v1 = Volume(b);
        var thicker = Plate();
        ((BaseFlangeFeature)thicker[1]).Sm.Thickness = 3;
        res = b.Build(Req(thicker.Concat(new Feature[] { f1, fillet, hole, cutHole }).ToArray()));
        Ok(res);
        Assert.True(Volume(b) > v1);
        // The hole through the flange shows in the flat pattern.
        var flat = b.FlatPattern().Pattern!;
        Assert.Single(flat.Loops.Where(l => !l.Outer));
    }

    // ---- sketched bend and hem ----

    private static SketchFeature LineSketch(string id, string prefix, double x1, PlaneRef plane) => H.Sketch(id, new List<SkEntity>
    {
        new SkPoint { Id = "p", X = 0, Y = 40 }, new SkPoint { Id = "q", X = x1, Y = 40 }, new SkLine { Id = "l", A = "p", B = "q" },
    }, plane);

    [Fact]
    public void SketchedBend_BendsPlateAlongSketchedLineKeepingFlatSize()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(Plate().ToArray()));
        var top = res.Faces.First(f => f.Name == "B1:cap1");
        var linePlane = FacePlane(top);
        var line = LineSketch("S2", "l", 100, linePlane);
        var bend = Model.SheetMetal.NewSketchedBend("SB", "SB", "S2");
        res = b.Build(Req(Plate().Concat(new Feature[] { line, bend }).ToArray()));
        Ok(res);
        H.CloseTo(6000 * T, Volume(b), 3);
        var flat = b.FlatPattern().Pattern!;
        var fs = FlatPatterns.FlatSize(flat);
        H.CloseTo(100, fs.X, 6);
        H.CloseTo(60, fs.Y, 6);
        Assert.Single(flat.Bends);
        H.CloseTo(40, flat.Bends[0].A.Y, 6);
        // The side left of the line (drawn either way) stays on the plane, the other stands up 90 degrees.
        H.CloseTo(60, res.Bbox!.Max.Y, 6);
        Assert.True(res.Bbox!.Min.Y > 30);
        H.CloseTo(T + R + (40 - BA90 / 2), res.Bbox!.Max.Z, 6);
        var names = res.Faces.Select(f => f.Name).ToList();
        Assert.Contains("SB:bend:in", names);
        Assert.Contains("SB:bend:out", names);
        // A line drawn well past the face (its middle off the sheet) bends the same.
        var longLine = LineSketch("S2", "l", 300, linePlane);
        Ok(b.Build(Req(Plate().Concat(new Feature[] { longLine, bend }).ToArray())));
        fs = FlatPatterns.FlatSize(b.FlatPattern().Pattern!);
        H.CloseTo(100, fs.X, 6);
        H.CloseTo(60, fs.Y, 6);
        // The other side fixed.
        var flipped = Model.SheetMetal.NewSketchedBend("SB", "SB", "S2");
        flipped.FlipFixed = true;
        res = b.Build(Req(Plate().Concat(new Feature[] { line, flipped }).ToArray()));
        Ok(res);
        H.CloseTo(0, res.Bbox!.Min.Y, 6);
        Assert.True(res.Bbox!.Max.Y < 50);
        H.CloseTo(T + R + (20 - BA90 / 2), res.Bbox!.Max.Z, 6);
    }

    [Fact]
    public void Hem_FoldsClosedAndOpenHemBackOverSheet()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        var hem = Model.SheetMetal.NewHem("H1", "H1", 10, 1);
        hem.Edges = new() { EdgeRefOf(e) };
        var res = b.Build(Req(Plate().Concat(new Feature[] { hem }).ToArray()));
        Ok(res);
        H.CloseTo(60, res.Bbox!.Max.Y, 6);
        H.CloseTo(2 * T + 0.02 * T, res.Bbox!.Max.Z, 6);
        var openHem = Model.SheetMetal.NewHem("H1", "H1", 10, 1);
        openHem.Edges = new() { EdgeRefOf(e) };
        openHem.Kind = "open";
        res = b.Build(Req(Plate().Concat(new Feature[] { openHem }).ToArray()));
        Ok(res);
        H.CloseTo(2 * T + 1, res.Bbox!.Max.Z, 6);
        var r = 0.5;
        var flat = b.FlatPattern().Pattern!;
        H.CloseTo(60 - (r + T) + Math.PI * (r + K * T) + (10 - (r + T)), FlatPatterns.FlatSize(flat).Y, 6);
    }

    [Fact]
    public void Hem_FlattensInPartUsingBendDeduction()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        var sheet = Plate();
        var bf = (BaseFlangeFeature)sheet[1];
        bf.Sm.Allowance = "bendDeduction";
        bf.Sm.AllowanceValue = 3;
        var openHem = Model.SheetMetal.NewHem("H1", "H1", 10, 1);
        openHem.Edges = new() { EdgeRefOf(e) };
        openHem.Kind = "open";
        var res = b.Build(Req(sheet.Concat(new Feature[] { openHem }).ToArray()));
        Ok(res);
        // The deduction's 90 degree allowance (2 * (R + T) - 3) gives the K-factor for the hem's radius.
        var r = 0.5;
        var k = ((2 * (R + T) - 3) / (Math.PI / 2) - R) / T;
        H.CloseTo(60 - (r + T) + Math.PI * (r + k * T) + (10 - (r + T)), FlatPatterns.FlatSize(b.FlatPattern().Pattern!).Y, 6);
        // A 179.5 degree flange (bend outside, 20 past the bend): BA = 179.5/90 * (2 * (R + T) - 3).
        var f = Flange("F1", new() { EdgeRefOf(e) }, x => { x.Angle = 179.5; x.Position = "bendOutside"; x.LengthRef = "tangent"; });
        Ok(b.Build(Req(sheet.Concat(new Feature[] { f }).ToArray())));
        H.CloseTo(60 + 179.5 / 90 * 3 + 20, FlatPatterns.FlatSize(b.FlatPattern().Pattern!).Y, 6);
        // 90 degrees as before: BA = 2 * (R + T) - BD.
        var f90 = Flange("F1", new() { EdgeRefOf(e) }, x => { x.Angle = 90; x.Position = "bendOutside"; x.LengthRef = "tangent"; });
        Ok(b.Build(Req(sheet.Concat(new Feature[] { f90 }).ToArray())));
        H.CloseTo(60 + 3 + 20, FlatPatterns.FlatSize(b.FlatPattern().Pattern!).Y, 6);
    }

    // ---- combinations ----

    [Fact]
    public void Combination_AddsTabOnSheetAndFlattensWithPlate()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(Plate().ToArray()));
        var top = res.Faces.First(f => f.Name == "B1:cap1");
        // A 20 x 10 tab sticking out of the plate's top edge (sketch y is world y on this face).
        var tab = H.Sketch("S2", H.Rect(40, 55, 60, 70, "tb"), FacePlane(top));
        var r2 = b.Build(Req(Plate().Concat(new Feature[] { tab, Base("T1", "S2") }).ToArray()));
        Ok(r2);
        H.CloseTo((6000 + 20 * 10) * T, Volume(b), 3);
        SizeIs(r2, 100, 70, T);
        var fs = FlatPatterns.FlatSize(b.FlatPattern().Pattern!);
        H.CloseTo(100, fs.X, 6);
        H.CloseTo(70, fs.Y, 6);
        // The tab's edge takes a flange.
        var tabEdge = r2.Edges.First(e => e.Type == "line" && Math.Abs(e.Mid.Y - 70) < 1e-6 && Math.Abs(e.Mid.Z - T) < 1e-6);
        var r3 = b.Build(Req(Plate().Concat(new Feature[] { tab, Base("T1", "S2"), Flange("F1", new() { EdgeRefOf(tabEdge) }) }).ToArray()));
        Ok(r3);
        Assert.Single(b.FlatPattern().Pattern!.Bends);
        // Off the sheet, or open: errors.
        var far = H.Sketch("S2", H.Rect(200, 200, 210, 210, "tf"), FacePlane(top));
        Assert.Matches("touch", b.Build(Req(Plate().Concat(new Feature[] { far, Base("T1", "S2") }).ToArray())).Status[3].Error ?? "");
        var open = H.Sketch("S2", Chain(new[] { (10.0, 10.0), (20.0, 10.0) }, "to"), FacePlane(top));
        Assert.Matches("tab", b.Build(Req(Plate().Concat(new Feature[] { open, Base("T1", "S2") }).ToArray())).Status[3].Error ?? "");
    }

    [Fact]
    public void Combination_FlangesEndOfFlangeAndCarriesFlangesWithSketchedBend()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        var f1 = Flange("F1", new() { EdgeRefOf(e) }, x => { x.Position = "bendOutside"; x.LengthRef = "tangent"; });
        var res = b.Build(Req(Plate().Concat(new Feature[] { f1 }).ToArray()));
        // The top edge of the flange (on its inner face) gets a flange of its own, back over the plate.
        var end = res.Faces.First(f => f.Name == "F1:e0:end");
        var inner = res.Faces.First(f => f.Name == "F1:e0:flange:in");
        var topEdge = res.Edges.First(x => x.Faces.Contains(res.Faces.IndexOf(end)) && x.Faces.Contains(res.Faces.IndexOf(inner)));
        var f2 = Flange("F2", new() { EdgeRefOf(topEdge) }, x => { x.Position = "bendOutside"; x.LengthRef = "tangent"; x.Length = 10; });
        res = b.Build(Req(Plate().Concat(new Feature[] { f1, f2 }).ToArray()));
        Ok(res);
        var flat = b.FlatPattern().Pattern!;
        H.CloseTo(60 + BA90 + 20 + BA90 + 10, FlatPatterns.FlatSize(flat).Y, 6);
        Assert.Empty(flat.Notes);
        // A sketched bend across the plate moves the side with the flanges.
        var plateTop = res.Faces.First(f => f.Name == "B1:cap1");
        var linePlane = FacePlane(plateTop);
        var line = H.Sketch("S3", new List<SkEntity>
        {
            new SkPoint { Id = "p", X = 0, Y = 20 }, new SkPoint { Id = "q", X = 100, Y = 20 }, new SkLine { Id = "l", A = "p", B = "q" },
        }, linePlane);
        var sb = Model.SheetMetal.NewSketchedBend("SB", "SB", "S3");
        sb.FlipFixed = true;
        res = b.Build(Req(Plate().Concat(new Feature[] { f1, f2, line, sb }).ToArray()));
        Ok(res);
        flat = b.FlatPattern().Pattern!;
        H.CloseTo(60 + BA90 + 20 + BA90 + 10, FlatPatterns.FlatSize(flat).Y, 6);
        Assert.Equal(3, flat.Bends.Count);
        Assert.Empty(flat.Notes);
        // The y < 20 side stays; the rest stands up about the bend axis (y = 20 - BA/2, z = T + R), turning the
        // flanges' top (z = T + R + 20 + R + T before) toward -y.
        H.CloseTo(0, res.Bbox!.Min.Z, 6);
        H.CloseTo(20 - BA90 / 2 + (T + R) - (T + R + 20 + R + T), res.Bbox!.Min.Y, 6);
        // Highest: F1's bend, which reached R + T past y = 60.
        H.CloseTo(T + R + (60 + R + T) - (20 - BA90 / 2) - BA90, res.Bbox!.Max.Z, 6);
    }

    [Fact]
    public void Combination_SaysWhenSketchedBendWouldFoldSheetIntoItself()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        var f1 = Flange("F1", new() { EdgeRefOf(e) });
        var res = b.Build(Req(Plate().Concat(new Feature[] { f1 }).ToArray()));
        var plateTop = res.Faces.First(f => f.Name == "B1:cap1");
        // Folding the 20 wide side with the flange back over the plate drives the flange through it.
        var line = H.Sketch("S3", new List<SkEntity>
        {
            new SkPoint { Id = "p", X = 0, Y = 40 }, new SkPoint { Id = "q", X = 100, Y = 40 }, new SkLine { Id = "l", A = "p", B = "q" },
        }, FacePlane(plateTop));
        var bend170 = Model.SheetMetal.NewSketchedBend("SB", "SB", "S3");
        bend170.FlipFixed = true;
        bend170.Angle = 170;
        Assert.Matches("folds the sheet into itself", b.Build(Req(Plate().Concat(new Feature[] { f1, line, bend170 }).ToArray())).Status[4].Error ?? "");
        var bend90 = Model.SheetMetal.NewSketchedBend("SB", "SB", "S3");
        bend90.FlipFixed = true;
        bend90.Angle = 90;
        Ok(b.Build(Req(Plate().Concat(new Feature[] { f1, line, bend90 }).ToArray())));
    }

    [Fact]
    public void Combination_AsksForOffsetsWhenSlopedFlangesMeetAtCorner()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(Plate().ToArray()));
        var top = res.Faces.First(f => f.Name == "B1:cap1");
        var e1 = EdgesOn(res, top, new Vec3(1, 0, 0)).First(e => Math.Abs(e.Mid.Y - 60) < 1e-6);
        var e2 = EdgesOn(res, top, new Vec3(0, 1, 0)).First(e => Math.Abs(e.Mid.X - 100) < 1e-6);
        var f = Flange("F1", new() { EdgeRefOf(e1), EdgeRefOf(e2) }, x => x.Angle = 135);
        Assert.Matches("offsets", b.Build(Req(Plate().Concat(new Feature[] { f }).ToArray())).Status[2].Error ?? "");
        var fo = Flange("F1", new() { EdgeRefOf(e1), EdgeRefOf(e2) }, x => { x.Angle = 135; x.Offset1 = 16; x.Offset2 = 16; });
        Ok(b.Build(Req(Plate().Concat(new Feature[] { fo }).ToArray())));
    }

    [Fact]
    public void Combination_FlangesTwoCornerEdgesOneAfterAnother()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(Plate().ToArray()));
        var top = res.Faces.First(f => f.Name == "B1:cap1");
        var e1 = EdgesOn(res, top, new Vec3(1, 0, 0)).First(e => Math.Abs(e.Mid.Y - 60) < 1e-6);
        var f1 = Flange("F1", new() { EdgeRefOf(e1) });
        res = b.Build(Req(Plate().Concat(new Feature[] { f1 }).ToArray()));
        var top2 = res.Faces.First(f => f.Name == "B1:cap1");
        var e2 = EdgesOn(res, top2, new Vec3(0, 1, 0)).First(e => Math.Abs(e.Mid.X - 100) < 1e-6);
        res = b.Build(Req(Plate().Concat(new Feature[] { f1, Flange("F2", new() { EdgeRefOf(e2) }) }).ToArray()));
        Ok(res);
        SizeIs(res, 100, 60, 20);
        var flat = b.FlatPattern().Pattern!;
        Assert.Equal(2, flat.Bends.Count);
        Assert.Empty(flat.Notes);
    }

    [Fact]
    public void Combination_PatternsMirrorsAndFilletsFoldedBodyLikeAnyBody()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        var res = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }) }).ToArray()));
        var outFace = res.Faces.First(f => f.Name == "F1:e0:flange:out");
        var hole = H.Sketch("S2", H.Circle(20, -10, 2), FacePlane(outFace));
        var cutHole = H.Extrude("C1", "S2", 1, x => { x.Cut = true; x.End = "throughAll"; });
        var pattern = new LinearPatternFeature
        {
            Id = "LP", Name = "LP", Seeds = new() { "C1" },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 20, Count = 3, Flip = false }, Dir2 = null,
        };
        var r2 = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }), hole, cutHole, pattern }).ToArray()));
        Ok(r2);
        var flat = b.FlatPattern().Pattern!;
        Assert.Equal(3, flat.Loops.Count(l => !l.Outer));
        Assert.Empty(flat.Notes);
        // A sheet metal feature is not a seed: copies of its wall alone would sit in the sheet without their bend cut.
        var flangePattern = new LinearPatternFeature
        {
            Id = "LP", Name = "LP", Seeds = new() { "F1" },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 20, Count = 3, Flip = false }, Dir2 = null,
        };
        Assert.Matches("cannot be patterned", b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }), flangePattern }).ToArray())).Status[3].Error ?? "");
        var mirror = new MirrorFeature { Id = "M", Name = "M", Seeds = new(), Plane = PlaneRef.OfBase(BasePlane.top) };
        var r3 = b.Build(Req(Plate().Concat(new Feature[] { Flange("F1", new() { EdgeRefOf(e) }), hole, cutHole, pattern, mirror }).ToArray()));
        Ok(r3);
        H.CloseTo(-60, r3.Bbox!.Min.Y, 6);
    }

    // ---- flat pattern export ----

    [Fact]
    public void FlatPatternExport_WritesOutlineCutsAndBendLinesOnTheirLayers()
    {
        var b = new ModelBuilder();
        var e = PlateEdge(b);
        b.Build(Req(new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 100, 60).Concat(H.Circle(30, 30, 5)).ToList()),
            Base("B1", "S1"),
            Flange("F1", new() { EdgeRefOf(e) }),
        }));
        var flat = b.FlatPattern().Pattern!;
        var dxf = FlatPatterns.FlatPatternDxf(flat);
        var ents = FlatPatterns.ParseDxfEntities(dxf);
        List<DxfEntity> Layers(string l) => ents.Where(x => x.Layer == l).ToList();
        Assert.Equal(4, Layers("OUTLINE").Count);
        Assert.True(Layers("OUTLINE").All(x => x.Type == "LINE"));
        Assert.Equal(new[] { "CIRCLE" }, Layers("CUTS").Select(x => x.Type).ToArray());
        H.CloseTo(5, double.Parse(Layers("CUTS")[0].Values[40][0], CultureInfo.InvariantCulture), 9);
        Assert.Equal(new[] { "LINE" }, Layers("BEND_UP").Select(x => x.Type).ToArray());
        Assert.Equal("UP 90%%d R 1", Layers("BEND_NOTES")[0].Values[1][0]);
        // The outline lines join into one closed loop of the flat size.
        var xs = Layers("OUTLINE").SelectMany(x => new[] { double.Parse(x.Values[10][0], CultureInfo.InvariantCulture), double.Parse(x.Values[11][0], CultureInfo.InvariantCulture) }).ToList();
        H.CloseTo(100, xs.Max() - xs.Min(), 6);
        Assert.True(dxf.TrimEnd().EndsWith("EOF"));
    }

    [Fact]
    public void FlatPatternExport_SaysWhatItLeavesOut()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(Plate().ToArray()));
        var top = res.Faces.First(f => f.Name == "B1:cap1");
        // A boss on the sheet is not sheet metal.
        var boss = H.Sketch("S2", H.Rect(10, 10, 20, 20), FacePlane(top));
        b.Build(Req(Plate().Concat(new Feature[] { boss, H.Extrude("E1", "S2", 5) }).ToArray()));
        Assert.Matches("cannot show", string.Join(" ", b.FlatPattern().Pattern!.Notes));
        var plain = new ModelBuilder();
        plain.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 5)));
        Assert.Matches("no sheet metal", plain.FlatPattern().Error ?? "");
    }
}
