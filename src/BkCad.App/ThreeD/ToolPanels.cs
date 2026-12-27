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
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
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
                MeasureNow(commit: true);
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
            .Select(b => b.Data is SelItem it ? SelItem.RemapItem(it, app.Faces, app.Edges, app.MeshOnly ? app.Mesh?.Vertices : null) : null)
            .Select(it => it != null ? Convert(it) : null)
            .Where(x => x != null)
            .Select(x => x!)
            .ToList();
        _box.SetItems(items);
        MeasureNow();
    }

    private void MeasureNow(bool commit = false)
    {
        var doc = app.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = Math.Max(2, doc.Decimals);
        string Xyz(Vec3 p) => string.Join(", ", ThreeDWorkspace.FormatGroup(new[] { p.X / u.Scale, p.Y / u.Scale, p.Z / u.Scale }, dec));
        string L(double v) => ThreeDWorkspace.FormatGroup(new[] { v / u.Scale }, dec)[0] + " " + u.Length;
        string A(double v) => ThreeDWorkspace.FormatGroup(new[] { v / (u.Scale * u.Scale) }, dec)[0] + " " + u.Length + "²";
        var items = _box?.Items.Select(i => i.Data as SelItem).Where(x => x != null).Select(x => x!).ToList() ?? new List<SelItem>();
        var lines = new List<(string Key, string Value)>();
        MeasureAnnotation? candidate = null;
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
                {
                    var normal = Vec.Normalize(first.N);
                    if (Vec.Len(normal) > 0.5)
                    {
                        var signed = Vec.Dot(pp - first.O, normal);
                        var distance = Math.Abs(signed);
                        lines.Add(("Normal distance", L(distance)));
                        if (distance > 1e-9)
                            candidate = new MeasureAnnotation { Kind = MeasureAnnotationKind.Distance, Value = distance, A = pp, B = pp - normal * signed };
                    }
                }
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
                    if (r.Distance > 1e-9)
                        candidate = new MeasureAnnotation { Kind = MeasureAnnotationKind.Distance, Value = r.Distance, A = r.P1, B = r.P2 };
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
        if (commit && candidate is { IsValid: true }) _ = app.AddMeasureAnnotation(candidate);
    }

    private void ShowLeader(Vec3? a, Vec3? b) => MeasureUi.ShowLeader(app, a, b);

    public override bool Ok() => true;

    public override void Dispose() => ReleaseOverlay();
    internal override void ReleaseOverlay() => ShowLeader(null, null);
}

internal sealed class QuickMeasurePanel : PropertyPanel
{
    private const string NoneText = "Not applicable: the part has no closed solid";
    private const string WeightHint = "Select a material to calculate the weight.";

    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private PmTableNode? _out;

