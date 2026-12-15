// Ported from reference/everything/src/parametric/src/model/weldment-profiles.ts (AGPL-3.0-only).
// Weldment profile library: cross-sections of standard structural shapes,
// generated in code from their standard dimensions. Lengths are millimetres;
// inch sizes are converted exactly (25.4 mm/in).

using System.Globalization;

namespace BkCad.Parametric.Model;

public abstract class PSeg
{
    public abstract string K { get; }
}

public sealed class PLineSeg : PSeg
{
    public Vec2 A { get; set; }
    public Vec2 B { get; set; }
    public override string K => "line";
}

/// <summary>An arc from angle A0 to A1 (radians; A1 &lt; A0 runs clockwise).</summary>
public sealed class PArcSeg : PSeg
{
    public Vec2 C { get; set; }
    public double R { get; set; }
    public double A0 { get; set; }
    public double A1 { get; set; }
    public override string K => "arc";
}

/// <summary>Outer loop counter-clockwise, holes clockwise.</summary>
public sealed class ProfileShape
{
    public List<PSeg> Outer { get; set; } = new();
    public List<List<PSeg>> Holes { get; set; } = new();
}

public sealed class ProfileDims
{
    public double? B { get; set; }
    public double? H { get; set; }
    public double? T { get; set; }
    public double? D { get; set; }
    public double? h { get; set; }
    public double? b { get; set; }
    public double? tw { get; set; }
    public double? tf { get; set; }
    public double? r { get; set; }
    public double? r2 { get; set; }
    public double? Slope { get; set; }
    public double? ro { get; set; }
    public double? ri { get; set; }
}

public sealed class ProfileSize
{
    /// <summary>Key stored in the part file.</summary>
    public string Id { get; set; } = "";
    /// <summary>Short size label (the combobox entry).</summary>
    public string Label { get; set; } = "";
    /// <summary>Cut list description, e.g. "SQ TUBE 40 x 40 x 3".</summary>
    public string Desc { get; set; } = "";
    public ProfileDims Dims { get; set; } = new();
}

public static class WeldmentProfiles
{
    private const double IN = 25.4;
    private const double D90 = Math.PI / 2;

    public static readonly (string Value, string Label)[] WELD_STANDARDS =
    {
        ("iso", "ISO (metric)"), ("ansi", "ANSI (inch)"),
    };

    public static readonly (string Value, string Label)[] WELD_TYPES =
    {
        ("squareTube", "Square tube"), ("rectTube", "Rectangular tube"), ("pipe", "Pipe"), ("angle", "Angle"),
        ("channel", "Channel"), ("beam", "I/W-beam"), ("flatBar", "Flat bar"), ("roundBar", "Round bar"),
    };

    private static (double ro, double ri) En10219Radii(double t)
    {
        if (t <= 6) return (2 * t, t);
        if (t <= 10) return (2.5 * t, 1.5 * t);
        return (3 * t, 2 * t);
    }

    private static string N(double v) => Js.Num(Js.Round(v * 1000) / 1000);

    private static string Frac(double v)
    {
        var whole = Math.Floor(v + 1e-9);
        var rest = v - whole;
        if (rest < 1e-9) return ((long)whole).ToString(CultureInfo.InvariantCulture);
        foreach (var d in new[] { 2, 4, 8, 16, 32 })
        {
            var k = (int)Js.Round(rest * d);
            if (Math.Abs(rest * d - k) < 1e-6)
            {
                var g = Gcd(k, d);
                var f = $"{k / g}/{d / g}";
                return whole != 0 ? $"{(long)whole}-{f}" : f;
            }
        }
        return N(v);
    }

    private static int Gcd(int a, int b) => b != 0 ? Gcd(b, a % b) : a;

    private static ProfileSize IsoSquare(double B, double t)
    {
        var (ro, ri) = En10219Radii(t);
        return new ProfileSize { Id = $"{N(B)}x{N(B)}x{N(t)}", Label = $"{N(B)} x {N(B)} x {N(t)}", Desc = $"SQ TUBE {N(B)} x {N(B)} x {N(t)}", Dims = new ProfileDims { B = B, H = B, T = t, ro = ro, ri = ri } };
    }

