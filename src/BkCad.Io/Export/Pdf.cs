// Ported from reference/everything/src/cad/src/io/export/pdf.js (AGPL-3.0-only):
// PDF 1.4 export of display lists, written from scratch: one page per sheet
// sized to the paper, a content stream of path operators in points, optional
// FlateDecode compression (zlib), and an exact cross-reference table.
//
// Linetypes use the PDF dash operator, so dashes run continuously along each
// item's path; every subpath restarts the pattern, as each item would.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using BkCad.Core;

namespace BkCad.Io.Export;

public static class PdfExport
{
    /// <summary>PDF points per millimetre.</summary>
    public const double PtPerMm = 72 / 25.4;

    private static readonly Dictionary<string, int> Caps = new() { ["butt"] = 0, ["round"] = 1, ["square"] = 2 };

    /// <summary>Number with at most 3 decimals and no exponent.</summary>
    private static string N3(double v) => Plot.Num(Math.Round(v * 1000) / 1000);

    /// <summary>Byte sink collecting ASCII text with an exact byte position.</summary>
    private sealed class ByteWriter
    {
        private readonly MemoryStream _ms = new();
        public long Pos => _ms.Length;
        public void Str(string s) => _ms.Write(Encoding.ASCII.GetBytes(s));
        public void Bytes(byte[] u8) => _ms.Write(u8);
        public byte[] ToBytes() => _ms.ToArray();
    }

    /// <summary>PDF text string: literal when printable ASCII, else UTF-16BE hex.</summary>
    private static string PdfString(string s)
    {
        if (s.All(c => c >= 0x20 && c <= 0x7e))
            return "(" + s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";
        var sb = new StringBuilder("<FEFF");
        foreach (var c in s) sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
        return sb.Append('>').ToString();
    }

    /// <summary>PDF date string D:YYYYMMDDHHmmSSZ (UTC).</summary>
    private static string PdfDate(DateTime d)
    {
        d = d.ToUniversalTime();
        return $"D:{d:yyyyMMddHHmmss}Z";
    }

