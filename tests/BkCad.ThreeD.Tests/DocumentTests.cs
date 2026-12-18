// Ported from reference/everything/src/parametric/tests/document.test.ts (AGPL-3.0-only).

using System.Text.Json.Nodes;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

public class DocumentTests
{
    private static readonly string Q = ((char)34).ToString();

    private static JsonObject NewDocNode(string name = "Part1")
        => (JsonObject)JsonNode.Parse(Document.SerializeDocument(Document.NewDocument(name)))!;

    private static JsonNode FeatureNode(Feature f) => JsonNode.Parse(ThreeDJson.Serialize<Feature>(f))!;

    private static ImportFeature Import(string id, string blob = "b1") => new()
    {
        Id = id, Name = id, Format = "step", Blob = blob, FileName = "x.step",
    };

    private static string Throws(Action a) => Assert.Throws<DocumentException>(a).Message;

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
    public void SwitchesUnitsWhileStoredLengthsStayInMillimetres()
    {
        var doc = Document.NewDocument();
        Document.ChangeUnits(doc, UnitSystem.IPS);
        Assert.Equal(UnitSystem.IPS, doc.Units);
        Assert.Equal(25.4, new DocStore(doc).UnitScale, 9);
        Document.ChangeUnits(doc, UnitSystem.MMGS);
        Assert.Equal(UnitSystem.MMGS, doc.Units);
        Document.ChangeUnits(doc, (UnitSystem)99);
        Assert.Equal(UnitSystem.MMGS, doc.Units);
    }

    [Fact]
    public void RoundTripsThroughSerializationAndValidatesInput()
    {
        var doc = Document.NewDocument("Round");
        doc.Features = new() { Import("f1") };
        doc.Blobs["b1"] = "ISO-10303-21; data";
        var back = Document.ParseDocument(Document.SerializeDocument(doc));
        Assert.Equal("Round", back.Name);
        Assert.Single(back.Features);
        var imp = Assert.IsType<ImportFeature>(back.Features[0]);
        Assert.Equal("f1", imp.Id);
        Assert.Equal("b1", imp.Blob);
        Assert.Equal("x.step", imp.FileName);
        Assert.Equal("ISO-10303-21; data", back.Blobs["b1"]);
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
            ["features"] = new JsonArray(FeatureNode(Import("s1")), FeatureNode(Import("f7"))),
        };
        var doc = Document.ParseDocument(raw.ToJsonString());
        Assert.Equal(UnitSystem.MMGS, doc.Units);
        Assert.Equal(2, doc.Decimals);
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
    public void RefusesADamagedFeatureListAndRepairsDamagedValuesThatWouldBreakTheAppLater()
    {
        var noId = new JsonObject { ["id"] = "f1", ["type"] = "import" };
        noId.Remove("id");
        Assert.Matches("damaged [(]invalid feature[)]", Throws(() => Document.ParseDocument(new JsonObject
        {
            ["format"] = "parametric-part", ["version"] = 1, ["features"] = new JsonArray(noId),
        }.ToJsonString())));

        var node = NewDocNode();
        // A part saved while the app still had global variables loads without them.
        node["variables"] = JsonNode.Parse("""[null,{"name":5},{"id":"v2","name":"W","expr":10},{"name":"H","expr":"2*W"}]""");
        node["features"] = new JsonArray(FeatureNode(Import("s1")), JsonNode.Parse("""{"id":"f3","type":"import"}"""));
        node["blobs"] = 5;
        node["material"] = "steel";
        node["color"] = 7;
        var doc = Document.ParseDocument(node.ToJsonString());
        Assert.DoesNotContain("variables", Document.SerializeDocument(doc));
        Assert.Equal("f3", doc.Features[1].Name);
        Assert.Empty(doc.Blobs);
        Assert.Null(doc.Material);
        Assert.Equal("#b8c4d2", doc.Color);
        Assert.Equal(4, doc.NextId);
    }

