// Ported from reference/everything/src/cad/src/editor/commands/annotate.js (AGPL-3.0-only).
//
// Annotation commands: text, multiline text, dimensions, leaders, hatching.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor.Commands;

public static class CmdAnnotate
{
    private static readonly (string Key, string Label, string Value)[] JustifyList =
    [
        ("L", "Left", "left|baseline"),
        ("C", "Center", "center|baseline"),
        ("R", "Right", "right|baseline"),
        ("M", "Middle", "center|middle"),
        ("TL", "Top left", "left|top"),
        ("TC", "Top center", "center|top"),
        ("TR", "Top right", "right|top"),
        ("ML", "Middle left", "left|middle"),
        ("MC", "Middle center", "center|middle"),
        ("MR", "Middle right", "right|middle"),
        ("BL", "Bottom left", "left|bottom"),
        ("BC", "Bottom center", "center|bottom"),
        ("BR", "Bottom right", "right|bottom"),
    ];

    private static List<PromptOption> JustifyOptions() => JustifyList.Select(j => new PromptOption(j.Key, j.Label, j.Value)).ToList();

    // TEXT ------------------------------------------------------------------

    public static readonly CommandDef TEXT = new()
    {
        Name = "TEXT", Aliases = ["DT", "DTEXT"], Label = "Single line text", Icon = "text",
        Run = (ed, _) => RunText(ed),
    };

    private static async Task RunText(Editor ed)
    {
        var just = ed.CmdState.TextJustify ?? "left|baseline";
        Answer? p;
        for (;;)
        {
            var label = JustifyList.FirstOrDefault(j => j.Value == just).Label ?? "Left";
            p = await ed.GetPoint(Loc.F("Start point of text (justify: {0})", Loc.T(label)), new AskOpts { Options = Input.Opts("Justify", "Style") });
            if (p == null || p.Point == null && p.Option == null) return;
            if (p.Option == "justify")
            {
                var j = await ed.GetKeyword("Justification", JustifyOptions(), just);
                if (j != null) just = ed.CmdState.TextJustify = j;
                continue;
            }
            if (p.Option == "style")
            {
                var names = string.Join(", ", ed.Drawing!.TextStyles.Keys);
                var s = await ed.GetString(Loc.F("Text style name ({0})", names), new AskOpts { DefaultText = ed.Header.TextStyle });
                // Style names ignore letter case, as in DXF and DWG.
                var key = s.Length > 0 ? Drawing.TableKey(ed.Drawing!.TextStyles, s) : null;
                if (key != null)
                {
                    var styleKey = key;
                    ed.Commit("Text style", () => ed.Drawing!.UpdateHeader(h => h.TextStyle = styleKey));
                }
                else if (s.Length > 0) ed.Ui.Log(Loc.F("There is no text style named \"{0}\".", s), "error");
                continue;
            }
            break;
        }
        if (p?.Point is not { } start) return;
        var style = ed.Drawing!.TextStyles.GetValueOrDefault(ed.Header.TextStyle);
        double h;
        if (style is { Height: > 0 } styleWithHeight) h = styleWithHeight.Height;
        else
        {
            var hv = await ed.GetDistance("Height", new AskOpts { Base = start, Default = ed.Header.TextHeight });
            if (hv?.Num is not { } hnum || hnum <= 0) return;
            h = hnum;
            if (h != ed.Header.TextHeight)
            {
                var height = h;
                ed.Commit("Text height", () => ed.Drawing!.UpdateHeader(hd => hd.TextHeight = height));
            }
        }
        var rot = await ed.GetAngle("Rotation angle of text", new AskOpts { Base = start, Default = ed.CmdState.TextRot ?? 0 });
        if (rot?.Num is not { } rotv) return;
        ed.CmdState.TextRot = rotv;
        var parts = just.Split('|');
        var halign = parts[0];
        var valign = parts.Length > 1 ? parts[1] : "baseline";
        var pos = start;
        for (;;)
        {
            // New text takes the style's width factor and obliquing, like AutoCAD.
            var styleRef = style;
            var wf = styleRef != null && styleRef.WidthFactor > 0 ? styleRef.WidthFactor : 1;
            var baseText = ed.Make(new TextEntity
            {
                X = pos.X,
                Y = pos.Y,
                H = h,
                Rot = rotv,
                Value = "",
                Style = ed.Header.TextStyle,
                Halign = halign,
                Valign = valign,
                WidthFactor = wf,
                Oblique = style?.Oblique ?? 0,
            });
            var value = await ed.EditText(new TextEditOptions
            {
                Anchor = pos,
                Height = h,
                Rot = rotv,
                Multiline = false,
                OnChange = v => ed.Renderer.SetPreview(v.Length > 0 ? new List<Entity> { TextWith(baseText, v) } : new List<Entity>()),
            });
            ed.Renderer.SetPreview(new List<Entity>());
            if (string.IsNullOrEmpty(value)) return;
            var text = value;
            ed.Commit("Text", () => ed.Drawing!.Add(TextWith(baseText, text)));
            // Next line goes below, like a typewriter.
            pos = new Pt(pos.X + Math.Sin(rotv) * h * 1.6667, pos.Y - Math.Cos(rotv) * h * 1.6667);
        }
    }

    private static TextEntity TextWith(TextEntity b, string value)
    {
        var c = (TextEntity)b.Clone();
        c.Value = value;
        c.Id = 0;
        return c;
    }

    // MTEXT -----------------------------------------------------------------

    public static readonly CommandDef MTEXT = new()
    {
        Name = "MTEXT", Aliases = ["T", "MT"], Label = "Multiline text", Icon = "mtext",
        Run = (ed, _) => RunMText(ed),
    };

