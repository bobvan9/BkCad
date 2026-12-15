// Ported from reference/everything/src/parametric/src/drawing/tables.ts (AGPL-3.0-only).
// Tables and balloons on drawing sheets: an assembly's bill of materials and a weldment's
// cut list as tables of fixed column widths (so a table keeps its place and size as its rows
// change), item balloons with their leaders, and where automatic balloons go around a view.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Drawing;

public sealed class TableSpec
{
    public List<string> Header { get; set; } = new();
    /// <summary>Column widths in sheet millimetres.</summary>
    public double[] Widths { get; set; } = Array.Empty<double>();
    public List<string[]> Rows { get; set; } = new();
    /// <summary>Alignment of each column's values (absent: start).</summary>
    public string[]? Align { get; set; }

    public TableSpec CloneWithRows(List<string[]> rows) => new()
    {
        Header = new List<string>(Header), Widths = (double[])Widths.Clone(), Rows = rows,
        Align = Align is null ? null : (string[])Align.Clone(),
    };
}

public sealed class TableCell
{
    public string S { get; set; } = "";
    public double Size { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public bool Bold { get; set; }
    public string Anchor { get; set; } = "start";
}

public sealed class TableLayout
{
    public double[] Box { get; set; } = new double[4];
    public List<double> Cols { get; set; } = new();
    public List<double> Rows { get; set; } = new();
    public List<TableCell> Texts { get; set; } = new();
}

public sealed class SheetRoom
{
    public double Top { get; set; }
    public double Bottom { get; set; }
    public double Left { get; set; }
    public double Right { get; set; }
}

public sealed class TablePart
{
    public TableSpec T { get; set; } = new();
    public Vec2 At { get; set; }
}

public sealed class TableSplit
{
    public List<TablePart> Parts { get; set; } = new();
    public double[] Box { get; set; } = new double[4];
    public bool Fits { get; set; }
}

public sealed class DrawTableResult
{
    public double[] Box { get; set; } = new double[4];
    public bool Fits { get; set; }
}

public sealed class AutoBalloon
{
    public int Item { get; set; }
    public DrawingRef Ref { get; set; } = new();
    public Vec2 At { get; set; }
}

public static class Tables
{
    public const double TABLE_ROW_H = 6;
    public const double TABLE_TEXT = 2.5;
    private const double PAD = 1.2;
    private const double MIN_TEXT = 1.6;

    public static (double W, double H) TableSize(TableSpec t)
    {
        double w = 0;
        foreach (var x in t.Widths) w += x;
        return (w, (t.Rows.Count + 1) * TABLE_ROW_H);
    }

    /// <summary>The top left corner of a table placed at `at` (its top left, or with 'bottomRight' its bottom right corner).</summary>
    public static Vec2 TableOrigin(TableSpec t, Vec2 at, string? anchor = null)
    {
        if (anchor != "bottomRight") return at;
        var (w, h) = TableSize(t);
        return new Vec2(at.X - w, at.Y - h);
    }

    /// <summary>A value fitted to a cell: shrunk down to a legible size, then cut short.</summary>
    public static (string S, double Size) FitCell(string s, double room, double size, bool bold = false)
    {
        var w = Pdf.TextWidth(s, size, bold);
        if (w <= room) return (s, size);
        size = Math.Max(MIN_TEXT, (size * room) / w);
        if (Pdf.TextWidth(s, size, bold) <= room + 1e-9) return (s, size);
        var n = s.Length;
        while (n > 0 && Pdf.TextWidth(s.Substring(0, n).TrimEnd() + (char)0x2026, size, bold) > room) n--;
        return (s.Substring(0, n).TrimEnd() + (char)0x2026, size);
    }

