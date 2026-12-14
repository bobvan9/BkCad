// Ported from reference/everything/src/cad/src/core/schema.js, drawing.js and
// styles.js (AGPL-3.0-only), specifically Drawing.toJSON()/load().
//
// The reference entities are plain JSON objects; here they are classes, so
// this file is the bridge: Drawing <-> JSON with the reference's lowercase
// field names. Reading is lenient (missing fields take their defaults,
// malformed records are dropped), like the reference loader.

using System.Globalization;
using System.Text.Json.Nodes;
using BkCad.Core;

namespace BkCad.Io;

public static class DrawingJson
{
    public const int Version = 1;

    // Writing ------------------------------------------------------------

    public static JsonObject ToJson(Drawing d)
    {
        var obj = new JsonObject
        {
            ["version"] = Version,
            ["header"] = HeaderToJson(d.Header),
        };
        var layers = new JsonArray();
        foreach (var l in d.Layers.Values) layers.Add(LayerToJson(l));
        obj["layers"] = layers;
        var linetypes = new JsonArray();
        foreach (var l in d.Linetypes.Values) linetypes.Add(LinetypeToJson(l));
        obj["linetypes"] = linetypes;
        var textStyles = new JsonArray();
        foreach (var s in d.TextStyles.Values) textStyles.Add(TextStyleToJson(s));
        obj["textStyles"] = textStyles;
        var dimStyles = new JsonArray();
        foreach (var s in d.DimStyles.Values) dimStyles.Add(DimStyleToJson(s));
        obj["dimStyles"] = dimStyles;
        var blocks = new JsonArray();
        foreach (var b in d.Blocks.Values) blocks.Add(BlockToJson(b));
        obj["blocks"] = blocks;
        var entities = new JsonArray();
        foreach (var e in d.Entities) entities.Add(EntityToJson(e));
        obj["entities"] = entities;
        return obj;
    }

    private static JsonObject HeaderToJson(Header h)
    {
        var o = new JsonObject
        {
            ["units"] = h.Units,
            ["linearFormat"] = h.LinearFormat,
            ["linearPrecision"] = h.LinearPrecision,
            ["angularFormat"] = h.AngularFormat,
            ["angularPrecision"] = h.AngularPrecision,
            ["ltscale"] = h.Ltscale,
            ["clayer"] = h.Clayer,
            ["ccolor"] = ColorToJson(h.Ccolor, null),
            ["cltype"] = h.Cltype,
            ["clweight"] = h.Clweight,
            ["textStyle"] = h.TextStyle,
            ["dimStyle"] = h.DimStyle,
            ["textHeight"] = h.TextHeight,
            ["pdmode"] = h.Pdmode,
            ["pdsize"] = h.Pdsize,
            ["nextId"] = h.NextId,
        };
        if (h.Layiso is { } layiso)
        {
            var arr = new JsonArray();
            foreach (var n in layiso) arr.Add(n);
            o["layiso"] = arr;
        }
        return o;
    }

    private static JsonObject LayerToJson(Layer l)
    {
        var o = new JsonObject
        {
            ["name"] = l.Name,
            ["color"] = ColorToJson(l.Color, l.TrueColor),
            ["linetype"] = l.Linetype,
            ["lineweight"] = l.Lineweight,
            ["on"] = l.On,
            ["frozen"] = l.Frozen,
            ["locked"] = l.Locked,
            ["plot"] = l.Plot,
            ["transparency"] = l.Transparency,
            ["description"] = l.Description,
        };
        return o;
    }

    private static JsonObject LinetypeToJson(Linetype l)
    {
        var o = new JsonObject { ["name"] = l.Name, ["description"] = l.Description };
        var p = new JsonArray();
        foreach (var v in l.Pattern) p.Add(v);
        o["pattern"] = p;
        return o;
    }

