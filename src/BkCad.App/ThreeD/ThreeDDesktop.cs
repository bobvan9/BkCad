// Desktop seams for the 3D platform services: a JSON-backed
// localStorage and a folder-backed stand-in for the browser's private file
// storage (OPFS), both under the app data directory.

using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.ThreeD.Platform;

namespace BkCad.App.ThreeD;

internal static class ThreeDDesktop
{
    private static bool installed;

    /// <summary>Where this app keeps the 3D parts and small stored values.</summary>
    public static string StoreDir { get; private set; } = "";

    public static string PartsDir => Path.Combine(StoreDir, "parts");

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
        Files.LocalStorage = new DesktopLocalStorage(Path.Combine(StoreDir, "localstorage.json"));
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
