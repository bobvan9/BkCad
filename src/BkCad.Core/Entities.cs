// Ported from reference/everything/src/cad/src/core/schema.js (AGPL-3.0-only).
//
// Drawing data model. Every entity is a plain object in the reference; here
// entities are classes. Coordinates are world units (doubles). Angles are
// radians, counter-clockwise from +X.
//
// Entities are treated as immutable once stored in a Drawing: an edit
// replaces the stored object with a clone. That keeps undo records cheap
// (before/after references) and lets caches key on object identity.

namespace BkCad.Core;

public enum EntityType
{
    Line, XLine, Ray, Circle, Arc, Ellipse, Polyline, Spline,
    Point, Text, MText, Dimension, Leader, Hatch, Insert,
}

public static class Schema
{
    public const int ColorByBlock = 0;
    public const int ColorByLayer = 256;
    public const int LwByLayer = -1;
    public const int LwByBlock = -2;
    public const int LwDefault = -3;
    public const double TwoPi = Math.PI * 2;
    public const int DefaultLineweight = 25;

    /// <summary>Standard lineweights in hundredths of a millimetre.</summary>
    public static readonly int[] Lineweights =
        [0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211];

    /// <summary>Millimetres per drawing unit, used to scale plots and imports.</summary>
    public static readonly IReadOnlyDictionary<string, double> UnitMm = new Dictionary<string, double>
    {
        ["unitless"] = 1, ["in"] = 25.4, ["ft"] = 304.8, ["mm"] = 1, ["cm"] = 10, ["m"] = 1000,
    };

    public static readonly string[] Units = ["unitless", "in", "ft", "mm", "cm", "m"];

    /// <summary>True when the entity has a finite extent (xlines and rays do not).</summary>
    public static bool IsBounded(Entity e) => e.Type is not (EntityType.XLine or EntityType.Ray);

    /// <summary>First 'base1', 'base2', ... not used in the table (letter case ignored).</summary>
    public static string FreeTableName(IEnumerable<string> names, string baseName)
    {
        var used = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        for (var i = 1; ; i++)
        {
            var name = baseName + i;
            if (!used.Contains(name)) return name;
        }
    }
}

/// <summary>Common fields every entity carries, plus type-specific geometry.</summary>
public abstract class Entity
{
    public int Id { get; set; }

    /// <summary>Layer name; layer "0" always exists.</summary>
    public string Layer { get; set; } = "0";

    /// <summary>256 = ByLayer, 0 = ByBlock, 1..255 = indexed color. See TrueColor for '#rrggbb'.</summary>
    public int Color { get; set; } = Schema.ColorByLayer;

    /// <summary>True color (0xRRGGBB); when set it wins over the indexed color.</summary>
    public uint? TrueColor { get; set; }

    public string Linetype { get; set; } = "ByLayer";
    public int Lineweight { get; set; } = Schema.LwByLayer;
    public double Ltscale { get; set; } = 1;

    /// <summary>Set by DRAWORDER on the objects it moved together; groups draw strictly in order.</summary>
    public int? OrderGroup { get; set; }

    public abstract EntityType Type { get; }

    /// <summary>Deep copy including the id setup.</summary>
    public abstract Entity Clone();

    /// <summary>True when both entities hold equal content (same type, fields and geometry).</summary>
    public abstract bool ContentEquals(Entity other);

    protected T CopyBaseTo<T>(T e) where T : Entity
    {
        e.Id = Id;
        return CopyPropsTo(e);
    }

    /// <summary>Copy the non-geometric fields (not the id) onto e.</summary>
    public T CopyPropsTo<T>(T e) where T : Entity
    {
        e.Layer = Layer;
        e.Color = Color;
        e.TrueColor = TrueColor;
        e.Linetype = Linetype;
        e.Lineweight = Lineweight;
        e.Ltscale = Ltscale;
        e.OrderGroup = OrderGroup;
        return e;
    }

    protected bool BaseEquals(Entity o)
        => Type == o.Type && Layer == o.Layer && Color == o.Color && TrueColor == o.TrueColor
           && Linetype == o.Linetype && Lineweight == o.Lineweight && Ltscale == o.Ltscale
           && OrderGroup == o.OrderGroup;

    protected static bool SeqEquals(IReadOnlyList<double>? a, IReadOnlyList<double>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }
}

