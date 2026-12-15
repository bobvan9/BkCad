// Ported from reference/everything/src/parametric/src/app/examples.ts (AGPL-3.0-only).
// Built-in example parts shown on the start screen.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.App;

public sealed class Example
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public Func<PartDocument> Make { get; init; } = null!;
}

public static class Examples
{
    private static List<SkEntity> Poly(string prefix, (double X, double Y)[] pts)
    {
        var ents = new List<SkEntity>();
        for (var i = 0; i < pts.Length; i++) ents.Add(new SkPoint { Id = $"{prefix}p{i}", X = pts[i].X, Y = pts[i].Y });
        for (var i = 0; i < pts.Length; i++) ents.Add(new SkLine { Id = $"{prefix}l{i}", A = $"{prefix}p{i}", B = $"{prefix}p{(i + 1) % pts.Length}" });
        return ents;
    }

    private static SkConstraint Dim(string id, string type, string[] refs, double value, (double X, double Y) at, string name)
        => new() { Id = id, Type = type, Refs = refs.ToList(), Value = value, At = new Vec2(at.X, at.Y), Name = name };

    /// <summary>L-shaped bracket with two holes and a fillet in the inside corner.</summary>
    public static PartDocument BracketExample()
    {
        var doc = Document.NewDocument("Mounting Bracket");
        var s1 = new SketchFeature
        {
            Id = "s1", Name = "Sketch1", Plane = PlaneRef.OfBase(BasePlane.front),
            Entities = Poly("b", new[] { (0.0, 0.0), (60.0, 0.0), (60.0, 8.0), (8.0, 8.0), (8.0, 40.0), (0.0, 40.0) }),
            Constraints = new()
            {
                new SkConstraint { Id = "r1", Type = "coincident", Refs = new() { "bp0", "O" } },
                new SkConstraint { Id = "r2", Type = "horizontal", Refs = new() { "bl0" } },
                new SkConstraint { Id = "r3", Type = "horizontal", Refs = new() { "bl2" } },
                new SkConstraint { Id = "r4", Type = "horizontal", Refs = new() { "bl4" } },
                new SkConstraint { Id = "r5", Type = "vertical", Refs = new() { "bl1" } },
                new SkConstraint { Id = "r6", Type = "vertical", Refs = new() { "bl3" } },
                new SkConstraint { Id = "r7", Type = "vertical", Refs = new() { "bl5" } },
                Dim("d1", "distance", new[] { "bl0" }, 60, (30, -10), "D1"),
                Dim("d2", "distance", new[] { "bl5" }, 40, (-10, 20), "D2"),
                Dim("d3", "distance", new[] { "bl1" }, 8, (70, 4), "D3"),
                Dim("d4", "distance", new[] { "bl4" }, 8, (4, 50), "D4"),
            },
        };
        Feature e1 = new ExtrudeFeature
        {
            Id = "f1", Name = "Extrude1", Sketch = "s1", Cut = false, End = "blind", Depth = 30, Flip = false,
            Dir2 = null, Draft = 0, DraftOutward = false, Thin = null,
        };
        var topFace = new FaceRef
        {
            Name = "f1:side:bl2",
            Sig = new FaceSig { Type = "plane", C = new Vec3(34, 8, 15), N = new Vec3(0, 1, 0), Area = 52 * 30 },
        };
        var s2 = new SketchFeature
        {
            Id = "s2", Name = "Sketch2", Plane = PlaneRef.OfFace(topFace),
            Entities = new()
            {
                new SkPoint { Id = "h1", X = 24, Y = -15 },
                new SkPoint { Id = "h2", X = 48, Y = -15 },
            },
            Constraints = new(),
        };
        Feature hole = new HoleFeature
        {
            Id = "f2", Name = "Hole1", Sketch = "s2", Kind = "counterbore", Diameter = 6, End = "throughAll", Depth = 12,
            CbDiameter = 11, CbDepth = 3, CsDiameter = 12, CsAngle = 90, Flip = false,
        };
        Feature fillet = new FilletFeature
        {
            Id = "f3", Name = "Fillet1", Faces = new(), Radius = 4,
            Edges = new()
            {
                new EdgeRef { Name = "f1:side:bl2|f1:side:bl3", Sig = new EdgeSig { Type = "line", M = new Vec3(8, 8, 15), Len = 30 } },
            },
        };
        doc.Features = new List<Feature> { s1, e1, s2, hole, fillet };
        doc.NextId = 10;
        doc.Material = new MaterialRef { Name = "Aluminum 6061", Density = 2700 };
        return doc;
    }