    /// <summary>
    /// Where every cell of a table is: the column edges, the row edges (the header first) and each
    /// value's text position. Pure, for drawing and for tests.
    /// </summary>
    public static TableLayout LayoutTable(TableSpec t, Vec2 at, string? anchor = null)
    {
        var o = TableOrigin(t, at, anchor);
        double x0 = o.X, y0 = o.Y;
        var (w, h) = TableSize(t);
        var cols = new List<double> { x0 };
        foreach (var cw in t.Widths) cols.Add(cols[cols.Count - 1] + cw);
        var rows = new List<double>();
        for (var i = 0; i <= t.Rows.Count + 1; i++) rows.Add(y0 + i * TABLE_ROW_H);
        TableCell Cell(int r, int c, string s, bool bold, string align)
        {
            var room = t.Widths[c] - 2 * PAD;
            var f = FitCell(s, room, TABLE_TEXT, bold);
            var x = align == "middle" ? (cols[c] + cols[c + 1]) / 2 : align == "end" ? cols[c + 1] - PAD : cols[c] + PAD;
            return new TableCell { S = f.S, Size = f.Size, X = x, Y = rows[r] + TABLE_ROW_H / 2 + f.Size * 0.36, Bold = bold, Anchor = align };
        }
        var texts = new List<TableCell>();
        for (var c = 0; c < t.Header.Count; c++) texts.Add(Cell(0, c, t.Header[c], true, "middle"));
        for (var r = 0; r < t.Rows.Count; r++)
        {
            var row = t.Rows[r];
            for (var c = 0; c < row.Length; c++)
                texts.Add(Cell(r + 1, c, row[c], false, t.Align != null && c < t.Align.Length ? t.Align[c] : "start"));
        }
        return new TableLayout { Box = new[] { x0, y0, x0 + w, y0 + h }, Cols = cols, Rows = rows, Texts = texts };
    }

    /// <summary>The gap between the columns of a table split to fit the sheet.</summary>
    public const double TABLE_SPLIT_GAP = 4;

    /// <summary>
    /// A table cut into columns that fit between `top` and `bottom` (the sheet's border): each with
    /// the header again, the first where the table is placed and the next ones beside it, to the
    /// left of a table placed by its bottom right corner (each standing on the same line), else to
    /// its right. `fits` is false when even so they reach past `left` or `right`, or a single row
    /// does not fit.
    /// </summary>
    public static TableSplit SplitTable(TableSpec t, Vec2 at, string? anchor, SheetRoom room)
    {
        var avail = anchor == "bottomRight" ? at.Y - room.Top : room.Bottom - at.Y;
        var per = Math.Floor(avail / TABLE_ROW_H + 1e-9) - 1;
        var whole = TableSize(t);
        if (whole.H <= avail + 1e-9 || per < 1)
        {
            var L = LayoutTable(t, at, anchor);
            var b = L.Box;
            return new TableSplit
            {
                Parts = new List<TablePart> { new() { T = t, At = at } },
                Box = b,
                Fits = whole.H <= avail + 1e-9 && b[0] >= room.Left - 1e-9 && b[2] <= room.Right + 1e-9,
            };
        }
        var parts = new List<TablePart>();
        var step = whole.W + TABLE_SPLIT_GAP;
        var k = 0;
        for (var i = 0; i < t.Rows.Count; i += (int)per, k++)
        {
            var dx = anchor == "bottomRight" ? -k * step : k * step;
            var rows = t.Rows.GetRange(i, Math.Min((int)per, t.Rows.Count - i));
            parts.Add(new TablePart { T = t.CloneWithRows(rows), At = new Vec2(at.X + dx, at.Y) });
        }
        var boxes = parts.Select(p => LayoutTable(p.T, p.At, anchor).Box).ToList();
        var box = new[]
        {
            boxes.Min(b => b[0]), boxes.Min(b => b[1]), boxes.Max(b => b[2]), boxes.Max(b => b[3]),
        };
        return new TableSplit
        {
            Parts = parts, Box = box,
            Fits = box[0] >= room.Left - 1e-9 && box[2] <= room.Right + 1e-9,
        };
    }

