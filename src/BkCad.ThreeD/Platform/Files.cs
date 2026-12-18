// Ported from reference/everything/src/parametric/src/platform/files.ts (AGPL-3.0-only).
// Part files are stored on this computer: each open document has a location
//   { id }  a part file (.bk3d) in the local parts folder
// Files never go into the key-value store.
//
// Storage seams (localStorage, the parts directory, locks) are injectable; the
// Desktop host wires up native equivalents under the app data directory.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Core;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Platform;

/// <summary>The browser's synchronous small-value storage (localStorage).</summary>
public interface ILocalStorage
{
    int Length { get; }
    string? Key(int index);
    string? GetItem(string key);
    void SetItem(string key, string value);
    void RemoveItem(string key);
    void Clear();
}

/// <summary>A file read back from browser storage (OPFS).</summary>
public interface IOpfsFile
{
    long Size { get; }
    double LastModified { get; }
    Task<string> Text();
    Task<byte[]> Bytes();
}

/// <summary>An entry listed from a directory in browser storage (OPFS).</summary>
public interface IOpfsEntryHandle
{
    bool IsFile { get; }
    Task<IOpfsFile> GetFile();
}

/// <summary>A file handle in browser storage (OPFS).</summary>
public interface IOpfsFileHandle
{
    Task<IOpfsFile> GetFile();
    Task WriteText(string text);
    Task WriteBytes(byte[] data);
}

/// <summary>A directory handle in browser storage (OPFS).</summary>
public interface IOpfsDirectory
{
    Task<IOpfsFileHandle> GetFileHandle(string name, bool create = false) => throw new NotSupportedException();
    Task RemoveEntry(string name) => throw new NotSupportedException();
    IAsyncEnumerable<(string Name, IOpfsEntryHandle Handle)> Entries() => throw new NotSupportedException();
}

/// <summary>Cross-tab locks (navigator.locks in the browser).</summary>
public interface IWebLocks
{
    /// <summary>Requests a lock; null when it is held elsewhere (with <paramref name="ifAvailable"/>).</summary>
    Task<IDisposable?> Request(string name, bool ifAvailable);
    Task<List<string>> QueryHeld();
}

/// <summary>A part file's location: an id in local storage or a file the user chose on this computer.</summary>
public sealed class PartLocation
{
    public string Id { get; set; } = "";
    public string? Path { get; set; }
    public bool IsFile => !string.IsNullOrEmpty(Path);

    public static PartLocation Local(string id) => new() { Id = id };
    public static PartLocation File(string path) => new() { Path = path };
}

public sealed class FileEntry
{
    public string Name { get; set; } = "";
    public PartLocation Location { get; set; } = new();
    public double Modified { get; set; }
    public double? Size { get; set; }
}

public sealed class FileIndexRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double Modified { get; set; }
    public double Size { get; set; }
}

public sealed class RecentPart
{
    public PartLocation Location { get; set; } = new();
    public string Name { get; set; } = "";
    public double Opened { get; set; }
}

public sealed record LoadResult(byte[] Data);
public sealed record SaveResult(PartLocation Location);
public sealed record OrphanRecovery(string File, string Text);
public sealed record SaveChannelMessage(string Type, PartLocation? Location = null);