    private static JsonObject TextStyleToJson(TextStyle s) => new()
    {
        ["name"] = s.Name,
        ["font"] = s.Font,
        ["height"] = s.Height,
        ["widthFactor"] = s.WidthFactor,
        ["oblique"] = s.Oblique,
    };

    private static JsonObject DimStyleToJson(DimStyle s)
    {
        var o = new JsonObject
        {
            ["name"] = s.Name,
            ["textHeight"] = s.TextHeight,
            ["textStyle"] = s.TextStyle,
            ["textGap"] = s.TextGap,
            ["textPlacement"] = s.TextPlacement,
            ["textAlign"] = s.TextAlign,
            ["arrowType"] = s.ArrowType,
            ["arrowSize"] = s.ArrowSize,
            ["extOffset"] = s.ExtOffset,
            ["extExtend"] = s.ExtExtend,
            ["centerMark"] = s.CenterMark,
            ["precision"] = s.Precision,
            ["trailingZeros"] = s.TrailingZeros,
            ["prefix"] = s.Prefix,
            ["suffix"] = s.Suffix,
            ["scale"] = s.Scale,
            ["lineColor"] = s.LineColor,
            ["textColor"] = s.TextColor,
        };
        if (s.Font != null) o["font"] = s.Font;
        return o;
    }

    private static JsonObject BlockToJson(Block b)
    {
        var o = new JsonObject
        {
            ["name"] = b.Name,
            ["bx"] = b.Bx,
            ["by"] = b.By,
            ["description"] = b.Description,
        };
        var arr = new JsonArray();
        foreach (var e in b.Entities) arr.Add(EntityToJson(e));
        o["entities"] = arr;
        return o;
    }

    /// <summary>A color as the reference stores it: an index 1..256 or a '#rrggbb' string.</summary>
    private static JsonNode ColorToJson(int color, uint? trueColor) =>
        trueColor is { } rgb ? $"#{rgb & 0xFFFFFF:x6}" : JsonValue.Create(color);

