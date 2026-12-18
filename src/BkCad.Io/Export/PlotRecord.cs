// Ported from reference/everything/src/cad/src/ui/dialogs.js recordDrawing
// (AGPL-3.0-only): record the visible drawing (optionally only an area) as
// display-list items, in the same draw-order bands the screen uses.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Io.Export;

public static class PlotRecord
{
    /// <summary>
    /// Record the visible drawing (optionally only an area) as display-list
    /// items. pointSize is the size of point markers without a set size
    /// (PDSIZE 0), which on screen is a fixed number of pixels: by default
    /// 1/280 of the area, about 1.5 mm on an A3 page.
    /// </summary>
    public static List<DisplayItem> RecordDrawing(Drawing drawing, SpatialIndex? index,
        double? tol = null, double[]? area = null, double? pointSize = null)
    {
        var view = area ?? index?.Extents() ?? [0, 0, 1, 1];
        var ps = pointSize;
        if (ps == null)
        {
            var v = Math.Max(view[2] - view[0], view[3] - view[1]) / 280;
            if (!double.IsFinite(v) || v == 0) v = 1;
            ps = v;
        }
        var ctx = new EmitContext
        {
            Drawing = drawing,
            Fg = new Rgb(0, 0, 0),
            Tol = tol ?? 0.01,
            Plot = true,
            View = view,
            PointSize = ps.Value,
            Ltscale = drawing.Header.Ltscale != 0 ? drawing.Header.Ltscale : 1,
        };
        List<int> ids;
        if (area != null)
        {
            ids = index?.Search(area[0], area[1], area[2], area[3], true) ?? [];
            var order = new Dictionary<int, int>();
            var i = 0;
            foreach (var e in drawing.Entities) order[e.Id] = i++;
            ids.Sort((a, b) => order.GetValueOrDefault(a) - order.GetValueOrDefault(b));
        }
        else
        {
            ids = drawing.Entities.Select(e => e.Id).ToList();
        }
        // Draw-order bands, as on screen: each band's fills beneath its lines.
        var bands = Display.DrawBands(drawing.Entities);
        var groups = new List<(int Band, List<DisplayItem> Items)>();
        foreach (var id in ids)
        {
            var e = drawing.Get(id);
            if (e == null) continue;
            var sink = new RecordingSink();
            try
            {
                Emit.EmitEntity(e, sink, ctx);
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Plot recording for {e.Type} #{e.Id} failed; the entity is skipped", err);
            }
            groups.Add((bands.Of.GetValueOrDefault(id), sink.Items));
        }
        return Display.BandOrder(groups);
    }

    /// <summary>The plot area for an area mode: the window, the display, or the extents.</summary>
    public static double[] AreaFor(string mode, double[]? window, Func<double[]> cameraBounds,
        SpatialIndex? index)
    {
        if (mode == "window" && window != null) return window;
        if (mode == "display") return cameraBounds();
        return index?.Extents() ?? cameraBounds();
    }
}
