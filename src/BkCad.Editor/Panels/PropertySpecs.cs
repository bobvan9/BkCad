// Ported from reference/everything/src/cad/src/ui/properties.js (AGPL-3.0-only).
//
// Field definitions behind the properties palette: which properties each
// entity type shows, how values are read, and which edits are valid.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor.Panels;

public enum PropKind { Length, Angle, Number, Area, Text, TextArea, Select, Bool, Ro }

public enum RoFormat { Length, Angle, Int, Bool, Text, Area, Dim }

public sealed class FieldSpec
{
    public required string Label { get; init; }
    public PropKind Kind { get; init; } = PropKind.Length;
    public RoFormat Fmt { get; init; } = RoFormat.Length;
    public required Func<Entity, object?> Get { get; init; }
    /// <summary>Applies the value to the entity being edited; false = nothing to change.</summary>
    public Func<Entity, object?, bool>? Set { get; init; }
    public double? Min { get; init; }
    public Func<double, bool>? Valid { get; init; }
    /// <summary>Fixed choices; the entity value is one of them.</summary>
    public object[]? Options { get; init; }
    /// <summary>Choices from a drawing table (text styles, dim styles, blocks).</summary>
    public Func<Drawing, IEnumerable<object>>? TableOptions { get; init; }
    public Func<object, string>? LabelFn { get; init; }
    public string? Placeholder { get; init; }
}

public static class PropertySpecs
{
    public const double MaxOblique = 85 * Math.PI / 180;

    /// <summary>Obliquing angles are limited to ±85 degrees: the slant grows as tan(angle).</summary>
    public static bool ObliqueOk(double a) =>
        Math.Abs(Math.Atan2(Math.Sin(a), Math.Cos(a))) <= MaxOblique + 1e-9;

    public static double Norm(double a)
    {
        const double tau = Math.PI * 2;
        return ((a % tau) + tau) % tau;
    }

    public static string TypeLabel(EntityType t) => t switch
    {
        EntityType.Line => "Line",
        EntityType.XLine => "Construction line",
        EntityType.Ray => "Ray",
        EntityType.Circle => "Circle",
        EntityType.Arc => "Arc",
        EntityType.Ellipse => "Ellipse",
        EntityType.Polyline => "Polyline",
        EntityType.Spline => "Spline",
        EntityType.Point => "Point",
        EntityType.Text => "Text",
        EntityType.MText => "Multiline text",
        EntityType.Dimension => "Dimension",
        EntityType.Leader => "Leader",
        EntityType.Hatch => "Hatch",
        EntityType.Insert => "Block reference",
        _ => t.ToString(),
    };

    /// <summary>The reference types' names (the palette filter keys).</summary>
    public static string TypeKey(EntityType t) => t switch
    {
        EntityType.XLine => "xline",
        EntityType.MText => "mtext",
        _ => t.ToString().ToLowerInvariant(),
    };

    public static string LwLabel(object lwObj)
    {
        var lw = Convert.ToInt32(lwObj);
        return lw switch
        {
            Schema.LwByLayer => "ByLayer",
            Schema.LwByBlock => "ByBlock",
            Schema.LwDefault => "Default",
            _ => (lw / 100.0).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " mm",
        };
    }

    public static object[] LineweightOptions() =>
        [Schema.LwByLayer, Schema.LwByBlock, Schema.LwDefault, .. Schema.Lineweights.Cast<object>()];

    private static FieldSpec L(string label, Func<Entity, double> get, Action<Entity, double> set, double? min = null) => new()
    {
        Label = label,
        Kind = PropKind.Length,
        Get = e => get(e),
        Set = (e, v) => { set(e, (double)v!); return true; },
        Min = min,
    };

    private static FieldSpec A(string label, Func<Entity, double> get, Action<Entity, double> set, Func<double, bool>? valid = null) => new()
    {
        Label = label,
        Kind = PropKind.Angle,
        Get = e => get(e),
        Set = (e, v) => { set(e, (double)v!); return true; },
        Valid = valid,
    };

    private static FieldSpec N(string label, Func<Entity, double> get, Action<Entity, double> set) => new()
    {
        Label = label,
        Kind = PropKind.Number,
        Get = e => get(e),
        Set = (e, v) => { set(e, (double)v!); return true; },
    };

    private static FieldSpec Ro(string label, Func<Entity, object?> get, RoFormat fmt = RoFormat.Length) => new()
    {
        Label = label,
        Kind = PropKind.Ro,
        Fmt = fmt,
        Get = get,
    };

