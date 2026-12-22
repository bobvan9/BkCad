// Parasolid text transmit (X_T) reader. Parses the compact ASCII node stream
// into the same node graph as the binary reader in Xt. Node layouts come from
// an embedded base schema text (sch_13006, or sch_30000 for V30 standard
// streams), either unchanged (marker 255), patched by a delta, or declared in
// full for types the base schema lacks.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BkCad.ThreeD.Formats.Sldprt;

public sealed class ParasolidImport
{
    public string Step { get; set; } = "";
    public int Solids { get; set; }
    public int Sheets { get; set; }
    public int Faces { get; set; }
    public int Approximated { get; set; }
    public int Skipped { get; set; }
    public List<string> Problems { get; set; } = new();
}

public static class Parasolid
{
    public static ParasolidImport XtToStep(byte[] data, string name)
    {
        var x = XtText.ParseTransmit(data);
        var bodies = x.Nodes.Values.Where(n => n.Name == "BODY").ToList();
        if (bodies.Count == 0) throw new XtError("No solid geometry was found in this Parasolid file.");
        var baseName = Regex.Replace(name, "[.][^.]+$", "");
        StepResult r;
        var assembly = XtAssembly.Build(x, baseName);
        if (assembly != null)
        {
            r = SldprtStep.WriteAssembly(assembly, new Graph(x.Nodes), baseName, "a Parasolid X_T file");
        }
        else
        {
            var parts = new List<StepPart> { new() { Graph = new Graph(x.Nodes), Bodies = bodies } };
            r = SldprtStep.WriteStep(parts, baseName, "a Parasolid X_T file");
        }
        if (r.Faces == 0) throw new XtError("The solid in this Parasolid file could not be converted.");
        return new ParasolidImport
        {
            Step = r.Text,
            Solids = r.Solids,
            Sheets = r.Sheets,
            Faces = r.Faces,
            Approximated = r.Approximated,
            Skipped = r.Skipped,
            Problems = r.Problems,
        };
    }
}

public static class XtText
{
    private const uint MaxIndex = 1_073_709_055;
    private const int MaxFields = 4096;
    private const int MaxElements = 10_000_000;
    private const int MaxNodes = 10_000_000;
    private const int MaxString = 16 * 1024 * 1024;
    private const string Codes = "uclnwdptfivbhq";
    private static readonly Regex NodeRe = new("^([0-9]+) ([A-Z0-9_]+); ([^;]*); ([0-9]+) ([0-9]+) ([0-9]+)$");
    private static readonly Regex FieldRe = new("^([A-Za-z][A-Za-z0-9_]*); ([a-z]); ([0-9]+) ([0-9]+) ([0-9]+)$");
    private static readonly byte[] HeaderEnd = Encoding.ASCII.GetBytes("**END_OF_HEADER**");
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static Dictionary<int, TextType>? catalog;
    private static Dictionary<int, TextType>? catalog30000;

    private sealed class TextField
    {
        public string Name { get; set; } = "";
        public string Code { get; set; } = "";
        public int PointerClass { get; set; }
        public uint ElementCount { get; set; }
        public bool Transmitted { get; set; }
    }

    private sealed class TextType
    {
        public string Name { get; set; } = "";
        public List<TextField> Fields { get; set; } = new();
        public bool Variable => Fields.Count > 0 && Fields[^1].ElementCount == 1;
    }

    private static XtError Bad(string what) => new($"The Parasolid text file has an invalid {what}.");

    private static XtError BadSchema() => new("The Parasolid file has a malformed schema definition.");

