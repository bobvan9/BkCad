// SVG icon renderer for the chrome. The markup subset is the one the
// reference icon sets use (paths, circles, rects, ellipses, lines,
// polylines and polygons on a 24 x 24 grid).

using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BkCad.App.Chrome;

internal sealed class SvgShape
{
    public GraphicsPath Path = new() { FillMode = FillMode.Winding };
    public bool Fill;
    public bool Stroke = true;
    public float FillOpacity = 1;
    public float StrokeOpacity = 1;
    public float Opacity = 1;
    public float? StrokeWidth;
    public float[]? Dash;
}

internal sealed record SvgIconPalette(Color Blue, Color Teal, Color Amber, Color Violet, Color Rose, Color Green)
{
    public Color? Resolve(char tone) => tone switch
    {
        'b' => Blue,
        't' => Teal,
        'a' => Amber,
        'v' => Violet,
        'r' => Rose,
        'g' => Green,
        _ => null,
    };

    public SvgIconPalette Dim(Color bg, float amount) => new(
        ChromeStyle.Mixed(Blue, bg, amount),
        ChromeStyle.Mixed(Teal, bg, amount),
        ChromeStyle.Mixed(Amber, bg, amount),
        ChromeStyle.Mixed(Violet, bg, amount),
        ChromeStyle.Mixed(Rose, bg, amount),
        ChromeStyle.Mixed(Green, bg, amount));
}

internal static partial class SvgIcons
{
    private static readonly Dictionary<string, (List<SvgShape> Shapes, float Width, float ViewBox)> Cache = new();
    private static readonly Regex Tag = new(@"<(\w+)([^>]*)/?>", RegexOptions.Compiled);
    private static readonly Regex Attr = new(@"([a-zA-Z][a-zA-Z0-9-]*)=""([^""]*)""", RegexOptions.Compiled);
    private static readonly Regex Tokens = new(@"[AaCcHhLlMmQqSsTtVvZz]|[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?", RegexOptions.Compiled);

    public static bool Has(string name) =>
        IconsData.Lucide.ContainsKey(name) || IconsData.Cad.ContainsKey(name)
            || AppIcons.TryGet(name, out _);

    public static void Draw(UiGraphics g, string name, RectangleF box, Color color,
        SvgIconPalette? palette = null, string? tones = null, float strokeScale = 1f)
    {
        var (shapes, width, viewBox) = Get(name);
        if (shapes.Count == 0) return;
        var state = g.Save();
        g.TranslateTransform(box.X, box.Y);
        g.ScaleTransform(box.Width / viewBox, box.Height / viewBox);
        for (var i = 0; i < shapes.Count; i++)
        {
            var s = shapes[i];
            var ink = color;
            if (palette != null && tones != null && i < tones.Length && palette.Resolve(tones[i]) is { } tone)
                ink = tone;
            var opacity = s.Opacity;
            if (s.Fill && s.FillOpacity > 0)
            {
                using var brush = new SolidBrush(WithAlpha(ink, opacity * s.FillOpacity));
                g.FillPath(brush, s.Path);
            }
            if (s.Stroke && s.StrokeOpacity > 0)
            {
                var sw = (s.StrokeWidth ?? width) * strokeScale;
                using var pen = new Pen(WithAlpha(ink, opacity * s.StrokeOpacity), sw)
                {
                    LineJoin = LineJoin.Round,
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                };
                if (s.Dash is { Length: > 0 } dash && dash.Any(d => d > 0))
                {
                    try
                    {
                        pen.DashStyle = DashStyle.Custom;
                        pen.DashPattern = dash.Select(d => Math.Max(d, 0.01f) / sw).ToArray();
                    }
                    catch (ArgumentException ex)
                    {
                        AppLog.Warn("SVG icon dash pattern is invalid; stroke is drawn solid.", ex);
                        pen.DashStyle = DashStyle.Solid;
                    }
                }
                g.DrawPath(pen, s.Path);
            }
        }
        g.Restore(state);
    }

    private static Color WithAlpha(Color c, float f) =>
        Color.FromArgb((int)Math.Round(c.A * Math.Clamp(f, 0f, 1f)), c.R, c.G, c.B);

