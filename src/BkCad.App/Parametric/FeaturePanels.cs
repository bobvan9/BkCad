// Ported from reference/everything/src/parametric/src/app/panels.ts (AGPL-3.0-only).
// PropertyManager panels for creating and editing features.

using System.Globalization;
using BkCad.Parametric;
using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.App.Parametric;

// ---------- conversions from picks ----------

internal static class PickConvert
{
    public static string FaceLabel(ParametricWorkspace app, int i)
    {
        var f = i >= 0 && i < app.Faces.Count ? app.Faces[i] : null;
        var owner = f != null ? app.Store.Feature(f.Feature) : null;
        return $"Face <{i + 1}>{(owner != null ? $" of {owner.Name}" : "")}";
    }

    public static SelBoxItem? ToFace(ParametricWorkspace app, SelItem it, bool planarOnly = false)
    {
        if (it.Kind != SelKinds.Face) return null;
        var f = it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index] : null;
        if (f == null || (planarOnly && f.Type != "plane")) return null;
        return new SelBoxItem { Item = it, Data = SelItem.FaceRefOf(f), Label = FaceLabel(app, it.Index) };
    }

    public static SelBoxItem? ToEdge(ParametricWorkspace app, SelItem it)
    {
        if (it.Kind != SelKinds.Edge) return null;
        var e = it.Index >= 0 && it.Index < app.Edges.Count ? app.Edges[it.Index] : null;
        if (e == null) return null;
        return new SelBoxItem { Item = it, Data = SelItem.EdgeRefOf(e), Label = $"Edge <{it.Index + 1}> ({e.Type})" };
    }

    public static SelBoxItem? ToEdgeOrFace(ParametricWorkspace app, SelItem it) => ToEdge(app, it) ?? ToFace(app, it);

    public static SelBoxItem? ToPlane(ParametricWorkspace app, SelItem it)
    {
        if (it.Kind == SelKinds.Plane && it.Ref != null)
        {
            var r = it.Ref;
            var label = r.Kind == "base" ? Planes.BASE_PLANE_NAMES[r.Plane] : app.Store.Feature(r.Id ?? "")?.Name ?? "Plane";
            return new SelBoxItem { Item = it, Data = r, Label = label };
        }
        if (it.Kind == SelKinds.Feature)
        {
            var f = app.Store.Feature(it.Id);
            if (f?.Type == FeatureType.plane)
            {
                var planeRef = PlaneRef.OfFeature(f.Id);
                return new SelBoxItem { Item = SelItem.Plane(planeRef), Data = planeRef, Label = f.Name };
            }
        }
        if (it.Kind == SelKinds.Face)
        {
            var f = it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index] : null;
            if (f?.Type != "plane") return null;
            return new SelBoxItem { Item = it, Data = SelItem.FacePlaneRef(f), Label = FaceLabel(app, it.Index) };
        }
        return null;
    }

    public static SelBoxItem? ToAxis(ParametricWorkspace app, SelItem it)
    {
        if (it.Kind == SelKinds.Edge)
        {
            var e = it.Index >= 0 && it.Index < app.Edges.Count ? app.Edges[it.Index] : null;
            if (e == null || (e.Type != "line" && e.Type != "circle")) return null;
            return new SelBoxItem { Item = it, Data = AxisRef.OfEdge(SelItem.EdgeRefOf(e)), Label = $"Edge <{it.Index + 1}> ({e.Type})" };
        }
        if (it.Kind == SelKinds.Face)
        {
            var f = it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index] : null;
            if (f == null || (f.Type != "cylinder" && f.Type != "plane")) return null;
            return new SelBoxItem { Item = it, Data = AxisRef.OfFace(SelItem.FaceRefOf(f)), Label = FaceLabel(app, it.Index) };
        }
        if (it.Kind == SelKinds.Plane && it.Ref is { Kind: "base" } r)
        {
            var axis = r.Plane == BasePlane.front ? "z" : r.Plane == BasePlane.top ? "y" : "x";
            return new SelBoxItem { Item = it, Data = AxisRef.OfBase(axis), Label = $"{Planes.BASE_PLANE_NAMES[r.Plane]} normal" };
        }
        return null;
    }

    public static SelBoxItem? ToFeature(ParametricWorkspace app, SelItem it, Func<Feature, bool>? filter = null)
    {
        string? id = null;
        if (it.Kind == SelKinds.Feature) id = it.Id;
        else if (it.Kind == SelKinds.Face) id = it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index].Feature : null;
        var f = !string.IsNullOrEmpty(id) ? app.Store.Feature(id!) : null;
        if (f == null || (filter != null && !filter(f))) return null;
        return new SelBoxItem { Item = SelItem.Feature(f.Id), Data = f.Id, Label = f.Name };
    }

    public static bool IsSketch(Feature f) => f.Type == FeatureType.sketch;

    public static bool IsSeed(Feature f) => f.Type is FeatureType.extrude or FeatureType.revolve or FeatureType.hole
        or FeatureType.loft or FeatureType.sweep or FeatureType.linearPattern or FeatureType.circularPattern or FeatureType.mirror;

    public static string PlaneLabel(ParametricWorkspace app, PlaneRef? r)
    {
        if (r == null) return "";
        if (r.Kind == "base") return Planes.BASE_PLANE_NAMES[r.Plane];
        if (r.Kind == "feature") return app.Store.Feature(r.Id ?? "")?.Name ?? "Plane";
        var fid = app.Faces.FirstOrDefault(f => f.Name == r.Face?.Name)?.Feature ?? "";
        return $"Face of {app.Store.Feature(fid)?.Name ?? "part"}";
    }

    public static string AxisLabel(ParametricWorkspace app, AxisRef? r)
    {
        if (r == null) return "";
        switch (r.Kind)
        {
            case "base": return $"{r.Axis.ToUpperInvariant()} axis";
            case "edge": return !string.IsNullOrEmpty(r.Edge?.Sig?.Type) ? $"Edge ({r.Edge!.Sig.Type})" : "Edge";
            case "face":
            {
                var fid = app.Faces.FirstOrDefault(f => f.Name == r.Face?.Name)?.Feature ?? "";
                return $"Face of {app.Store.Feature(fid)?.Name ?? "part"}";
            }
            case "sketchLine": return $"{app.Store.Feature(r.Sketch ?? "")?.Name ?? "Sketch"} line";
            default: return "";
        }
    }

    public static SelItem FaceItem(ParametricWorkspace app, FaceRef r) =>
        SelItem.Face(app.Faces.FindIndex(f => f.Name == r.Name), r.Name);

    public static SelItem EdgeItem(ParametricWorkspace app, EdgeRef r) =>
        SelItem.Edge(app.Edges.FindIndex(e => e.Name == r.Name), r.Name);

    public static SelItem PlaneItem(ParametricWorkspace app, PlaneRef r) =>
        r.Kind == "face" && r.Face != null ? FaceItem(app, r.Face) : SelItem.Plane(r);

    public static SelItem? AxisItem(ParametricWorkspace app, AxisRef r) =>
        r.Kind == "edge" && r.Edge != null ? EdgeItem(app, r.Edge)
        : r.Kind == "face" && r.Face != null ? FaceItem(app, r.Face)
        : null;
}

