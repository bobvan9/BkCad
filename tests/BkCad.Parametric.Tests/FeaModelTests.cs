// Ported from reference/everything/src/parametric/tests/fea-model.test.ts (AGPL-3.0-only).
// The study saved with the part, materials' elastic properties, and the
// results summary export: round trips, old files, refused damage.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.App;
using BkCad.Parametric.Fea;
using ModelFea = BkCad.Parametric.Model.Fea;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class FeaModelTests
{
    private static FaceRef Face(string name) => new()
    {
        Name = name,
        Sig = new FaceSig { Type = "plane", C = new Vec3(1, 2, 3), N = new Vec3(0, 0, 1), Area = 12 },
    };

    private static StaticStudy Study()
    {
        var s = ModelFea.NewStudy("st3");
        s.Fixtures.Add(new FeaFixture { Id = "fx4", Name = "Fixed1", Type = "fixed", Faces = new() { Face("f1:cap0") } });
        s.Fixtures.Add(new FeaFixture
        {
            Id = "fx5", Name = "Hinge1", Type = "hinge",
            Faces = new() { new FaceRef { Name = "f2:h1:1", Sig = new FaceSig { Type = "cylinder", C = new Vec3(0, 0, 0), Area = 50 } } },
            Suppressed = true,
        });
        s.Loads.Add(new FeaForce
        {
            Id = "ld6", Name = "Force1", Faces = new() { Face("f1:cap1") }, Value = 250,
            Dir = new AxisRef { Kind = "edge", Edge = new EdgeRef { Name = "e1", Sig = new EdgeSig { Type = "line", M = new Vec3(0, 0, 0), Len = 10 } } },
            Flip = true,
        });
        s.Loads.Add(new FeaPressure { Id = "ld7", Name = "Pressure1", Faces = new() { Face("f1:side:bl2") }, Value = 2, Flip = false });
        s.Loads.Add(new FeaGravity { Id = "ld8", Name = "Gravity1", Value = 9806.65, Dir = new AxisRef { Kind = "base", Axis = "y" }, Flip = true });
        s.Mesh.Fineness = 0.75;
        return s;
    }

    [Fact]
    public void SavesAndReadsAStudyUnchangedAndNewIdsNeverCollide()
    {
        var doc = Document.NewDocument();
        doc.Study = Study();
        var back = Document.ParseDocument(Document.SerializeDocument(doc));
        Assert.NotNull(back.Study);
        Assert.Equal(ParametricJson.Serialize(doc.Study), ParametricJson.Serialize(back.Study));
        Assert.True(back.NextId > 8);
        Assert.Equal(new[] { "st3", "fx4", "fx5", "ld6", "ld7", "ld8" }, ModelFea.StudyIds(back.Study));
    }

    [Fact]
    public void OpensPartsWithoutAStudyAndWithANullOne()
    {
        Assert.Null(Document.ParseDocument(Document.SerializeDocument(Document.NewDocument())).Study);
        var raw = (JsonObject)JsonNode.Parse(Document.SerializeDocument(Document.NewDocument()))!;
        raw["study"] = null;
        Assert.Null(Document.ParseDocument(raw.ToJsonString()).Study);
    }

    [Fact]
    public void RefusesADamagedStudyWithAMessage()
    {
        var bad = new (string What, Action<JsonObject> Damage)[]
        {
            ("no fixture list", s => s.Remove("fixtures")),
            ("unknown fixture type", s => FixturesAt(s, 0)["type"] = "glued"),
            ("face without signature", s => FixturesAt(s, 0)["faces"] = new JsonArray(new JsonObject { ["name"] = "x" })),
            ("duplicate ids", s => LoadsAt(s, 0)["id"] = "fx4"),
            ("value not a number", s => LoadsAt(s, 1)["value"] = "2 MPa"),
            ("zero force", s => LoadsAt(s, 0)["value"] = 0),
            ("negative pressure", s => LoadsAt(s, 1)["value"] = -2),
            ("unknown load type", s => LoadsAt(s, 1)["type"] = "torque"),
            ("gravity without a direction", s => LoadsAt(s, 2).Remove("dir")),
            ("bad direction", s => LoadsAt(s, 0)["dir"] = new JsonObject { ["kind"] = "base", ["axis"] = "w" }),
            ("fineness out of range", s => s["mesh"] = new JsonObject { ["fineness"] = 3 }),
            ("not an object", s => { foreach (var k in s.Select(kv => kv.Key).ToList()) s.Remove(k); }),
        };
        foreach (var (what, damage) in bad)
        {
            var raw = (JsonObject)JsonNode.Parse(ParametricJson.Serialize(Study()))!;
            damage(raw);
            var e = Assert.Throws<Exception>(() => ModelFea.ParseStudy(raw));
            Assert.Matches("invalid study", e.Message);
            var docRaw = (JsonObject)JsonNode.Parse(Document.SerializeDocument(Document.NewDocument()))!;
            docRaw["study"] = raw.DeepClone();
            var de = Assert.Throws<DocumentException>(() => Document.ParseDocument(docRaw.ToJsonString()));
            Assert.Matches(@"damaged \(invalid study", de.Message);
        }
    }

    private static JsonObject FixturesAt(JsonObject s, int i) => (JsonObject)((JsonArray)s["fixtures"]!)[i]!;
    private static JsonObject LoadsAt(JsonObject s, int i) => (JsonObject)((JsonArray)s["loads"]!)[i]!;

    [Fact]
    public void DropsUnknownKeysAndKeepsOnlyWhatAStudyHolds()
    {
        var raw = (JsonObject)JsonNode.Parse(ParametricJson.Serialize(Study()))!;
        raw["extra"] = 1;
        FixturesAt(raw, 0)["colour"] = "red";
        var s = ModelFea.ParseStudy(raw);
        var back = ParametricJson.Serialize(s);
        Assert.DoesNotContain("extra", back);
        Assert.DoesNotContain("colour", back);
    }

    [Fact]
    public void SizesElementsFromTheAutomaticSizeNeverBeyondTheWalls()
    {
        H.CloseTo(4, ModelFea.ElementSizeFor(4, 100, 0.5));
        H.CloseTo(2, ModelFea.ElementSizeFor(4, 100, 1));
        H.CloseTo(8, ModelFea.ElementSizeFor(4, 100, 0));
        H.CloseTo(6, ModelFea.ElementSizeFor(4, 6, 0));
    }

    [Fact]
    public void ShowsForcesAndStressesInThePartsUnits()
    {
        var mmgs = ModelFea.GetFeaUnits(UnitSystem.MMGS);
        Assert.Equal("N", mmgs.Force);
        Assert.Equal("MPa", mmgs.Stress);
        Assert.Equal("mm", mmgs.Length);
        var ips = ModelFea.GetFeaUnits(UnitSystem.IPS);
        Assert.Equal("lbf", ips.Force);
        Assert.Equal("psi", ips.Stress);
        Assert.Equal("in", ips.Length);
        H.CloseTo(145.04, 1 / ips.StressScale, 1);
    }

    [Fact]
    public void HasElasticPropertiesForEveryPresetButWood()
    {
        foreach (var m in Materials.MATERIALS)
            Assert.True(Materials.ElasticOf(m) != null == !Regex.IsMatch(m.Name, "Oak|Pine"), m.Name);
        var steel = Materials.ElasticOf(Materials.MATERIALS[0])!;
        Assert.True(steel.E > 190000);
        Assert.True(steel.Yield < steel.Uts);
    }

    [Fact]
    public void FindsThePropertiesOfAPresetSavedBeforeMaterialsHadThem()
    {
        Assert.Equal(68900, Materials.ElasticOf(new MaterialRef { Name = "Aluminum 6061", Density = 2700 })!.E);
        Assert.Null(Materials.ElasticOf(new MaterialRef { Name = "Aluminum 6061", Density = 2600 }));
        Assert.Null(Materials.ElasticOf(new MaterialRef { Name = "Custom", Density = 1000 }));
        Assert.Null(Materials.ElasticOf(null));
    }

    [Fact]
    public void KeepsACustomMaterialsPropertiesOnlyAsACompleteValidSet()
    {
        var ok = new MaterialRef { Name = "Custom", Density = 1000, E = 1000, Nu = 0.3, Yield = 10, Uts = 12 };
        Assert.Equal(ParametricJson.Serialize(ok), ParametricJson.Serialize(Materials.NormalizeMaterial(ok)));
        var onlyName = ParametricJson.Serialize(new MaterialRef { Name = "Custom", Density = 1000 });
        var badNu = new MaterialRef { Name = "Custom", Density = 1000, E = 1000, Nu = 0.5, Yield = 10, Uts = 12 };
        Assert.Equal(onlyName, ParametricJson.Serialize(Materials.NormalizeMaterial(badNu)));
        var eOnly = new MaterialRef { Name = "Custom", Density = 1000, E = 1000 };
        Assert.Equal(onlyName, ParametricJson.Serialize(Materials.NormalizeMaterial(eOnly)));
        Assert.False(Materials.ValidElastic(new MaterialRef { E = -1, Nu = 0.3, Yield = 1, Uts = 1 }));
        var docRaw = (JsonObject)JsonNode.Parse(Document.SerializeDocument(Document.NewDocument()))!;
        var stiff = (JsonObject)JsonNode.Parse(ParametricJson.Serialize(ok))!;
        stiff["E"] = "stiff";
        docRaw["material"] = stiff;
        var doc = Document.ParseDocument(docRaw.ToJsonString());
        Assert.Equal(onlyName, ParametricJson.Serialize(doc.Material));
        var okRaw = (JsonObject)JsonNode.Parse(Document.SerializeDocument(Document.NewDocument()))!;
        okRaw["material"] = JsonNode.Parse(ParametricJson.Serialize(ok))!;
        Assert.Equal(ParametricJson.Serialize(ok), ParametricJson.Serialize(Document.ParseDocument(okRaw.ToJsonString()).Material));
    }

    [Fact]
    public void FindsPrincipalStresses()
    {
        var p = Elements.Principal(10, 0, 0, 0, 0, 0);
        H.CloseTo(10, p[0]);
        var q = Elements.Principal(0, 0, 0, 5, 0, 0);
        H.CloseTo(5, q[0]);
        H.CloseTo(-5, q[2]);
        H.CloseTo(0, q[1]);
    }

    [Fact]
    public void InterpolatesOnSixNodeTrianglesAndMapsColours()
    {
        var tris = new[] { 0, 1, 2, 3, 4, 5 };
        var v = new[] { 0.0, 1, 0, 0.5, 0.5, 0 };
        H.CloseTo(0.5, Results.Interpolate(v, tris, 0, 0.5, 0));
        H.CloseTo(1, Results.Interpolate(v, tris, 0, 1, 0));
        Assert.True(Results.ColorAt(0)[2] > Results.ColorAt(0)[0]);
        Assert.True(Results.ColorAt(1)[0] > Results.ColorAt(1)[2]);
    }

    [Fact]
    public void WritesTheSummaryAsCsvQuotingWhatNeedsIt()
    {
        var q = ((char)34).ToString();
        var csv = FeaReport.SummaryCsv(new List<Line>
        {
            new() { Section = "Results", Name = "Max von Mises stress", Value = "12.5", Unit = "MPa" },
            new() { Section = "Study", Name = "Part", Value = "Bracket, " + q + "A" + q, Unit = "" },
        });
        Assert.Equal("Section,Quantity,Value,Unit", csv.Split((char)10)[0]);
        Assert.Contains("Results,Max von Mises stress,12.5,MPa", csv);
        Assert.Contains("Study,Part," + q + "Bracket, " + q + q + "A" + q + q + q + ",", csv);
    }

    [Fact]
    public void PrintsTheReportWithoutSplittingARowThePlotOrTheClosingNoteAcrossPages()
    {
        var html = FeaReport.ReportHtml(
            "Part - Study",
            new List<Line> { new() { Section = "Results", Name = "Max von Mises stress", Value = "12.5", Unit = "MPa" } },
            "data:image/png;base64,AA==",
            "von Mises stress <x>");
        var m = Regex.Match(html, @"<style>([\s\S]*)</style>");
        Assert.True(m.Success);
        var css = m.Groups[1].Value;
        Assert.Contains("h2{break-after:avoid}", css);
        Assert.Contains("tr,figure,.note{break-inside:avoid}", css);
        Assert.Contains("<figcaption>von Mises stress &lt;x&gt;</figcaption>", html);
    }

    [Fact]
    public void RunsTheLabelWordsTogetherWithTheFirstFreeNumber()
    {
        var s = ModelFea.NewStudy("st1");
        Assert.Equal("FixedHinge1", ModelFea.NextStudyName(s, "Fixed Hinge"));
        Assert.Equal("Roller1", ModelFea.NextStudyName(s, "Roller"));
        s.Loads.Add(new FeaPressure { Id = "ld2", Name = "force1", Faces = new(), Value = 1, Flip = false });
        Assert.Equal("Force2", ModelFea.NextStudyName(s, "Force"));
    }
}
