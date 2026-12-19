// Reads the reply headers of cached messages. A reply sent from another
// computer is recorded in the server's Sent folder; matching its In-Reply-To
// (or the last References entry) against the Message-ID of received mail is
// what lets the replied marker follow the account across PCs. Flags in
// kv.json belong to this PC only.

using System.Text;

namespace BkCad.App.Mail;

internal static class MailReplied
{
    private const int MaxHeaderBytes = 256 * 1024;

    internal readonly record struct Headers(string MessageId, string TargetId)
    {
        public static Headers Empty => new("", "");
    }

    /// <summary>
    /// Parses the header block at the start of a cached message. Returns null
    /// when the file cannot be read, so the caller can try again later.
    /// </summary>
    public static Headers? Read(string path)
    {
        string text;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
            var want = (int)Math.Min(MaxHeaderBytes, stream.Length);
            var buffer = new byte[want];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = stream.Read(buffer, read, buffer.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read != buffer.Length) Array.Resize(ref buffer, read);
            text = Encoding.Latin1.GetString(buffer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
        return Parse(text);
    }

    internal static Headers Parse(string text)
    {
        var rawMessageId = "";
        var rawInReplyTo = "";
        var rawReferences = "";

        using var reader = new StringReader(text);
        string? field = null;
        var value = new StringBuilder();
        void Capture()
        {
            if (field == null) return;
            var trimmed = value.ToString().Trim();
            if (trimmed.Length > 0)
            {
                switch (field)
                {
                    case "message-id" when rawMessageId.Length == 0:
                        rawMessageId = trimmed;
                        break;
                    case "in-reply-to":
                        rawInReplyTo = rawInReplyTo.Length == 0 ? trimmed : rawInReplyTo + " " + trimmed;
                        break;
                    case "references":
                        rawReferences = rawReferences.Length == 0 ? trimmed : rawReferences + " " + trimmed;
                        break;
                }
            }
            field = null;
            value.Clear();
        }

        while (true)
        {
            var line = reader.ReadLine();
            if (line == null || line.Length == 0) break;
            if (line[0] is ' ' or '\t')
            {
                if (field != null)
                {
                    if (value.Length > 0) value.Append(' ');
                    value.Append(line.Trim());
                }
                continue;
            }
            Capture();
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            if (name.Equals("message-id", StringComparison.OrdinalIgnoreCase)
                || name.Equals("in-reply-to", StringComparison.OrdinalIgnoreCase)
                || name.Equals("references", StringComparison.OrdinalIgnoreCase))
            {
                field = name.ToLowerInvariant();
                value.Append(line[(colon + 1)..].Trim());
            }
        }
        Capture();

        var target = LastId(rawInReplyTo);
        if (target.Length == 0) target = LastId(rawReferences);
        return new Headers(FirstId(rawMessageId), target);
    }

    /// <summary>The first message-id in a value, without its angle brackets; empty when there is none.</summary>
    internal static string FirstId(string? value)
    {
        var ids = Ids(value);
        return ids.Count > 0 ? ids[0] : "";
    }

    /// <summary>The last message-id in a value, without its angle brackets; empty when there is none.</summary>
    internal static string LastId(string? value)
    {
        var ids = Ids(value);
        return ids.Count > 0 ? ids[^1] : "";
    }

    /// <summary>Normalizes a stored envelope Message-ID to the same bare form as parsed headers.</summary>
    internal static string NormalizeId(string? value) => FirstId(value);

    private static List<string> Ids(string? value)
    {
        var raw = (value ?? "").Trim();
        var ids = new List<string>();
        if (raw.Length == 0) return ids;
        var start = 0;
        while (start < raw.Length)
        {
            var open = raw.IndexOf('<', start);
            if (open < 0) break;
            var close = raw.IndexOf('>', open + 1);
            if (close < 0) break;
            var token = raw[(open + 1)..close].Trim();
            if (IsToken(token)) ids.Add(token);
            start = close + 1;
        }
        if (ids.Count > 0) return ids;
        // Tolerate a client that wrote the id without angle brackets.
        foreach (var part in raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = part.Trim('<', '>');
            if (IsToken(token)) ids.Add(token);
        }
        return ids;
    }

    private static bool IsToken(string token)
    {
        if (token.Length == 0) return false;
        foreach (var c in token)
            if (char.IsWhiteSpace(c) || c == '<' || c == '>') return false;
        return true;
    }
}
