// Command registry and the parametric command set, ported from
// app/commands.ts and app/actions.ts (AGPL-3.0-only). Commands whose panels
// are not ported yet stay registered with their upstream label, icon and
// shortcut, disabled, so menus show them the way the reference does.

using System.Diagnostics;
using BkCad.App.Chrome;
using BkCad.Parametric;
using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BkCad.Parametric.Platform;
using BkCad.Parametric.Render;
using BkCad.Parametric.Sketch;

namespace BkCad.App.Parametric;

internal sealed class ParaCommand
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public string? Icon { get; init; }
    public string? Shortcut { get; init; }
    public string? Description { get; init; }
    public string Keywords { get; init; } = "";
    public Action? Run { get; init; }
    public Func<bool>? Enabled { get; init; }
    public Func<bool>? Checked { get; init; }
    public bool Hidden { get; init; }
    public bool ReleaseShortcut { get; init; }
}

internal sealed class ParaCommandRegistry
{
    private readonly Dictionary<string, ParaCommand> map = new(StringComparer.Ordinal);
    private readonly List<ParaCommand> order = new();
    private static readonly HashSet<string> NotRepeated = new(StringComparer.Ordinal) { "repeat", "undo", "redo", "redo2", "delete" };

    public event Action? Changed;
    public string? LastRun { get; private set; }

    public void Register(ParaCommand c)
    {
        if (!map.ContainsKey(c.Id)) order.Add(c);
        map[c.Id] = c;
    }

    public IReadOnlyList<ParaCommand> All => order;
    public ParaCommand? Get(string id) => map.TryGetValue(id, out var c) ? c : null;
    public string Label(string id) => Get(id)?.Label ?? id;

    public bool IsEnabled(string id)
    {
        var c = Get(id);
        return c != null && (c.Enabled != null ? c.Enabled() : c.Run != null);
    }

    public bool IsChecked(string id) => Get(id)?.Checked?.Invoke() ?? false;

    public bool Run(string id)
    {
        var c = Get(id);
        if (c == null || (c.Enabled != null && !c.Enabled()) || c.Run == null) return false;
        if (!NotRepeated.Contains(id)) LastRun = id;
        try
        {
            c.Run();
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
        Changed?.Invoke();
        return true;
    }

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>Finds the command bound to a key press (eventShortcut of the browser edition).</summary>
    public ParaCommand? Match(Keys keyData)
    {
        var key = EventShortcut(keyData);
        if (key == null) return null;
        foreach (var c in order)
            if (c.Shortcut != null && Normalize(c.Shortcut) == key) return c;
        return null;
    }

    public static string? EventShortcut(Keys keyData)
    {
        var code = keyData & Keys.KeyCode;
        if (code is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return null;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        var shift = (keyData & Keys.Shift) != 0;
        string? k = code switch
        {
            Keys.Space => "space",
            Keys.Return => "enter",
            Keys.Escape => "escape",
            Keys.Delete => "delete",
            Keys.Back => "backspace",
            Keys.F1 => "f1",
            Keys.Oemplus or Keys.Add => "+",
            Keys.OemMinus or Keys.Subtract => "-",
            Keys.D0 or Keys.NumPad0 => "0",
            Keys.D1 or Keys.NumPad1 => "1",
            Keys.D2 or Keys.NumPad2 => "2",
            Keys.D3 or Keys.NumPad3 => "3",
            Keys.D4 or Keys.NumPad4 => "4",
            Keys.D5 or Keys.NumPad5 => "5",
            Keys.D6 or Keys.NumPad6 => "6",
            Keys.D7 or Keys.NumPad7 => "7",
            Keys.D8 or Keys.NumPad8 => "8",
            Keys.D9 or Keys.NumPad9 => "9",
            Keys.OemQuestion => shift ? "?" : "/",
            Keys.OemPeriod => ".",
            Keys.Oemcomma => ",",
            _ => null,
        };
        if (k == null)
        {
            if (code is >= Keys.A and <= Keys.Z) k = ((char)('a' + (code - Keys.A))).ToString();
            else if (code is >= Keys.F1 and <= Keys.F24) k = "f" + ((int)code - (int)Keys.F1 + 1);
            else return null;
        }
        return $"{(ctrl ? "C" : "")}{(alt ? "A" : "")}{(shift ? "S" : "")}:{k}";
    }

    public static string Normalize(string s)
    {
        var parts = s.Split('+');
        // "Shift+?" and the like keep a trailing empty part when split; the key is the last non-empty token.
        var key = parts[^1];
        var mods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var p = parts[i];
            if (p.Length == 0 && i == parts.Length - 2 && key.Length == 0) continue;
            mods.Add(p.ToLowerInvariant());
        }
        if (key.Length == 0 && parts.Length > 1) key = "+";
        var ctrl = mods.Contains("ctrl") || mods.Contains("control");
        return $"{(ctrl ? "C" : "")}{(mods.Contains("alt") ? "A" : "")}{(mods.Contains("shift") ? "S" : "")}:{key.ToLowerInvariant()}";
    }

    public static string FormatShortcut(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("Control+", "Ctrl+");
    }

    /// <summary>Command search (the box in shell.ts and the command palette).</summary>
    public List<ParaCommand> Search(string q)
    {
        var s = q.Trim().ToLowerInvariant();
        if (s.Length == 0) return new();
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = new List<(ParaCommand C, int Score, string Label)>();
        foreach (var c in order)
        {
            if (c.Hidden) continue;
            var hay = (c.Label + " " + c.Keywords + " " + (c.Description ?? "")).ToLowerInvariant();
            if (!words.All(w => hay.Contains(w))) continue;
            var label = c.Label.ToLowerInvariant();
            var score = label.StartsWith(s, StringComparison.Ordinal) ? 0 : label.Contains(s) ? 1 : 2;
            hits.Add((c, score, c.Label));
        }
        return hits
            .OrderBy(h => h.Score)
            .ThenBy(h => h.Label, StringComparer.OrdinalIgnoreCase)
            .Select(h => h.C)
            .Take(12)
            .ToList();
    }
}

internal sealed partial class ParametricWorkspace
{
    private ParaCommandRegistry _commands = null!;