    public static JsonObject EntityToJson(Entity e)
    {
        var o = new JsonObject
        {
            ["id"] = e.Id,
            ["type"] = TypeName(e.Type),
            ["layer"] = e.Layer,
            ["color"] = ColorToJson(e.Color, e.TrueColor),
            ["linetype"] = e.Linetype,
            ["lineweight"] = e.Lineweight,
            ["ltscale"] = e.Ltscale,
        };
        if (e.OrderGroup is { } og) o["orderGroup"] = og;
        switch (e)
        {
            case LineEntity l:
                o["x1"] = l.X1; o["y1"] = l.Y1; o["x2"] = l.X2; o["y2"] = l.Y2;
                break;
            case XLineEntity x:
                o["x"] = x.X; o["y"] = x.Y; o["dx"] = x.Dx; o["dy"] = x.Dy;
                break;
            case RayEntity r:
                o["x"] = r.X; o["y"] = r.Y; o["dx"] = r.Dx; o["dy"] = r.Dy;
                break;
            case CircleEntity c:
                o["cx"] = c.Cx; o["cy"] = c.Cy; o["r"] = c.R;
                break;
            case ArcEntity a:
                o["cx"] = a.Cx; o["cy"] = a.Cy; o["r"] = a.R; o["start"] = a.Start; o["end"] = a.End;
                break;
            case EllipseEntity el:
                o["cx"] = el.Cx; o["cy"] = el.Cy; o["mx"] = el.Mx; o["my"] = el.My;
                o["ratio"] = el.Ratio; o["start"] = el.Start; o["end"] = el.End;
                break;
            case PolylineEntity p:
                o["pts"] = NumArray(p.Pts);
                o["closed"] = p.Closed;
                o["width"] = p.Width;
                break;
            case SplineEntity s:
                o["degree"] = s.Degree;
                o["ctrl"] = NumArray(s.Ctrl);
                o["knots"] = NumArray(s.Knots);
                o["fit"] = NumArray(s.Fit);
                o["closed"] = s.Closed;
                break;
            case PointEntity pt:
                o["x"] = pt.X; o["y"] = pt.Y;
                break;
            case TextEntity t:
                o["x"] = t.X; o["y"] = t.Y; o["h"] = t.H; o["rot"] = t.Rot;
                o["value"] = t.Value; o["style"] = t.Style;
                o["halign"] = t.Halign; o["valign"] = t.Valign;
                o["widthFactor"] = t.WidthFactor; o["oblique"] = t.Oblique;
                break;
            case MTextEntity mt:
                o["x"] = mt.X; o["y"] = mt.Y; o["h"] = mt.H; o["rot"] = mt.Rot;
                o["value"] = mt.Value; o["style"] = mt.Style;
                o["width"] = mt.Width; o["attach"] = mt.Attach; o["lineSpacing"] = mt.LineSpacing;
                break;
            case DimensionEntity dm:
                o["dimType"] = dm.DimType;
                o["x1"] = dm.X1; o["y1"] = dm.Y1; o["x2"] = dm.X2; o["y2"] = dm.Y2;
                o["x3"] = dm.X3; o["y3"] = dm.Y3; o["x4"] = dm.X4; o["y4"] = dm.Y4;
                o["lx"] = dm.Lx; o["ly"] = dm.Ly; o["rot"] = dm.Rot;
                o["text"] = dm.Text; o["style"] = dm.Style; o["ordAxis"] = dm.OrdAxis;
                break;
            case LeaderEntity ld:
                o["pts"] = NumArray(ld.Pts);
                o["text"] = ld.Text; o["h"] = ld.H; o["style"] = ld.Style;
                break;
            case HatchEntity h:
                var loops = new JsonArray();
                foreach (var loop in h.Loops) loops.Add(NumArray(loop));
                o["loops"] = loops;
                o["pattern"] = h.Pattern; o["scale"] = h.Scale; o["angle"] = h.Angle;
                if (h.Mirror) o["mirror"] = true;
                if (h.Families is { } fams)
                {
                    var arr = new JsonArray();
                    foreach (var f in fams)
                    {
                        var fo = new JsonObject
                        {
                            ["angle"] = f.Angle, ["x0"] = f.X0, ["y0"] = f.Y0,
                            ["dx"] = f.Dx, ["dy"] = f.Dy,
                        };
                        if (f.Dashes is { } dash) fo["dashes"] = NumArray(dash);
                        arr.Add(fo);
                    }
                    o["families"] = arr;
                }
                break;
            case InsertEntity ins:
                o["name"] = ins.Name; o["x"] = ins.X; o["y"] = ins.Y;
                o["sx"] = ins.Sx; o["sy"] = ins.Sy; o["rot"] = ins.Rot;
                break;
        }
        return o;
    }

    private static JsonArray NumArray(IEnumerable<double> values)
    {
        var arr = new JsonArray();
        foreach (var v in values) arr.Add(v);
        return arr;
    }

    private static string TypeName(EntityType t) => t switch
    {
        EntityType.XLine => "xline",
        EntityType.MText => "mtext",
        _ => t.ToString().ToLowerInvariant(),
    };

    // Reading ------------------------------------------------------------

