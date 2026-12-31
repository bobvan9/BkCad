// Skia's dash effect throws on an odd interval list, and DXF linetypes define
// odd lists ("DASHED" patterns with a dangling gap). These pin the
// normalisation the renderer and the plot raster rely on, plus the fact that a
// scene with such a linetype can be drawn without taking the view down.

using BkCad.Core;
using BkCad.Rendering;
using SkiaSharp;
using Xunit;

namespace BkCad.Tests;

public class DashPatternTests
{
    [Theory]
    [InlineData(new double[] { 4, 2 }, 2)]
    [InlineData(new double[] { 4, 2, 1 }, 6)]
    [InlineData(new double[] { 3 }, 2)]
    public void Odd_patterns_are_repeated_to_an_even_list(double[] pattern, int expected)
    {
        var intervals = Dashes.Intervals(pattern);
        Assert.NotNull(intervals);
        Assert.Equal(expected, intervals!.Length);
        Assert.Equal(0, intervals.Length % 2);
    }

    [Fact]
    public void Odd_pattern_repeats_the_same_values()
    {
        var intervals = Dashes.Intervals([4, 2, 1])!;
        Assert.Equal([4f, 2f, 1f, 4f, 2f, 1f], intervals);
    }

    [Fact]
    public void Negative_values_are_used_as_lengths()
    {
        var intervals = Dashes.Intervals([-4, 2])!;
        Assert.Equal([4f, 2f], intervals);
    }

    [Fact]
    public void Unusable_patterns_draw_solid()
    {
        Assert.Null(Dashes.Intervals([]));
        Assert.Null(Dashes.Intervals([0, 0]));
        Assert.Null(Dashes.Intervals([double.NaN, 2]));
        Assert.Null(Dashes.Intervals([double.PositiveInfinity, 2]));
    }

    [Fact]
    public void Every_pattern_the_renderer_accepts_can_build_a_skia_effect()
    {
        foreach (var pattern in new[]
                 {
                     new double[] { 4, 2 }, [4, 2, 1], [-6, 3, 1.5], [1], [0.25, 0.25, 0.25, 0.25],
                 })
        {
            var intervals = Dashes.Intervals(pattern);
            Assert.NotNull(intervals);
            using var effect = SKPathEffect.CreateDash(intervals, 0);
            Assert.NotNull(effect);
        }
    }
}
