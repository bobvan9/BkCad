// One signed-in mailbox session: the web app's virtual file system (folders
// and raw messages under /<email>/.mail) and its key-value store, backed by
// an IMailBackend (IMAP in the app, an in-memory fake in tests). The index
// keeps listings instant; the server is asked for changes on a short throttle.

using System.Globalization;
using System.Text.Json;
using BkCad.Editor;
using MimeKit;

namespace BkCad.App.Mail;

internal sealed class MailSession : IAsyncDisposable
{
    private const long SyncThrottleMs = 2000;
    private const int MaxReadSlice = 512 * 1024;
    /// <summary>Messages fetched per call: the first batch is listed, the rest follow paced.</summary>
    internal const int SyncBatchSize = 10;
    private static readonly TimeSpan SyncBatchPause = TimeSpan.FromSeconds(1);

    private static readonly Dictionary<string, string> BoxDirs = new(StringComparer.Ordinal)
    {
        ["objects"] = "inbox",
        ["sent"] = "sent",
        ["archive"] = "archive",
        ["snoozed"] = "snoozed",
        ["trash"] = "trash",
    };

    private enum Node { None, MailRoot, Box, Day, Message }

    private readonly record struct MailPath(Node Kind, string Box, string Day, string Name);

    private readonly MailAccount _account;
    private readonly IMailBackend _backend;
    private readonly MailIndexStore _index;
    private readonly MailKvStore _kv;
    private readonly string _cacheDir;
    private readonly Func<byte[], CancellationToken, Task> _send;
    private readonly int _batchSize;
    private readonly TimeSpan _batchPause;
    private readonly Action<string, int, bool>? _boxSynced;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly object _syncLock = new();
    private readonly Dictionary<string, long> _lastSync = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _pacing = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pacingWanted = new(StringComparer.Ordinal);
    private readonly string _mailRoot;
    private volatile bool _disposed;

    public MailSession(MailAccount account, string dataDir, IMailBackend? backend = null,
        Func<byte[], CancellationToken, Task>? send = null, int recentLimit = MailStorageSettings.DefaultRecentCount,
        int batchSize = SyncBatchSize, TimeSpan? batchPause = null, Action<string, int, bool>? boxSynced = null)
    {
        _account = account;
        Directory.CreateDirectory(dataDir);
        _index = new MailIndexStore(Path.Combine(dataDir, "index.json"));
        _kv = new MailKvStore(Path.Combine(dataDir, "kv.json"));
        _cacheDir = Path.Combine(dataDir, "cache");
        _backend = backend ?? new ImapMailBackend(account, recentLimit);
        _send = send ?? ((raw, ct) => MailSmtp.SendAsync(account, raw, ct));
        _batchSize = Math.Max(0, batchSize);
        _batchPause = batchPause ?? SyncBatchPause;
        _boxSynced = boxSynced;
        _mailRoot = "/" + account.Email + "/.mail";
    }

    public MailAccount Account => _account;

    // ---- key-value store -------------------------------------------------

    public JsonElement? KvGet(string key) => _kv.Get(key);

    public void KvSet(string key, JsonElement value) => _kv.Set(key, value);

    public void KvDel(string key) => _kv.Del(key);

    public object KvList(string? pattern, bool returnValues, int? limit, string? cursor) =>
        _kv.List(pattern, returnValues, limit, cursor);

    // ---- file system -----------------------------------------------------