    private static async Task RunMText(Editor ed)
    {
        var aAns = await ed.GetPoint("First corner of the text box");
        if (aAns?.Point is not { } a) return;
        PolylineEntity Box(Pt b)
        {
            var pl = ed.Make(new PolylineEntity
            {
                Pts = [a.X, a.Y, 0, b.X, a.Y, 0, b.X, b.Y, 0, a.X, b.Y, 0],
                Closed = true,
                Width = 0,
            });
            pl.Linetype = "Continuous";
            return pl;
        }
        var h = ed.Header.TextHeight;
        Answer? bAns;
        for (;;)
        {
            bAns = await ed.GetPoint("Opposite corner", new AskOpts
            {
                Base = a,
                Rubber = false,
                Options = Input.Opts("Height"),
                Preview = p => [Box(p)],
            });
            if (bAns == null) return;
            if (bAns.Option == "height")
            {
                var v = await ed.GetDistance("Height", new AskOpts { Default = h });
                if (v?.Num is { } vv && vv > 0)
                {
                    h = vv;
                    var height = h;
                    ed.Commit("Text height", () => ed.Drawing!.UpdateHeader(hd => hd.TextHeight = height));
                }
                continue;
            }
            break;
        }
        if (bAns?.Point is not { } b) return;
        var x = Math.Min(a.X, b.X);
        var y = Math.Max(a.Y, b.Y);
        var width = Math.Abs(b.X - a.X);
        var baseText = ed.Make(new MTextEntity
        {
            X = x,
            Y = y,
            H = h,
            Rot = 0,
            Value = "",
            Style = ed.Header.TextStyle,
            Width = width,
            Attach = "tl",
            LineSpacing = 1,
        });
        var value = await ed.EditText(new TextEditOptions
        {
            Anchor = new Pt(x, y),
            Height = h,
            Rot = 0,
            Multiline = true,
            Width = width,
            OnChange = v => ed.Renderer.SetPreview(v.Length > 0 ? new List<Entity> { MTextWith(baseText, v) } : new List<Entity> { Box(b) }),
        });
        ed.Renderer.SetPreview(new List<Entity>());
        if (string.IsNullOrEmpty(value)) return;
        var text = value;
        ed.Commit("Multiline text", () => ed.Drawing!.Add(MTextWith(baseText, text)));
    }

    private static MTextEntity MTextWith(MTextEntity b, string value)
    {
        var c = (MTextEntity)b.Clone();
        c.Value = value;
        c.Id = 0;
        return c;
    }

    // Dimensions ------------------------------------------------------------

    private static DimensionEntity DimBase(Editor ed, DimensionEntity d, string? style = null)
    {
        d.Style = style ?? ed.Header.DimStyle;
        return ed.Make(d);
    }

    private sealed record DimOrigins(Pt A, Pt B, CircleEntity? Circle);

    /// <summary>Two extension origins, either picked or taken from a line/arc/circle/polyline.</summary>
    private static async Task<DimOrigins?> AskDimOrigins(Editor ed)
    {
        var p1 = await ed.GetPoint("First extension line origin (Enter to select an object)");
        if (p1 == null)
        {
            var pick = await ed.GetEntity("Select object to dimension", new AskOpts
            {
                Filter = e => e is LineEntity or ArcEntity or PolylineEntity or CircleEntity,
            });
            if (pick?.Entity is not { } pr) return null;
            switch (pr.Ent)
            {
                case LineEntity l:
                    return new DimOrigins(new Pt(l.X1, l.Y1), new Pt(l.X2, l.Y2), null);
                case ArcEntity arc:
                    return new DimOrigins(
                        new Pt(arc.Cx + arc.R * Math.Cos(arc.Start), arc.Cy + arc.R * Math.Sin(arc.Start)),
                        new Pt(arc.Cx + arc.R * Math.Cos(arc.End), arc.Cy + arc.R * Math.Sin(arc.End)),
                        null);
                case CircleEntity c:
                    return new DimOrigins(new Pt(c.Cx - c.R, c.Cy), new Pt(c.Cx + c.R, c.Cy), c);
                case PolylineEntity poly:
                {
                    // The segment under the pick.
                    var p = poly.Pts;
                    var n = p.Count / 3;
                    if (n < 2) return null;
                    var near = Nearest.ClosestPoint(poly, pr.X, pr.Y);
                    int best;
                    if (near?.Prim?.Seg is { } seg) best = seg;
                    else
                    {
                        best = 0;
                        var bd = double.PositiveInfinity;
                        for (var i = 0; i < (poly.Closed ? n : n - 1); i++)
                        {
                            var j2 = (i + 1) % n;
                            var ax = p[i * 3];
                            var ay = p[i * 3 + 1];
                            var dx = p[j2 * 3] - ax;
                            var dy = p[j2 * 3 + 1] - ay;
                            var l2 = dx * dx + dy * dy;
                            if (l2 == 0) l2 = 1;
                            var t = Math.Max(0, Math.Min(1, ((pr.X - ax) * dx + (pr.Y - ay) * dy) / l2));
                            var d = Math.Sqrt((ax + dx * t - pr.X) * (ax + dx * t - pr.X) + (ay + dy * t - pr.Y) * (ay + dy * t - pr.Y));
                            if (d < bd)
                            {
                                bd = d;
                                best = i;
                            }
                        }
                    }
                    best = Math.Clamp(best, 0, n - 1);
                    var jn = (best + 1) % n;
                    return new DimOrigins(new Pt(p[best * 3], p[best * 3 + 1]), new Pt(p[jn * 3], p[jn * 3 + 1]), null);
                }
            }
            return null;
        }
        if (p1.Option != null) return null;
        var p2 = await ed.GetPoint("Second extension line origin", new AskOpts { Base = p1.Point });
        if (p2?.Point is not { } p2P) return null;
        return new DimOrigins(p1.Point!.Value, p2P, null);
    }

    /// <summary>Ask for the dimension line location with the common text options.</summary>
    private static async Task<DimensionEntity?> PlaceDim(Editor ed, Func<Pt, string, double?, DimensionEntity> make)
    {
        var text = "";
        double? fixedRot = null;
        for (;;)
        {
            var r = await ed.GetPoint("Dimension line location", new AskOpts
            {
                Options = Input.Opts("Text", "Angle", "Horizontal", "Vertical"),
                Preview = p => [make(p, text, fixedRot)],
            });
            if (r == null) return null;
            if (r.Option == "text")
            {
                var t = await ed.GetString("Dimension text (<> stands for the measured value)", new AskOpts { DefaultText = "<>", Spaces = true });
                text = t == "<>" ? "" : t;
                continue;
            }
            if (r.Option == "angle")
            {
                ed.Ui.Log("Text angle follows the dimension style.", "muted");
                continue;
            }
            if (r.Option == "horizontal") { fixedRot = 0; continue; }
            if (r.Option == "vertical") { fixedRot = Math.PI / 2; continue; }
            if (r.Point is not { } p) return null;
            return make(p, text, fixedRot);
        }
    }