    /// <summary>Draws a table (split into columns to stay inside `room`, the sheet's border, when given); returns its box and whether it fits.</summary>
    public static DrawTableResult DrawTable(List<Item> items, TableSpec t, Vec2 at, string? anchor = null, SheetRoom? room = null)
    {
        TableSplit split;
        if (room != null) split = SplitTable(t, at, anchor, room);
        else
        {
            split = new TableSplit
            {
                Parts = new List<TablePart> { new() { T = t, At = at } },
                Box = LayoutTable(t, at, anchor).Box,
                Fits = true,
            };
        }
        foreach (var part in split.Parts)
        {
            var L = LayoutTable(part.T, part.At, anchor);
            double x0 = L.Box[0], y0 = L.Box[1], x1 = L.Box[2], y1 = L.Box[3];
            items.Add(new Item { T = "rect", X = x0, Y = y0, W = x1 - x0, H = y1 - y0, Sw = 0.35 });
            for (var i = 1; i < L.Rows.Count - 1; i++)
            {
                var y = L.Rows[i];
                items.Add(new Item { T = "line", X1 = x0, Y1 = y, X2 = x1, Y2 = y, W = i == 1 ? 0.35 : 0.18 });
            }
            for (var i = 1; i < L.Cols.Count - 1; i++)
            {
                var x = L.Cols[i];
                items.Add(new Item { T = "line", X1 = x, Y1 = y0, X2 = x, Y2 = y1, W = 0.18 });
            }
            foreach (var c in L.Texts)
                if (c.S.Length > 0)
                    items.Add(new Item
                    {
                        T = "text", Text = c.S, X = c.X, Y = c.Y, Size = c.Size, Bold = c.Bold ? true : null, Anchor = c.Anchor,
                    });
        }
        return new DrawTableResult { Box = split.Box, Fits = split.Fits };
    }

    /// <summary>The bill of materials table: item number, part, material and quantity.</summary>
    public static TableSpec BomTable(List<BomRow> rows)
    {
        return new TableSpec
        {
            Header = new List<string> { "ITEM NO.", "PART NUMBER", "MATERIAL", "QTY." },
            Widths = new double[] { 16, 52, 44, 14 },
            Rows = rows.Select(r => new[]
            {
                Js.Num(r.Item), r.Name, !string.IsNullOrEmpty(r.Description) ? r.Description : !string.IsNullOrEmpty(r.Material) ? r.Material! : "", Js.Num(r.Qty),
            }).ToList(),
            Align = new[] { "middle", "start", "start", "middle" },
        };
    }

    /// <summary>
    /// The cut list table from the cut list's rows as text (cutListRows in src/model/weldments.ts:
    /// item, quantity, description, length, angle 1, angle 2, ...).
    /// </summary>
    public static TableSpec CutListTable(List<string[]> rows, string lengthUnit)
    {
        return new TableSpec
        {
            Header = new List<string> { "ITEM NO.", "QTY.", "DESCRIPTION", $"LENGTH ({lengthUnit})", "ANGLE1", "ANGLE2" },
            Widths = new double[] { 14, 10, 50, 22, 15, 15 },
            Rows = rows.Select(r => new[] { r[0], r[1], r[2], r[3], $"{r[4]}{(char)0x00B0}", $"{r[5]}{(char)0x00B0}" }).ToList(),
            Align = new[] { "middle", "middle", "start", "end", "end", "end" },
        };
    }

    // ---------- balloons ----------

    public const double BALLOON_R = 3.5;
    private const double BALLOON_TEXT = 3.5;

    /// <summary>The bill of materials row (item number) an edge of a view belongs to.</summary>
    public static int? ItemOfEdge(string edge, List<BomRow> rows)
    {
        foreach (var r in rows)
            if (r.Prefixes.Any(p => edge.StartsWith(p, StringComparison.Ordinal))) return r.Item;
        return null;
    }

