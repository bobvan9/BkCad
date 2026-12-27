// Dedicated measurement tools: each tool accepts only the entity kinds it measures
// and reports the quantity it is named for. The general Measure panel keeps its
// mixed selection for one-off measurements.

using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Render;

namespace BkCad.App.ThreeD;

internal enum MeasureTool
{
    PointToPoint,
    PointToLine,
    PointToFace,
    LineToLine,
    LineToFace,
    FaceToFace,
    Radius,
    Diameter,
    Angle,
}

internal static class MeasureToolInfo
{
    public static string Title(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint => "Point to Point",
        MeasureTool.PointToLine => "Point to Line",
        MeasureTool.PointToFace => "Point to Face",
        MeasureTool.LineToLine => "Line to Line",
        MeasureTool.LineToFace => "Line to Face",
        MeasureTool.FaceToFace => "Face to Face",
        MeasureTool.Radius => "Radius",
        MeasureTool.Diameter => "Diameter",
        MeasureTool.Angle => "Angle",
        _ => "Measure",
    };

    public static string Icon(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint => "measurePointToPoint",
        MeasureTool.PointToLine => "measurePointToLine",
        MeasureTool.PointToFace => "measurePointToFace",
        MeasureTool.LineToLine => "measureLineToLine",
        MeasureTool.LineToFace => "measureLineToFace",
        MeasureTool.FaceToFace => "measureFaceToFace",
        MeasureTool.Radius => "measureRadius",
        MeasureTool.Diameter => "measureDiameter",
        MeasureTool.Angle => "measureAngle",
        _ => "measure",
    };

    public static string Hint(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint => "Distance between two vertices.",
        MeasureTool.PointToLine => "Shortest distance from a vertex to an edge.",
        MeasureTool.PointToFace => "Distance from a vertex to a planar face along its normal.",
        MeasureTool.LineToLine => "Shortest distance and angle between two edges.",
        MeasureTool.LineToFace => "Normal distance and angle between a line edge and a planar face.",
        MeasureTool.FaceToFace => "Shortest distance and angle between two planar faces.",
        MeasureTool.Radius => "Radius of a circular edge or a cylindrical or spherical face.",
        MeasureTool.Diameter => "Diameter of a circular edge or a cylindrical or spherical face.",
        MeasureTool.Angle => "Angle between two line edges, two planar faces, or a line edge and a planar face.",
        _ => "",
    };

    public static PickFilter Filter(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint => new PickFilter { Vertex = true },
        MeasureTool.PointToLine => new PickFilter { Vertex = true, Edge = true },
        MeasureTool.PointToFace => new PickFilter { Vertex = true, PlanarOnly = true },
        MeasureTool.LineToLine => new PickFilter { Edge = true },
        MeasureTool.LineToFace => new PickFilter { Edge = true, PlanarOnly = true, LinearOnly = true },
        MeasureTool.FaceToFace => new PickFilter { PlanarOnly = true },
        MeasureTool.Radius or MeasureTool.Diameter => new PickFilter { Face = true, Edge = true, RadiusOnly = true },
        MeasureTool.Angle => new PickFilter { Edge = true, PlanarOnly = true, LinearOnly = true },
        _ => new PickFilter(),
    };

    public static bool Single(MeasureTool tool) => tool is MeasureTool.Radius or MeasureTool.Diameter;

    /// <summary>Tools that pair two different entity kinds: the second pick of a kind replaces the first.</summary>
    public static bool Mixed(MeasureTool tool) =>
        tool is MeasureTool.PointToLine or MeasureTool.PointToFace or MeasureTool.LineToFace;
}

internal static class MeasureUi
{
    public static void ShowLeader(ThreeDWorkspace app, Vec3? a, Vec3? b)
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
}

