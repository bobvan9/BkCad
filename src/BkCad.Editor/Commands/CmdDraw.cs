// Ported from reference/everything/src/cad/src/editor/commands/draw.js (AGPL-3.0-only).
//
// Drawing commands: lines, polylines, circles, arcs, shapes, curves, points.

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor.Commands;

public static class CmdDraw
{
    private const string Collinear = "The three points are in line (or repeated). Pick a point off that line.";
    private const string ZeroRadius = "The radius must be greater than zero.";
    private const string Axis = "The axis must have a length.";

    private static LineEntity Line(Editor ed, Pt a, Pt b) =>
        ed.Make(new LineEntity { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y });

    // LINE ------------------------------------------------------------------

    public static readonly CommandDef LINE = new()
    {
        Name = "LINE", Aliases = ["L"], Label = "Line", Icon = "line",
        Run = (ed, _) => RunLine(ed),
    };

    private static async Task RunLine(Editor ed)
    {
        var firstAns = await ed.GetPoint("First point (Enter to continue from the last point)");
        if (firstAns == null)
        {
            if (ed.LastLineEnd is not { } last) return;
            firstAns = Answer.FromPoint(last);
        }
        if (firstAns.Point is not { } first) return;
        var pts = new List<Pt> { first };
        var ids = new List<int>();
        for (;;)
        {
            var prev = pts[^1];
            var options = pts.Count >= 3 ? Input.Opts("Close", "Undo") : Input.Opts("Undo");
            var r = await ed.GetPoint("Next point", new AskOpts
            {
                Base = prev,
                Options = options,
                Preview = p => new List<Entity> { Line(ed, prev, p) },
            });
            if (r == null) break;
            if (r.Option == "undo")
            {
                if (ids.Count > 0)
                {
                    var id = ids[^1];
                    ids.RemoveAt(ids.Count - 1);
                    ed.Commit("Undo segment", () => ed.Drawing!.Remove(id));
                }
                if (pts.Count > 1) pts.RemoveAt(pts.Count - 1);
                ed.LastLineEnd = pts[^1];
                continue;
            }
            if (r.Option == "close")
            {
                ed.Commit("Line", () => ids.Add(ed.Drawing!.Add(Line(ed, prev, first)).Id));
                ed.LastLineEnd = first;
                break;
            }
            if (r.Point is not { } rp) break;
            ed.Commit("Line", () => ids.Add(ed.Drawing!.Add(Line(ed, prev, rp)).Id));
            pts.Add(rp);
            ed.LastLineEnd = rp;
        }
    }

    // XLINE -----------------------------------------------------------------

    public static readonly CommandDef XLINE = new()
    {
        Name = "XLINE", Aliases = ["XL"], Label = "Construction line", Icon = "xline",
        Run = (ed, _) => RunXline(ed),
    };

    private static async Task RunXline(Editor ed)
    {
        var r = await ed.GetPoint("Point", new AskOpts { Options = Input.Opts("Hor", "Ver", "Ang") });
        if (r == null) return;
        double? fixedAng = null;
        if (r.Option == "hor") fixedAng = 0;
        else if (r.Option == "ver") fixedAng = Math.PI / 2;
        else if (r.Option == "ang")
        {
            var a = await ed.GetAngle("Angle of construction line", new AskOpts { Default = 0 });
            if (a?.Num is not { } av) return;
            fixedAng = av;
        }
        if (fixedAng is { } fa)
        {
            for (;;)
            {
                var p = await ed.GetPoint("Through point", new AskOpts
                {
                    Preview = c => new List<Entity> { ed.Make(new XLineEntity { X = c.X, Y = c.Y, Dx = Math.Cos(fa), Dy = Math.Sin(fa) }) },
                });
                if (p?.Point is not { } pp) return;
                ed.Commit("Construction line", () => ed.Drawing!.Add(ed.Make(new XLineEntity { X = pp.X, Y = pp.Y, Dx = Math.Cos(fa), Dy = Math.Sin(fa) })));
            }
        }
        if (r.Point is not { } basePt) return;
        XLineEntity? Mk(Pt c)
        {
            var l = CmdUtil.Dist(basePt, c);
            return l < 1e-12 ? null : ed.Make(new XLineEntity { X = basePt.X, Y = basePt.Y, Dx = (c.X - basePt.X) / l, Dy = (c.Y - basePt.Y) / l });
        }
        for (;;)
        {
            var p = await ed.GetPoint("Through point", new AskOpts
            {
                Base = basePt,
                Preview = c => Mk(c) is { } e ? new List<Entity> { e } : new List<Entity>(),
            });
            if (p?.Point is not { } pp) return;
            if (Mk(pp) is { } xl) ed.Commit("Construction line", () => ed.Drawing!.Add(xl));
        }
    }

    // RAY -------------------------------------------------------------------

    public static readonly CommandDef RAY = new()
    {
        Name = "RAY", Label = "Ray", Icon = "ray",
        Run = (ed, _) => RunRay(ed),
    };

    private static async Task RunRay(Editor ed)
    {
        var baseAns = await ed.GetPoint("Start point");
        if (baseAns?.Point is not { } basePt) return;
        RayEntity? Mk(Pt c)
        {
            var l = CmdUtil.Dist(basePt, c);
            return l < 1e-12 ? null : ed.Make(new RayEntity { X = basePt.X, Y = basePt.Y, Dx = (c.X - basePt.X) / l, Dy = (c.Y - basePt.Y) / l });
        }
        for (;;)
        {
            var p = await ed.GetPoint("Through point", new AskOpts
            {
                Base = basePt,
                Preview = c => Mk(c) is { } e ? new List<Entity> { e } : new List<Entity>(),
            });
            if (p?.Point is not { } pp) return;
            if (Mk(pp) is { } ray) ed.Commit("Ray", () => ed.Drawing!.Add(ray));
        }
    }