    internal static string ParaIcon(string name) => name == "github" ? "github" : "para:" + name;

    private void RegisterCommands()
    {
        _commands = new ParaCommandRegistry();

        void Cmd(string id, string label, Action? run, string? icon = null, string? shortcut = null, string? desc = null,
            string keywords = "", Func<bool>? enabled = null, Func<bool>? isChecked = null, bool hidden = false, bool release = false)
        {
            _commands.Register(new ParaCommand
            {
                Id = id, Label = label, Icon = icon == null ? null : ParaIcon(icon), Shortcut = shortcut,
                Description = desc, Keywords = keywords, Run = run, Enabled = enabled, Checked = isChecked,
                Hidden = hidden, ReleaseShortcut = release,
            });
        }

        // A command whose panel is not ported yet: same label, icon and shortcut, disabled.
        void Stub(string id, string label, string? icon = null, string? shortcut = null, string? desc = null,
            string keywords = "", bool hidden = false, bool release = false)
        {
            _commands.Register(new ParaCommand
            {
                Id = id, Label = label, Icon = icon == null ? null : ParaIcon(icon), Shortcut = shortcut,
                Description = desc, Keywords = keywords, Hidden = hidden, ReleaseShortcut = release,
            });
        }

        bool In3d() => true;

        void ViewCmd(string name, string label, string icon, string? shortcut = null)
        {
            var id = "view" + char.ToUpperInvariant(name[0]) + name[1..];
            Cmd(id, label, () => _viewport.SetView(name), icon, shortcut, null, "view orientation standard", In3d);
        }

        void StyleCmd(string s, string label, string icon)
        {
            Cmd("style:" + s, label, () =>
            {
                _viewport.Renderer.DisplayStyle = s;
                _viewport.Renderer.RequestRender();
                _commands.NotifyChanged();
            }, icon, null, null, "display style render", In3d, () => _viewport.Renderer.DisplayStyle == s);
        }

        void ToggleCmd(string id, string label, Func<bool> get, Action<bool> set, string? desc = null)
        {
            Cmd(id, label, () =>
            {
                set(!get());
                SaveSettings();
            }, null, null, desc, "show hide visibility", null, get);
        }

        void FeatureCmd(string type, string label, string icon, string desc, bool cut = false, bool needsBody = false,
            string? shortcut = null, string keywords = "")
        {
            Cmd(cut ? type + "Cut" : type, label, () =>
            {
                var needsSketch = (type == "extrude" || type == "revolve") && !HasUsableSketch();
                if (needsSketch)
                {
                    _pendingAfterSketch = cut ? type + "Cut" : type;
                    _commands.Run("sketch");
                    return;
                }
                var p = FeaturePanels.StartFeature(this, type, cut);
                if (p != null) OpenPanel(p);
            }, icon, shortcut, desc, keywords, enabled: () => !needsBody || _session.Bbox != null);
        }

        // ---- file ----
        Cmd("new", "New", () => { _ = NewPartAsync(); }, "new", "Control+N", "Start a new part.");
        Cmd("open", "Open...", () => { _ = OpenAsync(); }, "open", "Ctrl+O", "Open a saved part.");
        Cmd("openDevice", "Open from Device...", () => { _ = OpenFromDeviceAsync(); }, "upload", null,
            "Open a part file, or a STEP, IGES or SolidWorks file, from this device.");
        Cmd("save", "Save", () => { _ = SaveAsync(); }, "save", "Ctrl+S", "Save the part.");
        Cmd("saveAs", "Save As...", () => { _ = SaveAsAsync(); }, "save", "Ctrl+Shift+S");
        Cmd("downloadPart", "Download Part File", () => { _ = ExportAsAsync("part"); }, "download", null,
            "Download the part file to this device.");
        Stub("exportStep", "Export STEP...", "export", null, "Export the solid as a STEP file.", "stp export cad");
        Stub("exportIges", "Export IGES...", "export", null, "Export the solid as an IGES file (trimmed NURBS surfaces).",
            "igs iges export cad surfaces");
        Stub("exportStl", "Export STL...", "export", null, "Export the solid as an STL mesh for 3D printing.", "3d print mesh");
        Stub("importStep", "Import...", "import", null, "Insert a STEP or IGES file, or a SolidWorks part, as a solid body.",
            "stp step igs iges sldprt solidworks import");
        Cmd("rename", "Rename Part...", () => { _ = RenameAsync(); }, "edit");
        Stub("assistant", "Assistant", "assistant", "Ctrl+J", "Design and change the part by describing what you want.",
            "ai chat copilot design help agent claude");
        Stub("share", "Share...", "share", null, "Let other Puter users view or edit this part.",
            "collaborate invite team access");
        Cmd("properties", "Part Properties...", () => { _ = PropertiesAsync(); }, "part", null, "Name, units and precision.", "units decimals");

        // ---- edit ----
        Cmd("undo", "Undo", () =>
        {
            if (_panel != null) ClosePanel(false);
            if (_session.Store.CanUndo) _session.Store.Undo();
        }, "undo", "Ctrl+Z", enabled: () => _session.Store.CanUndo);
        Cmd("redo", "Redo", () =>
        {
            if (_panel?.Preview() != null) ClosePanel(false);
            if (_session.Store.CanRedo) _session.Store.Redo();
        }, "redo", "Ctrl+Y", enabled: () => _session.Store.CanRedo);
        Cmd("redo2", "Redo", () =>
        {
            if (_panel?.Preview() != null) ClosePanel(false);
            if (_session.Store.CanRedo) _session.Store.Redo();
        }, null, "Ctrl+Shift+Z", hidden: true, enabled: () => _session.Store.CanRedo);
        Cmd("rebuild", "Rebuild", () => RebuildNow(), "rebuild", "Ctrl+B", "Rebuild the model.");
        Cmd("forceRebuild", "Force Rebuild", () => RebuildNow(), "rebuild", "Control+Q",
            "Rebuild every feature from scratch.");
        Cmd("repeat", "Repeat Last Command", () =>
        {
            if (_commands.LastRun is { } last) _commands.Run(last);
        }, null, "Enter", hidden: true,
            enabled: () => _commands.LastRun != null && _panel == null && _commands.Get(_commands.LastRun) != null && !_commands.IsChecked(_commands.LastRun));
        Cmd("delete", "Delete", () =>
        {
            var feats = _session.Selection.OfKind(SelKinds.Feature).Select(x => x.Id).ToList();
            if (feats.Count > 0) _ = DeleteFeaturesAsync(feats);
        }, "trash", "Delete",
            enabled: () => _session.Selection.Items.Any(x => x.Kind == SelKinds.Feature || x.Kind.StartsWith("sk", StringComparison.Ordinal)));
        Cmd("editFeature", "Edit Feature", () =>
        {
            var f = SelectedFeature();
            if (f != null) EditFeature(f.Id);
        }, "edit", enabled: () => SelectedFeature() != null);
        Cmd("suppress", "Suppress", () => ToggleSuppress(SelectedFeatureIds(), true), "eyeOff", null,
            enabled: () => SelectedFeature() != null);
        Cmd("unsuppress", "Unsuppress", () => ToggleSuppress(SelectedFeatureIds(), false), "eye", null,
            enabled: () => SelectedFeature()?.Suppressed == true);
        Cmd("rollToEnd", "Roll to End", () => SetRollback(null), "downToLine", null,
            enabled: () => _session.Store.Doc.Rollback != null);
        Cmd("material", "Edit Material...", () => { _ = MaterialAsync(); }, "material", null, null, "density steel aluminum");
        Stub("appearance", "Appearance...", "appearance", null, null, "color colour");
        Cmd("equations", "Equations...", () => { _ = EquationsAsync(); }, "equations", null,
            "Global variables and equations that drive dimensions.", "variables parameters global");
        Cmd("options", "Options...", () => { _ = OptionsAsync(); }, "settings", null, null, "settings preferences theme");

        // ---- sketch ----
        Stub("sketch", "Sketch", "sketch", null,
            "Create a new sketch on a plane or planar face, or edit the selected sketch.");
        Stub("exitSketch", "Exit Sketch", "sketch");
        foreach (var (id, label, shortcut, desc) in SketchToolDefs)
            Stub("tool:" + id, label, id == "smartDimension" ? "smartDimension" : id, shortcut, desc, "sketch draw");
        Stub("offset", "Offset Entities", "offset", null, "Copy selected sketch curves at a distance.");
        Stub("mirrorEntities", "Mirror Entities", "mirrorEntities", null, "Mirror selected sketch entities about a line.");
        Stub("convertEntities", "Convert Entities", "convertEntities", null,
            "Project model edges, faces or vertices into the sketch. The projected geometry stays linked to the model and follows it when it changes.",
            "project projection external geometry use reference model edge vertex link");
        Stub("selectAll", "Select All", "select", "Ctrl+A", "Select all the geometry of the sketch being edited.", release: true);
        Stub("construction", "Construction Geometry", "construction", "Q",
            "Toggle selected sketch entities between normal and construction geometry.");
        Stub("addRelation", "Add Constraint", "relation", null,
            "Add geometric constraints between selected sketch entities.", "relation constrain geometric");
        foreach (var t in ConstraintTypes)
            Stub("constraint:" + t, RelationKinds.RELATION_LABELS.TryGetValue(t, out var rl) ? rl : t, "rel:" + t, null,
                ConstraintHints.TryGetValue(t, out var hint) ? hint : "", "constraint constrain relation sketch geometric");

        // ---- features ----
        FeatureCmd("extrude", "Extruded Boss", "extrude", "Extrude a sketch to add material.", shortcut: "E", keywords: "extrusion pad boss");
        FeatureCmd("revolve", "Revolved Boss", "revolve", "Revolve a sketch around an axis to add material.", keywords: "revolution lathe");
        FeatureCmd("extrude", "Extruded Cut", "extrudeCut", "Extrude a sketch to remove material.", cut: true, needsBody: true, keywords: "pocket cut");
        FeatureCmd("revolve", "Revolved Cut", "revolveCut", "Revolve a sketch to remove material.", cut: true, needsBody: true);
        FeatureCmd("sweep", "Swept Boss", "sweep", "Sweep a profile along a path.", keywords: "pipe");
        FeatureCmd("sweep", "Swept Cut", "sweep", "Sweep a profile along a path to remove material.", cut: true, needsBody: true);
        FeatureCmd("loft", "Lofted Boss", "loft", "Blend between two or more profiles.", keywords: "blend");
        FeatureCmd("loft", "Lofted Cut", "loft", "Blend between profiles to remove material.", cut: true, needsBody: true);
        FeatureCmd("fillet", "Fillet", "fillet", "Round selected edges.", needsBody: true, keywords: "round radius blend");
        FeatureCmd("chamfer", "Chamfer", "chamfer", "Bevel selected edges.", needsBody: true, keywords: "bevel");
        FeatureCmd("shell", "Shell", "shell", "Hollow out the part, optionally removing faces.", needsBody: true, keywords: "hollow thickness");
        FeatureCmd("hole", "Hole", "hole", "Simple, counterbored or countersunk holes on a face.", needsBody: true, keywords: "drill counterbore countersink");
        FeatureCmd("draft", "Draft", "draft", "Taper faces relative to a neutral plane.", needsBody: true, keywords: "taper mould");
        FeatureCmd("linearPattern", "Linear Pattern", "linearPattern", "Repeat features along one or two directions.", needsBody: true, keywords: "array repeat");
        FeatureCmd("circularPattern", "Circular Pattern", "circularPattern", "Repeat features around an axis.", needsBody: true, keywords: "polar array");
        FeatureCmd("mirror", "Mirror", "mirror", "Mirror features or the body about a plane.", needsBody: true, keywords: "symmetry");
        FeatureCmd("plane", "Plane", "plane", "Create a reference plane offset from a plane or face.", keywords: "reference geometry datum");

        // ---- sheet metal ----
        Stub("baseFlange", "Base Flange/Tab", "baseFlange", null,
            "Make a sheet metal part from a sketch: a closed profile gives a flat plate, an open one a bent profile. In a sheet metal part, adds a tab on a face.",
            "sheet metal plate tab thickness bend");
        Stub("edgeFlange", "Edge Flange", "edgeFlange", null, "Add a bent wall along edges of the sheet.",
            "sheet metal flange bend wall");
        Stub("sketchedBend", "Sketched Bend", "sketchedBend", null, "Bend the sheet along a line sketched on a flat face.",
            "sheet metal bend line fold");
        Stub("hem", "Hem", "hem", null, "Fold an edge of the sheet back over itself.", "sheet metal fold back edge");
        Stub("flatten", "Flatten", "flatPattern", null, "Show the sheet metal part unfolded, with bend lines and notes.",
            "sheet metal flat pattern unfold blank");
        Stub("exportFlatDxf", "Export DXF", "export", null, "Export the flat pattern as a DXF file for cutting.",
            "sheet metal flat pattern dxf laser cut");
        Stub("sheetMetalParameters", "Sheet Metal Parameters", "sheetMetal", null,
            "Thickness, bend radius, bend allowance and reliefs of the part.", "thickness bend radius k-factor");

        // ---- evaluate ----
        Stub("measure", "Measure", "measure", null, "Measure distances, lengths, angles and areas.",
            "distance length angle area");
        Cmd("massProperties", "Mass Properties", () => { _ = MassPropertiesAsync(); }, "massProperties", null,
            "Volume, mass, centre of mass and inertia.", "volume weight inertia center of mass", enabled: () => _session.Bbox != null);
        Stub("sectionView", "Section View", "sectionView", null, "Show the part cut by a plane.", "cut clip");

        // ---- view ----
        Cmd("zoomFit", "Zoom to Fit", () => _viewport.ZoomToFit(), "zoomFit", "F");
        // ---- drawing ----
        Stub("openDrawing", "Make Drawing", "makeDrawing", null,
            "Open the 2D drawing of this part: standard views, sections, details and dimensions, exported to PDF, SVG or DXF.",
            "drawing sheet 2d views print pdf drafting engineering drawing orthographic");
        Stub("backToModel", "Back to Model", "part");
        Stub("drawing:arrange", "Standard Views", "viewOrientation", null,
            "Arrange front, top, right and isometric views at a fitting scale.");
        foreach (var k in new[] { "front", "top", "right", "left", "back", "bottom", "isometric" })
        {
            var cap = char.ToUpperInvariant(k[0]) + k[1..];
            Stub("drawing:add:" + k, cap + " View", k == "isometric" ? "viewIso" : "view" + cap);
        }
        Stub("drawing:pdf", "Export PDF", "download", null, null, "print drawing");
        Stub("drawing:svg", "Export SVG", "download");
        Stub("drawing:dxf", "Export DXF", "download", null,
            "Save the drawing sheet as a DXF file for 2D CAD programs.", "drawing autocad cad 2d");
        Stub("drawing:projected", "Projected View", "drawingProjected", null,
            "Add a view projected from a view of the drawing, aligned with it.", "orthographic drawing");
        Stub("drawing:section", "Section View", "drawingSection", null,
            "Cut a view of the drawing along a line and show the cut face hatched.", "drawing cut hatch cutting plane");
        Stub("drawing:detail", "Detail View", "drawingDetail", null, "Show a circle of a view of the drawing magnified.",
            "drawing zoom magnify enlarge");
        Stub("drawing:auxiliary", "Auxiliary View", "drawingAuxiliary", null,
            "Add a view looking square to an inclined edge of a view.", "drawing inclined");
        Stub("drawing:dimension", "Smart Dimension", "smartDimension", null,
            "Dimension edges, circles and points of the drawing views: distances, radii, diameters and angles.",
            "drawing dimension measure annotate");
        Stub("drawing:centerMark", "Center Mark", "drawingCenterMark", null,
            "Mark the centre of a circle or arc in a drawing view.", "drawing annotate centre");
        Stub("drawing:centerline", "Centerline", "centerline", null,
            "Draw a centerline between two parallel edges in a drawing view.", "drawing annotate axis");
        Stub("drawing:note", "Note", "text", null, "Add text to the drawing sheet, with an optional leader arrow.",
            "drawing annotate text label leader");
        Stub("drawing:holeCallout", "Hole Callout", "drawingHoleCallout", null,
            "Label a hole with its size, depth and counterbore or countersink.", "drawing annotate hole diameter thread");
        Stub("drawing:balloon", "Balloon", "balloon", null,
            "Label a component (or a structural member) with its item number from the bill of materials (or the cut list).",
            "drawing item number bill of materials bom cut list annotate");
        Stub("drawing:autoBalloon", "Auto Balloon", "autoBalloon", null,
            "Add a balloon to every component a view shows, numbered from the bill of materials.",
            "drawing balloons item numbers bill of materials bom");
        Stub("drawing:bom", "Bill of Materials", "drawingBom", null,
            "Put the assembly's bill of materials on the sheet: item number, part, material and quantity. It follows the assembly.",
            "drawing bom parts list table quantity");
        Stub("drawing:cutList", "Cut List", "cutList", null,
            "Put the weldment's cut list on the sheet: item, quantity, description, length and end angles. It follows the part.",
            "drawing weldment table lengths angles members");
        Stub("drawing:flat", "Flat Pattern", "drawingFlat", null,
            "Add a view of the sheet metal part's flat pattern, with bend lines, bend notes and its overall size.",
            "drawing sheet metal flat pattern unfold bend lines");
        Cmd("zoomIn", "Zoom In", () => _viewport.ZoomBy(0.8), "zoomIn", "Shift+Z");
        Cmd("zoomOut", "Zoom Out", () => _viewport.ZoomBy(1.25), "zoomOut", "Z");
        Cmd("previousView", "Previous View", () => _viewport.PreviousView(), "previousView", null, enabled: In3d);
        ViewCmd("front", "Front", "viewFront", "Ctrl+1");
        ViewCmd("back", "Back", "viewBack", "Ctrl+2");
        ViewCmd("left", "Left", "viewLeft", "Ctrl+3");
        ViewCmd("right", "Right", "viewRight", "Ctrl+4");
        ViewCmd("top", "Top", "viewTop", "Ctrl+5");
        ViewCmd("bottom", "Bottom", "viewBottom", "Ctrl+6");
        ViewCmd("isometric", "Isometric", "viewIso", "Ctrl+7");
        ViewCmd("trimetric", "Trimetric", "viewIso");
        ViewCmd("dimetric", "Dimetric", "viewIso");
        Cmd("normalTo", "Normal To", () =>
        {
            var r = SelectedPlaneRef();
            var fr = FrameOfPlane(r);
            if (fr != null) _viewport.NormalTo(fr.Value);
            else SetStatus("Select a plane or planar face first.", true);
        }, "normalTo", "Ctrl+8", "Look straight at the selected plane, face or the sketch plane.", enabled: In3d);
        Cmd("viewOrientation", "View Orientation", () => OpenViewMenu(), "viewOrientation", "Space", enabled: In3d);
        Cmd("displayStyle", "Display Style", () => CycleDisplayStyle(), "shadedEdges", enabled: In3d);
        Cmd("toggleVisibility", "Hide/Show Items", () => OpenVisibilityMenu(), "eye", enabled: In3d);
        StyleCmd(DisplayStyles.ShadedEdges, "Shaded With Edges", "shadedEdges");
        StyleCmd(DisplayStyles.Shaded, "Shaded", "shaded");
        StyleCmd(DisplayStyles.HiddenRemoved, "Hidden Lines Removed", "hiddenRemoved");
        StyleCmd(DisplayStyles.HiddenVisible, "Hidden Lines Visible", "hiddenVisible");
        StyleCmd(DisplayStyles.Wireframe, "Wireframe", "wireframe");
        Cmd("perspective", "Perspective", () =>
        {
            _viewport.TogglePerspective();
            _commands.NotifyChanged();
        }, "perspective", enabled: In3d, isChecked: () => !_viewport.Camera.Ortho);
        ToggleCmd("showPlanes", "Planes", () => _viewport.ShowPlanes, v => ChangeSettings(s => s with { ShowPlanes = v }));
        ToggleCmd("showOrigin", "Origins", () => _viewport.ShowOrigin, v => ChangeSettings(s => s with { ShowOrigin = v }));
        ToggleCmd("showSketches", "Sketches", () => _viewport.ShowSketches, v => ChangeSettings(s => s with { ShowSketches = v }));
        ToggleCmd("showRelations", "Sketch Constraints", () => _settings.ShowRelations, v => ChangeSettings(s => s with { ShowRelations = v }));
        ToggleCmd("showDimensions", "Sketch Dimensions", () => _settings.ShowDimensions, v => ChangeSettings(s => s with { ShowDimensions = v }));
        Cmd("theme:system", "System Theme", () => SetThemeChoice("system"), "system", isChecked: () => Theme.GetThemeChoice() == "system");
        Cmd("theme:light", "Light Theme", () => SetThemeChoice("light"), "light", isChecked: () => Theme.GetThemeChoice() == "light");
        Cmd("theme:dark", "Dark Theme", () => SetThemeChoice("dark"), "dark", isChecked: () => Theme.GetThemeChoice() == "dark");
        Cmd("toggleTree", "Design Tree", () => ShowDesignTree(), "panelLeft");
        Stub("shortcutBar", "Shortcut Bar", "more", "S", "Show the most used commands at the cursor.");
        // ---- help ----
        Cmd("shortcuts", "Keyboard Shortcuts", ShowShortcuts, "keyboard", "Shift+?");
        Cmd("shortcutsF1", "Keyboard Shortcuts", ShowShortcuts, null, "F1", hidden: true);
        Cmd("github", "Source Code on GitHub", OpenRepo, "github");
        Cmd("about", "About Parametric", ShowAbout, "info");
        // ---- surfaces ----
        foreach (var kv in Surfaces.SURFACE_LABELS)
        {
            var type = JsonUtil.EnumName(kv.Key);
            Stub(type, kv.Value, type, null,
                SurfaceDescriptions.TryGetValue(type, out var d) ? d : null,
                SurfaceKeywords.TryGetValue(type, out var kw) ? kw : "");
        }
        Stub("thickenCut", "Thickened Cut", "thickenCut", null, "Give a surface thickness and cut it from the part.",
            "surface thicken cut remove");
        // ---- weldments ----
        Stub("structuralMember", "Structural Member", "structuralMember", null,
            "Sweep a standard profile (tube, pipe, angle, channel, beam, bar) along sketch lines and arcs.",
            "weldment frame tube pipe beam channel angle profile steel");
        Stub("trimExtend", "Trim / Extend", "trimExtend", null,
            "Trim or extend structural members to a face or to other members.", "weldment trim extend cope member");
        Stub("endCap", "End Cap", "endCap", null, "Close the open end of a tube or pipe member with a plate.",
            "weldment cap plug tube end");
        Stub("gusset", "Gusset", "gusset", null, "Add a triangular or polygonal plate between two faces at a corner.",
            "weldment gusset stiffener plate corner bracket");
        Stub("weldBead", "Fillet Bead", "weldBead", null, "Add a solid fillet weld along inside corner edges.",
            "weldment weld bead fillet weld seam");
        Stub("cutList", "Cut List", "cutList", null,
            "List the structural members by profile, length and end angles, and export it as CSV.",
            "weldment bill of materials bom lengths csv");
        Stub("cutListCsv", "Export Cut List (CSV)", "download", null, null, "weldment csv");
        _ribbonLayout = null;
    }