    /// <summary>Build a drawing from plain data (the reference Drawing.load).</summary>
    public static Drawing FromJson(JsonObject data)
    {
        var d = new Drawing();
        var header = HeaderFromJson(data["header"] as JsonObject);
        var entities = new List<Entity>();
        if (data["entities"] is JsonArray list)
        {
            foreach (var node in list)
            {
                // Model-space entities need a numeric id; blocks only need a type.
                if (node is not JsonObject eo) continue;
                if (eo["id"] is not JsonValue idv || !idv.TryGetValue<int>(out _)) continue;
                if (EntityFromJson(eo) is { } e) entities.Add(e);
            }
        }
        var maxId = 0;
        foreach (var e in entities) maxId = Math.Max(maxId, e.Id);
        if (header.NextId <= maxId) header.NextId = maxId + 1;

        d.Transaction("Load", () =>
        {
            CopyHeader(d, header);
            foreach (var l in Records(data, "layers"))
            {
                var layer = LayerFromJson(l);
                if (layer != null) d.SetTable(TableKind.Layers, layer.Name, layer);
            }
            foreach (var l in Records(data, "linetypes"))
            {
                var lt = LinetypeFromJson(l);
                if (lt != null) d.SetTable(TableKind.Linetypes, lt.Name, lt);
            }
            foreach (var s in Records(data, "textStyles"))
            {
                var ts = TextStyleFromJson(s);
                if (ts != null) d.SetTable(TableKind.TextStyles, ts.Name, ts);
            }
            foreach (var s in Records(data, "dimStyles"))
            {
                var ds = DimStyleFromJson(s);
                if (ds != null) d.SetTable(TableKind.DimStyles, ds.Name, ds);
            }
            foreach (var b in Records(data, "blocks"))
            {
                var block = BlockFromJson(b);
                if (block != null) d.SetBlock(block.Name, block);
            }
            foreach (var e in entities) d.Add(e);
        });
        d.ClearHistory();
        d.MarkSaved();
        return d;
    }

    private static Header HeaderFromJson(JsonObject? o)
    {
        var h = new Header();
        if (o == null) return h;
        h.Units = Str(o, "units", h.Units);
        h.LinearFormat = Str(o, "linearFormat", h.LinearFormat);
        h.LinearPrecision = Int(o, "linearPrecision", h.LinearPrecision);
        h.AngularFormat = Str(o, "angularFormat", h.AngularFormat);
        h.AngularPrecision = Int(o, "angularPrecision", h.AngularPrecision);
        h.Ltscale = Num(o, "ltscale", h.Ltscale);
        h.Clayer = Str(o, "clayer", h.Clayer);
        ReadColor(o["ccolor"], out var ccolor, out var ccolorTrue);
        h.Ccolor = ccolorTrue is { } ct ? Schema.ColorByLayer : ccolor;
        h.Cltype = Str(o, "cltype", h.Cltype);
        h.Clweight = Int(o, "clweight", h.Clweight);
        h.TextStyle = Str(o, "textStyle", h.TextStyle);
        h.DimStyle = Str(o, "dimStyle", h.DimStyle);
        h.TextHeight = Num(o, "textHeight", h.TextHeight);
        h.Pdmode = Int(o, "pdmode", h.Pdmode);
        h.Pdsize = Num(o, "pdsize", h.Pdsize);
        h.NextId = Int(o, "nextId", h.NextId);
        if (o["layiso"] is JsonArray iso)
        {
            h.Layiso = new List<string>();
            foreach (var n in iso)
                if (n is JsonValue v && v.TryGetValue<string>(out var s)) h.Layiso.Add(s);
        }
        return h;
    }

    private static void CopyHeader(Drawing d, Header h)
    {
        d.UpdateHeader(x =>
        {
            x.Units = h.Units;
            x.LinearFormat = h.LinearFormat;
            x.LinearPrecision = h.LinearPrecision;
            x.AngularFormat = h.AngularFormat;
            x.AngularPrecision = h.AngularPrecision;
            x.Ltscale = h.Ltscale;
            x.Clayer = h.Clayer;
            x.Ccolor = h.Ccolor;
            x.Cltype = h.Cltype;
            x.Clweight = h.Clweight;
            x.TextStyle = h.TextStyle;
            x.DimStyle = h.DimStyle;
            x.TextHeight = h.TextHeight;
            x.Pdmode = h.Pdmode;
            x.Pdsize = h.Pdsize;
            x.NextId = h.NextId;
            x.Layiso = h.Layiso;
        });
    }

