// Ported from reference/everything/src/cad/tests/units-format.test.js.
// Formatting and parsing of lengths and angles (core/units.js).

using BkCad.Core;

namespace BkCad.Tests;

public class UnitsFormatTests
{
    private const double Deg = Math.PI / 180;

    private static Header H(string? units = null, string? linearFormat = null, int? linearPrecision = null,
        string? angularFormat = null, int? angularPrecision = null)
    {
        var h = new Header();
        if (units != null) h.Units = units;
        if (linearFormat != null) h.LinearFormat = linearFormat;
        if (linearPrecision is { } lp) h.LinearPrecision = lp;
        if (angularFormat != null) h.AngularFormat = angularFormat;
        if (angularPrecision is { } ap) h.AngularPrecision = ap;
        return h;
    }

    [Fact]
    public void FormatNumberPadsOrTrimsDecimals()
    {
        Assert.Equal("12.5000", Units.FormatNumber(12.5, 4));
        Assert.Equal("12.5", Units.FormatNumber(12.5, 4, true));
        Assert.Equal("100", Units.FormatNumber(100, 2, true));
        Assert.Equal("0.30", Units.FormatNumber(0.1 + 0.2, 2));
        Assert.Equal("3", Units.FormatNumber(3, 0));
    }

    [Fact]
    public void FormatNumberNeverShowsNegativeZero()
    {
        Assert.Equal("0.00", Units.FormatNumber(-0.0001, 2));
        Assert.Equal("0", Units.FormatNumber(-0.0001, 2, true));
    }

    [Fact]
    public void FormatsDecimalWithHeaderPrecision()
    {
        Assert.Equal("12.5000", Units.FormatLinear(12.5, new Header()));
        Assert.Equal("12.50", Units.FormatLinear(12.5, "decimal", 2));
        Assert.Equal("-3.0", Units.FormatLinear(-3, "decimal", 1));
    }

    [Fact]
    public void FormatsArchitecturalFeetAndInches()
    {
        var h = H(linearFormat: "architectural", linearPrecision: 4);
        Assert.Equal("3'-4 1/2\"", Units.FormatLinear(40.5, h));
        Assert.Equal("3'-0\"", Units.FormatLinear(36, h));
        Assert.Equal("4 1/2\"", Units.FormatLinear(4.5, h));
        Assert.Equal("1/4\"", Units.FormatLinear(0.25, h));
        Assert.Equal("-3'-4 1/2\"", Units.FormatLinear(-40.5, h));
        Assert.Equal("1'-0\"", Units.FormatLinear(11.99, H(linearFormat: "architectural", linearPrecision: 2)));
        Assert.Equal("1/256\"", Units.FormatLinear(1.0 / 256, H(linearFormat: "architectural", linearPrecision: 8)));
        Assert.Equal("1'-0 1/2\"", Units.FormatLinear(12.5, h));
        Assert.Equal("-2'-0 1/16\"", Units.FormatLinear(-24.0625, h));
    }

    [Fact]
    public void FormatsEngineeringFeetAndDecimalInches()
    {
        Assert.Equal("3'-4.50\"", Units.FormatLinear(40.5, H(linearFormat: "engineering", linearPrecision: 2)));
        Assert.Equal("6.25\"", Units.FormatLinear(6.25, H(linearFormat: "engineering", linearPrecision: 2)));
    }

    [Fact]
    public void FormatsFractional()
    {
        var h = H(linearFormat: "fractional", linearPrecision: 4);
        Assert.Equal("4 1/2", Units.FormatLinear(4.5, h));
        Assert.Equal("3/8", Units.FormatLinear(0.375, h));
        Assert.Equal("4", Units.FormatLinear(4, h));
        Assert.Equal("4", Units.FormatLinear(4.03, H(linearFormat: "fractional", linearPrecision: 1)));
    }

    [Fact]
    public void FormatsScientific()
    {
        Assert.Equal("1.2500E+01", Units.FormatLinear(12.5, H(linearFormat: "scientific", linearPrecision: 4)));
        Assert.Equal("1.25E-03", Units.FormatLinear(0.00125, H(linearFormat: "scientific", linearPrecision: 2)));
    }

