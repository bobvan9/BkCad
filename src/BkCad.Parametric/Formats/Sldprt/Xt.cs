// Ported from reference/everything/src/parametric/src/formats/sldprt/xt.ts (AGPL-3.0-only).
// Parasolid XT binary transmit reader. The first record of each node type
// carries its field layout: as in the base schema, a delta against it, or a
// full embedded definition. Values are big-endian.

using System.Buffers.Binary;
using System.Reflection;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Formats.Sldprt;

public sealed class XtError : Exception
{
    public XtError(string message) : base(message) { }
}

public sealed class XtNode
{
    public int Type { get; set; }
    public string Name { get; set; } = "";
    public int Id { get; set; }
    /// <summary>Field values: double, string, bool, null, double[], or object?[] for repeated fields.</summary>
    public Dictionary<string, object?> F { get; set; } = new();
    public object? this[string field] => F.TryGetValue(field, out var v) ? v : null;
}

public sealed class XtTransmit
{
    public string Version { get; set; } = "";
    public string Schema { get; set; } = "";
    public Dictionary<int, XtNode> Nodes { get; set; } = new();
}

internal sealed class FieldDef
{
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public int N { get; set; }
    public bool Variable { get; set; }
}

internal sealed class TypeDef
{
    public string Name { get; set; } = "";
    public bool Variable { get; set; }
    public List<FieldDef> Fields { get; set; } = new();
}

public static class Xt
{
    public const int NULL_I16 = -32764;
    private static readonly byte[] NULL_F64 = { 0xc2, 0xbc, 0x92, 0x8f, 0x99, 0x6e, 0x00, 0x00 };
    private static readonly HashSet<string> Codes = new() { "u", "c", "l", "n", "w", "d", "p", "f", "i", "v", "h", "b" };
    private static readonly Regex HeadRe = new("^([0-9]+) ([A-Z_]+); ([^;]+); ([0-9]+) ([0-9]+) ([0-9]+) $");
    private static readonly Regex FieldRe = new("^([a-z][A-Za-z0-9_]*); ([A-Za-z0-9]); ([0-9]+) ([0-9]+) ([0-9]+) $");
    private static Dictionary<int, TypeDef>? baseSchema;

    private static string SchemaText()
    {
        var asm = typeof(Xt).Assembly;
        using var s = asm.GetManifestResourceStream("BkCad.Parametric.Formats.Sldprt.sch_13006.s_t")
            ?? throw new InvalidOperationException("Missing Parasolid schema resource.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Transmitted types and fields of the base schema text.</summary>
    private static Dictionary<int, TypeDef> BaseSchema()
    {
        if (baseSchema != null) return baseSchema;
        var map = new Dictionary<int, TypeDef>();
        var lines = SchemaText().Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = HeadRe.Match(lines[i].TrimEnd('\r'));
            if (!m.Success) continue;
            var fields = new List<FieldDef>();
            var ok = true;
            for (var j = i + 1; j < lines.Length; j++)
            {
                var fm = FieldRe.Match(lines[j].TrimEnd('\r'));
                if (!fm.Success) break;
                if (fm.Groups[3].Value == "0") continue; // not transmitted
                var code = fm.Groups[2].Value;
                if (!Codes.Contains(code)) { ok = false; break; }
                fields.Add(new FieldDef { Name = fm.Groups[1].Value, Code = code, N = int.Parse(fm.Groups[5].Value, System.Globalization.CultureInfo.InvariantCulture) });
            }
            if (ok && m.Groups[4].Value != "0")
                map[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)] = new TypeDef
                {
                    Name = m.Groups[2].Value,
                    Variable = m.Groups[6].Value != "0",
                    Fields = fields,
                };
        }
        baseSchema = map;
        return map;
    }

    private sealed class Reader
    {
        private readonly byte[] b;
        private int pos;

        public Reader(byte[] bytes) { b = bytes; }

        // A negative length would move back and could read the same records forever.
        private void Need(int n)
        {
            if (!(n >= 0)) throw new XtError("The Parasolid data is damaged.");
            if ((long)pos + n > b.Length) throw new XtError("The Parasolid data is truncated.");
        }

        public bool Eof => pos >= b.Length;
        public int U8() { Need(1); return b[pos++]; }
        public int I16() { Need(2); var v = BinaryPrimitives.ReadInt16BigEndian(b.AsSpan(pos)); pos += 2; return v; }
        public int I32() { Need(4); var v = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(pos)); pos += 4; return v; }

        public double? F64()
        {
            Need(8);
            var p = pos;
            pos += 8;
            var isNull = true;
            for (var i = 0; i < 8; i++) if (b[p + i] != NULL_F64[i]) { isNull = false; break; }
            if (isNull) return null;
            return BinaryPrimitives.ReadDoubleBigEndian(b.AsSpan(p));
        }

        public string Chars(int n)
        {
            Need(n);
            var chars = new char[n];
            for (var i = 0; i < n; i++) chars[i] = (char)b[pos + i];
            pos += n;
            return new string(chars);
        }

        public string Utf16(int n)
        {
            if (n <= 0) return "";
            var chars = new char[n];
            for (var i = 0; i < n; i++) chars[i] = (char)(I16() & 0xffff);
            return new string(chars);
        }

        public string Str8() => Chars(U8());

