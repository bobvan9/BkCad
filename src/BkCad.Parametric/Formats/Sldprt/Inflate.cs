// Ported from reference/everything/src/parametric/src/formats/sldprt/inflate.ts (AGPL-3.0-only).
// DEFLATE ('deflate-raw') or zlib ('deflate') decompression with the same
// keep-what-decoded semantics as the web stream it replaces.

using System.IO.Compression;

namespace BkCad.Parametric.Formats.Sldprt;

internal sealed class InflateTooLargeException : Exception
{
    public InflateTooLargeException() : base("Decompressed data is too large") { }
}

internal static class Inflate
{
    /// <summary>Returns whatever was decoded before an error, or null when nothing could be.</summary>
    public static byte[]? InflateBytes(byte[] data, int offset, int count, bool raw, long limit)
    {
        using var input = new MemoryStream(data, offset, count, writable: false);
        using Stream dec = raw ? new DeflateStream(input, CompressionMode.Decompress) : new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buf = new byte[65536];
        long total = 0;
        try
        {
            while (true)
            {
                var n = dec.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                output.Write(buf, 0, n);
                total += n;
                if (total > limit) throw new InflateTooLargeException();
            }
        }
        catch (InflateTooLargeException)
        {
            throw;
        }
        catch
        {
            // Truncated or followed by trailing bytes: keep what was decoded.
            if (output.Length == 0) return null;
            return output.ToArray();
        }
        return output.ToArray();
    }
}
