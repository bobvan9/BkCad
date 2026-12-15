// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Measure and Section View tool panels: evaluation tools docked in the
// PropertyManager pane.

using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Render;

namespace BkCad.App.ThreeD;

internal sealed class MeasurePanel : PropertyPanel
{
    private readonly ThreeDWorkspace app;
    private SelectionBox? _box;
    private PmTableNode? _out;

    public MeasurePanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "measure";
        Confirm = false;
    }

    public override string Title => "Measure";

    public override List<PmNode> Render()
    {
        _box = new SelectionBox(this, "Entities", new PickFilter { Face = true, Edge = true, Vertex = true, Plane = true },
            Convert, items =>
            {
                if (items.Count > 2) _box!.SetItems(items.Skip(items.Count - 2).ToList());
                MeasureNow();
            }, placeholder: "Select one or two faces, edges, vertices or planes", icon: "measure");
        var pre = app.Sel.Items.Select(Convert).Where(x => x != null).Select(x => x!).Take(2).ToList();
        if (pre.Count > 0) _box.SetItems(pre);
        _out = new PmTableNode();
        MeasureNow();
        return new List<PmNode>
        {
            PanelKit.Sec("Selections", new PmNode?[] { _box.Node }),
            new PmBodySectionNode(_out),
        };
    }

    private static string TypeAt<T>(List<T> list, int index) where T : class
    {
        if (index < 0 || index >= list.Count) return "undefined";
        return list[index] switch
        {
            FaceInfo f => f.Type,
            EdgeInfo e => e.Type,
            _ => "undefined",
        };
    }

    private SelBoxItem? Convert(SelItem it)
    {
        switch (it.Kind)
        {
            case SelKinds.Face:
                return new SelBoxItem { Item = it, Data = it, Label = Loc.F("Face <{0}> ({1})", it.Index + 1, Loc.T(TypeAt(app.Faces, it.Index))) };
            case SelKinds.Edge:
                return new SelBoxItem { Item = it, Data = it, Label = Loc.F("Edge <{0}> ({1})", it.Index + 1, Loc.T(TypeAt(app.Edges, it.Index))) };
            case SelKinds.Vertex:
            {
                var u = Units.UNIT_SYSTEMS[app.Store.Doc.Units];
                var dec = app.Store.Doc.Decimals;
                var p = it.P;
                var label = Loc.F("Vertex ({0}, {1}, {2})",
                    Units.FormatNumber(p.X / u.Scale, dec), Units.FormatNumber(p.Y / u.Scale, dec), Units.FormatNumber(p.Z / u.Scale, dec));
                return new SelBoxItem { Item = it, Data = it, Label = label };
            }
            case SelKinds.Plane:
            {
                var r = it.Ref;
                var label = r != null && r.Kind == "base"
                    ? r.Plane switch
                    {
                        BasePlane.front => Loc.T("Front Plane"),
                        BasePlane.top => Loc.T("Top Plane"),
                        BasePlane.right => Loc.T("Right Plane"),
                        _ => Loc.T("Plane"),
                    }
                    : Loc.T("Plane");
                return new SelBoxItem { Item = it, Data = it, Label = label };
            }
            default:
                return null;
        }
    }

    public override void OnBuild(BuildResult res)
    {
        if (_box == null)
        {
            MeasureNow();
            return;
        }
        var items = _box.Items
            .Select(b => b.Data is SelItem it ? SelItem.RemapItem(it, app.Faces, app.Edges) : null)
            .Select(it => it != null ? Convert(it) : null)
            .Where(x => x != null)
            .Select(x => x!)
            .ToList();
        _box.SetItems(items);
        MeasureNow();
    }

    private void MeasureNow()
    {
        var doc = app.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = Math.Max(2, doc.Decimals);
        string Xyz(Vec3 p) => string.Join(", ", ThreeDWorkspace.FormatGroup(new[] { p.X / u.Scale, p.Y / u.Scale, p.Z / u.Scale }, dec));
        string L(double v) => ThreeDWorkspace.FormatGroup(new[] { v / u.Scale }, dec)[0] + " " + u.Length;
        string A(double v) => ThreeDWorkspace.FormatGroup(new[] { v / (u.Scale * u.Scale) }, dec)[0] + " " + u.Length + "²";
        var items = _box?.Items.Select(i => i.Data as SelItem).Where(x => x != null).Select(x => x!).ToList() ?? new List<SelItem>();
        var lines = new List<(string Key, string Value)>();
        Vec3? NormalOf(SelItem it)
        {
            if (it.Kind == SelKinds.Face) return it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index].Normal : null;
            if (it.Kind == SelKinds.Plane) return app.FrameOfPlane(it.Ref)?.N;
            return null;
        }
        Vec3? DirOf(SelItem it) => it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count ? app.Edges[it.Index].Dir : null;
        foreach (var it in items)
        {
            if (it.Kind == SelKinds.Edge)
            {
                if (it.Index < 0 || it.Index >= app.Edges.Count) continue;
                var e = app.Edges[it.Index];
                lines.Add(("Edge length", L(e.Length)));
                if (e.Radius is double er && er != 0)
                {
                    lines.Add(("Radius", L(er)));
                    lines.Add(("Diameter", L(er * 2)));
                }
                if (e.Center is Vec3 ec) lines.Add(("Center", Xyz(ec)));
            }
            else if (it.Kind == SelKinds.Face)
            {
                if (it.Index < 0 || it.Index >= app.Faces.Count) continue;
                var f = app.Faces[it.Index];
                lines.Add(("Face area", A(f.Area)));
                if (f.Radius is double fr && fr != 0)
                {
                    lines.Add(("Radius", L(fr)));
                    lines.Add(("Diameter", L(fr * 2)));
                }
            }
            else if (it.Kind == SelKinds.Vertex)
            {
                lines.Add(("X, Y, Z", Xyz(it.P)));
            }
        }
        if (items.Count == 2)
        {
            var a = items[0];
            var b = items[1];
            var na = NormalOf(a);
            var nb = NormalOf(b);
            var da = DirOf(a);
            var db = DirOf(b);
            var va = na ?? da;
            var vb = nb ?? db;
            if (va is Vec3 vav && vb is Vec3 vbv)
            {
                var c = Math.Min(1, Math.Abs(Vec.Dot(Vec.Normalize(vav), Vec.Normalize(vbv))));
                // Between an edge and a face or plane, the angle is to the surface, not to its normal.
                var mixed = (na != null) != (nb != null);
                var ang = (mixed ? Math.Asin(c) : Math.Acos(c)) * 180 / Math.PI;
                lines.Add(("Angle", Units.FormatNumber(ang, 2) + "°"));
            }
            MeasureTarget? target(SelItem it) =>
                it.Kind == SelKinds.Face ? MeasureTarget.Face(it.Index)
                : it.Kind == SelKinds.Edge ? MeasureTarget.Edge(it.Index)
                : it.Kind == SelKinds.Vertex ? MeasureTarget.Vertex(it.P) : null;
            var ta = target(a);
            var tb = target(b);
            if (a.Kind == SelKinds.Plane || b.Kind == SelKinds.Plane)
            {
                // No leader: the previous pair's would otherwise stay drawn.
                ShowLeader(null, null);
                var pl = a.Kind == SelKinds.Plane ? a : b;
                var other = a.Kind == SelKinds.Plane ? b : a;
                var fr = pl.Kind == SelKinds.Plane ? app.FrameOfPlane(pl.Ref) : null;
                // One point stands for the whole entity only when it is parallel to the
                // plane; a tilted face, plane or edge is at no single distance from it.
                double Cos(Vec3? v) => fr is Frame ff && v is Vec3 vv ? Math.Abs(Vec.Dot(Vec.Normalize(vv), ff.N)) : double.NaN;
                bool AlongNormal(Vec3? v) => Cos(v) > 1 - 1e-6;
                var e = other.Kind == SelKinds.Edge && other.Index >= 0 && other.Index < app.Edges.Count ? app.Edges[other.Index] : null;
                var f = other.Kind == SelKinds.Face && other.Index >= 0 && other.Index < app.Faces.Count ? app.Faces[other.Index] : null;
                var op = other.Kind == SelKinds.Plane ? app.FrameOfPlane(other.Ref) : null;
                Vec3? p = other.Kind == SelKinds.Vertex ? other.P
                    : f != null ? (AlongNormal(f.Normal) ? f.Center : null)
                    : e != null ? (((e.Dir is Vec3 ed && Cos(ed) < 1e-6) || AlongNormal(e.Axis)) ? e.Mid : (Vec3?)null)
                    : (op is Frame opf && AlongNormal(opf.N)) ? opf.O : null;
                if (fr is Frame first && p is Vec3 pp)
                    lines.Add(("Normal distance", L(Math.Abs(Vec.Dot(pp - first.O, first.N)))));
            }
            else if (ta != null && tb != null)
            {
                try
                {
                    var r = app.Measure(ta, tb);
                    lines.Add(("Distance", L(r.Distance)));
                    var d = r.P2 - r.P1;
                    lines.Add(("dX, dY, dZ", Xyz(new Vec3(Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z)))));
                    ShowLeader(r.P1, r.P2);
                }
                catch (Exception ex)
                {
                    ShowLeader(null, null);
                    lines.Add(("Distance", ThreeDText.Error(ex.Message)));
                }
            }
        }
        else
        {
            ShowLeader(null, null);
        }
        _out?.SetRows(lines);
    }

    private void ShowLeader(Vec3? a, Vec3? b)
    {
        var r = app.Renderer;
        if (a is not Vec3 va || b is not Vec3 vb || Vec.Dist(va, vb) < 1e-9)
        {
            r.SetLines("measure", null);
            r.SetPoints("measure", null);
            return;
        }
        float[] Pos() => new[] { (float)va.X, (float)va.Y, (float)va.Z, (float)vb.X, (float)vb.Y, (float)vb.Z };
        r.SetLines("measure", new LineBatch
        {
            Positions = Pos(),
            Colors = new byte[] { 240, 130, 30, 255 },
            Width = 2,
            Depth = "always",
            Order = 20,
        });
        r.SetPoints("measure", new PointBatch
        {
            Positions = Pos(),
            Colors = new byte[] { 240, 130, 30, 255, 240, 130, 30, 255 },
            SizeStyle = new float[] { 7, 1, 7, 1 },
            Depth = "always",
            Order = 20,
        });
    }

    public override bool Ok() => true;

    public override void Dispose() => ShowLeader(null, null);
}

