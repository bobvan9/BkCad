// Ported from reference/everything/src/parametric/tests/ids.test.ts and slot.test.ts (AGPL-3.0-only).

using BkCad.Parametric.Model;
using BkCad.Parametric.Sketch;

namespace BkCad.Parametric.Tests;

public class IdsTests
{
    [Fact]
    public void UniqueIdReservesTheNewIdentifier()
    {
        var used = new HashSet<string> { "v1-2-3-4" };
        var id = Ids.UniqueId("v", used);
        Assert.StartsWith("v", id);
        Assert.NotEqual("v1-2-3-4", id);
        Assert.Contains(id, used);
    }
}

public class SlotTests
{
    /// <summary>The geometry and relations the Straight Slot tool creates.</summary>
    private static (List<SkEntity> Entities, List<SkConstraint> Constraints) Slot()
    {
        static SkEntity P(string id, double x, double y) => new SkPoint { Id = id, X = x, Y = y };
        var entities = new List<SkEntity>
        {
            P("ca", 0, 0), P("cb", 20, 0), P("p1", 0, 5), P("p2", 0, -5), P("q1", 20, 5), P("q2", 20, -5),
            new SkLine { Id = "l1", A = "p1", B = "q1" }, new SkLine { Id = "l2", A = "q2", B = "p2" },
            new SkArc { Id = "arcB", C = "cb", A = "q2", B = "q1" }, new SkArc { Id = "arcA", C = "ca", A = "p1", B = "p2" },
            new SkLine { Id = "axis", A = "ca", B = "cb", Construction = true },
        };
        var constraints = new List<SkConstraint>
        {
            new() { Id = "t1", Type = "tangent", Refs = new() { "l1", "arcA" } }, new() { Id = "t2", Type = "tangent", Refs = new() { "l1", "arcB" } },
            new() { Id = "t3", Type = "tangent", Refs = new() { "l2", "arcA" } }, new() { Id = "t4", Type = "tangent", Refs = new() { "l2", "arcB" } },
            new() { Id = "eq", Type = "equal", Refs = new() { "arcA", "arcB" } },
        };
        return (entities, constraints);
    }

    [Fact]
    public void SlotRelationsLeaveFiveDegreesOfFreedomAndNothingRedundant()
    {
        var (entities, constraints) = Slot();
        var r = Solver.SolveSketch(entities, constraints, new SolveOptions { ValueOf = _ => 0 });
        Assert.Empty(r.BadConstraints);
        Assert.Equal(SketchStatus.under, r.Status);
        // Position (2), rotation (1), length (1) and width (1).
        Assert.Equal(5, r.Dof);
    }
}
