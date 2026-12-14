// Ported from reference/everything/src/cad/src/core/schema.js and styles.js (AGPL-3.0-only).
//
// Header, layer table, linetype table, text and dimension styles, blocks.

namespace BkCad.Core;

/// <summary>Drawing header: units, formats, current properties, point display.</summary>
public sealed class Header
{
    public string Units = "mm";
    public string LinearFormat = "decimal";
    public int LinearPrecision = 4;
    public string AngularFormat = "deg";
    public int AngularPrecision;
    public double Ltscale = 1;
    public string Clayer = "0";
    public int Ccolor = Schema.ColorByLayer;
    public string Cltype = "ByLayer";
    public int Clweight = Schema.LwByLayer;
    public string TextStyle = "Standard";
    public string DimStyle = "Standard";
    public double TextHeight = 2.5;
    public int Pdmode;
    public double Pdsize;
    public int NextId = 1;
    /// <summary>Layers LAYISO turned off, restored by LAYUNISO.</summary>
    public List<string>? Layiso;

    public Header Clone()
    {
        var c = (Header)MemberwiseClone();
        if (Layiso != null) c.Layiso = [.. Layiso];
        return c;
    }

    /// <summary>Fields every new entity gets unless the caller sets them.</summary>
    public Entity ApplyCurrentProps(Entity e)
    {
        e.Layer = Clayer;
        e.Color = Ccolor;
        e.Linetype = Cltype;
        e.Lineweight = Clweight;
        e.Ltscale = 1;
        return e;
    }
}

public sealed class Layer
{
    public string Name = "0";
    public int Color = 7;
    public uint? TrueColor;
    public string Linetype = "Continuous";
    public int Lineweight = Schema.LwDefault;
    public bool On = true;
    public bool Frozen;
    public bool Locked;
    public bool Plot = true;
    /// <summary>0..90 percent.</summary>
    public int Transparency;
    public string Description = "";

    public Layer Clone() => (Layer)MemberwiseClone();

    public static Layer Default(string name = "0") => new() { Name = name };
}

public sealed class Linetype
{
    public string Name = "Continuous";
    public string Description = "";
    /// <summary>Lengths in drawing units at scale 1: positive = dash, negative = gap, 0 = dot.</summary>
    public double[] Pattern = [];

    public Linetype Clone() => new() { Name = Name, Description = Description, Pattern = (double[])Pattern.Clone() };

    public static readonly Linetype[] Standard =
    [
        new() { Name = "Continuous", Description = "Solid line", Pattern = [] },
        new() { Name = "Dashed", Description = "Dashed __ __ __", Pattern = [12, -6] },
        new() { Name = "Dashed2", Description = "Dashed (half) _ _ _", Pattern = [6, -3] },
        new() { Name = "DashedX2", Description = "Dashed (double) ____  ____", Pattern = [24, -12] },
        new() { Name = "Hidden", Description = "Hidden _ _ _ _", Pattern = [6, -3] },
        new() { Name = "Hidden2", Description = "Hidden (half) - - - -", Pattern = [3, -1.5] },
        new() { Name = "Center", Description = "Center ____ _ ____ _", Pattern = [30, -6, 6, -6] },
        new() { Name = "Center2", Description = "Center (half) __ _ __ _", Pattern = [18, -3, 3, -3] },
        new() { Name = "Phantom", Description = "Phantom ____ _ _ ____", Pattern = [30, -6, 6, -6, 6, -6] },
        new() { Name = "Dot", Description = "Dotted . . . .", Pattern = [0, -3] },
        new() { Name = "DashDot", Description = "Dash dot __ . __ .", Pattern = [12, -4, 0, -4] },
        new() { Name = "Border", Description = "Border __ __ . __ __ .", Pattern = [12, -4, 12, -4, 0, -4] },
        new() { Name = "Divide", Description = "Divide __ . . __ . .", Pattern = [12, -4, 0, -4, 0, -4] },
    ];

    public static double PatternLength(IReadOnlyList<double> pattern)
    {
        double s = 0;
        foreach (var v in pattern) s += Math.Abs(v);
        return s;
    }
}

/// <summary>Text style: font is 'sans' or 'mono'; Height 0 = variable.</summary>
public sealed class TextStyle
{
    public string Name = "Standard";
    public string Font = "sans";
    public double Height;
    public double WidthFactor = 1;
    public double Oblique;

    public TextStyle Clone() => (TextStyle)MemberwiseClone();
    public static TextStyle Default(string name = "Standard") => new() { Name = name };
}

/// <summary>
/// Dimension style. Sizes are in drawing units before Scale is applied.
/// ArrowType: closed | open | tick | dot | none. TextPlacement: above | centered.
/// TextAlign: aligned | horizontal.
/// </summary>
public sealed class DimStyle
{
    public string Name = "Standard";
    public double TextHeight = 2.5;
    public string TextStyle = "Standard";
    public double TextGap = 0.625;
    public string TextPlacement = "above";
    public string TextAlign = "aligned";
    public string ArrowType = "closed";
    public double ArrowSize = 2.5;
    public double ExtOffset = 0.625;
    public double ExtExtend = 1.25;
    public double CenterMark = 2.5;
    public int Precision = 2;
    public bool TrailingZeros;
    public string Prefix = "";
    public string Suffix = "";
    public double Scale = 1;
    /// <summary>Colors of the parts; 0 = ByBlock (follows the dimension's own color).</summary>
    public int LineColor;
    public int TextColor;

    /// <summary>Font of the related text style, carried along for text measurement.</summary>
    public string? Font;

    public DimStyle Clone() => (DimStyle)MemberwiseClone();
    public static DimStyle Default(string name = "Standard") => new() { Name = name };
}

/// <summary>Block definition: base point plus entities in block coordinates.</summary>
public sealed class Block
{
    public string Name = "";
    public double Bx, By;
    public List<Entity> Entities = new();
    public string Description = "";

    public Block Clone() => new()
    {
        Name = Name, Bx = Bx, By = By, Description = Description,
        Entities = Entities.Select(e => e.Clone()).ToList(),
    };
}
