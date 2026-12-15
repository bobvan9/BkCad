// Ported from reference/everything/src/parametric/src/model/features.ts (AGPL-3.0-only).
// Feature factories, display names and parameter metadata.

using System.Text.RegularExpressions;

namespace BkCad.Parametric.Model;

public sealed record ParamField(string Path, string Kind, string Label);

public static class Features
{
    /// <summary>Paths (dot separated) of numeric parameters per feature type.</summary>
    public static readonly IReadOnlyDictionary<FeatureType, List<ParamField>> PARAM_FIELDS = BuildParamFields();

    private static Dictionary<FeatureType, List<ParamField>> BuildParamFields()
    {
        var d = new Dictionary<FeatureType, List<ParamField>>
        {
            [FeatureType.extrude] = new()
            {
                new("depth", "length", "Depth"),
                new("dir2.depth", "length", "Depth (Direction 2)"),
                new("draft", "angle", "Draft angle"),
            },
            [FeatureType.revolve] = new() { new("angle", "angle", "Angle") },
            [FeatureType.fillet] = new() { new("radius", "length", "Radius") },
            [FeatureType.chamfer] = new()
            {
                new("distance", "length", "Distance"),
                new("distance2", "length", "Distance 2"),
                new("angle", "angle", "Angle"),
            },
            [FeatureType.shell] = new() { new("thickness", "length", "Thickness") },
            [FeatureType.hole] = new()
            {
                new("diameter", "length", "Diameter"),
                new("depth", "length", "Depth"),
                new("cbDiameter", "length", "Counterbore diameter"),
                new("cbDepth", "length", "Counterbore depth"),
                new("csDiameter", "length", "Countersink diameter"),
                new("csAngle", "angle", "Countersink angle"),
            },
            [FeatureType.linearPattern] = new()
            {
                new("dir1.spacing", "length", "Spacing"),
                new("dir1.count", "count", "Instances"),
                new("dir2.spacing", "length", "Spacing (Direction 2)"),
                new("dir2.count", "count", "Instances (Direction 2)"),
            },
            [FeatureType.circularPattern] = new()
            {
                new("angle", "angle", "Angle"),
                new("count", "count", "Instances"),
            },
            [FeatureType.plane] = new() { new("offset", "length", "Offset") },
            [FeatureType.draft] = new() { new("angle", "angle", "Draft angle") },
            [FeatureType.baseFlange] = new()
            {
                new("sm.thickness", "length", "Thickness"),
                new("sm.radius", "length", "Bend radius"),
                new("sm.allowanceValue", "length", "Bend allowance"),
                new("depth", "length", "Depth"),
            },
            [FeatureType.edgeFlange] = new()
            {
                new("length", "length", "Flange length"),
                new("angle", "angle", "Angle"),
                new("offset1", "length", "Offset 1"),
                new("offset2", "length", "Offset 2"),
            },
            [FeatureType.sketchedBend] = new() { new("angle", "angle", "Angle") },
            [FeatureType.hem] = new()
            {
                new("length", "length", "Length"),
                new("gap", "length", "Gap"),
            },
            [FeatureType.structuralMember] = new()
            {
                new("rotation", "angle", "Rotation angle"),
                new("gap", "length", "Gap"),
                new("gap2", "length", "Gap between groups"),
            },
            [FeatureType.trimExtend] = new() { new("gap", "length", "Gap") },
            [FeatureType.endCap] = new()
            {
                new("thickness", "length", "Thickness"),
                new("offset", "length", "Offset"),
            },
            [FeatureType.gusset] = new()
            {
                new("d1", "length", "Distance 1"),
                new("d2", "length", "Distance 2"),
                new("d3", "length", "Distance 3"),
                new("thickness", "length", "Thickness"),
                new("chamfer", "length", "Chamfer distance"),
            },
            [FeatureType.weldBead] = new() { new("size", "length", "Bead size") },
        };
        foreach (var kv in Surfaces.SURFACE_PARAM_FIELDS) d[kv.Key] = kv.Value;
        return d;
    }