// ---------- base ----------

internal abstract class FeaturePanel<T> : PropertyPanel where T : Feature
{
    protected readonly ParametricWorkspace App;
    internal T F;
    private UnitSystem _units;
    private List<Variable> _variables;
    private string? _initial;

    protected FeaturePanel(ParametricWorkspace app, T f, bool editing)
    {
        App = app;
        F = (T)DocStore.CloneFeature(f);
        _units = app.Store.Doc.Units;
        _variables = app.Store.Doc.Variables.Select(v => v.Clone()).ToList();
        EditingId = editing ? f.Id : null;
        Icon = Features.FeatureIcon(f);
    }

    public override string Title => EditingId != null ? F.Name : Features.FEATURE_LABELS[F.Type];
    internal override string? FocusFeatureId => F.Id;

    internal override List<PmNode> Mount()
    {
        var el = base.Mount();
        _initial ??= ParametricJson.Serialize(F);
        return el;
    }

    public override bool Edited => _initial != null && ParametricJson.Serialize(F) != _initial;

    public override List<string>? SyncExpressions()
    {
        var doc = App.Store.Doc;
        var references = Expr.VariableReferenceChanges(_variables, doc.Variables);
        List<string>? unlinked = null;
        if (doc.Units != _units || references.Count > 0)
        {
            var variables = Expr.EvaluateVariables(_variables.Select(v => (v.Name, v.Expr)).ToList()).Values;
            Host?.SettleNumberFields(new UnitContext { Units = _units, Decimals = doc.Decimals, Variables = () => variables });
            unlinked = Document.ChangeFeatureUnits(F, _units, doc.Units, _variables, doc.Variables, references);
            if (_initial != null)
            {
                var initial = ParametricJson.Deserialize<T>(_initial);
                Document.ChangeFeatureUnits(initial, _units, doc.Units, _variables, doc.Variables, references);
                _initial = ParametricJson.Serialize(initial);
            }
            _units = doc.Units;
        }
        _variables = doc.Variables.Select(v => v.Clone()).ToList();
        return unlinked;
    }

    public override Feature? Preview() => F;

    protected void Changed() => App.RequestRebuild();

    protected virtual string? Validate() => null;

    public override bool Ok()
    {
        var err = Validate();
        if (err != null) { SetMessage("error", err); return false; }
        if (EditingId != null)
        {
            // The name, suppression and visibility belong to the design tree: keep its changes.
            var cur = App.Store.Feature(EditingId);
            if (cur != null)
            {
                F.Name = cur.Name;
                F.Suppressed = cur.Suppressed;
                F.Hidden = cur.Hidden;
            }
            App.ReplaceFeature(F);
        }
        else App.InsertFeature(F);
        return true;
    }

    protected UnitContext Ctx() => App.UnitCtx();

    protected SelectionBox SketchBox(string label, Func<string?> get, Action<string?> set)
    {
        var box = new SelectionBox(this, label, new PickFilter { Feature = true, Sketch = true },
            it => PickConvert.ToFeature(App, it, PickConvert.IsSketch),
            items => { set((string?)items.FirstOrDefault()?.Data); Changed(); },
            single: true, placeholder: "Select a sketch in the design tree", icon: "sketchFeature");
        var id = get();
        var sk = !string.IsNullOrEmpty(id) ? App.Store.Feature(id!) : null;
        if (sk != null) box.SetItems(new List<SelBoxItem> { new() { Item = SelItem.Feature(sk.Id), Data = sk.Id, Label = sk.Name } });
        return box;
    }

    protected static PmNumberNode Number(string label, string? icon, Param value, string kind, UnitContext ctx, double? min, double? max, Action<Param> onChange) =>
        PanelKit.Number(label, icon, value, kind, ctx, min, max, onChange);

    protected static PmSelectNode Select(string label, string value, List<(string Value, string Label)> options, Action<string> onChange, string? icon = null) =>
        PanelKit.Select(label, value, options, onChange, icon);

    protected static PmCheckNode Check(string label, bool isChecked, Action<bool> onChange) =>
        PanelKit.Check(label, isChecked, onChange);

    protected static PmFlipNode Flip(string label, bool isPressed, Action<bool> onChange) =>
        PanelKit.Flip(label, isPressed, onChange);

    protected static PmSectionNode Sec(string title, IEnumerable<PmNode?> children, bool collapsed = false, bool hasCheck = false, bool isChecked = false, Action<bool>? onCheck = null, string? icon = null) =>
        PanelKit.Sec(title, children, collapsed, hasCheck, isChecked, onCheck, icon);

    protected static PmNode Grow(PmNode n) => PanelKit.Grow(n);

    protected static PmRow Row(params PmNode?[] children) => PanelKit.Row(children);

    protected static PmLabelNode Label(string text) => PanelKit.Label(text);
}

internal static class PanelKit
{
    public static PmNumberNode Number(string label, string? icon, Param value, string kind, UnitContext ctx, double? min, double? max, Action<Param> onChange) =>
        new(label, icon, value, kind, ctx, min, max, true, onChange, null);

    public static PmSelectNode Select(string label, string value, List<(string Value, string Label)> options, Action<string> onChange, string? icon = null) =>
        new(label, icon, value, options, onChange);