    private static readonly (string Id, string Label, string? Shortcut, string Desc)[] SketchToolDefs =
    {
        ("line", "Line", "L", "Sketch straight lines."),
        ("centerline", "Centerline", null, "Sketch construction lines used as axes and for symmetry."),
        ("rectangle", "Corner Rectangle", "R", "Sketch a rectangle from two corners."),
        ("centerRectangle", "Center Rectangle", null, "Sketch a rectangle from its centre."),
        ("circle", "Circle", "C", "Sketch a circle from its centre and radius."),
        ("perimeterCircle", "Perimeter Circle", null, "Sketch a circle through three points."),
        ("centerArc", "Centerpoint Arc", null, "Sketch an arc from its centre, start and end."),
        ("tangentArc", "Tangent Arc", "A", "Sketch an arc tangent to the end of a line or arc. Press A while drawing lines to carry on from the last point."),
        ("arc3", "3 Point Arc", null, "Sketch an arc through its ends and a point on it."),
        ("polygon", "Polygon", null, "Sketch a regular polygon."),
        ("slot", "Straight Slot", null, "Sketch a slot with rounded ends."),
        ("spline", "Spline", null, "Sketch a smooth curve through points."),
        ("point", "Point", null, "Sketch points, for example to place holes."),
        ("smartDimension", "Smart Dimension", "D", "Add a dimension; its type depends on what you select and where you place it."),
        ("sketchFillet", "Sketch Fillet", null, "Round the corner between two lines or arcs."),
        ("trim", "Trim Entities", "T", "Remove parts of curves up to their intersections."),
        ("extend", "Extend Entities", null, "Extend a line to the next curve."),
    };

