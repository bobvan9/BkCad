// Ported from reference/everything/src/parametric/src/model/document.ts (AGPL-3.0-only).
// The open part document: change transactions, undo/redo, and evaluation of
// parameters (expressions and global variables) into plain numbers for the
// geometry worker.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Sketch;
using ConvertItem = BkCad.Parametric.Model.Expr.ConvertItem;

namespace BkCad.Parametric.Model;

public sealed class DocumentException : Exception
{
    public DocumentException(string message) : base(message) { }
}

public sealed class ResolveResult
{
    public List<Feature> Features { get; init; } = new();
    public Dictionary<string, string> Errors { get; init; } = new();
    public Dictionary<string, double> Variables { get; init; } = new();
    public Dictionary<string, string> VariableErrors { get; init; } = new();
}

public static class Document
{
    public const string FORMAT = "parametric-part";
    public const double MAX_UNDO = 120;

    private static double NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static StaticStudy ParseStudyOrThrow(JsonNode node)
    {
        try
        {
            return Fea.ParseStudy(node);
        }
        catch (Exception e) when (e is not DocumentException)
        {
            throw new DocumentException(e.Message);
        }
    }

    public static PartDocument NewDocument(string name = "Part1", UnitSystem units = UnitSystem.MMGS)
    {
        var now = NowMs();
        return new PartDocument
        {
            Format = FORMAT,
            Version = 1,
            Name = name,
            Units = units,
            Decimals = units == UnitSystem.IPS ? 3 : 2,
            Material = null,
            Color = "#b8c4d2",
            Variables = new(),
            Features = new(),
            Rollback = null,
            Blobs = new(),
            NextId = 1,
            Created = now,
            Modified = now,
        };
    }

