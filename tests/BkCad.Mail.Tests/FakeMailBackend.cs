using System.Text;
using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

/// <summary>An in-memory mailbox server: folders of raw messages with UID tracking.</summary>
internal sealed class FakeMailBackend : IMailBackend
{
    internal sealed class Msg
    {
        public uint Uid;
        public byte[] Raw = Array.Empty<byte>();
        public DateTimeOffset Date;
        public string Key = "";
        public string Subject = "";
    }

    internal sealed class Box
    {
        public uint UidValidity = 1;
        public uint NextUid = 1;
        public List<Msg> Messages = new();
    }

    public readonly Dictionary<string, Box> Boxes = new(StringComparer.Ordinal);
    public readonly List<(string Box, uint Uid, long Offset, int Count)> ReadCalls = new();
    public readonly List<(string Box, int Size, string Key)> AppendCalls = new();
    public readonly List<byte[]> AppendedRaw = new();
    public readonly List<(string From, uint Uid, string To)> MoveCalls = new();
    public readonly List<string> SyncCalls = new();
    public readonly List<string> EnsureCalls = new();
    public readonly List<MailFolderInfo> Folders = new();
    public bool ReturnUidOnAppend = true;
    public Exception? SyncError;
    public bool Disposed;
    /// <summary>Mirrors the real backend: beyond this many fetched messages, only the newest by
    /// date carry an envelope (key and subject); the rest come back metadata-only.</summary>
    public int? EnvelopeBudget;
    /// <summary>Mirrors the real backend's recent-message window: when set, only the newest
    /// UIDs of a folder are listed and older known UIDs come back as removed.</summary>
    public int? RecentLimit;

    public Box EnsureBox(string box)
    {
        if (!Boxes.TryGetValue(box, out var b))
        {
            b = new Box();
            Boxes[box] = b;
        }
        return b;
    }

    public uint Seed(string box, DateTimeOffset date, string subject, string key, byte[]? raw = null)
    {
        var bx = EnsureBox(box);
        var uid = bx.NextUid++;
        raw ??= BuildRaw(subject, key);
        bx.Messages.Add(new Msg { Uid = uid, Raw = raw, Date = date, Key = key, Subject = subject });
        return uid;
    }

    public static byte[] BuildRaw(string subject, string messageId)
    {
        var text = "From: a@x.com\r\nTo: u@x.com\r\nSubject: " + subject +
                   "\r\nMessage-ID: " + messageId + "\r\n\r\nbody of " + subject + "\r\n";
        return Encoding.UTF8.GetBytes(text);
    }

    private string FolderOf(string box)
    {
        if (box == "inbox") return "INBOX";
        foreach (var f in Folders)
            if (f.Box == box) return f.Path;
        return box;
    }

    public MailFolderInfo AddFolder(string path, string? name = null, int depth = 0)
    {
        var info = new MailFolderInfo(MailFolderIds.ForPath(path), name ?? path, path, depth);
        Folders.Add(info);
        return info;
    }

    public Task<MailBoxDelta> SyncBoxAsync(string box, string? folder, uint uidValidity,
        IReadOnlyCollection<uint> knownUids, int maxCount, CancellationToken ct)
    {
        SyncCalls.Add(box);
        if (SyncError != null) throw SyncError;
        if (!Boxes.TryGetValue(box, out var bx)) return Task.FromResult(new MailBoxDelta { Missing = true });
        var path = FolderOf(box);
        var delta = new MailBoxDelta { Folder = path, UidValidity = bx.UidValidity };
        var reset = uidValidity != bx.UidValidity || !string.Equals(folder, path, StringComparison.Ordinal);
        delta.Reset = reset;
        var window = RecentLimit is { } limit
            ? MailRecentWindow.Pick(bx.Messages.Select(m => m.Uid).ToList(), limit)
            : null;
        var visible = window == null ? bx.Messages : bx.Messages.Where(m => window.Contains(m.Uid)).ToList();
        var wanted = new List<Msg>();
        if (reset)
        {
            wanted.AddRange(visible);
        }
        else
        {
            var known = new HashSet<uint>(knownUids);
            foreach (var m in visible)
                if (!known.Contains(m.Uid)) wanted.Add(m);
            foreach (var k in known)
                if (window != null ? !window.Contains(k) : !bx.Messages.Any(m => m.Uid == k)) delta.Removed.Add(k);
        }
        wanted.Sort((a, b) => a.Uid.CompareTo(b.Uid));
        if (maxCount > 0 && wanted.Count > maxCount)
        {
            delta.Remaining = wanted.Count - maxCount;
            wanted = wanted.GetRange(wanted.Count - maxCount, maxCount);
        }
        delta.Added.AddRange(wanted.Select(ToFetched));
        if (EnvelopeBudget is { } budget && delta.Added.Count > budget)
        {
            var newest = delta.Added.OrderByDescending(f => f.DateMs).Take(budget)
                .Select(f => f.Uid).ToHashSet();
            for (var i = 0; i < delta.Added.Count; i++)
            {
                var f = delta.Added[i];
                if (!newest.Contains(f.Uid))
                    delta.Added[i] = new MailFetched(f.Uid, "", f.Size, f.DateMs, "");
            }
        }
        return Task.FromResult(delta);
    }