    // PLINE -----------------------------------------------------------------

    public static readonly CommandDef PLINE = new()
    {
        Name = "PLINE", Aliases = ["PL", "POLYLINE"], Label = "Polyline", Icon = "polyline",
        Run = (ed, _) => RunPline(ed),
    };

    private static async Task RunPline(Editor ed)
    {
        var firstAns = await ed.GetPoint("Start point");
        if (firstAns?.Point is not { } first) return;
        var drawing = ed.Drawing;
        var verts = new List<(Pt P, double B)> { (first, 0) };
        var arcMode = false;
        var width = ed.CmdState.PlineWidth ?? 0;

        PolylineEntity Build((Pt P, double B)? extra = null, bool closed = false)
        {
            var all = extra is { } x ? new List<(Pt P, double B)>(verts) { x } : verts;
            var pts = new List<double>(all.Count * 3);
            foreach (var v in all) { pts.Add(v.P.X); pts.Add(v.P.Y); pts.Add(v.B); }
            return ed.Make(new PolylineEntity { Pts = pts, Closed = closed, Width = width });
        }

        // Escape keeps the segments drawn so far, as LINE does (unless the
        // drawing itself was switched or closed).
        void KeepOnCancel()
        {
            if (verts.Count >= 2 && ed.Doc?.Drawing == drawing)
                ed.Commit("Polyline", () => ed.Drawing!.Add(Build()));
        }

        double ArcBulge(Pt p)
        {
            var last = verts[^1].P;
            var t = CmdUtil.EndTangent(verts) ?? (1.0, 0.0);
            return CmdUtil.TangentBulge(last, t.Item1, t.Item2, p);
        }

        // No arc leaves along the tangent and ends straight behind it (it would
        // be a circle of infinite radius).
        bool Behind(Pt p)
        {
            var last = verts[^1].P;
            var t = CmdUtil.EndTangent(verts) ?? (1.0, 0.0);
            var cx = p.X - last.X;
            var cy = p.Y - last.Y;
            var cl = Math.Sqrt(cx * cx + cy * cy);
            return cl > 1e-12 && Math.Abs(t.Item1 * cy - t.Item2 * cx) <= 1e-9 * cl && t.Item1 * cx + t.Item2 * cy < 0;
        }

        bool RejectBehind(Pt p)
        {
            if (!arcMode || !Behind(p)) return false;
            ed.Ui.Log("The arc cannot end straight behind its start direction.", "error");
            return true;
        }

        for (;;)
        {
            var last = verts[^1].P;
            var options = arcMode ? Input.Opts("Line", "Close", "Undo", "Width") : Input.Opts("Arc", "Close", "Undo", "Width");
            if (verts.Count < 2) options.RemoveAt(1);
            Answer? r;
            try
            {
                r = await ed.GetPoint(arcMode ? "Arc end point" : "Next point", new AskOpts
                {
                    Base = last,
                    Options = options,
                    Preview = p =>
                    {
                        var b = arcMode && !Behind(p) ? ArcBulge(p) : 0;
                        var tmp = new List<(Pt P, double B)>(verts);
                        tmp[^1] = (tmp[^1].P, b);
                        var pts = new List<double>(tmp.Count * 3 + 2);
                        foreach (var v in tmp) { pts.Add(v.P.X); pts.Add(v.P.Y); pts.Add(v.B); }
                        pts.Add(p.X); pts.Add(p.Y); pts.Add(0);
                        return new List<Entity> { ed.Make(new PolylineEntity { Pts = pts, Closed = false, Width = width }) };
                    },
                });
            }
            catch (CancelError)
            {
                KeepOnCancel();
                throw;
            }
            if (r == null) break;
            if (r.Option == "arc") { arcMode = true; continue; }
            if (r.Option == "line") { arcMode = false; continue; }
            if (r.Option == "undo")
            {
                if (verts.Count > 1)
                {
                    verts.RemoveAt(verts.Count - 1);
                    verts[^1] = (verts[^1].P, 0);
                }
                continue;
            }
            if (r.Option == "width")
            {
                Answer? w;
                try
                {
                    w = await ed.GetDistance("Width", new AskOpts { Default = width });
                }
                catch (CancelError)
                {
                    KeepOnCancel();
                    throw;
                }
                if (w?.Num is { } wv && wv >= 0)
                {
                    ed.CmdState.PlineWidth = wv;
                    width = wv;
                }
                else if (w?.Num != null)
                {
                    ed.Ui.Log("The width cannot be negative.", "error");
                }
                continue;
            }
            if (r.Option == "close")
            {
                if (RejectBehind(first)) continue;
                if (arcMode) verts[^1] = (verts[^1].P, ArcBulge(first));
                var pts = new List<double>(verts.Count * 3);
                foreach (var v in verts) { pts.Add(v.P.X); pts.Add(v.P.Y); pts.Add(v.B); }
                ed.Commit("Polyline", () => ed.Drawing!.Add(ed.Make(new PolylineEntity { Pts = pts, Closed = true, Width = width })));
                return;
            }
            if (r.Point is not { } rp) continue;
            if (RejectBehind(rp)) continue;
            verts[^1] = (verts[^1].P, arcMode ? ArcBulge(rp) : 0);
            verts.Add((rp, 0));
        }
        if (verts.Count >= 2) ed.Commit("Polyline", () => ed.Drawing!.Add(Build()));
    }