    /// <summary>Named records: objects with a string name; other shapes are dropped.</summary>
    private static IEnumerable<JsonObject> Records(JsonObject data, string key)
    {
        if (data[key] is not JsonArray list) yield break;
        foreach (var node in list)
        {
            if (node is JsonObject o && o["name"] is JsonValue v && v.TryGetValue<string>(out _))
                yield return o;
        }
    }

    private static Layer? LayerFromJson(JsonObject o)
    {
        var l = Layer.Default(Str(o, "name", "0"));
        ReadColor(o["color"], out var color, out var trueColor);
        l.Color = trueColor is null ? color : Schema.ColorByLayer;
        l.TrueColor = trueColor;
        l.Linetype = Str(o, "linetype", l.Linetype);
        l.Lineweight = Int(o, "lineweight", l.Lineweight);
        l.On = Bool(o, "on", l.On);
        l.Frozen = Bool(o, "frozen", l.Frozen);
        l.Locked = Bool(o, "locked", l.Locked);
        l.Plot = Bool(o, "plot", l.Plot);
        l.Transparency = Int(o, "transparency", l.Transparency);
        l.Description = Str(o, "description", l.Description);
        return l;
    }

    private static Linetype? LinetypeFromJson(JsonObject o)
    {
        var name = Str(o, "name", "");
        if (name.Length == 0) return null;
        return new Linetype
        {
            Name = name,
            Description = Str(o, "description", ""),
            Pattern = Nums(o["pattern"]).ToArray(),
        };
    }

    private static TextStyle? TextStyleFromJson(JsonObject o)
    {
        var name = Str(o, "name", "");
        if (name.Length == 0) return null;
        var s = TextStyle.Default(name);
        s.Font = Str(o, "font", s.Font);
        s.Height = Num(o, "height", s.Height);
        s.WidthFactor = Num(o, "widthFactor", s.WidthFactor);
        s.Oblique = Num(o, "oblique", s.Oblique);
        return s;
    }

    private static DimStyle? DimStyleFromJson(JsonObject o)
    {
        var name = Str(o, "name", "");
        if (name.Length == 0) return null;
        var s = DimStyle.Default(name);
        s.TextHeight = Num(o, "textHeight", s.TextHeight);
        s.TextStyle = Str(o, "textStyle", s.TextStyle);
        s.TextGap = Num(o, "textGap", s.TextGap);
        s.TextPlacement = Str(o, "textPlacement", s.TextPlacement);
        s.TextAlign = Str(o, "textAlign", s.TextAlign);
        s.ArrowType = Str(o, "arrowType", s.ArrowType);
        s.ArrowSize = Num(o, "arrowSize", s.ArrowSize);
        s.ExtOffset = Num(o, "extOffset", s.ExtOffset);
        s.ExtExtend = Num(o, "extExtend", s.ExtExtend);
        s.CenterMark = Num(o, "centerMark", s.CenterMark);
        s.Precision = Int(o, "precision", s.Precision);
        s.TrailingZeros = Bool(o, "trailingZeros", s.TrailingZeros);
        s.Prefix = Str(o, "prefix", s.Prefix);
        s.Suffix = Str(o, "suffix", s.Suffix);
        s.Scale = Num(o, "scale", s.Scale);
        s.LineColor = Int(o, "lineColor", s.LineColor);
        s.TextColor = Int(o, "textColor", s.TextColor);
        if (o["font"] is JsonValue fv && fv.TryGetValue<string>(out var font)) s.Font = font;
        return s;
    }

    private static Block? BlockFromJson(JsonObject o)
    {
        var name = Str(o, "name", "");
        if (name.Length == 0) return null;
        var b = new Block
        {
            Name = name,
            Bx = Num(o, "bx", 0),
            By = Num(o, "by", 0),
            Description = Str(o, "description", ""),
        };
        if (o["entities"] is JsonArray list)
        {
            foreach (var node in list)
            {
                // Block entities only need a type (the reference validate() shape rule).
                if (node is JsonObject eo && EntityFromJson(eo) is { } e) b.Entities.Add(e);
            }
        }
        return b;
    }

