// Ported from reference/everything/src/parametric/tests/ids.test.ts (AGPL-3.0-only).

using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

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
