// Ported from reference/everything/src/parametric/src/model/expr.ts (AGPL-3.0-only).
// Safe arithmetic expression evaluator for dimension values and equations.
// Grammar: expr := term (('+'|'-') term)*; term := unary (('*'|'/') unary)*;
// unary := ('-'|'+') unary | power; power := atom ('^' unary)?;
// atom := number [unit] | name | name '(' args ')' | '(' expr ')'.
// No eval, no property access: only numbers, named variables and a fixed
// function table.

using System.Globalization;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Model;

/// <summary>A replacement for a variable reference: a new name, or a number (deleted variable's value inlined).</summary>
public readonly struct NameReplacement
{
    private readonly double _num;
    private readonly string? _text;
    private readonly bool _isNumber;
    public NameReplacement(double n) { _num = n; _text = null; _isNumber = true; }
    public NameReplacement(string s) { _num = 0; _text = s; _isNumber = false; }
    public bool IsNumber => _isNumber;
    public double Number => _num;
    public string Text => _text ?? "";
    public static implicit operator NameReplacement(string s) => new(s);
    public static implicit operator NameReplacement(double n) => new(n);
    public static implicit operator NameReplacement(int n) => new((double)n);
}

public sealed class ExprError : Exception
{
    public ExprError(string message) : base(message) { }
}

/// <summary>Reference updates for renamed/deleted variables; a replacement with the same name stays linked.</summary>
public sealed class Expr
{
    public static Dictionary<string, NameReplacement> VariableReferenceChanges(List<Variable> before, List<Variable> after)
    {
        var byId = after.ToDictionary(v => v.Id, v => v);
        var names = new HashSet<string>(after.Select(v => v.Name));
        var changed = new Dictionary<string, NameReplacement>();
        Dictionary<string, double>? values = null;
        foreach (var v in before)
        {
            if (byId.TryGetValue(v.Id, out var next))
            {
                if (next.Name != v.Name) changed[v.Name] = next.Name;
            }
            else if (!names.Contains(v.Name))
            {
                values ??= EvaluateVariables(before.Select(x => (x.Name, x.Expr)).ToList()).Values;
                if (values.TryGetValue(v.Name, out var value)) changed[v.Name] = value;
            }
        }
        return changed;
    }

    private static readonly Dictionary<string, Func<double, double>> FUNCS = new()
    {
        ["sin"] = d => Math.Sin((d * Math.PI) / 180),
        ["cos"] = d => Math.Cos((d * Math.PI) / 180),
        // At 90° (and 270°...) cos(90°) is 6e-17, not 0: the tangent came out as 1.6e16 instead of an error.
        ["tan"] = d =>
        {
            if (Math.Abs(((d % 180) + 180) % 180 - 90) < 1e-9) throw new ExprError($"tan({Js.Num(d)}) is undefined");
            return Math.Tan((d * Math.PI) / 180);
        },
        ["asin"] = x => { if (Math.Abs(x) > 1) throw new ExprError("asin() takes a value from -1 to 1"); return (Math.Asin(x) * 180) / Math.PI; },
        ["acos"] = x => { if (Math.Abs(x) > 1) throw new ExprError("acos() takes a value from -1 to 1"); return (Math.Acos(x) * 180) / Math.PI; },
        ["atan"] = x => (Math.Atan(x) * 180) / Math.PI,
        // Out of their domain they gave "Result is not a finite number", naming nothing.
        ["sqrt"] = x => { if (x < 0) throw new ExprError("sqrt() of a negative number"); return Math.Sqrt(x); },
        ["abs"] = Math.Abs,
        ["round"] = Js.Round,
        ["floor"] = Math.Floor,
        ["ceil"] = Math.Ceiling,
        ["int"] = Math.Truncate,
    };

    private static readonly Dictionary<string, double> CONSTS = new() { ["pi"] = Math.PI, ["PI"] = Math.PI };