public sealed class LineEntity : Entity
{
    public double X1, Y1, X2, Y2;
    public override EntityType Type => EntityType.Line;
    public override Entity Clone() => CopyBaseTo(new LineEntity { X1 = X1, Y1 = Y1, X2 = X2, Y2 = Y2 });
    public override bool ContentEquals(Entity e) =>
        e is LineEntity o && BaseEquals(o) && X1 == o.X1 && Y1 == o.Y1 && X2 == o.X2 && Y2 == o.Y2;
}

/// <summary>Infinite both ways; (Dx, Dy) is a unit vector.</summary>
public sealed class XLineEntity : Entity
{
    public double X, Y, Dx, Dy;
    public override EntityType Type => EntityType.XLine;
    public override Entity Clone() => CopyBaseTo(new XLineEntity { X = X, Y = Y, Dx = Dx, Dy = Dy });
    public override bool ContentEquals(Entity e) =>
        e is XLineEntity o && BaseEquals(o) && X == o.X && Y == o.Y && Dx == o.Dx && Dy == o.Dy;
}

/// <summary>Infinite from (X, Y) along (Dx, Dy).</summary>
public sealed class RayEntity : Entity
{
    public double X, Y, Dx, Dy;
    public override EntityType Type => EntityType.Ray;
    public override Entity Clone() => CopyBaseTo(new RayEntity { X = X, Y = Y, Dx = Dx, Dy = Dy });
    public override bool ContentEquals(Entity e) =>
        e is RayEntity o && BaseEquals(o) && X == o.X && Y == o.Y && Dx == o.Dx && Dy == o.Dy;
}

public sealed class CircleEntity : Entity
{
    public double Cx, Cy, R;
    public override EntityType Type => EntityType.Circle;
    public override Entity Clone() => CopyBaseTo(new CircleEntity { Cx = Cx, Cy = Cy, R = R });
    public override bool ContentEquals(Entity e) =>
        e is CircleEntity o && BaseEquals(o) && Cx == o.Cx && Cy == o.Cy && R == o.R;
}

/// <summary>Counter-clockwise from Start to End.</summary>
public sealed class ArcEntity : Entity
{
    public double Cx, Cy, R, Start, End;
    public override EntityType Type => EntityType.Arc;
    public override Entity Clone() => CopyBaseTo(new ArcEntity { Cx = Cx, Cy = Cy, R = R, Start = Start, End = End });
    public override bool ContentEquals(Entity e) =>
        e is ArcEntity o && BaseEquals(o) && Cx == o.Cx && Cy == o.Cy && R == o.R && Start == o.Start && End == o.End;
}

/// <summary>
/// (Mx, My) is the major-axis vector from the centre; Ratio = minor / major
/// (0 &lt; Ratio &lt;= 1); Start/End are parametric angles (0 and 2*PI for a full ellipse).
/// </summary>
public sealed class EllipseEntity : Entity
{
    public double Cx, Cy, Mx, My, Ratio = 1, Start, End = Math.PI * 2;
    public override EntityType Type => EntityType.Ellipse;
    public override Entity Clone() =>
        CopyBaseTo(new EllipseEntity { Cx = Cx, Cy = Cy, Mx = Mx, My = My, Ratio = Ratio, Start = Start, End = End });
    public override bool ContentEquals(Entity e) =>
        e is EllipseEntity o && BaseEquals(o) && Cx == o.Cx && Cy == o.Cy && Mx == o.Mx && My == o.My
        && Ratio == o.Ratio && Start == o.Start && End == o.End;
}

/// <summary>
/// Pts is flat [x0, y0, b0, x1, y1, b1, ...] where bi is the bulge of the
/// segment that starts at vertex i (tan(sweep / 4), positive = CCW).
/// Width is a constant width, 0 = hairline.
/// </summary>
public sealed class PolylineEntity : Entity
{
    public List<double> Pts = new();
    public bool Closed;
    public double Width;
    public override EntityType Type => EntityType.Polyline;

    public override Entity Clone() =>
        CopyBaseTo(new PolylineEntity { Pts = new List<double>(Pts), Closed = Closed, Width = Width });

    public override bool ContentEquals(Entity e) =>
        e is PolylineEntity o && BaseEquals(o) && Closed == o.Closed && Width == o.Width && SeqEquals(Pts, o.Pts);
}