    public async Task<Dictionary<string, object?>> ReadDirAsync(string path, string? cursor, int? limit,
        bool recursive, int? depth, CancellationToken ct)
    {
        var mp = Parse(path);
        if (mp.Kind == Node.Box && string.IsNullOrEmpty(cursor))
            await SyncBoxAsync(mp.Box, ct, force: false).ConfigureAwait(false);
        if (mp.Kind is not (Node.Box or Node.Day)) throw NotFound();

        var take = Math.Clamp(limit ?? 1000, 1, 5000);
        var skip = ParseCursor(cursor);
        var all = new List<Dictionary<string, object?>>();

        if (mp.Kind == Node.Box)
        {
            var entries = Snapshot(mp.Box);
            var groups = entries.GroupBy(e => e.Day, StringComparer.Ordinal)
                .OrderByDescending(g => g.Key, StringComparer.Ordinal)
                .ToList();
            if (recursive && (depth == null || depth.Value > 1))
            {
                var items = new List<(string Name, Dictionary<string, object?> Json)>();
                foreach (var g in groups)
                    items.Add((g.Key, DirJson(g.Key, DayPath(mp.Box, g.Key), g.Max(e => e.Modified))));
                foreach (var g in groups)
                    foreach (var e in g.OrderByDescending(e => e.Name, StringComparer.Ordinal))
                        items.Add((e.Name, FileJson(mp.Box, e)));
                all = items.OrderByDescending(x => x.Name, StringComparer.Ordinal).Select(x => x.Json).ToList();
            }
            else
            {
                all = groups.Select(g => DirJson(g.Key, DayPath(mp.Box, g.Key), g.Max(e => e.Modified))).ToList();
            }
        }
        else
        {
            all = Snapshot(mp.Box)
                .Where(e => e.Day == mp.Day)
                .OrderByDescending(e => e.Name, StringComparer.Ordinal)
                .Select(e => FileJson(mp.Box, e))
                .ToList();
        }
        return Page(all, skip, take);
    }

    public async Task<Dictionary<string, object?>> StatAsync(string path, CancellationToken ct)
    {
        var mp = Parse(path);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (mp.Kind)
        {
            case Node.MailRoot:
                await SyncBoxAsync("inbox", ct, force: false).ConfigureAwait(false);
                return DirJson(".mail", _mailRoot, now);
            case Node.Box:
                await SyncBoxAsync(mp.Box, ct, force: false).ConfigureAwait(false);
                return DirJson(BoxDir(mp.Box), BoxPath(mp.Box), now);
            case Node.Day:
                if (FindDay(mp.Box, mp.Day)) return DirJson(mp.Day, DayPath(mp.Box, mp.Day), now);
                await SyncBoxAsync(mp.Box, ct, force: true).ConfigureAwait(false);
                if (FindDay(mp.Box, mp.Day)) return DirJson(mp.Day, DayPath(mp.Box, mp.Day), now);
                throw NotFound();
            case Node.Message:
                return FileJson(mp.Box, await FindEntryAsync(mp, ct).ConfigureAwait(false));
            default:
                throw NotFound();
        }
    }

    public async Task<Dictionary<string, object?>> MkdirAsync(string path, CancellationToken ct)
    {
        var mp = Parse(path);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (mp.Kind)
        {
            case Node.MailRoot:
                return DirJson(".mail", _mailRoot, now);
            case Node.Box:
                await _backend.EnsureFolderAsync(mp.Box, ct).ConfigureAwait(false);
                return DirJson(BoxDir(mp.Box), BoxPath(mp.Box), now);
            case Node.Day:
                await _backend.EnsureFolderAsync(mp.Box, ct).ConfigureAwait(false);
                return DirJson(mp.Day, DayPath(mp.Box, mp.Day), now);
            default:
                throw NotFound();
        }
    }