    /// <summary>Validates and normalises a parsed document (throws a readable error).</summary>
    public static PartDocument ParseDocument(string text)
    {
        JsonNode? raw;
        try
        {
            raw = JsonNode.Parse(text);
        }
        catch
        {
            throw new DocumentException("This file is not a valid part file.");
        }
        if (raw is not JsonObject obj || JsonUtil.Str(obj["format"]) != FORMAT) throw new DocumentException("This file is not a part created with Parametric.");
        if (JsonUtil.Number(obj["version"]) is { } verNum && verNum > 1) throw new DocumentException("This part was created with a newer version of Parametric.");
        if (JsonUtil.Number(obj["version"]) != 1) throw new DocumentException("The part file is damaged (unknown version).");
        if (obj["features"] is not JsonArray rawFeatures) throw new DocumentException("The part file is damaged (no feature list).");
        // Only known types: an unknown one (or "constructor", which looks up a prototype
        // member in every per-type table) has no geometry and broke evaluation.
        foreach (var fn in rawFeatures)
        {
            if (fn is not JsonObject fo || JsonUtil.Str(fo["id"]) is null || JsonUtil.Str(fo["type"]) is not { } typeStr
                || !Enum.TryParse<FeatureType>(typeStr, false, out var ft) || JsonUtil.EnumName(ft) != typeStr || !Features.FEATURE_LABELS.ContainsKey(ft))
                throw new DocumentException("The part file is damaged (invalid feature).");
        }
        var featureIds = new HashSet<string>();
        foreach (var fn in rawFeatures)
        {
            var id = JsonUtil.Str(fn!.AsObject()["id"])!;
            if (id.Length == 0 || featureIds.Contains(id)) throw new DocumentException("The part file is damaged (invalid feature identifiers).");
            featureIds.Add(id);
        }
        // Check nested geometry before loading can replace the current document.
        foreach (var fn in rawFeatures)
        {
            var fo = fn!.AsObject();
            if (JsonUtil.Str(fo["type"]) == "sketch" && !ValidateSketch.ValidSketch(fo)) throw new DocumentException("The part file is damaged (invalid sketch).");
        }
        foreach (var fn in rawFeatures)
        {
            if (!ValidateFeature.ValidFeature(fn)) throw new DocumentException("The part file is damaged (invalid feature references).");
        }

        var units = Enum.TryParse<UnitSystem>(JsonUtil.Str(obj["units"]), false, out var rawUnits) && JsonUtil.EnumName(rawUnits) == JsonUtil.Str(obj["units"]) ? rawUnits : UnitSystem.MMGS;
        var baseName = JsonUtil.Str(obj["name"]) ?? "Part1";
        var baseDecimals = units == UnitSystem.IPS ? 3 : 2;
        var now = NowMs();

        // Repair the raw tree into the shapes the typed model can hold.
        obj["format"] = FORMAT;
        obj["version"] = 1;
        obj["name"] = baseName;
        obj["units"] = JsonUtil.EnumName(units);
        var decimals = JsonUtil.Number(obj["decimals"]) is { } dn && Js.IsInteger(dn) && dn >= 0 && dn <= 8 ? (int)dn : baseDecimals;
        obj["decimals"] = decimals;
        var rollback = JsonUtil.Number(obj["rollback"]) is { } rb && Js.IsInteger(rb) && rb >= int.MinValue && rb <= int.MaxValue ? (int)rb : (int?)null;
        obj["rollback"] = rollback is { } rbv ? JsonValue.Create(rbv) : null;
        var color = JsonUtil.Str(obj["color"]);
        if (color is null || !Regex.IsMatch(color, "^#[0-9a-f]{6}$", RegexOptions.IgnoreCase)) color = "#b8c4d2";
        obj["color"] = color;
        foreach (var k in new[] { "created", "modified" })
        {
            var t = JsonUtil.Number(obj[k]);
            if (t is not { } tv || !double.IsFinite(tv) || Math.Abs(tv) > 8.64e15) obj[k] = now;
        }
        // Material: only a named material with a positive density is kept.
        MaterialRef? material = null;
        if (obj["material"] is JsonObject mo && JsonUtil.Str(mo["name"]) is { } mName && JsonUtil.Number(mo["density"]) is { } density && double.IsFinite(density) && density > 0)
        {
            material = new MaterialRef { Name = mName, Density = density, E = JsonUtil.Number(mo["E"]), Nu = JsonUtil.Number(mo["nu"]), Yield = JsonUtil.Number(mo["yield"]), Uts = JsonUtil.Number(mo["uts"]) };
            // Elastic properties that are not a complete, valid set are dropped (the material stays).
            material = Materials.NormalizeMaterial(material);
        }
        obj["material"] = material is null ? null : JsonSerializer.SerializeToNode(material, ParametricJson.Options);

        // Global variables that are not variables are dropped rather than breaking every rebuild.
        var variables = new JsonArray();
        if (obj["variables"] is JsonArray rawVars)
        {
            foreach (var vn in rawVars)
            {
                if (vn is not JsonObject vo || JsonUtil.Str(vo["name"]) is not { } vName) continue;
                var vid = JsonUtil.Str(vo["id"]) ?? "";
                var vex = ExprText(vo["expr"]);
                variables.Add(new JsonObject { ["id"] = vid, ["name"] = vName, ["expr"] = vex });
            }
        }
        obj["variables"] = variables;
        var blobs = new JsonObject();
        if (obj["blobs"] is JsonObject rawBlobs)
        {
            foreach (var kv in rawBlobs)
            {
                if (kv.Value is not null) blobs[kv.Key] = JsonUtil.Str(kv.Value) ?? JsonValueText(kv.Value);
            }
        }
        obj["blobs"] = blobs;
        foreach (var fn in rawFeatures)
        {
            var fo = fn!.AsObject();
            if (JsonUtil.Str(fo["name"]) is not { Length: > 0 }) fo["name"] = JsonUtil.Str(fo["id"])!;
        }
        var rawNextId = JsonUtil.Number(obj["nextId"]);
        obj.Remove("nextId");

        if (obj["drawing"] is not null && !ValidateDrawing.Valid(obj["drawing"])) throw new DocumentException("The part file is damaged (invalid drawing).");
        // Machining and study data are handled on the typed model below.
        var camNode = obj["cam"];
        var studyNode = obj["study"];
        obj.Remove("cam");
        obj.Remove("study");

        var doc = ParametricJson.Deserialize<PartDocument>(obj);
        // Machining data that cannot be read is dropped rather than refusing the part.
        doc.Cam = camNode is null ? null : Cam.NormalizeCam(camNode);
        doc.Study = studyNode is null ? null : ParseStudyOrThrow(studyNode);

        // New feature ids must not collide with existing ones, even when the file's
        // counter is missing or stale.
        var maxId = 0.0;
        void ConsiderId(string? id)
        {
            var m = Regex.Match(id ?? "", @"^[a-z]+(\d+)$", RegexOptions.IgnoreCase);
            if (!m.Success) return;
            if (!double.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var suffix)) return;
            // Unsafe suffixes cannot be emitted by the numeric allocator.
            if (Js.IsSafeInteger(suffix) && suffix < Js.MAX_SAFE_INTEGER) maxId = Math.Max(maxId, suffix);
        }
        foreach (var f in doc.Features) ConsiderId(f.Id);
        foreach (var v in doc.Variables) ConsiderId(v.Id);
        foreach (var id in Cam.CamIds(doc.Cam)) ConsiderId(id);
        foreach (var id in Fea.StudyIds(doc.Study)) ConsiderId(id);
        doc.NextId = Math.Max(rawNextId is { } rn && Js.IsSafeInteger(rn) && rn > 0 ? rn : 1, maxId + 1);