    public QuickMeasurePanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "quickMeasure";
        Confirm = false;
    }

    public override string Title => "Quick Measure";

    public override List<PmNode> Render()
    {
        _out = new PmTableNode();
        MeasureNow();
        return new List<PmNode> { new PmBodySectionNode(_out) };
    }

    public override void OnBuild(BuildResult res) => MeasureNow();

    private void MeasureNow()
    {
        var doc = app.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = Math.Max(2, doc.Decimals);
        string Fmt(double v) => ThreeDWorkspace.FormatGroup(new[] { v }, dec)[0];
        var rows = new List<(string Key, string Value)>();
        var b = app.BBox;
        if (b == null)
        {
            ShowBox(null);
            rows.Add(("There is no solid body yet.", ""));
            _out?.SetRows(rows);
            return;
        }
        ShowBox(b);
        rows.Add(("Length (X)", Fmt((b.Max.X - b.Min.X) / u.Scale) + " " + u.Length));
        rows.Add(("Width (Y)", Fmt((b.Max.Y - b.Min.Y) / u.Scale) + " " + u.Length));
        rows.Add(("Height (Z)", Fmt((b.Max.Z - b.Min.Z) / u.Scale) + " " + u.Length));

        MassProperties? mp = null;
        string? error = null;
        try { mp = app.GetMassProperties(); }
        catch (Exception ex) { error = ThreeDText.Error(ex.Message); }
        var solid = mp?.Solid == true;
        var none = NoneText;
        if (error != null) rows.Add(("Volume", error));
        else rows.Add(("Volume", solid ? Fmt(mp!.Volume / 1000) + " cm³" : none));

        var mat = doc.Material;
        rows.Add(("Material", mat != null
            ? ThreeDText.MaterialName(mat.Name) + " (" + ThreeDText.Density(mat.Density) + ")"
            : "Not specified"));
        if (mat == null) rows.Add(("Weight", WeightHint));
        else if (error != null) rows.Add(("Weight", error));
        else if (!solid) rows.Add(("Weight", none));
        else
        {
            var grams = mp!.Volume / 1000 * mat.Density / 1000;
            rows.Add(("Weight", grams >= 1000 ? Fmt(grams / 1000) + " kg" : Fmt(grams) + " g"));
        }
        _out?.SetRows(rows);
    }

    private void ShowBox(BBox? b)
    {
        var r = app.Renderer;
        if (b == null)
        {
            r.SetLines("quickMeasure", null);
            return;
        }
        var x0 = (float)b.Min.X;
        var y0 = (float)b.Min.Y;
        var z0 = (float)b.Min.Z;
        var x1 = (float)b.Max.X;
        var y1 = (float)b.Max.Y;
        var z1 = (float)b.Max.Z;
        var pos = new float[12 * 6];
        var i = 0;
        void Seg(float ax, float ay, float az, float bx, float by, float bz)
        {
            pos[i++] = ax; pos[i++] = ay; pos[i++] = az;
            pos[i++] = bx; pos[i++] = by; pos[i++] = bz;
        }
        Seg(x0, y0, z0, x1, y0, z0);
        Seg(x0, y1, z0, x1, y1, z0);
        Seg(x0, y0, z1, x1, y0, z1);
        Seg(x0, y1, z1, x1, y1, z1);
        Seg(x0, y0, z0, x0, y1, z0);
        Seg(x1, y0, z0, x1, y1, z0);
        Seg(x0, y0, z1, x0, y1, z1);
        Seg(x1, y0, z1, x1, y1, z1);
        Seg(x0, y0, z0, x0, y0, z1);
        Seg(x1, y0, z0, x1, y0, z1);
        Seg(x0, y1, z0, x0, y1, z1);
        Seg(x1, y1, z0, x1, y1, z1);
        var colors = new byte[12 * 4];
        for (var c = 0; c < 12; c++)
        {
            colors[c * 4] = 240;
            colors[c * 4 + 1] = 130;
            colors[c * 4 + 2] = 30;
            colors[c * 4 + 3] = 255;
        }
        r.SetLines("quickMeasure", new LineBatch
        {
            Positions = pos,
            Colors = colors,
            Width = 2,
            Depth = "always",
            Order = 18,
        });
    }

    public override bool Ok() => true;

    public override void Dispose() => ReleaseOverlay();
    internal override void ReleaseOverlay() => ShowBox(null);
}