    private static ProfileSize IsoRect(double H, double B, double t)
    {
        var (ro, ri) = En10219Radii(t);
        return new ProfileSize { Id = $"{N(H)}x{N(B)}x{N(t)}", Label = $"{N(H)} x {N(B)} x {N(t)}", Desc = $"RECT TUBE {N(H)} x {N(B)} x {N(t)}", Dims = new ProfileDims { B = B, H = H, T = t, ro = ro, ri = ri } };
    }

    private static ProfileSize IsoPipe(double D, double t)
        => new() { Id = $"{N(D)}x{N(t)}", Label = $"{N(D)} x {N(t)}", Desc = $"PIPE {N(D)} x {N(t)}", Dims = new ProfileDims { D = D, T = t } };

    private static ProfileSize IsoAngle(double b, double t, double r1, double r2)
        => new() { Id = $"{N(b)}x{N(b)}x{N(t)}", Label = $"{N(b)} x {N(b)} x {N(t)}", Desc = $"L {N(b)} x {N(b)} x {N(t)}", Dims = new ProfileDims { h = b, b = b, T = t, r = r1, r2 = r2 } };

    private static ProfileSize Upe(double h, double b, double tw, double tf, double r)
        => new() { Id = $"UPE{N(h)}", Label = $"UPE {N(h)}", Desc = $"UPE {N(h)}", Dims = new ProfileDims { h = h, b = b, tw = tw, tf = tf, r = r } };

    private static ProfileSize Ibeam(string name, double h, double b, double tw, double tf, double r)
        => new() { Id = name.Replace(" ", ""), Label = name, Desc = name, Dims = new ProfileDims { h = h, b = b, tw = tw, tf = tf, r = r } };

    private static ProfileSize IsoFlat(double b, double t)
        => new() { Id = $"{N(b)}x{N(t)}", Label = $"{N(b)} x {N(t)}", Desc = $"FLAT BAR {N(b)} x {N(t)}", Dims = new ProfileDims { B = b, H = t } };

    private static ProfileSize IsoRound(double D)
        => new() { Id = N(D), Label = $"Ø {N(D)}", Desc = $"ROUND BAR Ø {N(D)}", Dims = new ProfileDims { D = D } };

    private static ProfileSize HssSquare(double B, double t)
    {
        var s = $"{Frac(B)} x {Frac(B)} x {Frac(t)}";
        return new ProfileSize { Id = s.Replace(" ", ""), Label = s, Desc = $"HSS {s}", Dims = new ProfileDims { B = B * IN, H = B * IN, T = t * IN, ro = 2 * t * IN, ri = t * IN } };
    }

    private static ProfileSize HssRect(double H, double B, double t)
    {
        var s = $"{Frac(H)} x {Frac(B)} x {Frac(t)}";
        return new ProfileSize { Id = s.Replace(" ", ""), Label = s, Desc = $"HSS {s}", Dims = new ProfileDims { B = B * IN, H = H * IN, T = t * IN, ro = 2 * t * IN, ri = t * IN } };
    }

    private static ProfileSize StdPipe(string nps, double D, double t)
        => new() { Id = nps.Replace(" ", ""), Label = $"{nps} STD ({N(D)} x {N(t)} in)", Desc = $"PIPE {nps} STD", Dims = new ProfileDims { D = D * IN, T = t * IN } };

    private static ProfileSize AnsiAngle(double a, double b, double t)
    {
        var s = $"{Frac(a)} x {Frac(b)} x {Frac(t)}";
        return new ProfileSize { Id = s.Replace(" ", ""), Label = s, Desc = $"L {s}", Dims = new ProfileDims { h = a * IN, b = b * IN, T = t * IN, r = 0, r2 = 0 } };
    }

    private static ProfileSize CChannel(string name, double d, double bf, double tw, double tf)
        => new() { Id = name.Replace(" ", ""), Label = name, Desc = name, Dims = new ProfileDims { h = d * IN, b = bf * IN, tw = tw * IN, tf = tf * IN, r = 0, Slope = 1.0 / 6 } };

    private static ProfileSize WShape(string name, double d, double bf, double tw, double tf, double kdes)
        => new() { Id = name.Replace(" ", ""), Label = name, Desc = name, Dims = new ProfileDims { h = d * IN, b = bf * IN, tw = tw * IN, tf = tf * IN, r = (kdes - tf) * IN } };

