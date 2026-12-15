// Ported from reference/everything/src/parametric/tests/document.test.ts (AGPL-3.0-only).

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.App;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Tests;

public class DocumentTests
{
    private static readonly string Q = ((char)34).ToString();

    private static JsonObject NewDocNode(string name = "Part1")
        => (JsonObject)JsonNode.Parse(Document.SerializeDocument(Document.NewDocument(name)))!;

    private static JsonNode FeatureNode(Feature f) => JsonNode.Parse(ParametricJson.Serialize<Feature>(f))!;

    private static bool IsZero3(JsonNode? v) => v is JsonArray a && a.Count == 3 && a.All(item => JsonUtil.Number(item) == 0);

    private static string Throws(Action a) => Assert.Throws<DocumentException>(a).Message;

    private static Feature LoadFeature(JsonNode f)
    {
        var merged = new JsonObject { ["id"] = "f9", ["name"] = "X" };
        foreach (var kv in ((JsonObject)f).ToList())
        {
            merged.Remove(kv.Key);
            merged[kv.Key] = kv.Value?.DeepClone();
        }
        var doc = new JsonObject { ["format"] = "parametric-part", ["version"] = 1, ["features"] = new JsonArray(merged) };
        return Document.ParseDocument(doc.ToJsonString()).Features[0];
    }

    /// <summary>Replaces every face/edge reference object (by its name) with the given node.</summary>
    private static JsonNode? SwapNode(JsonNode? node, Dictionary<string, JsonNode> bads)
    {
        if (node is JsonObject o)
        {
            if (JsonUtil.Str(o["name"]) is { } nm && bads.TryGetValue(nm, out var bad) && o.ContainsKey("sig")) return bad.DeepClone();
            var copy = new JsonObject();
            foreach (var kv in o) copy[kv.Key] = SwapNode(kv.Value, bads);
            return copy;
        }
        if (node is JsonArray a)
        {
            var arr = new JsonArray();
            foreach (var item in a) arr.Add(SwapNode(item, bads));
            return arr;
        }
        return node?.DeepClone();
    }

    // ---- document store ----

    [Fact]
    public void UndoesAndRedoesChangesAndBatchesDragsIntoOneStep()
    {
        var st = new DocStore(Document.NewDocument());
        st.Change("Rename", d => d.Name = "A");
        st.Change("Rename", d => d.Name = "B");
        Assert.Equal(2, st.UndoDepth);
        st.Undo();
        Assert.Equal("A", st.Doc.Name);
        st.Redo();
        Assert.Equal("B", st.Doc.Name);
        st.BeginBatch("Drag");
        for (var i = 0; i < 5; i++) { var n = i; st.Change("x", d => d.Decimals = n); }
        st.EndBatch();
        Assert.Equal(3, st.UndoDepth);
        st.Undo();
        Assert.Equal(2, st.Doc.Decimals);
        // No-op changes do not create undo steps.
        st.Change("Nothing", _ => { });
        Assert.Equal(2, st.UndoDepth);
    }

    [Fact]
    public void ExcludesATransientPreviewFromHistoryWithoutChangingTheVisibleDocument()
    {
        var st = new DocStore(Document.NewDocument("Original"));
        st.Doc.Blobs["large"] = "kept outside history";
        var stop = st.FilterHistory(doc =>
        {
            Assert.False(((JsonObject)doc).ContainsKey("blobs"));
            doc["decimals"] = 2;
        });
        st.Doc.Decimals = 5;
        st.Change("Rename", doc => doc.Name = "Renamed");
        Assert.Equal(5, st.Doc.Decimals);
        Assert.Equal("Renamed", st.Doc.Name);
        st.Undo();
        Assert.Equal("Original", st.Doc.Name);
        Assert.Equal(2, st.Doc.Decimals);
        st.Redo();
        Assert.Equal("Renamed", st.Doc.Name);
        Assert.Equal(2, st.Doc.Decimals);
        Assert.Equal("kept outside history", st.Doc.Blobs["large"]);
        stop();
        st.Change("Accept preview", doc => doc.Decimals = 5);
        st.Undo();
        Assert.Equal(2, st.Doc.Decimals);
        st.Redo();
        Assert.Equal(5, st.Doc.Decimals);
    }

    [Fact]
    public void ExcludesPreviewsFromBatchHistoryAndRestorePoints()
    {
        var st = new DocStore(Document.NewDocument("Original"));
        var stop = st.FilterHistory(doc => doc["decimals"] = 2);
        st.Doc.Decimals = 5;
        var restore = st.RestorePoint("Session");
        st.BeginBatch("Rename");
        st.Change("First rename", doc => doc.Name = "First");
        st.Change("Second rename", doc => doc.Name = "Second");
        st.EndBatch();
        Assert.Equal(5, st.Doc.Decimals);
        st.Undo();
        Assert.Equal("Original", st.Doc.Name);
        Assert.Equal(2, st.Doc.Decimals);
        st.Redo();
        Assert.Equal("Second", st.Doc.Name);
        Assert.Equal(2, st.Doc.Decimals);
        restore();
        Assert.Equal("Original", st.Doc.Name);
        Assert.Equal(2, st.Doc.Decimals);
        st.Redo();
        Assert.Equal("Second", st.Doc.Name);
        Assert.Equal(2, st.Doc.Decimals);
        stop();
    }

    [Fact]
    public void ClearsPreviewHistoryFiltersWhenADifferentDocumentIsLoaded()
    {
        var st = new DocStore(Document.NewDocument("Old"));
        var stop = st.FilterHistory(doc => doc["name"] = "Old");
        st.Load(Document.NewDocument("New"));
        st.Change("Rename", doc => doc.Name = "New renamed");
        st.Undo();
        Assert.Equal("New", st.Doc.Name);
        st.Redo();
        Assert.Equal("New renamed", st.Doc.Name);
        stop();
    }

    [Fact]
    public void KeepsLargeBlobsOutOfUndoSnapshots()
    {
        var st = new DocStore(Document.NewDocument());
        st.Doc.Blobs["b1"] = new string('x', 1000);
        st.Change("Rename", d => d.Name = "Z");
        st.Undo();
        Assert.Equal(1000, st.Doc.Blobs["b1"].Length);
    }