internal sealed class MeasureToolPanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private readonly MeasureTool tool;
    private SelectionBox? _box;
    private PmTableNode? _out;

    public MeasureToolPanel(ThreeDWorkspace app, MeasureTool tool)
    {
        this.app = app;
        this.tool = tool;
        Icon = MeasureToolInfo.Icon(tool);
        Confirm = false;
    }

    public MeasureTool Tool => tool;

    public override string Title => MeasureToolInfo.Title(tool);

    public override List<PmNode> Render()
    {
        var filter = MeasureToolInfo.Filter(tool);
        _box = new SelectionBox(this, "Selections", filter, Convert, items =>
        {
            if (!MeasureToolInfo.Single(tool) && items.Count > 2)
                _box!.SetItems(items.Skip(items.Count - 2).ToList());
            MeasureNow();
        }, single: MeasureToolInfo.Single(tool), placeholder: FirstPrompt(), icon: MeasureToolInfo.Icon(tool));
        var valid = app.Sel.Items.Where(Allowed).ToList();
        if (MeasureToolInfo.Single(tool))
        {
            valid = valid.TakeLast(1).ToList();
        }
        else if (MeasureToolInfo.Mixed(tool))
        {
            var picked = new List<SelItem>();
            foreach (var it in valid)
            {
                if (picked.Count == 0) picked.Add(it);
                else if (picked[0].Kind != it.Kind) { picked.Add(it); break; }
                else picked[0] = it;
            }
            valid = picked;
        }
        else
        {
            valid = valid.Take(2).ToList();
        }
        var pre = valid.Select(Convert).Where(x => x != null).Select(x => x!).ToList();
        if (pre.Count > 0) _box.SetItems(pre);
        _out = new PmTableNode();
        MeasureNow();
        return new List<PmNode>
        {
            PanelKit.Sec("Selections", new PmNode?[] { _box.Node }),
            new PmBodySectionNode(_out, new PmParaNode(MeasureToolInfo.Hint(tool))),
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
            default:
                return null;
        }
    }

    private Vec3? NormalOf(SelItem it) =>
        it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index].Normal : null;

    private Vec3? DirOf(SelItem it) =>
        it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count ? app.Edges[it.Index].Dir : null;

    private double? RadiusOf(SelItem it)
    {
        double? r = null;
        if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < app.Faces.Count) r = app.Faces[it.Index].Radius;
        else if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count) r = app.Edges[it.Index].Radius;
        return r is double v && v != 0 ? v : null;
    }

    private bool Allowed(SelItem it)
    {
        if (it.Kind == SelKinds.Vertex)
            return tool is MeasureTool.PointToPoint or MeasureTool.PointToLine or MeasureTool.PointToFace;
        if (it.Kind == SelKinds.Edge)
        {
            if (it.Index < 0 || it.Index >= app.Edges.Count) return false;
            return tool switch
            {
                MeasureTool.PointToLine or MeasureTool.LineToLine => true,
                MeasureTool.LineToFace => DirOf(it) != null,
                MeasureTool.Radius or MeasureTool.Diameter => RadiusOf(it) != null,
                MeasureTool.Angle => DirOf(it) != null,
                _ => false,
            };
        }
        if (it.Kind == SelKinds.Face)
        {
            if (it.Index < 0 || it.Index >= app.Faces.Count) return false;
            return tool switch
            {
                MeasureTool.PointToFace or MeasureTool.LineToFace or MeasureTool.FaceToFace => NormalOf(it) != null,
                MeasureTool.Radius or MeasureTool.Diameter => RadiusOf(it) != null,
                MeasureTool.Angle => NormalOf(it) != null,
                _ => false,
            };
        }
        return false;
    }

    public override bool OnPick(SelItem item, bool additive)
    {
        var box = ActiveBox;
        if (box == null || !Allowed(item)) return false;
        var conv = Convert(item);
        if (conv == null) return false;
        var cur = box.Items.Select(i => i.Data as SelItem).Where(x => x != null).Select(x => x!).ToList();
        var next = new List<SelItem>();
        if (MeasureToolInfo.Single(tool))
        {
            if (cur.Count != 1 || !SelItem.SameItem(cur[0], item)) next.Add(item);
        }
        else
        {
            var sameAt = cur.FindIndex(x => SelItem.SameItem(x, item));
            if (sameAt >= 0)
            {
                cur.RemoveAt(sameAt);
                next = cur;
            }
            else
            {
                next = new List<SelItem>(cur);
                if (MeasureToolInfo.Mixed(tool))
                {
                    var sameKind = next.FindIndex(x => x.Kind == item.Kind);
                    if (sameKind >= 0) next[sameKind] = item;
                    else next.Add(item);
                }
                else
                {
                    next.Add(item);
                    if (next.Count > 2) next.RemoveRange(0, next.Count - 2);
                }
            }
        }
        _ = additive;
        box.SetItems(next.Select(Convert).Where(x => x != null).Select(x => x!).ToList());
        MeasureNow(commit: true);
        return true;
    }

    public override void OnBuild(BuildResult res)
    {
        if (_box == null)
        {
            MeasureNow();
            return;
        }
        var remapped = _box.Items
            .Select(b => b.Data is SelItem it ? SelItem.RemapItem(it, app.Faces, app.Edges, app.MeshOnly ? app.Mesh?.Vertices : null) : null)
            .Where(it => it != null && Allowed(it!))
            .Select(it => Convert(it!))
            .Where(x => x != null)
            .Select(x => x!)
            .ToList();
        if (MeasureToolInfo.Single(tool) && remapped.Count > 1)
            remapped = remapped.TakeLast(1).ToList();
        else if (!MeasureToolInfo.Single(tool) && remapped.Count > 2)
            remapped = remapped.TakeLast(2).ToList();
        _box.SetItems(remapped);
        MeasureNow();
    }

    private static string FirstPrompt(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint => "Select the first vertex",
        MeasureTool.PointToLine => "Select a vertex or an edge",
        MeasureTool.PointToFace => "Select a vertex or a planar face",
        MeasureTool.LineToLine => "Select the first edge",
        MeasureTool.LineToFace => "Select an edge or a planar face",
        MeasureTool.FaceToFace => "Select the first planar face",
        MeasureTool.Radius or MeasureTool.Diameter => "Select a circular edge or a round face",
        MeasureTool.Angle => "Select a line edge or a planar face",
        _ => "Select in the graphics area",
    };

    private string FirstPrompt() => FirstPrompt(tool);

    private string PromptFor(List<SelItem> items)
    {
        if (MeasureToolInfo.Single(tool))
            return items.Count == 0 ? FirstPrompt() : "";
        if (items.Count == 0) return FirstPrompt();
        if (items.Count >= 2) return "";
        var kind = items[0].Kind;
        return tool switch
        {
            MeasureTool.PointToPoint => "Select the second vertex",
            MeasureTool.PointToLine => kind == SelKinds.Vertex ? "Select an edge" : "Select a vertex",
            MeasureTool.PointToFace => kind == SelKinds.Vertex ? "Select a planar face" : "Select a vertex",
            MeasureTool.LineToLine => "Select the second edge",
            MeasureTool.LineToFace => kind == SelKinds.Edge ? "Select a planar face" : "Select an edge",
            MeasureTool.FaceToFace => "Select the second planar face",
            MeasureTool.Angle => "Select a second line edge or planar face",
            _ => "",
        };
    }

    private double? AngleOf(SelItem a, SelItem b)
    {
        var na = NormalOf(a);
        var nb = NormalOf(b);
        var va = na ?? DirOf(a);
        var vb = nb ?? DirOf(b);
        if (va is not Vec3 vav || vb is not Vec3 vbv) return null;
        var c = Math.Min(1, Math.Abs(Vec.Dot(Vec.Normalize(vav), Vec.Normalize(vbv))));
        // Between an edge and a face, the angle is to the surface, not to its normal.
        var mixed = (na != null) != (nb != null);
        return (mixed ? Math.Asin(c) : Math.Acos(c)) * 180 / Math.PI;
    }

    /// <summary>Point of a line edge closest to the plane along its normal; the edge's middle when parallel.</summary>
    private static Vec3 NearestOnEdgeToPlane(EdgeInfo e, Vec3 origin, Vec3 n)
    {
        var sa = Vec.Dot(Vec.Sub(e.A, origin), n);
        var sb = Vec.Dot(Vec.Sub(e.B, origin), n);
        var delta = sb - sa;
        if (Math.Abs(delta) < 1e-9) return e.Mid;
        return Vec.Lerp(e.A, e.B, Math.Clamp(-sa / delta, 0, 1));
    }

    private static MeasureTarget? TargetOf(SelItem it) =>
        it.Kind == SelKinds.Face ? MeasureTarget.Face(it.Index)
        : it.Kind == SelKinds.Edge ? MeasureTarget.Edge(it.Index)
        : it.Kind == SelKinds.Vertex ? MeasureTarget.Vertex(it.P) : null;

    private static bool Finite(Vec3 p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);

    private (Vec3 Center, Vec3 Rim)? CircleAnchor(SelItem it, double radius)
    {
        if (!double.IsFinite(radius) || radius <= 0) return null;
        if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count)
        {
            var edge = app.Edges[it.Index];
            if (edge.Center is not Vec3 center) return null;
            var axis = edge.Axis is Vec3 ax && Vec.Len(ax) > 1e-9 ? Vec.Normalize(ax) : new Vec3(0, 0, 1);
            var radial = Vec.Sub(edge.Mid, center);
            var dir = Vec.Len(radial) > 1e-9 ? Vec.Normalize(radial) : Vec.Perpendicular(axis);
            if (!Finite(center) || !Finite(dir)) return null;
            return (center, center + dir * radius);
        }
        if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < app.Faces.Count)
        {
            var face = app.Faces[it.Index];
            if (face.Axis is not AxisInfo ax) return null;
            var axisDir = Vec.Normalize(ax.D);
            if (Vec.Len(axisDir) < 0.5) axisDir = new Vec3(0, 0, 1);
            Vec3 center;
            Vec3 radial;
            if (face.Type == "sphere")
            {
                center = ax.P;
                radial = Vec.Sub(face.Center, center);
            }
            else
            {
                center = ax.P + axisDir * Vec.Dot(Vec.Sub(face.Center, ax.P), axisDir);
                radial = Vec.Sub(face.Center, center);
                radial = Vec.Sub(radial, axisDir * Vec.Dot(radial, axisDir));
            }
            var dir = Vec.Len(radial) > 1e-9 ? Vec.Normalize(radial) : Vec.Perpendicular(axisDir);
            if (!Finite(center) || !Finite(dir)) return null;
            return (center, center + dir * radius);
        }
        return null;
    }

    private MeasureAnnotation? RadiusAnnotation(SelItem it, double radius)
    {
        if (CircleAnchor(it, radius) is not { } circle) return null;
        var center = circle.Center;
        var rim = circle.Rim;
        if (tool == MeasureTool.Diameter)
            return new MeasureAnnotation { Kind = MeasureAnnotationKind.Diameter, Value = radius * 2, A = rim, B = center * 2 - rim };
        return new MeasureAnnotation { Kind = MeasureAnnotationKind.Radius, Value = radius, A = center, B = rim };
    }

    private Vec3? AngleAnchor(SelItem a, SelItem b)
    {
        if (TargetOf(a) is MeasureTarget ta && TargetOf(b) is MeasureTarget tb)
        {
            try
            {
                var r = app.Measure(ta, tb);
                if (Finite(r.P1) && Finite(r.P2)) return Vec.Lerp(r.P1, r.P2, 0.5);
            }
            catch (Exception)
            {
            }
        }
        Vec3? Rep(SelItem it) =>
            it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index].Center
            : it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count ? app.Edges[it.Index].Mid
            : null;
        if (Rep(a) is Vec3 pa && Rep(b) is Vec3 pb && Finite(pa) && Finite(pb)) return (pa + pb) * 0.5;
        return null;
    }

    private MeasureAnnotation? AngleAnnotation(double angle, SelItem a, SelItem b)
    {
        if (!double.IsFinite(angle) || angle < 0 || angle > 180) return null;
        if (AngleAnchor(a, b) is not Vec3 anchor || !Finite(anchor)) return null;
        return new MeasureAnnotation { Kind = MeasureAnnotationKind.Angle, Value = angle, A = anchor, B = anchor };
    }

    private void MeasureNow(bool commit = false)
    {
        var doc = app.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = Math.Max(2, doc.Decimals);
        string Xyz(Vec3 p) => string.Join(", ", ThreeDWorkspace.FormatGroup(new[] { p.X / u.Scale, p.Y / u.Scale, p.Z / u.Scale }, dec));
        string L(double v) => ThreeDWorkspace.FormatGroup(new[] { v / u.Scale }, dec)[0] + " " + u.Length;
        var items = _box?.Items.Select(i => i.Data as SelItem).Where(x => x != null).Select(x => x!).ToList() ?? new List<SelItem>();
        var rows = new List<(string Key, string Value)>();
        MeasureAnnotation? candidate = null;
        if (MeasureToolInfo.Single(tool))
        {
            ShowLeader(null, null);
            if (items.Count == 1)
            {
                var it = items[0];
                var r = RadiusOf(it);
                if (r is double rad)
                {
                    var radius = ("Radius", L(rad));
                    var diameter = ("Diameter", L(rad * 2));
                    if (tool == MeasureTool.Diameter)
                    {
                        rows.Add(diameter);
                        rows.Add(radius);
                    }
                    else
                    {
                        rows.Add(radius);
                        rows.Add(diameter);
                    }
                    if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count && app.Edges[it.Index].Center is Vec3 c)
                        rows.Add(("Center", Xyz(c)));
                    candidate = RadiusAnnotation(it, rad);
                }
                else
                {
                    rows.Add((tool == MeasureTool.Diameter ? "Diameter" : "Radius", Loc.T("Not applicable")));
                }
            }
        }
        else if (items.Count == 2)
        {
            var a = items[0];
            var b = items[1];
            if (tool == MeasureTool.Angle)
            {
                ShowLeader(null, null);
                if (AngleOf(a, b) is double ang)
                {
                    rows.Add(("Angle", Units.FormatNumber(ang, 2) + "°"));
                    candidate = AngleAnnotation(ang, a, b);
                }
                else
                {
                    rows.Add(("Angle", Loc.T("Not applicable")));
                }
            }
            else if (tool is MeasureTool.PointToFace or MeasureTool.LineToFace)
            {
                var faceItem = a.Kind == SelKinds.Face ? a : b;
                var otherItem = a.Kind == SelKinds.Face ? b : a;
                Vec3? onEntity = null;
                if (NormalOf(faceItem) is Vec3 nv && faceItem.Index >= 0 && faceItem.Index < app.Faces.Count)
                {
                    var face = app.Faces[faceItem.Index];
                    var n = Vec.Normalize(nv);
                    var origin = face.Frame?.O ?? face.Center;
                    if (tool == MeasureTool.PointToFace && otherItem.Kind == SelKinds.Vertex)
                        onEntity = otherItem.P;
                    else if (tool == MeasureTool.LineToFace && otherItem.Kind == SelKinds.Edge
                        && otherItem.Index >= 0 && otherItem.Index < app.Edges.Count)
                        onEntity = NearestOnEdgeToPlane(app.Edges[otherItem.Index], origin, n);
                    if (onEntity is Vec3 p)
                    {
                        var signed = Vec.Dot(Vec.Sub(p, origin), n);
                        var foot = Vec.Sub(p, Vec.Scale(n, signed));
                        rows.Add(("Distance", L(Math.Abs(signed))));
                        var d = Vec.Sub(foot, p);
                        rows.Add(("dX, dY, dZ", Xyz(new Vec3(Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z)))));
                        if (tool == MeasureTool.LineToFace && AngleOf(a, b) is double ang)
                            rows.Add(("Angle", Units.FormatNumber(ang, 2) + "°"));
                        ShowLeader(p, foot);
                        var distance = Math.Abs(signed);
                        if (distance > 1e-9)
                            candidate = new MeasureAnnotation { Kind = MeasureAnnotationKind.Distance, Value = distance, A = p, B = foot };
                    }
                }
                if (onEntity == null)
                {
                    ShowLeader(null, null);
                    rows.Add(("Distance", Loc.T("Not applicable")));
                }
            }
            else
            {
                var ta = TargetOf(a);
                var tb = TargetOf(b);
                if (ta != null && tb != null)
                {
                    try
                    {
                        var r = app.Measure(ta, tb);
                        rows.Add(("Distance", L(r.Distance)));
                        var d = r.P2 - r.P1;
                        rows.Add(("dX, dY, dZ", Xyz(new Vec3(Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z)))));
                        if (tool is MeasureTool.LineToLine or MeasureTool.FaceToFace
                            && AngleOf(a, b) is double ang)
                            rows.Add(("Angle", Units.FormatNumber(ang, 2) + "°"));
                        ShowLeader(r.P1, r.P2);
                        if (r.Distance > 1e-9)
                            candidate = new MeasureAnnotation { Kind = MeasureAnnotationKind.Distance, Value = r.Distance, A = r.P1, B = r.P2 };
                    }
                    catch (Exception ex)
                    {
                        ShowLeader(null, null);
                        rows.Add(("Distance", ThreeDText.Error(ex.Message)));
                    }
                }
                else
                {
                    ShowLeader(null, null);
                }
            }
        }
        else
        {
            ShowLeader(null, null);
        }
        _out?.SetRows(rows);
        SetMessage("", PromptFor(items));
        if (commit && candidate is { IsValid: true }) _ = app.AddMeasureAnnotation(candidate);
    }

    private void ShowLeader(Vec3? a, Vec3? b) => MeasureUi.ShowLeader(app, a, b);

    public override bool Ok() => true;

    public override void Dispose() => ReleaseOverlay();
    internal override void ReleaseOverlay() => ShowLeader(null, null);
}