    // RECTANG ---------------------------------------------------------------

    public static readonly CommandDef RECTANG = new()
    {
        Name = "RECTANG", Aliases = ["REC", "RECTANGLE"], Label = "Rectangle", Icon = "rectangle",
        Run = (ed, _) => RunRectang(ed),
    };

    private static async Task RunRectang(Editor ed)
    {
        // The fillet radius stays for later rectangles until it is set back to zero.
        var fillet = ed.CmdState.RectFillet ?? 0;
        if (fillet > 0) ed.Ui.Log(Loc.F("Current fillet radius: {0}", Units.FormatLinear(fillet, ed.Header)), "muted");
        var a = await ed.GetPoint("First corner", new AskOpts { Options = Input.Opts("Fillet") });
        for (;;)
        {
            if (a == null) return;
            if (a.Option == "fillet")
            {
                Answer? r;
                for (;;)
                {
                    r = await ed.GetDistance("Fillet radius for rectangles", new AskOpts { Default = ed.CmdState.RectFillet ?? 0 });
                    if (!(r?.Num is { } rv0 && rv0 < 0)) break;
                    ed.Ui.Log("The fillet radius cannot be negative.", "error");
                }
                if (r?.Num is { } rv)
                {
                    ed.CmdState.RectFillet = rv;
                    fillet = rv;
                }
                a = await ed.GetPoint("First corner", new AskOpts { Options = Input.Opts("Fillet") });
                continue;
            }
            if (a.Option != null) return;
            break;
        }
        if (a.Point is not { } aP) return;

        PolylineEntity Rect(Pt b)
        {
            var x0 = Math.Min(aP.X, b.X);
            var x1 = Math.Max(aP.X, b.X);
            var y0 = Math.Min(aP.Y, b.Y);
            var y1 = Math.Max(aP.Y, b.Y);
            var w = x1 - x0;
            var h = y1 - y0;
            var r = Math.Min(fillet, Math.Min(w / 2, h / 2));
            if (r > 1e-12)
            {
                var k = Math.Tan(Math.PI / 8);
                return ed.Make(new PolylineEntity
                {
                    Pts =
                    [
                        x0 + r, y0, 0, x1 - r, y0, k, x1, y0 + r, 0, x1, y1 - r, k,
                        x1 - r, y1, 0, x0 + r, y1, k, x0, y1 - r, 0, x0, y0 + r, k,
                    ],
                    Closed = true,
                    Width = 0,
                });
            }
            return ed.Make(new PolylineEntity { Pts = [x0, y0, 0, x1, y0, 0, x1, y1, 0, x0, y1, 0], Closed = true, Width = 0 });
        }

        for (;;)
        {
            var b = await ed.GetPoint("Other corner", new AskOpts
            {
                Base = aP,
                Rubber = false,
                Options = Input.Opts("Dimensions"),
                Preview = p => new List<Entity> { Rect(p) },
            });
            if (b == null) return;
            if (b.Option == "dimensions")
            {
                var w = await PositiveDistance(ed, "Length", ed.CmdState.RectW ?? 10);
                if (w == null) return;
                var h = await PositiveDistance(ed, "Width", ed.CmdState.RectH ?? 10);
                if (h == null) return;
                ed.CmdState.RectW = w;
                ed.CmdState.RectH = h;
                var c = await ed.GetPoint("Pick the side for the other corner", new AskOpts
                {
                    Base = aP,
                    Rubber = false,
                    Preview = p => new List<Entity>
                    {
                        Rect(new Pt(aP.X + Sgn(p.X - aP.X) * w.Value, aP.Y + Sgn(p.Y - aP.Y) * h.Value)),
                    },
                });
                if (c?.Point is not { } cP) return;
                var q = new Pt(aP.X + Sgn(cP.X - aP.X) * w.Value, aP.Y + Sgn(cP.Y - aP.Y) * h.Value);
                ed.Commit("Rectangle", () => ed.Drawing!.Add(Rect(q)));
                return;
            }
            if (b.Point is not { } bP) return;
            if (Math.Abs(bP.X - aP.X) < 1e-12 || Math.Abs(bP.Y - aP.Y) < 1e-12)
            {
                ed.Ui.Log("The rectangle needs a width and a height.", "error");
                continue;
            }
            ed.Commit("Rectangle", () => ed.Drawing!.Add(Rect(bP)));
            return;
        }
    }

    private static double Sgn(double v) => Math.Sign(v == 0 ? 1 : v);

    /// <summary>Ask for a distance greater than zero; null when cancelled.</summary>
    private static async Task<double?> PositiveDistance(Editor ed, string prompt, double def)
    {
        for (;;)
        {
            var d = await ed.GetDistance(prompt, new AskOpts { Default = def });
            if (d?.Num is not { } v) return null;
            if (v > 0) return v;
            ed.Ui.Log(Loc.F("The {0} must be greater than zero.", Loc.IsZh ? Loc.T(prompt) : prompt.ToLowerInvariant()), "error");
        }
    }

    // POLYGON ---------------------------------------------------------------

    public static readonly CommandDef POLYGON = new()
    {
        Name = "POLYGON", Aliases = ["POL"], Label = "Polygon", Icon = "polygon",
        Run = (ed, _) => RunPolygon(ed),
    };

