// Ported from reference/everything/src/parametric/src/formats/sldprt/container.ts (AGPL-3.0-only).
// SolidWorks part files are containers of named streams. Two layouts exist:
// SolidWorks 2015 and later write a proprietary chunk container, and earlier
// versions write an OLE2 compound document. Either way the solid itself is a
// Parasolid transmit stored zlib-compressed in a few of those streams.

using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using BkCad.Core;

namespace BkCad.ThreeD.Formats.Sldprt;

public sealed class SolidWorksError : Exception
{
    public SolidWorksError(string message) : base(message) { }
}

public sealed class Transmit
{
    public string Stream { get; set; } = "";
    /// <summary>"partition", "deltas" or "part" (a plain transmit).</summary>
    public string Kind { get; set; } = "part";
    public byte[] Data { get; set; } = Array.Empty<byte>();
}

public static class Container
{
    private static readonly byte[] OLE2_MAGIC = { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 };
    private static readonly byte[] CHUNK_MARKER = { 0x14, 0x00, 0x06, 0x00, 0x08, 0x00 };
    private static readonly byte[] SECTION_GUID = { 0x23, 0x1d, 0xd5, 0x71, 0xda, 0x81, 0x48, 0xa2, 0xa8, 0x58, 0x98, 0xb2, 0x1b, 0x89, 0xef, 0x99 };
    public const int MAX_STREAM = 256 * 1024 * 1024;
    /// <summary>Decompressed bytes allowed for all streams of one file together.</summary>
    public const long MAX_TOTAL = 1024L * 1024 * 1024;
    private const string TOO_LARGE = "This SolidWorks file is too large to open.";
    private const long END = 0xfffffffe, FREE = 0xffffffff;
    private static readonly Regex TransmitRe = new("TRANSMIT FILE (?:[(]([A-Za-z0-9_]+)[)] )?created");

    private static bool StartsWith(byte[] b, byte[] magic, int at = 0)
    {
        if (at + magic.Length > b.Length) return false;
        for (var i = 0; i < magic.Length; i++) if (b[at + i] != magic[i]) return false;
        return true;
    }

