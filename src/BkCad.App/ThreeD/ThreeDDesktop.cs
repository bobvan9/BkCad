// Desktop seams for the 3D platform services: a JSON-backed
// localStorage and a folder-backed stand-in for the browser's private file
// storage (OPFS), both under the app data directory.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Platform;

namespace BkCad.App.ThreeD;

internal static class ThreeDDesktop
{
    private static readonly object SettingsGate = new();
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static bool installed;
    private static DesktopLocalStorage? installedStorage;

    /// <summary>Where this app keeps the 3D parts and small stored values.</summary>
    public static string StoreDir { get; private set; } = "";

    public static string PartsDir => Path.Combine(StoreDir, "parts");

    public static string LocalStorageFilePath => Path.Combine(AppStore.Dir, "3d", "localstorage.json");

    private static string LegacyLocalStorageFilePath => Path.Combine(AppStore.Dir, "threed", "localstorage.json");

    /// <summary>Reads the saved 3D settings by path (defaults when missing or damaged).</summary>
    public static Settings LoadThreeDSettings()
    {
        lock (SettingsGate)
        {
            foreach (var path in new[] { LocalStorageFilePath, LegacyLocalStorageFilePath })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is not JsonObject obj) continue;
                    var text = obj["3d:settings"] is JsonValue v && v.TryGetValue<string>(out var current) ? current
                        : obj["threed:settings"] is JsonValue legacy && legacy.TryGetValue<string>(out var old) ? old : null;
                    if (!string.IsNullOrEmpty(text))
                        return AppSettings.NormalizeSettings(JsonNode.Parse(text), AppSettings.Default);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    AppLog.Warn($"3D: settings could not be read from {path}; defaults used.", ex);
                }
            }
            return AppSettings.Default;
        }
    }

    /// <summary>Saves the 3D settings into localstorage.json, keeping the other stored keys; false (logged) on failure.</summary>
    public static bool SaveThreeDSettings(Settings settings)
    {
        var json = JsonSerializer.Serialize(settings, CamelJson);
        lock (SettingsGate)
        {
            var path = LocalStorageFilePath;
            var source = File.Exists(path) ? path
                : File.Exists(LegacyLocalStorageFilePath) ? LegacyLocalStorageFilePath
                : null;
            var obj = new JsonObject();
            if (source != null)
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(source, Encoding.UTF8)) is not JsonObject existing)
                    {
                        AppLog.Error($"3D: local storage {source} is not a JSON object; settings were not saved.");
                        return false;
                    }
                    obj = (JsonObject)existing.DeepClone();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    AppLog.Error($"3D: local storage {source} could not be read; settings were not saved.", ex);
                    return false;
                }
            }
            obj["3d:settings"] = json;
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(temp, obj.ToJsonString(), Encoding.UTF8);
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error($"3D: settings could not be saved to {path}.", ex);
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"3D: temporary file {temp} could not be removed.", cleanup);
                }
                return false;
            }
            if (installedStorage is { } storage && string.Equals(storage.FilePath, path, StringComparison.OrdinalIgnoreCase))
                storage.SetItemInMemory("3d:settings", json);
            return true;
        }
    }

    public static void Install()
    {
        if (installed) return;
        installed = true;
        StoreDir = Path.Combine(AppStore.Dir, "3d");
        var legacyDir = Path.Combine(AppStore.Dir, "threed");
        if (!Directory.Exists(StoreDir) && Directory.Exists(legacyDir))
        {
            try
            {
                Directory.Move(legacyDir, StoreDir);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"3D: legacy folder {legacyDir} could not be moved to {StoreDir}.", ex);
            }
        }
        Directory.CreateDirectory(StoreDir);
        Directory.CreateDirectory(PartsDir);
        MigrateLegacyPartFiles(PartsDir);
        installedStorage = new DesktopLocalStorage(Path.Combine(StoreDir, "localstorage.json"));
        Files.LocalStorage = installedStorage;
        Files.GetOpfsDir = () =>
        {
            try
            {
                Directory.CreateDirectory(PartsDir);
                return Task.FromResult<IOpfsDirectory?>(new DesktopOpfsDir(PartsDir));
            }
            catch (Exception ex)
            {
                AppLog.Error("3D: the parts folder could not be created.", ex);
                return Task.FromResult<IOpfsDirectory?>(null);
            }
        };
        Files.UserAgent = "BkCad";
    }

    private static void MigrateLegacyPartFiles(string partsDir)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(partsDir, "*" + Files.LEGACY_EXT))
            {
                var target = Path.ChangeExtension(path, Files.EXT);
                if (!File.Exists(target)) File.Move(path, target);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("3D: some legacy part files could not be renamed.", ex);
        }
    }
}

/// <summary>A missing file in the desktop stand-in for OPFS, worded as the browser's NotFoundError.</summary>
internal sealed class OpfsNotFoundException : FileNotFoundException
{
    public OpfsNotFoundException(string name) : base("not_found", name) { }
}