    private static async Task RunPolygon(Editor ed)
    {
        var nAns = await ed.GetNumber("Number of sides", new AskOpts { Default = ed.CmdState.PolySides ?? 6, Min = 3, Max = 1024 });
        if (nAns?.Num is not { } n || !double.IsFinite(n)) return;
        var sides = (int)Math.Floor(n + 0.5);
        ed.CmdState.PolySides = sides;
        var cAns = await ed.GetPoint("Center of polygon", new AskOpts { Options = Input.Opts("Edge") });
        if (cAns == null) return;
        if (cAns.Option == "edge")
        {
            var aAns = await ed.GetPoint("First endpoint of edge");
            if (aAns?.Point is not { } a) return;
            PolylineEntity Mk(Pt b)
            {
                var len = CmdUtil.Dist(a, b);
                var ang = CmdUtil.AngleOf(a, b);
                var R = len / (2 * Math.Sin(Math.PI / sides));
                var ctr = CmdUtil.Polar(CmdUtil.Polar(a, ang, len / 2), ang + Math.PI / 2, len / (2 * Math.Tan(Math.PI / sides)));
                var a0 = CmdUtil.AngleOf(ctr, a);
                return ed.Make(new PolylineEntity { Pts = CmdUtil.PolygonPoints(ctr, sides, R, a0, false), Closed = true, Width = 0 });
            }
            var b2 = await PointAwayFrom(ed, "Second endpoint of edge", a, new AskOpts
            {
                Preview = p => CmdUtil.Dist(a, p) > 1e-12 ? new List<Entity> { Mk(p) } : new List<Entity>(),
            }, "The edge must have a length.");
            if (b2 == null) return;
            ed.Commit("Polygon", () => ed.Drawing!.Add(Mk(b2.Value)));
            return;
        }
        if (cAns.Option != null) return;
        if (cAns.Point is not { } c) return;
        var mode = await ed.GetKeyword("Placement", new List<PromptOption>
        {
            new("I", "Inscribed in circle", "i"),
            new("C", "Circumscribed about circle", "c"),
        }, ed.CmdState.PolyMode ?? "i");
        if (mode == null) return;
        ed.CmdState.PolyMode = mode;
        var circ = mode == "c";
        PolylineEntity Mk2(double r, double angle) => ed.Make(new PolylineEntity { Pts = CmdUtil.PolygonPoints(c, sides, r, angle, circ), Closed = true, Width = 0 });
        for (;;)
        {
            // A picked point sets the size and rotation; a typed radius draws the
            // bottom edge horizontal, as in AutoCAD.
            var r = await ed.AskValue("distance", "Radius of circle", new AskOpts
            {
                Base = c,
                Preview = p => CmdUtil.Dist(c, p) > 1e-12 ? new List<Entity> { Mk2(CmdUtil.Dist(c, p), CmdUtil.AngleOf(c, p)) } : new List<Entity>(),
            });
            if (r == null || r.Option != null) return;
            var typed = r.Num != null;
            var radius = typed ? r.Num!.Value : CmdUtil.Dist(c, r.Point!.Value);
            if (!(radius > 1e-12))
            {
                ed.Ui.Log(ZeroRadius, "error");
                continue;
            }
            var angle = typed ? -Math.PI / 2 - (circ ? 0 : Math.PI / sides) : CmdUtil.AngleOf(c, r.Point!.Value);
            ed.Commit("Polygon", () => ed.Drawing!.Add(Mk2(radius, angle)));
            return;
        }
    }

    // CIRCLE ----------------------------------------------------------------

    public static readonly CommandDef CIRCLE = new()
    {
        Name = "CIRCLE", Aliases = ["C"], Label = "Circle", Icon = "circle",
        Run = (ed, args) => RunCircle(ed, args as string),
    };