    private static readonly double Tau = Math.PI * 2;

    internal static double Hyp(double x, double y) => Math.Sqrt(x * x + y * y);

    private static double SafeLength(Entity e)
    {
        try { return Measure.LengthOf(e) ?? double.NaN; } catch { return double.NaN; }
    }

    private static double SafeArea(Entity e)
    {
        try { return Measure.AreaOf(e); } catch { return double.NaN; }
    }

    private static readonly Dictionary<EntityType, FieldSpec[]> Geometry = new()
    {
        [EntityType.Line] =
        [
            L("Start X", e => ((LineEntity)e).X1, (e, v) => ((LineEntity)e).X1 = v),
            L("Start Y", e => ((LineEntity)e).Y1, (e, v) => ((LineEntity)e).Y1 = v),
            L("End X", e => ((LineEntity)e).X2, (e, v) => ((LineEntity)e).X2 = v),
            L("End Y", e => ((LineEntity)e).Y2, (e, v) => ((LineEntity)e).Y2 = v),
            Ro("Delta X", e => ((LineEntity)e).X2 - ((LineEntity)e).X1),
            Ro("Delta Y", e => ((LineEntity)e).Y2 - ((LineEntity)e).Y1),
            new()
            {
                Label = "Length",
                Get = e => Hyp(((LineEntity)e).X2 - ((LineEntity)e).X1, ((LineEntity)e).Y2 - ((LineEntity)e).Y1),
                Set = (e, v) =>
                {
                    var l = e as LineEntity ?? throw new InvalidCastException();
                    var len = Hyp(l.X2 - l.X1, l.Y2 - l.Y1) is var h && h != 0 ? h : 1;
                    (l.X2, l.Y2) = (l.X1 + (l.X2 - l.X1) / len * (double)v!, l.Y1 + (l.Y2 - l.Y1) / len * (double)v!);
                    return true;
                },
                Min = 1e-12,
            },
            new()
            {
                Label = "Angle",
                Kind = PropKind.Angle,
                Get = e => Norm(Math.Atan2(((LineEntity)e).Y2 - ((LineEntity)e).Y1, ((LineEntity)e).X2 - ((LineEntity)e).X1)),
                Set = (e, v) =>
                {
                    var l = (LineEntity)e;
                    var len = Hyp(l.X2 - l.X1, l.Y2 - l.Y1);
                    (l.X2, l.Y2) = (l.X1 + Math.Cos((double)v!) * len, l.Y1 + Math.Sin((double)v!) * len);
                    return true;
                },
            },
        ],
        [EntityType.XLine] = XLineFields<XLineEntity>(e => e.X, e => e.Y, (e, v) => e.X = v, (e, v) => e.Y = v,
            e => e.Dx, e => e.Dy, (e, dx, dy) => (e.Dx, e.Dy) = (dx, dy)),
        [EntityType.Circle] =
        [
            L("Center X", e => ((CircleEntity)e).Cx, (e, v) => ((CircleEntity)e).Cx = v),
            L("Center Y", e => ((CircleEntity)e).Cy, (e, v) => ((CircleEntity)e).Cy = v),
            L("Radius", e => ((CircleEntity)e).R, (e, v) => ((CircleEntity)e).R = v, 1e-12),
            new()
            {
                Label = "Diameter",
                Get = e => ((CircleEntity)e).R * 2,
                Set = (e, v) => { ((CircleEntity)e).R = (double)v! / 2; return true; },
                Min = 1e-12,
            },
            new()
            {
                Label = "Circumference",
                Get = e => ((CircleEntity)e).R * Tau,
                Set = (e, v) => { ((CircleEntity)e).R = (double)v! / Tau; return true; },
                Min = 1e-12,
            },
            new()
            {
                Label = "Area",
                Kind = PropKind.Area,
                Get = e => Math.PI * ((CircleEntity)e).R * ((CircleEntity)e).R,
                Set = (e, v) => { ((CircleEntity)e).R = Math.Sqrt((double)v! / Math.PI); return true; },
                Min = 1e-12,
            },
        ],
        [EntityType.Arc] =
        [
            L("Center X", e => ((ArcEntity)e).Cx, (e, v) => ((ArcEntity)e).Cx = v),
            L("Center Y", e => ((ArcEntity)e).Cy, (e, v) => ((ArcEntity)e).Cy = v),
            L("Radius", e => ((ArcEntity)e).R, (e, v) => ((ArcEntity)e).R = v, 1e-12),
            A("Start angle", e => ((ArcEntity)e).Start, (e, v) => ((ArcEntity)e).Start = v),
            A("End angle", e => ((ArcEntity)e).End, (e, v) => ((ArcEntity)e).End = v),
            Ro("Total angle", e => Norm(((ArcEntity)e).End - ((ArcEntity)e).Start) is var a && a != 0 ? a : Tau, RoFormat.Angle),
            Ro("Arc length", e => ((ArcEntity)e).R * (Norm(((ArcEntity)e).End - ((ArcEntity)e).Start) is var a && a != 0 ? a : Tau)),
        ],
        [EntityType.Ellipse] =
        [
            L("Center X", e => ((EllipseEntity)e).Cx, (e, v) => ((EllipseEntity)e).Cx = v),
            L("Center Y", e => ((EllipseEntity)e).Cy, (e, v) => ((EllipseEntity)e).Cy = v),
            new()
            {
                Label = "Major radius",
                Get = e => Hyp(((EllipseEntity)e).Mx, ((EllipseEntity)e).My),
                Set = (e, v) =>
                {
                    var el = (EllipseEntity)e;
                    var m = Hyp(el.Mx, el.My) is var h && h != 0 ? h : 1;
                    (el.Mx, el.My) = (el.Mx / m * (double)v!, el.My / m * (double)v!);
                    return true;
                },
                Min = 1e-12,
            },
            new()
            {
                Label = "Minor radius",
                Get = e => Hyp(((EllipseEntity)e).Mx, ((EllipseEntity)e).My) * ((EllipseEntity)e).Ratio,
                Set = (e, v) =>
                {
                    var el = (EllipseEntity)e;
                    var m = Hyp(el.Mx, el.My) is var h && h != 0 ? h : 1;
                    el.Ratio = Math.Min(1, (double)v! / m);
                    return true;
                },
                Min = 1e-12,
            },
            new()
            {
                Label = "Radius ratio",
                Kind = PropKind.Number,
                Get = e => ((EllipseEntity)e).Ratio,
                Set = (e, v) => { ((EllipseEntity)e).Ratio = Math.Min(1, Math.Max(1e-6, (double)v!)); return true; },
            },
            A("Start parameter", e => ((EllipseEntity)e).Start, (e, v) => ((EllipseEntity)e).Start = v),
            A("End parameter", e => ((EllipseEntity)e).End, (e, v) => ((EllipseEntity)e).End = v),
        ],
        [EntityType.Polyline] =
        [
            new() { Label = "Vertices", Kind = PropKind.Ro, Fmt = RoFormat.Int, Get = e => ((PolylineEntity)e).Pts.Count / 3 },
            L("Global width", e => ((PolylineEntity)e).Width, (e, v) => ((PolylineEntity)e).Width = Math.Max(0, v)),
            new()
            {
                Label = "Closed",
                Kind = PropKind.Bool,
                Get = e => ((PolylineEntity)e).Closed,
                Set = (e, v) => { ((PolylineEntity)e).Closed = (bool)v!; return true; },
            },
            Ro("Length", e => SafeLength(e)),
            Ro("Area", e => ((PolylineEntity)e).Closed ? SafeArea(e) : double.NaN, RoFormat.Area),
        ],
        [EntityType.Spline] =
        [
            new() { Label = "Degree", Kind = PropKind.Ro, Fmt = RoFormat.Int, Get = e => ((SplineEntity)e).Degree },
            new() { Label = "Fit points", Kind = PropKind.Ro, Fmt = RoFormat.Int, Get = e => ((SplineEntity)e).Fit.Count / 2 },
            new() { Label = "Control points", Kind = PropKind.Ro, Fmt = RoFormat.Int, Get = e => ((SplineEntity)e).Ctrl.Count / 2 },
            new() { Label = "Closed", Kind = PropKind.Ro, Fmt = RoFormat.Bool, Get = e => ((SplineEntity)e).Closed },
            Ro("Length", e => SafeLength(e)),
        ],
        [EntityType.Point] =
        [
            L("Position X", e => ((PointEntity)e).X, (e, v) => ((PointEntity)e).X = v),
            L("Position Y", e => ((PointEntity)e).Y, (e, v) => ((PointEntity)e).Y = v),
        ],
        [EntityType.Text] =
        [
            new()
            {
                Label = "Contents",
                Kind = PropKind.Text,
                Get = e => ((TextEntity)e).Value,
                Set = (e, v) => { ((TextEntity)e).Value = (string)v!; return true; },
            },
            new()
            {
                Label = "Style",
                Kind = PropKind.Select,
                TableOptions = d => d.TextStyles.Keys.Cast<object>(),
                Get = e => ((TextEntity)e).Style,
                Set = (e, v) => { ((TextEntity)e).Style = (string)v!; return true; },
            },
            new()
            {
                Label = "Justify",
                Kind = PropKind.Select,
                Options =
                [
                    "left|baseline", "center|baseline", "right|baseline", "left|middle", "center|middle", "right|middle",
                    "left|top", "center|top", "right|top", "left|bottom", "center|bottom", "right|bottom",
                ],
                LabelFn = v => JustifyLabel((string)v),
                Get = e => $"{((TextEntity)e).Halign}|{((TextEntity)e).Valign}",
                Set = (e, v) =>
                {
                    var t = (TextEntity)e;
                    var parts = ((string)v!).Split('|');
                    (t.Halign, t.Valign) = (parts[0], parts[1]);
                    return true;
                },
            },
            L("Height", e => ((TextEntity)e).H, (e, v) => ((TextEntity)e).H = v, 1e-9),
            A("Rotation", e => ((TextEntity)e).Rot, (e, v) => ((TextEntity)e).Rot = v),
            N("Width factor", e => ((TextEntity)e).WidthFactor, (e, v) => ((TextEntity)e).WidthFactor = Math.Max(0.01, v)),
            A("Obliquing", e => ((TextEntity)e).Oblique, (e, v) => ((TextEntity)e).Oblique = v, ObliqueOk),
            L("Position X", e => ((TextEntity)e).X, (e, v) => ((TextEntity)e).X = v),
            L("Position Y", e => ((TextEntity)e).Y, (e, v) => ((TextEntity)e).Y = v),
        ],
        [EntityType.MText] =
        [
            new()
            {
                Label = "Contents",
                Kind = PropKind.TextArea,
                Get = e => ((MTextEntity)e).Value,
                Set = (e, v) => { ((MTextEntity)e).Value = (string)v!; return true; },
            },
            new()
            {
                Label = "Style",
                Kind = PropKind.Select,
                TableOptions = d => d.TextStyles.Keys.Cast<object>(),
                Get = e => ((MTextEntity)e).Style,
                Set = (e, v) => { ((MTextEntity)e).Style = (string)v!; return true; },
            },
            new()
            {
                Label = "Attachment",
                Kind = PropKind.Select,
                Options = ["tl", "tc", "tr", "ml", "mc", "mr", "bl", "bc", "br"],
                LabelFn = v => AttachLabel((string)v),
                Get = e => ((MTextEntity)e).Attach,
                Set = (e, v) => { ((MTextEntity)e).Attach = (string)v!; return true; },
            },
            L("Text height", e => ((MTextEntity)e).H, (e, v) => ((MTextEntity)e).H = v, 1e-9),
            A("Rotation", e => ((MTextEntity)e).Rot, (e, v) => ((MTextEntity)e).Rot = v),
            L("Defined width", e => ((MTextEntity)e).Width, (e, v) => ((MTextEntity)e).Width = v),
            N("Line spacing factor", e => ((MTextEntity)e).LineSpacing, (e, v) => ((MTextEntity)e).LineSpacing = Math.Max(0.25, v)),
            L("Position X", e => ((MTextEntity)e).X, (e, v) => ((MTextEntity)e).X = v),
            L("Position Y", e => ((MTextEntity)e).Y, (e, v) => ((MTextEntity)e).Y = v),
        ],
        [EntityType.Dimension] =
        [
            new()
            {
                Label = "Dim style",
                Kind = PropKind.Select,
                TableOptions = d => d.DimStyles.Keys.Cast<object>(),
                Get = e => ((DimensionEntity)e).Style,
                Set = (e, v) => { ((DimensionEntity)e).Style = (string)v!; return true; },
            },
            new()
            {
                Label = "Type",
                Kind = PropKind.Ro,
                Fmt = RoFormat.Text,
                Get = e => UpperFirst(((DimensionEntity)e).DimType),
            },
            new() { Label = "Measurement", Kind = PropKind.Ro, Fmt = RoFormat.Dim, Get = e => e },
            new()
            {
                Label = "Text override",
                Kind = PropKind.Text,
                Get = e => ((DimensionEntity)e).Text ?? "",
                Set = (e, v) => { ((DimensionEntity)e).Text = (string)v!; return true; },
                Placeholder = "Measured value",
            },
        ],
        [EntityType.Leader] =
        [
            new()
            {
                Label = "Text",
                Kind = PropKind.Text,
                Get = e => ((LeaderEntity)e).Text ?? "",
                Set = (e, v) => { ((LeaderEntity)e).Text = (string)v!; return true; },
            },
            L("Text height", e => ((LeaderEntity)e).H, (e, v) => ((LeaderEntity)e).H = v, 1e-9),
            new()
            {
                Label = "Dim style",
                Kind = PropKind.Select,
                TableOptions = d => d.DimStyles.Keys.Cast<object>(),
                Get = e => ((LeaderEntity)e).Style,
                Set = (e, v) => { ((LeaderEntity)e).Style = (string)v!; return true; },
            },
        ],
        [EntityType.Hatch] =
        [
            new()
            {
                Label = "Pattern",
                Kind = PropKind.Select,
                Options = HatchPattern.Names().Cast<object>().ToArray(),
                Get = e => ((HatchEntity)e).Pattern,
                Set = (e, v) => { ((HatchEntity)e).Pattern = (string)v!; return true; },
            },
            N("Scale", e => ((HatchEntity)e).Scale, (e, v) => ((HatchEntity)e).Scale = Math.Max(1e-6, v)),
            A("Angle", e => ((HatchEntity)e).Angle, (e, v) => ((HatchEntity)e).Angle = v),
            new() { Label = "Loops", Kind = PropKind.Ro, Fmt = RoFormat.Int, Get = e => ((HatchEntity)e).Loops.Count },
            Ro("Area", e => SafeArea(e), RoFormat.Area),
        ],
        [EntityType.Insert] =
        [
            new()
            {
                Label = "Name",
                Kind = PropKind.Select,
                TableOptions = d => d.Blocks.Keys.Cast<object>(),
                Get = e => ((InsertEntity)e).Name,
                Set = (e, v) => { ((InsertEntity)e).Name = (string)v!; return true; },
            },
            L("Position X", e => ((InsertEntity)e).X, (e, v) => ((InsertEntity)e).X = v),
            L("Position Y", e => ((InsertEntity)e).Y, (e, v) => ((InsertEntity)e).Y = v),
            new()
            {
                Label = "Scale X",
                Kind = PropKind.Number,
                Get = e => ((InsertEntity)e).Sx,
                Set = (e, v) => { if ((double)v! == 0) return false; ((InsertEntity)e).Sx = (double)v!; return true; },
            },
            new()
            {
                Label = "Scale Y",
                Kind = PropKind.Number,
                Get = e => ((InsertEntity)e).Sy,
                Set = (e, v) => { if ((double)v! == 0) return false; ((InsertEntity)e).Sy = (double)v!; return true; },
            },
            A("Rotation", e => ((InsertEntity)e).Rot, (e, v) => ((InsertEntity)e).Rot = v),
        ],
    };