    /// <summary>
    /// Where a balloon's leader meets its edge: on a line where it was attached (`t`, a fraction of
    /// it from its start; absent: its middle), the point of a circle nearest the balloon, an arc's middle.
    /// </summary>
    public static Vec2 BalloonTip(Geo g, Vec2 at, double? t = null)
    {
        if (g.Kind == "point") return g.P;
        if (g.Kind == "line")
        {
            var k = t ?? 0.5;
            return new Vec2(g.A.X + (g.B.X - g.A.X) * k, g.A.Y + (g.B.Y - g.A.Y) * k);
        }
        if (!g.Full) return g.M;
        double dx = at.X - g.C.X, dy = at.Y - g.C.Y;
        var l = double.Hypot(dx, dy);
        if (l == 0) l = 1;
        return new Vec2(g.C.X + (dx / l) * g.R, g.C.Y + (dy / l) * g.R);
    }

    /// <summary>A balloon: the item number in a circle, with a leader ending in a dot on its edge. Returns its box.</summary>
    public static double[] DrawBalloon(List<Item> items, string text, Vec2 at, Vec2? tip, string? color = null)
    {
        var R = BALLOON_R;
        items.Add(new Item { T = "circle", Cx = at.X, Cy = at.Y, R = R, W = 0.25, Color = color });
        var w = Pdf.TextWidth(text, BALLOON_TEXT);
        var size = w > 2 * R - 1.4 ? (BALLOON_TEXT * (2 * R - 1.4)) / w : BALLOON_TEXT;
        items.Add(new Item { T = "text", Text = text, X = at.X, Y = at.Y + size * 0.36, Size = size, Anchor = "middle", Color = color });
        if (tip != null)
        {
            double dx = tip.Value.X - at.X, dy = tip.Value.Y - at.Y;
            var l = double.Hypot(dx, dy);
            if (l > R + 0.5)
            {
                items.Add(new Item { T = "line", X1 = at.X + (dx / l) * R, Y1 = at.Y + (dy / l) * R, X2 = tip.Value.X, Y2 = tip.Value.Y, W = 0.18, Color = color });
                items.Add(new Item { T = "circle", Cx = tip.Value.X, Cy = tip.Value.Y, R = 0.3, W = 0.6, Color = color });
            }
        }
        return new[] { at.X - R, at.Y - R, at.X + R, at.Y + R };
    }

    private sealed class AutoPick
    {
        public int Item { get; set; }
        public string Edge { get; set; } = "";
        public Vec2 Tip { get; set; }
        public double T { get; set; }
    }

