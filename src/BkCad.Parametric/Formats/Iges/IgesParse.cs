// Ported from reference/everything/src/parametric/src/formats/iges/parse.ts (AGPL-3.0-only).
// Reads the sections of an IGES file (ASCII fixed format): the global
// parameters, the directory entries and each entity's parameters.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Formats.Iges;

public sealed class IgesError : Exception
{
    public IgesError(string message) : base(message) { }
}

public sealed class IgesEntity
{
    /// <summary>Directory entry pointer (its odd line number in the D section).</summary>
    public int De { get; set; }
    public int Type { get; set; }
    public int Form { get; set; }
    /// <summary>Pointer to a 124 transformation, or 0.</summary>
    public int Transform { get; set; }
    /// <summary>A colour number (1-8), a negative pointer to a 314 colour, or 0.</summary>
    public int Color { get; set; }
    public bool Blank { get; set; }
    /// <summary>0 independent, 1 physically dependent, 2 logically dependent, 3 both.</summary>
    public int Subordinate { get; set; }
    /// <summary>0 geometry, 1 annotation, 2 definition, 3 other, 4 logical, 5 2D parametric, 6 construction.</summary>
    public int Use { get; set; }
    public string Label { get; set; } = "";
    /// <summary>The parameters after the entity type, as raw tokens.</summary>
    public string[] Params { get; set; } = Array.Empty<string>();
}

public sealed class IgesFile
{
    public string[] Global { get; set; } = Array.Empty<string>();
    public Dictionary<int, IgesEntity> Entities { get; set; } = new();
    /// <summary>Millimetres per model unit.</summary>
    public double Unit { get; set; }
    /// <summary>The file's resolution (smallest distinguishable distance), in model units.</summary>
    public double Resolution { get; set; }
}

public static class IgesParse
{
    /// <summary>Splits a free-format record into tokens (Hollerith strings kept whole).</summary>
    public static List<string> Tokenize(string text, string pd = ",", string rd = ";")
    {
        var output = new List<string>();
        var i = 0;
        var n = text.Length;
        while (i < n)
        {
            while (i < n && text[i] == ' ') i++;
            // A Hollerith string: digits, 'H', then that many characters.
            var digitsEnd = i;
            while (digitsEnd < n && text[digitsEnd] >= '0' && text[digitsEnd] <= '9' && digitsEnd - i < 12) digitsEnd++;
            if (digitsEnd > i && digitsEnd < n && text[digitsEnd] == 'H' && digitsEnd - i <= 11)
            {
                var len = int.Parse(text.Substring(i, digitsEnd - i), CultureInfo.InvariantCulture);
                var start = digitsEnd + 1;
                var take = Math.Min(len, n - start);
                output.Add(text.Substring(i, start - i) + text.Substring(start, take));
                i = start + len;
                while (i < n && text[i] == ' ') i++;
                if (i < n && text[i].ToString() == rd) return output;
                if (i < n && text[i].ToString() == pd) i++;
                continue;
            }
            var j = i;
            while (j < n && text[j].ToString() != pd && text[j].ToString() != rd) j++;
            output.Add(text.Substring(i, j - i).Trim());
            if (j >= n || text[j].ToString() == rd) return output;
            i = j + 1;
        }
        return output;
    }

    private static readonly Regex HollerithRe = new("^([0-9]+)H(.*)$", RegexOptions.Singleline);

    public static string Holleriths(string? tok)
    {
        var m = HollerithRe.Match(tok ?? "");
        if (!m.Success) return "";
        var len = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var s = m.Groups[2].Value;
        return s.Substring(0, Math.Min(len, s.Length));
    }

