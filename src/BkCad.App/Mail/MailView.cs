// Builds the reader's slim copy of a message: the original top-level header
// block, the text/HTML body, referenced inline parts and small calendar
// parts, with every other leaf replaced by an empty part carrying its leaf
// index and original decoded size. Attachment bytes stay in the cached .eml
// and are decoded only when the reader asks for one part.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;

namespace BkCad.App.Mail;

internal static class MailView
{
    private const int MaxHeadBytes = 8 * 1024 * 1024;
    private const long MaxCalendarBytes = 2 * 1024 * 1024;
    private const long MaxInlineBytes = 1024 * 1024;
    private const string PartHeader = "X-BkCad-Part";
    private const string SizeHeader = "X-BkCad-Size";

    private static readonly Regex CidReference = new(@"cid:([^\s""'<>)]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Full bytes of one attachment (or embedded message) from the cached .eml,
    /// addressed by its depth-first leaf index in the same tree the slim copy
    /// was built from.
    /// </summary>
    public static byte[] ReadPart(string path, int part, CancellationToken ct)
    {
        using var fs = OpenRead(path);
        var message = MimeMessage.Load(ParserOptions.Default, fs, true, ct);
        var entity = LeafAt(message.Body, part);
        if (entity == null) throw new InvalidOperationException("No such message part.");
        ct.ThrowIfCancellationRequested();
        switch (entity)
        {
            case MimePart mime:
            {
                using var output = new MemoryStream();
                var content = mime.Content;
                if (content != null)
                {
                    using var decoded = content.Open();
                    Copy(decoded, output, ct);
                }
                return output.ToArray();
            }
            case MessagePart attached:
            {
                using var output = new MemoryStream();
                attached.Message?.WriteTo(FormatOptions.Default, output, false, ct);
                return output.ToArray();
            }
            default:
                throw new InvalidOperationException("Unsupported message part.");
        }
    }

    /// <summary>
    /// Build the slim message read by the web reader. The top-level head bytes
    /// are kept verbatim (minus any spoofed X-BkCad markers); the body tree is
    /// rewritten so only what the reader shows travels over the bridge.
    /// </summary>
    public static byte[] Build(string path, CancellationToken ct)
    {
        using var fs = OpenRead(path);
        var (head, headEnd, _, complete) = ReadHead(fs);
        if (!complete)
        {
            head = Array.Empty<byte>();
            headEnd = 0;
        }
        fs.Position = 0;
        var message = MimeMessage.Load(ParserOptions.Default, fs, true, ct);
        var referenced = FindReferencedCids(message.Body);
        var state = new BuildState(referenced);

        byte[] body;
        var root = message.Body;
        if (root is Multipart multipart)
        {
            ProcessMultipart(multipart, state, ct);
            body = Serialize(multipart, ct);
        }
        else if (root is MessagePart attached)
        {
            var size = NestedSize(attached, ct);
            var nestedHead = NestedHeaders(attached, ct);
            body = nestedHead;
            state.RootStubSize = size;
            state.RootIsStub = true;
        }
        else if (root is MimePart leaf)
        {
            leaf.Headers.RemoveAll(PartHeader);
            leaf.Headers.RemoveAll(SizeHeader);
            if (KeepLeaf(leaf, state.Referenced))
            {
                body = Serialize(leaf, ct);
            }
            else
            {
                body = Array.Empty<byte>();
                state.RootStubSize = PartSize(leaf, ct);
                state.RootIsStub = true;
            }
        }
        else
        {
            body = Array.Empty<byte>();
        }

        var cleanHead = StripTopHeaders(head);
        var output = new MemoryStream(cleanHead.Length + body.Length + 96);
        output.Write(cleanHead);
        if (state.RootIsStub)
        {
            if (cleanHead.Length > 0) WriteAscii(output, "\r\n");
            WriteAscii(output, PartHeader + ": 0\r\n");
            WriteAscii(output, SizeHeader + ": " + state.RootStubSize.ToString(CultureInfo.InvariantCulture));
        }
        WriteAscii(output, "\r\n\r\n");
        output.Write(body);
        return output.ToArray();
    }

    private sealed class BuildState
    {
        public readonly HashSet<string> Referenced;
        public int NextLeaf;
        public long RootStubSize;
        public bool RootIsStub;

        public BuildState(HashSet<string> referenced)
        {
            Referenced = referenced;
        }
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);

    private static void Copy(Stream source, Stream target, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        for (;;)
        {
            ct.ThrowIfCancellationRequested();
            var read = source.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            target.Write(buffer, 0, read);
        }
    }

    // Mirrors src/lib/mime.js splitMessage on raw bytes: the first empty line
    // ends the header block. Returns the bytes before it and the position just
    // past it.
    private static (byte[] Head, int HeadEnd, int BodyStart, bool Complete) ReadHead(FileStream fs)
    {
        var buffer = new byte[16 * 1024];
        var length = 0;
        var checkedUpTo = 0;
        for (;;)
        {
            if (length == buffer.Length)
            {
                if (buffer.Length >= MaxHeadBytes) return (Array.Empty<byte>(), 0, 0, false);
                Array.Resize(ref buffer, Math.Min(buffer.Length * 2, MaxHeadBytes));
            }
            var read = fs.Read(buffer, length, buffer.Length - length);
            var eof = read == 0;
            length += read;
            while (checkedUpTo < length)
            {
                var lf = Array.IndexOf(buffer, (byte)10, checkedUpTo, length - checkedUpTo);
                if (lf < 0)
                {
                    checkedUpTo = length;
                    break;
                }
                var next = lf + 1 < length && buffer[lf + 1] == 13 ? lf + 2 : lf + 1;
                if (next >= length && !eof && lf + 2 >= length)
                {
                    checkedUpTo = lf;
                    break;
                }
                if (lf == 0 || (lf == 1 && buffer[0] == 13) || (next < length && buffer[next] == 10))
                {
                    var leading = lf == 0 || (lf == 1 && buffer[0] == 13);
                    var headEnd = leading ? 0 : lf > 0 && buffer[lf - 1] == 13 ? lf - 1 : lf;
                    var bodyStart = leading ? lf + 1 : next + 1;
                    var head = new byte[Math.Max(0, headEnd)];
                    Array.Copy(buffer, head, head.Length);
                    return (head, headEnd, bodyStart, true);
                }
                checkedUpTo = lf + 1;
            }
            if (eof) return (Array.Empty<byte>(), 0, 0, false);
        }
    }

    private static byte[] StripTopHeaders(byte[] head)
    {
        if (head.Length == 0) return head;
        var keep = new List<(int Start, int End)>();
        var dropping = false;
        var lineStart = 0;
        while (lineStart <= head.Length)
        {
            var lf = Array.IndexOf(head, (byte)10, lineStart);
            var lineEnd = lf < 0 ? head.Length : lf + 1;
            if (lineStart == lineEnd) break;
            var folded = head[lineStart] == (byte)' ' || head[lineStart] == (byte)'\t';
            if (folded)
            {
                if (!dropping) keep.Add((lineStart, lineEnd));
            }
            else
            {
                dropping = HeaderNameMatches(head, lineStart, lineEnd);
                if (!dropping) keep.Add((lineStart, lineEnd));
            }
            if (lf < 0) break;
            lineStart = lineEnd;
        }
        var total = 0;
        foreach (var (start, end) in keep) total += end - start;
        if (total == head.Length) return head;
        var result = new byte[total];
        var at = 0;
        foreach (var (start, end) in keep)
        {
            Array.Copy(head, start, result, at, end - start);
            at += end - start;
        }
        return result;
    }

    private static bool HeaderNameMatches(byte[] head, int start, int end)
    {
        var colon = -1;
        for (var i = start; i < end; i++)
        {
            if (head[i] == (byte)':') { colon = i; break; }
            if (head[i] == (byte)10 || head[i] == (byte)13) break;
        }
        if (colon < 0) return false;
        while (start < colon && (head[start] == (byte)' ' || head[start] == (byte)'\t')) start++;
        while (colon > start && (head[colon - 1] == (byte)' ' || head[colon - 1] == (byte)'\t')) colon--;
        var name = Encoding.ASCII.GetString(head, start, colon - start);
        return string.Equals(name, PartHeader, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, SizeHeader, StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteAscii(Stream stream, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static byte[] Serialize(MimeEntity entity, CancellationToken ct)
    {
        using var output = new MemoryStream();
        entity.WriteTo(FormatOptions.Default, output, true, ct);
        return output.ToArray();
    }

    private static void ProcessMultipart(Multipart multipart, BuildState state, CancellationToken ct)
    {
        multipart.Headers.RemoveAll(PartHeader);
        multipart.Headers.RemoveAll(SizeHeader);
        for (var i = 0; i < multipart.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var child = multipart[i];
            if (child is Multipart nested)
            {
                ProcessMultipart(nested, state, ct);
                continue;
            }
            child.Headers.RemoveAll(PartHeader);
            child.Headers.RemoveAll(SizeHeader);
            var index = state.NextLeaf++;
            if (child is MimePart mime)
            {
                if (KeepLeaf(mime, state.Referenced)) continue;
                var size = PartSize(mime, ct);
                multipart[i] = MakeStub(mime, index, size, Array.Empty<byte>());
            }
            else if (child is MessagePart attached)
            {
                var size = NestedSize(attached, ct);
                var nestedHead = NestedHeaders(attached, ct);
                multipart[i] = MakeStub(attached, index, size, nestedHead);
            }
            else if (child is MimeEntity other)
            {
                var stub = new MimePart(other.ContentType);
                CopyHeaders(other, stub);
                stub.Content = new MimeContent(new MemoryStream(Array.Empty<byte>()), ContentEncoding.Default);
                AddMarkers(stub, index, 0);
                multipart[i] = stub;
            }
        }
    }

    private static MimePart MakeStub(MimeEntity original, int index, long size, byte[] content)
    {
        var stub = new MimePart(original.ContentType);
        CopyHeaders(original, stub);
        stub.Content = new MimeContent(new MemoryStream(content), ContentEncoding.Default);
        AddMarkers(stub, index, size);
        return stub;
    }

    private static void CopyHeaders(MimeEntity from, MimePart to)
    {
        foreach (var header in from.Headers)
        {
            if (header.Id is HeaderId.ContentType or HeaderId.ContentTransferEncoding or HeaderId.ContentLength)
                continue;
            var name = header.Field;
            if (string.Equals(name, PartHeader, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, SizeHeader, StringComparison.OrdinalIgnoreCase))
                continue;
            to.Headers.Add(header);
        }
    }

    private static void AddMarkers(MimePart part, int index, long size)
    {
        part.Headers.Add(PartHeader, index.ToString(CultureInfo.InvariantCulture));
        part.Headers.Add(SizeHeader, size.ToString(CultureInfo.InvariantCulture));
    }

    private static MimeEntity? LeafAt(MimeEntity? root, int part)
    {
        if (root == null || part < 0) return null;
        var index = 0;
        return Find(root);
        MimeEntity? Find(MimeEntity entity)
        {
            if (entity is Multipart multipart)
            {
                foreach (var child in multipart)
                {
                    var hit = Find(child);
                    if (hit != null) return hit;
                }
                return null;
            }
            return index++ == part ? entity : null;
        }
    }

    private static HashSet<string> FindReferencedCids(MimeEntity? root)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (root == null) return ids;
        Walk(root);
        return ids;

        void Walk(MimeEntity entity)
        {
            if (entity is Multipart multipart)
            {
                foreach (var child in multipart) Walk(child);
                return;
            }
            if (entity is not MimePart leaf || IsBodyAttachment(leaf)) return;
            var type = leaf.ContentType?.MimeType?.ToLowerInvariant() ?? "";
            if (type != "text/html") return;
            var html = TextOf(leaf);
            if (html.Length == 0) return;
            foreach (Match match in CidReference.Matches(html))
            {
                var cid = match.Groups[1].Value.Trim().TrimStart('<').TrimEnd('>');
                if (cid.Length > 0) ids.Add(cid);
            }
        }
    }

    private static string TextOf(MimePart part)
    {
        try
        {
            if (part is TextPart text) return text.Text ?? "";
            var content = part.Content;
            if (content == null) return "";
            using var decoded = content.Open();
            using var buffer = new MemoryStream();
            Copy(decoded, buffer, CancellationToken.None);
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch
        {
            return "";
        }
    }

    private static bool KeepLeaf(MimePart leaf, HashSet<string> referenced)
    {
        var type = leaf.ContentType?.MimeType?.ToLowerInvariant() ?? "";
        if ((type == "text/plain" || type == "text/html") && !IsBodyAttachment(leaf)) return true;
        var filename = FileNameOf(leaf);
        if (type == "text/calendar" || filename.EndsWith(".ics", StringComparison.OrdinalIgnoreCase))
        {
            if (RawLength(leaf.Content) <= MaxCalendarBytes) return true;
        }
        var cid = NormalizeCid(leaf);
        return cid.Length > 0 && referenced.Contains(cid) && RawLength(leaf.Content) <= MaxInlineBytes;
    }

    private static bool IsBodyAttachment(MimeEntity entity)
    {
        var dispositionType = entity.ContentDisposition?.Disposition?.Trim().ToLowerInvariant() ?? "";
        if (dispositionType == "attachment") return true;
        if (dispositionType == "inline") return false;
        var dispositionName = entity.ContentDisposition?.FileName?.Trim() ?? "";
        var typeName = entity.ContentType?.Name?.Trim() ?? "";
        return dispositionName.Length > 0 || typeName.Length > 0;
    }

    private static string FileNameOf(MimeEntity entity)
    {
        var disposition = entity.ContentDisposition?.FileName?.Trim() ?? "";
        return disposition.Length > 0 ? disposition : entity.ContentType?.Name?.Trim() ?? "";
    }

    private static string NormalizeCid(MimeEntity entity)
    {
        var raw = entity.Headers["Content-ID"]?.Trim() ?? "";
        return raw.TrimStart('<').TrimEnd('>');
    }

    private static long RawLength(IMimeContent? content)
    {
        if (content == null) return 0;
        try
        {
            var stream = content.Stream;
            if (stream == null) return 0;
            if (stream.CanSeek)
            {
                var position = stream.Position;
                try
                {
                    stream.Position = 0;
                    return stream.Length;
                }
                finally
                {
                    stream.Position = position;
                }
            }
            long total = 0;
            var buffer = new byte[64 * 1024];
            for (;;)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                total += read;
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }

    private static long PartSize(MimePart part, CancellationToken ct)
    {
        var content = part.Content;
        if (content == null) return 0;
        try
        {
            var stream = content.Stream;
            if (stream == null) return 0;
            if (stream.CanSeek)
            {
                var position = stream.Position;
                try
                {
                    stream.Position = 0;
                    if (part.ContentTransferEncoding == ContentEncoding.Base64)
                        return Base64Size(stream, ct);
                    return stream.Length;
                }
                finally
                {
                    stream.Position = position;
                }
            }
            if (part.ContentTransferEncoding == ContentEncoding.Base64)
            {
                using var memory = new MemoryStream();
                Copy(stream, memory, ct);
                memory.Position = 0;
                return Base64Size(memory, ct);
            }
            return RawLength(content);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return 0;
        }
    }

    // Same count as base64Size() in src/lib/mime.js: skip whitespace bytes,
    // count the rest, and subtract the '=' run that reaches the end.
    private static long Base64Size(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        long characters = 0;
        long padding = 0;
        for (;;)
        {
            ct.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            for (var i = 0; i < read; i++)
            {
                var b = buffer[i];
                if (IsSpaceByte(b)) continue;
                characters++;
                padding = b == (byte)'=' ? padding + 1 : 0;
            }
        }
        return Math.Max(0, characters * 3 / 4 - padding);
    }

    private static bool IsSpaceByte(byte b) =>
        b == 0x20 || (b >= 0x09 && b <= 0x0d) || b == 0xa0;

    private static long NestedSize(MessagePart part, CancellationToken ct)
    {
        var message = part.Message;
        if (message == null) return 0;
        try
        {
            using var counter = new CountingStream();
            message.WriteTo(FormatOptions.Default, counter, false, ct);
            return counter.Length;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return 0;
        }
    }

    private static byte[] NestedHeaders(MessagePart part, CancellationToken ct)
    {
        var message = part.Message;
        if (message == null) return Array.Empty<byte>();
        try
        {
            using var output = new MemoryStream();
            message.WriteTo(FormatOptions.Default, output, true, ct);
            return output.ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }

    private sealed class CountingStream : Stream
    {
        public long Length64 { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Length64;
        public override long Position
        {
            get => Length64;
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Length64 += count;
        public override void Write(ReadOnlySpan<byte> buffer) => Length64 += buffer.Length;
        public override void WriteByte(byte value) => Length64++;
    }
}