    private static ProfileSize AnsiFlat(double b, double t)
    {
        var s = $"{Frac(b)} x {Frac(t)}";
        return new ProfileSize { Id = s.Replace(" ", ""), Label = s, Desc = $"FLAT BAR {s}", Dims = new ProfileDims { B = b * IN, H = t * IN } };
    }

    private static ProfileSize AnsiRound(double D)
        => new() { Id = Frac(D), Label = $"Ø {Frac(D)}", Desc = $"ROUND BAR Ø {Frac(D)}", Dims = new ProfileDims { D = D * IN } };

    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, List<ProfileSize>>> PROFILE_LIBRARY =
        new Dictionary<string, IReadOnlyDictionary<string, List<ProfileSize>>>
        {
            ["iso"] = new Dictionary<string, List<ProfileSize>>
            {
                ["squareTube"] = new (double, double)[]
                {
                    (20, 2), (25, 2), (30, 2), (30, 3), (40, 2), (40, 3), (40, 4), (50, 3), (50, 4), (50, 5), (60, 3), (60, 4), (60, 5),
                    (80, 4), (80, 5), (80, 6), (100, 4), (100, 5), (100, 6), (100, 8), (120, 6), (150, 6), (150, 8),
                }.Select(a => IsoSquare(a.Item1, a.Item2)).ToList(),
                ["rectTube"] = new (double, double, double)[]
                {
                    (40, 20, 2), (50, 30, 3), (60, 40, 3), (60, 40, 4), (80, 40, 3), (80, 40, 4), (100, 50, 4), (100, 50, 5), (100, 60, 4),
                    (120, 60, 5), (120, 80, 5), (150, 100, 6), (200, 100, 6),
                }.Select(a => IsoRect(a.Item1, a.Item2, a.Item3)).ToList(),
                ["pipe"] = new (double, double)[]
                {
                    (21.3, 2), (26.9, 2), (33.7, 2.6), (42.4, 2.6), (48.3, 3.2), (60.3, 3.2), (76.1, 3.2), (88.9, 3.2), (88.9, 4),
                    (114.3, 3.6), (114.3, 5), (139.7, 5), (168.3, 5),
                }.Select(a => IsoPipe(a.Item1, a.Item2)).ToList(),
                ["angle"] = new (double, double, double, double)[]
                {
                    (20, 3, 3.5, 2), (25, 3, 3.5, 2), (30, 3, 5, 2.5), (40, 4, 6, 3), (40, 5, 6, 3), (50, 5, 7, 3.5), (50, 6, 7, 3.5),
                    (60, 6, 8, 4), (70, 7, 9, 4.5), (80, 8, 10, 5), (100, 10, 12, 6),
                }.Select(a => IsoAngle(a.Item1, a.Item2, a.Item3, a.Item4)).ToList(),
                ["channel"] = new List<ProfileSize>
                {
                    Upe(80, 50, 4, 7, 10), Upe(100, 55, 4.5, 7.5, 10), Upe(120, 60, 5, 8, 12), Upe(140, 65, 5, 9, 12),
                    Upe(160, 70, 5.5, 9.5, 12), Upe(180, 75, 5.5, 10.5, 12), Upe(200, 80, 6, 11, 13),
                },
                ["beam"] = new List<ProfileSize>
                {
                    Ibeam("IPE 80", 80, 46, 3.8, 5.2, 5), Ibeam("IPE 100", 100, 55, 4.1, 5.7, 7), Ibeam("IPE 120", 120, 64, 4.4, 6.3, 7),
                    Ibeam("IPE 140", 140, 73, 4.7, 6.9, 7), Ibeam("IPE 160", 160, 82, 5, 7.4, 9), Ibeam("IPE 180", 180, 91, 5.3, 8, 9),
                    Ibeam("IPE 200", 200, 100, 5.6, 8.5, 12), Ibeam("IPE 240", 240, 120, 6.2, 9.8, 15), Ibeam("IPE 300", 300, 150, 7.1, 10.7, 15),
                    Ibeam("HEA 100", 96, 100, 5, 8, 12), Ibeam("HEA 120", 114, 120, 5, 8, 12), Ibeam("HEA 140", 133, 140, 5.5, 8.5, 12),
                    Ibeam("HEA 160", 152, 160, 6, 9, 15), Ibeam("HEA 200", 190, 200, 6.5, 10, 18),
                },
                ["flatBar"] = new (double, double)[]
                {
                    (20, 3), (20, 5), (25, 5), (30, 5), (40, 5), (40, 8), (50, 5), (50, 10), (60, 8), (80, 10), (100, 10),
                }.Select(a => IsoFlat(a.Item1, a.Item2)).ToList(),
                ["roundBar"] = new double[] { 6, 8, 10, 12, 16, 20, 25, 30, 40, 50 }.Select(IsoRound).ToList(),
            },
            ["ansi"] = new Dictionary<string, List<ProfileSize>>
            {
                ["squareTube"] = new (double, double)[]
                {
                    (1.5, 1.0 / 8), (2, 1.0 / 8), (2, 3.0 / 16), (2, 1.0 / 4), (2.5, 3.0 / 16), (3, 3.0 / 16), (3, 1.0 / 4), (4, 1.0 / 4), (4, 3.0 / 8),
                    (5, 1.0 / 4), (6, 1.0 / 4), (6, 3.0 / 8),
                }.Select(a => HssSquare(a.Item1, a.Item2)).ToList(),
                ["rectTube"] = new (double, double, double)[]
                {
                    (2, 1, 1.0 / 8), (3, 2, 3.0 / 16), (3, 2, 1.0 / 4), (4, 2, 1.0 / 4), (4, 3, 1.0 / 4), (6, 2, 1.0 / 4), (6, 3, 1.0 / 4), (6, 4, 1.0 / 4), (8, 4, 1.0 / 4),
                }.Select(a => HssRect(a.Item1, a.Item2, a.Item3)).ToList(),
                ["pipe"] = new List<ProfileSize>
                {
                    StdPipe("1/2", 0.84, 0.109), StdPipe("3/4", 1.05, 0.113), StdPipe("1", 1.315, 0.133), StdPipe("1-1/4", 1.66, 0.14),
                    StdPipe("1-1/2", 1.9, 0.145), StdPipe("2", 2.375, 0.154), StdPipe("2-1/2", 2.875, 0.203), StdPipe("3", 3.5, 0.216),
                    StdPipe("4", 4.5, 0.237), StdPipe("6", 6.625, 0.28),
                },
                ["angle"] = new (double, double, double)[]
                {
                    (1, 1, 1.0 / 8), (1.5, 1.5, 3.0 / 16), (2, 2, 1.0 / 4), (2.5, 2.5, 1.0 / 4), (3, 3, 1.0 / 4), (3, 3, 3.0 / 8), (4, 4, 3.0 / 8), (4, 4, 1.0 / 2),
                    (3, 2, 1.0 / 4), (4, 3, 3.0 / 8),
                }.Select(a => AnsiAngle(a.Item1, a.Item2, a.Item3)).ToList(),
                ["channel"] = new List<ProfileSize>
                {
                    CChannel("C 3 x 4.1", 3, 1.41, 0.17, 0.273), CChannel("C 4 x 5.4", 4, 1.58, 0.184, 0.296), CChannel("C 5 x 6.7", 5, 1.75, 0.19, 0.32),
                    CChannel("C 6 x 8.2", 6, 1.92, 0.2, 0.343), CChannel("C 8 x 11.5", 8, 2.26, 0.22, 0.39), CChannel("C 10 x 15.3", 10, 2.6, 0.24, 0.436),
                    CChannel("C 12 x 20.7", 12, 2.94, 0.282, 0.501),
                },
                ["beam"] = new List<ProfileSize>
                {
                    WShape("W 4 x 13", 4.16, 4.06, 0.28, 0.345, 0.595), WShape("W 6 x 9", 5.9, 3.94, 0.17, 0.215, 0.465),
                    WShape("W 6 x 15", 5.99, 5.99, 0.23, 0.26, 0.51), WShape("W 8 x 10", 7.89, 3.94, 0.17, 0.205, 0.505),
                    WShape("W 8 x 18", 8.14, 5.25, 0.23, 0.33, 0.63), WShape("W 10 x 12", 9.87, 3.96, 0.19, 0.21, 0.51),
                    WShape("W 12 x 14", 11.9, 3.97, 0.2, 0.225, 0.525),
                },
                ["flatBar"] = new (double, double)[]
                {
                    (1, 1.0 / 8), (1, 1.0 / 4), (1.5, 1.0 / 4), (2, 1.0 / 4), (2, 3.0 / 8), (3, 1.0 / 4), (3, 3.0 / 8), (4, 1.0 / 2),
                }.Select(a => AnsiFlat(a.Item1, a.Item2)).ToList(),
                ["roundBar"] = new double[] { 0.25, 0.375, 0.5, 0.625, 0.75, 1, 1.25, 1.5, 2 }.Select(AnsiRound).ToList(),
            },
        };