    private static (List<SvgShape>, float, float) Get(string name)
    {
        if (Cache.TryGetValue(name, out var hit)) return hit;
        string markup;
        var width = 2f;
        var viewBox = 24f;
        if (name.StartsWith("rel:", StringComparison.Ordinal))
        {
            // Relation glyphs (RELATION_GLYPHS) draw on a 16px grid with 1.4px strokes.
            viewBox = 16f;
            width = 1.4f;
            if (!AppIcons.TryGet(name, out markup)) markup = "M12 7v10M7 12h10";
        }
        else if (!IconsData.Lucide.TryGetValue(name, out markup))
        {
            width = 1.6f;
            if (IconsData.Cad.TryGetValue(name, out markup))
            {
                // CAD glyphs draw at 24px with 1.6px strokes.
            }
            else if (AppIcons.TryGet(name, out markup))
            {
                width = 2f;
            }
            else
            {
                markup = "M12 7v10M7 12h10";
            }
        }
        var shapes = Parse(markup);
        var entry = (shapes, width, viewBox);
        Cache[name] = entry;
        return entry;
    }

    private static List<SvgShape> Parse(string markup)
    {
        var list = new List<SvgShape>();
        foreach (Match m in Tag.Matches(markup))
        {
            var tag = m.Groups[1].Value;
            var attrs = new Dictionary<string, string>();
            foreach (Match a in Attr.Matches(m.Groups[2].Value)) attrs[a.Groups[1].Value] = a.Groups[2].Value;
            if (tag is not ("path" or "circle" or "rect" or "ellipse" or "line" or "polyline" or "polygon")) continue;
            var shape = new SvgShape
            {
                Fill = attrs.GetValueOrDefault("fill") == "currentColor",
                Stroke = attrs.GetValueOrDefault("stroke", "currentColor") != "none",
                Opacity = F(attrs, "opacity", 1),
                FillOpacity = F(attrs, "fill-opacity", 1),
                StrokeOpacity = F(attrs, "stroke-opacity", 1),
                StrokeWidth = attrs.TryGetValue("stroke-width", out var sw) ? ParseFloat(sw) : null,
                Dash = attrs.TryGetValue("stroke-dasharray", out var da)
                    ? da.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(ParseFloat).ToArray()
                    : null,
            };
            var p = shape.Path;
            switch (tag)
            {
                case "path":
                    ParsePath(attrs.GetValueOrDefault("d", ""), p);
                    break;
                case "circle":
                {
                    var r = F(attrs, "r", 0);
                    var x = F(attrs, "cx", 0) - r;
                    var y = F(attrs, "cy", 0) - r;
                    if (r > 0) p.AddEllipse(x, y, r * 2, r * 2);
                    break;
                }
                case "ellipse":
                {
                    var rx = F(attrs, "rx", 0);
                    var ry = F(attrs, "ry", 0);
                    var x = F(attrs, "cx", 0) - rx;
                    var y = F(attrs, "cy", 0) - ry;
                    if (rx > 0 && ry > 0) p.AddEllipse(x, y, rx * 2, ry * 2);
                    break;
                }
                case "rect":
                {
                    var x = F(attrs, "x", 0);
                    var y = F(attrs, "y", 0);
                    var w = F(attrs, "width", 0);
                    var hgt = F(attrs, "height", 0);
                    var rx = F(attrs, "rx", 0);
                    if (w <= 0 || hgt <= 0) break;
                    if (rx > 0) p.AddPath(RoundedRect(x, y, w, hgt, Math.Min(rx, Math.Min(w, hgt) / 2)), false);
                    else p.AddRectangle(new RectangleF(x, y, w, hgt));
                    break;
                }
                case "line":
                    p.AddLine(F(attrs, "x1", 0), F(attrs, "y1", 0), F(attrs, "x2", 0), F(attrs, "y2", 0));
                    break;
                case "polyline":
                case "polygon":
                {
                    var pts = ParsePoints(attrs.GetValueOrDefault("points", ""));
                    if (pts.Length >= 2)
                    {
                        p.AddLines(pts);
                        if (tag == "polygon") p.CloseFigure();
                    }
                    break;
                }
            }
            list.Add(shape);
        }
        return list;
    }

