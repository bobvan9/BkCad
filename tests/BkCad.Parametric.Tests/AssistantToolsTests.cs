// Ported from reference/everything/src/parametric/tests/assistant-tools.test.ts (AGPL-3.0-only).
// The assistant's modeling tools against the real kernel: what a model would
// call, checked by the resulting geometry.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Assistant;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;
using Tools = BkCad.Parametric.Assistant.Tools;
using Units = BkCad.Parametric.Assistant.Units;

namespace BkCad.Parametric.Tests;

public class AssistantToolsTests
{
    private static JsonObject J(string json) => JsonNode.Parse(json)!.AsObject();

    private static JsonObject Arg(object o) => JsonSerializer.SerializeToNode(o)!.AsObject();

    private static JsonArray StrArr(params string[] items)
    {
        var a = new JsonArray();
        foreach (var s in items) a.Add(s);
        return a;
    }

    /// <summary>An 80 x 50 x 10 plate on the top plane, centred on the origin.</summary>
    private static async Task<(TestHost H, ToolResult R)> Plate()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"top","shapes":[{"type":"rectangle","id":"base","center":[0,0],"width":80,"height":50}]}"""));
        var r = await h.Call("add_extrude", J("""{"sketch":"s1","depth":10,"name":"Plate"}"""));
        return (h, r);
    }

    private static string TopFace(TestHost h) => h.Faces.First(f => f.Name.EndsWith(":cap1")).Name;

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e9)]
    public async Task ConstructsAnArcThroughTheRequestedPointsAtCoordinateOffset(double offset)
    {
        var h = new TestHost();
        await h.Call("create_sketch", Arg(new
        {
            plane = "front",
            auto_relations = false,
            shapes = new object[]
            {
                new { type = "arc", id = "arc", start = new[] { offset + 5, offset }, through = new[] { offset, offset + 5 }, end = new[] { offset - 5, offset } },
            },
        }));
        var sk = h.Store.Feature<SketchFeature>("s1")!;
        var center = sk.Entities.First(e => e.Id == "arc_c");
        Assert.Equal("point", center.T);
        var cp = Assert.IsType<SkPoint>(center);
        Assert.Equal(offset, cp.X);
        Assert.Equal(offset, cp.Y);
        var points = sk.Entities.Where(e => e.T == "point" && e.Id != "arc_c").Cast<SkPoint>().Select(e => new[] { e.X, e.Y }).ToList();
        Assert.Contains(points, p => p[0] == offset + 5 && p[1] == offset);
        Assert.Contains(points, p => p[0] == offset - 5 && p[1] == offset);
    }

    [Fact]
    public async Task SketchesARectangleAndExtrudesItReportingFacesAndVolume()
    {
        var (h, r) = await Plate();
        H.CloseTo(80 * 50 * 10, h.Volume(), 3);
        Assert.Contains("Volume 40000 mm³", r.Content);
        // The top face is named after the extrude and points up (+Y).
        var top = h.Faces.First(f => f.Name.EndsWith(":cap1"));
        H.CloseTo(1, top.Normal!.Value.Y);
        Assert.Contains(top.Name, r.Content);
        var sk = h.Store.Feature<SketchFeature>("s1")!;
        Assert.Equal(
            new[] { "base_d0", "base_d1", "base_l0", "base_l1", "base_l2", "base_l3" },
            sk.Entities.Where(e => e.T == "line").Select(e => e.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task OffersNoThinWallOptionWhichTheKernelDoesNotBuildAndRefusesOne()
    {
        foreach (var name in new[] { "add_extrude", "add_revolve" })
        {
            var spec = Tools.ToolSpecs().First(t => t.Name == name);
            var props = (JsonObject)spec.Parameters["properties"]!;
            Assert.False(props.ContainsKey("thin"));
        }
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"top","shapes":[{"type":"circle","center":[0,0],"radius":10}]}"""));
        var r = await h.Call("add_extrude", J("""{"sketch":"s1","depth":10,"thin":{"thickness":1}}"""), false);
        Assert.False(r.Ok);
        Assert.Matches(new Regex(@"thin \(wall\) features are not supported"), r.Content);
        Assert.Single(h.Store.Doc.Features);
    }

    [Fact]
    public async Task DrillsHolesOnAFaceAtWorldPointsAndPatternsNothingItShouldNot()
    {
        var (h, _) = await Plate();
        var top = TopFace(h);
        var r = await h.Call("add_hole", Arg(new
        {
            on = top,
            points = new[] { new[] { -30, 10, -15 }, new[] { 30, 10, -15 }, new[] { 30, 10, 15 }, new[] { -30, 10, 15 } },
            diameter = 6,
        }));
        Assert.Contains("position sketch", r.Content);
        H.CloseTo(40000 - 4 * Math.PI * 9 * 10, h.Volume(), 1);
    }

    [Fact]
    public async Task FindsTheVerticalEdgesAndFilletsThem()
    {
        var (h, _) = await Plate();
        var list = await h.Call("find_geometry", J("""{"kind":"edges","direction":[0,1,0]}"""));
        var names = Regex.Matches(list.Content, @"^- (\S+) \| line", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(4, names.Count);
        await h.Call("add_fillet", new JsonObject { ["edges"] = StrArr(names.ToArray()), ["radius"] = 5 });
        H.CloseTo(40000 - 4 * (25 - (Math.PI * 25) / 4) * 10, h.Volume(), 1);
    }

    [Fact]
    public async Task UndoesAStepThatFailsToRebuildAndSaysWhy()
    {
        var (h, _) = await Plate();
        var n = h.Store.Doc.Features.Count;
        var edge = h.Edges[0].Name;
        var r = await h.Call("add_fillet", new JsonObject { ["edges"] = StrArr(edge), ["radius"] = 100 }, false);
        Assert.False(r.Ok);
        Assert.Matches(new Regex("undone"), r.Content);
        Assert.Equal(n, h.Store.Doc.Features.Count);
        H.CloseTo(40000, h.Volume(), 3);
    }

    [Fact]
    public async Task RejectsUnknownNamesWithSuggestions()
    {
        var (h, _) = await Plate();
        var r = await h.Call("add_fillet", J("""{"edges":["nope"],"radius":1}"""), false);
        Assert.Matches(new Regex("no edge named \"nope\".*Similar names"), r.Content);
    }

    [Fact]
    public async Task RevolvesAProfileAboutACenterline()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"centerline","from":[0,0],"to":[0,30]},{"type":"rectangle","corner1":[10,0],"corner2":[20,25]}]}"""));
        await h.Call("add_revolve", J("""{"sketch":"s1","angle":360}"""));
        H.CloseTo(Math.PI * (400 - 100) * 25, h.Volume(), 0);
    }

    [Fact]
    public async Task DrivesSizesFromDimensionsVariablesAndExpressions()
    {
        var h = new TestHost();
        await h.Call("set_variables", J("""{"set":[{"name":"Width","value":60},{"name":"Depth","value":"Width / 4"}]}"""));
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","id":"r","corner1":[0,0],"corner2":[50,20]}],"dimensions":[{"refs":["r_l0"],"value":"=Width"},{"refs":["r_l1"],"value":20}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":"=Depth"}"""));
        H.CloseTo(60 * 20 * 15, h.Volume(), 2);
        await h.Call("set_variables", J("""{"set":[{"name":"Width","value":80}]}"""));
        H.CloseTo(80 * 20 * 20, h.Volume(), 2);
        await h.Call("edit_sketch", J("""{"sketch":"s1","set_dimensions":[{"dimension":"D2","value":30}]}"""));
        H.CloseTo(80 * 30 * 20, h.Volume(), 2);
    }

    [Fact]
    public async Task RefusesASketchEditThatOverDefinesTheSketch()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","id":"r","corner1":[0,0],"corner2":[50,20]}],"dimensions":[{"refs":["r_l0"],"value":50}]}"""));
        var r = await h.Call("edit_sketch", J("""{"sketch":"s1","dimensions":[{"refs":["r_l2"],"value":50}]}"""), false);
        Assert.False(r.Ok);
        Assert.Matches(new Regex("over-defined"), r.Content);
        Assert.Single(h.Store.Feature<SketchFeature>("s1")!.Constraints.Where(c => c.Type == "distance"));
    }

    [Fact]
    public async Task PatternsAHoleAroundAnAxisAndShellsThePart()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"top","shapes":[{"type":"circle","center":[0,0],"radius":40}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":8}"""));
        var top = TopFace(h);
        await h.Call("add_hole", Arg(new { on = top, points = new[] { new[] { 30, 8, 0 } }, diameter = 5 }));
        var hole = h.Store.Doc.Features[^1].Id;
        await h.Call("add_circular_pattern", Arg(new { features = new[] { hole }, axis = "y", count = 6 }));
        H.CloseTo(Math.PI * 1600 * 8 - 6 * Math.PI * 6.25 * 8, h.Volume(), 0);
    }

    [Fact]
    public async Task RefusesAViewOrientationOrStyleItDoesNotKnowInsteadOfCapturingTheCurrentView()
    {
        var h = new TestHost();
        Assert.Matches(new Regex("^Error: orientation: one of front, back"), (await h.Call("capture_view", J("""{"orientation":"side"}"""), false)).Content);
        Assert.Matches(new Regex("^Error: style: one of shadedEdges"), (await h.Call("capture_view", J("""{"style":"xray"}"""), false)).Content);
    }

    [Fact]
    public async Task ReportsTheExactAreaOfProfilesBoundedByCirclesArcsAndSplines()
    {
        var h = new TestHost();
        var r = await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","corner1":[0,0],"corner2":[60,40]},{"type":"circle","center":[15,20],"radius":10},{"type":"slot","center":[100,20],"length":20,"width":6},{"type":"spline","id":"sp","points":[[0,100],[10,110],[20,100]]},{"type":"line","from":[20,100],"to":[0,100]}]}"""));
        // 60 x 40 less a circle of radius 10 (its polygon made it 2086.065), and a 20 x 6 slot.
        Assert.Contains($"area {Units.Num(2400 - Math.PI * 100, 3)} mm², x 0 to 60", r.Content);
        Assert.Contains($"area {Units.Num(120 + Math.PI * 9, 3)} mm², x 87 to 113", r.Content);
        // The spline's region, by the area of its Beziers' polygon drawn finely.
        var sk = h.Store.Feature<SketchFeature>("s1")!;
        var region = Profiles.BuildProfiles(sk.Entities).Regions.First(g => g.Outer.Segs.Any(x => x.K == "bez"));
        var fine = new List<Vec2>();
        foreach (var x in region.Outer.Segs)
        {
            if (x.K == "bez")
            {
                for (var i = 0; i <= 2000; i++)
                {
                    double t = i / 2000.0, u = 1 - t;
                    fine.Add(new Vec2(
                        u * u * u * x.P[0].X + 3 * u * u * t * x.P[1].X + 3 * u * t * t * x.P[2].X + t * t * t * x.P[3].X,
                        u * u * u * x.P[0].Y + 3 * u * u * t * x.P[1].Y + 3 * u * t * t * x.P[2].Y + t * t * t * x.P[3].Y));
                }
            }
            else fine.Add(x.K == "line" ? x.A : new Vec2(0, 0));
        }
        var sum = 0.0;
        for (var i = 0; i < fine.Count; i++)
        {
            var p = fine[i];
            var q = fine[(i + 1) % fine.Count];
            sum += p.X * q.Y - q.X * p.Y;
        }
        var polyArea = Math.Abs(sum / 2);
        var shown = double.Parse(Regex.Match(r.Content, "area ([\\d.]+) mm², x 0 to 20").Groups[1].Value, CultureInfo.InvariantCulture);
        H.CloseTo(polyArea, shown, 2);
    }

    [Fact]
    public async Task RefusesAFractionalNumberOfPatternInstancesInsteadOfRoundingIt()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"top","shapes":[{"type":"circle","center":[0,0],"radius":40}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":8}"""));
        await h.Call("add_hole", Arg(new { on = TopFace(h), points = new[] { new[] { 30, 8, 0 } }, diameter = 5 }));
        var hole = h.Store.Doc.Features[^1].Id;
        var volume = h.Volume();
        foreach (var count in new JsonNode[] { 2.5, "=7/2" })
        {
            var r = await h.Call("add_circular_pattern", new JsonObject { ["features"] = StrArr(hole), ["axis"] = "y", ["count"] = count }, false);
            Assert.False(r.Ok);
            Assert.Matches(new Regex(@"count: a whole number of instances, not (2\.5|3\.5)"), r.Content);
        }
        Assert.Equal(hole, h.Store.Doc.Features[^1].Id);
        H.CloseTo(volume, h.Volume(), 6);
        await h.Call("add_circular_pattern", new JsonObject { ["features"] = StrArr(hole), ["axis"] = "y", ["count"] = "=6" });
    }

    [Fact]
    public async Task WorksInThePartsUnits()
    {
        var h = new TestHost();
        await h.Call("set_part", J("""{"units":"IPS","material":"Aluminum 6061"}"""));
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","corner1":[0,0],"corner2":[2,1]}]}"""));
        var r = await h.Call("add_extrude", J("""{"sketch":"s1","depth":"0.5in"}"""));
        H.CloseTo(2 * 1 * 0.5 * Math.Pow(25.4, 3), h.Volume(), 0);
        Assert.Contains("size 2 × 1 × 0.5 in", r.Content);
        var m = await h.Call("mass_properties", new JsonObject());
        Assert.Matches(new Regex(@"Mass 0\.0975\d* lb"), m.Content);
    }

    [Fact]
    public async Task CountsAndWeighsSurfaceBodiesApartFromTheSolid()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","corner1":[0,0],"corner2":[20,10]}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":5}"""));
        var solid = (await h.Call("get_model", new JsonObject())).Content;
        var faces = int.Parse(Regex.Match(solid, @"Body: (\d+) faces").Groups[1].Value);
        Assert.Equal(6, faces);
        Assert.DoesNotMatch(new Regex("surface bod"), solid);
        // A 30 × 40 extruded surface from an open line beside the block, made outside the assistant.
        h.Store.Change("Surface", d =>
        {
            d.Features.Add(new SketchFeature
            {
                Id = "sk9",
                Name = "Line",
                Plane = PlaneRef.OfBase(BasePlane.top),
                Constraints = new(),
                Entities = new List<SkEntity>
                {
                    new SkPoint { Id = "a", X = 50, Y = 0 },
                    new SkPoint { Id = "b", X = 80, Y = 0 },
                    new SkLine { Id = "l", A = "a", B = "b" },
                },
            });
            var sf = (SurfaceExtrudeFeature)Surfaces.NewSurfaceFeature(FeatureType.surfaceExtrude, "u9", "Surface-Extrude1", 40);
            sf.Sketch = "sk9";
            d.Features.Add(sf);
        });
        await h.Settle();
        var model = (await h.Call("get_model", new JsonObject())).Content;
        Assert.Matches(new Regex(@"Body: 6 faces, 12 edges; 1 surface body apart from the solid \(1 faces, 4 edges\)"), model);
        var m = (await h.Call("mass_properties", new JsonObject())).Content;
        Assert.Matches(new Regex(@"Volume 1000 mm³"), m);
        Assert.Matches(new Regex(@"Surface bodies: area 1200 mm², not included in the values above"), m);
        // Surfaces alone: no solid.
        h.Store.Change("Delete", d => d.Features.RemoveAll(f => f.Type == FeatureType.extrude));
        await h.Settle();
        Assert.Matches(new Regex(@"no solid, only surface bodies \(area 1200 mm²\)"), (await h.Call("mass_properties", new JsonObject())).Content);
        Assert.Matches(new Regex(@"Body: no solid; 1 surface body"), (await h.Call("get_model", new JsonObject())).Content);
    }

    [Fact]
    public async Task EditsAFeatureReadsItBackAndDeletesWithDependents()
    {
        var (h, _) = await Plate();
        var f = h.Store.Doc.Features[1].Id;
        await h.Call("edit_feature", J("""{"feature":"Plate","params":{"depth":20,"end":"mid_plane"}}"""));
        H.CloseTo(-10, h.Bbox!.Min.Y);
        var model = await h.Call("get_model", new JsonObject { ["features"] = StrArr(f) });
        Assert.Contains("\"end\":\"mid_plane\"", model.Content);
        Assert.Contains("\"depth\":20", model.Content);
        var del = await h.Call("delete_features", J("""{"features":["s1"]}"""), false);
        Assert.Matches(new Regex("depend"), del.Content);
        await h.Call("delete_features", J("""{"features":["s1"],"with_dependents":true}"""));
        Assert.Empty(h.Store.Doc.Features);
    }

    [Fact]
    public async Task DescribesASketchWithCoordinatesStatusAndProfiles()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"slot","id":"sl","center":[0,0],"length":40,"width":10},{"type":"point","id":"pin","at":[0,20]}]}"""));
        var r = await h.Call("get_sketch", J("""{"sketch":"s1"}"""));
        Assert.Contains("sl_l0 line", r.Content);
        Assert.Matches(new Regex("Closed profiles: 1 region"), r.Content);
        Assert.Contains("Stand-alone points (hole centres): pin(0, 20)", r.Content);
    }

    [Fact]
    public async Task TurnsAStepIntoASketchFilletAndAnOffset()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","id":"r","corner1":[0,0],"corner2":[40,20]}]}"""));
        await h.Call("edit_sketch", J("""{"sketch":"s1","fillets":[{"point":"r_p2","radius":5}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":10}"""));
        H.CloseTo((800 - (25 - (Math.PI * 25) / 4)) * 10, h.Volume(), 1);
    }

    [Fact]
    public async Task RefusesArgumentsAToolDoesNotTakeInsteadOfSkippingThem()
    {
        var (h, _) = await Plate();
        // A misspelt depth left the plate as it was and reported "Updated".
        var typo = await h.Call("edit_feature", J("""{"feature":"f2","params":{"depht":20}}"""), false);
        Assert.False(typo.Ok);
        Assert.Matches(new Regex(@"f2 \(extrude\) does not take params\.depht\. It takes: sketch, cut, end, depth"), typo.Content);
        var text = await h.Call("edit_feature", J("""{"feature":"f2","params":"{\"depth\": 20}"}"""), false);
        Assert.Matches(new Regex("params: an object"), text.Content);
        var add = await h.Call("add_extrude", J("""{"sketch":"s1","depth":5,"revrse":true}"""), false);
        Assert.Matches(new Regex("add_extrude does not take revrse"), add.Content);
        Assert.Equal(2, h.Store.Doc.Features.Count);
        // Unset optional arguments are fine.
        await h.Call("edit_feature", J("""{"feature":"f2","params":{"depth":20},"note":null}"""));
        H.CloseTo(80000, h.Volume(), 3);
    }

    [Fact]
    public async Task RefusesASketchRelationOrFilletThatNamesNothingInsteadOfReportingItDone()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","id":"r","corner1":[0,0],"corner2":[40,20]}]}"""));
        var rel = await h.Call("edit_sketch", J("""{"sketch":"s1","relations":[{"type":"horizontal","refs":[]}]}"""), false);
        Assert.Matches(new Regex(@"relations\[0\]\.refs: give the entity ids"), rel.Content);
        var fil = await h.Call("edit_sketch", J("""{"sketch":"s1","fillets":[{"radius":2}]}"""), false);
        Assert.Matches(new Regex(@"fillets\[0\]\.point: give the corner point id"), fil.Content);
    }

    [Fact]
    public async Task RefusesACollapsedMirrorAxisAndAllowsRetryAfterRestoringItsEndpoints()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","auto_relations":false,"shapes":[{"type":"centerline","id":"axis","from":[0,-10],"to":[0,10]},{"type":"line","id":"source","from":[3,1],"to":[6,4]}]}"""));
        await h.Call("edit_sketch", J("""{"sketch":"s1","move_points":[{"point":"axis_a","to":[0,0]},{"point":"axis_b","to":[0,0]}]}"""));
        var before = JsonSerializer.Serialize(h.Store.Feature<SketchFeature>("s1"), ParametricJson.Options);
        var undo = h.Store.UndoLabel;
        var r = await h.Call("edit_sketch", J("""{"sketch":"s1","mirrors":[{"entities":["source"],"axis":"axis"}]}"""), false);
        Assert.False(r.Ok);
        Assert.Contains("choose a line with distinct endpoints", r.Content);
        Assert.Equal(before, JsonSerializer.Serialize(h.Store.Feature<SketchFeature>("s1"), ParametricJson.Options));
        Assert.Equal(undo, h.Store.UndoLabel);
        await h.Call("edit_sketch", J("""{"sketch":"s1","move_points":[{"point":"axis_a","to":[0,-10]},{"point":"axis_b","to":[0,10]}],"mirrors":[{"entities":["source"],"axis":"axis"}]}"""));
        var points = h.Store.Feature<SketchFeature>("s1")!.Entities.Where(e => e.T == "point").Cast<SkPoint>().Select(e => new[] { e.X, e.Y }).ToList();
        Assert.Contains(points, p => p[0] == -3 && p[1] == 1);
        Assert.Contains(points, p => p[0] == -6 && p[1] == 4);
    }

    [Fact]
    public async Task SaysWhenAVariableInAShapeSizeOrCoordinateWasUsedAsAValueNotLinked()
    {
        var h = new TestHost();
        await h.Call("set_variables", J("""{"set":[{"name":"R","value":7}]}"""));
        var r = await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"circle","id":"c","center":[0,0],"radius":"=R"}]}"""));
        Assert.Matches(new Regex("shapes\\[0\\] \\(circle\\)\\.radius: \"=R\" was used as its value now, 7 mm.*add a dimension with value \"=R\""), r.Content);
        var hole = await h.Call("add_extrude", J("""{"sketch":"s1","depth":5}"""));
        Assert.True(hole.Ok);
        var top = TopFace(h);
        var holes = await h.Call("add_hole", Arg(new { on = top, points = new object[] { new object[] { "=R/2", 0 } }, diameter = 2 }));
        Assert.Matches(new Regex("points\\[0\\]\\[0\\]: \"=R/2\" was used as its value now, 3\\.5 mm"), holes.Content);
    }

    [Fact]
    public async Task ReportsMetreCoordinatesToTheSamePrecisionAsMillimetreOnes()
    {
        var h = new TestHost();
        await h.Call("set_part", J("""{"units":"MKS"}"""));
        // 12.345 mm: shown as 0.01235 m, a line drawn to the reported point missed the corner by 5 µm.
        var r = await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","id":"r","corner1":[0,0],"corner2":[0.012345,0.02]}]}"""));
        Assert.Contains("r_p1(0.012345, 0)", r.Content);
        // A 12.345 x 20 x 10 mm block: its volume in m³ was reported as 0.
        var x = await h.Call("add_extrude", J("""{"sketch":"s1","depth":0.01}"""));
        Assert.Contains("Volume 0.000002469 m³", x.Content);
        Assert.Matches(new Regex(@"surface area 0\.00\d+ m²"), (await h.Call("mass_properties", new JsonObject())).Content);
    }

    [Fact]
    public async Task CutsAndDrillsToADepthThatIsGivenAlsoWhenChangingAThroughAllOne()
    {
        var (h, _) = await Plate();
        await h.Call("create_sketch", Arg(new { plane = TopFace(h), shapes = new object[] { new { type = "circle", center = new[] { 10, 10, 5 }, radius = 5 } } }));
        await h.Call("add_extrude", Arg(new { sketch = h.Store.Doc.Features[^1].Id, cut = true, depth = 3 }));
        H.CloseTo(40000 - Math.PI * 25 * 3, h.Volume(), 1);
        var cut = h.Store.Doc.Features[^1].Id;
        await h.Call("edit_feature", Arg(new { feature = cut, @params = new { end = "through_all" } }));
        H.CloseTo(40000 - Math.PI * 25 * 10, h.Volume(), 1);
        await h.Call("edit_feature", Arg(new { feature = cut, @params = new { depth = 4 } }));
        H.CloseTo(40000 - Math.PI * 25 * 4, h.Volume(), 1);
        await h.Call("add_hole", Arg(new { on = TopFace(h), points = new[] { new[] { -20, 10, 0 } }, diameter = 6 }));
        var hole = h.Store.Doc.Features[^1].Id;
        H.CloseTo(40000 - Math.PI * 25 * 4 - Math.PI * 9 * 10, h.Volume(), 1);
        await h.Call("edit_feature", Arg(new { feature = hole, @params = new { depth = 3 } }));
        H.CloseTo(40000 - Math.PI * 25 * 4 - Math.PI * 9 * 3, h.Volume(), 1);
    }

    [Fact]
    public async Task RefusesHoleCentresItWouldDropInsteadOfDrillingElsewhereAndReportingItDone()
    {
        var (h, _) = await Plate();
        await h.Call("create_sketch", J("""{"plane":"top","shapes":[{"type":"point","at":[0,0]}]}"""));
        var sk = h.Store.Doc.Features[^1].Id;
        var r = await h.Call("add_hole", Arg(new { sketch = sk, points = new[] { new[] { 10, 10 }, new[] { 20, 10 } }, diameter = 4 }), false);
        Assert.False(r.Ok);
        Assert.Matches(new Regex("not both.*edit_sketch"), r.Content);
        await h.Call("add_hole", Arg(new { on = TopFace(h), points = new[] { new[] { -30, 10, -15 } }, diameter = 6 }));
        var hole = h.Store.Doc.Features[^1].Id;
        var e = await h.Call("edit_feature", Arg(new { feature = hole, @params = new { on = TopFace(h), points = new[] { new[] { 30, 10, 15 } } } }), false);
        Assert.False(e.Ok);
        Assert.Matches(new Regex(@"stand-alone points of its sketch s\d+: move or add them with edit_sketch"), e.Content);
        H.CloseTo(40000 - Math.PI * 9 * 10, h.Volume(), 1);
    }

    [Fact]
    public async Task GivesARevolvesArgumentsInAFormEditFeatureTakesBack()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"centerline","from":[0,0],"to":[0,30]},{"type":"rectangle","corner1":[10,0],"corner2":[20,25]}]}"""));
        await h.Call("add_revolve", J("""{"sketch":"s1","angle":360}"""));
        var m = await h.Call("get_model", J("""{"features":["f2"]}"""));
        var args = JsonNode.Parse(Regex.Match(m.Content, "Arguments: (.*)").Groups[1].Value)!.AsObject();
        Assert.True(args.ContainsKey("axis"));
        Assert.Null(args["axis"]);
        var p = (JsonObject)args.DeepClone();
        p["angle"] = 180;
        await h.Call("edit_feature", new JsonObject { ["feature"] = "f2", ["params"] = p });
        H.CloseTo((Math.PI * (400 - 100) * 25) / 2, h.Volume(), 0);
    }

    [Fact]
    public async Task SaysWhenRelationsPutAMovedPointBack()
    {
        var (h, _) = await Plate();
        // A centre at the face's origin gets a coincident-with-origin relation.
        await h.Call("create_sketch", Arg(new
        {
            plane = TopFace(h),
            shapes = new object[]
            {
                new { type = "circle", id = "c", center = new[] { 0, 10, 0 }, radius = 5 },
                new { type = "point", id = "free", at = new[] { 5, 10, 5 } },
            },
        }));
        var sk = h.Store.Doc.Features[^1].Id;
        var r = await h.Call("edit_sketch", Arg(new
        {
            sketch = sk,
            move_points = new object[]
            {
                new { point = "c_c", to = new[] { 20, 10, 0 } },
                new { point = "free", to = new[] { 10, 10, 10 } },
            },
        }));
        var c = h.Store.Feature<SketchFeature>(sk)!.Entities.First(e => e.Id == "c_c");
        var cp = Assert.IsType<SkPoint>(c);
        H.CloseTo(0, cp.X, 9);
        H.CloseTo(0, cp.Y, 9);
        Assert.Matches(new Regex("move_points: c_c was moved to .*but its relations or dimensions put it back"), r.Content);
        Assert.DoesNotMatch(new Regex("free was moved"), r.Content);
    }

    [Fact]
    public async Task ReportsAWarningTheChangeLeavesOnAnotherFeature()
    {
        var (h, _) = await Plate();
        await h.Call("create_sketch", Arg(new { plane = TopFace(h), shapes = new object[] { new { type = "circle", id = "c", center = new[] { 10, 10, 5 }, radius = 5 } } }));
        var sk = h.Store.Doc.Features[^1].Id;
        await h.Call("add_extrude", Arg(new { sketch = sk, cut = true }));
        var cut = h.Store.Doc.Features[^1].Id;
        var r = await h.Call("edit_sketch", Arg(new { sketch = sk, move_points = new object[] { new { point = "c_c", to = new[] { 200, 10, 0 } } } }));
        Assert.Matches(new Regex($"New warnings on other features: {cut}: .*does not remove any material"), r.Content);
        // Unchanged warnings are not repeated.
        var again = await h.Call("edit_sketch", Arg(new { sketch = sk, name = "Moved" }));
        Assert.DoesNotMatch(new Regex("New warnings"), again.Content);
    }

    [Fact]
    public async Task KeepsThePrecisionOfASmallPartsMassInKilogramsAndPounds()
    {
        var h = new TestHost();
        await h.Call("set_part", J("""{"units":"MKS","material":"Aluminum 6061"}"""));
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","corner1":[0,0],"corner2":[0.01,0.01]}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":0.0012345}"""));
        // 1.2345e-7 m³ × 2700 kg/m³ = 0.000333315 kg (it read 0.0003 kg).
        Assert.Matches(new Regex(@"Mass 0\.000333315 kg"), (await h.Call("mass_properties", new JsonObject())).Content);
        await h.Call("set_part", J("""{"units":"MMGS"}"""));
        Assert.Matches(new Regex(@"Mass 0\.333315 g"), (await h.Call("mass_properties", new JsonObject())).Content);
    }

    [Fact]
    public async Task GivesFeatureArgumentsInMetresToThePrecisionResultsUse()
    {
        var h = new TestHost();
        await h.Call("set_part", J("""{"units":"MKS"}"""));
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","corner1":[0,0],"corner2":[0.01,0.01]}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":0.0012345}"""));
        // It read 0.001234: a model copying the arguments back moved the geometry.
        Assert.Contains("\"depth\":0.0012345", (await h.Call("get_model", J("""{"features":["f2"]}"""))).Content);
        await h.Call("set_part", J("""{"units":"MMGS"}"""));
        Assert.Contains("\"depth\":1.2345", (await h.Call("get_model", J("""{"features":["f2"]}"""))).Content);
    }

    [Fact]
    public async Task SizesACounterboreFromADiameterGivenAsAVariable()
    {
        var h = new TestHost();
        await h.Call("set_part", J("""{"units":"IPS"}"""));
        await h.Call("set_variables", J("""{"set":[{"name":"D","value":0.5}]}"""));
        await h.Call("create_sketch", J("""{"plane":"top","shapes":[{"type":"rectangle","center":[0,0],"width":3,"height":2}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":1}"""));
        // The defaults came from a 5 mm hole, so the counterbore was smaller than the 12.7 mm hole.
        var r = await h.Call("add_hole", Arg(new { on = TopFace(h), points = new[] { new[] { 0, 1, 0 } }, diameter = "=D", kind = "counterbore" }));
        Assert.True(r.Ok);
        var hole = (HoleFeature)h.Store.Doc.Features[^1];
        Assert.Equal("=D", hole.Diameter.Text);
        Assert.True(hole.Diameter.IsExpr);
        H.CloseTo(12.7 * 1.8, hole.CbDiameter.Number, 6);
    }

    [Fact]
    public async Task MeasuresTheAngleBetweenAnEdgeAndAFaceAsTheEdgesAngleToTheFace()
    {
        var (h, _) = await Plate();
        var top = TopFace(h);
        var inTop = h.Edges.First(x => x.Dir is Vec3 d && Math.Abs(d.X) > 0.99 && x.A.Y > 9).Name;
        var upright = h.Edges.First(x => x.Dir is Vec3 d && Math.Abs(d.Y) > 0.99).Name;
        Assert.Matches(new Regex("Angle between the edge and the face's plane: 0°"), (await h.Call("measure", Arg(new { a = top, b = inTop }))).Content);
        Assert.Matches(new Regex("Angle between the edge and the face's plane: 90°"), (await h.Call("measure", Arg(new { a = upright, b = top }))).Content);
        Assert.Matches(new Regex("Angle between their directions: 90°"), (await h.Call("measure", Arg(new { a = inTop, b = upright }))).Content);
    }

    [Fact]
    public async Task ListsWhatFindGeometryWasAskedForAndRefusesAFaceThatDoesNotExist()
    {
        var (h, _) = await Plate();
        Assert.Matches(new Regex("^12 of 12 edges match"), (await h.Call("find_geometry", J("""{"kind":"edge"}"""))).Content);
        Assert.Matches(new Regex("kind: \"faces\" or \"edges\""), (await h.Call("find_geometry", J("""{"kind":"vertices"}"""), false)).Content);
        var r = await h.Call("find_geometry", J("""{"kind":"edges","of_face":"nope"}"""), false);
        Assert.False(r.Ok);
        Assert.DoesNotMatch(new Regex("edges match"), r.Content);
        Assert.Matches(new Regex("^4 of 12 edges match"), (await h.Call("find_geometry", Arg(new { kind = "edges", of_face = TopFace(h) }))).Content);
    }

    [Fact]
    public async Task NamesAddHolesOwnArgumentWhenAHoleCentreIsMalformed()
    {
        var (h, _) = await Plate();
        var r = await h.Call("add_hole", Arg(new { on = TopFace(h), points = new[] { 0, 10, 0 }, diameter = 6 }), false);
        Assert.Matches(new Regex("^Error: points\\[0\\]: expected"), r.Content);
    }

    [Fact]
    public async Task DescribesOnlyTheFeaturesAskedAboutWithoutTheWholePartAgain()
    {
        var (h, _) = await Plate();
        await h.Call("add_hole", Arg(new { on = TopFace(h), points = new[] { new[] { 0, 10, 0 } }, diameter = 3, name = "Pin" }));
        var all = await h.Call("get_model", new JsonObject());
        Assert.Contains("Features in build order:", all.Content);
        Assert.Contains("\"Pin\" hole", all.Content);
        var one = await h.Call("get_model", J("""{"features":["Plate"]}"""));
        Assert.DoesNotContain("Features in build order:", one.Content);
        Assert.DoesNotContain("Pin", one.Content);
        Assert.Matches(new Regex("^Part \"Part1\""), one.Content);
        Assert.Matches(new Regex(@"Body: \d+ faces"), one.Content);
        Assert.Matches(new Regex("f2 \"Plate\" \\(extrude\\) → ok\nArguments: \\{\"sketch\":\"s1\""), one.Content);
        Assert.Contains("Faces of f2", one.Content);
    }

    [Fact]
    public async Task TakesBackTheArgumentsGetModelGivesAlsoWhenWhatTheyNameIsGoneFromTheFinalBody()
    {
        var (h, _) = await Plate();
        var list = await h.Call("find_geometry", J("""{"kind":"edges","direction":[0,1,0]}"""));
        var names = Regex.Matches(list.Content, @"^- (\S+) \| line", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        await h.Call("add_fillet", new JsonObject { ["edges"] = StrArr(names.Take(3).ToArray()), ["radius"] = 5 });
        // The filleted edges are gone after the fillet: "no edge named" refused the arguments as given.
        var args = JsonNode.Parse(Regex.Match((await h.Call("get_model", J("""{"features":["f3"]}"""))).Content, "Arguments: (.*)").Groups[1].Value)!.AsObject();
        var p = (JsonObject)args.DeepClone();
        p["radius"] = 3;
        await h.Call("edit_feature", new JsonObject { ["feature"] = "f3", ["params"] = p });
        H.CloseTo(40000 - 3 * (9 - (Math.PI * 9) / 4) * 10, h.Volume(), 1);
        // A new name still resolves against the body, and one that is neither stored nor there is refused.
        var e2 = (JsonArray)args["edges"]!.DeepClone();
        e2.Add(names[3]);
        await h.Call("edit_feature", new JsonObject { ["feature"] = "f3", ["params"] = new JsonObject { ["edges"] = e2 } });
        H.CloseTo(40000 - 4 * (9 - (Math.PI * 9) / 4) * 10, h.Volume(), 1);
        var e3 = (JsonArray)args["edges"]!.DeepClone();
        e3.Add("f2:side:base_l9|f2:cap1");
        var stale = await h.Call("edit_feature", new JsonObject { ["feature"] = "f3", ["params"] = new JsonObject { ["edges"] = e3 } }, false);
        Assert.Matches(new Regex("edges\\[3\\]: no edge named \"f2:side:base_l9\\|f2:cap1\""), stale.Content);
        // A pattern whose direction edge a later chamfer took away.
        await h.Call("add_hole", Arg(new { on = TopFace(h), points = new[] { new[] { -20, 10, 0 } }, diameter = 4 }));
        var hole = h.Store.Doc.Features[^1].Id;
        var edge = h.Edges.First(x => x.Dir is Vec3 d && Math.Abs(d.X) > 0.99 && x.A.Y > 9).Name;
        await h.Call("add_linear_pattern", Arg(new { features = new[] { hole }, direction = edge, spacing = 10, count = 3 }));
        var pat = h.Store.Doc.Features[^1].Id;
        await h.Call("add_chamfer", Arg(new { edges = new[] { edge }, distance = 1 }));
        var pargs = JsonNode.Parse(Regex.Match((await h.Call("get_model", new JsonObject { ["features"] = StrArr(pat) })).Content, "Arguments: (.*)").Groups[1].Value)!.AsObject();
        var pp = (JsonObject)pargs.DeepClone();
        pp["count"] = 4;
        await h.Call("edit_feature", new JsonObject { ["feature"] = pat, ["params"] = pp });
        Assert.Equal(3, h.Faces.Count(f => f.Feature == pat));
    }

    [Fact]
    public async Task RefusesAFindGeometryFilterThatDoesNotApplyToTheKindListed()
    {
        var (h, _) = await Plate();
        // These were ignored: "12 of 12 edges match" for edges with a normal.
        Assert.Matches(new Regex("^Error: normal: faces only; for edges use direction"), (await h.Call("find_geometry", J("""{"kind":"edges","normal":[0,1,0]}"""), false)).Content);
        Assert.Matches(new Regex("^Error: direction: edges only; for faces use normal"), (await h.Call("find_geometry", J("""{"kind":"faces","direction":[0,1,0]}"""), false)).Content);
        Assert.Matches(new Regex("^Error: of_face: edges only"), (await h.Call("find_geometry", Arg(new { kind = "faces", of_face = TopFace(h) }), false)).Content);
    }

    [Fact]
    public async Task TakesFindGeometryTypesInOtherWordsAndSaysWhichTypesThereAre()
    {
        var (h, _) = await Plate();
        // "planar" and "Line" matched nothing, with no hint why.
        Assert.Matches(new Regex("^6 of 6 faces match"), (await h.Call("find_geometry", J("""{"kind":"faces","type":"planar"}"""))).Content);
        Assert.Matches(new Regex("^12 of 12 edges match"), (await h.Call("find_geometry", J("""{"kind":"edges","type":"Line"}"""))).Content);
        Assert.Matches(new Regex("^0 of 6 faces match\\. Face types in the body: plane\\."), (await h.Call("find_geometry", J("""{"kind":"faces","type":"cylinder"}"""))).Content);
    }

    [Fact]
    public async Task RefusesAFeatureNameThatAnotherFeatureOrABasePlaneAnswersTo()
    {
        var (h, _) = await Plate();
        // Renamed "s1", the extrude could no longer be named: "s1" always found the sketch.
        Assert.Matches(new Regex("^Error: name: \"s1\" is the id of s1"), (await h.Call("edit_feature", J("""{"feature":"f2","name":"s1"}"""), false)).Content);
        Assert.Matches(new Regex("^Error: name: \"top\" names the base plane top"), (await h.Call("add_plane", J("""{"reference":"front","offset":20,"name":"top"}"""), false)).Content);
        Assert.Matches(new Regex("^Error: name: \"plate\" is already the name of f2"), (await h.Call("create_sketch", J("""{"plane":"front","name":"plate","shapes":[{"type":"point","at":[0,0]}]}"""), false)).Content);
        Assert.Matches(new Regex("already the name of f2"), (await h.Call("edit_sketch", J("""{"sketch":"s1","name":"Plate"}"""), false)).Content);
        Assert.Equal(new[] { "Sketch1", "Plate" }, h.Store.Doc.Features.Select(f => f.Name).ToArray());
        // A feature keeps its own name, in any case.
        await h.Call("edit_feature", J("""{"feature":"f2","name":"PLATE"}"""));
        await h.Call("edit_feature", J("""{"feature":"f2","name":"Base plate"}"""));
        Assert.Equal("Base plate", h.Store.Feature("f2")!.Name);
    }

    [Fact]
    public async Task DescribesALongSketchInPartsEveryPointStillGivenWithItsIdAndCoordinates()
    {
        var h = new TestHost();
        var pts = new JsonArray();
        for (var i = 0; i < 400; i++)
        {
            pts.Add(new JsonArray(
                Js.Round(Math.Cos(i / 400.0 * 2 * Math.PI) * 1000) / 10,
                Js.Round(Math.Sin(i / 400.0 * 2 * Math.PI) * 1000) / 10));
        }
        await h.Call("create_sketch", new JsonObject
        {
            ["plane"] = "front",
            ["shapes"] = new JsonArray
            {
                new JsonObject { ["type"] = "polyline", ["id"] = "p", ["points"] = pts, ["closed"] = true },
                new JsonObject { ["type"] = "point", ["id"] = "pin", ["at"] = new JsonArray(0, 0) },
            },
        });
        // All 801 entities came back at once (52,000 characters), every polyline point twice.
        var first = await h.Call("get_sketch", J("""{"sketch":"s1"}"""));
        Assert.True(first.Content.Length < 15000);
        Assert.Matches(new Regex(@"- … 281 more \(get_sketch with from: 120\)"), first.Content);
        var all = new StringBuilder();
        for (var from = 0; from < 401; from += 120) all.Append((await h.Call("get_sketch", new JsonObject { ["sketch"] = "s1", ["from"] = from })).Content);
        Assert.Matches(new Regex("^- pin point \\(0, 0\\)$", RegexOptions.Multiline), all.ToString());
        var listed = Regex.Matches(all.ToString(), @"\b(p_p\d+)\(-?[\d.]+, -?[\d.]+\)").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Equal(400, listed.Count);
    }

    [Fact]
    public async Task GivesTheSketchesOwnSizesWhenAnEditCannotBeSolved()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","id":"r","corner1":[0,0],"corner2":[40,20]}],"dimensions":[{"refs":["r_l0"],"value":40}]}"""));
        // The sizes came from the failed solve's half-way state: "[r_l0] 35 mm".
        var r = await h.Call("edit_sketch", J("""{"sketch":"s1","dimensions":[{"refs":["r_p0","r_p1"],"type":"hdistance","value":30}]}"""), false);
        // Only the new dimension conflicts: the sketch keeps its shape rather than bending both.
        Assert.Matches(new Regex(@"Problem constraints: d1 D2 hdistance \[r_p0, r_p1\] 40 mm\."), r.Content);
    }

    [Fact]
    public async Task RefusesALengthRadiusOrDiameterOfZeroOrLess()
    {
        var h = new TestHost();
        await h.Call("set_variables", J("""{"set":[{"name":"Gap","value":0}]}"""));
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","id":"r","corner1":[0,0],"corner2":[40,20]},{"type":"circle","id":"c","center":[20,10],"radius":5}],"dimensions":[{"refs":["r_l0"],"value":40}]}"""));
        // A zero length was solved: "Updated sketch s1" with a profile of "area 1.84495e-9 mm², x 0 to 0".
        var zero = await h.Call("edit_sketch", J("""{"sketch":"s1","set_dimensions":[{"dimension":"D1","value":0}]}"""), false);
        Assert.Matches(new Regex("^Error: set_dimensions\\[0\\]\\.value: a distance must be greater than zero"), zero.Content);
        Assert.Matches(new Regex(@"dimensions\[0\]\.value: a diameter must be greater than zero \(=Gap is 0 mm\)"), (await h.Call("edit_sketch", J("""{"sketch":"s1","dimensions":[{"refs":["c"],"value":"=Gap"}]}"""), false)).Content);
        Assert.Matches(new Regex("greater than zero"), (await h.Call("edit_sketch", J("""{"sketch":"s1","dimensions":[{"refs":["r_l1"],"value":-20}]}"""), false)).Content);
        Assert.Single(h.Store.Feature<SketchFeature>("s1")!.Constraints.Where(c => c.Type == "distance"));
    }

    [Fact]
    public async Task ShowsADimensionLinkedToAVariableWithItsExpressionOnce()
    {
        var h = new TestHost();
        await h.Call("set_variables", J("""{"set":[{"name":"W","value":20}]}"""));
        var r = await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"rectangle","id":"r","corner1":[0,0],"corner2":[40,20]}],"dimensions":[{"refs":["r_l0"],"value":"=W*2"}]}"""));
        // It read "D1 distance [r_l0] 40 mm = =W*2".
        Assert.Contains("D1 distance [r_l0] 40 mm (=W*2)", r.Content);
    }

    [Fact]
    public async Task SuggestsEdgesAsWellAsFacesForANameMeasureDoesNotKnow()
    {
        var (h, _) = await Plate();
        var edge = h.Edges.First(e => e.Name.StartsWith("f2:cap1|")).Name;
        // It said "no face named", suggesting only faces, for a misspelt edge name.
        var r = await h.Call("measure", Arg(new { a = edge + "x", b = TopFace(h) }), false);
        Assert.Matches(new Regex("^Error: a: no face or edge named \".*x\" in the current model\\. Similar names: .*\\|.*Use find_geometry"), r.Content);
        Assert.Contains(edge, r.Content);
    }

    [Fact]
    public async Task ChangesOnlyTheSecondDirectionsArgumentsThatAreGiven()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"circle","center":[0,0],"radius":5}]}"""));
        await h.Call("add_extrude", J("""{"sketch":"s1","depth":10,"direction2":{"end":"blind","depth":4}}"""));
        // "direction2.depth is required for a blind second direction", though it had one.
        await h.Call("edit_feature", J("""{"feature":"f2","params":{"direction2":{"end":"blind"}}}"""));
        H.CloseTo(-4, h.Bbox!.Min.Z);
        await h.Call("edit_feature", J("""{"feature":"f2","params":{"direction2":{"depth":6}}}"""));
        H.CloseTo(-6, h.Bbox!.Min.Z);
        var fresh = new TestHost();
        await fresh.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"circle","center":[0,0],"radius":5}]}"""));
        Assert.Matches(new Regex(@"direction2\.depth is required"), (await fresh.Call("add_extrude", J("""{"sketch":"s1","depth":10,"direction2":{"end":"blind"}}"""), false)).Content);
    }

    [Fact]
    public async Task RefusesARevolveAngleOver360Degrees()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"centerline","from":[0,0],"to":[0,10]},{"type":"rectangle","corner1":[10,0],"corner2":[15,5]}]}"""));
        // 720 was stored and reported back while the kernel built 360.
        Assert.Matches(new Regex("^Error: angle: at most 360"), (await h.Call("add_revolve", J("""{"sketch":"s1","angle":720}"""), false)).Content);
        await h.Call("add_revolve", J("""{"sketch":"s1","angle":360}"""));
        var rev = h.Store.Doc.Features[^1].Id;
        Assert.Matches(new Regex("angle: at most 360"), (await h.Call("edit_feature", Arg(new { feature = rev, @params = new { angle = "=400" } }), false)).Content);
    }

    [Fact]
    public async Task SaysPlainlyWhenAnEditFeatureChangesNothing()
    {
        var (h, _) = await Plate();
        // It read "Updated f2 "Plate" → ok." with every argument, then "Nothing changed.".
        var r = await h.Call("edit_feature", J("""{"feature":"Plate","params":{"depth":10}}"""));
        Assert.Equal("Nothing changed: f2 \"Plate\" is already as given.", r.Content);
        Assert.Equal(false, r.Changed);
    }

    [Fact]
    public async Task EndsAnUndoneChangesReasonWithOneFullStop()
    {
        var h = new TestHost();
        await h.Call("create_sketch", J("""{"plane":"front","shapes":[{"type":"circle","center":[0,0],"radius":5}]}"""));
        // "… Use Blind.. It was undone".
        var r = await h.Call("add_extrude", J("""{"sketch":"s1","depth":10,"direction2":{"end":"through_all"}}"""), false);
        Assert.Matches(new Regex("Use Blind\\. It was undone"), r.Content);
    }
}