internal sealed class AlignPanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;

    public AlignPanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "alignToXy";
        Confirm = false;
    }

    public override string Title => "Align to XY Plane";

    public override List<PmNode> Render()
    {
        var box = new SelectionBox(this, "Face", new PickFilter { PlanarOnly = true }, Convert, OnSelected,
            single: true, placeholder: "Select a planar face to align to the XY plane", icon: "alignToXy");
        return new List<PmNode>
        {
            PanelKit.Sec("Selections", new PmNode?[] { box.Node }),
            new PmParaNode("Pick a planar face. The part rotates so the face is parallel to the XY plane."),
        };
    }

    private SelBoxItem? Convert(SelItem it)
    {
        if (it.Kind != SelKinds.Face || it.Index < 0 || it.Index >= app.Faces.Count) return null;
        var face = app.Faces[it.Index];
        if (face.Normal == null) return null;
        return new SelBoxItem
        {
            Item = it,
            Data = it,
            Label = Loc.F("Face <{0}> ({1})", it.Index + 1, Loc.T("plane")),
        };
    }

    private void OnSelected(List<SelBoxItem> items)
    {
        if (items.Count == 0 || items[^1].Data is not SelItem item) return;
        if (item.Kind != SelKinds.Face || item.Index < 0 || item.Index >= app.Faces.Count) return;
        var face = app.Faces[item.Index];
        if (face.Normal is not Vec3 normal || app.BBox is not BBox b) return;
        var pivot = new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);
        var rotation = PartTransform.AlignNormalToXy(normal);
        var already = PartTransform.IsIdentity(rotation);
        app.ClosePanel(false);
        if (already)
        {
            app.SetStatus(Loc.T("The selected face is already parallel to the XY plane."), true);
            return;
        }
        app.Store.Change(Loc.T("Align to XY Plane"), doc => PartTransform.RotatePart(doc, rotation, pivot));
        app.SetStatus(Loc.T("Aligned the selected face to the XY plane."), true);
    }

    public override bool Ok() => true;
}

internal sealed class RotateZPanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private double _angle = 90;

    public RotateZPanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "rotate";
    }

    public override string Title => "Rotate About Z Axis";

    public override List<PmNode> Render()
    {
        var ctx = app.UnitCtx();
        return new List<PmNode>
        {
            PanelKit.Sec("Rotation", new PmNode?[]
            {
                new PmNumberNode("Angle", null, _angle, "angle", ctx, null, null, v => { _angle = v; }),
                new PmParaNode("Enter the angle in degrees. The part rotates about the Z axis through its center; positive angles are counterclockwise when viewed from +Z."),
            }),
        };
    }

    public override bool Ok()
    {
        var rotation = PartTransform.RotationAboutZ(_angle);
        if (PartTransform.IsIdentity(rotation))
        {
            SetMessage("warn", Loc.T("The angle leaves the part unchanged."));
            return false;
        }
        if (app.BBox is not { } b) return true;
        var pivot = new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);
        app.Store.Change(Loc.T("Rotate About Z Axis"), doc => PartTransform.RotatePart(doc, rotation, pivot));
        app.ShowInfoToast(Loc.T("Rotated the part about the Z axis."));
        return true;
    }
}

internal sealed class ScalePanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private double _ratio = 2;

    public ScalePanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "scale";
    }

    public override string Title => "Scale by Ratio";

    public override List<PmNode> Render()
    {
        var ctx = app.UnitCtx();
        return new List<PmNode>
        {
            PanelKit.Sec("Scale", new PmNode?[]
            {
                new PmNumberNode("Scale Ratio", null, _ratio, "number", ctx, 1e-6, null, v => { _ratio = v; }),
                new PmParaNode("Enter a scale ratio. A ratio greater than 1 enlarges the part; between 0 and 1 shrinks it. The part scales uniformly about the world origin."),
            }),
        };
    }

    public override bool Ok()
    {
        if (!double.IsFinite(_ratio) || _ratio <= 0)
        {
            SetMessage("error", Loc.T("The ratio must be greater than 0."));
            return false;
        }
        if (PartTransform.IsUnitScale(_ratio))
        {
            SetMessage("warn", Loc.T("The ratio leaves the part unchanged."));
            return false;
        }
        if (app.BBox == null) return true;
        if (!PartTransform.CanScale(app.Store.Doc, _ratio))
        {
            SetMessage("error", Loc.T("The part cannot be scaled by that ratio."));
            return false;
        }
        app.FitOnNextBuild();
        app.Store.Change(Loc.T("Scale by Ratio"), doc => PartTransform.ScalePart(doc, _ratio));
        app.ShowInfoToast(Loc.F("Scaled the part by {0} times.", Js.Num(_ratio)));
        return true;
    }
}

internal sealed class SectionPanel : PropertyPanel
{
    private sealed record CustomPlane(Vec3 Normal, double Offset, string Label);

    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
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
