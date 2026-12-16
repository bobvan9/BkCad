// Ported from reference/everything/src/cad/src/core/tessellate.js (AGPL-3.0-only).
//
// Turns entities into display-list primitives (see Display.cs) with fully
// resolved styles: ByLayer and ByBlock colors, linetypes and lineweights,
// layer visibility and transparency, block references (nested), text,
// dimensions and hatches.
//
// The reference's view-dependent curve tessellation (clip / appendFine) is
// not ported yet; ctx.View still sizes construction lines.

using BkCad.Core;

namespace BkCad.Geometry;

/// <summary>An entity color: an ACI index and/or a resolved true color.</summary>
public readonly record struct ColorValue(int Index, Rgb? True)
{
    public static implicit operator ColorValue(int index) => new(index, null);
    public bool IsForeground => True == null && Index == 7;
    public bool IsByLayer => True == null && Index == Schema.ColorByLayer;
    public bool IsByBlock => True == null && Index == Schema.ColorByBlock;
}

/// <summary>Render context (same fields as the reference's makeContext result).</summary>
public sealed class EmitContext
{
    public required Drawing Drawing;
    /// <summary>RGB for color index 7.</summary>
    public Rgb Fg = new(255, 255, 255);
    /// <summary>Chord tolerance in world units.</summary>
    public double Tol = 0.01;
    /// <summary>[minX, minY, maxX, maxY] visible area (clips construction lines).</summary>
    public double[] View = [-1e6, -1e6, 1e6, 1e6];
    /// <summary>World size of point markers.</summary>
    public double PointSize = 1;
    /// <summary>Optional set of ids to skip (e.g. objects being edited).</summary>
    public HashSet<int>? Hidden;
    public double Ltscale = 1;
    public bool Plot;
    public int HatchLimit = 200000;
    public HashSet<string>? Warnings;
    /// <summary>Include scaled linetype patterns in styles (exporters); the GPU renderer only needs basePattern and ltscale.</summary>
    public bool Patterns = true;
    /// <summary>Measuring extents: construction lines inside blocks are skipped.</summary>
    public bool Bounds;
    public bool IgnoreVisibility;
    public HashSet<string>? BlockStack;
    /// <summary>View-dependent tessellation of very large curves (see Tessellate.FineClip).</summary>
    public Tessellate.FineClip? Clip;

    public static EmitContext Make(Drawing drawing) =>
        new() { Drawing = drawing, Ltscale = drawing.Header.Ltscale is var ls && ls != 0 ? ls : 1 };

    public EmitContext Clone() => (EmitContext)MemberwiseClone();
}

/// <summary>Resolved style of an enclosing block reference (for ByBlock).</summary>
public sealed class ParentStyle
{
    public string Layer = "0";
    public ColorValue Color = Schema.ColorByLayer;
    public string Linetype = "ByLayer";
    public int Lineweight = Schema.LwByLayer;
    public double Ltscale = 1;
    /// <summary>Color of a block reference with an explicit color: content whose own color is
    /// not ByLayer is drawn in this color, so the reference's color can be changed without exploding.</summary>
    public ColorValue? OverrideColor;
}

/// <summary>Effective style values for an entity (before conversion to a sink style).</summary>
internal sealed class EffStyle
{
    public required string LayerName;
    public Layer? Layer;
    public required ColorValue Color;
    public required string Linetype;
    public required int Lineweight;
    public double Transparency;
    public double Ltscale;
    /// <summary>Color came from an ancestor block reference's override, not from the entity.</summary>
    public bool ColorOverridden;
}

public static class Emit
{
    private const int MaxDepth = 16;
    private static readonly double[] Empty = [];

    private static readonly Dictionary<double, int> LwIndex = Schema.Lineweights
        .Select((w, i) => (w, i)).ToDictionary(t => (double)t.w, t => t.i);

    private static ColorValue EntityColor(Entity ent) =>
        ent.TrueColor is { } tc
            ? new ColorValue(-1, new Rgb((byte)(tc >> 16 & 255), (byte)(tc >> 8 & 255), (byte)(tc & 255)))
            : new ColorValue(ent.Color, null);

    private static ColorValue LayerColor(Layer? layer) =>
        layer == null ? new ColorValue(7, null)
        : layer.TrueColor is { } tc
            ? new ColorValue(-1, new Rgb((byte)(tc >> 16 & 255), (byte)(tc >> 8 & 255), (byte)(tc & 255)))
            : new ColorValue(layer.Color, null);