    private static async Task RunCircle(Editor ed, string? mode)
    {
        Answer? cAns = null;
        if (mode == null)
        {
            var options = Input.Opts("3P", "2P");
            options.Add(new PromptOption("T", "Ttr (tangent tangent radius)", "ttr"));
            cAns = await ed.GetPoint("Center point", new AskOpts { Options = options });
            if (cAns == null) return;
            mode = cAns.Option ?? "cr";
        }
        if (mode == "3p")
        {
            var aAns = await ed.GetPoint("First point on circle");
            if (aAns?.Point is not { } a) return;
            var bAns = await ed.GetPoint("Second point on circle", new AskOpts { Base = a });
            if (bAns?.Point is not { } b) return;
            for (;;)
            {
                var pAns = await ed.GetPoint("Third point on circle", new AskOpts
                {
                    Base = b,
                    Preview = p => CmdUtil.Circle3(a, b, p) is { } k
                        ? new List<Entity> { ed.Make(new CircleEntity { Cx = k.Cx, Cy = k.Cy, R = k.R }) }
                        : new List<Entity>(),
                });
                if (pAns?.Point is not { } p) return;
                if (CmdUtil.Circle3(a, b, p) is { } k2)
                {
                    ed.Commit("Circle", () => ed.Drawing!.Add(ed.Make(new CircleEntity { Cx = k2.Cx, Cy = k2.Cy, R = k2.R })));
                    return;
                }
                ed.Ui.Log(Collinear, "error");
            }
        }
        if (mode == "2p")
        {
            var aAns = await ed.GetPoint("First end point of diameter");
            if (aAns?.Point is not { } a) return;
            CircleEntity Mk(Pt p) => ed.Make(new CircleEntity { Cx = (a.X + p.X) / 2, Cy = (a.Y + p.Y) / 2, R = CmdUtil.Dist(a, p) / 2 });
            var b = await PointAwayFrom(ed, "Second end point of diameter", a, new AskOpts
            {
                Preview = p => CmdUtil.Dist(a, p) > 1e-12 ? new List<Entity> { Mk(p) } : new List<Entity>(),
            }, "The diameter must be greater than zero.");
            if (b == null) return;
            ed.Commit("Circle", () => ed.Drawing!.Add(Mk(b.Value)));
            return;
        }
        if (mode == "ttr")
        {
            var filter = new AskOpts { Filter = e => e is LineEntity or CircleEntity or ArcEntity };
            var e1 = await ed.GetEntity("First tangent object (line, circle or arc)", filter);
            if (e1 == null || e1.Option != null || e1.Entity is not { } r1) return;
            var e2 = await ed.GetEntity("Second tangent object", filter);
            if (e2 == null || e2.Option != null || e2.Entity is not { } r2) return;
            double radius;
            for (;;)
            {
                var rAns = await ed.GetDistance("Radius of circle", new AskOpts { Default = ed.CmdState.LastRadius ?? 10 });
                if (rAns?.Num is not { } rv) return;
                if (rv > 0) { radius = rv; break; }
                ed.Ui.Log(ZeroRadius, "error");
            }
            var k = CmdUtil.CircleTTR(r1.Ent, new Pt(r1.X, r1.Y), r2.Ent, new Pt(r2.X, r2.Y), radius);
            if (k == null)
            {
                ed.Ui.Log("No circle with that radius touches both objects.", "error");
                return;
            }
            ed.CmdState.LastRadius = radius;
            var kk = k.Value;
            ed.Commit("Circle", () => ed.Drawing!.Add(ed.Make(new CircleEntity { Cx = kk.Cx, Cy = kk.Cy, R = kk.R })));
            return;
        }
        if (cAns?.Point is not { } c)
        {
            cAns = await ed.GetPoint("Center point");
            if (cAns?.Point is not { } c2) return;
            c = c2;
        }
        var diameter = mode == "cd";
        for (;;)
        {
            var dflt = ed.CmdState.LastRadius is { } lr ? (diameter ? lr * 2 : lr) : (double?)null;
            CircleEntity Mk(Pt p) => ed.Make(new CircleEntity { Cx = c.X, Cy = c.Y, R = diameter ? CmdUtil.Dist(c, p) / 2 : CmdUtil.Dist(c, p) });
            var r = await ed.GetDistance(diameter ? "Diameter of circle" : "Radius of circle", new AskOpts
            {
                Base = c,
                Default = dflt,
                Options = diameter ? Input.Opts("Radius") : Input.Opts("Diameter"),
                Preview = p => CmdUtil.Dist(c, p) > 1e-12 ? new List<Entity> { Mk(p) } : new List<Entity>(),
            });
            if (r == null) return;
            if (r.Option == "diameter") { diameter = true; continue; }
            if (r.Option == "radius") { diameter = false; continue; }
            if (r.Num is not { } val) return;
            var rad = diameter ? val / 2 : val;
            if (!(rad > 0))
            {
                ed.Ui.Log("The radius must be greater than zero.", "error");
                continue;
            }
            ed.CmdState.LastRadius = rad;
            ed.Commit("Circle", () => ed.Drawing!.Add(ed.Make(new CircleEntity { Cx = c.X, Cy = c.Y, R = rad })));
            return;
        }
    }

    // ARC -------------------------------------------------------------------

    public static readonly CommandDef ARC = new()
    {
        Name = "ARC", Aliases = ["A"], Label = "Arc", Icon = "arc",
        Run = (ed, args) => RunArc(ed, args as string),
    };

    private static async Task RunArc(Editor ed, string? mode)
    {
        if (mode == "cse") { await ArcCenterFirst(ed); return; }
        var sAns = await ed.GetPoint("Start point", new AskOpts { Options = Input.Opts("Center") });
        if (sAns == null) return;
        if (sAns.Option == "center") { await ArcCenterFirst(ed); return; }
        if (sAns.Point is not { } s) return;
        if (mode == "sce") { await ArcStartCenter(ed, s); return; }
        if (mode == "ser") { await ArcStartEndRadius(ed, s); return; }
        var mAns = await ed.GetPoint("Second point", new AskOpts { Base = s, Options = Input.Opts("Center", "End") });
        if (mAns == null) return;
        if (mAns.Option == "center") { await ArcStartCenter(ed, s); return; }
        if (mAns.Option == "end") { await ArcStartEndRadius(ed, s); return; }
        if (mAns.Point is not { } m) return;
        for (;;)
        {
            var eAns = await ed.GetPoint("End point", new AskOpts
            {
                Base = m,
                Preview = p => CmdUtil.Arc3(s, m, p) is { } a
                    ? new List<Entity> { ed.Make(new ArcEntity { Cx = a.Cx, Cy = a.Cy, R = a.R, Start = a.Start, End = a.End }) }
                    : new List<Entity>(),
            });
            if (eAns?.Point is not { } e) return;
            if (CmdUtil.Arc3(s, m, e) is { } arc)
            {
                ed.Commit("Arc", () => ed.Drawing!.Add(ed.Make(new ArcEntity { Cx = arc.Cx, Cy = arc.Cy, R = arc.R, Start = arc.Start, End = arc.End })));
                return;
            }
            ed.Ui.Log(Collinear, "error");
        }
    }

    private static async Task ArcCenterFirst(Editor ed)
    {
        var cAns = await ed.GetPoint("Center point");
        if (cAns?.Point is not { } c) return;
        var s = await PointAwayFrom(ed, "Start point", c);
        if (s is { } sp) await FinishCenterArc(ed, c, sp);
    }

