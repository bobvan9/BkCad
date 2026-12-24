// Temporary backing store for moving a PDF from one window's WebView2 page to
// another's: the page writes its bytes and state through the bridge, the new
// window reads them back, and the entry is released afterwards.

using BkCad.Editor;

namespace BkCad.App.Pdf;

internal sealed class PdfTransfer : IDisposable
{
    private const long MaxTotalBytes = 512L * 1024 * 1024;
    private readonly object _gate = new();
    private readonly FileStream _stream;
    private readonly long[] _lengths;

    public string Token { get; }
    public string MetaJson { get; }
    public IReadOnlyList<long> Lengths => _lengths;
    public long TotalLength { get; }
    public long Written { get; private set; }
    public bool Complete { get; private set; }

    public PdfTransfer(string token, string metaJson, IReadOnlyList<long> lengths)
    {
        if (lengths.Count == 0) throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
        long total = 0;
        foreach (var length in lengths)
        {
            if (length < 0) throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
            total = checked(total + length);
            if (total > MaxTotalBytes) throw new InvalidOperationException(Loc.T("The PDF is too large to move to a new window."));
        }
        Token = token;
        MetaJson = metaJson;
        _lengths = lengths.ToArray();
        TotalLength = total;
        var path = Path.Combine(Path.GetTempPath(), $"bkcad-pdf-transfer-{token}.tmp");
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose);
    }

    public void Append(byte[] bytes)
    {
        lock (_gate)
        {
            if (Complete) throw new InvalidOperationException(Loc.T("The PDF transfer is already complete."));
            if (Written + bytes.Length > TotalLength)
                throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
            _stream.Write(bytes, 0, bytes.Length);
            Written += bytes.Length;
        }
    }

    public void CompleteWrite()
    {
        lock (_gate)
        {
            if (Complete) return;
            if (Written != TotalLength)
                throw new InvalidOperationException(Loc.T("The PDF transfer is incomplete."));
            _stream.Flush();
            Complete = true;
        }
    }

    public string ReadChunk(long offset, int length)
    {
        lock (_gate)
        {
            if (!Complete) throw new InvalidOperationException(Loc.T("The PDF transfer is not ready."));
            if (offset < 0 || length <= 0) return "";
            var total = _stream.Length;
            if (offset >= total) return "";
            var count = (int)Math.Min(length, total - offset);
            var buffer = new byte[count];
            _stream.Position = offset;
            var read = 0;
            while (read < count)
            {
                var n = _stream.Read(buffer, read, count - read);
                if (n == 0) break;
                read += n;
            }
            return read == 0 ? "" : Convert.ToBase64String(buffer, 0, read);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _stream.Dispose();
        }
    }
}

internal static class PdfTransfers
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, PdfTransfer> Entries = new();

    public static PdfTransfer Create(string token, string metaJson, IReadOnlyList<long> lengths)
    {
        var entry = new PdfTransfer(token, metaJson, lengths);
        lock (Gate)
        {
            if (Entries.Remove(token, out var old)) old.Dispose();
            Entries[token] = entry;
        }
        return entry;
    }

    public static bool TryGet(string token, out PdfTransfer? entry)
    {
        lock (Gate) return Entries.TryGetValue(token, out entry);
    }

    public static bool Release(string token)
    {
        PdfTransfer? entry;
        lock (Gate) Entries.Remove(token, out entry);
        if (entry == null) return false;
        entry.Dispose();
        return true;
    }
}