    private static ColorValue ResolveColor(ColorValue c, Layer? layer, ParentStyle? parent)
    {
        if (c.IsByLayer) c = LayerColor(layer);
        else if (c.IsByBlock) c = parent?.Color ?? new ColorValue(7, null);
        return c;
    }

    private static Rgb ColorToRgb(ColorValue c, Rgb fg)
    {
        if (c.True is { } rgb) return rgb;
        if (c.Index is 7 or Schema.ColorByLayer or Schema.ColorByBlock) return fg;
        return c.Index >= 1 && c.Index <= 255 ? Colors.Palette[c.Index] : fg;
    }

    private static EffStyle Effective(Entity ent, EmitContext ctx, ParentStyle? parent)
    {
        var d = ctx.Drawing;
        var layerName = ent.Layer ?? "0";
        if (parent != null && layerName == "0") layerName = parent.Layer;
        var layer = d.Layers.GetValueOrDefault(layerName) ?? d.Layers.GetValueOrDefault("0");
        var own = EntityColor(ent);
        var color = ResolveColor(own, layer, parent);
        // A block reference with an explicit color re-tints the content of its
        // block, except content that follows its layer (ByLayer).
        var overridden = false;
        if (parent?.OverrideColor is { } oc && !own.IsByLayer)
        {
            color = oc;
            overridden = true;
        }
        var lt = ent.Linetype ?? "ByLayer";
        if (lt == "ByLayer") lt = layer?.Linetype ?? "Continuous";
        else if (lt == "ByBlock") lt = parent?.Linetype ?? "Continuous";
        var lw = ent.Lineweight;
        if (lw == Schema.LwByLayer) lw = layer?.Lineweight ?? Schema.LwDefault;
        else if (lw == Schema.LwByBlock) lw = parent?.Lineweight ?? Schema.LwDefault;
        var transparency = layer?.Transparency ?? 0;
        return new EffStyle
        {
            LayerName = layerName,
            Layer = layer,
            Color = color,
            Linetype = lt,
            Lineweight = lw,
            Transparency = transparency,
            Ltscale = ent.Ltscale * (parent?.Ltscale ?? 1),
            ColorOverridden = overridden,
        };
    }

    private static DisplayStyle ToSinkStyle(EffStyle eff, EmitContext ctx, int id)
    {
        var lt = ctx.Drawing.Linetypes.GetValueOrDefault(eff.Linetype);
        double[] basePattern = lt?.Pattern ?? Empty;
        var lts = ctx.Ltscale * eff.Ltscale;
        var lw = eff.Lineweight;
        if (lw < 0) lw = Schema.DefaultLineweight;
        var rgb = ColorToRgb(eff.Color, ctx.Fg);
        return new DisplayStyle
        {
            Rgb = rgb,
            Aci7 = eff.Color.IsForeground,
            Lw = lw,
            LwIndex = LwIndex.TryGetValue(lw, out var idx) ? idx : LwIndex[Schema.DefaultLineweight],
            Pattern = basePattern.Length > 0 && ctx.Patterns ? basePattern.Select(v => v * lts).ToArray() : Empty,
            BasePattern = basePattern,
            Ltscale = lts,
            Id = id,
            Alpha = 1 - eff.Transparency / 100.0,
        };
    }

    /// <summary>Same style with a different color value (for dimension parts).</summary>
    private static DisplayStyle WithColor(DisplayStyle style, int c, EmitContext ctx, EffStyle eff)
    {
        if (c == Schema.ColorByBlock || eff.ColorOverridden) return style;
        var col = c == Schema.ColorByLayer ? LayerColor(eff.Layer) : new ColorValue(c, null);
        return style with { Rgb = ColorToRgb(col, ctx.Fg), Aci7 = col.IsForeground };
    }

    /// <summary>Wraps a sink and applies an affine matrix to all points.</summary>
    private sealed class TransformSink : IDisplaySink
    {
        private readonly IDisplaySink _sink;
        private readonly Matrix2D _m;

        public TransformSink(IDisplaySink sink, Matrix2D m)
        {
            _sink = sink;
            _m = m;
        }

