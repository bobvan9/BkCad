// One signed-in mailbox session: the web app's virtual file system (folders
// and raw messages under /<email>/.mail) and its key-value store, backed by an
// IMailBackend (IMAP in the app, an in-memory fake in tests). The window reads
// only the local index and cached message files. A background loop checks the
// server on the configured interval, downloads new mail into the same local
// store, and keeps a per-folder UID watermark so messages deleted locally by
// the size limit are not downloaded again.

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using BkCad.Editor;
using MimeKit;

namespace BkCad.App.Mail;

internal sealed class MailSession : IAsyncDisposable
{
    private const int MaxReadSlice = 512 * 1024;
    private const int DownloadParallelism = 4;
    private const int SyncCommitAttempts = 5;
    private static readonly string[] BuiltInBoxes = { "inbox", "sent", "snoozed", "trash" };

    private static readonly Dictionary<string, string> BoxDirs = new(StringComparer.Ordinal)
    {
        ["objects"] = "inbox",
        ["sent"] = "sent",
        ["snoozed"] = "snoozed",
        ["trash"] = "trash",
    };

    private enum Node { None, MailRoot, Box, Day, Message }

    private readonly record struct MailPath(Node Kind, string Box, string Day, string Name);

    private sealed class BoxSnapshot
    {
        public long Version;
        public string? Folder;
        public uint UidValidity;
        public bool Initialized;
        public uint HighWaterUid;
        public List<MailEntry> Entries = new();
        public List<uint> Uids = new();
    }

    private sealed class BoxUpdatePlan
    {
        public List<MailEntry> Entries = new();
        public string? Folder;
        public uint UidValidity;
        public bool Initialized;
        public uint HighWaterUid;
        public List<string> DeleteCandidates = new();
        public Dictionary<string, string> Staged = new(StringComparer.Ordinal);
        public bool StateChanged;
        public bool VisibleChanged;
        public int AddedCount;
    }

    private sealed record ReplyHeaders(long Size, long Modified, MailReplied.Headers Headers);

    private const int MaxViewEntries = 24;
    private const long MaxViewBytes = 96L * 1024 * 1024;
    private const int MaxPartTokens = 8;
    private const long MaxPartBytes = 768L * 1024 * 1024;

    private sealed class ViewEntry
    {
        public byte[] Bytes = Array.Empty<byte>();
        public (long Length, long Ticks) Stamp;
        public long LastTouch;
    }

    private sealed class ViewBuild
    {
        public Task<byte[]> Task = null!;
        public (long Length, long Ticks) Stamp;
    }

    private sealed class PartBuffer
    {
        public byte[] Bytes = Array.Empty<byte>();
        public long LastTouch;
    }

    private readonly MailAccount _account;
    private readonly IMailBackend _backend;
    private readonly MailIndexStore _index;
    private readonly MailKvStore _kv;
    private readonly string _cacheDir;
    private readonly string _stagingDir;
    private readonly TimeSpan _syncInterval;
    private readonly bool _autoSync;
    private readonly Func<byte[], CancellationToken, Task> _send;
    private readonly Action<string, int>? _boxSynced;
    private readonly Action<IReadOnlyList<MailFolderInfo>>? _foldersChanged;
    private readonly Action? _syncCompleted;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly object _versionLock = new();
    private readonly object _repliedGate = new();
    private readonly object _replyHeadersLock = new();
    private readonly Dictionary<string, ReplyHeaders> _replyHeaders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _boxVersions = new(StringComparer.Ordinal);
    private readonly object _viewLock = new();
    private readonly Dictionary<string, ViewEntry> _viewCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ViewBuild> _viewBuilding = new(StringComparer.Ordinal);
    private long _viewBytes;
    private long _viewTouch;
    private readonly object _partLock = new();
    private readonly Dictionary<string, PartBuffer> _partTokens = new(StringComparer.Ordinal);
    private long _partBytes;
    private long _partTouch;
    private readonly Task? _syncLoop;
    private readonly string _mailRoot;
    private volatile bool _disposed;

    public MailSession(MailAccount account, string dataDir, IMailBackend? backend = null,
        Func<byte[], CancellationToken, Task>? send = null,
        int recentLimit = MailStorageSettings.DefaultRecentCount, TimeSpan? syncInterval = null,
        bool autoSync = true, Action<string, int>? boxSynced = null,
        Action<IReadOnlyList<MailFolderInfo>>? foldersChanged = null, Action? syncCompleted = null)
    {
        _account = account;
        Directory.CreateDirectory(dataDir);
        _index = new MailIndexStore(Path.Combine(dataDir, "index.json"));
        _kv = new MailKvStore(Path.Combine(dataDir, "kv.json"));
        _cacheDir = Path.Combine(dataDir, "cache");
        _stagingDir = Path.Combine(dataDir, "staging");
        _backend = backend ?? new ImapMailBackend(account, recentLimit);
        _send = send ?? ((raw, ct) => MailSmtp.SendAsync(account, raw, ct));
        _syncInterval = syncInterval is { } interval && interval > TimeSpan.Zero
            ? interval
            : TimeSpan.FromMinutes(MailStorageSettings.DefaultSyncMinutes);
        _autoSync = autoSync;
        _boxSynced = boxSynced;
        _foldersChanged = foldersChanged;
        _syncCompleted = syncCompleted;
        _mailRoot = "/" + account.Email + "/.mail";
        ReconcileMissingCache();
        CleanStagingDir();
        if (_autoSync) _syncLoop = Task.Run(SyncLoopAsync);
    }

    public MailAccount Account => _account;

    // ---- key-value store -------------------------------------------------

    public JsonElement? KvGet(string key) => _kv.Get(key);

    public void KvSet(string key, JsonElement value) => _kv.Set(key, value);

    public void KvDel(string key) => _kv.Del(key);

    public object KvList(string? pattern, bool returnValues, int? limit, string? cursor) =>
        _kv.List(pattern, returnValues, limit, cursor);

    // ---- replied state ---------------------------------------------------

