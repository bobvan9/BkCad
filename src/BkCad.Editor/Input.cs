// Ported from reference/everything/src/cad/src/editor/input.js (AGPL-3.0-only).
//
// Parsing of typed coordinate input.
//
//   x,y        absolute point            #x,y   absolute (explicit)
//   @dx,dy     relative to the last point
//   d<a        polar from the origin     @d<a   polar from the last point
//   d          direct distance along the cursor direction from the base point
//   <a         lock the angle for the next pick
//
// Lengths and angles use the drawing's unit formats (see core/units.js).

using System.Text.RegularExpressions;
using BkCad.Core;

namespace BkCad.Editor;

public abstract record PointInput
{
    public sealed record Point(double X, double Y) : PointInput;
    public sealed record Distance(double D) : PointInput;
    public sealed record Angle(double A) : PointInput;
    public sealed record Option(string Value) : PointInput;
    public sealed record Empty : PointInput;
    public sealed record Invalid : PointInput;

    public static readonly PointInput EmptyValue = new Empty();
    public static readonly PointInput InvalidValue = new Invalid();
}

/// <summary>A keyword option of a prompt: shortcut key, label and matched value.</summary>
public sealed record PromptOption(string Key, string Label, string Value);

public static partial class Input
{
    [GeneratedRegex("^\\d")]
    private static partial Regex DigitStart();

    [GeneratedRegex("[A-Z]")]
    private static partial Regex UpperAfterFirst();

    /// <summary>
    /// Parse typed point input against the last point, the drawing's unit
    /// formats and the prompt's keyword options.
    /// </summary>
    public static PointInput ParsePointInput(string? raw, (double X, double Y)? last = null, Header? header = null,
        IReadOnlyList<PromptOption>? options = null)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return PointInput.EmptyValue;
        var opt = MatchOption(s, options);
        if (opt != null) return new PointInput.Option(opt);
        var rel = false;
        var body = s;
        if (body[0] == '@')
        {
            rel = true;
            body = body[1..].Trim();
            if (body.Length == 0) return last is { } lp ? new PointInput.Point(lp.X, lp.Y) : PointInput.InvalidValue;
        }
        else if (body[0] == '#') body = body[1..].Trim();
        if (body.Length > 0 && body[0] == '<')
        {
            var a = Units.ParseAngle(body[1..], header);
            return double.IsFinite(a) ? new PointInput.Angle(a) : PointInput.InvalidValue;
        }
        var lt = body.IndexOf('<');
        if (lt > 0)
        {
            var d = Units.ParseLength(body[..lt], header);
            var a = Units.ParseAngle(body[(lt + 1)..], header);
            if (!double.IsFinite(d) || !double.IsFinite(a)) return PointInput.InvalidValue;
            var ox = rel && last is { } l1 ? l1.X : 0;
            var oy = rel && last is { } l2 ? l2.Y : 0;
            return new PointInput.Point(ox + d * Math.Cos(a), oy + d * Math.Sin(a));
        }
        if (SplitComma(body) is { } comma)
        {
            var x = Units.ParseLength(comma[0], header);
            var y = Units.ParseLength(comma[1], header);
            if (!double.IsFinite(x) || !double.IsFinite(y)) return PointInput.InvalidValue;
            if (rel && last is { } l3) return new PointInput.Point(l3.X + x, l3.Y + y);
            return new PointInput.Point(x, y);
        }
        var dd = Units.ParseLength(body, header);
        if (double.IsFinite(dd)) return new PointInput.Distance(dd);
        return PointInput.InvalidValue;
    }

    /// <summary>Split "a,b" (the first top-level comma; a third ",z" is ignored).</summary>
    private static string[]? SplitComma(string s)
    {
        var i = s.IndexOf(',');
        if (i < 0) return null;
        var rest = s[(i + 1)..];
        var j = rest.IndexOf(',');
        return [s[..i], j >= 0 ? rest[..j] : rest];
    }

    /// <summary>
    /// Match typed text to a keyword option. Matches the key exactly, or a
    /// unique prefix of the label, case-insensitively.
    /// </summary>
    public static string? MatchOption(string s, IReadOnlyList<PromptOption>? options)
    {
        if (options == null || options.Count == 0) return null;
        var t = s.Trim().ToLowerInvariant();
        if (t.Length == 0) return null;
        foreach (var o in options)
            if (string.Equals(o.Key.ToLowerInvariant(), t, StringComparison.Ordinal)) return o.Value;
        // A whole label wins over labels it starts ("Middle" vs "Middle left").
        foreach (var o in options)
            if (string.Equals(o.Label.ToLowerInvariant(), t, StringComparison.Ordinal)) return o.Value;
        var hits = options.Where(o => o.Label.ToLowerInvariant().StartsWith(t, StringComparison.Ordinal)).ToList();
        return hits.Count == 1 ? hits[0].Value : null;
    }

    /// <summary>
    /// Build options from labels like 'Close', 'Undo', 'Arc': the key is the
    /// first letter unless another uppercase letter marks it ('eXit' -> X).
    /// </summary>
    public static List<PromptOption> Opts(params string[] labels)
    {
        var output = new List<PromptOption>(labels.Length);
        foreach (var l in labels)
        {
            // Labels starting with a digit ("3P") keep their case and use both characters as the key.
            if (DigitStart().IsMatch(l))
            {
                output.Add(new PromptOption(l[..2].ToUpperInvariant(), l.ToUpperInvariant(), l.ToLowerInvariant()));
                continue;
            }
            // An uppercase letter after position 0 marks the key ("eXit" -> X).
            var m = UpperAfterFirst().Match(l[1..]);
            var key = m.Success && l[0] == char.ToLowerInvariant(l[0]) ? m.Value : l[..1].ToUpperInvariant();
            var label = char.ToUpperInvariant(l[0]) + l[1..].ToLowerInvariant();
            output.Add(new PromptOption(key, label, label.ToLowerInvariant()));
        }
        return output;
    }

    /// <summary>Parse a plain number (also accepts the drawing's length formats).</summary>
    public static double ParseNumber(string raw, Header? header = null)
    {
        var v = Units.ParseLength(raw.Trim(), header);
        return double.IsFinite(v) ? v : double.NaN;
    }
}