    /// <summary>
    /// Whether a feature uses a parameter in its current mode (the property panel
    /// hides the ones it does not). A value it does not use, such as Distance 2 of
    /// an equal-distance chamfer, cannot fail it, whatever its expression says.
    /// </summary>
    public static bool ParamActive(Feature f, string path)
    {
        switch (f)
        {
            case ExtrudeFeature e:
                if (path == "depth") return e.End != "throughAll";
                if (path == "dir2.depth") return e.Dir2 is not null && e.End != "midPlane" && e.Dir2.End != "throughAll";
                // As the panel shows it: an equation ("=Angle") or a positive number turns the draft on.
                if (path == "draft") return e.Draft.ToJsString().Trim().StartsWith("=") || (e.Draft.IsNumber ? e.Draft.Number > 0 : (double.TryParse(e.Draft.Text, out var dv) && dv > 0));
                return true;
            case ChamferFeature c:
                if (path == "distance2") return c.Mode == "twoDistance";
                if (path == "angle") return c.Mode == "distanceAngle";
                return true;
            case HoleFeature h:
                if (path == "depth") return h.End != "throughAll";
                if (path == "cbDiameter" || path == "cbDepth") return h.Kind == "counterbore";
                if (path == "csDiameter" || path == "csAngle") return h.Kind == "countersink";
                return true;
            case LinearPatternFeature lp:
                return !path.StartsWith("dir2.") || lp.Dir2 is not null;
            case BaseFlangeFeature bf:
                return path != "sm.allowanceValue" || bf.Sm.Allowance != "kFactor";
            case HemFeature hem:
                return path != "gap" || hem.Kind == "open";
            case StructuralMemberFeature sm:
                return path != "gap2" || sm.TrimGroups;
            case GussetFeature g:
                return path != "d3" || g.Shape == "polygonal";
            default:
                return true;
        }
    }

    public static readonly IReadOnlyDictionary<FeatureType, string> BASE_NAMES = BuildBaseNames();

    private static Dictionary<FeatureType, string> BuildBaseNames()
    {
        var d = new Dictionary<FeatureType, string>
        {
            [FeatureType.sketch] = "Sketch",
            [FeatureType.extrude] = "Extrude",
            [FeatureType.revolve] = "Revolve",
            [FeatureType.fillet] = "Fillet",
            [FeatureType.chamfer] = "Chamfer",
            [FeatureType.shell] = "Shell",
            [FeatureType.hole] = "Hole",
            [FeatureType.linearPattern] = "Linear Pattern",
            [FeatureType.circularPattern] = "Circular Pattern",
            [FeatureType.mirror] = "Mirror",
            [FeatureType.plane] = "Plane",
            [FeatureType.loft] = "Loft",
            [FeatureType.sweep] = "Sweep",
            [FeatureType.draft] = "Draft",
            [FeatureType.import] = "Imported",
            [FeatureType.baseFlange] = "Base-Flange",
            [FeatureType.edgeFlange] = "Edge-Flange",
            [FeatureType.sketchedBend] = "Sketched Bend",
            [FeatureType.hem] = "Hem",
            [FeatureType.structuralMember] = "Structural Member",
            [FeatureType.trimExtend] = "Trim/Extend",
            [FeatureType.endCap] = "End Cap",
            [FeatureType.gusset] = "Gusset",
            [FeatureType.weldBead] = "Fillet Bead",
        };
        foreach (var kv in Surfaces.SURFACE_BASE_NAMES) d[kv.Key] = kv.Value;
        return d;
    }

    public static readonly IReadOnlyDictionary<FeatureType, string> FEATURE_LABELS = BuildFeatureLabels();