    /// <summary>One node type in a base schema text: transmitted fields plus a variable final field.</summary>
    private static Dictionary<int, TextType> LoadCatalog(string resource)
    {
        using var stream = typeof(XtText).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("Missing Parasolid schema resource.");
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().Split('\n');
        var map = new Dictionary<int, TextType>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = NodeRe.Match(lines[i].TrimEnd('\r', ' '));
            if (!m.Success) continue;
            if (!int.TryParse(m.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count)) continue;
            if (i + count >= lines.Length) break;
            var fields = new List<TextField>(count);
            var ok = true;
            for (var j = 1; j <= count; j++)
            {
                var fm = FieldRe.Match(lines[i + j].TrimEnd('\r', ' '));
                if (!fm.Success) { ok = false; break; }
                var transmitted = fm.Groups[3].Value != "0";
                var elementCount = uint.Parse(fm.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture);
                if (!transmitted && elementCount != 1) continue;
                var code = fm.Groups[2].Value;
                if (code.Length != 1 || Codes.IndexOf(code[0]) < 0) { ok = false; break; }
                fields.Add(new TextField
                {
                    Name = fm.Groups[1].Value,
                    Code = code,
                    Transmitted = transmitted,
                    PointerClass = int.Parse(fm.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture),
                    ElementCount = elementCount,
                });
            }
            i += count;
            if (!ok) continue;
            map[int.Parse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture)] = new TextType
            {
                Name = m.Groups[2].Value,
                Fields = fields,
            };
        }
        return map;
    }

    private static Dictionary<int, TextType> BaseCatalog() =>
        catalog ??= LoadCatalog("BkCad.ThreeD.Formats.Sldprt.sch_13006.s_t");

    private static Dictionary<int, TextType> V30Catalog() =>
        catalog30000 ??= LoadCatalog("BkCad.ThreeD.Formats.Sldprt.sch_30000.s_t");

    private sealed class Reader
    {
        private readonly byte[] b;
        private int pos;
        private int spaces;
        public bool Escapes { get; set; } = true;

        public Reader(byte[] data, int start)
        {
            var logical = new List<byte>(Math.Max(0, data.Length - start));
            var p = start;
            while (p < data.Length)
            {
                var lineEnd = p;
                while (lineEnd < data.Length && data[lineEnd] != (byte)'\r' && data[lineEnd] != (byte)'\n') lineEnd++;
                var contentEnd = lineEnd;
                while (contentEnd > p && data[contentEnd - 1] == (byte)' ') contentEnd--;
                for (var i = p; i < contentEnd; i++)
                {
                    var c = data[i];
                    if ((c < 0x20 && c != 0x09) || c == 0x7f)
                        throw new XtError("The Parasolid text file contains an invalid control character.");
                    logical.Add(c);
                }
                if (lineEnd == data.Length) break;
                p = lineEnd + 1;
                if (data[lineEnd] == (byte)'\r' && p < data.Length && data[p] == (byte)'\n') p++;
            }
            b = logical.ToArray();
        }

        public bool Empty => pos >= b.Length && spaces == 0;

        public int Remaining => (b.Length - pos) + spaces;

        public (int Pos, int Spaces) Save() => (pos, spaces);

        public void Restore((int Pos, int Spaces) mark)
        {
            pos = mark.Pos;
            spaces = mark.Spaces;
        }

        public byte? Peek() => pos < b.Length ? b[pos] : null;

        public byte Raw()
        {
            if (spaces > 0) throw new XtError("The Parasolid text file has a compressed space run that crosses a value boundary.");
            if (pos >= b.Length) throw new XtError("The Parasolid text file is truncated.");
            var c = b[pos];
            if (c == (byte)'\t') throw new XtError("The Parasolid text file has a tab where a value belongs.");
            pos++;
            return c;
        }

        public byte Character()
        {
            if (spaces > 0)
            {
                spaces--;
                return (byte)' ';
            }
            if (pos >= b.Length) throw new XtError("The Parasolid text file is truncated.");
            var c = b[pos++];
            if (c != (byte)'\\' || !Escapes) return c;
            if (pos >= b.Length) throw new XtError("The Parasolid text file is truncated.");
            var e = b[pos++];
            switch (e)
            {
                case (byte)'0': return 0;
                case (byte)'n': return (byte)'\r';
                case (byte)'r': return (byte)'\n';
                case (byte)'\\': return (byte)'\\';
                case (byte)'9': spaces = 8; return (byte)' ';
                default: throw new XtError("The Parasolid text file has an invalid character escape.");
            }
        }

        private ReadOnlySpan<byte> Token(bool allowEnd)
        {
            if (spaces > 0) throw new XtError("The Parasolid text file has a compressed space run that crosses a value boundary.");
            var start = pos;
            while (pos < b.Length && b[pos] != (byte)' ')
            {
                if (b[pos] == (byte)'\t') throw new XtError("The Parasolid text file has a tab where a separator belongs.");
                pos++;
            }
            if (pos == start) throw new XtError("The Parasolid text file has an empty value.");
            if (pos >= b.Length && !allowEnd) throw new XtError("The Parasolid text file is truncated.");
            var token = new ReadOnlySpan<byte>(b, start, pos - start);
            if (pos < b.Length) pos++;
            return token;
        }

        public ulong Unsigned(string what, bool allowEnd = false)
        {
            var t = Token(allowEnd);
            var i = t.Length > 0 && t[0] == (byte)'+' ? 1 : 0;
            if (i >= t.Length) throw Bad(what);
            ulong v = 0;
            for (; i < t.Length; i++)
            {
                var c = t[i];
                if (c < (byte)'0' || c > (byte)'9') throw Bad(what);
                var d = (ulong)(c - (byte)'0');
                if (v > (ulong.MaxValue - d) / 10) throw Bad(what);
                v = v * 10 + d;
            }
            return v;
        }

        public long Signed(string what)
        {
            var t = Token(false);
            var i = 0;
            var negative = false;
            if (t.Length > 0 && (t[0] == (byte)'-' || t[0] == (byte)'+'))
            {
                negative = t[0] == (byte)'-';
                i = 1;
            }
            if (i >= t.Length) throw Bad(what);
            ulong v = 0;
            for (; i < t.Length; i++)
            {
                var c = t[i];
                if (c < (byte)'0' || c > (byte)'9') throw Bad(what);
                var d = (ulong)(c - (byte)'0');
                if (v > (ulong.MaxValue - d) / 10) throw Bad(what);
                v = v * 10 + d;
            }
            if (negative)
            {
                if (v > 9223372036854775808UL) throw Bad(what);
                return v == 9223372036854775808UL ? long.MinValue : -(long)v;
            }
            if (v > long.MaxValue) throw Bad(what);
            return (long)v;
        }

        public int UnsignedByte(string what)
        {
            var v = Unsigned(what);
            if (v > byte.MaxValue) throw Bad(what);
            return (int)v;
        }

        public int UnsignedShort(string what)
        {
            var v = Unsigned(what);
            if (v > ushort.MaxValue) throw Bad(what);
            return (int)v;
        }

        public uint Positive(string what, bool allowEnd = false)
        {
            var v = Unsigned(what, allowEnd);
            if (v > MaxIndex) throw Bad(what);
            return (uint)v;
        }

        public int Short(string what)
        {
            var v = Signed(what);
            if (v < short.MinValue || v > short.MaxValue) throw Bad(what);
            return (int)v;
        }

        public int Int(string what)
        {
            var v = Signed(what);
            if (v < int.MinValue || v > int.MaxValue) throw Bad(what);
            return (int)v;
        }

        public int? NullableInt(string what)
        {
            if (Peek() == (byte)'?')
            {
                Raw();
                return null;
            }
            var v = Signed(what);
            if (v < int.MinValue || v > int.MaxValue) throw Bad(what);
            return (int)v;
        }

        public int? NullableShort(string what)
        {
            if (Peek() == (byte)'?')
            {
                Raw();
                return null;
            }
            var v = Signed(what);
            if (v < short.MinValue || v > short.MaxValue) throw Bad(what);
            return (int)v;
        }

        public double? NullableDouble(string what)
        {
            if (Peek() == (byte)'?')
            {
                Raw();
                return null;
            }
            var t = Token(false);
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v;
            var s = Encoding.ASCII.GetString(t);
            if (s.Equals("inf", StringComparison.OrdinalIgnoreCase) || s.Equals("+inf", StringComparison.OrdinalIgnoreCase)
                || s.Equals("infinity", StringComparison.OrdinalIgnoreCase) || s.Equals("+infinity", StringComparison.OrdinalIgnoreCase))
                return double.PositiveInfinity;
            if (s.Equals("-inf", StringComparison.OrdinalIgnoreCase) || s.Equals("-infinity", StringComparison.OrdinalIgnoreCase))
                return double.NegativeInfinity;
            if (s.Equals("nan", StringComparison.OrdinalIgnoreCase) || s.Equals("+nan", StringComparison.OrdinalIgnoreCase) || s.Equals("-nan", StringComparison.OrdinalIgnoreCase))
                return double.NaN;
            throw Bad(what);
        }

        public bool Logical()
        {
            var c = Raw();
            if (c == (byte)'T') return true;
            if (c == (byte)'F') return false;
            throw new XtError("The Parasolid text file has an invalid logical value.");
        }

        public char Unicode()
        {
            var v = Signed("unicode character");
            if (v >= 0 && v <= 0xFFFF) return (char)v;
            if (v >= short.MinValue && v < 0) return (char)(ushort)(short)v;
            throw Bad("unicode character");
        }

        public double[] Composite(int count, string what)
        {
            if (Peek() == (byte)'?')
            {
                Raw();
                var all = new double[count];
                Array.Fill(all, double.NaN);
                return all;
            }
            var result = new double[count];
            for (var i = 0; i < count; i++)
            {
                var v = NullableDouble(what);
                if (v == null) throw new XtError("The Parasolid text file has a malformed composite value.");
                result[i] = v.Value;
            }
            return result;
        }

        public string FixedString(int length, string what)
        {
            var bytes = new byte[length];
            for (var i = 0; i < length; i++) bytes[i] = Character();
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                throw Bad(what);
            }
        }

        public string ShortString(string what) => FixedString(UnsignedByte(what), what);

        public string IntegerString(string what)
        {
            var length = Unsigned(what);
            if (length > MaxString) throw new XtError("The Parasolid text file has a string that is too long.");
            return FixedString((int)length, what);
        }
    }

    private static int LocatePayloadStart(byte[] data)
    {
        if (data.Length < 2 || data[0] != (byte)'*' || data[1] != (byte)'*') return 0;
        var search = Math.Min(data.Length, MaxString);
        var marker = data.AsSpan(0, search).IndexOf(HeaderEnd);
        if (marker < 0) throw new XtError("The Parasolid text file has a header without an end marker.");
        var after = marker + HeaderEnd.Length;
        while (after < search && data[after] == (byte)'*') after++;
        if (after >= data.Length) throw new XtError("The Parasolid text file has a header without its line break.");
        int newline;
        if (after + 1 < data.Length && data[after] == (byte)'\r' && data[after + 1] == (byte)'\n') newline = 2;
        else if (data[after] == (byte)'\n') newline = 1;
        else throw new XtError("The Parasolid text file has a header without its line break.");
        return after + newline;
    }

    private static (string Effective, string? Base) ParseSchemaKey(string key)
    {
        static bool Numeric(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);
        if (!key.StartsWith("SCH_", StringComparison.Ordinal))
            throw new XtError("The Parasolid file has an unrecognized schema key.");
        var parts = key.Substring(4).Split('_');
        if (parts.Length < 2 || parts.Length > 3 || !parts.All(Numeric))
            throw new XtError("The Parasolid file has an unrecognized schema key.");
        return (parts[1], parts.Length == 3 ? parts[2] : null);
    }

    private static bool WritesStreamPrefix(string version)
    {
        const string marker = "modeller version ";
        var at = version.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return false;
        ulong v = 0;
        var digits = 0;
        for (var i = at + marker.Length; i < version.Length && char.IsAsciiDigit(version[i]); i++)
        {
            var d = (ulong)(version[i] - '0');
            if (v > (ulong.MaxValue - d) / 10) return false;
            v = v * 10 + d;
            digits++;
        }
        return digits > 0 && v / 100_000 >= 34;
    }

    private static object? ReadOne(Reader r, string code)
    {
        switch (code)
        {
            case "u": return (double)r.UnsignedByte("unsigned byte");
            case "c": return new string((char)r.Character(), 1);
            case "l": return r.Logical();
            case "n": return r.NullableShort("short integer") is int n ? (double?)n : null;
            case "w": return new string(r.Unicode(), 1);
            case "d": return r.NullableInt("integer") is int d ? (double?)d : null;
            case "p":
            {
                var p = r.Positive("pointer");
                return p == 0 ? null : (double?)p;
            }
            case "t": return r.NullableInt("tag") is int t ? (double?)t : null;
            case "f": return r.NullableDouble("real number");
            case "i": return r.Composite(2, "interval");
            case "v":
            case "h": return r.Composite(3, "vector");
            case "b": return r.Composite(6, "box");
            case "q": throw new XtError("The Parasolid text file contains an opaque pointer that cannot be read.");
        }
        throw new XtError($"The Parasolid file uses an unknown field type '{code}'.");
    }

    private static object? ReadField(Reader r, TextField field, int count, bool list)
    {
        if (!list) return ReadOne(r, field.Code);
        if (field.Code == "c")
        {
            var chars = new char[count];
            for (var i = 0; i < count; i++) chars[i] = (char)r.Character();
            return new string(chars);
        }
        if (field.Code == "w")
        {
            var chars = new char[count];
            for (var i = 0; i < count; i++) chars[i] = r.Unicode();
            return new string(chars);
        }
        var values = new object?[count];
        for (var i = 0; i < count; i++) values[i] = ReadOne(r, field.Code);
        return values;
    }

    private static void ValidateFields(List<TextField> fields)
    {
        for (var i = 0; i < fields.Count - 1; i++)
            if (fields[i].ElementCount == 1) throw BadSchema();
    }

    private static TextField DecodeField(Reader r)
    {
        var name = r.ShortString("field name");
        if (name.Length == 0) throw BadSchema();
        var pointerClass = r.UnsignedShort("pointer class");
        var count = r.Positive("element count");
        string code;
        if (pointerClass == 0)
        {
            code = r.ShortString("field type");
            if (code.Length != 1 || Codes.IndexOf(code[0]) < 0)
                throw new XtError($"The Parasolid file uses an unsupported field type '{code}'.");
        }
        else code = "p";
        var transmitted = count == 1 ? r.Logical() : true;
        return new TextField
        {
            Name = name,
            Code = code,
            PointerClass = pointerClass,
            ElementCount = count,
            Transmitted = transmitted,
        };
    }

    private static List<TextField> DecodeDelta(Reader r, TextType known, int declared)
    {
        var fields = new List<TextField>(declared);
        var k = 0;
        var appending = false;
        while (true)
        {
            var op = r.Raw();
            if (op == (byte)'C')
            {
                if (appending || k >= known.Fields.Count) throw BadSchema();
                fields.Add(known.Fields[k++]);
            }
            else if (op == (byte)'D')
            {
                if (appending || k >= known.Fields.Count) throw BadSchema();
                k++;
            }
            else if (op == (byte)'I')
            {
                if (appending || k >= known.Fields.Count) throw BadSchema();
                fields.Add(DecodeField(r));
            }
            else if (op == (byte)'A')
            {
                if (k < known.Fields.Count) throw BadSchema();
                appending = true;
                fields.Add(DecodeField(r));
            }
            else if (op == (byte)'Z') break;
            else throw BadSchema();
            if (fields.Count > declared) throw BadSchema();
        }
        if (fields.Count != declared) throw BadSchema();
        ValidateFields(fields);
        return fields;
    }

    private static TextType ResolveType(Reader r, int nodeType, bool hasBase, Dictionary<int, TextType> baseTypes)
    {
        baseTypes.TryGetValue(nodeType, out var known);
        if (!hasBase)
        {
            if (known == null) throw new XtError($"The Parasolid file does not define node type {nodeType}.");
            return known;
        }
        var marker = r.UnsignedByte("schema field count");
        if (known != null && marker == 255) return known;
        if (known != null) return new TextType { Name = known.Name, Fields = DecodeDelta(r, known, marker) };
        var name = r.ShortString("type name");
        if (name.Length == 0) throw BadSchema();
        r.ShortString("type description");
        var fields = new List<TextField>(marker);
        for (var i = 0; i < marker; i++) fields.Add(DecodeField(r));
        ValidateFields(fields);
        return new TextType { Name = name, Fields = fields };
    }

    public static XtTransmit ParseTransmit(byte[] data)
    {
        var r = new Reader(data, LocatePayloadStart(data));
        if (r.Raw() != (byte)'T') throw new XtError("This is not a Parasolid text transmit file.");
        var version = r.IntegerString("modeller version");
        if (version.Length == 0) throw new XtError("The Parasolid file has an empty modeller version.");
        var schema = r.IntegerString("schema key");
        var (effective, baseSchema) = ParseSchemaKey(schema);
        if (uint.TryParse(effective, NumberStyles.None, CultureInfo.InvariantCulture, out var effectiveNumber) && effectiveNumber < 12_000)
            r.Escapes = false;
        var hasBase = baseSchema != null;
        var v30 = !hasBase && effective == "30000";
        if ((baseSchema ?? effective) != "13006" && !v30)
            throw new XtError($"This Parasolid file uses schema {schema}, which 3D cannot read. Export it as STEP from a CAD program instead.");
        int? maxType = hasBase ? r.UnsignedShort("schema maximum node type") : null;
        var userFields = r.Int("user field size");
        if (userFields < 0 || userFields > 16) throw new XtError("The Parasolid file declares an invalid user-field size.");
        if (!hasBase && WritesStreamPrefix(version))
        {
            var mark = r.Save();
            try
            {
                r.Positive("stream prefix");
                var probeType = r.Positive("node type");
                var probeIndex = r.Positive("node index");
                if (probeType > 1 && probeIndex == 1)
                {
                    r.Restore(mark);
                    r.Positive("stream prefix");
                }
                else r.Restore(mark);
            }
            catch (XtError)
            {
                r.Restore(mark);
            }
        }
        var baseTypes = v30 ? V30Catalog() : BaseCatalog();
        var types = new Dictionary<int, TextType>();
        var nodes = new Dictionary<int, XtNode>();
        while (true)
        {
            if (r.Empty) throw new XtError("The Parasolid text file ends before its last record.");
            var typeCode = r.Short("node type");
            if (typeCode == 1)
            {
                var termination = r.Positive("termination index", allowEnd: true);
                if (termination != 0) throw new XtError("The Parasolid text file has an invalid end record.");
                if (!r.Empty) throw new XtError("The Parasolid text file has extra data after its end.");
                break;
            }
            if (typeCode < 2) throw new XtError("The Parasolid text file has an invalid node type.");
            if (maxType is int max && typeCode > max)
                throw new XtError("The Parasolid text file has a node type above its schema maximum.");
            if (nodes.Count >= MaxNodes) throw new XtError("The Parasolid file has too many records.");
            if (!types.TryGetValue(typeCode, out var def))
            {
                def = ResolveType(r, typeCode, hasBase, baseTypes);
                types[typeCode] = def;
            }
            var variableLength = def.Variable ? r.Positive("variable length") : 0u;
            if (variableLength > MaxElements) throw new XtError("The Parasolid file has a field that is too large to read.");
            var index = r.Positive("node index");
            if (index == 0) throw new XtError("The Parasolid text file has an invalid node index.");
            if (index > int.MaxValue || nodes.ContainsKey((int)index))
                throw new XtError("The Parasolid text file repeats a node index.");
            var fields = new Dictionary<string, object?>();
            for (var i = 0; i < def.Fields.Count; i++)
            {
                var field = def.Fields[i];
                if (!field.Transmitted) continue;
                var variable = i == def.Fields.Count - 1 && def.Variable;
                var count = variable ? variableLength : field.ElementCount == 0 ? 1u : field.ElementCount;
                if (count > MaxElements) throw new XtError("The Parasolid file has a field that is too large to read.");
                if (count > r.Remaining) throw new XtError("The Parasolid text file is truncated.");
                fields[field.Name] = ReadField(r, field, (int)count, variable || field.ElementCount != 0);
            }
            for (var i = 0; i < userFields; i++) r.NullableInt("user field");
            nodes[(int)index] = new XtNode { Type = typeCode, Name = def.Name, Id = (int)index, F = fields };
        }
        return new XtTransmit { Version = version, Schema = schema, Nodes = nodes };
    }
}