    public static double Num(string? tok, double fallback = 0)
    {
        if (tok == null) return fallback;
        var t = tok.Trim();
        if (t.Length == 0) return fallback;
        var idx = t.IndexOfAny(new[] { 'd', 'D' });
        if (idx >= 0) t = t.Substring(0, idx) + "E" + t.Substring(idx + 1);
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)) return v;
        return fallback;
    }

    public static int Int(string? tok, double fallback = 0) => (int)Math.Truncate(Num(tok, fallback));

    private static readonly Dictionary<int, double> Units = new()
    {
        [1] = 25.4, [2] = 1, [4] = 304.8, [5] = 1609344, [6] = 1000, [7] = 1e6, [8] = 0.0254, [9] = 0.001, [10] = 10, [11] = 2.54e-5,
    };

    private static readonly Dictionary<string, double> UnitNames = new()
    {
        ["IN"] = 25.4, ["INCH"] = 25.4, ["MM"] = 1, ["FT"] = 304.8, ["MI"] = 1609344, ["M"] = 1000, ["KM"] = 1e6,
        ["MIL"] = 0.0254, ["UM"] = 0.001, ["MICRON"] = 0.001, ["CM"] = 10, ["UIN"] = 2.54e-5,
    };

    public static IgesFile ParseIges(string text)
    {
        var head = text.Substring(0, Math.Min(200, text.Length));
        if (head.IndexOf((char)0) >= 0) throw new IgesError("This is a binary IGES file, which Parametric cannot read. Save it as ASCII IGES.");
        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.None);
        var sections = new Dictionary<char, List<string>> { ['S'] = new(), ['G'] = new(), ['D'] = new(), ['P'] = new(), ['T'] = new(), ['C'] = new() };
        foreach (var raw in lines)
        {
            if (raw.Trim().Length == 0) continue;
            var line = raw.Length < 80 ? raw.PadRight(80) : raw;
            var s = line[72];
            if (sections.TryGetValue(s, out var list)) list.Add(line);
        }
        if (sections['C'].Count > 0 || (sections['D'].Count == 0 && HasCompressedMarker(text)))
            throw new IgesError("This is a compressed IGES file, which Parametric cannot read. Save it as uncompressed IGES.");
        if (sections['D'].Count == 0 || sections['P'].Count == 0) throw new IgesError("This is not an IGES file, or it has no entities.");

        // Global section: the delimiters come first.
        var gtext = string.Concat(sections['G'].Select(l => l.Substring(0, 72)));
        // The first two parameters name them ("1H," and "1H;"), or are empty for the defaults.
        var pd = ",";
        var rd = ";";
        var i = 0;
        while (i < gtext.Length && char.IsWhiteSpace(gtext[i])) i++;
        if (i >= gtext.Length) i = 0;
        if (string.CompareOrdinal(gtext, i, "1H", 0, 2) == 0 && i + 2 < gtext.Length) { pd = gtext[i + 2].ToString(); i += 3; }
        while (i < gtext.Length && gtext[i] == ' ') i++;
        if (i < gtext.Length && gtext[i].ToString() == pd) i++;
        while (i < gtext.Length && gtext[i] == ' ') i++;
        if (string.CompareOrdinal(gtext, i, "1H", 0, 2) == 0 && i + 2 < gtext.Length) rd = gtext[i + 2].ToString();
        var global = Tokenize(gtext, pd, rd).ToArray();

        var entities = new Dictionary<int, IgesEntity>();
        var P = sections['P'];
        string Field(string l, int k) => l.Substring(k * 8, 8);
        for (var li = 0; li + 1 < sections['D'].Count; li += 2)
        {
            var a = sections['D'][li];
            var b = sections['D'][li + 1];
            var de = li + 1;
            var type = Int(Field(a, 0));
            var ptr = Int(Field(a, 1));
            var status = Field(a, 8).Replace(' ', '0').PadLeft(8, '0');
            var count = Int(Field(b, 3));
            var form = Int(Field(b, 4));
            // Parameters are split into tokens when first read (large files have many unused entities).
            var prms = ptr > 0 && count > 0
                ? Tokenize(string.Concat(P.Skip(ptr - 1).Take(count).Select(l => l.Substring(0, 64))), pd, rd).Skip(1).ToArray()
                : Array.Empty<string>();
            entities[de] = new IgesEntity
            {
                De = de, Type = type, Form = form,
                Transform = Int(Field(a, 6)),
                Color = Int(Field(b, 2)),
                Blank = status.Substring(0, 2) == "01",
                Subordinate = Int(status.Substring(2, 2)),
                Use = Int(status.Substring(4, 2)),
                Label = Field(b, 7).Trim(),
                Params = prms,
            };
        }
        var unitFlag = Int(global.ElementAtOrDefault(13), 2);
        var unitName = Holleriths(global.ElementAtOrDefault(14)).Trim().ToUpperInvariant();
        var unit = Units.TryGetValue(unitFlag, out var u) ? u : UnitNames.TryGetValue(unitName, out var u2) ? u2 : 1;
        var resolution = Num(global.ElementAtOrDefault(18), 0);
        return new IgesFile { Global = global, Entities = entities, Unit = unit, Resolution = resolution };
    }

    private static bool HasCompressedMarker(string text)
    {
        foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.None))
            if (line.Length > 72 && line[72] == 'C') return true;
        return false;
    }
}
