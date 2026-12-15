// Ported from reference/everything/src/parametric/tests/kernel.test.ts (AGPL-3.0-only).
// Runs the real OpenCascade kernel through the C# builder.

using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using Xunit;

namespace BkCad.Parametric.Tests;

public class BuilderTests
{
    private static BuildRequest Req(params Feature[] features) => new()
    {
        Features = features.ToList(),
        UpTo = features.Length,
        Blobs = new(),
        Quality = 0,
    };

    private static double Volume(ModelBuilder b) => b.MassProperties()!.Volume;

    private static FaceRef RefOf(FaceInfo f) => new() { Name = f.Name, Sig = new FaceSig { Type = f.Type, C = f.Center, N = f.Normal, Area = f.Area } };

    private static EdgeRef RefOf(EdgeInfo e) => new() { Name = e.Name, Sig = new EdgeSig { Type = e.Type, M = e.Mid, Len = e.Length } };

    [Fact]
    public void ExtrudesARectangleIntoABox()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 30, 20)), H.Extrude("E1", "S1", 10)));
        Assert.All(res.Status, s => Assert.True(s.Ok));
        H.CloseTo(6000, Volume(b), 3);
        Assert.Equal(6, res.Faces.Count);
        Assert.Equal(12, res.Edges.Count);
        Assert.True(res.Mesh!.Indices.Length > 0);
        var names = res.Faces.Select(f => f.Name).ToList();
        Assert.Equal(4, names.Count(n => n.StartsWith("E1:side:")));
        Assert.Contains("E1:cap0", names);
        Assert.Contains("E1:cap1", names);
    }

    [Fact]
    public void ExtrudesANestedProfileWithHoles()
    {
        var b = new ModelBuilder();
        var ents = new List<SkEntity>();
        ents.AddRange(H.Rect(-20, -20, 20, 20));
        ents.AddRange(H.Circle(0, 0, 10));
        ents.AddRange(H.Circle(0, 0, 5));
        b.Build(Req(H.Sketch("S1", ents), H.Extrude("E1", "S1", 2)));
        var expected = (40 * 40 - Math.PI * 100 + Math.PI * 25) * 2;
        H.CloseTo(expected, Volume(b), 1);
    }

    [Fact]
    public void CutsThroughAllMidPlaneAndTwoDirections()
    {
        var b = new ModelBuilder();
        var cut = H.Extrude("E2", "S2", 1, e =>
        {
            e.Cut = true;
            e.End = "throughAll";
            e.Dir2 = new ExtrudeDir2 { End = "throughAll", Depth = 0 };
        });
        var feats = new Feature[]
        {
            H.Sketch("S1", H.Rect(-10, -10, 10, 10)),
            H.Extrude("E1", "S1", 20, e => e.End = "midPlane"),
            H.Sketch("S2", H.Circle(0, 0, 3), PlaneRef.OfBase(BasePlane.top)),
            cut,
        };
        var res = b.Build(Req(feats));
        Assert.All(res.Status, s => Assert.True(s.Ok));
        H.CloseTo(20 * 20 * 20 - Math.PI * 9 * 20, Volume(b), 1);
        H.CloseTo(-10, res.Bbox!.Min.Z, 6);
    }

    [Fact]
    public void ExtrudesABossThroughAllAndReportsDirectionErrors()
    {
        var b = new ModelBuilder();
        var baseFeats = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10) };
        BuildRequest PinReq(Action<ExtrudeFeature>? extra)
            => Req(baseFeats[0], baseFeats[1], H.Sketch("S2", H.Circle(5, 15, 2)), H.Extrude("E2", "S2", 1, x => { x.End = "throughAll"; extra?.Invoke(x); }));
        var r = b.Build(PinReq(null));
        Assert.Equal("E2", r.Status[3].Id);
        Assert.True(r.Status[3].Ok);
        Assert.Null(r.Status[3].Warning);
        H.CloseTo(10, r.Bbox!.Max.Z, 9);
        H.CloseTo(1000 + Math.PI * 4 * 10, Volume(b), 3);
        r = b.Build(PinReq(x => x.Flip = true));
        Assert.Contains("no body to extrude through", r.Status[3].Error);
        r = b.Build(PinReq(x => x.Dir2 = new ExtrudeDir2 { End = "throughAll", Depth = 1 }));
        Assert.Equal("There is no body to extrude through in Direction 2. Use Blind for it, or turn Direction 2 off.", r.Status[3].Error);
        r = b.Build(Req(H.Sketch("S2", H.Circle(5, 15, 2)), H.Extrude("E2", "S2", 1, x => x.End = "throughAll")));
        Assert.Contains("needs a body", r.Status[1].Error);
    }

    [Fact]
    public void DraftsBothDirectionsOfAnExtrusionAwayFromTheSketchPlane()
    {
        var t = Math.Tan(5 * Math.PI / 180);
        // Square frustum of side 20 at the sketch plane, height h, tapering inward.
        double Frustum(double h) => (Math.Pow(20, 3) - Math.Pow(20 - 2 * h * t, 3)) / (6 * t);
        var b = new ModelBuilder();
        var extras = new Action<ExtrudeFeature>[]
        {
            e => e.Dir2 = new ExtrudeDir2 { End = "blind", Depth = 10 },
            e => { e.End = "midPlane"; e.Depth = 20; },
        };
        foreach (var extra in extras)
        {
            var res = b.Build(Req(H.Sketch("S1", H.Rect(-10, -10, 10, 10)), H.Extrude("E1", "S1", 10, e => { e.Draft = 5; extra(e); })));
            Assert.True(res.Status[1].Ok);
            var mp = b.MassProperties()!;
            H.CloseTo(2 * Frustum(10), mp.Volume, 2);
            H.CloseTo(0, mp.Center.Z, 6);
            H.CloseTo(-10, res.Bbox!.Min.Z, 6);
            H.CloseTo(10, res.Bbox!.Max.X, 4);
        }
        // One direction keeps the sketch profile at the sketch plane.
        b.Build(Req(H.Sketch("S1", H.Rect(-10, -10, 10, 10)), H.Extrude("E1", "S1", 10, e => e.Draft = 5)));
        H.CloseTo(Frustum(10), Volume(b), 2);
    }

    [Fact]
    public void ReportsADraftThatClosesTheProfile()
    {
        var b = new ModelBuilder();
        var t = Math.Tan(30 * Math.PI / 180);
        FeatureStatus Run(List<SkEntity> ents, double depth, Action<ExtrudeFeature>? extra = null)
            => b.Build(Req(H.Sketch("S1", ents), H.Extrude("E1", "S1", depth, e => { e.Draft = 30; extra?.Invoke(e); }))).Status[1];
        // A 10 mm radius closes to a point 17.3 mm up.
        Assert.Contains("closes the profile", Run(H.Circle(0, 0, 10), 30).Error);
        Assert.True(Run(H.Circle(0, 0, 10), 30, e => e.End = "midPlane").Ok);
        var ok = Run(H.Circle(0, 0, 10), 15);
        Assert.True(ok.Ok);
        Assert.Null(ok.Error);
        H.CloseTo(Math.PI / 3 * 15 * (100 + 10 * (10 - 15 * t) + Math.Pow(10 - 15 * t, 2)), Volume(b), 2);
        // Outward, the holes close instead.
        List<SkEntity> Ring()
        {
            var r = new List<SkEntity>();
            r.AddRange(H.Circle(0, 0, 20));
            r.AddRange(H.Circle(0, 0, 4));
            return r;
        }
        Assert.True(Run(Ring(), 3.9 / t, e => e.DraftOutward = true).Ok);
        Assert.Contains("closes the profile", Run(Ring(), 4.1 / t, e => e.DraftOutward = true).Error);
        Assert.True(Run(Ring(), 7.9 / t).Ok);
        Assert.Contains("closes the profile", Run(Ring(), 8.1 / t).Error);
    }

    [Fact]
    public void ReportsNegativeDraftAnglesAndDirection2Depths()
    {
        var b = new ModelBuilder();
        var neg = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10, e => e.Draft = -5)));
        Assert.False(neg.Status[1].Ok);
        Assert.Matches("(?i)draft angle", neg.Status[1].Error);
        foreach (var draft in new[] { 90.0, 100.0 })
        {
            var steep = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 1, e => e.Draft = draft)));
            Assert.Equal("The draft angle must be less than 90 degrees", steep.Status[1].Error);
        }
        var d2 = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10, e => e.Dir2 = new ExtrudeDir2 { End = "blind", Depth = 0 })));
        Assert.False(d2.Status[1].Ok);
        Assert.Contains("Direction 2", d2.Status[1].Error);
        // Values the end conditions do not use are not checked.
        var unused = new ExtrudeFeature[]
        {
            H.Extrude("E1", "S1", 0, e => { e.End = "throughAll"; e.Cut = true; }),
            H.Extrude("E1", "S1", 10, e => { e.End = "midPlane"; e.Dir2 = new ExtrudeDir2 { End = "blind", Depth = -1 }; }),
            H.Extrude("E1", "S1", 10, e => { e.Cut = true; e.Dir2 = new ExtrudeDir2 { End = "throughAll", Depth = 0 }; }),
        };
        foreach (var f in unused)
        {
            var r = b.Build(Req(H.Sketch("S0", H.Rect(-20, -20, 20, 20)), H.Extrude("E0", "S0", 5, e => e.End = "midPlane"), H.Sketch("S1", H.Rect(0, 0, 10, 10)), f));
            Assert.Null(r.Status[3].Error);
        }
    }

    [Fact]
    public void RevolvesAProfileAboutACenterline()
    {
        var b = new ModelBuilder();
        List<SkEntity> Ents()
        {
            var ents = new List<SkEntity>(H.Rect(5, 0, 10, 20))
            {
                new SkPoint { Id = "a1", X = 0, Y = -5 },
                new SkPoint { Id = "a2", X = 0, Y = 25 },
                new SkLine { Id = "axis", A = "a1", B = "a2", Construction = true },
            };
            return ents;
        }
        b.Build(Req(H.Sketch("S1", Ents()), H.Revolve("R1", "S1")));
        H.CloseTo(Math.PI * (100 - 25) * 20, Volume(b), 0);
        var over = b.Build(Req(H.Sketch("S1", Ents()), H.Revolve("R1", "S1", 400)));
        Assert.Equal("The angle cannot be more than 360 degrees", over.Status[1].Error);
    }

    [Fact]
    public void RevolvesAboutTheFreeStandingCenterlineNotAConstructionDiagonal()
    {
        var b = new ModelBuilder();
        var ents = new List<SkEntity>(H.Rect(5, 0, 10, 20, "r"))
        {
            // A center rectangle's diagonal, listed before the axis.
            new SkLine { Id = "dg", A = "rp0", B = "rp2", Construction = true },
            new SkPoint { Id = "a1", X = 0, Y = -5 },
            new SkPoint { Id = "a2", X = 0, Y = 25 },
            new SkLine { Id = "axis", A = "a1", B = "a2", Construction = true },
        };
        var res = b.Build(Req(H.Sketch("S1", ents), H.Revolve("R1", "S1")));
        Assert.Null(res.Status[1].Error);
        H.CloseTo(Math.PI * (100 - 25) * 20, Volume(b), 0);
    }

    [Fact]
    public void RejectsARevolveProfileThatCrossesItsAxis()
    {
        var b = new ModelBuilder();
        SkEntity[] Axis() => new SkEntity[]
        {
            new SkPoint { Id = "a1", X = 0, Y = -5 },
            new SkPoint { Id = "a2", X = 0, Y = 25 },
            new SkLine { Id = "axis", A = "a1", B = "a2", Construction = true },
        };
        var bad = b.Build(Req(H.Sketch("S1", new List<SkEntity>(H.Rect(-5, 0, 10, 20)).Concat(Axis()).ToList()), H.Revolve("R1", "S1")));
        Assert.False(bad.Status[1].Ok);
        Assert.Contains("crosses the axis", bad.Status[1].Error);
        // Touching the axis is fine.
        var ok = b.Build(Req(H.Sketch("S1", new List<SkEntity>(H.Rect(0, 0, 10, 20)).Concat(Axis()).ToList()), H.Revolve("R1", "S1")));
        Assert.True(ok.Status[1].Ok);
    }

    [Fact]
    public void FailsThinExtrudes()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(H.Sketch("S1", H.Circle(0, 0, 10)), H.Extrude("E1", "S1", 5, e => e.Thin = new ThinOptions { Thickness = 1, Side = "inside" })));
        Assert.False(res.Status[1].Ok);
        Assert.Contains("Thin features", res.Status[1].Error);
        Assert.False(b.HasBody);
    }

    [Fact]
    public void WarnsWhenACutMissesTheBodyAndANewBossAddsNoMaterial()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(-10, -10, 10, 10)), H.Extrude("E1", "S1", 10), H.Sketch("S2", H.Circle(0, 0, 3)) };
        // Cuts go against the sketch normal by default: away from this body.
        var miss = b.Build(Req(Base().Append(H.Extrude("E2", "S2", 5, e => { e.Cut = true; e.End = "throughAll"; })).ToArray()));
        Assert.True(miss.Status[3].Ok);
        Assert.Matches("does not remove any material", miss.Status[3].Warning);
        var hit = b.Build(Req(Base().Append(H.Extrude("E2", "S2", 5, e => { e.Cut = true; e.End = "throughAll"; e.Flip = true; })).ToArray()));
        Assert.True(hit.Status[3].Ok);
        Assert.Null(hit.Status[3].Warning);
        var inside = b.Build(Req(Base().Append(H.Extrude("E2", "S2", 5)).ToArray()));
        Assert.True(inside.Status[3].Ok);
        Assert.Equal("The feature adds no material: it lies inside the part. Check its direction.", inside.Status[3].Warning);
        // While the cut is being edited, its preview says so too.
        var baseReq = Req(Base());
        baseReq.Preview = H.Extrude("E2", "S2", 5, e => { e.Cut = true; e.End = "throughAll"; });
        var preview = b.Build(baseReq);
        Assert.Matches("does not remove any material", preview.PreviewWarning);
        Assert.NotNull(preview.Preview);
        Assert.Equal("tool", preview.PreviewKind);
        // A mirror of a symmetric part adds nothing.
        var mirror = new MirrorFeature { Id = "M", Name = "M", Seeds = new(), Plane = PlaneRef.OfBase(BasePlane.right) };
        var sym = b.Build(Req(H.Sketch("S1", H.Rect(-10, -10, 10, 10)), H.Extrude("E1", "S1", 10), mirror));
        Assert.True(sym.Status[2].Ok);
        Assert.Matches("already symmetric", sym.Status[2].Warning);
    }

    [Fact]
    public void CutsCounterboredAndCountersunkHoles()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(-20, -20, 20, 20)), H.Extrude("E1", "S1", 3) };
        var r0 = b.Build(Req(Base()));
        var top = r0.Faces.First(f => f.Name == "E1:cap1");
        var pos = H.Sketch("S2", new List<SkEntity> { new SkPoint { Id = "hp", X = 0, Y = 0 } }, PlaneRef.OfFace(RefOf(top)));
        HoleFeature Hole(string end, double depth, double cbDepth) => new()
        {
            Id = "H", Name = "H", Sketch = "S2", Kind = "counterbore", Diameter = 4, End = end, Depth = depth,
            CbDiameter = 8, CbDepth = cbDepth, CsDiameter = 8, CsAngle = 90, Flip = false,
        };
        var r = b.Build(Req(Base().Append(pos).Append(Hole("blind", 2.5, 1)).ToArray()));
        Assert.True(r.Status[3].Ok);
        H.CloseTo(4800 - Volume(b), Math.PI * 16 + Math.PI * 4 * 1.5, 3);
        foreach (var depth in new[] { 1.0, 0.5 })
        {
            r = b.Build(Req(Base().Append(pos).Append(Hole("blind", depth, 1)).ToArray()));
            Assert.False(r.Status[3].Ok);
            Assert.Matches("greater than the counterbore depth", r.Status[3].Error);
        }
        // Through all with a counterbore deeper than the plate: the counterbore goes through.
        r = b.Build(Req(Base().Append(pos).Append(Hole("throughAll", 0, 5)).ToArray()));
        Assert.True(r.Status[3].Ok);
        H.CloseTo(4800 - Volume(b), Math.PI * 16 * 3, 3);
        Assert.Equal("The counterbore goes through the part, so no hole of the hole diameter is left. Check its depth.", r.Status[3].Warning);
        r = b.Build(Req(Base().Append(pos).Append(Hole("throughAll", 0, 1)).ToArray()));
        Assert.True(r.Status[3].Ok);
        Assert.Null(r.Status[3].Warning);
        // A blind countersunk hole ending inside its 2 mm deep countersink.
        HoleFeature Sink(double depth)
        {
            var h = Hole("blind", depth, 1);
            h.Kind = "countersink";
            return h;
        }
        r = b.Build(Req(Base().Append(pos).Append(Sink(2.5)).ToArray()));
        Assert.True(r.Status[3].Ok);
        H.CloseTo(4800 - Volume(b), Math.PI * 2 / 3 * (16 + 8 + 4) + Math.PI * 4 * 0.5, 3);
        foreach (var depth in new[] { 2.0, 1.0 })
        {
            r = b.Build(Req(Base().Append(pos).Append(Sink(depth)).ToArray()));
            Assert.False(r.Status[3].Ok);
            Assert.Matches("greater than the countersink depth", r.Status[3].Error);
        }
    }

    [Fact]
    public void FilletsEdgesReferencedByNameAndSurvivesADimensionChange()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(0, 0, 30, 20, "r")), H.Extrude("E1", "S1", 10) };
        var r0 = b.Build(Req(Base()));
        // Pick the four vertical edges (between side faces).
        var vertical = r0.Edges.Where(e => e.Name.Split('|').All(n => n.StartsWith("E1:side:"))).ToList();
        Assert.Equal(4, vertical.Count);
        var fillet = new FilletFeature { Id = "F1", Name = "F1", Radius = 2, Edges = vertical.Select(RefOf).ToList() };
        var r1 = b.Build(Req(Base().Append(fillet).ToArray()));
        Assert.All(r1.Status, s => Assert.True(s.Ok));
        H.CloseTo(6000 - 4 * (4 - Math.PI) * 10, Volume(b), 2);
        // Make the box taller: edge names stay valid and the fillet still applies.
        var taller = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 30, 20, "r")), H.Extrude("E1", "S1", 25), fillet };
        var r2 = b.Build(Req(taller));
        Assert.All(r2.Status, s => Assert.True(s.Ok));
        H.CloseTo(30 * 20 * 25 - 4 * (4 - Math.PI) * 25, Volume(b), 2);
    }

    [Fact]
    public void ReportsAnErrorInsteadOfADegenerateFilletOrShell()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(-10, -10, 10, 10)), H.Extrude("E1", "S1", 10) };
        var r0 = b.Build(Req(Base()));
        var top = r0.Faces.First(f => f.Name == "E1:cap1");
        ShellFeature Shell(double thickness, bool outward = false, List<FaceRef>? faces = null) => new()
        {
            Id = "SH", Name = "Shell", Thickness = thickness, Outward = outward,
            Faces = faces ?? new List<FaceRef> { RefOf(top) },
        };
        // Thicker than the part: OpenCascade returns an unchanged or empty solid.
        foreach (var t in new[] { 10.0, 15.0, 50.0 })
        {
            var r = b.Build(Req(Base().Append(Shell(t)).ToArray()));
            Assert.False(r.Status[2].Ok);
            Assert.Matches("smaller thickness", r.Status[2].Error);
            H.CloseTo(4000, Volume(b), 3);
        }
        Assert.True(b.Build(Req(Base().Append(Shell(2)).ToArray())).Status[2].Ok);
        Assert.True(b.Build(Req(Base().Append(Shell(2, true)).ToArray())).Status[2].Ok);
        // A wall as thick as a fillet's radius cannot be offset: say so.
        var vertical = r0.Edges.Where(e => e.Name.Split('|').All(n => n.StartsWith("E1:side:"))).Select(RefOf).ToList();
        var round = new FilletFeature { Id = "F1", Name = "F1", Edges = vertical, Radius = 1 };
        var rounded = b.Build(Req(Base().Append(round).Append(Shell(1)).ToArray()));
        Assert.False(rounded.Status[3].Ok);
        Assert.Matches("thinner than the radius of the fillets", rounded.Status[3].Error);
        Assert.True(b.Build(Req(Base().Append(round).Append(Shell(0.5)).ToArray())).Status[3].Ok);
        // A radius that consumes the whole box comes back as a zero-volume solid.
        var all = new FilletFeature { Id = "F1", Name = "F1", Edges = r0.Edges.Select(RefOf).ToList(), Radius = 9 };
        var r3 = b.Build(Req(Base().Append(all).ToArray()));
        Assert.False(r3.Status[2].Ok);
        H.CloseTo(4000, Volume(b), 3);
    }

    [Fact]
    public void ShellsABoxWithAndWithoutOpeningFaces()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(0, 0, 30, 20)), H.Extrude("E1", "S1", 10) };
        var r0 = b.Build(Req(Base()));
        var top = r0.Faces.First(f => f.Name == "E1:cap1");
        var shell = new ShellFeature { Id = "SH", Name = "Shell", Thickness = 1, Outward = false, Faces = new List<FaceRef> { RefOf(top) } };
        var r1 = b.Build(Req(Base().Append(shell).ToArray()));
        Assert.True(r1.Status[2].Ok);
        Assert.Null(r1.Status[2].Warning);
        H.CloseTo(6000 - 28 * 18 * 9, Volume(b), 1);
        // Opening faces that leave walls with nothing between them.
        var sides = r0.Faces.Where(f => f.Name.Contains(":side:")).Select(RefOf).ToList();
        var r2 = b.Build(Req(Base().Append(new ShellFeature { Id = "SH", Name = "SH", Faces = sides, Thickness = 1, Outward = false }).ToArray()));
        Assert.Equal("The shell could not be created. Try a smaller thickness, or remove fewer faces.", r2.Status[2].Error);

        // No faces removed: a closed hollow part.
        Feature[] Base2() => new Feature[] { H.Sketch("S1", H.Rect(-10, -10, 10, 10)), H.Extrude("E1", "S1", 10) };
        ShellFeature Hollow(double thickness, bool outward) => new() { Id = "SH", Name = "Shell", Thickness = thickness, Outward = outward, Faces = new() };
        r1 = b.Build(Req(Base2().Append(Hollow(1, false)).ToArray()));
        Assert.True(r1.Status[2].Ok);
        Assert.Null(r1.Status[2].Warning);
        // The outer box stays, with an 18 x 18 x 8 cavity inside.
        H.CloseTo(4000 - 18 * 18 * 8, Volume(b), 1);
        H.CloseTo(10, r1.Bbox!.Max.Z, 6);
        Assert.Equal(12, r1.Faces.Count);
        r1 = b.Build(Req(Base2().Append(Hollow(1, true)).ToArray()));
        Assert.True(r1.Status[2].Ok);
        // Outward: walls round the original box, which becomes the cavity.
        var outer = 22 * 22 * 12 - (8 * 20 + 4 * 10) * (1 - Math.PI / 4) - 8 * (1 - Math.PI / 6);
        H.CloseTo(outer - 4000, Volume(b), 1);
        H.CloseTo(11, r1.Bbox!.Max.Z, 6);
        foreach (var t in new[] { 10.0, 50.0 })
        {
            r1 = b.Build(Req(Base2().Append(Hollow(t, false)).ToArray()));
            Assert.False(r1.Status[2].Ok);
            H.CloseTo(4000, Volume(b), 3);
        }
        // With a hole through it the offset comes back as a closed shell, not a solid.
        var holed = Base2().Append(H.Sketch("S2", H.Circle(0, 0, 3))).Append(H.Extrude("E2", "S2", 10, e => { e.Cut = true; e.Flip = true; })).ToArray();
        r1 = b.Build(Req(holed.Append(Hollow(1, false)).ToArray()));
        Assert.True(r1.Status[4].Ok);
        var wall = 20 * 20 * 10 - Math.PI * 9 * 10 - (18 * 18 * 8 - Math.PI * 16 * 8);
        H.CloseTo(wall, Volume(b), 1);
    }

    [Fact]
    public void ChamfersAnEdgeAndReportsDistancesAndAnglesOutOfRange()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(-10, -10, 10, 10, "r")), H.Extrude("E1", "S1", 10) };
        var r0 = b.Build(Req(Base()));
        var e = r0.Edges[0];
        ChamferFeature Chamfer(string mode, double distance2, double angle) => new()
        {
            Id = "C", Name = "C", Edges = new List<EdgeRef> { RefOf(e) }, Faces = new(), Mode = mode, Distance = 1,
            Distance2 = distance2, Angle = angle, Flip = false,
        };
        foreach (var (c, msg) in new (ChamferFeature, string)[]
        {
            (Chamfer("twoDistance", 0, 45), "Distance 2 must be greater than zero"),
            (Chamfer("twoDistance", -1, 45), "Distance 2"),
            (Chamfer("distanceAngle", 1, 90), "between 0 and 90"),
            (Chamfer("distanceAngle", 1, 120), "between 0 and 90"),
            (Chamfer("distanceAngle", 1, 0), "between 0 and 90"),
        })
        {
            var r = b.Build(Req(Base().Append(c).ToArray()));
            Assert.False(r.Status[2].Ok);
            Assert.Matches(msg, r.Status[2].Error);
        }
        // Values that only matter in another mode are not checked.
        Assert.True(b.Build(Req(Base().Append(Chamfer("twoDistance", 2, 0)).ToArray())).Status[2].Ok);
        Assert.True(b.Build(Req(Base().Append(Chamfer("distanceAngle", 0, 30)).ToArray())).Status[2].Ok);
        var dist = Chamfer("distance", 1, 45);
        dist.Distance = 0.5;
        var ok = b.Build(Req(Base().Append(dist).ToArray()));
        Assert.True(ok.Status[2].Ok);
        Assert.Null(ok.Status[2].Warning);
        Assert.True(Volume(b) < 4000);
    }

    [Fact]
    public void PatternsACutLinearlyAndChecksInstanceCounts()
    {
        var b = new ModelBuilder();
        var baseFeats = new Feature[] { H.Sketch("S1", H.Rect(0, 0, 50, 10)), H.Extrude("E1", "S1", 5) };
        var r0 = b.Build(Req(baseFeats));
        var top = r0.Faces.First(f => f.Name == "E1:cap1");
        var s2 = H.Sketch("S2", H.Circle(5, 5, 2), PlaneRef.OfFace(RefOf(top)));
        var cutF = H.Extrude("E2", "S2", 5, e => { e.Cut = true; e.End = "throughAll"; });
        LinearPatternFeature Pat(double spacing, double count = 3) => new()
        {
            Id = "P1", Name = "P1", Seeds = new() { "E2" },
            Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = spacing, Count = count, Flip = false },
            Dir2 = null,
        };
        var r1 = b.Build(Req(new Feature[] { baseFeats[0], baseFeats[1], s2, cutF, Pat(10) }));
        Assert.All(r1.Status, s => Assert.True(s.Ok));
        H.CloseTo(50 * 10 * 5 - 3 * Math.PI * 4 * 5, Volume(b), 2);
        // Zero spacing is refused; one instance alone is refused; too many is refused.
        Assert.Equal("Direction 1 spacing must not be zero", b.Build(Req(new Feature[] { baseFeats[0], baseFeats[1], s2, cutF, Pat(0) })).Status[4].Error);
        Assert.Equal("The pattern has only the original. Set 2 or more instances.", b.Build(Req(new Feature[] { baseFeats[0], baseFeats[1], s2, cutF, Pat(10, 1) })).Status[4].Error);
        Assert.Equal("Too many instances (maximum 2000)", b.Build(Req(new Feature[] { baseFeats[0], baseFeats[1], s2, cutF, new LinearPatternFeature { Id = "P2", Name = "P2", Seeds = new() { "E2" }, Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 10, Count = 3 }, Dir2 = new PatternDir { Ref = AxisRef.OfBase("z"), Spacing = 10, Count = 1000 } } })).Status[4].Error);
        // The seed feature comes after this feature in the tree.
        var later = new LinearPatternFeature { Id = "P1", Name = "P1", Seeds = new() { "E9" }, Dir1 = new PatternDir { Ref = AxisRef.OfBase("x"), Spacing = 10, Count = 2 } };
        Assert.Equal("Select features to pattern", b.Build(Req(new Feature[] { baseFeats[0], baseFeats[1], s2, cutF, new LinearPatternFeature { Id = "P1", Name = "P1", Seeds = new(), Dir1 = later.Dir1 } })).Status[4].Error);
    }

    [Fact]
    public void CircularPatternRotatesCopiesAndRejectsStackedInstances()
    {
        var b = new ModelBuilder();
        var feats = new Feature[]
        {
            H.Sketch("S1", H.Rect(-25, -25, -15, -15)),
            H.Extrude("E1", "S1", 10),
            H.Sketch("S2", H.Circle(10, 0, 2)),
            H.Extrude("E2", "S2", 5),
            new CircularPatternFeature { Id = "P", Name = "P", Seeds = new() { "E2" }, Axis = AxisRef.OfBase("z"), Angle = 360, Count = 4, Equal = true, Flip = false },
        };
        var res = b.Build(Req(feats));
        Assert.All(res.Status, s => Assert.True(s.Ok));
        H.CloseTo(10 * 10 * 10 + 4 * Math.PI * 4 * 5, Volume(b), 2);
        // Every instance stacked on the seed: angle 0.
        var stacked = new Feature[]
        {
            feats[0], feats[1], feats[2], feats[3],
            new CircularPatternFeature { Id = "P", Name = "P", Seeds = new() { "E2" }, Axis = AxisRef.OfBase("z"), Angle = 0, Count = 4, Equal = false, Flip = false },
        };
        Assert.Equal("Pattern instances fall on top of each other. Check the angle.", b.Build(Req(stacked)).Status[4].Error);
    }

    [Fact]
    public void MirrorsTheBodyWithOutwardNormals()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(
            H.Sketch("S1", H.Rect(5, 0, 15, 10)),
            H.Extrude("E1", "S1", 10),
            new MirrorFeature { Id = "M1", Name = "M1", Seeds = new(), Plane = PlaneRef.OfBase(BasePlane.right) }));
        Assert.All(res.Status, s => Assert.True(s.Ok));
        Assert.Equal(12, res.Faces.Count);
        H.CloseTo(2000, Volume(b), 3);
        foreach (var f in res.Faces)
        {
            var c = new Vec3(Math.Sign(f.Center.X) * 10, 5, 5);
            var outv = Vec.Dot(f.Normal!.Value, Vec.Sub(f.Center, c));
            Assert.True(outv > 0, f.Name);
        }
    }

    [Fact]
    public void LoftsAndSweepsProfilesWithAnInnerLoopAsHollowSolids()
    {
        var plane = new PlaneFeature { Id = "PL", Name = "PL", Ref = PlaneRef.OfBase(BasePlane.front), Offset = 20, Flip = false };
        var loft = new LoftFeature { Id = "LO", Name = "LO", Profiles = new() { "S1", "S2" }, Cut = false, Ruled = true };
        List<SkEntity> Ring()
        {
            var ents = new List<SkEntity>();
            ents.AddRange(H.Rect(-10, -10, 10, 10));
            ents.AddRange(H.Circle(0, 0, 4));
            return ents;
        }
        var b = new ModelBuilder();
        var hollow = b.Build(Req(H.Sketch("S1", Ring()), plane, H.Sketch("S2", Ring(), PlaneRef.OfFeature("PL")), loft));
        Assert.True(hollow.Status[3].Ok);
        Assert.Equal("LO", hollow.Status[3].Id);
        H.CloseTo((400 - Math.PI * 16) * 20, Volume(b), 0);
        // Contours that cannot be lofted are reported, not silently dropped.
        var extraEnts = new List<SkEntity>();
        extraEnts.AddRange(H.Rect(-10, -10, 10, 10));
        extraEnts.AddRange(H.Rect(20, 0, 25, 5));
        var extra = b.Build(Req(H.Sketch("S1", extraEnts), plane, H.Sketch("S2", H.Rect(-10, -10, 10, 10), PlaneRef.OfFeature("PL")), loft));
        Assert.True(extra.Status[3].Ok);
        Assert.Matches("first closed contour", extra.Status[3].Warning);
        // Profiles in one plane, and a path that is the profile's own sketch, say so.
        var flat = b.Build(Req(H.Sketch("S1", H.Rect(-10, -10, 10, 10)), H.Sketch("S2", H.Circle(30, 0, 5)), new LoftFeature { Id = "LO", Name = "LO", Profiles = new() { "S1", "S2" } }));
        Assert.Equal("The profiles S1 and S2 lie in the same plane. Sketch each profile on its own plane.", flat.Status[2].Error);
        var self = b.Build(Req(H.Sketch("S1", H.Rect(-10, -10, 10, 10)), new SweepFeature { Id = "SW", Name = "SW", Profile = "S1", Path = "S1" }));
        Assert.Equal("The profile and the path are the same sketch. Draw the path in a sketch of its own.", self.Status[1].Error);
        // A tube profile sweeps into a pipe.
        var path = H.Sketch("PA", new List<SkEntity>
        {
            new SkPoint { Id = "a", X = 0, Y = 0 },
            new SkPoint { Id = "b", X = -30, Y = 0 },
            new SkLine { Id = "l", A = "a", B = "b" },
        }, PlaneRef.OfBase(BasePlane.right));
        var pipeEnts = new List<SkEntity>();
        pipeEnts.AddRange(H.Circle(0, 0, 3));
        pipeEnts.AddRange(H.Circle(0, 0, 2));
        var pipe = b.Build(Req(H.Sketch("SP", pipeEnts), path, new SweepFeature { Id = "SW", Name = "SW", Profile = "SP", Path = "PA" }));
        Assert.True(pipe.Status[2].Ok);
        H.CloseTo(Math.PI * (9 - 4) * 30, Volume(b), 1);
    }

    [Fact]
    public void SweepsAlongPathSegmentsDrawnInAnyOrder()
    {
        SkPoint P(string id, double x, double y) => new() { Id = id, X = x, Y = y };
        SkLine L(string id, string a, string b) => new() { Id = id, A = a, B = b };
        SweepFeature Sweep() => new() { Id = "SW", Name = "SW", Profile = "SP", Path = "PA", Cut = false };
        var right = PlaneRef.OfBase(BasePlane.right);
        // Right plane: sketch x is world -Z, so the path leaves the profile along its normal.
        foreach (var lines in new[]
        {
            new[] { L("l1", "a", "b"), L("l2", "b", "c"), L("l3", "c", "d") },
            new[] { L("l1", "a", "b"), L("l3", "d", "c"), L("l2", "c", "b") },
        })
        {
            var b = new ModelBuilder();
            var pathEnts = new List<SkEntity> { P("a", 0, 0), P("b", -20, 0), P("c", -20, 20), P("d", -40, 20) };
            pathEnts.AddRange(lines);
            var res = b.Build(Req(H.Sketch("SP", H.Circle(0, 0, 2)), H.Sketch("PA", pathEnts, right), Sweep()));
            Assert.True(res.Status[2].Ok);
            H.CloseTo(Math.PI * 4 * 60, Volume(b), 0);
        }
        // A sweep that lies in the profile plane has no volume: an error, not an empty solid.
        var flatB = new ModelBuilder();
        var flat = flatB.Build(Req(H.Sketch("SP", H.Circle(0, 0, 2)), H.Sketch("PA", new List<SkEntity> { P("a", 0, 0), P("b", 0, 20), L("l1", "a", "b") }, right), Sweep()));
        Assert.False(flat.Status[2].Ok);
        // Branching paths are rejected.
        var branchEnts = new List<SkEntity> { P("a", 0, 0), P("b", -20, 0), P("c", -20, 20), P("d", -40, 20), P("e", -20, -20), L("l1", "a", "b"), L("l2", "b", "c"), L("l4", "b", "e") };
        var branch = flatB.Build(Req(H.Sketch("SP", H.Circle(0, 0, 2)), H.Sketch("PA", branchEnts, right), Sweep()));
        Assert.Matches("connected chain", branch.Status[2].Error);
    }

    [Fact]
    public void DraftsSelectedFacesAndKeepsTheirNames()
    {
        var b = new ModelBuilder();
        Feature[] Base() => new Feature[] { H.Sketch("S1", H.Rect(-10, -10, 10, 10, "r")), H.Extrude("E1", "S1", 10) };
        var r0 = b.Build(Req(Base()));
        FaceRef Side(string n) => RefOf(r0.Faces.First(x => x.Name == $"E1:side:{n}"));
        DraftFeature Draft(params FaceRef[] faces) => new() { Id = "D1", Name = "D1", Faces = faces.ToList(), Neutral = PlaneRef.OfBase(BasePlane.front), Angle = 5, Flip = false };
        var r1 = b.Build(Req(Base().Append(Draft(Side("rl1"))).ToArray()));
        Assert.True(r1.Status[2].Ok);
        var edge = r1.Edges.First(e => e.Name.Contains("D1:") && e.Name.Contains("E1:cap1"));
        Assert.True(edge.Mid.X > 9);
        // Drafting a face that comes first in the body must not hand its name to another face.
        var r2 = b.Build(Req(Base().Append(Draft(Side("rl0"), Side("rl1"))).ToArray()));
        Assert.True(r2.Status[2].Ok);
        var same = r2.Edges.First(e => e.Name == edge.Name);
        H.CloseTo(edge.Mid.X, same.Mid.X, 6);
        Assert.Equal(2, r2.Faces.Count(f => f.Name.StartsWith("D1:")));
        // A draft angle of 0 changes nothing, and says so.
        var zero = b.Build(Req(Base().Append(new DraftFeature { Id = "D1", Name = "D1", Faces = new() { Side("rl1") }, Neutral = PlaneRef.OfBase(BasePlane.front), Angle = 0 }).ToArray()));
        Assert.True(zero.Status[2].Ok);
        Assert.Equal("A draft angle of 0 degrees changes nothing. Enter an angle.", zero.Status[2].Warning);
    }

    [Fact]
    public void ComputesMassPropertiesMeasuresAndExportsStep()
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 30, 20)), H.Extrude("E1", "S1", 10)));
        var mp = b.MassProperties()!;
        Assert.True(mp.Solid);
        H.CloseTo(6000, mp.Volume, 3);
        H.CloseTo(2200, mp.Area, 2);
        H.CloseTo(15, mp.Center.X, 6);
        H.CloseTo(10, mp.Center.Y, 6);
        H.CloseTo(5, mp.Center.Z, 6);
        // Box principal moments: m/12 * (b^2 + c^2) for each axis, ascending.
        H.CloseTo(250000, mp.Principal.Moments.X, -2);
        H.CloseTo(500000, mp.Principal.Moments.Y, -2);
        H.CloseTo(650000, mp.Principal.Moments.Z, -2);
        // Face to face distance across the box.
        var cap0 = res.Faces.FindIndex(f => f.Name == "E1:cap0");
        var cap1 = res.Faces.FindIndex(f => f.Name == "E1:cap1");
        var m = b.Measure(MeasureTarget.Face(cap0), MeasureTarget.Face(cap1));
        H.CloseTo(10, m.Distance, 6);
        // Mesh carries a face and an edge for every vertex of the box.
        var mesh = res.Mesh!;
        Assert.Equal(mesh.Positions.Length / 3, mesh.VertexFace.Length);
        Assert.Equal(mesh.EdgePositions.Length / 3, mesh.EdgeIds.Length);
        Assert.True(mesh.Positions.Length > 0);
        Assert.True(mesh.EdgeIds.Length > 0);
        Assert.Equal(8, mesh.Vertices.Length / 3);
        // STEP export and import round trip.
        var step = b.ExportStep("box");
        var text = System.Text.Encoding.UTF8.GetString(step);
        Assert.Contains("ISO-10303-21", text);
        var imported = new ModelBuilder();
        var req = new BuildRequest
        {
            Features = new() { new ImportFeature { Id = "I1", Name = "I1", Format = "step", Blob = "b1", FileName = "box.step" } },
            UpTo = 1, Quality = 0, Blobs = new() { ["b1"] = text },
        };
        var r = imported.Build(req);
        Assert.True(r.Status[0].Ok);
        H.CloseTo(6000, Volume(imported), 2);
    }

    [Fact]
    public void ReportsInvalidValuesAndMissingReferences()
    {
        var b = new ModelBuilder();
        var bad = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 0)));
        Assert.False(bad.Status[1].Ok);
        Assert.Equal("Depth must be greater than zero", bad.Status[1].Error);
        // An expression that does not parse.
        var expr = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10, e => e.Depth = "=nope *")));
        Assert.False(expr.Status[1].Ok);
        Assert.Matches("invalid value", expr.Status[1].Error);
        // A feature whose values could not be evaluated fails without building.
        var req = Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10));
        req.Invalid = new() { ["E1"] = "Depth has an invalid value" };
        var inv = b.Build(req);
        Assert.False(inv.Status[1].Ok);
        Assert.Equal("Depth has an invalid value", inv.Status[1].Error);
        // A reference to a sketch that does not exist.
        var missing = b.Build(Req(H.Extrude("E1", "nope", 10)));
        Assert.Equal("The profile sketch no longer exists", missing.Status[0].Error);
        // Selecting contours that are not in the sketch.
        var lostPicks = b.Build(Req(H.Sketch("S1", H.Rect(0, 0, 10, 10)), H.Extrude("E1", "S1", 10, e => e.Contours = new() { new Vec2(100, 100) })));
        Assert.False(lostPicks.Status[1].Ok);
        Assert.Matches("selected regions", lostPicks.Status[1].Error);
    }
}
