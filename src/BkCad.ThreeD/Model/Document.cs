// Ported from reference/everything/src/parametric/src/model/document.ts (AGPL-3.0-only).
// The open part document: change transactions, undo/redo, and the feature list
// for the geometry builder.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BkCad.ThreeD.Model;

public sealed class DocumentException : Exception
{
    public DocumentException(string message) : base(message) { }
}

public static class Document
{
    public const string FORMAT = "parametric-part";
    public const double MAX_UNDO = 120;

    private static double NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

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
            Features = new(),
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
        if (raw is not JsonObject obj || JsonUtil.Str(obj["format"]) != FORMAT) throw new DocumentException("This file is not a part created with 3D.");
        if (JsonUtil.Number(obj["version"]) is { } verNum && verNum > 1) throw new DocumentException("This part was created with a newer version of 3D.");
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
        var color = JsonUtil.Str(obj["color"]);
        if (color is null || !Regex.IsMatch(color, "^#[0-9a-f]{6}$", RegexOptions.IgnoreCase)) color = "#b8c4d2";
        obj["color"] = color;
        // Older files only stored the colour, which was always used; keep that as an explicit override.
        var colorOverride = JsonUtil.Bool(obj["colorOverride"])
            ?? !string.Equals(color, "#b8c4d2", StringComparison.OrdinalIgnoreCase);
        if (colorOverride) obj["colorOverride"] = true;
        else obj.Remove("colorOverride");
        if (obj["nodeColors"] is JsonObject rawNodeColors)
        {
            var nodeColors = new JsonObject();
            foreach (var kv in rawNodeColors)
            {
                if (kv.Key.Length == 0 || JsonUtil.Str(kv.Value) is not { } hex || !Regex.IsMatch(hex, "^#[0-9a-f]{6}$", RegexOptions.IgnoreCase)) continue;
                nodeColors[kv.Key] = hex.ToLowerInvariant();
            }
            if (nodeColors.Count > 0) obj["nodeColors"] = nodeColors;
            else obj.Remove("nodeColors");
        }
        else
        {
            obj.Remove("nodeColors");
        }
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
        obj["material"] = material is null ? null : JsonSerializer.SerializeToNode(material, ThreeDJson.Options);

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
            if (JsonUtil.Str(fo["type"]) != "import") continue;
            if (fo.ContainsKey("offset"))
            {
                var off = JsonUtil.NumArray(fo["offset"], 3);
                if (off is null || off.Any(v => !double.IsFinite(v))) fo.Remove("offset");
                else if (off[0] == 0 && off[1] == 0 && off[2] == 0) fo.Remove("offset");
            }
            if (fo.ContainsKey("rotation"))
            {
                var rot = JsonUtil.NumArray(fo["rotation"], 4);
                if (rot is null || rot.Any(v => !double.IsFinite(v)) || rot.All(v => Math.Abs(v) < 1e-12))
                    fo.Remove("rotation");
                else
                {
                    var q = Vec.QNormalize(new Quat(rot[0], rot[1], rot[2], rot[3]));
                    if (q.W < 0) q = new Quat(-q.X, -q.Y, -q.Z, -q.W);
                    if (PartTransform.IsIdentity(q)) fo.Remove("rotation");
                    else fo["rotation"] = new JsonArray(q.X, q.Y, q.Z, q.W);
                }
            }
            if (fo.ContainsKey("scale"))
            {
                var s = JsonUtil.Number(fo["scale"]);
                if (s is not { } sv || !double.IsFinite(sv) || sv <= 0 || PartTransform.IsUnitScale(sv)) fo.Remove("scale");
                else fo["scale"] = sv;
            }
        }
        var rawNextId = JsonUtil.Number(obj["nextId"]);
        obj.Remove("nextId");
        obj.Remove("drawing");
        obj.Remove("cam");
        obj.Remove("study");
        if (obj["measureAnnotations"] is JsonArray rawAnnotations)
        {
            static Vec3? PointOf(JsonNode? node)
            {
                var xyz = JsonUtil.NumArray(node, 3);
                if (xyz is null || xyz.Any(v => !double.IsFinite(v))) return null;
                return new Vec3(xyz[0], xyz[1], xyz[2]);
            }
            var annotations = new JsonArray();
            foreach (var item in rawAnnotations)
            {
                if (item is not JsonObject ao) continue;
                if (JsonUtil.Str(ao["kind"]) is not { } kind || !MeasureAnnotationKind.IsKnown(kind)) continue;
                if (JsonUtil.Number(ao["value"]) is not { } value || !double.IsFinite(value)) continue;
                if (kind == MeasureAnnotationKind.Angle ? value < 0 || value > 180 : value <= 0) continue;
                if (PointOf(ao["a"]) is not { } a || PointOf(ao["b"]) is not { } b) continue;
                annotations.Add(new JsonObject
                {
                    ["kind"] = kind,
                    ["value"] = value,
                    ["a"] = new JsonArray(a.X, a.Y, a.Z),
                    ["b"] = new JsonArray(b.X, b.Y, b.Z),
                });
            }
            if (annotations.Count > 0) obj["measureAnnotations"] = annotations;
            else obj.Remove("measureAnnotations");
        }
        else
        {
            obj.Remove("measureAnnotations");
        }

        var doc = ThreeDJson.Deserialize<PartDocument>(obj);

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
        doc.NextId = Math.Max(rawNextId is { } rn && Js.IsSafeInteger(rn) && rn > 0 ? rn : 1, maxId + 1);
        return doc;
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
        occupiedIds ??= new HashSet<string>(doc.Features.Select(f => f.Id));
        return Ids.UniqueId(prefix, occupiedIds);
    }

    /// <summary>Switches the document's units; stored lengths are in millimetres and keep their size.</summary>
    public static void ChangeUnits(PartDocument doc, UnitSystem units)
    {
        if (!Enum.IsDefined(units) || doc.Units == units) return;
        doc.Units = units;
    }

    /// <summary>
    /// The document as file text. Imported file data no feature uses any more
    /// (the import was deleted) stays in memory for undo but is left out of the file.
    /// </summary>
    public static string SerializeDocument(PartDocument doc)
    {
        var used = WithUsedBlobs(doc);
        return JsonSerializer.Serialize(used, used.GetType(), ThreeDJson.Options);
    }

    public static PartDocument WithUsedBlobs(PartDocument doc)
    {
        var used = new HashSet<string?>();
        foreach (var f in doc.Features) used.Add(f is ImportFeature imp ? imp.Blob : null);
        var keys = doc.Blobs.Keys.ToList();
        if (keys.All(k => used.Contains(k))) return doc;
        var blobs = keys.Where(used.Contains).ToDictionary(k => k, k => doc.Blobs[k]);
        return ShallowCopy(doc, blobs);
    }

    private const long MAX_INFLATED = 1_000_000_000;
    private static readonly byte[] PART_MAGIC = "BKCADP1"u8.ToArray();

    /// <summary>
    /// The part as file bytes: the document's JSON, then each imported body as a raw
    /// section, gzipped. The model version is unchanged, so the envelope carries its own
    /// marker; payloads stay out of the JSON because escaping them costs more than the
    /// write does and inflates a part to several times the size of its own imports.
    /// </summary>
    public static byte[] SerializePart(PartDocument doc, string? name = null)
    {
        var used = WithUsedBlobs(doc);
        var node = JsonSerializer.SerializeToNode(used, used.GetType(), ThreeDJson.Options)!.AsObject();
        if (!string.IsNullOrEmpty(name)) node["name"] = name;
        var keys = used.Blobs.Keys.ToList();
        var blobs = node["blobs"] as JsonObject ?? new JsonObject();
        foreach (var k in keys) blobs[k] = "";
        node["blobs"] = blobs;
        var header = Encoding.UTF8.GetBytes(node.ToJsonString(ThreeDJson.Options));
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            gz.Write(PART_MAGIC);
            WriteLength(gz, header.Length);
            gz.Write(header);
            WriteLength(gz, keys.Count);
            foreach (var k in keys)
            {
                var key = Encoding.UTF8.GetBytes(k);
                var data = Encoding.UTF8.GetBytes(used.Blobs[k]);
                WriteLength(gz, key.Length);
                gz.Write(key);
                WriteLength(gz, data.Length);
                gz.Write(data);
            }
        }
        return ms.ToArray();
    }

    /// <summary>
    /// Part file bytes, whether written by this version or the JSON text an older one wrote.
    /// </summary>
    public static PartDocument ParsePart(byte[] data)
    {
        var body = Inflate(data);
        if (body.Length < PART_MAGIC.Length || !body.AsSpan(0, PART_MAGIC.Length).SequenceEqual(PART_MAGIC))
            return ParseDocument(Encoding.UTF8.GetString(body));
        var at = PART_MAGIC.Length;
        var headerLen = ReadLength(body, ref at);
        if (headerLen < 0 || headerLen > body.Length - at) throw Damage("header");
        var doc = ParseDocument(Encoding.UTF8.GetString(body, at, headerLen));
        at += headerLen;
        var count = ReadLength(body, ref at);
        // One section per imported body; a part file has no business holding more.
        if (count < 0 || count > 4096) throw Damage("blob count");
        for (var i = 0; i < count; i++)
        {
            var keyLen = ReadLength(body, ref at);
            if (keyLen < 0 || keyLen > body.Length - at) throw Damage("blob name");
            var key = Encoding.UTF8.GetString(body, at, keyLen);
            at += keyLen;
            var len = ReadLength(body, ref at);
            if (len < 0 || len > body.Length - at) throw Damage("blob data");
            doc.Blobs[key] = Encoding.UTF8.GetString(body, at, len);
            at += len;
        }
        return doc;
    }

    private static DocumentException Damage(string what) => new($"The part file is damaged ({what}).");

    private static void WriteLength(Stream s, int value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, value);
        s.Write(b);
    }

    private static int ReadLength(byte[] body, ref int at)
    {
        if (at + 4 > body.Length) return -1;
        var value = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at, 4));
        at += 4;
        return value;
    }

    /// <summary>Container files are gzipped; an older part is the JSON text itself.</summary>
    private static byte[] Inflate(byte[] data)
    {
        if (data.Length < 2 || data[0] != 0x1f || data[1] != 0x8b) return data;
        try
        {
            using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            var buf = new byte[1 << 16];
            int n;
            while ((n = gz.Read(buf, 0, buf.Length)) > 0)
            {
                if (ms.Length + n > MAX_INFLATED) throw new DocumentException("The part file is damaged (too large).");
                ms.Write(buf, 0, n);
            }
            gz.Close();
            return ms.ToArray();
        }
        catch (InvalidDataException)
        {
            throw new DocumentException("The part file is damaged (compressed data).");
        }
    }

    private static PartDocument ShallowCopy(PartDocument doc, Dictionary<string, string> blobs)
    {
        PartDocument copy;
        copy = new PartDocument();
        copy.Format = doc.Format;
        copy.Version = doc.Version;
        copy.Name = doc.Name;
        copy.Units = doc.Units;
        copy.Decimals = doc.Decimals;
        copy.Material = doc.Material;
        copy.Color = doc.Color;
        copy.ColorOverride = doc.ColorOverride;
        copy.NodeColors = doc.NodeColors is null ? null : new Dictionary<string, string>(doc.NodeColors);
        copy.Features = doc.Features;
        copy.MeasureAnnotations = doc.MeasureAnnotations?.Select(a => a.Clone()).ToList();
        copy.Blobs = blobs;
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

    /// <summary>Drops the document, history and listeners for a window that closed.</summary>
    public void Release()
    {
        Doc = Document.NewDocument();
        Dirty = false;
        historyFilters.Clear();
        undoStack.Clear();
        redoStack.Clear();
        dropped = 0;
        batchDepth = 0;
        batchSnap = null;
        batchLabel = "";
        batchChanged = false;
        batchEnds.Clear();
        listeners.Clear();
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
        var node = (JsonObject)JsonSerializer.SerializeToNode(Doc, Doc.GetType(), ThreeDJson.Options)!;
        node.Remove("blobs");
        if (historyFilters.Count == 0) return node.ToJsonString(ThreeDJson.Options);
        foreach (var filter in historyFilters.ToList()) filter(node);
        return node.ToJsonString(ThreeDJson.Options);
    }

    private static PartDocument ParseSnapshot(string snap)
    {
        var node = JsonNode.Parse(snap)!;
        return ThreeDJson.Deserialize<PartDocument>(node);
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

    public double UnitScale => Units.UNIT_SYSTEMS[Doc.Units].Scale;
}