/// <summary>
/// B-spline: Degree, flat control points Ctrl and a clamped knot vector
/// Knots (length = Ctrl.Count/2 + Degree + 1). Fit holds the fit points the
/// spline was built from (may be empty).
/// </summary>
public sealed class SplineEntity : Entity
{
    public int Degree = 3;
    public List<double> Ctrl = new();
    public List<double> Knots = new();
    public List<double> Fit = new();
    public bool Closed;
    public override EntityType Type => EntityType.Spline;

    public override Entity Clone() => CopyBaseTo(new SplineEntity
    {
        Degree = Degree, Ctrl = new List<double>(Ctrl), Knots = new List<double>(Knots),
        Fit = new List<double>(Fit), Closed = Closed,
    });

    public override bool ContentEquals(Entity e) =>
        e is SplineEntity o && BaseEquals(o) && Degree == o.Degree && Closed == o.Closed
        && SeqEquals(Ctrl, o.Ctrl) && SeqEquals(Knots, o.Knots) && SeqEquals(Fit, o.Fit);
}

public sealed class PointEntity : Entity
{
    public double X, Y;
    public override EntityType Type => EntityType.Point;
    public override Entity Clone() => CopyBaseTo(new PointEntity { X = X, Y = Y });
    public override bool ContentEquals(Entity e) =>
        e is PointEntity o && BaseEquals(o) && X == o.X && Y == o.Y;
}

/// <summary>halign: left | center | right; valign: baseline | bottom | middle | top.</summary>
public sealed class TextEntity : Entity
{
    public double X, Y, H = 2.5, Rot;
    public string Value = "";
    public string Style = "Standard";
    public string Halign = "left";
    public string Valign = "baseline";
    public double WidthFactor = 1;
    public double Oblique;
    public override EntityType Type => EntityType.Text;

    public override Entity Clone() => CopyBaseTo(new TextEntity
    {
        X = X, Y = Y, H = H, Rot = Rot, Value = Value, Style = Style, Halign = Halign,
        Valign = Valign, WidthFactor = WidthFactor, Oblique = Oblique,
    });

    public override bool ContentEquals(Entity e) =>
        e is TextEntity o && BaseEquals(o) && X == o.X && Y == o.Y && H == o.H && Rot == o.Rot
        && Value == o.Value && Style == o.Style && Halign == o.Halign && Valign == o.Valign
        && WidthFactor == o.WidthFactor && Oblique == o.Oblique;
}

/// <summary>Value uses '\n' for paragraph breaks; Width 0 = no wrapping; attach: tl..br.</summary>
public sealed class MTextEntity : Entity
{
    public double X, Y, H = 2.5, Rot;
    public string Value = "";
    public string Style = "Standard";
    public double Width;
    public string Attach = "tl";
    public double LineSpacing = 1;
    public override EntityType Type => EntityType.MText;

    public override Entity Clone() => CopyBaseTo(new MTextEntity
    {
        X = X, Y = Y, H = H, Rot = Rot, Value = Value, Style = Style, Width = Width,
        Attach = Attach, LineSpacing = LineSpacing,
    });

    public override bool ContentEquals(Entity e) =>
        e is MTextEntity o && BaseEquals(o) && X == o.X && Y == o.Y && H == o.H && Rot == o.Rot
        && Value == o.Value && Style == o.Style && Width == o.Width && Attach == o.Attach
        && LineSpacing == o.LineSpacing;
}

/// <summary>
/// DimType: linear | aligned | angular | radius | diameter | ordinate.
/// Linear/aligned: (X1,Y1)/(X2,Y2) are extension line origins. Radius/diameter:
/// centre and point on curve. Angular: vertex (X3,Y3), rays through (X1,Y1) and
/// (X2,Y2). (Lx,Ly) is a point the dimension line passes through. Text holds
/// an override; '' = measured value, '<>' inside the string is replaced with it.
/// </summary>
public sealed class DimensionEntity : Entity
{
    public string DimType = "linear";
    public double X1, Y1, X2, Y2, X3, Y3, X4, Y4;
    public double Lx, Ly;
    public double Rot;
    public string Text = "";
    public string Style = "Standard";
    public string OrdAxis = "x";
    public override EntityType Type => EntityType.Dimension;

