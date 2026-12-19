// The mailbox index: which messages (file names, UIDs, sizes, dates) each
// folder holds, plus each folder's sync watermark and the custom folders the
// server reported last time, persisted per account as index.json. IMAP is the
// source of truth for new mail; listing, opening and flag lookups read only
// this index and the cached message files beside it.

using System.Text.Json;

namespace BkCad.App.Mail;

internal sealed class MailEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Day { get; set; } = "";
    public long Ts { get; set; }
    public string Key { get; set; } = "";
    public uint Uid { get; set; }
    public long Size { get; set; }
    public long Modified { get; set; }
}

internal sealed class MailBoxIndex
{
    public string? Folder { get; set; }
    public uint UidValidity { get; set; }
    public bool Initialized { get; set; }
    public uint HighWaterUid { get; set; }
    public List<MailEntry> Entries { get; set; } = new();
}

internal sealed class MailFolderRecord
{
    public string Box { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public int Depth { get; set; }
}

internal sealed class MailIndexData
{
    public Dictionary<string, MailBoxIndex> Boxes { get; set; } = new(StringComparer.Ordinal);
    public List<MailFolderRecord> CustomFolders { get; set; } = new();

    public MailBoxIndex Box(string box)
    {
        if (!Boxes.TryGetValue(box, out var b))
        {
            b = new MailBoxIndex();
            Boxes[box] = b;
        }
        return b;
    }
}

internal sealed class MailIndexStore
{
    private readonly object _lock = new();
    private readonly string _path;
    private MailIndexData _data;

    public MailIndexStore(string path)
    {
        _path = path;
        _data = LoadOrEmpty(path);
        if (RepairSubjects(_data)) SaveLocked();
    }

    /// <summary>
    /// Entries synced before raw GBK header bytes were repaired carry a
    /// Latin-1 subject in their file name ("²úÆ·¼ìÑéÍ³¼Æ±í"). The name is
    /// what lists, threads and search read, so fix it once and persist it.
    /// </summary>
    private static bool RepairSubjects(MailIndexData data)
    {
        var changed = false;
        foreach (var b in data.Boxes.Values)
        {
            foreach (var e in b.Entries)
            {
                var subject = MailUuid.SubjectFromName(e.Name);
                if (subject == null) continue;
                var repaired = MailText.RepairLatin1Gbk(subject);
                if (repaired == subject) continue;
                var sep = e.Name.IndexOf("--", StringComparison.Ordinal);
                e.Name = e.Name[..(sep + 2)] + MailUuid.Base64Url(repaired);
                changed = true;
            }
        }
        return changed;
    }

    private static void Normalize(MailIndexData data)
    {
        data.Boxes = new Dictionary<string, MailBoxIndex>(data.Boxes ?? new(), StringComparer.Ordinal);
        foreach (var key in data.Boxes.Keys.ToList())
        {
            var b = data.Boxes[key];
            if (b == null)
            {
                data.Boxes.Remove(key);
                continue;
            }
            b.Entries ??= new();
            b.Entries.RemoveAll(e => e == null);
        }
        data.CustomFolders ??= new();
        data.CustomFolders.RemoveAll(f => f == null);
    }

    /// <summary>
    /// Reads an index file without modifying anything. A missing file is an
    /// empty index; an unreadable or damaged one returns false so callers can
    /// leave that account untouched instead of overwriting it.
    /// </summary>
    public static bool TryLoadFile(string path, out MailIndexData data)
    {
        data = new MailIndexData();
        if (!File.Exists(path)) return true;
        try
        {
            var loaded = JsonSerializer.Deserialize<MailIndexData>(File.ReadAllText(path));
            if (loaded == null)
            {
                AppLog.Warn($"Mail: index is empty or invalid: {path}");
                return false;
            }
            Normalize(loaded);
            data = loaded;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn($"Mail: index could not be read: {path}", ex);
            return false;
        }
    }

    private static MailIndexData LoadOrEmpty(string path) =>
        TryLoadFile(path, out var data) ? data : new MailIndexData();

    public static bool TrySaveFile(string path, MailIndexData data)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(data));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Mail: index could not be saved: {path}", ex);
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Mail: temporary index file could not be removed: {temp}", cleanup);
            }
            return false;
        }
    }

    private void SaveLocked() => TrySaveFile(_path, _data);

    public bool Reload()
    {
        lock (_lock)
        {
            if (!TryLoadFile(_path, out var loaded)) return false;
            _data = loaded;
            if (RepairSubjects(_data)) SaveLocked();
            return true;
        }
    }

    public T Read<T>(Func<MailIndexData, T> read)
    {
        lock (_lock) return read(_data);
    }

    public void Update(Action<MailIndexData> change)
    {
        lock (_lock)
        {
            change(_data);
            SaveLocked();
        }
    }
}