    private static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
    {
        var path = new GraphicsPath();
        var d = r * 2;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static PointF[] ParsePoints(string s)
    {
        var nums = Tokens.Matches(s).Select(m => ParseFloat(m.Value)).ToArray();
        var pts = new PointF[nums.Length / 2];
        for (var i = 0; i < pts.Length; i++) pts[i] = new PointF(nums[i * 2], nums[i * 2 + 1]);
        return pts;
    }

    private static float F(Dictionary<string, string> a, string key, float fallback) =>
        a.TryGetValue(key, out var s) ? ParseFloat(s) : fallback;

    private static float ParseFloat(string s) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0f;

    private static void ParsePath(string d, GraphicsPath p)
    {
        var t = Tokens.Matches(d);
        var i = 0;
        char cmd = 'M';
        float cx = 0, cy = 0, sx = 0, sy = 0, pcx = 0, pcy = 0, qcx = 0, qcy = 0;
        var lastCurve = '\0';
        var start = true;

        float Next() => ParseFloat(t[i++].Value);
        bool Abs() => char.IsUpper(cmd);
        void Begin()
        {
            if (!start) return;
            p.StartFigure();
            start = false;
        }
        float X(float v) => Abs() ? v : cx + v;
        float Y(float v) => Abs() ? v : cy + v;

        while (i < t.Count)
        {
            var tok = t[i].Value;
            if (tok.Length == 1 && char.IsLetter(tok[0]) && tok[0] is not 'e' and not 'E')
            {
                cmd = tok[0];
                i++;
                if (cmd is 'Z' or 'z')
                {
                    p.CloseFigure();
                    cx = sx;
                    cy = sy;
                    lastCurve = '\0';
                    start = true;
                }
                continue;
            }
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                {
                    var x = X(Next());
                    var y = Y(Next());
                    cx = sx = x;
                    cy = sy = y;
                    lastCurve = '\0';
                    start = true;
                    cmd = Abs() ? 'L' : 'l';
                    break;
                }
                case 'L':
                {
                    var x = X(Next());
                    var y = Y(Next());
                    Begin();
                    p.AddLine(cx, cy, x, y);
                    cx = x;
                    cy = y;
                    lastCurve = '\0';
                    break;
                }
                case 'H':
                {
                    var x = Abs() ? Next() : cx + Next();
                    Begin();
                    p.AddLine(cx, cy, x, cy);
                    cx = x;
                    lastCurve = '\0';
                    break;
                }
                case 'V':
                {
                    var y = Abs() ? Next() : cy + Next();
                    Begin();
                    p.AddLine(cx, cy, cx, y);
                    cy = y;
                    lastCurve = '\0';
                    break;
                }
                case 'C':
                {
                    var x1 = X(Next());
                    var y1 = Y(Next());
                    var x2 = X(Next());
                    var y2 = Y(Next());
                    var x = X(Next());
                    var y = Y(Next());
                    Begin();
                    p.AddBezier(cx, cy, x1, y1, x2, y2, x, y);
                    pcx = x2;
                    pcy = y2;
                    cx = x;
                    cy = y;
                    lastCurve = 'C';
                    break;
                }
                case 'S':
                {
                    var (rx, ry) = lastCurve is 'C' or 'S' ? (2 * cx - pcx, 2 * cy - pcy) : (cx, cy);
                    var x2 = X(Next());
                    var y2 = Y(Next());
                    var x = X(Next());
                    var y = Y(Next());
                    Begin();
                    p.AddBezier(cx, cy, rx, ry, x2, y2, x, y);
                    pcx = x2;
                    pcy = y2;
                    cx = x;
                    cy = y;
                    lastCurve = 'S';
                    break;
                }
                case 'Q':
                {
                    var x1 = X(Next());
                    var y1 = Y(Next());
                    var x = X(Next());
                    var y = Y(Next());
                    Begin();
                    p.AddBezier(cx, cy, cx + 2f / 3 * (x1 - cx), cy + 2f / 3 * (y1 - cy),
                        x + 2f / 3 * (x1 - x), y + 2f / 3 * (y1 - y), x, y);
                    qcx = x1;
                    qcy = y1;
                    cx = x;
                    cy = y;
                    lastCurve = 'Q';
                    break;
                }
                case 'T':
                {
                    var (rx, ry) = lastCurve is 'Q' or 'T' ? (2 * cx - qcx, 2 * cy - qcy) : (cx, cy);
                    var x = X(Next());
                    var y = Y(Next());
                    Begin();
                    p.AddBezier(cx, cy, cx + 2f / 3 * (rx - cx), cy + 2f / 3 * (ry - cy),
                        x + 2f / 3 * (rx - x), y + 2f / 3 * (ry - y), x, y);
                    qcx = rx;
                    qcy = ry;
                    cx = x;
                    cy = y;
                    lastCurve = 'T';
                    break;
                }
                case 'A':
                {
                    var rx = Next();
                    var ry = Next();
                    var rot = Next();
                    var large = Next() != 0;
                    var sweep = Next() != 0;
                    var x = X(Next());
                    var y = Y(Next());
                    Begin();
                    ArcTo(p, cx, cy, Math.Abs(rx), Math.Abs(ry), rot, large, sweep, x, y);
                    cx = x;
                    cy = y;
                    lastCurve = '\0';
                    break;
                }
                default:
                    i++;
                    break;
            }
        }
    }

