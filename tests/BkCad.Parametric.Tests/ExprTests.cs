// Ported from reference/everything/src/parametric/tests/expr.test.ts (AGPL-3.0-only).

using BkCad.Parametric.Model;
using ConvertItem = BkCad.Parametric.Model.Expr.ConvertItem;

namespace BkCad.Parametric.Tests;

public class ExprTests
{
    private static double Eval(string src, string? kind = null, double? bareScale = null, Func<string, double?>? lookup = null)
        => Expr.Evaluate(src, new EvalOptions { Kind = kind, BareScale = bareScale, Lookup = lookup });

    [Fact]
    public void HandlesPrecedenceUnaryMinusAndPowers()
    {
        Assert.Equal(7, Eval("1 + 2 * 3"));
        Assert.Equal(9, Eval("(1 + 2) * 3"));
        Assert.Equal(-4, Eval("-2^2"));
        Assert.Equal(512, Eval("2^3^2"));
        Assert.Equal(2.5, Eval("10 / 4"));
    }

    [Fact]
    public void SupportsFunctionsInDegreesAndConstants()
    {
        Assert.Equal(0.5, Eval("sin(30)"), 12);
        Assert.Equal(6, Eval("sqrt(16) + abs(-2)"));
        Assert.Equal(5, Eval("max(1, 5, 3)"));
        Assert.Equal(Math.PI * 2, Eval("2*pi"), 12);
    }

    [Fact]
    public void ConvertsUnitSuffixesIntoTheDisplayUnit()
    {
        // Display unit is inches (25.4 mm); result is returned in mm.
        Assert.Equal(25.4, Eval("1", "length", 25.4), 9);
        Assert.Equal(25.4, Eval("25.4mm", "length", 25.4), 9);
        Assert.Equal(35.4, Eval("1in + 10mm", "length", 1), 9);
        Assert.Equal(57.29578, Eval("1rad", "angle"), 4);
    }

    [Fact]
    public void AcceptsTheDegreeSignAndRejectsStrayCharacters()
    {
        Assert.Equal(45, Eval("45°", "angle"));
        Assert.Equal(45, Eval("30° + 15", "angle"));
        Assert.Equal(45, Eval("90 ° / 2", "angle"));
        Assert.Throws<ExprError>(() => Eval("45" + (char)0xC2 + "°", "angle"));
    }

    [Fact]
    public void LooksUpVariablesAndRejectsUnknownNames()
    {
        Assert.Equal(6, Eval("W/2 + 1", lookup: n => n == "W" ? 10 : null));
        Assert.Throws<ExprError>(() => Eval("Q + 1"));
        Assert.Throws<ExprError>(() => Eval("1 +"));
        Assert.Throws<ExprError>(() => Eval("alert(1)"));
        Assert.Throws<ExprError>(() => Eval(""));
    }

    [Fact]
    public void EvaluatesVariablesInDependencyOrderAndReportsCycles()
    {
        var (values, errors) = Expr.EvaluateVariables(new List<(string, string)>
        {
            ("B", "A * 2"), ("A", "5"), ("X", "Y + 1"), ("Y", "X + 1"),
        });
        Assert.Equal(5, values["A"]);
        Assert.Equal(10, values["B"]);
        Assert.True(errors.ContainsKey("X") || errors.ContainsKey("Y"));
    }

    [Fact]
    public void ReportsEveryVariableOfALoopAsCircular()
    {
        var (_, errors) = Expr.EvaluateVariables(new List<(string, string)>
        {
            ("A", "B + 1"), ("B", "C + 1"), ("C", "A + 1"), ("D", "C * 2"), ("E", "E"),
        });
        Assert.Equal(5, errors.Count);
        Assert.Equal("Circular reference", errors["A"]);
        Assert.Equal("Circular reference", errors["B"]);
        Assert.Equal("Circular reference", errors["C"]);
        Assert.Equal("\"C\" has an error", errors["D"]);
        Assert.Equal("Circular reference", errors["E"]);
    }

    [Fact]
    public void ListsReferencedNames()
    {
        Assert.Equal(new[] { "Width", "Angle" }, Expr.ReferencedNames("Width * 2 + sin(Angle) + 3mm"));
        // A variable named like a function is a reference unless it is called.
        Assert.Equal(new[] { "Max", "Min" }, Expr.ReferencedNames("Max * 2 + max(Min, 1)"));
        var (values, _) = Expr.EvaluateVariables(new List<(string, string)> { ("Max", "4"), ("B", "Max * 2 + max(Max, 1)") });
        Assert.Equal(12, values["B"]);
    }