    /// <summary>Zlib-deflate bytes (the reference's CompressionStream('deflate')).</summary>
    private static byte[] Deflate(byte[] bytes)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(bytes);
        return ms.ToArray();
    }

    /// <summary>Append path operators for a flat point list mapped by T (points).</summary>
    private static void PushPath(ByteWriter w, double[] pts, bool closed, double[] T)
    {
        var n = pts.Length >> 1;
        if (n < 1) return;
        double a = T[0], b = T[1], c = T[2], d = T[3], e = T[4], f = T[5];
        var px = (long)Math.Round((a * pts[0] + c * pts[1] + e) * 1000);
        var py = (long)Math.Round((b * pts[0] + d * pts[1] + f) * 1000);
        w.Str($"{N3(px / 1000.0)} {N3(py / 1000.0)} m\n");
        var wrote = false;
        for (var i = 1; i < n; i++)
        {
            var x = pts[2 * i];
            var y = pts[2 * i + 1];
            var qx = (long)Math.Round((a * x + c * y + e) * 1000);
            var qy = (long)Math.Round((b * x + d * y + f) * 1000);
            if (qx == px && qy == py) continue;
            w.Str($"{N3(qx / 1000.0)} {N3(qy / 1000.0)} l\n");
            wrote = true;
            px = qx;
            py = qy;
        }
        // A degenerate subpath is painted as a dot when round caps are on.
        if (!wrote) w.Str($"{N3(px / 1000.0)} {N3(py / 1000.0)} l\n");
        if (closed) w.Str("h\n");
    }

    private sealed class StyleDesc
    {
        public string Stroke = "";
        public string Fill = "";
        public string Width = "";
        public string Dash = "";
        public int Cap;
        public string? Gs;
        public string LineKey = "";
        public string FillKey = "";
    }

    /// <summary>Build one page's content stream plus its ExtGState opacity table.</summary>
    private static (byte[] Bytes, List<(string Key, string Name)> Alphas) BuildContent(
        IReadOnlyList<DisplayItem> items, PlotSettings settings, PlotLayout plot)
    {
        var w = new ByteWriter();
        const double k = PtPerMm;
        var T = plot.Transform.Select(v => v * k).ToArray();
        var bg = Plot.ParseBackground(settings.Background);
        var ignoreLw = !settings.Lineweights;
        var lwScale = settings.LineweightScale ?? 1;
        var baseCap = Caps.TryGetValue(settings.LineCap, out var bc) ? bc : 1;
        var alphas = new List<(string Key, string Name)>();
        var cache = new Dictionary<DisplayStyle, StyleDesc>();

        string GsName(double alpha)
        {
            var key = N3(Math.Max(0, Math.Min(1, alpha)));
            foreach (var (ak, an) in alphas)
                if (ak == key)
                    return an;
            var name = $"GA{alphas.Count}";
            alphas.Add((key, name));
            return name;
        }

        StyleDesc DescOf(DisplayStyle style)
        {
            if (cache.TryGetValue(style, out var r)) return r;
            var (cr, cg, cb) = Plot.PlotColor(style, settings, bg);
            var col = $"{N3(cr / 255.0)} {N3(cg / 255.0)} {N3(cb / 255.0)}";
            var widthPt = Plot.LineweightMm(style.Lw, ignoreLw, lwScale, settings.UniformWidth) * k;
            var dash = Plot.DashArray(style.Pattern, plot.Scale * k, 0.05);
            var d = "[] 0 d";
            var cap = baseCap;
            if (dash != null)
            {
                var arr = dash.Array.Select(N3).ToArray();
                if (arr.Any(v => v != "0"))
                {
                    d = $"[{string.Join(" ", arr)}] {N3(dash.Offset)} d";
                    if (dash.HasDot) cap = 1;
                }
            }
            var alpha = style.Alpha;
            r = new StyleDesc
            {
                Stroke = $"{col} RG",
                Fill = $"{col} rg",
                Width = $"{N3(Math.Max(widthPt, 0.001))} w",
                Dash = d,
                Cap = cap,
                Gs = alpha < 1 ? GsName(alpha) : null,
            };
            r.LineKey = $"{r.Stroke}|{r.Width}|{r.Dash}|{r.Cap}|{r.Gs}";
            r.FillKey = $"{r.Fill}|{r.Gs}";
            cache[style] = r;
            return r;
        }

        // Current graphics state (null = unknown, so the first use always sets it).
        string? curStroke = null, curFill = null, curWidth = null, curGs = null;
        var curDash = "[] 0 d";
        var curCap = baseCap;
        void SetGs(string? gs)
        {
            if (gs == curGs) return;
            w.Str($"/{gs ?? GsName(1)} gs\n");
            curGs = gs;
        }

        w.Str("q\n");
        if (bg is { } bgg)
        {
            w.Str($"{N3(bgg.R / 255.0)} {N3(bgg.G / 255.0)} {N3(bgg.B / 255.0)} rg\n");
            w.Str($"0 0 {N3(plot.PageW * k)} {N3(plot.PageH * k)} re f\n");
        }
        var c = plot.Clip;
        w.Str($"{N3(c.X * k)} {N3(c.Y * k)} {N3(c.W * k)} {N3(c.H * k)} re W n\n");
        w.Str($"{baseCap} J 1 j\n");

        var openKey = "";
        foreach (var it in items)
        {
            var ds = DescOf(it.Style);
            if (it is LineItem li)
            {
                if (li.Pts.Length < 2) continue;
                if (openKey != ds.LineKey)
                {
                    if (openKey != "") w.Str("S\n");
                    if (ds.Stroke != curStroke) w.Str((curStroke = ds.Stroke) + "\n");
                    if (ds.Width != curWidth) w.Str((curWidth = ds.Width) + "\n");
                    if (ds.Dash != curDash) w.Str((curDash = ds.Dash) + "\n");
                    if (ds.Cap != curCap) w.Str((curCap = ds.Cap) + " J\n");
                    if (ds.Gs != curGs) SetGs(ds.Gs);
                    openKey = ds.LineKey;
                }
                PushPath(w, li.Pts, li.Closed, T);
            }
            else if (it is FillItem fi)
            {
                if (fi.Rings.Length == 0) continue;
                if (openKey != "") w.Str("S\n");
                openKey = "";
                if (ds.Fill != curFill) w.Str((curFill = ds.Fill) + "\n");
                if (ds.Gs != curGs) SetGs(ds.Gs);
                foreach (var ring in fi.Rings) PushPath(w, ring, true, T);
                w.Str("f*\n");
            }
        }
        if (openKey != "") w.Str("S\n");
        w.Str("Q\n");
        return (w.ToBytes(), alphas);
    }

    /// <summary>
    /// Export several pages to one PDF. settings are plot settings (see
    /// Plot.ComputePlot) plus monochrome, background, lineweights,
    /// lineweightScale, uniformWidth, lineCap.
    /// </summary>
    public static byte[] ExportPdfPages(IReadOnlyList<(IReadOnlyList<DisplayItem> Items, PlotSettings Settings)> pages,
        bool compress = true, string? title = null, DateTime? creationDate = null)
    {
        var built = new List<(PlotLayout Plot, byte[] Data, bool Compressed, List<(string Key, string Name)> Alphas)>();
        foreach (var (items, settings) in pages)
        {
            var plot = Plot.ComputePlot(settings, Display.RecordedBounds(items));
            var (bytes, alphas) = BuildContent(items, settings, plot);
            var data = bytes;
            var compressed = false;
            if (compress)
            {
                try
                {
                    data = Deflate(bytes);
                    compressed = true;
                }
                catch (Exception err)
                {
                    Diagnostics.Report("PDF content compression failed; uncompressed content is written", err);
                    data = bytes;
                }
            }
            built.Add((plot, data, compressed, alphas));
        }

        var w = new ByteWriter();
        var offsets = new List<long> { 0 };
        void Obj(int num, string body)
        {
            while (offsets.Count <= num) offsets.Add(0);
            offsets[num] = w.Pos;
            w.Str($"{num} 0 obj\n{body}\nendobj\n");
        }

        w.Str("%PDF-1.4\n");
        w.Bytes([0x25, 0xe2, 0xe3, 0xcf, 0xd3, 0x0a]);

        var kids = string.Join(" ", Enumerable.Range(0, built.Count).Select(i => $"{4 + 2 * i} 0 R"));
        Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Obj(2, $"<< /Type /Pages /Kids [{kids}] /Count {built.Count} >>");
        var date = creationDate ?? DateTime.UtcNow;
        var info = $"<< /Producer (CAD) /CreationDate ({PdfDate(date)})";
        if (!string.IsNullOrEmpty(title)) info += $" /Title {PdfString(title)}";
        Obj(3, info + " >>");

        for (var i = 0; i < built.Count; i++)
        {
            var (plot, data, compressed, alphas) = built[i];
            var pageNum = 4 + 2 * i;
            var contentNum = pageNum + 1;
            var pw = N3(plot.PageW * PtPerMm);
            var ph = N3(plot.PageH * PtPerMm);
            var res = "";
            if (alphas.Count > 0)
            {
                var gs = string.Join(" ", alphas.Select(a => $"/{a.Name} << /Type /ExtGState /CA {a.Key} /ca {a.Key} >>"));
                res = $"/ExtGState << {gs} >>";
            }
            Obj(pageNum, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pw} {ph}] /Resources << {res} >> /Contents {contentNum} 0 R >>");
            while (offsets.Count <= contentNum) offsets.Add(0);
            offsets[contentNum] = w.Pos;
            var filter = compressed ? " /Filter /FlateDecode" : "";
            w.Str($"{contentNum} 0 obj\n<< /Length {data.Length}{filter} >>\nstream\n");
            w.Bytes(data);
            w.Str("\nendstream\nendobj\n");
        }

        var count = offsets.Count;
        var xref = w.Pos;
        var sb = new StringBuilder();
        sb.Append($"xref\n0 {count}\n0000000000 65535 f\r\n");
        for (var i = 1; i < count; i++) sb.Append($"{offsets[i].ToString("D10", CultureInfo.InvariantCulture)} 00000 n\r\n");
        sb.Append($"trailer\n<< /Size {count} /Root 1 0 R /Info 3 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        w.Str(sb.ToString());
        return w.ToBytes();
    }

    /// <summary>Export display-list items to a one-page PDF.</summary>
    public static byte[] ExportPdf(IReadOnlyList<DisplayItem> items, PlotSettings settings, DateTime? creationDate = null) =>
        ExportPdfPages([(items, settings)], compress: true, settings.Title, creationDate);
}