    [Fact]
    public void LeavesTheDataOfDeletedImportsOutOfTheSavedFileButKeepsItForUndo()
    {
        var st = new DocStore(Document.NewDocument());
        st.Doc.Blobs["b1"] = "ISO-10303-21; kept";
        st.Doc.Blobs["b2"] = "ISO-10303-21; deleted";
        st.Change("Import", d =>
        {
            d.Features.Add(new ImportFeature { Id = "f1", Name = "Import1", Format = "step", Blob = "b1", FileName = "a.step" });
            d.Features.Add(new ImportFeature { Id = "f2", Name = "Import2", Format = "step", Blob = "b2", FileName = "b.step" });
        });
        st.Change("Delete", d => d.Features = d.Features.Where(f => f.Id != "f2").ToList());
        var saved = Document.ParseDocument(Document.SerializeDocument(st.Doc));
        Assert.Equal(new[] { "b1" }, saved.Blobs.Keys.ToArray());
        Assert.DoesNotContain("deleted", Document.SerializeDocument(st.Doc));
        st.Undo();
        Assert.Equal("ISO-10303-21; deleted", st.Doc.Blobs["b2"]);
        Assert.Equal(new[] { "b1", "b2" }, Document.ParseDocument(Document.SerializeDocument(st.Doc)).Blobs.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void EvaluatesExpressionsInFeatureParametersAndSketchDimensions()
    {
        var doc = Document.NewDocument("P", UnitSystem.IPS);
        doc.Variables = new() { new Variable { Id = "v1", Name = "W", Expr = "2" } };
        var s = H.Sketch("s1", H.Rect(0, 0, 25.4, 25.4, "r"));
        s.Constraints.Add(new SkConstraint { Id = "d1", Type = "distance", Refs = new() { "rl0" }, Value = "=W*2", At = new Vec2(0, 0), Name = "D1" });
        var e = Features.NewExtrude("e1", "E", "s1", false, 10);
        e.Depth = "=W/2";
        doc.Features = new() { s, e };
        var st = new DocStore(doc);
        var r = st.Resolve();
        Assert.Empty(r.Errors);
        H.CloseTo(25.4, ((ExtrudeFeature)r.Features[1]).Depth.Number, 9);
        var solved = (SketchFeature)r.Features[0];
        double X(string id) => ((SkPoint)solved.Entities.First(en => en.Id == id)).X;
        H.CloseTo(4 * 25.4, X("rp1") - X("rp0"), 6);
        // The stored document is untouched.
        Assert.Equal("=W/2", ((ExtrudeFeature)st.Doc.Features[1]).Depth.Text);
    }

    [Fact]
    public void ReportsParameterErrorsPerFeature()
    {
        var doc = Document.NewDocument();
        var e = Features.NewExtrude("e1", "E", "s1", false, 10);
        e.Depth = "=Missing+1";
        doc.Features = new() { H.Sketch("s1", H.Rect(0, 0, 1, 1)), e };
        var r = new DocStore(doc).Resolve();
        Assert.Matches("Unknown name", r.Errors["e1"]);
    }

    [Fact]
    public void NamesTheSketchDimensionWhoseEquationFails()
    {
        var doc = Document.NewDocument();
        var s = H.Sketch("s1", H.Rect(0, 0, 1, 1));
        s.Constraints.Add(new SkConstraint { Id = "d1", Type = "distance", Refs = new() { s.Entities.OfType<SkLine>().First().Id }, Value = "=Missing*2", At = new Vec2(0, 0), Name = "D7" });
        doc.Features = new() { s };
        Assert.Equal(@"D7: Unknown name ""Missing""", new DocStore(doc).Resolve().Errors["s1"]);
    }

    [Fact]
    public void ReportsAParameterErrorOnlyForValuesTheFeatureUsesInItsMode()
    {
        string? ErrorOf(Feature f)
        {
            var doc = Document.NewDocument();
            doc.Features = new() { H.Sketch("s1", H.Rect(0, 0, 1, 1)), f };
            return new DocStore(doc).Resolve().Errors.TryGetValue(f.Id, out var err) ? err : null;
        }
        const string bad = "=Missing+1";
        ExtrudeFeature Ext(Action<ExtrudeFeature> extra)
        {
            var f = Features.NewExtrude("e1", "E", "s1", false, 10);
            extra(f);
            return f;
        }
        // Extrude: depth under Through All, direction 2 under Mid Plane or Through All, draft turned off.
        Assert.Null(ErrorOf(Ext(f => { f.End = "throughAll"; f.Depth = bad; })));
        Assert.Null(ErrorOf(Ext(f => { f.End = "midPlane"; f.Dir2 = new ExtrudeDir2 { End = "blind", Depth = bad }; })));
        Assert.Null(ErrorOf(Ext(f => { f.Dir2 = new ExtrudeDir2 { End = "throughAll", Depth = bad }; })));
        Assert.Null(ErrorOf(Ext(f => f.Draft = "Missing")));
        Assert.Matches("Depth [(]Direction 2[)]: Unknown name", ErrorOf(Ext(f => f.Dir2 = new ExtrudeDir2 { End = "blind", Depth = bad }))!);
        Assert.Matches("Draft angle: Unknown name", ErrorOf(Ext(f => f.Draft = bad))!);
        // Chamfer: Distance 2 and Angle count only in the modes that use them.
        ChamferFeature Ch(string mode)
        {
            var c = Features.NewChamfer("c1", "C", 1);
            c.Mode = mode;
            c.Distance2 = bad;
            c.Angle = bad;
            return c;
        }
        Assert.Null(ErrorOf(Ch("distance")));
        Assert.Matches("Distance 2: Unknown name", ErrorOf(Ch("twoDistance"))!);
        Assert.Matches("Angle: Unknown name", ErrorOf(Ch("distanceAngle"))!);
        // Hole: counterbore values of a countersunk hole.
        var cs = Features.NewHole("h1", "H", "s1", 5);
        cs.Kind = "countersink";
        cs.CbDepth = bad;
        Assert.Null(ErrorOf(cs));
        var cb = Features.NewHole("h1", "H", "s1", 5);
        cb.Kind = "counterbore";
        cb.CbDepth = bad;
        Assert.Matches("Counterbore depth", ErrorOf(cb)!);
    }

    [Fact]
    public void RoundTripsThroughSerializationAndValidatesInput()
    {
        var doc = Document.NewDocument("Round");
        doc.Features = new() { H.Sketch("s1", H.Rect(0, 0, 1, 1)) };
        var back = Document.ParseDocument(Document.SerializeDocument(doc));
        Assert.Equal("Round", back.Name);
        Assert.Single(back.Features);
        Assert.Matches("not a part", Throws(() => Document.ParseDocument("{}")));
        Assert.Matches("not a valid", Throws(() => Document.ParseDocument("nope")));
        var node = NewDocNode("Round");
        node["version"] = 9;
        Assert.Matches("newer version", Throws(() => Document.ParseDocument(node.ToJsonString())));
        node.Remove("version");
        Assert.Matches("damaged [(]unknown version[)]", Throws(() => Document.ParseDocument(node.ToJsonString())));
        node["version"] = "1";
        Assert.Matches("damaged", Throws(() => Document.ParseDocument(node.ToJsonString())));
    }

    [Fact]
    public void RepairsDamagedSettingsAndAMissingIdCounterWhenLoading()
    {
        var raw = new JsonObject
        {
            ["format"] = "parametric-part", ["version"] = 1, ["units"] = "FOO", ["decimals"] = "x", ["rollback"] = "y",
            ["features"] = new JsonArray(FeatureNode(H.Sketch("s1", new())), FeatureNode(H.Sketch("f7", new()))),
        };
        var doc = Document.ParseDocument(raw.ToJsonString());
        Assert.Equal(UnitSystem.MMGS, doc.Units);
        Assert.Equal(2, doc.Decimals);
        Assert.Null(doc.Rollback);
        var st = new DocStore(doc);
        Assert.Equal(1, st.UnitScale);
        Assert.Equal("f8", st.NextId("f"));

        var r2 = (JsonObject)raw.DeepClone();
        r2["nextId"] = 3;
        Assert.Equal(8, Document.ParseDocument(r2.ToJsonString()).NextId);
        r2["nextId"] = 40;
        Assert.Equal(40, Document.ParseDocument(r2.ToJsonString()).NextId);
        r2["features"] = JsonNode.Parse("[null]");
        Assert.Matches("damaged", Throws(() => Document.ParseDocument(r2.ToJsonString())));
    }

    /// <summary>The key-value pairs of a JSON object's text, for spreading into another object.</summary>
    private static string Spread(string obj)
    {
        var t = obj.Trim();
        return t.Substring(1, t.Length - 2);
    }

    [Theory]
    [InlineData("""{"type":"loft","cut":false}""")]
    [InlineData("""{"type":"fillet","radius":1,"edges":[null],"faces":[]}""")]
    [InlineData("""{"type":"fillet","radius":1,"faces":[]}""")]
    [InlineData("""{"type":"shell","thickness":1,"faces":[{"sig":{}}]}""")]
    [InlineData("""{"type":"mirror","seeds":"f1","plane":null}""")]
    [InlineData("""{"type":"plane","ref":{"kind":"face","face":null},"offset":1}""")]
    [InlineData("""{"type":"linearPattern","seeds":["f1"]}""")]
    [InlineData("""{"type":"circularPattern","seeds":["f1"],"axis":{"kind":"edge"}}""")]
    [InlineData("""{"type":"extrude","depth":1}""")]
    public void RefusesFeaturesWhoseReferenceListsOrReferencesAreDamaged(string body)
    {
        var text = $$"""{"format":"parametric-part","version":1,"features":[{"id":"f9","name":"X",{{Spread(body)}}}]}""";
        Assert.Contains("damaged (invalid feature references)", Throws(() => Document.ParseDocument(text)));
    }

    [Theory]
    [InlineData("""{"type":"plane","ref":null,"offset":1}""")]
    [InlineData("""{"type":"sweep","profile":null,"path":null,"cut":false}""")]
    [InlineData("""{"type":"extrude","sketch":"","depth":1}""")]
    [InlineData("""{"type":"revolve","sketch":"","axis":null}""")]
    public void LoadsFeaturesWhoseSketchOrProfileIsStillToBePicked(string body)
    {
        var text = $$"""{"format":"parametric-part","version":1,"features":[{"id":"f9","name":"X",{{Spread(body)}}}]}""";
        Assert.NotNull(Document.ParseDocument(text));
    }

    [Fact]
    public void LoadsEveryBuiltInExampleThroughValidation()
    {
        foreach (var ex in Examples.EXAMPLES) Document.ParseDocument(Document.SerializeDocument(ex.Make()));
    }

    [Fact]
    public void OpensFaceAndEdgeReferencesWithADamagedSignatureAndRefusesOneThatIsNotAnObject()
    {
        const string edge = """{"name":"f1:a|f1:b","sig":{"type":"line","m":[0,0,0],"len":10}}""";
        const string face = """{"name":"f1:cap1","sig":{"type":"plane","c":[0,0,0],"n":[0,0,1],"area":10}}""";
        const string curved = """{"name":"f1:side:c1","sig":{"type":"cylinder","c":[0,0,0],"area":10}}""";
        var ef = SheetMetal.NewEdgeFlange("f9", "X", 20);
        ef.Edges.Add(new EdgeRef { Name = "f1:a|f1:b", Sig = new EdgeSig { Type = "line", M = new Vec3(0, 0, 0), Len = 10 } });
        var names = new[] { "fillet", "revolve", "plane", "edgeFlange", "surfaceFill", "surfaceCut", "surfaceTrim", "endCap" };
        var nodes = new[]
        {
            JsonNode.Parse("""{"type":"fillet","radius":1,"edges":[EDGE],"faces":[CURVED]}""".Replace("EDGE", edge).Replace("CURVED", curved))!,
            JsonNode.Parse("""{"type":"revolve","sketch":"","axis":{"kind":"edge","edge":EDGE}}""".Replace("EDGE", edge))!,
            JsonNode.Parse("""{"type":"plane","ref":{"kind":"face","face":FACE},"offset":1}""".Replace("FACE", face))!,
            FeatureNode(ef),
            JsonNode.Parse("""{"type":"surfaceFill","edges":[EDGE]}""".Replace("EDGE", edge))!,
            JsonNode.Parse("""{"type":"surfaceCut","face":FACE,"flip":false}""".Replace("FACE", face))!,
            JsonNode.Parse("""{"type":"surfaceTrim","faces":[FACE],"tool":{"kind":"surface","face":FACE},"keep":[],"flip":false}""".Replace("FACE", face))!,
            JsonNode.Parse("""{"type":"endCap","faces":[FACE],"thickness":1,"offset":0,"inward":false}""".Replace("FACE", face))!,
        };

        void ExpectEdge(EdgeRef? r)
        {
            Assert.NotNull(r);
            Assert.Equal("f1:a|f1:b", r!.Name);
            Assert.Equal("line", r.Sig.Type);
            Assert.Equal(new Vec3(0, 0, 0), r.Sig.M);
            Assert.Equal(10, r.Sig.Len);
        }
        void ExpectFace(FaceRef? r)
        {
            Assert.NotNull(r);
            Assert.Equal("f1:cap1", r!.Name);
            Assert.Equal("plane", r.Sig.Type);
            Assert.Equal(new Vec3(0, 0, 0), r.Sig.C);
            Assert.Equal(new Vec3(0, 0, 1), r.Sig.N);
            Assert.Equal(10, r.Sig.Area);
        }
        void ExpectCurved(FaceRef? r)
        {
            Assert.NotNull(r);
            Assert.Equal("f1:side:c1", r!.Name);
            Assert.Equal("cylinder", r.Sig.Type);
            Assert.Equal(new Vec3(0, 0, 0), r.Sig.C);
            Assert.Null(r.Sig.N);
            Assert.Equal(10, r.Sig.Area);
        }

        // Whole references open unchanged (a curved face has no normal).
        ExpectEdge(((FilletFeature)LoadFeature(nodes[0])).Edges[0]);
        ExpectCurved(((FilletFeature)LoadFeature(nodes[0])).Faces[0]);
        ExpectEdge(((RevolveFeature)LoadFeature(nodes[1])).Axis!.Edge);
        ExpectFace(((PlaneFeature)LoadFeature(nodes[2])).Ref!.Face);
        ExpectEdge(((EdgeFlangeFeature)LoadFeature(nodes[3])).Edges[0]);
        ExpectEdge(((SurfaceFillFeature)LoadFeature(nodes[4])).Edges[0]);
        ExpectFace(((SurfaceCutFeature)LoadFeature(nodes[5])).Face);
        var trim = (SurfaceTrimFeature)LoadFeature(nodes[6]);
        ExpectFace(trim.Faces[0]);
        ExpectFace(trim.Tool!.Face);
        ExpectFace(((EndCapFeature)LoadFeature(nodes[7])).Faces[0]);

        var bads = new[]
        {
            """{"name":"f1:x"}""",
            """{"name":"f1:x","sig":null}""",
            """{"name":"f1:x","sig":{"type":"line"}}""",
            """{"name":"f1:x","sig":{"type":7,"c":[0,0],"m":"x","area":null,"n":[1]}}""",
        };
        var sigPattern = Q + "sig" + Q + ":([{][^}]*[}])";
        // A missing or partly damaged signature is filled with neutral values: no type, no position.
        for (var i = 0; i < nodes.Length; i++)
        {
            foreach (var badText in bads)
            {
                var bad = new Dictionary<string, JsonNode>
                {
                    ["f1:a|f1:b"] = JsonNode.Parse(badText)!,
                    ["f1:cap1"] = JsonNode.Parse(badText)!,
                    ["f1:side:c1"] = JsonNode.Parse(badText)!,
                };
                var loaded = LoadFeature(SwapNode(nodes[i], bad)!);
                var text = ParametricJson.Serialize<Feature>(loaded);
                Assert.DoesNotContain(Q + "sig" + Q + ":null", text);
                var matches = Regex.Matches(text, sigPattern);
                Assert.True(matches.Count > 0, names[i]);
                foreach (Match m in matches)
                {
                    var sig = (JsonObject)JsonNode.Parse(m.Groups[1].Value)!;
                    Assert.True(sig["type"] is JsonValue tv && tv.GetValueKind() == System.Text.Json.JsonValueKind.String);
                    var isEdge = JsonUtil.Number(sig["len"]) is { } len && double.IsFinite(len);
                    if (isEdge) Assert.True(IsZero3(sig["m"]));
                    else
                    {
                        Assert.True(IsZero3(sig["c"]));
                        Assert.Equal(0, JsonUtil.Number(sig["area"]));
                        Assert.Null(sig["n"]);
                    }
                }
            }
            // Not an object at all: the file is damaged.
            foreach (var badText in new[] { """{"name":"f1:x","sig":"line"}""", """{"name":"f1:x","sig":[1,2]}""", "\"f1:x\"", """{"sig":{}}""" })
            {
                var bad = new Dictionary<string, JsonNode>
                {
                    ["f1:a|f1:b"] = JsonNode.Parse(badText)!,
                    ["f1:cap1"] = JsonNode.Parse(badText)!,
                    ["f1:side:c1"] = JsonNode.Parse(badText)!,
                };
                var swapped = SwapNode(nodes[i], bad)!;
                Assert.Contains("damaged", Throws(() => LoadFeature(swapped)));
            }
        }
    }

    [Fact]
    public void RepairsCreationAndModificationTimesADateCannotHold()
    {
        foreach (var t in new[] { "2026", "null", "1e300" })
        {
            var doc = Document.ParseDocument($$"""{"format":"parametric-part","version":1,"features":[],"created":{{t}},"modified":{{t}}}""");
            Assert.True(double.IsFinite(doc.Modified) && Math.Abs(doc.Modified) <= 8.64e15);
            Assert.True(double.IsFinite(doc.Created) && Math.Abs(doc.Created) <= 8.64e15);
        }
        Assert.Equal(1700000000000, Document.ParseDocument("""{"format":"parametric-part","version":1,"features":[],"modified":1700000000000}""").Modified);
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("constructor")]
    [InlineData("__proto__")]
    [InlineData("toString")]
    public void RefusesFeaturesOfUnknownTypeIncludingPrototypeMemberNames(string type)
    {
        var text = $$"""{"format":"parametric-part","version":1,"features":[{"id":"f1","type":{{Q}}{{type}}{{Q}},"name":"X"}]}""";
        Assert.Matches("damaged [(]invalid feature[)]", Throws(() => Document.ParseDocument(text)));
    }

    [Fact]
    public void RefusesADamagedSketchAndRepairsDamagedValuesThatWouldBreakTheAppLater()
    {
        var noGeometry = new JsonObject { ["id"] = "f1", ["type"] = "sketch", ["name"] = "S" };
        Assert.Matches("damaged [(]invalid sketch[)]", Throws(() => Document.ParseDocument(new JsonObject
        {
            ["format"] = "parametric-part", ["version"] = 1, ["features"] = new JsonArray(noGeometry),
        }.ToJsonString())));
        var nullPlane = (JsonObject)FeatureNode(H.Sketch("f1", new()));
        nullPlane["plane"] = null;
        Assert.Matches("invalid sketch", Throws(() => Document.ParseDocument(new JsonObject
        {
            ["format"] = "parametric-part", ["version"] = 1, ["features"] = new JsonArray(nullPlane),
        }.ToJsonString())));

        var node = NewDocNode();
        node["variables"] = JsonNode.Parse("""[null,{"name":5},{"id":"v2","name":"W","expr":10},{"name":"H","expr":"2*W"}]""");
        node["features"] = new JsonArray(FeatureNode(H.Sketch("s1", new())), JsonNode.Parse("""{"id":"f3","type":"plane"}"""));
        node["blobs"] = 5;
        node["material"] = "steel";
        node["color"] = 7;
        node["drawing"] = null;
        var doc = Document.ParseDocument(node.ToJsonString());
        Assert.Equal(new[] { ("v2", "W", "10"), ("v4", "H", "2*W") }, doc.Variables.Select(v => (v.Id, v.Name, v.Expr)).ToArray());
        Assert.Equal(20, new DocStore(doc).Resolve().Variables["H"]);
        Assert.Equal("f3", doc.Features[1].Name);
        Assert.Empty(doc.Blobs);
        Assert.Null(doc.Material);
        Assert.Equal("#b8c4d2", doc.Color);
        Assert.Null(doc.Drawing);
        Assert.Equal(5, doc.NextId);
    }

    [Fact]
    public void NamesFeaturesAndTracksDependencies()
    {
        var doc = Document.NewDocument();
        doc.Features = new() { H.Sketch("s1", new()), Features.NewExtrude("e1", "Extrude1", "s1", false, 1) };
        Assert.Equal("Extrude2", Features.DefaultName(doc, FeatureType.extrude));
        Assert.Equal("Cut-Extrude1", Features.DefaultName(doc, FeatureType.extrude, true));
        Assert.Equal(new[] { "s1" }, Features.Dependencies(doc.Features[1]));
    }

    [Fact]
    public void CountsFaceAndEdgeReferencesAsDependencies()
    {
        FaceRef Face(string name) => new() { Name = name, Sig = new FaceSig { Type = "plane", C = new Vec3(0, 0, 0), Area = 1 } };
        var onFace = H.Sketch("s2", new(), PlaneRef.OfFace(Face("e1:cap1")));
        Assert.Equal(new[] { "e1" }, Features.Dependencies(onFace));
        var fillet = new FilletFeature
        {
            Id = "f9", Name = "Fillet1", Radius = 1, Faces = new() { Face("e3:cap1@p4.2") },
            Edges = new() { new EdgeRef { Name = "e1:side:l1|e2:cap0#1", Sig = new EdgeSig { Type = "line", M = new Vec3(0, 0, 0), Len = 1 } } },
        };
        Assert.Equal(new[] { "e1", "e2", "e3", "p4" }, Features.Dependencies(fillet).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        var shell = new ShellFeature { Id = "sh", Name = "Shell1", Faces = new() { Face("f9:f:e1:side:l1|e2:cap0") }, Thickness = 1, Outward = false };
        Assert.Contains("f9", Features.Dependencies(shell));
    }

    [Fact]
    public void HonoursTheRollbackPosition()
    {
        var st = new DocStore(Document.NewDocument());
        st.Change("add", d => { d.Features = new() { H.Sketch("a", new()), H.Sketch("b", new()), H.Sketch("c", new()) }; d.Rollback = 1; });
        Assert.Equal(1, st.BuiltCount);
        st.Change("roll", d => d.Rollback = null);
        Assert.Equal(3, st.BuiltCount);
    }

    [Fact]
    public void VisitsEveryExpressionInTheDocumentWithItsKind()
    {
        var doc = Document.NewDocument();
        var sk = H.Sketch("s1", H.Rect(0, 0, 10, 10));
        sk.Constraints.Add(new SkConstraint { Id = "d1", Type = "distance", Refs = new() { sk.Entities[4].Id }, Value = "=W", At = new Vec2(0, 0), Name = "D1" });
        var e = Features.NewExtrude("f1", "Extrude1", "s1", false, 10);
        e.Depth = "=W/2";
        doc.Variables = new() { new Variable { Id = "v1", Name = "W", Expr = "10" } };
        doc.Features = new() { sk, e };
        var seen = new List<string>();
        Document.MapExpressions(doc, (src, kind) => { seen.Add($"{kind}:{src}"); return $"{src}!"; });
        Assert.Equal(new[] { "variable:10", "length:=W", "length:=W/2" }, seen);
        Assert.Equal(new[] { "10!", "=W!", "=W/2!" }, new[] { doc.Variables[0].Expr, sk.Constraints[^1].Value!.Value.Text, e.Depth.Text });
    }

    [Fact]
    public void ConvertsExpressionsWhenTheUnitsChangeSoEveryValueKeepsItsSize()
    {
        var doc = Document.NewDocument();
        var sk = H.Sketch("s1", H.Rect(0, 0, 10, 10));
        SkConstraint Dim(string id, string value, string type = "distance")
            => new() { Id = id, Type = type, Refs = new() { sk.Entities[4].Id }, Value = value, At = new Vec2(0, 0), Name = id.ToUpperInvariant() };
        sk.Constraints.Add(Dim("d1", "=Width/2"));
        sk.Constraints.Add(Dim("d2", "=Width - 2*Gap + 5"));
        sk.Constraints.Add(Dim("d3", "=Angle", "angle"));
        sk.Constraints.Add(Dim("d4", "=Width*Ratio"));
        sk.Constraints.Add(Dim("d5", "=sqrt(Area)"));
        sk.Constraints.Add(Dim("d6", "=0.5in + Gap"));
        var e = Features.NewExtrude("f1", "Extrude1", "s1", false, 10);
        e.Depth = "=Depth";
        doc.Variables = new()
        {
            new() { Id = "v1", Name = "Width", Expr = "100" }, new() { Id = "v2", Name = "Gap", Expr = "Width/20" }, new() { Id = "v3", Name = "Angle", Expr = "30" },
            new() { Id = "v4", Name = "Ratio", Expr = "0.25" }, new() { Id = "v5", Name = "Depth", Expr = "12.7" }, new() { Id = "v6", Name = "Area", Expr = "400" },
            new() { Id = "v7", Name = "Count", Expr = "4" },
        };
        doc.Features = new() { sk, e };
        var store = new DocStore(doc);
        double[] Lengths() => sk.Constraints.Where(c => c.Id.StartsWith("d")).Select(c => store.DimensionValue(c)).Append(store.EvalParam(e.Depth, "length")).ToArray();
        var was = Lengths();
        Assert.Empty(Document.ChangeUnits(doc, UnitSystem.IPS));
        Assert.Equal(UnitSystem.IPS, doc.Units);
        var now = Lengths();
        for (var i = 0; i < was.Length; i++) H.CloseTo(was[i], now[i], 9);
        // Lengths convert, plain ratios, angles, counts and links stay.
        Assert.Equal(new[] { "3.93700787402", "Width/20", "30", "0.25", "0.5", "0.620001240002", "4" }, doc.Variables.Select(v => v.Expr).ToArray());
        Assert.Equal(
            new[] { "=Width/2", "=Width - 2*Gap + 0.196850393701", "=Angle", "=Width*Ratio", "=sqrt(Area)", "=0.5in + Gap" },
            sk.Constraints.Where(c => c.Id.StartsWith("d")).Select(c => c.Value!.Value.Text).ToArray());
        Assert.Equal("=Depth", e.Depth.Text);
        Document.ChangeUnits(doc, UnitSystem.MMGS);
        Assert.Equal("100", doc.Variables[0].Expr);
    }

    private static Feature CloneFeatureForTest(Feature f) => ParametricJson.Deserialize<Feature>(ParametricJson.Serialize<Feature>(f));

    [Fact]
    public void ConvertsAPendingFeatureAgainstTheConvertedDocumentVariables()
    {
        var doc = Document.NewDocument();
        doc.Variables = new() { new Variable { Id = "v1", Name = "Width", Expr = "100" } };
        var saved = Features.NewExtrude("f1", "Extrude1", "s1", false, 10);
        saved.Depth = "=Width";
        doc.Features = new() { saved };
        var pending = (ExtrudeFeature)CloneFeatureForTest(saved);
        pending.Depth = "=Width/2 + 10";
        var before = doc.Variables.Select(v => v.Clone()).ToList();
        Document.ChangeUnits(doc, UnitSystem.IPS);
        Assert.Empty(Document.ChangeFeatureUnits(pending, UnitSystem.MMGS, UnitSystem.IPS, before, doc.Variables));
        Assert.True(pending.Depth.IsExpr);
        Assert.Contains("Width", pending.Depth.Text);
        H.CloseTo(60, new DocStore(doc).EvalParam(pending.Depth, "length"), 8);
        Assert.Equal("=Width", saved.Depth.Text);
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("delete")]
    public void ReconcilesAPendingExpressionWhenUnitsAndAVariableChangeTogether(string action)
    {
        var doc = Document.NewDocument();
        doc.Variables = new() { new Variable { Id = "v1", Name = "Width", Expr = "100" } };
        var before = doc.Variables.Select(v => v.Clone()).ToList();
        var saved = Features.NewExtrude("f1", "Extrude1", "s1", false, 100);
        var pending = (ExtrudeFeature)CloneFeatureForTest(saved);
        pending.Depth = "=Width/2 + 10";
        if (action == "rename")
        {
            doc.Variables[0].Name = "Span";
            saved.Depth = "=Span";
        }
        else doc.Variables = new();
        doc.Features = new() { saved };
        Document.ChangeUnits(doc, UnitSystem.IPS);
        Assert.Empty(Document.ChangeFeatureUnits(pending, UnitSystem.MMGS, UnitSystem.IPS, before, doc.Variables));
        Assert.True(pending.Depth.IsExpr);
        Assert.DoesNotContain("Width", pending.Depth.Text);
        if (action == "rename") Assert.Contains("Span", pending.Depth.Text);
        H.CloseTo(60, new DocStore(doc).EvalParam(pending.Depth, "length"), 8);
    }

    [Fact]
    public void PreservesAPendingValueWithoutChangingTheConvertedPartVariables()
    {
        var doc = Document.NewDocument();
        doc.Variables = new() { new Variable { Id = "v1", Name = "Count", Expr = "4" } };
        var pending = Features.NewExtrude("f1", "Extrude1", "s1", false, 10);
        pending.Depth = "=Count*2";
        var before = doc.Variables.Select(v => v.Clone()).ToList();
        Document.ChangeUnits(doc, UnitSystem.IPS);
        Assert.Equal(new[] { "Extrude1 Depth" }, Document.ChangeFeatureUnits(pending, UnitSystem.MMGS, UnitSystem.IPS, before, doc.Variables));
        Assert.True(pending.Depth.IsNumber);
        Assert.Equal(8, pending.Depth.Number);
        Assert.Equal(before.Select(v => (v.Id, v.Name, v.Expr)), doc.Variables.Select(v => (v.Id, v.Name, v.Expr)));
    }

    [Fact]
    public void KeepsAValueThatCannotBeConvertedAsTheNumberItWas()
    {
        var doc = Document.NewDocument();
        var e = Features.NewExtrude("f1", "Extrude1", "s1", false, 10);
        e.Depth = "=W*W";
        doc.Variables = new() { new Variable { Id = "v1", Name = "W", Expr = "5" } };
        doc.Features = new() { e };
        Assert.Equal(new[] { "Extrude1 Depth" }, Document.ChangeUnits(doc, UnitSystem.IPS));
        H.CloseTo(25, e.Depth.Number, 9);
    }

    [Fact]
    public void GivesASketchWhoseDimensionIsReplacedByItsValueTheShapeThatValueMakes()
    {
        var doc = Document.NewDocument();
        var sk = H.Sketch("s1", H.Rect(0, 0, 60, 40));
        var lines = sk.Entities.OfType<SkLine>().ToList();
        var l0 = lines[0];
        var l3 = lines[3];
        sk.Constraints.Add(new SkConstraint { Id = "c0", Type = "coincident", Refs = new() { sk.Entities[0].Id, "O" } });
        sk.Constraints.Add(new SkConstraint { Id = "c1", Type = "horizontal", Refs = new() { l0.Id } });
        sk.Constraints.Add(new SkConstraint { Id = "c2", Type = "vertical", Refs = new() { l3.Id } });
        sk.Constraints.Add(new SkConstraint { Id = "d1", Type = "distance", Refs = new() { l0.Id }, Value = "=W*W/60", At = new Vec2(30, -10), Name = "D1" });
        sk.Constraints.Add(new SkConstraint { Id = "d2", Type = "distance", Refs = new() { l3.Id }, Value = 40, At = new Vec2(-10, 20), Name = "D2" });
        // The variable changed after the sketch was last edited: its stored points are still 60 wide.
        doc.Variables = new() { new Variable { Id = "v1", Name = "W", Expr = "90" } };
        doc.Features = new() { sk };
        double Width(SketchFeature s)
        {
            var xs = s.Entities.OfType<SkPoint>().Select(p => p.X).ToList();
            return xs.Max() - xs.Min();
        }
        H.CloseTo(135, Width((SketchFeature)new DocStore(doc).Resolve().Features[0]), 6);
        Assert.Equal(new[] { "D1@s1" }, Document.ChangeUnits(doc, UnitSystem.IPS));
        H.CloseTo(135, sk.Constraints.First(c => c.Id == "d1").Value!.Value.Number, 9);
        H.CloseTo(135, Width((SketchFeature)new DocStore(doc).Resolve().Features[0]), 6);
    }

    // ---- restorable editing sessions ----

    [Fact]
    public void RestoresTheDocumentAndPriorHistoryAfterMoreEditsThanTheUndoLimit()
    {
        var st = new DocStore();
        st.Change("Rename", d => d.Name = "Before");
        var restore = st.RestorePoint("Sketch changes");
        for (var i = 0; i < 125; i++) { var n = i; st.Change("Edit", d => d.Name = $"Edit {n}"); }
        restore();
        Assert.Equal("Before", st.Doc.Name);
        Assert.Equal("Rename", st.UndoLabel);
        Assert.Equal("Sketch changes", st.RedoLabel);
        st.Redo();
        Assert.Equal("Edit 124", st.Doc.Name);
        st.Undo();
        Assert.Equal("Before", st.Doc.Name);
        st.Undo();
        Assert.Equal("Part1", st.Doc.Name);
    }

    [Fact]
    public void RestoresAnEditingSessionEvenAfterUndoCrossesItsStartingPoint()
    {
        var st = new DocStore();
        st.Change("Rename", d => d.Name = "Before");
        var restore = st.RestorePoint("Sketch changes");
        st.Undo();
        restore();
        Assert.Equal("Before", st.Doc.Name);
        Assert.Equal("Rename", st.UndoLabel);
        st.Undo();
        Assert.Equal("Part1", st.Doc.Name);
    }

    // ---- damaged sketch files ----

    [Theory]
    [InlineData("""{"entities":[null]}""")]
    [InlineData("""{"entities":[{"id":"p1","t":"point","x":"10","y":0}]}""")]
    [InlineData("""{"entities":[{"id":"l1","t":"line","a":"missing","b":"O"}]}""")]
    [InlineData("""{"entities":[{"id":"sp1","t":"spline","pts":[]}]}""")]
    [InlineData("""{"constraints":[null]}""")]
    [InlineData("""{"constraints":[{"id":"c1","type":"horizontal","refs":null}]}""")]
    [InlineData("""{"constraints":[{"id":"c1","type":"horizontal","refs":["missing"]}]}""")]
    [InlineData("""{"constraints":[{"id":"d1","type":"distance","refs":["rl0"],"value":10}]}""")]
    [InlineData("""{"constraints":[{"id":"d1","type":"radius","refs":["rp0"],"value":10,"at":[0,0],"name":"D1"}]}""")]
    [InlineData("""{"plane":{"kind":"base","plane":"missing"}}""")]
    [InlineData("""{"plane":{"kind":"face","face":null}}""")]
    [InlineData("""{"frame":{"o":[0,0,0]}}""")]
    public void RejectsInvalidSketchDataBeforeItCanReplaceTheOpenDocument(string badJson)
    {
        var sk = (JsonObject)FeatureNode(H.Sketch("s1", H.Rect(0, 0, 10, 10, "r")));
        foreach (var kv in (JsonObject)JsonNode.Parse(badJson)!) sk[kv.Key] = kv.Value?.DeepClone();
        var doc = NewDocNode();
        doc["features"] = new JsonArray(sk);
        var msg = Throws(() => Document.ParseDocument(doc.ToJsonString()));
        Assert.Matches("damaged.*sketch", msg);
    }

    [Fact]
    public void RejectsDuplicateSketchEntityAndConstraintIds()
    {
        var sk = H.Sketch("s1", H.Rect(0, 0, 10, 10, "r"));
        sk.Entities.Add(new SkPoint { Id = "rp0", X = 20, Y = 20 });
        var doc = NewDocNode();
        doc["features"] = new JsonArray(FeatureNode(sk));
        Assert.Matches("damaged.*sketch", Throws(() => Document.ParseDocument(doc.ToJsonString())));
        sk.Entities.RemoveAt(sk.Entities.Count - 1);
        sk.Constraints = new()
        {
            new SkConstraint { Id = "c1", Type = "horizontal", Refs = new() { "rl0" } },
            new SkConstraint { Id = "c1", Type = "vertical", Refs = new() { "rl1" } },
        };
        var doc2 = NewDocNode();
        doc2["features"] = new JsonArray(FeatureNode(sk));
        Assert.Matches("damaged.*sketch", Throws(() => Document.ParseDocument(doc2.ToJsonString())));
    }

    [Fact]
    public void RoundTripsAllCurveAndDimensionTypesIncludingOriginReferencesAndExpressionErrors()
    {
        var ents = H.Rect(0, 0, 10, 10, "r");
        ents.Add(new SkCircle { Id = "circle", C = "O", R = 4 });
        ents.Add(new SkArc { Id = "arc", C = "O", A = "rp1", B = "rp3" });
        ents.Add(new SkSpline { Id = "spline", Pts = new() { "rp0", "rp1", "rp2" }, Construction = true });
        var sk = H.Sketch("s1", ents);
        sk.Constraints = new() { new SkConstraint { Id = "rel", Type = "coincident", Refs = new() { "O", "rp0" } } };
        var types = new[] { "distance", "hdistance", "vdistance", "angle", "radius", "diameter" };
        for (var i = 0; i < types.Length; i++)
        {
            var type = types[i];
            sk.Constraints.Add(new SkConstraint
            {
                Id = $"d{i}", Type = type, Refs = new() { type is "radius" or "diameter" ? "circle" : "rl0" },
                Value = "=Missing", At = new Vec2(0, 0), Name = $"D{i}", Driven = i == 1,
            });
        }
        var doc = Document.NewDocument();
        doc.Features = new() { sk };
        doc.NextId = 2;
        var text = Document.SerializeDocument(doc);
        var back = Document.ParseDocument(text);
        Assert.Equal(text, Document.SerializeDocument(back));
    }

    // ---- loading during a change batch ----

    [Theory]
    [InlineData("endBatch")]
    [InlineData("cancelBatch")]
    public void DoesNotBringAnOldPartBackWhenADelayedBatchEndArrives(string finish)
    {
        var st = new DocStore(Document.NewDocument("Old part"));
        st.BeginBatch("Drag");
        st.Change("Drag", d => d.Color = "#ff0000");
        st.Load(Document.NewDocument("New part"));
        if (finish == "endBatch") st.EndBatch();
        else st.CancelBatch();
        Assert.Equal("New part", st.Doc.Name);
        Assert.False(st.CanUndo);
        Assert.False(st.CanRedo);
        Assert.False(st.Dirty);
    }

    [Fact]
    public void MakesEditsInTheNewlyLoadedPartIndependentlyUndoable()
    {
        var st = new DocStore(Document.NewDocument("Old part"));
        st.BeginBatch("Drag");
        st.Load(Document.NewDocument("New part"));
        st.Change("Rename", d => d.Name = "Changed new part");
        Assert.Equal("Rename", st.UndoLabel);
        st.Undo();
        Assert.Equal("New part", st.Doc.Name);
    }

    // ---- drawing file validation ----

    private const string DrawingBase = """{"sheet":"A4","landscape":true,"scale":1,"views":[{"id":"v1","kind":"front","x":70,"y":80,"hidden":true,"dims":true}],"title":"","drawnBy":"","notes":""}""";

    [Theory]
    [InlineData("""{"views":[null]}""")]
    [InlineData("""{"views":{}}""")]
    [InlineData("""{"sheet":"A0"}""")]
    [InlineData("""{"sheet":"constructor"}""")]
    [InlineData("""{"landscape":"yes"}""")]
    [InlineData("""{"scale":0}""")]
    [InlineData("""{"scale":-1}""")]
    [InlineData("""{"scale":"1"}""")]
    [InlineData("""{"scale":null}""")]
    [InlineData("""{"views":[{"id":"v1","kind":"constructor","x":70,"y":80,"hidden":true,"dims":true}]}""")]
    [InlineData("""{"views":[{"id":"v1","kind":"front","x":null,"y":80,"hidden":true,"dims":true}]}""")]
    [InlineData("""{"views":[{"id":"v1","kind":"front","x":70,"y":"20","hidden":true,"dims":true}]}""")]
    [InlineData("""{"views":[{"id":"v1","kind":"front","x":70,"y":80,"hidden":"yes","dims":true}]}""")]
    [InlineData("""{"views":[{"id":"v1","kind":"front","x":70,"y":80,"hidden":true,"dims":null}]}""")]
    [InlineData("""{"views":[{"id":"","kind":"front","x":70,"y":80,"hidden":true,"dims":true}]}""")]
    [InlineData("""{"views":[{"id":"v1","kind":"front","x":70,"y":80,"hidden":true,"dims":true},{"id":"v1","kind":"front","x":70,"y":80,"hidden":true,"dims":true}]}""")]
    [InlineData("""{"title":{}}""")]
    [InlineData("""{"drawnBy":5}""")]
    [InlineData("""{"notes":[]}""")]
    public void RejectsDamagedDrawingDataBeforeOpening(string brokenJson)
    {
        var drawing = (JsonObject)JsonNode.Parse(DrawingBase)!;
        foreach (var kv in (JsonObject)JsonNode.Parse(brokenJson)!) drawing[kv.Key] = kv.Value?.DeepClone();
        var doc = NewDocNode();
        doc["drawing"] = drawing;
        var msg = Throws(() => Document.ParseDocument(doc.ToJsonString()));
        Assert.Matches("damaged.*drawing", msg);
    }

    [Fact]
    public void PreservesAllSupportedSheetsAndViewDirectionsIncludingCustomScalesAndOffSheetPositions()
    {
        var kinds = new[] { "front", "back", "left", "right", "top", "bottom", "isometric" };
        foreach (var sheet in new[] { "A4", "A3", "A2", "A1", "Letter", "Tabloid" })
        {
            var views = kinds.Select((kind, i) => new DrawingView { Id = $"v{i}", Kind = kind, X = -20, Y = 900, Hidden = false, Dims = false }).ToList();
            var doc = Document.NewDocument();
            doc.Drawing = new DrawingDoc { Sheet = sheet, Landscape = false, Scale = 0.037, Views = views, Title = "Bracket", DrawnBy = "Designer", Notes = "First issue" };
            var text = Document.SerializeDocument(doc);
            Assert.Equal(text, Document.SerializeDocument(Document.ParseDocument(text)));
        }
        var empty = Document.NewDocument();
        empty.Drawing = new DrawingDoc { Sheet = "A4", Landscape = false, Scale = 0.037, Views = new(), Title = "", DrawnBy = "", Notes = "" };
        Assert.Empty(Document.ParseDocument(Document.SerializeDocument(empty)).Drawing!.Views);
    }

    // ---- identifier counter limits ----

    [Theory]
    [InlineData("9007199254740991")]
    [InlineData("1e100")]
    public void LoadsCounterWithoutProducingDuplicateIdentifiers(string nextIdJson)
    {
        var node = NewDocNode();
        node["nextId"] = JsonNode.Parse(nextIdJson);
        node["features"] = new JsonArray(FeatureNode(H.Sketch("s1", new())));
        var store = new DocStore(Document.ParseDocument(node.ToJsonString()));
        var ids = Enumerable.Range(0, 4).Select(_ => store.NextId("f")).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.True(Js.IsSafeInteger(store.Doc.NextId));
    }

    [Fact]
    public void LoadsArbitrarilyLargeExistingIdentifierSuffixesWithoutPoisoningAllocation()
    {
        var big = "s" + new string('9', 400);
        var node = NewDocNode();
        node["features"] = new JsonArray(FeatureNode(H.Sketch("f9007199254740992", new())), FeatureNode(H.Sketch(big, new())));
        var store = new DocStore(Document.ParseDocument(node.ToJsonString()));
        var ids = Enumerable.Range(0, 4).Select(_ => store.NextId("f")).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.DoesNotContain(ids, id => store.Doc.Features.Any(f => f.Id == id));
        Assert.True(Js.IsSafeInteger(store.Doc.NextId));
    }

    [Fact]
    public void KeepsAllocatingDistinctIdsWhenARunningCounterReachesItsLimit()
    {
        var doc = Document.NewDocument();
        doc.NextId = Js.MAX_SAFE_INTEGER;
        doc.Features.Add(H.Sketch("f1", new()));
        var store = new DocStore(doc);
        var ids = Enumerable.Range(0, 4).Select(_ => store.NextId("f")).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.DoesNotContain("f1", ids);
        Assert.True(Js.IsSafeInteger(store.Doc.NextId));
    }

    [Fact]
    public void RepairsMissingVariableIdentifiersWhenTheNumericCounterIsExhausted()
    {
        var node = NewDocNode();
        node["nextId"] = JsonNode.Parse("9007199254740991");
        node["variables"] = JsonNode.Parse("""[{"name":"Width","expr":"20"},{"name":"Height","expr":"10"},{"name":"Depth","expr":"5"}]""");
        var doc = Document.ParseDocument(node.ToJsonString());
        Assert.Equal(3, doc.Variables.Select(v => v.Id).Distinct().Count());
        Assert.True(doc.Variables.All(v => v.Id.Length > 0));
        Assert.True(Js.IsSafeInteger(doc.NextId));
    }

    [Fact]
    public void RepairsRepeatedVariableIdentifiersWithoutChangingEquationsOrValues()
    {
        var node = NewDocNode();
        node["variables"] = JsonNode.Parse("""[{"id":"v1","name":"Width","expr":"20"},{"id":"v1","name":"Height","expr":"Width/2"},{"id":"v2","name":"Depth","expr":"5"}]""");
        var doc = Document.ParseDocument(node.ToJsonString());
        Assert.Equal(3, doc.Variables.Select(v => v.Id).Distinct().Count());
        Assert.Equal(new[] { ("Width", "20"), ("Height", "Width/2"), ("Depth", "5") }, doc.Variables.Select(v => (v.Name, v.Expr)).ToArray());
        Assert.Equal(10, new DocStore(doc).Resolve().Variables["Height"]);
    }

    [Fact]
    public void DiscardsNonpositiveImportedMaterialDensitiesWhilePreservingPositiveFractions()
    {
        foreach (var density in new[] { -1000.0, 0, 0.5, 2700 })
        {
            var node = NewDocNode();
            node["material"] = new JsonObject { ["name"] = "Custom", ["density"] = density };
            var doc = Document.ParseDocument(node.ToJsonString());
            if (density > 0)
            {
                Assert.NotNull(doc.Material);
                Assert.Equal("Custom", doc.Material!.Name);
                Assert.Equal(density, doc.Material.Density);
            }
            else Assert.Null(doc.Material);
        }
    }

    // ---- history during a change batch ----

    [Fact]
    public void UndoesAnActiveBatchBeforeOlderChangesAndPreservesItForRedo()
    {
        var st = new DocStore(Document.NewDocument("Original"));
        st.Change("Rename", d => d.Name = "Renamed");
        st.BeginBatch("Drag");
        st.Change("Move", d => d.Decimals = 5);
        st.Undo();
        Assert.Equal("Renamed", st.Doc.Name);
        Assert.Equal(2, st.Doc.Decimals);
        st.EndBatch(); // A late pointer-up must not replace the restored history.
        st.Redo();
        Assert.Equal("Renamed", st.Doc.Name);
        Assert.Equal(5, st.Doc.Decimals);
        st.Change("Later edit", d => d.Decimals = 6);
        st.Undo();
        Assert.Equal(5, st.Doc.Decimals);
    }

    [Fact]
    public void AllowsUndoOfTheFirstEditWhileItsBatchIsStillActive()
    {
        var st = new DocStore(Document.NewDocument());
        st.BeginBatch("Drag");
        st.Change("Move", d => d.Decimals = 5);
        Assert.True(st.CanUndo);
        st.Undo();
        Assert.Equal(2, st.Doc.Decimals);
        st.Redo();
        Assert.Equal(5, st.Doc.Decimals);
    }

    [Fact]
    public void RetiresNestedBatchGesturesOnceBeforeUndoReplacesTheDocument()
    {
        var st = new DocStore(Document.NewDocument());
        var ended = new List<int>();
        st.BeginBatch("Outer", () => ended.Add(st.Doc.Decimals));
        st.BeginBatch("Inner", () => ended.Add(st.Doc.Decimals));
        st.Change("Move", d => d.Decimals = 5);
        Assert.Equal("Outer", st.UndoLabel);
        st.Undo();
        Assert.Equal(new[] { 5, 5 }, ended);
        Assert.Equal(2, st.Doc.Decimals);
        st.EndBatch();
        st.EndBatch();
        Assert.Equal(new[] { 5, 5 }, ended);
        st.Redo();
        Assert.Equal(5, st.Doc.Decimals);
    }

    [Fact]
    public void RedoClosesAnUnchangedBatchWithoutLosingTheRedoStep()
    {
        var st = new DocStore(Document.NewDocument());
        st.Change("Edit", d => d.Decimals = 5);
        st.Undo();
        var ended = 0;
        st.BeginBatch("Unmoved drag", () => ended++);
        Assert.True(st.CanRedo);
        st.Redo();
        Assert.Equal(1, ended);
        Assert.Equal(5, st.Doc.Decimals);
        st.EndBatch();
        st.Undo();
        Assert.Equal(2, st.Doc.Decimals);
    }

    [Fact]
    public void AChangedBatchInvalidatesRedoAndRemainsSeparatelyUndoable()
    {
        var st = new DocStore(Document.NewDocument());
        st.Change("Edit", d => d.Decimals = 5);
        st.Undo();
        st.BeginBatch("Drag");
        st.Change("Move", d => d.Decimals = 6);
        Assert.False(st.CanRedo);
        st.Redo();
        Assert.Equal(6, st.Doc.Decimals);
        st.Undo();
        Assert.Equal(2, st.Doc.Decimals);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("load")]
    [InlineData("restore")]
    public void BatchEndRetiresABatchGestureWithoutLeakingItIntoLaterEdits(string end)
    {
        var st = new DocStore(Document.NewDocument());
        var restore = st.RestorePoint("Session");
        var ended = 0;
        st.BeginBatch("Drag", () => ended++);
        st.Change("Move", d => d.Decimals = 5);
        if (end == "cancel") st.CancelBatch();
        else if (end == "load") st.Load(Document.NewDocument());
        else restore();
        Assert.Equal(1, ended);
        st.EndBatch();
        st.Change("Next", d => d.Decimals = 6);
        st.Undo();
        Assert.Equal(2, st.Doc.Decimals);
        Assert.Equal(1, ended);
    }
}