    /// <summary>Writes the sender's copy of a message into a folder (normally sent) and caches its bytes.</summary>
    public async Task<Dictionary<string, object?>> WriteFileAsync(string path, byte[] bytes, bool overwrite, CancellationToken ct)
    {
        var mp = Parse(path);
        if (mp.Kind != Node.Message) throw NotFound();
        var id = MailUuid.UuidFromName(mp.Name);
        var uuidMs = MailUuid.MsFromUuid(id);
        var ms = uuidMs > 0 ? MailUuid.ClampMs(uuidMs) : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var key = "";
        try
        {
            var mime = MimeMessage.Load(new MemoryStream(bytes));
            key = MailUuid.MessageKey(mime.MessageId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The message is stored under its name regardless of its headers.
            AppLog.Warn("Mail: message headers could not be parsed for the message key.", ex);
        }

        Directory.CreateDirectory(_cacheDir);
        var cachePath = CachePath(id);
        var temp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
        File.Move(temp, cachePath, overwrite: true);

        var date = DateTimeOffset.FromUnixTimeMilliseconds(ms);
        var uid = await _backend.AppendAsync(mp.Box, bytes, date, key, ct).ConfigureAwait(false);
        var entry = new MailEntry
        {
            Id = id,
            Name = mp.Name,
            Day = mp.Day,
            Ts = ms,
            Key = key,
            Uid = uid,
            Size = bytes.Length,
            Modified = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };
        _index.Update(d =>
        {
            var b = d.Box(mp.Box);
            b.Entries.RemoveAll(e => e.Name == entry.Name);
            b.Entries.Add(entry);
        });
        return FileJson(mp.Box, entry);
    }

    public async Task<Dictionary<string, object?>> MoveAsync(string from, string to, string? newName, CancellationToken ct)
    {
        var src = Parse(from);
        var dst = Parse(to);
        if (src.Kind != Node.Message || dst.Kind is not (Node.Box or Node.Day)) throw NotFound();
        var entry = await FindEntryAsync(src, ct).ConfigureAwait(false);
        var targetBox = dst.Box;
        var targetDay = dst.Kind == Node.Day ? dst.Day : entry.Day;
        var targetName = string.IsNullOrEmpty(newName) ? entry.Name : newName!;
        if (targetBox == src.Box && targetDay == entry.Day && targetName == entry.Name)
            return FileJson(targetBox, entry);

        uint newUid;
        if (entry.Uid == 0)
        {
            if (targetBox == src.Box)
            {
                newUid = 0;
            }
            else
            {
                var raw = await ReadCacheAllAsync(entry.Id, ct).ConfigureAwait(false);
                newUid = await _backend.AppendAsync(targetBox, raw,
                    DateTimeOffset.FromUnixTimeMilliseconds(entry.Ts), entry.Key, ct).ConfigureAwait(false);
            }
        }
        else if (targetBox == src.Box)
        {
            newUid = entry.Uid;
        }
        else
        {
            newUid = await _backend.MoveAsync(src.Box, entry.Uid, targetBox, ct).ConfigureAwait(false);
        }

        var moved = Clone(entry);
        moved.Day = targetDay;
        moved.Name = targetName;
        moved.Uid = newUid;
        _index.Update(d =>
        {
            d.Box(src.Box).Entries.RemoveAll(e => e.Name == entry.Name);
            var dest = d.Box(targetBox);
            dest.Entries.RemoveAll(e => e.Name == moved.Name);
            dest.Entries.Add(moved);
        });
        return FileJson(targetBox, moved);
    }

    public async Task<bool> DeleteAsync(string path, CancellationToken ct)
    {
        var mp = Parse(path);
        if (mp.Kind != Node.Message) throw NotFound();
        var entry = await FindEntryAsync(mp, ct).ConfigureAwait(false);
        if (entry.Uid != 0)
            throw new MailBackendException(
                Loc.T("BkCad never deletes messages from the mail server. Move the message to Trash instead."),
                "server_delete_forbidden");
        _index.Update(d =>
        {
            if (d.Boxes.TryGetValue(mp.Box, out var b)) b.Entries.RemoveAll(e => e.Name == entry.Name);
        });
        try
        {
            var cache = CachePath(entry.Id);
            if (File.Exists(cache)) File.Delete(cache);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Mail: cached message could not be deleted: {entry.Name}", ex);
        }
        return true;
    }

    /// <summary>Custom folders on the server that are not one of the built-in boxes.</summary>
    public Task<IReadOnlyList<MailFolderInfo>> ListFoldersAsync(CancellationToken ct) => _backend.ListFoldersAsync(ct);

    public async Task<Dictionary<string, object?>> ReadAsync(string path, long offset, int count, CancellationToken ct)
    {
        var mp = Parse(path);
        if (mp.Kind != Node.Message) throw NotFound();
        var entry = await FindEntryAsync(mp, ct).ConfigureAwait(false);
        if (offset < 0) offset = 0;
        var total = entry.Size;
        var want = count <= 0 || offset >= total
            ? 0
            : (int)Math.Min(Math.Min(count, MaxReadSlice), total - offset);
        byte[] data;
        if (want <= 0)
        {
            data = Array.Empty<byte>();
        }
        else
        {
            var cache = CachePath(entry.Id);
            if (File.Exists(cache))
            {
                data = await ReadCacheSliceAsync(cache, offset, want, ct).ConfigureAwait(false);
            }
            else if (entry.Uid != 0)
            {
                data = await _backend.ReadAsync(mp.Box, entry.Uid, offset, want, ct).ConfigureAwait(false);
                if (data.Length > want) data = data[..want];
            }
            else
            {
                throw NotFound();
            }
        }
        return new Dictionary<string, object?> { ["data"] = Convert.ToBase64String(data), ["size"] = total };
    }

    public async Task SendAsync(byte[] raw, CancellationToken ct)
    {
        try
        {
            await _send(raw, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (MailBackendException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new MailBackendException(MailErrors.Describe(ex), null, ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] pacing;
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;
            pacing = _pacing.Values.ToArray();
        }
        _lifetime.Cancel();
        if (pacing.Length > 0)
        {
            try { await Task.WhenAll(pacing).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception ex)
            {
                AppLog.Warn("Mail: paced sync batches did not stop within 2 s during dispose.", ex);
            }
        }
        if (pacing.All(t => t.IsCompleted)) _lifetime.Dispose();
        await _backend.DisposeAsync().ConfigureAwait(false);
    }

    // ---- sync ------------------------------------------------------------

    private async Task SyncBoxAsync(string box, CancellationToken ct, bool force)
    {
        var now = Environment.TickCount64;
        lock (_syncLock)
        {
            // A paced pass owns the folder's remaining batches; a listing
            // meanwhile answers from the index as it stands.
            if (!force && _pacing.ContainsKey(box)) return;
            if (!force && _lastSync.TryGetValue(box, out var at) && now - at < SyncThrottleMs) return;
        }
        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = Environment.TickCount64;
            lock (_syncLock)
            {
                if (!force && _pacing.ContainsKey(box)) return;
                if (!force && _lastSync.TryGetValue(box, out var at) && now - at < SyncThrottleMs) return;
            }
            await SyncStepLockedAsync(box, ct).ConfigureAwait(false);
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>One sync call against the backend; the caller holds <see cref="_syncGate"/>.</summary>
    private async Task<MailBoxDelta?> SyncStepLockedAsync(string box, CancellationToken ct)
    {
        var snapshot = _index.Read(d =>
        {
            var b = d.Box(box);
            return (b.Folder, b.UidValidity, Uids: b.Entries.Where(e => e.Uid != 0).Select(e => e.Uid).ToList());
        });
        var delta = await _backend.SyncBoxAsync(box, snapshot.Folder, snapshot.UidValidity, snapshot.Uids, _batchSize, ct)
            .ConfigureAwait(false);
        if (_disposed) return null;
        ApplyDelta(box, delta);
        lock (_syncLock)
        {
            _lastSync[box] = Environment.TickCount64;
            if (delta.Remaining > 0) EnsurePacingLocked(box);
        }
        return delta;
    }

    private void EnsurePacingLocked(string box)
    {
        if (_disposed) return;
        if (_pacing.ContainsKey(box))
        {
            // A pass is already finishing or running; it looks again before it ends.
            _pacingWanted.Add(box);
            return;
        }
        _pacing[box] = Task.Run(() => PaceBoxAsync(box));
    }

    /// <summary>
    /// Reads what is left of a folder batch by batch with a pause in between,
    /// so a large recent-message limit never holds up the first listing.
    /// </summary>
    private async Task PaceBoxAsync(string box)
    {
        var ct = _lifetime.Token;
        try
        {
            while (true)
            {
                lock (_syncLock) _pacingWanted.Remove(box);
                await Task.Delay(_batchPause, ct).ConfigureAwait(false);
                MailBoxDelta? delta;
                await _syncGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (_disposed) return;
                    delta = await SyncStepLockedAsync(box, ct).ConfigureAwait(false);
                }
                finally
                {
                    _syncGate.Release();
                }
                if (delta == null) return;
                try { _boxSynced?.Invoke(box, delta.Added.Count, delta.Remaining > 0); }
                catch (Exception ex)
                {
                    AppLog.Error("Mail: a box-synced handler failed.", ex);
                }
                if (delta.Remaining <= 0) return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // A failed batch ends this pass; the next listing retries the rest.
            AppLog.Warn($"Mail: sync pass for folder '{box}' failed.", ex);
        }
        finally
        {
            lock (_syncLock)
            {
                _pacing.Remove(box);
                if (_pacingWanted.Remove(box) && !_disposed)
                    _pacing[box] = Task.Run(() => PaceBoxAsync(box));
            }
        }
    }

    private void ApplyDelta(string box, MailBoxDelta delta)
    {
        _index.Update(d =>
        {
            var b = d.Box(box);
            if (delta.Missing)
            {
                b.Folder = null;
                b.UidValidity = 0;
                b.Entries.Clear();
                return;
            }
            if (delta.Reset)
            {
                var oldByUid = new Dictionary<uint, MailEntry>();
                var pendingByKey = new Dictionary<string, MailEntry>(StringComparer.Ordinal);
                foreach (var e in b.Entries)
                {
                    if (e.Uid != 0) oldByUid.TryAdd(e.Uid, e);
                    else if (e.Key.Length > 0) pendingByKey.TryAdd(e.Key, e);
                }
                var kept = new HashSet<MailEntry>();
                var next = new List<MailEntry>();
                foreach (var f in delta.Added)
                {
                    if (oldByUid.TryGetValue(f.Uid, out var same))
                    {
                        same.Size = f.Size;
                        kept.Add(same);
                        next.Add(same);
                    }
                    else if (f.Key.Length > 0 && pendingByKey.Remove(f.Key, out var adopted))
                    {
                        adopted.Uid = f.Uid;
                        adopted.Size = f.Size;
                        if (adopted.Modified == 0) adopted.Modified = f.DateMs / 1000;
                        kept.Add(adopted);
                        next.Add(adopted);
                    }
                    else
                    {
                        next.Add(NewEntry(f));
                    }
                }
                foreach (var e in b.Entries)
                    if (e.Uid == 0 && !kept.Contains(e)) next.Add(e);
                b.Entries = next;
                b.Folder = delta.Folder;
                b.UidValidity = delta.UidValidity;
                return;
            }
            if (delta.Removed.Count > 0)
            {
                var gone = new HashSet<uint>(delta.Removed);
                b.Entries.RemoveAll(e => e.Uid != 0 && gone.Contains(e.Uid));
            }
            var pending = new Dictionary<string, MailEntry>(StringComparer.Ordinal);
            foreach (var e in b.Entries)
                if (e.Uid == 0 && e.Key.Length > 0) pending.TryAdd(e.Key, e);
            foreach (var f in delta.Added)
            {
                if (b.Entries.Any(e => e.Uid == f.Uid && f.Uid != 0)) continue;
                if (f.Key.Length > 0 && pending.Remove(f.Key, out var p))
                {
                    p.Uid = f.Uid;
                    p.Size = f.Size;
                    if (p.Modified == 0) p.Modified = f.DateMs / 1000;
                    continue;
                }
                b.Entries.Add(NewEntry(f));
            }
            b.Folder = delta.Folder;
            b.UidValidity = delta.UidValidity;
        });
    }

    private static MailEntry NewEntry(MailFetched f)
    {
        var ms = MailUuid.ClampMs(f.DateMs);
        var id = MailUuid.Synth(ms, f.Key, f.Uid);
        return new MailEntry
        {
            Id = id,
            Name = MailUuid.MailFilename(id, MailText.RepairLatin1Gbk(f.Subject)),
            Day = MailUuid.DayFolder(ms),
            Ts = ms,
            Key = f.Key,
            Uid = f.Uid,
            Size = f.Size,
            Modified = ms / 1000,
        };
    }

    // ---- helpers ---------------------------------------------------------

    private MailPath Parse(string path)
    {
        if (string.IsNullOrEmpty(path)) return default;
        var p = path.Replace('\\', '/');
        if (p[0] != '/') return default;
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return default;
        if (!string.Equals(parts[0], _account.Email, StringComparison.OrdinalIgnoreCase)) return default;
        if (!string.Equals(parts[1], ".mail", StringComparison.OrdinalIgnoreCase)) return default;
        if (parts.Length == 2) return new MailPath(Node.MailRoot, "", "", "");
        if (!BoxDirs.TryGetValue(parts[2], out var box))
        {
            if (!MailFolderIds.IsCustom(parts[2])) return default;
            box = parts[2];
        }
        if (parts.Length == 3) return new MailPath(Node.Box, box, "", "");
        if (!IsDay(parts[3])) return default;
        if (parts.Length == 4) return new MailPath(Node.Day, box, parts[3], "");
        if (parts.Length == 5) return new MailPath(Node.Message, box, parts[3], parts[4]);
        return default;
    }

    private static bool IsDay(string s) =>
        s.Length == 10 && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static MailBackendException NotFound() =>
        MailBackendException.NotFound(Loc.T("The requested file or folder does not exist."));

    private static string BoxDir(string box) => box == "inbox" ? "objects" : box;

    private string BoxPath(string box) => _mailRoot + "/" + BoxDir(box);

    private string DayPath(string box, string day) => BoxPath(box) + "/" + day;

    private string FilePath(string box, string day, string name) => DayPath(box, day) + "/" + name;

    private string CachePath(string id) => Path.Combine(_cacheDir, id + ".eml");

    private static Dictionary<string, object?> DirJson(string name, string path, long modified) => new()
    {
        ["name"] = name,
        ["path"] = path,
        ["is_dir"] = true,
        ["size"] = 0L,
        ["modified"] = modified,
    };

    private Dictionary<string, object?> FileJson(string box, MailEntry e) => new()
    {
        ["name"] = e.Name,
        ["path"] = FilePath(box, e.Day, e.Name),
        ["is_dir"] = false,
        ["size"] = e.Size,
        ["modified"] = e.Modified,
    };

    private static Dictionary<string, object?> Page(List<Dictionary<string, object?>> all, int skip, int take)
    {
        var items = new List<Dictionary<string, object?>>();
        if (skip < all.Count)
        {
            var end = Math.Min(all.Count, skip + take);
            for (var i = skip; i < end; i++) items.Add(all[i]);
        }
        var next = items.Count > 0 && skip + items.Count < all.Count
            ? (skip + items.Count).ToString(CultureInfo.InvariantCulture)
            : null;
        return new Dictionary<string, object?> { ["items"] = items, ["cursor"] = next };
    }

    private static int ParseCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return 0;
        return int.TryParse(cursor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var skip) && skip > 0 ? skip : 0;
    }

    private static MailEntry Clone(MailEntry e) => new()
    {
        Id = e.Id,
        Name = e.Name,
        Day = e.Day,
        Ts = e.Ts,
        Key = e.Key,
        Uid = e.Uid,
        Size = e.Size,
        Modified = e.Modified,
    };

    private List<MailEntry> Snapshot(string box) => _index.Read(d =>
        d.Boxes.TryGetValue(box, out var b) ? b.Entries.Select(Clone).ToList() : new List<MailEntry>());

    private bool FindDay(string box, string day) => _index.Read(d =>
        d.Boxes.TryGetValue(box, out var b) && b.Entries.Any(e => e.Day == day));

    private MailEntry? FindEntry(MailPath mp) => _index.Read(d =>
    {
        if (!d.Boxes.TryGetValue(mp.Box, out var b)) return null;
        foreach (var e in b.Entries)
            if (e.Day == mp.Day && e.Name == mp.Name) return Clone(e);
        return null;
    });

    private async Task<MailEntry> FindEntryAsync(MailPath mp, CancellationToken ct)
    {
        var entry = FindEntry(mp);
        if (entry != null) return entry;
        await SyncBoxAsync(mp.Box, ct, force: true).ConfigureAwait(false);
        return FindEntry(mp) ?? throw NotFound();
    }

    private async Task<byte[]> ReadCacheAllAsync(string id, CancellationToken ct)
    {
        var path = CachePath(id);
        if (!File.Exists(path)) throw NotFound();
        return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadCacheSliceAsync(string path, long offset, int want, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset >= fs.Length) return Array.Empty<byte>();
        var length = (int)Math.Min(want, fs.Length - offset);
        if (length <= 0) return Array.Empty<byte>();
        if (offset > 0) fs.Seek(offset, SeekOrigin.Begin);
        var buf = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await fs.ReadAsync(buf.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
        }
        return read == length ? buf : buf[..read];
    }
}