    /// <summary>
    /// Whether a variable name is taken by the expression language: a constant
    /// (which would win over the variable, so =pi*2 ignored a variable "pi"), a
    /// unit ("2 m" is two metres, not 2 times m) or a function.
    /// </summary>
    private static readonly HashSet<string> EXTRA_FUNCS = new() { "min", "max" };

    public static bool ReservedName(string name)
    {
        return CONSTS.ContainsKey(name) || Units.LENGTH_SUFFIX.ContainsKey(name) || Units.ANGLE_SUFFIX.ContainsKey(name) || FUNCS.ContainsKey(name) || EXTRA_FUNCS.Contains(name) || name == "atan2";
    }

    public sealed class Tok
    {
        public char K; // 'n' num, 'a' name, 'o' op, 'e' end
        public double V;
        public string S = "";
        public int At;
        public int Len;
    }

    /// <summary>
    /// Typographic signs pasted from documents and spreadsheets as the ASCII ones:
    /// the minus sign (U+2212) and dashes, multiplication and division signs. Each
    /// stays one character, so positions in the text are unchanged.
    /// </summary>
    private static string Typographic(string src)
    {
        return src.Replace('\u2212', '-').Replace('\u2012', '-').Replace('\u2013', '-').Replace('\uFE63', '-').Replace('\uFF0D', '-')
            .Replace('\u00D7', '*').Replace('\u22C5', '*').Replace('\u00F7', '/');
    }

    private static readonly Regex NumRx = new(@"\A(\d+\.?\d*|\.\d+)(e[+-]?\d+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NameRx = new(@"\A[A-Za-z_][A-Za-z0-9_@.]*", RegexOptions.CultureInvariant);

    private static List<Tok> Tokenize(string src)
    {
        src = Typographic(src);
        var output = new List<Tok>();
        var i = 0;
        while (i < src.Length)
        {
            var ch = src[i];
            if (char.IsWhiteSpace(ch)) { i++; continue; }
            if ((ch >= '0' && ch <= '9') || ch == '.')
            {
                var m = NumRx.Match(src[i..]);
                if (!m.Success) throw new ExprError($"Unexpected \"{ch}\"");
                var text = m.Value;
                var v = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (!double.IsFinite(v)) throw new ExprError($"The number {text} is too large");
                output.Add(new Tok { K = 'n', V = v, At = i, Len = text.Length });
                i += text.Length;
                continue;
            }
            if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || ch == '_' || ch == '"' || ch == '\'' || ch == '°')
            {
                if (ch == '"' || ch == '\'')
                {
                    // Quoted variable name, or an inch/foot mark right after a number.
                    var prev = output.Count > 0 ? output[^1] : null;
                    if (prev is not null && prev.K == 'n') { output.Add(new Tok { K = 'a', S = ch.ToString() }); i++; continue; }
                    var end = src.IndexOf(ch, i + 1);
                    if (end < 0) throw new ExprError("Unclosed quote");
                    output.Add(new Tok { K = 'a', S = src[(i + 1)..end] });
                    i = end + 1;
                    continue;
                }
                if (ch == '°') { output.Add(new Tok { K = 'a', S = "°" }); i++; continue; }
                var m = NameRx.Match(src[i..]);
                output.Add(new Tok { K = 'a', S = m.Value });
                i += m.Value.Length;
                continue;
            }
            if ("+-*/^(),".IndexOf(ch) >= 0) { output.Add(new Tok { K = 'o', S = ch.ToString() }); i++; continue; }
            throw new ExprError($"Unexpected \"{ch}\"");
        }
        output.Add(new Tok { K = 'e' });
        return output;
    }