        private double[] T(double[] pts)
        {
            var output = new double[pts.Length];
            for (var i = 0; i + 1 < pts.Length; i += 2)
            {
                var x = pts[i];
                var y = pts[i + 1];
                output[i] = _m.A * x + _m.C * y + _m.E;
                output[i + 1] = _m.B * x + _m.D * y + _m.F;
            }
            return output;
        }

        public void Line(double[] pts, bool closed, DisplayStyle style) => _sink.Line(T(pts), closed, style);

        // A mirroring matrix flips ring orientation; the fill rule does not care.
        public void Fill(double[][] rings, DisplayStyle style) => _sink.Fill(rings.Select(T).ToArray(), style);

        public void Segs(double[] segs, DisplayStyle style) => _sink.Segs(T(segs), style);
    }

    /// <summary>Matrix of an insert: T(x, y) * R(rot) * S(sx, sy) * T(-bx, -by).</summary>
    public static Matrix2D InsertMatrix(InsertEntity ins, Block block)
    {
        var c = Math.Cos(ins.Rot);
        var s = Math.Sin(ins.Rot);
        var sx = ins.Sx;
        var sy = ins.Sy;
        var bx = block.Bx;
        var by = block.By;
        var a = c * sx;
        var b = s * sx;
        var cc = -s * sy;
        var d = c * sy;
        return new Matrix2D(a, b, cc, d, ins.X - (a * bx + cc * by), ins.Y - (b * bx + d * by));
    }

    /// <summary>Product m * n (applies n first, then m), the reference's mulMatrix.</summary>
    public static Matrix2D MulMatrix(Matrix2D m, Matrix2D n) => Matrix2D.Multiply(m, n);

    /// <summary>
    /// Emit one entity into `sink`. `parent` carries the resolved style of an
    /// enclosing block reference (for ByBlock) and is null at the top level.
    /// </summary>
    public static void EmitEntity(Entity ent, IDisplaySink sink, EmitContext ctx, ParentStyle? parent = null, int? topId = null, int depth = 0)
    {
        var top = topId ?? ent.Id;
        var eff = Effective(ent, ctx, parent);
        var layer = eff.Layer;
        if (!ctx.IgnoreVisibility && layer != null && (!layer.On || layer.Frozen)) return;
        if (ctx.Plot && layer != null && !layer.Plot) return;
        var style = ToSinkStyle(eff, ctx, top);
        switch (ent)
        {
            case LineEntity line:
                sink.Line([line.X1, line.Y1, line.X2, line.Y2], false, style);
                return;
            case XLineEntity or RayEntity:
                EmitInfinite(ent, sink, ctx, style);
                return;
            case CircleEntity or ArcEntity or EllipseEntity or SplineEntity:
                foreach (var p in Tessellate.TessellateEntity(ent, ctx.Tol, ctx.Clip)) sink.Line(p.Pts.ToArray(), p.Closed, style);
                return;
            case PolylineEntity pl:
                EmitPolyline(pl, sink, ctx, style);
                return;
            case PointEntity pt:
                EmitPoint(pt, sink, ctx, style);
                return;
            case TextEntity t:
                EmitStrokes(TextLayout.LayoutText(t, ctx.Drawing.TextStyles.GetValueOrDefault(t.Style)).Strokes,
                    sink, style with { BasePattern = Empty, Pattern = Empty });
                return;
            case MTextEntity mt:
                EmitStrokes(TextLayout.LayoutMText(mt, ctx.Drawing.TextStyles.GetValueOrDefault(mt.Style)).Strokes,
                    sink, style with { BasePattern = Empty, Pattern = Empty });
                return;
            case DimensionEntity or LeaderEntity:
                EmitDimension(ent, sink, ctx, style, eff);
                return;
            case HatchEntity h:
                EmitHatch(h, sink, ctx, style);
                return;
            case InsertEntity ins:
                EmitInsert(ins, sink, ctx, eff, top, depth);
                return;
        }
    }

    private static void EmitStrokes(List<double[]> strokes, IDisplaySink sink, DisplayStyle style)
    {
        foreach (var s in strokes) if (s.Length >= 4) sink.Line(s, false, style);
    }

