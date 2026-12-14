// Ported from reference/everything/src/cad/src/core/colors.js (AGPL-3.0-only).
//
// Indexed colors. Index 1..255 maps to RGB through a fixed palette that DXF
// files rely on for interchange: nine base colors, 240 hue/value/saturation
// steps, and six grays. The palette is computed rather than tabulated.
//
// Index 7 is the "foreground" color: drawn white on a dark canvas and black
// on a light canvas (and black on paper).

namespace BkCad.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string Css() => $"rgb({R},{G},{B})";

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
}

public static class Colors
{
    private static readonly Rgb?[] Base =
    [
        null,
        new(255, 0, 0),
        new(255, 255, 0),
        new(0, 255, 0),
        new(0, 255, 255),
        new(0, 0, 255),
        new(255, 0, 255),
        new(255, 255, 255),
        new(128, 128, 128),
        new(192, 192, 192),
    ];

    private static readonly int[] Values = [255, 204, 153, 127, 76];
    private static readonly int[] Grays = [51, 91, 132, 173, 214, 255];

    /// <summary>Palette[i] = color for i in 1..255 (index 0 unused).</summary>
    public static readonly Rgb[] Palette = Build();

    public static readonly IReadOnlyDictionary<int, string> ColorNames = new Dictionary<int, string>
    {
        [1] = "Red", [2] = "Yellow", [3] = "Green", [4] = "Cyan",
        [5] = "Blue", [6] = "Magenta", [7] = "White",
    };

    private static double JsRound(double v) => Math.Floor(v + 0.5);

    private static Rgb Hsv(double h, double s, double v)
    {
        var c = v * s;
        var hp = h / 60 % 6;
        var x = c * (1 - Math.Abs(hp % 2 - 1));
        double r = 0, g = 0, b = 0;
        if (hp < 1) (r, g, b) = (c, x, 0);
        else if (hp < 2) (r, g, b) = (x, c, 0);
        else if (hp < 3) (r, g, b) = (0, c, x);
        else if (hp < 4) (r, g, b) = (0, x, c);
        else if (hp < 5) (r, g, b) = (x, 0, c);
        else (r, g, b) = (c, 0, x);
        var m = v - c;
        return new Rgb((byte)JsRound(r + m), (byte)JsRound(g + m), (byte)JsRound(b + m));
    }

    private static Rgb[] Build()
    {
        var output = new Rgb[256];
        for (var i = 1; i <= 9; i++) output[i] = Base[i]!.Value;
        for (var i = 10; i <= 249; i++)
        {
            var k = i - 10;
            var hue = k / 10 * 15;
            var j = k % 10;
            var v = Values[j >> 1];
            output[i] = Hsv(hue, (j & 1) != 0 ? 0.5 : 1, v);
        }
        for (var i = 250; i <= 255; i++) output[i] = new Rgb((byte)Grays[i - 250], (byte)Grays[i - 250], (byte)Grays[i - 250]);
        return output;
    }

    public static Rgb HexToRgb(string hex)
    {
        var n = Convert.ToInt32(hex[1..], 16);
        return new Rgb((byte)(n >> 16 & 255), (byte)(n >> 8 & 255), (byte)(n & 255));
    }

    public static string RgbToHex(Rgb c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    /// <summary>Closest palette index (1..255, excluding 7) for an RGB triple.</summary>
    public static int NearestIndex(Rgb c)
    {
        var best = 1;
        double bestD = double.PositiveInfinity;
        for (var i = 1; i <= 255; i++)
        {
            if (i == 7) continue;
            var p = Palette[i];
            double d = (p.R - c.R) * (p.R - c.R) + (p.G - c.G) * (p.G - c.G) + (p.B - c.B) * (p.B - c.B);
            if (d < bestD)
            {
                bestD = d;
                best = i;
            }
        }
        return best;
    }

    /// <summary>
    /// Resolve an entity color value to RGB. `layerColor` is the owning layer's
    /// color and `blockColor` the color an enclosing block reference passes
    /// down. `fg` is the RGB used for index 7.
    /// </summary>
    public static Rgb ResolveRgb(int color, int layerColor, int? blockColor, Rgb fg)
    {
        var c = color;
        if (c is Schema.ColorByLayer) c = layerColor;
        else if (c is Schema.ColorByBlock) c = blockColor ?? 7;
        if (c is Schema.ColorByLayer or Schema.ColorByBlock) c = 7;
        if (c == 7) return fg;
        return c >= 1 && c <= 255 ? Palette[c] : fg;
    }

    /// <summary>Human-readable label for a color value.</summary>
    public static string ColorLabel(int c)
    {
        if (c == Schema.ColorByLayer) return "ByLayer";
        if (c == Schema.ColorByBlock) return "ByBlock";
        return ColorNames.TryGetValue(c, out var name) ? name : $"Color {c}";
    }

    /// <summary>CSS color for a swatch. Index 7 shows as the current foreground.</summary>
    public static string ColorCss(int c, int layerColor = 7, string fgCss = "var(--fg)")
    {
        var v = c;
        if (v == Schema.ColorByLayer) v = layerColor;
        if (v is Schema.ColorByBlock or 7) return fgCss;
        return v >= 1 && v <= 255 ? Palette[v].Css() : fgCss;
    }
}