    public static double Evaluate(string src, EvalOptions? opts = null)
    {
        opts ??= new EvalOptions();
        var toks = Tokenize(src);
        var pos = 0;
        Tok Peek() => toks[pos];
        Tok Next() => toks[pos++];
        var kind = opts.Kind ?? "none";
        var bare = opts.BareScale ?? 1;

        // Feet and inches written together (5' 6" or 5ft 6in) are one length: the inches, in mm.
        double FeetInches(double unit)
        {
            var n = Peek();
            var u = pos + 1 < toks.Count ? toks[pos + 1] : null;
            if (unit != Units.LENGTH_SUFFIX["ft"] || n.K != 'n' || u is null || u.K != 'a' || (u.S != "\"" && u.S != "in")) return 0;
            pos += 2;
            return n.V * Units.LENGTH_SUFFIX["in"];
        }

        void ExpectOp(string v)
        {
            var t = Next();
            if (t.K != 'o' || t.S != v) throw new ExprError($"Expected \"{v}\"");
        }

        double Atom()
        {
            var t = Next();
            if (t.K == 'n')
            {
                var u = Peek();
                if (u.K == 'a')
                {
                    var table = kind == "angle" ? Units.ANGLE_SUFFIX : kind == "length" ? Units.LENGTH_SUFFIX : null;
                    double? f = table is not null && table.TryGetValue(u.S, out var fv) ? fv : null;
                    // Explicit units convert to the display unit; the result is scaled once at the end.
                    if (f is not null) { pos++; return (t.V * f.Value + (table == Units.LENGTH_SUFFIX ? FeetInches(f.Value) : 0)) / bare; }
                    // Angles are plain numbers of degrees, so =10*sin(30°) works in a length as well.
                    if (kind == "length" && Units.ANGLE_SUFFIX.TryGetValue(u.S, out var af)) { pos++; return t.V * af; }
                    // Variables and counts are plain numbers: say so rather than "Unexpected text".
                    if (table is null && (Units.LENGTH_SUFFIX.ContainsKey(u.S) || Units.ANGLE_SUFFIX.ContainsKey(u.S))) throw new ExprError($"A unit (\"{u.S}\") cannot be used here; give a plain number");
                }
                return t.V;
            }
            if (t.K == 'a')
            {
                var p = Peek();
                if (p.K == 'o' && p.S == "(")
                {
                    var lname = t.S.ToLowerInvariant();
                    var isMin = lname == "min";
                    var isMax = lname == "max";
                    if (!FUNCS.TryGetValue(lname, out var fn) && !isMin && !isMax) throw new ExprError($"Unknown function \"{t.S}\"");
                    pos++;
                    var args = new List<double>();
                    if (!(Peek().K == 'o' && Peek().S == ")"))
                    {
                        args.Add(ExprRule());
                        while (Peek().K == 'o' && Peek().S == ",") { pos++; args.Add(ExprRule()); }
                    }
                    ExpectOp(")");
                    // round(2.567, 2) would quietly drop the 2 (and give 3); sin() is not a number.
                    var variadic = isMin || isMax;
                    if (variadic ? args.Count == 0 : args.Count != 1) throw new ExprError($"{t.S}() takes {(variadic ? "one or more values" : "one value")}");
                    if (isMin) return args.Min();
                    if (isMax) return args.Max();
                    return fn!(args[0]);
                }
                if (CONSTS.TryGetValue(t.S, out var c)) return c;
                var v = opts.Lookup?.Invoke(t.S);
                if (v is null) throw new ExprError($"Unknown name \"{t.S}\"");
                return v.Value;
            }
            if (t.K == 'o' && t.S == "(")
            {
                var v = ExprRule();
                ExpectOp(")");
                return v;
            }
            throw new ExprError("Unexpected end of expression");
        }

        double Power()
        {
            var b = Atom();
            var p = Peek();
            if (p.K == 'o' && p.S == "^")
            {
                pos++;
                var e = Unary();
                // Said here, not as "not a finite number" at the end (and 1/(0^-1) came out as 0).
                if (b == 0 && e < 0) throw new ExprError("Division by zero");
                if (b < 0 && !Js.IsInteger(e)) throw new ExprError("A negative number cannot be raised to a fractional power");
                return Math.Pow(b, e);
            }
            return b;
        }

        double Unary()
        {
            var p = Peek();
            if (p.K == 'o' && (p.S == "-" || p.S == "+")) { pos++; var v = Unary(); return p.S == "-" ? -v : v; }
            return Power();
        }

        double Term()
        {
            var v = Unary();
            for (;;)
            {
                var p = Peek();
                if (p.K == 'o' && (p.S == "*" || p.S == "/"))
                {
                    pos++;
                    var r = Unary();
                    // Caught here, not by the finite check at the end: 1/(1/0) would come out as 0.
                    if (p.S == "/" && r == 0) throw new ExprError("Division by zero");
                    v = p.S == "*" ? v * r : v / r;
                }
                else return v;
            }
        }

        double ExprRule()
        {
            var v = Term();
            for (;;)
            {
                var p = Peek();
                if (p.K == 'o' && (p.S == "+" || p.S == "-"))
                {
                    pos++;
                    var r = Term();
                    v = p.S == "+" ? v + r : v - r;
                }
                else return v;
            }
        }

        var src2 = src.Trim();
        if (src2.Length == 0) throw new ExprError("Enter a value");
        var result = ExprRule();
        if (Peek().K != 'e') throw new ExprError("Unexpected text after expression");
        if (!double.IsFinite(result)) throw new ExprError(double.IsNaN(result) ? "Result is not a number" : "Result is too large");
        // Expressions are written in display units (variables are plain numbers in
        // display units too); convert the result to internal units.
        return result * bare;
    }