    [Fact]
    public void TreatsAnOlderNonDefaultColorAsAnExplicitOverrideAndSanitizesComponentColors()
    {
        var node = NewDocNode();
        node["color"] = "#ff0000";
        node["nodeColors"] = JsonNode.Parse("""{"0/1":"#00FF00","":"#123456","0/2":"red","0/3":5,"0/4":"#11223344"}""");
        var doc = Document.ParseDocument(node.ToJsonString());
        Assert.Equal("#ff0000", doc.Color);
        Assert.True(doc.ColorOverride);
        Assert.Equal("#00ff00", doc.NodeColors!["0/1"]);
        Assert.Single(doc.NodeColors!);
        var saved = (JsonObject)JsonNode.Parse(Document.SerializeDocument(doc))!;
        Assert.True(JsonUtil.Bool(saved["colorOverride"]));
        Assert.Equal("#00ff00", JsonUtil.Str(saved["nodeColors"]!["0/1"]));

        // An explicit flag wins over what the colour alone would suggest.
        var explicitOff = NewDocNode();
        explicitOff["color"] = "#ff0000";
        explicitOff["colorOverride"] = false;
        Assert.False(Document.ParseDocument(explicitOff.ToJsonString()).ColorOverride);
        var explicitOn = NewDocNode();
        explicitOn["colorOverride"] = true;
        explicitOn["nodeColors"] = 5;
        var on = Document.ParseDocument(explicitOn.ToJsonString());
        Assert.True(on.ColorOverride);
        Assert.Null(on.NodeColors);

        var plain = Document.ParseDocument(NewDocNode().ToJsonString());
        Assert.False(plain.ColorOverride);
        Assert.Null(plain.NodeColors);
        var plainSaved = (JsonObject)JsonNode.Parse(Document.SerializeDocument(plain))!;
        Assert.False(plainSaved.ContainsKey("colorOverride"));
        Assert.False(plainSaved.ContainsKey("nodeColors"));
    }

    [Fact]
    public void KeepsAppearanceColorsWhenTheFileLeavesOutUnusedImportBlobs()
    {
        var doc = Document.NewDocument();
        doc.Blobs["unused"] = "x";
        doc.Color = "#123456";
        doc.ColorOverride = true;
        doc.NodeColors = new() { ["0/1"] = "#abcdef" };
        var used = Document.WithUsedBlobs(doc);
        Assert.NotSame(doc, used);
        Assert.True(used.ColorOverride);
        Assert.Equal("#123456", used.Color);
        Assert.Equal("#abcdef", used.NodeColors!["0/1"]);
        used.NodeColors["0/2"] = "#000000";
        Assert.Single(doc.NodeColors!);
    }

    [Fact]
    public void UndoesAndRedoesComponentColors()
    {
        var st = new DocStore(Document.NewDocument());
        st.Change("Appearance", d =>
        {
            d.NodeColors ??= new Dictionary<string, string>(StringComparer.Ordinal);
            d.NodeColors["0/2"] = "#ff0000";
        });
        Assert.Equal("#ff0000", st.Doc.NodeColors!["0/2"]);
        st.Undo();
        Assert.Null(st.Doc.NodeColors);
        st.Redo();
        Assert.Equal("#ff0000", st.Doc.NodeColors!["0/2"]);
    }

    // ---- restorable editing sessions ----

    [Fact]
    public void RestoresTheDocumentAndPriorHistoryAfterMoreEditsThanTheUndoLimit()
    {
        var st = new DocStore();
        st.Change("Rename", d => d.Name = "Before");
        var restore = st.RestorePoint("Session changes");
        for (var i = 0; i < 125; i++) { var n = i; st.Change("Edit", d => d.Name = $"Edit {n}"); }
        restore();
        Assert.Equal("Before", st.Doc.Name);
        Assert.Equal("Rename", st.UndoLabel);
        Assert.Equal("Session changes", st.RedoLabel);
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
        var restore = st.RestorePoint("Session changes");
        st.Undo();
        restore();
        Assert.Equal("Before", st.Doc.Name);
        Assert.Equal("Rename", st.UndoLabel);
        st.Undo();
        Assert.Equal("Part1", st.Doc.Name);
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

    // ---- identifier counter limits ----

    [Theory]
    [InlineData("9007199254740991")]
    [InlineData("1e100")]
    public void LoadsCounterWithoutProducingDuplicateIdentifiers(string nextIdJson)
    {
        var node = NewDocNode();
        node["nextId"] = JsonNode.Parse(nextIdJson);
        node["features"] = new JsonArray(FeatureNode(Import("s1")));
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
        node["features"] = new JsonArray(FeatureNode(Import("f9007199254740992")), FeatureNode(Import(big)));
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
        doc.Features.Add(Import("f1"));
        var store = new DocStore(doc);
        var ids = Enumerable.Range(0, 4).Select(_ => store.NextId("f")).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.DoesNotContain("f1", ids);
        Assert.True(Js.IsSafeInteger(store.Doc.NextId));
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
