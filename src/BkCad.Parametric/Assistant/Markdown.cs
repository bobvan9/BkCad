// Ported from reference/everything/src/parametric/src/assistant/markdown.ts (AGPL-3.0-only).
// Light Markdown for assistant replies, built as nodes (never HTML text):
// paragraphs, bullet and numbered lists, tables, quotes, rules, fenced code, `code`, **bold**,
// *italic*, links and backslash escapes.

using System.Text;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Assistant;

public static class Markdown
{
    private sealed class Node
    {
        public string? Text;
        public string? Raw;
        public string Tag = "";
        public List<KeyValuePair<string, string>>? Attrs;
        public List<Node>? Children;

        public static Node T(string text) => new() { Text = text };
        public static Node El(string tag) => new() { Tag = tag, Children = new() };
        public string? ClassName { get => AttrOf("class"); set => SetAttr("class", value ?? ""); }
        public Node Append(Node n) { Children!.Add(n); return n; }
        public void AppendAll(IEnumerable<Node> nodes) { Children!.AddRange(nodes); }
        public Node SetAttr(string k, string v)
        {
            Attrs ??= new();
            for (int i = 0; i < Attrs.Count; i++)
                if (Attrs[i].Key == k) { Attrs[i] = new(k, v); return this; }
            Attrs.Add(new(k, v));
            return this;
        }
        public string? AttrOf(string k) => Attrs?.FirstOrDefault(a => a.Key == k).Value;
        public Node? LastElementOrDefault => Children?.LastOrDefault(c => c.Tag.Length > 0);
        public void AppendText(string s) { if (s.Length > 0) Children!.Add(T(s)); }

        public string ToHtml()
        {
            if (Text is not null) return EscapeText(Text);
            if (Raw is not null) return Raw;
            var sb = new StringBuilder();
            sb.Append('<').Append(Tag);
            if (Attrs is not null)
                foreach (var a in Attrs) sb.Append(' ').Append(a.Key).Append("=\"").Append(EscapeAttr(a.Value)).Append('"');
            sb.Append('>');
            if (Tag is "br" or "hr") return sb.ToString();
            if (Children is not null)
                foreach (var c in Children) sb.Append(c.ToHtml());
            sb.Append("</").Append(Tag).Append('>');
            return sb.ToString();
        }
    }

