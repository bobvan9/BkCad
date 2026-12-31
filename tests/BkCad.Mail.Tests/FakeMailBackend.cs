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
        /// <summary>The server's flags, which every computer sees.</summary>
        public bool Seen;
        public bool Starred;
        public bool Answered;

        public bool Flag(MailFlag flag) => flag switch
        {
            MailFlag.Starred => Starred,
            MailFlag.Answered => Answered,
            _ => Seen,
        };

        public void Flag(MailFlag flag, bool on)
        {
            switch (flag)
            {
                case MailFlag.Starred: Starred = on; break;
                case MailFlag.Answered: Answered = on; break;
                default: Seen = on; break;
            }
        }
    }

    internal sealed class Box
    {
        public uint UidValidity = 1;
        public uint NextUid = 1;
        public List<Msg> Messages = new();
    }

    public readonly Dictionary<string, Box> Boxes = new(StringComparer.Ordinal);
    public readonly List<(string Box, uint Uid)> DownloadCalls = new();
    public readonly List<(string Box, int Size, string Key)> AppendCalls = new();
    public readonly List<byte[]> AppendedRaw = new();
    public readonly List<(string From, uint Uid, string To)> MoveCalls = new();
    public readonly List<string> SyncCalls = new();
    public readonly List<string> EnsureCalls = new();
    public readonly List<(string Box, uint Uid, bool Seen)> SeenCalls = new();
    public readonly List<MailFolderInfo> Folders = new();
    public bool ReturnUidOnAppend = true;
    public Exception? SyncError;
    public Exception? DownloadError;
    public Exception? FoldersError;
    public int FolderListCalls;
    public bool Disposed;
    /// <summary>Mirrors the real backend: beyond this many fetched messages, only the newest by
    /// date carry an envelope (key and subject); the rest come back metadata-only.</summary>
    public int? EnvelopeBudget;
    /// <summary>How many of the newest UIDs the first sync of a folder downloads;
    /// null means every message in the folder.</summary>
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

    public Task<MailBoxDelta> SyncBoxAsync(string box, string? folder, uint uidValidity, bool initialized,
        uint highWaterUid, IReadOnlyCollection<uint> knownUids, CancellationToken ct)
    {
        SyncCalls.Add(box);
        if (SyncError != null) throw SyncError;
        if (!Boxes.TryGetValue(box, out var bx)) return Task.FromResult(new MailBoxDelta { Missing = true });
        var path = FolderOf(box);
        var delta = new MailBoxDelta { Folder = path, UidValidity = bx.UidValidity };
        var reset = !initialized || uidValidity != bx.UidValidity || !string.Equals(folder, path, StringComparison.Ordinal);
        delta.Reset = reset;
        uint maxUid = 0;
        foreach (var m in bx.Messages) if (m.Uid > maxUid) maxUid = m.Uid;
        var wanted = new List<Msg>();
        if (reset)
        {
            var window = RecentLimit is { } limit
                ? MailRecentWindow.Pick(bx.Messages.Select(m => m.Uid).ToList(), limit)
                : null;
            foreach (var m in bx.Messages)
                if (window == null || window.Contains(m.Uid)) wanted.Add(m);
            delta.HighWaterUid = maxUid;
        }
        else
        {
            var known = new HashSet<uint>();
            foreach (var k in knownUids) if (k != 0) known.Add(k);
            foreach (var m in bx.Messages)
                if (m.Uid > highWaterUid && !known.Contains(m.Uid)) wanted.Add(m);
            foreach (var k in known)
                if (!bx.Messages.Any(m => m.Uid == k)) delta.Removed.Add(k);
            delta.Removed.Sort();
            delta.HighWaterUid = Math.Max(highWaterUid, maxUid);
        }
        wanted.Sort((a, b) => a.Uid.CompareTo(b.Uid));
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

    public Task DownloadAsync(string box, uint uid, Stream destination, CancellationToken ct)
    {
        DownloadCalls.Add((box, uid));
        if (DownloadError != null) throw DownloadError;
        var m = Find(box, uid);
        if (!destination.CanSeek) throw new ArgumentException("The destination must be seekable.", nameof(destination));
        destination.Position = 0;
        destination.SetLength(0);
        destination.Write(m.Raw, 0, m.Raw.Length);
        return Task.CompletedTask;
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
        FolderListCalls++;
        if (FoldersError != null) throw FoldersError;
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

    public Task SetFlagAsync(string box, uint uid, MailFlag flag, bool on, CancellationToken ct)
    {
        SeenCalls.Add((box, uid, on));
        Find(box, uid).Flag(flag, on);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<uint>> UidsWithFlagAsync(string box, MailFlag flag, CancellationToken ct)
    {
        var uids = new List<uint>();
        if (Boxes.TryGetValue(box, out var bx))
            foreach (var m in bx.Messages)
                if (m.Flag(flag)) uids.Add(m.Uid);
        return Task.FromResult<IReadOnlyCollection<uint>>(uids);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