    private static MailFetched ToFetched(Msg m) =>
        new(m.Uid, m.Key, m.Raw.Length, m.Date.ToUnixTimeMilliseconds(), m.Subject);

    public Task<byte[]> ReadAsync(string box, uint uid, long offset, int count, CancellationToken ct)
    {
        ReadCalls.Add((box, uid, offset, count));
        var m = Find(box, uid);
        var raw = m.Raw;
        if (offset >= raw.Length) return Task.FromResult(Array.Empty<byte>());
        var start = (int)offset;
        var len = (int)Math.Min(count, raw.Length - start);
        return Task.FromResult(raw[start..(start + len)]);
    }

    private Msg Find(string box, uint uid)
    {
        if (Boxes.TryGetValue(box, out var bx))
            foreach (var m in bx.Messages)
                if (m.Uid == uid) return m;
        throw MailBackendException.NotFound("The message is no longer on the mail server.");
    }

    public Task<uint> AppendAsync(string box, byte[] raw, DateTimeOffset date, string key, CancellationToken ct)
    {
        AppendCalls.Add((box, raw.Length, key));
        AppendedRaw.Add(raw);
        var bx = EnsureBox(box);
        var uid = bx.NextUid++;
        var (subject, messageId) = ParseHeaders(raw);
        bx.Messages.Add(new Msg
        {
            Uid = uid, Raw = raw, Date = date, Key = key.Length > 0 ? key : messageId, Subject = subject,
        });
        return Task.FromResult(ReturnUidOnAppend ? uid : 0u);
    }

    private static (string Subject, string Key) ParseHeaders(byte[] raw)
    {
        var text = Encoding.UTF8.GetString(raw);
        string Pick(string header)
        {
            foreach (var line in text.Split("\r\n"))
                if (line.StartsWith(header + ":", StringComparison.OrdinalIgnoreCase))
                    return line[(header.Length + 1)..].Trim();
            return "";
        }
        return (Pick("Subject"), Pick("Message-ID"));
    }

    public Task<uint> MoveAsync(string fromBox, uint uid, string toBox, CancellationToken ct)
    {
        MoveCalls.Add((fromBox, uid, toBox));
        if (!Boxes.TryGetValue(fromBox, out var fb))
            throw MailBackendException.NotFound("The message is no longer on the mail server.");
        var m = fb.Messages.FirstOrDefault(x => x.Uid == uid)
                ?? throw MailBackendException.NotFound("The message is no longer on the mail server.");
        fb.Messages.Remove(m);
        var tb = EnsureBox(toBox);
        m.Uid = tb.NextUid++;
        tb.Messages.Add(m);
        return Task.FromResult(m.Uid);
    }

    public Task<IReadOnlyList<MailFolderInfo>> ListFoldersAsync(CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<MailFolderInfo>>(Folders.ToArray());
    }

    public Task<string> EnsureFolderAsync(string box, CancellationToken ct)
    {
        EnsureCalls.Add(box);
        // A custom folder is named by the server; the app can file mail into
        // one that exists but cannot invent one.
        if (MailFolderIds.IsCustom(box) && !Folders.Any(f => f.Box == box))
            throw new MailBackendException("The folder cannot be created.");
        EnsureBox(box);
        return Task.FromResult(FolderOf(box));
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
