// Ported from reference/everything/src/parametric/src/app/fea/report.ts (AGPL-3.0-only).
// The results summary as a CSV file or a printable report (HTML in a new
// window, printed or saved as PDF by the browser).

using System.Text;

namespace BkCad.Parametric.App;

public sealed class Line
{
    public string Section { get; set; } = "";
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Unit { get; set; } = "";
}

public static class FeaReport
{
    private static readonly string Q = ((char)34).ToString();
    private static readonly string Nl = ((char)10).ToString();

    public static string CsvCell(string v)
        => v.IndexOfAny(new[] { (char)34, (char)44, (char)10 }) >= 0 ? Q + v.Replace(Q, Q + Q) + Q : v;

    public static string SummaryCsv(List<Line> rows)
    {
        var lines = new List<string> { "Section,Quantity,Value,Unit" };
        foreach (var r in rows)
            lines.Add(string.Join(",", new[] { CsvCell(r.Section), CsvCell(r.Name), CsvCell(r.Value), CsvCell(r.Unit) }));
        return string.Join(Nl, lines) + Nl;
    }

    public static string Esc(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private const string Style =
        """
        body{font:13px/1.45 system-ui,sans-serif;margin:24px;color:#111}h1{font-size:20px}h2{font-size:15px;margin:18px 0 6px;border-bottom:1px solid #ccc}
        table{border-collapse:collapse;width:100%}th{text-align:left;font-weight:500;width:45%;padding:3px 8px 3px 0;color:#333}td{padding:3px 0}
        img{max-width:100%;border:1px solid #ddd;margin-top:8px}figure{margin:0}figcaption{color:#333;margin-top:4px}.note{color:#555;font-size:12px;margin-top:18px}
        h2{break-after:avoid}tr,figure,.note{break-inside:avoid}
        """;

    private const string Note =
        """<p class="note">Linear static analysis: small displacements, linear elastic isotropic material, no contact. Stresses at sharp inner corners and at the edges of fixed faces can grow without bound as the mesh is refined (stress singularities); judge them by the stresses a little away from such spots.</p></body></html>""";

    public static string ReportHtml(string title, List<Line> rows, string? image, string caption = "")
    {
        var sections = rows.Select(r => r.Section).Distinct().ToList();
        var bodyBuilder = new StringBuilder();
        foreach (var s in sections)
        {
            bodyBuilder.Append("<h2>").Append(Esc(s)).Append("</h2><table>");
            foreach (var r in rows.Where(r => r.Section == s))
            {
                bodyBuilder.Append("<tr><th>").Append(Esc(r.Name)).Append("</th><td>").Append(Esc(r.Value));
                if (r.Unit != "") bodyBuilder.Append(' ').Append(Esc(r.Unit));
                bodyBuilder.Append("</td></tr>");
            }
            bodyBuilder.Append("</table>");
        }
        var body = bodyBuilder.ToString();
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html><head><meta charset=").Append(Q).Append("utf-8").Append(Q).Append("><title>")
            .Append(Esc(title)).Append("</title><style>\n").Append(Style).Append("</style></head><body><h1>").Append(Esc(title)).Append("</h1>");
        if (!string.IsNullOrEmpty(image))
        {
            var cap = caption != "" ? caption : "Result plot";
            sb.Append("<figure><img src=").Append(Q).Append(image).Append(Q).Append(" alt=").Append(Q).Append(Esc(cap)).Append(Q).Append(">");
            if (caption != "") sb.Append("<figcaption>").Append(Esc(caption)).Append("</figcaption>");
            sb.Append("</figure>");
        }
        sb.Append(body).Append('\n').Append(Note);
        return sb.ToString();
    }
}