internal sealed class DesktopLocalStorage : ILocalStorage
{
    private readonly string path;
    private readonly List<string> order = new();
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public DesktopLocalStorage(string path)
    {
        this.path = path;
        Load();
    }

    internal string FilePath => path;

    /// <summary>Updates the in-memory value after the backing file was already written.</summary>
    internal void SetItemInMemory(string key, string value)
    {
        lock (gate)
        {
            if (!values.ContainsKey(key)) order.Add(key);
            values[key] = value;
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(path)) return;
            if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is not JsonObject obj) return;
            foreach (var kv in obj)
            {
                if (kv.Value is JsonValue v && v.TryGetValue<string>(out var text))
                {
                    order.Add(kv.Key);
                    values[kv.Key] = text;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"3D: local storage {path} could not be read; starting empty.", ex);
        }
    }

    private void Save()
    {
        try
        {
            var obj = new JsonObject();
            foreach (var k in order)
                if (values.TryGetValue(k, out var v)) obj[k] = v;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, obj.ToJsonString(), Encoding.UTF8);
            File.Move(tmp, path, true);
        }
        catch (Exception ex)
        {
            AppLog.Error($"3D: local storage {path} could not be saved.", ex);
        }
    }

    public int Length { get { lock (gate) return order.Count; } }

    public string? Key(int index)
    {
        lock (gate) return index >= 0 && index < order.Count ? order[index] : null;
    }

    public string? GetItem(string key)
    {
        lock (gate) return values.TryGetValue(key, out var v) ? v : null;
    }

    public void SetItem(string key, string value)
    {
        lock (gate)
        {
            if (!values.ContainsKey(key)) order.Add(key);
            values[key] = value;
            Save();
        }
    }

    public void RemoveItem(string key)
    {
        lock (gate)
        {
            if (!values.Remove(key)) return;
            order.Remove(key);
            Save();
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            order.Clear();
            values.Clear();
            Save();
        }
    }
}

internal sealed class DesktopOpfsDir : IOpfsDirectory
{
    private readonly string root;

    public DesktopOpfsDir(string root)
    {
        this.root = root;
    }

    private string PathFor(string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new ArgumentException("The name is not allowed.", nameof(name));
        return Path.Combine(root, name);
    }

    public Task<IOpfsFileHandle> GetFileHandle(string name, bool create = false)
    {
        try
        {
            var p = PathFor(name);
            if (!create && !File.Exists(p)) return Task.FromException<IOpfsFileHandle>(new OpfsNotFoundException(name));
            return Task.FromResult<IOpfsFileHandle>(new DesktopOpfsFileHandle(p));
        }
        catch (Exception e)
        {
            return Task.FromException<IOpfsFileHandle>(e);
        }
    }

    public Task RemoveEntry(string name)
    {
        try
        {
            var p = PathFor(name);
            if (!File.Exists(p)) return Task.FromException(new OpfsNotFoundException(name));
            File.Delete(p);
            return Task.CompletedTask;
        }
        catch (Exception e)
        {
            return Task.FromException(e);
        }
    }

    public IAsyncEnumerable<(string Name, IOpfsEntryHandle Handle)> Entries() => List();

    private async IAsyncEnumerable<(string Name, IOpfsEntryHandle Handle)> List()
    {
        await Task.CompletedTask;
        if (!Directory.Exists(root)) yield break;
        foreach (var f in Directory.EnumerateFiles(root).OrderBy(x => x, StringComparer.Ordinal))
            yield return (Path.GetFileName(f), new DesktopOpfsEntry(new DesktopOpfsFile(f)));
    }
}

internal sealed class DesktopOpfsFile : IOpfsFile
{
    private readonly string path;

    public DesktopOpfsFile(string path)
    {
        this.path = path;
    }

    public long Size => new FileInfo(path).Length;

    public double LastModified => new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();

    public Task<string> Text() => File.ReadAllTextAsync(path, Encoding.UTF8);
    public Task<byte[]> Bytes() => File.ReadAllBytesAsync(path);
}

internal sealed class DesktopOpfsFileHandle : IOpfsFileHandle
{
    private readonly string path;

    public DesktopOpfsFileHandle(string path)
    {
        this.path = path;
    }

    public Task<IOpfsFile> GetFile()
    {
        if (!File.Exists(path)) return Task.FromException<IOpfsFile>(new OpfsNotFoundException(Path.GetFileName(path)));
        return Task.FromResult<IOpfsFile>(new DesktopOpfsFile(path));
    }

    public async Task WriteText(string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        await File.WriteAllTextAsync(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    public async Task WriteBytes(byte[] data)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        await File.WriteAllBytesAsync(tmp, data);
        File.Move(tmp, path, true);
    }
}

internal sealed class DesktopOpfsEntry : IOpfsEntryHandle
{
    private readonly IOpfsFile file;

    public DesktopOpfsEntry(IOpfsFile file)
    {
        this.file = file;
    }

    public bool IsFile => true;

    public Task<IOpfsFile> GetFile() => Task.FromResult(file);
}