    /// <summary>
    /// Ids of received messages answered by a message in the local Sent folder,
    /// including replies sent from another computer and synced back.
    /// </summary>
    public Task<IReadOnlyList<string>> RepliedMessageIdsAsync(CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<string>>(() => RepliedMessageIds(ct), ct);

    /// <summary>
    /// Every message id the local index holds for each folder, so the page can
    /// show unread counts for folders it has not listed yet.
    /// </summary>
    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FolderMessageIdsAsync(CancellationToken ct = default) =>
        Local<IReadOnlyDictionary<string, IReadOnlyList<string>>>(() => FolderMessageIds(ct));

    private IReadOnlyDictionary<string, IReadOnlyList<string>> FolderMessageIds(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        return _index.Read(d =>
        {
            ct.ThrowIfCancellationRequested();
            var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var pair in d.Boxes)
            {
                var ids = new List<string>(pair.Value.Entries.Count);
                foreach (var entry in pair.Value.Entries)
                    if (!string.IsNullOrEmpty(entry.Id)) ids.Add(entry.Id);
                result[pair.Key] = ids;
            }
            return (IReadOnlyDictionary<string, IReadOnlyList<string>>)result;
        });
    }

    // ---- server-read state -----------------------------------------------

    // ---- server flags ----------------------------------------------------