    public static PmCheckNode Check(string label, bool isChecked, Action<bool> onChange) => new(label, isChecked, onChange);

    public static PmFlipNode Flip(string label, bool isPressed, Action<bool> onChange) => new(label, isPressed, onChange);

    public static PmSectionNode Sec(string title, IEnumerable<PmNode?> children, bool collapsed = false, bool hasCheck = false, bool isChecked = false, Action<bool>? onCheck = null, string? icon = null) =>
        new(title, children, collapsed, hasCheck, isChecked, onCheck, icon);

    public static PmNode Grow(PmNode n) { n.Grow = true; return n; }

    public static PmRow Row(params PmNode?[] children) => new(children);

    public static PmLabelNode Label(string text) => new(text);

    public static SelectionBox EdgeFaceBox(PropertyPanel panel, ParametricWorkspace app, string label, List<EdgeRef> edges, List<FaceRef> faces,
        Action<List<EdgeRef>, List<FaceRef>> apply, Action onChange)
    {
        var box = new SelectionBox(panel, label, new PickFilter { Edge = true, Face = true },
            it => PickConvert.ToEdgeOrFace(app, it),
            items =>
            {
                var es = items.Where(i => i.Item?.Kind == SelKinds.Edge).Select(i => (EdgeRef)i.Data!).ToList();
                var fs = items.Where(i => i.Item?.Kind == SelKinds.Face).Select(i => (FaceRef)i.Data!).ToList();
                apply(es, fs);
                onChange();
            },
            placeholder: "Select edges or faces", icon: "fillet");
        var pre = new List<SelBoxItem>();
        pre.AddRange(edges.Select(e => new SelBoxItem
        {
            Item = PickConvert.EdgeItem(app, e), Data = e,
            Label = !string.IsNullOrEmpty(e.Sig.Type) ? $"Edge ({e.Sig.Type})" : "Edge",
        }));
        pre.AddRange(faces.Select(r => new SelBoxItem { Item = PickConvert.FaceItem(app, r), Data = r, Label = "Face" }));
        box.SetItems(pre);
        return box;
    }

    public static SelectionBox SeedBox(PropertyPanel panel, ParametricWorkspace app, List<string> ids, Action<List<string>> onChange, string label = "Features to pattern")
    {
        var box = new SelectionBox(panel, label, new PickFilter { Face = true, Feature = true },
            it => PickConvert.ToFeature(app, it, PickConvert.IsSeed),
            items => onChange(items.Select(i => (string)i.Data!).ToList()),
            placeholder: "Select features in the tree or a face of the feature", icon: "part");
        box.SetItems(ids.Select(id => new SelBoxItem { Item = SelItem.Feature(id), Data = id, Label = app.Store.Feature(id)?.Name ?? id }).ToList());
        return box;
    }

    public static PmSectionNode DirectionSection(PropertyPanel panel, ParametricWorkspace app, string title, PatternDir d, Action onChange,
        (bool Checked, Action<bool> OnChange)? checkbox = null)
    {
        var ctx = app.UnitCtx();
        var dir = new SelectionBox(panel, "Direction", new PickFilter { Edge = true, Face = true, Plane = true },
            it => PickConvert.ToAxis(app, it),
            items => { d.Ref = (AxisRef?)items.FirstOrDefault()?.Data; onChange(); },
            single: true, placeholder: "Select an edge, face or plane", icon: "axis");
        if (d.Ref != null)
            dir.SetItems(new List<SelBoxItem> { new() { Item = PickConvert.AxisItem(app, d.Ref), Data = d.Ref, Label = PickConvert.AxisLabel(app, d.Ref) } });
        return Sec(title, new PmNode?[]
        {
            Row(Flip("Reverse direction", d.Flip, v => { d.Flip = v; onChange(); }), Grow(dir.Node)),
            Number("Spacing", "ruler", d.Spacing, "length", ctx, null, null, v => { d.Spacing = v; onChange(); }),
            Number("Number of instances", "linearPattern", d.Count, "count", ctx, 1, null, v => { d.Count = v; onChange(); }),
        }, collapsed: checkbox != null && !checkbox.Value.Checked, hasCheck: checkbox != null, isChecked: checkbox?.Checked ?? false, onCheck: checkbox?.OnChange);
    }
}

// ---------- extrude ----------

internal sealed class ExtrudePanel : FeaturePanel<ExtrudeFeature>
{
    public ExtrudePanel(ParametricWorkspace app, ExtrudeFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var ctx = Ctx();
        var sketch = SketchBox("Profile sketch", () => f.Sketch, id => { f.Sketch = id ?? ""; });
        var endOpts = new List<(string Value, string Label)> { ("blind", "Blind"), ("throughAll", "Through All"), ("midPlane", "Mid Plane") };
        var depth = Number("Depth", "ruler", f.Depth, "length", ctx, 1e-6, null, v => { f.Depth = v; Changed(); });
        depth.Hidden = f.End == "throughAll";
        // A draft linked to an equation ("=Angle") is on too.
        var hasDraft = f.Draft.ToJsString().Trim().StartsWith('=') ||
            (f.Draft.IsNumber
                ? f.Draft.Number > 0
                : double.TryParse(f.Draft.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dn) && dn > 0);
        // What the angle field shows, which turning the draft on again uses.
        Param draft = f.Draft.IsNumber
            ? (f.Draft.Number == 0 ? new Param(3) : f.Draft)
            : (string.IsNullOrEmpty(f.Draft.Text) ? new Param(3) : f.Draft);
        var draftAngle = Number("Draft angle", "draft", draft, "angle", ctx, 0, null, v => { draft = v; f.Draft = v; Changed(); });
        draftAngle.Hidden = !hasDraft;
        var outward = Check("Draft outward", f.DraftOutward, v => { f.DraftOutward = v; Changed(); });
        outward.Hidden = !hasDraft;
        PmSectionNode dir2sec = null!;
        var dir1 = Sec("Direction 1", new PmNode?[]
        {
            Row(Flip("Reverse direction", f.Flip, v => { f.Flip = v; Changed(); }),
                Grow(Select("End condition", f.End, endOpts, v =>
                {
                    f.End = v;
                    depth.Hidden = v == "throughAll";
                    dir2sec.Hidden = v == "midPlane";
                    Changed();
                }))),
            depth,
            Check("Draft", hasDraft, v =>
            {
                f.Draft = v ? draft : new Param(0);
                draftAngle.Hidden = !v;
                outward.Hidden = !v;
                Changed();
            }),
            draftAngle,
            outward,
        });
        var dir2 = f.Dir2 ?? new ExtrudeDir2 { End = "blind", Depth = f.Depth };
        var d2depth = Number("Depth", "ruler", dir2.Depth, "length", ctx, 1e-6, null, v => { dir2.Depth = v; if (f.Dir2 != null) Changed(); });
        d2depth.Hidden = dir2.End == "throughAll";
        dir2sec = Sec("Direction 2", new PmNode?[]
        {
            Select("End condition", dir2.End, new List<(string Value, string Label)> { ("blind", "Blind"), ("throughAll", "Through All") }, v =>
            {
                dir2.End = v;
                d2depth.Hidden = v == "throughAll";
                if (f.Dir2 != null) Changed();
            }),
            d2depth,
        }, collapsed: f.Dir2 == null, hasCheck: true, isChecked: f.Dir2 != null, onCheck: v => { f.Dir2 = v ? dir2 : null; Changed(); });
        dir2sec.Hidden = f.End == "midPlane";
        return new List<PmNode> { Sec("Profile", new PmNode?[] { sketch.Node }), dir1, dir2sec };
    }