    private static Dictionary<FeatureType, string> BuildFeatureLabels()
    {
        var d = new Dictionary<FeatureType, string>
        {
            [FeatureType.sketch] = "Sketch",
            [FeatureType.extrude] = "Extrude",
            [FeatureType.revolve] = "Revolve",
            [FeatureType.fillet] = "Fillet",
            [FeatureType.chamfer] = "Chamfer",
            [FeatureType.shell] = "Shell",
            [FeatureType.hole] = "Hole",
            [FeatureType.linearPattern] = "Linear Pattern",
            [FeatureType.circularPattern] = "Circular Pattern",
            [FeatureType.mirror] = "Mirror",
            [FeatureType.plane] = "Reference Plane",
            [FeatureType.loft] = "Loft",
            [FeatureType.sweep] = "Sweep",
            [FeatureType.draft] = "Draft",
            [FeatureType.import] = "Imported Body",
            [FeatureType.baseFlange] = "Base Flange/Tab",
            [FeatureType.edgeFlange] = "Edge Flange",
            [FeatureType.sketchedBend] = "Sketched Bend",
            [FeatureType.hem] = "Hem",
            [FeatureType.structuralMember] = "Structural Member",
            [FeatureType.trimExtend] = "Trim/Extend",
            [FeatureType.endCap] = "End Cap",
            [FeatureType.gusset] = "Gusset",
            [FeatureType.weldBead] = "Fillet Bead",
        };
        foreach (var kv in Surfaces.SURFACE_LABELS) d[kv.Key] = kv.Value;
        return d;
    }

    public static string FeatureIcon(Feature f)
    {
        if (Surfaces.IsSurfaceFeature(f)) return Surfaces.SurfaceIcon(f);
        return f switch
        {
            SketchFeature => "sketchFeature",
            ExtrudeFeature e => e.Cut ? "extrudeCut" : "extrude",
            RevolveFeature r => r.Cut ? "revolveCut" : "revolve",
            LoftFeature => "loft",
            SweepFeature => "sweep",
            ImportFeature => "part",
            _ => JsonUtil.EnumName(f.Type),
        };
    }

    /// <summary>Next free display name such as "Extrude3".</summary>
    public static string NextName(PartDocument doc, string baseName)
    {
        var n = 1;
        var names = new HashSet<string>(doc.Features.Select(f => f.Name));
        while (names.Contains($"{baseName}{n}")) n++;
        return $"{baseName}{n}";
    }

    public static string DefaultName(PartDocument doc, FeatureType type, bool cut = false)
    {
        var b = cut && (type == FeatureType.extrude || type == FeatureType.revolve) ? $"Cut-{BASE_NAMES[type]}" : BASE_NAMES[type];
        return NextName(doc, b);
    }

    // ---- factories ----

    public static SketchFeature NewSketch(string id, string name, PlaneRef plane) => new() { Id = id, Name = name, Plane = plane, Entities = new(), Constraints = new() };

    public static ExtrudeFeature NewExtrude(string id, string name, string sketch, bool cut, Param depth) => new()
    {
        Id = id, Name = name, Sketch = sketch, Cut = cut, End = cut ? "throughAll" : "blind", Depth = depth, Flip = false, Dir2 = null, Draft = 0, DraftOutward = false, Thin = null,
    };

    public static RevolveFeature NewRevolve(string id, string name, string sketch, bool cut) => new()
    {
        Id = id, Name = name, Sketch = sketch, Cut = cut, Axis = null, End = "blind", Angle = 360, Flip = false, Thin = null,
    };

    public static FilletFeature NewFillet(string id, string name, Param radius) => new() { Id = id, Name = name, Edges = new(), Faces = new(), Radius = radius };

    public static ChamferFeature NewChamfer(string id, string name, Param distance) => new()
    {
        Id = id, Name = name, Edges = new(), Faces = new(), Mode = "distance", Distance = distance, Distance2 = distance, Angle = 45, Flip = false,
    };