    private static async Task ArcStartCenter(Editor ed, Pt s)
    {
        var c = await PointAwayFrom(ed, "Center point", s);
        if (c is { } cp) await FinishCenterArc(ed, cp, s);
    }

    /// <summary>Ask for a point that is not on base (a zero size); null when cancelled.</summary>
    private static async Task<Pt?> PointAwayFrom(Editor ed, string prompt, Pt basePt, AskOpts? opts = null, string? why = null)
    {
        for (;;)
        {
            var o = (opts ?? new AskOpts()).Clone();
            o.Base = basePt;
            var p = await ed.GetPoint(prompt, o);
            if (p?.Point is not { } pp) return null;
            if (CmdUtil.Dist(basePt, pp) > 1e-12) return pp;
            ed.Ui.Log(why ?? ZeroRadius, "error");
        }
    }

    private static async Task FinishCenterArc(Editor ed, Pt c, Pt s)
    {
        var r = CmdUtil.Dist(c, s);
        var a0 = CmdUtil.AngleOf(c, s);
        ArcEntity Mk(Pt p) => ed.Make(new ArcEntity { Cx = c.X, Cy = c.Y, R = r, Start = CmdUtil.Norm(a0), End = CmdUtil.Norm(CmdUtil.AngleOf(c, p)) });
        var eAns = await ed.GetPoint("End point (hold the direction counter-clockwise)", new AskOpts
        {
            Base = c,
            Preview = p => new List<Entity> { Mk(p) },
        });
        if (eAns?.Point is not { } e) return;
        ed.Commit("Arc", () => ed.Drawing!.Add(Mk(e)));
    }

    private static async Task ArcStartEndRadius(Editor ed, Pt s)
    {
        Pt e;
        for (;;)
        {
            var eAns = await ed.GetPoint("End point", new AskOpts { Base = s });
            if (eAns?.Point is not { } ep) return;
            if (CmdUtil.Dist(s, ep) > 1e-12) { e = ep; break; }
            ed.Ui.Log("The end point must differ from the start point.", "error");
        }
        // A negative radius gives the major arc, as in AutoCAD.
        ArcEntity MkR(double signed)
        {
            var r = Math.Max(CmdUtil.Dist(s, e) / 2, Math.Abs(signed));
            // Centre on the left of start->end for a counter-clockwise minor arc,
            // on the right for the major one.
            var mx = (s.X + e.X) / 2;
            var my = (s.Y + e.Y) / 2;
            var half = CmdUtil.Dist(s, e) / 2;
            var h = (signed == 0 ? 1 : Math.Sign(signed)) * Math.Sqrt(Math.Max(0, r * r - half * half));
            var ux = (e.X - s.X) / (2 * half);
            var uy = (e.Y - s.Y) / (2 * half);
            var cx = mx - uy * h;
            var cy = my + ux * h;
            return ed.Make(new ArcEntity { Cx = cx, Cy = cy, R = r, Start = CmdUtil.Norm(Math.Atan2(s.Y - cy, s.X - cx)), End = CmdUtil.Norm(Math.Atan2(e.Y - cy, e.X - cx)) });
        }
        for (;;)
        {
            var rAns = await ed.GetDistance("Radius", new AskOpts
            {
                Base = s,
                Preview = p => new List<Entity> { MkR(CmdUtil.Dist(s, p)) },
            });
            if (rAns?.Num is not { } rv) return;
            // A radius under half the chord cannot reach both ends.
            if (Math.Abs(rv) >= CmdUtil.Dist(s, e) / 2 - 1e-9)
            {
                ed.Commit("Arc", () => ed.Drawing!.Add(MkR(rv)));
                return;
            }
            ed.Ui.Log(Loc.F("The radius must be at least {0}.", Units.FormatLinear(CmdUtil.Dist(s, e) / 2, ed.Header)), "error");
        }
    }

    // ELLIPSE ---------------------------------------------------------------

    public static readonly CommandDef ELLIPSE = new()
    {
        Name = "ELLIPSE", Aliases = ["EL"], Label = "Ellipse", Icon = "ellipse",
        Run = (ed, args) => RunEllipse(ed, args as string),
    };