    private static readonly string[] ConstraintTypes =
    {
        "coincident", "horizontal", "vertical", "parallel", "perpendicular", "tangent",
        "equal", "concentric", "midpoint", "collinear", "symmetric", "fix",
    };

    private static readonly Dictionary<string, string> ConstraintHints = new()
    {
        ["coincident"] = "Make a point lie on another point, or on a line, arc, circle or spline. Pick two points, or a point and a curve. Model edges and vertices work too.",
        ["horizontal"] = "Make lines horizontal, or line up points horizontally. Pick a line, or two points.",
        ["vertical"] = "Make lines vertical, or line up points vertically. Pick a line, or two points.",
        ["parallel"] = "Make two lines parallel. Pick two lines.",
        ["perpendicular"] = "Make two lines perpendicular. Pick two lines.",
        ["tangent"] = "Make a curve touch another without crossing it. Pick a line and an arc or circle, or two arcs or circles.",
        ["equal"] = "Give two lines the same length, or two arcs or circles the same radius. Pick two of them.",
        ["concentric"] = "Give arcs and circles the same centre. Pick two arcs or circles, or a point and an arc or circle.",
        ["midpoint"] = "Put a point at the middle of a line. Pick a point and a line.",
        ["collinear"] = "Put two lines on the same infinite line. Pick two lines.",
        ["symmetric"] = "Mirror two points, lines, arcs or circles about a line. Pick the two, then the line.",
        ["fix"] = "Hold sketch geometry where it is. Pick the geometry to fix.",
    };