    /// <summary>
    /// Construction lines are drawn as a segment just covering the view, centred
    /// on the point of the line nearest the view centre, so its ends stay close
    /// to the view and keep full precision.
    /// </summary>
    private static void EmitInfinite(Entity ent, IDisplaySink sink, EmitContext ctx, DisplayStyle style)
    {
        if (ctx.Bounds && ctx.BlockStack != null) return;
        double x, y, dx, dy;
        if (ent is XLineEntity xl)
        {
            (x, y, dx, dy) = (xl.X, xl.Y, xl.Dx, xl.Dy);
        }
        else
        {
            var r = (RayEntity)ent;
            (x, y, dx, dy) = (r.X, r.Y, r.Dx, r.Dy);
        }
        var view = ctx.View;
        var cx = (view[0] + view[2]) / 2;
        var cy = (view[1] + view[3]) / 2;
        var diag = Math.Sqrt((view[2] - view[0]) * (view[2] - view[0]) + (view[3] - view[1]) * (view[3] - view[1]));
        var tc = (cx - x) * dx + (cy - y) * dy;
        var t0 = tc - diag;
        var t1 = tc + diag;
        if (ent is RayEntity)
        {
            if (t1 < 0) return;
            t0 = Math.Max(0, t0);
        }
        // Dashes start at the segment start: start on a whole pattern from the
        // base point so they stay put while the view moves.
        double period = 0;
        foreach (var v in style.BasePattern) period += Math.Abs(v);
        period *= style.Ltscale;
        if (period > 0 && double.IsFinite(t0 / period)) t0 = Math.Floor(t0 / period) * period;
        sink.Line([x + dx * t0, y + dy * t0, x + dx * t1, y + dy * t1], false, style);
    }

    private static void EmitPolyline(PolylineEntity ent, IDisplaySink sink, EmitContext ctx, DisplayStyle style)
    {
        var parts = Tessellate.TessellateEntity(ent, ctx.Tol, ctx.Clip);
        if (!(ent.Width > 0))
        {
            foreach (var p in parts) sink.Line(p.Pts.ToArray(), p.Closed, style);
            return;
        }
        var solid = style with { BasePattern = Empty, Pattern = Empty };
        foreach (var p in parts) EmitBand(p.Pts.ToArray(), p.Closed, ent.Width / 2, sink, solid);
    }

    /// <summary>Longest mitre, in half widths, before a corner of a wide polyline is cut off instead.</summary>
    private const double MiterLimit = 4;
    private const double MiterMin = 2 / (MiterLimit * MiterLimit);

    /// <summary>The points without repeats of the previous point (the same array when there are none).</summary>
    private static double[] DistinctPoints(double[] pts, bool closed)
    {
        var n = pts.Length >> 1;
        var same = closed && n > 2 && pts[0] == pts[2 * n - 2] && pts[1] == pts[2 * n - 1];
        for (var i = 2; !same && i < 2 * n; i += 2) same = pts[i] == pts[i - 2] && pts[i + 1] == pts[i - 1];
        if (!same) return pts;
        var p = new List<double>();
        for (var i = 0; i < 2 * n; i += 2)
        {
            var k = p.Count;
            if (k > 0 && p[k - 2] == pts[i] && p[k - 1] == pts[i + 1]) continue;
            p.Add(pts[i]);
            p.Add(pts[i + 1]);
        }
        n = p.Count >> 1;
        if (closed && n > 2 && p[0] == p[2 * n - 2] && p[1] == p[2 * n - 1]) p.RemoveRange(p.Count - 2, 2);
        return p.ToArray();
    }