public static class Files
{
    public const string EXT = ".bk3d";
    public const string LEGACY_EXT = ".parametric";
    /// <summary>Files that open as an imported body rather than as a part document.</summary>
    public static readonly string[] IMPORT_EXTS = { ".step", ".stp", ".igs", ".iges", ".sldprt", ".x_t", ".stl" };
    public static bool IsStepFile(string name) => name.EndsWith(".step", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".stp", StringComparison.OrdinalIgnoreCase);
    public static bool IsIgesFile(string name) => name.EndsWith(".igs", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".iges", StringComparison.OrdinalIgnoreCase);
    public static bool IsSolidWorksFile(string name) =>
        name.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".slddrw", StringComparison.OrdinalIgnoreCase);
    public static bool IsParasolidFile(string name) => name.EndsWith(".x_t", StringComparison.OrdinalIgnoreCase);
    public static bool IsStlFile(string name) => name.EndsWith(".stl", StringComparison.OrdinalIgnoreCase);
    /// <summary>A part file's name, whatever the case of its extension.</summary>
    public static bool IsPartFile(string name) =>
        name.EndsWith(EXT, StringComparison.OrdinalIgnoreCase) || name.EndsWith(LEGACY_EXT, StringComparison.OrdinalIgnoreCase);
    private const string LOCAL_DIR = "parametric-parts";
    private const string LOCAL_INDEX = "parametric:local-parts";
    private const string RECENT_KEY = "parametric:recent";
    private const string NO_LOCAL_STORAGE = "Part storage on this computer is not available.";

    // ---- Host seams ----

    public static ILocalStorage? LocalStorage { get; set; }
    /// <summary>Returns the local (OPFS) directory, creating it; null when browser storage is unavailable.</summary>
    public static Func<Task<IOpfsDirectory?>>? GetOpfsDir { get; set; }
    /// <summary>Cross-tab locks; null when unavailable.</summary>
    public static IWebLocks? Locks { get; set; }
    /// <summary>Asks once for this site's storage to be kept (navigator.storage.persist).</summary>
    public static Func<Task>? PersistStorage { get; set; }
    /// <summary>Clock in milliseconds (Date.now in the browser).</summary>
    public static Func<double> NowMs { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    /// <summary>Browser user agent and touch points, for the file picker accept list.</summary>
    public static string UserAgent { get; set; } = "";
    public static int MaxTouchPoints { get; set; }
    /// <summary>Sends a message to other tabs/windows (BroadcastChannel 'parametric-saves'); the host wires it up.</summary>
    public static Action<SaveChannelMessage>? SendSaveMessage { get; set; }

    private static ILocalStorage Ls => LocalStorage ?? throw new InvalidOperationException("localStorage is not available.");

    /// <summary>
    /// A name usable as a file name: no path or reserved characters, no control
    /// characters (tabs and line breaks become spaces), at most 120 characters,
    /// counted as characters so a cut never splits an emoji in half.
    /// </summary>
    public static string SafeName(string? name)
    {
        var src = string.IsNullOrEmpty(name) ? "Untitled" : name!;
        // Whitespace runs collapse to one space.
        var sb = new StringBuilder();
        foreach (var ch in src)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length == 0 || sb[^1] != ' ') sb.Append(' ');
            }
            else sb.Append(ch);
        }
        // Control characters cannot be in a file name.
        var sb2 = new StringBuilder();
        foreach (var ch in sb.ToString())
        {
            if (ch <= 0x1f || (ch >= 0x7f && ch <= 0x9f)) continue;
            sb2.Append(ch);
        }
        // Path and reserved characters become '-'.
        var sb3 = new StringBuilder();
        foreach (var ch in sb2.ToString())
        {
            var bad = ch == (char)92 || ch == '/' || ch == ':' || ch == '*' || ch == '?' || ch == '"' || ch == '<' || ch == '>' || ch == '|';
            if (bad)
            {
                if (sb3.Length == 0 || sb3[^1] != '-') sb3.Append('-');
            }
            else sb3.Append(ch);
        }
        var trimmed = sb3.ToString().Trim();
        // Counted as characters (code points), so a cut never splits an emoji in half.
        var sb4 = new StringBuilder();
        var count = 0;
        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (count >= 120) break;
            sb4.Append(rune.ToString());
            count++;
        }
        var result = sb4.ToString().Trim();
        return result.Length > 0 ? result : "Untitled";
    }

    // ---- Local (OPFS) ----

    private static async Task<IOpfsDirectory?> OpfsDir()
    {
        if (GetOpfsDir == null) return null;
        try
        {
            return await GetOpfsDir();
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: OPFS directory unavailable", err);
            return null;
        }
    }

    private static bool Nonempty(JsonNode? v) => JsonUtil.Str(v) is string s && s.Length > 0;
    private static double FiniteNumber(JsonNode? v) => JsonUtil.Number(v) is double n && double.IsFinite(n) ? n : 0;

    private static List<FileIndexRow> ReadIndex()
    {
        try
        {
            var raw = Ls.GetItem(LOCAL_INDEX) ?? "";
            var v = JsonNode.Parse(string.IsNullOrEmpty(raw) ? "[]" : raw);
            var rows = new List<FileIndexRow>();
            if (v is JsonArray arr)
            {
                foreach (var p in arr)
                {
                    // One damaged metadata row must not hide all the user's other files or
                    // make the index update throw after a successful file write.
                    if (p is not JsonObject o || !Nonempty(o["id"]) || JsonUtil.Str(o["name"]) is not string name) continue;
                    rows.Add(new FileIndexRow { Id = JsonUtil.Str(o["id"])!, Name = name, Modified = FiniteNumber(o["modified"]), Size = Math.Max(0, FiniteNumber(o["size"])) });
                }
            }
            return rows;
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: parts index could not be read or parsed", err);
            return new List<FileIndexRow>();
        }
    }

    private static string IndexToJson(List<FileIndexRow> list)
    {
        var arr = new JsonArray();
        foreach (var r in list) arr.Add(new JsonObject { ["id"] = r.Id, ["name"] = r.Name, ["modified"] = r.Modified, ["size"] = r.Size });
        return arr.ToJsonString();
    }

    private static string RecentToJson(List<RecentPart> list)
    {
        var arr = new JsonArray();
        foreach (var r in list)
        {
            var loc = r.Location.IsFile
                ? new JsonObject { ["type"] = "file", ["path"] = r.Location.Path }
                : new JsonObject { ["type"] = "local", ["id"] = r.Location.Id };
            arr.Add(new JsonObject { ["location"] = loc, ["name"] = r.Name, ["opened"] = r.Opened });
        }
        return arr.ToJsonString();
    }

    private static void WriteIndex(List<FileIndexRow> list) => StoreLocally(LOCAL_INDEX, IndexToJson(list));

    /// <summary>
    /// Stores a small value in localStorage. Recovery copies written by closing
    /// tabs (see writeRecoveryOnUnload) only add the last seconds to the copies in
    /// browser storage: when the origin's quota is reached they give way, so the
    /// list of parts, the recent parts and the preferences are always written.
    /// </summary>
    public static bool StoreLocally(string key, string value)
    {
        try
        {
            Ls.SetItem(key, value);
            return true;
        }
        catch
        {
            try
            {
                foreach (var k in UnloadKeys()) Ls.RemoveItem(k);
                Ls.SetItem(key, value);
                return true;
            }
            catch (Exception err)
            {
                Diagnostics.Report($"3D storage: could not store '{key}'", err);
                return false;
            }
        }
    }

    private static List<string> UnloadKeys()
    {
        var keys = new List<string>();
        var ls = Ls;
        for (var i = 0; i < ls.Length; i++)
        {
            var k = ls.Key(i);
            if (k != null && k.StartsWith(UNLOAD_PREFIX, StringComparison.Ordinal)) keys.Add(k);
        }
        return keys;
    }

    public static async Task<bool> LocalAvailable() => await OpfsDir() != null;

    private static async Task WriteFile(IOpfsDirectory dir, string name, string text)
    {
        var fh = await dir.GetFileHandle(name, true);
        await fh.WriteText(text);
    }

    private static async Task WriteFile(IOpfsDirectory dir, string name, byte[] data)
    {
        var fh = await dir.GetFileHandle(name, true);
        await fh.WriteBytes(data);
    }

    private static async Task LocalWrite(string id, string name, byte[] data)
    {
        var dir = await OpfsDir();
        if (dir == null) throw new Exception(NO_LOCAL_STORAGE);
        await WriteFile(dir, $"{id}{EXT}", data);
        var list = ReadIndex().Where(p => p.Id != id).ToList();
        list.Insert(0, new FileIndexRow { Id = id, Name = name, Modified = NowMs(), Size = data.Length });
        WriteIndex(list);
        KeepStorage();
    }

    private static bool persistAsked;
    /// <summary>
    /// Asks once for this site's storage to be kept: otherwise the browser may
    /// clear it when the device runs short of space, and the parts in it with it.
    /// </summary>
    private static void KeepStorage()
    {
        if (persistAsked) return;
        persistAsked = true;
        if (PersistStorage == null) return;
        _ = PersistStorage().ContinueWith(t =>
        {
            if (t.Exception is { } err) Diagnostics.Report("3D storage: persistent storage request failed", err.GetBaseException());
        }, TaskContinuationOptions.OnlyOnFaulted);
    }

    private static async Task<byte[]> LocalRead(string id)
    {
        var dir = await OpfsDir();
        if (dir == null) throw new Exception(NO_LOCAL_STORAGE);
        try
        {
            var fh = await dir.GetFileHandle($"{id}{EXT}", false);
            return await (await fh.GetFile()).Bytes();
        }
        catch (Exception e) when (IsMissing(e))
        {
            var fh = await dir.GetFileHandle($"{id}{LEGACY_EXT}", false);
            return Encoding.UTF8.GetBytes(await (await fh.GetFile()).Text());
        }
    }

    private static async Task LocalDelete(string id)
    {
        var dir = await OpfsDir();
        if (dir == null) throw new Exception(NO_LOCAL_STORAGE);
        try
        {
            await dir.RemoveEntry($"{id}{EXT}");
        }
        catch (Exception e)
        {
            // Only a missing file counts as already deleted. Other failures must keep
            // the part discoverable so the user can retry or download it.
            if (!IsMissing(e)) throw;
            try
            {
                await dir.RemoveEntry($"{id}{LEGACY_EXT}");
            }
            catch (Exception legacyError)
            {
                if (!IsMissing(legacyError)) throw;
            }
        }
        WriteIndex(ReadIndex().Where(p => p.Id != id).ToList());
    }

    private static bool IsMissing(Exception e) =>
        e is FileNotFoundException or DirectoryNotFoundException
        || Regex.IsMatch(e.Message ?? "", "not_found|does not exist|404", RegexOptions.IgnoreCase);

    // ---- Public API ----

    public static Task<PartLocation> NewLocation(string name) => Task.FromResult(NewLocalLocation());

    /// <summary>A new file in local storage.</summary>
    public static PartLocation NewLocalLocation()
    {
        var existing = new HashSet<string>(ReadIndex().Select(p => p.Id));
        string id;
        do
        {
            var bytes = new byte[16];
            RandomNumberGenerator.Fill(bytes);
            var parts = new string[4];
            for (var i = 0; i < 4; i++) parts[i] = BitConverter.ToUInt32(bytes, i * 4).ToString(System.Globalization.CultureInfo.InvariantCulture);
            id = "part-" + string.Join("-", parts);
        } while (existing.Contains(id));
        return PartLocation.Local(id);
    }

    /// <summary>Writes a part file. Returns where it was written.</summary>
    public static async Task<SaveResult> SavePart(PartLocation location, string name, byte[] data)
    {
        if (location.IsFile) await File.WriteAllBytesAsync(location.Path!, data);
        else await LocalWrite(location.Id, name, data);
        RememberRecent(location, name);
        AnnounceSaved(location);
        return new SaveResult(location);
    }

    // ---- The list of parts changed (a save, rename or delete here or in another tab) ----

    private static readonly List<Action> partsListeners = new();
    private static readonly List<Action<PartLocation>> deletedListeners = new();
    private static readonly List<Action<PartLocation>> savedElsewhereListeners = new();

    /// <summary>Calls <paramref name="fn"/> after a part is saved, renamed or deleted (in this tab or another). Returns an unsubscribe.</summary>
    public static Action OnPartsChanged(Action fn)
    {
        partsListeners.Add(fn);
        return () => partsListeners.Remove(fn);
    }

    private static void PartsChanged()
    {
        foreach (var fn in partsListeners.ToList()) fn();
    }

    /// <summary>The parts the user can open changed as a whole (signed in or out): lists show them again.</summary>
    public static void AccountPartsChanged() => PartsChanged();

    public static void AnnounceSaved(PartLocation location)
    {
        PartsChanged();
        try
        {
            SendSaveMessage?.Invoke(new SaveChannelMessage("saved", Location: location));
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: saved notification to other windows failed", err);
        }
    }

    private static PartLocation? MessageLocation(PartLocation? loc)
    {
        if (loc == null) return null;
        if (loc.IsFile) return PartLocation.File(loc.Path!);
        if (loc.Id.Length > 0) return PartLocation.Local(loc.Id);
        return null;
    }

    /// <summary>Another tab/window posted a message on the save channel.</summary>
    public static void ReceiveSaveMessage(SaveChannelMessage m)
    {
        PartsChanged();
        if (m.Type == "saved")
        {
            var loc = MessageLocation(m.Location);
            if (loc != null) foreach (var fn in savedElsewhereListeners.ToList()) fn(loc);
        }
        else if (m.Type == "deleted")
        {
            var loc = MessageLocation(m.Location);
            if (loc != null) foreach (var fn in deletedListeners.ToList()) fn(loc);
        }
    }

    /// <summary>Calls <paramref name="fn"/> when another instance saves a part.</summary>
    public static void OnSavedElsewhere(Action<PartLocation> fn) => savedElsewhereListeners.Add(fn);

    public static Task<byte[]> LoadBytes(PartLocation location) =>
        location.IsFile ? File.ReadAllBytesAsync(location.Path!) : LocalRead(location.Id);

    /// <summary>A part file read from local storage or from the file the user chose.</summary>
    public static async Task<LoadResult> LoadPart(PartLocation location) =>
        new(await LoadBytes(location));

    public static async Task DeletePart(PartLocation location)
    {
        if (location.IsFile)
        {
            try
            {
                File.Delete(location.Path!);
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
        else
        {
            await LocalDelete(location.Id);
        }
        ForgetRecent(location);
        PartsChanged();
        foreach (var fn in deletedListeners.ToList()) fn(location);
        try
        {
            SendSaveMessage?.Invoke(new SaveChannelMessage("deleted", Location: location));
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: deleted notification to other windows failed", err);
        }
    }

    /// <summary>Calls <paramref name="fn"/> when a part is deleted, in this tab or another tab of this browser.</summary>
    public static void OnPartDeleted(Action<PartLocation> fn) => deletedListeners.Add(fn);

    private static double Or0(double v) => double.IsNaN(v) ? 0 : v;

    /// <summary>Parts the user can open from local storage or from recently chosen files.</summary>
    public static async Task<List<FileEntry>> ListParts()
    {
        var outp = new List<FileEntry>();
        foreach (var p in await LocalParts()) outp.Add(new FileEntry { Name = p.Name, Location = PartLocation.Local(p.Id), Modified = p.Modified, Size = p.Size });
        foreach (var r in RecentParts())
        {
            if (!r.Location.IsFile) continue;
            if (outp.Any(e => SameLocation(e.Location, r.Location))) continue;
            try
            {
                var info = new FileInfo(r.Location.Path!);
                if (!info.Exists) continue;
                outp.Add(new FileEntry
                {
                    Name = r.Name,
                    Location = r.Location,
                    Modified = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                    Size = info.Length,
                });
            }
            catch (Exception err)
            {
                Diagnostics.Report($"3D storage: recent file {r.Location.Path} could not be read and is left out of the list", err);
            }
        }
        return outp.OrderByDescending(e => Or0(e.Modified)).ToList();
    }

    /// <summary>
    /// The parts kept in this browser: its list of them, and any part file in
    /// browser storage the list lacks (a list that could not be written, say), so
    /// a saved part never becomes impossible to find. Those join the list.
    /// </summary>
    private static async Task<List<FileIndexRow>> LocalParts()
    {
        var index = ReadIndex();
        var dir = await OpfsDir();
        if (dir == null) return index;
        var known = new HashSet<string>(index.Select(p => p.Id));
        var found = new List<FileIndexRow>();
        try
        {
            await foreach (var (file, handle) in dir.Entries())
            {
                var m = Regex.Match(file, "^(part-[A-Za-z0-9_-]+)[.](bk3d|parametric)$", RegexOptions.IgnoreCase);
                if (!m.Success || known.Contains(m.Groups[1].Value) || !handle.IsFile) continue;
                var f = await handle.GetFile();
                if (f.Size == 0) continue;
                var name = "Untitled";
                try
                {
                    if (JsonNode.Parse(await f.Text()) is JsonObject parsed && JsonUtil.Str(parsed["name"]) is string pn && pn.Length > 0) name = pn;
                }
                catch (Exception err)
                {
                    Diagnostics.Report($"3D storage: metadata of stored part '{file}' could not be parsed", err);
                }
                found.Add(new FileIndexRow { Id = m.Groups[1].Value, Name = name, Modified = f.LastModified, Size = f.Size });
            }
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: could not list stored part files", err);
            return index;
        }
        if (found.Count > 0) WriteIndex(index.Concat(found).ToList());
        return index.Concat(found).ToList();
    }

    /// <summary>The names of the parts listed in local storage.</summary>
    public static List<string> LocalPartNames() => ReadIndex().Select(p => p.Name).ToList();

    /// <summary>The listing entry of a part kept in local storage.</summary>
    public static FileIndexRow? ReadIndexEntry(string id) => ReadIndex().FirstOrDefault(p => p.Id == id);

    public static bool SameLocation(PartLocation? a, PartLocation? b)
    {
        if (a == null || b == null) return false;
        if (a.IsFile || b.IsFile)
            return a.IsFile && b.IsFile && string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        return a.Id == b.Id;
    }

    public static List<RecentPart> RecentParts()
    {
        try
        {
            var raw = Ls.GetItem(RECENT_KEY) ?? "";
            var v = JsonNode.Parse(string.IsNullOrEmpty(raw) ? "[]" : raw);
            var rows = new List<RecentPart>();
            if (v is JsonArray arr)
            {
                foreach (var p in arr)
                {
                    if (p is not JsonObject o || JsonUtil.Str(o["name"]) is not string name || o["location"] is not JsonObject locObj) continue;
                    var location = MessageLocationFromJson(locObj);
                    if (location != null) rows.Add(new RecentPart { Location = location, Name = name, Opened = FiniteNumber(o["opened"]) });
                }
            }
            return rows;
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: recent parts list could not be read or parsed", err);
            return new List<RecentPart>();
        }
    }

    private static PartLocation? MessageLocationFromJson(JsonObject loc)
    {
        var type = JsonUtil.Str(loc["type"]);
        if (type == "local" && JsonUtil.Str(loc["id"]) is string id && id.Length > 0) return PartLocation.Local(id);
        if (type == "file" && JsonUtil.Str(loc["path"]) is string path && path.Length > 0) return PartLocation.File(path);
        return null;
    }

    public static void RememberRecent(PartLocation location, string name)
    {
        var list = RecentParts().Where(r => !SameLocation(r.Location, location)).ToList();
        list.Insert(0, new RecentPart { Location = location, Name = name, Opened = NowMs() });
        StoreLocally(RECENT_KEY, RecentToJson(list.Take(12).ToList()));
    }

    public static void ForgetRecent(PartLocation location)
    {
        try
        {
            StoreLocally(RECENT_KEY, RecentToJson(RecentParts().Where(r => !SameLocation(r.Location, location)).ToList()));
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: could not update the recent parts list", err);
        }
    }

    public static string LocationLabel(PartLocation? loc)
    {
        if (loc == null) return "Not saved";
        if (loc.IsFile)
        {
            var dir = System.IO.Path.GetDirectoryName(loc.Path!);
            return string.IsNullOrEmpty(dir) ? loc.Path! : dir;
        }
        return "This computer";
    }

    /// <summary>File types for a file input: the extensions, plus the media types they are known by.</summary>
    public static string AcceptList(string[] exts)
    {
        var types = new List<string>();
        void Add(string t)
        {
            if (!types.Contains(t)) types.Add(t);
        }
        foreach (var e in exts) Add(e);
        foreach (var ext in exts)
        {
            if (ext == EXT || ext == ".json") Add("application/json");
            if (IsStepFile("x" + ext))
            {
                Add("model/step");
                Add("application/step");
            }
            if (IsIgesFile("x" + ext))
            {
                Add("model/iges");
                Add("application/iges");
            }
        }
        // iPhone and iPad pickers grey out files of types they do not know
        // (.bk3d, .sldprt, .x_t): there, any file can be picked and is checked after.
        var ua = UserAgent ?? "";
        if (ua.Length > 0 && (Regex.IsMatch(ua, "iPhone|iPad|iPod") || (ua.Contains("Macintosh", StringComparison.Ordinal) && MaxTouchPoints > 1))) Add("application/octet-stream");
        return string.Join(",", types);
    }

    // ---- Crash recovery: a snapshot of each open tab's unsaved work ----
    // Every tab writes its own file and holds a Web Lock named after it while it
    // is open, so another tab never offers (or deletes) work that is still open,
    // and two tabs never overwrite each other's copy. A copy whose tab is gone
    // (closed, crashed, reloaded) is offered when ThreeD starts.

    private const string RECOVERY_PREFIX = "recovery-";
    private const string LOCK_PREFIX = "parametric-recovery-";
    private static string RandomTabSuffix()
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        var sb = new StringBuilder(6);
        for (var i = 0; i < 6; i++) sb.Append(digits[RandomNumberGenerator.GetInt32(36)]);
        return sb.ToString();
    }

    private static string ToBase36(long value)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (value == 0) return "0";
        var sb = new StringBuilder();
        var v = value;
        while (v > 0)
        {
            sb.Insert(0, digits[(int)(v % 36)]);
            v /= 36;
        }
        return sb.ToString();
    }

    private static readonly Lazy<string> tabId = new(() =>
    {
        var ms = (long)NowMs();
        return $"{ToBase36(ms)}{RandomTabSuffix()}";
    });
    private static string TabId => tabId.Value;
    private static string OwnRecovery => $"{RECOVERY_PREFIX}{TabId}.json";

    // Writes and removals run one at a time, so a removal never races a write in progress.
    private static Task recoveryQueue = Task.CompletedTask;
    private static readonly object queueLock = new();

    private static Task<T> Queued<T>(Func<Task<T>> fn)
    {
        lock (queueLock)
        {
            var prev = recoveryQueue;
            async Task<T> Run()
            {
                try
                {
                    await prev.ConfigureAwait(false);
                }
                catch
                {
                    /* the previous step's failure does not stop the queue; that step's caller has already seen it */
                }
                return await fn().ConfigureAwait(false);
            }
            var run = Run();
            recoveryQueue = run.ContinueWith(_ => { }, TaskScheduler.Default);
            return run;
        }
    }

    /// <summary>True only once the recovery copy has been written and closed successfully.</summary>
    public static Task<bool> WriteRecovery(string text) => Queued(async () =>
    {
        var dir = await OpfsDir();
        if (dir == null) return false;
        try
        {
            await WriteFile(dir, OwnRecovery, text);
            return true;
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: recovery copy could not be written", err);
            return false;
        }
    });

    /// <summary>This tab's own recovery copy, if one has been written.</summary>
    public static Task<string?> ReadRecovery() => Queued<string?>(async () =>
    {
        var dir = await OpfsDir();
        try
        {
            if (dir == null) return null;
            var fh = await dir.GetFileHandle(OwnRecovery, false);
            return await (await fh.GetFile()).Text();
        }
        catch (Exception err) when (IsMissing(err))
        {
            return null;
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: recovery copy could not be read", err);
            return null;
        }
    });

    // A tab that is closing cannot wait for browser storage: what it has not
    // written yet goes into the synchronous key-value storage instead, if it fits.
    private const string UNLOAD_PREFIX = "parametric:recovery-unload:";
    // All such copies together, in characters: a fifth of the smallest origin
    // quota (5 MB), leaving the rest to the list of parts, recent parts and preferences.
    private const int UNLOAD_LIMIT = 1_000_000;
    private static string UnloadKey(string file) => $"{UNLOAD_PREFIX}{file[RECOVERY_PREFIX.Length..^5]}";

    /// <summary>Writes this tab's recovery copy at once, while the tab is being closed; false when it does not fit.</summary>
    public static bool WriteRecoveryOnUnload(string text)
    {
        if (text.Length > UNLOAD_LIMIT) return false;
        var own = UnloadKey(OwnRecovery);
        try
        {
            var ls = Ls;
            // Older copies left by other tabs give way, oldest first, to stay within the limit.
            var others = UnloadKeys().Where(k => k != own)
                .Select(k =>
                {
                    var v = ls.GetItem(k) ?? "";
                    return (K: k, Size: v.Length, At: SavedAtOf(v));
                })
                .OrderBy(o => o.At)
                .ToList();
            var total = text.Length + others.Sum(o => o.Size);
            foreach (var o in others)
            {
                if (total <= UNLOAD_LIMIT) break;
                ls.RemoveItem(o.K);
                total -= o.Size;
            }
            ls.SetItem(own, text);
            return true;
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: recovery copy could not be stored on unload", err);
            return false;
        }
    }

    public static Task ClearRecovery() => RemoveRecovery(OwnRecovery);

    public static Task RemoveRecovery(string file)
    {
        if (file.StartsWith(RECOVERY_PREFIX, StringComparison.Ordinal))
        {
            try
            {
                Ls.RemoveItem(UnloadKey(file));
            }
            catch (Exception err)
            {
                Diagnostics.Report($"3D storage: unload recovery copy for {file} could not be removed", err);
            }
        }
        return Queued<object?>(async () =>
        {
            try
            {
                var dir = await OpfsDir();
                if (dir != null) await dir.RemoveEntry(file);
            }
            catch (Exception err) when (IsMissing(err))
            {
            }
            catch (Exception err)
            {
                Diagnostics.Report($"3D storage: recovery copy {file} could not be removed", err);
            }
            return null;
        });
    }

    private static double SavedAtOf(string text)
    {
        try
        {
            var node = JsonNode.Parse(text);
            return node is JsonObject o && JsonUtil.Number(o["savedAt"]) is double t && double.IsFinite(t) ? t : 0;
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: malformed unload recovery timestamp", err);
            return 0;
        }
    }

    /// <summary>
    /// Takes a left-behind recovery copy for this tab while it is offered, so
    /// tabs opened at the same time (a browser restoring its tabs) do not offer
    /// it too. Resolves to the release, or null when another tab has it.
    /// </summary>
    public static async Task<Action?> ClaimRecovery(string file)
    {
        var l = Locks;
        var id = file == "recovery.json" ? "legacy" : file[RECOVERY_PREFIX.Length..^5];
        if (l == null) return () => { };
        IDisposable? held;
        try
        {
            held = await l.Request($"{LOCK_PREFIX}{id}", true);
        }
        catch (Exception err)
        {
            Diagnostics.Report($"3D storage: recovery lock request for {id} failed", err);
            return () => { };
        }
        if (held == null) return null;
        return () => held.Dispose();
    }

    /// <summary>Recovery copies left by tabs that are no longer open, newest first.</summary>
    public static async Task<List<OrphanRecovery>> OrphanRecoveries()
    {
        var dir = await OpfsDir();
        HashSet<string>? held = null;
        try
        {
            if (Locks != null) held = new HashSet<string>(await Locks.QueryHeld() ?? new List<string>());
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: held recovery locks could not be queried", err);
            held = null;
        }
        var outp = new List<(string File, string Text, double At)>();
        try
        {
            if (dir != null)
            {
                await foreach (var (name, handle) in dir.Entries())
                {
                    // recovery.json was the single copy written before there was one per tab.
                    var id = name == "recovery.json" ? "" : name.StartsWith(RECOVERY_PREFIX, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal) ? name[RECOVERY_PREFIX.Length..^5] : null;
                    if (id == null || name == OwnRecovery || !handle.IsFile) continue;
                    // Without Web Locks every other copy counts as left behind.
                    if (held != null && held.Contains($"{LOCK_PREFIX}{(id.Length > 0 ? id : "legacy")}")) continue;
                    var f = await handle.GetFile();
                    outp.Add((name, await f.Text(), f.LastModified));
                }
            }
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: leftover recovery copies could not be listed", err);
        }
        // Copies written while a tab closed: they replace an older copy of the same tab.
        try
        {
            var ls = Ls;
            for (var i = 0; i < ls.Length; i++)
            {
                var key = ls.Key(i);
                if (key == null || !key.StartsWith(UNLOAD_PREFIX, StringComparison.Ordinal)) continue;
                var id = key[UNLOAD_PREFIX.Length..];
                var file = $"{RECOVERY_PREFIX}{id}.json";
                if (id.Length == 0 || file == OwnRecovery || (held != null && held.Contains($"{LOCK_PREFIX}{id}"))) continue;
                var text = ls.GetItem(key) ?? "";
                var at = SavedAtOf(text);
                var other = outp.FindIndex(o => o.File == file);
                if (other < 0) outp.Add((file, text, at));
                else if (at > SavedAtOf(outp[other].Text)) outp[other] = (file, text, at);
            }
        }
        catch (Exception err)
        {
            Diagnostics.Report("3D storage: unload recovery copies could not be read", err);
        }
        return outp.OrderByDescending(o => o.At).Select(o => new OrphanRecovery(o.File, o.Text)).ToList();
    }
}