    private static int IndexOf(byte[] b, byte[] pat, int from = 0, int? to = null)
    {
        var last = Math.Min(to ?? b.Length, b.Length) - pat.Length;
        var first = pat[0];
        for (var i = from; i <= last; i++)
        {
            if (b[i] != first) continue;
            var ok = true;
            for (var j = 1; j < pat.Length; j++) if (b[i + j] != pat[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    public static string? ContainerKind(byte[] b)
    {
        if (b.Length >= 512 && StartsWith(b, OLE2_MAGIC)) return "ole2";
        if (b.Length >= 32 && !(b[0] == 0x50 && b[1] == 0x4b) && IndexOf(b, CHUNK_MARKER, 0, 64) >= 4) return "modern";
        return null;
    }

    /// <summary>Every named stream of the file, decompressed where the container compresses them.</summary>
    public static (string Kind, Dictionary<string, byte[]> Streams) ReadStreams(byte[] b)
    {
        var kind = ContainerKind(b);
        if (kind == "ole2") return (kind, ReadOle2(b));
        if (kind == "modern") return (kind, ReadModern(b));
        throw new SolidWorksError("This is not a SolidWorks part file.");
    }

    // ---- SolidWorks 2015+ chunk container ----
    //
    // Streams follow one another, each behind a 30-byte header laid out like a
    // ZIP local file header: +4 the marker, +14 CRC-32, +18 compressed size,
    // +22 inflated size, +26 name length, +30 the name with every byte rotated
    // by (file byte 7 & 7) bits, then raw DEFLATE data.

    private static Dictionary<string, byte[]> ReadModern(byte[] b)
    {
        var rot = b[7] & 7;
        var streams = new Dictionary<string, byte[]>();
        var pos = 0;
        long total = 0;
        while (true)
        {
            var m = IndexOf(b, CHUNK_MARKER, pos);
            if (m < 0) break;
            pos = m + 1;
            var si = m - 4;
            if (si < 0 || si + 30 > b.Length) continue;
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(si + 14));
            var csz = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(si + 18));
            var nsz = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(si + 26));
            if (nsz == 0 || nsz > 1024 || csz == 0 || csz > MAX_STREAM) continue;
            var nameAt = si + 30;
            var dataAt = nameAt + (int)nsz;
            var end = (long)dataAt + csz;
            if (end > b.Length) continue;
            var name = new StringBuilder();
            var printable = true;
            for (var i = 0; i < nsz; i++)
            {
                var v = b[nameAt + i];
                var c = ((v << rot) | (v >> (8 - rot))) & 0xff;
                if (c < 0x20 || c >= 0x7f) { printable = false; break; }
                name.Append((char)c);
            }
            if (!printable || crc < 65536) continue;
            // A small file can hold many highly compressed streams: bound the total.
            var limit = Math.Min(MAX_STREAM, MAX_TOTAL - total);
            byte[]? data;
            try { data = Inflate.InflateBytes(b, dataAt, (int)end - dataAt, raw: true, limit); }
            catch (Exception err)
            {
                if (limit < MAX_STREAM) throw new SolidWorksError(TOO_LARGE);
                Diagnostics.Report($"SLDPRT: chunk stream '{name}' could not be inflated", err);
                data = null;
            }
            if (data == null) continue;
            total += data.Length;
            var key = name.ToString();
            if (!streams.ContainsKey(key)) streams[key] = data;
            pos = (int)end;
        }
        return streams;
    }

    // ---- OLE2 compound document (SolidWorks 2014 and earlier) ----

    private sealed class OleEntry
    {
        public string Name { get; set; } = "";
        public int Type { get; set; }
        public long Start { get; set; }
        public long Size { get; set; }
    }

    private static long U32(byte[] b, int o)
    {
        if (o + 4 > b.Length) throw new SolidWorksError("The file is truncated.");
        return BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    }

    private static int U16(byte[] b, int o)
    {
        if (o + 2 > b.Length) throw new SolidWorksError("The file is truncated.");
        return BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    }

    private static Dictionary<string, byte[]> ReadOle2(byte[] b)
    {
        var shift = U16(b, 30);
        if (shift != 9 && shift != 12) throw new SolidWorksError("Unsupported OLE2 sector size.");
        var ss = 1 << shift;
        var nSectors = b.Length / ss - 1;
        byte[] Sector(long i)
        {
            if (i < 0 || i >= nSectors) throw new SolidWorksError("The file is damaged (bad sector).");
            var s = new byte[ss];
            Array.Copy(b, (i + 1) * ss, s, 0, ss);
            return s;
        }
        List<long> Words(byte[] s)
        {
            var n = s.Length >> 2;
            var list = new List<long>(n);
            for (var i = 0; i < n; i++) list.Add(BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(i * 4)));
            return list;
        }
        // FAT sector list: 109 entries in the header, then the DIFAT chain.
        var fatIds = new List<long>();
        for (var i = 0; i < 109; i++) { var id = U32(b, 76 + i * 4); if (id != FREE) fatIds.Add(id); }
        var next = U32(b, 68);
        for (long n = U32(b, 72), guard = 0; n > 0 && next != END && guard < nSectors; n--, guard++)
        {
            var w = Words(Sector(next));
            for (var k = 0; k < w.Count - 1; k++) if (w[k] != FREE) fatIds.Add(w[k]);
            next = w[^1];
        }
        var fat = new List<long>();
        foreach (var id in fatIds) fat.AddRange(Words(Sector(id)));
        byte[] Chain(long start, List<long> table, Func<long, byte[]> get, int unit, long? size = null)
        {
            var parts = new List<byte[]>();
            var seen = new HashSet<long>();
            long total = 0;
            var i = start;
            while (i != END && i != FREE)
            {
                if (seen.Contains(i) || i >= table.Count || total > MAX_STREAM)
                    throw new SolidWorksError("The file is damaged (bad sector chain).");
                seen.Add(i);
                parts.Add(get(i));
                total += unit;
                if (size.HasValue && total >= size.Value) break;
                i = table[(int)i];
            }
            // The declared size can exceed the chain in a damaged file: never
            // allocate more than was read.
            var outLen = (int)Math.Min(size ?? total, total);
            var outBuf = new byte[outLen];
            var at = 0;
            foreach (var p in parts)
            {
                var n = Math.Min(p.Length, outBuf.Length - at);
                Array.Copy(p, 0, outBuf, at, n);
                at += n;
            }
            return outBuf;
        }
        var dir = Chain(U32(b, 48), fat, Sector, ss);
        var entries = new List<OleEntry>();
        for (var o = 0; o + 128 <= dir.Length; o += 128)
        {
            var type = dir[o + 66];
            if (type == 0) continue;
            var len = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(dir.AsSpan(o + 64)), 64);
            var name = new StringBuilder();
            for (var k = 0; k + 2 < len; k += 2) name.Append((char)BinaryPrimitives.ReadUInt16LittleEndian(dir.AsSpan(o + k)));
            entries.Add(new OleEntry
            {
                Name = name.ToString(),
                Type = type,
                Start = BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(o + 116)),
                Size = BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(o + 120)),
            });
        }
        var root = entries.FirstOrDefault(e => e.Type == 5);
        var cutoff = U32(b, 56);
        byte[]? mini = null;
        List<long>? miniFat = null;
        var streams = new Dictionary<string, byte[]>();
        long total = 0;
        foreach (var e in entries)
        {
            if (e.Type != 2 || e.Size > MAX_STREAM) continue;
            // Entries can share sectors, so their sum is not bounded by the file size.
            if (total > MAX_TOTAL) throw new SolidWorksError(TOO_LARGE);
            try
            {
                byte[] data;
                if (e.Size >= cutoff) data = Chain(e.Start, fat, Sector, ss, e.Size);
                else
                {
                    if (root == null) continue;
                    mini ??= Chain(root.Start, fat, Sector, ss, root.Size);
                    miniFat ??= Words(Chain(U32(b, 60), fat, Sector, ss));
                    var m = mini;
                    data = Chain(e.Start, miniFat, i =>
                    {
                        var off = (int)(i * 64);
                        var len = Math.Min(64, Math.Max(0, m.Length - off));
                        var buf = new byte[len];
                        if (len > 0) Array.Copy(m, off, buf, 0, len);
                        return buf;
                    }, 64, e.Size);
                }
                if (!streams.ContainsKey(e.Name)) { streams[e.Name] = data; total += data.Length; }
            }
            catch (Exception err)
            {
                Diagnostics.Report($"SLDPRT: OLE2 stream '{e.Name}' is damaged and skipped", err);
            }
        }
        return streams;
    }

    // ---- Parasolid transmits inside streams ----
    //
    // Geometry streams hold sections framed as: u32 size, a fixed 16-byte GUID,
    // u32 inflated size, u32 compressed size, then a zlib member. A partition
    // stream has a "(partition)" section and a "(deltas)" section; newer files
    // keep imported and multibody solids in Config-N-FeatureBodies/LocalBodies.

    public static List<Transmit> FindTransmits(Dictionary<string, byte[]> streams)
    {
        var result = new List<Transmit>();
        long total = 0;
        foreach (var (name, s) in streams)
        {
            for (var g = IndexOf(s, SECTION_GUID); g >= 0; g = IndexOf(s, SECTION_GUID, g + 16))
            {
                var at = g + 24;
                if (at + 2 > s.Length || s[at] != 0x78) continue;
                var csz = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(g + 20));
                var end = csz > 0 && at + (long)csz <= s.Length ? at + (long)csz : s.Length;
                var limit = MAX_TOTAL - total;
                byte[]? data;
                try { data = Inflate.InflateBytes(s, at, (int)(end - at), raw: false, Math.Min(2L * MAX_STREAM, limit)); }
                catch (Exception err)
                {
                    if (limit < 2L * MAX_STREAM) throw new SolidWorksError(TOO_LARGE);
                    Diagnostics.Report($"SLDPRT: transmit section at offset {g} in '{name}' could not be inflated", err);
                    data = null;
                }
                total += data?.Length ?? 0;
                if (data == null || data.Length < 2 || data[0] != 0x50 || data[1] != 0x53) continue; // 'PS'
                var headLen = Math.Min(120, data.Length);
                var chars = new char[headLen];
                for (var i = 0; i < headLen; i++) chars[i] = (char)data[i];
                var head = new string(chars);
                var m = TransmitRe.Match(head);
                if (!m.Success) continue;
                result.Add(new Transmit { Stream = name, Kind = m.Groups[1].Success ? m.Groups[1].Value : "part", Data = data });
            }
        }
        return result;
    }
}
