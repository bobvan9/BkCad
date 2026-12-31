// The IMAP side of the mailbox: a small pool of signed-in ImapClient
// connections, server folder resolution (by special-use attribute, then by
// well-known name), delta sync by UID, and the individual operations the
// virtual file system needs. Settings checks live here too.

using System.Collections.Concurrent;
using BkCad.Editor;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;

namespace BkCad.App.Mail;

internal sealed class ImapMailBackend : IMailBackend
{
    private const int Slots = 6;
    private const int FetchBatch = 200;
    private const int MetaBatch = 1000;
    private const int EnvelopeBudget = 200;
    private const int MaxFolderDepth = 4;
    private const int TimeoutMs = 30000;

    private static readonly Dictionary<string, string[]> CreateNames = new(StringComparer.Ordinal)
    {
        ["sent"] = new[] { "Sent", "Sent Items" },
        ["trash"] = new[] { "Trash", "Deleted Items" },
        ["snoozed"] = new[] { "Snoozed" },
    };

    private static readonly string[] SentNames = { "Sent", "Sent Items", "Sent Messages", "Sent Mail", "已发送", "已发送邮件" };
    private static readonly string[] TrashNames = { "Trash", "Deleted Items", "Deleted Messages", "Deleted", "已删除", "已删除邮件", "垃圾箱", "废纸篓" };
    private static readonly string[] SnoozedNames = { "Snoozed" };

    private readonly MailAccount _account;
    private readonly int _recentLimit;
    private readonly SemaphoreSlim _slots = new(Slots, Slots);
    private readonly ConcurrentBag<Conn> _idle = new();
    private readonly object _mapLock = new();
    private Dictionary<string, string>? _folderMap;
    private IReadOnlyList<MailFolderInfo> _customFolders = Array.Empty<MailFolderInfo>();
    private bool _disposed;

    private sealed class Conn
    {
        public ImapClient Client = null!;
        public IMailFolder? Selected;
    }

    internal sealed record FolderInfo(string Path, string Name, int Depth, FolderAttributes Attrs);

    public ImapMailBackend(MailAccount account, int recentLimit = MailStorageSettings.DefaultRecentCount)
    {
        _account = account;
        _recentLimit = Math.Clamp(recentLimit, MailStorageSettings.MinRecentCount, MailStorageSettings.MaxRecentCount);
    }

    // ---- public surface -------------------------------------------------

