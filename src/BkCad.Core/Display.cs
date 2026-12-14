// Ported from reference/everything/src/cad/src/core/display.js (AGPL-3.0-only).
//
// Display lists: the resolved, world-space drawing primitives an entity
// turns into. The Skia renderer, exporters and the plot preview all consume
// the same records, so what is printed matches what is on screen.
//
// A sink receives two kinds of primitives:
//
//   sink.Line(pts, closed, style)
//     pts     flat [x0, y0, x1, y1, ...] world coordinates (at least 2 points)
//     closed  join the last point back to the first
//
//   sink.Fill(rings, style)
//     rings   array of flat [x, y, ...] rings; rings[0] is the outer boundary,
//             the rest are holes (non-overlapping, already nested correctly)
//
//   style = {
//     rgb:     Rgb          resolved (index 7 already mapped)
//     aci7:    boolean      true when the color came from index 7, so exporters
//                           can print it black on white paper
//     lw:      number       lineweight in hundredths of a millimetre (resolved, >= 0)
//     pattern: double[]     linetype pattern in drawing units, already multiplied
//                           by the global and entity linetype scales ([] = solid)
//     basePattern: double[] the linetype's own pattern (same array object for
//                           every use of a linetype, so renderers can key on it)
//     ltscale: number       factor that turns basePattern into pattern
//     lwIndex: number       index of `lw` in LINEWEIGHTS (renderer lookup)
//     id:      number       id of the top-level entity that produced the primitive
//     alpha:   number       0..1 opacity (from layer transparency)
//   }

namespace BkCad.Core;

/// <summary>Fully resolved style of a display primitive (see the module comment).</summary>
public sealed record DisplayStyle
{
    public Rgb Rgb { get; init; } = new(255, 255, 255);
    public bool Aci7 { get; init; }
    public double Lw { get; init; }
    public double[] Pattern { get; init; } = [];
    public double[] BasePattern { get; init; } = [];
    public double Ltscale { get; init; } = 1;
    public int LwIndex { get; init; }
    public int Id { get; init; }
    public double Alpha { get; init; } = 1;
}

/// <summary>Consumer of display primitives (screen renderer, exporters, bounds).</summary>
public interface IDisplaySink
{
    void Line(double[] pts, bool closed, DisplayStyle style);

    void Fill(double[][] rings, DisplayStyle style);

    void Segs(double[] segs, DisplayStyle style)
    {
        for (var i = 0; i + 3 < segs.Length; i += 4)
            Line([segs[i], segs[i + 1], segs[i + 2], segs[i + 3]], false, style);
    }
}

public abstract class DisplayItem
{
    public required DisplayStyle Style { get; init; }
}

public sealed class LineItem : DisplayItem
{
    public required double[] Pts { get; init; }
    public bool Closed { get; init; }
}

public sealed class FillItem : DisplayItem
{
    public required double[][] Rings { get; init; }
}

/// <summary>A sink that records primitives into a list, for exporters and tests.</summary>
public sealed class RecordingSink : IDisplaySink
{
    public List<DisplayItem> Items { get; } = new();

    public void Line(double[] pts, bool closed, DisplayStyle style) =>
        Items.Add(new LineItem { Pts = (double[])pts.Clone(), Closed = closed, Style = style });

    public void Fill(double[][] rings, DisplayStyle style) =>
        Items.Add(new FillItem { Rings = rings.Select(r => (double[])r.Clone()).ToArray(), Style = style });
}

public static class Display
{
    /// <summary>Bounding box [minX, minY, maxX, maxY] of recorded items, or null.</summary>
    public static double[]? RecordedBounds(IEnumerable<DisplayItem> items)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        void Add(double[] p)
        {
            for (var i = 0; i + 1 < p.Length; i += 2)
            {
                var x = p[i];
                var y = p[i + 1];
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        }
        foreach (var it in items)
        {
            if (it is LineItem l) Add(l.Pts);
            else if (it is FillItem f) foreach (var r in f.Rings) Add(r);
        }
        return x0 == double.PositiveInfinity ? null : [x0, y0, x1, y1];
    }

    /// <summary>
    /// Draw-order bands. Within a band fills are drawn beneath lines, so a hatch
    /// never hides its own boundary. Objects whose order was set with DRAWORDER
    /// carry an OrderGroup; each run of consecutive objects (in draw order) with
    /// the same OrderGroup, or with none, is a band drawn wholly over the earlier
    /// ones. Drawings that never used DRAWORDER are one band.
    /// </summary>
    public static DrawBandsEnd DrawBands(IEnumerable<Entity> entities)
    {
        var end = new DrawBandsEnd();
        var first = true;
        foreach (var e in entities)
        {
            var k = e.OrderGroup;
            if (first) first = false;
            else if (k != end.Key) end.Band++;
            end.Key = k;
            if (end.Band != 0) end.Of[e.Id] = end.Band;
        }
        end.Started = !first;
        return end;
    }

    /// <summary>Band of an object appended after the last run `end` (from DrawBands), which it updates.</summary>
    public static int NextBand(DrawBandsEnd end, Entity ent)
    {
        var k = ent.OrderGroup;
        if (k != end.Key)
        {
            if (end.Started) end.Band++;
            end.Key = k;
        }
        end.Started = true;
        return end.Band;
    }

    /// <summary>
    /// Items recorded per object, reordered as the screen draws them: band by
    /// band, each band's fills beneath its lines.
    /// groups: (band, items) in draw order (bands ascending).
    /// </summary>
    public static List<DisplayItem> BandOrder(IEnumerable<(int Band, List<DisplayItem> Items)> groups)
    {
        var output = new List<DisplayItem>();
        var lines = new List<DisplayItem>();
        var band = 0;
        foreach (var (gBand, items) in groups)
        {
            if (gBand != band)
            {
                output.AddRange(lines);
                lines.Clear();
                band = gBand;
            }
            foreach (var it in items) (it is FillItem ? output : lines).Add(it);
        }
        output.AddRange(lines);
        return output;
    }

    /// <summary>
    /// Names of the blocks whose content depends on any of `names`: those blocks
    /// and every block that inserts one of them, directly or nested.
    /// </summary>
    public static HashSet<string> BlocksUsing(Drawing drawing, IEnumerable<string> names)
    {
        var parents = new Dictionary<string, List<string>>();
        foreach (var (bn, b) in drawing.Blocks)
        {
            foreach (var e in b.Entities)
            {
                if (e is not InsertEntity ins) continue;
                if (!parents.TryGetValue(ins.Name, out var list)) parents[ins.Name] = list = new List<string>();
                list.Add(bn);
            }
        }
        var output = new HashSet<string>(names);
        var todo = new Stack<string>(output);
        while (todo.Count > 0)
        {
            if (!parents.TryGetValue(todo.Pop(), out var ps)) continue;
            foreach (var p in ps)
                if (output.Add(p))
                    todo.Push(p);
        }
        return output;
    }

    /// <summary>True when a model space reference other than those in `skip` uses one of `blocks`.</summary>
    public static bool BlocksReferenced(Drawing drawing, HashSet<string> blocks, HashSet<int>? skip = null)
    {
        foreach (var e in drawing.Entities)
            if (e is InsertEntity ins && blocks.Contains(ins.Name) && !(skip?.Contains(ins.Id) ?? false))
                return true;
        return false;
    }
}

/// <summary>Last band run of DrawBands, used by NextBand.</summary>
public sealed class DrawBandsEnd
{
    public Dictionary<int, int> Of { get; } = new();
    public int Band;
    public int? Key;
    public bool Started;
}