    /// <summary>Revolved flange with a circular pattern of bolt holes.</summary>
    public static PartDocument FlangeExample()
    {
        var doc = Document.NewDocument("Pipe Flange");
        var s1 = new SketchFeature
        {
            Id = "s1", Name = "Sketch1", Plane = PlaneRef.OfBase(BasePlane.front),
        };
        s1.Entities.AddRange(Poly("f", new[] { (12.0, 0.0), (45.0, 0.0), (45.0, 8.0), (22.0, 8.0), (22.0, 26.0), (12.0, 26.0) }));
        s1.Entities.Add(new SkPoint { Id = "a1", X = 0, Y = 0 });
        s1.Entities.Add(new SkPoint { Id = "a2", X = 0, Y = 30 });
        s1.Entities.Add(new SkLine { Id = "axis", A = "a1", B = "a2", Construction = true });
        s1.Constraints = new()
        {
            new SkConstraint { Id = "r1", Type = "coincident", Refs = new() { "a1", "O" } },
            new SkConstraint { Id = "r2", Type = "vertical", Refs = new() { "axis" } },
            new SkConstraint { Id = "r3", Type = "horizontal", Refs = new() { "fl0" } },
            new SkConstraint { Id = "r4", Type = "horizontal", Refs = new() { "fl2" } },
            new SkConstraint { Id = "r5", Type = "horizontal", Refs = new() { "fl4" } },
            new SkConstraint { Id = "r6", Type = "vertical", Refs = new() { "fl1" } },
            new SkConstraint { Id = "r7", Type = "vertical", Refs = new() { "fl3" } },
            new SkConstraint { Id = "r8", Type = "vertical", Refs = new() { "fl5" } },
            new SkConstraint { Id = "r9", Type = "coincident", Refs = new() { "fp0", "O" } },
            Dim("d1", "hdistance", new[] { "a1", "fp0" }, 12, (6, -8), "D1"),
            Dim("d2", "hdistance", new[] { "a1", "fp1" }, 45, (22, -16), "D2"),
            Dim("d3", "distance", new[] { "fl1" }, 8, (55, 4), "D3"),
            Dim("d4", "hdistance", new[] { "a1", "fp3" }, 22, (11, 36), "D4"),
            Dim("d5", "vdistance", new[] { "fp0", "fp5" }, 26, (4, 13), "D5"),
            Dim("d6", "distance", new[] { "axis" }, 30, (-8, 15), "D6"),
        };
        // The "coincident fp0 with origin" relation above would pull the profile onto
        // the axis; the inner radius comes from D1 instead.
        s1.Constraints.RemoveAll(c => c.Id == "r9");
        s1.Constraints.Add(new SkConstraint { Id = "r10", Type = "horizontal", Refs = new() { "a1", "fp0" } });
        Feature rev = new RevolveFeature
        {
            Id = "f1", Name = "Revolve1", Sketch = "s1", Cut = false, Axis = null, End = "blind", Angle = 360, Flip = false, Thin = null,
        };
        var face = new FaceRef
        {
            Name = "f1:side:fl2",
            Sig = new FaceSig { Type = "plane", C = new Vec3(0, 8, 0), N = new Vec3(0, 1, 0), Area = Math.PI * (45 * 45 - 22 * 22) },
        };
        var s2 = new SketchFeature
        {
            Id = "s2", Name = "Sketch2", Plane = PlaneRef.OfFace(face),
            Entities = new() { new SkPoint { Id = "h1", X = 34, Y = 0 } },
            Constraints = new(),
        };
        Feature hole = new HoleFeature
        {
            Id = "f2", Name = "Hole1", Sketch = "s2", Kind = "simple", Diameter = 7, End = "throughAll", Depth = 10,
            CbDiameter = 12, CbDepth = 3, CsDiameter = 12, CsAngle = 90, Flip = false,
        };
        Feature pattern = new CircularPatternFeature
        {
            Id = "f3", Name = "Circular Pattern1", Seeds = new() { "f2" }, Axis = AxisRef.OfBase("y"), Angle = 360, Count = 6, Equal = true, Flip = false,
        };
        Feature chamfer = new ChamferFeature
        {
            Id = "f4", Name = "Chamfer1", Faces = new(), Mode = "distance", Distance = 1.5, Distance2 = 1.5, Angle = 45, Flip = false,
            Edges = new()
            {
                new EdgeRef { Name = "f1:side:fl1|f1:side:fl2", Sig = new EdgeSig { Type = "circle", M = new Vec3(-45, 8, 0), Len = 2 * Math.PI * 45 } },
            },
        };
        doc.Features = new List<Feature> { s1, rev, s2, hole, pattern, chamfer };
        doc.NextId = 10;
        doc.Material = new MaterialRef { Name = "Stainless Steel (304)", Density = 8000 };
        doc.Color = "#8e9aa8";
        return doc;
    }

    public static readonly Example[] EXAMPLES =
    {
        new() { Id = "bracket", Name = "Mounting Bracket", Description = "Extrude, counterbored holes and a fillet", Make = BracketExample },
        new() { Id = "flange", Name = "Pipe Flange", Description = "Revolve, hole, circular pattern and chamfer", Make = FlangeExample },
    };
}
