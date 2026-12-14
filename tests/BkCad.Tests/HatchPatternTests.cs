// Ported from reference/everything/src/cad/tests/hatch-patterns.test.js.
// Pattern library coverage: names, family well-formedness, lookup and the
// geometry produced inside a square (core/hatch/patterns.js, fill.js).

using BkCad.Core;

namespace BkCad.Tests;

public class HatchPatternTests
{
    [Fact]
    public void HasAboutTwentyPatternsWithUniqueNames()
    {
        var names = HatchPattern.Names();
        Assert.True(names.Length >= 18);
        Assert.Equal(names.Length, names.Select(n => n.ToUpperInvariant()).Distinct().Count());
        Assert.Contains("SOLID", names);
    }

    [Fact]
    public void EveryFamilyIsWellFormedWithPositivePerpendicularSpacing()
    {
        foreach (var p in HatchPattern.Patterns)
        {
            Assert.NotNull(p.Description);
            Assert.DoesNotContain("\u2014", p.Description);
            if (p.Name == "SOLID")
            {
                Assert.Empty(p.Families);
                continue;
            }
            Assert.True(p.Families.Count > 0);
            foreach (var f in p.Families)
            {
                Assert.True(double.IsFinite(f.Angle));
                Assert.True(double.IsFinite(f.X));
                Assert.True(double.IsFinite(f.Y));
                Assert.True(double.IsFinite(f.Dx));
                Assert.True(double.IsFinite(f.Dy));
                Assert.True(f.Dy > 0);
                Assert.True(f.Angle >= 0);
                Assert.True(f.Angle < 360);
                Assert.NotNull(f.Dashes);
                if (f.Dashes.Length > 0) Assert.Contains(f.Dashes, d => d != 0);
            }
        }
    }

    [Fact]
    public void LooksPatternsUpByNameCaseInsensitively()
    {
        Assert.Equal("BRICK", HatchPattern.Get("brick")!.Name);
        Assert.Null(HatchPattern.Get("nope"));
    }

    [Fact]
    public void EveryPatternProducesGeometryInsideA40By40Square()
    {
        List<double[]> sq = [[0, 0, 40, 0, 40, 40, 0, 40]];
        foreach (var p in HatchPattern.Patterns)
        {
            if (p.Name == "SOLID") continue;
            var r = HatchFill.PatternSegments(sq, p.Families, 1, 0);
            Assert.False(r.Truncated);
            Assert.True(r.Segs.Length + r.Dots.Length > 0);
            foreach (var v in r.Segs)
            {
                Assert.True(v >= -1e-9);
                Assert.True(v <= 40 + 1e-9);
            }
        }
    }

    [Fact]
    public void TilingPatternsHaveNoLooseEndsEveryDashEndTouchesAnotherSegment()
    {
        const double w = 60;
        static bool OnSeg(double x, double y, double[] s, int i)
        {
            var ax = s[i];
            var ay = s[i + 1];
            var ex = s[i + 2] - ax;
            var ey = s[i + 3] - ay;
            var l2 = ex * ex + ey * ey;
            var t = ((x - ax) * ex + (y - ay) * ey) / l2;
            t = Math.Max(0, Math.Min(1, t));
            var dx = ax + t * ex - x;
            var dy = ay + t * ey - y;
            return Math.Sqrt(dx * dx + dy * dy) < 1e-6;
        }
        foreach (var name in new[] { "HERRINGBONE", "BRICK", "PLANKS", "BASKET", "HONEYCOMB", "BATTING", "PEBBLES" })
        {
            var s = HatchFill.PatternSegments([[0, 0, w, 0, w, w, 0, w]], HatchPattern.Get(name)!.Families, 1, 0.3).Segs;
            var checkedEnds = 0;
            for (var i = 0; i < s.Length; i += 4)
            {
                foreach (var (x, y) in new[] { (s[i], s[i + 1]), (s[i + 2], s[i + 3]) })
                {
                    if (x < 1 || x > w - 1 || y < 1 || y > w - 1) continue;
                    var touch = false;
                    for (var j = 0; j < s.Length && !touch; j += 4)
                        if (j != i && OnSeg(x, y, s, j))
                            touch = true;
                    Assert.True(touch, $"{name} loose end at {x}, {y}");
                    checkedEnds++;
                }
            }
            Assert.True(checkedEnds > 10, name);
        }
    }
}