internal sealed class SectionPanel : PropertyPanel
{
    private sealed record CustomPlane(Vec3 Normal, double Offset, string Label);

    private readonly ThreeDWorkspace app;
    private Vec3 _normal = new(0, 0, 1);
    private double _offset;
    private bool _flip;
    private string _basePlane = "front";
    private CustomPlane? _custom;
    private readonly SectionPlane? _originalSection;

    public SectionPanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "sectionView";
        _originalSection = app.Renderer.Section;
        if (app.Renderer.Section is SectionPlane cur)
        {
            _custom = new CustomPlane(cur.Normal, cur.Offset, Loc.T("Current"));
        }
        else
        {
            var rf = app.SelectedPlaneRef();
            var fr = rf != null ? app.FrameOfPlane(rf) : null;
            if (fr is Frame f) _custom = new CustomPlane(f.N, Vec.Dot(f.O, f.N), Loc.T("Selected"));
            else if (app.BBox is BBox b) _offset = (b.Min.Z + b.Max.Z) / 2;
        }
        if (_custom != null)
        {
            _normal = _custom.Normal;
            _offset = _custom.Offset;
            // A plane parallel to a base plane is that base plane at an offset.
            string? match = null;
            foreach (var bp in new[] { BasePlane.front, BasePlane.top, BasePlane.right })
            {
                var n = Planes.BASE_FRAMES[bp].N;
                if (Math.Abs(n.X - _custom.Normal.X) < 1e-9 && Math.Abs(n.Y - _custom.Normal.Y) < 1e-9 && Math.Abs(n.Z - _custom.Normal.Z) < 1e-9)
                {
                    match = bp.ToString();
                    break;
                }
            }
            if (match != null)
            {
                _basePlane = match;
                _custom = null;
            }
            else
            {
                _basePlane = "custom";
            }
        }
    }

    public override string Title => "Section View";

    private static double At(Vec3 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;

    private void Apply()
    {
        var n = _flip ? -_normal : _normal;
        app.Renderer.Section = new SectionPlane(n, _flip ? -_offset : _offset);
        app.Renderer.RequestRender();
    }

    public override List<PmNode> Render()
    {
        // Mount after the previous panel cancels, so its cleanup cannot clear this plane.
        Apply();
        var ctx = app.UnitCtx();
        var offsetField = new PmNumberNode("Offset", "ruler", _offset, "length", ctx, null, null,
            v => { _offset = v; Apply(); });
        var custom = _custom;
        var opts = new List<(string Value, string Label, string? Icon)>
        {
            ("front", Loc.IsZh ? "前视" : "Front", null),
            ("top", Loc.IsZh ? "上视" : "Top", null),
            ("right", Loc.IsZh ? "右视" : "Right", null),
        };
        if (custom != null) opts.Add(("custom", custom.Label, null));
        var plane = new PmSegNode("Section plane", _basePlane, opts, v =>
        {
            _basePlane = v;
            if (v == "custom")
            {
                if (_custom != null)
                {
                    _normal = _custom.Normal;
                    _offset = _custom.Offset;
                }
                Apply();
                app.RefreshPanel();
                return;
            }
            var bp = v == "front" ? BasePlane.front : v == "top" ? BasePlane.top : BasePlane.right;
            _normal = Planes.BASE_FRAMES[bp].N;
            var b = app.BBox;
            var axis = v == "front" ? 2 : v == "top" ? 1 : 0;
            _offset = b != null ? (At(b.Min, axis) + At(b.Max, axis)) / 2 : 0;
            Apply();
            app.RefreshPanel();
        });
        return new List<PmNode>
        {
            PanelKit.Sec("Section Plane", new PmNode?[]
            {
                plane,
                offsetField,
                PanelKit.Check("Flip side", _flip, v => { _flip = v; Apply(); }),
                new PmParaNode("Select a plane or planar face before starting to cut along it. Press OK to keep the section active; run Section View again to turn it off."),
            }),
        };
    }

    public override bool Ok() => true;

    public override void Cancel()
    {
        app.Renderer.Section = _originalSection;
        app.Renderer.RequestRender();
    }
}