    public static ShellFeature NewShell(string id, string name, Param thickness) => new() { Id = id, Name = name, Faces = new(), Thickness = thickness, Outward = false };

    public static HoleFeature NewHole(string id, string name, string sketch, Param diameter) => new()
    {
        Id = id, Name = name, Sketch = sketch, Kind = "simple", Diameter = diameter, End = "throughAll", Depth = diameter.Number * 2, CbDiameter = diameter.Number * 1.8, CbDepth = diameter.Number * 0.6,
        CsDiameter = diameter.Number * 2, CsAngle = 90, Flip = false,
    };

    public static LinearPatternFeature NewLinearPattern(string id, string name, List<string> seeds, Param spacing) => new()
    {
        Id = id, Name = name, Seeds = seeds, Dir1 = new PatternDir { Ref = null, Spacing = spacing, Count = 3, Flip = false }, Dir2 = null,
    };

    public static CircularPatternFeature NewCircularPattern(string id, string name, List<string> seeds) => new()
    {
        Id = id, Name = name, Seeds = seeds, Axis = null, Angle = 360, Count = 4, Equal = true, Flip = false,
    };

    public static MirrorFeature NewMirror(string id, string name, List<string> seeds) => new() { Id = id, Name = name, Seeds = seeds, Plane = null };

    public static PlaneFeature NewPlane(string id, string name, PlaneRef? reference, Param offset) => new() { Id = id, Name = name, Ref = reference, Offset = offset, Flip = false };

    public static LoftFeature NewLoft(string id, string name, List<string> profiles, bool cut) => new() { Id = id, Name = name, Profiles = profiles, Cut = cut, Ruled = false };

    public static SweepFeature NewSweep(string id, string name, bool cut) => new() { Id = id, Name = name, Profile = null, Path = null, Cut = cut };

    public static DraftFeature NewDraft(string id, string name) => new() { Id = id, Name = name, Faces = new(), Neutral = null, Angle = 3, Flip = false };

    /// <summary>Features that consume a sketch (the sketch is shown nested under them).</summary>
    public static List<string> ConsumedSketches(Feature f)
    {
        if (Surfaces.IsSurfaceFeature(f)) return Surfaces.SurfaceSketches(f);
        switch (f)
        {
            case ExtrudeFeature e: return new List<string> { e.Sketch };
            case RevolveFeature r: return new List<string> { r.Sketch };
            case HoleFeature h: return new List<string> { h.Sketch };
            case BaseFlangeFeature bf: return new List<string> { bf.Sketch };
            case SketchedBendFeature sb: return new List<string> { sb.Sketch };
            case LoftFeature l: return new List<string>(l.Profiles);
            case SweepFeature s: return new[] { s.Profile, s.Path }.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList();
            default: return new List<string>();
        }
    }