    [Fact]
    public void RenamesVariableReferencesAndNothingElse()
    {
        var m = new Dictionary<string, NameReplacement> { ["W"] = "Width", ["in"] = "Inside", ["sin"] = "Sine" };
        Assert.Equal("Width/2 + 3in + \"Width\" - Wx + sin(30) + Inside", Expr.RenameReferences("W/2 + 3in + \"W\" - Wx + sin(30) + in", m));
        Assert.Equal("2.5e3 * Width", Expr.RenameReferences("2.5e3 * W", m));
    }

    [Fact]
    public void InlinesNumericReferencesWhilePreservingRenamedQuotesAndUnitMarks()
    {
        var replacements = new Dictionary<string, NameReplacement>
        {
            ["W"] = -5, ["Tiny"] = 1e-8, ["Depth"] = "Height",
        };
        Assert.Equal("(-5)^2 + (-5) + (-5) + 1e-8 + \"Height\" + 1\" + 2'", Expr.RenameReferences("\"W\"^2 + 'W' + W + \"Tiny\" + \"Depth\" + 1\" + 2'", replacements));
    }

    [Fact]
    public void TakesNamesLikeToStringOrConstructorAsVariables()
    {
        double? Lookup(string n) => n switch { "toString" => 4, "constructor" => 5, _ => null };
        Assert.Equal(8, Eval("toString * 2", lookup: Lookup));
        Assert.Equal(6, Eval("constructor + 1", lookup: Lookup));
        var ex = Assert.Throws<ExprError>(() => Eval("valueOf(1)"));
        Assert.Contains("Unknown function \"valueOf\"", ex.Message);
        Assert.Throws<ExprError>(() => Eval("1 constructor", "length", lookup: Lookup));
        Assert.Equal(new[] { "toString" }, Expr.ReferencedNames("toString + 1"));
    }

    [Fact]
    public void ChecksHowManyValuesAFunctionTakes()
    {
        Assert.Contains("round() takes one value", Assert.Throws<ExprError>(() => Eval("round(2.567, 2)")).Message);
        Assert.Contains("sin() takes one value", Assert.Throws<ExprError>(() => Eval("sin()")).Message);
        Assert.Contains("max() takes one or more values", Assert.Throws<ExprError>(() => Eval("max()")).Message);
        Assert.Equal(7, Eval("max(1, 5, 3) + min(2)"));
    }

    [Fact]
    public void ReportsDivisionByZeroEvenInsideALargerExpression()
    {
        Assert.Contains("Division by zero", Assert.Throws<ExprError>(() => Eval("W / (N - 1)", lookup: n => n == "W" ? 10 : 1)).Message);
        Assert.Contains("Division by zero", Assert.Throws<ExprError>(() => Eval("1 / (1 / 0)")).Message);
        Assert.Equal(0, Eval("0 / 5"));
        // The tangent of a right angle has no value either.
        foreach (var a in new[] { "90", "-90", "270", "450" })
            Assert.Contains($"tan({a}) is undefined", Assert.Throws<ExprError>(() => Eval($"10 * tan({a})")).Message);
        Assert.Equal(1, Eval("tan(45)"), 12);
        Assert.Equal(0, Eval("tan(180)"), 12);
    }

    [Fact]
    public void ReadsMinusTimesAndDivisionSignsPastedFromDocuments()
    {
        // "−5" (U+2212) copied from a PDF or a spreadsheet was refused as unexpected text.
        Assert.Equal(-5, Eval("\u22125"));
        Assert.Equal(7, Eval("10 \u2212 2 \u00D7 3 \u00F7 2"));
        Assert.Equal(10, Eval("\u00A012\u2013 2"));
        Assert.Equal(-25.4, Eval("\u22121 in", "length"), 9);
        Assert.Equal(new[] { "W" }, Expr.ReferencedNames("W \u2212 2"));
    }