    /// <summary>Names referenced by an expression (for dependency ordering).</summary>
    public static List<string> ReferencedNames(string src)
    {
        try
        {
            var toks = Tokenize(src);
            // A function name is one only when called: a variable may be named "Max" (=Max*2).
            bool Call(int i) { var t = i + 1 < toks.Count ? toks[i + 1] : null; return t is not null && t.K == 'o' && t.S == "("; }
            var output = new List<string>();
            for (var i = 0; i < toks.Count; i++)
            {
                var t = toks[i];
                if (t.K != 'a') continue;
                if (Call(i) && (FUNCS.ContainsKey(t.S.ToLowerInvariant()) || EXTRA_FUNCS.Contains(t.S.ToLowerInvariant()))) continue;
                if (CONSTS.ContainsKey(t.S) || Units.LENGTH_SUFFIX.ContainsKey(t.S) || Units.ANGLE_SUFFIX.ContainsKey(t.S)) continue;
                output.Add(t.S);
            }
            return output;
        }
        catch
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// Rewrites the variable names an expression refers to (old name to new name),
    /// leaving everything else as typed. Unit suffixes and function names are not
    /// references and stay as they are. Numeric replacements inline a deleted
    /// variable's value, without name quotes and with negative values grouped.
    /// </summary>
    public static string RenameReferences(string src, Dictionary<string, NameReplacement> renamed)
    {
        string Replacement(NameReplacement value, string quote = "")
        {
            return value.IsNumber
                ? (value.Number < 0 ? $"({Js.Num(value.Number)})" : Js.Num(value.Number))
                : $"{quote}{value.Text}{quote}";
        }
        var output = "";
        var i = 0;
        var afterNumber = false;
        while (i < src.Length)
        {
            var ch = src[i];
            var rest = src[i..];
            Match? num = null;
            if ((ch >= '0' && ch <= '9') || ch == '.') num = NumRx.Match(rest);
            if (num is { Success: true })
            {
                output += num.Value; i += num.Value.Length; afterNumber = true; continue;
            }
            if (ch == '"' || ch == '\'')
            {
                if (!afterNumber)
                {
                    var end = src.IndexOf(ch, i + 1);
                    if (end > i)
                    {
                        if (renamed.TryGetValue(src[(i + 1)..end], out var to)) output += Replacement(to, ch.ToString());
                        else output += src[i..(end + 1)];
                        i = end + 1;
                        continue;
                    }
                }
            }
            var name = NameRx.Match(rest);
            if (name.Success)
            {
                var call = Regex.IsMatch(src[(i + name.Value.Length)..], @"\A\s*\(");
                NameReplacement? to = null;
                if (!afterNumber && !call && renamed.TryGetValue(name.Value, out var tv)) to = tv;
                output += to is { } rep ? Replacement(rep) : name.Value;
                i += name.Value.Length;
                afterNumber = false;
                continue;
            }
            output += ch;
            i++;
            if (!char.IsWhiteSpace(ch)) afterNumber = false;
        }
        return output;
    }

    // ---------- unit conversion ----------

    private sealed class Node
    {
        public string T = ""; // num | var | const | neg | bin | call
        public double V;
        public string? Unit; // length | angle | null
        public int At;
        public int Len;
        public string? Name;
        public string? Op;
        public string? Fn;
        public Node? A;
        public Node? B;
        public Node? Arg;
        public List<Node>? Args;
    }

    private sealed class ParseFail : Exception { }

    /// <summary>Parses an expression into a tree (same grammar as evaluate); null when it does not parse.</summary>
    private static Node? ParseTree(string src)
    {
        List<Tok> toks;
        try { toks = Tokenize(src); } catch { return null; }
        var pos = 0;
        bool PeekOp(string v) { var t = toks[pos]; return t.K == 'o' && t.S == v; }
        Func<Node> exprRule = null!;
        Node ExprRule() => exprRule();
        Node Fail() => throw new ParseFail();

        Node Atom()
        {
            var t = toks[pos++];
            if (t.K == 'n')
            {
                var u = toks[pos];
                if (u.K == 'a' && (Units.LENGTH_SUFFIX.ContainsKey(u.S) || Units.ANGLE_SUFFIX.ContainsKey(u.S)))
                {
                    pos++;
                    var n = new Node { T = "num", V = t.V, Unit = Units.LENGTH_SUFFIX.ContainsKey(u.S) ? "length" : "angle", At = t.At, Len = t.Len };
                    // 5' 6": feet and inches, as evaluate reads them.
                    var i = toks[pos];
                    var iu = pos + 1 < toks.Count ? toks[pos + 1] : null;
                    if ((u.S == "ft" || u.S == "'") && i.K == 'n' && iu is not null && iu.K == 'a' && (iu.S == "\"" || iu.S == "in"))
                    {
                        pos += 2;
                        return new Node { T = "bin", Op = "+", A = n, B = new Node { T = "num", V = i.V, Unit = "length", At = i.At, Len = i.Len } };
                    }
                    return n;
                }
                return new Node { T = "num", V = t.V, Unit = null, At = t.At, Len = t.Len };
            }
            if (t.K == 'a')
            {
                if (PeekOp("("))
                {
                    pos++;
                    var args = new List<Node>();
                    if (!PeekOp(")")) { args.Add(ExprRule()); while (PeekOp(",")) { pos++; args.Add(ExprRule()); } }
                    if (!PeekOp(")")) Fail();
                    pos++;
                    return new Node { T = "call", Fn = t.S.ToLowerInvariant(), Args = args };
                }
                return CONSTS.ContainsKey(t.S) ? new Node { T = "const" } : new Node { T = "var", Name = t.S };
            }
            if (t.K == 'o' && t.S == "(") { var v = ExprRule(); if (!PeekOp(")")) Fail(); pos++; return v; }
            return Fail();
        }

        Node Power()
        {
            var a = Atom();
            if (PeekOp("^")) { pos++; return new Node { T = "bin", Op = "^", A = a, B = Unary() }; }
            return a;
        }

        Node Unary()
        {
            if (PeekOp("-")) { pos++; return new Node { T = "neg", A = Unary() }; }
            if (PeekOp("+")) { pos++; return Unary(); }
            return Power();
        }

        Func<Node> Binary(Func<Node> next, string[] ops)
        {
            return () =>
            {
                var a = next();
                for (;;)
                {
                    var t = toks[pos];
                    if (t.K == 'o' && ops.Contains(t.S)) { pos++; a = new Node { T = "bin", Op = t.S, A = a, B = next() }; }
                    else return a;
                }
            };
        }
        var term = Binary(Unary, new[] { "*", "/" });
        exprRule = Binary(term, new[] { "+", "-" });
        try
        {
            var n = exprRule();
            return toks[pos].K == 'e' ? n : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Length dimension of an expression: a power of length, 'free' for plain numbers, null when unknown, NaN when inconsistent.</summary>
    public readonly struct Dim
    {
        private readonly byte _kind; // 0 null, 1 free, 2 nan, 3 number
        private readonly double _num;
        private Dim(byte kind, double num) { _kind = kind; _num = num; }
        public static readonly Dim Null = new(0, 0);
        public static readonly Dim Free = new(1, 0);
        public static readonly Dim NaN = new(2, double.NaN);
        public static Dim Of(double v) => double.IsNaN(v) ? NaN : new Dim(3, v);
        public bool IsNull => _kind == 0;
        public bool IsFree => _kind == 1;
        public bool IsNaN => _kind == 2;
        public bool IsNumber => _kind == 3;
        public double NumValue => _num;
        public static bool operator ==(Dim a, Dim b) => a._kind == b._kind && (a._kind != 3 || a._num == b._num);
        public static bool operator !=(Dim a, Dim b) => !(a == b);
        public override bool Equals(object? obj) => obj is Dim d && this == d;
        public override int GetHashCode() => HashCode.Combine(_kind, _num);
    }

    private static readonly HashSet<string> SAME_DIM = new() { "abs", "min", "max", "round", "floor", "ceil", "int" };

    private static Dim DimOf(Node n, Dictionary<string, double> vars)
    {
        switch (n.T)
        {
            case "num": return n.Unit == "length" ? Dim.Of(1) : n.Unit == "angle" ? Dim.Of(0) : Dim.Free;
            case "const": return Dim.Of(0);
            case "var": return vars.TryGetValue(n.Name!, out var d) ? Dim.Of(d) : Dim.Null;
            case "neg": return DimOf(n.A!, vars);
            case "call":
                if (!SAME_DIM.Contains(n.Fn!) && n.Fn != "sqrt") return Dim.Of(0);
                var dd = Dim.Free;
                foreach (var a in n.Args!) dd = SumDim(dd, DimOf(a, vars));
                if (n.Fn == "sqrt" && dd.IsNumber) return Dim.Of(dd.NumValue / 2);
                return dd;
            case "bin":
                var da = DimOf(n.A!, vars);
                var db = DimOf(n.B!, vars);
                if (n.Op == "+" || n.Op == "-") return SumDim(da, db);
                if (n.Op == "^") return da.IsFree || (da.IsNumber && da.NumValue == 0) ? da : Dim.NaN;
                if (da.IsNull || db.IsNull) return Dim.Null;
                // A plain number times or over a pure number (10*sin(30), 10*pi) can still be a length.
                if ((da.IsFree || (da.IsNumber && da.NumValue == 0)) && (db.IsFree || (db.IsNumber && db.NumValue == 0)) && (da.IsFree || db.IsFree)) return Dim.Free;
                var na = da.IsFree ? 0 : da.NumValue;
                var nb = db.IsFree ? 0 : db.NumValue;
                return Dim.Of(n.Op == "*" ? na + nb : na - nb);
        }
        return Dim.Null;
    }

    private static Dim SumDim(Dim a, Dim b)
    {
        if (a.IsFree) return b;
        if (b.IsFree) return a;
        if (a.IsNull || b.IsNull) return a.IsNull ? b : a;
        return a == b ? a : Dim.NaN;
    }

    /// <summary>Learns the dimension of variables from an expression expected to have dimension d.</summary>
    private static bool Learn(Node n, double d, Dictionary<string, double> vars)
    {
        switch (n.T)
        {
            case "var":
                if (vars.ContainsKey(n.Name!)) return false;
                vars[n.Name!] = d;
                return true;
            case "neg": return Learn(n.A!, d, vars);
            case "call":
                return SAME_DIM.Contains(n.Fn!) ? n.Args!.Any(a => Learn(a, d, vars)) : n.Fn == "sqrt" && n.Args!.Count == 1 ? Learn(n.Args[0], 2 * d, vars) : false;
            case "bin":
                if (n.Op == "+" || n.Op == "-") return Learn(n.A!, d, vars) || Learn(n.B!, d, vars);
                double? Known(Node x)
                {
                    var v = DimOf(x, vars);
                    return v.IsFree ? 0 : v.IsNumber && double.IsFinite(v.NumValue) ? v.NumValue : (double?)null;
                }
                var da = Known(n.A!);
                var db = Known(n.B!);
                if (n.Op == "*") return da is not null ? Learn(n.B!, d - da.Value, vars) : db is not null ? Learn(n.A!, d - db.Value, vars) : false;
                if (n.Op == "/") return da is not null ? Learn(n.B!, da.Value - d, vars) : db is not null ? Learn(n.A!, d + db.Value, vars) : false;
                return false;
            default: return false;
        }
    }

    private sealed class PlainNum { public int At; public int Len; public double V; public double D; }

    /// <summary>Collects the plain numbers of an expression of dimension d with the power of length each stands for.</summary>
    private static void PlainNumbers(Node n, double d, Dictionary<string, double> vars, List<PlainNum> output)
    {
        double? Fixed(Node x)
        {
            var v = DimOf(x, vars);
            return v.IsNumber ? v.NumValue : (double?)null;
        }
        switch (n.T)
        {
            case "num":
                if (n.Unit is null && d != 0) output.Add(new PlainNum { At = n.At, Len = n.Len, V = n.V, D = d });
                return;
            case "neg": PlainNumbers(n.A!, d, vars, output); return;
            case "call":
                foreach (var a in n.Args!) PlainNumbers(a, SAME_DIM.Contains(n.Fn!) ? d : n.Fn == "sqrt" ? 2 * d : 0, vars, output);
                return;
            case "bin":
                if (n.Op == "+" || n.Op == "-") { PlainNumbers(n.A!, d, vars, output); PlainNumbers(n.B!, d, vars, output); return; }
                if (n.Op == "^") { PlainNumbers(n.A!, 0, vars, output); PlainNumbers(n.B!, 0, vars, output); return; }
                var fa = Fixed(n.A!);
                var fb = Fixed(n.B!);
                // A plain-number factor takes the dimension the other factor lacks; two plain factors: the first carries it.
                var da = fa ?? (n.Op == "*" ? d - (fb ?? 0) : d + (fb ?? 0));
                var db = fb ?? (n.Op == "*" ? d - da : da - d);
                PlainNumbers(n.A!, da, vars, output);
                PlainNumbers(n.B!, db, vars, output);
                return;
        }
    }

    /// <summary>An item for convertExpressionUnits: a source expression and its dimension (a number, or 'variable' named by name).</summary>
    public readonly struct ConvertItem
    {
        public readonly string Src;
        public readonly bool IsVariable;
        public readonly double Dim;
        public readonly string? Name;
        public ConvertItem(string src, double dim, string? name = null) { Src = src; IsVariable = false; Dim = dim; Name = name; }
        private ConvertItem(string src, string name) { Src = src; IsVariable = true; Dim = 0; Name = name; }
        public static ConvertItem Variable(string src, string name) => new(src, name);
    }

    /// <summary>
    /// Rewrites expressions written in one length unit so that they keep their
    /// value in another: plain numbers that stand for lengths are scaled by k
    /// (old display unit / new display unit). Variables are lengths when the
    /// dimensions and feature values that use them say so. Returns the rewritten
    /// expressions in the order given, null for one that cannot be converted.
    /// </summary>
    public static List<string?> ConvertExpressionUnits(List<ConvertItem> items, double k)
    {
        var trees = items.Select(it => ParseTree(Regex.Replace(it.Src, @"\A=", ""))).ToList();
        var vars = new Dictionary<string, double>();
        var changed = true;
        for (var guard = 0; changed && guard < 50; guard++)
        {
            changed = false;
            for (var i = 0; i < items.Count; i++)
            {
                var t = trees[i];
                if (t is null) continue;
                var it = items[i];
                if (it.IsVariable)
                {
                    if (vars.TryGetValue(it.Name!, out var d))
                    {
                        if (Learn(t, d, vars)) changed = true;
                        continue;
                    }
                }
                else
                {
                    if (Learn(t, it.Dim, vars)) changed = true;
                    continue;
                }
                // A variable whose equation has a known dimension has that dimension.
                var own = DimOf(t, vars);
                if (own.IsNumber && double.IsFinite(own.NumValue)) { vars[it.Name!] = own.NumValue; changed = true; }
            }
        }
        var results = new List<string?>();
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var t = trees[i];
            if (t is null) { results.Add(null); continue; }
            var d = it.IsVariable ? (vars.TryGetValue(it.Name!, out var dv) ? dv : 0) : it.Dim;
            var own = DimOf(t, vars);
            if (!own.IsFree && !(own.IsNumber && own.NumValue == d))
            {
                results.Add(own.IsNull && d == 0 ? it.Src : null);
                continue;
            }
            var nums = new List<PlainNum>();
            var prefix = it.Src.StartsWith("=") ? 1 : 0;
            PlainNumbers(t, d, vars, nums);
            var output = it.Src;
            foreach (var n in nums.OrderByDescending(x => x.At))
            {
                var at = n.At + prefix;
                output = output[..at] + Js.Num(Js.RoundSig(n.V * Math.Pow(k, n.D), 12)) + output[(at + n.Len)..];
            }
            results.Add(output);
        }
        return results;
    }

    /// <summary>
    /// Evaluates global variables in dependency order. Returns values and per-name
    /// errors (cycles and unknown names are errors, never exceptions).
    /// </summary>
    public static (Dictionary<string, double> Values, Dictionary<string, string> Errors) EvaluateVariables(List<(string Name, string Expr)> vars)
    {
        var values = new Dictionary<string, double>();
        var errors = new Dictionary<string, string>();
        var byName = new Dictionary<string, (string Name, string Expr)>();
        foreach (var v in vars) byName[v.Name] = v;
        var state = new Dictionary<string, string>(); // "visiting" | "done"
        var path = new List<string>();

        double? Visit(string name)
        {
            if (values.TryGetValue(name, out var existing)) return existing;
            if (!byName.TryGetValue(name, out var v)) return null;
            // Every variable of the loop is circular (not one circular and the rest "has an error").
            if (state.TryGetValue(name, out var st) && st == "visiting")
            {
                for (var i = path.IndexOf(name); i >= 0 && i < path.Count; i++) errors[path[i]] = "Circular reference";
                return null;
            }
            if (state.TryGetValue(name, out st) && st == "done") return null;
            state[name] = "visiting";
            path.Add(name);
            try
            {
                var r = Evaluate(Regex.Replace(v.Expr, @"\A=", ""), new EvalOptions
                {
                    Lookup = n =>
                    {
                        var x = Visit(n);
                        if (x is null && !errors.ContainsKey(name)) throw new ExprError(byName.ContainsKey(n) ? $"\"{n}\" has an error" : $"Unknown name \"{n}\"");
                        return x;
                    },
                });
                values[name] = r;
                return r;
            }
            catch (Exception e)
            {
                if (!errors.ContainsKey(name)) errors[name] = e.Message;
                return null;
            }
            finally
            {
                path.RemoveAt(path.Count - 1);
                state[name] = "done";
            }
        }

        foreach (var v in vars) Visit(v.Name);
        return (values, errors);
    }
}

public sealed class EvalOptions
{
    /// <summary>'length' converts unit suffixes to mm, 'angle' to degrees; 'none' (default) is a plain number.</summary>
    public string? Kind { get; set; }
    /// <summary>Scale applied to bare numbers (display unit to internal).</summary>
    public double? BareScale { get; set; }
    public Func<string, double?>? Lookup { get; set; }
}