    /// <summary>
    /// Band of half width hw along a flat polyline: one quad per segment. Segments
    /// share their corner points at a joint (a mitre), so the band has no notch on
    /// the outside of a corner and no overlap on the inside. Very sharp corners are
    /// cut off (a bevel), and where the corner lines of a short segment cross
    /// before the full width (a tight arc) that edge shrinks to the crossing.
    /// </summary>
    private static void EmitBand(double[] pts, bool closed, double hw, IDisplaySink sink, DisplayStyle style)
    {
        var p = DistinctPoints(pts, closed);
        var n = p.Length >> 1;
        if (n < 2) return;
        var loop = closed && n > 2;
        var segs = loop ? n : n - 1;
        // Unit direction and length of the current segment, starting with the first.
        var dx = p[2] - p[0];
        var dy = p[3] - p[1];
        var cl = Math.Sqrt(dx * dx + dy * dy);
        var cx = dx / cl;
        var cy = dy / cl;
        var fx = cx;
        var fy = cy;
        // Mitre offset to the left at the start of the current segment (sm: there is one).
        var sm = false;
        double sx = 0, sy = 0;
        if (loop)
        {
            dx = p[0] - p[2 * n - 2];
            dy = p[1] - p[2 * n - 1];
            var l = Math.Sqrt(dx * dx + dy * dy);
            var px = dx / l;
            var py = dy / l;
            var k = 1 + px * cx + py * cy;
            if (k > MiterMin)
            {
                sm = true;
                sx = -(py + cy) / k * hw;
                sy = (px + cx) / k * hw;
            }
        }
        for (var i = 0; i < segs; i++)
        {
            var j = (i + 1) % n;
            var ax = p[i * 2];
            var ay = p[i * 2 + 1];
            var bx = p[j * 2];
            var by = p[j * 2 + 1];
            var nx = -cy * hw;
            var ny = cx * hw;
            // The next segment and the joint with it.
            var em = false;
            var ex = nx;
            var ey = ny;
            double tx = 0, ty = 0, tl = 0;
            if (i + 1 < segs || loop)
            {
                if (i + 1 < segs)
                {
                    var m = (j + 1) % n * 2;
                    dx = p[m] - bx;
                    dy = p[m + 1] - by;
                    tl = Math.Sqrt(dx * dx + dy * dy);
                    tx = dx / tl;
                    ty = dy / tl;
                }
                else
                {
                    tx = fx;
                    ty = fy;
                }
                var k = 1 + cx * tx + cy * ty;
                if (k > MiterMin)
                {
                    em = true;
                    ex = -(cy + ty) / k * hw;
                    ey = (cx + tx) / k * hw;
                }
                else
                {
                    // Too sharp: cut the corner off with a triangle on its outer side.
                    var turn = cx * ty - cy * tx;
                    if (turn != 0)
                    {
                        var sg = turn > 0 ? -hw : hw;
                        sink.Fill([[bx, by, bx - cy * sg, by + cx * sg, bx - ty * sg, by + tx * sg]], style);
                    }
                }
            }
            if (!sm)
            {
                sx = nx;
                sy = ny;
            }
            // Corners: left of the start and end, then right of the end and start.
            var q = new double[] { ax + sx, ay + sy, bx + ex, by + ey, bx - ex, by - ey, ax - sx, ay - sy };
            // shrink: how far the mitres move the left ends together (the right ends apart).
            var shrink = (sx - ex) * cx + (sy - ey) * cy;
            if (shrink >= cl || -shrink >= cl)
            {
                var den = sx * ey - sy * ex;
                var t = den != 0 ? cl * (cx * ey - cy * ex) / den : 0;
                var side = shrink >= cl ? 0 : 4;
                if (side != 0 ? t < 0 && t >= -1 : t > 0 && t <= 1)
                {
                    q[side] = q[side + 2] = ax + sx * t;
                    q[side + 1] = q[side + 3] = ay + sy * t;
                }
                else
                {
                    // No crossing to use: square ends on that side.
                    if (side != 0)
                    {
                        q[4] = bx - nx; q[5] = by - ny; q[6] = ax - nx; q[7] = ay - ny;
                    }
                    else
                    {
                        q[0] = ax + nx; q[1] = ay + ny; q[2] = bx + nx; q[3] = by + ny;
                    }
                }
            }
            sink.Fill([q], style);
            sm = em;
            sx = ex;
            sy = ey;
            cx = tx;
            cy = ty;
            cl = tl;
        }
    }

    private static void EmitPoint(PointEntity ent, IDisplaySink sink, EmitContext ctx, DisplayStyle style)
    {
        var mode = ctx.Drawing.Header.Pdmode;
        var size = ctx.Drawing.Header.Pdsize;
        if (size <= 0) size = ctx.PointSize;
        var h = size / 2;
        var x = ent.X;
        var y = ent.Y;
        var s = style with { BasePattern = Empty, Pattern = Empty };
        var pb = mode & 31;
        if (pb == 0) sink.Line([x, y, x, y], false, s);
        else if (pb == 2)
        {
            sink.Line([x - h, y, x + h, y], false, s);
            sink.Line([x, y - h, x, y + h], false, s);
        }
        else if (pb == 3)
        {
            sink.Line([x - h, y - h, x + h, y + h], false, s);
            sink.Line([x - h, y + h, x + h, y - h], false, s);
        }
        else if (pb == 4) sink.Line([x, y, x, y + h], false, s);
        if ((mode & 32) != 0)
        {
            var pts = new List<double>();
            for (var i = 0; i < 32; i++) pts.AddRange([x + Math.Cos(i / 32.0 * Math.PI * 2) * h, y + Math.Sin(i / 32.0 * Math.PI * 2) * h]);
            sink.Line(pts.ToArray(), true, s);
        }
        if ((mode & 64) != 0) sink.Line([x - h, y - h, x + h, y - h, x + h, y + h, x - h, y + h], true, s);
    }