    /// <summary>
    /// Automatic balloons for a view: one per bill of materials row seen in it (and not in
    /// `skip`), on an edge of one of the row's components toward the outside of the view, placed
    /// on a ring around the view (`bounds`, view coordinates) and spread so they do not touch.
    /// `s` is the view's scale (sheet millimetres per view unit); `clear` how far the ring stays
    /// from the view on the sheet, left, top, right and bottom (past its dimensions and label).
    /// Positions are view coordinates.
    /// </summary>
    public static List<AutoBalloon> AutoBalloons(
        List<Prim> prims, List<BomRow> rows, double[] bounds, double s, HashSet<int>? skip = null, double[]? clear = null)
    {
        skip ??= new HashSet<int>();
        clear ??= new double[] { 10, 10, 10, 10 };
        double bx0 = bounds[0], by0 = bounds[1], bx1 = bounds[2], by1 = bounds[3];
        var c = new Vec2((bx0 + bx1) / 2, (by0 + by1) / 2);
        var span = Math.Max(Math.Max(bx1 - bx0, by1 - by0), 1e-9);
        var picks = new List<AutoPick>();
        foreach (var r in rows)
        {
            if (skip.Contains(r.Item)) continue;
            var mine = prims.Where(p => p.Kind != "points" && r.Prefixes.Any(x => p.Edge.StartsWith(x, StringComparison.Ordinal))).ToList();
            if (mine.Count == 0) continue;
            // An edge toward the outside of the view (more likely seen than one in the middle), not a tiny one.
            double Size(Prim p) => p.Kind == "line" ? double.Hypot(p.B.X - p.A.X, p.B.Y - p.A.Y) : p.Kind == "arc" ? p.R : 0;
            var longest = mine.Max(Size);
            string? bestEdge = null;
            var bestTip = new Vec2();
            var bestScore = double.NegativeInfinity;
            foreach (var p in mine)
            {
                if (Size(p) < longest * 0.2) continue;
                var tip = p.Kind == "line"
                    ? new Vec2((p.A.X + p.B.X) / 2, (p.A.Y + p.B.Y) / 2)
                    : p.Kind == "arc" ? (p.Full ? new Vec2(p.C.X + p.R, p.C.Y) : p.M) : p.A;
                var score = double.Hypot(tip.X - c.X, tip.Y - c.Y) / span + (0.25 * Size(p)) / span;
                if (score > bestScore) { bestScore = score; bestEdge = p.Edge; bestTip = tip; }
            }
            if (bestEdge != null) picks.Add(new AutoPick { Item = r.Item, Edge = bestEdge, Tip = bestTip });
        }
        if (picks.Count == 0) return new List<AutoBalloon>();
        // A ring around the view, clear of it on the sheet.
        var m = clear.Select(x => (x + BALLOON_R) / s).ToArray();
        double X0 = bx0 - m[0], Y0 = by0 - m[1], X1 = bx1 + m[2], Y1 = by1 + m[3];
        double W = X1 - X0, H = Y1 - Y0, L = 2 * (W + H);
        Vec2 At(double t)
        {
            t = ((t % L) + L) % L;
            if (t < W) return new Vec2(X0 + t, Y0);
            if (t < W + H) return new Vec2(X1, Y0 + (t - W));
            if (t < 2 * W + H) return new Vec2(X1 - (t - W - H), Y1);
            return new Vec2(X0, Y1 - (t - 2 * W - H));
        }
        // Where the ray from the view's centre through the tip leaves the ring, as a distance along it.
        double Param(Vec2 tip)
        {
            double dx = tip.X - c.X, dy = tip.Y - c.Y;
            if (double.Hypot(dx, dy) < 1e-9) { dx = 1; dy = -1; }
            var k = Math.Min(
                dx > 0 ? (X1 - c.X) / dx : dx < 0 ? (X0 - c.X) / dx : double.PositiveInfinity,
                dy > 0 ? (Y1 - c.Y) / dy : dy < 0 ? (Y0 - c.Y) / dy : double.PositiveInfinity);
            double px = c.X + dx * k, py = c.Y + dy * k;
            var e = 1e-9 * (1 + W + H);
            if (Math.Abs(py - Y0) < e) return px - X0;
            if (Math.Abs(px - X1) < e) return W + (py - Y0);
            if (Math.Abs(py - Y1) < e) return W + H + (X1 - px);
            return 2 * W + H + (Y1 - py);
        }
        foreach (var p in picks) p.T = Param(p.Tip);
        var order = picks.OrderBy(p => p.T).ToList();
        // Spread along the ring: at least two balloons and a gap apart (less when they do not fit).
        var gap = Math.Min((2 * BALLOON_R + 3) / s, L / order.Count);
        for (var pass = 0; pass < 3; pass++)
        {
            for (var i = 1; i < order.Count; i++)
                if (order[i].T - order[i - 1].T < gap) order[i].T = order[i - 1].T + gap;
            var n = order.Count;
            if (n > 1 && order[0].T + L - order[n - 1].T < gap)
            {
                var over = gap - (order[0].T + L - order[n - 1].T);
                foreach (var o in order) o.T -= over / 2;
            }
        }
        return order.Select(o =>
        {
            var at = At(o.T);
            return new AutoBalloon
            {
                Item = o.Item, Ref = new DrawingRef { Edge = o.Edge, At = "edge" },
                At = new Vec2(Flat.R4(at.X), Flat.R4(at.Y)),
            };
        }).ToList();
    }
}