    protected override string? Validate() => !string.IsNullOrEmpty(F.Sketch) ? null : "Select a sketch to extrude";
}

// ---------- revolve ----------

internal sealed class RevolvePanel : FeaturePanel<RevolveFeature>
{
    public RevolvePanel(ParametricWorkspace app, RevolveFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var ctx = Ctx();
        var sketch = SketchBox("Profile sketch", () => f.Sketch, id => { f.Sketch = id ?? ""; });
        var axis = new SelectionBox(this, "Axis of revolution", new PickFilter { Edge = true, Face = true },
            it => PickConvert.ToAxis(App, it),
            items => { f.Axis = (AxisRef?)items.FirstOrDefault()?.Data; Changed(); },
            single: true, placeholder: "Uses the sketch centerline (or pick an edge)", icon: "axis");
        if (f.Axis != null)
            axis.SetItems(new List<SelBoxItem> { new() { Item = PickConvert.AxisItem(App, f.Axis), Data = f.Axis, Label = PickConvert.AxisLabel(App, f.Axis) } });
        var angle = Number("Angle", "revolve", f.Angle, "angle", ctx, 1e-6, 360, v => { f.Angle = v; Changed(); });
        return new List<PmNode>
        {
            Sec("Profile", new PmNode?[] { sketch.Node }),
            Sec("Axis", new PmNode?[] { axis.Node }),
            Sec("Direction 1", new PmNode?[]
            {
                Row(Flip("Reverse direction", f.Flip, v => { f.Flip = v; Changed(); }),
                    Grow(Select("Type", f.End, new List<(string Value, string Label)> { ("blind", "Blind"), ("midPlane", "Mid Plane") }, v => { f.End = v; Changed(); }))),
                angle,
            }),
        };
    }

    protected override string? Validate() => !string.IsNullOrEmpty(F.Sketch) ? null : "Select a sketch to revolve";
}

// ---------- fillet / chamfer ----------

internal sealed class FilletPanel : FeaturePanel<FilletFeature>
{
    public FilletPanel(ParametricWorkspace app, FilletFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var box = PanelKit.EdgeFaceBox(this, App, "Items to fillet", f.Edges, f.Faces,
            (es, fs) => { f.Edges = es; f.Faces = fs; }, () => Changed());
        return new List<PmNode>
        {
            Sec("Fillet Parameters", new PmNode?[]
            {
                box.Node,
                Number("Radius", "fillet", f.Radius, "length", Ctx(), 1e-6, null, v => { f.Radius = v; Changed(); }),
            }),
        };
    }

    protected override string? Validate() => F.Edges.Count > 0 || F.Faces.Count > 0 ? null : "Select edges or faces to fillet";

    public override Feature? Preview() => F.Edges.Count > 0 || F.Faces.Count > 0 ? F : null;
}

internal sealed class ChamferPanel : FeaturePanel<ChamferFeature>
{
    public ChamferPanel(ParametricWorkspace app, ChamferFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var ctx = Ctx();
        var box = PanelKit.EdgeFaceBox(this, App, "Items to chamfer", f.Edges, f.Faces,
            (es, fs) => { f.Edges = es; f.Faces = fs; }, () => Changed());
        var d2 = Number("Distance 2", "ruler", f.Distance2, "length", ctx, 1e-6, null, v => { f.Distance2 = v; Changed(); });
        var ang = Number("Angle", "chamfer", f.Angle, "angle", ctx, 1e-6, null, v => { f.Angle = v; Changed(); });
        var flip = Flip("Flip direction", f.Flip, v => { f.Flip = v; Changed(); });
        void Sync()
        {
            d2.Hidden = f.Mode != "twoDistance";
            ang.Hidden = f.Mode != "distanceAngle";
            flip.Hidden = f.Mode == "distance";
        }
        Sync();
        return new List<PmNode>
        {
            Sec("Chamfer Parameters", new PmNode?[]
            {
                box.Node,
                Row(flip, Grow(Select("Chamfer type", f.Mode, new List<(string Value, string Label)>
                {
                    ("distance", "Equal distance"), ("twoDistance", "Distance distance"), ("distanceAngle", "Angle distance"),
                }, v => { f.Mode = v; Sync(); Changed(); }))),
                Number("Distance", "ruler", f.Distance, "length", ctx, 1e-6, null, v => { f.Distance = v; Changed(); }),
                d2,
                ang,
            }),
        };
    }

    protected override string? Validate() => F.Edges.Count > 0 || F.Faces.Count > 0 ? null : "Select edges or faces to chamfer";

    public override Feature? Preview() => F.Edges.Count > 0 || F.Faces.Count > 0 ? F : null;
}

// ---------- shell ----------