    private static readonly Dictionary<string, string> SurfaceDescriptions = new()
    {
        ["surfaceExtrude"] = "Extrude open or closed sketch curves into a surface.",
        ["surfaceRevolve"] = "Revolve sketch curves around an axis into a surface.",
        ["surfaceSweep"] = "Sweep an open or closed profile along a path into a surface.",
        ["surfaceLoft"] = "Blend a surface through two or more open or closed profiles.",
        ["surfacePlanar"] = "Fill a closed sketch profile or a closed loop of edges with a flat surface.",
        ["surfaceOffset"] = "Offset faces of the part or of surfaces into a new surface. A distance of 0 copies them.",
        ["surfaceFill"] = "Patch an opening bounded by a closed loop of edges.",
        ["surfaceTrim"] = "Trim surfaces with a plane, a sketch or another surface.",
        ["surfaceExtend"] = "Extend a surface past its boundary edges.",
        ["surfaceKnit"] = "Join surfaces along their edges into one, or into a solid when they close a volume.",
        ["thicken"] = "Give a surface thickness, adding it to the part.",
        ["surfaceCut"] = "Cut the part with a surface, removing the material on one side of it.",
        ["deleteFace"] = "Delete faces of the solid, leaving a surface body, or delete and patch them.",
    };

    private static readonly Dictionary<string, string> SurfaceKeywords = new()
    {
        ["surfaceExtrude"] = "surface extrude sheet",
        ["surfaceRevolve"] = "surface revolve sheet",
        ["surfaceSweep"] = "surface sweep sheet",
        ["surfaceLoft"] = "surface loft blend boundary",
        ["surfacePlanar"] = "surface planar plane fill flat",
        ["surfaceOffset"] = "surface offset copy",
        ["surfaceFill"] = "surface fill patch boundary",
        ["surfaceTrim"] = "surface trim split cut",
        ["surfaceExtend"] = "surface extend",
        ["surfaceKnit"] = "surface knit sew stitch solid",
        ["thicken"] = "surface thicken solid",
        ["surfaceCut"] = "surface cut split body replace",
        ["deleteFace"] = "surface delete face remove patch",
    };