        public string Str32()
        {
            var n = I32();
            if (n < 0 || n > 1 << 20) throw new XtError("Bad Parasolid header.");
            return Chars(n);
        }
    }

    private static object? ReadOne(Reader r, string code)
    {
        switch (code)
        {
            case "u": return (double)r.U8();
            case "c": return r.Chars(1);
            case "l": return r.U8() != 0;
            case "n": { var v = r.I16(); return v == NULL_I16 ? null : (double)v; }
            case "w": return r.Utf16(1);
            case "d": return (double)r.I32();
            case "p": { var v = r.I16(); return v == 1 ? null : (double)v; }
            case "f": return r.F64();
            case "i":
            {
                var a = r.F64() ?? double.NaN;
                var b = r.F64() ?? double.NaN;
                return new[] { a, b };
            }
            case "v":
            case "h":
            {
                var a = r.F64() ?? double.NaN;
                var b = r.F64() ?? double.NaN;
                var c = r.F64() ?? double.NaN;
                return new[] { a, b, c };
            }
            case "b":
            {
                var a = new double[6];
                for (var i = 0; i < 6; i++) a[i] = r.F64() ?? double.NaN;
                return a;
            }
        }
        throw new XtError($"Unknown Parasolid field type '{code}'.");
    }

    /// <summary><paramref name="count"/> is the repeat count of a variable-length node's last field
    /// (always read as a list), or null for an ordinary field.</summary>
    private static object? ReadField(Reader r, FieldDef f, int? count)
    {
        var n = count ?? f.N;
        if (count == null && n <= 1) return ReadOne(r, f.Code);
        if (f.Code == "c") return r.Chars(n);
        if (f.Code == "w") return r.Utf16(n);
        if (n <= 0) return Array.Empty<object?>();
        var list = new object?[n];
        for (var i = 0; i < n; i++) list[i] = ReadOne(r, f.Code);
        return list;
    }

    private static FieldDef EmbeddedField(Reader r)
    {
        var name = r.Str8();
        var ptrClass = r.I16();
        var n = r.I16();
        var code = ptrClass == 0 ? r.Str8() : "p";
        var variable = n == 2 ? r.U8() != 0 : false;
        if (!Codes.Contains(code)) throw new XtError($"Unknown Parasolid field type '{code}'.");
        return new FieldDef { Name = name, Code = code, N = n, Variable = variable };
    }

    public static XtTransmit ParseTransmit(byte[] data)
    {
        var r = new Reader(data);
        if (r.Chars(2) != "PS") throw new XtError("Not a binary Parasolid transmit.");
        var version = r.Str32();
        var schema = r.Str32();
        var maxType = r.I16();
        r.I16();
        r.U8();
        r.U8();
        if (!schema.EndsWith("_13006", StringComparison.Ordinal)) throw new XtError($"Unsupported Parasolid schema {schema}.");
        var types = new Dictionary<int, TypeDef>(BaseSchema());
        var layouts = new Dictionary<int, List<FieldDef>>();
        var nodes = new Dictionary<int, XtNode>();
        while (true)
        {
            var type = r.I16();
            if (type == 1) break; // terminator
            if (type > maxType || type < 2) throw new XtError($"Unexpected Parasolid node type {type}.");
            List<FieldDef>? layout;
            if (!layouts.TryGetValue(type, out layout))
            {
                var count = r.U8();
                types.TryGetValue(type, out var known);
                if (count == 255)
                {
                    if (known == null) throw new XtError($"Parasolid node type {type} has no schema.");
                    layout = known.Fields;
                }
                else if (known != null)
                {
                    // Delta against the base layout: Copy, Delete, Insert, Append, then Z.
                    layout = new List<FieldDef>();
                    var k = 0;
                    for (var op = r.Chars(1); op != "Z"; op = r.Chars(1))
                    {
                        if (op == "C")
                        {
                            if (k >= known.Fields.Count) throw new XtError("Bad Parasolid schema delta.");
                            layout.Add(known.Fields[k++]);
                        }
                        else if (op == "D") k++;
                        else if (op == "I" || op == "A")
                        {
                            var fld = EmbeddedField(r);
                            // Inserted arrays store their length one too high.
                            if (op == "I" && fld.N > 2) fld.N -= 1;
                            layout.Add(fld);
                        }
                        else throw new XtError("Bad Parasolid schema delta.");
                    }
                }
                else
                {
                    var name = r.Str8();
                    r.Str8(); // description
                    var fields = new List<FieldDef>();
                    for (var i = 0; i < count; i++) fields.Add(EmbeddedField(r));
                    types[type] = new TypeDef { Name = name, Variable = fields.Count > 0 && fields[^1].Variable, Fields = fields };
                    layout = fields;
                }
                layouts[type] = layout;
            }
            var def = types[type];
            var repeat = def.Variable ? r.I32() : 1;
            var id = r.I16();
            var f = new Dictionary<string, object?>();
            for (var i = 0; i < layout.Count; i++)
                f[layout[i].Name] = ReadField(r, layout[i], def.Variable && i == layout.Count - 1 ? repeat : null);
            nodes[id] = new XtNode { Type = type, Name = def.Name, Id = id, F = f };
        }
        return new XtTransmit { Version = version, Schema = schema, Nodes = nodes };
    }
}