internal sealed class ShellPanel : FeaturePanel<ShellFeature>
{
    public ShellPanel(ParametricWorkspace app, ShellFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var box = new SelectionBox(this, "Faces to remove", new PickFilter { Face = true }, it => PickConvert.ToFace(App, it),
            items => { f.Faces = items.Select(i => (FaceRef)i.Data!).ToList(); Changed(); },
            placeholder: "Select faces to open (optional)", icon: "shell");
        box.SetItems(f.Faces.Select(r => new SelBoxItem { Item = PickConvert.FaceItem(App, r), Data = r, Label = "Face" }).ToList());
        return new List<PmNode>
        {
            Sec("Parameters", new PmNode?[]
            {
                Number("Thickness", "ruler", f.Thickness, "length", Ctx(), 1e-6, null, v => { f.Thickness = v; Changed(); }),
                box.Node,
                Check("Shell outward", f.Outward, v => { f.Outward = v; Changed(); }),
            }),
        };
    }
}

// ---------- draft ----------

internal sealed class DraftPanel : FeaturePanel<DraftFeature>
{
    public DraftPanel(ParametricWorkspace app, DraftFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var neutral = new SelectionBox(this, "Neutral plane", new PickFilter { Plane = true, PlanarOnly = true },
            it => PickConvert.ToPlane(App, it),
            items => { f.Neutral = (PlaneRef?)items.FirstOrDefault()?.Data; Changed(); },
            single: true, icon: "plane");
        if (f.Neutral != null)
            neutral.SetItems(new List<SelBoxItem> { new() { Item = PickConvert.PlaneItem(App, f.Neutral), Data = f.Neutral, Label = PickConvert.PlaneLabel(App, f.Neutral) } });
        var faces = new SelectionBox(this, "Faces to draft", new PickFilter { Face = true }, it => PickConvert.ToFace(App, it),
            items => { f.Faces = items.Select(i => (FaceRef)i.Data!).ToList(); Changed(); }, icon: "draft");
        faces.SetItems(f.Faces.Select(r => new SelBoxItem { Item = PickConvert.FaceItem(App, r), Data = r, Label = "Face" }).ToList());
        return new List<PmNode>
        {
            Sec("Draft", new PmNode?[]
            {
                Number("Draft angle", "draft", f.Angle, "angle", Ctx(), null, null, v => { f.Angle = v; Changed(); }),
                Row(Flip("Reverse direction", f.Flip, v => { f.Flip = v; Changed(); }), Label("Reverse pull direction")),
                neutral.Node,
                faces.Node,
            }),
        };
    }

    protected override string? Validate()
    {
        if (F.Neutral == null) return "Select a neutral plane";
        return F.Faces.Count > 0 ? null : "Select faces to draft";
    }

    public override Feature? Preview() => F.Neutral != null && F.Faces.Count > 0 ? F : null;
}

// ---------- hole ----------

internal sealed class HolePanel : FeaturePanel<HoleFeature>
{
    /// <summary>Sketch created by this panel to hold hole positions.</summary>
    private string? CreatedSketch;

    public HolePanel(ParametricWorkspace app, HoleFeature f, bool editing) : base(app, f, editing)
    {
        if (!editing)
            HelpText = "Click a planar face to place holes. Each click adds a hole. Edit the positions sketch afterwards to dimension them.";
    }

    private static string HoleCount(SketchFeature sk)
    {
        var n = Profiles.SketchPoints(sk.Entities).Count;
        return $"{sk.Name} ({n} {(n == 1 ? "hole" : "holes")})";
    }

    public override List<PmNode> Render()
    {
        var f = F;
        var ctx = Ctx();
        var kinds = new List<(string Value, string Label)> { ("simple", "Simple"), ("counterbore", "Counterbore"), ("countersink", "Countersink") };
        var cb0 = Number("Counterbore diameter", null, f.CbDiameter, "length", ctx, 1e-6, null, v => { f.CbDiameter = v; Changed(); });
        var cb1 = Number("Counterbore depth", null, f.CbDepth, "length", ctx, 1e-6, null, v => { f.CbDepth = v; Changed(); });
        var cs0 = Number("Countersink diameter", null, f.CsDiameter, "length", ctx, 1e-6, null, v => { f.CsDiameter = v; Changed(); });
        var cs1 = Number("Countersink angle", null, f.CsAngle, "angle", ctx, 1, null, v => { f.CsAngle = v; Changed(); });
        var depth = Number("Depth", null, f.Depth, "length", ctx, 1e-6, null, v => { f.Depth = v; Changed(); });
        void Sync()
        {
            cb0.Hidden = f.Kind != "counterbore";
            cb1.Hidden = f.Kind != "counterbore";
            cs0.Hidden = f.Kind != "countersink";
            cs1.Hidden = f.Kind != "countersink";
            depth.Hidden = f.End == "throughAll";
        }
        Sync();
        var positions = new SelectionBox(this, "Positions", new PickFilter { Face = true, PlanarOnly = true, Feature = true },
            it => PickPosition(it), _ => Changed(),
            single: true, placeholder: "Click a planar face to place a hole", icon: "point");
        // A damaged or hand-edited file can point the hole at a feature that is not a sketch.
        if (!string.IsNullOrEmpty(f.Sketch) && App.Store.Feature(f.Sketch) is SketchFeature sk)
            positions.SetItems(new List<SelBoxItem> { new() { Item = null, Data = sk.Id, Label = HoleCount(sk) } });
        return new List<PmNode>
        {
            Sec("Hole Type", new PmNode?[]
            {
                Select("Type", f.Kind, kinds, v => { f.Kind = v; Sync(); Changed(); }, "hole"),
                Number("Diameter", null, f.Diameter, "length", ctx, 1e-6, null, v => { f.Diameter = v; Changed(); }),
                cb0, cb1, cs0, cs1,
            }),
            Sec("End Condition", new PmNode?[]
            {
                Row(Flip("Reverse direction", f.Flip, v => { f.Flip = v; Changed(); }),
                    Grow(Select("End condition", f.End, new List<(string Value, string Label)> { ("throughAll", "Through All"), ("blind", "Blind") }, v => { f.End = v; Sync(); Changed(); }))),
                depth,
            }),
            Sec("Positions", new PmNode?[] { positions.Node }),
        };
    }

