// Ported from reference/everything/src/parametric/src/assistant/attachments.ts (AGPL-3.0-only).
// Reading a file the user attaches into what the model is sent (attach.ts):
// an image fitted to the vision API's limits, a PDF checked for its length,
// a text file as its text. Ported from Spreadsheet's assistant.
//
// The API refuses an image over 5 MB or 8000 px and scales anything over about
// 1568 px on its long edge down itself, at full cost, so an image is sent at
// most that size. A phone photo is routinely 3-12 MB and 4000 px or more.

using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Assistant;

/// <summary>A file the assistant cannot take, with the reason in the user's words.</summary>
public sealed class AttachmentError : Exception
{
    public AttachmentError(string message) : base(message) { }
}

/// <summary>An image fitted to what the model takes, and a small preview for the chat.</summary>
public sealed class FitImage
{
    public byte[] Blob { get; set; } = Array.Empty<byte>();
    public string MediaType { get; set; } = "";
    public byte[]? Thumb { get; set; }
}

public static class Attachments
{
    // The API's 5 MB is the base64 it is sent as, a third larger than the image.
    public const double VISION_MAX_BYTES = (5 * 1024 * 1024 * 3) / 4;
    public const int VISION_MAX_EDGE = 1568;
    public const int MAX_SHRINK_ROUNDS = 4;
    public const int DECODE_MS = 10000;
    /// <summary>Long edge of the previews shown in the chat.</summary>
    public const int THUMB_EDGE = 320;
    /// <summary>At most this much inflated from a PDF's object streams (a few kilobytes can inflate to gigabytes).</summary>
    public const int MAX_INFLATED_CHARS = 16 * 1024 * 1024;

    private const char ELL = (char)0x2026;

    static Attachments()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// The image as the model can take it: the original when it fits and is a
    /// format the model reads, else a copy scaled to VISION_MAX_EDGE (PNG where it
    /// may be transparent, JPEG otherwise), shrunk until it is under the byte limit.
    /// With it a small thumb for the chat. Null when it cannot be decoded.
    /// The interface supplies the decoding and drawing (in the app, a canvas).
    /// </summary>
    public static Func<InputFile, string, Task<FitImage?>>? FitImageForVision { get; set; }

    /// <summary>Base64 of bytes.</summary>
    public static string BytesToBase64(byte[] bytes) => Convert.ToBase64String(bytes);