    public static Entity? EntityFromJson(JsonObject o)
    {
        Entity e;
        switch (Str(o, "type", ""))
        {
            case "line":
                e = new LineEntity { X1 = Num(o, "x1", 0), Y1 = Num(o, "y1", 0), X2 = Num(o, "x2", 0), Y2 = Num(o, "y2", 0) };
                break;
            case "xline":
                e = new XLineEntity { X = Num(o, "x", 0), Y = Num(o, "y", 0), Dx = Num(o, "dx", 1), Dy = Num(o, "dy", 0) };
                break;
            case "ray":
                e = new RayEntity { X = Num(o, "x", 0), Y = Num(o, "y", 0), Dx = Num(o, "dx", 1), Dy = Num(o, "dy", 0) };
                break;
            case "circle":
                e = new CircleEntity { Cx = Num(o, "cx", 0), Cy = Num(o, "cy", 0), R = Num(o, "r", 0) };
                break;
            case "arc":
                e = new ArcEntity
                {
                    Cx = Num(o, "cx", 0), Cy = Num(o, "cy", 0), R = Num(o, "r", 0),
                    Start = Num(o, "start", 0), End = Num(o, "end", 0),
                };
                break;
            case "ellipse":
                e = new EllipseEntity
                {
                    Cx = Num(o, "cx", 0), Cy = Num(o, "cy", 0),
                    Mx = Num(o, "mx", 1), My = Num(o, "my", 0),
                    Ratio = Num(o, "ratio", 1),
                    Start = Num(o, "start", 0), End = Num(o, "end", Schema.TwoPi),
                };
                break;
            case "polyline":
                e = new PolylineEntity
                {
                    Pts = Nums(o["pts"]),
                    Closed = Bool(o, "closed", false),
                    Width = Num(o, "width", 0),
                };
                break;
            case "spline":
                e = new SplineEntity
                {
                    Degree = Int(o, "degree", 3),
                    Ctrl = Nums(o["ctrl"]),
                    Knots = Nums(o["knots"]),
                    Fit = Nums(o["fit"]),
                    Closed = Bool(o, "closed", false),
                };
                break;
            case "point":
                e = new PointEntity { X = Num(o, "x", 0), Y = Num(o, "y", 0) };
                break;
            case "text":
                e = new TextEntity
                {
                    X = Num(o, "x", 0), Y = Num(o, "y", 0), H = Num(o, "h", 2.5), Rot = Num(o, "rot", 0),
                    Value = Str(o, "value", ""), Style = Str(o, "style", "Standard"),
                    Halign = Str(o, "halign", "left"), Valign = Str(o, "valign", "baseline"),
                    WidthFactor = Num(o, "widthFactor", 1), Oblique = Num(o, "oblique", 0),
                };
                break;
            case "mtext":
                e = new MTextEntity
                {
                    X = Num(o, "x", 0), Y = Num(o, "y", 0), H = Num(o, "h", 2.5), Rot = Num(o, "rot", 0),
                    Value = Str(o, "value", ""), Style = Str(o, "style", "Standard"),
                    Width = Num(o, "width", 0), Attach = Str(o, "attach", "tl"),
                    LineSpacing = Num(o, "lineSpacing", 1),
                };
                break;
            case "dimension":
                e = new DimensionEntity
                {
                    DimType = Str(o, "dimType", "linear"),
                    X1 = Num(o, "x1", 0), Y1 = Num(o, "y1", 0), X2 = Num(o, "x2", 0), Y2 = Num(o, "y2", 0),
                    X3 = Num(o, "x3", 0), Y3 = Num(o, "y3", 0), X4 = Num(o, "x4", 0), Y4 = Num(o, "y4", 0),
                    Lx = Num(o, "lx", 0), Ly = Num(o, "ly", 0), Rot = Num(o, "rot", 0),
                    Text = Str(o, "text", ""), Style = Str(o, "style", "Standard"),
                    OrdAxis = Str(o, "ordAxis", "x"),
                };
                break;
            case "leader":
                e = new LeaderEntity
                {
                    Pts = Nums(o["pts"]),
                    Text = Str(o, "text", ""), H = Num(o, "h", 2.5), Style = Str(o, "style", "Standard"),
                };
                break;
            case "hatch":
                e = HatchFromJson(o);
                break;
            case "insert":
                e = new InsertEntity
                {
                    Name = Str(o, "name", ""), X = Num(o, "x", 0), Y = Num(o, "y", 0),
                    Sx = Num(o, "sx", 1), Sy = Num(o, "sy", 1), Rot = Num(o, "rot", 0),
                };
                break;
            default:
                return null;
        }
        e.Id = Int(o, "id", 0);
        e.Layer = Str(o, "layer", "0");
        ReadColor(o["color"], out var color, out var trueColor);
        e.Color = trueColor is null ? color : Schema.ColorByLayer;
        e.TrueColor = trueColor;
        e.Linetype = Str(o, "linetype", "ByLayer");
        e.Lineweight = Int(o, "lineweight", Schema.LwByLayer);
        e.Ltscale = Num(o, "ltscale", 1);
        if (o["orderGroup"] is JsonValue ogv && ogv.TryGetValue<int>(out var og)) e.OrderGroup = og;
        return e;
    }