    /// <summary>A face click adds a hole point to the positions sketch.</summary>
    private SelBoxItem? PickPosition(SelItem it)
    {
        var f = F;
        if (it.Kind == SelKinds.Feature)
        {
            var sk = App.Store.Feature(it.Id);
            if (sk is not SketchFeature skf) return null;
            f.Sketch = skf.Id;
            return new SelBoxItem { Item = it, Data = skf.Id, Label = HoleCount(skf) };
        }
        if (it.Kind != SelKinds.Face) return null;
        var face = it.Index >= 0 && it.Index < App.Faces.Count ? App.Faces[it.Index] : null;
        if (face?.Frame is not Frame frame) return null;
        var p = App.LastPickPoint ?? face.Center;
        var local = Vec.ToLocal(frame, p);
        if (string.IsNullOrEmpty(f.Sketch) || CreatedSketch == null)
        {
            var id = App.Store.NextId("s");
            var name = Features.DefaultName(App.Store.Doc, FeatureType.sketch);
            var sk = Features.NewSketch(id, name, SelItem.FacePlaneRef(face));
            sk.Frame = frame;
            sk.Entities.Add(new SkPoint { Id = "p1", X = local.X, Y = local.Y });
            App.InsertFeature(sk);
            CreatedSketch = id;
            f.Sketch = id;
        }
        else
        {
            var sid = f.Sketch;
            App.Store.Change("Add hole position", doc =>
            {
                var sk = doc.Features.FirstOrDefault(x => x.Id == sid) as SketchFeature;
                if (sk == null) return;
                var n = sk.Entities.Count + 1;
                while (sk.Entities.Any(e => e.Id == $"p{n}")) n++;
                // Positions are on the sketch's face plane; convert through its frame.
                var fr = App.Frames.TryGetValue(sk.Id, out var f2) ? f2 : sk.Frame ?? frame;
                var q = Vec.ToLocal(fr, p);
                sk.Entities.Add(new SkPoint { Id = $"p{n}", X = q.X, Y = q.Y });
            });
        }
        var cur = App.Store.Feature<SketchFeature>(f.Sketch);
        return cur == null ? null : new SelBoxItem { Item = null, Data = cur.Id, Label = HoleCount(cur) };
    }

    public override void Cancel()
    {
        if (CreatedSketch == null) return;
        var id = CreatedSketch;
        App.Store.Change("Remove hole positions", doc =>
        {
            doc.Features = doc.Features.Where(x => x.Id != id).ToList();
            if (doc.Rollback != null) doc.Rollback = Math.Max(0, doc.Rollback.Value - 1);
        });
    }

    protected override string? Validate() => !string.IsNullOrEmpty(F.Sketch) ? null : "Click a planar face to place at least one hole";

    public override Feature? Preview() => !string.IsNullOrEmpty(F.Sketch) ? F : null;
}

// ---------- patterns and mirror ----------

internal sealed class LinearPatternPanel : FeaturePanel<LinearPatternFeature>
{
    public LinearPatternPanel(ParametricWorkspace app, LinearPatternFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var seeds = PanelKit.SeedBox(this, App, f.Seeds, ids => { f.Seeds = ids; Changed(); });
        var dir2 = f.Dir2 ?? new PatternDir { Ref = null, Spacing = f.Dir1.Spacing, Count = 2, Flip = false };
        return new List<PmNode>
        {
            PanelKit.DirectionSection(this, App, "Direction 1", f.Dir1, () => Changed()),
            PanelKit.DirectionSection(this, App, "Direction 2", dir2, () => { if (f.Dir2 != null) Changed(); },
                (f.Dir2 != null, v => { f.Dir2 = v ? dir2 : null; Changed(); })),
            Sec("Features", new PmNode?[] { seeds.Node }),
        };
    }

    protected override string? Validate()
    {
        if (F.Dir1.Ref == null) return "Select a direction";
        if (F.Dir2 != null && F.Dir2.Ref == null) return "Select a direction for Direction 2, or turn Direction 2 off";
        return F.Seeds.Count > 0 ? null : "Select features to pattern";
    }

    public override Feature? Preview() => F.Dir1.Ref != null && F.Seeds.Count > 0 ? F : null;
}

internal sealed class CircularPatternPanel : FeaturePanel<CircularPatternFeature>
{
    public CircularPatternPanel(ParametricWorkspace app, CircularPatternFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var ctx = Ctx();
        var axis = new SelectionBox(this, "Pattern axis", new PickFilter { Edge = true, Face = true, Plane = true },
            it => PickConvert.ToAxis(App, it),
            items => { f.Axis = (AxisRef?)items.FirstOrDefault()?.Data; Changed(); },
            single: true, placeholder: "Select a circular edge, cylindrical face or axis", icon: "axis");
        if (f.Axis != null)
            axis.SetItems(new List<SelBoxItem> { new() { Item = PickConvert.AxisItem(App, f.Axis), Data = f.Axis, Label = PickConvert.AxisLabel(App, f.Axis) } });
        var seeds = PanelKit.SeedBox(this, App, f.Seeds, ids => { f.Seeds = ids; Changed(); });
        return new List<PmNode>
        {
            Sec("Parameters", new PmNode?[]
            {
                Row(Flip("Reverse direction", f.Flip, v => { f.Flip = v; Changed(); }), Grow(axis.Node)),
                Number("Angle", "circularPattern", f.Angle, "angle", ctx, null, null, v => { f.Angle = v; Changed(); }),
                Number("Number of instances", "circularPattern", f.Count, "count", ctx, 2, null, v => { f.Count = v; Changed(); }),
                Check("Equal spacing", f.Equal, v => { f.Equal = v; Changed(); }),
            }),
            Sec("Features", new PmNode?[] { seeds.Node }),
        };
    }

    protected override string? Validate()
    {
        if (F.Axis == null) return "Select a pattern axis";
        return F.Seeds.Count > 0 ? null : "Select features to pattern";
    }

    public override Feature? Preview() => F.Axis != null && F.Seeds.Count > 0 ? F : null;
}

