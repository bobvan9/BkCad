// Ported from reference/everything/src/parametric/tests/weldment-profiles.test.ts (AGPL-3.0-only).
// Weldment profile library: generated cross-sections against published
// section areas, closed outlines, placement and the cut list grouping.

using System.Text.Json.Nodes;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class WeldmentProfilesTests
{
    private const double IN2 = 25.4 * 25.4;

    private static double Area(string standard, string type, string size)
    {
        var p = WeldmentProfiles.FindProfile(standard, type, size) ?? throw new Exception($"no {standard} {type} {size}");
        return WeldmentProfiles.SectionProps(WeldmentProfiles.ProfileShapeOf(type, p.Dims)).Area;
    }

    /// <summary>lb/ft of steel from an area in in2 (0.2836 lb/in3).</summary>
    private static double LbPerFt(double mm2) => (mm2 / IN2) * 12 * 0.2836;

    private static (Vec2 A, Vec2 B) Ends(PSeg s)
    {
        if (s is PLineSeg l) return (l.A, l.B);
        var a = (PArcSeg)s;
        return (new Vec2(a.C.X + a.R * Math.Cos(a.A0), a.C.Y + a.R * Math.Sin(a.A0)),
            new Vec2(a.C.X + a.R * Math.Cos(a.A1), a.C.Y + a.R * Math.Sin(a.A1)));
    }

    // ---- profile library ----

    [Fact]
    public void MatchesPublishedAreasOfMetricSections()
    {
        // EN 10219-2 hollow sections.
        H.CloseTo(4.21, Area("iso", "squareTube", "40x40x3") / 100, 2);
        H.CloseTo(18.4, Area("iso", "squareTube", "100x100x5") / 100, 1);
        H.CloseTo(5.41, Area("iso", "rectTube", "60x40x3") / 100, 2);
        H.CloseTo(10.9, Area("iso", "rectTube", "100x50x4") / 100, 1);
        H.CloseTo(4.53, Area("iso", "pipe", "48.3x3.2") / 100, 2);
        H.CloseTo(12.5, Area("iso", "pipe", "114.3x3.6") / 100, 1);
        // EN 10056-1 equal angles.
        H.CloseTo(4.8, Area("iso", "angle", "50x50x5") / 100, 1);
        H.CloseTo(6.91, Area("iso", "angle", "60x60x6") / 100, 2);
        H.CloseTo(19.2, Area("iso", "angle", "100x100x10") / 100, 1);
        // EN 10279 UPE and EN 10365 IPE / HE A.
        H.CloseTo(12.5, Area("iso", "channel", "UPE100") / 100, 1);
        H.CloseTo(29.0, Area("iso", "channel", "UPE200") / 100, 1);
        H.CloseTo(28.5, Area("iso", "beam", "IPE200") / 100, 1);
        H.CloseTo(53.8, Area("iso", "beam", "IPE300") / 100, 1);
        H.CloseTo(21.2, Area("iso", "beam", "HEA100") / 100, 1);
        H.CloseTo(200, Area("iso", "flatBar", "40x5"), 9);
        H.CloseTo(Math.PI * 100, Area("iso", "roundBar", "20"), 9);
    }

    [Fact]
    public void MatchesPublishedWeightsAndAreasOfInchSections()
    {
        // AISC: HSS weights per foot (nominal wall).
        H.CloseTo(3.05, LbPerFt(Area("ansi", "squareTube", "2x2x1/8")), 1);
        H.CloseTo(12.21, LbPerFt(Area("ansi", "squareTube", "4x4x1/4")), 1);
        H.CloseTo(8.81, LbPerFt(Area("ansi", "rectTube", "4x2x1/4")), 1);
        // ASME B36.10M standard pipe.
        H.CloseTo(3.65, LbPerFt(Area("ansi", "pipe", "2")), 1);
        H.CloseTo(10.79, LbPerFt(Area("ansi", "pipe", "4")), 1);
        // AISC W shapes, in2.
        H.CloseTo(5.26, Area("ansi", "beam", "W8x18") / IN2, 2);
        H.CloseTo(2.68, Area("ansi", "beam", "W6x9") / IN2, 2);
        // Channels are modelled without their fillets: within 2 % of the tables.
        Assert.True(Area("ansi", "channel", "C8x11.5") / IN2 / 3.37 > 0.98);
        Assert.True(Area("ansi", "channel", "C8x11.5") / IN2 / 3.37 < 1);
        H.CloseTo(0.9375, Area("ansi", "angle", "2x2x1/4") / IN2, 6);
    }

    [Fact]
    public void FindsNoProfileForNamesThatAreNotInTheLibrary()
    {
        foreach (var (standard, type) in new[] { ("toString", "name"), ("constructor", "name"), ("iso", "constructor"), ("iso", "__proto__"), ("din", "pipe") })
        {
            Assert.Null(WeldmentProfiles.FindProfile(standard, type, "x"));
            Assert.Empty(WeldmentProfiles.ProfileSizes(standard, type));
        }
    }

    [Fact]
    public void GeneratesClosedOutlinesForEverySizeWithAPositiveArea()
    {
        foreach (var (std, _) in WeldmentProfiles.WELD_STANDARDS)
        {
            foreach (var (type, _) in WeldmentProfiles.WELD_TYPES)
            {
                var sizes = WeldmentProfiles.PROFILE_LIBRARY[std][type];
                Assert.True(sizes.Count > 3);
                foreach (var size in sizes)
                {
                    var sh = WeldmentProfiles.ProfileShapeOf(type, size.Dims);
                    var a = WeldmentProfiles.SectionProps(sh).Area;
                    Assert.True(a > 0, $"{std} {type} {size.Id}");
                    foreach (var loop in new[] { sh.Outer }.Concat(sh.Holes))
                    {
                        for (var i = 0; i < loop.Count; i++)
                        {
                            var next = loop[(i + 1) % loop.Count];
                            var b = Ends(loop[i]).B;
                            var a0 = Ends(next).A;
                            var d = Math.Sqrt((b.X - a0.X) * (b.X - a0.X) + (b.Y - a0.Y) * (b.Y - a0.Y));
                            Assert.True(d < 1e-9, $"{std} {type} {size.Id} segment {i}");
                        }
                    }
                }
                Assert.Equal(sizes.Select(x => x.Id).Distinct().Count(), sizes.Count);
            }
        }
    }

    [Fact]
    public void FindsTheCentroidOfAnAngle()
    {
        // EN 10056-1: L 50 x 50 x 5 has its centroid 1.40 cm from the heel.
        var p = WeldmentProfiles.FindProfile("iso", "angle", "50x50x5")!;
        var c = WeldmentProfiles.SectionProps(WeldmentProfiles.ProfileShapeOf("angle", p.Dims)).Centroid;
        H.CloseTo(1.4, c.X / 10, 1);
        H.CloseTo(c.X, c.Y, 9);
    }

    [Fact]
    public void PlacesAProfileByPiercePointRotationAndMirror()
    {
        var p = WeldmentProfiles.FindProfile("iso", "rectTube", "60x40x3")!;
        var sh = WeldmentProfiles.ProfileShapeOf("rectTube", p.Dims);
        (Vec2 Min, Vec2 Max) Box(ProfileShape s) => WeldmentProfiles.OutlineBox(s.Outer);
        var plain = Box(WeldmentProfiles.PlaceProfile(sh, "bl", 0, false));
        Assert.Equal(new[] { 0.0, 0.0, 40.0, 60.0 }, new[] { plain.Min.X, plain.Min.Y, plain.Max.X, plain.Max.Y });
        var turned = Box(WeldmentProfiles.PlaceProfile(sh, "bl", 90, false));
        H.CloseTo(-60, turned.Min.X, 9);
        H.CloseTo(40, turned.Max.Y, 9);
        var mirrored = WeldmentProfiles.PlaceProfile(sh, "bl", 0, true);
        H.CloseTo(-40, Box(mirrored).Min.X, 9);
        // Mirroring keeps the outer loop counter-clockwise (positive area).
        H.CloseTo(WeldmentProfiles.SectionProps(sh).Area, WeldmentProfiles.SectionProps(mirrored).Area, 9);
        // The extreme of an arc is found between its ends.
        H.CloseTo(2, WeldmentProfiles.OutlineMax(new List<PSeg> { new PArcSeg { C = new Vec2(0, 0), R = 2, A0 = 0, A1 = Math.PI } }, 0, 1), 12);
        H.CloseTo(2, WeldmentProfiles.OutlineMax(new List<PSeg> { new PArcSeg { C = new Vec2(0, 0), R = 2, A0 = Math.PI, A1 = Math.PI / 2 } }, 1, 1), 12);
    }

    // ---- cut list ----

    private static WeldMemberInfo M(string member, double length, double a1, double a2, string desc = "SQ TUBE 40 x 40 x 3") => new()
    {
        Feature = "f1", Member = member, Group = 0, Standard = "iso", Profile = "squareTube", Size = "40x40x3", Desc = desc,
        Length = length, Angle1 = a1, Angle2 = a2, Volume = 420.8 * length, Area = 420.8,
    };

    private static PartDocument DocWithMaterial(string? name, double density)
    {
        var d = Document.NewDocument("W");
        if (name != null) d.Material = new MaterialRef { Name = name, Density = density };
        return d;
    }

    [Fact]
    public void GroupsIdenticalMembersWithinToleranceEitherWayRound()
    {
        var list = Weldments.WeldmentCutList(DocWithMaterial("Plain Carbon Steel", 7800), new[]
        {
            M("s/a", 500, 0, 45), M("s/b", 500.004, 45, 0), M("s/c", 500, 45, 45), M("s/d", 300, 0, 0), M("s/e", 300, 0, 0, "PIPE 48.3 x 3.2"),
        });
        Assert.Equal(
            new (string, int, double, double, double)[]
            {
                ("PIPE 48.3 x 3.2", 1, 300, 0, 0),
                ("SQ TUBE 40 x 40 x 3", 2, 500, 0, 45),
                ("SQ TUBE 40 x 40 x 3", 1, 500, 45, 45),
                ("SQ TUBE 40 x 40 x 3", 1, 300, 0, 0),
            },
            list.Items.Select(it => (it.Description, it.Quantity, it.Length, it.Angle1, it.Angle2)).ToArray());
        Assert.Equal(new[] { 1, 2, 3, 4 }, list.Items.Select(it => it.Item).ToArray());
        Assert.Equal(5, list.Count);
        H.CloseTo(420.8 * 1000.004 * 1e-9 * 7800, list.Items[1].TotalMass, 9);
        Assert.Equal("Plain Carbon Steel", list.Material);
    }

    [Fact]
    public void KeepsCurvedPiecesBentToDifferentRadiiApartAndGivesTheirRadius()
    {
        // A quarter circle of radius 200 and an eighth of radius 400 are both 314.16 long.
        WeldMemberInfo Arc(string member, double r, double sweep)
        {
            var m = M(member, r * sweep, 0, 0);
            m.Curved = true;
            m.Radius = r;
            return m;
        }
        var list = Weldments.WeldmentCutList(DocWithMaterial(null, 0), new[] { Arc("s/a", 200, Math.PI / 2), Arc("s/b", 400, Math.PI / 4), Arc("s/c", 200, Math.PI / 2) });
        Assert.Equal(new (int, double?)[] { (2, 200), (1, 400) }, list.Items.Select(it => (it.Quantity, it.Radius)).ToArray());
        Assert.Equal(
            new[] { "SQ TUBE 40 x 40 x 3 (curved, R 200.0)", "SQ TUBE 40 x 40 x 3 (curved, R 400.0)" },
            Weldments.CutListRows(list, UnitSystem.MMGS, 1).Rows.Select(r => r[2]).ToArray());
    }

    [Fact]
    public void WritesCsvInThePartUnits()
    {
        var deg = ((char)0xB0).ToString();
        var list = Weldments.WeldmentCutList(DocWithMaterial(null, 0), new[] { M("s/a", 254, 0, 0, "HSS 2 x 2 x 1/8, \"A500\"") });
        var csv = Weldments.CutListCsv(list, UnitSystem.IPS, 3).Split("\r\n");
        Assert.Equal("Item,Qty,Description,Length (in),Angle 1 (" + deg + "),Angle 2 (" + deg + "),Total length (in),Mass each (lb),Total mass (lb)", csv[0]);
        Assert.StartsWith("1,1,\"HSS 2 x 2 x 1/8, \"\"A500\"\"\",10.000,0.00,0.00,10.000,", csv[1]);
        Assert.StartsWith(",1,Total,,,,10.000,,", csv[2]);
        // Masses from before a later fillet or shell say so.
        list.MassApproximate = true;
        var header = Weldments.CutListRows(list, UnitSystem.IPS, 3).Header;
        Assert.Equal(new[] { "Mass each (lb, before later changes)", "Total mass (lb, before later changes)" }, header.Skip(header.Count - 2).ToArray());
    }

    [Fact]
    public void ReadsTheMemberOfAFaceName()
    {
        var a = Weldments.MemberOfFace("f7:f3/l2:4")!;
        Assert.Equal("f7", a.Feature);
        Assert.Equal("f3/l2", a.Member);
        var b = Weldments.MemberOfFace("f7:f3/l2:4#1")!;
        Assert.Equal("f7", b.Feature);
        Assert.Equal("f3/l2", b.Member);
        Assert.Null(Weldments.MemberOfFace("f7:cap1"));
        Assert.Null(Weldments.MemberOfFace("f7:f3/l2:4|f8:cap0"));
    }

    // ---- weldment features in part files ----

    private static JsonObject SketchNode() => JsonNode.Parse(Document.SerializeDocument(Pd(new SketchFeature
    {
        Id = "f1", Name = "Sketch1", Plane = PlaneRef.OfBase(BasePlane.front),
    })))!.AsObject()["features"]![0]!.AsObject();

    private static PartDocument Pd(params Feature[] features)
    {
        var d = Document.NewDocument("W");
        d.Features.AddRange(features);
        return d;
    }

    private static JsonArray SerializeFeatures(params Feature[] features)
        => JsonNode.Parse(Document.SerializeDocument(Pd(features)))!.AsObject()["features"]!.AsArray().DeepClone().AsArray();

    private static string DocJson(UnitSystem units, JsonArray features)
    {
        var node = JsonNode.Parse(Document.SerializeDocument(Document.NewDocument("W", units)))!.AsObject();
        node["features"] = features.DeepClone();
        return node.ToJsonString();
    }

    private static JsonArray WithSketch(Feature feature, Action<JsonArray>? damage = null)
    {
        var arr = new JsonArray(SketchNode().DeepClone());
        arr.Add(SerializeFeatures(feature)[0]!.DeepClone());
        damage?.Invoke(arr);
        return arr;
    }

    private static JsonArray Damaged(Action<JsonArray> damage)
    {
        var arr = WithSketch(Weldments.NewStructuralMember("f2", "Structural Member1", new() { new() { new SegmentRef { Sketch = "f1", Entity = "l1" } } }));
        damage(arr);
        return arr;
    }

    [Fact]
    public void OpensWeldmentFeaturesAndKeepsTheirValues()
    {
        var sm = Weldments.NewStructuralMember("f2", "Structural Member1", new() { new() { new SegmentRef { Sketch = "f1", Entity = "l1" } } });
        sm.Rotation = "=Angle";
        var features = SerializeFeatures(sm, Weldments.NewTrimExtend("f3", "Trim/Extend1"), Weldments.NewEndCap("f4", "End Cap1", 3), Weldments.NewGusset("f5", "Gusset1", 50, 5));
        features.Insert(0, SketchNode().DeepClone());
        var d = Document.ParseDocument(DocJson(UnitSystem.MMGS, features));
        Assert.Equal(
            new[] { FeatureType.sketch, FeatureType.structuralMember, FeatureType.trimExtend, FeatureType.endCap, FeatureType.gusset },
            d.Features.Select(f => f.Type).ToArray());
        Assert.Equal("=Angle", ((StructuralMemberFeature)d.Features[1]).Rotation.Text);
    }

    [Fact]
    public void SavesAndReopensEveryWeldmentField()
    {
        static FaceRef Face(string name) => new() { Name = name, Sig = new FaceSig { Type = "plane", C = new Vec3(1, 2, 3), N = new Vec3(0, 0, 1), Area = 12 } };
        var sm = Weldments.NewStructuralMember("f2", "Frame", new()
        {
            new() { new SegmentRef { Sketch = "f1", Entity = "l1" } },
            new() { new SegmentRef { Sketch = "f1", Entity = "l2" }, new SegmentRef { Sketch = "f1", Entity = "a3" } },
        });
        sm.Standard = "ansi"; sm.Profile = "beam"; sm.Size = "W6x15"; sm.Rotation = 30; sm.Mirror = true; sm.Pierce = "tl"; sm.Corner = "butt2"; sm.Gap = 1.5; sm.TrimGroups = false; sm.Gap2 = "=G";
        var trim = Weldments.NewTrimExtend("f3", "Trim");
        trim.Members.Add(new MemberRef { Feature = "f2", Member = "f1/l1" });
        trim.Boundary = "members";
        trim.Faces.Add(Face("f2:f1/l2:3"));
        trim.BoundaryMembers.Add(new MemberRef { Feature = "f2", Member = "f1/l2" });
        trim.AllowExtension = false; trim.Coped = true; trim.Gap = 2;
        var cap = Weldments.NewEndCap("f4", "Cap", 3);
        cap.Faces.Add(Face("f2:f1/l1:0"));
        cap.Offset = 1; cap.Inward = true;
        var gusset = Weldments.NewGusset("f5", "Gusset", 50, 5);
        gusset.Faces.Add(Face("f2:f1/l1:1"));
        gusset.Faces.Add(Face("f2:f1/l2:2"));
        gusset.Shape = "polygonal"; gusset.D1 = 60; gusset.D2 = 40; gusset.D3 = 20; gusset.Location = "side2"; gusset.Chamfer = 4;
        var bead = Weldments.NewWeldBead("f6", "Bead", 4);
        bead.Edges.Add(new EdgeRef { Name = "f2:f1/l1:1|f2:f1/l2:2", Sig = new EdgeSig { Type = "line", M = new Vec3(0, 0, 0), Len = 40 } });

        var doc = Document.NewDocument("W", UnitSystem.IPS);
        doc.Features.Add(new SketchFeature { Id = "f1", Name = "Sketch1", Plane = PlaneRef.OfBase(BasePlane.front) });
        doc.Features.AddRange(new Feature[] { sm, trim, cap, gusset, bead });
        var before = JsonNode.Parse(Document.SerializeDocument(doc))!.AsObject()["features"]!.AsArray();
        var d = Document.ParseDocument(Document.SerializeDocument(doc));
        Assert.Equal(UnitSystem.IPS, d.Units);
        var after = JsonNode.Parse(Document.SerializeDocument(d))!.AsObject()["features"]!.AsArray();
        Assert.True(JsonNode.DeepEquals(before, after));
        var sm2 = (StructuralMemberFeature)d.Features[1];
        Assert.True(sm2.Mirror);
        Assert.Equal("=G", sm2.Gap2.Text);
        Assert.True(((TrimExtendFeature)d.Features[2]).Coped);
        Assert.Equal("side2", ((GussetFeature)d.Features[4]).Location);
        Assert.Equal(4, ((WeldBeadFeature)d.Features[5]).Size.Number);
    }

    [Fact]
    public void RejectsDamagedWeldmentFeatures()
    {
        void ExpectDamaged(JsonArray arr)
        {
            var ex = Assert.Throws<DocumentException>(() => Document.ParseDocument(DocJson(UnitSystem.MMGS, arr)));
            Assert.Matches("damaged", ex.Message);
        }
        // A segment without its entity.
        ExpectDamaged(Damaged(a => a[1]!["groups"]![0]!["segments"]![0]!.AsObject().Remove("entity")));
        ExpectDamaged(Damaged(a => a[1]!["groups"] = "x"));
        ExpectDamaged(Damaged(a => a[1]!["corner"] = "weld"));
        ExpectDamaged(WithSketch(Weldments.NewTrimExtend("f3", "T"), a => a[1]!["members"] = JsonNode.Parse("[{\"member\":\"a/b\"}]")));
        ExpectDamaged(WithSketch(Weldments.NewGusset("f5", "G", 1, 1), a => a[1]!["faces"] = JsonNode.Parse("[{}]")));
    }

    [Fact]
    public void ListsTheSketchesAndMembersAWeldmentFeatureDependsOn()
    {
        var sm = Weldments.NewStructuralMember("f2", "Structural Member1", new() { new() { new SegmentRef { Sketch = "f1", Entity = "l1" } } });
        Assert.Equal(new[] { "f1" }, Features.Dependencies(sm).ToArray());
        var t = Weldments.NewTrimExtend("f3", "T");
        t.Members.Add(new MemberRef { Feature = "f2", Member = "f1/l1" });
        t.Faces.Add(new FaceRef { Name = "f9:cap1", Sig = new FaceSig { Type = "plane", C = new Vec3(0, 0, 0), Area = 1 } });
        Assert.Equal(new[] { "f2", "f9" }, Features.Dependencies(t).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }
}