    private static async Task RunEllipse(Editor ed, string? mode)
    {
        var arc = mode == "arc";
        var center = mode == "center";
        Pt? c = null;
        double mx = 0, my = 0, axis0 = 0;
        if (!center)
        {
            var aAns = await ed.GetPoint(arc ? "Axis end point of elliptical arc" : "Axis end point",
                new AskOpts { Options = arc ? Input.Opts("Center") : Input.Opts("Arc", "Center") });
            if (aAns == null) return;
            if (aAns.Option == "arc")
            {
                await RunEllipse(ed, "arc");
                return;
            }
            if (aAns.Option == "center") center = true;
            else
            {
                if (aAns.Point is not { } a) return;
                var b = await PointAwayFrom(ed, "Other end point of axis", a, null, Axis);
                if (b == null) return;
                c = new Pt((a.X + b.Value.X) / 2, (a.Y + b.Value.Y) / 2);
                mx = b.Value.X - c.Value.X;
                my = b.Value.Y - c.Value.Y;
                axis0 = CmdUtil.AngleOf(c.Value, a);
            }
        }
        if (center)
        {
            var cAns = await ed.GetPoint("Center of ellipse");
            if (cAns?.Point is not { } cp) return;
            c = cp;
            var e = await PointAwayFrom(ed, "Axis end point", cp, null, Axis);
            if (e == null) return;
            mx = e.Value.X - cp.X;
            my = e.Value.Y - cp.Y;
            axis0 = CmdUtil.AngleOf(cp, e.Value);
        }
        var ccx = c!.Value;
        var major = Math.Sqrt(mx * mx + my * my);
        if (major < 1e-12) return;
        EllipseEntity MkFull(double d)
        {
            var ratio = d / major;
            var ax = mx;
            var ay = my;
            if (ratio > 1)
            {
                // The second distance is the longer axis: swap.
                ax = -my / major * d;
                ay = mx / major * d;
                ratio = 1 / ratio;
            }
            return ed.Make(new EllipseEntity
            {
                Cx = ccx.X, Cy = ccx.Y, Mx = ax, My = ay, Ratio = Math.Max(1e-6, ratio), Start = 0, End = CmdUtil.Tau,
            });
        }
        double Perp(Pt p) => Math.Abs(-(my / major) * (p.X - ccx.X) + (mx / major) * (p.Y - ccx.Y));
        // A typed value is the distance itself; a picked point counts by its distance from the major axis.
        double d2;
        for (;;)
        {
            var pickD = await ed.AskValue("distance", "Distance to other axis", new AskOpts
            {
                Base = ccx,
                Preview = p => Perp(p) > 1e-12 ? new List<Entity> { MkFull(Perp(p)) } : new List<Entity>(),
            });
            if (pickD == null || pickD.Option != null) return;
            d2 = pickD.Num is { } dv ? dv : Perp(pickD.Point!.Value);
            if (d2 > 1e-12) break;
            ed.Ui.Log(Axis, "error");
        }
        var full = MkFull(d2);
        if (!arc)
        {
            ed.Commit("Ellipse", () => ed.Drawing!.Add(full));
            return;
        }
        var L = Math.Sqrt(full.Mx * full.Mx + full.My * full.My);
        var ux = full.Mx / L;
        var uy = full.My / L;
        double ParamOf(Pt p)
        {
            var x = (p.X - ccx.X) * ux + (p.Y - ccx.Y) * uy;
            var y = -(p.X - ccx.X) * uy + (p.Y - ccx.Y) * ux;
            return CmdUtil.Norm(Math.Atan2(y / full.Ratio, x));
        }
        // Typed angles count from the first axis end point; picked points by their direction.
        Pt ParamPoint(Answer r) => r.Num is { } rn ? CmdUtil.Polar(ccx, axis0 + rn, 1) : r.Point!.Value;
        var sAns = await ed.AskValue("angle", "Start angle", new AskOpts { Base = ccx });
        if (sAns == null || sAns.Option != null) return;
        var t0 = ParamOf(ParamPoint(sAns));
        var eAns = await ed.AskValue("angle", "End angle", new AskOpts
        {
            Base = ccx,
            Preview = p =>
            {
                var prev = (EllipseEntity)full.Clone();
                prev.Start = t0;
                prev.End = ParamOf(p);
                return new List<Entity> { prev };
            },
        });
        if (eAns == null || eAns.Option != null) return;
        var t1 = ParamOf(ParamPoint(eAns));
        ed.Commit("Elliptical arc", () => ed.Drawing!.Add(ed.Make(new EllipseEntity
        {
            Cx = ccx.X, Cy = ccx.Y, Mx = full.Mx, My = full.My, Ratio = full.Ratio, Start = t0, End = t1,
        })));
    }

    // SPLINE ----------------------------------------------------------------

    public static readonly CommandDef SPLINE = new()
    {
        Name = "SPLINE", Aliases = ["SPL"], Label = "Spline", Icon = "spline",
        Run = (ed, _) => RunSpline(ed),
    };

    private static async Task RunSpline(Editor ed)
    {
        var fit = new List<double>();
        var firstAns = await ed.GetPoint("First point");
        if (firstAns?.Point is not { } first) return;
        fit.Add(first.X);
        fit.Add(first.Y);
        SplineEntity? Mk(Pt? extra = null, bool closed = false)
        {
            var f = new List<double>(fit);
            if (extra is { } x) { f.Add(x.X); f.Add(x.Y); }
            if (f.Count < 4) return null;
            try
            {
                // No curve (null) when every fit point is the same.
                var g = Spline.FromFitPoints(f, closed);
                return g == null ? null : ed.Make(new SplineEntity { Degree = g.Degree, Ctrl = g.Ctrl, Knots = g.Knots, Fit = f, Closed = closed });
            }
            catch (Exception err)
            {
                Diagnostics.Report("Spline from fit points failed", err);
                return null;
            }
        }
        for (;;)
        {
            var last = new Pt(fit[^2], fit[^1]);
            var options = fit.Count >= 6 ? Input.Opts("Close", "Undo") : Input.Opts("Undo");
            var r = await ed.GetPoint("Next point (Enter to finish)", new AskOpts
            {
                Base = last,
                Options = options,
                Preview = p => Mk(p) is { } e ? new List<Entity> { e } : new List<Entity>(),
            });
            if (r == null) break;
            if (r.Option == "undo")
            {
                if (fit.Count > 2) fit.RemoveRange(fit.Count - 2, 2);
                continue;
            }
            if (r.Option == "close")
            {
                if (Mk(null, true) is { } eClosed) ed.Commit("Spline", () => ed.Drawing!.Add(eClosed));
                return;
            }
            if (r.Point is not { } rp) continue;
            fit.Add(rp.X);
            fit.Add(rp.Y);
        }
        if (Mk() is { } e) ed.Commit("Spline", () => ed.Drawing!.Add(e));
    }

    // POINT -----------------------------------------------------------------