    /// <summary>SVG endpoint arc, emitted as cubic segments (spec F.6.5).</summary>
    private static void ArcTo(GraphicsPath p, float x1, float y1, float rx, float ry,
        float phiDeg, bool largeArc, bool sweep, float x2, float y2)
    {
        if (Math.Abs(x1 - x2) < 1e-6 && Math.Abs(y1 - y2) < 1e-6) return;
        if (rx < 1e-6 || ry < 1e-6)
        {
            p.AddLine(x1, y1, x2, y2);
            return;
        }
        var phi = phiDeg * Math.PI / 180.0;
        var cos = Math.Cos(phi);
        var sin = Math.Sin(phi);
        var dx = (x1 - x2) / 2.0;
        var dy = (y1 - y2) / 2.0;
        var x1p = cos * dx + sin * dy;
        var y1p = -sin * dx + cos * dy;
        var lambda = x1p * x1p / (rx * rx) + y1p * y1p / (ry * ry);
        if (lambda > 1)
        {
            var s = Math.Sqrt(lambda);
            rx *= (float)s;
            ry *= (float)s;
        }
        var sign = largeArc == sweep ? -1.0 : 1.0;
        var num = (double)rx * rx * ry * ry - (double)rx * rx * y1p * y1p - (double)ry * ry * x1p * x1p;
        var den = (double)rx * rx * y1p * y1p + (double)ry * ry * x1p * x1p;
        var coef = den == 0 ? 0 : sign * Math.Sqrt(Math.Max(0, num / den));
        var cxp = coef * rx * y1p / ry;
        var cyp = -coef * ry * x1p / rx;
        var cx = cos * cxp - sin * cyp + (x1 + x2) / 2.0;
        var cy = sin * cxp + cos * cyp + (y1 + y2) / 2.0;
        var t1 = Math.Atan2((y1p - cyp) / ry, (x1p - cxp) / rx);
        var t2 = Math.Atan2((-y1p - cyp) / ry, (-x1p - cxp) / rx);
        var dt = t2 - t1;
        if (!sweep && dt > 0) dt -= 2 * Math.PI;
        else if (sweep && dt < 0) dt += 2 * Math.PI;

        PointD E(double t) => new(
            cx + cos * rx * Math.Cos(t) - sin * ry * Math.Sin(t),
            cy + sin * rx * Math.Cos(t) + cos * ry * Math.Sin(t));
        PointD D(double t) => new(
            -cos * rx * Math.Sin(t) - sin * ry * Math.Cos(t),
            -sin * rx * Math.Sin(t) + cos * ry * Math.Cos(t));

        var segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(dt) / (Math.PI / 2)));
        var step = dt / segments;
        for (var k = 0; k < segments; k++)
        {
            var ta = t1 + step * k;
            var tb = ta + step;
            var pa = E(ta);
            var pb = E(tb);
            var da = D(ta);
            var db = D(tb);
            var c1 = pa + da * (step / 3);
            var c2 = pb - db * (step / 3);
            p.AddBezier((float)pa.X, (float)pa.Y, (float)c1.X, (float)c1.Y, (float)c2.X, (float)c2.Y, (float)pb.X, (float)pb.Y);
        }
    }

    private readonly record struct PointD(double X, double Y)
    {
        public static PointD operator +(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);
        public static PointD operator -(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);
        public static PointD operator *(PointD a, double k) => new(a.X * k, a.Y * k);
    }
}
