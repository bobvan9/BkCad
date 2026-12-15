// Ported from reference/everything/src/parametric/src/assistant/tools.ts (AGPL-3.0-only).
// The assistant's tools: function schemas for the model and what each does.
// Every change rebuilds the model before the tool answers, and a change that
// makes a feature fail is undone and reported as an error, so the model never
// leaves the part broken without knowing. Answers are plain text with exact
// ids, names and coordinates for the next step.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BkCad.Parametric.Platform;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Assistant;

public static class Tools
{
    private static readonly string[] VIEWS = { "front", "back", "left", "right", "top", "bottom", "isometric", "trimetric", "dimetric" };
    private static readonly string[] STYLES = { "shadedEdges", "shaded", "hiddenRemoved", "hiddenVisible", "wireframe" };

    private const string NOTHING_CHANGED = "Nothing changed.";

    // ---------- schema helpers ----------

    private static JsonObject Obj(JsonObject properties, params string[] required) => new()
    {
        ["type"] = "object",
        ["properties"] = properties,
        ["required"] = new JsonArray(required.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray()),
        ["additionalProperties"] = false,
    };

    private static JsonObject S(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject SEnum(string description, params string[] values)
    {
        var arr = new JsonArray();
        foreach (var v in values) arr.Add(v);
        return new JsonObject { ["type"] = "string", ["description"] = description, ["enum"] = arr };
    }

    private static JsonObject N(string description) => new() { ["type"] = "number", ["description"] = description };

    private static JsonObject B(string description) => new() { ["type"] = "boolean", ["description"] = description };

    private static JsonObject Arr(JsonObject items, string description) => new() { ["type"] = "array", ["items"] = items, ["description"] = description };

    private static JsonObject NumArr(string description) => Arr(new JsonObject { ["type"] = "number" }, description);

    private static JsonObject Param(string description) => new()
    {
        ["type"] = new JsonArray { "number", "string" },
        ["description"] = $"{description}. A number in the part's length unit (degrees for angles), or an expression such as \"=Width/2\" (global variables) or a value with a unit (\"12mm\", \"0.5in\").",
    };

    private static JsonObject Point() => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject { ["type"] = "number" },
        ["minItems"] = 2,
        ["maxItems"] = 3,
        ["description"] = "[x, y] in sketch coordinates, or [x, y, z] in world coordinates (projected onto the sketch plane)",
    };

    private static JsonObject Plane() => S("""Plane: "front" (XY, normal +Z), "top" (XZ, normal +Y), "right" (YZ, normal +X), a reference plane feature id, or the name of a planar face""");

    private static JsonObject Axis(string suffix = "") => new()
    {
        ["description"] = """Axis or direction: "x", "y", "z", a straight or circular edge name, a planar or cylindrical face name, or {"sketch": id, "line": id} for a sketch line""" + suffix,
        ["anyOf"] = new JsonArray
        {
            new JsonObject { ["type"] = "string" },
            Obj(new JsonObject { ["sketch"] = S("Sketch id"), ["line"] = S("Line entity id") }, "sketch", "line"),
        },
    };

    private static JsonObject Names(string what) => Arr(new JsonObject { ["type"] = "string" }, what);

    private static JsonObject FeatureName() => S("""Display name for the feature tree (optional; a default like "Extrude3" is used)""");

    private static JsonObject Shape() => new()
    {
        ["type"] = "object",
        ["description"] = """
            A sketch shape. Generated entity ids are listed in the result. type and its fields:
            - point {at} (a stand-alone point; hole centres)
            - line {from, to} / centerline {from, to} (construction line; revolve axis, symmetry line)
            - polyline {points, closed} (lines id_l0.. between points id_p0..)
            - rectangle {corner1, corner2} or {center, width, height} (corners id_p0..p3 counter-clockwise from min x/min y; lines id_l0 bottom, id_l1 right, id_l2 top, id_l3 left; centred ones add construction diagonals and centre point id_c)
            - circle {center, radius | diameter} (circle id, centre point id_c)
            - arc {center, radius, start_angle, end_angle} (degrees, counter-clockwise), or {center, start, end}, or {start, through, end} (arc id, centre id_c, ends id_a, id_b)
            - polygon {center, sides, radius, inscribed (default true: radius to the vertices; false: to the flats), angle (of the first vertex, default 90)}
            - slot {center1, center2, width} or {center, length, width, angle} (straight slot; length between arc centres)
            - spline {points}
            Any shape takes "id" (your own id, used as a prefix for its parts) and "construction": true. End points that land exactly on existing curve end points are joined.
            """,
        ["properties"] = new JsonObject
        {
            ["type"] = SEnum("Shape type", "point", "line", "centerline", "polyline", "rectangle", "center_rectangle", "circle", "arc", "polygon", "slot", "spline"),
            ["id"] = S("Optional id (letters, digits, _ or -)"),
            ["construction"] = B("Construction geometry (not part of profiles)"),
            ["at"] = Point(),
            ["from"] = Point(),
            ["to"] = Point(),
            ["start"] = Point(),
            ["end"] = Point(),
            ["through"] = Point(),
            ["center"] = Point(),
            ["center1"] = Point(),
            ["center2"] = Point(),
            ["corner1"] = Point(),
            ["corner2"] = Point(),
            ["points"] = Arr(Point(), "Points in order"),
            ["closed"] = B("Close the polyline"),
            ["width"] = N("Width"),
            ["height"] = N("Height"),
            ["length"] = N("Slot length between arc centres"),
            ["radius"] = N("Radius"),
            ["diameter"] = N("Diameter"),
            ["start_angle"] = N("Arc start angle in degrees (0 = +x of the sketch)"),
            ["end_angle"] = N("Arc end angle in degrees"),
            ["sides"] = N("Polygon sides"),
            ["inscribed"] = B("Polygon radius goes to the vertices (true) or the flats (false)"),
            ["angle"] = N("Rotation in degrees"),
        },
        ["required"] = new JsonArray { "type" },
    };

    private static JsonObject Relation() => Obj(new JsonObject
    {
        ["type"] = SEnum("Relation", "coincident", "horizontal", "vertical", "parallel", "perpendicular", "tangent", "equal", "concentric", "midpoint", "collinear", "fix", "symmetric"),
        ["refs"] = Names("""Entity ids ("O" is the sketch origin). symmetric: two points/lines/circles, then the symmetry line last. midpoint: a point and a line."""),
    }, "type", "refs");

    private static JsonObject Dimension() => Obj(new JsonObject
    {
        ["refs"] = Names("""One or two entity ids ("O" is the origin). One line: its length; one circle: diameter; one arc: radius; two points (circle/arc ids mean their centres); point and line: perpendicular distance; two parallel lines: their distance; two lines at an angle: the angle."""),
        ["type"] = SEnum("Optional; inferred from refs when omitted", "distance", "hdistance", "vdistance", "radius", "diameter", "angle"),
        ["value"] = Param("Value to drive the geometry to; omit to lock the current size"),
        ["name"] = S("Optional dimension name (default D1, D2…)"),
        ["driven"] = B("Reference dimension that only reports its value"),
    }, "refs");

    private static JsonObject SketchOps()
    {
        var props = new JsonObject();
        AddSketchOps(props);
        return props;
    }

    private static void AddSketchOps(JsonObject props)
    {
        props["shapes"] = Arr(Shape(), "Shapes to add");
        props["relations"] = Arr(Relation(), "Geometric relations to add (after the shapes)");
        props["dimensions"] = Arr(Dimension(), "Driving dimensions to add (after the relations)");
        props["auto_relations"] = B("Add horizontal/vertical relations to axis-aligned lines and coincident-with-origin to points at (0,0) (default true)");
    }

    private static JsonObject Regions() => Arr(Point(), "Optional points inside the closed regions to use (sketch coordinates); by default every region is used, nested ones alternating material/holes");

    // ---------- tool definitions ----------

    private sealed class ToolDef
    {
        public string Name = "";
        public string Description = "";
        public JsonObject Parameters = new();
        public Func<JsonObject, Toolkit, Task<ToolResult>> Run = (_, _) => Task.FromResult(new ToolResult { Ok = true, Content = "" });
    }

    /// <summary>A tool that reads the part: it waits for a rebuild still running (a change the user just made, a part just opened).</summary>
    private static Func<JsonObject, Toolkit, Task<ToolResult>> Reads(Func<JsonObject, Toolkit, string> fn) =>
        async (a, k) => { await k.host.Settle(); return new ToolResult { Ok = true, Content = fn(a, k) }; };

    private static Func<JsonObject, Toolkit, Task<ToolResult>> ReadsAsync(Func<JsonObject, Toolkit, Task<string>> fn) =>
        async (a, k) => { await k.host.Settle(); return new ToolResult { Ok = true, Content = await fn(a, k) }; };

    private static ToolResult Text(string content) => new() { Ok = true, Content = content };

    private static ToolDef FeatureTool(FeatureType type, string description, JsonObject props, params string[] required)
    {
        var properties = new JsonObject { ["name"] = FeatureName() };
        foreach (var kv in props) properties[kv.Key] = kv.Value?.DeepClone();
        return new ToolDef
        {
            Name = FeatureCodec.ADD_TOOLS[type],
            Description = description,
            Parameters = Obj(properties, required),
            Run = async (a, k) => Text(await k.AddFeature(type, a)),
        };
    }