    public override Entity Clone() => CopyBaseTo(new DimensionEntity
    {
        DimType = DimType, X1 = X1, Y1 = Y1, X2 = X2, Y2 = Y2, X3 = X3, Y3 = Y3, X4 = X4, Y4 = Y4,
        Lx = Lx, Ly = Ly, Rot = Rot, Text = Text, Style = Style, OrdAxis = OrdAxis,
    });

    public override bool ContentEquals(Entity e) =>
        e is DimensionEntity o && BaseEquals(o) && DimType == o.DimType
        && X1 == o.X1 && Y1 == o.Y1 && X2 == o.X2 && Y2 == o.Y2 && X3 == o.X3 && Y3 == o.Y3
        && X4 == o.X4 && Y4 == o.Y4 && Lx == o.Lx && Ly == o.Ly && Rot == o.Rot
        && Text == o.Text && Style == o.Style && OrdAxis == o.OrdAxis;
}

/// <summary>Pts is flat [x0, y0, x1, y1, ...]; arrow at the first point; text at the last.</summary>
public sealed class LeaderEntity : Entity
{
    public List<double> Pts = new();
    public string Text = "";
    public double H = 2.5;
    public string Style = "Standard";
    public override EntityType Type => EntityType.Leader;

    public override Entity Clone() =>
        CopyBaseTo(new LeaderEntity { Pts = new List<double>(Pts), Text = Text, H = H, Style = Style });

    public override bool ContentEquals(Entity e) =>
        e is LeaderEntity o && BaseEquals(o) && Text == o.Text && H == o.H && Style == o.Style
        && SeqEquals(Pts, o.Pts);
}

/// <summary>
/// Each loop is flat [x, y, bulge, ...], implicitly closed. Pattern is 'SOLID'
/// or a pattern name. Families: an imported pattern the library lacks — its
/// lines at scale 1 and angle 0. Mirror: draw the pattern reflected across its
/// X axis, then rotated.
/// </summary>
public sealed class HatchEntity : Entity
{
    public List<List<double>> Loops = new();
    public string Pattern = "SOLID";
    public double Scale = 1;
    public double Angle;
    public List<HatchPatternLine>? Families;
    public bool Mirror;
    public override EntityType Type => EntityType.Hatch;

    public override Entity Clone() => CopyBaseTo(new HatchEntity
    {
        Loops = Loops.Select(l => new List<double>(l)).ToList(), Pattern = Pattern,
        Scale = Scale, Angle = Angle,
        Families = Families?.Select(f => f with { Dashes = f.Dashes is null ? null : new List<double>(f.Dashes) }).ToList(),
        Mirror = Mirror,
    });

    public override bool ContentEquals(Entity e)
    {
        if (e is not HatchEntity o || !BaseEquals(o)) return false;
        if (Pattern != o.Pattern || Scale != o.Scale || Angle != o.Angle || Mirror != o.Mirror) return false;
        if (Loops.Count != o.Loops.Count) return false;
        for (var i = 0; i < Loops.Count; i++) if (!SeqEquals(Loops[i], o.Loops[i])) return false;
        var fa = Families ?? [];
        var fb = o.Families ?? [];
        if (fa.Count != fb.Count) return false;
        for (var i = 0; i < fa.Count; i++)
            if (fa[i].Angle != fb[i].Angle || fa[i].X0 != fb[i].X0 || fa[i].Y0 != fb[i].Y0
                || fa[i].Dx != fb[i].Dx || fa[i].Dy != fb[i].Dy || !SeqEquals(fa[i].Dashes, fb[i].Dashes))
                return false;
        return true;
    }
}

/// <summary>One line family of a hatch pattern (format of the pattern library).</summary>
public sealed record HatchPatternLine(double Angle, double X0, double Y0, double Dx, double Dy, List<double>? Dashes);

/// <summary>Block reference: name, insertion point, scale and rotation.</summary>
public sealed class InsertEntity : Entity
{
    public string Name = "";
    public double X, Y, Sx = 1, Sy = 1, Rot;
    public override EntityType Type => EntityType.Insert;

    public override Entity Clone() =>
        CopyBaseTo(new InsertEntity { Name = Name, X = X, Y = Y, Sx = Sx, Sy = Sy, Rot = Rot });

    public override bool ContentEquals(Entity e) =>
        e is InsertEntity o && BaseEquals(o) && Name == o.Name && X == o.X && Y == o.Y
        && Sx == o.Sx && Sy == o.Sy && Rot == o.Rot;
}
