// Ported from reference/everything/src/cad/tests/input.test.js (AGPL-3.0-only).
//
// Typed coordinate parsing and keyword options.

using BkCad.Core;
using BkCad.Editor;
using Xunit;

namespace BkCad.Tests;

public class InputTests
{
    private readonly Header _header = new();
    private static readonly (double X, double Y)? Last = (10, 20);

    private static void Close(PointInput p, double x, double y)
    {
        var pt = Assert.IsType<PointInput.Point>(p);
        Assert.True(Math.Abs(pt.X - x) <= 5e-10, $"Expected x {x}, got {pt.X}");
        Assert.True(Math.Abs(pt.Y - y) <= 5e-10, $"Expected y {y}, got {pt.Y}");
    }

    [Fact]
    public void ReadsAbsolutePoints()
    {
        Close(Input.ParsePointInput("3,4", Last, _header), 3, 4);
        Close(Input.ParsePointInput("#3,4", Last, _header), 3, 4);
        Close(Input.ParsePointInput(" -1.5 , 2e1 ", Last, _header), -1.5, 20);
    }

    [Fact]
    public void ReadsRelativePoints()
    {
        Close(Input.ParsePointInput("@5,-5", Last, _header), 15, 15);
        Close(Input.ParsePointInput("@", Last, _header), 10, 20);
    }

    [Fact]
    public void ReadsPolarPoints()
    {
        Close(Input.ParsePointInput("@10<90", Last, _header), 10, 30);
        Close(Input.ParsePointInput("10<0", Last, _header), 10, 0);
    }

    [Fact]
    public void ReadsABareDistanceForDirectEntry()
    {
        Assert.Equal(new PointInput.Distance(25), Input.ParsePointInput("25", Last, _header));
    }

    [Fact]
    public void ReadsAnAngleLock()
    {
        var p = Assert.IsType<PointInput.Angle>(Input.ParsePointInput("<45", Last, _header));
        Assert.True(Math.Abs(p.A - Math.PI / 4) <= 5e-13);
    }

    [Fact]
    public void IgnoresAZCoordinate()
    {
        Close(Input.ParsePointInput("1,2,3", Last, _header), 1, 2);
    }

    [Fact]
    public void ReportsEmptyAndInvalidInput()
    {
        Assert.IsType<PointInput.Empty>(Input.ParsePointInput("  ", header: _header));
        Assert.IsType<PointInput.Invalid>(Input.ParsePointInput("abc", header: _header));
        Assert.IsType<PointInput.Invalid>(Input.ParsePointInput("1,x", header: _header));
    }

    [Fact]
    public void PrefersKeywordOptions()
    {
        var options = Input.Opts("Close", "Undo");
        Assert.Equal(new PointInput.Option("close"), Input.ParsePointInput("c", header: _header, options: options));
    }

    [Fact]
    public void BuildsKeysFromLabels()
    {
        Assert.Equal(
            new List<PromptOption> { new("C", "Close", "close"), new("X", "Exit", "exit") },
            Input.Opts("Close", "eXit"));
    }

    [Fact]
    public void MatchesKeysAndUniqueLabelPrefixes()
    {
        var o = Input.Opts("Arc", "Close");
        o.Add(new PromptOption("U", "Undo", "undo"));
        Assert.Equal("arc", Input.MatchOption("a", o));
        Assert.Equal("close", Input.MatchOption("clo", o));
        Assert.Equal("undo", Input.MatchOption("UNDO", o));
        Assert.Null(Input.MatchOption("z", o));
    }

    [Fact]
    public void DoesNotGuessBetweenAmbiguousPrefixes()
    {
        var o = new List<PromptOption> { new("X", "Center", "center"), new("Y", "Close", "close") };
        Assert.Null(Input.MatchOption("c", o));
        Assert.Equal("center", Input.MatchOption("ce", o));
    }

    [Fact]
    public void TakesAWholeLabelEvenWhenItStartsOtherLabels()
    {
        var o = new List<PromptOption>
        {
            new("M", "Middle", "center|middle"),
            new("ML", "Middle left", "left|middle"),
            new("MC", "Middle center", "center|middle"),
        };
        Assert.Equal("center|middle", Input.MatchOption("Middle", o));
        Assert.Equal("left|middle", Input.MatchOption("middle l", o));
        Assert.Null(Input.MatchOption("mid", o));
    }
}
