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
    public readonly List<(string Box, uint Uid)> DeleteCalls = new();
    public readonly List<string> SyncCalls = new();
    public readonly List<string> EnsureCalls = new();
    public bool ReturnUidOnAppend = true;
    public Exception? SyncError;
    public bool Disposed;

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

    private static string FolderOf(string box) => box == "inbox" ? "INBOX" : box;

    public Task<MailBoxDelta> SyncBoxAsync(string box, string? folder, uint uidValidity,
        IReadOnlyCollection<uint> knownUids, CancellationToken ct)
    {
        SyncCalls.Add(box);
        if (SyncError != null) throw SyncError;
        if (!Boxes.TryGetValue(box, out var bx)) return Task.FromResult(new MailBoxDelta { Missing = true });
        var path = FolderOf(box);
        var delta = new MailBoxDelta { Folder = path, UidValidity = bx.UidValidity };
        var reset = uidValidity != bx.UidValidity || !string.Equals(folder, path, StringComparison.Ordinal);
        delta.Reset = reset;
        if (reset)
        {
            foreach (var m in bx.Messages) delta.Added.Add(ToFetched(m));
        }
        else
        {
            var known = new HashSet<uint>(knownUids);
            foreach (var m in bx.Messages)
                if (!known.Contains(m.Uid)) delta.Added.Add(ToFetched(m));
            foreach (var k in known)
                if (!bx.Messages.Any(m => m.Uid == k)) delta.Removed.Add(k);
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

    public Task DeleteAsync(string box, uint uid, CancellationToken ct)
    {
        DeleteCalls.Add((box, uid));
        if (!Boxes.TryGetValue(box, out var bx))
            throw MailBackendException.NotFound("The message is no longer on the mail server.");
        var m = bx.Messages.FirstOrDefault(x => x.Uid == uid)
                ?? throw MailBackendException.NotFound("The message is no longer on the mail server.");
        bx.Messages.Remove(m);
        return Task.FromResult(true);
    }

    public Task<string> EnsureFolderAsync(string box, CancellationToken ct)
    {
        EnsureCalls.Add(box);
        EnsureBox(box);
        return Task.FromResult(FolderOf(box));
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
