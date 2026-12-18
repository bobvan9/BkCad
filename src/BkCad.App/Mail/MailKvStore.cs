// Per-account key-value store: the web app's `puter.kv` (read/star flags,
// snooze records). One JSON file per account under the mail data folder.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace BkCad.App.Mail;

internal sealed class MailKvStore
{
    private readonly object _lock = new();
    private readonly Dictionary<string, JsonElement> _items;
    private readonly string _path;

    public MailKvStore(string path)
    {
        _path = path;
        _items = Load(path);
    }

    private static Dictionary<string, JsonElement> Load(string path)
    {
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(path));
            if (loaded != null) return new Dictionary<string, JsonElement>(loaded, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing or damaged: start empty.
            AppLog.Warn($"Mail: key-value store could not be read: {path}; starting empty.", ex);
        }
        return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_items));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A failed save must not take the UI down; the next write retries.
            AppLog.Warn($"Mail: key-value store could not be saved: {_path}", ex);
        }
    }

    public JsonElement? Get(string key)
    {
        lock (_lock) return _items.TryGetValue(key, out var v) ? v.Clone() : null;
    }

    public void Set(string key, JsonElement value)
    {
        lock (_lock)
        {
            _items[key] = value.ValueKind == JsonValueKind.Undefined ? default : value.Clone();
            SaveLocked();
        }
    }

    public void Del(string key)
    {
        lock (_lock)
        {
            if (_items.Remove(key)) SaveLocked();
        }
    }

    public object List(string? pattern, bool returnValues, int? limit, string? cursor)
    {
        var take = Math.Clamp(limit ?? 1000, 1, 10000);
        var skip = 0;
        if (!string.IsNullOrEmpty(cursor)) int.TryParse(cursor, out skip);
        if (skip < 0) skip = 0;
        Regex? glob = null;
        if (!string.IsNullOrEmpty(pattern) && pattern.IndexOfAny(new[] { '*', '?' }) >= 0)
        {
            var rx = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            glob = new Regex(rx, RegexOptions.CultureInvariant);
        }
        lock (_lock)
        {
            IEnumerable<KeyValuePair<string, JsonElement>> matches = _items;
            if (!string.IsNullOrEmpty(pattern))
            {
                matches = glob != null
                    ? matches.Where(kv => glob.IsMatch(kv.Key))
                    : matches.Where(kv => kv.Key.StartsWith(pattern, StringComparison.Ordinal));
            }
            var keys = matches.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var items = new List<Dictionary<string, object?>>();
            for (var i = skip; i < keys.Count && items.Count < take; i++)
            {
                var item = new Dictionary<string, object?> { ["key"] = keys[i] };
                if (returnValues) item["value"] = _items[keys[i]].Clone();
                items.Add(item);
            }
            string? next = skip + items.Count < keys.Count ? (skip + items.Count).ToString() : null;
            return new Dictionary<string, object?> { ["items"] = items, ["cursor"] = next };
        }
    }
}