    private static List<ToolDef> BuildTools()
    {
        return new List<ToolDef>
        {
            // ---------- reading ----------
            new()
            {
                Name = "get_model",
                Description = """The part as it is now: units, material, global variables, every feature in build order with its arguments and rebuild status, the body's size, and the selection. Pass feature ids to get just those features in full: their arguments (exactly what edit_feature takes) and faces.""",
                Parameters = Obj(new JsonObject { ["features"] = Names("Feature ids or names to describe in full (then the rest of the part is left out)") }),
                Run = Reads((a, k) => k.GetModel(a)),
            },
            new()
            {
                Name = "get_sketch",
                Description = "Everything in one sketch: its plane and how sketch coordinates map to world space, every entity with ids and coordinates, relations and dimensions, definition status (degrees of freedom, conflicts) and the closed profiles it forms.",
                Parameters = Obj(new JsonObject
                {
                    ["sketch"] = S("Sketch id or name"),
                    ["from"] = N("Long sketches: start the entity and relation lists at this index (the answer says where the rest starts)"),
                }, "sketch"),
                Run = Reads((a, k) => k.GetSketch(a)),
            },
            new()
            {
                Name = "find_geometry",
                Description = "List faces or edges of the current body with their names (what fillet, chamfer, shell, sketch planes, axes and measure take), types, positions, normals, radii, lengths and areas. Filter to find exactly the ones you need.",
                Parameters = Obj(new JsonObject
                {
                    ["kind"] = SEnum("What to list", "faces", "edges"),
                    ["feature"] = S("Only faces created by this feature id (edges: edges bordering such faces)"),
                    ["type"] = S("Face type (plane, cylinder, cone, sphere, torus, bspline…) or edge type (line, circle, bspline…)"),
                    ["normal"] = NumArr("Faces: only planar faces whose outward normal is this direction, e.g. [0, 1, 0]"),
                    ["direction"] = NumArr("Edges: only straight edges along this direction or circular edges around this axis"),
                    ["of_face"] = S("Edges: only the edges bounding this face"),
                    ["near"] = NumArr("Sort by distance from this world point [x, y, z]"),
                    ["name_contains"] = S("Only names containing this text"),
                    ["limit"] = N("At most this many (default 60, at most 400)"),
                }, "kind"),
                Run = Reads((a, k) => k.FindGeometry(a)),
            },
            new()
            {
                Name = "measure",
                Description = "Minimum distance between two faces, edges or world points, with the closest points. Also reports the angle between two planar faces or two straight edges.",
                Parameters = Obj(new JsonObject
                {
                    ["a"] = new JsonObject { ["description"] = "Face name, edge name or world point [x, y, z]" },
                    ["b"] = new JsonObject { ["description"] = "Face name, edge name or world point [x, y, z]" },
                }, "a", "b"),
                Run = ReadsAsync((a, k) => k.Measure(a)),
            },
            new()
            {
                Name = "mass_properties",
                Description = "Volume, surface area, mass (from the material density), centre of mass and principal moments of the body.",
                Parameters = Obj(new JsonObject()),
                Run = ReadsAsync((_a, k) => k.MassProperties()),
            },
            new()
            {
                Name = "calculate",
                Description = "Evaluate arithmetic exactly: + - * / ^, parentheses, sqrt, sin/cos/tan (degrees), asin/acos/atan (degrees), abs, min, max, round, floor, ceil, pi and the global variables. Use it instead of mental arithmetic for coordinates.",
                Parameters = Obj(new JsonObject { ["expressions"] = Names("Expressions to evaluate") }, "expressions"),
                Run = (a, k) => Task.FromResult(Text(k.Calculate(a))),
            },
            new()
            {
                Name = "capture_view",
                Description = """Look at the model: a screenshot of the graphics area, optionally from a standard orientation (the user's view is restored afterwards). Use it to check shapes, proportions and that features look right.""",
                Parameters = Obj(new JsonObject
                {
                    ["orientation"] = SEnum("Orientation to look from (default: the current view)", VIEWS),
                    ["style"] = SEnum("Display style for the picture", STYLES),
                }),
                Run = (a, k) => k.Capture(a),
            },
            // ---------- sketches ----------
            new()
            {
                Name = "create_sketch",
                Description = "Create a sketch on a plane or planar face with shapes, relations and dimensions in one step. Returns the entity ids with coordinates, the definition status and the closed profiles. The sketch is added at the end of the tree (before the rollback bar).",
                Parameters = CreateSketchParameters(),
                Run = async (a, k) => Text(await k.CreateSketch(a)),
            },
            new()
            {
                Name = "edit_sketch",
                Description = "Change an existing sketch. Operations run in this order: delete, shapes, project_edges, move_points, set_radius, construction, fillets, offsets, mirrors, relations, dimensions, set_dimensions; then the sketch is solved and the model rebuilt.",
                Parameters = EditSketchParameters(),
                Run = async (a, k) => Text(await k.EditSketch(a)),
            },
            // ---------- features ----------
            FeatureTool(FeatureType.extrude, """Extrude a sketch's closed profiles into a boss (adds material) or a cut. Bosses go along the sketch normal, cuts against it (into the face a sketch sits on); reverse flips that.""", new JsonObject
            {
                ["sketch"] = S("Profile sketch id"),
                ["cut"] = B("Remove material instead of adding it"),
                ["end"] = SEnum("End condition (default blind; a cut given no depth goes through_all)", "blind", "through_all", "mid_plane"),
                ["depth"] = Param("Depth (blind), or total depth (mid_plane, half each side)"),
                ["reverse"] = B("Extrude the other way"),
                ["direction2"] = new JsonObject
                {
                    ["anyOf"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "null" },
                        Obj(new JsonObject
                        {
                            ["end"] = SEnum("End condition", "blind", "through_all"),
                            ["depth"] = Param("Depth"),
                        }),
                    },
                    ["description"] = "Also extrude the opposite way",
                },
                ["draft"] = Param("Draft angle in degrees (tapers the side walls inward)"),
                ["draft_outward"] = B("Taper outward instead"),
                ["regions"] = Regions(),
            }, "sketch"),
            FeatureTool(FeatureType.revolve, """Revolve a sketch's closed profiles around an axis into a boss or cut. The profile must lie on one side of the axis.""", new JsonObject
            {
                ["sketch"] = S("Profile sketch id"),
                ["axis"] = Axis($". Default: the sketch's first centerline."),
                ["angle"] = Param("Angle in degrees (360 for a full revolve)"),
                ["end"] = SEnum("One direction or symmetric about the sketch plane", "blind", "mid_plane"),
                ["reverse"] = B("Revolve the other way"),
                ["cut"] = B("Remove material"),
                ["regions"] = Regions(),
            }, "sketch"),
            FeatureTool(FeatureType.fillet, "Round edges with a constant radius. Faces round every edge of each face.", new JsonObject
            {
                ["edges"] = Names("Edge names"),
                ["faces"] = Names("Face names"),
                ["radius"] = Param("Radius"),
            }, "radius"),
            FeatureTool(FeatureType.chamfer, "Bevel edges. Faces chamfer every edge of each face.", new JsonObject
            {
                ["edges"] = Names("Edge names"),
                ["faces"] = Names("Face names"),
                ["mode"] = SEnum("Chamfer type (default distance: equal distances)", "distance", "two_distances", "distance_angle"),
                ["distance"] = Param("Distance"),
                ["distance2"] = Param("Second distance (two_distances)"),
                ["angle"] = Param("Angle in degrees (distance_angle)"),
                ["flip"] = B("Swap which face the first distance is measured on"),
            }, "distance"),
            FeatureTool(FeatureType.shell, "Hollow the body to a wall thickness, opening the removed faces.", new JsonObject
            {
                ["faces_to_remove"] = Names("Faces to open (empty: a closed hollow body)"),
                ["thickness"] = Param("Wall thickness"),
                ["outward"] = B("Add the wall outside the current surfaces instead of inside"),
            }, "thickness"),
            FeatureTool(FeatureType.hole, """Drill holes (simple, counterbored or countersunk) at stand-alone sketch points, into the material against the sketch normal. Give an existing sketch with points, or "on" with "points" to create the position sketch in the same step.""", new JsonObject
            {
                ["sketch"] = S("Existing sketch whose stand-alone points are the hole centres"),
                ["on"] = Plane(),
                ["points"] = Arr(Point(), """Hole centres (with "on"): sketch [x, y] or world [x, y, z]"""),
                ["kind"] = SEnum("Hole type (default simple)", "simple", "counterbore", "countersink"),
                ["diameter"] = Param("Hole diameter"),
                ["end"] = SEnum("Depth type (default through_all, or blind when depth is given)", "blind", "through_all"),
                ["depth"] = Param("Depth for blind holes"),
                ["cb_diameter"] = Param("Counterbore diameter"),
                ["cb_depth"] = Param("Counterbore depth"),
                ["cs_diameter"] = Param("Countersink diameter at the surface"),
                ["cs_angle"] = Param("Countersink included angle (e.g. 90 or 82)"),
                ["reverse"] = B("Drill along the sketch normal instead"),
            }, "diameter"),
            FeatureTool(FeatureType.linearPattern, "Copy features (extrudes, revolves, holes, lofts, sweeps, patterns) in a line or a grid. count includes the original.", new JsonObject
            {
                ["features"] = Names("Seed feature ids"),
                ["direction"] = Axis(),
                ["spacing"] = Param("Distance between instances"),
                ["count"] = Param("Number of instances including the original"),
                ["reverse"] = B("Go the other way"),
                ["direction2"] = new JsonObject
                {
                    ["anyOf"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "null" },
                        Obj(new JsonObject
                        {
                            ["direction"] = Axis(),
                            ["spacing"] = Param("Spacing"),
                            ["count"] = Param("Instances"),
                            ["reverse"] = B("Other way"),
                        }, "direction", "spacing", "count"),
                    },
                    ["description"] = "Second direction (grid)",
                },
            }, "features", "direction", "spacing", "count"),
            FeatureTool(FeatureType.circularPattern, "Copy features around an axis. count includes the original.", new JsonObject
            {
                ["features"] = Names("Seed feature ids"),
                ["axis"] = Axis(),
                ["count"] = Param("Number of instances including the original"),
                ["angle"] = Param("Total angle in degrees (default 360)"),
                ["equal_spacing"] = B("Spread instances over the angle (default true); false: angle is the step between instances"),
                ["reverse"] = B("Go the other way"),
            }, "features", "axis", "count"),
            FeatureTool(FeatureType.mirror, "Mirror features (or the whole body when features is empty) about a plane.", new JsonObject
            {
                ["features"] = Names("Feature ids to mirror; empty or omitted mirrors the whole body"),
                ["plane"] = Plane(),
            }, "plane"),
            FeatureTool(FeatureType.plane, "Add a reference plane parallel to a plane or planar face at an offset (along its normal). Use it to sketch at a height or as a mirror plane.", new JsonObject
            {
                ["reference"] = Plane(),
                ["offset"] = Param("Offset distance along the normal"),
                ["reverse"] = B("Offset the other way"),
            }, "reference"),
            FeatureTool(FeatureType.loft, "Loft through two or more closed profile sketches (on different parallel or angled planes) in order.", new JsonObject
            {
                ["profiles"] = Names("Profile sketch ids in order"),
                ["cut"] = B("Remove material"),
                ["ruled"] = B("Straight sections between profiles"),
            }, "profiles"),
            FeatureTool(FeatureType.sweep, "Sweep a closed profile along a path sketch (open or closed curves). The profile should sit at the start of the path, roughly perpendicular to it.", new JsonObject
            {
                ["profile"] = S("Profile sketch id"),
                ["path"] = S("Path sketch id"),
                ["cut"] = B("Remove material"),
            }, "profile", "path"),
            FeatureTool(FeatureType.draft, "Tilt faces by an angle about a neutral plane (for moulded parts).", new JsonObject
            {
                ["faces"] = Names("Faces to draft"),
                ["neutral_plane"] = Plane(),
                ["angle"] = Param("Draft angle in degrees"),
                ["reverse"] = B("Tilt the other way"),
            }, "faces", "neutral_plane", "angle"),
            new()
            {
                Name = "edit_feature",
                Description = "Change a feature: any arguments of its add_ tool (only those given change), its name, suppression or visibility. Sketch contents change with edit_sketch.",
                Parameters = Obj(new JsonObject
                {
                    ["feature"] = S("Feature id or name"),
                    ["params"] = new JsonObject { ["type"] = "object", ["description"] = """Arguments to change, as the feature's add_ tool takes them""" },
                    ["name"] = S("New display name"),
                    ["suppressed"] = B("Suppress (skip in the rebuild) or unsuppress"),
                    ["hidden"] = B("Hide or show (sketches, planes)"),
                }, "feature"),
                Run = async (a, k) => Text(await k.EditFeature(a)),
            },
            new()
            {
                Name = "delete_features",
                Description = "Delete features. Sketches used only by deleted features go with them. Features that depend on deleted ones must be included or with_dependents set.",
                Parameters = Obj(new JsonObject
                {
                    ["features"] = Names("Feature ids or names"),
                    ["with_dependents"] = B("Also delete every feature that depends on them"),
                }, "features"),
                Run = async (a, k) => Text(await k.DeleteFeatures(a)),
            },
            new()
            {
                Name = "set_rollback",
                Description = "Move the rollback bar: features from this one on are not built (new features are inserted at the bar). null rolls to the end.",
                Parameters = Obj(new JsonObject
                {
                    ["before"] = new JsonObject { ["type"] = new JsonArray { "string", "null" }, ["description"] = "Feature id or name the bar goes before, or null for the end" },
                }, "before"),
                Run = async (a, k) => Text(await k.SetRollback(a)),
            },
            new()
            {
                Name = "set_variables",
                Description = """Create, change or delete global variables. Values are numbers in the part's length unit (or plain numbers) or expressions of other variables. Feature parameters and dimensions use them as "=Name".""",
                Parameters = Obj(new JsonObject
                {
                    ["set"] = Arr(Obj(new JsonObject
                    {
                        ["name"] = S("Variable name (letters, digits, _)"),
                        ["value"] = new JsonObject { ["type"] = new JsonArray { "number", "string" }, ["description"] = "Value or expression, e.g. 60 or \"Width/2 + 5\"" },
                    }, "name", "value"), "Variables to create or change"),
                    ["delete"] = Names("Variable names to delete"),
                }),
                Run = async (a, k) => Text(await k.SetVariables(a)),
            },
            new()
            {
                Name = "set_part",
                Description = "Part properties: name, unit system (stored geometry keeps its size), decimals shown, material (for mass) and colour.",
                Parameters = SetPartParameters(),
                Run = async (a, k) => Text(await k.SetPart(a)),
            },
            // ---------- view ----------
            new()
            {
                Name = "set_view",
                Description = "Change what the user sees: orientation, look normal to a plane or face, zoom to fit, display style, and highlight (select) faces, edges or features to point them out.",
                Parameters = Obj(new JsonObject
                {
                    ["orientation"] = SEnum("Standard orientation", VIEWS),
                    ["normal_to"] = Plane(),
                    ["fit"] = B("Zoom to fit"),
                    ["style"] = SEnum("Display style", STYLES),
                    ["highlight"] = Names("Face names, edge names or feature ids to select"),
                }),
                Run = async (a, k) => Text(await k.SetView(a)),
            },
            new()
            {
                Name = "drawing",
                Description = """The part's 2D drawing sheet: show or hide it, lay out standard views, add views, and set sheet size, orientation, scale and title block.""",
                Parameters = Obj(new JsonObject
                {
                    ["show"] = B("Show (true) or leave (false) the drawing sheet"),
                    ["arrange"] = B("Lay out front, top, right and isometric views at a fitting scale"),
                    ["add_views"] = Arr(new JsonObject { ["type"] = "string", ["enum"] = new JsonArray { "front", "back", "left", "right", "top", "bottom", "isometric" } }, "Views to add"),
                    ["sheet"] = SEnum("Sheet size", "A4", "A3", "A2", "A1", "Letter", "Tabloid", "ANSI C", "ANSI D"),
                    ["landscape"] = B("Landscape (true) or portrait"),
                    ["scale"] = N("Model to paper scale, e.g. 0.5 for 1:2"),
                    ["title"] = S("Title block title"),
                    ["drawn_by"] = S("Drawn by"),
                    ["notes"] = S("Notes"),
                }),
                Run = async (a, k) => Text(await k.Drawing(a)),
            },
            new()
            {
                Name = "run_command",
                Description = "Run an app command the user would otherwise click: save the part, or export it (opens a save dialog for the user).",
                Parameters = Obj(new JsonObject
                {
                    ["command"] = SEnum("Command", "save", "export_step", "export_iges", "export_stl", "download_part", "export_drawing_pdf", "export_drawing_svg"),
                }, "command"),
                Run = (a, k) => Task.FromResult(Text(k.RunCommand(a))),
            },
        };
    }

    private static JsonObject CreateSketchParameters()
    {
        var props = new JsonObject { ["plane"] = Plane(), ["name"] = S("Optional sketch name") };
        AddSketchOps(props);
        return Obj(props, "plane");
    }

    private static JsonObject EditSketchParameters() => Obj(new JsonObject
    {
        ["sketch"] = S("Sketch id or name"),
        ["name"] = S("Rename the sketch"),
        ["delete"] = Names("Entity, relation or dimension ids to delete (deleting a point deletes curves using it)"),
        ["shapes"] = Arr(Shape(), "Shapes to add"),
        ["relations"] = Arr(Relation(), "Geometric relations to add (after the shapes)"),
        ["dimensions"] = Arr(Dimension(), "Driving dimensions to add (after the relations)"),
        ["auto_relations"] = B("Add horizontal/vertical relations to axis-aligned lines and coincident-with-origin to points at (0,0) (default true)"),
        ["project_edges"] = Names("Model edge names to project into the sketch as fixed curves (Convert Entities)"),
        ["move_points"] = Arr(Obj(new JsonObject { ["point"] = S("Point id"), ["to"] = Point() }, "point", "to"), "Move points before solving"),
        ["set_radius"] = Arr(Obj(new JsonObject { ["circle"] = S("Circle id"), ["radius"] = N("New radius") }, "circle", "radius"), "Resize circles (an existing radius/diameter dimension wins; change it with set_dimensions instead)"),
        ["construction"] = Names("Entity ids to make construction geometry"),
        ["normal"] = Names("Entity ids to make normal (not construction) geometry"),
        ["fillets"] = Arr(Obj(new JsonObject { ["point"] = S("Corner point id where exactly two lines or arcs meet"), ["radius"] = N("Fillet radius") }, "point", "radius"), "Round sketch corners"),
        ["offsets"] = Arr(Obj(new JsonObject
        {
            ["curves"] = Names("Line, arc or circle ids (a connected chain offsets as one)"),
            ["distance"] = N("Distance; closed chains grow for positive, shrink for negative"),
        }, "curves", "distance"), "Offset curves"),
        ["mirrors"] = Arr(Obj(new JsonObject { ["entities"] = Names("Entity ids to mirror"), ["axis"] = S("Line id to mirror about") }, "entities", "axis"), "Mirror entities about a line"),
        ["set_dimensions"] = Arr(Obj(new JsonObject
        {
            ["dimension"] = S("Dimension id or name"),
            ["value"] = Param("New value"),
            ["driven"] = B("Make it a reference (true) or driving (false) dimension"),
        }, "dimension"), "Change dimension values"),
    }, "sketch");

    private static JsonObject SetPartParameters() => Obj(new JsonObject
    {
        ["name"] = S("Part name"),
        ["units"] = SEnum("Unit system", "MMGS", "CGS", "MKS", "IPS"),
        ["decimals"] = N("Decimal places shown for lengths (0-8)"),
        ["material"] = new JsonObject
        {
            ["anyOf"] = new JsonArray
            {
                new JsonObject { ["type"] = "null" },
                new JsonObject { ["type"] = "string" },
                Obj(new JsonObject { ["name"] = S("Name"), ["density"] = N("Density in kg/m³") }, "name", "density"),
            },
            ["description"] = $"A preset ({string.Join(", ", Materials.MATERIALS.Select(m => m.Name))}), a custom {{name, density}}, or null",
        },
        ["color"] = S("Colour as #rrggbb"),
    });

    private static readonly List<ToolDef> TOOLS = BuildTools();

    public static readonly IReadOnlySet<string> ToolNames = new HashSet<string>(TOOLS.Select(t => t.Name));

    private static readonly IReadOnlySet<string> CHANGING = new HashSet<string>(
        new[] { "create_sketch", "edit_sketch", "edit_feature", "delete_features", "set_rollback", "set_variables", "set_part", "drawing" }
            .Concat(FeatureCodec.ADD_TOOLS.Values));

    /// <summary>Whether a tool can change the document.</summary>
    public static bool ChangesDocument(string name) => CHANGING.Contains(name);

    public static List<ToolSpec> ToolSpecs() => TOOLS.Select(t => new ToolSpec
    {
        Name = t.Name,
        Description = t.Description,
        Parameters = (JsonObject)t.Parameters.DeepClone(),
    }).ToList();

    /// <summary>Arguments that are no longer offered but still get their own explanation.</summary>
    private static readonly HashSet<string> RETIRED_ARGS = new() { "thin" };

    /// <summary>Says which arguments a tool does not take, or null when it takes them all.</summary>
    private static string? UnknownArgs(ToolDef tool, JsonObject a, string prefix = "", string[]? skip = null)
    {
        var props = ((tool.Parameters["properties"] as JsonObject) ?? new JsonObject())
            .Select(kv => kv.Key).Where(k => skip == null || !skip.Contains(k)).ToList();
        var bad = a.Where(kv => kv.Value != null && !props.Contains(kv.Key) && !RETIRED_ARGS.Contains(kv.Key)).Select(kv => kv.Key).ToList();
        if (bad.Count == 0) return null;
        return $"{tool.Name} does not take {string.Join(", ", bad.Select(k => $"{prefix}{k}"))}. It takes: {string.Join(", ", props)}.";
    }

    /// <summary>Runs one tool call; never throws.</summary>
    public static async Task<ToolResult> RunTool(AssistantHost host, string name, JsonNode? args)
    {
        var tool = TOOLS.FirstOrDefault(t => t.Name == name);
        if (tool == null) return new ToolResult { Ok = false, Content = $"Error: there is no tool called {name}." };
        var a = args as JsonObject ?? new JsonObject();
        // A misspelt optional argument would otherwise be skipped, and the call reported as done.
        var unknown = UnknownArgs(tool, a);
        if (unknown != null) return new ToolResult { Ok = false, Content = $"Error: {unknown} Nothing was done." };
        var k = new Toolkit(host);
        try
        {
            var r = await tool.Run(a, k);
            r.Changed ??= k.changed;
            return r;
        }
        catch (ToolError e)
        {
            return new ToolResult { Ok = false, Content = $"Error: {e.Message}", Changed = k.changed };
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return new ToolResult { Ok = false, Content = $"Error: {e.Message}", Changed = k.changed };
        }
    }

    // ---------- implementations ----------

    // Types as the kernel names them, from the words a model may use ("planar", "Line" matched nothing).
    private static readonly Dictionary<string, string> TYPE_WORDS = new()
    {
        ["planar"] = "plane", ["flat"] = "plane", ["cylindrical"] = "cylinder", ["conical"] = "cone", ["spherical"] = "sphere",
        ["toroidal"] = "torus", ["straight"] = "line", ["circular"] = "circle", ["arc"] = "circle", ["spline"] = "bspline",
    };

    private static string TypeName(string s)
    {
        var low = s.ToLowerInvariant();
        return TYPE_WORDS.TryGetValue(low, out var mapped) ? mapped : low;
    }

    private static Vec3 Vec3(JsonNode? v, string what)
    {
        if (v is not JsonArray arr || arr.Count != 3) throw new ToolError($"{what}: expected [x, y, z]");
        var x = JsonUtil.Number(arr[0]); var y = JsonUtil.Number(arr[1]); var z = JsonUtil.Number(arr[2]);
        if (x is not double dx || y is not double dy || z is not double dz || !double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(dz))
            throw new ToolError($"{what}: expected [x, y, z]");
        return new Vec3(dx, dy, dz);
    }

    private static readonly Regex EDGES_RE = new(@"\Aedges?\z", RegexOptions.IgnoreCase);
    private static readonly Regex FACES_RE = new(@"\Afaces?\z", RegexOptions.IgnoreCase);
    private static readonly Regex COLOR_RE = new(@"\A#[0-9a-fA-F]{6}\z");
    private static readonly Regex ID_AT_RE = new(@"\Ashapes\[(\d+)\] \(point\)\.at");
    private static readonly Regex VAR_NAME_RE = new(@"\A[A-Za-z_][A-Za-z0-9_]*\z");

    private static readonly IReadOnlySet<string> DRAWING_VIEWS = new HashSet<string> { "front", "back", "left", "right", "top", "bottom", "isometric" };

    private static readonly (string Key, string Id)[] COMMANDS =
    {
        ("save", "save"), ("export_step", "exportStep"), ("export_iges", "exportIges"), ("export_stl", "exportStl"), ("download_part", "downloadPart"),
        ("export_drawing_pdf", "drawing:pdf"), ("export_drawing_svg", "drawing:svg"),
    };

    private static string RawText(JsonNode? v)
    {
        if (JsonUtil.Str(v) is string s) return s;
        if (JsonUtil.Number(v) is double n) return Js.Num(n);
        if (JsonUtil.Bool(v) is bool b) return b ? "true" : "false";
        return v == null ? "" : v.ToJsonString();
    }

    public sealed class Toolkit
    {
        public readonly AssistantHost host;
        private readonly Units u;
        private readonly Inspector ins;
        public bool changed;

        public Toolkit(AssistantHost host)
        {
            this.host = host;
            u = new Units(host.Store);
            ins = new Inspector(host, u);
        }

        private DocStore store => host.Store;
        private PartDocument doc => host.Store.Doc;
        private Refs refs => ins.refs;

        /// <summary>
        /// Applies a document change, rebuilds and checks it. When a feature that
        /// built before now fails (or the change's own feature fails), the change is
        /// undone and reported as an error.
        /// </summary>
        private async Task<string> Apply(string label, Action<PartDocument> mutate, string? subject = null, bool keepErrors = false)
        {
            host.PrepareForEdit();
            await host.Settle();
            var before = ins.Errors();
            var warnedBefore = ins.Warnings();
            var mark = store.UndoMark;
            store.Change(label, mutate);
            if (store.UndoMark == mark) return NOTHING_CHANGED;
            await host.Settle();
            var after = ins.Errors();
            var fresh = after.Where(kv => !before.TryGetValue(kv.Key, out var b) || b != kv.Value).Select(kv => (kv.Key, kv.Value)).ToList();
            if (fresh.Count > 0 && !keepErrors)
            {
                string NameOf(string id)
                {
                    var f = store.Feature(id);
                    return f != null ? $"{id} \"{f.Name}\"" : id;
                }
                store.RevertTo(mark);
                await host.Settle();
                // Kernel messages end with their own full stop ("Use Blind.. It was undone").
                throw new ToolError($"the change made {string.Join("; ", fresh.Select(x => $"{NameOf(x.Key)} fail: {StripDot(x.Value)}"))}. It was undone; the part is as it was before this call.");
            }
            changed = true;
            var lines = new List<string>();
            var warn = subject != null ? host.FeatureStatus(subject)?.Warning : null;
            if (!string.IsNullOrEmpty(warn)) lines.Add($"Warning: {warn}");
            // A change can leave a later feature doing nothing (a cut whose profile left the part) without failing it.
            var warned = ins.Warnings().Where(kv => kv.Key != subject && (!warnedBefore.TryGetValue(kv.Key, out var w0) || w0 != kv.Value)).ToList();
            if (warned.Count > 0) lines.Add($"New warnings on other features: {string.Join("; ", warned.Select(kv => $"{kv.Key}: {kv.Value}"))}");
            if (fresh.Count > 0) lines.Add($"Features now failing: {string.Join("; ", fresh.Select(x => $"{x.Key}: {x.Value}"))}");
            var still = after.Where(kv => !fresh.Any(x => x.Key == kv.Key)).ToList();
            if (still.Count > 0) lines.Add($"Features that were already failing: {string.Join("; ", still.Select(kv => $"{kv.Key}: {kv.Value}"))}");
            lines.Add(ins.BodyText());
            if (host.Bbox != null && host.Faces.Count < 4000)
            {
                MassProperties? mp = null;
                try { mp = await host.MassProperties(); } catch { /* no mass properties */ }
                if (mp != null) lines.Add($"Volume {u.Volume(mp.Volume)}.");
            }
            return string.Join("\n", lines);
        }

        private static string StripDot(string s) => s.EndsWith('.') ? s[..^1] : s;

        // ---------- reading ----------

        public string GetModel(JsonObject a)
        {
            var wanted = refs.Features_(a["features"], "features");
            // Asked about some features, the model has the list already: repeating up to 200 lines would only cost tokens.
            var parts = wanted.Count > 0
                ? new List<string> { ins.PartHeader(), ins.BodyText() }
                : new List<string> { ins.PartHeader(), ins.VariablesText(), ins.FeaturesText(200), ins.BodyText() };
            if (host.Ui != null && wanted.Count == 0) parts.Add(ins.SelectionText(host.Ui.Selection()));
            foreach (var f in wanted)
            {
                var i = store.IndexOf(f.Id);
                parts.Add($"\n{f.Id} \"{f.Name}\" ({f.Type}) → {ins.Status(f, i)}{(f.Suppressed == true ? " [suppressed]" : "")}{(f.Hidden == true ? " [hidden]" : "")}");
                if (f.Type == FeatureType.sketch) parts.Add($"{ins.SketchFrameText((SketchFeature)f)} Use get_sketch for its contents.");
                else
                {
                    parts.Add($"Arguments: {JsonSerializer.Serialize(ins.codec.Args(f), Agent.JsonWriteOptions)}");
                    var faces = ins.FacesOf(f.Id, 60);
                    if (faces.Length > 0) parts.Add(faces);
                }
            }
            return string.Join("\n", parts);
        }

        private static SketchFeature CloneSketch(SketchFeature sk)
        {
            var node = JsonSerializer.SerializeToNode(sk, typeof(Feature), ParametricJson.Options)!;
            return (SketchFeature)node.Deserialize<Feature>(ParametricJson.Options)!;
        }

        private static Feature CloneFeature(Feature f)
        {
            var node = JsonSerializer.SerializeToNode(f, typeof(Feature), ParametricJson.Options)!;
            return node.Deserialize<Feature>(ParametricJson.Options)!;
        }

        public string GetSketch(JsonObject a)
        {
            var sk = refs.Sketch(a["sketch"]);
            var copy = CloneSketch(sk);
            SolveResult? solve = null;
            try
            {
                var vars = store.Resolve().Variables;
                solve = Solver.SolveSketch(copy.Entities, copy.Constraints, new SolveOptions { ValueOf = d => store.DimensionValue(d, vars) });
            }
            catch { /* report without status */ }
            var ix = new SketchIndex(copy.Entities);
            // A curve's line gives its points' ids and coordinates: listing them again doubled a long sketch.
            var onCurves = new HashSet<string>(copy.Entities.SelectMany(e => (IEnumerable<string>)(e switch
            {
                SkLine l => new[] { l.A, l.B },
                SkArc arc => new[] { arc.C, arc.A, arc.B },
                SkCircle c => new[] { c.C },
                SkSpline sp => sp.Pts,
                _ => Array.Empty<string>(),
            })));
            var shown = copy.Entities.Where(e => e.T != "point" || e.Construction == true || !onCurves.Contains(e.Id)).ToList();
            // At most 120 of each per answer, like create_sketch; from pages through the rest.
            var fromNum = Args.NumOf(a["from"]);
            var fromRaw = double.IsNaN(fromNum) || fromNum == 0 ? 0 : Js.Round(fromNum);
            var from = double.IsFinite(fromRaw) ? (int)Math.Max(0, Math.Min(fromRaw, 1_000_000_000)) : 1_000_000_000;
            List<string> Page<T>(List<T> items, Func<T, string> line)
            {
                var output = items.Skip(from).Take(120).Select(x => $"- {line(x)}").ToList();
                if (items.Count > from + 120) output.Add($"- … {items.Count - from - 120} more (get_sketch with from: {from + 120})");
                return output.Count > 0 ? output : new List<string> { items.Count > 0 ? $"- none from {from} on" : "- none" };
            }
            var parts = new List<string>
            {
                ins.SketchFrameText(sk),
                $"Entities ({copy.Entities.Count}; points on curves are given with the curves); \"O\" is the sketch origin:",
            };
            parts.AddRange(Page(shown, e => SketchText.EntityLine(copy, e, u, ix)));
            parts.Add($"Relations and dimensions ({copy.Constraints.Count}):");
            parts.AddRange(Page(copy.Constraints, c => SketchText.ConstraintLine(copy, c, u, store)));
            parts.Add(SketchText.SketchReport(copy, solve, u, store));
            return string.Join("\n", parts);
        }

        public string FindGeometry(JsonObject a)
        {
            // "edge" listed faces, and an unknown of_face listed every edge (up to 400) as a match.
            var kindStr = Args.Str(a["kind"]);
            var kind = EDGES_RE.IsMatch(kindStr) ? "edges" : FACES_RE.IsMatch(kindStr) ? "faces" : null;
            if (kind == null) throw new ToolError("kind: \"faces\" or \"edges\"");
            // A filter for the other kind was ignored, and every face or edge reported as matching.
            if (kind == "edges" && a["normal"] != null) throw new ToolError("normal: faces only; for edges use direction (straight edges along it, circular edges around it)");
            if (kind == "faces" && a["direction"] != null) throw new ToolError("direction: edges only; for faces use normal");
            if (kind == "faces" && a["of_face"] != null) throw new ToolError("of_face: edges only (the edges bounding that face)");
            if (host.Faces.Count == 0) return "The part has no body yet.";
            var feature = a["feature"] != null ? refs.Feature(a["feature"]).Id : null;
            if (a["of_face"] != null) refs.FaceInfo(a["of_face"], "of_face");
            var limitNum = Args.NumOf(a["limit"]);
            var limitRaw = double.IsNaN(limitNum) || limitNum == 0 ? 60 : Js.Round(limitNum);
            var limit = (int)Math.Max(1, Math.Min(400, limitRaw));
            Vec3 Scaled(JsonNode? v, string what)
            {
                var p = Vec3(v, what);
                return new Vec3(p.X * u.scale, p.Y * u.scale, p.Z * u.scale);
            }
            return ins.FindGeometry(new FindGeometryOptions
            {
                Kind = kind,
                Feature = feature,
                Type = JsonUtil.Truthy(a["type"]) ? TypeName(Args.Str(a["type"])) : null,
                Normal = a["normal"] != null ? Vec3(a["normal"], "normal") : null,
                Direction = a["direction"] != null ? Vec3(a["direction"], "direction") : null,
                OfFace = a["of_face"] != null ? Args.Str(a["of_face"]) : null,
                Near = a["near"] != null ? Scaled(a["near"], "near") : null,
                NameContains = JsonUtil.Truthy(a["name_contains"]) ? Args.Str(a["name_contains"]) : null,
                Limit = limit,
            });
        }

        private sealed class TargetInfo
        {
            public MeasureTarget T = new();
            public string Label = "";
            public Vec3? Dir;
            public Vec3? Normal;
        }

        private TargetInfo Target(JsonNode? v, string what)
        {
            if (v is JsonArray)
            {
                var p = Vec3(v, what);
                var scaled = new Vec3(p.X * u.scale, p.Y * u.scale, p.Z * u.scale);
                return new TargetInfo { T = MeasureTarget.Vertex(scaled), Label = $"point {u.Pt(scaled)}" };
            }
            var s = Args.Str(v);
            var faces = host.Faces;
            for (int fi = 0; fi < faces.Count; fi++)
            {
                if (faces[fi].Name == s) return new TargetInfo { T = MeasureTarget.Face(fi), Label = $"face {s}", Normal = faces[fi].Normal };
            }
            var edges = host.Edges;
            for (int ei = 0; ei < edges.Count; ei++)
            {
                if (edges[ei].Name == s) return new TargetInfo { T = MeasureTarget.Edge(ei), Label = $"edge {s}", Dir = edges[ei].Dir };
            }
            // A misspelt edge name was answered with "no face named" and face names only.
            throw refs.NoFaceOrEdge(s, what);
        }

        public async Task<string> Measure(JsonObject a)
        {
            var A = Target(a["a"], "a");
            var Bt = Target(a["b"], "b");
            var r = await host.Measure(A.T, Bt.T);
            var lines = new List<string>
            {
                $"Distance between {A.Label} and {Bt.Label}: {u.Len(r.Distance, true)} (closest points {u.Pt(r.P1)} and {u.Pt(r.P2)}; dx {u.Len(r.P2.X - r.P1.X)}, dy {u.Len(r.P2.Y - r.P1.Y)}, dz {u.Len(r.P2.Z - r.P1.Z)}).",
            };
            var va = A.Normal ?? A.Dir;
            var vb = Bt.Normal ?? Bt.Dir;
            if (va is Vec3 a0 && vb is Vec3 b0)
            {
                var ang = Math.Atan2(Vec.Len(Vec.Cross(a0, b0)), Vec.Dot(a0, b0)) * 180 / Math.PI;
                if ((A.Normal != null) == (Bt.Normal != null)) lines.Add($"Angle between their {(A.Normal != null ? "normals" : "directions")}: {Units.Num(ang, 3)}°.");
                // A face's normal against an edge's direction: what is meant is the edge's angle to the face.
                else lines.Add($"Angle between the edge and the face's plane: {Units.Num(Math.Abs(90 - ang), 3)}°.");
            }
            return string.Join("\n", lines);
        }

        public async Task<string> MassProperties()
        {
            if (host.Bbox == null) return "The part has no body yet.";
            var mp = await host.MassProperties();
            if (mp == null) return "Mass properties are not available for this body.";
            var uscale = u.scale;
            // Surface bodies have area only: they are in none of the solid's values.
            var sheets = mp.SurfaceArea != null ? $"Surface bodies: area {u.Area(mp.SurfaceArea.Value)}, not included in the values above (surfaces have no volume or mass)." : "";
            if (!mp.Solid && mp.SurfaceArea != null && (mp.Area == 0 || double.IsNaN(mp.Area)))
                return $"The part has no solid, only surface bodies (area {u.Area(mp.SurfaceArea.Value)}), so it has no volume, mass or centre of mass.\n{ins.BodyText()}";
            if (!mp.Solid)
                return $"The body has no closed solid (only surfaces), so it has no volume, mass or centre of mass. Surface area {u.Area(mp.Area)}.{(sheets.Length > 0 ? $"\n{sheets}" : "")}\n{ins.BodyText()}";
            var us = Model.Units.UNIT_SYSTEMS[doc.Units];
            var lines = new List<string> { $"Volume {u.Volume(mp.Volume)}; surface area {u.Area(mp.Area)}; centre of mass {u.Pt(mp.Center)}." };
            var m = doc.Material;
            if (m != null)
            {
                var kg = mp.Volume * 1e-9 * m.Density;
                lines.Add($"Mass {Units.Qty(kg / us.MassScale, 4)} {us.Mass} ({m.Name}, {Js.Num(m.Density)} kg/m³).");
            }
            else lines.Add("Mass: set a material (set_part) to get the mass.");
            var scale5 = Math.Pow(uscale, 5);
            lines.Add($"Principal moments per unit density: {Units.Qty(mp.Principal.Moments.X / scale5, 2)}, {Units.Qty(mp.Principal.Moments.Y / scale5, 2)}, {Units.Qty(mp.Principal.Moments.Z / scale5, 2)} {u.unit}⁵ about axes {string.Join(", ", mp.Principal.Axes.Select(x => u.Dir(Vec.Normalize(x))))}.");
            if (sheets.Length > 0) lines.Add(sheets);
            lines.Add(ins.BodyText());
            return string.Join("\n", lines);
        }

        public string Calculate(JsonObject a)
        {
            var exprs = Args.List(a["expressions"]).Select(Args.Str).Where(s => s.Length > 0).ToList();
            if (exprs.Count == 0) throw new ToolError("expressions: give at least one");
            var (values, _) = Expr.EvaluateVariables(doc.Variables.Select(v => (v.Name, v.Expr)).ToList());
            var lines = new List<string>();
            foreach (var e in exprs)
            {
                try
                {
                    var res = Expr.Evaluate(Regex.Replace(e, @"\A=", ""), new EvalOptions { Lookup = n => values.TryGetValue(n, out var val) ? val : null });
                    lines.Add($"{e} = {Units.Num(res, 10)}");
                }
                catch (Exception err)
                {
                    lines.Add($"{e}: error, {err.Message}");
                }
            }
            return string.Join("\n", lines);
        }

        public async Task<ToolResult> Capture(JsonObject a)
        {
            // An orientation or style it does not know was ignored: the current view came back as if it were the one asked for.
            if (a["orientation"] != null && !(JsonUtil.Str(a["orientation"]) is string ov0 && VIEWS.Contains(ov0))) throw new ToolError($"orientation: one of {string.Join(", ", VIEWS)}");
            if (a["style"] != null && !(JsonUtil.Str(a["style"]) is string sv0 && STYLES.Contains(sv0))) throw new ToolError($"style: one of {string.Join(", ", STYLES)}");
            var ui = host.Ui;
            if (ui == null) return new ToolResult { Ok = false, Content = "Error: there is no view to capture here." };
            await host.Settle();
            var orientation = a["orientation"] != null ? (JsonUtil.Str(a["orientation"]) ?? "") : null;
            var style = a["style"] != null ? (JsonUtil.Str(a["style"]) ?? "") : null;
            var image = ui.Capture(new CaptureOptions { Orientation = orientation, Style = style });
            if (string.IsNullOrEmpty(image)) return new ToolResult { Ok = false, Content = "Error: the view could not be captured." };
            return new ToolResult
            {
                Ok = true,
                Content = $"Screenshot of the {orientation ?? "current"} view{(style != null ? $" ({style})" : "")} attached below. Axes: X red, Y green (up), Z blue.",
                Image = image,
            };
        }

        // ---------- sketches ----------

        private void ApplySketchOps(SketchEdit ed, JsonObject a)
        {
            if (JsonUtil.Bool(a["auto_relations"]) is bool ar) ed.AutoRelations = ar;
            if (a["delete"] != null) ed.Delete(a["delete"]);
            var shapes = Args.List(a["shapes"]);
            for (int i = 0; i < shapes.Count; i++) ed.AddShape(shapes[i], i);
            if (a["project_edges"] != null)
            {
                var pe = Args.List(a["project_edges"]);
                var edges = new List<EdgeInfo>();
                for (int i = 0; i < pe.Count; i++) edges.Add(refs.EdgeInfo(pe[i], $"project_edges[{i}]"));
                ed.Project(edges);
            }
            var moves = Args.List(a["move_points"]);
            for (int i = 0; i < moves.Count; i++) ed.MovePoint(moves[i], i);
            var radii = Args.List(a["set_radius"]);
            for (int i = 0; i < radii.Count; i++) ed.SetRadius(radii[i], i);
            if (a["construction"] != null) ed.SetConstruction(a["construction"], true);
            if (a["normal"] != null) ed.SetConstruction(a["normal"], false);
            var fillets = Args.List(a["fillets"]);
            for (int i = 0; i < fillets.Count; i++) ed.Fillet(fillets[i], i);
            var offsets = Args.List(a["offsets"]);
            for (int i = 0; i < offsets.Count; i++) ed.Offset(offsets[i], i);
            var mirrors = Args.List(a["mirrors"]);
            for (int i = 0; i < mirrors.Count; i++) ed.Mirror(mirrors[i], i);
            var relations = Args.List(a["relations"]);
            for (int i = 0; i < relations.Count; i++) ed.AddRelation(relations[i], i);
            var dimensions = Args.List(a["dimensions"]);
            for (int i = 0; i < dimensions.Count; i++) ed.AddDimension(dimensions[i], i);
            var setDims = Args.List(a["set_dimensions"]);
            for (int i = 0; i < setDims.Count; i++) ed.SetDimension(setDims[i], i);
        }

        /// <summary>Solves an edited sketch; refuses edits that conflict or newly over-define it.</summary>
        private SolveResult CheckSolve(SketchEdit ed, HashSet<string> previouslyBad)
        {
            // Sizes are measured before solving: a failed solve leaves the geometry half-way (a 40 mm line read 35 mm).
            var unsolved = CloneSketch(ed.Sk);
            var solve = ed.Solve();
            var newBad = solve.BadConstraints.Where(id => !previouslyBad.Contains(id)).ToList();
            if (!solve.Converged || newBad.Count > 0)
            {
                var bad = ed.Sk.Constraints.Where(c => newBad.Contains(c.Id) || (!solve.Converged && solve.Conflicting.Contains(c.Id))).ToList();
                throw new ToolError($"the sketch cannot be solved: {(solve.Converged ? "it would be over-defined" : "the constraints conflict")}. {(bad.Count > 0 ? $"Problem constraints: {string.Join("; ", bad.Select(c => SketchText.ConstraintLine(unsolved, c, u, store)))}. " : "")}Nothing was changed. Remove redundant relations/dimensions (e.g. a rectangle already has horizontal/vertical relations; equal sides need one dimension) or fix the values.");
            }
            return solve;
        }

        private string SketchResult(SketchEdit ed, SolveResult solve, string build, string head)
        {
            var sk = store.Feature<SketchFeature>(ed.Sk.Id) ?? ed.Sk;
            var ix = new SketchIndex(sk.Entities);
            var created = new HashSet<string>(ed.Created);
            var ents = sk.Entities.Where(e => created.Contains(e.Id)).ToList();
            var cons = sk.Constraints.Where(c => created.Contains(c.Id)).ToList();
            var lines = new List<string> { head, ins.SketchFrameText(sk) };
            if (ents.Count > 0)
                lines.Add($"New entities:\n{string.Join("\n", ents.Take(120).Select(e => $"- {SketchText.EntityLine(sk, e, u, ix)}"))}{(ents.Count > 120 ? $"\n- … {ents.Count - 120} more (get_sketch)" : "")}");
            if (cons.Count > 0)
                lines.Add($"New dimensions and relations:\n{string.Join("\n", cons.Take(80).Select(c => $"- {SketchText.ConstraintLine(sk, c, u, store)}"))}");
            if (ed.Notes.Count > 0)
                lines.Add($"Notes:\n{string.Join("\n", ed.Notes.Select(n => $"- {n}"))}");
            lines.Add(SketchText.SketchReport(sk, solve, u, store));
            lines.Add(build);
            return string.Join("\n", lines);
        }

        public async Task<string> CreateSketch(JsonObject a)
        {
            host.PrepareForEdit();
            await host.Settle();
            var plane = refs.Plane(a["plane"]);
            var frame = refs.PlaneFrame(plane);
            if (frame is null) throw new ToolError("plane: that plane is not available in the current model (is it rolled back or failing?)");
            var id = store.NextId("s");
            var name = JsonUtil.Truthy(a["name"]) ? refs.NewName(a["name"]) : Features.DefaultName(doc, FeatureType.sketch);
            var sk = Features.NewSketch(id, name, plane);
            sk.Frame = frame;
            var ed = new SketchEdit(sk, frame.Value, u, store);
            ApplySketchOps(ed, a);
            var solve = CheckSolve(ed, new HashSet<string>());
            var built = ed.Sk;
            var at = store.BuiltCount;
            var build = await Apply($"New sketch {name}", d =>
            {
                d.Features.Insert(Math.Min(at, d.Features.Count), built);
                if (d.Rollback != null) d.Rollback = at + 1;
            }, subject: id);
            return SketchResult(ed, solve, build, $"Created sketch {id} \"{name}\".");
        }

        public async Task<string> EditSketch(JsonObject a)
        {
            host.PrepareForEdit();
            await host.Settle();
            var sk = refs.Sketch(a["sketch"]);
            var frame = refs.SketchFrame(sk);
            if (frame is null) throw new ToolError("the sketch plane is not resolved (the sketch may be rolled back or failing)");
            var prevBad = new HashSet<string>();
            try
            {
                var copy = CloneSketch(sk);
                var vars = store.Resolve().Variables;
                prevBad = new HashSet<string>(Solver.SolveSketch(copy.Entities, copy.Constraints, new SolveOptions { ValueOf = d => store.DimensionValue(d, vars) }).BadConstraints);
            }
            catch { /* treat as clean */ }
            var ed = new SketchEdit(sk, frame.Value, u, store);
            if (a["name"] != null) ed.Sk.Name = Args.Str(a["name"]).Length > 0 ? refs.NewName(a["name"], sk) : sk.Name;
            ApplySketchOps(ed, a);
            var solve = CheckSolve(ed, prevBad);
            // A move the sketch's relations or dimensions undo would otherwise read as done.
            foreach (var m in ed.Moved)
            {
                var p = ed.Sk.Entities.FirstOrDefault(e => e.Id == m.Id);
                if (p is SkPoint sp && Math.Sqrt((sp.X - m.To.X) * (sp.X - m.To.X) + (sp.Y - m.To.Y) * (sp.Y - m.To.Y)) > 1e-4)
                    ed.Notes.Add($"move_points: {m.Id} was moved to {u.Pt(m.To)}, but its relations or dimensions put it back at {u.Pt(new Vec2(sp.X, sp.Y))}. Delete or change those to move it.");
            }
            var next = ed.Sk;
            var build = await Apply($"Edit {sk.Name}", d =>
            {
                var i = d.Features.FindIndex(f => f.Id == sk.Id);
                if (i >= 0) d.Features[i] = next;
            }, subject: sk.Id);
            return SketchResult(ed, solve, build, $"Updated sketch {sk.Id} \"{next.Name}\".");
        }

        // ---------- features ----------

        public async Task<string> AddFeature(FeatureType type, JsonObject a)
        {
            host.PrepareForEdit();
            await host.Settle();
            var args = (JsonObject)a.DeepClone();
            var pre = new List<SketchFeature>();
            var notes = new List<string>();
            // Points beside an existing sketch would be dropped, and the holes drilled at that sketch's points only.
            if (type == FeatureType.hole && args["sketch"] != null && (args["on"] != null || args["points"] != null))
                throw new ToolError("give either \"sketch\" (its stand-alone points are the hole centres) or \"on\" with \"points\", not both. To add centres to an existing sketch, use edit_sketch with shapes of type \"point\".");
            if (type == FeatureType.hole && args["sketch"] == null)
            {
                if (args["on"] == null || args["points"] == null) throw new ToolError("give \"sketch\" (with stand-alone points) or \"on\" and \"points\"");
                var plane = refs.Plane(args["on"], "on");
                var frame = refs.PlaneFrame(plane);
                if (frame is null) throw new ToolError("on: that plane is not available in the current model");
                var sid = store.NextId("s");
                var sk = Features.NewSketch(sid, Features.DefaultName(doc, FeatureType.sketch), plane);
                sk.Frame = frame;
                var ed = new SketchEdit(sk, frame.Value, u, store) { AutoRelations = false };
                // Errors name the argument given (points[i]), not the shapes the points are made into.
                var points = Args.List(args["points"]);
                for (int i = 0; i < points.Count; i++)
                {
                    try
                    {
                        ed.AddShape(new JsonObject { ["type"] = "point", ["at"] = points[i]?.DeepClone() }, i);
                    }
                    catch (ToolError e)
                    {
                        throw new ToolError(ID_AT_RE.Replace(e.Message, "points[$1]"));
                    }
                }
                if (ed.Sk.Entities.Count == 0) throw new ToolError("points: give at least one hole centre");
                pre.Add(ed.Sk);
                notes.AddRange(ed.Notes.Select(n => ID_AT_RE.Replace(n, "points[$1]")));
                args["sketch"] = sid;
            }
            args.Remove("on");
            args.Remove("points");
            var id = store.NextId("f");
            var cut = JsonUtil.Bool(args["cut"]) == true;
            var name = JsonUtil.Truthy(args["name"]) ? refs.NewName(args["name"]) : Features.DefaultName(doc, type, cut);
            args.Remove("name");
            // A position sketch made here is not in the document yet: resolve the hole against it.
            var feature = pre.Count > 0 ? WithTemp(pre, () => ins.codec.Build(type, args, null, id, name)) : ins.codec.Build(type, args, null, id, name);
            var at = store.BuiltCount;
            var build = await Apply($"Add {name}", d =>
            {
                var insertAt = Math.Min(at, d.Features.Count);
                d.Features.InsertRange(insertAt, pre);
                d.Features.Insert(insertAt + pre.Count, feature);
                if (d.Rollback != null) d.Rollback = at + pre.Count + 1;
            }, subject: id);
            var lines = new List<string>
            {
                $"Added {id} \"{name}\" ({type}){(pre.Count > 0 ? $" with position sketch {pre[0].Id} ({pre[0].Entities.Count} point(s))" : "")}.",
                build,
            };
            if (notes.Count > 0) lines.Insert(1, $"Notes:\n{string.Join("\n", notes.Select(n => $"- {n}"))}");
            var faces = ins.FacesOf(id);
            if (faces.Length > 0) lines.Add(faces);
            return string.Join("\n", lines);
        }

        /// <summary>Runs fn with features temporarily appended to the document (for resolving references to them).</summary>
        private T WithTemp<T>(List<SketchFeature> features, Func<T> fn)
        {
            var d = doc;
            var n = d.Features.Count;
            d.Features.AddRange(features);
            try
            {
                return fn();
            }
            finally
            {
                d.Features.RemoveRange(n, d.Features.Count - n);
            }
        }

        public async Task<string> EditFeature(JsonObject a)
        {
            host.PrepareForEdit();
            await host.Settle();
            var f = refs.Feature(a["feature"]);
            var next = CloneFeature(f);
            var paramsObj = a["params"] as JsonObject;
            if (a["params"] != null && paramsObj == null) throw new ToolError("params: an object of the arguments to change, such as {\"depth\": 20}");
            if (paramsObj != null && paramsObj.Count > 0)
            {
                if (f.Type == FeatureType.sketch) throw new ToolError("sketch contents change with edit_sketch");
                if (f.Type == FeatureType.import) throw new ToolError("imported bodies have no parameters to change");
                if (FeatureCodec.ADD_TOOLS.TryGetValue(f.Type, out var addName))
                {
                    var add = TOOLS.First(t => t.Name == addName);
                    var unknown = UnknownArgs(add, paramsObj, "params.", new[] { "name" });
                    if (unknown != null) throw new ToolError($"{unknown.Replace(add.Name, $"{f.Id} ({f.Type})")} (A new name goes in \"name\", next to params.)");
                }
                // add_hole takes these to make the position sketch; an existing hole's centres are its sketch's points.
                if (f.Type == FeatureType.hole && (paramsObj["on"] != null || paramsObj["points"] != null))
                    throw new ToolError($"the centres of {f.Id} are the stand-alone points of its sketch {((HoleFeature)f).Sketch}: move or add them with edit_sketch (move_points, or shapes of type \"point\"). Nothing was changed.");
                next = ins.codec.Build(f.Type, paramsObj, f, f.Id, f.Name);
            }
            if (a["name"] != null && Args.Str(a["name"]).Length > 0) next.Name = refs.NewName(a["name"], f);
            if (JsonUtil.Bool(a["suppressed"]) is bool sup) next.Suppressed = sup ? true : null;
            if (JsonUtil.Bool(a["hidden"]) is bool hid) next.Hidden = hid;
            var build = await Apply($"Edit {f.Name}", d =>
            {
                var i = d.Features.FindIndex(x => x.Id == f.Id);
                if (i >= 0) d.Features[i] = next;
            }, subject: f.Id);
            // It read "Updated … → ok." with every argument, then "Nothing changed.".
            if (build == NOTHING_CHANGED) return $"Nothing changed: {f.Id} \"{f.Name}\" is already as given.";
            var lines = new List<string> { $"Updated {f.Id} \"{next.Name}\" → {ins.Status(next, store.IndexOf(f.Id))}." };
            if (next.Type != FeatureType.sketch) lines.Add($"Arguments now: {JsonSerializer.Serialize(ins.codec.Args(next), Agent.JsonWriteOptions)}");
            lines.Add(build);
            return string.Join("\n", lines);
        }

        public async Task<string> DeleteFeatures(JsonObject a)
        {
            var del = new HashSet<string>(refs.Features_(a["features"], "features").Select(f => f.Id));
            if (del.Count == 0) throw new ToolError("features: give at least one");
            void Absorb()
            {
                foreach (var id in del.ToList())
                {
                    var f = store.Feature(id);
                    if (f == null) continue;
                    foreach (var s in Features.ConsumedSketches(f))
                        if (!doc.Features.Any(x => !del.Contains(x.Id) && Features.ConsumedSketches(x).Contains(s))) del.Add(s);
                }
            }
            Absorb();
            for (bool again = true; again;)
            {
                again = false;
                var dependents = doc.Features.Where(f => !del.Contains(f.Id) && Features.Dependencies(f).Any(d => del.Contains(d))).ToList();
                if (dependents.Count == 0) break;
                if (JsonUtil.Bool(a["with_dependents"]) != true)
                    throw new ToolError($"these features depend on what would be deleted: {string.Join(", ", dependents.Select(f => $"{f.Id} \"{f.Name}\""))}. Include them or set with_dependents.");
                foreach (var f in dependents) del.Add(f.Id);
                Absorb();
                again = true;
            }
            var names = doc.Features.Where(f => del.Contains(f.Id)).Select(f => $"{f.Id} \"{f.Name}\"").ToList();
            var build = await Apply("Delete", d =>
            {
                var built = store.BuiltCount;
                var removedBuilt = d.Features.Take(built).Count(f => del.Contains(f.Id));
                d.Features.RemoveAll(f => del.Contains(f.Id));
                if (d.Rollback != null) d.Rollback = Math.Max(0, d.Rollback.Value - removedBuilt);
            });
            return $"Deleted {string.Join(", ", names)}.\n{build}";
        }

        public async Task<string> SetRollback(JsonObject a)
        {
            int? index;
            if (a["before"] == null || (JsonUtil.Str(a["before"]) is string bs && bs.Length == 0)) index = null;
            else index = store.IndexOf(refs.Feature(a["before"], "before").Id);
            var rollback = index;
            var build = await Apply("Rollback", d => { d.Rollback = rollback == null || rollback.Value >= d.Features.Count ? null : rollback; }, keepErrors: true);
            return $"{(index == null ? "Rolled to the end" : $"Rollback bar before {doc.Features[index.Value].Id}")}.\n{build}";
        }

        public async Task<string> SetVariables(JsonObject a)
        {
            var vars = doc.Variables.Select(v => v.Clone()).ToList();
            var usedIds = new HashSet<string>(vars.Select(v => v.Id));
            foreach (var n in Args.List(a["delete"]).Select(Args.Str))
            {
                var i = vars.FindIndex(v => v.Name == n);
                if (i < 0) throw new ToolError($"delete: no variable \"{n}\"");
                vars.RemoveAt(i);
            }
            var sets = Args.List(a["set"]);
            for (int i = 0; i < sets.Count; i++)
            {
                var o = sets[i] as JsonObject ?? new JsonObject();
                var name = Args.Str(o["name"]);
                if (!VAR_NAME_RE.IsMatch(name)) throw new ToolError($"set[{i}].name: letters, digits and _ (not starting with a digit)");
                if (Expr.ReservedName(name)) throw new ToolError($"set[{i}].name: {name} is reserved");
                var expr = JsonUtil.Number(o["value"]) is double numVal ? Js.Num(numVal) : Regex.Replace(Args.Str(o["value"]), @"\A=\s*", "");
                if (expr.Length == 0) throw new ToolError($"set[{i}].value: give a number or an expression");
                var cur = vars.FirstOrDefault(v => v.Name == name);
                if (cur != null) cur.Expr = expr;
                else vars.Add(new Variable { Id = Ids.UniqueId("v", usedIds), Name = name, Expr = expr });
            }
            var (values, errors) = Expr.EvaluateVariables(vars.Select(v => (v.Name, v.Expr)).ToList());
            if (errors.Count > 0) throw new ToolError($"variables would have errors: {string.Join("; ", errors.Select(kv => $"{kv.Key}: {kv.Value}"))}. Nothing was changed.");
            var build = await Apply("Edit equations", d => { d.Variables = vars; });
            var list = vars.Select(v =>
            {
                var shown = values.TryGetValue(v.Name, out var val) ? Js.Num(val) : "NaN";
                return $"{v.Name} = {v.Expr}{(shown != v.Expr ? $" (= {shown})" : "")}";
            }).ToList();
            return $"Variables: {(list.Count > 0 ? string.Join(", ", list) : "none")}.\n{build}";
        }

        public async Task<string> SetPart(JsonObject a)
        {
            string? name = null;
            if (a["name"] != null)
            {
                var n = Args.Str(a["name"]);
                if (n.Length == 0) throw new ToolError("name: cannot be empty");
                name = Files.SafeName(n);
            }
            UnitSystem? units = null;
            if (a["units"] != null)
            {
                var un = Args.Str(a["units"]).ToUpperInvariant();
                if (un is not ("MMGS" or "CGS" or "MKS" or "IPS")) throw new ToolError("units: MMGS, CGS, MKS or IPS");
                units = Enum.Parse<UnitSystem>(un);
            }
            int? decimals = null;
            if (a["decimals"] != null)
            {
                var d = Js.Round(Args.NumOf(a["decimals"]));
                if (!(d >= 0 && d <= 8)) throw new ToolError("decimals: 0 to 8");
                decimals = (int)d;
            }
            var hasMaterial = false;
            MaterialRef? material = null;
            if (a.ContainsKey("material"))
            {
                if (a["material"] == null || (JsonUtil.Str(a["material"]) is string emptyCheck && emptyCheck.Length == 0))
                {
                    hasMaterial = true;
                    material = null;
                }
                else if (JsonUtil.Str(a["material"]) is string mraw)
                {
                    var key = Args.Str(a["material"]).ToLowerInvariant();
                    var m = Materials.MATERIALS.FirstOrDefault(x => x.Name.ToLowerInvariant() == key)
                        ?? Materials.MATERIALS.FirstOrDefault(x => x.Name.ToLowerInvariant().Contains(key, StringComparison.Ordinal));
                    if (m == null) throw new ToolError($"material: no preset \"{mraw}\". Presets: {string.Join(", ", Materials.MATERIALS.Select(x => x.Name))}; or give {{name, density}}");
                    hasMaterial = true;
                    material = m.Clone();
                }
                else
                {
                    var o = a["material"] as JsonObject ?? new JsonObject();
                    var density = o.ContainsKey("density") ? Args.NumOf(o["density"]) : double.NaN;
                    if (!(density > 0)) throw new ToolError("material.density: kg/m³, greater than zero");
                    hasMaterial = true;
                    material = new MaterialRef { Name = Args.Str(o["name"]) is { Length: > 0 } nm ? nm : "Custom material", Density = density };
                }
            }
            string? color = null;
            if (a["color"] != null)
            {
                var c = Args.Str(a["color"]);
                if (!COLOR_RE.IsMatch(c)) throw new ToolError("color: #rrggbb");
                color = c.ToLowerInvariant();
            }
            if (name == null && units == null && decimals == null && !hasMaterial && color == null) return "Nothing to change.";
            // Like every change: an open sketch is finished first, so discarding it later cannot undo this too.
            host.PrepareForEdit();
            // As Rename Part: a saved part's file is renamed too, or the next save kept the old file name
            // and the part opened under it again.
            if (name != null && name != doc.Name)
            {
                if (host.Ui != null) await host.Ui.RenamePart(name);
                else store.Change("Rename part", d => d.Name = name);
                changed = true;
            }
            var unlinked = new List<string>();
            if (decimals != null || color != null || hasMaterial || units != null)
            {
                store.Change("Part properties", d =>
                {
                    if (hasMaterial) d.Material = material;
                    if (decimals != null) d.Decimals = decimals.Value;
                    if (color != null) d.Color = color;
                    // Expressions are in display units: convert them so the geometry keeps its size.
                    if (units != null) unlinked = Document.ChangeUnits(d, units.Value);
                });
            }
            changed = true;
            return $"{ins.PartHeader()}{(units != null ? " From now on, lengths in tool arguments and results use the new unit." : "")}{(unlinked.Count > 0 ? $" These equations could not be converted and were replaced by their values: {string.Join(", ", unlinked)}." : "")}";
        }

        // ---------- view ----------

        public async Task<string> SetView(JsonObject a)
        {
            var ui = host.Ui;
            if (ui == null) throw new ToolError("there is no view here");
            await host.Settle();
            var done = new List<string>();
            string? orientation = null;
            if (a["orientation"] != null)
            {
                if (JsonUtil.Str(a["orientation"]) is string ov && VIEWS.Contains(ov)) orientation = ov;
                else throw new ToolError($"orientation: one of {string.Join(", ", VIEWS)}");
            }
            Frame? normalTo = null;
            if (a["normal_to"] != null)
            {
                normalTo = refs.PlaneFrame(refs.Plane(a["normal_to"], "normal_to"));
                if (normalTo is null) throw new ToolError("normal_to: that plane is not available");
            }
            string? style = null;
            if (a["style"] != null)
            {
                if (JsonUtil.Str(a["style"]) is string sv && STYLES.Contains(sv)) style = sv;
                else throw new ToolError($"style: one of {string.Join(", ", STYLES)}");
            }
            var fit = JsonUtil.Bool(a["fit"]) == true;
            ui.SetView(new SetViewOptions { Orientation = orientation, NormalTo = normalTo, Fit = fit, Style = style });
            if (orientation != null) done.Add($"{orientation} view");
            if (normalTo != null) done.Add("normal to the plane");
            if (fit) done.Add("zoomed to fit");
            if (style != null) done.Add($"{style} display");
            if (a["highlight"] != null)
            {
                var entries = Args.List(a["highlight"]);
                var items = new List<SelItem>();
                for (int i = 0; i < entries.Count; i++)
                {
                    var v = entries[i];
                    var s = Args.Str(v);
                    var fi = -1;
                    for (int j = 0; j < host.Faces.Count; j++) if (host.Faces[j].Name == s) { fi = j; break; }
                    if (fi >= 0) { items.Add(SelItem.Face(fi, s)); continue; }
                    var ei = -1;
                    for (int j = 0; j < host.Edges.Count; j++) if (host.Edges[j].Name == s) { ei = j; break; }
                    if (ei >= 0) { items.Add(SelItem.Edge(ei, s)); continue; }
                    var f = refs.Feature(v, $"highlight[{i}]");
                    items.Add(SelItem.Feature(f.Id));
                }
                ui.Select(items);
                done.Add($"highlighted {items.Count} item(s)");
            }
            return done.Count > 0 ? $"View: {string.Join(", ", done)}." : "Nothing to change.";
        }

        public async Task<string> Drawing(JsonObject a)
        {
            var ui = host.Ui;
            if (ui == null) throw new ToolError("drawings need the app's interface");
            await host.Settle();
            var done = new List<string>();
            if (JsonUtil.Bool(a["show"]) == true || ((JsonUtil.Truthy(a["arrange"]) || JsonUtil.Truthy(a["add_views"])) && doc.Drawing == null))
            {
                if (host.Bbox == null && doc.Drawing == null) throw new ToolError("there is no solid to draw yet");
                ui.ShowDrawing(true);
                done.Add("showing the drawing");
            }
            if (JsonUtil.Bool(a["arrange"]) == true)
            {
                // Without a solid nothing is arranged: it was reported as done all the same.
                if (host.Bbox == null) throw new ToolError($"arrange: there is no solid to draw{(done.Count > 0 ? $" (done before that: {string.Join(", ", done)})" : "")}");
                ui.ArrangeDrawing();
                done.Add("standard views arranged");
            }
            foreach (var v in Args.List(a["add_views"]).Select(Args.Str))
            {
                if (!DRAWING_VIEWS.Contains(v)) throw new ToolError($"add_views: unknown view {v}");
                var before = doc.Drawing?.Views.Count ?? 0;
                ui.AddDrawingView(v);
                // Without a solid no view is added: it was reported as added all the same.
                if ((doc.Drawing?.Views.Count ?? 0) == before) throw new ToolError($"add_views: the {v} view could not be added, there is no solid to draw{(done.Count > 0 ? $" (done before that: {string.Join(", ", done)})" : "")}");
                done.Add($"added {v} view");
            }
            var patchKeys = new List<string>();
            string? sheet = null;
            bool? landscape = null;
            double? scale = null;
            string? title = null, drawnBy = null, notes = null;
            if (a["sheet"] != null)
            {
                var sh = Args.Str(a["sheet"]);
                if (!Model.SheetSizes.All.Contains(sh)) throw new ToolError("sheet: A4, A3, A2, A1, Letter, Tabloid, ANSI C or ANSI D");
                patchKeys.Add("sheet");
                sheet = sh;
            }
            if (JsonUtil.Bool(a["landscape"]) is bool land) { patchKeys.Add("landscape"); landscape = land; }
            if (a["scale"] != null)
            {
                var s = Args.NumOf(a["scale"]);
                if (!(s > 0 && s <= 100)) throw new ToolError("scale: a positive ratio such as 0.5 for 1:2");
                patchKeys.Add("scale");
                scale = s;
            }
            if (a["title"] != null) { patchKeys.Add("title"); title = Args.Str(a["title"]); }
            if (a["drawn_by"] != null) { patchKeys.Add("drawnBy"); drawnBy = Args.Str(a["drawn_by"]); }
            if (a["notes"] != null) { patchKeys.Add("notes"); notes = JsonUtil.Str(a["notes"]) is string ns ? ns : Args.Str(a["notes"]); }
            if (patchKeys.Count > 0)
            {
                if (doc.Drawing == null) throw new ToolError("there is no drawing yet; set show: true first");
                host.PrepareForEdit();
                store.Change("Edit drawing", d =>
                {
                    if (d.Drawing == null) return;
                    var old = d.Drawing.Scale;
                    if (sheet != null) d.Drawing.Sheet = sheet;
                    if (landscape is bool landValue) d.Drawing.Landscape = landValue;
                    if (scale is double scaleValue) d.Drawing.Scale = scaleValue;
                    if (title != null) d.Drawing.Title = title;
                    if (drawnBy != null) d.Drawing.DrawnBy = drawnBy;
                    if (notes != null) d.Drawing.Notes = notes;
                    // As the drawing panel does: views stay on a smaller or turned sheet, and apart at a larger scale.
                    ui.FitDrawingViews(d.Drawing, old);
                });
                changed = true;
                done.Add($"set {string.Join(", ", patchKeys)}");
            }
            if (JsonUtil.Bool(a["show"]) == false) { ui.ShowDrawing(false); done.Add("back to the model"); }
            var drawingDoc = doc.Drawing;
            if (drawingDoc != null) done.Add($"sheet {drawingDoc.Sheet} {(drawingDoc.Landscape ? "landscape" : "portrait")}, scale {Units.Num(drawingDoc.Scale, 4)}, views {(drawingDoc.Views.Count > 0 ? string.Join(", ", drawingDoc.Views.Select(v => v.Kind)) : "none")}");
            changed = true;
            return $"Drawing: {(done.Count > 0 ? string.Join("; ", done) : "no change")}.";
        }

        public string RunCommand(JsonObject a)
        {
            var ui = host.Ui;
            if (ui == null) throw new ToolError("commands need the app's interface");
            var key = Args.Str(a["command"]);
            string? id = null;
            foreach (var (k, mapId) in COMMANDS)
            {
                if (k == key) { id = mapId; break; }
            }
            if (id == null) throw new ToolError($"command: one of {string.Join(", ", COMMANDS.Select(c => c.Key))}");
            if (!ui.RunCommand(id)) throw new ToolError($"{RawText(a["command"])} is not available right now{(id.StartsWith("drawing:") ? " (show the drawing first)" : id.StartsWith("export") ? " (there is no solid)" : "")}");
            return $"Started {RawText(a["command"])}. Any dialog it opens is for the user.";
        }
    }
}
