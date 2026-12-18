// The mailbox index: which messages (file names, UIDs, sizes, dates) each
// folder holds, persisted per account as index.json. IMAP is the source of
// truth; the index is what makes listing, opening and flag lookups instant
// and lets the app's virtual file system stay stable while the server is not
// being asked anything.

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
    public List<MailEntry> Entries { get; set; } = new();
}

internal sealed class MailIndexData
{
    public Dictionary<string, MailBoxIndex> Boxes { get; set; } = new(StringComparer.Ordinal);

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
    private readonly MailIndexData _data;

    public MailIndexStore(string path)
    {
        _path = path;
        _data = Load(path);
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

    private static MailIndexData Load(string path)
    {
        try
        {
            var loaded = JsonSerializer.Deserialize<MailIndexData>(File.ReadAllText(path));
            if (loaded != null)
            {
                loaded.Boxes = new Dictionary<string, MailBoxIndex>(loaded.Boxes ?? new(), StringComparer.Ordinal);
                foreach (var b in loaded.Boxes.Values) b.Entries ??= new();
                return loaded;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing or damaged: rebuild from the server.
            AppLog.Warn($"Mail: index could not be read: {path}; rebuilding from the server.", ex);
        }
        return new MailIndexData();
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next change saves again.
            AppLog.Warn($"Mail: index could not be saved: {_path}", ex);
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
