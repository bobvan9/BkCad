// Translates the composed messages of the 3D engine that are built at run time
// (PropertyManager field validation, unsupported feature type) for display.

using BkCad.Editor;
using BkCad.ThreeD;

namespace BkCad.App.ThreeD;

internal static class ThreeDText
{
    public static string MaterialName(string name) =>
        Loc.IsZh && name == "Copper" ? "铜" : Loc.T(name);

    /// <summary>Density as shown in the UI (g/cm³) from the model's kg/m³.</summary>
    public static string Density(double kgPerM3) => Js.Num(kgPerM3 / 1000) + " g/cm³";

    public static string Error(string error)
    {
        if (!Loc.IsZh || string.IsNullOrEmpty(error)) return error;
        var exact = Loc.T(error);
        if (exact != error) return exact;

        const string numPrefix = "The number ";
        const string numSuffix = " is too large";
        if (error.StartsWith(numPrefix, StringComparison.Ordinal) && error.EndsWith(numSuffix, StringComparison.Ordinal))
            return Loc.F("The number {0} is too large", error[numPrefix.Length..^numSuffix.Length]);

        const string unitPrefix = "Unknown unit \"";
        if (error.StartsWith(unitPrefix, StringComparison.Ordinal) && error.EndsWith("\"", StringComparison.Ordinal))
            return Loc.F("Unknown unit \"{0}\"", error[unitPrefix.Length..^1]);

        const string unitHerePrefix = "A unit (\"";
        const string unitHereSuffix = "\") cannot be used here; give a plain number";
        if (error.StartsWith(unitHerePrefix, StringComparison.Ordinal) && error.EndsWith(unitHereSuffix, StringComparison.Ordinal))
            return Loc.F("A unit (\"{0}\") cannot be used here; give a plain number", error[unitHerePrefix.Length..^unitHereSuffix.Length]);

        const string least = "Must be at least ";
        if (error.StartsWith(least, StringComparison.Ordinal))
            return Loc.F("Must be at least {0}", error[least.Length..]);

        const string most = "Must be at most ";
        if (error.StartsWith(most, StringComparison.Ordinal))
            return Loc.F("Must be at most {0}", error[most.Length..]);

        const string unsupported = "Unsupported feature type: ";
        if (error.StartsWith(unsupported, StringComparison.Ordinal))
            return "不支持的特征类型：" + error[unsupported.Length..];

        return error;
    }
}
