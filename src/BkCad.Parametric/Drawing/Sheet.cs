// Ported from reference/everything/src/parametric/src/drawing/sheet.ts (AGPL-3.0-only).
// Drawing sheets: sizes, scales, standard view directions, automatic layout
// and a display list (lines, paths, text) that renders identically to SVG
// (on screen and export) and PDF.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Drawing;

/// <summary>One display-list item: a path, line, rect, triangle, circle or text (sheet millimetres).</summary>
public sealed class Item
{
    public string T { get; set; } = "";
    // path
    public string D { get; set; } = "";
    public double Tx { get; set; }
    public double Ty { get; set; }
    public double S { get; set; } = 1;
    /// <summary>Stroke width; for rect it is the width and Sw the stroke.</summary>
    public double W { get; set; }
    public double[]? Dash { get; set; }
    public string? View { get; set; }
    public string? Color { get; set; }
    // line
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    // rect
    public double X { get; set; }
    public double Y { get; set; }
    public double H { get; set; }
    public double Sw { get; set; }
    // tri
    public double[]? A { get; set; }
    public double[]? B { get; set; }
    public double[]? C { get; set; }
    // circle
    public double Cx { get; set; }
    public double Cy { get; set; }
    public double R { get; set; }
    // text
    public string Text { get; set; } = "";
    public double Size { get; set; }
    public bool? Bold { get; set; }
    public string? Anchor { get; set; }
    public double? Rotate { get; set; }
}

public sealed class ViewFrame
{
    public string Id { get; set; } = "";
    public double X0 { get; set; }
    public double Y0 { get; set; }
    public double X1 { get; set; }
    public double Y1 { get; set; }
}

/// <summary>Where a view is drawn: sheet = view coordinates * s + (tx, ty).</summary>
public sealed class ViewPlacement
{
    public ResolvedView R { get; set; } = new();
    public double Tx { get; set; }
    public double Ty { get; set; }
    public double S { get; set; }
    public ViewFrame Frame { get; set; } = new();
    /// <summary>The model edges it shows (when the sheet was given them).</summary>
    public List<Prim> Prims { get; set; } = new();
}

public sealed class AnnoBox
{
    public string Id { get; set; } = "";
    public double[] Box { get; set; } = new double[4];
}

public sealed class SheetInfo
{
    public string PartName { get; set; } = "";
    public string Material { get; set; } = "";
    public string Units { get; set; } = "";
    public string Date { get; set; } = "";
    public Func<double, string> FormatLength { get; set; } = mm => Js.Num(mm);
    /// <summary>Model edges of a view's source, for dimensions and centre marks (absent: none drawn).</summary>
    public Func<string, List<EdgeInfo>>? Edges { get; set; }
    /// <summary>Lengths with a dimension's own decimals, and angles (absent: formatLength and 2 decimals).</summary>
    public AnnoFormat? Format { get; set; }
    /// <summary>The hole a circular edge belongs to, for hole callouts.</summary>
    public Func<string, HoleSpec?>? HoleOf { get; set; }
    /// <summary>What a bill of materials or cut list table lists (null: there is nothing it could list).</summary>
    public Func<DrawingAnnotation, TableSpec?>? Table { get; set; }
    /// <summary>The item number of the component or member an edge of a source belongs to (balloons).</summary>
    public Func<string, string, int?>? ItemOf { get; set; }
}

public sealed class SheetResult
{
    public List<Item> Items { get; set; } = new();
    public List<ViewFrame> Frames { get; set; } = new();
    public double W { get; set; }
    public double H { get; set; }
    /// <summary>Where each projected view is drawn.</summary>
    public Dictionary<string, ViewPlacement> Placements { get; set; } = new();
    /// <summary>Boxes of the annotations, for picking.</summary>
    public List<AnnoBox> Annos { get; set; } = new();
    /// <summary>What does not fit on the sheet (said in red on it too).</summary>
    public List<string> Warnings { get; set; } = new();
}

public sealed class StandardLayoutResult
{
    public double Scale { get; set; }
    public List<DrawingView> Views { get; set; } = new();
}

public sealed class SvgOptions
{
    public string? Background { get; set; }
    public string? Ink { get; set; }
    public string? Title { get; set; }
}

