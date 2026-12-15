// Ported from reference/everything/src/parametric/tests/assistant-markdown.test.ts (AGPL-3.0-only).
// The assistant's light Markdown renderer: text stays text, lists keep their
// numbering, tables carry alignment, links are web/mail only.

using System.Diagnostics;
using BkCad.Parametric.Assistant;

namespace BkCad.Parametric.Tests;

public class AssistantMarkdownTests
{
    private static string Html(string src) => Markdown.RenderMarkdown(src);

    [Fact]
    public void KeepsUnderscoresInsideNamesAndExpressions()
    {
        Assert.Equal("<p>Set hole_dia and plate_w to 5.</p>", Html("Set hole_dia and plate_w to 5."));
        Assert.Equal("<p>Use <code>=Width/2</code> for <em>half</em> the width.</p>", Html("Use `=Width/2` for _half_ the width."));
    }

    [Fact]
    public void NeverBuildsMarkupFromTheText()
    {
        Assert.Equal("<p>&lt;img src=x onerror=alert(1)&gt; <strong>&lt;b&gt;x&lt;/b&gt;</strong></p>", Html("<img src=x onerror=alert(1)> **<b>x</b>**"));
    }

    [Fact]
    public void KeepsTheNumberingOfAListSplitBySubBulletsOrBlankLines()
    {
        Assert.Equal("<ol><li>Sketch<ul><li>a rectangle</li><li>two circles</li></ul></li><li>Extrude</li></ol>",
            Html("1. Sketch\n   - a rectangle\n   - two circles\n2. Extrude"));
        Assert.Equal("<ul><li><strong>Plate</strong><ul><li>100 mm</li></ul></li></ul>", Html("- **Plate**\n  - 100 mm"));
        Assert.Equal("<ol><li>Sketch</li></ol><ol start=\"2\"><li>Extrude</li></ol>", Html("1. Sketch\n\n2. Extrude"));
    }

    [Fact]
    public void RendersTablesWithTheirColumnsAlignmentAndLeavesLonePipesAsText()
    {
        Assert.Equal(
            "<p>Key sizes:</p><div class=\"as-table\"><table><thead><tr><th>Feature</th><th style=\"text-align: right;\">Size</th></tr></thead>"
            + "<tbody><tr><td>Plate</td><td style=\"text-align: right;\"><strong>100</strong> × 60 mm</td></tr><tr><td>Holes</td><td style=\"text-align: right;\">4 × Ø5.5 mm</td></tr></tbody></table></div><p>Done.</p>",
            Html("Key sizes:\n\n| Feature | Size |\n|---|---:|\n| Plate | **100** × 60 mm |\n| Holes | 4 × Ø5.5 mm |\n\nDone."));
        // A row with fewer cells is padded; an escaped pipe stays in its cell.
        Assert.Equal("<div class=\"as-table\"><table><thead><tr><th>a</th><th>b</th></tr></thead><tbody><tr><td>x | y</td><td></td></tr></tbody></table></div>",
            Html("a | b\n--|--\nx \\| y"));
        // Not a table: no rule under the first row, or a different number of columns.
        Assert.Equal("<p>Use A | B here.</p>", Html("Use A | B here."));
        Assert.Equal("<p>| a | b |<br>|---|<br>| 1 | 2 |</p>", Html("| a | b |\n|---|\n| 1 | 2 |"));
        // A long run of spaces after a dash is no slower to reject than any other line.
        var t0 = Stopwatch.StartNew();
        Html("a | b\n-" + new string(' ', 50000) + "x");
        Assert.True(t0.ElapsedMilliseconds < 500);
    }

    [Fact]
    public void RendersLinksToWebPagesAndEMailOnlyAndBackslashEscapesAsTheCharacter()
    {
        Assert.Equal(
            "<p>See <a href=\"https://example.com/a_b\" target=\"_blank\" rel=\"noopener noreferrer\">the guide</a> or "
            + "<a href=\"mailto:a@b.c\" target=\"_blank\" rel=\"noopener noreferrer\">mail</a>.</p>",
            Html("See [the guide](https://example.com/a_b) or [mail](mailto:a@b.c)."));
        Assert.Equal("<p>x y z</p>", Html("[x](javascript:alert`1`) [y](data:text/html,hi) [z](/files/part)"));
        Assert.Equal("<p>2 * 3 * 4, hole_dia and [not a link](x)</p>", Html("2 \\* 3 \\* 4, hole\\_dia and \\[not a link\\](x)"));
        Assert.Equal("<p><strong><em>Note:</em></strong> done</p>", Html("***Note:*** done"));
        Assert.Equal(
            "<p>A <a href=\"https://en.wikipedia.org/wiki/Fillet_(mechanics)\" target=\"_blank\" rel=\"noopener noreferrer\">fillet</a> (rounded edge).</p>",
            Html("A [fillet](https://en.wikipedia.org/wiki/Fillet_(mechanics)) (rounded edge)."));
        // Runs of brackets are rejected as quickly as any other text.
        var t0 = Stopwatch.StartNew();
        Html(string.Concat(Enumerable.Repeat("[a](", 20000)) + "\n" + new string('[', 20000) + string.Concat(Enumerable.Repeat("](", 5000)) + "\n[a](" + string.Concat(Enumerable.Repeat("(x", 20000)) + "\n[a](x" + string.Concat(Enumerable.Repeat("()", 20000)));
        Assert.True(t0.ElapsedMilliseconds < 500, $"took {t0.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void RendersQuotesAndRulesAndLeavesABulletThatIsNotARuleABullet()
    {
        Assert.Equal(
            "<p>Done.</p><hr><blockquote><p><strong>Note:</strong> check the<br>wall thickness</p></blockquote><p>Next</p>",
            Html("Done.\n\n---\n\n> **Note:** check the\n> wall thickness\n\nNext"));
        Assert.Equal("<hr><ul><li>item</li></ul>", Html("* * *\n* item"));
        // Quotes nest a few levels deep; past that the marks are text.
        var deep = Html(new string('>', 5000) + " x");
        Assert.Equal(3, CountOccurrences(deep, "<blockquote>"));
    }

    private static int CountOccurrences(string s, string sub)
    {
        int n = 0;
        for (int i = s.IndexOf(sub, StringComparison.Ordinal); i >= 0; i = s.IndexOf(sub, i + sub.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
