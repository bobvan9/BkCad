using BkCad.Core;

namespace BkCad.Io;

/// <summary>What an import noticed about the source file beyond the drawing it produced.</summary>
public sealed class ImportReport
{
    private readonly List<string> _missingFonts = new();
    private readonly Dictionary<string, int> _skipped = new(StringComparer.OrdinalIgnoreCase);
    private int _skippedCount;

    /// <summary>Font files used text styles refer to that are missing or cannot be loaded.</summary>
    public IReadOnlyList<string> MissingFonts => _missingFonts;

    /// <summary>Objects left out during import because BkCad has no equivalent for them, with their counts.</summary>
    public IReadOnlyDictionary<string, int> SkippedEntities => _skipped;

    /// <summary>Total number of skipped objects across all kinds.</summary>
    public int SkippedEntityCount => _skippedCount;

    /// <summary>The skipped kinds with counts, e.g. "SOLID ×2, 3DFACE ×1".</summary>
    public string SkippedSummary => string.Join(", ", _skipped.Select(p => $"{p.Key} ×{p.Value}"));

    internal void AddMissingFont(string name)
    {
        if (!_missingFonts.Contains(name, StringComparer.OrdinalIgnoreCase)) _missingFonts.Add(name);
    }

    internal void AddSkipped(string kind, int count = 1)
    {
        if (count <= 0) return;
        if (string.IsNullOrWhiteSpace(kind)) kind = "Unknown";
        _skipped.TryGetValue(kind, out var existing);
        _skipped[kind] = existing + count;
        _skippedCount += count;
    }
}

internal static class ImportFonts
{
    public static void ReportMissingFonts(
        ImportReport report,
        Drawing drawing,
        string? drawingDirectory,
        IEnumerable<(string Style, string? Font, string? BigFont)> sourceStyles)
    {
        var styles = new Dictionary<string, (string? Font, string? BigFont)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (style, font, bigFont) in sourceStyles)
            if (!string.IsNullOrWhiteSpace(style)) styles.TryAdd(style, (font, bigFont));

        foreach (var style in UsedTextStyles(drawing))
        {
            if (!styles.TryGetValue(style, out var source)) continue;
            foreach (var raw in new[] { source.Font, source.BigFont })
            {
                var value = (raw ?? "").Trim().Trim('"');
                var name = FontName(value);
                // Shape fonts (.shx, or a bare name like "txt") cannot be loaded;
                // the 2D renderer substitutes the built-in stroke font and system
                // glyphs, so only a missing TrueType/OpenType file is worth reporting.
                if (name.Length == 0 || IsShapeFont(name)) continue;
                if (IsFontAvailable(value, name, drawingDirectory)) continue;
                report.AddMissingFont(name);
            }
        }
    }

    private static string FontName(string value)
    {
        var cut = value.LastIndexOfAny(['\\', '/']);
        return (cut >= 0 ? value[(cut + 1)..] : value).Trim();
    }

    private static bool IsShapeFont(string name)
    {
        var ext = Path.GetExtension(name);
        return ext.Length == 0 || ext.Equals(".shx", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFontAvailable(string raw, string name, string? drawingDirectory)
    {
        if (File.Exists(raw)) return true;
        foreach (var dir in FontDirectories(drawingDirectory))
            if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, name))) return true;
        return false;
    }

    private static IEnumerable<string> FontDirectories(string? drawingDirectory)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length > 0) yield return Path.Combine(local, "Microsoft", "Windows", "Fonts");
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (fonts.Length > 0) yield return fonts;
        if (!string.IsNullOrEmpty(drawingDirectory)) yield return drawingDirectory;
    }

    private static List<string> UsedTextStyles(Drawing d)
    {
        var styles = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? style)
        {
            if (string.IsNullOrWhiteSpace(style)) return;
            var name = style.Trim();
            if (seen.Add(name)) styles.Add(name);
        }

        string DimTextStyle(string? dimStyle)
        {
            if (!string.IsNullOrWhiteSpace(dimStyle))
            {
                if (d.DimStyles.TryGetValue(dimStyle, out var ds)) return ds.TextStyle;
                foreach (var pair in d.DimStyles)
                    if (string.Equals(pair.Key, dimStyle, StringComparison.OrdinalIgnoreCase)) return pair.Value.TextStyle;
            }
            return "Standard";
        }

        Block? BlockNamed(string name)
        {
            if (d.Blocks.TryGetValue(name, out var block)) return block;
            foreach (var pair in d.Blocks)
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            return null;
        }

        void Visit(Entity e)
        {
            switch (e)
            {
                case TextEntity t:
                    Add(t.Style);
                    break;
                case MTextEntity m:
                    Add(m.Style);
                    break;
                case DimensionEntity dm:
                    Add(DimTextStyle(dm.Style));
                    break;
                case LeaderEntity ld:
                    Add(DimTextStyle(ld.Style));
                    break;
                case InsertEntity ins:
                    if (string.IsNullOrEmpty(ins.Name) || !blocks.Add(ins.Name)) break;
                    if (BlockNamed(ins.Name) is { } block)
                        foreach (var child in block.Entities) Visit(child);
                    break;
            }
        }

        foreach (var e in d.Entities) Visit(e);
        return styles;
    }
}