    private static void EmitDimension(Entity ent, IDisplaySink sink, EmitContext ctx, DisplayStyle style, EffStyle eff)
    {
        var d = ctx.Drawing;
        var ds = Dims.DimStyleOf(d, ent is DimensionEntity de ? de.Style : ((LeaderEntity)ent).Style);
        var g = ent is LeaderEntity ld ? Dims.BuildLeader(ld, ds) : Dims.BuildDimension((DimensionEntity)ent, ds, d.Header);
        var lineStyle = WithColor(style with { BasePattern = Empty, Pattern = Empty }, ds.LineColor, ctx, eff);
        var textStyle = WithColor(style with { BasePattern = Empty, Pattern = Empty }, ds.TextColor, ctx, eff);
        foreach (var l in g.Lines) sink.Line(l.Pts, l.Closed, lineStyle);
        foreach (var f in g.Fills) sink.Fill(f, lineStyle);
        if (g.Text is { Value.Length: > 0 } text)
        {
            var t = TextLayout.LayoutText(text, d.TextStyles.GetValueOrDefault(ds.TextStyle));
            EmitStrokes(t.Strokes, sink, textStyle);
        }
    }

    private static void EmitHatch(HatchEntity ent, IDisplaySink sink, EmitContext ctx, DisplayStyle style)
    {
        var rings = HatchFill.LoopsToRings(ent.Loops, ctx.Tol);
        if (rings.Count == 0) return;
        var solid = style with { BasePattern = Empty, Pattern = Empty };
        if (string.IsNullOrEmpty(ent.Pattern) || ent.Pattern == "SOLID")
        {
            foreach (var poly in HatchFill.SolidPolygons(rings)) sink.Fill(poly, solid);
            return;
        }
        var pat = HatchPattern.HatchPatternOf(ent);
        if (pat == null)
        {
            foreach (var poly in HatchFill.SolidPolygons(rings)) sink.Fill(poly, solid);
            return;
        }
        void Tint()
        {
            foreach (var poly in HatchFill.SolidPolygons(rings))
                sink.Fill(poly, solid with { Alpha = solid.Alpha * 0.35 });
        }
        // On screen, a pattern finer than about a pixel reads as a tint: draw it as one.
        if (!ctx.Plot)
        {
            double spacing = double.PositiveInfinity;
            foreach (var f in pat.Families) spacing = Math.Min(spacing, Math.Abs(f.Dy) * (ent.Scale > 0 ? ent.Scale : 1));
            if (spacing < ctx.Tol * 6)
            {
                Tint();
                return;
            }
        }
        var res = HatchFill.PatternSegments(rings, pat.Families, ent.Scale > 0 ? ent.Scale : 1, ent.Angle, ctx.HatchLimit);
        // Too many lines to generate: a partial pattern would leave part of the area
        // (or all of it) empty, so cover the whole area with the tint instead.
        if (res.Truncated)
        {
            ctx.Warnings?.Add("hatch-dense");
            Tint();
            return;
        }
        sink.Segs(res.Segs, solid);
        var dots = res.Dots;
        for (var i = 0; i + 1 < dots.Length; i += 2)
            sink.Line([dots[i], dots[i + 1], dots[i], dots[i + 1]], false, solid);
    }

    /// <summary>
    /// True when a block reference carries a color of its own (an index other than
    /// ByLayer/ByBlock, or a true color) instead of inheriting one. That color is
    /// painted on the block content whose own color is not ByLayer.
    /// </summary>
    public static bool OverridesContentColor(InsertEntity ins) =>
        ins.TrueColor != null || (ins.Color != Schema.ColorByLayer && ins.Color != Schema.ColorByBlock);