    public static List<ProfileSize> ProfileSizes(string standard, string type)
    {
        // Own keys only: a damaged file's "constructor" or "toString" is no profile.
        if (!PROFILE_LIBRARY.TryGetValue(standard, out var byType) || !byType.TryGetValue(type, out var list)) return new();
        return list;
    }

    public static ProfileSize? FindProfile(string standard, string type, string size)
        => ProfileSizes(standard, type).FirstOrDefault(s => s.Id == size);

    /// <summary>Whether a profile type is a closed hollow section (end caps go on these).</summary>
    public static bool IsHollow(string type) => type == "squareTube" || type == "rectTube" || type == "pipe";

    // ---------- outline generation ----------

    private static PLineSeg L(double ax, double ay, double bx, double by) => new() { A = new Vec2(ax, ay), B = new Vec2(bx, by) };
    private static PLineSeg L(Vec2 a, Vec2 b) => new() { A = a, B = b };
    private static PArcSeg Arc(double cx, double cy, double r, double a0, double a1) => new() { C = new Vec2(cx, cy), R = r, A0 = a0, A1 = a1 };
    private static PArcSeg Arc(Vec2 c, double r, double a0, double a1) => new() { C = c, R = r, A0 = a0, A1 = a1 };

    /// <summary>A loop through corner points, rounding the corners with the given radii (positive: convex, CCW loop).</summary>
    private static List<PSeg> RoundedRect(double w, double h, double r)
    {
        var x = w / 2;
        var y = h / 2;
        if (r <= 1e-9)
            return new List<PSeg> { L(-x, -y, x, -y), L(x, -y, x, y), L(x, y, -x, y), L(-x, y, -x, -y) };
        r = Math.Min(r, Math.Min(x, y));
        var output = new List<PSeg>();
        void Full(Vec2 a, Vec2 b) { if (Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)) > 1e-9) output.Add(L(a, b)); }
        Full(new Vec2(-x + r, -y), new Vec2(x - r, -y));
        output.Add(Arc(x - r, -y + r, r, -D90, 0));
        Full(new Vec2(x, -y + r), new Vec2(x, y - r));
        output.Add(Arc(x - r, y - r, r, 0, D90));
        Full(new Vec2(x - r, y), new Vec2(-x + r, y));
        output.Add(Arc(-x + r, y - r, r, D90, Math.PI));
        Full(new Vec2(-x, y - r), new Vec2(-x, -y + r));
        output.Add(Arc(-x + r, -y + r, r, Math.PI, 3 * D90));
        return output;
    }

    public static List<PSeg> ReverseLoop(List<PSeg> loop)
    {
        var output = new List<PSeg>();
        for (var i = loop.Count - 1; i >= 0; i--)
        {
            var s = loop[i];
            output.Add(s is PLineSeg l ? L(l.B, l.A) : Arc(((PArcSeg)s).C, ((PArcSeg)s).R, ((PArcSeg)s).A1, ((PArcSeg)s).A0));
        }
        return output;
    }

    private static List<PSeg> CircleLoop(double r) => new() { Arc(0, 0, r, 0, 2 * Math.PI) };

    /// <summary>Outer (and, for hollow sections, inner) outline of a profile, in its own coordinates.</summary>
    public static ProfileShape ProfileShapeOf(string type, ProfileDims d)
    {
        switch (type)
        {
            case "squareTube":
            case "rectTube":
                {
                    var B = d.B ?? 0; var H = d.H ?? 0; var t = d.T ?? 0; var ro = d.ro ?? 0; var ri = d.ri ?? 0;
                    return new ProfileShape { Outer = RoundedRect(B, H, ro), Holes = new() { ReverseLoop(RoundedRect(B - 2 * t, H - 2 * t, ri)) } };
                }
            case "pipe":
                {
                    var D = d.D ?? 0; var t = d.T ?? 0;
                    return new ProfileShape { Outer = CircleLoop(D / 2), Holes = new() { ReverseLoop(CircleLoop(D / 2 - t)) } };
                }
            case "roundBar":
                return new ProfileShape { Outer = CircleLoop((d.D ?? 0) / 2), Holes = new() };
            case "flatBar":
                return new ProfileShape { Outer = RoundedRect(d.B ?? 0, d.H ?? 0, 0), Holes = new() };
            case "angle":
                {
                    // Heel at the origin, legs along +x (width b) and +y (height h).
                    var h = d.h ?? 0; var b = d.b ?? 0; var t = d.T ?? 0; var r = d.r ?? 0; var r2 = d.r2 ?? 0;
                    var o = new List<PSeg> { L(0, 0, b, 0) };
                    if (r2 > 0) { o.Add(L(b, 0, b, t - r2)); o.Add(Arc(b - r2, t - r2, r2, 0, D90)); }
                    else o.Add(L(b, 0, b, t));
                    o.Add(L(r2 > 0 ? b - r2 : b, t, t + r, t));
                    if (r > 0) o.Add(Arc(t + r, t + r, r, 3 * D90, Math.PI));
                    o.Add(L(t, t + r, t, r2 > 0 ? h - r2 : h));
                    if (r2 > 0) o.Add(Arc(t - r2, h - r2, r2, 0, D90));
                    o.Add(L(r2 > 0 ? t - r2 : t, h, 0, h));
                    o.Add(L(0, h, 0, 0));
                    return new ProfileShape { Outer = o, Holes = new() };
                }
            case "channel":
                {
                    // Web along the y axis at x 0..tw, flanges toward +x; depth h centred on y = 0.
                    var h = d.h ?? 0; var b = d.b ?? 0; var tw = d.tw ?? 0; var tf = d.tf ?? 0; var r = d.r ?? 0; var slope = d.Slope ?? 0;
                    var y = h / 2;
                    if (slope > 0)
                    {
                        // Flange thickness tf is at the middle of the flange's inner face.
                        var run = (b - tw) / 2;
                        var toe = tf - run * slope;
                        var root = tf + run * slope;
                        var pts = new Vec2[] { new(0, -y), new(b, -y), new(b, -y + toe), new(tw, -y + root), new(tw, y - root), new(b, y - toe), new(b, y), new(0, y) };
                        var outer = new List<PSeg>();
                        for (var i = 0; i < pts.Length; i++) outer.Add(L(pts[i], pts[(i + 1) % pts.Length]));
                        return new ProfileShape { Outer = outer, Holes = new() };
                    }
                    var c = new List<PSeg> { L(0, -y, b, -y), L(b, -y, b, -y + tf), L(b, -y + tf, tw + r, -y + tf) };
                    if (r > 0) c.Add(Arc(tw + r, -y + tf + r, r, 3 * D90, Math.PI));
                    c.Add(L(tw, -y + tf + r, tw, y - tf - r));
                    if (r > 0) c.Add(Arc(tw + r, y - tf - r, r, Math.PI, D90));
                    c.Add(L(tw + r, y - tf, b, y - tf));
                    c.Add(L(b, y - tf, b, y));
                    c.Add(L(b, y, 0, y));
                    c.Add(L(0, y, 0, -y));
                    return new ProfileShape { Outer = c, Holes = new() };
                }
            case "beam":
                {
                    // Symmetric I section centred on the origin.
                    var h = d.h ?? 0; var b = d.b ?? 0; var tw = d.tw ?? 0; var tf = d.tf ?? 0; var r = d.r ?? 0;
                    var x = b / 2; var y = h / 2; var w = tw / 2;
                    var o = new List<PSeg> { L(-x, -y, x, -y), L(x, -y, x, -y + tf), L(x, -y + tf, w + r, -y + tf) };
                    if (r > 0) o.Add(Arc(w + r, -y + tf + r, r, 3 * D90, Math.PI));
                    o.Add(L(w, -y + tf + r, w, y - tf - r));
                    if (r > 0) o.Add(Arc(w + r, y - tf - r, r, Math.PI, D90));
                    o.Add(L(w + r, y - tf, x, y - tf));
                    o.Add(L(x, y - tf, x, y));
                    o.Add(L(x, y, -x, y));
                    o.Add(L(-x, y, -x, y - tf));
                    o.Add(L(-x, y - tf, -w - r, y - tf));
                    if (r > 0) o.Add(Arc(-w - r, y - tf - r, r, D90, 0));
                    o.Add(L(-w, y - tf - r, -w, -y + tf + r));
                    if (r > 0) o.Add(Arc(-w - r, -y + tf + r, r, 0, -D90));
                    o.Add(L(-w - r, -y + tf, -x, -y + tf));
                    o.Add(L(-x, -y + tf, -x, -y));
                    return new ProfileShape { Outer = o, Holes = new() };
                }
            default:
                return new ProfileShape { Outer = new(), Holes = new() };
        }
    }

    // ---------- section properties ----------

    private static (double A, double Mx, double My) SegMoments(PSeg s)
    {
        if (s is PLineSeg l)
        {
            var x0 = l.A.X; var y0 = l.A.Y; var x1 = l.B.X; var y1 = l.B.Y;
            // The same integrands as the arcs below (the usual polygon formula uses
            // another form, which only agrees for whole polygons).
            return ((x0 * y1 - x1 * y0) / 2, ((y1 - y0) * (x0 * x0 + x0 * x1 + x1 * x1)) / 6, (-(x1 - x0) * (y0 * y0 + y0 * y1 + y1 * y1)) / 6);
        }
        var a2 = (PArcSeg)s;
        var cx = a2.C.X; var cy = a2.C.Y; var r = a2.R; var a0 = a2.A0; var a1 = a2.A1;
        var s0 = Math.Sin(a0); var s1 = Math.Sin(a1); var c0 = Math.Cos(a0); var c1 = Math.Cos(a1);
        // A = 1/2 ∮ x dy - y dx
        var a = (r * r * (a1 - a0) + r * (cx * (s1 - s0) - cy * (c1 - c0))) / 2;
        // ∬ x dA = 1/2 ∮ x² dy, with x = cx + r cos θ, dy = r cos θ dθ.
        var ic = s1 - s0;
        var ic2 = (a1 - a0) / 2 + (s1 * c1 - s0 * c0) / 2;
        var ic3 = (s1 - s1 * s1 * s1 / 3) - (s0 - s0 * s0 * s0 / 3);
        var mx = (cx * cx * r * ic + 2 * cx * r * r * ic2 + r * r * r * ic3) / 2;
        // ∬ y dA = -1/2 ∮ y² dx, with y = cy + r sin θ, dx = -r sin θ dθ.
        var is1 = -(c1 - c0);
        var is2 = (a1 - a0) / 2 - (s1 * c1 - s0 * c0) / 2;
        var is3 = (-c1 + c1 * c1 * c1 / 3) - (-c0 + c0 * c0 * c0 / 3);
        var my = (cy * cy * r * is1 + 2 * cy * r * r * is2 + r * r * r * is3) / 2;
        return (a, mx, my);
    }

    /// <summary>Area and centroid of a profile (holes subtract).</summary>
    public static (double Area, Vec2 Centroid) SectionProps(ProfileShape shape)
    {
        double a = 0, mx = 0, my = 0;
        var loops = new List<List<PSeg>> { shape.Outer };
        loops.AddRange(shape.Holes);
        foreach (var loop in loops)
        {
            foreach (var s in loop)
            {
                var m = SegMoments(s);
                a += m.A; mx += m.Mx; my += m.My;
            }
        }
        return (a, a != 0 ? new Vec2(mx / a, my / a) : Vec2.Zero);
    }

    /// <summary>Largest value of g·p over the outline (exact: line ends and arc extremes).</summary>
    public static double OutlineMax(List<PSeg> loop, double gx, double gy)
    {
        var best = double.NegativeInfinity;
        foreach (var s in loop)
        {
            if (s is PLineSeg l)
            {
                best = Math.Max(best, Math.Max(gx * l.A.X + gy * l.A.Y, gx * l.B.X + gy * l.B.Y));
                continue;
            }
            var a = (PArcSeg)s;
            double At(double t) => gx * (a.C.X + a.R * Math.Cos(t)) + gy * (a.C.Y + a.R * Math.Sin(t));
            best = Math.Max(best, Math.Max(At(a.A0), At(a.A1)));
            var gl = Math.Sqrt(gx * gx + gy * gy);
            if (gl > 0)
            {
                // The arc's point facing g, if the arc passes it.
                var th = Math.Atan2(gy, gx);
                var lo = Math.Min(a.A0, a.A1);
                var hi = Math.Max(a.A0, a.A1);
                var k = Math.Ceiling((lo - th) / (2 * Math.PI));
                if (th + k * 2 * Math.PI <= hi + 1e-12) best = Math.Max(best, gx * a.C.X + gy * a.C.Y + a.R * gl);
            }
        }
        return best;
    }

    /// <summary>Points along the outline (line ends and arcs every few degrees).</summary>
    public static List<Vec2> OutlinePoints(List<PSeg> loop, double stepDeg = 3)
    {
        var output = new List<Vec2>();
        foreach (var s in loop)
        {
            if (s is PLineSeg l) { output.Add(l.A); output.Add(l.B); continue; }
            var a = (PArcSeg)s;
            var k = Math.Max(2, Math.Ceiling(Math.Abs(a.A1 - a.A0) / (stepDeg * Math.PI / 180)));
            for (var i = 0; i <= k; i++)
            {
                var t = a.A0 + (a.A1 - a.A0) * i / k;
                output.Add(new Vec2(a.C.X + a.R * Math.Cos(t), a.C.Y + a.R * Math.Sin(t)));
            }
        }
        return output;
    }

    /// <summary>Bounding box of an outline.</summary>
    public static (Vec2 Min, Vec2 Max) OutlineBox(List<PSeg> loop)
    {
        var min = new Vec2(-OutlineMax(loop, -1, 0), -OutlineMax(loop, 0, -1));
        var max = new Vec2(OutlineMax(loop, 1, 0), OutlineMax(loop, 0, 1));
        return (min, max);
    }

    // ---------- placement ----------

    public static readonly (string Value, string Label)[] PIERCE_POINTS =
    {
        ("centroid", "Centroid"), ("center", "Center of bounding box"), ("tl", "Top left corner"), ("tc", "Top edge center"),
        ("tr", "Top right corner"), ("ml", "Left edge center"), ("mr", "Right edge center"), ("bl", "Bottom left corner"),
        ("bc", "Bottom edge center"), ("br", "Bottom right corner"),
    };

    /// <summary>Where a pierce point is on a profile (in the profile's own coordinates).</summary>
    public static Vec2 PiercePointOf(ProfileShape shape, string p)
    {
        if (p == "centroid") return SectionProps(shape).Centroid;
        var (min, max) = OutlineBox(shape.Outer);
        var cx = (min.X + max.X) / 2;
        var cy = (min.Y + max.Y) / 2;
        var px = p.Length > 1 && p[1] == 'l' ? min.X : p.Length > 1 && p[1] == 'r' ? max.X : cx;
        var py = p[0] == 't' ? max.Y : p[0] == 'b' ? min.Y : cy;
        return p == "center" ? new Vec2(cx, cy) : new Vec2(px, py);
    }

    /// <summary>
    /// The profile moved so its pierce point is at the origin (where the sketch
    /// segment runs), mirrored about its vertical axis and turned. Loops keep
    /// their orientation (outer counter-clockwise).
    /// </summary>
    public static ProfileShape PlaceProfile(ProfileShape shape, string pierce, double rotation, bool mirror)
        => PlaceWith(shape, PiercePointOf(shape, pierce), rotation, mirror);

    /// <summary>Like placeProfile, with the pierce point given (an end cap is placed by its member's profile).</summary>
    public static ProfileShape PlaceWith(ProfileShape shape, Vec2 pp, double rotation, bool mirror)
    {
        var a = rotation * Math.PI / 180;
        var ca = Math.Cos(a); var sa = Math.Sin(a);
        var m = mirror ? -1 : 1;
        Vec2 Tp(Vec2 p)
        {
            var x = (p.X - pp.X) * m;
            var y = p.Y - pp.Y;
            return new Vec2(x * ca - y * sa, x * sa + y * ca);
        }
        double Ta(double t) => (mirror ? Math.PI - t : t) + a;
        List<PSeg> Map(List<PSeg> loop)
        {
            var output = new List<PSeg>();
            foreach (var s in loop)
                output.Add(s is PLineSeg l ? L(Tp(l.A), Tp(l.B)) : Arc(Tp(((PArcSeg)s).C), ((PArcSeg)s).R, Ta(((PArcSeg)s).A0), Ta(((PArcSeg)s).A1)));
            // A mirror reverses the direction the loop runs.
            return mirror ? ReverseLoop(output) : output;
        }
        return new ProfileShape { Outer = Map(shape.Outer), Holes = shape.Holes.Select(Map).ToList() };
    }
}
