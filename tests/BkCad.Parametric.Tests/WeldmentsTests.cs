// Ported from reference/everything/src/parametric/tests/weldments.test.ts (AGPL-3.0-only).
// Weldments on the real OpenCascade kernel: structural members, corner
// treatments, trimming, end caps, gussets and the cut list.

using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class WeldmentsTests
{
    private static double Volume(ModelBuilder b) => b.MassProperties()!.Volume;
    private static bool IsValidBody(ModelBuilder b) => Occ.IsValid(b.Current.Body!);
    private static double Area(string type, string size, string standard = "iso") =>
        WeldmentProfiles.SectionProps(WeldmentProfiles.ProfileShapeOf(type, WeldmentProfiles.FindProfile(standard, type, size)!.Dims)).Area;

    /// <summary>A rectangle's four lines as segments ("r" prefixed ids: rl0 bottom, rl1 right, rl2 top, rl3 left).</summary>
    private static List<SegmentRef> RectSegs(string sk) => Enumerable.Range(0, 4).Select(i => new SegmentRef { Sketch = sk, Entity = $"rl{i}" }).ToList();

    private static List<SegmentRef> Seg(string sk, params string[] ents) => ents.Select(e => new SegmentRef { Sketch = sk, Entity = e }).ToList();

    private static StructuralMemberFeature Member(string id, List<List<SegmentRef>> groups, Action<StructuralMemberFeature>? extra = null)
    {
        var f = Weldments.NewStructuralMember(id, id, groups);
        extra?.Invoke(f);
        return f;
    }

    private static List<SkEntity> Line(string id, (double X, double Y) a, (double X, double Y) b) => new()
    {
        new SkPoint { Id = $"{id}a", X = a.X, Y = a.Y },
        new SkPoint { Id = $"{id}b", X = b.X, Y = b.Y },
        new SkLine { Id = id, A = $"{id}a", B = $"{id}b" },
    };

    private static BuildRequest Req(params Feature[] features)
    {
        var list = features.ToList();
        return new BuildRequest { Features = list, UpTo = list.Count, Blobs = new(), Quality = 0 };
    }

    private static (ModelBuilder B, BuildResult Res) BuildReq(params Feature[] features)
    {
        var b = new ModelBuilder();
        var res = b.Build(Req(features));
        return (b, res);
    }

    private static FaceRef FaceRefOf(FaceInfo f) => new()
    {
        Name = f.Name, Sig = new FaceSig { Type = f.Type, C = f.Center, N = f.Normal, Area = f.Area },
    };

    private static EdgeRef EdgeRefOf(EdgeInfo e) => new() { Name = e.Name, Sig = new EdgeSig { Type = e.Type, M = e.Mid, Len = e.Length } };

    private static MemberRef MRef(string feature, string member) => new() { Feature = feature, Member = member };

    private static void AllOk(BuildResult res) => Assert.True(res.Status.All(s => s.Ok), string.Join(" | ", res.Status.Select(s => s.Error ?? "")));

    private static void AllOkNoWarning(BuildResult res) => Assert.True(res.Status.All(s => s.Ok && s.Warning == null), string.Join(" | ", res.Status.Select(s => s.Error ?? s.Warning ?? "")));

    // ---- structural members ----

    [Fact]
    public void BuildsMiteredRectangularFrameOfSquareTube()
    {
        var (b, res) = BuildReq(H.Sketch("S1", H.Rect(0, 0, 200, 100, "r")), Member("M1", new() { RectSegs("S1") }));
        AllOkNoWarning(res);
        var A = Area("squareTube", "40x40x3");
        // EN 10219-2: 40 x 40 x 3 has 4.21 cm2.
        H.CloseTo(420.8, A, 0);
        // A miter plane passes through the corner point, so each member holds the
        // profile area times its centreline length.
        H.CloseTo(A * 600, Volume(b), 0);
        Assert.True(IsValidBody(b));
        var ms = res.Weldments!;
        Assert.Equal(4, ms.Count);
        var lengths = ms.Select(m => m.Length).OrderBy(x => x).ToList();
        // Long point to long point: the centreline plus half the tube each end.
        H.CloseTo(140, lengths[0], 6);
        H.CloseTo(140, lengths[1], 6);
        H.CloseTo(240, lengths[2], 6);
        H.CloseTo(240, lengths[3], 6);
        foreach (var m in ms)
        {
            H.CloseTo(45, m.Angle1, 6);
            H.CloseTo(45, m.Angle2, 6);
            H.CloseTo(A * (m.Length - 40), m.Volume, 0);
            Assert.Equal("SQ TUBE 40 x 40 x 3", m.Desc);
        }
        // Faces are named after the member they belong to.
        Assert.Contains(res.Faces, f => f.Name.StartsWith("M1:S1/rl0:"));
    }

    [Fact]
    public void LeavesAGapBetweenMiteredEnds()
    {
        var (b, res) = BuildReq(H.Sketch("S1", H.Rect(0, 0, 200, 200, "r")), Member("M1", new() { RectSegs("S1") }, f => f.Gap = 2));
        AllOk(res);
        var A = Area("squareTube", "40x40x3");
        // Each end is set back 1 mm along the miter normal: sqrt(2) mm along the member.
        H.CloseTo(A * (800 - 8 * Math.Sqrt(2)), Volume(b), 0);
        foreach (var m in res.Weldments!) H.CloseTo(240 - 2 * Math.Sqrt(2), m.Length, 6);
    }

    [Fact]
    public void ButtsMembersAtCorners()
    {
        foreach (var corner in new[] { "butt1", "butt2" })
        {
            var (b, res) = BuildReq(H.Sketch("S1", H.Rect(0, 0, 200, 200, "r")), Member("M1", new() { RectSegs("S1") }, f => f.Corner = corner));
            AllOk(res);
            var A = Area("squareTube", "40x40x3");
            // Each member runs through one corner and is trimmed at the other: all four are 200 long, square cut.
            foreach (var m in res.Weldments!)
            {
                H.CloseTo(200, m.Length, 6);
                Assert.Equal(0, m.Angle1);
                Assert.Equal(0, m.Angle2);
            }
            H.CloseTo(A * 800, Volume(b), 0);
            Assert.True(IsValidBody(b));
        }
    }

    [Fact]
    public void JoinsMembersThatAreNearlyInLineOnThePlaneBetweenThem()
    {
        // Two lines drawn as one straight run, 0.1 degrees off.
        var turn = 0.1 * Math.PI / 180;
        var ents = Line("a", (0, 0), (200, 0)).Concat(Line("b", (200, 0), (200 + 200 * Math.Cos(turn), 200 * Math.Sin(turn)))).ToList();
        var A = Area("squareTube", "40x40x3");
        foreach (var corner in new[] { "butt1", "butt2" })
        {
            var (b, res) = BuildReq(H.Sketch("S1", ents.ToList()), Member("M1", new() { Seg("S1", "a", "b") }, f => f.Corner = corner));
            AllOk(res);
            // Not a 23 m member running through, with the other cut along its length to a sliver.
            foreach (var m in res.Weldments!)
            {
                H.CloseTo(200, m.Length, 1);
                H.CloseTo(A * 200, m.Volume, 0);
            }
            H.CloseTo(A * 400, Volume(b), 0);
        }
        // The same between groups: the later member is not cut to a sliver along the earlier one's side.
        var grouped = BuildReq(H.Sketch("S1", ents.ToList()), Member("M1", new() { Seg("S1", "a"), Seg("S1", "b") }));
        AllOk(grouped.Res);
        foreach (var m in grouped.Res.Weldments!) H.CloseTo(200, m.Length, 1);
        H.CloseTo(A * 400, Volume(grouped.B), 0);
        // Off straight by less than the kernel's angle for merging faces, the members run exactly in line: a valid body.
        foreach (var off in new[] { 0.03, 0.01, 0.001 })
        {
            var t = off * Math.PI / 180;
            var kink = Line("a", (0, 0), (200, 0)).Concat(Line("b", (200, 0), (200 + 200 * Math.Cos(t), 200 * Math.Sin(t)))).ToList();
            foreach (var corner in new[] { "miter", "butt1" })
            {
                foreach (var groups in new List<List<SegmentRef>>[] { new() { Seg("S1", "a", "b") }, new() { Seg("S1", "a"), Seg("S1", "b") } })
                {
                    var k = BuildReq(H.Sketch("S1", kink.ToList()), Member("M1", groups, f => f.Corner = corner));
                    AllOkNoWarning(k.Res);
                    Assert.True(IsValidBody(k.B));
                    foreach (var m in k.Res.Weldments!) H.CloseTo(200, m.Length, 3);
                }
            }
        }
        // A sharp corner folding nearly back on itself is still butted, not mitred.
        var back = Line("a", (0, 0), (200, 0)).Concat(Line("b", (200, 0), (200 - 200 * Math.Cos(turn * 30), 200 * Math.Sin(turn * 30)))).ToList();
        var r = BuildReq(H.Sketch("S1", back), Member("M1", new() { Seg("S1", "a", "b") }, f => f.Corner = "butt1"));
        AllOk(r.Res);
        Assert.Equal(new double[] { 0, 87 }, r.Res.Weldments!.Select(m => Math.Round(m.Angle1 + m.Angle2)).ToArray());
    }

    [Fact]
    public void TrimsLaterGroupsToEarlierOnesAndExtendsTheEarlierMemberOverAJoint()
    {
        // A T: a horizontal rail, and a post from below ending on the rail's centreline.
        var ents = Line("h", (-100, 0), (100, 0)).Concat(Line("v", (0, -150), (0, 0))).ToList();
        var (b, res) = BuildReq(H.Sketch("S1", ents), Member("M1", new() { Seg("S1", "h"), Seg("S1", "v") }));
        AllOk(res);
        var A = Area("squareTube", "40x40x3");
        var post = res.Weldments!.First(m => m.Member == "S1/v");
        H.CloseTo(130, post.Length, 6);
        H.CloseTo(A * (200 + 130), Volume(b), 0);
        // An L of two groups: the first member is extended to cover the second.
        var l = Line("h", (0, 0), (100, 0)).Concat(Line("v", (0, -100), (0, 0))).ToList();
        var r2 = BuildReq(H.Sketch("S1", l), Member("M1", new() { Seg("S1", "h"), Seg("S1", "v") }));
        var ws = r2.Res.Weldments!;
        H.CloseTo(120, ws.First(m => m.Member == "S1/h").Length, 6);
        H.CloseTo(80, ws.First(m => m.Member == "S1/v").Length, 6);
        H.CloseTo(A * 200, Volume(r2.B), 0);
    }

    [Fact]
    public void JoinsMembersOfDifferentSketches()
    {
        // Top frame on the Top plane (y = 0), a leg on the Front plane down from a corner.
        var top = H.Sketch("S1", H.Rect(0, 0, 400, 300, "r"), PlaneRef.OfBase(BasePlane.top));
        var legs = H.Sketch("S2", Line("leg", (0, -500), (0, 0)));
        var (b, res) = BuildReq(top, legs, Member("M1", new() { RectSegs("S1"), Seg("S2", "leg") }));
        AllOk(res);
        var leg = res.Weldments!.First(m => m.Member == "S2/leg");
        // The leg stops at the underside of the frame.
        H.CloseTo(480, leg.Length, 6);
        Assert.True(IsValidBody(b));
    }

    [Fact]
    public void PlacesAndTurnsTheProfileByItsPiercePoint()
    {
        // An angle along x with its heel on the line: all material on one side.
        var ents = Line("h", (0, 0), (100, 0));
        StructuralMemberFeature Ang(Action<StructuralMemberFeature>? extra = null) => Member("M1", new() { Seg("S1", "h") }, f =>
        {
            f.Profile = "angle";
            f.Size = "50x50x5";
            f.Pierce = "bl";
            extra?.Invoke(f);
        });
        var res = BuildReq(H.Sketch("S1", ents), Ang()).Res;
        Assert.True(res.Status[1].Ok);
        var bb = res.Bbox!;
        H.CloseTo(0, bb.Min.X, 6);
        H.CloseTo(100, bb.Max.X, 6);
        // Profile x runs along U = sketch normal x direction = +y, profile y along the sketch normal (+z).
        H.CloseTo(0, bb.Min.Y, 4);
        H.CloseTo(50, bb.Max.Y, 4);
        H.CloseTo(0, bb.Min.Z, 4);
        H.CloseTo(50, bb.Max.Z, 4);
        var turned = BuildReq(H.Sketch("S1", ents), Ang(f => f.Rotation = 90));
        H.CloseTo(-50, turned.Res.Bbox!.Min.Y, 4);
        var mirrored = BuildReq(H.Sketch("S1", ents), Ang(f => f.Mirror = true));
        H.CloseTo(-50, mirrored.Res.Bbox!.Min.Y, 4);
    }

    [Fact]
    public void SweepsMembersAlongArcsAndFollowsSketchEdits()
    {
        List<SkEntity> Arc(double rx) => new()
        {
            new SkPoint { Id = "c", X = 0, Y = 0 }, new SkPoint { Id = "a", X = rx, Y = 0 }, new SkPoint { Id = "b", X = -rx, Y = 0 },
            new SkArc { Id = "arc", C = "c", A = "a", B = "b" },
        };
        var f = Member("M1", new() { Seg("S1", "arc") }, m => { m.Profile = "pipe"; m.Size = "48.3x3.2"; });
        var (b, res) = BuildReq(H.Sketch("S1", Arc(100)), f);
        Assert.True(res.Status[1].Ok);
        var A = Area("pipe", "48.3x3.2");
        H.CloseTo(453.4, A, 0);
        H.CloseTo(A * Math.PI * 100, Volume(b), 0);
        H.CloseTo(Math.PI * 100, res.Weldments![0].Length, 4);
        Assert.True(res.Weldments![0].Curved);
        H.CloseTo(100, res.Weldments![0].Radius!.Value, 9);
        // Moving a sketch point moves the member.
        var r2 = b.Build(Req(H.Sketch("S1", Arc(150)), f));
        H.CloseTo(Math.PI * 150, r2.Weldments![0].Length, 4);
    }

    [Fact]
    public void RunsRoundASlotOfLinesAndTangentArcsAndMitresAnArcMeetingALineAtAnAngle()
    {
        // A slot: two 200 lines joined by half circles of radius 50.
        var slot = new List<SkEntity>
        {
            new SkPoint { Id = "a", X = 0, Y = 0 }, new SkPoint { Id = "b", X = 200, Y = 0 }, new SkPoint { Id = "c", X = 200, Y = 100 }, new SkPoint { Id = "d", X = 0, Y = 100 },
            new SkPoint { Id = "c1", X = 200, Y = 50 }, new SkPoint { Id = "c2", X = 0, Y = 50 },
            new SkLine { Id = "l1", A = "a", B = "b" }, new SkArc { Id = "r1", C = "c1", A = "b", B = "c" },
            new SkLine { Id = "l2", A = "c", B = "d" }, new SkArc { Id = "r2", C = "c2", A = "d", B = "a" },
        };
        var segs = Seg("S1", "l1", "r1", "l2", "r2");
        var (b, res) = BuildReq(H.Sketch("S1", slot), Member("M1", new() { segs }, f => { f.Profile = "pipe"; f.Size = "33.7x2.6"; }));
        AllOk(res);
        var A = Area("pipe", "33.7x2.6");
        H.CloseTo(A * (400 + 100 * Math.PI), Volume(b), 0);
        Assert.True(IsValidBody(b));
        foreach (var m in res.Weldments!)
        {
            Assert.Equal(0, m.Angle1);
            Assert.Equal(0, m.Angle2);
        }
        // A quarter arc meeting a line at a right angle: the miter cuts the arc's end.
        List<SkEntity> Bend(double ex, double ey) => new()
        {
            new SkPoint { Id = "o", X = 0, Y = 0 }, new SkPoint { Id = "p", X = 100, Y = 0 }, new SkPoint { Id = "q", X = 0, Y = 100 }, new SkPoint { Id = "e", X = ex, Y = ey },
            new SkArc { Id = "arc", C = "o", A = "p", B = "q" }, new SkLine { Id = "ln", A = "p", B = "e" },
        };
        StructuralMemberFeature BendMember() => Member("M1", new() { Seg("S1", "arc", "ln") }, f => { f.Profile = "roundBar"; f.Size = "20"; });
        var r2 = BuildReq(H.Sketch("S1", Bend(100, -100)), BendMember());
        AllOk(r2.Res);
        Assert.True(IsValidBody(r2.B));
        // The line arrives along -y and the arc leaves along +y: they run in line, cut square.
        H.CloseTo(Math.PI * 100 * (100 + 50 * Math.PI), Volume(r2.B), 0);
        // At a right angle (a line along x), the arc and the line are mitred.
        var r3 = BuildReq(H.Sketch("S1", Bend(200, 0)), BendMember());
        AllOk(r3.Res);
        Assert.True(IsValidBody(r3.B));
        var ln = r3.Res.Weldments!.First(m => m.Member == "S1/ln");
        var ar = r3.Res.Weldments!.First(m => m.Member == "S1/arc");
        H.CloseTo(110, ln.Length, 6);
        H.CloseTo(45, ln.Angle1 + ln.Angle2, 6);
        H.CloseTo(45, ar.Angle1 + ar.Angle2, 6);
    }

    [Fact]
    public void ReportsClearErrors()
    {
        var r1 = BuildReq(H.Sketch("S1", H.Rect(0, 0, 100, 100, "r")), Member("M1", new()));
        Assert.False(r1.Res.Status[1].Ok);
        Assert.Matches("Select sketch lines or arcs", r1.Res.Status[1].Error!);
        var r2 = BuildReq(H.Sketch("S1", H.Rect(0, 0, 100, 100, "r")), Member("M1", new() { RectSegs("S1") }, f => f.Size = "nope"));
        Assert.Matches("profile", r2.Res.Status[1].Error!);
        var r3 = BuildReq(
            H.Sketch("S1", H.Rect(0, 0, 100, 100, "r").Concat(Line("d", (0, 0), (100, 100))).ToList()),
            Member("M1", new() { RectSegs("S1").Concat(Seg("S1", "d")).ToList() }));
        Assert.Matches("Three or more members", r3.Res.Status[1].Error!);
        var r4 = BuildReq(H.Sketch("S1", H.Rect(0, 0, 100, 100, "r")), Member("M1", new() { Seg("S1", "gone") }));
        Assert.Matches("no longer in", r4.Res.Status[1].Error!);
        var r5 = BuildReq(Member("M1", new() { Seg("S9", "x") }));
        Assert.Matches("layout sketch", r5.Res.Status[0].Error!);
        List<SkEntity> Arc(double rx) => new()
        {
            new SkPoint { Id = "c", X = 0, Y = 0 }, new SkPoint { Id = "a", X = rx, Y = 0 }, new SkPoint { Id = "b", X = -rx, Y = 0 },
            new SkArc { Id = "arc", C = "c", A = "a", B = "b" },
        };
        var r6 = BuildReq(H.Sketch("S1", Arc(10)), Member("M1", new() { Seg("S1", "arc") }, f => f.Size = "40x40x3"));
        Assert.Matches("does not fit inside the arc", r6.Res.Status[1].Error!);
        // Among several members, the message says which one.
        var r7 = BuildReq(
            H.Sketch("S1", Line("l", (0, 0), (100, 0)).Concat(Arc(10)).ToList()),
            Member("M1", new() { Seg("S1", "l"), Seg("S1", "arc") }));
        Assert.Matches("^Arc 1 of S1: The profile does not fit inside the arc", r7.Res.Status[1].Error!);
    }

    [Fact]
    public void ExplainsDamagedOrHandEditedMembersInsteadOfCrashing()
    {
        string? Bad(Action<StructuralMemberFeature> extra)
        {
            var s1 = H.Sketch("S1", H.Rect(0, 0, 100, 100, "r"));
            return BuildReq(s1, Member("M1", new() { RectSegs("S1") }, extra)).Res.Status[1].Error;
        }
        Assert.Matches("Select a profile", Bad(f => f.Profile = "zzz")!);
        Assert.Matches("Select a profile", Bad(f => f.Standard = "din")!);
        Assert.Matches("Select sketch lines or arcs", Bad(f => f.Groups = new() { new MemberGroup { Segments = new() } })!);
        Assert.Matches("Rotation angle has an invalid value", Bad(f => f.Rotation = "abc")!);
        Assert.Matches("Gap between groups has an invalid value", Bad(f => f.Gap2 = "abc")!);
        // A huge list of segments that are gone, or of the same ones again, fails at once.
        Assert.Matches("no longer in S1", Bad(f => f.Groups = new()
        {
            new MemberGroup { Segments = Enumerable.Range(0, 100000).Select(i => new SegmentRef { Sketch = "S1", Entity = $"e{i}" }).ToList() },
        })!);
        Assert.Matches("selected twice", Bad(f => f.Groups = Enumerable.Range(0, 20000).Select(_ => new MemberGroup { Segments = RectSegs("S1") }).ToList())!);
    }

    // ---- trim/extend ----

    // A plate on the Top plane, 10 thick (y 0..10), and a post on the Front plane.
    private static Feature[] Plate() => new Feature[]
    {
        H.Sketch("P", H.Rect(-100, -100, 100, 100), PlaneRef.OfBase(BasePlane.top)),
        H.Extrude("E1", "P", 10),
    };

    [Fact]
    public void TrimsAMemberToAPlanarFace()
    {
        var post = H.Sketch("S1", Line("v", (0, -50), (0, 100)));
        var pre = BuildReq(Plate().Concat(new Feature[] { post, Member("M1", new() { Seg("S1", "v") }) }).ToArray());
        var top = pre.Res.Faces.First(f => f.Name == "E1:cap1");
        var t = Weldments.NewTrimExtend("T1", "T1");
        t.Members.Add(MRef("M1", "S1/v"));
        t.Faces.Add(FaceRefOf(top));
        var (b, res) = BuildReq(Plate().Concat(new Feature[] { post, Member("M1", new() { Seg("S1", "v") }), t }).ToArray());
        AllOkNoWarning(res);
        var A = Area("squareTube", "40x40x3");
        H.CloseTo(90, res.Weldments![0].Length, 6);
        // The plate is left whole, and the post stands on it.
        H.CloseTo(200 * 200 * 10 + A * 90, Volume(b), 0);
        Assert.True(IsValidBody(b));
    }

    [Fact]
    public void ExtendsAMemberToAFaceOnlyWhenAllowed()
    {
        var post = H.Sketch("S1", Line("v", (0, 30), (0, 100)));
        var pre = BuildReq(Plate().Concat(new Feature[] { post, Member("M1", new() { Seg("S1", "v") }) }).ToArray());
        var top = pre.Res.Faces.First(f => f.Name == "E1:cap1");
        TrimExtendFeature Trim(bool allow)
        {
            var t = Weldments.NewTrimExtend("T1", "T1");
            t.Members.Add(MRef("M1", "S1/v"));
            t.Faces.Add(FaceRefOf(top));
            t.AllowExtension = allow;
            return t;
        }
        var (b, res) = BuildReq(Plate().Concat(new Feature[] { post, Member("M1", new() { Seg("S1", "v") }), Trim(true) }).ToArray());
        Assert.True(res.Status[4].Ok);
        H.CloseTo(90, res.Weldments![0].Length, 6);
        H.CloseTo(200 * 200 * 10 + Area("squareTube", "40x40x3") * 90, Volume(b), 0);
        var r2 = BuildReq(Plate().Concat(new Feature[] { post, Member("M1", new() { Seg("S1", "v") }), Trim(false) }).ToArray());
        Assert.Matches("Allow extension", r2.Res.Status[4].Warning!);
        H.CloseTo(70, r2.Res.Weldments![0].Length, 6);
    }

    [Fact]
    public void KeepsWhatFeaturesBuiltAfterTheMemberDid()
    {
        var post = H.Sketch("S1", Line("v", (0, -50), (0, 100)));
        var m1 = Member("M1", new() { Seg("S1", "v") });
        var A = Area("squareTube", "40x40x3");
        // The plate is extruded after the member, round the post's foot.
        var pre = BuildReq(new Feature[] { post, m1 }.Concat(Plate()).ToArray());
        var top = pre.Res.Faces.First(f => f.Name == "E1:cap1");
        TrimExtendFeature Trim()
        {
            var t = Weldments.NewTrimExtend("T1", "T1");
            t.Members.Add(MRef("M1", "S1/v"));
            t.Faces.Add(FaceRefOf(top));
            return t;
        }
        var later = BuildReq(new Feature[] { post, m1 }.Concat(Plate()).Append(Trim()).ToArray());
        AllOk(later.Res);
        H.CloseTo(200 * 200 * 10 + A * 90, Volume(later.B), 0);
        // A hole drilled through the post before the trim is not filled again.
        var hole = new Feature[]
        {
            H.Sketch("H", H.Circle(0, 50, 10)),
            H.Extrude("C1", "H", 100, e => { e.Cut = true; e.End = "throughAll"; }),
        };
        var drilled = BuildReq(Plate().Concat(new Feature[] { post, m1 }).Concat(hole).ToArray());
        var trimmed = BuildReq(Plate().Concat(new Feature[] { post, m1 }).Concat(hole).Append(Trim()).ToArray());
        AllOk(trimmed.Res);
        // Only the 50 below the plate goes.
        H.CloseTo(Volume(drilled.B) - A * 50, Volume(trimmed.B), 0);
    }

    [Fact]
    public void LeavesNothingOfALaterMemberWhereATrimAlreadyTookItAway()
    {
        // Blocks give the planes x = 50 and y = 30 to trim to.
        var blocks = new Feature[]
        {
            H.Sketch("K", H.Rect(40, 200, 50, 220, "ka").Concat(H.Rect(200, 20, 220, 30, "kb")).ToList()),
            H.Extrude("EK", "K", 10),
        };
        var s1 = H.Sketch("S1", Line("h", (-100, 0), (100, 0)).Concat(Line("v", (80, -40), (80, 200))).ToList());
        var ms = new Feature[] { Member("MA", new() { Seg("S1", "h") }), Member("MB", new() { Seg("S1", "v") }) };
        var pre = BuildReq(blocks.Concat(new Feature[] { s1 }).Concat(ms).ToArray());
        var fx = pre.Res.Faces.First(f => f.Type == "plane" && Math.Abs(f.Normal!.Value.X - 1) < 1e-9 && Math.Abs(f.Center.X - 50) < 1e-6);
        var fy = pre.Res.Faces.First(f => f.Type == "plane" && Math.Abs(f.Normal!.Value.Y - 1) < 1e-9 && Math.Abs(f.Center.Y - 30) < 1e-6);
        // The post is cut off above the rail, then the rail is cut short of where the post crossed it.
        var t1 = Weldments.NewTrimExtend("T1", "T1");
        t1.Members.Add(MRef("MB", "S1/v"));
        t1.Faces.Add(FaceRefOf(fy));
        var t2 = Weldments.NewTrimExtend("T2", "T2");
        t2.Members.Add(MRef("MA", "S1/h"));
        t2.Faces.Add(FaceRefOf(fx));
        var (b, res) = BuildReq(blocks.Concat(new Feature[] { s1 }).Concat(ms).Concat(new Feature[] { t1, t2 }).ToArray());
        AllOk(res);
        H.CloseTo(2 * 10 * 20 * 10 + Area("squareTube", "40x40x3") * (150 + 170), Volume(b), 0);
    }

    [Fact]
    public void TrimsAMemberToAnotherMemberPlanarOrCoped()
    {
        // Two groups would trim by themselves: here two features, trimmed after.
        var ents = Line("h", (-100, 0), (100, 0)).Concat(Line("v", (0, -150), (0, 20))).ToList();
        var s1 = H.Sketch("S1", ents);
        var m1 = Member("M1", new() { Seg("S1", "h") }, f => { f.Profile = "pipe"; f.Size = "88.9x3.2"; });
        var m2 = Member("M2", new() { Seg("S1", "v") }, f => { f.Profile = "pipe"; f.Size = "48.3x3.2"; });
        TrimExtendFeature Trim(Action<TrimExtendFeature>? extra = null)
        {
            var t = Weldments.NewTrimExtend("T1", "T1");
            t.Boundary = "members";
            t.Members.Add(MRef("M2", "S1/v"));
            t.BoundaryMembers.Add(MRef("M1", "S1/h"));
            extra?.Invoke(t);
            return t;
        }
        var planar = BuildReq(s1, m1, m2, Trim());
        AllOk(planar.Res);
        // The flat end touches the rail along a line only: not a valid solid, and it says so.
        Assert.Matches("not a valid solid: the trimmed end touches the boundary member along a line. Turn on Coped cut", planar.Res.Status[3].Warning!);
        var post = planar.Res.Weldments!.First(m => m.Member == "S1/v");
        H.CloseTo(150 - 88.9 / 2, post.Length, 6);
        var coped = BuildReq(s1, m1, m2, Trim(t => t.Coped = true));
        AllOkNoWarning(coped.Res);
        var cp = coped.Res.Weldments!.First(m => m.Member == "S1/v");
        // Fish-mouth: the long points reach to where the post's sides meet the rail's surface.
        var R = 88.9 / 2;
        var r = 48.3 / 2;
        H.CloseTo(150 - Math.Sqrt(R * R - r * r), cp.Length, 1);
        Assert.True(IsValidBody(coped.B));
        // The coped post fills the saddle: more material than the planar cut.
        Assert.True(Volume(coped.B) > Volume(planar.B));
        // A gap keeps the saddle that far off the rail.
        var gapped = BuildReq(s1, m1, m2, Trim(t => { t.Coped = true; t.Gap = 2; }));
        AllOk(gapped.Res);
        H.CloseTo(150 - Math.Sqrt((R + 2) * (R + 2) - r * r), gapped.Res.Weldments!.First(m => m.Member == "S1/v").Length, 1);
    }

    [Fact]
    public void CopesAPostToABeamAtItsFlangeLeavingNothingBetweenTheFlanges()
    {
        // An IPE 200 turned so its flanges are at y = -100 and 100; the post comes up from below, ending at its axis.
        var ents = Line("h", (-150, 0), (150, 0)).Concat(Line("v", (0, -150), (0, 20))).ToList();
        var s1 = H.Sketch("S1", ents);
        var m1 = Member("M1", new() { Seg("S1", "h") }, f => { f.Profile = "beam"; f.Size = "IPE200"; f.Rotation = 90; });
        var m2 = Member("M2", new() { Seg("S1", "v") }, f => { f.Profile = "pipe"; f.Size = "48.3x3.2"; });
        var t = Weldments.NewTrimExtend("T1", "T1");
        t.Boundary = "members";
        t.Coped = true;
        t.Members.Add(MRef("M2", "S1/v"));
        t.BoundaryMembers.Add(MRef("M1", "S1/h"));
        var (b, res) = BuildReq(s1, m1, m2, t);
        AllOk(res);
        var post = res.Weldments!.First(m => m.Member == "S1/v");
        H.CloseTo(50, post.Length, 6);
        H.CloseTo(Area("pipe", "48.3x3.2") * 50, post.Volume, 0);
        Assert.True(IsValidBody(b));
    }

    // ---- end caps and gussets ----

    [Fact]
    public void CapsASquareCutTubeEndOutwardAndInward()
    {
        var s1 = H.Sketch("S1", Line("v", (0, 0), (0, 100)));
        var m1 = Member("M1", new() { Seg("S1", "v") });
        var pre = BuildReq(s1, m1);
        var end = pre.Res.Faces.First(f => f.Type == "plane" && f.Center.Y > 99.9);
        var eref = FaceRefOf(end);
        var A = Area("squareTube", "40x40x3");
        EndCapFeature Cap(double t, Action<EndCapFeature>? extra = null)
        {
            var c = Weldments.NewEndCap("C1", "C1", t);
            c.Faces.Add(eref);
            extra?.Invoke(c);
            return c;
        }
        var outB = BuildReq(s1, m1, Cap(5, c => c.Offset = 2));
        AllOk(outB.Res);
        // A 36 x 36 cap with corner radius 4 (6 - 2), 5 thick.
        var capArea = 36 * 36 - (4 - Math.PI) * 16;
        H.CloseTo(A * 100 + capArea * 5, Volume(outB.B), 0);
        var inward = BuildReq(s1, m1, Cap(5, c => c.Inward = true));
        AllOk(inward.Res);
        // Inside the 34 x 34 opening with its 3 mm corner radius.
        var plug = 34 * 34 - (4 - Math.PI) * 9;
        H.CloseTo(A * 100 + plug * 5, Volume(inward.B), 0);
        // Not on a mitered end (a gap leaves the miter faces outside).
        var frame = BuildReq(H.Sketch("S2", H.Rect(0, 0, 100, 100, "r")), Member("M2", new() { RectSegs("S2") }, f => f.Gap = 2));
        var miter = frame.Res.Faces.First(f => f.Type == "plane" && f.Normal is { } n && Math.Abs(Math.Abs(n.X) - Math.Sqrt(0.5)) < 1e-6);
        var badCap = Weldments.NewEndCap("C1", "C1", 5);
        badCap.Faces.Add(new FaceRef { Name = miter.Name, Sig = new FaceSig { Type = "plane", C = miter.Center, N = miter.Normal, Area = miter.Area } });
        var bad = BuildReq(H.Sketch("S2", H.Rect(0, 0, 100, 100, "r")), Member("M2", new() { RectSegs("S2") }, f => f.Gap = 2), badCap);
        Assert.Matches("square-cut", bad.Res.Status[2].Error!);
    }

    [Fact]
    public void AddsATriangularGussetBetweenTwoMemberFaces()
    {
        // An L of two groups: rail along x at y = 0, post along y at x = 0, both 40 x 40.
        var l = Line("h", (0, 0), (300, 0)).Concat(Line("v", (0, 0), (0, 300))).ToList();
        var s1 = H.Sketch("S1", l);
        var m1 = Member("M1", new() { Seg("S1", "h"), Seg("S1", "v") });
        var pre = BuildReq(s1, m1);
        var railTop = pre.Res.Faces.First(f => f.Type == "plane" && f.Normal!.Value.Y > 0.99 && Math.Abs(f.Center.Y - 20) < 1e-6);
        var postSide = pre.Res.Faces.First(f => f.Type == "plane" && f.Normal!.Value.X > 0.99 && Math.Abs(f.Center.X - 20) < 1e-6);
        var v0 = Volume(pre.B);
        GussetFeature Gusset(Action<GussetFeature>? extra = null)
        {
            var g = Weldments.NewGusset("G1", "G1", 60, 5);
            g.Faces.Add(FaceRefOf(railTop));
            g.Faces.Add(FaceRefOf(postSide));
            extra?.Invoke(g);
            return g;
        }
        var (b, res) = BuildReq(s1, m1, Gusset());
        AllOk(res);
        H.CloseTo(60 * 60 / 2 * 5, Volume(b) - v0, 0);
        var ch = BuildReq(s1, m1, Gusset(g => g.Chamfer = 10));
        H.CloseTo((60 * 60 / 2 - 50) * 5, Volume(ch.B) - v0, 0);
        var poly = BuildReq(s1, m1, Gusset(g => { g.Shape = "polygonal"; g.D3 = 20; }));
        // Pentagon (0,0) (60,0) (60,20) (20,60) (0,60).
        H.CloseTo((60 * 60 - 40 * 40 / 2) * 5, Volume(poly.B) - v0, 0);
    }

    // ---- fillet beads ----

    [Fact]
    public void WeldsAPostToAPlateAlongTheInsideCornerAndRefusesOutsideCorners()
    {
        Feature[] PlateAndPost() => new Feature[]
        {
            H.Sketch("P", H.Rect(-100, -100, 100, 100), PlaneRef.OfBase(BasePlane.top)), H.Extrude("E1", "P", 10),
            H.Sketch("S1", Line("v", (0, 10), (0, 110))), Member("M1", new() { Seg("S1", "v") }),
        };
        var pre = BuildReq(PlateAndPost());
        // The post's flat side (x = 20, 28 long between its corner radii) on the plate's top.
        var e = pre.Res.Edges.First(x => x.Type == "line" && Math.Abs(x.Mid.X - 20) < 1e-6 && Math.Abs(x.Mid.Y - 10) < 1e-6);
        H.CloseTo(28, e.Length, 6);
        var v0 = Volume(pre.B);
        WeldBeadFeature Bead(EdgeInfo edge)
        {
            var w = Weldments.NewWeldBead("W1", "W1", 5);
            w.Edges.Add(EdgeRefOf(edge));
            return w;
        }
        var (b, res) = BuildReq(PlateAndPost().Append(Bead(e)).ToArray());
        AllOkNoWarning(res);
        H.CloseTo(5.0 * 5 / 2 * 28, Volume(b) - v0, 3);
        Assert.True(IsValidBody(b));
        // The plate's own outer edge is an outside corner.
        var outer = pre.Res.Edges.First(x => x.Type == "line" && Math.Abs(x.Mid.X - 100) < 1e-6 && Math.Abs(x.Mid.Y - 10) < 1e-6);
        var bad = BuildReq(PlateAndPost().Append(Bead(outer)).ToArray());
        Assert.Matches("inside corners", bad.Res.Status[4].Error!);
    }

    // ---- cut list ----

    [Fact]
    public void GroupsIdenticalMembers()
    {
        var res = BuildReq(H.Sketch("S1", H.Rect(0, 0, 200, 100, "r")), Member("M1", new() { RectSegs("S1") })).Res;
        var doc = Document.NewDocument();
        doc.Material = new MaterialRef { Name = "Plain Carbon Steel", Density = 7800 };
        var list = Weldments.WeldmentCutList(doc, res.Weldments);
        Assert.Equal(2, list.Items.Count);
        Assert.Equal(4, list.Count);
        Assert.Equal(1, list.Items[0].Item);
        Assert.Equal(2, list.Items[0].Quantity);
        Assert.Equal("SQ TUBE 40 x 40 x 3", list.Items[0].Description);
        H.CloseTo(240, list.Items[0].Length, 6);
        H.CloseTo(140, list.Items[1].Length, 6);
        var A = Area("squareTube", "40x40x3");
        H.CloseTo(A * 600 * 1e-9 * 7800, list.TotalMass, 6);
        H.CloseTo(760, list.TotalLength, 6);
    }

    [Fact]
    public void MeasuresWhatLaterCutsTookFromTheMembersOnDemand()
    {
        var post = H.Sketch("S1", Line("v", (0, 0), (0, 100)));
        var m1 = Member("M1", new() { Seg("S1", "v") });
        var A = Area("squareTube", "40x40x3");
        var plain = BuildReq(post, m1);
        var pv = plain.B.WeldVolumes();
        Assert.Empty(pv.Volumes);
        Assert.False(pv.Approximate);
        // A hole through the post, and a boss beside it (which takes nothing).
        var hole = new Feature[]
        {
            H.Sketch("H", H.Circle(0, 50, 10)),
            H.Extrude("C1", "H", 100, e => { e.Cut = true; e.End = "throughAll"; }),
        };
        var boss = new Feature[]
        {
            H.Sketch("B", H.Rect(100, 0, 150, 50)),
            H.Extrude("E1", "B", 10),
        };
        var drilled = BuildReq(new Feature[] { post, m1 }.Concat(hole).Concat(boss).ToArray());
        var v = drilled.B.WeldVolumes();
        Assert.False(v.Approximate);
        Assert.Single(v.Volumes);
        // The 20 mm hole goes through one 3 mm wall (it runs one way from the sketch plane, the post's middle).
        H.CloseTo(A * 100 - 3 * Math.PI * 100, v.Volumes[0].Volume, -1);
        H.CloseTo(Volume(drilled.B) - 50 * 50 * 10, v.Volumes[0].Volume, 0);
    }
}