    /// <summary>An image's real type from its first bytes (a WebP renamed .jpg would be refused under the wrong type).</summary>
    public static string? SniffImageType(byte[] b)
    {
        if (b.Length < 4) return null;
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4e && b[3] == 0x47) return "image/png";
        if (b[0] == 0xff && b[1] == 0xd8 && b[2] == 0xff) return "image/jpeg";
        if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38) return "image/gif";
        if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return "image/webp";
        return null;
    }

    public static string ImageMediaType(InputFile file)
    {
        var declared = Attach.ImageType(file);
        byte[] head;
        try { head = file.Bytes.Length > 16 ? file.Bytes[..16] : file.Bytes; }
        catch { return declared; }
        var sniffed = SniffImageType(head);
        if (sniffed != null && Attach.VISION_TYPES.Contains(sniffed)) return sniffed;
        // Not a format sent as it is: never give it one of those types, so it is re-encoded.
        return Attach.VISION_TYPES.Contains(declared) ? "image/x-unknown" : declared;
    }

    /// <summary>Text in the encoding it was saved in: UTF-8, UTF-16 (with or without a byte-order mark), or Windows-1252.</summary>
    public static string DecodeText(byte[] b)
    {
        if (b.Length >= 2 && b[0] == 0xff && b[1] == 0xfe) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 2 && b[0] == 0xfe && b[1] == 0xff) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
        // UTF-16 without a mark is valid UTF-8 with a NUL beside every Latin letter, which
        // text never holds: decoded as UTF-8 the model would get twice the characters.
        var odd = Utf16Side(b);
        if (odd == "utf-16le") return Encoding.Unicode.GetString(b);
        if (odd == "utf-16be") return Encoding.BigEndianUnicode.GetString(b);
        try
        {
            var s = new UTF8Encoding(false, true).GetString(b);
            // TextDecoder strips a leading byte-order mark.
            return s.Length > 0 && s[0] == (char)0xFEFF ? s.Substring(1) : s;
        }
        catch
        {
            try { return Encoding.GetEncoding(1252).GetString(b); }
            catch { return Encoding.UTF8.GetString(b); }
        }
    }

    /// <summary>'utf-16le' or 'utf-16be' when most of the first bytes' even or odd half is zero, as in UTF-16 Latin text.</summary>
    private static string? Utf16Side(byte[] b)
    {
        int n = Math.Min(b.Length, 2048) & ~1;
        if (n < 4) return null;
        int even = 0, odd = 0;
        for (int i = 0; i < n; i += 2) { if (b[i] == 0) even++; if (b[i + 1] == 0) odd++; }
        double half = n / 2.0;
        if (odd > half * 0.6 && even < half * 0.1) return "utf-16le";
        if (even > half * 0.6 && odd < half * 0.1) return "utf-16be";
        return null;
    }

    private static string Inflate(byte[] data, int room)
    {
        var sb = new StringBuilder();
        try
        {
            using var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            var buf = new byte[0x8000];
            int n;
            while ((n = z.Read(buf, 0, buf.Length)) > 0)
            {
                sb.Append(Encoding.Latin1.GetString(buf, 0, n));
                if (sb.Length >= room) break;
            }
        }
        catch
        {
            /* not deflate, or cut short */
        }
        return sb.Length > room ? sb.ToString(0, room) : sb.ToString();
    }

    /// <summary>A PDF's text and its object streams (where PDF 1.5+ may pack every page's dictionary).</summary>
    public static (string Text, List<PdfStreamInfo> Streams) PdfText(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        var streams = new List<PdfStreamInfo>();
        if (!text.Contains("/ObjStm", StringComparison.Ordinal)) return (text, streams);
        int room = MAX_INFLATED_CHARS;
        var re = new Regex(@"/Type\s*/ObjStm\b");
        int pos = 0;
        while (room > 0)
        {
            var m = re.Match(text, pos);
            if (!m.Success) break;
            int keyword = text.IndexOf("stream", m.Index, StringComparison.Ordinal);
            if (keyword < 0) break;
            int start = keyword + "stream".Length;
            if (start < text.Length && text[start] == '\r') start++;
            if (start < text.Length && text[start] == '\n') start++;
            int end = text.IndexOf("endstream", start, StringComparison.Ordinal);
            if (end < 0) break;
            pos = end;
            while (end > start && (text[end - 1] == '\n' || text[end - 1] == '\r')) end--;
            int objAt = text.LastIndexOf("obj", m.Index, StringComparison.Ordinal);
            var dict = text.Substring(Math.Max(0, objAt), keyword - Math.Max(0, objAt));
            var firstMatch = Regex.Match(dict, @"/First\s+([0-9]+)");
            int? first = firstMatch.Success && int.TryParse(firstMatch.Groups[1].Value, out var fv) ? fv : null;
            string data;
            if (Regex.IsMatch(dict, @"/FlateDecode\b")) data = Inflate(bytes[start..end], room);
            else if (Regex.IsMatch(dict, @"/Filter\b")) continue;
            else data = text.Substring(start, end - start);
            room -= data.Length;
            streams.Add(new PdfStreamInfo { Data = data, First = first });
        }
        return (text, streams);
    }

    /// <summary>A file read for sending. Throws an AttachmentError, in words for the user, for one the assistant cannot take.</summary>
    public static async Task<Attachment> ReadAttachment(InputFile file)
    {
        var problem = Attach.AttachmentProblem(file);
        if (problem != null) throw new AttachmentError(problem);
        var kind = Attach.AttachmentKind(file)!;
        var baseName = string.IsNullOrEmpty(file.Name) ? (kind == AttachmentKinds.Image ? "Pasted image" : "File") : file.Name;
        var size = file.Size;
        if (kind == AttachmentKinds.Image)
        {
            var media = ImageMediaType(file);
            FitImage? fit = null;
            if (FitImageForVision != null) fit = await FitImageForVision(file, media);
            else if (Attach.VISION_TYPES.Contains(media) && file.Bytes.LongLength <= VISION_MAX_BYTES) fit = new FitImage { Blob = file.Bytes, MediaType = media };
            if (fit is null) throw new AttachmentError($"{baseName} could not be read as an image. Try a PNG or JPEG.");
            return new Attachment
            {
                Name = baseName, Kind = kind, Size = size, Thumb = fit.Thumb,
                Blocks = { Attach.ImageBlock(fit.MediaType, BytesToBase64(fit.Blob)) },
            };
        }
        if (kind == AttachmentKinds.Pdf)
        {
            var bytes = file.Bytes;
            // The model refuses a file that is not a PDF (a web page saved as .pdf, a
            // download that failed), and the refused file would fail the next messages it goes with too.
            var head = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));
            if (!head.Contains("%PDF-", StringComparison.Ordinal)) throw new AttachmentError($"{baseName} is not a PDF file. Attach the PDF itself, or an image of the drawing.");
            var (text, streams) = PdfText(bytes);
            var pages = Attach.EstimatePdfPages(text, streams);
            if (pages > Attach.MAX_PDF_PAGES) throw new AttachmentError($"{baseName} has about {pages} pages; the assistant reads at most {Attach.MAX_PDF_PAGES}. Attach the pages you need as a shorter PDF.");
            return new Attachment
            {
                Name = baseName, Kind = kind, Size = size, Pages = Math.Max(1, pages),
                Blocks = { Attach.PdfBlock(BytesToBase64(bytes)) },
            };
        }
        {
            var bytes = file.Bytes;
            if (Attach.IsBinaryDxf(bytes)) throw new AttachmentError($"{baseName} is a binary DXF, which the assistant cannot read. Save it as an ASCII DXF, or as a PDF, and attach that.");
            var raw = DecodeText(bytes);
            if (raw.Trim().Length == 0) throw new AttachmentError($"{baseName} is empty.");
            // Binary data with a text file's name reads as noise: a hundred thousand characters of it.
            var head = raw.Substring(0, Math.Min(8192, raw.Length));
            int bad = 0;
            foreach (var ch in head)
                if ((ch <= (char)8) || (ch >= (char)0x0E && ch <= (char)0x1A) || (ch >= (char)0x1C && ch <= (char)0x1F)) bad++;
            if (bad > head.Length / 100)
                throw new AttachmentError($"{baseName} is not a text file the assistant can read. Attach an image, a PDF or a text file (DXF, CSV, SVG{ELL}).");
            var text = Regex.IsMatch(baseName, @"\.dxf\z", RegexOptions.IgnoreCase) || Regex.IsMatch(raw, @"^\s*0\r?\n\s*SECTION\r?\n")
                ? (Attach.CondenseDxf(raw) ?? raw)
                : raw;
            return new Attachment
            {
                Name = baseName, Kind = kind, Size = size, Chars = Math.Min(text.Length, Attach.MAX_TEXT_CHARS),
                Blocks = { Attach.TextBlock(baseName, text) },
            };
        }
    }
}
