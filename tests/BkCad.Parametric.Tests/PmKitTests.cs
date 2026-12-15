// Ported from reference/everything/src/parametric/tests/ui.test.ts (AGPL-3.0-only).
// PropertyManager number fields: parsing, display text, stepping and precision.

using BkCad.Parametric.App;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class PmKitTests
{
    private static UnitContext Ctx(UnitSystem units = UnitSystem.MMGS) => new()
    {
        Units = units,
        Decimals = 2,
        Variables = () => new Dictionary<string, double> { ["Len"] = 4 },
    };

    [Fact]
    public void ParsesValuesInDisplayUnitsWithUnitSuffixesAndExpressions()
    {
        var p = Pm.ParseParam("2", "length", Ctx(UnitSystem.IPS));
        Assert.True(p.Ok);
        Assert.Equal(50.8, p.Value.Number, 9);
        p = Pm.ParseParam("10mm", "length", Ctx(UnitSystem.IPS));
        Assert.True(p.Ok);
        Assert.Equal(10, p.Num, 9);
        p = Pm.ParseParam("=Len*2", "length", Ctx());
        Assert.True(p.Ok);
        Assert.Equal("=Len*2", p.Value.Text);
        Assert.True(p.Value.IsExpr);
        Assert.Equal(8, p.Num, 9);
        p = Pm.ParseParam("=Len*2", "length", Ctx(), allowExpr: false);
        Assert.True(p.Ok);
        Assert.True(p.Value.IsNumber);
        Assert.Equal(8, p.Value.Number, 9);
        p = Pm.ParseParam("2.6", "count", Ctx());
        Assert.True(p.Ok);
        Assert.True(p.Value.IsNumber);
        Assert.Equal(3, p.Value.Number, 9);
        Assert.False(Pm.ParseParam("nope", "length", Ctx()).Ok);
    }

    [Fact]
    public void FormatsValuesInDisplayUnits()
    {
        Assert.Equal("1", Pm.ParamText(25.4, "length", Ctx(UnitSystem.IPS)));
        // Inch values converted from millimetres read as typed, not with float noise.
        foreach (var v in new[] { "0.048", "0.09", "0.06", "0.036", "1.1" })
            Assert.Equal(v, Pm.ParamText(double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) * 25.4, "length", Ctx(UnitSystem.IPS)));
        Assert.Equal("0.06", Pm.ParamText(1.524, "length", Ctx(UnitSystem.IPS)));
        Assert.Equal("0.3", Pm.ParamText(0.1 + 0.2, "length", Ctx()));
        Assert.Equal("=Len", Pm.ParamText("=Len", "length", Ctx()));
    }

    [Fact]
    public void PreservesSignificantDigitsAndSmallLengthsInEveryUnitSystem()
    {
        foreach (var units in new[] { UnitSystem.MMGS, UnitSystem.CGS, UnitSystem.MKS, UnitSystem.IPS })
        {
            foreach (var value in new[] { 30.123456789, 0.0004, 1e-8, -0.0004 })
            {
                var parsed = Pm.ParseParam(Pm.ParamText(value, "length", Ctx(units)), "length", Ctx(units));
                Assert.True(parsed.Ok);
                Assert.True(Math.Abs(parsed.Num - value) <= Math.Abs(value) * 1e-14, $"{units} {value}: {parsed.Num}");
            }
        }
    }

    [Fact]
    public void FlagsFractionalCountsAndOutOfRangeValues()
    {
        var bad = Pm.ParseParam("2.5", "count", Ctx(), whole: true);
        Assert.False(bad.Ok);
        Assert.Equal("Enter a whole number", bad.Error);
        // An equation's result is rounded, not flagged.
        var ok = Pm.ParseParam("=Len+0.5", "count", Ctx(), whole: true);
        Assert.True(ok.Ok);
        Assert.Equal(5, ok.Num, 9);
        Assert.Equal("Must be greater than 0", Pm.RangeError(0, "length", Ctx(), 1e-6, null));
        Assert.Equal("Must be at least 3", Pm.RangeError(2, "count", Ctx(), 3, null));
        Assert.Equal("Must be at least 1 in", Pm.RangeError(20, "length", Ctx(UnitSystem.IPS), 25.4, null));
        Assert.Equal("Must be at most 360 deg", Pm.RangeError(361, "angle", Ctx(), null, 360));
        Assert.Null(Pm.RangeError(1, "length", Ctx(), 1e-6, null));
    }

    [Fact]
    public void StepsDownToMinimumButNotOntoTinyOneStandingForMoreThanZero()
    {
        var ctx = Ctx();
        Assert.Equal(0.5, Pm.StepValue(0.5, "length", ctx, 1e-6, null, -1), 9);
        Assert.Equal(1.5, Pm.StepValue(0.5, "length", ctx, 1e-6, null, 1), 9);
        Assert.Equal(3, Pm.StepValue(4, "count", ctx, 3, null, -1), 9);
        Assert.Equal(3, Pm.StepValue(3, "count", ctx, 3, null, -1), 9);
        // Length steps: 1 mm in MMGS, 0.1 in in IPS, 0.01 m in MKS; angles step by 1 deg.
        Assert.Equal(11, Pm.StepValue(10, "length", ctx, null, null, 1), 9);
        Assert.Equal(0.2 * 25.4, Pm.StepValue(0.1 * 25.4, "length", Ctx(UnitSystem.IPS), null, null, 1), 9);
        Assert.Equal(0.02 * 1000, Pm.StepValue(0.01 * 1000, "length", Ctx(UnitSystem.MKS), null, null, 1), 9);
        Assert.Equal(91, Pm.StepValue(90, "angle", ctx, null, 360, 1), 9);
        Assert.Equal(360, Pm.StepValue(360, "angle", ctx, null, 360, 1), 9);
    }

    [Fact]
    public void DraftIsOnForExpressionsOrPositiveNumbers()
    {
        Assert.False(Pm.DraftOn(0));
        Assert.True(Pm.DraftOn(3));
        Assert.True(Pm.DraftOn("=Angle"));
        Assert.False(Pm.DraftOn("0"));
    }
}