    [Fact]
    public void FormatsTheFourAngleFormats()
    {
        Assert.Equal("30", Units.FormatAngle(30 * Deg, H(angularFormat: "deg", angularPrecision: 0)));
        Assert.Equal("30.50", Units.FormatAngle(30.5 * Deg, H(angularFormat: "deg", angularPrecision: 2)));
        Assert.Equal("12d30'15\"", Units.FormatAngle((12 + 30.0 / 60 + 15.0 / 3600) * Deg, H(angularFormat: "dms", angularPrecision: 4)));
        Assert.Equal("0.5236r", Units.FormatAngle(30 * Deg, H(angularFormat: "rad", angularPrecision: 4)));
        Assert.Equal("13.89g", Units.FormatAngle(12.5 * Deg, H(angularFormat: "grad", angularPrecision: 2)));
    }

    [Fact]
    public void KeepsFullTurnForAnglesButShowsDirectionsBelowZeroAsZero()
    {
        var a = 2 * Math.PI - 1e-5;
        Assert.Equal("360\u00B0", Units.FormatAngle(a, H(angularFormat: "deg"), symbol: true));
        Assert.Equal("0\u00B0", Units.FormatDirection(a, H(angularFormat: "deg"), symbol: true));
        Assert.Equal("0g", Units.FormatDirection(-1e-5, H(angularFormat: "grad")));
        Assert.Equal("0d0'", Units.FormatDirection(a, H(angularFormat: "dms", angularPrecision: 2)));
        Assert.Equal("359.9994", Units.FormatDirection(a, H(angularFormat: "deg", angularPrecision: 4)));
        Assert.Equal("270", Units.FormatDirection(-Math.PI / 2, H(angularFormat: "deg")));
    }

    [Fact]
    public void ShowsDmsAtTheRequestedPrecision()
    {
        var a = (12 + 30.0 / 60 + 15.0 / 3600) * Deg;
        Assert.Equal("13d", Units.FormatAngle(a, H(angularFormat: "dms", angularPrecision: 0)));
        Assert.Equal("12d30'", Units.FormatAngle(a, H(angularFormat: "dms", angularPrecision: 2)));
        Assert.Equal("12d30'15.00\"", Units.FormatAngle(a, H(angularFormat: "dms", angularPrecision: 6)));
    }

    [Fact]
    public void UsesDegreeSignsOnRequest()
    {
        Assert.Equal("90\u00B0", Units.FormatAngle(Math.PI / 2, H(angularFormat: "deg"), symbol: true));
        Assert.Equal("45\u00B00'", Units.FormatAngle(Math.PI / 4, H(angularFormat: "dms", angularPrecision: 2), symbol: true));
    }

    [Fact]
    public void ParsesNumbersFractionsAndMixedNumbers()
    {
        Assert.Equal(12.5, Units.ParseLength("12.5"));
        Assert.Equal(0.5, Units.ParseLength(".5"));
        Assert.Equal(-3, Units.ParseLength("-3"));
        Assert.Equal(0.75, Units.ParseLength("3/4"));
        Assert.Equal(1.5, Units.ParseLength("1-1/2"));
        Assert.Equal(1.5, Units.ParseLength("1 1/2"));
        Assert.Equal(-1.5, Units.ParseLength("-1-1/2"));
        Assert.Equal(12.5, Units.ParseLength("1.25E+01"));
        Assert.Equal(0.002, Units.ParseLength("2e-3"));
    }

    [Fact]
    public void ParsesFeetAndInchesInInchDrawings()
    {
        var inch = H(units: "in");
        Assert.Equal(40, Units.ParseLength("3'4\"", inch));
        Assert.Equal(40.5, Units.ParseLength("3'-4 1/2\"", inch));
        Assert.Equal(40.5, Units.ParseLength("3' 4-1/2\"", inch));
        Assert.Equal(60, Units.ParseLength("5'", inch));
        Assert.Equal(4.5, Units.ParseLength("4.5\"", inch));
        Assert.Equal(-30, Units.ParseLength("-2'6\"", inch));
        Assert.Equal(18, Units.ParseLength("1.5'", inch));
    }

    [Fact]
    public void RejectsFeetAndInchesInMetricDrawings()
    {
        Assert.True(double.IsNaN(Units.ParseLength("3'4\"", new Header())));
        Assert.True(double.IsNaN(Units.ParseLength("5'", H(units: "mm"))));
    }

    [Fact]
    public void AcceptsFeetAndInchesWheneverLengthsAreShownInThem()
    {
        foreach (var units in new[] { "mm", "m", "ft" })
        {
            var arch = H(units: units, linearFormat: "architectural", linearPrecision: 4);
            Assert.Equal(18.5, Units.ParseLength(Units.FormatLinear(18.5, arch), arch), 9);
            var eng = H(units: units, linearFormat: "engineering", linearPrecision: 2);
            Assert.Equal(40.5, Units.ParseLength(Units.FormatLinear(40.5, eng), eng), 9);
        }
    }