    // ---- shared feature helpers ----

    private Feature? SelectedFeature()
    {
        var it = _session.Selection.Items.FirstOrDefault(x => x.Kind == SelKinds.Feature);
        if (it != null) return _session.Store.Feature(it.Id);
        var face = _session.Selection.Items.FirstOrDefault(x => x.Kind == SelKinds.Face);
        if (face != null && face.Index >= 0 && face.Index < _session.Faces.Count)
            return _session.Store.Feature(_session.Faces[face.Index].Feature);
        return null;
    }

    private List<string> SelectedFeatureIds()
    {
        var ids = _session.Selection.OfKind(SelKinds.Feature).Select(x => x.Id).ToList();
        if (ids.Count > 0) return ids;
        return _session.Selection.OfKind(SelKinds.Face)
            .Select(x => x.Index >= 0 && x.Index < _session.Faces.Count ? _session.Faces[x.Index].Feature : null)
            .Where(x => !string.IsNullOrEmpty(x))
            .Select(x => x!)
            .Distinct()
            .ToList();
    }

    /// <summary>Plane reference for the current selection (plane or planar face), like app.selectedPlaneRef.</summary>
    internal PlaneRef? SelectedPlaneRef()
    {
        var it = _session.Selection.Items.FirstOrDefault();
        if (it == null) return null;
        if (it.Kind == SelKinds.Plane) return it.Ref;
        if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < _session.Faces.Count)
        {
            var f = _session.Faces[it.Index];
            if (f.Type == "plane") return SelItem.FacePlaneRef(f);
        }
        if (it.Kind == SelKinds.Feature)
        {
            var f = _session.Store.Feature(it.Id);
            if (f?.Type == FeatureType.plane) return PlaneRef.OfFeature(f.Id);
        }
        return null;
    }