    private static HatchEntity HatchFromJson(JsonObject o)
    {
        var h = new HatchEntity
        {
            Pattern = Str(o, "pattern", "SOLID"),
            Scale = Num(o, "scale", 1),
            Angle = Num(o, "angle", 0),
            Mirror = Bool(o, "mirror", false),
        };
        if (o["loops"] is JsonArray loops)
        {
            foreach (var node in loops)
            {
                var loop = Nums(node);
                if (loop.Count >= 2) h.Loops.Add(loop);
            }
        }
        if (o["families"] is JsonArray fams)
        {
            h.Families = new List<HatchPatternLine>();
            foreach (var node in fams)
            {
                if (node is not JsonObject fo) continue;
                var dashes = fo["dashes"] is JsonArray ? Nums(fo["dashes"]) : null;
                h.Families.Add(new HatchPatternLine(
                    Num(fo, "angle", 0), Num(fo, "x0", 0), Num(fo, "y0", 0),
                    Num(fo, "dx", 0), Num(fo, "dy", 0), dashes));
            }
        }
        return h;
    }

    // JSON helpers -------------------------------------------------------

    /// <summary>A color value: a number (index) or a '#rrggbb' string (true color).</summary>
    private static void ReadColor(JsonNode? node, out int color, out uint? trueColor)
    {
        color = Schema.ColorByLayer;
        trueColor = null;
        switch (node)
        {
            case JsonValue v when v.TryGetValue<int>(out var n):
                color = n;
                break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                if (TryParseHex(s, out var rgb)) trueColor = rgb;
                break;
        }
    }

    private static bool TryParseHex(string s, out uint rgb)
    {
        rgb = 0;
        if (s.Length != 7 || s[0] != '#') return false;
        return uint.TryParse(s.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb);
    }

    private static string Str(JsonObject o, string key, string def) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : def;

    private static double Num(JsonObject o, string key, double def) =>
        o[key] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : def;

    private static int Int(JsonObject o, string key, int def) =>
        o[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : def;

    private static bool Bool(JsonObject o, string key, bool def) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;

    private static List<double> Nums(JsonNode? node)
    {
        var list = new List<double>();
        if (node is not JsonArray arr) return list;
        foreach (var item in arr)
            if (item is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d)) list.Add(d);
        return list;
    }
}