        var variableIds = new HashSet<string>();
        HashSet<string>? occupiedIds = null;
        foreach (var v in doc.Variables)
        {
            // Variable references use names, so repairing an ID preserves equations.
            if (v.Id.Length == 0 || variableIds.Contains(v.Id))
            {
                // At the counter limit, reserve IDs once for the whole repair pass.
                if (doc.NextId == Js.MAX_SAFE_INTEGER)
                {
                    occupiedIds ??= new HashSet<string>(featureIds.Concat(doc.Variables.Select(item => item.Id)).Where(x => x is not null)!);
                }
                v.Id = AllocateId(doc, "v", occupiedIds);
            }
            variableIds.Add(v.Id);
        }
        return doc;
    }

    private static string ExprText(JsonNode? v)
    {
        if (v is null) return "";
        if (JsonUtil.Str(v) is { } s) return s;
        return v.GetValueKind() switch
        {
            JsonValueKind.Number => JsonUtil.Number(v) is { } n ? Js.Num(n) : "",
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    private static string JsonValueText(JsonNode? v)
    {
        if (v is null) return "";
        if (JsonUtil.Str(v) is { } s) return s;
        return v.GetValueKind() switch
        {
            JsonValueKind.Number => JsonUtil.Number(v) is { } n ? Js.Num(n) : "",
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    /// <summary>Ordinary documents keep compact IDs; exhausted counters use independent IDs.</summary>
    public static string AllocateId(PartDocument doc, string prefix = "f", HashSet<string>? occupiedIds = null)
    {
        if (Js.IsSafeInteger(doc.NextId) && doc.NextId > 0 && doc.NextId < Js.MAX_SAFE_INTEGER)
        {
            var id = $"{prefix}{Js.Num(doc.NextId)}";
            doc.NextId++;
            occupiedIds?.Add(id);
            return id;
        }
        // Never increment past the last exactly representable integer.
        doc.NextId = Js.MAX_SAFE_INTEGER;
        occupiedIds ??= new HashSet<string>(doc.Features.Select(f => f.Id).Concat(doc.Variables.Select(v => v.Id)));
        return Ids.UniqueId(prefix, occupiedIds);
    }

    /// <summary>
    /// Calls fn with every expression in the document (global variables, feature
    /// values and sketch dimensions) and stores what it returns in its place.
    /// </summary>
    public static void MapExpressions(PartDocument doc, Func<string, string, string> fn)
    {
        foreach (var v in doc.Variables) v.Expr = fn(v.Expr, "variable");
        foreach (var f in doc.Features)
        {
            if (Features.PARAM_FIELDS.TryGetValue(f.Type, out var fields))
            {
                foreach (var fd in fields)
                {
                    var v = Features.GetPath(f, fd.Path);
                    if (v is { IsExpr: true } p) Features.SetPath(f, fd.Path, fn(p.Text, fd.Kind));
                }
            }
            if (f is SketchFeature sk)
            {
                foreach (var c in sk.Constraints)
                    if (ConstraintUtil.IsDimension(c) && c.Value is { IsExpr: true } cv) c.Value = fn(cv.Text, c.Type == "angle" ? "angle" : "length");
            }
        }
    }

    /// <summary>
    /// Switches the document's units. Numbers are stored in millimetres and keep
    /// their size; expressions are written in display units, so the plain numbers
    /// in them that stand for lengths are converted too. A value whose expression
    /// cannot be converted keeps its size as a plain number. Returns the names of
    /// the values that were unlinked that way.
    /// </summary>
    public static List<string> ChangeUnits(PartDocument doc, UnitSystem units)
    {
        return ConvertUnits(doc, units);
    }

    /// <summary>Reconciles an uncommitted feature's units and references with the current part.</summary>
    public static List<string> ChangeFeatureUnits(Feature feature, UnitSystem from, UnitSystem to, List<Variable> before, List<Variable> after, Dictionary<string, NameReplacement>? references = null)
    {
        references ??= Expr.VariableReferenceChanges(before, after);
        var doc = NewDocument("", from);
        doc.Features = new List<Feature> { feature };
        doc.Variables = before.Select(v => v.Clone()).ToList();
        // Deleted values still use the old display units; insert them before scaling.
        var removed = new Dictionary<string, NameReplacement>();
        var renamed = new Dictionary<string, NameReplacement>();
        foreach (var kv in references)
        {
            if (kv.Value.IsNumber) removed[kv.Key] = kv.Value;
            else renamed[kv.Key] = kv.Value;
        }
        MapFeatureReferences(doc, removed);
        return ConvertUnits(doc, to, after, renamed);
    }

    private static void MapFeatureReferences(PartDocument doc, Dictionary<string, NameReplacement>? references)
    {
        if (references is not { Count: > 0 }) return;
        var saved = doc.Variables;
        doc.Variables = new List<Variable>();
        try
        {
            MapExpressions(doc, (src, _) => Expr.RenameReferences(src, references));
        }
        finally
        {
            doc.Variables = saved;
        }
    }

    private static List<string> ConvertUnits(PartDocument doc, UnitSystem units, List<Variable>? variablesAfter = null, Dictionary<string, NameReplacement>? renamed = null)
    {
        if (!Enum.IsDefined(units)) return new();
        if (doc.Units == units)
        {
            MapFeatureReferences(doc, renamed);
            return new();
        }
        var k = Units.UNIT_SYSTEMS[doc.Units].Scale / Units.UNIT_SYSTEMS[units].Scale;
        Dictionary<string, double> Values(PartDocument d)
        {
            var st = new DocStore(d);
            var vars = Expr.EvaluateVariables(d.Variables.Select(v => (v.Name, v.Expr)).ToList()).Values;
            var outp = new Dictionary<string, double>();
            foreach (var f in d.Features)
            {
                if (Features.PARAM_FIELDS.TryGetValue(f.Type, out var fields))
                {
                    foreach (var fd in fields)
                    {
                        var v = Features.GetPath(f, fd.Path);
                        if (v is { IsExpr: true } pv)
                        {
                            try { outp[$"{f.Id}|{fd.Path}"] = st.EvalParam(pv, fd.Kind, vars); }
                            catch { /* already an error */ }
                        }
                    }
                }
                if (f is SketchFeature sf)
                {
                    foreach (var c in sf.Constraints)
                    {
                        if (ConstraintUtil.IsDimension(c) && c.Value is { IsExpr: true })
                        {
                            try { outp[$"{sf.Id}|{c.Id}"] = st.DimensionValue(c, vars); }
                            catch { /* already an error */ }
                        }
                    }
                }
            }
            return outp;
        }
        var before = Values(doc);
        var items = new List<ConvertItem>();
        var vi = 0;
        MapExpressions(doc, (src, kind) =>
        {
            if (kind == "variable") items.Add(ConvertItem.Variable(src, doc.Variables[vi++].Name));
            else items.Add(new ConvertItem(src, kind == "length" ? 1 : 0));
            return src;
        });
        var converted = Expr.ConvertExpressionUnits(items, k);
        var i = 0;
        MapExpressions(doc, (src, _) =>
        {
            var res = i < converted.Count ? converted[i] ?? src : src;
            i++;
            return res;
        });
        MapFeatureReferences(doc, renamed);
        doc.Units = units;
        if (variablesAfter is not null) doc.Variables = variablesAfter;
        // Whatever did not keep its value becomes the plain number it was.
        var after = Values(doc);
        var unlinked = new List<string>();
        static bool Same(double a, double? b) => b is { } bb && Math.Abs(a - bb) <= 1e-9 * Math.Max(1, Math.Abs(a));
        foreach (var f in doc.Features)
        {
            if (Features.PARAM_FIELDS.TryGetValue(f.Type, out var fields))
            {
                foreach (var fd in fields)
                {
                    if (before.TryGetValue($"{f.Id}|{fd.Path}", out var was) && !Same(was, after.TryGetValue($"{f.Id}|{fd.Path}", out var av) ? av : null))
                    {
                        Features.SetPath(f, fd.Path, was);
                        unlinked.Add($"{f.Name} {fd.Label}");
                    }
                }
            }
            if (f is not SketchFeature sk) continue;
            var sketchUnlinked = false;
            foreach (var c in sk.Constraints)
            {
                var hasWas = before.TryGetValue($"{sk.Id}|{c.Id}", out var was);
                if (ConstraintUtil.IsDimension(c) && hasWas && !Same(was, after.TryGetValue($"{sk.Id}|{c.Id}", out var av) ? av : null))
                {
                    c.Value = was;
                    unlinked.Add($"{c.Name}@{sk.Name}");
                    sketchUnlinked = true;
                }
            }
            // Stored geometry is only solved for the values its expressions had when it
            // was last edited; a sketch whose dimensions are all numbers again is not
            // re-solved when the part rebuilds, so give it the shape those values make.
            if (sketchUnlinked)
            {
                var st = new DocStore(doc);
                var vars = Expr.EvaluateVariables(doc.Variables.Select(v => (v.Name, v.Expr)).ToList()).Values;
                try
                {
                    Solver.SolveSketch(sk.Entities, sk.Constraints, new SolveOptions { ValueOf = d => st.DimensionValue(d, vars), Analyze = false });
                }
                catch
                {
                    /* the rebuild reports the sketch's error */
                }
            }
        }
        return unlinked;
    }

    /// <summary>
    /// The document as file text. Imported file data no feature uses any more (the
    /// import was deleted) stays in memory for undo but is left out of the file.
    /// </summary>
    public static string SerializeDocument(PartDocument doc)
    {
        var used = WithUsedBlobs(doc);
        return JsonSerializer.Serialize(used, used.GetType(), ParametricJson.Options);
    }

    public static PartDocument WithUsedBlobs(PartDocument doc)
    {
        var used = new HashSet<string?>();
        foreach (var f in doc.Features) used.Add(f is ImportFeature imp ? imp.Blob : null);
        // An assembly keeps the copies of its parts as blobs (see assembly.ts).
        if (doc is AssemblyDocument asm)
            foreach (var p in asm.Parts) used.Add(p.Blob);
        var keys = doc.Blobs.Keys.ToList();
        if (keys.All(k => used.Contains(k))) return doc;
        var blobs = keys.Where(used.Contains).ToDictionary(k => k, k => doc.Blobs[k]);
        return ShallowCopy(doc, blobs);
    }

    /// <summary>A shallow copy of the document with another feature list (for trial resolves).</summary>
    public static PartDocument WithFeatures(PartDocument doc, List<Feature> features)
    {
        var copy = ShallowCopy(doc, doc.Blobs);
        copy.Features = features;
        return copy;
    }

    private static PartDocument ShallowCopy(PartDocument doc, Dictionary<string, string> blobs)
    {
        PartDocument copy;
        if (doc is AssemblyDocument a)
        {
            copy = new AssemblyDocument
            {
                Parts = a.Parts, Components = a.Components, Mates = a.Mates, Explode = a.Explode, Exploded = a.Exploded, Studies = a.Studies,
            };
        }
        else copy = new PartDocument();
        copy.Format = doc.Format;
        copy.Version = doc.Version;
        copy.Name = doc.Name;
        copy.Units = doc.Units;
        copy.Decimals = doc.Decimals;
        copy.Material = doc.Material;
        copy.Color = doc.Color;
        copy.Variables = doc.Variables;
        copy.Features = doc.Features;
        copy.Rollback = doc.Rollback;
        copy.Blobs = blobs;
        copy.Drawing = doc.Drawing;
        copy.Cam = doc.Cam;
        copy.Study = doc.Study;
        copy.NextId = doc.NextId;
        copy.Created = doc.Created;
        copy.Modified = doc.Modified;
        return copy;
    }
}

public sealed class DocStore
{
    private sealed record UndoEntry(string Snap, string Label);

    public PartDocument Doc { get; private set; }
    public bool Dirty = false;
    private readonly List<UndoEntry> undoStack = new();
    private readonly List<UndoEntry> redoStack = new();
    private readonly HashSet<Action<string>> listeners = new();
    private readonly HashSet<Action<JsonNode>> historyFilters = new();
    private int batchDepth = 0;
    private string? batchSnap = null;
    private string batchLabel = "";
    private bool batchChanged = false;
    private readonly List<Action> batchEnds = new();
    /// <summary>Old steps dropped from the bottom of the undo stack.</summary>
    private int dropped = 0;

    public DocStore(PartDocument? doc = null)
    {
        Doc = doc ?? Document.NewDocument();
    }

    public Action On(Action<string> fn)
    {
        listeners.Add(fn);
        return () => listeners.Remove(fn);
    }

    public void Emit(string reason)
    {
        foreach (var fn in listeners.ToList()) fn(reason);
    }

    /// <summary>Replaces the whole document (open/new); clears history.</summary>
    public void Load(PartDocument doc)
    {
        Doc = doc;
        historyFilters.Clear();
        undoStack.Clear();
        redoStack.Clear();
        dropped = 0;
        // A delayed pointer-up/cancel from the old document must not restore its
        // batch or turn subsequent changes in the new document into that batch.
        ReleaseBatch();
        batchLabel = "";
        Dirty = false;
        Emit("load");
    }

    /// <summary>Excludes a transient preview from history without changing the visible document.
    /// The filter receives an isolated copy without import blobs; unsubscribe before applying the preview.
    /// </summary>
    public Action FilterHistory(Action<JsonNode> fn)
    {
        historyFilters.Add(fn);
        return () => historyFilters.Remove(fn);
    }

    private string Snapshot()
    {
        var node = (JsonObject)JsonSerializer.SerializeToNode(Doc, Doc.GetType(), ParametricJson.Options)!;
        node.Remove("blobs");
        if (historyFilters.Count == 0) return node.ToJsonString(ParametricJson.Options);
        foreach (var filter in historyFilters.ToList()) filter(node);
        return node.ToJsonString(ParametricJson.Options);
    }

    private static PartDocument ParseSnapshot(string snap)
    {
        var node = JsonNode.Parse(snap)!;
        if (JsonUtil.Str(node["format"]) == AsmConst.ASSEMBLY_FORMAT) return ParametricJson.Deserialize<AssemblyDocument>(node);
        return ParametricJson.Deserialize<PartDocument>(node);
    }

    private void Restore(string snap)
    {
        var blobs = Doc.Blobs;
        var parsed = ParseSnapshot(snap);
        parsed.Blobs = blobs;
        Doc = parsed;
    }

    /// <summary>
    /// Captures an editing session's starting state independently of the bounded
    /// undo history. Calling the result restores that state and its history;
    /// the discarded session can be redone as one step. Snapshot strings are
    /// shared with history and large import blobs are never copied.
    /// </summary>
    public Action RestorePoint(string label)
    {
        var snap = Snapshot();
        var undo = new List<UndoEntry>(undoStack);
        var redo = new List<UndoEntry>(redoStack);
        var droppedAt = dropped;
        return () =>
        {
            var current = Snapshot();
            ReleaseBatch();
            Restore(snap);
            undoStack.Clear();
            undoStack.AddRange(undo);
            redoStack.Clear();
            if (current == snap) redoStack.AddRange(redo);
            else redoStack.Add(new UndoEntry(current, label));
            dropped = droppedAt;
            if (current != snap) Dirty = true;
            Emit("undo");
        };
    }

    /// <summary>Applies a change as one undoable step.</summary>
    public void Change(string label, Action<PartDocument> fn, string reason = "change")
    {
        if (batchDepth > 0)
        {
            fn(Doc);
            batchChanged = true;
            Doc.Modified = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Dirty = true;
            Emit(reason);
            return;
        }
        var before = Snapshot();
        fn(Doc);
        var after = Snapshot();
        if (after == before) return;
        Doc.Modified = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        undoStack.Add(new UndoEntry(before, label));
        if (undoStack.Count > Document.MAX_UNDO) { undoStack.RemoveAt(0); dropped++; }
        redoStack.Clear();
        Dirty = true;
        Emit(reason);
    }

    /// <summary>Groups changes into one undo step; onEnd retires the gesture even if history ends it early.</summary>
    public void BeginBatch(string label, Action? onEnd = null)
    {
        if (batchDepth++ == 0)
        {
            batchSnap = Snapshot();
            batchLabel = label;
            batchChanged = false;
        }
        if (onEnd is not null) batchEnds.Add(onEnd);
    }

    private void ReleaseBatch()
    {
        batchDepth = 0;
        batchSnap = null;
        batchChanged = false;
        var ends = batchEnds.ToList();
        batchEnds.Clear();
        foreach (var end in ends) end();
    }

    public void EndBatch()
    {
        if (batchDepth == 0 || --batchDepth > 0) return;
        if (batchSnap is not null && Snapshot() != batchSnap)
        {
            undoStack.Add(new UndoEntry(batchSnap, batchLabel));
            if (undoStack.Count > Document.MAX_UNDO) { undoStack.RemoveAt(0); dropped++; }
            redoStack.Clear();
        }
        ReleaseBatch();
    }

    /// <summary>Drops a batch, restoring the state from before it started.</summary>
    public void CancelBatch()
    {
        if (batchDepth == 0) return;
        if (batchSnap is not null) Restore(batchSnap);
        ReleaseBatch();
        Emit("change");
    }

    public bool CanUndo => batchChanged || undoStack.Count > 0;
    public int UndoDepth => undoStack.Count;
    public bool CanRedo => !batchChanged && redoStack.Count > 0;
    public string UndoLabel => batchChanged ? batchLabel : undoStack.Count > 0 ? undoStack[^1].Label : "";
    public string RedoLabel => redoStack.Count > 0 ? redoStack[^1].Label : "";

    public void Undo()
    {
        while (batchDepth > 0) EndBatch();
        if (undoStack.Count == 0) return;
        var s = undoStack[^1];
        undoStack.RemoveAt(undoStack.Count - 1);
        redoStack.Add(new UndoEntry(Snapshot(), s.Label));
        Restore(s.Snap);
        Dirty = true;
        Emit("undo");
    }

    public void Redo()
    {
        while (batchDepth > 0) EndBatch();
        if (redoStack.Count == 0) return;
        var s = redoStack[^1];
        redoStack.RemoveAt(redoStack.Count - 1);
        undoStack.Add(new UndoEntry(Snapshot(), s.Label));
        Restore(s.Snap);
        Dirty = true;
        Emit("redo");
    }

    /// <summary>
    /// Position in the undo history that stays valid while steps are added
    /// (unlike undoDepth, which stops growing once old steps are dropped).
    /// </summary>
    public int UndoMark => dropped + undoStack.Count;

    /// <summary>
    /// Restores the document as it was at an undo mark, dropping the steps made
    /// since (they cannot be redone).
    /// </summary>
    public void RevertTo(int mark)
    {
        var i = mark - dropped;
        if (batchDepth > 0 || i < 0 || i >= undoStack.Count) return;
        var snap = undoStack[i].Snap;
        undoStack.RemoveRange(i, undoStack.Count - i);
        Restore(snap);
        Dirty = true;
        Emit("undo");
    }

    /// <summary>Merges the undo steps made since an undo mark into one step with this label.</summary>
    public void Squash(int mark, string label)
    {
        var i = Math.Max(0, mark - dropped);
        if (i >= undoStack.Count) return;
        var first = undoStack[i];
        undoStack.RemoveRange(i, undoStack.Count - i);
        undoStack.Add(new UndoEntry(first.Snap, label));
    }

    public string NextId(string prefix = "f") => Document.AllocateId(Doc, prefix);

    public Feature? Feature(string id) => Doc.Features.FirstOrDefault(f => f.Id == id);
    public T? Feature<T>(string id) where T : Feature => Doc.Features.FirstOrDefault(f => f.Id == id) as T;

    public int IndexOf(string id) => Doc.Features.FindIndex(f => f.Id == id);

    /// <summary>Number of features that are built (the rollback position).</summary>
    public int BuiltCount
    {
        get
        {
            var r = Doc.Rollback;
            return r is null ? Doc.Features.Count : Math.Max(0, Math.Min(r.Value, Doc.Features.Count));
        }
    }

    public double UnitScale => Units.UNIT_SYSTEMS[Doc.Units].Scale;

    /// <summary>Evaluates one parameter.</summary>
    public double EvalParam(Param p, string kind, Dictionary<string, double>? vars = null)
    {
        if (p.IsNumber) return p.Number;
        var values = vars ?? Expr.EvaluateVariables(Doc.Variables.Select(v => (v.Name, v.Expr)).ToList()).Values;
        var src = Regex.Replace(p.Text, @"\A=", "");
        var v = Expr.Evaluate(src, new EvalOptions
        {
            Kind = kind == "count" ? "none" : kind,
            BareScale = kind == "length" ? UnitScale : 1,
            Lookup = n => values.TryGetValue(n, out var val) ? val : null,
        });
        return kind == "count" ? Js.Round(v) : v;
    }

    public double DimensionValue(SkConstraint d, Dictionary<string, double>? vars = null)
    {
        return EvalParam(d.Value ?? new Param(0), d.Type == "angle" ? "angle" : "length", vars);
    }

    public static Feature CloneFeature(Feature f)
    {
        var node = JsonSerializer.SerializeToNode(f, typeof(Feature), ParametricJson.Options)!;
        return node.Deserialize<Feature>(ParametricJson.Options)!;
    }

    /// <summary>Features with every parameter evaluated; sketches with expressions re-solved.</summary>
    public ResolveResult Resolve()
    {
        var eval = Expr.EvaluateVariables(Doc.Variables.Select(v => (v.Name, v.Expr)).ToList());
        var values = eval.Values;
        var errors = new Dictionary<string, string>();
        var features = new List<Feature>();
        foreach (var f in Doc.Features)
        {
            var output = f;
            if (Features.PARAM_FIELDS.TryGetValue(f.Type, out var fields))
            {
                foreach (var fd in fields)
                {
                    var v = Features.GetPath(f, fd.Path);
                    if (v is not { IsExpr: true } pv) continue;
                    if (ReferenceEquals(output, f)) output = CloneFeature(f);
                    try
                    {
                        Features.SetPath(output, fd.Path, EvalParam(pv, fd.Kind, values));
                    }
                    catch (Exception e)
                    {
                        // An unused value (hidden in the panel) fails neither the tree status nor the build.
                        if (Features.ParamActive(f, fd.Path)) errors[f.Id] = $"{fd.Label}: {e.Message}";
                        Features.SetPath(output, fd.Path, 0);
                    }
                }
            }
            if (f is SketchFeature sf && sf.Constraints.Any(c => ConstraintUtil.IsDimension(c) && c.Value is { IsExpr: true }))
            {
                var sk = (SketchFeature)CloneFeature(f);
                try
                {
                    // Name the dimension, as feature values name their field ("Depth: ..."):
                    // "Unknown name" alone did not say which of the sketch's dimensions to fix.
                    double ValueOf(SkConstraint d)
                    {
                        try { return DimensionValue(d, values); }
                        catch (Exception e) { throw new ExprError($"{d.Name}: {e.Message}"); }
                    }
                    Solver.SolveSketch(sk.Entities, sk.Constraints, new SolveOptions { ValueOf = ValueOf, Analyze = false });
                    // The geometry worker solves again sketches whose projected model
                    // geometry moved; it has no variables, so it gets the values.
                    if (External.HasExternal(sk))
                        foreach (var c in sk.Constraints)
                            if (ConstraintUtil.IsDimension(c) && c.Value is { IsExpr: true })
                                c.Value = DimensionValue(c, values);
                }
                catch (Exception e)
                {
                    errors[f.Id] = e.Message;
                }
                output = sk;
            }
            features.Add(output);
        }
        return new ResolveResult { Features = features, Errors = errors, Variables = values, VariableErrors = eval.Errors };
    }
}