internal sealed class MirrorPanel : FeaturePanel<MirrorFeature>
{
    public MirrorPanel(ParametricWorkspace app, MirrorFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var plane = new SelectionBox(this, "Mirror plane", new PickFilter { Plane = true, PlanarOnly = true },
            it => PickConvert.ToPlane(App, it),
            items => { f.Plane = (PlaneRef?)items.FirstOrDefault()?.Data; Changed(); },
            single: true, icon: "plane");
        if (f.Plane != null)
            plane.SetItems(new List<SelBoxItem> { new() { Item = PickConvert.PlaneItem(App, f.Plane), Data = f.Plane, Label = PickConvert.PlaneLabel(App, f.Plane) } });
        var seeds = PanelKit.SeedBox(this, App, f.Seeds, ids => { f.Seeds = ids; Changed(); }, "Features to mirror");
        return new List<PmNode>
        {
            Sec("Mirror Face/Plane", new PmNode?[] { plane.Node }),
            Sec("Features to Mirror", new PmNode?[] { seeds.Node, Label("Leave empty to mirror the whole body.") }),
        };
    }

    protected override string? Validate() => F.Plane != null ? null : "Select a mirror plane";

    public override Feature? Preview() => F.Plane != null ? F : null;
}

// ---------- reference plane ----------

internal sealed class PlanePanel : FeaturePanel<PlaneFeature>
{
    public PlanePanel(ParametricWorkspace app, PlaneFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var refBox = new SelectionBox(this, "First reference", new PickFilter { Plane = true, PlanarOnly = true },
            it => PickConvert.ToPlane(App, it),
            items => { f.Ref = (PlaneRef?)items.FirstOrDefault()?.Data; Changed(); },
            single: true, icon: "plane");
        if (f.Ref != null)
            refBox.SetItems(new List<SelBoxItem> { new() { Item = PickConvert.PlaneItem(App, f.Ref), Data = f.Ref, Label = PickConvert.PlaneLabel(App, f.Ref) } });
        return new List<PmNode>
        {
            Sec("First Reference", new PmNode?[]
            {
                refBox.Node,
                Number("Offset distance", "ruler", f.Offset, "length", Ctx(), null, null, v => { f.Offset = v; Changed(); }),
                Check("Flip offset", f.Flip, v => { f.Flip = v; Changed(); }),
            }),
        };
    }

    protected override string? Validate() => F.Ref != null ? null : "Select a plane or planar face";

    public override void OnBuild(BuildResult res) => App.RefreshViewOverlays();
}

// ---------- loft / sweep ----------

internal sealed class LoftPanel : FeaturePanel<LoftFeature>
{
    public LoftPanel(ParametricWorkspace app, LoftFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var box = new SelectionBox(this, "Profiles", new PickFilter { Feature = true },
            it => PickConvert.ToFeature(App, it, PickConvert.IsSketch),
            items => { f.Profiles = items.Select(i => (string)i.Data!).ToList(); Changed(); },
            placeholder: "Select two or more sketches in order", icon: "loft");
        box.SetItems(f.Profiles.Select(id => new SelBoxItem { Item = SelItem.Feature(id), Data = id, Label = App.Store.Feature(id)?.Name ?? id }).ToList());
        return new List<PmNode>
        {
            Sec("Profiles", new PmNode?[]
            {
                box.Node,
                Check("Ruled (straight) sections", f.Ruled, v => { f.Ruled = v; Changed(); }),
            }),
        };
    }

    protected override string? Validate() => F.Profiles.Count >= 2 ? null : "Select at least two profile sketches";

    public override Feature? Preview() => F.Profiles.Count >= 2 ? F : null;
}

internal sealed class SweepPanel : FeaturePanel<SweepFeature>
{
    public SweepPanel(ParametricWorkspace app, SweepFeature f, bool editing) : base(app, f, editing) { }

    public override List<PmNode> Render()
    {
        var f = F;
        var profile = SketchBox("Profile", () => f.Profile, id => { f.Profile = id; });
        var path = new SelectionBox(this, "Path", new PickFilter { Feature = true },
            it => PickConvert.ToFeature(App, it, PickConvert.IsSketch),
            items => { f.Path = (string?)items.FirstOrDefault()?.Data; Changed(); },
            single: true, placeholder: "Select the path sketch", icon: "sweep");
        if (!string.IsNullOrEmpty(f.Path))
            path.SetItems(new List<SelBoxItem> { new() { Item = SelItem.Feature(f.Path!), Data = f.Path, Label = App.Store.Feature(f.Path!)?.Name ?? "" } });
        return new List<PmNode>
        {
            Sec("Profile and Path", new PmNode?[] { profile.Node, path.Node }),
        };
    }

    protected override string? Validate() => !string.IsNullOrEmpty(F.Profile) && !string.IsNullOrEmpty(F.Path) ? null : "Select a profile and a path";

    public override Feature? Preview() => !string.IsNullOrEmpty(F.Profile) && !string.IsNullOrEmpty(F.Path) ? F : null;
}

// ---------- factory ----------

internal static class FeaturePanels
{
    /// <summary>Panels of feature types defined in other modules, which register them here.</summary>
    internal static readonly List<Func<ParametricWorkspace, Feature, bool, PropertyPanel?>> FeaturePanelFactories = new();

    internal static PropertyPanel? PanelFor(ParametricWorkspace app, Feature f, bool editing)
    {
        switch (f.Type)
        {
            case FeatureType.extrude: return new ExtrudePanel(app, (ExtrudeFeature)f, editing);
            case FeatureType.revolve: return new RevolvePanel(app, (RevolveFeature)f, editing);
            case FeatureType.fillet: return new FilletPanel(app, (FilletFeature)f, editing);
            case FeatureType.chamfer: return new ChamferPanel(app, (ChamferFeature)f, editing);
            case FeatureType.shell: return new ShellPanel(app, (ShellFeature)f, editing);
            case FeatureType.hole: return new HolePanel(app, (HoleFeature)f, editing);
            case FeatureType.linearPattern: return new LinearPatternPanel(app, (LinearPatternFeature)f, editing);
            case FeatureType.circularPattern: return new CircularPatternPanel(app, (CircularPatternFeature)f, editing);
            case FeatureType.mirror: return new MirrorPanel(app, (MirrorFeature)f, editing);
            case FeatureType.plane: return new PlanePanel(app, (PlaneFeature)f, editing);
            case FeatureType.loft: return new LoftPanel(app, (LoftFeature)f, editing);
            case FeatureType.sweep: return new SweepPanel(app, (SweepFeature)f, editing);
            case FeatureType.draft: return new DraftPanel(app, (DraftFeature)f, editing);
            default:
                foreach (var make in FeaturePanelFactories) { var p = make(app, f, editing); if (p != null) return p; }
                return null;
        }
    }