    [Fact]
    public void RejectsJunkLengths()
    {
        Assert.True(double.IsNaN(Units.ParseLength("")));
        Assert.True(double.IsNaN(Units.ParseLength("abc")));
        Assert.True(double.IsNaN(Units.ParseLength("1/0")));
        Assert.True(double.IsNaN(Units.ParseLength("3'x\"", H(units: "in"))));
        Assert.True(double.IsNaN(Units.ParseLength("1..2")));
    }

    [Fact]
    public void RoundTripsTheLengthFormats()
    {
        var arch = H(units: "in", linearFormat: "architectural", linearPrecision: 4);
        foreach (var v in new[] { 40.5, 0.25, 123.4375, 12, 0, 12.5 })
            Assert.Equal(v, Units.ParseLength(Units.FormatLinear(v, arch), arch), 9);
        var eng = H(units: "in", linearFormat: "engineering", linearPrecision: 2);
        foreach (var v in new[] { 40.5, 7.25, 100.75 })
            Assert.Equal(v, Units.ParseLength(Units.FormatLinear(v, eng), eng), 9);
        var frac = H(linearFormat: "fractional", linearPrecision: 3);
        foreach (var v in new[] { 4.5, 0.375, 10.125 })
            Assert.Equal(v, Units.ParseLength(Units.FormatLinear(v, frac), frac), 9);
        var sci = H(linearFormat: "scientific", linearPrecision: 4);
        foreach (var v in new[] { 12.5, 0.00125, 98765 })
            Assert.Equal(v, Units.ParseLength(Units.FormatLinear(v, sci), sci), 9);
        foreach (var v in new[] { 1.2345, -7.5 })
            Assert.Equal(v, Units.ParseLength(Units.FormatLinear(v, new Header())), 9);
    }

    [Fact]
    public void ParsesDegreesByDefault()
    {
        Assert.Equal(30 * Deg, Units.ParseAngle("30"), 9);
        Assert.Equal(-45.5 * Deg, Units.ParseAngle("-45.5"), 9);
        Assert.Equal(Math.PI / 2, Units.ParseAngle("90", new Header()), 9);
    }

    [Fact]
    public void ParsesDegreesMinutesSeconds()
    {
        var v = (30 + 15.0 / 60 + 10.0 / 3600) * Deg;
        Assert.Equal(v, Units.ParseAngle("30d15'10\""), 9);
        Assert.Equal(v, Units.ParseAngle("30\u00B015'10\""), 9);
        Assert.Equal(v, Units.ParseAngle("30d 15' 10\""), 9);
        Assert.Equal((30 + 0.25) * Deg, Units.ParseAngle("30d15'"), 9);
        Assert.Equal(30 * Deg, Units.ParseAngle("30d"), 9);
        Assert.Equal(-30.5 * Deg, Units.ParseAngle("-30d30'"), 9);
    }

    [Fact]
    public void ParsesRadiansAndGrads()
    {
        Assert.Equal(1.2, Units.ParseAngle("1.2r"), 9);
        Assert.Equal(Math.PI / 4, Units.ParseAngle("50g"), 9);
        Assert.Equal(Math.PI / 2, Units.ParseAngle("100G"), 9);
    }

    [Fact]
    public void ReadsBareNumbersInTheHeaderUnit()
    {
        Assert.Equal(1.5, Units.ParseAngle("1.5", H(angularFormat: "rad")), 9);
        Assert.Equal(Math.PI / 2, Units.ParseAngle("100", H(angularFormat: "grad")), 9);
        Assert.Equal(10 * Deg, Units.ParseAngle("10", H(angularFormat: "dms")), 9);
    }

    [Fact]
    public void RejectsJunkAngles()
    {
        Assert.True(double.IsNaN(Units.ParseAngle("")));
        Assert.True(double.IsNaN(Units.ParseAngle("abc")));
        Assert.True(double.IsNaN(Units.ParseAngle("12x")));
        Assert.True(double.IsNaN(Units.ParseAngle("r")));
    }

    [Fact]
    public void RoundTripsTheAngleFormats()
    {
        foreach (var fmt in new[] { "deg", "dms", "rad", "grad" })
        {
            var h = H(angularFormat: fmt, angularPrecision: fmt == "dms" ? 4 : 6);
            foreach (var a in new[] { 0.5, 1.25, -0.75 })
                Assert.True(Math.Abs(Units.ParseAngle(Units.FormatAngle(a, h), h) - a) < 1e-5);
        }
    }
}