    /// <summary>
    /// Marks a message read, starred or answered on the mail server itself, so
    /// the same account shows the same state on every computer. The message id
    /// is the web app's id; the box and UID come from the local index.
    /// </summary>
    public Task SetFlagAsync(string id, MailFlag flag, bool on, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (string.IsNullOrEmpty(id)) return;
            if (!Locate(id, out var box, out var uid)) return;
            await _backend.SetFlagAsync(box, uid, flag, on, ct).ConfigureAwait(false);
        }, ct);

    private bool Locate(string id, out string box, out uint uid)
    {
        string? found = null;
        uint foundUid = 0;
        _index.Read(d =>
        {
            foreach (var pair in d.Boxes)
            {
                foreach (var e in pair.Value.Entries)
                {
                    if (!string.Equals(e.Id, id, StringComparison.Ordinal)) continue;
                    found = pair.Key;
                    foundUid = e.Uid;
                    return true;
                }
            }
            return true;
        });
        box = found ?? "";
        uid = foundUid;
        return found != null && foundUid != 0;
    }

    /// <summary>
    /// The ids the server already carries each flag on, per folder. The page
    /// seeds its read, starred and answered flags from this at every sync, so a
    /// change made on another computer does not come back undone here.
    /// </summary>
    public Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>> FlaggedIdsAsync(
        CancellationToken ct = default) =>
        Task.Run<IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>>(
            () => FlaggedIds(ct), ct);

    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> FlaggedIds(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var boxes = new List<string>();
        _index.Read(d =>
        {
            foreach (var pair in d.Boxes)
                if (pair.Value.Entries.Count > 0) boxes.Add(pair.Key);
            return true;
        });
        var result = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.Ordinal);
        foreach (var box in boxes)
        {
            ct.ThrowIfCancellationRequested();
            Dictionary<string, IReadOnlyList<string>>? flags = null;
            foreach (var flag in Enum.GetValues<MailFlag>())
            {
                HashSet<uint> uids;
                try
                {
                    uids = new HashSet<uint>(_backend.UidsWithFlagAsync(box, flag, ct).GetAwaiter().GetResult());
                }
                catch (Exception ex) when (ex is MailBackendException or IOException or InvalidOperationException)
                {
                    AppLog.Warn($"Mail: {flag} state of '{box}' could not be read from the server.", ex);
                    continue;
                }
                if (uids.Count == 0) continue;
                var ids = new List<string>();
                _index.Read(d =>
                {
                    if (d.Boxes.TryGetValue(box, out var state))
                    {
                        foreach (var e in state.Entries)
                            if (!string.IsNullOrEmpty(e.Id) && uids.Contains(e.Uid)) ids.Add(e.Id);
                    }
                    return true;
                });
                if (ids.Count > 0) (flags ??= new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal))[
                    flag.ToString().ToLowerInvariant()] = ids;
            }
            if (flags is { Count: > 0 }) result[box] = flags;
        }
        return result;
    }

    private IReadOnlyList<string> RepliedMessageIds(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_repliedGate)
        {
            ct.ThrowIfCancellationRequested();
            var sent = new List<MailEntry>();
            var received = new List<MailEntry>();
            var known = new HashSet<string>(StringComparer.Ordinal);
            _index.Read(d =>
            {
                foreach (var pair in d.Boxes)
                {
                    foreach (var e in pair.Value.Entries) known.Add(e.Id);
                    if (string.Equals(pair.Key, "sent", StringComparison.Ordinal))
                        sent.AddRange(pair.Value.Entries.Select(Clone));
                    else if (!string.Equals(pair.Key, "drafts", StringComparison.Ordinal))
                        received.AddRange(pair.Value.Entries.Select(Clone));
                }
                return true;
            });

            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in sent)
            {
                ct.ThrowIfCancellationRequested();
                var headers = HeadersOf(s, ct);
                if (headers.TargetId.Length > 0) targets.Add(headers.TargetId);
            }

            var matchedIds = new HashSet<string>(StringComparer.Ordinal);
            if (targets.Count > 0)
            {
                var matchedTargets = new HashSet<string>(StringComparer.Ordinal);
                var unkeyed = new List<MailEntry>();
                foreach (var r in received)
                {
                    var key = MailReplied.NormalizeId(r.Key);
                    if (key.Length > 0)
                    {
                        if (targets.Contains(key))
                        {
                            matchedIds.Add(r.Id);
                            matchedTargets.Add(key);
                        }
                    }
                    else
                    {
                        unkeyed.Add(r);
                    }
                }
                var unmatched = new HashSet<string>(targets, StringComparer.Ordinal);
                unmatched.ExceptWith(matchedTargets);
                if (unmatched.Count > 0)
                {
                    // Older mail synced beyond the envelope budget has no key in
                    // the index; its cached header still carries the Message-ID.
                    unkeyed.Sort((a, b) => b.Ts.CompareTo(a.Ts));
                    foreach (var r in unkeyed)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (unmatched.Count == 0) break;
                        var headers = HeadersOf(r, ct);
                        if (headers.MessageId.Length > 0 && unmatched.Remove(headers.MessageId))
                            matchedIds.Add(r.Id);
                    }
                }
            }

            PruneReplyHeaders(known);
            return matchedIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
        }
    }

    private MailReplied.Headers HeadersOf(MailEntry entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_replyHeadersLock)
        {
            if (_replyHeaders.TryGetValue(entry.Id, out var cached)
                && cached.Size == entry.Size && cached.Modified == entry.Modified)
                return cached.Headers;
        }
        var parsed = MailReplied.Read(CachePath(entry.Id));
        if (parsed is not { } headers) return MailReplied.Headers.Empty;
        lock (_replyHeadersLock)
            _replyHeaders[entry.Id] = new ReplyHeaders(entry.Size, entry.Modified, headers);
        return headers;
    }

    private void PruneReplyHeaders(HashSet<string> known)
    {
        lock (_replyHeadersLock)
        {
            if (_replyHeaders.Count == 0) return;
            foreach (var id in _replyHeaders.Keys.ToList())
                if (!known.Contains(id)) _replyHeaders.Remove(id);
        }
    }

    // ---- file system -----------------------------------------------------

    public Task<Dictionary<string, object?>> ReadDirAsync(string path, string? cursor, int? limit,
        bool recursive, int? depth, CancellationToken ct) => Local(() =>
    {
        ct.ThrowIfCancellationRequested();
        var mp = Parse(path);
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
    });

    public Task<Dictionary<string, object?>> StatAsync(string path, CancellationToken ct) => Local(() =>
    {
        ct.ThrowIfCancellationRequested();
        var mp = Parse(path);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return mp.Kind switch
        {
            Node.MailRoot => DirJson(".mail", _mailRoot, now),
            Node.Box => DirJson(BoxDir(mp.Box), BoxPath(mp.Box), now),
            Node.Day => FindDay(mp.Box, mp.Day)
                ? DirJson(mp.Day, DayPath(mp.Box, mp.Day), now)
                : throw NotFound(),
            Node.Message => StatMessage(mp),
            _ => throw NotFound(),
        };
    });

    private Dictionary<string, object?> StatMessage(MailPath mp)
    {
        var entry = FindEntry(mp) ?? throw NotFound();
        if (!File.Exists(CachePath(entry.Id))) throw NotFound();
        return FileJson(mp.Box, entry);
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

        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        string? temp = null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Directory.CreateDirectory(_stagingDir);
            temp = Path.Combine(_stagingDir, Guid.NewGuid().ToString("N") + ".tmp");
            await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);

            var date = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            var uid = await _backend.AppendAsync(mp.Box, bytes, date, key, ct).ConfigureAwait(false);
            Directory.CreateDirectory(_cacheDir);
            File.Move(temp, CachePath(id), overwrite: true);
            temp = null;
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
            var replacedIds = new List<string>();
            _index.Update(d =>
            {
                var b = d.Box(mp.Box);
                foreach (var old in b.Entries)
                    if (old.Name == entry.Name && old.Id != entry.Id) replacedIds.Add(old.Id);
                b.Entries.RemoveAll(e => e.Name == entry.Name);
                b.Entries.Add(entry);
                if (uid != 0)
                {
                    if (b.Initialized && b.UidValidity != 0 && uid > b.HighWaterUid) b.HighWaterUid = uid;
                }
            });
            BumpBoxVersionLocked(mp.Box);
            if (replacedIds.Count > 0) DeleteUnusedCachesLocked(replacedIds);
            return FileJson(mp.Box, entry);
        }
        finally
        {
            if (temp != null) TryDeleteFile(temp);
            _stateGate.Release();
        }
    }

    public async Task<Dictionary<string, object?>> MoveAsync(string from, string to, string? newName, CancellationToken ct)
    {
        var src = Parse(from);
        var dst = Parse(to);
        if (src.Kind != Node.Message || dst.Kind is not (Node.Box or Node.Day)) throw NotFound();

        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var entry = FindEntry(src) ?? throw NotFound();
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
            var removedIds = new List<string>();
            _index.Update(d =>
            {
                if (targetBox == src.Box)
                {
                    var b = d.Box(src.Box);
                    foreach (var old in b.Entries)
                        if ((old.Name == entry.Name || old.Name == moved.Name) && old.Id != moved.Id)
                            removedIds.Add(old.Id);
                    b.Entries.RemoveAll(e => e.Name == entry.Name || e.Name == moved.Name);
                    b.Entries.Add(moved);
                    if (newUid != 0 && b.Initialized && b.UidValidity != 0 && newUid > b.HighWaterUid)
                        b.HighWaterUid = newUid;
                }
                else
                {
                    var sourceBox = d.Box(src.Box);
                    foreach (var old in sourceBox.Entries)
                        if (old.Name == entry.Name && old.Id != moved.Id) removedIds.Add(old.Id);
                    sourceBox.Entries.RemoveAll(e => e.Name == entry.Name);
                    var dest = d.Box(targetBox);
                    foreach (var old in dest.Entries)
                        if (old.Name == moved.Name && old.Id != moved.Id) removedIds.Add(old.Id);
                    dest.Entries.RemoveAll(e => e.Name == moved.Name);
                    dest.Entries.Add(moved);
                    if (newUid != 0 && dest.Initialized && dest.UidValidity != 0 && newUid > dest.HighWaterUid)
                        dest.HighWaterUid = newUid;
                }
            });
            BumpBoxVersionLocked(src.Box);
            if (targetBox != src.Box) BumpBoxVersionLocked(targetBox);
            if (removedIds.Count > 0) DeleteUnusedCachesLocked(removedIds);
            return FileJson(targetBox, moved);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async Task<bool> DeleteAsync(string path, CancellationToken ct)
    {
        var mp = Parse(path);
        if (mp.Kind != Node.Message) throw NotFound();
        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var entry = FindEntry(mp) ?? throw NotFound();
            if (entry.Uid != 0)
                throw new MailBackendException(
                    Loc.T("BkCad never deletes messages from the mail server. Move the message to Trash instead."),
                    "server_delete_forbidden");
            _index.Update(d =>
            {
                if (d.Boxes.TryGetValue(mp.Box, out var b)) b.Entries.RemoveAll(e => e.Name == entry.Name);
            });
            BumpBoxVersionLocked(mp.Box);
            DeleteUnusedCachesLocked(new[] { entry.Id });
            return true;
        }
        finally
        {
            _stateGate.Release();
        }
    }

    /// <summary>Custom folders persisted from the last folder list, without asking the server.</summary>
    public Task<IReadOnlyList<MailFolderInfo>> ListFoldersAsync(CancellationToken ct) => Local(() =>
    {
        ct.ThrowIfCancellationRequested();
        return ReadFolders();
    });

    public async Task<Dictionary<string, object?>> ReadAsync(string path, long offset, int count, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mp = Parse(path);
        if (mp.Kind != Node.Message) throw NotFound();
        var entry = FindEntry(mp) ?? throw NotFound();
        var cache = CachePath(entry.Id);
        if (!File.Exists(cache)) throw NotFound();
        if (offset < 0) offset = 0;
        var total = entry.Size;
        var want = count <= 0 || offset >= total
            ? 0
            : (int)Math.Min(Math.Min(count, MaxReadSlice), total - offset);
        if (want <= 0)
            return new Dictionary<string, object?> { ["data"] = "", ["size"] = total };

        var data = await ReadCacheSliceAsync(cache, offset, want, ct).ConfigureAwait(false);
        return new Dictionary<string, object?> { ["data"] = Convert.ToBase64String(data), ["size"] = total };
    }

    /// <summary>
    /// Reads from the slim view of a message (headers, body, inline and small
    /// calendar parts; attachments stubbed) instead of the cached .eml, so the
    /// reader never pulls attachment bytes over the bridge. The slim bytes are
    /// cached in memory per file and rebuilt when the cached file changes.
    /// </summary>
    public async Task<Dictionary<string, object?>> ReadViewAsync(string path, long offset, int count, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var cache = MessageCachePath(path);
        var stamp = CacheStamp(cache);
        Task<byte[]> build;
        lock (_viewLock)
        {
            if (_viewCache.TryGetValue(cache, out var hit) && hit.Stamp == stamp)
            {
                hit.LastTouch = ++_viewTouch;
                return SliceBytes(hit.Bytes, offset, count);
            }
            if (!_viewBuilding.TryGetValue(cache, out var running) || running.Stamp != stamp)
                running = StartViewBuildLocked(cache, stamp);
            build = running.Task;
        }
        var bytes = await build.WaitAsync(ct).ConfigureAwait(false);
        return SliceBytes(bytes, offset, count);
    }

    /// <summary>Absolute path of the cached .eml for a message, for host-side saving.</summary>
    public string MessageFilePath(string path) => MessageCachePath(path);

    /// <summary>
    /// Decodes one attachment/embedded message part of a message into memory
    /// and returns a short-lived token plus its byte count. Reads of the part
    /// then page through that buffer with ReadPart, so large attachments cross
    /// the bridge as chunks and are decoded only once.
    /// </summary>
    public async Task<Dictionary<string, object?>> OpenPartAsync(string path, int part, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var cache = MessageCachePath(path);
        byte[] bytes;
        try
        {
            bytes = await Task.Run(() => MailView.ReadPart(cache, part, _lifetime.Token), _lifetime.Token)
                .WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new MailBackendException(Loc.T("The attachment is no longer available."), "not_found");
        }
        var token = Guid.NewGuid().ToString("N");
        lock (_partLock)
        {
            _partTokens[token] = new PartBuffer { Bytes = bytes, LastTouch = ++_partTouch };
            _partBytes += bytes.LongLength;
            while (_partTokens.Count > MaxPartTokens || _partBytes > MaxPartBytes)
            {
                string? oldest = null;
                var touch = long.MaxValue;
                foreach (var pair in _partTokens)
                {
                    if (pair.Key == token) continue;
                    if (pair.Value.LastTouch < touch)
                    {
                        touch = pair.Value.LastTouch;
                        oldest = pair.Key;
                    }
                }
                if (oldest == null) break;
                _partBytes -= _partTokens[oldest].Bytes.LongLength;
                _partTokens.Remove(oldest);
            }
        }
        return new Dictionary<string, object?> { ["token"] = token, ["size"] = bytes.LongLength };
    }

    public Dictionary<string, object?> ReadPart(string token, long offset, int count)
    {
        byte[] bytes;
        lock (_partLock)
        {
            if (!_partTokens.TryGetValue(token, out var part))
                throw new MailBackendException(Loc.T("The attachment is no longer available."), "not_found");
            part.LastTouch = ++_partTouch;
            bytes = part.Bytes;
        }
        return SliceBytes(bytes, offset, count);
    }

    public void ClosePart(string token)
    {
        lock (_partLock)
        {
            if (_partTokens.Remove(token, out var part)) _partBytes -= part.Bytes.LongLength;
        }
    }

    private string MessageCachePath(string path)
    {
        var mp = Parse(path);
        if (mp.Kind != Node.Message) throw NotFound();
        var entry = FindEntry(mp) ?? throw NotFound();
        var cache = CachePath(entry.Id);
        if (!File.Exists(cache)) throw NotFound();
        return cache;
    }

    private static (long Length, long Ticks) CacheStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : (0, 0);
        }
        catch
        {
            return (0, 0);
        }
    }

    private ViewBuild StartViewBuildLocked(string cache, (long Length, long Ticks) stamp)
    {
        var holder = new ViewBuild { Stamp = stamp };
        _viewBuilding[cache] = holder;
        var lifetime = _lifetime.Token;
        holder.Task = Task.Run(() =>
        {
            try
            {
                var bytes = MailView.Build(cache, lifetime);
                lock (_viewLock)
                {
                    if (_viewBuilding.TryGetValue(cache, out var current) && ReferenceEquals(current, holder))
                        _viewBuilding.Remove(cache);
                    if (CacheStamp(cache) == stamp)
                    {
                        if (_viewCache.TryGetValue(cache, out var old)) _viewBytes -= old.Bytes.LongLength;
                        _viewCache[cache] = new ViewEntry
                        {
                            Bytes = bytes,
                            Stamp = stamp,
                            LastTouch = ++_viewTouch,
                        };
                        _viewBytes += bytes.LongLength;
                        EvictViewsLocked(cache);
                    }
                }
                return bytes;
            }
            catch
            {
                lock (_viewLock)
                {
                    if (_viewBuilding.TryGetValue(cache, out var current) && ReferenceEquals(current, holder))
                        _viewBuilding.Remove(cache);
                }
                throw;
            }
        }, lifetime);
        return holder;
    }

    private void EvictViewsLocked(string keep)
    {
        while (_viewCache.Count > MaxViewEntries || _viewBytes > MaxViewBytes)
        {
            string? oldest = null;
            var touch = long.MaxValue;
            foreach (var pair in _viewCache)
            {
                if (pair.Key == keep) continue;
                if (pair.Value.LastTouch < touch)
                {
                    touch = pair.Value.LastTouch;
                    oldest = pair.Key;
                }
            }
            if (oldest == null) break;
            _viewBytes -= _viewCache[oldest].Bytes.LongLength;
            _viewCache.Remove(oldest);
        }
    }

    private static Dictionary<string, object?> SliceBytes(byte[] bytes, long offset, int count)
    {
        if (offset < 0) offset = 0;
        var total = bytes.LongLength;
        var want = count <= 0 || offset >= total
            ? 0
            : (int)Math.Min(Math.Min(count, MaxReadSlice), total - offset);
        if (want <= 0)
            return new Dictionary<string, object?> { ["data"] = "", ["size"] = total };
        return new Dictionary<string, object?>
        {
            ["data"] = Convert.ToBase64String(bytes, (int)offset, want),
            ["size"] = total,
        };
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
        await MarkAnsweredAsync(raw, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Flags the message this reply answers as answered on the server, so the
    /// replied marker follows the account rather than the computer that sent
    /// the reply. Best effort: a send that already went out is not a failure
    /// because the flag could not be stored.
    /// </summary>
    private async Task MarkAnsweredAsync(byte[] raw, CancellationToken ct)
    {
        try
        {
            var head = raw.Length > 256 * 1024 ? raw[..(256 * 1024)] : raw;
            var headers = MailReplied.Parse(System.Text.Encoding.Latin1.GetString(head));
            if (headers.TargetId.Length == 0) return;
            string? box = null;
            uint uid = 0;
            _index.Read(d =>
            {
                foreach (var pair in d.Boxes)
                {
                    if (string.Equals(pair.Key, "sent", StringComparison.Ordinal)
                        || string.Equals(pair.Key, "drafts", StringComparison.Ordinal)) continue;
                    foreach (var e in pair.Value.Entries)
                    {
                        if (!string.Equals(MailReplied.NormalizeId(e.Key), headers.TargetId, StringComparison.Ordinal)) continue;
                        box = pair.Key;
                        uid = e.Uid;
                        return true;
                    }
                }
                return true;
            });
            if (box == null || uid == 0) return;
            await _backend.SetFlagAsync(box, uid, MailFlag.Answered, true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Mail: could not flag the answered message on the server: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Runs storage maintenance (the size limit) while background syncing and
    /// local writes are paused, then reloads the index from disk so the trim is
    /// visible to listing and reading right away.
    /// </summary>
    public async Task<T> RunExclusiveAsync<T>(Func<Task<T>> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stateGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                try
                {
                    return await action().ConfigureAwait(false);
                }
                finally
                {
                    if (!_index.Reload())
                        AppLog.Warn("Mail: index could not be reloaded after storage maintenance; the next change saves it again.");
                }
            }
            finally
            {
                _stateGate.Release();
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        lock (_viewLock)
        {
            _viewCache.Clear();
            _viewBuilding.Clear();
            _viewBytes = 0;
        }
        lock (_partLock)
        {
            _partTokens.Clear();
            _partBytes = 0;
        }
        var loop = _syncLoop;
        if (loop != null)
        {
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                AppLog.Warn("Mail: background sync did not stop within 5 s during dispose.", ex);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Mail: background sync ended with an error during dispose.", ex);
            }
        }
        if (loop == null || loop.IsCompleted) _lifetime.Dispose();
        await _backend.DisposeAsync().ConfigureAwait(false);
    }

    // ---- background sync -------------------------------------------------

    private async Task SyncLoopAsync()
    {
        var ct = _lifetime.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await SyncNowAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Mail: background sync failed; it will be retried at the next interval.", ex);
            }
            try
            {
                await Task.Delay(_syncInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>Checks every folder on the server now: the first run downloads the newest messages, later runs only new mail.</summary>
    public async Task SyncNowAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        var ran = false;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            ran = true;
            await SyncCycleAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _syncGate.Release();
            if (ran) NotifySyncCompleted();
        }
    }

    private async Task SyncCycleAsync(CancellationToken ct)
    {
        Exception? first = null;
        try
        {
            await RefreshCustomFoldersAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: custom folders could not be refreshed.", ex);
            first = ex;
        }

        var boxes = new List<string>(BuiltInBoxes);
        foreach (var folder in ReadFolders())
            if (!boxes.Contains(folder.Box, StringComparer.Ordinal)) boxes.Add(folder.Box);

        foreach (var box in boxes)
        {
            ct.ThrowIfCancellationRequested();
            if (_disposed) return;
            try
            {
                await SyncBoxOnceAsync(box, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Mail: sync for folder '{box}' failed.", ex);
                first ??= ex;
            }
        }
        if (first != null) ExceptionDispatchInfo.Capture(first).Throw();
    }

    private async Task RefreshCustomFoldersAsync(CancellationToken ct)
    {
        var listed = await _backend.ListFoldersAsync(ct).ConfigureAwait(false);
        var next = new List<MailFolderRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in listed)
        {
            if (f == null) continue;
            if (!MailFolderIds.IsCustom(f.Box) || string.IsNullOrWhiteSpace(f.Name) || !seen.Add(f.Box)) continue;
            next.Add(new MailFolderRecord
            {
                Box = f.Box,
                Name = f.Name,
                Path = f.Path ?? "",
                Depth = Math.Max(0, f.Depth),
            });
        }

        var changed = false;
        var droppedIds = new List<string>();
        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            var existing = _index.Read(d => d.CustomFolders.Select(CloneFolder).ToList());
            changed = !FolderRecordsEqual(existing, next);
            var nextBoxes = next.Select(f => f.Box).ToHashSet(StringComparer.Ordinal);
            var droppedBoxes = _index.Read(d => d.Boxes.Keys
                .Where(k => MailFolderIds.IsCustom(k) && !nextBoxes.Contains(k)).ToList());
            if (changed || droppedBoxes.Count > 0)
            {
                _index.Update(d =>
                {
                    d.CustomFolders = next.Select(CloneFolder).ToList();
                    foreach (var box in droppedBoxes)
                    {
                        if (!d.Boxes.Remove(box, out var removed)) continue;
                        foreach (var e in removed.Entries) droppedIds.Add(e.Id);
                    }
                });
                foreach (var box in droppedBoxes) BumpBoxVersionLocked(box);
                if (droppedIds.Count > 0) DeleteUnusedCachesLocked(droppedIds);
            }
        }
        finally
        {
            _stateGate.Release();
        }
        if (changed) NotifyFoldersChanged(ReadFolders());
    }

    private async Task SyncBoxOnceAsync(string box, CancellationToken ct)
    {
        for (var attempt = 0; attempt < SyncCommitAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (_disposed) return;
            var snapshot = await TakeSnapshotAsync(box, ct).ConfigureAwait(false);
            var delta = await _backend.SyncBoxAsync(box, snapshot.Folder, snapshot.UidValidity,
                snapshot.Initialized, snapshot.HighWaterUid, snapshot.Uids, ct).ConfigureAwait(false);
            if (_disposed) return;

            BoxUpdatePlan plan;
            if (delta.Missing)
            {
                plan = BuildMissingPlan(snapshot);
            }
            else
            {
                plan = await PreparePlanAsync(box, snapshot, delta, ct).ConfigureAwait(false);
            }
            if (_disposed)
            {
                CleanupStaging(plan);
                return;
            }
            bool committed;
            try
            {
                committed = await CommitPlanIfVersionAsync(box, snapshot.Version, plan, ct).ConfigureAwait(false);
            }
            catch
            {
                CleanupStaging(plan);
                throw;
            }
            CleanupStaging(plan);
            if (committed)
            {
                if (_disposed) return;
                if (plan.VisibleChanged) NotifyBoxSynced(box, plan.AddedCount);
                return;
            }
        }
        throw new MailBackendException(Loc.T("The folder kept changing while it was being synchronized."), "sync_conflict");
    }

    private async Task<BoxSnapshot> TakeSnapshotAsync(string box, CancellationToken ct)
    {
        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snapshot = _index.Read(d =>
            {
                var result = new BoxSnapshot();
                if (!d.Boxes.TryGetValue(box, out var b)) return result;
                result.Folder = b.Folder;
                result.UidValidity = b.UidValidity;
                result.Initialized = b.Initialized;
                result.HighWaterUid = b.HighWaterUid;
                result.Entries = b.Entries.Select(Clone).ToList();
                result.Uids = b.Entries.Where(e => e.Uid != 0).Select(e => e.Uid).ToList();
                return result;
            });
            snapshot.Version = BoxVersionLocked(box);
            return snapshot;
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private static BoxUpdatePlan BuildMissingPlan(BoxSnapshot snapshot)
    {
        var pending = snapshot.Entries.Where(e => e.Uid == 0).Select(Clone).ToList();
        var plan = new BoxUpdatePlan
        {
            Entries = pending,
            Folder = null,
            UidValidity = 0,
            Initialized = false,
            HighWaterUid = 0,
            DeleteCandidates = snapshot.Entries.Where(e => e.Uid != 0).Select(e => e.Id).ToList(),
        };
        plan.VisibleChanged = !VisibleEqual(snapshot.Entries, pending);
        plan.AddedCount = 0;
        plan.StateChanged = snapshot.Folder != null || snapshot.UidValidity != 0 ||
            snapshot.Initialized || snapshot.HighWaterUid != 0 ||
            !EntriesEqual(snapshot.Entries, pending);
        return plan;
    }

    private async Task<BoxUpdatePlan> PreparePlanAsync(string box, BoxSnapshot snapshot, MailBoxDelta delta,
        CancellationToken ct)
    {
        var plan = new BoxUpdatePlan();
        var entries = new List<MailEntry>();
        var deleteCandidates = new List<string>();
        var sameFolderPath = delta.Reset && snapshot.Initialized &&
            string.Equals(snapshot.Folder, delta.Folder, StringComparison.Ordinal);
        var sameFolderIdentity = sameFolderPath && snapshot.UidValidity == delta.UidValidity;

        if (delta.Reset)
        {
            var pendingEntries = snapshot.Entries.Where(e => e.Uid == 0).ToList();
            var adoptedPendingIds = new HashSet<string>(StringComparer.Ordinal);
            var pendingByKey = new Dictionary<string, MailEntry>(StringComparer.Ordinal);
            foreach (var p in pendingEntries)
                if (!string.IsNullOrEmpty(p.Key)) pendingByKey.TryAdd(p.Key, p);
            var oldByUid = new Dictionary<uint, MailEntry>();
            var oldByKey = new Dictionary<string, List<MailEntry>>(StringComparer.Ordinal);
            var oldByDateSize = new Dictionary<(long Ts, long Size), List<MailEntry>>();
            if (sameFolderPath)
            {
                foreach (var e in snapshot.Entries)
                {
                    if (e.Uid == 0) continue;
                    if (sameFolderIdentity) oldByUid.TryAdd(e.Uid, e);
                    if (!string.IsNullOrEmpty(e.Key))
                    {
                        if (!oldByKey.TryGetValue(e.Key, out var list)) oldByKey[e.Key] = list = new List<MailEntry>();
                        list.Add(e);
                    }
                    var stamp = (e.Ts, e.Size);
                    if (!oldByDateSize.TryGetValue(stamp, out var same)) oldByDateSize[stamp] = same = new List<MailEntry>();
                    same.Add(e);
                }
            }
            var keptOldIds = new HashSet<string>(StringComparer.Ordinal);
            static bool TakeUnused(List<MailEntry>? list, HashSet<string> used, out MailEntry picked)
            {
                if (list != null)
                    foreach (var e in list)
                        if (used.Add(e.Id))
                        {
                            picked = e;
                            return true;
                        }
                picked = null!;
                return false;
            }
            var addedUids = new HashSet<uint>();

            foreach (var f in delta.Added)
            {
                if (f.Uid != 0 && !addedUids.Add(f.Uid)) continue;
                MailEntry entry;
                if (sameFolderIdentity && f.Uid != 0 && oldByUid.TryGetValue(f.Uid, out var same))
                {
                    entry = Clone(same);
                    entry.Size = f.Size;
                    entries.Add(entry);
                    keptOldIds.Add(same.Id);
                    continue;
                }
                if (!string.IsNullOrEmpty(f.Key) && pendingByKey.Remove(f.Key, out var adopted))
                {
                    adopted.Uid = f.Uid;
                    adopted.Size = f.Size;
                    if (adopted.Modified == 0) adopted.Modified = f.DateMs / 1000;
                    adoptedPendingIds.Add(adopted.Id);
                    entries.Add(adopted);
                    continue;
                }
                // The folder kept its name but not its UIDVALIDITY: an older
                // message listed without an envelope can still be the one the
                // app already knows, matched by key or by date and size, so
                // the name and cached file the user has stay put.
                if (sameFolderPath)
                {
                    MailEntry? known = null;
                    if (!string.IsNullOrEmpty(f.Key))
                    {
                        if (oldByKey.TryGetValue(f.Key, out var byKey) && TakeUnused(byKey, keptOldIds, out var k))
                            known = k;
                    }
                    else if (oldByDateSize.TryGetValue((MailUuid.ClampMs(f.DateMs), f.Size), out var byStamp) &&
                             TakeUnused(byStamp, keptOldIds, out var k2))
                    {
                        known = k2;
                    }
                    if (known != null)
                    {
                        entry = Clone(known);
                        entry.Uid = f.Uid;
                        entry.Size = f.Size;
                        entries.Add(entry);
                        continue;
                    }
                }
                entry = NewEntry(f);
                entries.Add(entry);
            }
            foreach (var p in pendingEntries)
            {
                if (adoptedPendingIds.Contains(p.Id)) continue;
                entries.Add(Clone(p));
            }
            if (sameFolderPath)
            {
                foreach (var e in snapshot.Entries)
                    if (e.Uid != 0 && !keptOldIds.Contains(e.Id)) deleteCandidates.Add(e.Id);
            }
            else
            {
                deleteCandidates.AddRange(snapshot.Entries.Where(e => e.Uid != 0).Select(e => e.Id));
            }
            plan.Folder = delta.Folder;
            plan.UidValidity = delta.UidValidity;
            plan.Initialized = true;
            plan.HighWaterUid = delta.HighWaterUid;
        }
        else
        {
            entries = snapshot.Entries.Select(Clone).ToList();
            var removed = new HashSet<uint>();
            foreach (var u in delta.Removed) if (u != 0) removed.Add(u);
            if (removed.Count > 0)
            {
                for (var i = entries.Count - 1; i >= 0; i--)
                {
                    if (entries[i].Uid != 0 && removed.Contains(entries[i].Uid))
                    {
                        deleteCandidates.Add(entries[i].Id);
                        entries.RemoveAt(i);
                    }
                }
            }
            var existingByUid = new Dictionary<uint, MailEntry>();
            var pendingByKey = new Dictionary<string, MailEntry>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                if (e.Uid != 0) existingByUid.TryAdd(e.Uid, e);
                else if (!string.IsNullOrEmpty(e.Key)) pendingByKey.TryAdd(e.Key, e);
            }
            foreach (var f in delta.Added)
            {
                if (f.Uid != 0 && existingByUid.ContainsKey(f.Uid)) continue;
                if (!string.IsNullOrEmpty(f.Key) && pendingByKey.Remove(f.Key, out var pending))
                {
                    pending.Uid = f.Uid;
                    pending.Size = f.Size;
                    if (pending.Modified == 0) pending.Modified = f.DateMs / 1000;
                    if (f.Uid != 0) existingByUid[f.Uid] = pending;
                    continue;
                }
                var entry = NewEntry(f);
                entries.Add(entry);
                if (f.Uid != 0) existingByUid[f.Uid] = entry;
            }
            plan.Folder = delta.Folder;
            plan.UidValidity = delta.UidValidity;
            plan.Initialized = true;
            plan.HighWaterUid = delta.HighWaterUid;
        }

        // Any local copy missing for a pending message means the local store
        // changed underneath the snapshot; dropping it keeps the index and cache
        // consistent, and the next sync will report the message again if needed.
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            if (e.Uid == 0 && !File.Exists(CachePath(e.Id)))
            {
                AppLog.Warn($"Mail: pending message '{e.Name}' had no cached copy; removed from the folder index.");
                entries.RemoveAt(i);
            }
        }

        var requests = new List<(uint Uid, string Id)>();
        var requestedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (e.Uid == 0 || File.Exists(CachePath(e.Id))) continue;
            if (requestedIds.Add(e.Id)) requests.Add((e.Uid, e.Id));
        }

        if (requests.Count > 0)
        {
            var staged = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
            var notFound = new ConcurrentDictionary<uint, byte>();
            try
            {
                using var throttle = new SemaphoreSlim(DownloadParallelism, DownloadParallelism);
                var tasks = requests.Select(async request =>
                {
                    await throttle.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var path = await DownloadToStagingAsync(box, request.Uid, ct).ConfigureAwait(false);
                            staged[request.Id] = path;
                        }
                        catch (MailBackendException ex) when (ex.Code == "not_found")
                        {
                            notFound[request.Uid] = 1;
                        }
                    }
                    finally
                    {
                        throttle.Release();
                    }
                }).ToList();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
                foreach (var path in staged.Values) TryDeleteFile(path);
                throw;
            }

            if (!notFound.IsEmpty)
            {
                var vanished = new HashSet<uint>(notFound.Keys);
                entries.RemoveAll(e => e.Uid != 0 && vanished.Contains(e.Uid));
            }
            foreach (var e in entries)
            {
                if (!staged.TryGetValue(e.Id, out var path)) continue;
                try
                {
                    var length = new FileInfo(path).Length;
                    if (e.Size != length) e.Size = length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"Mail: downloaded message size could not be read: {path}", ex);
                }
            }
            foreach (var kv in staged) plan.Staged[kv.Key] = kv.Value;
        }

        plan.Entries = entries;
        plan.DeleteCandidates = deleteCandidates;
        plan.VisibleChanged = !VisibleEqual(snapshot.Entries, entries);
        plan.AddedCount = CountAdded(snapshot.Entries, entries);
        plan.StateChanged =
            !string.Equals(snapshot.Folder, plan.Folder, StringComparison.Ordinal) ||
            snapshot.UidValidity != plan.UidValidity ||
            snapshot.Initialized != plan.Initialized ||
            snapshot.HighWaterUid != plan.HighWaterUid ||
            !EntriesEqual(snapshot.Entries, entries);
        return plan;
    }

    private async Task<bool> CommitPlanIfVersionAsync(string box, long version, BoxUpdatePlan plan, CancellationToken ct)
    {
        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return false;
            if (BoxVersionLocked(box) != version) return false;
            if (!plan.StateChanged && plan.Staged.Count == 0 && plan.DeleteCandidates.Count == 0) return true;

            if (plan.Staged.Count > 0)
            {
                Directory.CreateDirectory(_cacheDir);
                foreach (var kv in plan.Staged)
                    if (!File.Exists(kv.Value))
                        throw new IOException($"Mail: staged message file is missing: {kv.Value}");
                foreach (var kv in plan.Staged)
                    File.Move(kv.Value, CachePath(kv.Key), overwrite: true);
            }
            if (plan.StateChanged)
            {
                _index.Update(d =>
                {
                    var b = d.Box(box);
                    b.Folder = plan.Folder;
                    b.UidValidity = plan.UidValidity;
                    b.Initialized = plan.Initialized;
                    b.HighWaterUid = plan.HighWaterUid;
                    b.Entries = plan.Entries.Select(Clone).ToList();
                });
                BumpBoxVersionLocked(box);
            }
            if (plan.DeleteCandidates.Count > 0) DeleteUnusedCachesLocked(plan.DeleteCandidates);
            return true;
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private async Task<string> DownloadToStagingAsync(string box, uint uid, CancellationToken ct)
    {
        Directory.CreateDirectory(_stagingDir);
        var path = Path.Combine(_stagingDir, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await _backend.DownloadAsync(box, uid, file, ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
            }
            return path;
        }
        catch (Exception ex)
        {
            TryDeleteFile(path);
            if ((ex is not OperationCanceledException || !ct.IsCancellationRequested) &&
                (ex is not MailBackendException backend || backend.Code != "not_found"))
            {
                AppLog.Warn($"Mail: message could not be downloaded from folder '{box}' (UID {uid}).", ex);
            }
            throw;
        }
    }

    private void CleanupStaging(BoxUpdatePlan plan)
    {
        foreach (var path in plan.Staged.Values) TryDeleteFile(path);
    }

    private void CleanStagingDir()
    {
        try
        {
            if (!Directory.Exists(_stagingDir)) return;
            foreach (var path in Directory.EnumerateFiles(_stagingDir))
            {
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"Mail: stale staged file could not be removed: {path}", ex);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Mail: staging folder could not be cleaned: {_stagingDir}", ex);
        }
    }

    private void ReconcileMissingCache()
    {
        var missing = _index.Read(d =>
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in d.Boxes.Values)
                foreach (var e in b.Entries)
                    if (!File.Exists(CachePath(e.Id))) set.Add(e.Id);
            return set;
        });
        if (missing.Count == 0) return;
        var removed = 0;
        _index.Update(d =>
        {
            foreach (var b in d.Boxes.Values)
                removed += b.Entries.RemoveAll(e => missing.Contains(e.Id));
        });
        if (removed > 0)
            AppLog.Warn($"Mail: removed {removed} local index entries whose cached message files were missing.");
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

    private void DeleteUnusedCachesLocked(IEnumerable<string> candidateIds)
    {
        var ids = candidateIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return;
        var referenced = _index.Read(d =>
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in d.Boxes.Values)
                foreach (var e in b.Entries) set.Add(e.Id);
            return set;
        });
        foreach (var id in ids)
        {
            if (referenced.Contains(id)) continue;
            TryDeleteFile(CachePath(id));
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Mail: file could not be deleted: {path}", ex);
        }
    }

    private long BoxVersionLocked(string box)
    {
        lock (_versionLock) return _boxVersions.TryGetValue(box, out var v) ? v : 0;
    }

    private void BumpBoxVersionLocked(string box)
    {
        lock (_versionLock)
        {
            _boxVersions[box] = (_boxVersions.TryGetValue(box, out var v) ? v : 0) + 1;
        }
    }

    private static bool EntriesEqual(List<MailEntry> a, List<MailEntry> b)
    {
        if (a.Count != b.Count) return false;
        var byId = new Dictionary<string, MailEntry>(StringComparer.Ordinal);
        foreach (var e in a) if (!byId.TryAdd(e.Id, e)) return a.SequenceEqual(b, new EntryComparer());
        foreach (var e in b)
            if (!byId.TryGetValue(e.Id, out var other) || !EntryEquals(other, e)) return false;
        return true;
    }

    private static bool VisibleEqual(List<MailEntry> a, List<MailEntry> b)
    {
        if (a.Count != b.Count) return false;
        var byId = new Dictionary<string, MailEntry>(StringComparer.Ordinal);
        foreach (var e in a) if (!byId.TryAdd(e.Id, e)) return false;
        foreach (var e in b)
        {
            if (!byId.TryGetValue(e.Id, out var other)) return false;
            if (other.Name != e.Name || other.Day != e.Day || other.Ts != e.Ts ||
                other.Size != e.Size || other.Modified != e.Modified) return false;
        }
        return true;
    }

    private static int CountAdded(List<MailEntry> oldEntries, List<MailEntry> newEntries)
    {
        var oldIds = new HashSet<string>(oldEntries.Select(e => e.Id), StringComparer.Ordinal);
        return newEntries.Count(e => !oldIds.Contains(e.Id));
    }

    private static bool EntryEquals(MailEntry a, MailEntry b) =>
        a.Id == b.Id && a.Name == b.Name && a.Day == b.Day && a.Ts == b.Ts &&
        a.Key == b.Key && a.Uid == b.Uid && a.Size == b.Size && a.Modified == b.Modified;

    private sealed class EntryComparer : IEqualityComparer<MailEntry>
    {
        public bool Equals(MailEntry? x, MailEntry? y) => x == null ? y == null : y != null && EntryEquals(x, y);
        public int GetHashCode(MailEntry obj) => HashCode.Combine(obj.Id, obj.Name, obj.Day, obj.Ts, obj.Key,
            obj.Uid, obj.Size, obj.Modified);
    }

    private static bool FolderRecordsEqual(List<MailFolderRecord> a, List<MailFolderRecord> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Box != b[i].Box || a[i].Name != b[i].Name ||
                a[i].Path != b[i].Path || a[i].Depth != b[i].Depth) return false;
        }
        return true;
    }

    private static MailFolderRecord CloneFolder(MailFolderRecord f) => new()
    {
        Box = f.Box,
        Name = f.Name,
        Path = f.Path,
        Depth = f.Depth,
    };

    private IReadOnlyList<MailFolderInfo> ReadFolders() => _index.Read(d => d.CustomFolders
        .Where(f => MailFolderIds.IsCustom(f.Box) && !string.IsNullOrWhiteSpace(f.Name))
        .Select(f => new MailFolderInfo(f.Box, f.Name, f.Path ?? "", f.Depth))
        .ToList());

    private void NotifyBoxSynced(string box, int added)
    {
        try { _boxSynced?.Invoke(box, added); }
        catch (Exception ex) { AppLog.Error("Mail: a box-synced handler failed.", ex); }
    }

    private void NotifyFoldersChanged(IReadOnlyList<MailFolderInfo> folders)
    {
        try { _foldersChanged?.Invoke(folders); }
        catch (Exception ex) { AppLog.Error("Mail: a folders-changed handler failed.", ex); }
    }

    private void NotifySyncCompleted()
    {
        if (_disposed) return;
        try { _syncCompleted?.Invoke(); }
        catch (Exception ex) { AppLog.Error("Mail: a sync-completed handler failed.", ex); }
    }

    // ---- helpers ---------------------------------------------------------

    private static Task<T> Local<T>(Func<T> read)
    {
        try { return Task.FromResult(read()); }
        catch (Exception ex) { return Task.FromException<T>(ex); }
    }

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