    private static FieldSpec[] XLineFields<T>(
        Func<T, double> gx, Func<T, double> gy, Action<T, double> sx, Action<T, double> sy,
        Func<T, double> gdx, Func<T, double> gdy, Action<T, double, double> sdir) where T : Entity => [
        L("Base point X", e => gx((T)e), (e, v) => sx((T)e, v)),
        L("Base point Y", e => gy((T)e), (e, v) => sy((T)e, v)),
        A("Direction", e => Norm(Math.Atan2(gdy((T)e), gdx((T)e))),
            (e, v) => sdir((T)e, Math.Cos(v), Math.Sin(v))),
    ];

    static PropertySpecs()
    {
        Geometry[EntityType.Ray] = XLineFields<RayEntity>(e => e.X, e => e.Y, (e, v) => e.X = v, (e, v) => e.Y = v,
            e => e.Dx, e => e.Dy, (e, dx, dy) => (e.Dx, e.Dy) = (dx, dy));
    }

    public static IReadOnlyList<FieldSpec> Fields(EntityType t) =>
        Geometry.TryGetValue(t, out var f) ? f : [];

    private static string UpperFirst(string s) =>
        s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string JustifyLabel(string v)
    {
        // "left|baseline" -> "Left baseline"
        var parts = v.Split('|');
        return char.ToUpperInvariant(parts[0][0]) + parts[0][1..] + " " + parts[1];
    }

    private static string AttachLabel(string v)
    {
        var t = v[0] switch { 't' => "Top", 'm' => "Middle", _ => "Bottom" };
        var h = v[1] switch { 'l' => "left", 'c' => "center", _ => "right" };
        return t + " " + h;
    }
}