public static class Sheet
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Portrait sizes in millimetres.</summary>
    public static readonly Dictionary<string, double[]> Sheets = new()
    {
        ["A4"] = new double[] { 210, 297 },
        ["A3"] = new double[] { 297, 420 },
        ["A2"] = new double[] { 420, 594 },
        ["A1"] = new double[] { 594, 841 },
        ["Letter"] = new double[] { 215.9, 279.4 },
        ["Tabloid"] = new double[] { 279.4, 431.8 },
        ["ANSI C"] = new double[] { 431.8, 558.8 },
        ["ANSI D"] = new double[] { 558.8, 863.6 },
    };

    public static readonly Dictionary<string, string> SheetLabels = new()
    {
        ["A4"] = "A4 (297 x 210 mm)", ["A3"] = "A3 (420 x 297 mm)", ["A2"] = "A2 (594 x 420 mm)", ["A1"] = "A1 (841 x 594 mm)",
        ["Letter"] = "Letter (11 x 8.5 in)", ["Tabloid"] = "Tabloid (17 x 11 in)",
        ["ANSI C"] = "ANSI C (22 x 17 in)", ["ANSI D"] = "ANSI D (34 x 22 in)",
    };

    public static (double W, double H) SheetDims(DrawingDoc d) => SheetDims(d.Sheet, d.Landscape);

    public static (double W, double H) SheetDims(string sheet, bool landscape)
    {
        var a = Sheets.TryGetValue(sheet, out var dims) ? dims : Sheets["A4"];
        return landscape ? (a[1], a[0]) : (a[0], a[1]);
    }

    public static readonly double[] StandardScales =
    {
        20, 10, 5, 4, 2, 1, 1 / 2.0, 1 / 4.0, 1 / 5.0, 1 / 10.0, 1 / 20.0, 1 / 25.0, 1 / 50.0, 1 / 100.0, 1 / 200.0,
    };

    private static double ParseFixed(double v, int digits) =>
        double.Parse(v.ToString("F" + digits.ToString(Inv), Inv), NumberStyles.Float, Inv);

    public static string ScaleLabel(double s)
    {
        if (s >= 1) return $"{Js.Num(ParseFixed(s, 3))}:1";
        return $"1:{Js.Num(ParseFixed(1 / s, 3))}";
    }

    public static readonly Dictionary<string, (Vec3 Dir, Vec3 X)> ViewDirs = BuildViewDirs();

    private static Dictionary<string, (Vec3 Dir, Vec3 X)> BuildViewDirs()
    {
        var isoDir = Vec.Normalize(new Vec3(1, 1, 1));
        return new()
        {
            ["front"] = (new Vec3(0, 0, 1), new Vec3(1, 0, 0)),
            ["back"] = (new Vec3(0, 0, -1), new Vec3(-1, 0, 0)),
            ["top"] = (new Vec3(0, 1, 0), new Vec3(1, 0, 0)),
            ["bottom"] = (new Vec3(0, -1, 0), new Vec3(1, 0, 0)),
            ["right"] = (new Vec3(1, 0, 0), new Vec3(0, 0, -1)),
            ["left"] = (new Vec3(-1, 0, 0), new Vec3(0, 0, 1)),
            ["isometric"] = (isoDir, Vec.Normalize(Vec.Cross(new Vec3(0, 1, 0), isoDir))),
        };
    }

    public static readonly Dictionary<string, string> ViewLabels = new()
    {
        ["front"] = "Front", ["back"] = "Back", ["top"] = "Top", ["bottom"] = "Bottom",
        ["right"] = "Right", ["left"] = "Left", ["isometric"] = "Isometric",
    };

    /// <summary>Size of a view of a box, in model units (paper width, height).</summary>
    public static double[] ProjectedSize(string kind, Vec3 min, Vec3 max)
    {
        var (dir, x) = ViewDirs[kind];
        var y = Vec.Cross(dir, x);
        double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y0 = double.PositiveInfinity, y1 = double.NegativeInfinity;
        for (var i = 0; i < 8; i++)
        {
            var px = (i & 1) != 0 ? max.X : min.X;
            var py = (i & 2) != 0 ? max.Y : min.Y;
            var pz = (i & 4) != 0 ? max.Z : min.Z;
            var u = px * x.X + py * x.Y + pz * x.Z;
            var v = px * y.X + py * y.Y + pz * y.Z;
            x0 = Math.Min(x0, u); x1 = Math.Max(x1, u); y0 = Math.Min(y0, v); y1 = Math.Max(y1, v);
        }
        return new[] { x1 - x0, y1 - y0 };
    }

    public const double MARGIN = 10;
    public const double TITLE_W = 170;
    public const double TITLE_H = 32;

    /// <summary>
    /// Standard three views (third-angle: top above front, right to the right)
    /// plus an isometric view, at the largest standard scale that fits.
    /// `bottom` is the height kept free along the bottom of the sheet (the title block's, and with
    /// a bill of materials on it, the table's too).
    /// </summary>
    public static StandardLayoutResult StandardLayout((double W, double H) sheet, Vec3 min, Vec3 max, double bottom = TITLE_H)
    {
        var f = ProjectedSize("front", min, max);
        var t = ProjectedSize("top", min, max);
        var r = ProjectedSize("right", min, max);
        var i = ProjectedSize("isometric", min, max);
        var c1 = Math.Max(f[0], t[0]);
        var c2 = Math.Max(r[0], i[0]);
        var r1 = Math.Max(t[1], i[1]);
        var r2 = Math.Max(f[1], r[1]);
        // Room around each view for its dimensions and label: left of a view for
        // its height dimension, below it for its width dimension and label (the
        // top row needs that room as much as the bottom one).
        const double gap = 15;
        const double top = 5;
        var below = (3 * gap - top) / 2;
        var availW = sheet.W - 2 * MARGIN - 3 * gap;
        var availH = sheet.H - 2 * MARGIN - bottom - 3 * gap;
        var fit = Math.Min(availW / Math.Max(c1 + c2, 1e-6), availH / Math.Max(r1 + r2, 1e-6));
        var scale = StandardScales.FirstOrDefault(s => s <= fit);
        if (scale == 0) scale = StandardScales[StandardScales.Length - 1];
        var x1 = MARGIN + gap + (c1 * scale) / 2;
        var x2 = MARGIN + 2 * gap + c1 * scale + (c2 * scale) / 2;
        var y1 = MARGIN + top + (r1 * scale) / 2;
        var y2 = MARGIN + top + below + r1 * scale + (r2 * scale) / 2;
        return new StandardLayoutResult
        {
            Scale = scale,
            Views = new List<DrawingView>
            {
                new() { Kind = "front", X = x1, Y = y2, Hidden = true, Dims = true },
                new() { Kind = "top", X = x1, Y = y1, Hidden = true, Dims = true },
                new() { Kind = "right", X = x2, Y = y2, Hidden = true, Dims = true },
                new() { Kind = "isometric", X = x2, Y = y1, Hidden = false, Dims = false },
            },
        };
    }

    /// <summary>
    /// Where a new view of paper size (vw, vh) goes: the first spot, scanning the
    /// sheet row by row from the top left, where it, its dimensions and its label
    /// stay inside the border and clear of the title block and of the other views
    /// with their dimensions and labels. The middle of the sheet when there is
    /// no such spot.
    /// </summary>
    public static Vec2 PlaceView((double W, double H) sheet, double vw, double vh, bool dims, IEnumerable<(ViewFrame Frame, bool Dims)> others)
    {
        return FreeSpot(sheet, vw, vh, dims, others) ?? new Vec2(sheet.W / 2, sheet.H / 2);
    }

    /// <summary>The spot PlaceView finds, null when there is none.</summary>
    public static Vec2? FreeSpot((double W, double H) sheet, double vw, double vh, bool dims, IEnumerable<(ViewFrame Frame, bool Dims)> others)
    {
        double[] Room(double x0, double y0, double x1, double y1, bool d) =>
            new[] { x0 - (d ? DimLeft : 2), y0 - 2, x1 + 2, y1 + (d ? 18 : 9) };
        var taken = others.Select(o => Room(o.Frame.X0, o.Frame.Y0, o.Frame.X1, o.Frame.Y1, o.Dims)).ToList();
        taken.Add(new[] { sheet.W - MARGIN - TITLE_W, sheet.H - MARGIN - TITLE_H, sheet.W - MARGIN, sheet.H - MARGIN });
        bool Overlaps(double[] b) => taken.Any(o => b[0] < o[2] && b[2] > o[0] && b[1] < o[3] && b[3] > o[1]);
        const double step = 5;
        for (var y = MARGIN + vh / 2 + 2; y + vh / 2 <= sheet.H - MARGIN; y += step)
        {
            for (var x = MARGIN + vw / 2 + (dims ? DimLeft : 2); x + vw / 2 <= sheet.W - MARGIN; x += step)
            {
                var b = Room(x - vw / 2, y - vh / 2, x + vw / 2, y + vh / 2, dims);
                if (b[2] <= sheet.W - MARGIN && b[3] <= sheet.H - MARGIN && !Overlaps(b)) return new Vec2(x, y);
            }
        }
        return null;
    }

    /// <summary>
    /// Changes the projection angle of a drawing so every view still shows what it showed: the
    /// standard views beside a front view (top and bottom above or below it, left and right beside
    /// it, and an isometric view in the row of a top or bottom view) and projected views move to
    /// the other side of their parent at the same distance; section and auxiliary views keep their
    /// place and look the same way (their line turns round, which first angle reads the other way).
    /// The views that moved, with the views aligned to them, then slide together to stay on the
    /// sheet and clear of the title block. `frameOf` gives a view's frame where it is now.
    /// </summary>
    public static void SwitchProjection(DrawingDoc d, string to, Func<DrawingView, ViewFrame?> frameOf)
    {
        if ((d.Projection ?? "third") == to) return;
        var frames = new Dictionary<string, ViewFrame?>();
        var old = new Dictionary<string, double[]>();
        var byId = new Dictionary<string, DrawingView>();
        foreach (var v in d.Views)
        {
            frames[v.Id] = frameOf(v);
            old[v.Id] = new[] { v.X, v.Y };
            byId[v.Id] = v;
        }
        d.Projection = to;
        var moved = new HashSet<string>();
        static bool IsModel(DrawingView v) => (v.Type ?? "model") == "model";
        static bool Near(double a, double b) => Math.Abs(a - b) < 0.5;
        foreach (var f in d.Views.Where(v => IsModel(v) && v.Kind == "front").ToList())
        {
            var rows = new HashSet<double>();
            foreach (var v in d.Views)
            {
                if (!IsModel(v) || moved.Contains(v.Id) || ReferenceEquals(v, f)) continue;
                if ((v.Kind == "top" || v.Kind == "bottom") && Near(v.X, f.X))
                {
                    rows.Add(v.Y); v.Y = 2 * f.Y - v.Y; moved.Add(v.Id); moved.Add(f.Id);
                }
                else if ((v.Kind == "left" || v.Kind == "right") && Near(v.Y, f.Y))
                {
                    v.X = 2 * f.X - v.X; moved.Add(v.Id); moved.Add(f.Id);
                }
            }
            foreach (var v in d.Views)
                if (IsModel(v) && v.Kind == "isometric" && !moved.Contains(v.Id) && rows.Any(y => Near(v.Y, y)))
                {
                    v.Y = 2 * f.Y - v.Y; moved.Add(v.Id);
                }
        }
        // Projected views, each after its parent: the other side, at the same distance.
        var flip = new Dictionary<string, string> { ["left"] = "right", ["right"] = "left", ["above"] = "below", ["below"] = "above" };
        var done = new HashSet<string>();
        void Visit(DrawingView v, int depth)
        {
            if (done.Contains(v.Id) || depth > 32) return;
            done.Add(v.Id);
            DrawingView? p = null;
            if (!string.IsNullOrEmpty(v.Parent)) byId.TryGetValue(v.Parent!, out p);
            if (p != null) Visit(p, depth + 1);
            if (v.Type == "section" || v.Type == "auxiliary")
            {
                if (v.Line != null) v.Line = new[] { v.Line[2], v.Line[3], v.Line[0], v.Line[1] };
                return;
            }
            if (v.Type != "projected" || p == null) return;
            var px = old[p.Id][0];
            var py = old[p.Id][1];
            var side = v.Side ?? "right";
            v.Side = flip.TryGetValue(side, out var fl) ? fl : side;
            if (side == "left" || side == "right") { v.X = 2 * p.X - (v.X - px + p.X); v.Y += p.Y - py; }
            else { v.Y = 2 * p.Y - (v.Y - py + p.Y); v.X += p.X - px; }
            moved.Add(v.Id);
        }
        foreach (var v in d.Views) Visit(v, 0);
        if (moved.Count == 0) return;
        // With the views aligned to those that moved (they move together when dragged too).
        var group = new HashSet<string>(moved);
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var v in d.Views)
            {
                if (group.Contains(v.Id) || string.IsNullOrEmpty(v.Parent) || !group.Contains(v.Parent!)) continue;
                var aligned = v.Type == "projected" || ((v.Type == "section" || v.Type == "auxiliary") && v.Line != null && (v.Line[0] == v.Line[2] || v.Line[1] == v.Line[3]));
                if (aligned) { group.Add(v.Id); grew = true; }
            }
        }
        var (w, h) = SheetDims(d);
        var boxes = new List<double[]>();
        foreach (var id in group)
        {
            if (!byId.TryGetValue(id, out var v)) continue;
            if (!frames.TryGetValue(id, out var f) || f == null) continue;
            var o = old[id];
            var dx = v.X - o[0];
            var dy = v.Y - o[1];
            var dims = HasDims(v);
            boxes.Add(new[] { f.X0 + dx - (dims ? DimLeft : 0), f.Y0 + dy, f.X1 + dx, f.Y1 + dy + (dims ? DimBelow + 8 : 9) });
        }
        if (boxes.Count == 0) return;
        var U = new[] { boxes.Min(b => b[0]), boxes.Min(b => b[1]), boxes.Max(b => b[2]), boxes.Max(b => b[3]) };
        static double Fit(double lo, double hi, double min, double max) => lo < min ? min - lo : hi > max ? Math.Max(max - hi, min - lo) : 0;
        var sx = Fit(U[0], U[2], MARGIN, w - MARGIN);
        var sy = Fit(U[1], U[3], MARGIN, h - MARGIN);
        // Up, clear of the title block, as far as the top border allows.
        var tb = TitleBlockSize(d);
        var T = new[] { w - MARGIN - tb.W, h - MARGIN - tb.H, w - MARGIN, h - MARGIN };
        var over = Math.Max(0, boxes.Where(b => b[0] + sx < T[2] && b[2] + sx > T[0] && b[1] + sy < T[3] && b[3] + sy > T[1]).Select(b => b[3] + sy - T[1]).DefaultIfEmpty(0).Max());
        sy -= Math.Min(over, Math.Max(0, U[1] + sy - MARGIN));
        if (sx == 0 && sy == 0) return;
        foreach (var id in group)
            if (byId.TryGetValue(id, out var v)) { v.X += sx; v.Y += sy; }
    }

    // ---------- display list ----------

    private const double MIN_TEXT = 1.8;
    private const double VISIBLE_W = 0.35;
    private const double HIDDEN_W = 0.18;
    private const double THIN = 0.18;
    public const double HATCH_SPACING = 3;

    /// <summary>The label under a view.</summary>
    public static string ViewCaption(DrawingDoc d, ResolvedView r)
    {
        var v = r.V;
        var scale = Math.Abs(r.Scale - d.Scale) > 1e-12 ? $"  SCALE {ScaleLabel(r.Scale)}" : "";
        var letter = (v.Label ?? "").ToUpperInvariant();
        switch (r.Type)
        {
            case "section":
                return $"SECTION {(letter.Length > 0 ? letter : "A")}-{(letter.Length > 0 ? letter : "A")}{scale}";
            case "detail":
                return $"DETAIL {(letter.Length > 0 ? letter : "A")}{scale}";
            case "auxiliary":
                return $"{(letter.Length > 0 ? $"VIEW {letter}" : "AUXILIARY VIEW")}{scale}";
            case "flat":
                return $"{(letter.Length > 0 ? letter : "FLAT PATTERN")}{scale}";
            case "projected":
            {
                if (letter.Length > 0) return letter + scale;
                var k = Views.StandardKindOf(r.O);
                var label = k != null && ViewLabels.TryGetValue(k, out var l) ? l.ToUpperInvariant() : "PROJECTED VIEW";
                return label + scale;
            }
            default:
                return $"{(letter.Length > 0 ? letter : (ViewLabels.TryGetValue(v.Kind, out var k2) ? k2.ToUpperInvariant() : v.Kind.ToUpperInvariant()))}{scale}";
        }
    }

    private sealed class PlacedView
    {
        public DrawingView V = null!;
        public ResolvedView R = null!;
        public ProjectionResult Pr = null!;
        public double Tx, Ty, S;
        public ViewFrame F = null!;
    }

    /// <summary>Builds the sheet's display list. Also returns each view's frame on the sheet.</summary>
    public static SheetResult BuildSheet(DrawingDoc d, Dictionary<string, ProjectionResult> projections, SheetInfo info)
    {
        var (w, h) = SheetDims(d);
        var items = new List<Item>();
        var frames = new List<ViewFrame>();
        items.Add(new Item { T = "rect", X = MARGIN, Y = MARGIN, W = w - 2 * MARGIN, H = h - 2 * MARGIN, Sw = 0.5 });
        var resolved = Views.ResolveViews(d);
        var placed = new List<PlacedView>();
        var placements = new Dictionary<string, ViewPlacement>();
        ViewPlacement? Place(DrawingView v, int depth = 0)
        {
            if (placements.TryGetValue(v.Id, out var done)) return done;
            if (depth > 32) return null;
            var r = resolved.TryGetValue(v.Id, out var rr) ? rr : null;
            var pr = projections.TryGetValue(v.Id, out var ppr) ? ppr : null;
            if (r == null || pr == null || pr.Bounds == null) return null;
            var s = r.Scale;
            double bx0 = pr.Bounds[0], by0 = pr.Bounds[1], bx1 = pr.Bounds[2], by1 = pr.Bounds[3];
            double tx, ty;
            ViewFrame f;
            if (r.Type == "detail" && r.Clip != null)
            {
                tx = v.X - s * r.Clip.C.X;
                ty = v.Y - s * r.Clip.C.Y;
                var R = r.Clip.R * s;
                f = new ViewFrame { Id = v.Id, X0 = v.X - R, Y0 = v.Y - R, X1 = v.X + R, Y1 = v.Y + R };
            }
            else
            {
                tx = v.X - (s * (bx0 + bx1)) / 2;
                ty = v.Y - (s * (by0 + by1)) / 2;
                // Aligned with its parent: the axis they share lines up (the same scale, so the same offset).
                var pv = r.Align != null && r.Parent != null ? d.Views.Find(q => q.Id == r.Parent.V.Id) : null;
                var pp = pv != null ? Place(pv, depth + 1) : null;
                if (pp != null && r.Align == "y") ty = pp.Ty;
                if (pp != null && r.Align == "x") tx = pp.Tx;
                f = new ViewFrame { Id = v.Id, X0 = tx + bx0 * s, Y0 = ty + by0 * s, X1 = tx + bx1 * s, Y1 = ty + by1 * s };
            }
            var edges = info.Edges?.Invoke(r.Source);
            var p = new ViewPlacement { R = r, Tx = tx, Ty = ty, S = s, Frame = f, Prims = edges != null ? Views.ViewPrims(r, edges) : new List<Prim>() };
            placements[v.Id] = p;
            return p;
        }
        foreach (var v in d.Views)
        {
            var p = Place(v);
            if (p == null) continue;
            frames.Add(p.Frame);
            placed.Add(new PlacedView { V = v, R = p.R, Pr = projections[v.Id], Tx = p.Tx, Ty = p.Ty, S = p.S, F = p.Frame });
        }
        // What a view label must stay clear of: every view with its dimensions,
        // the labels already placed and the title block.
        var taken = placed.Select(pl => HasDims(pl.V)
            ? new[] { pl.F.X0 - DimLeft, pl.F.Y0, pl.F.X1, pl.F.Y1 + DimBelow }
            : new[] { pl.F.X0, pl.F.Y0, pl.F.X1, pl.F.Y1 }).ToList();
        var tb = TitleBlockSize(d);
        taken.Add(new[] { w - MARGIN - tb.W, h - MARGIN - tb.H, w - MARGIN, h - MARGIN });
        // Dimensions first: a value moved outside its lines is something labels must avoid too.
        var dims = new List<List<Item>>();
        foreach (var pl in placed)
        {
            var o = new List<Item>();
            dims.Add(o);
            if (!HasDims(pl.V)) continue;
            double bx0 = pl.Pr.Bounds![0], by0 = pl.Pr.Bounds[1], bx1 = pl.Pr.Bounds[2], by1 = pl.Pr.Bounds[3];
            taken.Add(Dimension(o, new Vec2(pl.F.X0, pl.F.Y1), new Vec2(pl.F.X1, pl.F.Y1), "below", info.FormatLength(bx1 - bx0)));
            taken.Add(Dimension(o, new Vec2(pl.F.X0, pl.F.Y0), new Vec2(pl.F.X0, pl.F.Y1), "left", info.FormatLength(by1 - by0)));
        }
        for (var i = 0; i < placed.Count; i++)
        {
            var v = placed[i].V;
            var r = placed[i].R;
            var pr = placed[i].Pr;
            var tx = placed[i].Tx;
            var ty = placed[i].Ty;
            var s = placed[i].S;
            var f = placed[i].F;
            if (r.Type == "detail" && r.Clip != null)
            {
                // The parent's lines, magnified and cut off at the circle.
                var c = new Vec2(v.X, v.Y);
                var R = r.Clip.R * s;
                List<string> Clipped(List<string> paths) => paths
                    .SelectMany(p => Views.FlattenPath(p, tx, ty, s, 0.02))
                    .SelectMany(pl => Views.ClipToCircle(pl, c, R))
                    .Select(pl => Views.PolyPath(pl)).ToList();
                if (v.Hidden)
                    foreach (var p in Clipped(pr.Hidden))
                        items.Add(new Item { T = "path", D = p, Tx = 0, Ty = 0, S = 1, W = HIDDEN_W, Dash = new double[] { 1.6, 0.8 }, View = v.Id });
                foreach (var p in Clipped(pr.Visible))
                    items.Add(new Item { T = "path", D = p, Tx = 0, Ty = 0, S = 1, W = VISIBLE_W, View = v.Id });
                if (pr.Cut != null && pr.Cut.Count > 0)
                {
                    var segs = HatchGroups(pr)
                        .SelectMany(g => Views.Hatch(g.Cut.Select(pl => pl.Select((q, k) => k % 2 == 1 ? q * s + ty : q * s + tx).ToArray()).ToList(), g.Angle, HATCH_SPACING))
                        .SelectMany(l => Views.ClipToCircle(new List<Vec2> { new(l[0], l[1]), new(l[2], l[3]) }, c, R))
                        .Select(pl => Views.PolyPath(pl)).ToList();
                    if (segs.Count > 0) items.Add(new Item { T = "path", D = string.Concat(segs), Tx = 0, Ty = 0, S = 1, W = THIN, View = v.Id });
                }
                // A detail of a flat pattern shows its bend lines too.
                if (r.Parent != null && r.Parent.Type == "flat" && pr is FlatProjection fp && fp.Bends != null)
                {
                    foreach (var b in fp.Bends)
                    {
                        foreach (var seg in Views.ClipToCircle(new List<Vec2> { new(tx + b.A.X * s, ty + b.A.Y * s), new(tx + b.B.X * s, ty + b.B.Y * s) }, c, R))
                        {
                            items.Add(new Item
                            {
                                T = "line", X1 = seg[0].X, Y1 = seg[0].Y, X2 = seg[seg.Count - 1].X, Y2 = seg[seg.Count - 1].Y,
                                W = THIN, Dash = b.Up ? new double[] { 4, 1.5 } : new double[] { 4, 1.2, 1, 1.2 },
                            });
                        }
                    }
                }
                items.Add(new Item { T = "circle", Cx = c.X, Cy = c.Y, R = R, W = THIN });
            }
            else
            {
                if (v.Hidden)
                    foreach (var p in pr.Hidden)
                        items.Add(new Item { T = "path", D = p, Tx = tx, Ty = ty, S = s, W = HIDDEN_W, Dash = new double[] { 1.6, 0.8 }, View = v.Id });
                foreach (var p in pr.Visible)
                    items.Add(new Item { T = "path", D = p, Tx = tx, Ty = ty, S = s, W = VISIBLE_W, View = v.Id });
                if (pr.Cut != null && pr.Cut.Count > 0)
                {
                    foreach (var g in HatchGroups(pr))
                    {
                        var segs = Views.Hatch(g.Cut.Select(pl => pl.Select((q, k) => k % 2 == 1 ? q * s + ty : q * s + tx).ToArray()).ToList(), g.Angle, HATCH_SPACING);
                        if (segs.Count > 0)
                        {
                            var ds = string.Concat(segs.Select(sg =>
                                $"M{Js.Num(Flat.R4(sg[0]))} {Js.Num(Flat.R4(sg[1]))}L{Js.Num(Flat.R4(sg[2]))} {Js.Num(Flat.R4(sg[3]))}"));
                            items.Add(new Item { T = "path", D = ds, Tx = 0, Ty = 0, S = 1, W = THIN, View = v.Id });
                        }
                    }
                }
                if (r.Type == "flat") DrawBendLines(items, (pr as FlatProjection)?.Bends ?? new List<FlatBendLine>(), tx, ty, s, info.FormatLength);
            }
            var label = ViewLabel(ViewCaption(d, r), f, HasDims(v), taken.Where((_, j) => j != i).ToList(), w, h);
            items.Add(label.Item);
            taken.Add(label.Box);
            var notes = r.Type == "flat" && pr is FlatProjection fp2 ? fp2.Notes : null;
            if (notes != null && notes.Count > 0) taken.Add(DrawFlatNotes(items, notes, f, HasDims(v), label.Box, w));
            items.AddRange(dims[i]);
        }
        // A flat pattern view of a part that cannot be flattened says why where it would be.
        foreach (var v in d.Views)
        {
            projections.TryGetValue(v.Id, out var pr0);
            if (v.Type == "flat" && pr0 is FlatProjection fp && !string.IsNullOrEmpty(fp.Error) && !placements.ContainsKey(v.Id))
                Annotate.DrawNote(items, $"FLAT PATTERN: {fp.Error}", new Vec2(v.X - 30, v.Y), 2.5, null, Annotate.DANGER);
        }
        // A view with nothing to show (a section whose cutting line misses the part) says so where it
        // is, and can still be selected, moved and deleted there.
        foreach (var v in d.Views)
        {
            resolved.TryGetValue(v.Id, out var r0);
            projections.TryGetValue(v.Id, out var pr0);
            if (r0 == null || pr0 == null || pr0.Bounds != null || placements.ContainsKey(v.Id) || (pr0 is FlatProjection fp0 && !string.IsNullOrEmpty(fp0.Error))) continue;
            var cap = Regex.Replace(ViewCaption(d, r0), "[ ]+SCALE .*$", "");
            var text = $"{cap}: {(r0.Type == "section" ? "THE CUTTING LINE MISSES THE PART" : "NOTHING TO SHOW")}";
            var box = Annotate.DrawNote(items, text, new Vec2(v.X - Pdf.TextWidth(text, 2.5) / 2, v.Y), 2.5, null, Annotate.DANGER);
            frames.Add(new ViewFrame { Id = v.Id, X0 = box[0], Y0 = box[1], X1 = box[2], Y1 = box[3] });
        }
        var fmt = info.Format ?? new AnnoFormat
        {
            Length = (mm, _) => info.FormatLength(mm),
            Angle = (deg, dec) => deg.ToString("F" + (dec ?? 2).ToString(Inv), Inv) + ((char)0x00B0),
        };
        // What sections and details leave on their parents (also while the view itself is empty or still projecting).
        foreach (var v in d.Views)
        {
            resolved.TryGetValue(v.Id, out var r);
            ViewPlacement? pp = null;
            if (r?.Parent != null) placements.TryGetValue(r.Parent.V.Id, out pp);
            if (r == null || pp == null) continue;
            var pp0 = pp;
            Vec2 T(double[] q) => new(pp0.Tx + q[0] * pp0.S, pp0.Ty + q[1] * pp0.S);
            var letter = (string.IsNullOrEmpty(v.Label) ? "A" : v.Label!).ToUpperInvariant();
            if (r.Type == "section" && v.Line != null && r.Toward != null)
            {
                var first = d.Projection == "first";
                var sight = first ? r.Toward.Value : new Vec2(-r.Toward.Value.X, -r.Toward.Value.Y);
                Annotate.DrawCuttingLine(items, T(new[] { v.Line[0], v.Line[1] }), T(new[] { v.Line[2], v.Line[3] }), sight, letter);
            }
            else if (r.Type == "auxiliary" && v.Line != null && r.Toward != null)
            {
                var first = d.Projection == "first";
                var sight = first ? r.Toward.Value : new Vec2(-r.Toward.Value.X, -r.Toward.Value.Y);
                Annotate.DrawViewArrow(items, T(new[] { (v.Line[0] + v.Line[2]) / 2, (v.Line[1] + v.Line[3]) / 2 }), sight, letter);
            }
            else if (r.Type == "detail" && r.Clip != null)
                Annotate.DrawDetailCircle(items, new Vec2(pp0.Tx + r.Clip.C.X * pp0.S, pp0.Ty + r.Clip.C.Y * pp0.S), r.Clip.R * pp0.S, letter);
        }
        // Centre marks and hole axes of the views that show them.
        foreach (var pl in placed)
        {
            if (pl.V.CenterMarks != true) continue;
            var p = placements[pl.V.Id];
            Vec2 T(Vec2 q) => new(p.Tx + q.X * p.S, p.Ty + q.Y * p.S);
            bool Inside(Vec2 q) => pl.R.Clip == null || double.Hypot(q.X - pl.V.X, q.Y - pl.V.Y) <= pl.R.Clip.R * p.S;
            foreach (var m in Views.CenterMarks(p.Prims))
                if (Inside(T(m.C))) Annotate.DrawCenterMark(items, T(m.C), m.R * p.S);
            var edges = info.Edges?.Invoke(pl.R.Source);
            if (edges != null && pl.R.Clip == null)
                foreach (var a in Views.HoleAxes(pl.R, edges)) Annotate.DrawCenterline(items, T(a.A), T(a.B));
        }
        var warnings = new List<string>();
        var annos = DrawAnnotations(items, d, placements, info, fmt, warnings);
        if (d.TitleBlock == "full") TitleBlockFull(items, w, h, d, info);
        else TitleBlock(items, w, h, d, info);
        return new SheetResult { Items = items, Frames = frames, W = w, H = h, Placements = placements, Annos = annos, Warnings = warnings };
    }

    private static string? AnnotationView(DrawingAnnotation a) => a switch
    {
        DrawingDimension d => d.View,
        DrawingNote n => n.View,
        DrawingCenterMark m => m.View,
        DrawingCenterline c => c.View,
        DrawingHoleCallout h => h.View,
        DrawingBalloon b => b.View,
        _ => null,
    };

    /// <summary>Draws the annotations; returns their boxes.</summary>
    private static List<AnnoBox> DrawAnnotations(List<Item> items, DrawingDoc d, Dictionary<string, ViewPlacement> placements, SheetInfo info, AnnoFormat fmt, List<string> warnings)
    {
        var output = new List<AnnoBox>();
        foreach (var a in d.Annotations ?? new List<DrawingAnnotation>())
        {
            var viewId = AnnotationView(a);
            ViewPlacement? p = null;
            if (!string.IsNullOrEmpty(viewId)) placements.TryGetValue(viewId!, out p);
            // An annotation of a view not drawn (still being projected, or its part has no solid) waits for it.
            if (!string.IsNullOrEmpty(viewId) && p == null) continue;
            Placement pl;
            if (p != null)
            {
                var p0 = p;
                pl = new Placement { T = q => new Vec2(p0.Tx + q.X * p0.S, p0.Ty + q.Y * p0.S), S = p0.S };
            }
            else pl = new Placement { T = q => q, S = 1 };
            var prims = p?.Prims ?? new List<Prim>();
            switch (a)
            {
                case DrawingDimension dim:
                {
                    var gs = dim.Refs.Select(rf => Annotate.ResolveRef(prims, rf)).ToList();
                    var m = gs.Count > 0 && gs.All(g => g != null) ? Annotate.Measure(dim.Kind, gs.Select(g => g!).ToList()) : null;
                    output.Add(new AnnoBox { Id = a.Id, Box = Annotate.DrawDimension(items, dim, m, pl, fmt) });
                    break;
                }
                case DrawingNote note:
                {
                    var at = pl.T(new Vec2(note.At[0], note.At[1]));
                    var tip = note.Leader != null ? pl.T(new Vec2(note.Leader[0], note.Leader[1])) : (Vec2?)null;
                    output.Add(new AnnoBox { Id = a.Id, Box = Annotate.DrawNote(items, note.Text, at, note.Size ?? Annotate.NOTE_SIZE, tip) });
                    break;
                }
                case DrawingCenterMark cm:
                {
                    var g = Annotate.ResolveRef(prims, new DrawingRef { Edge = cm.Ref.Edge, At = "edge" });
                    if (g != null && g.Kind == "circle")
                    {
                        var c = pl.T(g.C);
                        Annotate.DrawCenterMark(items, c, g.R * pl.S);
                        output.Add(new AnnoBox { Id = a.Id, Box = new[] { c.X - 2, c.Y - 2, c.X + 2, c.Y + 2 } });
                    }
                    else
                    {
                        var at = p != null ? new Vec2(p.Frame.X0, p.Frame.Y0 - 2) : new Vec2(0, 0);
                        output.Add(new AnnoBox { Id = a.Id, Box = Annotate.DrawNote(items, "CENTER MARK? (missing)", at, 2.5, null, Annotate.DANGER) });
                    }
                    break;
                }
                case DrawingCenterline cl:
                {
                    var g1 = cl.Refs.Count > 0 ? Annotate.ResolveRef(prims, cl.Refs[0]) : null;
                    var g2 = cl.Refs.Count > 1 ? Annotate.ResolveRef(prims, cl.Refs[1]) : null;
                    if (g1 != null && g2 != null && g1.Kind == "line" && g2.Kind == "line")
                    {
                        // Midway between the two edges, over the length they share.
                        double ux = g1.B.X - g1.A.X, uy = g1.B.Y - g1.A.Y;
                        var l = double.Hypot(ux, uy);
                        if (l == 0) l = 1;
                        ux /= l; uy /= l;
                        double nx = -uy, ny = ux;
                        double Dotq(Vec2 q) => q.X * ux + q.Y * uy;
                        double o1 = g1.A.X * nx + g1.A.Y * ny, o2 = g2.A.X * nx + g2.A.Y * ny, om = (o1 + o2) / 2;
                        var ts = new[] { Dotq(g1.A), Dotq(g1.B), Dotq(g2.A), Dotq(g2.B) };
                        var lo = Math.Max(Math.Min(ts[0], ts[1]), Math.Min(ts[2], ts[3]));
                        var hi = Math.Min(Math.Max(ts[0], ts[1]), Math.Max(ts[2], ts[3]));
                        double t0, t1;
                        if (hi > lo) { t0 = lo; t1 = hi; } else { t0 = ts.Min(); t1 = ts.Max(); }
                        Vec2 At(double tt) => new(ux * tt + nx * om, uy * tt + ny * om);
                        var A = pl.T(At(t0));
                        var B = pl.T(At(t1));
                        Annotate.DrawCenterline(items, A, B);
                        output.Add(new AnnoBox { Id = a.Id, Box = new[] { Math.Min(A.X, B.X) - 1, Math.Min(A.Y, B.Y) - 1, Math.Max(A.X, B.X) + 1, Math.Max(A.Y, B.Y) + 1 } });
                    }
                    else
                    {
                        var at = p != null ? new Vec2(p.Frame.X0, p.Frame.Y0 - 2) : new Vec2(0, 0);
                        output.Add(new AnnoBox { Id = a.Id, Box = Annotate.DrawNote(items, "CENTERLINE? (missing)", at, 2.5, null, Annotate.DANGER) });
                    }
                    break;
                }
                case DrawingHoleCallout hc:
                {
                    var g = Annotate.ResolveRef(prims, new DrawingRef { Edge = hc.Ref.Edge, At = "edge" });
                    var spec = info.HoleOf?.Invoke(hc.Ref.Edge);
                    var at = pl.T(new Vec2(hc.At[0], hc.At[1]));
                    if (g != null && g.Kind == "circle")
                    {
                        var c = pl.T(g.C);
                        var r = g.R * pl.S;
                        var text = spec != null ? Annotate.HoleCalloutText(spec, fmt) : $"{(char)0x00D8}{fmt.Length(2 * g.R, null)}";
                        double dx = at.X - c.X, dy = at.Y - c.Y;
                        var l = double.Hypot(dx, dy);
                        if (l == 0) l = 1;
                        var tip = new Vec2(c.X + (dx / l) * r, c.Y + (dy / l) * r);
                        output.Add(new AnnoBox { Id = a.Id, Box = Annotate.DrawNote(items, text, at, Annotate.DIM_TEXT_SIZE, tip) });
                    }
                    else output.Add(new AnnoBox { Id = a.Id, Box = Annotate.DrawNote(items, "HOLE? (missing)", at, Annotate.DIM_TEXT_SIZE, null, Annotate.DANGER) });
                    break;
                }
                case DrawingBalloon bl:
                {
                    var g = Annotate.ResolveRef(prims, bl.Ref);
                    var at = pl.T(new Vec2(bl.At[0], bl.At[1]));
                    int? n = bl.Item;
                    if (n == null && p != null) n = info.ItemOf?.Invoke(p.R.Source, bl.Ref.Edge);
                    var ok = g != null && n != null;
                    var tip = g != null ? pl.T(Tables.BalloonTip(g, new Vec2(bl.At[0], bl.At[1]), bl.T)) : (Vec2?)null;
                    output.Add(new AnnoBox { Id = a.Id, Box = Tables.DrawBalloon(items, n == null ? "?" : Js.Num(n.Value), at, tip, ok ? null : Annotate.DANGER) });
                    break;
                }
                case DrawingBom:
                case DrawingCutList:
                {
                    var t = info.Table?.Invoke(a);
                    var isBom = a is DrawingBom;
                    double[] atArr = a is DrawingBom bm ? bm.At : ((DrawingCutList)a).At;
                    string? anchor = a is DrawingBom bm2 ? bm2.Anchor : ((DrawingCutList)a).Anchor;
                    if (t != null)
                    {
                        // Split into columns to stay on the sheet; one that still does not fit says so.
                        var (sw, sh) = SheetDims(d);
                        var drawn = Tables.DrawTable(items, t, new Vec2(atArr[0], atArr[1]), anchor, new SheetRoom { Top = MARGIN, Bottom = sh - MARGIN, Left = MARGIN, Right = sw - MARGIN });
                        if (!drawn.Fits)
                        {
                            var what = isBom ? "The bill of materials" : "The cut list";
                            warnings.Add($"{what} does not fit on this sheet: use a larger sheet.");
                            var text = $"{what.Substring(4).ToUpperInvariant()} DOES NOT FIT ON THIS SHEET: USE A LARGER SHEET";
                            var tw = Pdf.TextWidth(text, 2.5);
                            Annotate.DrawNote(items, text, new Vec2(
                                Math.Max(MARGIN + 1, Math.Min(drawn.Box[2] - tw, sw - MARGIN - 1 - tw)),
                                Math.Max(MARGIN + 4, Math.Min(drawn.Box[1] - 1.5, sh - MARGIN - 1))), 2.5, null, Annotate.DANGER);
                        }
                        output.Add(new AnnoBox { Id = a.Id, Box = drawn.Box });
                    }
                    else
                    {
                        var text = isBom ? "BILL OF MATERIALS? (no assembly)" : "CUT LIST? (no structural members)";
                        var at = anchor == "bottomRight"
                            ? new Vec2(atArr[0] - Pdf.TextWidth(text, 2.5), atArr[1] - 1)
                            : new Vec2(atArr[0], atArr[1] + 3);
                        output.Add(new AnnoBox { Id = a.Id, Box = Annotate.DrawNote(items, text, at, 2.5, null, Annotate.DANGER) });
                    }
                    break;
                }
            }
        }
        return output;
    }

    /// <summary>Hatch angles of an assembly section's components in turn (a part's cut is hatched at 45°).</summary>
    private static readonly double[] HATCH_ANGLES = { 45, 135, 60, 120, 30, 150 };

    /// <summary>A section's cut outlines by component, each with its hatch angle.</summary>
    private static List<(List<double[]> Cut, double Angle)> HatchGroups(ProjectionResult pr)
    {
        var cut = pr.Cut ?? new List<double[]>();
        var g = pr.CutGroups;
        if (g == null || g.Count != cut.Count) return new() { (cut, 45) };
        var order = g.Distinct().ToList();
        return order.Select((k, i) => (cut.Where((_, j) => g[j] == k).ToList(), HATCH_ANGLES[i % HATCH_ANGLES.Length])).ToList();
    }

    /// <summary>
    /// Bend centre lines of a flat pattern view (view coordinates placed by tx, ty, s): dashed for
    /// bends up, chain lines for bends down, each with its note ("UP 90° R 1") along its middle.
    /// </summary>
    private static void DrawBendLines(List<Item> items, List<FlatBendLine> bends, double tx, double ty, double s, Func<double, string> fmt)
    {
        foreach (var b in bends)
        {
            var A = new Vec2(tx + b.A.X * s, ty + b.A.Y * s);
            var B = new Vec2(tx + b.B.X * s, ty + b.B.Y * s);
            items.Add(new Item { T = "line", X1 = A.X, Y1 = A.Y, X2 = B.X, Y2 = B.Y, W = THIN, Dash = b.Up ? new double[] { 4, 1.5 } : new double[] { 4, 1.2, 1, 1.2 } });
            var ang = (Math.Atan2(B.Y - A.Y, B.X - A.X) * 180) / Math.PI;
            // Never upside down; along a vertical line it reads upward.
            if (ang >= 90 - 1e-9) ang -= 180;
            if (ang < -90 - 1e-9) ang += 180;
            var t = (ang * Math.PI) / 180;
            // Above the line as it reads.
            var m = new Vec2((A.X + B.X) / 2 + Math.Sin(t) * 1.2, (A.Y + B.Y) / 2 - Math.Cos(t) * 1.2);
            items.Add(new Item
            {
                T = "text", Text = FlatPatterns.BendNote(new FlatBend { Up = b.Up, Angle = b.Angle, Radius = b.Radius }, fmt),
                X = m.X, Y = m.Y, Size = 2.5, Anchor = "middle", Rotate = ang != 0 ? ang : null,
            });
        }
    }

    /// <summary>
    /// What a flat pattern leaves out, in red above its view (below it, past its dimensions, when
    /// the view is at the top of the sheet), wrapped to the view's width (at least 90 mm) and kept
    /// on the sheet, so the drawing does not pass for the whole part. Returns its box.
    /// </summary>
    private static double[] DrawFlatNotes(List<Item> items, List<string> notes, ViewFrame f, bool dims, double[] label, double sheetW)
    {
        const double size = 2;
        var room = Math.Min(Math.Max(f.X1 - f.X0, 90), sheetW - 2 * MARGIN);
        var lines = new List<string>();
        foreach (var n in notes)
        {
            var cur = "";
            foreach (var word in ("NOTE: " + n).Split(' '))
            {
                var next = cur.Length > 0 ? cur + " " + word : word;
                if (cur.Length > 0 && Pdf.TextWidth(next, size) > room) { lines.Add(cur); cur = word; } else cur = next;
            }
            if (cur.Length > 0) lines.Add(cur);
        }
        var width = lines.Max(x => Pdf.TextWidth(x, size));
        var x = Math.Max(MARGIN + 1, Math.Min(f.X0, sheetW - MARGIN - 1 - width));
        var above = f.Y0 - 2 - (lines.Count - 1) * size * 1.4;
        // Above, clear of the label if it went there; else below the dimensions and the label.
        var top = label[3] <= f.Y0 ? Math.Min(above, label[1] - 1 - (lines.Count - 1) * size * 1.4) : above;
        var y = top - size * 0.8 >= MARGIN + 1 ? top : Math.Max(f.Y1 + (dims ? DimBelow : 0), label[1] >= f.Y1 ? label[3] : double.NegativeInfinity) + 1 + size;
        return Annotate.DrawNote(items, string.Join("\n", lines), new Vec2(x, y), size, null, Annotate.DANGER);
    }

    private const double LABEL_SIZE = 2.6;
    /// <summary>How far a view's dimensions reach left of and below its outline.</summary>
    public const double DimLeft = 12;
    public const double DimBelow = 10.5;

    private static bool HasDims(DrawingView v) => v.Dims && v.Kind != "isometric" && v.Type != "detail";

    /// <summary>
    /// A view's label: centred below the view (past its width dimension) unless
    /// something else is there, then above it, then to its right; below when
    /// nothing is free, as before.
    /// </summary>
    private static (Item Item, double[] Box) ViewLabel(string s, ViewFrame f, bool dims, List<double[]> taken, double w, double h)
    {
        var half = Pdf.TextWidth(s, LABEL_SIZE) / 2;
        var cx = (f.X0 + f.X1) / 2;
        // Each candidate's text box allows 1 mm of air around the capitals.
        (Item Item, double[] Box) At(double x, double y, string anchor)
        {
            var x0 = anchor == "start" ? x : x - half;
            var box = new[] { x0 - 1, y - LABEL_SIZE * 0.75 - 1, x0 + 2 * half + 1, y + 1 };
            return (new Item { T = "text", Text = s, X = x, Y = y, Size = LABEL_SIZE, Anchor = anchor }, box);
        }
        var below = At(cx, f.Y1 + (dims ? 16 : 7), "middle");
        var candidates = new[] { below, At(cx, f.Y0 - 3, "middle"), At(f.X1 + 4, (f.Y0 + f.Y1) / 2 + LABEL_SIZE * 0.375, "start") };
        bool Free(double[] b) =>
            b[0] >= MARGIN && b[1] >= MARGIN && b[2] <= w - MARGIN && b[3] <= h - MARGIN &&
            !taken.Any(o => b[0] < o[2] && b[2] > o[0] && b[1] < o[3] && b[3] > o[1]);
        foreach (var c in candidates) if (Free(c.Box)) return c;
        return below;
    }

    private const double DIM_TEXT = 3;

    /// <summary>
    /// Overall dimension between two points (horizontal below, vertical left).
    /// Where the extension lines are too close together, the arrows point in
    /// from outside them and the value sits beyond the end of the dimension line
    /// (right of a horizontal one, below a vertical one), instead of arrows and
    /// text piling up on top of the lines. Returns the box the value takes.
    /// </summary>
    private static double[] Dimension(List<Item> items, Vec2 a, Vec2 b, string side, string label)
    {
        const double off = 8, ext = 2, arrow = 2.4, aw = 0.8, gap = 1.2;
        var len = side == "below" ? b.X - a.X : b.Y - a.Y;
        var tw = Pdf.TextWidth(label, DIM_TEXT);
        var arrowsOut = len < 2 * arrow + 1;
        var textOut = tw + 2 > len;
        // Arrowhead length along the line from a's tip (b's points the other way).
        var tip = arrowsOut ? -arrow : arrow;
        // How far the dimension line runs past each end: to the outside arrows, then along the value.
        var before = arrowsOut ? arrow + 1 : 0;
        var after = (arrowsOut ? arrow + 1 : 0) + (textOut ? tw + 1 : 0);
        void Text(double x, double y, string anchor, double? rotate = null) =>
            items.Add(new Item { T = "text", Text = label, X = x, Y = y, Size = DIM_TEXT, Anchor = anchor, Rotate = rotate });
        if (side == "below")
        {
            var y = a.Y + off;
            items.Add(new Item { T = "line", X1 = a.X, Y1 = a.Y + 1, X2 = a.X, Y2 = y + ext, W = THIN });
            items.Add(new Item { T = "line", X1 = b.X, Y1 = b.Y + 1, X2 = b.X, Y2 = y + ext, W = THIN });
            items.Add(new Item { T = "line", X1 = a.X - before, Y1 = y, X2 = b.X + after, Y2 = y, W = THIN });
            items.Add(new Item { T = "tri", A = new[] { a.X, y }, B = new[] { a.X + tip, y - aw }, C = new[] { a.X + tip, y + aw } });
            items.Add(new Item { T = "tri", A = new[] { b.X, y }, B = new[] { b.X - tip, y - aw }, C = new[] { b.X - tip, y + aw } });
            var x0 = textOut ? b.X + after - tw : (a.X + b.X - tw) / 2;
            if (textOut) Text(x0, y - gap, "start");
            else Text(x0 + tw / 2, y - gap, "middle");
            return new[] { x0, y - gap - DIM_TEXT * 0.75, x0 + tw, y - gap };
        }
        {
            var x = a.X - off;
            items.Add(new Item { T = "line", X1 = a.X - 1, Y1 = a.Y, X2 = x - ext, Y2 = a.Y, W = THIN });
            items.Add(new Item { T = "line", X1 = b.X - 1, Y1 = b.Y, X2 = x - ext, Y2 = b.Y, W = THIN });
            // The value goes below the lower end, into the room kept for the width dimension and label.
            items.Add(new Item { T = "line", X1 = x, Y1 = a.Y - before, X2 = x, Y2 = b.Y + after, W = THIN });
            items.Add(new Item { T = "tri", A = new[] { x, a.Y }, B = new[] { x - aw, a.Y + tip }, C = new[] { x + aw, a.Y + tip } });
            items.Add(new Item { T = "tri", A = new[] { x, b.Y }, B = new[] { x - aw, b.Y - tip }, C = new[] { x + aw, b.Y - tip } });
            // Turned a quarter to read upward: 'end' puts the top of the value at its point.
            var y0 = textOut ? b.Y + after - tw : (a.Y + b.Y - tw) / 2;
            if (textOut) Text(x - gap, y0, "end", -90);
            else Text(x - gap, y0 + tw / 2, "middle", -90);
            return new[] { x - gap - DIM_TEXT * 0.75, y0, x - gap, y0 + tw };
        }
    }

    private static void TitleBlock(List<Item> items, double w, double h, DrawingDoc d, SheetInfo info)
    {
        var x = w - MARGIN - TITLE_W;
        var y = h - MARGIN - TITLE_H;
        var row = TITLE_H / 3;
        items.Add(new Item { T = "rect", X = x, Y = y, W = TITLE_W, H = TITLE_H, Sw = 0.5 });
        items.Add(new Item { T = "line", X1 = x, Y1 = y + row, X2 = x + TITLE_W, Y2 = y + row, W = 0.25 });
        items.Add(new Item { T = "line", X1 = x, Y1 = y + 2 * row, X2 = x + TITLE_W, Y2 = y + 2 * row, W = 0.25 });
        var c1 = x + 110;
        var c2 = x + 56;
        items.Add(new Item { T = "line", X1 = c1, Y1 = y, X2 = c1, Y2 = y + TITLE_H, W = 0.25 });
        items.Add(new Item { T = "line", X1 = c2, Y1 = y + row, X2 = c2, Y2 = y + TITLE_H, W = 0.25 });
        void Label(string s, double lx, double ly) => items.Add(new Item { T = "text", Text = s, X = lx + 1.5, Y = ly + 3, Size = 1.8 });
        // Long values shrink to fit their cell, down to a legible minimum, then are cut short.
        void Value(string s, double lx, double ly, double cellW, double size = 3.2, bool bold = false)
        {
            var f = FitText(s, cellW - 3, size, bold);
            items.Add(new Item { T = "text", Text = f.S, X = lx + 1.5, Y = ly + row - 2, Size = f.Size, Bold = bold ? true : null });
        }
        var right = x + TITLE_W;
        Label("TITLE", x, y); Value(string.IsNullOrEmpty(d.Title) ? info.PartName : d.Title, x, y, c1 - x, 4, true);
        Label("SCALE", c1, y); Value(ScaleLabel(d.Scale), c1, y, right - c1);
        Label("MATERIAL", x, y + row); Value(info.Material, x, y + row, c2 - x, 2.8);
        Label("UNITS", c2, y + row); Value(info.Units, c2, y + row, c1 - c2, 2.8);
        Label("DATE", c1, y + row); Value(info.Date, c1, y + row, right - c1, 2.8);
        Label("DRAWN BY", x, y + 2 * row); Value(d.DrawnBy ?? "", x, y + 2 * row, c2 - x, 2.8);
        Label("SHEET", c2, y + 2 * row); Value($"{d.Sheet}{(d.Landscape ? "" : " portrait")}", c2, y + 2 * row, c1 - c2, 2.8);
        Label("NOTES", c1, y + 2 * row); Value(d.Notes ?? "", c1, y + 2 * row, right - c1, 2.4);
    }

    /// <summary>The title block's size on the sheet (the full one is as large as the basic one).</summary>
    public static (double W, double H) TitleBlockSize(DrawingDoc d) => (TITLE_W, TITLE_H);

    /// <summary>Fits a value into a cell: long values shrink, down to a legible minimum, then are cut short.</summary>
    private static (string S, double Size) FitText(string s, double room, double size, bool bold = false)
    {
        var fitted = s;
        var w = Pdf.TextWidth(s, size, bold);
        if (w > room)
        {
            size = Math.Max(MIN_TEXT, (size * room) / w);
            if (Pdf.TextWidth(s, size, bold) > room + 1e-9)
            {
                var n = s.Length;
                while (n > 0 && Pdf.TextWidth(s.Substring(0, n).TrimEnd() + (char)0x2026, size, bold) > room) n--;
                fitted = s.Substring(0, n).TrimEnd() + (char)0x2026;
            }
        }
        return (fitted, size);
    }

    /// <summary>
    /// The full title block: title, scale and sheet number; material, units, the projection
    /// symbol, date and revision; drawn by, sheet size and notes.
    /// </summary>
    private static void TitleBlockFull(List<Item> items, double w, double h, DrawingDoc d, SheetInfo info)
    {
        var x = w - MARGIN - TITLE_W;
        var y = h - MARGIN - TITLE_H;
        var row = TITLE_H / 3;
        var right = x + TITLE_W;
        items.Add(new Item { T = "rect", X = x, Y = y, W = TITLE_W, H = TITLE_H, Sw = 0.5 });
        void Hl(double yy) => items.Add(new Item { T = "line", X1 = x, Y1 = yy, X2 = right, Y2 = yy, W = 0.25 });
        void Vl(double xx, double y0, double y1) => items.Add(new Item { T = "line", X1 = xx, Y1 = y0, X2 = xx, Y2 = y1, W = 0.25 });
        Hl(y + row);
        Hl(y + 2 * row);
        var c1 = x + 110;
        var c2 = x + 56;
        var c3 = x + 83;
        var c4 = x + 140;
        Vl(c1, y, y + TITLE_H);
        Vl(c4, y, y + 2 * row);
        Vl(c2, y + row, y + TITLE_H);
        Vl(c3, y + row, y + 2 * row);
        void Label(string s, double lx, double ly) => items.Add(new Item { T = "text", Text = s, X = lx + 1.5, Y = ly + 3, Size = 1.8 });
        void Value(string s, double lx, double ly, double cellW, double size = 3.2, bool bold = false)
        {
            var f = FitText(s, cellW - 3, size, bold);
            items.Add(new Item { T = "text", Text = f.S, X = lx + 1.5, Y = ly + row - 2, Size = f.Size, Bold = bold ? true : null });
        }
        Label("TITLE", x, y); Value(string.IsNullOrEmpty(d.Title) ? info.PartName : d.Title, x, y, c1 - x, 4, true);
        Label("SCALE", c1, y); Value(ScaleLabel(d.Scale), c1, y, c4 - c1);
        Label("SHEET", c4, y); Value("1 OF 1", c4, y, right - c4, 2.8);
        Label("MATERIAL", x, y + row); Value(info.Material, x, y + row, c2 - x, 2.8);
        Label("UNITS", c2, y + row); Value(info.Units, c2, y + row, c3 - c2, 2.8);
        Label(d.Projection == "first" ? "FIRST ANGLE" : "THIRD ANGLE", c3, y + row);
        ProjectionSymbol(items, (c3 + c1) / 2, y + row + row * 0.62, d.Projection == "first");
        Label("DATE", c1, y + row); Value(info.Date, c1, y + row, c4 - c1, 2.8);
        Label("REV", c4, y + row); Value(d.Revision ?? "", c4, y + row, right - c4, 2.8);
        Label("DRAWN BY", x, y + 2 * row); Value(d.DrawnBy ?? "", x, y + 2 * row, c2 - x, 2.8);
        Label("SIZE", c2, y + 2 * row); Value($"{d.Sheet}{(d.Landscape ? "" : " portrait")}", c2, y + 2 * row, c1 - c2, 2.8);
        Label("NOTES", c1, y + 2 * row); Value(d.Notes ?? "", c1, y + 2 * row, right - c1, 2.4);
    }

    /// <summary>
    /// The projection symbol, centred at (cx, cy): a truncated cone seen from the side and from
    /// its small end. Third angle: the side view left, its small end toward the end view on the
    /// right; first angle: the end view left, the side view right with its large end toward it.
    /// </summary>
    public static void ProjectionSymbol(List<Item> items, double cx, double cy, bool first)
    {
        const double D = 5, dd = 2.6, L = 5, gap = 3;
        var total = L + gap + D;
        var left = cx - total / 2;
        double tx, ex;
        if (first) { tx = left + D + gap; ex = left + D / 2; } else { tx = left; ex = left + L + gap + D / 2; }
        const double w = 0.25;
        // Side view: large end on the left, small end on the right.
        var pts = new[]
        {
            new Vec2(tx, cy - D / 2), new Vec2(tx + L, cy - dd / 2), new Vec2(tx + L, cy + dd / 2), new Vec2(tx, cy + D / 2),
        };
        for (var i = 0; i < 4; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % 4];
            items.Add(new Item { T = "line", X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, W = w });
        }
        items.Add(new Item { T = "circle", Cx = ex, Cy = cy, R = D / 2, W = w });
        items.Add(new Item { T = "circle", Cx = ex, Cy = cy, R = dd / 2, W = w });
        // Centrelines.
        items.Add(new Item { T = "line", X1 = tx - 1, Y1 = cy, X2 = tx + L + 1, Y2 = cy, W = 0.13, Dash = new double[] { 2, 0.5, 0.5, 0.5 } });
        items.Add(new Item { T = "line", X1 = ex - D / 2 - 1, Y1 = cy, X2 = ex + D / 2 + 1, Y2 = cy, W = 0.13, Dash = new double[] { 2, 0.5, 0.5, 0.5 } });
        items.Add(new Item { T = "line", X1 = ex, Y1 = cy - D / 2 - 1, X2 = ex, Y2 = cy + D / 2 + 1, W = 0.13, Dash = new double[] { 2, 0.5, 0.5, 0.5 } });
    }

    // ---------- renderers ----------

    private static readonly string Q = ((char)34).ToString();

    private static string F4(double v) => (v == 0 ? 0 : v).ToString("F4", Inv);
    private static string F5(double v) => (v == 0 ? 0 : v).ToString("F5", Inv);

    /// <summary>
    /// Text for XML: markup characters escaped, and characters XML 1.0 forbids
    /// (control characters, lone surrogates, U+FFFE/U+FFFF) dropped, since one of
    /// them in a title or note makes the whole SVG fail to open.
    /// </summary>
    private static string Esc(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sb.Append(c).Append(s[i + 1]);
                i++;
                continue;
            }
            if (char.IsSurrogate(c)) continue;
            if (((c <= 0x08) || c == 0x0b || c == 0x0c || (c >= 0x0e && c <= 0x1f) || c == 0xfffe || c == 0xffff)) continue;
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

    /// <summary>SVG document (millimetre units).</summary>
    public static string ToSvg(List<Item> items, double w, double h, SvgOptions? opts = null)
    {
        opts ??= new SvgOptions();
        var ink = opts.Ink ?? "#000";
        var parts = new List<string>();
        parts.Add($"""<svg xmlns="http://www.w3.org/2000/svg" width="{Js.Num(w)}mm" height="{Js.Num(h)}mm" viewBox="0 0 {Js.Num(w)} {Js.Num(h)}" font-family="Helvetica, Arial, sans-serif">""");
        if (!string.IsNullOrEmpty(opts.Title)) parts.Add($"<title>{Esc(opts.Title!)}</title>");
        parts.Add($"""<rect x="0" y="0" width="{Js.Num(w)}" height="{Js.Num(h)}" fill="{opts.Background ?? "#fff"}"/>""");
        string? view = null;
        foreach (var it in items)
        {
            var v = it.T == "path" ? it.View : null;
            if (v != view)
            {
                if (!string.IsNullOrEmpty(view)) parts.Add("</g>");
                if (!string.IsNullOrEmpty(v)) parts.Add($"""<g data-view="{Esc(v!)}">""");
                view = v;
            }
            var col = it.Color ?? ink;
            switch (it.T)
            {
                case "path":
                {
                    var dash = it.Dash != null ? $" stroke-dasharray={Q}{string.Join(" ", it.Dash.Select(x => F4(x / it.S)))}{Q}" : "";
                    parts.Add($"""<path d="{it.D}" transform="translate({F4(it.Tx)} {F4(it.Ty)}) scale({Js.Num(it.S)})" fill="none" stroke="{col}" stroke-width="{F5(it.W / it.S)}" stroke-linecap="round" stroke-linejoin="round"{dash}/>""");
                    break;
                }
                case "line":
                {
                    var dash = it.Dash != null ? $" stroke-dasharray={Q}{string.Join(" ", it.Dash.Select(x => Js.Num(x)))}{Q}" : "";
                    parts.Add($"""<line x1="{Js.Num(it.X1)}" y1="{Js.Num(it.Y1)}" x2="{Js.Num(it.X2)}" y2="{Js.Num(it.Y2)}" stroke="{col}" stroke-width="{Js.Num(it.W)}"{dash}/>""");
                    break;
                }
                case "rect":
                    parts.Add($"""<rect x="{Js.Num(it.X)}" y="{Js.Num(it.Y)}" width="{Js.Num(it.W)}" height="{Js.Num(it.H)}" fill="none" stroke="{ink}" stroke-width="{Js.Num(it.Sw)}"/>""");
                    break;
                case "circle":
                {
                    var dash = it.Dash != null ? $" stroke-dasharray={Q}{string.Join(" ", it.Dash.Select(x => Js.Num(x)))}{Q}" : "";
                    parts.Add($"""<circle cx="{Js.Num(it.Cx)}" cy="{Js.Num(it.Cy)}" r="{Js.Num(it.R)}" fill="none" stroke="{col}" stroke-width="{Js.Num(it.W)}"{dash}/>""");
                    break;
                }
                case "tri":
                    parts.Add($"""<path d="M{Js.Num(it.A![0])} {Js.Num(it.A[1])}L{Js.Num(it.B![0])} {Js.Num(it.B[1])}L{Js.Num(it.C![0])} {Js.Num(it.C[1])}Z" fill="{col}"/>""");
                    break;
                case "text":
                {
                    var anchor = it.Anchor == "middle" ? "middle" : it.Anchor == "end" ? "end" : "start";
                    var rot = it.Rotate is double rv && rv != 0 ? $" transform={Q}rotate({Js.Num(rv)} {Js.Num(it.X)} {Js.Num(it.Y)}){Q}" : "";
                    var bold = it.Bold == true ? """ font-weight="bold" """ : "";
                    parts.Add($"""<text x="{Js.Num(it.X)}" y="{Js.Num(it.Y)}" font-size="{Js.Num(it.Size)}" text-anchor="{anchor}"{bold}fill="{col}"{rot}>{Esc(it.Text)}</text>""");
                    break;
                }
            }
        }
        if (!string.IsNullOrEmpty(view)) parts.Add("</g>");
        parts.Add("</svg>");
        return string.Concat(parts);
    }

    public static byte[] ToPdf(List<Item> items, double w, double h, string title)
    {
        var pdf = new PdfPage(w, h);
        foreach (var it in items)
        {
            var rgb = RgbOf(it.Color);
            switch (it.T)
            {
                case "path":
                    pdf.Path(it.D, it.Tx, it.Ty, it.S, new StrokeStyle { Width = it.W, Dash = it.Dash, Rgb = rgb });
                    break;
                case "line":
                    pdf.Line(it.X1, it.Y1, it.X2, it.Y2, new StrokeStyle { Width = it.W, Dash = it.Dash, Rgb = rgb });
                    break;
                case "rect":
                    pdf.Rect(it.X, it.Y, it.W, it.H, new StrokeStyle { Width = it.Sw });
                    break;
                case "circle":
                    pdf.Path(CirclePath(it.Cx, it.Cy, it.R), 0, 0, 1, new StrokeStyle { Width = it.W, Dash = it.Dash, Rgb = rgb });
                    break;
                case "tri":
                    pdf.Triangle(it.A!, it.B!, it.C!, rgb);
                    break;
                case "text":
                    pdf.Text(it.Text, it.X, it.Y, it.Size, new TextOpts
                    {
                        Bold = it.Bold, Anchor = it.Anchor, Rotate = it.Rotate is double r && r != 0 ? -r : null, Rgb = rgb,
                    });
                    break;
            }
        }
        return pdf.Build(title);
    }

    /// <summary>SVG path data of a whole circle (two half arcs).</summary>
    public static string CirclePath(double cx, double cy, double r)
    {
        var n = Js.Num(r);
        return $"M{Js.Num(cx + r)} {Js.Num(cy)}A{n} {n} 0 1 1 {Js.Num(cx - r)} {Js.Num(cy)}A{n} {n} 0 1 1 {Js.Num(cx + r)} {Js.Num(cy)}";
    }

    private static readonly Regex HexColor = new("^#([0-9a-fA-F]{2})([0-9a-fA-F]{2})([0-9a-fA-F]{2})$", RegexOptions.Compiled);

    /// <summary>A #rrggbb colour as PDF components.</summary>
    private static double[]? RgbOf(string? c)
    {
        var m = c != null ? HexColor.Match(c) : Match.Empty;
        if (!m.Success) return null;
        return new[]
        {
            Convert.ToInt32(m.Groups[1].Value, 16) / 255.0,
            Convert.ToInt32(m.Groups[2].Value, 16) / 255.0,
            Convert.ToInt32(m.Groups[3].Value, 16) / 255.0,
        };
    }
}