    public Task<MailBoxDelta> SyncBoxAsync(string box, string? folder, uint uidValidity, bool initialized,
        uint highWaterUid, IReadOnlyCollection<uint> knownUids, CancellationToken ct)
    {
        return RunAsync(async conn =>
        {
            try
            {
                var path = await FolderPathAsync(conn.Client, box, create: false, ct).ConfigureAwait(false);
                if (path == null) return new MailBoxDelta { Missing = true };
                var f = await OpenFolderAsync(conn, path, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
                var validity = f.UidValidity;
                var all = await f.SearchAsync(SearchQuery.All, ct).ConfigureAwait(false);
                var delta = new MailBoxDelta { Folder = path, UidValidity = validity };
                var reset = !initialized || validity != uidValidity || !string.Equals(folder, path, StringComparison.Ordinal);
                delta.Reset = reset;
                var serverUids = new HashSet<uint>();
                uint maxUid = 0;
                foreach (var u in all)
                {
                    serverUids.Add(u.Id);
                    if (u.Id > maxUid) maxUid = u.Id;
                }
                var wanted = new List<uint>();
                if (reset)
                {
                    // The first sync only downloads the newest configured messages;
                    // older ones stay on the server untouched.
                    wanted.AddRange(MailRecentWindow.Pick(serverUids, _recentLimit));
                    wanted.Sort();
                    delta.HighWaterUid = maxUid;
                }
                else
                {
                    var known = new HashSet<uint>();
                    foreach (var k in knownUids) if (k != 0) known.Add(k);
                    foreach (var u in serverUids)
                        if (u > highWaterUid && !known.Contains(u)) wanted.Add(u);
                    wanted.Sort();
                    foreach (var k in known)
                        if (!serverUids.Contains(k)) delta.Removed.Add(k);
                    delta.Removed.Sort();
                    // Anything already at or below the watermark has been handled,
                    // including messages deleted locally by the size limit.
                    delta.HighWaterUid = Math.Max(highWaterUid, maxUid);
                }
                if (wanted.Count == 0) return delta;
                // Headers are what cost on a big fetch: the server answers an
                // ENVELOPE fetch for 200 messages in about 3 s and throttles
                // past a few thousand, while UID, date and size come back for
                // 1000 messages in ~55 ms. When a sync brings in more than
                // EnvelopeBudget messages at once, only the newest
                // EnvelopeBudget get their envelope -- the ones the first pages
                // show -- the rest are listed with their date and size.
                if (wanted.Count <= EnvelopeBudget)
                {
                    delta.Added.AddRange(await DescribeWithEnvelopesAsync(f, wanted, ct).ConfigureAwait(false));
                    return delta;
                }
                var metas = await DescribeMetaAsync(f, wanted, ct).ConfigureAwait(false);
                if (metas.Count == 0) return delta;
                metas.Sort((a, b) => a.Uid.CompareTo(b.Uid));
                var newest = metas.OrderByDescending(m => m.Date ?? DateTimeOffset.MinValue)
                    .Take(EnvelopeBudget).Select(m => new UniqueId(m.Uid)).ToList();
                var envelopes = new Dictionary<uint, IMessageSummary>();
                for (var i = 0; i < newest.Count; i += FetchBatch)
                {
                    var batch = newest.Skip(i).Take(FetchBatch).ToList();
                    var summaries = await f.FetchAsync(batch,
                        MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, ct).ConfigureAwait(false);
                    foreach (var s in summaries) envelopes[s.UniqueId.Id] = s;
                }
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                foreach (var m in metas)
                {
                    envelopes.TryGetValue(m.Uid, out var s);
                    var date = m.Date ?? s?.Envelope?.Date;
                    var ms = date?.ToUnixTimeMilliseconds() ?? now;
                    delta.Added.Add(new MailFetched(m.Uid, MailUuid.MessageKey(s?.Envelope?.MessageId),
                        m.Size, ms, MailText.RepairLatin1Gbk(s?.Envelope?.Subject ?? "")));
                }
                return delta;
            }
            catch (FolderNotFoundException)
            {
                InvalidateFolderMap();
                return new MailBoxDelta { Missing = true };
            }
        }, ct);
    }

    private static async Task<List<MailFetched>> DescribeWithEnvelopesAsync(IMailFolder f, List<uint> wanted, CancellationToken ct)
    {
        var added = new List<MailFetched>();
        for (var i = 0; i < wanted.Count; i += FetchBatch)
        {
            var batch = wanted.Skip(i).Take(FetchBatch).Select(u => new UniqueId(u)).ToList();
            var summaries = await f.FetchAsync(batch,
                MessageSummaryItems.UniqueId | MessageSummaryItems.InternalDate |
                MessageSummaryItems.Size | MessageSummaryItems.Envelope, ct).ConfigureAwait(false);
            var byUid = new Dictionary<uint, IMessageSummary>();
            foreach (var s in summaries) byUid[s.UniqueId.Id] = s;
            foreach (var u in batch)
            {
                if (!byUid.TryGetValue(u.Id, out var s)) continue;
                var date = s.InternalDate ?? s.Envelope?.Date;
                var ms = date?.ToUnixTimeMilliseconds() ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                added.Add(new MailFetched(u.Id, MailUuid.MessageKey(s.Envelope?.MessageId),
                    (long)(s.Size ?? 0), ms, MailText.RepairLatin1Gbk(s.Envelope?.Subject ?? "")));
            }
        }
        return added;
    }

    private static async Task<List<(uint Uid, DateTimeOffset? Date, long Size)>> DescribeMetaAsync(
        IMailFolder f, List<uint> wanted, CancellationToken ct)
    {
        var metas = new List<(uint Uid, DateTimeOffset? Date, long Size)>();
        for (var i = 0; i < wanted.Count; i += MetaBatch)
        {
            var batch = wanted.Skip(i).Take(MetaBatch).Select(u => new UniqueId(u)).ToList();
            var summaries = await f.FetchAsync(batch,
                MessageSummaryItems.UniqueId | MessageSummaryItems.InternalDate |
                MessageSummaryItems.Size, ct).ConfigureAwait(false);
            foreach (var s in summaries) metas.Add((s.UniqueId.Id, s.InternalDate, (long)(s.Size ?? 0)));
        }
        return metas;
    }

    public Task DownloadAsync(string box, uint uid, Stream destination, CancellationToken ct)
    {
        if (!destination.CanSeek)
            throw new ArgumentException("The download destination must be seekable.", nameof(destination));
        return RunAsync(async conn =>
        {
            try
            {
                // RunAsync retries a transient failure once, so every attempt
                // starts the destination over instead of appending to a partial copy.
                destination.Position = 0;
                destination.SetLength(0);
                var path = await FolderPathAsync(conn.Client, box, create: false, ct).ConfigureAwait(false)
                    ?? throw MailBackendException.NotFound("The message's folder does not exist.");
                var f = await OpenFolderAsync(conn, path, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
                using var stream = await f.GetStreamAsync(new UniqueId(uid), ct).ConfigureAwait(false);
                await stream.CopyToAsync(destination, 81920, ct).ConfigureAwait(false);
                return true;
            }
            catch (FolderNotFoundException)
            {
                InvalidateFolderMap();
                throw MailBackendException.NotFound("The message's folder does not exist.");
            }
            catch (MessageNotFoundException ex)
            {
                throw MailBackendException.NotFound("The message is no longer on the mail server.", ex);
            }
            catch (ImapCommandException ex) when (ex.Response == ImapCommandResponse.No)
            {
                throw MailBackendException.NotFound("The message is no longer on the mail server.", ex);
            }
        }, ct);
    }

    public Task<uint> AppendAsync(string box, byte[] raw, DateTimeOffset date, string key, CancellationToken ct)
    {
        return RunAsync(async conn =>
        {
            MimeMessage mime;
            try
            {
                mime = MimeMessage.Load(new MemoryStream(raw));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new MailBackendException("The message could not be prepared for the mail server.", "invalid_message", ex);
            }
            var path = await FolderPathAsync(conn.Client, box, create: true, ct).ConfigureAwait(false)
                ?? throw new MailBackendException("The destination folder could not be created.");
            var folder = conn.Client.GetFolder(path);
            var uid = await folder.AppendAsync(mime, MessageFlags.Seen, date, ct).ConfigureAwait(false);
            if (uid is { IsValid: true } u) return u.Id;
            if (!string.IsNullOrEmpty(key))
            {
                try
                {
                    var f = await OpenFolderAsync(conn, path, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
                    var found = await f.SearchAsync(SearchQuery.HeaderContains("Message-ID", key), ct).ConfigureAwait(false);
                    uint last = 0;
                    foreach (var id in found) if (id.Id > last) last = id.Id;
                    if (last != 0) return last;
                }
                catch (Exception ex) when (ex is ImapCommandException or FolderNotFoundException)
                {
                    AppLog.Warn($"Mail: could not search folder '{path}' for an existing message.", ex);
                }
            }
            return 0u;
        }, ct);
    }

    public Task<uint> MoveAsync(string fromBox, uint uid, string toBox, CancellationToken ct)
    {
        return RunAsync(async conn =>
        {
            try
            {
                var fromPath = await FolderPathAsync(conn.Client, fromBox, create: false, ct).ConfigureAwait(false)
                    ?? throw MailBackendException.NotFound("The message's folder does not exist.");
                var toPath = await FolderPathAsync(conn.Client, toBox, create: true, ct).ConfigureAwait(false)
                    ?? throw new MailBackendException("The destination folder could not be created.");
                if (string.Equals(fromPath, toPath, StringComparison.Ordinal)) return uid;
                var from = await OpenFolderAsync(conn, fromPath, FolderAccess.ReadWrite, ct).ConfigureAwait(false);
                var to = conn.Client.GetFolder(toPath);
                var result = await from.MoveToAsync(new UniqueId(uid), to, ct).ConfigureAwait(false);
                return result is { IsValid: true } r ? r.Id : 0u;
            }
            catch (FolderNotFoundException)
            {
                InvalidateFolderMap();
                throw MailBackendException.NotFound("The folder does not exist.");
            }
            catch (MessageNotFoundException ex)
            {
                throw MailBackendException.NotFound("The message is no longer on the mail server.", ex);
            }
        }, ct);
    }

    public Task<IReadOnlyList<MailFolderInfo>> ListFoldersAsync(CancellationToken ct)
    {
        return RunAsync<IReadOnlyList<MailFolderInfo>>(async conn =>
        {
            await RebuildFolderMapAsync(conn.Client, ct).ConfigureAwait(false);
            lock (_mapLock) return _customFolders;
        }, ct);
    }

    public Task<string> EnsureFolderAsync(string box, CancellationToken ct)
    {
        return RunAsync(async conn =>
            (await FolderPathAsync(conn.Client, box, create: true, ct).ConfigureAwait(false))!, ct);
    }

    private static MessageFlags ToMessageFlags(MailFlag flag) => flag switch
    {
        MailFlag.Seen => MessageFlags.Seen,
        MailFlag.Starred => MessageFlags.Flagged,
        MailFlag.Answered => MessageFlags.Answered,
        _ => MessageFlags.Seen,
    };

    private static SearchQuery ToSearchQuery(MailFlag flag) => flag switch
    {
        MailFlag.Seen => SearchQuery.Seen,
        MailFlag.Starred => SearchQuery.Flagged,
        MailFlag.Answered => SearchQuery.Answered,
        _ => SearchQuery.Seen,
    };

    public Task SetFlagAsync(string box, uint uid, MailFlag flag, bool on, CancellationToken ct)
    {
        return RunAsync(async conn =>
        {
            try
            {
                var path = await FolderPathAsync(conn.Client, box, create: false, ct).ConfigureAwait(false)
                    ?? throw MailBackendException.NotFound("The message's folder does not exist.");
                var folder = await OpenFolderAsync(conn, path, FolderAccess.ReadWrite, ct).ConfigureAwait(false);
                var ids = new List<UniqueId> { new(uid) };
                var messageFlag = ToMessageFlags(flag);
                // Silent: the flag is set for the account, not to teach this
                // client's own cache something it already knows.
                if (on) await folder.AddFlagsAsync(ids, messageFlag, true, ct).ConfigureAwait(false);
                else await folder.RemoveFlagsAsync(ids, messageFlag, true, ct).ConfigureAwait(false);
                return true;
            }
            catch (FolderNotFoundException)
            {
                InvalidateFolderMap();
                throw MailBackendException.NotFound("The message's folder does not exist.");
            }
            catch (MessageNotFoundException ex)
            {
                throw MailBackendException.NotFound("The message is no longer on the mail server.", ex);
            }
        }, ct);
    }

    public Task<IReadOnlyCollection<uint>> UidsWithFlagAsync(string box, MailFlag flag, CancellationToken ct)
    {
        return RunAsync<IReadOnlyCollection<uint>>(async conn =>
        {
            try
            {
                var path = await FolderPathAsync(conn.Client, box, create: false, ct).ConfigureAwait(false);
                if (path == null) return Array.Empty<uint>();
                var folder = await OpenFolderAsync(conn, path, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
                var found = await folder.SearchAsync(ToSearchQuery(flag), ct).ConfigureAwait(false);
                var uids = new List<uint>(found.Count);
                foreach (var id in found) if (id.IsValid) uids.Add(id.Id);
                return uids;
            }
            catch (FolderNotFoundException)
            {
                InvalidateFolderMap();
                return Array.Empty<uint>();
            }
            catch (Exception ex) when (ex is ImapCommandException or FolderNotOpenException)
            {
                // A server that will not answer SEEN/FLAGGED/ANSWERED leaves the
                // local flags in charge.
                AppLog.Warn($"Mail: the server would not list {flag} messages in '{box}'.", ex);
                return Array.Empty<uint>();
            }
        }, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        while (_idle.TryTake(out var conn))
        {
            try
            {
                if (conn.Client.IsConnected)
                    await conn.Client.DisconnectAsync(true, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Mail: IMAP connection could not be disconnected cleanly during dispose.", ex);
            }
            conn.Client.Dispose();
        }
    }

    // ---- settings check -------------------------------------------------

    /// <summary>Signs in to the account's IMAP server (and SMTP when configured); throws on failure.</summary>
    public static async Task VerifyAsync(MailAccount account, CancellationToken ct)
    {
        using (var imap = new ImapClient { Timeout = 20000 })
        {
            await imap.ConnectAsync(account.ImapHost, account.ImapPort, MailErrors.SocketOptions(account.ImapSecurity), ct).ConfigureAwait(false);
            await IdentifyQuietAsync(imap, ct).ConfigureAwait(false);
            try
            {
                await imap.AuthenticateAsync(account.EffectiveUsername, account.Password, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (MailErrors.IsAuthFailure(ex))
            {
                throw new MailBackendException(Loc.T("The incoming (IMAP) server did not accept the user name or password."), null, ex);
            }
            await imap.DisconnectAsync(true, ct).ConfigureAwait(false);
        }
        if (string.IsNullOrWhiteSpace(account.SmtpHost)) return;
        using var smtp = new MailKit.Net.Smtp.SmtpClient { Timeout = 20000 };
        await smtp.ConnectAsync(account.SmtpHost, account.SmtpPort, MailErrors.SocketOptions(account.SmtpSecurity), ct).ConfigureAwait(false);
        try
        {
            await smtp.AuthenticateAsync(account.EffectiveUsername, account.Password, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (MailErrors.IsAuthFailure(ex))
        {
            throw new MailBackendException(Loc.T("The outgoing (SMTP) server did not accept the user name or password."), null, ex);
        }
        await smtp.DisconnectAsync(true, ct).ConfigureAwait(false);
    }

    // ---- connection pool ------------------------------------------------

    private async Task<T> RunAsync<T>(Func<Conn, Task<T>> action, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var attempt = 0;
        while (true)
        {
            await _slots.WaitAsync(ct).ConfigureAwait(false);
            Conn? conn = null;
            var healthy = false;
            try
            {
                conn = await BorrowAsync(ct).ConfigureAwait(false);
                var result = await action(conn).ConfigureAwait(false);
                healthy = true;
                return result;
            }
            catch (Exception ex) when (attempt == 0 && MailErrors.IsTransient(ex, ct))
            {
                attempt++;
            }
            catch (Exception ex)
            {
                if (ex is MailBackendException) throw;
                if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
                throw new MailBackendException(MailErrors.Describe(ex), null, ex);
            }
            finally
            {
                if (conn != null)
                {
                    if (healthy) _idle.Add(conn);
                    else Drop(conn);
                }
                _slots.Release();
            }
        }
    }

    private async Task<Conn> BorrowAsync(CancellationToken ct)
    {
        while (_idle.TryTake(out var idle))
        {
            if (idle.Client.IsConnected) return idle;
            Drop(idle);
        }
        var client = new ImapClient { Timeout = TimeoutMs };
        var conn = new Conn { Client = client };
        try
        {
            await client.ConnectAsync(_account.ImapHost, _account.ImapPort,
                MailErrors.SocketOptions(_account.ImapSecurity), ct).ConfigureAwait(false);
            await IdentifyQuietAsync(client, ct).ConfigureAwait(false);
            await client.AuthenticateAsync(_account.EffectiveUsername, _account.Password, ct).ConfigureAwait(false);
            return conn;
        }
        catch
        {
            Drop(conn);
            throw;
        }
    }

    private static void Drop(Conn conn)
    {
        try
        {
            conn.Client.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: IMAP client could not be disposed.", ex);
        }
    }

    private static async Task IdentifyQuietAsync(ImapClient client, CancellationToken ct)
    {
        if (!client.Capabilities.HasFlag(ImapCapabilities.Id)) return;
        try
        {
            await client.IdentifyAsync(new ImapImplementation { Name = "BkCad", Version = AppInfo.VersionText }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            AppLog.Warn("Mail: IMAP ID command was not accepted; continuing without it.", ex);
        }
    }

    // ---- folders --------------------------------------------------------

    private void InvalidateFolderMap()
    {
        lock (_mapLock)
        {
            _folderMap = null;
            _customFolders = Array.Empty<MailFolderInfo>();
        }
    }

    private async Task<string?> FolderPathAsync(ImapClient client, string box, bool create, CancellationToken ct)
    {
        if (box == "inbox") return client.Inbox.FullName;
        string? path;
        bool haveMap;
        lock (_mapLock)
        {
            haveMap = _folderMap != null;
            path = haveMap && _folderMap!.TryGetValue(box, out var p) ? p : null;
        }
        if (path != null) return path;
        if (!haveMap || create)
        {
            await RebuildFolderMapAsync(client, ct).ConfigureAwait(false);
            lock (_mapLock) path = _folderMap != null && _folderMap.TryGetValue(box, out var p2) ? p2 : null;
            if (path != null) return path;
        }
        if (!create) return null;
        return await CreateFolderAsync(client, box, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Walks the folder tree breadth-first. A folder is only treated as a leaf
    /// when the server explicitly says \HasNoChildren: servers without the
    /// CHILDREN capability omit both child attributes even for parents.
    /// </summary>
    internal static async Task<List<FolderInfo>> WalkFolderTreeAsync<T>(
        IEnumerable<T> roots,
        Func<T, (string Path, string Name, FolderAttributes Attributes)> describe,
        Func<T, CancellationToken, Task<IList<T>>> getChildren,
        int maxDepth,
        CancellationToken ct)
    {
        var folders = new List<FolderInfo>();
        var queue = new Queue<(T Node, int Depth)>();
        foreach (var root in roots) queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            var (node, depth) = queue.Dequeue();
            if (depth >= maxDepth) continue;
            var children = await getChildren(node, ct).ConfigureAwait(false);
            foreach (var child in children)
            {
                var (path, name, attrs) = describe(child);
                if ((attrs & FolderAttributes.NonExistent) != 0) continue;
                folders.Add(new FolderInfo(path, name, depth, attrs));
                if ((attrs & FolderAttributes.HasNoChildren) == 0)
                    queue.Enqueue((child, depth + 1));
            }
        }
        return folders;
    }

    private async Task RebuildFolderMapAsync(ImapClient client, CancellationToken ct)
    {
        var roots = new List<IMailFolder>();
        foreach (var ns in client.PersonalNamespaces)
        {
            try
            {
                roots.Add(client.GetFolder(ns));
            }
            catch (Exception ex) when (ex is FolderNotFoundException or ImapCommandException)
            {
                AppLog.Warn($"Mail: IMAP namespace '{ns}' could not be opened; skipping it.", ex);
            }
        }
        async Task<IList<IMailFolder>> ListChildrenAsync(IMailFolder folder, CancellationToken token)
        {
            try
            {
                return await folder.GetSubfoldersAsync(false, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ImapCommandException or FolderNotFoundException)
            {
                AppLog.Warn($"Mail: subfolders of '{folder.FullName}' could not be listed.", ex);
                return Array.Empty<IMailFolder>();
            }
        }
        var folders = await WalkFolderTreeAsync(roots,
            f => (f.FullName, f.Name, f.Attributes), ListChildrenAsync, MaxFolderDepth, ct).ConfigureAwait(false);

        bool Named(FolderInfo f, string[] names) =>
            names.Any(n => string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(f.Path, n, StringComparison.OrdinalIgnoreCase));

        string? Pick(Func<FolderInfo, bool> match) =>
            folders.Where(match)
                .OrderBy(f => f.Depth)
                .ThenBy(f => f.Path, StringComparer.Ordinal)
                .Select(f => f.Path)
                .FirstOrDefault();

        var picked = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["inbox"] = null,
            ["sent"] = Pick(f => (f.Attrs & FolderAttributes.Sent) != 0) ?? Pick(f => Named(f, SentNames)),
            ["trash"] = Pick(f => (f.Attrs & FolderAttributes.Trash) != 0) ?? Pick(f => Named(f, TrashNames)),
            ["snoozed"] = Pick(f => Named(f, SnoozedNames)),
        };
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in picked)
            if (kv.Value != null) map[kv.Key] = kv.Value;
        // Every other real folder is a custom folder the user made; virtual
        // cross-folder views (All, Flagged, Important) are not listed.
        var claimed = new HashSet<string>(map.Values, StringComparer.Ordinal);
        var inboxPath = client.Inbox.FullName;
        const FolderAttributes virtualViews =
            FolderAttributes.All | FolderAttributes.Flagged | FolderAttributes.Important;
        var custom = new List<MailFolderInfo>();
        foreach (var f in folders)
        {
            if (claimed.Contains(f.Path)) continue;
            if (string.Equals(f.Path, inboxPath, StringComparison.OrdinalIgnoreCase)) continue;
            if ((f.Attrs & virtualViews) != 0) continue;
            custom.Add(new MailFolderInfo(MailFolderIds.ForPath(f.Path), f.Name, f.Path, f.Depth));
        }
        custom.Sort((a, b) =>
        {
            var byPath = StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
            return byPath != 0 ? byPath : StringComparer.Ordinal.Compare(a.Path, b.Path);
        });
        // Custom folder ids resolve to their server paths for listing, moving
        // and appending, the same way the built-in ids do.
        foreach (var c in custom) map[c.Box] = c.Path;
        lock (_mapLock)
        {
            _folderMap = map;
            _customFolders = custom;
        }
    }

    private async Task<string> CreateFolderAsync(ImapClient client, string box, CancellationToken ct)
    {
        if (!CreateNames.TryGetValue(box, out var names))
            throw new MailBackendException("The folder cannot be created.");
        if (client.PersonalNamespaces.Count == 0)
            throw new MailBackendException("The mail server did not report where folders can be created.");
        var root = client.GetFolder(client.PersonalNamespaces[0]);
        Exception? last = null;
        foreach (var name in names)
        {
            try
            {
                var created = await root.CreateAsync(name, true, ct).ConfigureAwait(false);
                lock (_mapLock)
                {
                    _folderMap ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    _folderMap[box] = created.FullName;
                }
                return created.FullName;
            }
            catch (ImapCommandException ex)
            {
                last = ex;
            }
        }
        throw new MailBackendException(MailErrors.Describe(last!), null, last);
    }

    private async Task<IMailFolder> OpenFolderAsync(Conn conn, string path, FolderAccess access, CancellationToken ct)
    {
        IMailFolder folder;
        if (conn.Selected != null && string.Equals(conn.Selected.FullName, path, StringComparison.Ordinal))
        {
            folder = conn.Selected;
            if (folder.IsOpen)
            {
                if (access == FolderAccess.ReadOnly || folder.Access == FolderAccess.ReadWrite) return folder;
                await folder.CloseAsync(false, ct).ConfigureAwait(false);
            }
        }
        else
        {
            if (conn.Selected != null && conn.Selected.IsOpen)
            {
                try
                {
                    await conn.Selected.CloseAsync(false, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is ImapCommandException or FolderNotOpenException or ServiceNotConnectedException)
                {
                    AppLog.Warn("Mail: previously selected folder could not be closed cleanly before switching.", ex);
                }
            }
            conn.Selected = null;
            folder = conn.Client.GetFolder(path);
        }
        try
        {
            await folder.OpenAsync(access, ct).ConfigureAwait(false);
        }
        catch (FolderNotFoundException)
        {
            conn.Selected = null;
            InvalidateFolderMap();
            throw;
        }
        conn.Selected = folder;
        return folder;
    }
}