    public static readonly CommandDef DIMLINEAR = new()
    {
        Name = "DIMLINEAR", Aliases = ["DLI", "DIMLIN"], Label = "Linear dimension", Icon = "dim-linear",
        Run = (ed, _) => RunDimLinear(ed),
    };

    private static async Task RunDimLinear(Editor ed)
    {
        var o = await AskDimOrigins(ed);
        if (o == null) return;
        var a = o.A;
        var b = o.B;
        var c = o.Circle;
        DimensionEntity Make(Pt p, string text, double? fixedRot)
        {
            var rot = fixedRot;
            if (c != null)
            {
                // A circle's diameter along the dimension: horizontal above or below it, vertical beside it.
                rot ??= Math.Abs(p.Y - c.Cy) >= Math.Abs(p.X - c.Cx) ? 0 : Math.PI / 2;
                var ux = Math.Cos(rot.Value) * c.R;
                var uy = Math.Sin(rot.Value) * c.R;
                return DimBase(ed, new DimensionEntity
                {
                    DimType = "linear",
                    X1 = c.Cx - ux,
                    Y1 = c.Cy - uy,
                    X2 = c.Cx + ux,
                    Y2 = c.Cy + uy,
                    Lx = p.X,
                    Ly = p.Y,
                    Rot = rot.Value,
                    Text = text,
                });
            }
            if (rot == null)
            {
                var inX = p.X > Math.Min(a.X, b.X) && p.X < Math.Max(a.X, b.X);
                var inY = p.Y > Math.Min(a.Y, b.Y) && p.Y < Math.Max(a.Y, b.Y);
                rot = inX && !inY ? 0 : inY && !inX ? Math.PI / 2 : Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y) ? 0 : Math.PI / 2;
            }
            return DimBase(ed, new DimensionEntity
            {
                DimType = "linear",
                X1 = a.X,
                Y1 = a.Y,
                X2 = b.X,
                Y2 = b.Y,
                Lx = p.X,
                Ly = p.Y,
                Rot = rot.Value,
                Text = text,
            });
        }
        var d = await PlaceDim(ed, Make);
        if (d != null)
            ed.Commit("Linear dimension", () => { ed.Doc!.LastDim = (DimensionEntity)ed.Drawing!.Add(d); });
    }

    public static readonly CommandDef DIMALIGNED = new()
    {
        Name = "DIMALIGNED", Aliases = ["DAL", "DIMALI"], Label = "Aligned dimension", Icon = "dim-aligned",
        Run = (ed, _) => RunDimAligned(ed),
    };

    private static async Task RunDimAligned(Editor ed)
    {
        var o = await AskDimOrigins(ed);
        if (o == null) return;
        var a = o.A;
        var b = o.B;
        DimensionEntity Make(Pt p, string text, double? _) => DimBase(ed, new DimensionEntity
        {
            DimType = "aligned",
            X1 = a.X,
            Y1 = a.Y,
            X2 = b.X,
            Y2 = b.Y,
            Lx = p.X,
            Ly = p.Y,
            Rot = CmdUtil.AngleOf(a, b),
            Text = text,
        });
        var d = await PlaceDim(ed, Make);
        if (d != null)
            ed.Commit("Aligned dimension", () => { ed.Doc!.LastDim = (DimensionEntity)ed.Drawing!.Add(d); });
    }

    public static readonly CommandDef DIMANGULAR = new()
    {
        Name = "DIMANGULAR", Aliases = ["DAN", "DIMANG"], Label = "Angular dimension", Icon = "dim-angular",
        Run = (ed, _) => RunDimAngular(ed),
    };

    private static async Task RunDimAngular(Editor ed)
    {
        var pick = await ed.GetEntity("Select arc, circle or line (Enter to specify the vertex)", new AskOpts
        {
            Filter = e => e is LineEntity or ArcEntity or CircleEntity,
        });
        var v = default(Pt);
        var p1 = default(Pt);
        var p2 = default(Pt);
        Action<Pt>? locate = null;
        if (pick == null)
        {
            var vAns = await ed.GetPoint("Angle vertex");
            if (vAns?.Point is not { } vp) return;
            v = vp;
            var p1Ans = await ed.GetPoint("First angle end point", new AskOpts { Base = v });
            if (p1Ans?.Point is not { } p1P) return;
            p1 = p1P;
            var p2Ans = await ed.GetPoint("Second angle end point", new AskOpts { Base = v });
            if (p2Ans?.Point is not { } p2P) return;
            p2 = p2P;
        }
        else
        {
            if (pick.Option != null || pick.Entity is not { } pr) return;
            var e = pr.Ent;
            if (e is ArcEntity arc)
            {
                v = new Pt(arc.Cx, arc.Cy);
                p1 = new Pt(arc.Cx + arc.R * Math.Cos(arc.Start), arc.Cy + arc.R * Math.Sin(arc.Start));
                p2 = new Pt(arc.Cx + arc.R * Math.Cos(arc.End), arc.Cy + arc.R * Math.Sin(arc.End));
            }
            else if (e is CircleEntity circle)
            {
                v = new Pt(circle.Cx, circle.Cy);
                var c = Nearest.ClosestPoint(e, pr.X, pr.Y);
                if (c == null) return;
                p1 = new Pt(c.X, c.Y);
                var q = await ed.GetPoint("Second angle end point", new AskOpts { Base = v });
                if (q?.Point is not { } qP) return;
                p2 = qP;
            }
            else
            {
                Entity second = null!;
                for (;;)
                {
                    var s = await ed.GetEntity("Select second line", new AskOpts { Filter = x => x is LineEntity });
                    if (s?.Entity is not { } sr) return;
                    if (sr.Id != pr.Id)
                    {
                        second = sr.Ent;
                        break;
                    }
                    ed.Ui.Log("That line is already picked. Select a different line.", "error");
                }
                var f = second;
                var ip = Intersect.IntersectPrims(Prims.ToPrims(e)[0], Prims.ToPrims(f)[0], new IntersectOpts { ExtA = true, ExtB = true });
                if (ip.Count == 0)
                {
                    ed.Ui.Log("The lines are parallel.", "error");
                    return;
                }
                v = new Pt(ip[0].X, ip[0].Y);
                // Each line gives a ray on both sides of the vertex: its endpoint
                // there, or else its far endpoint mirrored through the vertex.
                (Pt Far, Pt Back) Rays(LineEntity ln)
                {
                    var la = new Pt(ln.X1, ln.Y1);
                    var lb = new Pt(ln.X2, ln.Y2);
                    var da = Math.Sqrt((la.X - v.X) * (la.X - v.X) + (la.Y - v.Y) * (la.Y - v.Y));
                    var db = Math.Sqrt((lb.X - v.X) * (lb.X - v.X) + (lb.Y - v.Y) * (lb.Y - v.Y));
                    Pt far;
                    Pt near;
                    double dn;
                    if (da >= db) { far = la; near = lb; dn = db; }
                    else { far = lb; near = la; dn = da; }
                    var opposite = (near.X - v.X) * (far.X - v.X) + (near.Y - v.Y) * (far.Y - v.Y) < 0;
                    var mirrored = new Pt(2 * v.X - far.X, 2 * v.Y - far.Y);
                    var back = opposite && dn > 1e-9 * da ? near : mirrored;
                    return (far, back);
                }
                var r1 = Rays((LineEntity)e);
                var r2 = Rays((LineEntity)f);
                // Like AutoCAD, the location picks which of the four angles (all
                // under 180 degrees) between the lines is dimensioned.
                locate = p =>
                {
                    var ux = r1.Far.X - v.X;
                    var uy = r1.Far.Y - v.Y;
                    var wx = r2.Far.X - v.X;
                    var wy = r2.Far.Y - v.Y;
                    var px = p.X - v.X;
                    var py = p.Y - v.Y;
                    var det = ux * wy - uy * wx;
                    p1 = (px * wy - py * wx) / det >= 0 ? r1.Far : r1.Back;
                    p2 = (ux * py - uy * px) / det >= 0 ? r2.Far : r2.Back;
                };
            }
        }
        DimensionEntity Make(Pt p, string text, double? _)
        {
            locate?.Invoke(p);
            return DimBase(ed, new DimensionEntity
            {
                DimType = "angular",
                X1 = p1.X,
                Y1 = p1.Y,
                X2 = p2.X,
                Y2 = p2.Y,
                X3 = v.X,
                Y3 = v.Y,
                Lx = p.X,
                Ly = p.Y,
                Text = text,
            });
        }
        var d = await PlaceDim(ed, Make);
        if (d != null)
            ed.Commit("Angular dimension", () => { ed.Doc!.LastDim = (DimensionEntity)ed.Drawing!.Add(d); });
    }

    private static bool AnyBulge(PolylineEntity p)
    {
        for (var i = 2; i < p.Pts.Count; i += 3)
            if (p.Pts[i] != 0) return true;
        return false;
    }

    private static async Task Radial(Editor ed, string type)
    {
        var pick = await ed.GetEntity("Select arc or circle", new AskOpts
        {
            Filter = e => e is ArcEntity or CircleEntity || (e is PolylineEntity pl && AnyBulge(pl)),
        });
        if (pick?.Entity is not { } pr) return;
        var e = pr.Ent;
        double cx, cy, r;
        switch (e)
        {
            case CircleEntity c:
                (cx, cy, r) = (c.Cx, c.Cy, c.R);
                break;
            case ArcEntity arc:
                (cx, cy, r) = (arc.Cx, arc.Cy, arc.R);
                break;
            default:
            {
                // The arc segment under the pick.
                var hit = Nearest.ClosestPoint(e, pr.X, pr.Y);
                if (hit?.Prim is not ArcPrim ap)
                {
                    ed.Ui.Log("Select an arc segment of the polyline.", "error");
                    return;
                }
                (cx, cy, r) = (ap.Cx, ap.Cy, ap.R);
                break;
            }
        }
        DimensionEntity Make(Pt p, string text, double? _)
        {
            var a = Math.Atan2(p.Y - cy, p.X - cx);
            return DimBase(ed, new DimensionEntity
            {
                DimType = type,
                X1 = cx,
                Y1 = cy,
                X2 = cx + r * Math.Cos(a),
                Y2 = cy + r * Math.Sin(a),
                Lx = p.X,
                Ly = p.Y,
                Text = text,
            });
        }
        var d = await PlaceDim(ed, Make);
        if (d != null)
            ed.Commit(type == "radius" ? "Radius dimension" : "Diameter dimension",
                () => { ed.Doc!.LastDim = (DimensionEntity)ed.Drawing!.Add(d); });
    }

    public static readonly CommandDef DIMRADIUS = new()
    {
        Name = "DIMRADIUS", Aliases = ["DRA", "DIMRAD"], Label = "Radius dimension", Icon = "dim-radius",
        Run = (ed, _) => Radial(ed, "radius"),
    };

    public static readonly CommandDef DIMDIAMETER = new()
    {
        Name = "DIMDIAMETER", Aliases = ["DDI", "DIMDIA"], Label = "Diameter dimension", Icon = "dim-diameter",
        Run = (ed, _) => Radial(ed, "diameter"),
    };

    public static readonly CommandDef DIMORDINATE = new()
    {
        Name = "DIMORDINATE", Aliases = ["DOR", "DIMORD"], Label = "Ordinate dimension", Icon = "dim-ordinate",
        Run = (ed, _) => RunDimOrdinate(ed),
    };

    private static async Task RunDimOrdinate(Editor ed)
    {
        var fAns = await ed.GetPoint("Feature location");
        if (fAns?.Point is not { } f) return;
        DimensionEntity Make(Pt p, string text, double? fixedRot)
        {
            var axis = fixedRot == 0 ? "y" : fixedRot == Math.PI / 2 ? "x" : Math.Abs(p.X - f.X) > Math.Abs(p.Y - f.Y) ? "y" : "x";
            return DimBase(ed, new DimensionEntity
            {
                DimType = "ordinate",
                X1 = f.X,
                Y1 = f.Y,
                X2 = p.X,
                Y2 = p.Y,
                Lx = p.X,
                Ly = p.Y,
                OrdAxis = axis,
                Text = text,
            });
        }
        var d = await PlaceDim(ed, Make);
        if (d != null)
            ed.Commit("Ordinate dimension", () => { ed.Doc!.LastDim = (DimensionEntity)ed.Drawing!.Add(d); });
    }

    private static async Task ChainDims(Editor ed, bool baseline)
    {
        DimensionEntity? last = null;
        if (ed.Doc?.LastDim != null) last = ed.Drawing!.Get(ed.Doc.LastDim.Id) as DimensionEntity;
        if (last == null || (last.DimType != "linear" && last.DimType != "aligned"))
        {
            var pick = await ed.GetEntity("Select a linear or aligned dimension", new AskOpts
            {
                Filter = e => e is DimensionEntity d && (d.DimType == "linear" || d.DimType == "aligned"),
            });
            if (pick?.Entity is not { } pr || pr.Ent is not DimensionEntity picked) return;
            last = picked;
        }
        var ds = ed.Drawing!.DimStyles.GetValueOrDefault(last.Style) ?? ed.Drawing!.DimStyles.GetValueOrDefault("Standard");
        var step = (ds?.TextHeight ?? 2.5) * (ds?.Scale ?? 1) * 3;
        var first = new Pt(last.X1, last.Y1);
        var prev = new Pt(last.X2, last.Y2);
        var line = new Pt(last.Lx, last.Ly);
        for (;;)
        {
            var ux = last.DimType == "linear" ? -Math.Sin(last.Rot) : -(last.Y2 - last.Y1);
            var uy = last.DimType == "linear" ? Math.Cos(last.Rot) : last.X2 - last.X1;
            var ul = Math.Sqrt(ux * ux + uy * uy);
            if (ul == 0) ul = 1;
            var cur = last;
            DimensionEntity Make(Pt p)
            {
                var o = baseline ? first : prev;
                var lx = line.X;
                var ly = line.Y;
                if (baseline)
                {
                    // Each baseline dimension steps away from the previous one.
                    var side = (line.X - o.X) * ux + (line.Y - o.Y) * uy >= 0 ? 1 : -1;
                    lx += ux / ul * step * side;
                    ly += uy / ul * step * side;
                }
                return DimBase(ed, new DimensionEntity
                {
                    DimType = cur.DimType,
                    X1 = o.X,
                    Y1 = o.Y,
                    X2 = p.X,
                    Y2 = p.Y,
                    Lx = lx,
                    Ly = ly,
                    Rot = cur.DimType == "linear" ? cur.Rot : CmdUtil.AngleOf(o, p),
                }, cur.Style);
            }
            var pAns = await ed.GetPoint("Second extension line origin (Enter to finish)", new AskOpts { Preview = c => [Make(c)] });
            if (pAns?.Point is not { } p) return;
            var d = Make(p);
            var label = baseline ? "Baseline dimension" : "Continued dimension";
            ed.Commit(label, () => { ed.Doc!.LastDim = (DimensionEntity)ed.Drawing!.Add(d); });
            prev = p;
            line = new Pt(d.Lx, d.Ly);
            last = d;
        }
    }

    public static readonly CommandDef DIMCONTINUE = new()
    {
        Name = "DIMCONTINUE", Aliases = ["DCO", "DIMCONT"], Label = "Continue dimension", Icon = "dim-continue",
        Run = (ed, _) => ChainDims(ed, false),
    };

    public static readonly CommandDef DIMBASELINE = new()
    {
        Name = "DIMBASELINE", Aliases = ["DBA", "DIMBASE"], Label = "Baseline dimension", Icon = "dim-baseline",
        Run = (ed, _) => ChainDims(ed, true),
    };

    public static readonly CommandDef DIM = new()
    {
        Name = "DIM", Label = "Dimension", Icon = "dim-quick",
        Run = (ed, _) => RunDim(ed),
    };

    private static async Task RunDim(Editor ed)
    {
        var kind = await ed.GetKeyword("Dimension type", new List<PromptOption>
        {
            new("L", "Linear", "DIMLINEAR"),
            new("AL", "Aligned", "DIMALIGNED"),
            new("AN", "Angular", "DIMANGULAR"),
            new("R", "Radius", "DIMRADIUS"),
            new("D", "Diameter", "DIMDIAMETER"),
            new("O", "Ordinate", "DIMORDINATE"),
        }, "DIMLINEAR");
        if (kind == null) return;
        var def = ed.Find(kind);
        if (def != null) await def.Run(ed, null);
    }

    // LEADER ----------------------------------------------------------------

    public static readonly CommandDef LEADER = new()
    {
        Name = "LEADER", Aliases = ["LE", "MLEADER", "MLD"], Label = "Leader", Icon = "leader",
        Run = (ed, _) => RunLeader(ed),
    };

    private static async Task RunLeader(Editor ed)
    {
        var aAns = await ed.GetPoint("Arrowhead location");
        if (aAns?.Point is not { } a) return;
        var pts = new List<double> { a.X, a.Y };
        LeaderEntity Mk(Pt? extra)
        {
            List<double> list = extra is { } p ? [.. pts, p.X, p.Y] : new List<double>(pts);
            return ed.Make(new LeaderEntity
            {
                Pts = list,
                Text = "",
                H = ed.Header.TextHeight,
                Style = ed.Header.DimStyle,
            });
        }
        for (;;)
        {
            var last = new Pt(pts[^2], pts[^1]);
            var p = await ed.GetPoint(pts.Count < 4 ? "Leader landing location" : "Next point (Enter to add text)", new AskOpts
            {
                Base = last,
                Preview = c => [Mk(c)],
            });
            if (p == null) break;
            if (p.Option != null) return;
            if (p.Point is not { } pp) return;
            pts.Add(pp.X);
            pts.Add(pp.Y);
            if (pts.Count >= 6) break;
        }
        if (pts.Count < 4) return;
        var baseLeader = Mk(null);
        var end = new Pt(pts[^2], pts[^1]);
        var text = await ed.EditText(new TextEditOptions
        {
            Anchor = end,
            Height = baseLeader.H,
            Rot = 0,
            Multiline = false,
            OnChange = v => ed.Renderer.SetPreview([LeaderWith(baseLeader, v)]),
        });
        ed.Renderer.SetPreview(new List<Entity>());
        var value = text ?? "";
        ed.Commit("Leader", () => ed.Drawing!.Add(LeaderWith(baseLeader, value)));
    }

    private static LeaderEntity LeaderWith(LeaderEntity b, string text)
    {
        var c = (LeaderEntity)b.Clone();
        c.Text = text;
        c.Id = 0;
        return c;
    }

    // Hatching --------------------------------------------------------------

    /// <summary>A tessellated curve in world space, with the id of the object it came from.</summary>
    private sealed class Curve
    {
        public List<double> Pts = new();
        public bool Closed;
        public int? Id;
        public Entity? Src;
    }

    /// <summary>
    /// Curves (polylines in world space) of visible geometry in rect, for boundary
    /// detection. Block references contribute their objects; construction lines
    /// and rays are cut to a segment that spans the rectangle. Each curve carries
    /// the id of the object it came from.
    /// </summary>
    private static List<Curve> CurvesNear(Editor ed, double[] rect)
    {
        var output = new List<Curve>();
        var d = ed.Drawing!;
        var tol = 0.5 / ed.Camera.Scale;
        var cx = (rect[0] + rect[2]) / 2;
        var cy = (rect[1] + rect[3]) / 2;
        var reach = Math.Sqrt((rect[2] - rect[0]) * (rect[2] - rect[0]) + (rect[3] - rect[1]) * (rect[3] - rect[1]));
        var blocks = new HashSet<string>();
        int? top = null;
        void Add(Entity e, int depth)
        {
            switch (e)
            {
                case HatchEntity or TextEntity or MTextEntity or DimensionEntity or PointEntity:
                    return;
                case LineEntity l:
                    output.Add(new Curve { Pts = [l.X1, l.Y1, l.X2, l.Y2], Closed = false, Id = top });
                    return;
                case XLineEntity or RayEntity:
                {
                    double x, y, dx, dy;
                    var ray = e is RayEntity;
                    if (e is XLineEntity xl) { x = xl.X; y = xl.Y; dx = xl.Dx; dy = xl.Dy; }
                    else { var r = (RayEntity)e; x = r.X; y = r.Y; dx = r.Dx; dy = r.Dy; }
                    var l = Math.Sqrt(dx * dx + dy * dy);
                    if (!(l > 0)) return;
                    var ux = dx / l;
                    var uy = dy / l;
                    var far = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) + reach;
                    var t0 = ray ? 0 : -far;
                    output.Add(new Curve
                    {
                        Pts = [x + ux * t0, y + uy * t0, x + ux * far, y + uy * far],
                        Closed = false,
                        Id = top,
                    });
                    return;
                }
                case InsertEntity ins:
                {
                    var b = d.Blocks.GetValueOrDefault(ins.Name);
                    if (b == null || depth >= 8 || blocks.Contains(ins.Name)) return;
                    var m = Emit.InsertMatrix(ins, b);
                    blocks.Add(ins.Name);
                    foreach (var sub in b.Entities)
                    {
                        if (sub.Layer != "0" && !d.LayerVisible(sub.Layer)) continue;
                        Add(Transform.TransformEntity(sub, m), depth + 1);
                    }
                    blocks.Remove(ins.Name);
                    return;
                }
                default:
                {
                    try
                    {
                        var curved = e is not LeaderEntity && (e is not PolylineEntity pl || AnyBulge(pl));
                        foreach (var piece in Tessellate.TessellateEntity(e, tol))
                            output.Add(new Curve { Pts = new List<double>(piece.Pts), Closed = piece.Closed, Id = top, Src = curved ? e : null });
                    }
                    catch (Exception err)
                    {
                        Diagnostics.Report($"Tessellation for {e.Type} #{e.Id} failed", err);
                    }
                    return;
                }
            }
        }
        foreach (var id in ed.Doc!.Index.Search(rect[0], rect[1], rect[2], rect[3]))
        {
            var e = d.Get(id);
            top = id;
            if (e != null && d.LayerVisible(e.Layer)) Add(e, 0);
        }
        WeldEndsOnCurves(output);
        return output;
    }

    /// <summary>
    /// Curves are flattened to chords, which run inside the true curve, so an
    /// object that ends exactly on a curve from its outer side stops short of the
    /// chord and would leave the boundary open. Each such end is added to the
    /// curve's chords as a vertex. Ends that only come near a curve are left
    /// alone: real gaps stay open.
    /// </summary>
    private static void WeldEndsOnCurves(List<Curve> curves)
    {
        var items = new List<(Curve C, double MinX, double MinY, double MaxX, double MaxY)>();
        foreach (var c in curves)
        {
            if (c.Src == null) continue;
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            var p = c.Pts;
            for (var i = 0; i + 1 < p.Count; i += 2)
            {
                if (p[i] < minX) minX = p[i];
                if (p[i] > maxX) maxX = p[i];
                if (p[i + 1] < minY) minY = p[i + 1];
                if (p[i + 1] > maxY) maxY = p[i + 1];
            }
            // The curve bulges out of its chords by at most the largest chord's sagitta.
            var pad = Math.Max(maxX - minX, maxY - minY) * 0.25;
            items.Add((c, minX - pad, minY - pad, maxX + pad, maxY + pad));
        }
        if (items.Count == 0) return;
        var adds = new Dictionary<Curve, List<(int At, double T, double X, double Y)>>();
        void End(Curve own, double x, double y)
        {
            var eps = 1e-9 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
            foreach (var it in items)
            {
                var c = it.C;
                if (ReferenceEquals(c, own)) continue;
                if (x < it.MinX || x > it.MaxX || y < it.MinY || y > it.MaxY) continue;
                ClosestEntity? q = null;
                try
                {
                    q = Nearest.ClosestPoint(c.Src!, x, y);
                }
                catch (Exception err)
                {
                    Diagnostics.Report($"Nearest point for {c.Src!.Type} #{c.Src.Id} failed", err);
                }
                if (q == null || Math.Sqrt((q.X - x) * (q.X - x) + (q.Y - y) * (q.Y - y)) > eps) continue;
                // Nearest chord, and where along it the end falls.
                var p = c.Pts;
                var n = p.Count >> 1;
                var best = double.PositiveInfinity;
                var at = -1;
                double bt = 0;
                for (var i = 0; i < (c.Closed ? n : n - 1); i++)
                {
                    var j = (i + 1) % n;
                    var ax = p[i * 2];
                    var ay = p[i * 2 + 1];
                    var ex = p[j * 2] - ax;
                    var ey = p[j * 2 + 1] - ay;
                    var l2 = ex * ex + ey * ey;
                    var u = l2 > 0 ? ((x - ax) * ex + (y - ay) * ey) / l2 : 0;
                    u = u < 0 ? 0 : u > 1 ? 1 : u;
                    var d2 = (ax + u * ex - x) * (ax + u * ex - x) + (ay + u * ey - y) * (ay + u * ey - y);
                    if (d2 < best)
                    {
                        best = d2;
                        at = i;
                        bt = u;
                    }
                }
                if (at < 0 || !(best > eps * eps)) continue;
                if (!adds.TryGetValue(c, out var list)) adds[c] = list = new List<(int, double, double, double)>();
                list.Add((at, bt, x, y));
            }
        }
        foreach (var c in curves)
        {
            var p = c.Pts;
            if (c.Closed || p.Count < 4) continue;
            End(c, p[0], p[1]);
            End(c, p[^2], p[^1]);
        }
        foreach (var (c, list) in adds)
        {
            list.Sort((a, b) => b.At != a.At ? b.At - a.At : b.T.CompareTo(a.T));
            var pts = new List<double>(c.Pts);
            foreach (var a in list) pts.InsertRange(a.At * 2 + 2, [a.X, a.Y]);
            c.Pts = pts;
        }
    }

    /// <summary>Ids of the objects that the edges of picked loops (straight edges) lie on.</summary>
    private static HashSet<int> BoundaryIds(Editor ed, List<List<double>> loops)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        foreach (var l in loops)
            for (var i = 0; i + 1 < l.Count; i += 3)
            {
                x0 = Math.Min(x0, l[i]);
                y0 = Math.Min(y0, l[i + 1]);
                x1 = Math.Max(x1, l[i]);
                y1 = Math.Max(y1, l[i + 1]);
            }
        var tol = 2 / ed.Camera.Scale;
        var curves = CurvesNear(ed, [x0 - tol, y0 - tol, x1 + tol, y1 + tol]);
        var boxes = new List<double[]>(curves.Count);
        foreach (var c in curves)
        {
            double bx0 = double.PositiveInfinity, by0 = double.PositiveInfinity;
            double bx1 = double.NegativeInfinity, by1 = double.NegativeInfinity;
            for (var i = 0; i + 1 < c.Pts.Count; i += 2)
            {
                bx0 = Math.Min(bx0, c.Pts[i]);
                by0 = Math.Min(by0, c.Pts[i + 1]);
                bx1 = Math.Max(bx1, c.Pts[i]);
                by1 = Math.Max(by1, c.Pts[i + 1]);
            }
            boxes.Add([bx0 - tol, by0 - tol, bx1 + tol, by1 + tol]);
        }
        var ids = new HashSet<int>();
        bool OnCurve(Curve c, double x, double y)
        {
            var p = c.Pts;
            var n = p.Count >> 1;
            for (var i = 0; i < (c.Closed ? n : n - 1); i++)
            {
                var j = (i + 1) % n;
                var ax = p[i * 2];
                var ay = p[i * 2 + 1];
                var dx = p[j * 2] - ax;
                var dy = p[j * 2 + 1] - ay;
                var l2 = dx * dx + dy * dy;
                var t = l2 > 0 ? Math.Max(0, Math.Min(1, ((x - ax) * dx + (y - ay) * dy) / l2)) : 0;
                if (Math.Sqrt((ax + dx * t - x) * (ax + dx * t - x) + (ay + dy * t - y) * (ay + dy * t - y)) <= tol) return true;
            }
            return false;
        }
        foreach (var l in loops)
        {
            var n = l.Count / 3;
            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                var x = (l[i * 3] + l[j * 3]) / 2;
                var y = (l[i * 3 + 1] + l[j * 3 + 1]) / 2;
                for (var ci = 0; ci < curves.Count; ci++)
                {
                    var c = curves[ci];
                    if (c.Id == null || ids.Contains(c.Id.Value)) continue;
                    var b = boxes[ci];
                    if (x >= b[0] && x <= b[2] && y >= b[1] && y <= b[3] && OnCurve(c, x, y)) ids.Add(c.Id.Value);
                }
            }
        }
        return ids;
    }

    /// <summary>
    /// Put a new hatch behind its boundary objects, as AutoCAD does by default
    /// (HPDRAWORDER). Fills already go beneath lines within a draw-order band, so
    /// this only moves it when the boundary lies in an earlier band than the end
    /// of the drawing, where the hatch would otherwise cover it.
    /// </summary>
    private static void PlaceBehindBoundary(Editor ed, int id, List<List<double>> loops, HashSet<int> selected)
    {
        var d = ed.Drawing!;
        var bands = Display.DrawBands(d.Entities);
        if (bands.Band == 0) return;
        var ids = BoundaryIds(ed, loops);
        foreach (var k in selected) ids.Add(k);
        var mine = bands.Of.GetValueOrDefault(id);
        foreach (var e in d.Entities)
        {
            if (!ids.Contains(e.Id)) continue;
            if (bands.Of.GetValueOrDefault(e.Id) < mine) d.MoveBefore([id], e.Id);
            return;
        }
    }

    /// <summary>True when (x, y) lies in the area of the picked loops (even-odd).</summary>
    private static bool InsideLoops(List<List<double>> loops, double x, double y)
    {
        var n = 0;
        foreach (var r in HatchFill.LoopsToRings(loops))
            if (HatchFill.PointInRing(x, y, r) == 1) n++;
        return n % 2 == 1;
    }

    /// <summary>True when two straight-edged loops have the same vertices, in any order and direction.</summary>
    private static bool SameLoop(List<double> a, List<double> b, double tol)
    {
        if (a.Count != b.Count) return false;
        List<(double X, double Y)>? Pts(List<double> l)
        {
            var output = new List<(double, double)>();
            for (var i = 0; i + 2 < l.Count; i += 3)
            {
                if (l[i + 2] != 0) return null;
                output.Add((l[i], l[i + 1]));
            }
            output.Sort((p, q) => p.Item1 != q.Item1 ? p.Item1.CompareTo(q.Item1) : p.Item2.CompareTo(q.Item2));
            return output;
        }
        var pa = Pts(a);
        var pb = Pts(b);
        if (pa == null || pb == null) return false;
        for (var i = 0; i < pa.Count; i++)
            if (Math.Abs(pa[i].X - pb[i].X) > tol || Math.Abs(pa[i].Y - pb[i].Y) > tol) return false;
        return true;
    }

    public static readonly CommandDef HATCH = new()
    {
        Name = "HATCH", Aliases = ["H", "BH", "BHATCH"], Label = "Hatch", Icon = "hatch",
        Run = (ed, _) => RunHatch(ed),
    };

    private static async Task RunHatch(Editor ed)
    {
        var st = ed.CmdState.Hatch ??= new HatchSettings();
        var loops = new List<List<double>>();
        void Preview() => ed.Renderer.SetPreview(PendingPreview(ed, st, loops));
        void ShowPanel() => ed.Ui.ShowHatchPanel(st, Preview);
        ShowPanel();
        // Loops before each pick, so Undo takes back a whole pick with its islands.
        var history = new Stack<List<List<double>>>();
        var mode = "pick";
        // Boundary objects chosen with Select objects.
        var selected = new HashSet<int>();
        try
        {
            for (;;)
            {
                if (mode == "pick")
                {
                    var options = Input.Opts("Select objects", "Undo");
                    options.Add(new PromptOption("T", "Settings", "settings"));
                    var p = await ed.GetPoint(loops.Count > 0 ? "Pick another internal point (Enter to finish)" : "Pick an internal point", new AskOpts
                    {
                        Options = options,
                        NoSnap = true,
                        Rubber = false,
                    });
                    if (p == null) break;
                    if (p.Option == "select objects") { mode = "select"; continue; }
                    if (p.Option == "undo")
                    {
                        if (history.Count > 0) loops = history.Pop();
                        Preview();
                        continue;
                    }
                    if (p.Option == "settings")
                    {
                        await HatchSettingsPrompt(ed, st);
                        ShowPanel();
                        Preview();
                        continue;
                    }
                    if (p.Point is not { } pickPt) break;
                    if (InsideLoops(loops, pickPt.X, pickPt.Y))
                    {
                        ed.Ui.Log("That area is already in the hatch.", "muted");
                        continue;
                    }
                    var v = ed.Camera.Bounds();
                    var curves = CurvesNear(ed, v).Select(c => new BoundaryCurve { Pts = c.Pts, Closed = c.Closed }).ToList();
                    var res = HatchBoundary.FindBoundary(pickPt.X, pickPt.Y, curves, new BoundaryOpts { GapTol = 0 });
                    if (res == null)
                    {
                        ed.Ui.Log("No closed boundary was found around that point. Zoom out so the whole boundary is visible, or select objects instead.", "error");
                        continue;
                    }
                    history.Push(loops);
                    loops = new List<List<double>>(loops);
                    // A boundary shared whole with an earlier pick (an island picked
                    // inside, or the area around one) merges the two areas.
                    var tol = 1e-9 * Math.Max(Math.Max(1, Math.Max(Math.Abs(pickPt.X), Math.Abs(pickPt.Y))), Math.Max(v[2] - v[0], v[3] - v[1]));
                    foreach (var l in HatchBoundary.ToHatchLoops(res))
                    {
                        var k = loops.FindIndex(m => SameLoop(m, l, tol));
                        if (k >= 0) loops.RemoveAt(k);
                        else loops.Add(l);
                    }
                    Preview();
                }
                else
                {
                    var ids = await ed.GetSelection("Select closed objects", new AskOpts { Fresh = true });
                    ed.ClearSelection();
                    foreach (var id in ids)
                    {
                        if (ed.Drawing!.Get(id) is not { } e) continue;
                        if (CmdUtil.LoopFromEntity(e) is { } l)
                        {
                            loops.Add(l);
                            selected.Add(id);
                        }
                    }
                    if (loops.Count == 0)
                    {
                        ed.Ui.Log("Select closed polylines, circles, ellipses or splines.", "error");
                        mode = "pick";
                        continue;
                    }
                    break;
                }
            }
            if (loops.Count == 0) return;
            var pattern = st.Pattern;
            var scale = st.Scale;
            var angle = st.Angle;
            ed.Commit("Hatch", () =>
            {
                var h = (HatchEntity)ed.Drawing!.Add(ed.Make(new HatchEntity
                {
                    Loops = loops,
                    Pattern = pattern,
                    Scale = scale,
                    Angle = angle,
                }));
                PlaceBehindBoundary(ed, h.Id, loops, selected);
            });
        }
        finally
        {
            ed.Ui.ShowHatchPanel(null, null);
        }
    }

    private static List<Entity> PendingPreview(Editor ed, HatchSettings st, List<List<double>> loops) =>
        loops.Count > 0
            ? [ed.Make(new HatchEntity { Loops = loops, Pattern = st.Pattern, Scale = st.Scale, Angle = st.Angle })]
            : new List<Entity>();

    private static async Task HatchSettingsPrompt(Editor ed, HatchSettings st)
    {
        var name = await ed.GetString("Pattern name", new AskOpts { DefaultText = st.Pattern });
        var pat = name.Length > 0 ? HatchPattern.Get(name) : null;
        if (pat != null) st.Pattern = pat.Name;
        else if (name.Length > 0)
        {
            var list = string.Join(", ", HatchPattern.Names());
            ed.Ui.Log(Loc.F("There is no hatch pattern named \"{0}\". Patterns: {1}.", name, list), "error");
        }
        var s = await ed.GetNumber("Pattern scale", new AskOpts { Default = st.Scale });
        if (s?.Num is { } sv && double.IsFinite(sv) && sv > 0) st.Scale = sv;
        var a = await ed.GetAngle("Pattern angle", new AskOpts { Default = st.Angle });
        if (a?.Num is { } av) st.Angle = av;
    }

    public static IReadOnlyList<CommandDef> All =>
    [
        TEXT, MTEXT, DIMLINEAR, DIMALIGNED, DIMANGULAR, DIMRADIUS, DIMDIAMETER, DIMORDINATE,
        DIMCONTINUE, DIMBASELINE, DIM, LEADER, HATCH,
    ];
}