    /// <summary>Creates a new feature panel, pre-filling from the current selection.</summary>
    internal static PropertyPanel? StartFeature(ParametricWorkspace app, string type, bool cut = false)
    {
        if (!Enum.TryParse<FeatureType>(type, false, out var ft)) return null;
        var doc = app.Store.Doc;
        var id = app.Store.NextId("f");
        var size = app.TypicalSize();
        var sel = app.Sel.Items;
        string? selSketch = null;
        foreach (var it in sel)
        {
            if (it.Kind == SelKinds.Feature && app.Store.Feature(it.Id)?.Type == FeatureType.sketch) { selSketch = it.Id; break; }
        }
        if (selSketch == null)
        {
            // Default to the most recent unconsumed sketch.
            var used = new HashSet<string>(doc.Features.SelectMany(Features.ConsumedSketches));
            var built = doc.Features.Take(app.Store.BuiltCount).ToList();
            for (var i = built.Count - 1; i >= 0; i--)
            {
                if (built[i] is SketchFeature && !used.Contains(built[i].Id)) { selSketch = built[i].Id; break; }
            }
        }
        var name = Features.DefaultName(doc, ft, cut);
        var edges = app.Sel.OfKind(SelKinds.Edge)
            .Where(s => s.Index >= 0 && s.Index < app.Edges.Count)
            .Select(s => SelItem.EdgeRefOf(app.Edges[s.Index])).ToList();
        var faces = app.SelectedFaceRefs();
        var seeds = new List<string>();
        foreach (var it in sel)
        {
            string? sid = it.Kind == SelKinds.Feature ? it.Id
                : it.Kind == SelKinds.Face ? (it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index].Feature : null)
                : null;
            if (string.IsNullOrEmpty(sid)) continue;
            var sf = app.Store.Feature(sid!);
            if (sf != null && PickConvert.IsSeed(sf) && !seeds.Contains(sid!)) seeds.Add(sid!);
        }
        Feature f;
        switch (type)
        {
            case "extrude":
            {
                var e = Features.NewExtrude(id, name, selSketch ?? "", cut, size);
                if (cut) e.Flip = CutFlip(app, selSketch);
                f = e;
                break;
            }
            case "revolve": f = Features.NewRevolve(id, name, selSketch ?? "", cut); break;
            case "fillet":
            {
                var x = Features.NewFillet(id, name, Math.Max(size / 10, 1));
                x.Edges = edges;
                x.Faces = faces;
                f = x;
                break;
            }
            case "chamfer":
            {
                var x = Features.NewChamfer(id, name, Math.Max(size / 10, 1));
                x.Edges = edges;
                x.Faces = faces;
                f = x;
                break;
            }
            case "shell":
            {
                var x = Features.NewShell(id, name, ShellThickness(app, Math.Max(size / 20, 1)));
                x.Faces = faces;
                f = x;
                break;
            }
            case "hole": f = Features.NewHole(id, name, "", Math.Max(size / 5, 2)); break;
            case "linearPattern":
            {
                var x = Features.NewLinearPattern(id, name, seeds, size);
                var e = app.Sel.OfKind(SelKinds.Edge).FirstOrDefault();
                if (e != null && e.Index >= 0 && e.Index < app.Edges.Count && app.Edges[e.Index].Type == "line")
                    x.Dir1.Ref = AxisRef.OfEdge(SelItem.EdgeRefOf(app.Edges[e.Index]));
                f = x;
                break;
            }
            case "circularPattern": f = Features.NewCircularPattern(id, name, seeds); break;
            case "mirror":
            {
                var x = Features.NewMirror(id, name, seeds);
                x.Plane = app.SelectedPlaneRef();
                f = x;
                break;
            }
            case "plane": f = Features.NewPlane(id, name, app.SelectedPlaneRef(), size); break;
            case "loft":
                f = Features.NewLoft(id, name,
                    sel.Where(it => it.Kind == SelKinds.Feature && app.Store.Feature(it.Id)?.Type == FeatureType.sketch).Select(it => it.Id).ToList(), cut);
                break;
            case "sweep": f = Features.NewSweep(id, name, cut); break;
            case "draft":
            {
                var x = Features.NewDraft(id, name);
                x.Faces = faces;
                f = x;
                break;
            }
            default: return null;
        }
        // Features that add depth are easier to judge in a 3D view.
        var flat = new[] { "front", "back", "left", "right", "top", "bottom" };
        if ((type is "extrude" or "revolve" or "loft" or "sweep") && flat.Contains(app.CameraViewName()))
            app.SetView("trimetric");
        return PanelFor(app, f, false);
    }

    /// <summary>A default shell thickness below the radius of every fillet built so far.</summary>
    private static double ShellThickness(ParametricWorkspace app, double size)
    {
        var t = size;
        foreach (var f in app.Store.Doc.Features.Take(app.Store.BuiltCount))
        {
            if (f is not FilletFeature ff || ff.Suppressed == true) continue;
            double r;
            try { r = app.Store.EvalParam(ff.Radius, "length"); }
            catch { continue; }
            if (r > 0 && r <= t) t = r / 2;
        }
        return t;
    }

    /// <summary>Whether a new cut should be flipped so that it goes into the material.</summary>
    private static bool CutFlip(ParametricWorkspace app, string? sketchId)
    {
        var b = app.BBox;
        if (string.IsNullOrEmpty(sketchId) || b == null) return false;
        var sk = app.Store.Feature<SketchFeature>(sketchId!);
        var fr = sk != null ? app.FrameOfSketch(sk) : null;
        if (fr == null) return false;
        var c = new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);
        // Cuts go against the normal by default; flip when the material is in front.
        return Vec.Dot(Vec.Sub(c, fr.Value.O), fr.Value.N) > 1e-6;
    }
}