    private Frame? FrameOfPlane(PlaneRef? r)
    {
        if (r == null) return null;
        if (r.Kind == "base") return Planes.BASE_FRAMES.TryGetValue(r.Plane, out var fr) ? fr : null;
        if (r.Kind == "feature") return r.Id != null && _session.Frames.TryGetValue(r.Id, out var ff) ? ff : null;
        if (r.Kind == "face" && r.Face != null)
        {
            var face = _session.Faces.FirstOrDefault(x => x.Name == r.Face.Name);
            if (face?.Frame is not Frame f) return null;
            return r.X != null ? Planes.PlaneFrame(f.O, f.N, r.X) : f;
        }
        return null;
    }

    internal Frame? FrameOfSketch(SketchFeature f)
    {
        if (_session.Frames.TryGetValue(f.Id, out var fr)) return fr;
        if (f.Plane.Kind == "base") return Planes.BASE_FRAMES.TryGetValue(f.Plane.Plane, out var bf) ? bf : null;
        return f.Frame;
    }

    /// <summary>actions.ts sketchesOf: the sketches a feature consumes, in order, without repeats.</summary>
    private List<SketchFeature> SketchesOf(Feature f)
    {
        var outList = new List<SketchFeature>();
        foreach (var sid in Features.ConsumedSketches(f))
        {
            if (_session.Store.Feature(sid) is SketchFeature sk && !outList.Contains(sk)) outList.Add(sk);
        }
        return outList;
    }

    /// <summary>The sketches of a feature that come before it in the tree: the rows nested under its tree row.</summary>
    private List<SketchFeature> EarlierSketchesOf(Feature f)
    {
        var ids = Features.ConsumedSketches(f);
        if (ids.Count == 0) return new();
        var doc = _session.Store.Doc;
        var fi = doc.Features.IndexOf(f);
        return doc.Features
            .Where(x => x is SketchFeature && ids.Contains(x.Id) && (fi < 0 || doc.Features.IndexOf(x) < fi))
            .Cast<SketchFeature>()
            .ToList();
    }

    /// <summary>Whether a sketch or plane is shown in the model: a sketch a feature was built from is hidden until shown.</summary>
    private bool IsShown(Feature f, PartDocument? doc = null)
    {
        doc ??= _session.Store.Doc;
        var consumed = f.Type == FeatureType.sketch && doc.Features.Any(x => Features.ConsumedSketches(x).Contains(f.Id));
        return f.Hidden == false || (f.Hidden == null && !consumed);
    }

    /// <summary>Whether a feature can be hidden and shown from the design tree (a sketch, plane or surface).</summary>
    private static bool Hideable(Feature? f) =>
        f != null && (f.Type is FeatureType.sketch or FeatureType.plane || Surfaces.MakesSurfaceBody(f));

    /// <summary>The Hide item of a surface feature whose body a later feature replaced (surface-display.ts surfaceHideItem).</summary>
    private (string Label, string Icon, Action? Run, bool Disabled)? SurfaceHideItem(Feature f)
    {
        if (!Surfaces.MakesSurfaceBody(f) || f.Hidden == true) return null;
        // Not built yet (below the rollback bar): hiding it takes effect when it is.
        if (_session.Store.IndexOf(f.Id) >= _session.Store.BuiltCount) return null;
        var owners = new List<string>();
        foreach (var x in _session.Faces)
        {
            if (x.Body == null) continue;
            var owner = Surfaces.BodyFeatureOf(x.Body);
            if (owner == f.Id) return null;
            if (x.Feature == f.Id && !owners.Contains(owner)) owners.Add(owner);
        }
        var later = owners
            .Select(id => _session.Store.Feature(id))
            .Where(x => x != null && Surfaces.MakesSurfaceBody(x))
            .Cast<Feature>()
            .ToList();
        if (later.Count == 1)
            return ($"Hide {later[0].Name}", ParaIcon("eyeOff"), () => ToggleHidden(new List<string> { later[0].Id }, true), false);
        return ("Hide (a later feature used this surface)", ParaIcon("eyeOff"), null, true);
    }

    private void RenameFeature(string id, string name)
    {
        _session.Store.Change("Rename", doc =>
        {
            var f = doc.Features.FirstOrDefault(x => x.Id == id);
            if (f != null) f.Name = name;
        });
    }

    private void SetRollback(int? index)
    {
        var n = _session.Store.Doc.Features.Count;
        int? v = index == null || index >= n ? null : Math.Max(0, index.Value);
        if (v == _session.Store.Doc.Rollback) return;
        _session.Store.Change("Rollback", doc => doc.Rollback = v);
    }