    private static readonly Regex TrailingHash = new(@"#\d+$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Ids of the features that created a named face or edge. Face names start
    /// with the creating feature ("f3:cap1"), patterned and mirrored copies add
    /// "@&lt;pattern&gt;.&lt;n&gt;", and edge names join the names of their faces with "|".
    /// </summary>
    public static List<string> RefFeatureIds(string name)
    {
        var output = new List<string>();
        foreach (var part in name.Split('|'))
        {
            var pieces = TrailingHash.Replace(part, "").Split('@');
            var baseName = pieces[0];
            var i = baseName.IndexOf(':');
            if (i > 0) output.Add(baseName[..i]);
            for (var k = 1; k < pieces.Length; k++)
            {
                var id = pieces[k].Split('.')[0];
                if (id.Length > 0) output.Add(id);
            }
        }
        return output;
    }

    /// <summary>Ids of features a feature depends on (for delete warnings and ordering).</summary>
    public static List<string> Dependencies(Feature f)
    {
        var seen = new HashSet<string>();
        var output = new List<string>();
        void Add(string id) { if (seen.Add(id)) output.Add(id); }
        foreach (var s in ConsumedSketches(f)) Add(s);
        void VisitName(string name) { foreach (var id in RefFeatureIds(name)) if (id != f.Id) Add(id); }
        void VisitPlane(PlaneRef? p)
        {
            if (p?.Kind == "feature" && p.Id is not null) Add(p.Id);
            else if (p?.Kind == "face" && p.Face is not null) VisitName(p.Face.Name);
        }
        void VisitAxis(AxisRef? a)
        {
            if (a?.Kind == "sketchLine" && a.Sketch is not null) Add(a.Sketch);
            else if (a?.Kind == "edge" && a.Edge is not null) VisitName(a.Edge.Name);
            else if (a?.Kind == "face" && a.Face is not null) VisitName(a.Face.Name);
        }
        if (f is SketchFeature sf)
        {
            VisitPlane(sf.Plane);
            // Geometry projected from the model depends on the features that made its edges.
            foreach (var e in sf.Entities)
            {
                if (e.Ext?.Kind == "edge" && e.Ext.Edge is not null) VisitName(e.Ext.Edge.Name);
                else if (e.Ext?.Kind == "vertex" && e.Ext.Edges is not null) e.Ext.Edges.ForEach(r => VisitName(r.Name));
            }
        }
        if (f is PlaneFeature pf) VisitPlane(pf.Ref);
        if (f is MirrorFeature mf) { VisitPlane(mf.Plane); mf.Seeds.ForEach(Add); }
        if (f is DraftFeature df) { VisitPlane(df.Neutral); df.Faces.ForEach(r => VisitName(r.Name)); }
        if (f is LinearPatternFeature lp) { lp.Seeds.ForEach(Add); foreach (var d in new[] { lp.Dir1, lp.Dir2 }) VisitAxis(d?.Ref); }
        if (f is CircularPatternFeature cp) { cp.Seeds.ForEach(Add); VisitAxis(cp.Axis); }
        if (f is RevolveFeature rf) VisitAxis(rf.Axis);
        if (f is FilletFeature ff) { ff.Edges.ForEach(r => VisitName(r.Name)); ff.Faces.ForEach(r => VisitName(r.Name)); }
        if (f is ChamferFeature cf) { cf.Edges.ForEach(r => VisitName(r.Name)); cf.Faces.ForEach(r => VisitName(r.Name)); }
        if (f is ShellFeature shf) shf.Faces.ForEach(r => VisitName(r.Name));
        if (Surfaces.IsSurfaceFeature(f)) Surfaces.SurfaceRefs(f, VisitName, VisitPlane, VisitAxis);
        if (f is EdgeFlangeFeature ef) ef.Edges.ForEach(r => VisitName(r.Name));
        if (f is HemFeature hem) hem.Edges.ForEach(r => VisitName(r.Name));
        // Weldments: the layout sketches of members, the members trimmed and the faces picked.
        if (f is StructuralMemberFeature sm) foreach (var g in sm.Groups) foreach (var s in g.Segments) Add(s.Sketch);
        if (f is TrimExtendFeature te)
        {
            foreach (var m in te.Members.Concat(te.BoundaryMembers)) if (m.Feature != f.Id) Add(m.Feature);
            te.Faces.ForEach(r => VisitName(r.Name));
        }
        if (f is EndCapFeature ec) ec.Faces.ForEach(r => VisitName(r.Name));
        if (f is GussetFeature gf) gf.Faces.ForEach(r => VisitName(r.Name));
        if (f is WeldBeadFeature wb) wb.Edges.ForEach(r => VisitName(r.Name));
        return output;
    }

    /// <summary>Gets a numeric parameter by its dot path (see PARAM_FIELDS).</summary>
    public static Param? GetPath(Feature f, string path)
    {
        switch (f)
        {
            case ExtrudeFeature e:
                if (path == "depth") return e.Depth;
                if (path == "dir2.depth") return e.Dir2?.Depth;
                if (path == "draft") return e.Draft;
                break;
            case RevolveFeature r: if (path == "angle") return r.Angle; break;
            case FilletFeature fi: if (path == "radius") return fi.Radius; break;
            case ChamferFeature c:
                if (path == "distance") return c.Distance;
                if (path == "distance2") return c.Distance2;
                if (path == "angle") return c.Angle;
                break;
            case ShellFeature s: if (path == "thickness") return s.Thickness; break;
            case HoleFeature h:
                if (path == "diameter") return h.Diameter;
                if (path == "depth") return h.Depth;
                if (path == "cbDiameter") return h.CbDiameter;
                if (path == "cbDepth") return h.CbDepth;
                if (path == "csDiameter") return h.CsDiameter;
                if (path == "csAngle") return h.CsAngle;
                break;
            case LinearPatternFeature lp:
                if (path == "dir1.spacing") return lp.Dir1.Spacing;
                if (path == "dir1.count") return lp.Dir1.Count;
                if (path == "dir2.spacing") return lp.Dir2?.Spacing;
                if (path == "dir2.count") return lp.Dir2?.Count;
                break;
            case CircularPatternFeature cp:
                if (path == "angle") return cp.Angle;
                if (path == "count") return cp.Count;
                break;
            case PlaneFeature p: if (path == "offset") return p.Offset; break;
            case DraftFeature d: if (path == "angle") return d.Angle; break;
            case SurfaceExtrudeFeature se:
                if (path == "depth") return se.Depth;
                if (path == "dir2.depth") return se.Dir2?.Depth;
                break;
            case SurfaceRevolveFeature sr: if (path == "angle") return sr.Angle; break;
            case SurfaceOffsetFeature so: if (path == "distance") return so.Distance; break;
            case SurfaceExtendFeature sx: if (path == "distance") return sx.Distance; break;
            case SurfaceKnitFeature sk: if (path == "tolerance") return sk.Tolerance; break;
            case ThickenFeature t: if (path == "thickness") return t.Thickness; break;
            case BaseFlangeFeature bf:
                if (path == "sm.thickness") return bf.Sm.Thickness;
                if (path == "sm.radius") return bf.Sm.Radius;
                if (path == "sm.allowanceValue") return bf.Sm.AllowanceValue;
                if (path == "depth") return bf.Depth;
                break;
            case EdgeFlangeFeature ef:
                if (path == "length") return ef.Length;
                if (path == "angle") return ef.Angle;
                if (path == "offset1") return ef.Offset1;
                if (path == "offset2") return ef.Offset2;
                break;
            case SketchedBendFeature sb: if (path == "angle") return sb.Angle; break;
            case HemFeature hem:
                if (path == "length") return hem.Length;
                if (path == "gap") return hem.Gap;
                break;
            case StructuralMemberFeature sm:
                if (path == "rotation") return sm.Rotation;
                if (path == "gap") return sm.Gap;
                if (path == "gap2") return sm.Gap2;
                break;
            case TrimExtendFeature te: if (path == "gap") return te.Gap; break;
            case EndCapFeature ec:
                if (path == "thickness") return ec.Thickness;
                if (path == "offset") return ec.Offset;
                break;
            case GussetFeature g:
                if (path == "d1") return g.D1;
                if (path == "d2") return g.D2;
                if (path == "d3") return g.D3;
                if (path == "thickness") return g.Thickness;
                if (path == "chamfer") return g.Chamfer;
                break;
            case WeldBeadFeature wb: if (path == "size") return wb.Size; break;
        }
        return null;
    }

    /// <summary>Sets a numeric parameter by its dot path (see PARAM_FIELDS).</summary>
    public static void SetPath(Feature f, string path, Param value)
    {
        switch (f)
        {
            case ExtrudeFeature e:
                if (path == "depth") e.Depth = value;
                else if (path == "dir2.depth") { if (e.Dir2 is not null) e.Dir2.Depth = value; }
                else if (path == "draft") e.Draft = value;
                break;
            case RevolveFeature r: if (path == "angle") r.Angle = value; break;
            case FilletFeature fi: if (path == "radius") fi.Radius = value; break;
            case ChamferFeature c:
                if (path == "distance") c.Distance = value;
                else if (path == "distance2") c.Distance2 = value;
                else if (path == "angle") c.Angle = value;
                break;
            case ShellFeature s: if (path == "thickness") s.Thickness = value; break;
            case HoleFeature h:
                if (path == "diameter") h.Diameter = value;
                else if (path == "depth") h.Depth = value;
                else if (path == "cbDiameter") h.CbDiameter = value;
                else if (path == "cbDepth") h.CbDepth = value;
                else if (path == "csDiameter") h.CsDiameter = value;
                else if (path == "csAngle") h.CsAngle = value;
                break;
            case LinearPatternFeature lp:
                if (path == "dir1.spacing") lp.Dir1.Spacing = value;
                else if (path == "dir1.count") lp.Dir1.Count = value;
                else if (path == "dir2.spacing") { if (lp.Dir2 is not null) lp.Dir2.Spacing = value; }
                else if (path == "dir2.count") { if (lp.Dir2 is not null) lp.Dir2.Count = value; }
                break;
            case CircularPatternFeature cp:
                if (path == "angle") cp.Angle = value;
                else if (path == "count") cp.Count = value;
                break;
            case PlaneFeature p: if (path == "offset") p.Offset = value; break;
            case DraftFeature d: if (path == "angle") d.Angle = value; break;
            case SurfaceExtrudeFeature se:
                if (path == "depth") se.Depth = value;
                else if (path == "dir2.depth") { if (se.Dir2 is not null) se.Dir2.Depth = value; }
                break;
            case SurfaceRevolveFeature sr: if (path == "angle") sr.Angle = value; break;
            case SurfaceOffsetFeature so: if (path == "distance") so.Distance = value; break;
            case SurfaceExtendFeature sx: if (path == "distance") sx.Distance = value; break;
            case SurfaceKnitFeature sk: if (path == "tolerance") sk.Tolerance = value; break;
            case ThickenFeature t: if (path == "thickness") t.Thickness = value; break;
            case BaseFlangeFeature bf:
                if (path == "sm.thickness") bf.Sm.Thickness = value;
                else if (path == "sm.radius") bf.Sm.Radius = value;
                else if (path == "sm.allowanceValue") bf.Sm.AllowanceValue = value;
                else if (path == "depth") bf.Depth = value;
                break;
            case EdgeFlangeFeature ef:
                if (path == "length") ef.Length = value;
                else if (path == "angle") ef.Angle = value;
                else if (path == "offset1") ef.Offset1 = value;
                else if (path == "offset2") ef.Offset2 = value;
                break;
            case SketchedBendFeature sb: if (path == "angle") sb.Angle = value; break;
            case HemFeature hem:
                if (path == "length") hem.Length = value;
                else if (path == "gap") hem.Gap = value;
                break;
            case StructuralMemberFeature sm:
                if (path == "rotation") sm.Rotation = value;
                else if (path == "gap") sm.Gap = value;
                else if (path == "gap2") sm.Gap2 = value;
                break;
            case TrimExtendFeature te: if (path == "gap") te.Gap = value; break;
            case EndCapFeature ec:
                if (path == "thickness") ec.Thickness = value;
                else if (path == "offset") ec.Offset = value;
                break;
            case GussetFeature g:
                if (path == "d1") g.D1 = value;
                else if (path == "d2") g.D2 = value;
                else if (path == "d3") g.D3 = value;
                else if (path == "thickness") g.Thickness = value;
                else if (path == "chamfer") g.Chamfer = value;
                break;
            case WeldBeadFeature wb: if (path == "size") wb.Size = value; break;
        }
    }
}
