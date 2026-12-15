// Ported from reference/everything/src/parametric/tests/assembly-model.test.ts (AGPL-3.0-only).

using System.Text.Json.Nodes;
using BkCad.Parametric.Assembly;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class AssemblyModelTests
{
    private static FaceRef Face(string name) => new() { Name = name, Sig = new FaceSig { Type = "plane", C = Vec3.Zero, Area = 10, N = new Vec3(0, 0, 1) } };
    private static FaceRef Cyl(string name) => new() { Name = name, Sig = new FaceSig { Type = "cylinder", C = Vec3.Zero, Area = 10 } };
    private static EdgeRef Edge(string name) => new() { Name = name, Sig = new EdgeSig { Type = "line", M = Vec3.Zero, Len = 5 } };

    private static MateRef OnFace(string comp, FaceRef face) => new() { Kind = "comp", Comp = comp, Face = face };
    private static MateRef OnEdge(string comp, EdgeRef edge) => new() { Kind = "comp", Comp = comp, Edge = edge };
    private static MateRef OnPoint(string comp, Vec3 p) => new() { Kind = "comp", Comp = comp, Point = p };
    private static MateRef OnComp(string comp) => new() { Kind = "comp", Comp = comp };
    private static MateRef OnPlane(BasePlane plane) => new() { Kind = "plane", Plane = plane };

    private static JsonObject FaceJson(string name) => new()
    {
        ["name"] = name,
        ["sig"] = new JsonObject { ["type"] = "plane", ["c"] = new JsonArray(0, 0, 0), ["area"] = 10, ["n"] = new JsonArray(0, 0, 1) },
    };

    private static JsonObject MateOf(JsonObject d, string id) =>
        ((JsonArray)d["mates"]!).OfType<JsonObject>().First(m => m["id"]!.GetValue<string>() == id);

    private static JsonObject StudyOf(JsonObject d) => (JsonObject)((JsonArray)d["studies"]!)[0]!;

    private static JsonObject MotorOf(JsonObject d, int i) => (JsonObject)((JsonArray)StudyOf(d)["motors"]!)[i]!;

    private static void Throws(Action act, string pattern)
    {
        Exception? caught = null;
        try { act(); } catch (Exception e) { caught = e; }
        Assert.NotNull(caught);
        Assert.Matches(pattern, caught!.Message);
    }

    private static string ReplaceFirstP(string text)
    {
        var key = (char)34 + "p" + (char)34 + ":[";
        var i = text.IndexOf(key, StringComparison.Ordinal);
        var start = i + key.Length;
        var end = text.IndexOf(']', start);
        return text[..start] + "1e999,0,0" + text[end..];
    }

    private static AssemblyDocument Sample()
    {
        var doc = AssemblyModel.NewAssembly("Hinge");
        var block = Document.NewDocument("Block");
        block.Material = new MaterialRef { Name = "Steel", Density = 7800 };
        var pin = Document.NewDocument("Pin");
        doc.Blobs["a1"] = Document.SerializeDocument(block);
        doc.Blobs["a2"] = Document.SerializeDocument(pin);
        doc.Parts = new List<AsmPart>
        {
            new() { Id = "p1", Name = "Block", Source = new PartSource { Type = "local", Id = "part-1" }, Version = new PartVersion { Modified = 5, Size = 10 }, Blob = "a1", Color = "#b8c4d2" },
            new() { Id = "p2", Name = "Pin", Source = new PartSource { Type = "cloud", Path = "/u/Parts/Pin.parametric" }, Version = null, Blob = "a2", Color = "#e0a85a" },
        };
        doc.Components = new List<AsmComponent>
        {
            new() { Id = "c3", Name = "Block<1>", Part = "p1", Placement = new Placement { P = new Vec3(0, 0, 0), Q = new Quat(0, 0, 0, 1) }, Fixed = true },
            new() { Id = "c4", Name = "Pin<1>", Part = "p2", Placement = new Placement { P = new Vec3(10, 10, 0), Q = Vec.QAxisAngle(new Vec3(1, 0, 0), 0.3) }, Fixed = false },
            new() { Id = "c5", Name = "Pin<2>", Part = "p2", Placement = new Placement { P = new Vec3(30, 10, 0), Q = new Quat(0, 0, 0, 1) }, Fixed = false, Hidden = true },
            new() { Id = "c6", Name = "Pin<3>", Part = "p2", Placement = new Placement { P = new Vec3(50, 10, 0), Q = new Quat(0, 0, 0, 1) }, Fixed = false, Suppressed = true },
        };
        doc.Mates = new List<Mate>
        {
            new()
            {
                Id = "m7", Name = "Concentric1", Type = "concentric",
                A = OnFace("c3", new FaceRef { Name = "E1:side:h", Sig = new FaceSig { Type = "cylinder", C = new Vec3(10, 10, 5), Area = 250 } }),
                B = OnFace("c4", new FaceRef { Name = "E1:side:k", Sig = new FaceSig { Type = "cylinder", C = new Vec3(0, 0, 15), Area = 750 } }),
                Aligned = true,
            },
            new()
            {
                Id = "m8", Name = "Distance1", Type = "distance",
                A = OnPlane(BasePlane.front),
                B = OnEdge("c4", new EdgeRef { Name = "a|b", Sig = new EdgeSig { Type = "circle", M = Vec3.Zero, Len = 25 } }),
                Aligned = false, Value = new Param("=Gap*2"), Flip = true,
            },
            new()
            {
                Id = "m9", Name = "Lock1", Type = "lock",
                A = OnComp("c3"), B = OnComp("c5"), Aligned = true,
                Rel = new Placement { P = new Vec3(30, 10, 0), Q = new Quat(0, 0, 0, 1) },
                Suppressed = true,
            },
        };
        doc.Explode = new List<ExplodeStep>
        {
            new() { Id = "x10", Name = "Explode Step1", Comps = new List<string> { "c4" }, Dir = new Vec3(0, 0, 1), Distance = new Param(50) },
        };
        doc.Exploded = true;
        doc.Variables = new List<Variable> { new() { Id = "v11", Name = "Gap", Expr = "2" } };
        return doc;
    }

    // ---------- assembly documents ----------

    [Fact]
    public void RoundTripsThroughTheFileFormatAndKeepsThePartsItEmbeds()
    {
        var doc = Sample();
        var text = Document.SerializeDocument(doc);
        Assert.True(text.StartsWith("{" + (char)34 + "format" + (char)34 + ":" + (char)34 + AsmConst.ASSEMBLY_FORMAT + (char)34), text[..Math.Min(160, text.Length)]);
        var back = AssemblyModel.ParseAssembly(text);
        var expected = JsonNode.Parse(Document.SerializeDocument(doc))!.AsObject();
        expected["nextId"] = 12.0;
        Assert.Equal(expected.ToJsonString(), JsonNode.Parse(Document.SerializeDocument(back))!.ToJsonString());
        Assert.True(AssemblyModel.IsAssembly(back));
        var any = AssemblyModel.ParseAnyDocument(text);
        Assert.Equal(Document.SerializeDocument(back), Document.SerializeDocument(any));
        // Each embedded copy is a part document of its own.
        Assert.Equal("Steel", Document.ParseDocument(back.Blobs["a1"]).Material?.Name);
    }

    [Fact]
    public void OpensPartsExactlyAsBefore()
    {
        var part = Document.NewDocument("Plate");
        var text = Document.SerializeDocument(part);
        Assert.Equal(Document.SerializeDocument(Document.ParseDocument(text)), Document.SerializeDocument(AssemblyModel.ParseAnyDocument(text)));
        Throws(() => AssemblyModel.ParseAnyDocument("{}"), "not a part");
    }

    [Fact]
    public void KeepsUsedPartCopiesOutOfUndoHistoryAndDropsUnusedOnesFromTheFile()
    {
        var doc = Sample();
        doc.Blobs["old"] = "stale copy";
        var used = Document.WithUsedBlobs(doc);
        Assert.Equal(new[] { "a1", "a2" }, used.Blobs.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        var st = new DocStore(doc);
        st.Change("Rename", d => { d.Name = "Other"; });
        st.Undo();
        Assert.Equal("Hinge", st.Doc.Name);
        Assert.Equal(doc.Blobs["a1"], st.Doc.Blobs["a1"]);
    }

    [Fact]
    public void RefusesDamagedFilesWithAClearMessage()
    {
        var doc = Sample();
        var text = Document.SerializeDocument(doc);
        Action Bad(Action<JsonObject> patch) => () =>
        {
            var raw = JsonNode.Parse(text)!.AsObject();
            patch(raw);
            AssemblyModel.ParseAssembly(raw.ToJsonString());
        };
        Throws(Bad(d => { d["version"] = 2; }), "newer version");
        Throws(Bad(d => { d.Remove("components"); }), "damaged [(]no component list[)]");
        Throws(Bad(d => { ((JsonObject)((JsonArray)d["components"]!)[0]!)["part"] = "nope"; }), "invalid component");
        Throws(Bad(d => { ((JsonObject)((JsonArray)d["parts"]!)[0]!)["blob"] = "missing"; }), "invalid part");
        Throws(Bad(d => { ((JsonObject)((JsonArray)d["mates"]!)[0]!)["type"] = "glue"; }), "invalid mate");
        Throws(Bad(d => { ((JsonObject)((JsonArray)d["mates"]!)[0]!)["b"] = new JsonObject { ["comp"] = "c99" }; }), "invalid mate");
        Throws(Bad(d => { ((JsonObject)((JsonArray)d["explode"]!)[0]!)["comps"] = new JsonArray("c99"); }), "explode step");
        Throws(Bad(d =>
        {
            ((JsonObject)((JsonArray)d["components"]!)[1]!)["placement"] = new JsonObject { ["p"] = new JsonArray(0, 0), ["q"] = new JsonArray(0, 0, 0, 1) };
        }), "invalid component");
        Throws(() => AssemblyModel.ParseAssembly("not json"), "not a valid assembly");
    }

    [Fact]
    public void RefusesHandEditedFilesWithNanOrInfinitePlacementsDuplicateIdsOrHugeListsWithoutCrashing()
    {
        var text = Document.SerializeDocument(Sample());
        Action Edit(Action<JsonObject> patch) => () =>
        {
            var raw = JsonNode.Parse(text)!.AsObject();
            patch(raw);
            AssemblyModel.ParseAssembly(raw.ToJsonString());
        };
        // JSON has no NaN: a hand edit writes a string, null, or a number too big for a double (read as Infinity).
        Throws(Edit(d =>
        {
            var pl = (JsonObject)((JsonObject)((JsonArray)d["components"]!)[1]!)["placement"]!;
            ((JsonArray)pl["p"]!)[0] = "NaN";
        }), "invalid component");
        Throws(Edit(d =>
        {
            var pl = (JsonObject)((JsonObject)((JsonArray)d["components"]!)[1]!)["placement"]!;
            ((JsonArray)pl["q"]!)[0] = null;
        }), "invalid component");
        Throws(() => AssemblyModel.ParseAssembly(ReplaceFirstP(text)), "invalid component");
        Throws(Edit(d => { ((JsonObject)((JsonArray)d["components"]!)[1]!)["id"] = ((JsonObject)((JsonArray)d["components"]!)[0]!)["id"]!.GetValue<string>(); }), "invalid component");
        Throws(Edit(d => { ((JsonObject)((JsonArray)d["mates"]!)[0]!)["id"] = ((JsonObject)((JsonArray)d["components"]!)[0]!)["id"]!.GetValue<string>(); }), "invalid mate");
        Throws(Edit(d => { d["blobs"] = new JsonObject(); }), "invalid part");
        Action Many(int n) => Edit(d =>
        {
            d["mates"] = new JsonArray();
            d["explode"] = new JsonArray();
            var comps = new JsonArray();
            var c0 = (JsonObject)((JsonArray)d["components"]!)[0]!;
            for (var i = 0; i < n; i++)
            {
                var copy = c0.DeepClone().AsObject();
                copy["id"] = $"k{i}";
                copy["name"] = $"K<{i}>";
                comps.Add(copy);
            }
            d["components"] = comps;
        });
        Throws(Many(AsmConst.MAX_COMPONENTS + 1), "more than Parametric can open");
        Many(AsmConst.MAX_COMPONENTS)();
        Throws(Edit(d =>
        {
            var mates = new JsonArray();
            var m0 = (JsonObject)((JsonArray)d["mates"]!)[0]!;
            for (var i = 0; i < AsmConst.MAX_MATES + 1; i++)
            {
                var copy = m0.DeepClone().AsObject();
                copy["id"] = $"q{i}";
                mates.Add(copy);
            }
            d["mates"] = mates;
        }), "mates, more than");
        // A step listing a component many times lists it once.
        var rawText = JsonNode.Parse(text)!.AsObject();
        var ex0 = (JsonObject)((JsonArray)rawText["explode"]!)[0]!;
        var cid = ((JsonArray)ex0["comps"]!)[0]!.GetValue<string>();
        var all = new JsonArray();
        for (var i = 0; i < 5000; i++) all.Add(cid);
        ex0["comps"] = all;
        var steps = AssemblyModel.ParseAssembly(rawText.ToJsonString());
        Assert.Single(steps.Explode[0].Comps);
    }

    [Fact]
    public void AllocatesIdsPastThoseInUseAndInstanceNamesPerPart()
    {
        var doc = Sample();
        var raw = JsonNode.Parse(Document.SerializeDocument(doc))!.AsObject();
        raw["nextId"] = 1;
        var back = AssemblyModel.ParseAssembly(raw.ToJsonString());
        Assert.Equal("c12", AssemblyModel.NextAsmId(back, "c"));
        Assert.Equal("Pin<4>", AssemblyModel.InstanceName(back, "Pin"));
        Assert.Equal("Bracket<1>", AssemblyModel.InstanceName(back, "Bracket"));
    }

    [Fact]
    public void ListsTheBillOfMaterialsPartsInOrderQuantitiesWithoutSuppressedComponentsMaterials()
    {
        var doc = Sample();
        var cache = new PartCache(Document.ParseDocument);
        var rows = AssemblyBom.AssemblyBomOf(doc, id => cache.Get(doc, id).Doc);
        Assert.Equal(new[] { (1, "Block", 1, "Steel"), (2, "Pin", 2, "") }, rows.Select(r => (r.Item, r.Name, r.Quantity, r.Material)).ToArray());
        Assert.Equal("Item No.,Part Name,Quantity,Material" + (char)10 + "1,Block,1,Steel" + (char)10 + "2,Pin,2,", AssemblyBom.BomCsv(rows));
        // Copied as tab-separated text: a comma in a name stays in its cell; a tab or quote is quoted.
        var named = new List<BomRow>
        {
            new() { Item = rows[0].Item, Part = rows[0].Part, Name = "Plate, top", Quantity = rows[0].Quantity, Material = rows[0].Material, Source = rows[0].Source },
            new() { Item = rows[1].Item, Part = rows[1].Part, Name = "Pin" + (char)9 + (char)34 + "A" + (char)34, Quantity = rows[1].Quantity, Material = rows[1].Material, Source = rows[1].Source },
        };
        var q = (char)34;
        Assert.Equal(
            "Item No." + (char)9 + "Part Name" + (char)9 + "Quantity" + (char)9 + "Material" + (char)10
            + "1" + (char)9 + "Plate, top" + (char)9 + "1" + (char)9 + "Steel" + (char)10
            + "2" + (char)9 + q + "Pin" + (char)9 + q + q + "A" + q + q + q + (char)9 + "2" + (char)9,
            AssemblyBom.BomCsv(named, ((char)9).ToString()));
        Assert.Equal(
            "Item No.,Part Name,Quantity,Material" + (char)10
            + "1," + q + "Plate, top" + q + ",1,Steel" + (char)10
            + "2," + q + "Pin" + (char)9 + q + q + "A" + q + q + q + ",2,",
            AssemblyBom.BomCsv(named));
        Assert.Empty(AssemblyBom.AssemblyBomOf(AssemblyModel.NewAssembly()));
    }

    [Fact]
    public void ReportsADamagedPartCopyAsAnErrorOfThatPartOnly()
    {
        var doc = Sample();
        var q = (char)34;
        doc.Blobs["a2"] = "{" + q + "format" + q + ":" + q + "parametric-part" + q + "," + q + "version" + q + ":1," + q + "features" + q + ":[{"
            + q + "id" + q + ":" + q + "x" + q + "," + q + "type" + q + ":" + q + "bogus" + q + "}]}";
        var cache = new PartCache(Document.ParseDocument);
        Assert.NotNull(cache.Get(doc, "p1").Doc);
        Assert.Matches("damaged", cache.Get(doc, "p2").Error!);
    }

    // ---------- combined model ----------

    private static MeshData Tri() => new()
    {
        Positions = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 },
        Normals = new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 },
        Indices = new uint[] { 0, 1, 2 },
        VertexFace = new float[] { 0, 0, 0 },
        EdgePositions = new float[] { 0, 0, 0, 1, 0, 0 },
        EdgeIds = new float[] { 0, 0 },
        Vertices = new float[] { 0, 0, 0 },
    };

    private static PartGeometry Geom() => new()
    {
        Mesh = Tri(),
        Faces = new() { new FaceInfo { Name = "F", Type = "plane", Center = new Vec3(0.3, 0.3, 0), Area = 0.5, Normal = new Vec3(0, 0, 1), Feature = "E1" } },
        Edges = new() { new EdgeInfo { Name = "E", Type = "line", A = new Vec3(0, 0, 0), B = new Vec3(1, 0, 0), Mid = new Vec3(0.5, 0, 0), Length = 1, Faces = new() { 0 }, Dir = new Vec3(1, 0, 0) } },
        Bbox = new BBox { Min = new Vec3(0, 0, 0), Max = new Vec3(1, 1, 0) },
        Cones = new(),
    };

    [Fact]
    public void PlacesEachComponentAndNumbersFacesAndEdgesAfterThoseBeforeIt()
    {
        AsmComponent Comp(string id) => new() { Id = id, Name = id, Part = "p", Placement = new Placement { P = new Vec3(0, 0, 0), Q = new Quat(0, 0, 0, 1) }, Fixed = false };
        var m = Compose.ComposeModel(new List<ComposeItem>
        {
            new() { Comp = Comp("c1"), Placement = new Placement { P = new Vec3(0, 0, 0), Q = new Quat(0, 0, 0, 1) }, Geom = Geom(), Color = new double[] { 1, 0, 0 } },
            new() { Comp = Comp("c2"), Placement = new Placement { P = new Vec3(10, 0, 0), Q = Vec.QAxisAngle(new Vec3(0, 0, 1), Math.PI / 2) }, Geom = Geom(), Color = new double[] { 0, 1, 0 } },
        });
        Assert.Equal(new[] { "c1#F", "c2#F" }, m.Faces.Select(f => f.Name).ToArray());
        Assert.Equal("c2", m.Faces[1].Feature);
        var split = Compose.SplitName(m.Faces[1].Name);
        Assert.NotNull(split);
        Assert.Equal(("c2", "F"), split!.Value);
        Assert.Equal(new float[] { 0, 0, 0, 1, 1, 1 }, m.Mesh!.VertexFace);
        Assert.Equal(new uint[] { 0, 1, 2, 3, 4, 5 }, m.Mesh.Indices);
        Assert.Equal(new float[] { 0, 0, 1, 1 }, m.Mesh.EdgeIds);
        // (1, 0, 0) turned a quarter about z and moved to x = 10.
        H.CloseTo(10, m.Mesh.Positions[12], 6);
        H.CloseTo(1, m.Mesh.Positions[13], 6);
        H.CloseTo(1, m.Edges[1].Dir!.Value[1], 6);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 }, m.FaceColors);
        H.CloseTo(10, m.Bbox!.Max[0], 6);
        Assert.Equal(new double[] { 1, 0, 0, 1, 0, 1, 0, 2, 0, 0, 1, 3 }, Compose.PlacementMatrix(new Placement { P = new Vec3(1, 2, 3), Q = new Quat(0, 0, 0, 1) }));
    }

    // ---------- mechanical mates and motion studies in files ----------

    private static Placement Rel() => new() { P = new Vec3(1, 2, 3), Q = new Quat(0, 0, 0, 1) };

    private static AssemblyDocument Kinematic()
    {
        var doc = Sample();
        doc.Mates.AddRange(new[]
        {
            new Mate
            {
                Id = "m20", Name = "Hinge1", Type = "hinge", A = OnFace("c3", Cyl("h")), B = OnFace("c4", Cyl("k")),
                A2 = OnFace("c3", Face("f1")), B2 = OnFace("c4", Face("f2")), Aligned = true, Aligned2 = false,
                Limit = new MateLimit { Min = new Param(-30), Max = new Param("=Gap*20") },
                Rel = new Placement { P = new Vec3(0, 0, 0), Q = new Quat(0, 0, 0, 1) },
            },
            new Mate { Id = "m21", Name = "Gear1", Type = "gear", A = OnFace("c4", Cyl("k")), B = OnFace("c5", Cyl("k")), Aligned = true, Value = new Param(20), Value2 = new Param(40), Reverse = true },
            new Mate { Id = "m22", Name = "Gear2", Type = "gear", A = OnFace("c4", Cyl("k")), B = OnFace("c5", Cyl("k")), Aligned = true, Value = new Param(1), Value2 = new Param(3), By = "ratio" },
            new Mate { Id = "m23", Name = "Rack Pinion1", Type = "rackPinion", A = OnFace("c4", Cyl("k")), B = OnEdge("c5", Edge("e")), Aligned = true, Value = new Param(50), By = "revolution" },
            new Mate { Id = "m24", Name = "Screw1", Type = "screw", A = OnFace("c3", Cyl("h")), B = OnFace("c4", Cyl("k")), Aligned = true, Value = new Param(1.5), Reverse = true },
            new Mate { Id = "m25", Name = "Width1", Type = "width", A = OnFace("c3", Face("g1")), A2 = OnFace("c3", Face("g2")), B = OnFace("c4", Face("t1")), B2 = OnFace("c4", Face("t2")), Aligned = true },
            new Mate { Id = "m26", Name = "Slot1", Type = "slot", A = OnFace("c3", Cyl("s1")), A2 = OnFace("c3", Cyl("s2")), B = OnFace("c4", Cyl("k")), Aligned = true },
            new Mate { Id = "m27", Name = "LimitDistance1", Type = "distance", A = OnPlane(BasePlane.top), B = OnFace("c4", Face("t1")), Aligned = true, Value = new Param(10), Limit = new MateLimit { Min = new Param(5), Max = new Param(20) } },
        });
        doc.Studies = new List<MotionStudy>
        {
            new()
            {
                Id = "s30", Name = "Motion Study1", Duration = 2, Fps = 30,
                Motors = new List<MotionMotor>
                {
                    new() { Id = "o31", Name = "RotaryMotor1", Kind = "rotary", Ref = OnFace("c4", Cyl("k")), Profile = "constant", Speed = new Param(60), Rpm = true },
                    new() { Id = "o32", Name = "LinearMotor1", Kind = "linear", Ref = OnEdge("c5", Edge("e")), Profile = "oscillate", Amplitude = new Param(5), Frequency = new Param("=Gap"), Reverse = true },
                    new() { Id = "o33", Name = "MateDriver1", Kind = "mate", Mate = "m27", Profile = "ramp", From = new Param(5), To = new Param(20), Suppressed = true },
                },
            },
        };
        return doc;
    }

    [Fact]
    public void RoundTripsMechanicalMatesLimitsAndMotionStudiesAndAllocatesIdsPastThem()
    {
        var doc = Kinematic();
        var back = AssemblyModel.ParseAssembly(Document.SerializeDocument(doc));
        Assert.Equal(34.0, back.NextId);
        var expected = JsonNode.Parse(Document.SerializeDocument(doc))!.AsObject();
        expected["nextId"] = 34.0;
        Assert.Equal(expected.ToJsonString(), JsonNode.Parse(Document.SerializeDocument(back))!.ToJsonString());
        Assert.Equal("m34", AssemblyModel.NextAsmId(back, "m"));
        // Files from before studies have none, and say nothing about them.
        var old = AssemblyModel.ParseAssembly(Document.SerializeDocument(Sample()));
        Assert.Null(old.Studies);
        Assert.False(Document.SerializeDocument(old).Contains((char)34 + "studies" + (char)34));
    }

    [Fact]
    public void RefusesMechanicalMatesAndStudiesWithBadOrMisplacedFields()
    {
        var text = Document.SerializeDocument(Kinematic());
        Action Edit(Action<JsonObject> patch) => () =>
        {
            var raw = JsonNode.Parse(text)!.AsObject();
            patch(raw);
            AssemblyModel.ParseAssembly(raw.ToJsonString());
        };
        Throws(Edit(d => { MateOf(d, "m20").Remove("b2"); }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m20")["a2"] = new JsonObject { ["comp"] = "c99", ["face"] = FaceJson("x") }; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m20")["a2"] = new JsonObject { ["comp"] = "c3" }; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m20")["limit"] = new JsonObject { ["min"] = 1 }; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m20")["aligned2"] = "yes"; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m21").Remove("value2"); }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m21")["reverse"] = 1; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m21")["by"] = "revolution"; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m24").Remove("value"); }), "invalid mate");
        Throws(Edit(d => { var m0 = (JsonObject)((JsonArray)d["mates"]!)[0]!; m0["a2"] = m0["a"]!.DeepClone(); }), "invalid mate");
        Throws(Edit(d => { ((JsonObject)((JsonArray)d["mates"]!)[0]!)["limit"] = new JsonObject { ["min"] = 0, ["max"] = 1 }; }), "invalid mate");
        Throws(Edit(d => { ((JsonObject)((JsonArray)d["mates"]!)[0]!)["reverse"] = true; }), "invalid mate");
        Throws(Edit(d => { ((JsonObject)((JsonArray)d["mates"]!)[0]!)["value2"] = 3; }), "invalid mate");
        Throws(Edit(d => { d["studies"] = new JsonObject(); }), "invalid motion study");
        Throws(Edit(d => { StudyOf(d)["fps"] = 0; }), "invalid motion study");
        Throws(Edit(d => { var s = StudyOf(d); s["duration"] = 3000; s["fps"] = 100; }), "invalid motion study");
        Throws(Edit(d => { StudyOf(d)["id"] = "c3"; }), "invalid motion study");
        Throws(Edit(d => { MotorOf(d, 0)["ref"] = new JsonObject { ["comp"] = "c99", ["face"] = FaceJson("x") }; }), "invalid motor");
        Throws(Edit(d => { var mo = MotorOf(d, 0); mo["profile"] = "ramp"; mo["from"] = 0; mo["to"] = 1; }), "invalid motor");
        Throws(Edit(d => { MotorOf(d, 0).Remove("speed"); }), "invalid motor");
        Throws(Edit(d => { MotorOf(d, 1)["rpm"] = true; }), "invalid motor");
        Throws(Edit(d => { MotorOf(d, 2)["mate"] = "m99"; }), "invalid motor");
        Throws(Edit(d => { MotorOf(d, 2)["ref"] = MotorOf(d, 0)["ref"]!.DeepClone(); }), "invalid motor");
        Throws(Edit(d => { MotorOf(d, 1)["id"] = MotorOf(d, 0)["id"]!.GetValue<string>(); }), "invalid motor");
        Throws(Edit(d => { MotorOf(d, 0)["kind"] = "jet"; }), "invalid motor");
        // Unknown fields of a motor are dropped.
        var raw = JsonNode.Parse(text)!.AsObject();
        MotorOf(raw, 0)["extra"] = 1;
        var back = AssemblyModel.ParseAssembly(raw.ToJsonString());
        var motor = JsonNode.Parse(ParametricJson.Serialize(back.Studies![0].Motors[0]))!.AsObject();
        Assert.False(motor.ContainsKey("extra"));
    }

    [Fact]
    public void RoundTripsSlidersCamsAndUniversalJointsAndMotorsOnHingesAndSlidersRefusesThemMalformed()
    {
        var doc = Kinematic();
        doc.Mates.AddRange(new[]
        {
            new Mate { Id = "m40", Name = "Slider1", Type = "slider", A = OnEdge("c3", Edge("e")), B = OnEdge("c4", Edge("e")), Aligned = true, Rel = Rel(), Limit = new MateLimit { Min = new Param(-5), Max = new Param("=Gap*10") } },
            new Mate { Id = "m41", Name = "Slider2", Type = "slider", A = OnFace("c3", Face("f1")), A2 = OnFace("c3", Face("f2")), B = OnFace("c4", Face("f3")), B2 = OnFace("c4", Face("f4")), Aligned = false, Aligned2 = true, Rel = Rel() },
            new Mate { Id = "m42", Name = "Cam1", Type = "cam", A = OnFace("c3", Cyl("lobe")), Chain = new List<FaceRef> { Face("flank"), Cyl("nose") }, B = OnPoint("c4", new Vec3(1, 2, 3)), Aligned = true, Flip = true },
            new Mate { Id = "m43", Name = "Universal Joint1", Type = "universal", A = OnFace("c3", Cyl("h")), B = OnFace("c4", Cyl("k")), Aligned = true, Rel = Rel(), By = "point", Value = new Param("=Gap") },
        });
        doc.Studies![0].Motors.AddRange(new[]
        {
            new MotionMotor { Id = "o44", Name = "RotaryMotor2", Kind = "rotary", Mate = "m20", Profile = "constant", Speed = new Param(30) },
            new MotionMotor { Id = "o45", Name = "LinearMotor2", Kind = "linear", Mate = "m40", Profile = "oscillate", Amplitude = new Param(3), Frequency = new Param(1) },
        });
        var text = Document.SerializeDocument(doc);
        var back = AssemblyModel.ParseAssembly(text);
        Assert.Equal(46.0, back.NextId);
        var expected = JsonNode.Parse(Document.SerializeDocument(doc))!.AsObject();
        expected["nextId"] = 46.0;
        Assert.Equal(expected.ToJsonString(), JsonNode.Parse(Document.SerializeDocument(back))!.ToJsonString());
        Action Edit(Action<JsonObject> patch) => () =>
        {
            var raw = JsonNode.Parse(text)!.AsObject();
            patch(raw);
            AssemblyModel.ParseAssembly(raw.ToJsonString());
        };
        Throws(Edit(d => { MateOf(d, "m40").Remove("rel"); }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m41").Remove("b2"); }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m40")["limit"] = new JsonObject { ["min"] = "x", ["max"] = null }; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m42")["chain"] = "flank"; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m42")["chain"] = new JsonArray(new JsonObject { ["name"] = "x" }); }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m42")["b"] = new JsonObject { ["comp"] = "c4", ["point"] = new JsonArray(1, 2) }; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m42")["a"] = new JsonObject { ["comp"] = "c3", ["point"] = new JsonArray(1, 2, 3) }; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m21")["chain"] = new JsonArray(FaceJson("x")); }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m21")["b"] = new JsonObject { ["comp"] = "c5", ["point"] = new JsonArray(0, 0, 0) }; }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m43").Remove("value"); }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m43").Remove("rel"); }), "invalid mate");
        Throws(Edit(d => { MateOf(d, "m43")["by"] = "ratio"; }), "invalid mate");
        Throws(Edit(d => { MotorOf(d, 3)["ref"] = MotorOf(d, 0)["ref"]!.DeepClone(); }), "invalid motor");
        Throws(Edit(d => { MotorOf(d, 3)["mate"] = "m99"; }), "invalid motor");
        Throws(Edit(d => { var mo = MotorOf(d, 4); mo["profile"] = "ramp"; mo["from"] = 0; mo["to"] = 1; }), "invalid motor");
    }
}
