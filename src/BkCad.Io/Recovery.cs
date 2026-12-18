// Ported from reference/everything/src/cad/src/io/storage.js, the "recovery"
// IndexedDB store (AGPL-3.0-only): a copy of every open drawing plus the
// session of open ids, kept so work survives a crash or an accidental close.
// Here they are JSON records in a folder under the app data directory.

using System.Text;
using System.Text.Json.Nodes;
using BkCad.Core;

namespace BkCad.Io;

/// <summary>One stored recovery copy: the drawing file, name, view and modified flag.</summary>
public sealed class RecoveryRecord
{
    public required string Id;
    public required string Name;
    public string? File;
    public required byte[] Data;
    public double[]? View;
    public bool Modified;
    public long SavedAt;
}

/// <summary>The drawings that were open, and which one was active.</summary>
public sealed class RecoverySession
{
    public List<string> Docs = new();
    public string? Active;
}

public sealed class RecoveryStore
{
    private readonly string _docsDir;
    private readonly string _sessionPath;

    public RecoveryStore(string root)
    {
        _docsDir = Path.Combine(root, "recovery");
        _sessionPath = Path.Combine(root, "session.json");
    }

    /// <summary>Store a record; false when storage is unavailable or full.</summary>
    public bool Put(RecoveryRecord r)
    {
        try
        {
            Directory.CreateDirectory(_docsDir);
            var path = PathFor(r.Id);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, ToJson(r).ToJsonString(), Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Recovery: could not store record '{r.Id}'", err);
            return false;
        }
    }

    public RecoveryRecord? Get(string id)
    {
        try
        {
            var path = PathFor(id);
            return File.Exists(path) ? FromJson(Parse(path)) : null;
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Recovery: could not read record '{id}'", err);
            return null;
        }
    }

    /// <summary>Every stored record, or null when they cannot be read (not the same as none).</summary>
    public List<RecoveryRecord>? All()
    {
        try
        {
            Directory.CreateDirectory(_docsDir);
            var list = new List<RecoveryRecord>();
            foreach (var path in Directory.EnumerateFiles(_docsDir, "*.json"))
                if (FromJson(Parse(path)) is { } r) list.Add(r);
            return list;
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Recovery: could not list records in {_docsDir}", err);
            return null;
        }
    }

    public void Delete(string id)
    {
        try
        {
            File.Delete(PathFor(id));
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Recovery: could not delete record '{id}'", err);
        }
    }

    public bool SetSession(RecoverySession s)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_sessionPath)!);
            var o = new JsonObject();
            var arr = new JsonArray();
            foreach (var id in s.Docs) arr.Add(id);
            o["docs"] = arr;
            o["active"] = s.Active;
            var tmp = _sessionPath + ".tmp";
            File.WriteAllText(tmp, o.ToJsonString(), Encoding.UTF8);
            File.Move(tmp, _sessionPath, overwrite: true);
            return true;
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Recovery: could not save session to {_sessionPath}", err);
            return false;
        }
    }

    /// <summary>
    /// The stored session, or none. Readable is false when it cannot be read,
    /// which is not the same as there being none.
    /// </summary>
    public (bool Readable, RecoverySession? Session) GetSession()
    {
        try
        {
            if (!File.Exists(_sessionPath)) return (true, null);
            if (JsonNode.Parse(File.ReadAllText(_sessionPath)) is not JsonObject o) return (false, null);
            var docs = new List<string>();
            if (o["docs"] is JsonArray arr)
                foreach (var n in arr)
                    if (n is JsonValue v && v.TryGetValue<string>(out var id) && id != null) docs.Add(id);
            var active = o["active"] is JsonValue av && av.TryGetValue<string>(out var a) ? a : null;
            return (true, new RecoverySession { Docs = docs, Active = active });
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Recovery: could not read session from {_sessionPath}", err);
            return (false, null);
        }
    }

    private string PathFor(string id) => Path.Combine(_docsDir, Path.GetFileName(id) + ".json");

    private static JsonObject? Parse(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Recovery: could not parse {path}", err);
            return null;
        }
    }

    private static JsonObject ToJson(RecoveryRecord r)
    {
        var o = new JsonObject
        {
            ["id"] = r.Id,
            ["name"] = r.Name,
            ["file"] = r.File,
            ["modified"] = r.Modified,
            ["savedAt"] = r.SavedAt,
            ["data"] = Convert.ToBase64String(r.Data),
        };
        if (r.View is { Length: 3 } view)
        {
            var arr = new JsonArray();
            foreach (var v in view) arr.Add(v);
            o["view"] = arr;
        }
        return o;
    }

    private static RecoveryRecord? FromJson(JsonObject? o)
    {
        if (o == null) return null;
        try
        {
            var id = o["id"]?.GetValue<string>();
            var name = o["name"]?.GetValue<string>();
            var data = o["data"]?.GetValue<string>();
            if (string.IsNullOrEmpty(id) || name == null || data == null) return null;
            double[]? view = null;
            if (o["view"] is JsonArray va && va.Count == 3)
                view = [.. va.Select(n => n!.GetValue<double>())];
            return new RecoveryRecord
            {
                Id = id,
                Name = name,
                File = o["file"]?.GetValue<string>(),
                Data = Convert.FromBase64String(data),
                View = view,
                Modified = o["modified"]?.GetValue<bool>() ?? false,
                SavedAt = o["savedAt"]?.GetValue<long>() ?? 0,
            };
        }
        catch (Exception err)
        {
            Diagnostics.Report("Recovery: malformed record fields", err);
            return null;
        }
    }
}