    [Fact]
    public void NamesTheFunctionAValueIsOutOfRangeFor()
    {
        Assert.Contains("sqrt() of a negative number", Assert.Throws<ExprError>(() => Eval("sqrt(-4)")).Message);
        Assert.Contains("asin() takes a value from -1 to 1", Assert.Throws<ExprError>(() => Eval("asin(2)")).Message);
        Assert.Contains("acos() takes a value from -1 to 1", Assert.Throws<ExprError>(() => Eval("acos(-1.5)")).Message);
        Assert.Equal(180, Eval("acos(-1)"), 9);
        Assert.Contains("A negative number cannot be raised to a fractional power", Assert.Throws<ExprError>(() => Eval("(-8)^(1/3)")).Message);
        Assert.Equal(-8, Eval("(-2)^3"));
        Assert.Contains("Division by zero", Assert.Throws<ExprError>(() => Eval("1/(0^-1)")).Message);
        Assert.Contains("Result is too large", Assert.Throws<ExprError>(() => Eval("10^400")).Message);
        Assert.Contains("The number 1e400 is too large", Assert.Throws<ExprError>(() => Eval("1e400 - 1e400")).Message);
    }

    [Fact]
    public void SaysAUnitCannotBeUsedWhereAPlainNumberGoes()
    {
        Assert.Contains("A unit (\"mm\") cannot be used here; give a plain number", Assert.Throws<ExprError>(() => Eval("50mm")).Message);
        var (_, errors) = Expr.EvaluateVariables(new List<(string, string)> { ("W", "2 in") });
        Assert.Matches("unit \\(\"in\"\\)", errors["W"]);
        Assert.Equal(50, Eval("50mm", "length"));
    }

    [Fact]
    public void TakesAnAngleWithItsUnitInsideALength()
    {
        Assert.Equal(5, Eval("10*sin(30°)", "length"), 12);
        Assert.Equal(2 * 25.4, Eval("2*cos(60 deg) + 1in", "length", 25.4), 9);
        Assert.Equal(10, Eval("sin(1.5707963267948966 rad)", "length", 10), 12);
    }

    [Fact]
    public void ReadsFeetAndInchesWrittenTogether()
    {
        Assert.Equal(66 * 25.4, Eval("5' 6\"", "length", 25.4), 9);
        Assert.Equal(66 * 25.4, Eval("5ft 6in", "length", 25.4), 9);
        Assert.Equal(131 * 25.4, Eval("2*5' 6\" - 1\"", "length", 25.4), 9);
        Assert.Equal(-66 * 25.4, Eval("-5'6\"", "length"), 9);
        Assert.Contains("Unexpected text", Assert.Throws<ExprError>(() => Eval("5\" 6'", "length", 25.4)).Message);
        Assert.Matches("unit", Assert.Throws<ExprError>(() => Eval("5' 6\"")).Message);
        Assert.Equal(new[] { "=5' 6\" + 50.8" }, Expr.ConvertExpressionUnits(new List<ConvertItem> { new("=5' 6\" + 2", 1) }, 25.4));
    }

    [Fact]
    public void ConvertsAPlainLengthTimesTrigOrPiToNewUnits()
    {
        var k = 1 / 25.4;
        var outp = Expr.ConvertExpressionUnits(new List<ConvertItem>
        {
            new("=10*sin(30°)", 1), new("=10*pi", 1), new("=sin(30)*10", 1), new("=20/cos(60)", 1),
        }, k);
        Assert.Equal(new[] { "=0.393700787402*sin(30°)", "=0.393700787402*pi", "=sin(30)*0.393700787402", "=0.787401574803/cos(60)" }, outp);
        // A variable that is only such a product takes the dimension of its use.
        var outp2 = Expr.ConvertExpressionUnits(new List<ConvertItem>
        {
            new("=R", 1), ConvertItem.Variable("10*pi", "R"),
        }, k);
        Assert.Equal(new[] { "=R", "0.393700787402*pi" }, outp2);
    }

    [Fact]
    public void ReservesTheNamesAVariableWouldBeShadowedByOrConfusedWith()
    {
        // A variable "pi" evaluated to its own value but =pi*2 used the constant.
        var (values, _) = Expr.EvaluateVariables(new List<(string, string)> { ("pi", "3"), ("b", "pi*2") });
        Assert.Equal(2 * Math.PI, values["b"], 10);
        var reserved = new[] { "pi", "PI", "m", "mm", "in", "deg", "rad", "sqrt", "min" };
        foreach (var n in reserved) Assert.True(Expr.ReservedName(n), n);
        var free = new[] { "Width", "Pi", "M", "Min", "constructor", "toString", "x" };
        foreach (var n in free) Assert.False(Expr.ReservedName(n), n);
    }
}