    public static readonly CommandDef POINT = new()
    {
        Name = "POINT", Aliases = ["PO"], Label = "Point", Icon = "point",
        Run = (ed, _) => RunPoint(ed),
    };

    private static async Task RunPoint(Editor ed)
    {
        for (;;)
        {
            var p = await ed.GetPoint("Specify a point (Esc to finish)");
            if (p?.Point is not { } pp) return;
            ed.Commit("Point", () => ed.Drawing!.Add(ed.Make(new PointEntity { X = pp.X, Y = pp.Y })));
        }
    }

    // DONUT -----------------------------------------------------------------

    public static readonly CommandDef DONUT = new()
    {
        Name = "DONUT", Aliases = ["DO"], Label = "Donut", Icon = "donut",
        Run = (ed, _) => RunDonut(ed),
    };

    private static async Task RunDonut(Editor ed)
    {
        double inner;
        for (;;)
        {
            var a = await ed.GetDistance("Inside diameter", new AskOpts { Default = ed.CmdState.DonutIn ?? 5 });
            if (a?.Num is not { } v) return;
            if (v >= 0) { inner = v; break; }
            ed.Ui.Log("The inside diameter cannot be negative.", "error");
        }
        double outer;
        for (;;)
        {
            var def = Math.Max(ed.CmdState.DonutOut ?? 10, inner * 2);
            var a = await ed.GetDistance("Outside diameter", new AskOpts { Default = def });
            if (a?.Num is not { } v) return;
            if (v > inner) { outer = v; break; }
            ed.Ui.Log("The outside diameter must be larger than the inside diameter.", "error");
        }
        ed.CmdState.DonutIn = inner;
        ed.CmdState.DonutOut = outer;
        var r = (inner + outer) / 4;
        var w = (outer - inner) / 2;
        PolylineEntity Mk(Pt c) => ed.Make(new PolylineEntity { Pts = [c.X - r, c.Y, 1, c.X + r, c.Y, 1], Closed = true, Width = w });
        for (;;)
        {
            var cAns = await ed.GetPoint("Center of donut (Enter to finish)", new AskOpts
            {
                Preview = p => new List<Entity> { Mk(p) },
            });
            if (cAns?.Point is not { } c) return;
            ed.Commit("Donut", () => ed.Drawing!.Add(Mk(c)));
        }
    }

    // REVCLOUD --------------------------------------------------------------

    private const int MaxCloudArcs = 2000;

    public static readonly CommandDef REVCLOUD = new()
    {
        Name = "REVCLOUD", Label = "Revision cloud", Icon = "revcloud",
        Run = (ed, _) => RunRevcloud(ed),
    };

    private static async Task RunRevcloud(Editor ed)
    {
        var arcLen = await PositiveDistance(ed, "Arc length", ed.CmdState.CloudArc ?? 5);
        if (arcLen == null) return;
        ed.CmdState.CloudArc = arcLen;
        var aAns = await ed.GetPoint("First corner");
        if (aAns?.Point is not { } a) return;
        // Longer arcs when the cloud would need too many (a slip such as 0.01
        // for 10 freezes the preview and bloats the drawing).
        double StepFor(Pt b)
        {
            var perimeter = 2 * (Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y));
            return Math.Max(arcLen.Value, perimeter / MaxCloudArcs);
        }
        PolylineEntity Mk(Pt b)
        {
            var corners = new[] { a, new Pt(b.X, a.Y), b, new Pt(a.X, b.Y) };
            // Clockwise in screen space keeps the scallops outward.
            var area = (b.X - a.X) * (b.Y - a.Y);
            var order = area > 0 ? corners : new[] { corners[3], corners[2], corners[1], corners[0] };
            var step = StepFor(b);
            var pts = new List<double>();
            for (var i = 0; i < 4; i++)
            {
                var p = order[i];
                var q = order[(i + 1) % 4];
                var len = CmdUtil.Dist(p, q);
                var n = (int)Math.Max(1.0, Math.Floor(len / step + 0.5));
                // Counter-clockwise travel with positive bulges puts the scallops outside.
                for (var k = 0; k < n; k++)
                {
                    pts.Add(p.X + (q.X - p.X) * k / n);
                    pts.Add(p.Y + (q.Y - p.Y) * k / n);
                    pts.Add(0.7);
                }
            }
            return ed.Make(new PolylineEntity { Pts = pts, Closed = true, Width = 0 });
        }
        bool Flat(Pt p) => Math.Abs(p.X - a.X) <= 1e-9 || Math.Abs(p.Y - a.Y) <= 1e-9;
        Pt corner;
        for (;;)
        {
            var b = await ed.GetPoint("Opposite corner", new AskOpts
            {
                Base = a,
                Rubber = false,
                Preview = p => Flat(p) ? new List<Entity>() : new List<Entity> { Mk(p) },
            });
            if (b?.Point is not { } bp) return;
            if (!Flat(bp)) { corner = bp; break; }
            ed.Ui.Log("The cloud needs a width and a height.", "error");
        }
        var step = StepFor(corner);
        if (step > arcLen)
            ed.Ui.Log(Loc.F("Arc length increased to {0} for this size.", Units.FormatLinear(step, ed.Header)), "muted");
        ed.Commit("Revision cloud", () => ed.Drawing!.Add(Mk(corner)));
    }

    public static IReadOnlyList<CommandDef> All =>
    [
        LINE, XLINE, RAY, PLINE, RECTANG, POLYGON, CIRCLE, ARC, ELLIPSE, SPLINE, POINT, DONUT, REVCLOUD,
    ];
}