    private static string EscapeText(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string EscapeAttr(string s) => s.Replace("&", "&amp;").Replace("\"", "&quot;");

    private static readonly Regex LINK_OK = new(@"^(?:https?://|mailto:)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // A backslash-escaped mark is that character itself (\* is not an emphasis mark).
    // A link's text and address hold no brackets, so a run of them is not scanned again from each one;
    // an address may hold balanced parentheses, one deep (Fillet_(mechanics)).
    // _emphasis_ only between word boundaries, so names like hole_dia keep their underscores.
    private static readonly Regex INLINE = new(
        @"(\\[\\`*_{}\[\]()#+\-.!|>~]|`[^`\n]+`|\[[^\[\]\n]+\]\((?:[^\s()\[\]]|\([^\s()\[\]]*\))+\)|\*\*\*[^*\n]+\*\*\*|\*\*[^*\n]+\*\*|\*[^*\s][^*\n]*\*|(?<![\p{L}\p{N}_])_[^_\s][^_\n]*_(?![\p{L}\p{N}_]))",
        RegexOptions.Compiled);

    /// <summary>A link the reply may open: web pages and e-mail addresses only (never javascript: or data:).</summary>
    private static Node Link(string text, string url)
    {
        // Absolute addresses only: a relative one would open a page of this app.
        if (!LINK_OK.IsMatch(url)) return Node.T(text);
        var a = Node.El("a").SetAttr("href", url).SetAttr("target", "_blank").SetAttr("rel", "noopener noreferrer");
        a.AppendAll(Inline(text));
        return a;
    }

    private static List<Node> Inline(string text)
    {
        var output = new List<Node>();
        int last = 0;
        foreach (Match m in INLINE.Matches(text))
        {
            if (m.Index > last) output.Add(Node.T(text[last..m.Index]));
            var t = m.Value;
            if (t.StartsWith("\\"))
            {
                output.Add(Node.T(t.Substring(1, 1)));
                last = m.Index + t.Length;
                continue;
            }
            if (t.StartsWith("["))
            {
                var at = t.LastIndexOf("](", StringComparison.Ordinal);
                output.Add(Link(t[1..at], t[(at + 2)..^1]));
                last = m.Index + t.Length;
                continue;
            }
            Node el;
            if (t.StartsWith("`"))
            {
                el = Node.El("code");
                el.AppendText(t[1..^1]);
            }
            else if (t.StartsWith("***"))
            {
                el = Node.El("strong");
                var em = Node.El("em");
                em.AppendAll(Inline(t[3..^3]));
                el.Append(em);
            }
            else if (t.StartsWith("**"))
            {
                el = Node.El("strong");
                el.AppendAll(Inline(t[2..^2]));
            }
            else
            {
                el = Node.El("em");
                el.AppendText(t[1..^1]);
            }
            output.Add(el);
            last = m.Index + t.Length;
        }
        if (last < text.Length) output.Add(Node.T(text[last..]));
        return output;
    }

    /// <summary>A table row's cells: split at pipes, except escaped ones (\|), without the outer pipes.</summary>
    private static string[] Cells(string line)
    {
        var s = line.Trim();
        if (s.StartsWith("|")) s = s[1..];
        s = Regex.Replace(s, @"(?<!\\)\|\z", "");
        return Regex.Split(s, @"(?<!\\)\|").Select(c => c.Trim().Replace("\\|", "|")).ToArray();
    }

    /// <summary>The row of dashes under a table's header, tested trimmed: no trailing \s* to backtrack over a long run of spaces.</summary>
    private static readonly Regex TABLE_RULE = new(@"^\|?\s*:?-+:?\s*(?:\|\s*:?-+:?\s*)*\|?\z", RegexOptions.Compiled);

    /// <summary>A GitHub table: a header row, the row of dashes under it (with the columns' alignment), then rows.</summary>
    private static (Node El, int End)? Table(string[] lines, int at)
    {
        var head = at < lines.Length ? lines[at] : null;
        var rule = at + 1 < lines.Length ? lines[at + 1] : null;
        if (head is null || !head.Contains('|') || rule is null || !rule.Contains('-') || !TABLE_RULE.IsMatch(rule.Trim())) return null;
        var titles = Cells(head);
        var align = Cells(rule).Select(c => c.StartsWith(":") && c.EndsWith(":") ? "center" : c.EndsWith(":") ? "right" : "").ToArray();
        if (titles.Length != align.Length) return null;
        Node Row(string[] texts, string tag)
        {
            var tr = Node.El("tr");
            for (int i = 0; i < titles.Length; i++)
            {
                var cell = Node.El(tag);
                if (align[i].Length > 0) cell.SetAttr("style", $"text-align: {align[i]};");
                cell.AppendAll(Inline(i < texts.Length ? texts[i] : ""));
                tr.Append(cell);
            }
            return tr;
        }
        var t = Node.El("table");
        var thead = Node.El("thead");
        thead.Append(Row(titles, "th"));
        var body = Node.El("tbody");
        int end = at + 2;
        for (; end < lines.Length && lines[end].Contains('|') && lines[end].Trim().Length > 0; end++) body.Append(Row(Cells(lines[end]), "td"));
        t.Append(thead);
        t.Append(body);
        // Wide tables scroll inside the reply rather than widening the panel.
        var wrap = Node.El("div");
        wrap.ClassName = "as-table";
        wrap.Append(t);
        return (wrap, end - 1);
    }

    private static readonly Regex RULE = new(@"^\s{0,3}([-*_])(?:\s*\1){2,}\s*\z", RegexOptions.Compiled);
    private static readonly Regex QUOTE = new(@"^\s{0,3}>\s?(.*)\z", RegexOptions.Compiled);
    private static readonly Regex FENCE = new(@"^\s*```", RegexOptions.Compiled);
    private static readonly Regex BULLET = new(@"^\s*[-*•]\s+(.*)\z", RegexOptions.Compiled);
    private static readonly Regex NUMBERED = new(@"^\s*(\d+)[.)]\s+(.*)\z", RegexOptions.Compiled);
    private static readonly Regex HEADING = new(@"^#{1,6}\s+(.*)\z", RegexOptions.Compiled);
    private static readonly Regex INDENTED = new(@"^\s{2,}", RegexOptions.Compiled);

    /// <summary>depth: quotes inside quotes (a line of a thousand "&gt;" is not a thousand nested quotes).</summary>
    public static string RenderMarkdown(string src, int depth = 0)
    {
        var frag = Node.El("");
        var lines = Regex.Replace(src, "\r\n?", "\n").Split('\n');
        var para = new List<string>();
        Node? listEl = null;
        void Flush()
        {
            if (para.Count == 0) return;
            var p = Node.El("p");
            for (int k = 0; k < para.Count; k++)
            {
                if (k > 0) p.Append(Node.El("br"));
                p.AppendAll(Inline(para[k]));
            }
            frag.Append(p);
            para.Clear();
        }
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (FENCE.IsMatch(line))
            {
                Flush();
                listEl = null;
                var code = new List<string>();
                for (i++; i < lines.Length && !FENCE.IsMatch(lines[i]); i++) code.Add(lines[i]);
                var pre = Node.El("pre");
                pre.AppendText(string.Join("\n", code));
                frag.Append(pre);
                continue;
            }
            var tbl = Table(lines, i);
            if (tbl is { } tb)
            {
                Flush();
                listEl = null;
                frag.Append(tb.El);
                i = tb.End;
                continue;
            }
            // A rule (---, ***) between sections, before a "* " or "- " bullet could take it.
            if (RULE.IsMatch(line))
            {
                Flush();
                listEl = null;
                frag.Append(Node.El("hr"));
                continue;
            }
            if (depth < 3 && QUOTE.IsMatch(line))
            {
                Flush();
                listEl = null;
                var inner = new List<string>();
                var q = QUOTE.Match(line);
                while (q.Success)
                {
                    inner.Add(q.Groups[1].Value);
                    i++;
                    q = i < lines.Length ? QUOTE.Match(lines[i]) : Match.Empty;
                }
                i--;
                var quote = Node.El("blockquote");
                quote.Append(new Node { Raw = RenderMarkdown(string.Join("\n", inner), depth + 1) });
                frag.Append(quote);
                continue;
            }
            var bullet = BULLET.Match(line);
            var numbered = NUMBERED.Match(line);
            if (bullet.Success || numbered.Success)
            {
                Flush();
                var tag = bullet.Success ? "ul" : "ol";
                var li = Node.El("li");
                li.AppendAll(Inline(bullet.Success ? bullet.Groups[1].Value : numbered.Groups[2].Value));
                // A list that starts again (after a blank line or a paragraph) keeps its numbering.
                Node MakeList()
                {
                    var l = Node.El(tag);
                    if (numbered.Success && numbered.Groups[1].Value != "1")
                    {
                        var n = double.Parse(numbered.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                        l.SetAttr("start", Js.Num(n));
                    }
                    return l;
                }
                // An indented item goes in a list inside the item above it, so the outer numbering carries on.
                var parent = INDENTED.IsMatch(line) ? listEl?.LastElementOrDefault : null;
                if (parent is not null)
                {
                    var sub = parent.LastElementOrDefault;
                    if (sub is null || sub.Tag != tag) { sub = MakeList(); parent.Append(sub); }
                    sub.Append(li);
                    continue;
                }
                if (listEl is null || listEl.Tag != tag) { listEl = MakeList(); frag.Append(listEl); }
                listEl.Append(li);
                continue;
            }
            if (line.Trim().Length == 0) { Flush(); listEl = null; continue; }
            var heading = HEADING.Match(line);
            if (heading.Success)
            {
                Flush();
                listEl = null;
                var h = Node.El("p");
                var b = Node.El("strong");
                b.AppendAll(Inline(heading.Groups[1].Value));
                h.Append(b);
                frag.Append(h);
                continue;
            }
            listEl = null;
            para.Add(line);
        }
        Flush();
        var sb = new StringBuilder();
        foreach (var c in frag.Children!) sb.Append(c.ToHtml());
        return sb.ToString();
    }
}
