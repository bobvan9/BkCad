// Ported from reference/everything/src/parametric/tests/fea-solver.test.ts (AGPL-3.0-only).
// Accuracy of the static stress analysis against closed-form results, on
// parts built and triangulated by the real kernel and meshed with 10-node
// tetrahedra: a cantilever (Euler-Bernoulli deflection and bending stress),
// a bar in tension (F/A, FL/AE), a plate with a hole (stress concentration),
// equilibrium of reactions and loads, gravity, and an under-constrained study.

using BkCad.Parametric.Fea;
using ModelFea = BkCad.Parametric.Model.Fea;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class FeaSolverTests
{
    private const double STEEL_E = 200000, STEEL_NU = 0.3, STEEL_DENSITY = 7.85e-9;

    private static StaticInput Steel(List<FixtureInput> fixtures, List<LoadInput> loads)
        => new() { E = STEEL_E, Nu = STEEL_NU, Density = STEEL_DENSITY, Fixtures = fixtures, Loads = loads };

    private static List<int> One(int i) => new() { i };
    private static FixtureInput Fixed(params int[] faces) => new() { Kind = "fixed", Faces = faces.ToList() };
    private static FixtureInput Roller(params int[] faces) => new() { Kind = "roller", Faces = faces.ToList() };
    private static FixtureInput Hinge(List<int> faces, AxisInfo axis) => new() { Kind = "hinge", Faces = faces, Axis = axis };
    private static LoadInput Force(List<int> faces, double total, Vec3? dir) => new() { Kind = "force", Faces = faces, Total = total, Dir = dir };
    private static LoadInput Pressure(List<int> faces, double value) => new() { Kind = "pressure", Faces = faces, Value = value };
    private static LoadInput Gravity(Vec3 accel) => new() { Kind = "gravity", Accel = accel };

    private static (TetMesh Mesh, List<FaceInfo> Faces) MeshOf(List<Feature> features, double size)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest { Features = features, UpTo = features.Count, Blobs = new(), Quality = 1 });
        Assert.All(res.Status, s => Assert.True(s.Ok, s.Id + ": " + s.Error));
        var surf = new SurfaceIndex(b.FeaSurface(size / 50));
        return (Mesher.MeshSolid(surf, new MeshOptions { Size = size }), res.Faces);
    }

    /// <summary>Index of the planar face whose outward normal is n and centre has coordinate k equal to v.</summary>
    private static int Planar(List<FaceInfo> faces, Vec3 n, int? k = null, double? v = null)
    {
        var i = faces.FindIndex(f => f.Type == "plane" && f.Normal is { } nv
            && Math.Abs(nv.X - n.X) + Math.Abs(nv.Y - n.Y) + Math.Abs(nv.Z - n.Z) < 1e-6
            && (k is null || Math.Abs(f.Center[k.Value] - v!.Value) < 1e-6));
        Assert.True(i >= 0, "no planar face with normal (" + n.X + ", " + n.Y + ", " + n.Z + ")");
        return i;
    }

    /// <summary>Value of a nodal field at the node nearest to p.</summary>
    private static double At(double[] nodes, double[] field, double[] p, int stride = 1, int comp = 0)
    {
        var best = 0;
        var bd = double.PositiveInfinity;
        for (var v = 0; v < nodes.Length / 3; v++)
        {
            var dx = nodes[v * 3] - p[0];
            var dy = nodes[v * 3 + 1] - p[1];
            var dz = nodes[v * 3 + 2] - p[2];
            var d = dx * dx + dy * dy + dz * dz;
            if (d < bd) { bd = d; best = v; }
        }
        return field[best * stride + comp];
    }

    private static double Norm3(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);

    [Fact]
    public void CantileverTipDeflectionAndBendingStress()
    {
        // 200 long (x), 20 deep (y), 10 wide (z); fixed at x = 0, 500 N down at the free end.
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 200, 20)), H.Extrude("f1", "s1", 10) }, 2.5);
        var fixedFace = Planar(faces, new Vec3(-1, 0, 0));
        var tip = Planar(faces, new Vec3(1, 0, 0));
        const double F = 500, L = 200;
        var I = (10 * Math.Pow(20, 3)) / 12;
        var r = StaticSolver.SolveStatic(mesh, Steel(new() { Fixed(fixedFace) }, new() { Force(One(tip), F, new Vec3(0, -1, 0)) }));
        var theory = (F * Math.Pow(L, 3)) / (3 * STEEL_E * I);
        var tipDy = At(mesh.Nodes, r.U, new[] { 200.0, 10, 5 }, 3, 1);
        Assert.True(-tipDy / theory > 0.99);
        Assert.True(-tipDy / theory < 1.03);
        // Bending stress at mid span on the top and bottom fibres: M c / I.
        var sigma = (F * (L / 2) * 10) / I;
        var top = At(mesh.Nodes, r.Stress, new[] { 100.0, 20, 5 }, 6, 0);
        var bottom = At(mesh.Nodes, r.Stress, new[] { 100.0, 0, 5 }, 6, 0);
        H.CloseTo(1, top / sigma, 1);
        H.CloseTo(1, -bottom / sigma, 1);
        // Equilibrium: the reaction balances the load.
        Assert.True(Norm3(r.Reactions[0].X + r.Applied.X, r.Reactions[0].Y + r.Applied.Y, r.Reactions[0].Z + r.Applied.Z) < 1e-5 * F);
        H.CloseTo(-F, r.Applied.Y, 6);
    }

    [Fact]
    public void BarInTensionUniformStressAndElongation()
    {
        // 100 x 10 x 10, held by rollers on three faces (free to contract sideways).
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 100, 10)), H.Extrude("f1", "s1", 10) }, 2.5);
        const double F = 1000, A = 100, L = 100;
        var fixtures = new List<FixtureInput>
        {
            Roller(Planar(faces, new Vec3(-1, 0, 0))), Roller(Planar(faces, new Vec3(0, -1, 0))), Roller(Planar(faces, new Vec3(0, 0, -1))),
        };
        // A normal force presses on the face: flipped (pulling) here by a negative value.
        var r = StaticSolver.SolveStatic(mesh, Steel(fixtures, new() { Force(One(Planar(faces, new Vec3(1, 0, 0))), -F, null) }));
        var ux = At(mesh.Nodes, r.U, new[] { 100.0, 5, 5 }, 3, 0);
        H.CloseTo(1, ux / ((F * L) / (A * STEEL_E)), 2);
        var lo = double.PositiveInfinity;
        var hi = double.NegativeInfinity;
        for (var v = 0; v < mesh.Nodes.Length / 3; v++)
        {
            lo = Math.Min(lo, r.Stress[v * 6]);
            hi = Math.Max(hi, r.Stress[v * 6]);
        }
        Assert.True(Math.Abs(lo / (F / A) - 1) < 0.01);
        Assert.True(Math.Abs(hi / (F / A) - 1) < 0.01);
        var total = new Vec3();
        foreach (var x in r.Reactions) total = new Vec3(total.X + x.X, total.Y + x.Y, total.Z + x.Z);
        H.CloseTo(-F, total.X, 3);
    }

    [Fact]
    public void OneRollerOnThreeFacesHoldsTheNodesOnTheirSharedEdgesNormalToEachFace()
    {
        // A block pressed on top, on rollers on the bottom, back and left faces (picked together): uniform 1 MPa.
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 100, 20)), H.Extrude("f1", "s1", 10) }, 3);
        var r = StaticSolver.SolveStatic(mesh, Steel(
            new() { Roller(Planar(faces, new Vec3(0, -1, 0)), Planar(faces, new Vec3(0, 0, -1)), Planar(faces, new Vec3(-1, 0, 0))) },
            new() { Pressure(One(Planar(faces, new Vec3(0, 1, 0))), 1) }));
        Assert.Empty(r.Warnings);
        for (var v = 0; v < r.VonMises.Length; v++) Assert.True(Math.Abs(r.VonMises[v] - 1) < 1e-6);
        H.CloseTo(100 * 10, r.Reactions[0].Y, 6);
    }

    [Fact]
    public void ANodeHeldByTwoFixturesSplitsItsReactionBetweenThemByDirection()
    {
        // A roller under a bar fixed at its end: the roller can only push along Y, even at the nodes it shares with the fixed face.
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 100, 20)), H.Extrude("f1", "s1", 10) }, 3);
        var r = StaticSolver.SolveStatic(mesh, Steel(
            new() { Roller(Planar(faces, new Vec3(0, -1, 0))), Fixed(Planar(faces, new Vec3(-1, 0, 0))) },
            new() { Force(One(Planar(faces, new Vec3(1, 0, 0))), 100, new Vec3(1, 0, 0)) }));
        Assert.True(Math.Abs(r.Reactions[0].X) < 1e-6);
        Assert.True(Math.Abs(r.Reactions[0].Z) < 1e-6);
        H.CloseTo(-100, r.Reactions[1].X, 6);
        H.CloseTo(0, r.Reactions[0].Y + r.Reactions[1].Y, 6);
        // Two fixtures on the same face (and a third on one of the same faces) share what they hold equally.
        var end = Planar(faces, new Vec3(-1, 0, 0));
        var tip = Planar(faces, new Vec3(1, 0, 0));
        var load = Force(One(tip), 300, new Vec3(0, -1, 0));
        var two = StaticSolver.SolveStatic(mesh, Steel(new() { Fixed(end), Fixed(end), Fixed(end) }, new() { load }));
        foreach (var x in two.Reactions) H.CloseTo(100, x.Y, 4);
    }

    [Fact]
    public void ARollerOnAFlatFaceLeavesExactlyItsThreeMotionsFreeEvenBesideASharpCorner()
    {
        // A wedge with a 37 degree edge: the mesher leaves a few triangles there across two faces.
        var (mesh, faces) = MeshOf(new List<Feature>
        {
            H.Sketch("s1", H.Polygon(new[] { (0.0, 0.0), (40.0, 0.0), (0.0, 30.0) })), H.Extrude("f1", "s1", 10),
        }, 3);
        for (var i = 0; i < faces.Count; i++)
            Assert.True(StaticSolver.RigidMotions(mesh, StaticSolver.ConstraintsOf(mesh, new() { Roller(i) })).Count == 3, faces[i].Name);
        // On rollers under it (y = 0) and behind it (z = 0) it slides along X: pushing it that way is unstable.
        var err = Assert.Throws<StudyError>(() => StaticSolver.SolveStatic(mesh, Steel(
            new() { Roller(Planar(faces, new Vec3(0, -1, 0))), Roller(Planar(faces, new Vec3(0, 0, -1))) },
            new() { Force(One(Planar(faces, new Vec3(-1, 0, 0))), 100, new Vec3(1, 0, 0)) })));
        Assert.Matches("free to move along X", err.Message);
    }

    [Fact]
    public void ARollerAroundAShaftLeavesItFreeToSlideAlongAndTurnAboutItsAxis()
    {
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Circle(5, 3, 10)), H.Extrude("f1", "s1", 50) }, 3);
        var side = faces.FindIndex(f => f.Type == "cylinder");
        var end = Planar(faces, new Vec3(0, 0, 1));
        Assert.Equal(new[] { "free to move along Z", "free to turn about Z" }, StaticSolver.RigidMotions(mesh, StaticSolver.ConstraintsOf(mesh, new() { Roller(side) })));
        // Pushed along its axis it is unstable (the facets' normals no longer hold it).
        var err = Assert.Throws<StudyError>(() => StaticSolver.SolveStatic(mesh, Steel(
            new() { Roller(side) }, new() { Force(One(end), 100, new Vec3(0, 0, 1)) })));
        Assert.Matches("free to move along Z, free to turn about Z, and the loads would move it", err.Message);
        // Pushed across it, the roller carries the load, and only across.
        var r = StaticSolver.SolveStatic(mesh, Steel(new() { Roller(side) }, new() { Force(One(end), 100, new Vec3(1, 0, 0)) }));
        H.CloseTo(-100, r.Reactions[0].X, 2);
        Assert.True(Math.Abs(r.Reactions[0].Z) < 1e-2);
    }

    [Fact]
    public void ResultFieldsOfABarInTension()
    {
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 100, 10)), H.Extrude("f1", "s1", 10) }, 2.5);
        const double F = 1000, sigma = F / 100;
        var input = Steel(
            new() { Roller(Planar(faces, new Vec3(-1, 0, 0))), Roller(Planar(faces, new Vec3(0, -1, 0))), Roller(Planar(faces, new Vec3(0, 0, -1))) },
            new() { Force(One(Planar(faces, new Vec3(1, 0, 0))), F, new Vec3(1, 0, 0)) });
        var r = StaticSolver.SolveStatic(mesh, input);
        var view = Results.MeshView(mesh);
        var sol = Results.SolutionOf(mesh, view.Map, r, input);
        void Near(FieldName field, double want, double tol)
        {
            foreach (var v in Results.FieldValues(sol, field, 250)) Assert.True(Math.Abs(v - want) < tol, field + ": " + v + " vs " + want);
        }
        Near(FieldName.vonMises, sigma, 1e-4);
        Near(FieldName.p1, sigma, 1e-4);
        Near(FieldName.p2, 0, 1e-4);
        Near(FieldName.p3, 0, 1e-4);
        // Von Mises equivalent strain of uniaxial stress: 2 (1 + nu) sigma / (3 E).
        Near(FieldName.strain, (2 * (1 + STEEL_NU) * sigma) / (3 * STEEL_E), 1e-9);
        Near(FieldName.fos, 250 / sigma, 1e-3);
        // Displacements: ux = sigma x / E, uy and uz the Poisson contraction from the rollers' planes.
        var ux = Results.FieldValues(sol, FieldName.ux, 250);
        var uy = Results.FieldValues(sol, FieldName.uy, 250);
        var d = Results.FieldValues(sol, FieldName.disp, 250);
        for (var i = 0; i < view.Info.Nodes.Length / 3; i++)
        {
            var x = view.Info.Nodes[i * 3];
            var y = view.Info.Nodes[i * 3 + 1];
            H.CloseTo((sigma * x) / STEEL_E, ux[i], 7);
            H.CloseTo((-STEEL_NU * sigma * y) / STEEL_E, uy[i], 7);
            Assert.True(d[i] >= Math.Abs(ux[i]) - 1e-12);
        }
        H.CloseTo(Norm3(sigma * 100, STEEL_NU * sigma * 10, STEEL_NU * sigma * 10) / STEEL_E, sol.Summary.MaxDisplacement.Value, 7);
        H.CloseTo(sigma, sol.Summary.MaxVonMises.Value, 3);
    }

    [Fact]
    public void ARollerOnAConeGivenTheConeLeavesItFreeToTurnAboutItsAxis()
    {
        // A frustum (radius 30 at the base, 15 at the top, 40 high) about Y, on a roller on its conical face.
        var b = new ModelBuilder();
        var feats = new List<Feature>
        {
            H.Sketch("s1", H.Polygon(new[] { (0.0, 0.0), (30.0, 0.0), (15.0, 40.0), (0.0, 40.0) })),
            H.Revolve("f1", "s1", 360, f => f.Axis = AxisRef.OfBase("y")),
        };
        var res = b.Build(new BuildRequest { Features = feats, UpTo = feats.Count, Blobs = new(), Quality = 1 });
        Assert.All(res.Status, s => Assert.True(s.Ok, s.Id + ": " + s.Error));
        var fs = b.FeaSurface(0.04);
        var mesh = Mesher.MeshSolid(new SurfaceIndex(fs), new MeshOptions { Size = 3 });
        var cone = res.Faces.FindIndex(f => f.Type == "cone");
        var desc = fs.Surfaces[cone]!;
        Assert.Equal("revolution", desc.Kind);
        Assert.False(desc.Cylinder);
        H.CloseTo(1, Math.Abs(desc.Kind == "revolution" ? desc.D.Y : 0), 9);
        var roller = new FixtureInput { Kind = "roller", Faces = One(cone), Surfaces = new FeaFaceSurface?[] { desc } };
        Assert.Equal(new[] { "free to turn about Y" }, StaticSolver.RigidMotions(mesh, StaticSolver.ConstraintsOf(mesh, new() { roller })));
        // Pressed into its seat it is solved, the turn held by weak springs; a twist would be unstable.
        var r = StaticSolver.SolveStatic(mesh, Steel(new() { roller }, new() { Pressure(One(Planar(res.Faces, new Vec3(0, 1, 0))), 1) }));
        Assert.Matches("free to turn about Y", string.Join(" ", r.Warnings));
        H.CloseTo(1, r.Reactions[0].Y / (Math.PI * 15 * 15), 2);
    }

    [Fact]
    public void PlateWithAHoleInTensionStressConcentrationAbout3()
    {
        // 120 x 60 x 4 plate with a 10 mm hole (d / W = 1/6); Peterson: Kt (gross) about 3.1.
        var ents = H.Rect(-60, -30, 60, 30);
        ents.AddRange(H.Circle(0, 0, 5));
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", ents), H.Extrude("f1", "s1", 4) }, 2.5);
        const double sNom = 10;
        var input = Steel(
            new() { Roller(Planar(faces, new Vec3(-1, 0, 0))), Roller(Planar(faces, new Vec3(0, 0, -1))), Roller(Planar(faces, new Vec3(0, -1, 0))) },
            new() { Pressure(One(Planar(faces, new Vec3(1, 0, 0))), -sNom) });
        // Symmetry would need a roller at y = 0; a roller on the bottom edge face holds y instead (it carries no load in x).
        var r = StaticSolver.SolveStatic(mesh, input);
        var peak = 0.0;
        for (var v = 0; v < mesh.Nodes.Length / 3; v++)
            if (Math.Sqrt(mesh.Nodes[v * 3] * mesh.Nodes[v * 3] + mesh.Nodes[v * 3 + 1] * mesh.Nodes[v * 3 + 1]) < 5.5) peak = Math.Max(peak, r.Stress[v * 6]);
        Assert.True(peak / sNom > 2.7);
        Assert.True(peak / sNom < 3.4);
    }

    [Fact]
    public void GravityTheReactionsCarryTheWeight()
    {
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 100, 20)), H.Extrude("f1", "s1", 10) }, 3);
        const double g = 9810;
        var r = StaticSolver.SolveStatic(mesh, Steel(new() { Fixed(Planar(faces, new Vec3(-1, 0, 0))) }, new() { Gravity(new Vec3(0, -g, 0)) }));
        var weight = STEEL_DENSITY * 100 * 20 * 10 * g;
        H.CloseTo(1, r.Applied.Y / -weight, 6);
        H.CloseTo(1, r.Reactions[0].Y / weight, 6);
    }

    [Fact]
    public void ExplainsAnUnderConstrainedStudy()
    {
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 100, 20)), H.Extrude("f1", "s1", 10) }, 4);
        var load = Force(One(Planar(faces, new Vec3(1, 0, 0))), 100, new Vec3(0, -1, 0));
        Assert.Throws<StudyError>(() => StaticSolver.SolveStatic(mesh, Steel(new(), new() { load })));
        // A roller on one face leaves the part free to slide and turn in its plane.
        var err = Assert.Throws<StudyError>(() => StaticSolver.SolveStatic(mesh, Steel(new() { Roller(Planar(faces, new Vec3(-1, 0, 0))) }, new() { load })));
        Assert.Matches("free to move along Y", err.Message);
        Assert.Matches("free to move along Z", err.Message);
        Assert.Matches("free to turn about X", err.Message);
    }

    // A link 100 x 20 x 5 with two 8 mm holes 80 apart, pinned (fixed hinge) at the first.
    private static (TetMesh Mesh, List<FaceInfo> Faces) Link()
    {
        var ents = H.Rect(0, 0, 100, 20);
        ents.AddRange(H.Circle(10, 10, 4));
        ents.AddRange(H.Circle(90, 10, 4));
        return MeshOf(new List<Feature> { H.Sketch("s1", ents), H.Extrude("f1", "s1", 5) }, 1.5);
    }

    private static List<int> Holes(List<FaceInfo> faces, double x)
        => faces.Select((f, i) => (f, i)).Where(t => t.f.Type == "cylinder" && Math.Abs(t.f.Center.X - x) < 1e-6).Select(t => t.i).ToList();

    [Fact]
    public void FixedHingeCarriesAPullAlongTheLink()
    {
        var (mesh, faces) = Link();
        var pin = Holes(faces, 10);
        var end = Holes(faces, 90);
        Assert.True(pin.Count > 0);
        var cyl = faces[pin[0]];
        const double F = 2000;
        var r = StaticSolver.SolveStatic(mesh, Steel(new() { Hinge(pin, cyl.Axis!) }, new() { Force(end, F, new Vec3(1, 0, 0)) }));
        H.CloseTo(-F, r.Reactions[0].X, 2);
        Assert.True(Math.Abs(r.Reactions[0].Y) < 1e-3 * F);
        Assert.True(Norm3(r.Reactions[0].X + r.Applied.X, r.Reactions[0].Y + r.Applied.Y, r.Reactions[0].Z + r.Applied.Z) < 1e-5 * F);
        Assert.Matches("free to turn about Z", string.Join(" ", r.Warnings));
        // The link stretches: the far hole moves along +X, the sides of the link between the holes carry about F / (20 x 5) near the holes' middle.
        var ux = At(mesh.Nodes, r.U, new[] { 90.0, 2, 2.5 }, 3, 0);
        Assert.True(ux > 0);
        var sx = At(mesh.Nodes, r.Stress, new[] { 50.0, 10, 2.5 }, 6, 0);
        H.CloseTo(1, sx / (F / (20 * 5)), 1);
    }

    [Fact]
    public void FixedHingeReportsALoadAcrossTheLinkAsUnstable()
    {
        var (mesh, faces) = Link();
        var pin = Holes(faces, 10);
        var end = Holes(faces, 90);
        var err = Assert.Throws<StudyError>(() => StaticSolver.SolveStatic(mesh, Steel(
            new() { Hinge(pin, faces[pin[0]].Axis!) }, new() { Force(end, 100, new Vec3(0, 1, 0)) })));
        Assert.Matches("unstable", err.Message);
        Assert.Matches("free to turn about Z", err.Message);
        // A second pin at the other hole holds it: the load goes into the pins.
        var topFace = faces.FindIndex(f => f.Type == "plane" && f.Normal is { } n && n.Y == 1);
        var r = StaticSolver.SolveStatic(mesh, Steel(
            new() { Hinge(pin, faces[pin[0]].Axis!), Hinge(end, faces[end[0]].Axis!) },
            new() { Force(One(topFace), 100, new Vec3(0, -1, 0)) }));
        Assert.Empty(r.Warnings);
        var total = r.Reactions.Sum(x => x.Y);
        H.CloseTo(100, total, 4);
    }

    private sealed class Rnd
    {
        private long seed = 7;
        public double Next() => ((seed = (seed * 16807) % 2147483647) / 2147483647.0) * 2 - 1;
    }

    /// <summary>A symmetric block matrix with a random pattern (and its dense form).</summary>
    private static (BlockMatrix A, double[] D) RandomSymmetric(int n, int b, Rnd rnd)
    {
        var N = n * b;
        var D = new double[N * N];
        var pattern = new List<long>();
        var has = new HashSet<long>();
        void Add(long key) { if (has.Add(key)) pattern.Add(key); }
        for (var i = 0; i < n; i++)
        {
            Add((long)i * n + i);
            for (var t = 0; t < 3; t++)
            {
                var j = (int)(Math.Floor(((rnd.Next() + 1) / 2) * n) % n);
                Add((long)i * n + j);
                Add((long)j * n + i);
            }
        }
        foreach (var key in pattern)
        {
            var i = (int)(key / n);
            var j = (int)(key % n);
            if (j < i) continue;
            for (var r = 0; r < b; r++)
            {
                for (var c = 0; c < b; c++)
                {
                    var v = i == j && r == c ? 10 + rnd.Next() : rnd.Next();
                    D[(i * b + r) * N + j * b + c] = v;
                    D[(j * b + c) * N + i * b + r] = v;
                }
            }
        }
        var rowPtr = new int[n + 1];
        var cols = new List<int>();
        var vals = new List<double>();
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                if (!has.Contains((long)i * n + j)) continue;
                cols.Add(j);
                for (var r = 0; r < b; r++)
                    for (var c = 0; c < b; c++)
                        vals.Add(D[(i * b + r) * N + j * b + c]);
            }
            rowPtr[i + 1] = cols.Count;
        }
        return (new BlockMatrix { N = n, B = b, RowPtr = rowPtr, Col = cols.ToArray(), Val = vals.ToArray() }, D);
    }

    public static IEnumerable<object[]> BlockSizes() { yield return new object[] { 3 }; yield return new object[] { 6 }; }

    [Theory]
    [MemberData(nameof(BlockSizes))]
    public void CoarseMatrixAndProductsWithBlocksMatchDenseArithmetic(int b)
    {
        var rnd = new Rnd();
        const int n = 40, m = 9, c = 6;
        var (A, D) = RandomSymmetric(n, b, rnd);
        // A prolongator with one to three blocks per row (sorted columns).
        var rowPtr = new int[n + 1];
        var cols = new List<int>();
        var vals = new List<double>();
        for (var i = 0; i < n; i++)
        {
            var js = new SortedSet<int> { i % m, (i * 7 + 3) % m };
            if (i % 3 != 0) js.Add((i * 5 + 1) % m);
            foreach (var J in js)
            {
                cols.Add(J);
                for (var k = 0; k < b * c; k++) vals.Add(rnd.Next());
            }
            rowPtr[i + 1] = cols.Count;
        }
        var P = new Prolongator { N = n, M = m, B = b, C = c, RowPtr = rowPtr, Col = cols.ToArray(), Val = vals.ToArray() };
        var N = n * b;
        var Mc = m * c;
        var Pd = new double[N * Mc];
        for (var i = 0; i < n; i++)
            for (var p = rowPtr[i]; p < rowPtr[i + 1]; p++)
                for (var r = 0; r < b; r++)
                    for (var k = 0; k < c; k++)
                        Pd[(i * b + r) * Mc + P.Col[p] * c + k] = P.Val[p * b * c + r * c + k];
        var reference = new double[Mc * Mc];
        for (var I = 0; I < Mc; I++)
        {
            for (var J = 0; J < Mc; J++)
            {
                double s = 0;
                for (var xi = 0; xi < N; xi++)
                {
                    var px = Pd[xi * Mc + I];
                    if (px == 0) continue;
                    for (var yi = 0; yi < N; yi++) s += px * D[xi * N + yi] * Pd[yi * Mc + J];
                }
                reference[I * Mc + J] = s;
            }
        }
        var Ac = Amg.Galerkin(A, P);
        Assert.Equal(m, Ac.N);
        Assert.Equal(c, Ac.B);
        var got = new double[Mc * Mc];
        for (var I = 0; I < m; I++)
        {
            for (var q = Ac.RowPtr[I]; q < Ac.RowPtr[I + 1]; q++)
            {
                if (q > Ac.RowPtr[I]) Assert.True(Ac.Col[q] > Ac.Col[q - 1]);
                for (var r = 0; r < c; r++)
                    for (var k = 0; k < c; k++)
                        got[(I * c + r) * Mc + Ac.Col[q] * c + k] = Ac.Val[q * c * c + r * c + k];
            }
        }
        var scale = reference.Max(Math.Abs);
        for (var i = 0; i < reference.Length; i++) Assert.True(Math.Abs(got[i] - reference[i]) < 1e-12 * scale, "entry " + i + ": " + got[i] + " vs " + reference[i]);
        // Matrix-vector products in the same blocks.
        var x = new double[N];
        for (var i = 0; i < N; i++) x[i] = rnd.Next();
        var y = new double[N];
        Amg.Matvec(A, x, y);
        for (var r = 0; r < N; r++)
        {
            double s = 0;
            for (var k = 0; k < N; k++) s += D[r * N + k] * x[k];
            H.CloseTo(s, y[r], 10);
        }
    }

    [Fact]
    public void MultigridPreconditionedConjugateGradientsConvergeOnAnElasticitySystem()
    {
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 60, 10)), H.Extrude("f1", "s1", 10) }, 5);
        var r = StaticSolver.SolveStatic(mesh, Steel(new() { Fixed(Planar(faces, new Vec3(-1, 0, 0))) }, new() { Force(One(Planar(faces, new Vec3(1, 0, 0))), 100, new Vec3(0, -1, 0)) }));
        Assert.Matches("multigrid", r.Solver);
        Assert.True(r.Residual < 1e-9);
        // Equilibrium at every free node: K u = f away from the fixture (the residual the solver reports, checked independently).
        Assert.True(Norm3(r.Reactions[0].X + r.Applied.X, r.Reactions[0].Y + r.Applied.Y, r.Reactions[0].Z + r.Applied.Z) < 1e-6 * 100);
    }

    [Fact]
    public void StopsAfterTheMultigridIterationsOnANearlyIncompressibleMaterialAndSaysWhy()
    {
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 200, 20)), H.Extrude("f1", "s1", 10) }, 4);
        var steps = new List<double>();
        var input = Steel(new() { Fixed(Planar(faces, new Vec3(-1, 0, 0))) }, new() { Force(One(Planar(faces, new Vec3(1, 0, 0))), 500, new Vec3(0, -1, 0)) });
        input.Nu = 0.4999;
        var err = Assert.Throws<StudyError>(() => StaticSolver.SolveStatic(mesh, input, (stage, v) => { if (stage == "Solving") steps.Add(v); }));
        Assert.Matches(@"Poisson's ratio \(0\.4999\)", err.Message);
        // 800 multigrid iterations (a progress step every 5), not 20,000 more with block Jacobi.
        Assert.True(steps.Count <= 160);
        // Progress stays between 0 and 1 though the residual first rises.
        Assert.True(steps.Min() >= 0);
        Assert.True(steps.Max() <= 1);
    }

    // A skewed element with two midside nodes off their edges (curved).
    private static (double[] X, int[] T) SkewedTet()
    {
        var X = new double[30];
        var start = new double[] { 0, 0, 0, 2, 0.1, 0, 0.3, 1.7, 0.2, 0.2, 0.4, 1.5 };
        Array.Copy(start, X, start.Length);
        var pairs = new[] { (0, 1), (1, 2), (2, 0), (0, 3), (1, 3), (2, 3) };
        for (var k = 0; k < pairs.Length; k++)
            for (var d = 0; d < 3; d++)
                X[(4 + k) * 3 + d] = (X[pairs[k].Item1 * 3 + d] + X[pairs[k].Item2 * 3 + d]) / 2;
        X[4 * 3 + 2] += 0.08;
        X[9 * 3] += 0.05;
        var T = Enumerable.Range(0, 10).ToArray();
        return (X, T);
    }

    [Fact]
    public void ElementStiffnessIsSymmetricHasNoForcesForRigidMotionsAndRefusesInvertedElements()
    {
        var (X, T) = SkewedTet();
        var K = new double[900];
        Assert.True(Elements.ElementStiffness(X, T, 0, 115000, 77000, K));
        var kmax = K.Max(Math.Abs);
        for (var i = 0; i < 30; i++)
            for (var j = 0; j < 30; j++)
                Assert.True(Math.Abs(K[i * 30 + j] - K[j * 30 + i]) < 1e-12 * kmax);
        for (var m = 0; m < 6; m++)
        {
            var u = new double[30];
            for (var a = 0; a < 10; a++)
            {
                var x = X[a * 3];
                var y = X[a * 3 + 1];
                var z = X[a * 3 + 2];
                double w0 = m == 3 ? 1 : 0, w1 = m == 4 ? 1 : 0, w2 = m == 5 ? 1 : 0;
                u[a * 3] = (m == 0 ? 1 : 0) + w1 * z - w2 * y;
                u[a * 3 + 1] = (m == 1 ? 1 : 0) + w2 * x - w0 * z;
                u[a * 3 + 2] = (m == 2 ? 1 : 0) + w0 * y - w1 * x;
            }
            for (var i = 0; i < 30; i++)
            {
                double s = 0;
                for (var j = 0; j < 30; j++) s += K[i * 30 + j] * u[j];
                Assert.True(Math.Abs(s) < 1e-12 * kmax);
            }
        }
        // Two corners swapped (with their edges): turned inside out.
        Assert.False(Elements.ElementStiffness(X, new[] { 1, 0, 2, 3, 4, 6, 5, 8, 7, 9 }, 0, 115000, 77000, K));
    }

    [Fact]
    public void PatchTestALinearDisplacementGivesItsExactStrainAtEveryNodeOfACurvedElement()
    {
        var (X, T) = SkewedTet();
        var G = new[] { new[] { 1e-3, 2e-3, -1e-3 }, new[] { 4e-4, -2e-3, 3e-4 }, new[] { 5e-4, 1e-4, 7e-4 } };
        var U = new double[30];
        for (var a = 0; a < 10; a++)
            for (var r = 0; r < 3; r++)
                U[a * 3 + r] = 0.1 * r + G[r][0] * X[a * 3] + G[r][1] * X[a * 3 + 1] + G[r][2] * X[a * 3 + 2];
        var st = new double[60];
        Elements.ElementNodeStrains(X, T, 0, U, st);
        var exact = new[] { G[0][0], G[1][1], G[2][2], (G[0][1] + G[1][0]) / 2, (G[1][2] + G[2][1]) / 2, (G[2][0] + G[0][2]) / 2 };
        for (var k = 0; k < 10; k++)
            for (var c = 0; c < 6; c++)
                H.CloseTo(exact[c], st[k * 6 + c], 14);
    }

    [Fact]
    public void ABodyForceAddsUpToForcePerVolumeTimesTheCurvedVolume()
    {
        var (X, T) = SkewedTet();
        var F = new double[30];
        var vol = Elements.AddBodyForce(X, T, 0, new[] { 1.0, -2, 3 }, F);
        Assert.True(vol > 0);
        var sum = new double[3];
        for (var i = 0; i < 30; i++) sum[i % 3] += F[i];
        H.CloseTo(1, sum[0] / vol, 12);
        H.CloseTo(-2, sum[1] / vol, 12);
        H.CloseTo(3, sum[2] / vol, 12);
    }

    [Fact]
    public void PressureInAHoleHasNoNetForceAndTheClosedBoundarySumsToNoForceAtAll()
    {
        var ents = H.Rect(-20, -20, 20, 20);
        ents.AddRange(H.Circle(0, 0, 8));
        var (mesh, faces) = MeshOf(new List<Feature> { H.Sketch("s1", ents), H.Extrude("f1", "s1", 30) }, 2);
        var holes = faces.Select((f, i) => (f, i)).Where(t => t.f.Type == "cylinder").Select(t => t.i).ToList();
        var lv = StaticSolver.LoadVector(mesh, Steel(new(), new() { Pressure(holes, 1) }));
        H.CloseTo(1, lv.Areas[0] / (2 * Math.PI * 8 * 30), 3);
        Assert.True(Norm3(lv.Applied.X, lv.Applied.Y, lv.Applied.Z) < 5e-4 * lv.Areas[0]);
        var all = mesh.TriFace.Distinct().ToList();
        var total = StaticSolver.LoadVector(mesh, Steel(new(), new() { Pressure(all, 1) })).Applied;
        Assert.True(Norm3(total.X, total.Y, total.Z) < 1e-9 * lv.Areas[0]);
    }

    /// <summary>The part meshed at the mesh panel's default setting, as the Analysis workspace does.</summary>
    private static (TetMesh Mesh, List<FaceInfo> Faces) DefaultMesh(List<Feature> features)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest { Features = features, UpTo = features.Count, Blobs = new(), Quality = 1 });
        Assert.All(res.Status, s => Assert.True(s.Ok, s.Id + ": " + s.Error));
        var bb = res.Bbox!;
        var diag = Norm3(bb.Max.X - bb.Min.X, bb.Max.Y - bb.Min.Y, bb.Max.Z - bb.Min.Z);
        var fs = b.FeaSurface(diag * 3e-4);
        var surf = new SurfaceIndex(fs);
        var area = surf.FaceAreas().Sum();
        var auto = Mesher.DefaultElementSize(fs.Volume, area, diag);
        var max = Mesher.MaxElementSize(fs.Volume, area, diag);
        var min = Mesher.MinElementSize(fs.Volume, area, diag);
        return (Mesher.MeshWalls(surf, new MeshOptions { Size = ModelFea.ElementSizeFor(auto, max, 0.5, min), Min = min }), res.Faces);
    }

    private static double TipMove(double[] nodes, double[] U, Func<double, double, double, bool> at, int k)
    {
        var u = 0.0;
        for (var v = 0; v < nodes.Length / 3; v++)
            if (at(nodes[v * 3], nodes[v * 3 + 1], nodes[v * 3 + 2]) && Math.Abs(U[v * 3 + k]) > Math.Abs(u)) u = U[v * 3 + k];
        return u;
    }

    [Fact]
    public void A15mmPlateBendsAsACantileverBeamTheory()
    {
        var (mesh, faces) = DefaultMesh(new List<Feature> { H.Sketch("s1", H.Rect(0, 0, 100, 50)), H.Extrude("f1", "s1", 1.5) });
        const double F = 10;
        var I = (50 * Math.Pow(1.5, 3)) / 12;
        var r = StaticSolver.SolveStatic(mesh, Steel(new() { Fixed(Planar(faces, new Vec3(-1, 0, 0))) }, new() { Force(One(Planar(faces, new Vec3(1, 0, 0))), F, new Vec3(0, 0, -1)) }));
        var w = -TipMove(mesh.Nodes, r.U, (x, y, z) => x > 99.9, 2);
        var theory = (F * Math.Pow(100, 3)) / (3 * STEEL_E * I);
        // A wide plate is a little stiffer than a beam (1 - nu^2 = 0.91 for a very wide one).
        Assert.True(w / theory > 0.9);
        Assert.True(w / theory < 1.01);
    }

    [Fact]
    public void ASheetMetalLBracketBendsAsTwoCantilevers()
    {
        var chain = new List<SkEntity>
        {
            new SkPoint { Id = "p0", X = 0, Y = 0 },
            new SkPoint { Id = "p1", X = 80, Y = 0 },
            new SkPoint { Id = "p2", X = 80, Y = 50 },
            new SkLine { Id = "l0", A = "p0", B = "p1" },
            new SkLine { Id = "l1", A = "p1", B = "p2" },
        };
        var flange = SheetMetal.NewBaseFlange("B1", "B1", "S1", 1.5, 40);
        flange.Sm.Radius = 1.5;
        var (mesh, faces) = DefaultMesh(new List<Feature> { H.Sketch("S1", chain), flange });
        var end = faces.FindIndex(f => f.Type == "plane" && f.Normal is { } n0 && n0.X < -0.99 && f.Center.X < 1e-6);
        var top = faces.FindIndex(f => f.Type == "plane" && f.Normal is { } n1 && n1.Y > 0.99 && f.Center.Y > 49);
        Assert.True(end >= 0);
        Assert.True(top >= 0);
        const double F = 10;
        var EI = STEEL_E * ((40 * Math.Pow(1.5, 3)) / 12);
        const double L1 = 80 - 0.75, L2 = 50 - 0.75;
        var r = StaticSolver.SolveStatic(mesh, Steel(new() { Fixed(end) }, new() { Force(One(top), F, new Vec3(-1, 0, 0)) }));
        // The upright leg as a cantilever, turned by the base leg bending under F L2.
        var theory = (F * Math.Pow(L2, 3)) / (3 * EI) + (F * L2 * L1 * L2) / EI;
        var u = -TipMove(mesh.Nodes, r.U, (x, y, z) => y > 49.9, 0);
        Assert.True(u / theory > 0.9);
        Assert.True(u / theory < 1.02);
    }
}