    private void ToggleSuppress(List<string> ids, bool? suppress = null)
    {
        if (ids.Count == 0) return;
        _session.Store.Change(suppress == false ? "Unsuppress" : "Suppress", doc =>
        {
            foreach (var f in doc.Features)
                if (ids.Contains(f.Id)) f.Suppressed = suppress ?? !(f.Suppressed == true);
        });
    }

    private void ToggleHidden(List<string> ids, bool? hide = null)
    {
        if (ids.Count == 0) return;
        _session.Store.Change("Hide/Show", doc =>
        {
            foreach (var f in doc.Features)
                if (ids.Contains(f.Id)) f.Hidden = hide ?? IsShown(f, doc);
        });
    }

    private async Task DeleteFeaturesAsync(List<string> ids)
    {
        var doc = _session.Store.Doc;
        var del = new HashSet<string>(ids);
        // Absorbed sketches go with their feature; dependents are listed.
        foreach (var id in ids)
        {
            var f = _session.Store.Feature(id);
            if (f == null) continue;
            foreach (var s in Features.ConsumedSketches(f))
            {
                var usedElsewhere = doc.Features.Any(x => !del.Contains(x.Id) && x.Id != id && Features.ConsumedSketches(x).Contains(s));
                if (!usedElsewhere) del.Add(s);
            }
        }
        var dependents = doc.Features.Where(f => !del.Contains(f.Id) && Features.Dependencies(f).Any(d => del.Contains(d))).ToList();
        var names = doc.Features.Where(f => del.Contains(f.Id)).Select(f => f.Name).ToList();
        if (names.Count == 0) return;
        var msg = dependents.Count > 0
            ? $"Delete {string.Join(", ", names)}? These features depend on it and will fail to rebuild: {string.Join(", ", dependents.Select(f => f.Name))}."
            : $"Delete {string.Join(", ", names)}?";
        if (!ParaDialog.Confirm(_host, "Delete", msg, "Delete", danger: true)) return;
        if (_panel?.EditingId != null && del.Contains(_panel.EditingId)) ClosePanel(false);
        // The dialog may have been open over a history change; rebuild the set against the document as it is now.
        doc = _session.Store.Doc;
        _session.Store.Change("Delete", d =>
        {
            var builtBefore = _session.Store.BuiltCount;
            var removedBuilt = d.Features.Take(Math.Min(builtBefore, d.Features.Count)).Count(f => del.Contains(f.Id));
            d.Features = d.Features.Where(f => !del.Contains(f.Id)).ToList();
            if (d.Rollback != null) d.Rollback = Math.Max(0, d.Rollback.Value - removedBuilt);
        });
        _session.Selection.Clear();
    }

    private void OpenRepo()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/heyputer/everything") { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }

    // ---- measurement formatting shared by the status bar and the tree ----

    /// <summary>dialog.ts formatGroup: values formatted together with the precision the smallest scale needs.</summary>
    internal static string[] FormatGroup(double[] vs, int d)
    {
        var big = 0.0;
        foreach (var v in vs) big = Math.Max(big, Math.Abs(v));
        var places = big > 0 && big < 1 ? Math.Max(d, 2 - Math.Floor(Math.Log10(big))) : d;
        return vs.Select(v =>
        {
            var clean = Math.Abs(v) < big * 1e-9 ? 0 : v;
            if (places > 8)
                return clean == 0 ? "0" : clean.ToString("0.###e+0", System.Globalization.CultureInfo.InvariantCulture);
            return Units.FormatNumber(clean, places);
        }).ToArray();
    }

    /// <summary>The one-line description of a selected item shown in the status bar (app.describe).</summary>
    private string Describe(SelItem it)
    {
        var doc = _session.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = doc.Decimals;
        string Len(double v) => FormatGroup(new[] { v / u.Scale }, dec)[0] + " " + u.Length;
        switch (it.Kind)
        {
            case SelKinds.Face:
            {
                if (it.Index < 0 || it.Index >= _session.Faces.Count) return "Face";
                var f = _session.Faces[it.Index];
                var owner = _session.Store.Feature(f.Feature);
                var area = FormatGroup(new[] { f.Area / (u.Scale * u.Scale) }, dec)[0];
                return $"Face ({f.Type}) of {owner?.Name ?? "the part"}  Area {area} {u.Length}²";
            }
            case SelKinds.Edge:
            {
                if (it.Index < 0 || it.Index >= _session.Edges.Count) return "Edge";
                var e = _session.Edges[it.Index];
                var s = $"Edge ({e.Type})  Length {Len(e.Length)}";
                if (e.Radius is double r && r != 0) s += $"  Radius {Len(r)}";
                return s;
            }
            case SelKinds.Vertex:
            {
                var p = it.P;
                var xyz = FormatGroup(new[] { p.X / u.Scale, p.Y / u.Scale, p.Z / u.Scale }, dec);
                return "Vertex  " + string.Join(", ", xyz);
            }
            case SelKinds.Plane:
            {
                var r = it.Ref;
                if (r == null) return "Plane";
                if (r.Kind == "base") return Planes.BASE_PLANE_NAMES.TryGetValue(r.Plane, out var n) ? n : "Plane";
                return _session.Store.Feature(r.Id ?? "")?.Name ?? "Plane";
            }
            case SelKinds.Origin:
                return "Origin";
            case SelKinds.Feature:
                return _session.Store.Feature(it.Id)?.Name ?? "";
            case SelKinds.SkSeg:
            {
                var sk = _session.Store.Feature<SketchFeature>(it.Sketch);
                var ent = sk?.Entities.FirstOrDefault(x => x.Id == it.Entity);
                return (ent?.T == "arc" ? "Arc" : "Line") + " of " + (sk?.Name ?? "a sketch");
            }
            default:
                return "";
        }
    }
}