    private static void EmitInsert(InsertEntity ent, IDisplaySink sink, EmitContext ctx, EffStyle eff, int topId, int depth)
    {
        if (depth >= MaxDepth) return;
        // A block that (directly or not) contains itself is drawn once, not forever.
        if (ctx.BlockStack != null && ctx.BlockStack.Contains(ent.Name)) return;
        if (!ctx.Drawing.Blocks.TryGetValue(ent.Name, out var block)) return;
        var m = InsertMatrix(ent, block);
        // The largest stretch decides how finely curves must be split.
        var scale = Math.Max(Math.Sqrt(m.A * m.A + m.B * m.B), Math.Sqrt(m.C * m.C + m.D * m.D));
        if (scale == 0) scale = 1;
        var blockStack = new HashSet<string>(ctx.BlockStack ?? []);
        blockStack.Add(ent.Name);
        var child = ctx.Clone();
        child.Tol = ctx.Tol / scale;
        child.PointSize = ctx.PointSize / scale;
        child.View = InvView(ctx.View, m);
        if (ctx.Clip != null) child.Clip = ClipInBlock(ctx.Clip, m);
        child.BlockStack = blockStack;
        var tsink = new TransformSink(sink, m);
        var parent = new ParentStyle
        {
            Layer = eff.LayerName,
            Color = eff.Color,
            Linetype = eff.Linetype,
            Lineweight = eff.Lineweight,
            Ltscale = eff.Ltscale,
            OverrideColor = eff.ColorOverridden || OverridesContentColor(ent) ? eff.Color : null,
        };
        foreach (var e in block.Entities) EmitEntity(e, tsink, child, parent, topId, depth + 1);
    }

    /// <summary>The clip box of view-dependent tessellation in block coordinates, worked out only if a curve asks.</summary>
    private static Tessellate.FineClip ClipInBlock(Tessellate.FineClip clip, Matrix2D m)
    {
        double[]? box = null;
        return new Tessellate.FineClip { State = clip.State, Box = () => box ??= InvView(clip.Box(), m) };
    }

    /// <summary>Approximate the view rectangle in block coordinates (for construction lines).</summary>
    private static double[] InvView(double[] view, Matrix2D m)
    {
        var det = m.A * m.D - m.B * m.C;
        if (det == 0) return (double[])view.Clone();
        var ia = m.D / det;
        var ib = -m.B / det;
        var ic = -m.C / det;
        var id = m.A / det;
        Span<double> xs = stackalloc double[4];
        Span<double> ys = stackalloc double[4];
        (double X, double Y)[] corners = [(view[0], view[1]), (view[2], view[1]), (view[2], view[3]), (view[0], view[3])];
        for (var i = 0; i < 4; i++)
        {
            var px = corners[i].X - m.E;
            var py = corners[i].Y - m.F;
            xs[i] = ia * px + ic * py;
            ys[i] = ib * px + id * py;
        }
        return [Math.Min(Math.Min(xs[0], xs[1]), Math.Min(xs[2], xs[3])),
                Math.Min(Math.Min(ys[0], ys[1]), Math.Min(ys[2], ys[3])),
                Math.Max(Math.Max(xs[0], xs[1]), Math.Max(xs[2], xs[3])),
                Math.Max(Math.Max(ys[0], ys[1]), Math.Max(ys[2], ys[3]))];
    }
}

/// <summary>A sink that only accumulates bounds.</summary>
public sealed class BoundsSink : IDisplaySink
{
    public double MinX = double.PositiveInfinity;
    public double MinY = double.PositiveInfinity;
    public double MaxX = double.NegativeInfinity;
    public double MaxY = double.NegativeInfinity;

    private void Add(double[] p)
    {
        for (var i = 0; i + 1 < p.Length; i += 2)
        {
            var x = p[i];
            var y = p[i + 1];
            if (x < MinX) MinX = x;
            if (x > MaxX) MaxX = x;
            if (y < MinY) MinY = y;
            if (y > MaxY) MaxY = y;
        }
    }

    public void Line(double[] pts, bool closed, DisplayStyle style) => Add(pts);

    public void Fill(double[][] rings, DisplayStyle style)
    {
        foreach (var r in rings) Add(r);
    }

    public void Segs(double[] segs, DisplayStyle style) => Add(segs);

    public double[]? Bounds => MinX == double.PositiveInfinity ? null : [MinX, MinY, MaxX, MaxY];
}
