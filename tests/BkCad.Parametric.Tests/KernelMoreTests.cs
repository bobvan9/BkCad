// Ported from reference/everything/src/parametric/tests/kernel.test.ts (AGPL-3.0-only).
// Remaining kernel facts: names, references, patterns, suppression, caching, imports and rollback.

using System.Text;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class KernelMoreTests
{
    private static BuildRequest Req(params Feature[] features) => new()
    {
        Features = features.ToList(),
        UpTo = features.Length,
        Blobs = new(),
        Quality = 0,
    };

    private static BuildRequest ReqOf(IEnumerable<Feature> features, Dictionary<string, string>? blobs = null, Dictionary<string, string>? invalid = null, int? upTo = null, Feature? preview = null)
    {
        var list = features.ToList();
        return new BuildRequest
        {
            Features = list,
            UpTo = upTo ?? list.Count,
            Blobs = blobs ?? new(),
            Quality = 0,
            Invalid = invalid,
            Preview = preview,
        };
    }

    private static double Volume(ModelBuilder b) => b.MassProperties()!.Volume;

    private static FaceRef RefOf(FaceInfo f) => new() { Name = f.Name, Sig = new FaceSig { Type = f.Type, C = f.Center, N = f.Normal, Area = f.Area } };

    private static EdgeRef RefOf(EdgeInfo e) => new() { Name = e.Name, Sig = new EdgeSig { Type = e.Type, M = e.Mid, Len = e.Length } };

    [Fact]
    public void NamesTheSideFaceOfAWideArcAfterTheArc()
    {
        var b = new ModelBuilder();
        // A 270 degree arc closed by two radii: the arc face's centroid lies nearer the radii.
        var c = 20 * Math.Sqrt(0.5);
        var ents = new List<SkEntity>
        {
            new SkPoint { Id = "o", X = 0, Y = 0 }, new SkPoint { Id = "pa", X = c, Y = c }, new SkPoint { Id = "pb", X = c, Y = -c },
            new SkArc { Id = "arc", C = "o", A = "pa", B = "pb" }, new SkLine { Id = "la", A = "o", B = "pa" }, new SkLine { Id = "lb", A = "pb", B = "o" },
        };
        var r = b.Build(Req(H.Sketch("S1", ents), H.Extrude("E1", "S1", 10)));
        Assert.Equal("E1:side:arc", r.Faces.First(f => f.Type == "cylinder").Name);
        Assert.Equal(r.Faces.Count, r.Faces.Select(f => f.Name).Distinct().Count());
        Assert.Contains("E1:cap1|E1:side:arc", r.Edges.Select(e => e.Name));
    }

    [Fact]
    public void NamesTheFacesOfTwoArcsOfOneCircleAfterEachArc()
    {
        var b = new ModelBuilder();
        // A round bar with two flats.
        var ents = new List<SkEntity>
        {
            new SkPoint { Id = "o", X = 0, Y = 0 },
            new SkPoint { Id = "p1", X = 8, Y = 6 }, new SkPoint { Id = "p2", X = -8, Y = 6 }, new SkPoint { Id = "p3", X = -8, Y = -6 }, new SkPoint { Id = "p4", X = 8, Y = -6 },
            new SkArc { Id = "top", C = "o", A = "p1", B = "p2" }, new SkLine { Id = "left", A = "p2", B = "p3" },
            new SkArc { Id = "bot", C = "o", A = "p3", B = "p4" }, new SkLine { Id = "right", A = "p4", B = "p1" },
        };
        var r = b.Build(Req(H.Sketch("S1", ents), H.Extrude("E1", "S1", 10)));
        var arcs = r.Faces.Where(f => f.Type == "cylinder").ToList();
        Assert.Equal("E1:side:top", arcs.First(f => f.Center.Y > 0).Name);
        Assert.Equal("E1:side:bot", arcs.First(f => f.Center.Y < 0).Name);
    }

    [Fact]
    public void NamesARevolvedArcFaceAfterTheArcNotAfterTheChord()
    {
        var b = new ModelBuilder();
        // Half a disc beside the axis: the arc's ends average onto the chord line.
        var ents = new List<SkEntity>
        {
            new SkPoint { Id = "o", X = 30, Y = 0 }, new SkPoint { Id = "pa", X = 30, Y = -10 }, new SkPoint { Id = "pb", X = 30, Y = 10 },
            new SkArc { Id = "arc", C = "o", A = "pa", B = "pb" }, new SkLine { Id = "ln", A = "pb", B = "pa" },
            new SkPoint { Id = "a1", X = 0, Y = -20 }, new SkPoint { Id = "a2", X = 0, Y = 20 }, new SkLine { Id = "ax", A = "a1", B = "a2", Construction = true },
        };
        foreach (var (angle, end) in new[] { (360.0, "blind"), (90.0, "blind"), (90.0, "midPlane") })
        {
            var r = b.Build(Req(H.Sketch("S1", ents), H.Revolve("R1", "S1", 360, x => { x.Angle = angle; x.End = end; })));
            Assert.All(r.Status, s => Assert.True(s.Ok));
            Assert.Equal("R1:side:arc", r.Faces.First(f => f.Type == "torus").Name);
            Assert.Equal("R1:side:ln", r.Faces.First(f => f.Type == "cylinder").Name);
        }
    }

    [Fact]
    public void KeepsTheNamesOfFilletAndLoftFacesThatALaterCutTrims()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Circle(0, 0, 20, "cc")), H.Extrude("E1", "S1", 10) };
        var baseF = Base();
        var r0 = b.Build(Req(baseF));
        var top = r0.Edges.First(e => e.Name.Contains("E1:cap1"));
        var fillet = new FilletFeature { Id = "F1", Name = "F1", Edges = new() { RefOf(top) }, Faces = new(), Radius = 3 };
        var round = b.Build(Req(baseF.Append(fillet).ToArray())).Faces.First(f => f.Type == "torus").Name;
        Assert.StartsWith("F1:", round);
        var slot = new Feature[] { H.Sketch("S3", H.Rect(15, -2, 30, 2)), H.Extrude("E3", "S3", 50, e => { e.Cut = true; e.Flip = true; }) };
        var r1 = b.Build(Req(baseF.Append(fillet).Concat(slot).ToArray()));
        Assert.All(r1.Status, s => Assert.True(s.Ok));
        Assert.Equal(new[] { round }, r1.Faces.Where(f => f.Type == "torus").Select(f => f.Name));
        // A hole through two side faces of a loft leaves their names alone.
        var loft = new Feature[]
        {
            H.Sketch("A", H.Rect(-10, -10, 10, 10)),
            new PlaneFeature { Id = "P1", Name = "P1", Ref = PlaneRef.OfBase(BasePlane.front), Offset = 20, Flip = false },
            H.Sketch("B", H.Circle(0, 0, 5), PlaneRef.OfFeature("P1")),
            new LoftFeature { Id = "L", Name = "L", Profiles = new() { "A", "B" }, Cut = false, Ruled = false },
        };
        string[] Names(BuildResult r) => r.Faces.Where(f => f.Type == "bspline").Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        var before = Names(b.Build(Req(loft)));
        var hole = new Feature[]
        {
            H.Sketch("S9", H.Circle(0, -8, 2), PlaneRef.OfBase(BasePlane.top)),
            H.Extrude("E9", "S9", 50, e => { e.Cut = true; e.End = "throughAll"; e.Dir2 = new ExtrudeDir2 { End = "throughAll", Depth = 0 }; }),
        };
        var r2 = b.Build(Req(loft.Concat(hole).ToArray()));
        Assert.All(r2.Status, s => Assert.True(s.Ok));
        Assert.Equal(before, Names(r2));
    }

    [Fact]
    public void RoundsAllOfAnEdgeAnUpstreamCutSplitAndSaysWhenItsEdgeIsGone()
    {
        // A notch cut through the edge rounded only the half nearest its middle;
        // a step cut along the whole edge moved the fillet to the next edge without a word.
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(0, 0, 40, 20, "b")), H.Extrude("E1", "S1", 10) };
        var baseF = Base();
        var r0 = b.Build(Req(baseF));
        var e = r0.Edges.First(x => x.Type == "line" && Math.Abs(x.Mid.Y) < 1e-6 && Math.Abs(x.Mid.Z - 10) < 1e-6);
        var fillet = new FilletFeature { Id = "F", Name = "F", Edges = new() { RefOf(e) }, Faces = new(), Radius = 2 };
        var notch = new Feature[]
        {
            H.Sketch("S2", H.Rect(18, -1, 22, 5, "n")),
            H.Extrude("E2", "S2", 20, x => { x.Cut = true; x.End = "throughAll"; x.Flip = true; }),
        };
        b.Build(Req(baseF.Concat(notch).ToArray()));
        var before = Volume(b);
        var r = b.Build(Req(baseF.Concat(notch).Append(fillet).ToArray()));
        var fs = r.Status[4];
        Assert.Equal("F", fs.Id);
        Assert.True(fs.Ok);
        Assert.Null(fs.Error);
        Assert.Null(fs.Warning);
        Assert.Null(fs.Suppressed);
        H.CloseTo((4 - Math.PI) * 36, before - Volume(b), 3);
        var top = PlaneRef.OfFace(new FaceRef
        {
            Name = "E1:cap1",
            Sig = new FaceSig { Type = "plane", C = new Vec3(20, 10, 10), N = new Vec3(0, 0, 1), Area = 800 },
        });
        var step = new Feature[] { H.Sketch("S3", H.Rect(-1, -1, 41, 3, "s"), top), H.Extrude("E3", "S3", 0.5, x => x.Cut = true) };
        var r2 = b.Build(Req(baseF.Concat(step).Append(fillet).ToArray()));
        var fs2 = r2.Status[4];
        Assert.True(fs2.Ok);
        Assert.Contains("A selected edge (made by E1) is gone; the edge nearest its place was used", fs2.Warning ?? "");
    }

    [Fact]
    public void ShellsEachBodyOfAPartWithSeparateBodies()
    {
        var b = new ModelBuilder();
        var ents = H.Rect(0, 0, 10, 10);
        ents.AddRange(H.Rect(20, 0, 30, 10));
        Feature[] Base() => new Feature[] { H.Sketch("S1", ents), H.Extrude("E1", "S1", 10) };
        var baseF = Base();
        var r0 = b.Build(Req(baseF));
        var tops = r0.Faces.Where(f => f.Name == "E1:cap1").OrderBy(f => f.Center.X).ToList();
        var open = 1000 - 8 * 8 * 9;
        // Open the top of both, of one (the other stays solid), or of none.
        foreach (var (faces, v) in new (List<FaceRef>, double)[]
        {
            (tops.Select(RefOf).ToList(), 2 * open),
            (new List<FaceRef> { RefOf(tops[1]) }, 1000 + open),
            (new List<FaceRef>(), 2 * (1000 - 8 * 8 * 8)),
        })
        {
            var r = b.Build(Req(baseF.Append(new ShellFeature { Id = "SH", Name = "Shell", Thickness = 1, Outward = false, Faces = faces }).ToArray()));
            Assert.Equal("SH", r.Status[2].Id);
            Assert.True(r.Status[2].Ok);
            Assert.Null(r.Status[2].Warning);
            Assert.Null(r.Status[2].Error);
            H.CloseTo(v, Volume(b), 1);
        }
    }

    [Fact]
    public void ChamfersEveryEdgeOfASelectedFaceWithItsTwoDistancesOnTheSameSides()
    {
        var b = new ModelBuilder();
        // A notch makes the top face's neighbours come before and after it in the body.
        var baseF = new Feature[]
        {
            H.Sketch("S1", H.Rect(-20, -20, 20, 20)), H.Extrude("E1", "S1", 10),
            H.Sketch("S2", H.Rect(-25, -5, -10, 5)), H.Extrude("E2", "S2", 50, e => { e.Cut = true; e.Flip = true; }),
        };
        var r0 = b.Build(Req(baseF));
        var top = r0.Faces.First(f => f.Name == "E1:cap1");
        // Distance 1 down the walls, distance 2 across the top; Flip swaps them.
        foreach (var (flip, nz) in new[] { (false, 3 / Math.Sqrt(10)), (true, 1 / Math.Sqrt(10)) })
        {
            var c = new ChamferFeature
            {
                Id = "C", Name = "C", Edges = new(), Faces = new() { RefOf(top) },
                Mode = "twoDistance", Distance = 1, Distance2 = 3, Angle = 45, Flip = flip,
            };
            var r = b.Build(Req(baseF.Append(c).ToArray()));
            Assert.True(r.Status[4].Ok);
            var slopes = r.Faces.Where(f => f.Feature == "C").Select(f => f.Normal!.Value.Z).ToList();
            Assert.Equal(8, slopes.Count);
            foreach (var z in slopes) H.CloseTo(nz, z, 6);
        }
    }

    [Fact]
    public void SketchesOnAFaceAndPatternsACut()
    {
        var b = new ModelBuilder();
        var baseF = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 50, 10)), H.Extrude("E1", "S1", 5) };
        var r0 = b.Build(Req(baseF));
        var top = r0.Faces.First(f => f.Name == "E1:cap1");
        var s2 = H.Sketch("S2", H.Circle(5, 5, 2), PlaneRef.OfFace(RefOf(top)));
        var cutF = H.Extrude("E2", "S2", 5, e => { e.Cut = true; e.End = "throughAll"; });
        var pat = new LinearPatternFeature
        {
            Id = "P1", Name = "P1", Seeds = new() { "E2" },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 10, Count = 4, Flip = false }, Dir2 = null,
        };
        var res = b.Build(Req(baseF.Append(s2).Append(cutF).Append(pat).ToArray()));
        Assert.Equal(new[] { true, true, true, true, true }, res.Status.Select(s => s.Ok));
        H.CloseTo(50 * 10 * 5 - 4 * Math.PI * 4 * 5, Volume(b), 1);
    }

    [Fact]
    public void ReportsPatternsWhoseInstancesWouldAllLandOnTheSeed()
    {
        var b = new ModelBuilder();
        var baseF = new Feature[]
        {
            H.Sketch("S1", H.Rect(-20, -20, 20, 20)), H.Extrude("E1", "S1", 10),
            H.Sketch("S2", H.Circle(10, 0, 2)), H.Extrude("E2", "S2", 10, e => { e.Cut = true; e.Flip = true; }),
        };
        CircularPatternFeature Circ(double angle, bool equal) => new()
        {
            Id = "P", Name = "P", Seeds = new() { "E2" }, Axis = AxisRef.OfBase("z"), Count = 4, Angle = angle, Equal = equal, Flip = false,
        };
        LinearPatternFeature Lin(double spacing) => new()
        {
            Id = "P", Name = "P", Seeds = new() { "E2" },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("y"), Spacing = spacing, Count = 3, Flip = false }, Dir2 = null,
        };
        foreach (var p in new Feature[] { Circ(360, false), Circ(0, true), Circ(720, false) })
        {
            var res = b.Build(Req(baseF.Append(p).ToArray()));
            Assert.False(res.Status[4].Ok);
            Assert.Matches("on top of each other", res.Status[4].Error);
        }
        Assert.Matches("spacing must not be zero", b.Build(Req(baseF.Append(Lin(0)).ToArray())).Status[4].Error);
        var one = Lin(10);
        one.Dir1.Count = 1;
        Assert.Matches("only the original. Set 2 or more instances", b.Build(Req(baseF.Append(one).ToArray())).Status[4].Error);
        // Direction 2 turned on without a direction says so.
        var noDir2 = Lin(10);
        noDir2.Dir2 = new PatternDir { Ref = null, Spacing = 5, Count = 2, Flip = false };
        Assert.Equal("Select a direction for Direction 2", b.Build(Req(baseF.Append(noDir2).ToArray())).Status[4].Error);
        foreach (var p in new Feature[] { Circ(360, true), Circ(-360, true), Circ(90, false), Lin(-10) })
        {
            var s = b.Build(Req(baseF.Append(p).ToArray())).Status[4];
            Assert.True(s.Ok);
            Assert.Null(s.Error);
            Assert.Null(s.Warning);
            Assert.Null(s.Suppressed);
        }
        // A full turn the other way makes the same four holes.
        b.Build(Req(baseF.Append(Circ(-360, true)).ToArray()));
        H.CloseTo(40 * 40 * 10 - 4 * Math.PI * 4 * 10, Volume(b), 3);
        // Copies of a cut that all land off the part do nothing: say so.
        var off = b.Build(Req(baseF.Append(Lin(100)).ToArray()));
        Assert.True(off.Status[4].Ok);
        Assert.Matches("do not remove any material", off.Status[4].Warning);
    }

    [Fact]
    public void CutsAndAddsOverlappingHolesAndPatternCopiesAsTheirUnion()
    {
        var b = new ModelBuilder();
        var baseF = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 40, 20)), H.Extrude("E1", "S1", 10) };
        Feature[] Holes((double X, double Y)[] pts)
        {
            var ents = new List<SkEntity>();
            for (var i = 0; i < pts.Length; i++) ents.Add(new SkPoint { Id = $"hp{i}", X = pts[i].X, Y = pts[i].Y });
            return new Feature[]
            {
                H.Sketch("S2", ents),
                new HoleFeature
                {
                    Id = "H", Name = "H", Sketch = "S2", Kind = "simple", Diameter = 5, End = "throughAll", Depth = 10,
                    CbDiameter = 9, CbDepth = 3, CsDiameter = 10, CsAngle = 90, Flip = true,
                },
            };
        }
        var one = Math.PI * 6.25 * 10;
        var res = b.Build(Req(baseF.Concat(Holes(new[] { (10.0, 10.0), (10.0, 10.0) })).ToArray()));
        Assert.Equal("H", res.Status[3].Id);
        Assert.True(res.Status[3].Ok);
        Assert.Null(res.Status[3].Warning);
        Assert.Null(res.Status[3].Error);
        H.CloseTo(one, 8000 - Volume(b), 3);
        // Two holes 2 mm apart: the union of two 2.5 mm circles.
        var lens = 2 * 6.25 * Math.Acos(0.4) - Math.Sqrt(21);
        b.Build(Req(baseF.Concat(Holes(new[] { (10.0, 10.0), (12.0, 10.0) })).ToArray()));
        H.CloseTo(2 * one - lens * 10, 8000 - Volume(b), 3);
        LinearPatternFeature Lin(string seed, double spacing) => new()
        {
            Id = "P", Name = "P", Seeds = new() { seed },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = spacing, Count = 3, Flip = false }, Dir2 = null,
        };
        res = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10), Lin("E1", 5)));
        H.CloseTo(2000, Volume(b), 3);
        Assert.True(Occ.IsValid(b.Current.Body!));
        // Eight slots round a centre overlap there: a valid body with the union cut.
        var circ = new CircularPatternFeature
        {
            Id = "P", Name = "P", Seeds = new() { "E3" }, Axis = AxisRef.OfBase("z"), Count = 8, Angle = 360, Equal = true, Flip = false,
        };
        res = b.Build(Req(
            H.Sketch("S1", H.Rect(-50, -50, 50, 50)), H.Extrude("E1", "S1", 10),
            H.Sketch("S3", H.Rect(-5, 0, 5, 30)), H.Extrude("E3", "S3", 5, e => { e.Cut = true; e.Flip = true; }),
            circ));
        Assert.Equal("P", res.Status[4].Id);
        Assert.True(res.Status[4].Ok);
        Assert.True(Occ.IsValid(b.Current.Body!));
        // Each slot overlaps the others over 5 / tan(22.5 deg) of its 5 mm half-width at the centre.
        H.CloseTo((8 * 10 * 30 - 8 * 5 * 5 / Math.Tan(Math.PI / 8)) * 5, 100000 - Volume(b), 3);
    }

    [Fact]
    public void SuppressesTheFeaturesBuiltOnASuppressedFeatureInsteadOfFailingThem()
    {
        var b = new ModelBuilder();
        var baseF = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 50, 10)), H.Extrude("E1", "S1", 5) };
        var r0 = b.Build(Req(baseF));
        var top = r0.Faces.First(f => f.Name == "E1:cap1");
        var s2 = H.Sketch("S2", H.Circle(5, 5, 2), PlaneRef.OfFace(RefOf(top)));
        var e1 = baseF[1];
        var feats = new Feature[]
        {
            baseF[0], e1,
            s2,
            H.Extrude("E2", "S2", 5, e => { e.Cut = true; e.End = "throughAll"; }),
            new LinearPatternFeature
            {
                Id = "P1", Name = "P1", Seeds = new() { "E2" },
                Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 10, Count = 2, Flip = false }, Dir2 = null,
            },
            H.Sketch("S3", H.Rect(0, 20, 10, 30)),
            H.Extrude("E3", "S3", 5),
        };
        var all = b.Build(Req(feats));
        Assert.All(all.Status, s => { Assert.True(s.Ok); Assert.NotEqual(true, s.Suppressed); });
        // Suppressing the face sketch takes the cut and its pattern with it.
        s2.Suppressed = true;
        var r = b.Build(Req(feats));
        Assert.Equal(new[] { false, false, true, true, true, false, false }, r.Status.Select(s => s.Suppressed == true));
        Assert.All(r.Status, s => Assert.True(s.Ok));
        H.CloseTo(50 * 10 * 5 + 10 * 10 * 5, Volume(b), 3);
        // Suppressing the base suppresses everything built on its faces.
        s2.Suppressed = null;
        e1.Suppressed = true;
        r = b.Build(Req(feats));
        Assert.Equal(new[] { false, true, true, true, true, false, false }, r.Status.Select(s => s.Suppressed == true));
        Assert.All(r.Status, s => Assert.True(s.Ok));
        H.CloseTo(10 * 10 * 5, Volume(b), 3);
        // Unsuppressing brings the children back.
        e1.Suppressed = null;
        r = b.Build(Req(feats));
        Assert.All(r.Status, s => { Assert.True(s.Ok); Assert.NotEqual(true, s.Suppressed); });
        H.CloseTo(50 * 10 * 5 - 2 * Math.PI * 4 * 5 + 10 * 10 * 5, Volume(b), 1);
    }

    [Fact]
    public void NamesTheFacesOfPatternCopiesAfterTheirCopyEvenWhereTheyLieLevelWithTheSeed()
    {
        // The copies' top faces took the seed's name: a fillet round one went to
        // another copy when the spacing changed, and stayed on when the pattern
        // was suppressed.
        var b = new ModelBuilder();
        var top = PlaneRef.OfFace(new FaceRef
        {
            Name = "E1:cap1",
            Sig = new FaceSig { Type = "plane", C = new Vec3(50, 10, 5), N = new Vec3(0, 0, 1), Area = 2000 },
        });
        Feature[] Base() => new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 100, 20)), H.Extrude("E1", "S1", 5),
            H.Sketch("S2", H.Rect(2, 2, 12, 12), top), H.Extrude("E2", "S2", 5),
        };
        LinearPatternFeature Lin(double spacing, bool suppressed = false) => new()
        {
            Id = "P", Name = "P", Seeds = new() { "E2" },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = spacing, Count = 4, Flip = false }, Dir2 = null,
            Suppressed = suppressed,
        };
        var r = b.Build(Req(Base().Append(Lin(20)).ToArray()));
        var tops = r.Faces.Where(f => f.Type == "plane" && Math.Abs(f.Center.Z - 10) < 1e-6).Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "E2:cap1", "E2:cap1@P.1", "E2:cap1@P.2", "E2:cap1@P.3" }, tops);
        var copy = r.Faces.First(f => f.Name == "E2:cap1@P.2");
        FilletFeature Round(string name) => new()
        {
            Id = "F", Name = "F", Edges = new(), Radius = 1,
            Faces = new() { new FaceRef { Name = name, Sig = new FaceSig { Type = "plane", C = copy.Center, N = copy.Normal, Area = copy.Area } } },
        };
        List<double> Filleted() => r.Faces.Where(f => f.Name.StartsWith("F:")).Select(f => f.Center.X).ToList();
        // Spacing 20 to 30: the fillet stays on the second copy, now 20 mm further on.
        r = b.Build(Req(Base().Append(Lin(30)).Append(Round(copy.Name)).ToArray()));
        Assert.All(r.Status, s => Assert.True(s.Ok));
        foreach (var x in Filleted()) Assert.True(Math.Abs(x - 67) < 6);
        // Suppressing the pattern suppresses what was built on its copy.
        r = b.Build(Req(Base().Append(Lin(20, true)).Append(Round(copy.Name)).ToArray()));
        var tail = r.Status.Skip(4).ToList();
        Assert.Equal(2, tail.Count);
        Assert.Equal("P", tail[0].Id);
        Assert.True(tail[0].Ok);
        Assert.True(tail[0].Suppressed == true);
        Assert.Equal("F", tail[1].Id);
        Assert.True(tail[1].Ok);
        Assert.True(tail[1].Suppressed == true);
        // A reference saved under the old naming (the seed's name, the copy's place) still finds the copy.
        r = b.Build(Req(Base().Append(Lin(20)).Append(Round("E2:cap1")).ToArray()));
        Assert.All(r.Status, s => Assert.True(s.Ok));
        Assert.True(Filleted().Count > 0);
        foreach (var x in Filleted()) Assert.True(Math.Abs(x - 47) < 6);
    }

    [Fact]
    public void KeepsASketchOnAFaceFromTurningWhenAnUpstreamEditTiltsTheFace()
    {
        // A draft of 8 degrees on the +X face kept the sketch's x axis along -Z;
        // 9 degrees crossed the threshold of the axis choice and turned it to -Y.
        var b = new ModelBuilder();
        var baseF = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 40, 20)), H.Extrude("E1", "S1", 10) };
        var r0 = b.Build(Req(baseF));
        var side = r0.Faces.First(f => f.Normal is { } nrm && nrm.X > 0.9);
        DraftFeature Draft(double angle) => new()
        {
            Id = "D", Name = "D", Faces = new() { RefOf(side) }, Neutral = PlaneRef.OfBase(BasePlane.top), Angle = angle, Flip = false,
        };
        var r8 = b.Build(Req(baseF.Append(Draft(8)).ToArray()));
        var face = r8.Faces.First(f => f.Name == $"D:d:{side.Name}");
        SketchFeature OnFace(Vec3? x = null) => H.Sketch("S2", H.Circle(5, 3, 1), PlaneRef.OfFace(
            new FaceRef { Name = face.Name, Sig = new FaceSig { Type = "plane", C = face.Center, N = face.Normal, Area = face.Area } }, x));
        Vec3 XAxis(double angle, Vec3? x = null) => b.Build(Req(baseF.Append(Draft(angle)).Append(OnFace(x)).ToArray())).Frames["S2"].X;
        // Picked at 8 degrees, the face keeps the direction its frame was made from.
        var kept = new Vec3(0, 0, -1);
        H.CloseTo(-1, r8.Faces.First(f => f.Name == face.Name).Frame!.Value.X.Z, 2);
        foreach (var angle in new[] { 8.0, 9.0, 12.0 }) Assert.True(XAxis(angle, kept).Z < -0.95);
        // Without it (parts saved before), the axis is chosen again as it always was.
        Assert.True(XAxis(8).Z < -0.95);
        Assert.True(XAxis(9).Y < -0.95);
    }

    [Fact]
    public void MirrorsAndPatternsAPatternOfABossAndACutAsABossAndACut()
    {
        var b = new ModelBuilder();
        var baseF = new Feature[]
        {
            H.Sketch("S1", H.Rect(-50, -50, 50, 50)), H.Extrude("E1", "S1", 10),
            H.Sketch("S2", H.Circle(-40, -40, 3)), H.Extrude("E2", "S2", 5, e => e.Flip = true),
            H.Sketch("S3", H.Circle(-40, 40, 3)), H.Extrude("E3", "S3", 10, e => { e.Cut = true; e.Flip = true; }),
            new LinearPatternFeature
            {
                Id = "P1", Name = "P1", Seeds = new() { "E2", "E3" },
                Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 20, Count = 2, Flip = false }, Dir2 = null,
            },
        };
        b.Build(Req(baseF));
        var v1 = Volume(b);
        var boss = Math.PI * 9 * 5;
        var hole = Math.PI * 9 * 10;
        // The mirrored copy of the cut instance cuts too (it used to be added as material).
        var mirror = new MirrorFeature { Id = "M1", Name = "M1", Seeds = new() { "P1" }, Plane = PlaneRef.OfBase(BasePlane.right) };
        var r = b.Build(Req(baseF.Append(mirror).ToArray()));
        Assert.True(r.Status[7].Ok);
        H.CloseTo(boss - hole, Volume(b) - v1, 3);
        // Two copies of both, all on the plate.
        var pattern = new CircularPatternFeature
        {
            Id = "P2", Name = "P2", Seeds = new() { "P1" }, Axis = AxisRef.OfBase("z"), Angle = 360, Count = 2, Equal = true, Flip = false,
        };
        r = b.Build(Req(baseF.Append(pattern).ToArray()));
        Assert.True(r.Status[7].Ok);
        H.CloseTo(boss - hole, Volume(b) - v1, 3);
    }

    [Fact]
    public void SaysWhyAPatternSeedHasNothingToCopy()
    {
        var b = new ModelBuilder();
        var baseF = new Feature[] { H.Sketch("S1", H.Rect(-20, -20, 20, 20)), H.Extrude("E1", "S1", 10), H.Sketch("S2", H.Circle(10, 0, 2)) };
        LinearPatternFeature Pattern(string seed) => new()
        {
            Id = "P", Name = "P", Seeds = new() { seed },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("y"), Spacing = 5, Count = 2, Flip = false }, Dir2 = null,
        };
        string? Error(params Feature[] feats) => b.Build(Req(feats)).Status.First(s => s.Id == "P").Error;
        // A seed whose own build failed (a zero depth here).
        Assert.Matches("failed to build", Error(baseF.Append(H.Extrude("E2", "S2", 0, e => { e.Cut = true; e.Flip = true; })).Append(Pattern("E2")).ToArray()));
        Assert.Matches("comes after", Error(baseF.Append(Pattern("E2")).Append(H.Extrude("E2", "S2", 5, e => { e.Cut = true; e.Flip = true; })).ToArray()));
        Assert.Matches("no longer exists", Error(baseF.Append(Pattern("gone")).ToArray()));
        Assert.Matches("cannot be patterned", Error(baseF.Append(Pattern("S2")).ToArray()));
        Assert.Null(Error(baseF.Append(H.Extrude("E2", "S2", 5, e => { e.Cut = true; e.Flip = true; })).Append(Pattern("E2")).ToArray()));
    }

    [Fact]
    public void NamesTheSketchPlaneOrFeatureWhoseFaceAFeatureIsMissing()
    {
        var b = new ModelBuilder();
        string? ErrorOf(Feature[] feats, string id) => b.Build(Req(feats)).Status.First(s => s.Id == id).Error;
        var open = H.Sketch("S1", new List<SkEntity>
        {
            new SkPoint { Id = "a", X = 0, Y = 0 }, new SkPoint { Id = "b", X = 5, Y = 0 }, new SkLine { Id = "l", A = "a", B = "b" },
        });
        open.Name = "Sketch1";
        var plane = new PlaneFeature { Id = "P1", Name = "Plane1", Ref = PlaneRef.OfFeature("gone"), Offset = 5, Flip = false };
        // A sketch that failed (on a plane that failed), and one after the feature.
        var onP1 = H.Sketch("S1", H.Rect(0, 0, 5, 5), PlaneRef.OfFeature("P1"));
        onP1.Name = "Sketch1";
        Assert.Equal("The profile sketch (Sketch1) failed to build", ErrorOf(new Feature[] { plane, onP1, H.Extrude("E1", "S1", 5) }, "E1"));
        // Renaming changes no geometry (the steps stay cached), but the message follows the name.
        onP1.Name = "Profile";
        Assert.Equal("The profile sketch (Profile) failed to build", ErrorOf(new Feature[] { plane, onP1, H.Extrude("E1", "S1", 5) }, "E1"));
        Assert.Equal("The reference plane no longer exists", ErrorOf(new Feature[] { plane }, "P1"));
        Assert.Equal("The profile sketch (Sketch1) comes after this feature in the tree", ErrorOf(new Feature[] { H.Extrude("E1", "S1", 5), open }, "E1"));
        // Deleting that sketch changes nothing before the extrude, but its message must follow.
        Assert.Equal("The profile sketch no longer exists", ErrorOf(new Feature[] { H.Extrude("E1", "S1", 5) }, "E1"));
        var lin = new LinearPatternFeature
        {
            Id = "LP", Name = "LP", Seeds = new() { "E3" },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 5, Count = 3, Flip = false }, Dir2 = null,
        };
        var s1 = H.Sketch("S1", H.Rect(0, 0, 5, 5));
        s1.Name = "Sketch1";
        var e3 = H.Extrude("E3", "S1", 5);
        e3.Name = "Boss";
        Assert.Equal("The seed feature Boss comes after this feature in the tree", ErrorOf(new Feature[] { lin, s1, e3 }, "LP"));
        Assert.Equal("A seed feature no longer exists", ErrorOf(new Feature[] { lin }, "LP"));
        Assert.Equal("Select the profile sketch", ErrorOf(new Feature[] { H.Extrude("E1", "", 5) }, "E1"));
        // A face reference says which feature made the face.
        var s2 = H.Sketch("S2", H.Rect(0, 0, 10, 10));
        s2.Name = "Sketch2";
        var e2 = H.Extrude("E2", "S2", 10);
        e2.Name = "Boss";
        ShellFeature Gone(string faceName) => new()
        {
            Id = "SH", Name = "SH", Thickness = 1, Outward = false,
            Faces = new() { new FaceRef { Name = faceName, Sig = new FaceSig { Type = "cone", C = new Vec3(99, 99, 99), Area = 1 } } },
        };
        Assert.Equal("A referenced face (made by Boss) no longer exists. Edit the feature and select it again.", ErrorOf(new Feature[] { s2, e2, Gone("E2:side:zz") }, "SH"));
        // A pattern copy that is gone was made by the pattern.
        var pattern = new LinearPatternFeature
        {
            Id = "LP", Name = "Row", Seeds = new() { "E2" },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 20, Count = 2, Flip = false }, Dir2 = null,
        };
        Assert.Equal("A referenced face (made by Row) no longer exists. Edit the feature and select it again.", ErrorOf(new Feature[] { s2, e2, pattern, Gone("E2:side:zz@LP.5") }, "SH"));
    }

    [Fact]
    public void ReportsSelectedRegionsThatASketchEditMovedAway()
    {
        var b = new ModelBuilder();
        List<SkEntity> Two(double bx)
        {
            var ents = H.Circle(0, 0, 5, "ca");
            ents.AddRange(H.Circle(bx, 0, 5, "cb"));
            return ents;
        }
        var both = H.Extrude("E1", "S1", 10, e => e.Contours = new() { new Vec2(0, 0), new Vec2(20, 0) });
        var onlyB = H.Extrude("E1", "S1", 10, e => e.Contours = new() { new Vec2(20, 0) });
        var r = b.Build(Req(H.Sketch("S1", Two(20)), both));
        Assert.Equal("E1", r.Status[1].Id);
        Assert.True(r.Status[1].Ok);
        Assert.Null(r.Status[1].Warning);
        H.CloseTo(2 * Math.PI * 250, Volume(b), 0);
        // The second circle moved: the first region is still built, with a warning.
        r = b.Build(Req(H.Sketch("S1", Two(50)), both));
        Assert.True(r.Status[1].Ok);
        Assert.Matches("no longer in the sketch", r.Status[1].Warning);
        H.CloseTo(Math.PI * 250, Volume(b), 0);
        r = b.Build(Req(H.Sketch("S1", Two(50)), onlyB));
        Assert.False(r.Status[1].Ok);
        Assert.Matches("no longer in the sketch", r.Status[1].Error);
    }

    [Fact]
    public void ReportsAUsefulErrorForAnOpenProfileAndKeepsBuildingLaterFeatures()
    {
        var b = new ModelBuilder();
        var open = new List<SkEntity>
        {
            new SkPoint { Id = "a", X = 0, Y = 0 }, new SkPoint { Id = "b", X = 10, Y = 0 }, new SkLine { Id = "l", A = "a", B = "b" },
        };
        var res = b.Build(Req(H.Sketch("S1", open), H.Extrude("E1", "S1", 5), H.Sketch("S2", H.Rect(0, 0, 5, 5)), H.Extrude("E2", "S2", 5)));
        Assert.False(res.Status[1].Ok);
        Assert.Matches("(?i)open", res.Status[1].Error);
        Assert.True(res.Status[3].Ok);
        H.CloseTo(125, Volume(b), 3);
        // Untrimmed contours lying over each other say so.
        var cornerEnts = H.Rect(0, 0, 20, 20);
        cornerEnts.AddRange(H.Rect(0, 0, 5, 5));
        var corner = b.Build(Req(H.Sketch("S1", cornerEnts), H.Extrude("E1", "S1", 5)));
        Assert.Matches("lie over each other. Trim them", corner.Status[1].Error);
    }

    [Fact]
    public void ReusesCachedStepsWhenOnlyLaterFeaturesChange()
    {
        var b = new ModelBuilder();
        var feats = new Feature[] { H.Sketch("S1", H.Polygon(new[] { (0.0, 0.0), (40.0, 0.0), (40.0, 40.0), (0.0, 40.0) })), H.Extrude("E1", "S1", 40) };
        b.Build(Req(feats));
        var r = b.Build(Req(feats
            .Append(H.Sketch("S2", H.Circle(20, 20, 5), PlaneRef.OfBase(BasePlane.front)))
            .Append(H.Extrude("E2", "S2", 50, e => { e.Cut = true; e.Flip = true; }))
            .ToArray()));
        Assert.All(r.Status, s => Assert.True(s.Ok));
        H.CloseTo(Math.Pow(40, 3) - Math.PI * 25 * 40, Volume(b), 1);
        // Renaming or hiding a feature changes no geometry: nothing is rebuilt.
        var r1 = b.Build(Req(feats));
        var s0 = (SketchFeature)feats[0];
        s0.Name = "Base sketch";
        s0.Hidden = true;
        s0.Frame = new Frame(new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1));
        var r2 = b.Build(Req(feats));
        Assert.Same(r1.Mesh, r2.Mesh);
        // The exact bounding box (slow for filleted bodies) is not computed again.
        Assert.Same(r1.Bbox, r2.Bbox);
        s0.Name = "S1";
        s0.Hidden = null;
        s0.Frame = null;
        // Opening and closing a sketch builds up to before it, then past it: the
        // body is the same and is not meshed again.
        var withSketch = feats.Append(H.Sketch("S3", H.Circle(5, 5, 1))).ToArray();
        var open = b.Build(ReqOf(withSketch, upTo: 2, preview: withSketch[2]));
        Assert.Same(r1.Mesh, open.Mesh);
        Assert.Same(r1.Mesh, b.Build(Req(withSketch)).Mesh);
    }

    [Fact]
    public void NamesTheExportedStepProductAndFileAfterThePart()
    {
        var b = new ModelBuilder();
        b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10)));
        var bs = ((char)92).ToString();
        var name = "O'Brien " + bs + " Bracket " + (char)0xE9 + " $& v2";
        var step = Encoding.UTF8.GetString(b.ExportStep(name));
        Assert.DoesNotContain("Open CASCADE STEP translator", step);
        var enc = "O''Brien " + bs + bs + " Bracket " + bs + "X2" + bs + "00E9" + bs + "X0" + bs + " $& v2";
        var fileNameAt = step.IndexOf("FILE_NAME(" + "'" + enc + "'", StringComparison.Ordinal);
        Assert.True(fileNameAt >= 0, "FILE_NAME carries the escaped part name");
        Assert.Contains("',('')", step.Substring(fileNameAt, Math.Min(step.Length - fileNameAt, 400)));
        var productAt = step.IndexOf("PRODUCT(" + "'" + enc + "'", StringComparison.Ordinal);
        Assert.True(productAt >= 0, "PRODUCT carries the escaped part name");
        Assert.Contains("'O''Brien", step.Substring(productAt, Math.Min(step.Length - productAt, 400)));
        // It still reads back as the same solid.
        var imported = new ModelBuilder();
        imported.Build(ReqOf(
            new Feature[] { new ImportFeature { Id = "I1", Name = "Import1", Format = "step", Blob = "b1", FileName = "x.step" } },
            blobs: new() { ["b1"] = step }));
        H.CloseTo(1000, imported.MassProperties()!.Volume, 5);
        var stra = "Stra" + (char)0xDF + "e " + char.ConvertFromUtf32(0x1F642);
        var expected = "'Stra" + bs + "X2" + bs + "00DF" + bs + "X0" + bs + "e " + bs + "X2" + bs + "D83DDE42" + bs + "X0" + bs + "'";
        Assert.Equal(expected, Occ.StepString(stra));
    }

    [Fact]
    public void ReportsDraftAnglesOf90DegreesOrMoreByName()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(-10, -10, 10, 10, "r")), H.Extrude("E1", "S1", 10) };
        var f = b.Build(Req(Base())).Faces.First(x => x.Name == "E1:side:rl1");
        DraftFeature Draft(Param angle) => new()
        {
            Id = "D1", Name = "D1", Neutral = PlaneRef.OfBase(BasePlane.front), Angle = angle, Flip = false, Faces = new() { RefOf(f) },
        };
        foreach (var angle in new[] { 95.0, -90.0 })
            Assert.Matches("between -90 and 90 degrees", b.Build(Req(Base().Append(Draft(angle)).ToArray())).Status[2].Error);
        Assert.True(b.Build(Req(Base().Append(Draft(-5)).ToArray())).Status[2].Ok);
        // A draft of 0 degrees changes nothing: said, as for other features that change nothing.
        var zero = b.Build(Req(Base().Append(Draft(0)).ToArray())).Status[2];
        Assert.Equal("D1", zero.Id);
        Assert.True(zero.Ok);
        Assert.Equal("A draft angle of 0 degrees changes nothing. Enter an angle.", zero.Warning);
        H.CloseTo(4000, Volume(b), 6);
        // A value that is not a number (a damaged file) is named.
        var bad = b.Build(Req(Base().Append(Draft("x")).ToArray())).Status[2];
        Assert.False(bad.Ok);
        Assert.Equal("Draft angle has an invalid value", bad.Error);
    }

    [Fact]
    public void MeasuresTheMinimumDistanceBetweenFacesEdgesAndPoints()
    {
        var b = new ModelBuilder();
        b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10)));
        var caps = b.FaceNames().Select((n, i) => (n, i)).Where(t => t.n.StartsWith("E1:cap")).Select(t => t.i).ToList();
        var r = b.Measure(MeasureTarget.Face(caps[0]), MeasureTarget.Face(caps[1]));
        H.CloseTo(10, r.Distance, 6);
        var p = b.Measure(MeasureTarget.Vertex(new Vec3(5, 5, 30)), MeasureTarget.Edge(0));
        Assert.True(p.Distance > 0);
        H.CloseTo(3, b.Measure(MeasureTarget.Vertex(new Vec3(20, 5, 5)), MeasureTarget.Vertex(new Vec3(20, 5, 8))).Distance, 9);
    }

    [Fact]
    public void ReadsAnImportedStepFileOnceForTheImportCheckAndTheBuild()
    {
        var b = new ModelBuilder();
        b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10)));
        var step = Encoding.UTF8.GetString(b.ExportStep());
        Assert.Matches("could not be read", ModelBuilder.CheckStep("not a STEP file"));
        Assert.Null(ModelBuilder.CheckStep(step));
        var imp = new ModelBuilder();
        var res = imp.Build(ReqOf(
            new Feature[] { new ImportFeature { Id = "I1", Name = "I1", Format = "step", Blob = "b1", FileName = "a.step" } },
            blobs: new() { ["b1"] = step }));
        Assert.True(res.Status[0].Ok);
        H.CloseTo(1000, Volume(imp), 3);
        // Opening another part lets go of the imported shape.
        Assert.Equal(1, imp.ImportCacheSize);
        imp.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10)));
        Assert.Equal(0, imp.ImportCacheSize);
    }

    [Fact]
    public void InvalidatesImportedGeometryWhenFileDataChangesUnderTheSameKey()
    {
        var source = new ModelBuilder();
        source.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10)));
        var first = Encoding.UTF8.GetString(source.ExportStep());
        source.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 20)));
        var second = Encoding.UTF8.GetString(source.ExportStep());
        var imported = new ModelBuilder();
        var features = new Feature[] { new ImportFeature { Id = "I1", Name = "Import1", Format = "step", Blob = "b1", FileName = "body.step" } };
        imported.Build(ReqOf(features, blobs: new() { ["b1"] = first }));
        H.CloseTo(1000, Volume(imported), 5);
        var changed = imported.Build(ReqOf(features, blobs: new() { ["b1"] = second }));
        H.CloseTo(2000, Volume(imported), 5);
        var unchanged = imported.Build(ReqOf(features, blobs: new() { ["b1"] = second }));
        Assert.Same(changed.Mesh, unchanged.Mesh);
        var missing = imported.Build(ReqOf(features));
        Assert.False(missing.Status[0].Ok);
        Assert.Equal("The imported file data is missing", missing.Status[0].Error);
        Assert.Null(missing.Mesh);
        var restored = imported.Build(ReqOf(features, blobs: new() { ["b1"] = first }));
        Assert.True(restored.Status[0].Ok);
        H.CloseTo(1000, Volume(imported), 5);
    }

    [Fact]
    public void FailsAFeatureWhoseValueCouldNotBeEvaluatedInsteadOfBuildingItWithZero()
    {
        var b = new ModelBuilder();
        var q = '"';
        var msg = "Offset: Unknown name " + q + "Gap" + q;
        Feature[] Feats() => new Feature[]
        {
            H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10),
            new PlaneFeature { Id = "P1", Name = "P1", Ref = PlaneRef.OfBase(BasePlane.front), Offset = 0, Flip = false },
            H.Sketch("S2", H.Rect(2, 2, 4, 4), PlaneRef.OfFeature("P1")),
            H.Extrude("E2", "S2", 3, e => e.Flip = true),
        };
        // The plane's offset expression failed (its value stands at 0): the plane
        // fails and the boss on it is not built at the wrong height.
        var res = b.Build(ReqOf(Feats(), invalid: new() { ["P1"] = msg }));
        Assert.Equal("P1", res.Status[2].Id);
        Assert.False(res.Status[2].Ok);
        Assert.Equal(msg, res.Status[2].Error);
        Assert.False(res.Status[4].Ok);
        H.CloseTo(1000, Volume(b), 6);
        // Fixed again (an offset of 20), both build.
        var fixedFeats = Feats();
        ((PlaneFeature)fixedFeats[2]).Offset = 20;
        var fixedRes = b.Build(Req(fixedFeats));
        Assert.All(fixedRes.Status, s => Assert.True(s.Ok));
        H.CloseTo(1012, Volume(b), 6);
    }

    [Fact]
    public void HonoursTheRollbackPosition()
    {
        var b = new ModelBuilder();
        var feats = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10), H.Sketch("S2", H.Rect(0, 0, 5, 5)), H.Extrude("E2", "S2", 20) };
        b.Build(ReqOf(feats, upTo: 2));
        H.CloseTo(1000, Volume(b), 4);
    }

    [Fact]
    public void ShowsTheFramesOfRolledBackPlanesOfThisPartNotOfAPartOpenedBefore()
    {
        // The steps beyond the rollback bar were trusted whatever part built them.
        var b = new ModelBuilder();
        PlaneFeature Plane(double offset) => new() { Id = "P1", Name = "P1", Ref = PlaneRef.OfBase(BasePlane.front), Offset = offset, Flip = false };
        var head = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10) };
        var s2 = H.Sketch("S2", H.Rect(0, 0, 5, 5), PlaneRef.OfFeature("P1"));
        Feature[] Part(double offset) => head.Concat(new Feature[] { Plane(offset), s2 }).ToArray();
        b.Build(Req(Part(10)));
        // Rolled back to before the plane, the same part shows where its plane was built.
        var rolled = b.Build(ReqOf(Part(10), upTo: 2));
        H.CloseTo(10, rolled.Frames["P1"].O.Z, 9);
        // Another part whose plane sits elsewhere does not show the first part's.
        var other = b.Build(ReqOf(Part(30), upTo: 2));
        Assert.False(other.Frames.ContainsKey("P1"));
    }
}
