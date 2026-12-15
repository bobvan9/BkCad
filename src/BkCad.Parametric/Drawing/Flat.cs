// Ported from reference/everything/src/parametric/src/drawing/flat.ts (AGPL-3.0-only).
// Flat pattern views of sheet metal parts: the flat pattern (src/model/flat-pattern.ts) as a
// drawing view's lines (outline and cuts), its edges for dimensions, and its bend lines with
// their notes. View coordinates are the flat pattern's x and y with y turned down.

using System.Globalization;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Drawing;

/// <summary>A bend centre line in view coordinates.</summary>
public sealed class FlatBendLine
{
    public Vec2 A { get; set; }
    public Vec2 B { get; set; }
    public bool Up { get; set; }
    public double Angle { get; set; }
    public double Radius { get; set; }
}

/// <summary>What a flat pattern view draws: its lines, plus the bend lines, or why there is no flat pattern.</summary>
public sealed class FlatProjection : ProjectionResult
{
    public List<FlatBendLine>? Bends { get; set; }
    public string? Error { get; set; }
    /// <summary>What the flat pattern leaves out or cannot show exactly (said beside the view).</summary>
    public List<string>? Notes { get; set; }
}

public static class Flat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // +v.toFixed(4) || 0
    public static double R4(double v)
    {
        var d = double.Parse(v.ToString("F4", Inv), NumberStyles.Float, Inv);
        return d == 0 ? 0 : d;
    }

    private static string N(double v) => Js.Num(v);

    private static Vec2 V(Vec2 p) => new(p.X, -p.Y);

    private static string Pt(Vec2 p) => $"{N(R4(p.X))} {N(R4(p.Y))}";

    private static string SegPath(FlatSeg s)
    {
        if (s is FlatLineSeg line) return $"M{Pt(V(line.A))}L{Pt(V(line.B))}";
        if (s is FlatCircleSeg circle)
        {
            var a = V(new Vec2(circle.C.X + circle.R, circle.C.Y));
            var b = V(new Vec2(circle.C.X - circle.R, circle.C.Y));
            return $"M{Pt(a)}A{N(R4(circle.R))} {N(R4(circle.R))} 0 1 0 {Pt(b)}A{N(R4(circle.R))} {N(R4(circle.R))} 0 1 0 {Pt(a)}";
        }
        var arc = (FlatArcSeg)s;
        // Counter-clockwise with y up is clockwise with y down: SVG's sweep flag 0.
        var sweep = arc.A1 - arc.A0;
        while (sweep <= 0) sweep += 2 * Math.PI;
        while (sweep > 2 * Math.PI) sweep -= 2 * Math.PI;
        var pa = V(new Vec2(arc.C.X + arc.R * Math.Cos(arc.A0), arc.C.Y + arc.R * Math.Sin(arc.A0)));
        var pb = V(new Vec2(arc.C.X + arc.R * Math.Cos(arc.A1), arc.C.Y + arc.R * Math.Sin(arc.A1)));
        return $"M{Pt(pa)}A{N(R4(arc.R))} {N(R4(arc.R))} 0 {(sweep > Math.PI ? 1 : 0)} 0 {Pt(pb)}";
    }

    /// <summary>The flat pattern as a view's projection (id: the view's key); without one, the reason.</summary>
    public static FlatProjection FlatProjectionOf(string id, FlatPattern? f, string? error = null)
    {
        if (f == null)
        {
            return new FlatProjection
            {
                Id = id, Visible = new(), Hidden = new(), Bounds = null, Bends = new(),
                Error = error ?? "The part cannot be flattened",
            };
        }
        var r = new FlatProjection
        {
            Id = id,
            Visible = f.Loops.SelectMany(l => l.Segs.Select(SegPath)).ToList(),
            Hidden = new(),
            Bounds = new[] { R4(f.Min.X), R4(-f.Max.Y), R4(f.Max.X), R4(-f.Min.Y) },
            Bends = f.Bends.Select(b => new FlatBendLine { A = V(b.A), B = V(b.B), Up = b.Up, Angle = b.Angle, Radius = b.Radius }).ToList(),
        };
        if (f.Notes.Count > 0) r.Notes = new List<string>(f.Notes);
        return r;
    }

    /// <summary>
    /// The flat pattern's outline and cut edges as model edges of the view (in the plane z = 0, so
    /// the front view direction sees them as the flat pattern shows), named "flat:&lt;loop&gt;:&lt;segment&gt;"
    /// for dimensions and centre marks.
    /// </summary>
    public static List<EdgeInfo> FlatEdges(FlatPattern? f)
    {
        var output = new List<EdgeInfo>();
        if (f == null) return output;
        static Vec3 P(Vec2 p) => new(p.X, p.Y, 0);
        for (var i = 0; i < f.Loops.Count; i++)
        {
            var l = f.Loops[i];
            for (var j = 0; j < l.Segs.Count; j++)
            {
                var s = l.Segs[j];
                var name = $"flat:{i}:{j}";
                // Two faces: a drawing leaves out edges with one face (seams).
                if (s is FlatLineSeg line)
                {
                    var len = Math.Sqrt((line.B.X - line.A.X) * (line.B.X - line.A.X) + (line.B.Y - line.A.Y) * (line.B.Y - line.A.Y));
                    if (len < 1e-9) continue;
                    output.Add(new EdgeInfo
                    {
                        Name = name, Type = "line", A = P(line.A), B = P(line.B),
                        Mid = P(new Vec2((line.A.X + line.B.X) / 2, (line.A.Y + line.B.Y) / 2)),
                        Length = len, Faces = new() { 0, 1 },
                        Dir = new Vec3((line.B.X - line.A.X) / len, (line.B.Y - line.A.Y) / len, 0),
                    });
                }
                else if (s is FlatCircleSeg circle)
                {
                    var a = P(new Vec2(circle.C.X + circle.R, circle.C.Y));
                    output.Add(new EdgeInfo
                    {
                        Name = name, Type = "circle", A = a, B = a,
                        Mid = P(new Vec2(circle.C.X - circle.R, circle.C.Y)),
                        Length = 2 * Math.PI * circle.R, Faces = new() { 0, 1 },
                        Center = P(circle.C), Axis = new Vec3(0, 0, 1), Radius = circle.R,
                    });
                }
                else
                {
                    var arc = (FlatArcSeg)s;
                    var sweep = arc.A1 - arc.A0;
                    while (sweep <= 0) sweep += 2 * Math.PI;
                    Vec2 At(double t) => new(arc.C.X + arc.R * Math.Cos(t), arc.C.Y + arc.R * Math.Sin(t));
                    output.Add(new EdgeInfo
                    {
                        Name = name, Type = "circle", A = P(At(arc.A0)), B = P(At(arc.A0 + sweep)),
                        Mid = P(At(arc.A0 + sweep / 2)), Length = sweep * arc.R, Faces = new() { 0, 1 },
                        Center = P(arc.C), Axis = new Vec3(0, 0, 1), Radius = arc.R,
                    });
                }
            }
        }
        return output;
    }
}
